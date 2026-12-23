using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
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
/// GH-2118: the same sync-schemas batch sent again is not applied again, across a restart of the clio MCP server too.
/// </summary>
[TestFixture]
[AllureNUnit]
[NonParallelizable]
public sealed class SchemaSyncResubmitE2ETests {
	private const string ToolName = "sync-schemas";
	private const string EnvironmentName = "stalling-e2e";

	[Test]
	[Category("McpE2E.NoEnvironment")]
	[Description("GH-2118: against an endpoint that never answers, a batch answers in-progress; the same batch sent again joins that run instead of starting another, after the clio MCP server restarts it answers outcome-unknown and applies nothing, again on every repeat, until run-again: true starts a new run.")]
	[AllureFeature(ToolName)]
	[AllureTag(ToolName)]
	[AllureName("sync-schemas does not apply a re-submitted batch again, also after a restart")]
	[AllureDescription("Points the environment at a TCP endpoint that accepts the connection but never responds and sets CLIO_MCP_RESPONSE_DEADLINE_SECONDS=1. A seed-data batch answers in-progress; the same batch sent again joins the run (one journal record, same start). The server is then stopped and started again on the same clio home: the same batch answers outcome-unknown, and the next one runs as a new batch.")]
	public async Task SchemaSync_ShouldNotApplyTheSameBatchAgain_AcrossARestart() {
		// Arrange
		using TcpListener stallListener = new(IPAddress.Loopback, 0);
		stallListener.Start();
		int stallPort = ((IPEndPoint)stallListener.LocalEndpoint).Port;
		using CancellationTokenSource acceptCts = new();
		List<TcpClient> heldConnections = [];
		Task acceptLoop = Task.Run(async () => {
			try {
				while (!acceptCts.IsCancellationRequested) {
					TcpClient client = await stallListener.AcceptTcpClientAsync(acceptCts.Token);
					heldConnections.Add(client); // hold the socket open and never answer
				}
			}
			catch (OperationCanceledException) { /* expected on teardown */ }
			catch (ObjectDisposedException) { /* expected when the listener stops */ }
			catch (SocketException) { /* expected when the listener stops */ }
		});
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		// The suite shares one clio home, and its journal keeps the batches of every other sync-schemas test for a
		// day; this test counts journal records, so it gets its own.
		string tempHome = IsolatedClioHome.CreateAndRedirect(settings, "clio-sync-resubmit-e2e");
		settings.ProcessEnvironmentVariables[McpProgressHeartbeat.ResponseDeadlineOverrideEnvVar] = "1";
		using TemporaryClioSettingsOverride settingsOverride = TemporaryClioSettingsOverride.ReplaceContent(
			$$"""
			{
			  "ActiveEnvironmentKey": "{{EnvironmentName}}",
			  "Environments": {
			    "{{EnvironmentName}}": {
			      "Uri": "http://127.0.0.1:{{stallPort}}",
			      "Login": "Supervisor",
			      "Password": "Supervisor",
			      "IsNetCore": false
			    }
			  }
			}
			""",
			settings.ClioProcessPath,
			settings.ProcessEnvironmentVariables);
		settingsOverride.AppSettingsPath.Should().StartWith(tempHome,
			because: "the journal lies next to the settings file, and in the shared home it holds other tests' batches");
		string journal = Path.Combine(Path.GetDirectoryName(settingsOverride.AppSettingsPath)!, "mcp",
			"sync-schemas-batches");
		using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(4));

		try {
			// Act
			JsonElement first;
			JsonElement repeated;
			string startedBefore;
			string startedAfter;
			await using (McpServerSession stopped = await McpServerSession.StartAsync(settings, timeout.Token)) {
				first = await SyncAsync(stopped, "Fiction", timeout.Token);
				startedBefore = ReadStarted(journal);
				repeated = await SyncAsync(stopped, "Fiction", timeout.Token);
				startedAfter = ReadStarted(journal);
			}
			JsonElement afterRestart;
			JsonElement next;
			JsonElement runAgain;
			await using (McpServerSession restarted = await McpServerSession.StartAsync(settings, timeout.Token)) {
				afterRestart = await SyncAsync(restarted, "Fiction", timeout.Token);
				next = await SyncAsync(restarted, "Fiction", timeout.Token);
				runAgain = await SyncAsync(restarted, "Fiction", timeout.Token, runAgain: true);
			}

			// Assert
			first.GetProperty("in-progress").GetString().Should().Contain("not applied again",
				because: "the endpoint never answers, so the batch outlives the 1 s deadline");
			repeated.GetProperty("in-progress").GetString().Should().Contain("not applied again",
				because: "the same batch waits for the first run, which still hangs");
			startedAfter.Should().Be(startedBefore,
				because: "the same batch sent again joined the run instead of starting a new one");
			afterRestart.GetProperty("success").GetBoolean().Should().BeFalse();
			afterRestart.GetProperty("results").GetArrayLength().Should().Be(0);
			afterRestart.GetProperty("outcome-unknown").GetString().Should().StartWith(
				"OUTCOME UNKNOWN — the same sync-schemas batch on 'stalling-e2e' started at ",
				because: "the clio process that ran the batch was stopped before it recorded a result");
			next.GetProperty("outcome-unknown").GetString().Should().StartWith("OUTCOME UNKNOWN",
				because: "clio cannot tell a received answer from a lost one, so every repeat gets the same answer");
			runAgain.TryGetProperty("outcome-unknown", out _).Should().BeFalse(
				because: "run-again: true applies the batch again on purpose");
			runAgain.GetProperty("in-progress").GetString().Should().Contain("not applied again");
		}
		finally {
			await acceptCts.CancelAsync();
			try {
				await acceptLoop;
			}
			catch (OperationCanceledException) { /* expected on teardown */ }
			foreach (TcpClient client in heldConnections) {
				client.Dispose();
			}
			stallListener.Stop();
			TryDeleteDirectory(tempHome);
		}
	}

	private static async Task<JsonElement> SyncAsync(McpServerSession session, string genre,
		CancellationToken cancellationToken, bool? runAgain = null) {
		CallToolResult result = await session.CallToolAsync(ToolName, new Dictionary<string, object?> {
			["args"] = new Dictionary<string, object?> {
				["run-again"] = runAgain,
				["environment-name"] = EnvironmentName,
				["package-name"] = "UsrPkg",
				["operations"] = new object[] {
					new Dictionary<string, object?> {
						["type"] = "seed-data",
						["schema-name"] = "UsrGenre",
						["seed-rows"] = new object[] {
							new Dictionary<string, object?> {
								["values"] = new Dictionary<string, object?> { ["UsrCode"] = genre }
							}
						}
					}
				}
			}
		}, cancellationToken);
		result.IsError.Should().NotBeTrue(because: "sync-schemas answers a structured payload");
		return Payload(result);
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

	private static string ReadStarted(string journal) {
		string[] records = Directory.GetFiles(journal, "*.json");
		records.Should().ContainSingle(because: "one batch has one record");
		using JsonDocument record = JsonDocument.Parse(File.ReadAllText(records[0]));
		return record.RootElement.GetProperty("started-utc").GetString()!;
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
}
