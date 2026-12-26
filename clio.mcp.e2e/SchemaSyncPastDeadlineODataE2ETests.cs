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
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// APD-20112 retest: a sync-schemas change that outlives the response deadline still waits for the OData model after
/// the call answered IN PROGRESS, and the same batch sent again answers what that wait found.
/// </summary>
[TestFixture]
[AllureNUnit]
[NonParallelizable]
public sealed class SchemaSyncPastDeadlineODataE2ETests {
	private const string ToolName = "sync-schemas";
	private const string EnvironmentName = "odata-past-deadline-e2e";

	// The defect showed only to a client that opens its session with initialize. The harness client negotiates
	// 2026-07-28 by default, and there the SDK does not dispose the source behind the token a tool gets.
	private const string LegacyProtocolVersion = "2025-11-25";

	// What a .NET Framework site answers to an entity set its OData model does not have yet, shortened.
	private const string ErrorPage =
		"<!DOCTYPE html><html><head><title>Creatio</title></head><body><H1>An error occurred</H1></body></html>";

	[TestCase(true, "", TestName = "SchemaSync_ShouldWaitForTheODataModel_WhenTheChangeOutlivesTheDeadline(.NET: 404, no body)")]
	[TestCase(false, ErrorPage, TestName = "SchemaSync_ShouldWaitForTheODataModel_WhenTheChangeOutlivesTheDeadline(.NET Framework: 404, error page)")]
	[Category("McpE2E.NoEnvironment")]
	[Description("APD-20112 retest: a column added by a publish longer than the response deadline is still waited for over OData after the call answered IN PROGRESS, and the same batch sent again confirms the model instead of naming an access problem.")]
	[AllureFeature(ToolName)]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas waits for the OData model after its call answered IN PROGRESS")]
	[AllureDescription("Runs the real clio MCP server with CLIO_MCP_RESPONSE_DEADLINE_SECONDS=1 against a loopback Creatio fake whose publish takes 2.5 s and whose first OData read answers 404, as while the model is rebuilt. The batch adds one column through clio-run and answers in-progress; the MCP SDK then disposes the request's token source. The same batch is sent again until the run ends: it must answer the first run's own check with confirmed=true after a pause between two reads, and no access warning.")]
	public async Task SchemaSync_ShouldWaitForTheODataModel_WhenTheChangeOutlivesTheDeadline(bool isNetCore,
		string staleBody) {
		// Arrange
		await using SlowPublishStub stub = SlowPublishStub.Start(staleBody);
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string tempHome = IsolatedClioHome.CreateAndRedirect(settings, "clio-sync-past-deadline-e2e");
		settings.ProtocolVersion = LegacyProtocolVersion;
		settings.ProcessEnvironmentVariables[McpProgressHeartbeat.ResponseDeadlineOverrideEnvVar] = "1";
		using TemporaryClioSettingsOverride settingsOverride = TemporaryClioSettingsOverride.ReplaceContent(
			$$"""
			{
			  "ActiveEnvironmentKey": "{{EnvironmentName}}",
			  "Environments": {
			    "{{EnvironmentName}}": {
			      "Uri": "{{stub.ApplicationUri}}",
			      "Login": "Supervisor",
			      "Password": "Supervisor",
			      "IsNetCore": {{(isNetCore ? "true" : "false")}}
			    }
			  }
			}
			""",
			settings.ClioProcessPath,
			settings.ProcessEnvironmentVariables);
		using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));

		try {
			await using McpServerSession session = await McpServerSession.StartAsync(settings, timeout.Token);

			// Act
			JsonElement first = await SyncAsync(session, timeout.Token);
			JsonElement again = await SyncAsync(session, timeout.Token);
			while (again.TryGetProperty("in-progress", out _)) {
				again = await SyncAsync(session, timeout.Token);
			}

			// Assert
			session.Client.NegotiatedProtocolVersion.Should().Be(LegacyProtocolVersion,
				because: "on 2026-07-28 this test passes even when the check waits on the request's own token");
			stub.Faults.Should().BeEmpty(because: "the fake understood every request, so the answers below are clio's");
			first.TryGetProperty("in-progress", out _).Should().BeTrue(
				because: "the publish outlives the 1 s response deadline, so the check runs after the call answered");
			again.GetProperty("success").GetBoolean().Should().BeTrue(because: "the column was saved and published");
			again.GetProperty("earlier-run").GetString().Should().Contain("ALREADY RAN",
				because: "the repeat answers the first run's result");
			JsonElement model = again.GetProperty("odata-model");
			model.TryGetProperty("unreachable", out _).Should().BeFalse(
				because: "the site refused nothing: its OData model was only not rebuilt yet");
			model.GetProperty("confirmed").GetBoolean().Should().BeTrue(
				because: "the second read serves the column, so a check that really waits confirms the model");
			model.GetProperty("build-status").GetString().Should().Be("unavailable",
				because: "only the first run's waiting check asks the build status; a repeat's single read answers not-read");
			model.GetProperty("waited-seconds").GetInt32().Should().BePositive(
				because: "the check paused between the stale read and the fresh one");
			again.TryGetProperty("warnings", out _).Should().BeFalse(because: "a confirmed model needs no warning");
			stub.ProbeQueries.Should().HaveCount(2,
				because: "the check read the stale model, paused and read the rebuilt one");
			stub.ProbeQueries.Should().OnlyContain(query => query.EndsWith("/odata/UsrGenre?$select=Id,UsrCode&$top=0"),
				because: "each read selects the column the batch added");
		}
		finally {
			TryDeleteDirectory(tempHome);
		}
	}

	// sync-schemas is not advertised in tools/list, so the session sends it through clio-run; a direct tools/call of
	// a writing tool is refused with confirmation-required and never runs.
	private static async Task<JsonElement> SyncAsync(McpServerSession session, CancellationToken cancellationToken) {
		CallToolResult result = await session.CallToolAsync(ToolName, new Dictionary<string, object?> {
			["args"] = new Dictionary<string, object?> {
				["environment-name"] = EnvironmentName,
				["package-name"] = "UsrPkg",
				["operations"] = new object[] {
					new Dictionary<string, object?> {
						["type"] = "update-entity",
						["schema-name"] = "UsrGenre",
						["update-operations"] = new object[] {
							new Dictionary<string, object?> {
								["action"] = "add",
								["column-name"] = "UsrCode",
								["type"] = "ShortText",
								["title-localizations"] = new Dictionary<string, object?> { ["en-US"] = "Code" }
							}
						}
					}
				}
			}
		}, cancellationToken);
		result.IsError.Should().NotBeTrue(because: "sync-schemas answers a structured payload");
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
	/// Loopback fake of the Creatio surface that adding a column needs: login, the package and culture lists, the
	/// entity schema designer, a slow publish, and an OData read that answers 404 once and then a collection.
	/// </summary>
	private sealed class SlowPublishStub : IAsyncDisposable {
		private const string PackageUId = "a0000000-0000-0000-0000-0000000000ff";
		private const string SchemaUId = "b0000000-0000-0000-0000-000000000001";
		private static readonly TimeSpan PublishDuration = TimeSpan.FromSeconds(2.5);

		private readonly HttpListener _listener;
		private readonly string _staleBody;
		private readonly Task _listenerLoop;
		private JsonArray _columns = [
			new JsonObject { ["uId"] = "c0000000-0000-0000-0000-000000000001", ["name"] = "Id", ["type"] = 0 }
		];

		private SlowPublishStub(HttpListener listener, string applicationUri, string staleBody) {
			_listener = listener;
			_staleBody = staleBody;
			ApplicationUri = applicationUri;
			_listenerLoop = Task.Run(ListenAsync);
		}

		public string ApplicationUri { get; }

		/// <summary>The path and query of every OData read, in order.</summary>
		public ConcurrentQueue<string> ProbeQueries { get; } = new();

		/// <summary>The requests the fake could not answer; it answered 500 to each.</summary>
		public ConcurrentQueue<string> Faults { get; } = new();

		/// <summary>Starts the fake on a free loopback port.</summary>
		/// <param name="staleBody">The body of the 404 that the first OData read answers.</param>
		public static SlowPublishStub Start(string staleBody) {
			for (int attempt = 0; attempt < 5; attempt++) {
				string uri = $"http://127.0.0.1:{Random.Shared.Next(20_000, 60_000)}";
				HttpListener listener = new();
				listener.Prefixes.Add(uri + "/");
				try {
					listener.Start();
					return new SlowPublishStub(listener, uri, staleBody);
				}
				catch (HttpListenerException) {
					listener.Close();
				}
			}
			throw new InvalidOperationException("Unable to start the Creatio publish loopback fake.");
		}

		public async ValueTask DisposeAsync() {
			_listener.Close();
			await _listenerLoop.ConfigureAwait(false);
		}

		private async Task ListenAsync() {
			while (_listener.IsListening) {
				try {
					await RespondAsync(await _listener.GetContextAsync().ConfigureAwait(false)).ConfigureAwait(false);
				}
				catch (Exception exception) when (exception is HttpListenerException or IOException
					or ObjectDisposedException or InvalidOperationException) {
					// The client closed the connection, or the test stopped the listener and the loop ends.
				}
			}
		}

		private async Task RespondAsync(HttpListenerContext context) {
			using StreamReader reader = new(context.Request.InputStream, Encoding.UTF8);
			string request = await reader.ReadToEndAsync().ConfigureAwait(false);
			int status;
			string body;
			try {
				(status, body) = await AnswerAsync(context, request).ConfigureAwait(false);
			}
			catch (Exception exception) {
				Faults.Enqueue($"{context.Request.Url!.AbsolutePath}: {exception.Message}");
				(status, body) = (500, ErrorPage);
			}
			byte[] bytes = Encoding.UTF8.GetBytes(body);
			context.Response.StatusCode = status;
			context.Response.ContentType = body.StartsWith('<') ? "text/html" : "application/json";
			context.Response.ContentLength64 = bytes.Length;
			await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
			context.Response.Close();
		}

		private async Task<(int Status, string Body)> AnswerAsync(HttpListenerContext context, string request) {
			string path = context.Request.Url!.AbsolutePath;
			if (path.Contains("/odata/", StringComparison.Ordinal)) {
				ProbeQueries.Enqueue(Uri.UnescapeDataString(context.Request.Url.PathAndQuery));
				return ProbeQueries.Count == 1 ? (404, _staleBody) : (200, "{\"value\":[]}");
			}
			switch (path[(path.LastIndexOf('/') + 1)..]) {
				case "Login":
					context.Response.Headers.Add("Set-Cookie", ".ASPXAUTH=stub-session; path=/; HttpOnly");
					context.Response.Headers.Add("Set-Cookie", "BPMCSRF=stub-csrf; path=/");
					return (200, "{\"Code\":0}");
				case "SelectQuery":
					return (200, request.Contains("\"SysCulture\"", StringComparison.Ordinal)
						? $$"""{"success":true,"rows":[{"Id":"{{SchemaUId}}","Name":"en-US","Active":true}]}"""
						: $$"""{"success":true,"rows":[{"UId":"{{PackageUId}}","Name":"UsrPkg","Version":"1.0","Maintainer":"Customer"}]}""");
				case "GetSchemaDesignItem":
					return (200, new JsonObject { ["success"] = true, ["schema"] = DesignSchema() }.ToJsonString());
				case "RuntimeEntitySchemaRequest":
					return (200, new JsonObject { ["success"] = true, ["schema"] = RuntimeSchema() }.ToJsonString());
				case "SaveSchema":
					_columns = JsonNode.Parse(request)!["columns"]!.DeepClone().AsArray();
					return (200, $$"""{"success":true,"schemaUId":"{{SchemaUId}}"}""");
				case "SchemaDesignerRequest":
					// The same route saves the database structure and publishes; only a publish builds the configuration.
					if (JsonNode.Parse(request)?["buildWorkspace"]?.GetValue<bool>() == true) {
						await Task.Delay(PublishDuration).ConfigureAwait(false);
					}
					return (200, "{\"success\":true}");
				case "RunODataBuild":
					return (200, "{\"success\":true}");
				default:
					// IsODataBuildRunning included: a site without the method answers an error page.
					return (404, ErrorPage);
			}
		}

		private JsonObject DesignSchema() => new() {
			["uId"] = SchemaUId,
			["name"] = "UsrGenre",
			["package"] = new JsonObject { ["uId"] = PackageUId, ["name"] = "UsrPkg" },
			["columns"] = _columns.DeepClone()
		};

		private JsonObject RuntimeSchema() {
			JsonObject items = [];
			foreach (JsonNode? column in _columns) {
				string uId = column!["uId"]!.GetValue<string>();
				items[uId] = new JsonObject {
					["uId"] = uId, ["name"] = column["name"]!.GetValue<string>(), ["dataValueType"] = 0
				};
			}
			return new JsonObject {
				["uId"] = SchemaUId, ["name"] = "UsrGenre", ["columns"] = new JsonObject { ["Items"] = items }
			};
		}
	}
}
