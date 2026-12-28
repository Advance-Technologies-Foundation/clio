using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// APD-21747: odata-read tells an entity missing from the OData model from a refused read and from a site that does
/// not answer. A site answers the first two with one body, so only the HTTP status, kept by the client a real worker
/// resolves, separates them.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(ODataReadTool.ToolName)]
[NonParallelizable]
public sealed class ODataReadHttpStatusE2ETests {
	private const string EnvironmentName = "odata-read-status-e2e";
	private const string Entity = "UsrGenre";

	// What a .NET Framework site answers both to a missing entity set and to a refused read, shortened to the parts
	// clio reads: a page whose title names no status.
	private const string ErrorPage =
		"<!DOCTYPE html><html><head><title>Creatio</title></head><body><H1>An error occurred</H1></body></html>";

	private const string RoutingError =
		"{\"Message\":\"No HTTP resource was found.\",\"MessageDetail\":\"No type was found that matches the controller named 'UsrGenre'.\"}";

	[TestCase(HttpStatusCode.NotFound, "", "entity-not-found",
		TestName = "ODataRead_ShouldNameTheCause_WhenOnlyTheStatusTellsIt(missing entity on .NET: 404, no body)")]
	[TestCase(HttpStatusCode.NotFound, ErrorPage, "entity-not-found",
		TestName = "ODataRead_ShouldNameTheCause_WhenOnlyTheStatusTellsIt(missing entity on .NET Framework: 404, error page)")]
	[TestCase(HttpStatusCode.NotFound, RoutingError, "entity-not-found",
		TestName = "ODataRead_ShouldNameTheCause_WhenOnlyTheStatusTellsIt(missing entity on .NET Framework: 404, routing JSON)")]
	[TestCase(HttpStatusCode.Unauthorized, "", "access-denied",
		TestName = "ODataRead_ShouldNameTheCause_WhenOnlyTheStatusTellsIt(refused read on .NET: 401, no body)")]
	[TestCase(HttpStatusCode.Unauthorized, ErrorPage, "access-denied",
		TestName = "ODataRead_ShouldNameTheCause_WhenOnlyTheStatusTellsIt(refused read on .NET Framework: 401, the same error page)")]
	[TestCase(HttpStatusCode.Forbidden, "", "access-denied",
		TestName = "ODataRead_ShouldNameTheCause_WhenOnlyTheStatusTellsIt(refused read: 403, no body)")]
	[Category("McpE2E.NoEnvironment")]
	[Description("APD-21747: a 404 is reported as entity-not-found with the wait-and-retry hint and a 401 or 403 as access-denied, whatever the body.")]
	[AllureTag(ODataReadTool.ToolName)]
	[AllureName("odata-read tells an entity missing from the OData model from a refused read")]
	[AllureDescription("Runs the real clio MCP server against a loopback Creatio fake whose OData reads answer 404, 401 or 403 with no body, with the .NET Framework error page or with the routing JSON, and checks error-code, status-code and the advice of odata-read.")]
	public async Task ODataRead_ShouldNameTheCause_WhenOnlyTheStatusTellsIt(HttpStatusCode status, string body,
		string expectedCode) {
		// Arrange
		await using FakeCreatioODataStub stub = FakeCreatioODataStub.Start(status, body);

		bool isNetCore = body.Length == 0;

		// Act
		ODataReadResponse response = await ReadAsync(stub.ApplicationUri, isNetCore);

		// Assert
		stub.ProbeQueries.Should().HaveCount(status == HttpStatusCode.Unauthorized ? 2 : 1,
			because: "a 401 is read once more after a new sign-in, and any other answer is final");
		stub.ProbeQueries.Should().OnlyContain(query => query.StartsWith(isNetCore ? "/odata/UsrGenre" : "/0/odata/UsrGenre"),
			because: "a .NET Framework site serves OData under the 0/ prefix");
		response.Success.Should().BeFalse(because: "the site did not return the entity set");
		response.ErrorCode.Should().Be(expectedCode, because: $"HTTP {(int)status} names the cause and the body does not");
		response.StatusCode.Should().Be((int)status, because: "a caller can key its retry off the status the site answered with");
		if (expectedCode == "entity-not-found") {
			response.Error.Should().Contain(CreatioResponseError.UnregisteredEntityHint,
				because: "a new entity needs a wait and a retry, not a check of the credentials");
		} else {
			response.Error.Should().NotContain(CreatioResponseError.UnregisteredEntityHint,
				because: "waiting does not repair a refused read");
		}
	}

	[Test]
	[Category("McpE2E.NoEnvironment")]
	[Description("APD-21747: a rejected sign-in is reported as access-denied, although no OData read was sent.")]
	[AllureTag(ODataReadTool.ToolName)]
	[AllureName("odata-read reports a rejected sign-in as an access problem")]
	[AllureDescription("Runs the real clio MCP server against a loopback Creatio fake that rejects the forms login, and checks that odata-read answers error-code access-denied without a status-code.")]
	public async Task ODataRead_ShouldReportAccessDenied_WhenTheSignInIsRejected() {
		// Arrange
		await using FakeCreatioODataStub stub = FakeCreatioODataStub.Start(acceptLogin: false);

		// Act
		ODataReadResponse response = await ReadAsync(stub.ApplicationUri);

		// Assert
		response.Success.Should().BeFalse(because: "nothing was read");
		response.ErrorCode.Should().Be("access-denied", because: "the site rejected the credentials");
		response.StatusCode.Should().BeNull(because: "no OData read was answered");
		response.Error.Should().NotContain("Supervisor", because: "the message is clio's own and names no user");
		stub.ProbeQueries.Should().BeEmpty(because: "the sign-in failed before the read");
	}

	[Test]
	[Category("McpE2E.NoEnvironment")]
	[Description("APD-21747: a site that does not answer stays a transport problem with no status-code.")]
	[AllureTag(ODataReadTool.ToolName)]
	[AllureName("odata-read keeps a refused connection a transport problem")]
	[AllureDescription("Runs the real clio MCP server against a loopback port nobody listens on and checks that odata-read answers error-code transport without a status-code or the wait-for-the-rebuild hint.")]
	public async Task ODataRead_ShouldReportTransport_WhenNobodyListens() {
		// Arrange
		string closedUri;
		await using (FakeCreatioODataStub stub = FakeCreatioODataStub.Start()) {
			closedUri = stub.ApplicationUri;
		}

		// Act
		ODataReadResponse response = await ReadAsync(closedUri);

		// Assert
		response.Success.Should().BeFalse(because: "nobody answered");
		response.ErrorCode.Should().Be("transport", because: "a refused connection says nothing about the entity or the access");
		response.StatusCode.Should().BeNull(because: "there was no HTTP answer");
		response.Error.Should().StartWith("Creatio did not answer this OData read",
			because: "the agent has to check that the site is reachable");
		response.Error.Should().NotContain(CreatioResponseError.UnregisteredEntityHint,
			because: "waiting for an OData rebuild does not repair a connection");
	}

	[Test]
	[Category("McpE2E.NoEnvironment")]
	[Description("APD-21747: file mode does not see the HTTP status, so a 404 without a body is transport and the message points to odata-read.")]
	[AllureFeature(ODataReadToFileTool.ToolName)]
	[AllureTag(ODataReadToFileTool.ToolName)]
	[AllureName("odata-read-to-file points to odata-read when the answer has no body")]
	[AllureDescription("Runs the real clio MCP server against a loopback Creatio fake whose OData reads answer 404 without a body and checks that odata-read-to-file writes no file, answers transport and names odata-read as the way to the exact cause.")]
	public async Task ODataReadToFile_ShouldPointToODataRead_WhenTheAnswerHasNoBody() {
		// Arrange
		await using FakeCreatioODataStub stub = FakeCreatioODataStub.Start(HttpStatusCode.NotFound, "");
		string outputFile = Path.Combine(Path.GetTempPath(), $"odata-read-status-{Guid.NewGuid():N}.json");

		// Act
		ODataReadResponse response = await ReadAsync(stub.ApplicationUri, outputFile: outputFile);

		// Assert
		stub.ProbeQueries.Should().NotBeEmpty(because: "the verdict must come from the read itself");
		response.Success.Should().BeFalse(because: "nothing was read");
		response.ErrorCode.Should().Be("transport", because: "file mode cannot tell a missing entity from a refused read");
		response.Error.Should().Contain("run odata-read with the same entity", because: "odata-read sees the status");
		File.Exists(outputFile).Should().BeFalse(because: "a failed read publishes no file");
	}

	private static async Task<ODataReadResponse> ReadAsync(string applicationUri, bool isNetCore = true,
		string? outputFile = null) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string tempHome = IsolatedClioHome.CreateAndRedirect(settings, "clio-odata-read-status-e2e");
		try {
			using TemporaryClioSettingsOverride settingsOverride = TemporaryClioSettingsOverride.ReplaceContent(
				$$"""
				{
				  "ActiveEnvironmentKey": "{{EnvironmentName}}",
				  "Environments": {
				    "{{EnvironmentName}}": {
				      "Uri": "{{applicationUri}}",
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
			await using McpServerSession session = await McpServerSession.StartAsync(settings, timeout.Token);
			Dictionary<string, object?> args = new() {
				["environment-name"] = EnvironmentName,
				["entity"] = Entity,
				["select"] = new[] { "Id" },
				["top"] = 1
			};
			if (outputFile is not null) {
				args["output-file"] = outputFile;
			}
			CallToolResult result = await session.CallToolAsync(
				outputFile is null ? ODataReadTool.ToolName : ODataReadToFileTool.ToolName,
				new Dictionary<string, object?> { ["args"] = args }, timeout.Token);
			result.IsError.Should().NotBeTrue(because: "a failed read is answered with a structured payload");
			return EntitySchemaStructuredResultParser.Extract<ODataReadResponse>(result);
		}
		finally {
			TryDeleteDirectory(tempHome);
		}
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
