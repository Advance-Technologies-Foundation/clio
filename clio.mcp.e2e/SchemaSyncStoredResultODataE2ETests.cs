using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// APD-20112: the same sync-schemas batch answered from its stored result reads the OData model once more when that
/// result left it not confirmed, so the recovery the OData warning names does not loop on the stored warning.
/// </summary>
[TestFixture]
[AllureNUnit]
[NonParallelizable]
public sealed class SchemaSyncStoredResultODataE2ETests {
	private const string ToolName = "sync-schemas";
	private const string EnvironmentName = "odata-stub-e2e";

	[Test]
	[Category("McpE2E.NoEnvironment")]
	[Description("APD-20112: a stored sync-schemas result whose odata-model left an entity not confirmed is answered with a fresh OData read of that entity's columns over HTTP, not with the stored stale warning, and the batch is not applied again.")]
	[AllureFeature(ToolName)]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas reads an unconfirmed OData model again when it answers a stored result")]
	[AllureDescription("Runs the real clio MCP server against a loopback Creatio fake that answers forms login and serves an empty OData collection. A first call records a batch in the journal; the test then gives the record the odata-model a run against a stale site leaves (UsrGenre not confirmed, column UsrCode). The same batch sent again must probe odata/UsrGenre?$select=Id,UsrCode&$top=0 and answer odata-model.confirmed=true with no warning and an earlier-run note that says OData was read once more.")]
	public async Task SchemaSync_ShouldReadTheODataModelAgain_WhenItAnswersAStoredResultThatLeftItNotConfirmed() {
		// Arrange
		await using FakeCreatioODataStub stub = FakeCreatioODataStub.Start();
		string tempHome = Path.Combine(Path.GetTempPath(), $"clio-sync-stored-odata-e2e-{Guid.NewGuid():N}");
		Directory.CreateDirectory(tempHome);
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		settings.ProcessEnvironmentVariables[OperatingSystem.IsWindows() ? "LOCALAPPDATA" : "HOME"] = tempHome;
		// The suite pins CLIO_HOME to a home every test shares; this test edits a journal record, so it gets its own.
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = tempHome;
		using TemporaryClioSettingsOverride settingsOverride = TemporaryClioSettingsOverride.ReplaceContent(
			$$"""
			{
			  "ActiveEnvironmentKey": "{{EnvironmentName}}",
			  "Environments": {
			    "{{EnvironmentName}}": {
			      "Uri": "{{stub.ApplicationUri}}",
			      "Login": "Supervisor",
			      "Password": "Supervisor",
			      "IsNetCore": true
			    }
			  }
			}
			""",
			settings.ClioProcessPath,
			settings.ProcessEnvironmentVariables);
		string journal = Path.Combine(Path.GetDirectoryName(settingsOverride.AppSettingsPath)!, "mcp",
			"sync-schemas-batches");
		using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));

		try {
			await using McpServerSession session = await McpServerSession.StartAsync(settings, timeout.Token);
			string[] recordsBefore = Records(journal);
			await SyncAsync(session, timeout.Token);
			MarkStoredODataModelNotConfirmed(Records(journal).Except(recordsBefore).ToArray());
			int requestsBefore = stub.ProbeQueries.Count;

			// Act
			JsonElement again = await SyncAsync(session, timeout.Token);

			// Assert
			stub.ProbeQueries.Count.Should().Be(requestsBefore + 1,
				because: "the stored result left UsrGenre not confirmed, so the repeat reads OData once for it");
			stub.ProbeQueries.Last().Should().Be("/odata/UsrGenre?$select=Id,UsrCode&$top=0",
				because: "the repeat reads the entity and the columns the stored odata-model named");
			JsonElement model = again.GetProperty("odata-model");
			model.GetProperty("confirmed").GetBoolean().Should().BeTrue(
				because: "the fake served the columns, so this read confirms the model");
			model.TryGetProperty("not-confirmed", out _).Should().BeFalse(
				because: "nothing is left unconfirmed after this read");
			again.TryGetProperty("warnings", out _).Should().BeFalse(
				because: "the stored stale warning described the earlier read, not this one");
			again.GetProperty("earlier-run").GetString().Should().ContainAll("ALREADY RAN", "applied nothing",
				"so this call read OData once more");
		}
		finally {
			TryDeleteDirectory(tempHome);
		}
	}

	// The batch is refused before any environment call (a seed-data operation without rows), so its stored result
	// depends on nothing but clio; the test then gives that record the odata-model a stale site leaves.
	private static async Task<JsonElement> SyncAsync(McpServerSession session, CancellationToken cancellationToken) {
		CallToolResult result = await session.CallToolAsync(ToolName, new Dictionary<string, object?> {
			["args"] = new Dictionary<string, object?> {
				["environment-name"] = EnvironmentName,
				["package-name"] = "UsrPkg",
				["operations"] = new object[] {
					new Dictionary<string, object?> {
						["type"] = "seed-data",
						["schema-name"] = "UsrGenre"
					}
				}
			}
		}, cancellationToken);
		result.IsError.Should().NotBeTrue(because: "sync-schemas answers a structured payload");
		return Payload(result);
	}

	// The journal folder sits in the clio home the e2e run shares, so other tests' batches are there too.
	private static string[] Records(string journal) =>
		Directory.Exists(journal) ? Directory.GetFiles(journal, "*.json") : [];

	private static void MarkStoredODataModelNotConfirmed(string[] records) {
		records.Should().ContainSingle(because: "the first call recorded its batch, and one batch has one record");
		JsonNode record = JsonNode.Parse(File.ReadAllText(records[0]))!;
		record["state"]!.GetValue<string>().Should().Be("finished", because: "the first call ended with a result");
		JsonObject response = record["response"]!.AsObject();
		response["odata-model"] = new JsonObject {
			["confirmed"] = false,
			["checked"] = new JsonArray("UsrGenre"),
			["not-confirmed"] = new JsonArray(new JsonObject {
				["entity"] = "UsrGenre",
				["columns"] = new JsonArray("UsrCode")
			}),
			["build-status"] = "unavailable",
			["rebuild-re-requested"] = true,
			["waited-seconds"] = 90
		};
		response["warnings"] = new JsonArray(
			"the OData model of UsrGenre is not confirmed; OData reads of the new columns may fail until it is rebuilt");
		File.WriteAllText(records[0], record.ToJsonString());
	}

	private static JsonElement Payload(CallToolResult result) {
		if (result.StructuredContent is { } structured) {
			JsonElement element = JsonSerializer.SerializeToElement(structured);
			if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("success", out _)) {
				return element;
			}
		}
		string text = result.Content.OfType<TextContentBlock>().Select(block => block.Text).First();
		return JsonDocument.Parse(text).RootElement.Clone();
	}

	private static void TryDeleteDirectory(string path) {
		try {
			if (Directory.Exists(path)) {
				Directory.Delete(path, recursive: true);
			}
		}
		catch (IOException) { /* best-effort cleanup */ }
		catch (UnauthorizedAccessException) { /* best-effort cleanup */ }
	}

	/// <summary>
	/// Loopback fake of the Creatio surface the OData check needs: forms-auth login and an OData collection for any
	/// entity read. Every other request answers 404.
	/// </summary>
	private sealed class FakeCreatioODataStub : IAsyncDisposable {
		private const string SessionCookie = ".ASPXAUTH=stub-session";

		private readonly CancellationTokenSource _cancellationTokenSource = new();
		private readonly HttpListener _listener;
		private readonly Task _listenerLoop;

		private FakeCreatioODataStub(HttpListener listener, string applicationUri) {
			_listener = listener;
			ApplicationUri = applicationUri;
			_listenerLoop = Task.Run(ListenAsync);
		}

		public string ApplicationUri { get; }

		/// <summary>The path and query of every OData read, in order.</summary>
		public ConcurrentQueue<string> ProbeQueries { get; } = new();

		public static FakeCreatioODataStub Start() {
			for (int attempt = 0; attempt < 5; attempt++) {
				int port = Random.Shared.Next(20_000, 60_000);
				HttpListener listener = new();
				listener.Prefixes.Add($"http://127.0.0.1:{port}/");
				try {
					listener.Start();
					return new FakeCreatioODataStub(listener, $"http://127.0.0.1:{port}");
				}
				catch (HttpListenerException) {
					listener.Close();
				}
			}
			throw new InvalidOperationException("Unable to start the Creatio OData loopback fake.");
		}

		public async ValueTask DisposeAsync() {
			await _cancellationTokenSource.CancelAsync();
			_listener.Stop();
			try {
				await _listenerLoop.ConfigureAwait(false);
			}
			catch (OperationCanceledException) {
				// Expected when the test stops the listener.
			}
			finally {
				_listener.Close();
				_cancellationTokenSource.Dispose();
			}
		}

		private async Task ListenAsync() {
			while (!_cancellationTokenSource.IsCancellationRequested) {
				HttpListenerContext context;
				try {
					context = await _listener.GetContextAsync()
						.WaitAsync(_cancellationTokenSource.Token)
						.ConfigureAwait(false);
				}
				catch (OperationCanceledException) {
					return;
				}
				catch (HttpListenerException) when (_cancellationTokenSource.IsCancellationRequested) {
					return;
				}
				catch (ObjectDisposedException) when (_cancellationTokenSource.IsCancellationRequested) {
					return;
				}
				try {
					await RespondAsync(context).ConfigureAwait(false);
				}
				catch (HttpListenerException) {
					// The client closed the connection; the next request is still served.
				}
				catch (IOException) {
					// The same, reported by the response stream.
				}
			}
		}

		private async Task RespondAsync(HttpListenerContext context) {
			string path = context.Request.Url?.AbsolutePath ?? string.Empty;
			byte[] bytes;
			if (path.EndsWith("/ServiceModel/AuthService.svc/Login", StringComparison.Ordinal)) {
				context.Response.Headers.Add("Set-Cookie", SessionCookie + "; path=/; HttpOnly; SameSite=Lax");
				context.Response.ContentType = "application/json";
				bytes = Encoding.UTF8.GetBytes("{\"Code\":0}");
			}
			else if (context.Request.HttpMethod == "GET" && path.StartsWith("/odata/", StringComparison.Ordinal)) {
				ProbeQueries.Enqueue(Uri.UnescapeDataString(context.Request.Url!.PathAndQuery));
				context.Response.ContentType = "application/json";
				bytes = Encoding.UTF8.GetBytes("{\"@odata.context\":\"stub\",\"value\":[]}");
			}
			else {
				context.Response.StatusCode = (int)HttpStatusCode.NotFound;
				context.Response.ContentType = "text/plain";
				bytes = Encoding.UTF8.GetBytes("Not Found");
			}
			context.Response.ContentLength64 = bytes.Length;
			await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
			context.Response.Close();
		}
	}
}
