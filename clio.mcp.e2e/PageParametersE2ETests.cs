using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
	public async Task Contract_Should_Expose_Optional_PageParameters() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await CallAsync<ToolContractGetResponse>(context, ToolContractGetTool.ToolName,
			new Dictionary<string, object?> { ["tool-names"] = new[] { PageUpdateTool.ToolName } });

		// Assert
		ToolContractDefinition update = response.Tools!.Single(tool => tool.Name == PageUpdateTool.ToolName);
		update.InputSchema.Properties.Select(property => property.Name).Should().Contain("page-parameters",
			because: "an agent must be able to discover how a page parameter is created");
		update.InputSchema.Required.Should().NotContain("page-parameters",
			because: "an ordinary page save must not have to pass it");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("On a fresh page update-page adds two page parameters and saves attributes bound to them with validation on; get-page returns both, a repeated call changes nothing, and another type is refused.")]
	[AllureTag(PageUpdateTool.ToolName)]
	[AllureName("update-page creates page parameters that the page binds")]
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
			PageCreateResponse created = await CallAsync<PageCreateResponse>(context, PageCreateTool.ToolName,
				new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["template"] = "BlankPageTemplate",
					["package-name"] = PackageName,
					["environment-name"] = environmentName
				});
			created.Success.Should().BeTrue(because: $"the scenario needs a page of its own. Error: {created.Error}");
			PageGetResponse original = await GetPageAsync(context, schemaName, environmentName, directory);
			string body = BindParameters(await File.ReadAllTextAsync(original.Files.BodyFile));

			// Act
			PageUpdateResponse added = await UpdatePageAsync(context, schemaName, environmentName, directory, body, PageParameters);
			PageGetResponse page = await GetPageAsync(context, schemaName, environmentName, directory);
			JsonArray parameters = JsonNode.Parse(await File.ReadAllTextAsync(page.Files.BundleFile))!["parameters"]!.AsArray();
			PageUpdateResponse repeated = await UpdatePageAsync(context, schemaName, environmentName, directory, body, PageParameters);
			PageUpdateResponse refused = await UpdatePageAsync(context, schemaName, environmentName, directory, body,
				"[{\"name\":\"UsrRemind\",\"type\":\"Text\"}]");

			// Assert
			added.Success.Should().BeTrue(because: $"PageParameters needs no declaration in the body. Error: {added.Error}");
			added.AddedPageParameters.Should().Equal(["UsrOwner", "UsrRemind"], because: "the page had no parameters");
			parameters.Select(parameter => parameter!["name"]!.GetValue<string>()).Should().Contain(["UsrOwner", "UsrRemind"],
				because: "the stand stored the parameters, not only accepted them");
			repeated.Success.Should().BeTrue(because: $"a retried call must be safe. Error: {repeated.Error}");
			repeated.AddedPageParameters.Should().BeNull(because: "the page already has both parameters");
			repeated.UpdatedPageParameters.Should().BeNull(because: "the stored values equal the requested ones");
			refused.Success.Should().BeFalse(because: "a process step that shows the page would lose its mapped value");
			refused.Error.Should().Contain("another type or object", because: "the refusal names its reason");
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
