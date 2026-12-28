using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Allure.Net.Commons;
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
/// End-to-end tests for the <c>page-parameters</c> argument of <c>update-page</c> and for bindings to the
/// <c>PageParameters</c> data source. The write case runs on a page the test creates and deletes itself.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(PageUpdateTool.ToolName)]
[NonParallelizable]
public sealed class PageParametersE2ETests : McpContractFixtureBase {
	private const string PackageName = "Custom";
	private const string PageParameters =
		"[{\"name\":\"UsrOwner\",\"type\":\"Lookup\",\"entitySchemaName\":\"Contact\",\"caption\":\"Owner\"}," +
		"{\"name\":\"UsrRemind\",\"type\":\"Boolean\",\"required\":true}]";
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("The served update-page contract exposes page-parameters as an optional argument.")]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureName("update-page contract exposes page-parameters")]
	[AllureDescription("Reads the update-page contract from the real clio MCP server and verifies that page-parameters is listed and is not required, so an ordinary page save does not have to pass it.")]
	public async Task Contract_Should_Expose_Optional_PageParameters() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await AllureApi.Step("Act: read the update-page contract", () =>
			CallAsync<ToolContractGetResponse>(context, ToolContractGetTool.ToolName,
				new Dictionary<string, object?> { ["tool-names"] = new[] { PageUpdateTool.ToolName } }));

		// Assert
		ToolContractDefinition update = response.Tools!.Single(tool => tool.Name == PageUpdateTool.ToolName);
		AllureApi.Step("Assert the contract lists page-parameters", () =>
			update.InputSchema.Properties.Select(property => property.Name).Should().Contain("page-parameters",
				because: "an agent must be able to discover how a page parameter is created"));
		AllureApi.Step("Assert page-parameters is optional", () =>
			update.InputSchema.Required.Should().NotContain("page-parameters",
				because: "an ordinary page save must not have to pass it"));
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("On a fresh page update-page adds two page parameters and saves attributes bound to them with validation on; get-page returns both, a repeated call changes nothing, and another type is refused.")]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureName("update-page creates page parameters that the page binds")]
	[AllureDescription("Creates a page on the sandbox, adds a Lookup and a Boolean page parameter together with attributes bound to them, reads the page back, repeats the call, asks for another type, and deletes the page.")]
	public async Task PageParameters_Should_Be_Created_Bound_And_ReadBack() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false - skipping the scenario, which creates and deletes a page.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			$"The page parameters E2E requires the configured sandbox environment '{settings.Sandbox.EnvironmentName}' to be set and reachable.");
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(10));
		string schemaName = "UsrE2ePageParams" + Guid.NewGuid().ToString("N")[..12];
		string directory = CreateFixtureDirectory("page-parameters");
		try {
			string body = await AllureApi.Step("Arrange: create a page and bind two parameters in its body", async () => {
				PageCreateResponse created = await CallAsync<PageCreateResponse>(context, PageCreateTool.ToolName,
					new Dictionary<string, object?> {
						["schema-name"] = schemaName,
						["template"] = "BlankPageTemplate",
						["package-name"] = PackageName,
						["environment-name"] = environmentName
					});
				created.Success.Should().BeTrue(because: $"the scenario needs a page of its own. Error: {created.Error}");
				PageGetResponse original = await GetPageAsync(context, schemaName, environmentName, directory);
				return BindParameters(await File.ReadAllTextAsync(original.Files.BodyFile));
			});

			// Act
			PageUpdateResponse added = await AllureApi.Step("Act: save the page with two new parameters", () =>
				UpdatePageAsync(context, schemaName, environmentName, directory, body, PageParameters));
			JsonArray parameters = await AllureApi.Step("Act: read the page back", async () => {
				PageGetResponse page = await GetPageAsync(context, schemaName, environmentName, directory);
				return JsonNode.Parse(await File.ReadAllTextAsync(page.Files.BundleFile))!["parameters"]!.AsArray();
			});
			PageUpdateResponse repeated = await AllureApi.Step("Act: repeat the same save", () =>
				UpdatePageAsync(context, schemaName, environmentName, directory, body, PageParameters));
			PageUpdateResponse refused = await AllureApi.Step("Act: ask for another type of a stored parameter", () =>
				UpdatePageAsync(context, schemaName, environmentName, directory, body,
					"[{\"name\":\"UsrRemind\",\"type\":\"Text\"}]"));

			// Assert
			AllureApi.Step("Assert the save succeeds", () => added.Success.Should().BeTrue(
				because: $"PageParameters needs no declaration in the body. Error: {added.Error}"));
			AllureApi.Step("Assert the response names both added parameters", () =>
				added.AddedPageParameters.Should().Equal(["UsrOwner", "UsrRemind"], because: "the page had no parameters"));
			AllureApi.Step("Assert the stand stored both parameters", () =>
				parameters.Select(parameter => parameter!["name"]!.GetValue<string>()).Should().Contain(["UsrOwner", "UsrRemind"],
					because: "the stand stored the parameters, not only accepted them"));
			AllureApi.Step("Assert the repeated save succeeds", () => repeated.Success.Should().BeTrue(
				because: $"a retried call must be safe. Error: {repeated.Error}"));
			AllureApi.Step("Assert the repeated save adds nothing", () => repeated.AddedPageParameters.Should().BeNull(
				because: "the page already has both parameters"));
			AllureApi.Step("Assert the repeated save updates nothing", () => repeated.UpdatedPageParameters.Should().BeNull(
				because: "the stored values equal the requested ones"));
			AllureApi.Step("Assert another type is refused", () => refused.Success.Should().BeFalse(
				because: "a process step that shows the page would lose its mapped value"));
			AllureApi.Step("Assert the refusal names its reason", () => refused.Error.Should().Contain("another type or object",
				because: "the caller must learn what to change"));
		} finally {
			await DeletePageAsync(settings, schemaName, environmentName);
		}
	}

	private static string BindParameters(string body) {
		const string attributes = "[{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{" +
			"\"UsrOwnerAttribute\":{\"modelConfig\":{\"path\":\"PageParameters.UsrOwner\"}}," +
			"\"UsrRemindAttribute\":{\"modelConfig\":{\"path\":\"PageParameters.UsrRemind\"}}}}]";
		string bound = Regex.Replace(body,
			@"/\*\*SCHEMA_VIEW_MODEL_CONFIG_DIFF\*/[\s\S]*?/\*\*SCHEMA_VIEW_MODEL_CONFIG_DIFF\*/",
			"/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/" + attributes + "/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/",
			RegexOptions.None, RegexTimeout);
		bound.Should().NotBe(body, because: "the arranged body must bind the parameters");
		return bound;
	}

	private static Task<PageUpdateResponse> UpdatePageAsync(ArrangeContext context, string schemaName,
		string environmentName, string directory, string body, string pageParameters) =>
		CallAsync<PageUpdateResponse>(context, PageUpdateTool.ToolName, new Dictionary<string, object?> {
			["schema-name"] = schemaName,
			["body"] = body,
			["page-parameters"] = pageParameters,
			["environment-name"] = environmentName,
			["output-directory"] = directory
		});

	private static async Task<PageGetResponse> GetPageAsync(
		ArrangeContext context, string schemaName, string environmentName, string directory) {
		PageGetResponse page = await CallAsync<PageGetResponse>(context, PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["schema-name"] = schemaName,
				["environment-name"] = environmentName,
				["output-directory"] = directory
			});
		page.Success.Should().BeTrue(because: $"get-page is the readback source. Error: {page.Error}");
		return page;
	}

	private static async Task<T> CallAsync<T>(ArrangeContext context, string toolName, Dictionary<string, object?> args) {
		CallToolResult result = await context.Session.CallToolAsync(toolName,
			new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<T>(result);
	}

	private static async Task DeletePageAsync(McpE2ESettings settings, string schemaName, string environmentName) {
		using CancellationTokenSource cleanupCts = new(TimeSpan.FromMinutes(2));
		try {
			ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(settings,
				["delete-schema", schemaName, "--remote", "-e", environmentName], cancellationToken: cleanupCts.Token);
			if (result.ExitCode != 0) {
				TestContext.Out.WriteLine(
					$"Cleanup: delete-schema {schemaName} exited with {result.ExitCode}; the page stays on the stand. {result.StandardError}");
			}
		} catch (OperationCanceledException) {
			TestContext.Out.WriteLine($"Cleanup: delete-schema {schemaName} timed out; the page stays on the stand.");
		}
	}
}
