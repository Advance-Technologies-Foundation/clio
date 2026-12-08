using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end contract tests for the install-application MCP tool that need no Creatio environment.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature("install-application")]
[Category("McpE2E.NoEnvironment")]
[Parallelizable(ParallelScope.Self)]
public sealed class InstallApplicationContractToolE2ETests : McpContractFixtureBase {
	private const string ToolName = InstallApplicationTool.InstallApplicationToolName;

	[Test]
	[Description("Starts the real clio MCP server, fetches the install-application full contract via get-tool-contract, and verifies that skip-backup is exposed as an optional boolean input argument.")]
	[AllureTag(ToolName)]
	[AllureName("Install application advertises optional skip-backup argument")]
	[AllureDescription("Uses the get-tool-contract full contract of the real clio MCP server to verify that install-application exposes the optional skip-backup argument for callers that must install when Creatio refuses the pre-install backup.")]
	public async Task InstallApplication_Tool_Should_Advertise_Optional_SkipBackup_Argument() {
		// Arrange
		await using ArrangeContext arrangeContext = Arrange();

		// Act
		CallToolResult contractResult = await arrangeContext.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { ToolName }
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		ToolContractGetResponse contracts =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractResult);

		// Assert
		AssertContractAdvertisesOptionalSkipBackup(contracts);
	}

	[AllureStep("Assert install-application contract advertises optional skip-backup argument")]
	private static void AssertContractAdvertisesOptionalSkipBackup(ToolContractGetResponse contracts) {
		ToolContractDefinition contract = contracts.Tools!.Single(tool => tool.Name == ToolName);

		ToolContractField skipBackupField = contract.InputSchema.Properties
			.SingleOrDefault(field => field.Name == "skip-backup");
		skipBackupField.Should().NotBeNull(
			because: "install-application callers need an explicit way to install when Creatio refuses the backup");
		skipBackupField!.Type.Should().Be("boolean",
			because: "skip-backup should be modeled as a boolean MCP input");
		contract.InputSchema.Required.Should().NotContain("skip-backup",
			because: "skipping the backup must stay opt-in, so the backup is still made when the argument is omitted");
		skipBackupField.Description.Should().Contain("only when Creatio refuses the backup",
			because: "agents must learn when skipping the backup is the right move, not reach for it by default");
	}
}
