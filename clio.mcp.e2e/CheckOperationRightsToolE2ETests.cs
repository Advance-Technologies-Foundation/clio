using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for the check-operation-rights MCP tool without a site: the real clio MCP server offers the
/// tool and refuses malformed codes in plain words before any site is asked.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("check-operation-rights")]
[NonParallelizable]
public sealed class CheckOperationRightsToolE2ETests : McpContractFixtureBase {
	[Test]
	[AllureTag(CheckOperationRightsTool.ToolName)]
	[AllureName("check-operation-rights is discoverable on the lazy surface")]
	[Description("Starts the real clio MCP server and verifies check-operation-rights is reachable through the get-tool-contract compact index.")]
	public async Task CheckOperationRights_Should_Be_Discoverable_On_Lazy_Surface() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(CheckOperationRightsTool.ToolName);
	}

	[Test]
	[AllureTag(CheckOperationRightsTool.ToolName)]
	[AllureName("check-operation-rights refuses a malformed code before asking the site")]
	[Description("Calls check-operation-rights through the real clio MCP server with a malformed code and an environment that is not registered: the answer is the plain code refusal, proving the codes are checked before any environment is resolved.")]
	public async Task CheckOperationRights_Should_Refuse_A_Malformed_Code_Before_Resolving_The_Environment() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallToolAsync(
			CheckOperationRightsTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = "not-registered-e2e",
					["codes"] = new[] { "CanManageSolution", "Can Manage" }
				}
			},
			context.CancellationTokenSource.Token);
		OperationRightsResult result = EntitySchemaStructuredResultParser.Extract<OperationRightsResult>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(because: "a malformed code is a structured in-tool failure");
		result.Success.Should().BeFalse();
		result.Error.Should().StartWith("Not a system operation code: 'Can Manage'",
			because: "the codes are validated before the environment is resolved");
		result.Operations.Should().BeNull();
	}
}

/// <summary>
/// Sandbox-tier coverage for check-operation-rights: one read-only call against the configured sandbox environment.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("check-operation-rights")]
[NonParallelizable]
public sealed class CheckOperationRightsSandboxE2ETests : McpContractFixtureBase {
	[Test]
	[AllureTag(CheckOperationRightsTool.ToolName)]
	[AllureName("check-operation-rights answers each code on the sandbox environment")]
	[Description("Calls check-operation-rights read-only against the configured sandbox environment for two known codes and, in a second call, a made-up one: the sandbox user may manage solutions, the codes come back in the order asked, the lowercase spelling of a known code is refused (codes are case-sensitive), and the site answers the unknown code with an error, which is success:false with no operations. Nothing is written.")]
	public async Task CheckOperationRights_Should_Answer_Each_Code_When_Sandbox_Is_Reachable() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (string.IsNullOrWhiteSpace(environmentName)) {
			Assert.Ignore("Configure McpE2E:Sandbox:EnvironmentName to run the check-operation-rights sandbox test.");
		}
		if (!await ClioCliCommandRunner.IsEnvironmentReachableAsync(settings, environmentName!)) {
			Assert.Ignore($"The sandbox environment '{environmentName}' was not reachable.");
		}
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		OperationRightsResult known = await CallAsync(context, environmentName!, "CanManageSolution", "CanManageProcessDesign");
		OperationRightsResult lowercase = await CallAsync(context, environmentName!, "canmanagesolution");
		OperationRightsResult unknown = await CallAsync(context, environmentName!, "ClioE2ENoSuchOperation");

		// Assert
		known.Error.Should().BeNull();
		known.Success.Should().BeTrue();
		known.Operations!.Keys.Should().Equal(["CanManageSolution", "CanManageProcessDesign"],
			because: "the answer names each code in the order asked");
		known.Operations["CanManageSolution"].Should().BeTrue(
			because: "the sandbox user installs and pushes the packages the other sandbox tests use");
		lowercase.Success.Should().BeFalse(
			because: "the site matches operation codes case-sensitively, as the contract says");
		lowercase.Operations.Should().BeNull();
		unknown.Success.Should().BeFalse(
			because: "the site answers an error, not false, for a code it does not know, as the contract says");
		unknown.Operations.Should().BeNull(because: "a site error is never read as a false right");
		unknown.Error.Should().Contain("Access is denied", because: "the contract quotes the site's answer");
	}

	private static async Task<OperationRightsResult> CallAsync(ArrangeContext context, string environmentName,
		params string[] codes) {
		CallToolResult callResult = await context.Session.CallToolAsync(
			CheckOperationRightsTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["codes"] = codes
				}
			},
			context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<OperationRightsResult>(callResult);
	}
}
