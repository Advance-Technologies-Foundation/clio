using System.Text.RegularExpressions;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// Stand-free end-to-end contract tests for <c>install-gate</c>: the contract an agent reads before the call
/// must tell it that the install restarts the site and that it asks the user first (APD-21218).
/// </summary>
/// <remarks>
/// No test here installs cliogate: an MCP e2e fixture may not restart the shared instance, so the rule is
/// checked on the advertised contract and on an unregistered environment only.
/// </remarks>
[TestFixture]
[AllureNUnit]
[AllureFeature(InstallGateTool.InstallGateToolName)]
[Category("McpE2E.NoEnvironment")]
[Parallelizable(ParallelScope.Self)]
public sealed class InstallGateContractToolE2ETests : McpContractFixtureBase {

	private const string ToolName = InstallGateTool.InstallGateToolName;
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

	/// <inheritdoc />
	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = CreateIsolatedClioHome(
			"""
			{
			  "ActiveEnvironmentKey": "dev",
			  "Autoupdate": false,
			  "Features": {},
			  "Environments": {
			    "dev": {
			      "Uri": "http://localhost",
			      "Login": "Supervisor",
			      "Password": "Supervisor",
			      "IsNetCore": true
			    }
			  }
			}
			""",
			GetType().Name);
	}

	[Test]
	[Description("get-tool-contract returns an install-gate contract that says the install restarts the site and that the agent asks the user before every call, with the user's approval among the preconditions.")]
	[AllureTag(ToolName)]
	[AllureName("install-gate advertises the restart warning and the ask-first rule")]
	[AllureDescription("Reads the curated install-gate contract over the real MCP path and verifies that it names the site restart, requires asking the user before every call, covers the library-download warning, and lists the user's approval as a precondition.")]
	public async Task InstallGate_Contract_Should_Require_Asking_Before_The_Restart() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["tool-names"] = new[] { ToolName } }
			},
			context.CancellationTokenSource.Token);
		ToolContractGetResponse response = EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a named contract lookup for a curated tool is a valid request shape");
		response.Success.Should().BeTrue(
			because: "install-gate carries a curated contract, so a named lookup must succeed");
		ToolContractDefinition contract = response.Tools!.Single(tool => tool.Name == ToolName);
		string description = Regex.Replace(contract.Description, @"\s+", " ", RegexOptions.None, RegexTimeout);
		description.Should().MatchRegex(@"(?i)ask the user before every call",
			because: "a refusal that names install-gate means the install is needed, never that the user approved it");
		description.Should().MatchRegex(@"(?i)restarts the site for every connected user",
			because: "the cost the user is asked to accept must be named, not implied");
		description.Should().MatchRegex(@"(?i)requires cliogate",
			because: "the 'requires cliogate' warning of restore-workspace and download-configuration must lead the agent to the same offer");
		contract.Preconditions.Should().Contain(precondition => precondition.Contains("approved this install"),
			because: "an agent checking preconditions before the call must meet the user's approval among them");
	}

	[Test]
	[Description("Starts the real clio MCP server, invokes install-gate with an unknown environment name, and verifies a readable structured failure rather than a transport error.")]
	[AllureTag(ToolName)]
	[AllureName("install-gate reports invalid environment failures")]
	[AllureDescription("Calls install-gate with an unregistered environment name over the real MCP path and verifies the result is a structured command-execution envelope with exit code 1 and an error diagnostic.")]
	public async Task InstallGate_Should_Report_Invalid_Environment_Failure() {
		// Arrange
		string invalidEnvironmentName = $"missing-install-gate-env-{Guid.NewGuid():N}";
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(5));

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["environment-name"] = invalidEnvironmentName }
			},
			context.CancellationTokenSource.Token);
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an unresolvable environment is an expected command outcome, not an MCP transport error");
		execution.ExitCode.Should().Be(1,
			because: "the shared BaseTool resolver returns exit code 1 for an environment that is not registered");
		execution.Output.Should().Contain(message => message.MessageType == LogDecoratorType.Error,
			because: "a failed execution should emit error diagnostics");
	}
}
