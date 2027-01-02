using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;

namespace Clio.Mcp.E2E;

/// <summary>
/// The tools that learned to work with the credentials of a call stay reachable for a client that brings none.
/// </summary>
[TestFixture]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("mcp-server call credentials")]
[NonParallelizable]
public sealed class McpStdioTouchedToolsE2ETests {

	private static readonly string[] TouchedToolNames = [
		ApplicationGetListTool.ApplicationGetListToolName,
		ApplicationGetInfoTool.ApplicationGetInfoToolName,
		ApplicationCreateTool.ApplicationCreateToolName,
		ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
		ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName,
		ApplicationSectionDeleteTool.ApplicationSectionDeleteToolName,
		ApplicationSectionGetListTool.ApplicationSectionGetListToolName,
		GetUserCultureTool.ToolName,
		PageUpdateTool.ToolName,
		PageSyncTool.ToolName,
		ComponentInfoTool.ToolName,
		BuildThemeTool.ToolName,
		LinkFromRepositoryTool.LinkFromRepositoryByEnvironmentToolName,
		LinkFromRepositoryTool.LinkFromRepositoryByEnvPackagePathToolName,
		LinkFromRepositoryTool.LinkFromRepositoryUnlockedToolName
	];

	[Test]
	[AllureName("The tools that accept credentials stay reachable without them")]
	[Description("The real mcp-server process offers every tool that learned to work with the credentials of a call, in tools/list or through clio-run.")]
	public async Task Stdio_ShouldExposeTouchedTool_WhenPassthroughUnused() {
		// Arrange
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(2));
		await using McpServerSession session = await McpServerSession.StartAsync(TestConfiguration.Load(), cts.Token);

		// Act
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cts.Token);

		// Assert
		reachableToolNames.Should().Contain(TouchedToolNames,
			because: "a client that names a registered environment calls them as before");
	}
}
