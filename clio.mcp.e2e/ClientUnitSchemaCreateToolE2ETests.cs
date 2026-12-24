using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the create-client-unit-schema MCP tool. The test creates a disposable module in the sandbox
/// package (destructive opt-in) and deletes it afterwards.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("create-client-unit-schema")]
[NonParallelizable]
public sealed class ClientUnitSchemaCreateToolE2ETests : McpContractFixtureBase {
	[Test]
	[Description("A module created in the sandbox package returns its UId and checksum, reads back by that UId, and a second create with the same name is refused without changing the module.")]
	[AllureTag(ClientUnitSchemaCreateTool.ToolName)]
	[AllureTag(GetClientUnitSchemaTool.ToolName)]
	[AllureName("create-client-unit-schema reads the new module back by UId and refuses a duplicate name")]
	[AllureDescription("Creates a disposable client module in the sandbox package, reads it by the returned schemaUId with get-client-unit-schema, and then creates a module with the same name again. The second create returns success=false with an error that names the type, package and UId of the existing schema, and the module keeps its UId. The module is deleted afterwards.")]
	public async Task CreateClientUnitSchema_Should_ReadBackByUId_AndRefuseDuplicateName() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run destructive create-client-unit-schema MCP end-to-end tests.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(
			settings,
			"create-client-unit-schema MCP E2E requires McpE2E:Sandbox:EnvironmentName for destructive tests.");
		string packageName = string.IsNullOrWhiteSpace(settings.Sandbox.PackageName) ? "Custom" : settings.Sandbox.PackageName;
		string schemaName = $"UsrE2ECreate{Guid.NewGuid():N}".Substring(0, 30);
		using CancellationTokenSource cts = new(TimeSpan.FromMinutes(5));
		try {
			// Act
			ClientUnitSchemaCreateResponse created = EntitySchemaStructuredResultParser.Extract<ClientUnitSchemaCreateResponse>(
				await CallAsync(ClientUnitSchemaCreateTool.ToolName, environmentName, cts.Token,
					("schema-name", schemaName), ("package-name", packageName)));
			GetClientUnitSchemaResponse read = EntitySchemaStructuredResultParser.Extract<GetClientUnitSchemaResponse>(
				await CallAsync(GetClientUnitSchemaTool.ToolName, environmentName, cts.Token,
					("schema-uid", created.SchemaUId)));
			ClientUnitSchemaCreateResponse duplicate = EntitySchemaStructuredResultParser.Extract<ClientUnitSchemaCreateResponse>(
				await CallAsync(ClientUnitSchemaCreateTool.ToolName, environmentName, cts.Token,
					("schema-name", schemaName), ("package-name", packageName)));

			// Assert
			created.Success.Should().BeTrue(because: $"the sandbox package accepts a new module. Error: {created.Error}");
			created.SchemaUId.Should().NotBeNullOrWhiteSpace(because: "create returns the new module's UId");
			created.Checksum.Should().NotBeNullOrWhiteSpace(because: "create returns the checksum read back by UId");
			read.Success.Should().BeTrue(because: $"the module is readable by the UId create returned. Error: {read.Error}");
			read.SchemaUId.Should().Be(created.SchemaUId, because: "the read-back module is the one create saved");
			duplicate.Success.Should().BeFalse(because: "a second create with the same name is refused");
			duplicate.Error.Should().Contain($"ClientUnitSchemaManager schema '{schemaName}' in package '{packageName}'",
				because: "the refusal names the type, name and package of the schema that already exists");
			duplicate.Error.Should().Contain(created.SchemaUId, because: "the refusal names the UId of the schema that already exists");
		} finally {
			using CancellationTokenSource cleanupCts = new(TimeSpan.FromMinutes(2));
			await ClioCliCommandRunner.RunAsync(
				settings,
				["delete-schema", schemaName, "--remote", "-e", environmentName],
				cancellationToken: cleanupCts.Token);
		}
	}

	private async Task<CallToolResult> CallAsync(string toolName, string environmentName, CancellationToken token,
		params (string key, object? value)[] args) {
		Dictionary<string, object?> toolArgs = new() { ["environment-name"] = environmentName };
		foreach ((string key, object? value) in args) {
			toolArgs[key] = value;
		}
		return await Session.CallToolAsync(toolName, new Dictionary<string, object?> { ["args"] = toolArgs }, token);
	}
}
