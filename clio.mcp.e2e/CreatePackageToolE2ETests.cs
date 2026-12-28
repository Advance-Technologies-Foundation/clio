using System.Text.Json;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the create-package MCP tool that need no Creatio environment: the tool is reachable
/// on the lazy surface, its args wrapper binds to a structured validation error, and an unknown outcome is written
/// as an explicit null.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("create-package")]
[Parallelizable(ParallelScope.Self)]
public sealed class CreatePackageToolE2ETests : McpContractFixtureBase {

	private const string ToolName = CreatePackageTool.CreatePackageToolName;

	[Test]
	[AllureTag(ToolName)]
	[AllureName("create-package is discoverable on the lazy surface")]
	[Description("Starts the real clio MCP server and verifies create-package is discoverable via the get-tool-contract compact index.")]
	public async Task CreatePackage_Should_Be_Discoverable_On_Lazy_Surface() {
		// Arrange
		await using ArrangeContext context = Arrange();

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: "create-package must be reachable on the lazy surface even though it is not resident in tools/list");
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("create-package binds the args wrapper and returns a structured validation failure")]
	[Description("Calls create-package through the real MCP server with only environment-name and verifies the structured failure names package-name and reports that nothing was created.")]
	public async Task CreatePackage_Should_Return_Structured_Validation_Failure_When_Name_Is_Missing() {
		// Arrange
		await using ArrangeContext context = Arrange();

		// Act
		CallToolResult callResult = await context.Session.CallDestructiveAsync(ToolName,
			new Dictionary<string, object?> { ["environment-name"] = "any-environment" },
			context.CancellationTokenSource.Token);
		CreatePackageResponse result = EntitySchemaStructuredResultParser.Extract<CreatePackageResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an argument mistake must surface as a structured in-tool failure, not an MCP protocol error");
		result.Success.Should().BeFalse(because: "a package cannot be created without a name");
		result.PackageCreated.Should().BeFalse(because: "nothing was sent to the environment");
		result.Error.Should().Contain("package-name", because: "the failure names the field the caller has to add");
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("create-package writes package-created=null when the outcome is unknown")]
	[Description("Calls create-package through the real MCP server against a stub that lists packages but answers neither the create request nor the lookup after it, and verifies the raw JSON carries package-created as an explicit null.")]
	public async Task CreatePackage_Should_Write_Explicit_Null_When_The_Outcome_Is_Unknown() {
		// Arrange
		const string environmentName = "create-package-unknown-outcome";
		// The stub answers 404 to everything but the login and SelectQuery, so the create and the lookup both fail.
		await using SelectQueryStubServer creatioStub = SelectQueryStubServer.Start("""{"rows":[],"success":true}""");
		string tempHome = ScratchDirectory.CreateUnderPhysicalTemp("clio-create-package-e2e");
		try {
			McpE2ESettings settings = TestConfiguration.Load();
			settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			IsolatedClioHome.Redirect(settings, tempHome);
			using TemporaryClioSettingsOverride settingsOverride = TemporaryClioSettingsOverride.ReplaceContent(
				$$"""
				{
				  "ActiveEnvironmentKey": "{{environmentName}}",
				  "Environments": {
				    "{{environmentName}}": {
				      "Uri": "{{creatioStub.ApplicationUri}}",
				      "Login": "Supervisor",
				      "Password": "Supervisor",
				      "IsNetCore": false
				    }
				  }
				}
				""",
				settings.ClioProcessPath,
				settings.ProcessEnvironmentVariables);
			using CancellationTokenSource cancellation = new(TimeSpan.FromMinutes(3));
			await using McpServerSession session = await McpServerSession.StartAsync(settings, cancellation.Token);

			// Act
			CallToolResult callResult = await session.CallDestructiveAsync(ToolName,
				new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = "UsrUnknownOutcome"
				},
				cancellation.Token);

			// Assert
			string text = callResult.Content.OfType<TextContentBlock>().Single().Text;
			using JsonDocument json = JsonDocument.Parse(text);
			json.RootElement.GetProperty("success").GetBoolean().Should().BeFalse(
				because: "nothing confirmed that the package was created");
			json.RootElement.TryGetProperty("package-created", out JsonElement created).Should().BeTrue(
				because: $"the caller tells the outcomes apart by this field, so it must not be dropped; got: {text}");
			created.ValueKind.Should().Be(JsonValueKind.Null,
				because: "neither the create request nor the lookup said whether the package exists");
			json.RootElement.GetProperty("error").GetString().Should().Contain("could not be checked",
				because: "the failure has to come from the unanswered lookup, not from an earlier step");
		}
		finally {
			ScratchDirectory.TryDelete(tempHome);
		}
	}
}
