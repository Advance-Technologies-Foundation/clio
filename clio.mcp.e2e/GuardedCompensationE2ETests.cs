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
/// End-to-end tests for the guarded compensation operations of ENG-108459: the checksum-guarded
/// <c>remove-resources</c> argument of <c>update-page</c>, and the identity- and checksum-guarded
/// <c>delete-schema</c>. The write case runs on a page the test creates and deletes itself, never on the seeded
/// page, whose checksum other fixtures rely on.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature(DeleteSchemaTool.DeleteSchemaToolName)]
[NonParallelizable]
public sealed class GuardedCompensationE2ETests : McpContractFixtureBase {
	private const string PackageName = "Custom";
	private const string AddedKey = "UsrE2eCompensation_caption";
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

	[Category("McpE2E.NoEnvironment")]
	[Test]
	[Description("The served contracts expose the guard arguments: schema-uid, package-name and checksum on delete-schema, and remove-resources on update-page; none of them is required.")]
	[AllureTag(DeleteSchemaTool.DeleteSchemaToolName)]
	[AllureName("delete-schema and update-page contracts expose the compensation guards")]
	public async Task Contracts_Should_Expose_Optional_Guard_Arguments() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult result = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["tool-names"] = new[] { DeleteSchemaTool.DeleteSchemaToolName, PageUpdateTool.ToolName }
				}
			},
			context.CancellationTokenSource.Token);
		ToolContractGetResponse response = EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(result);

		// Assert
		ToolContractDefinition delete = response.Tools!.Single(tool => tool.Name == DeleteSchemaTool.DeleteSchemaToolName);
		delete.InputSchema.Properties.Select(property => property.Name).Should()
			.Contain(["schema-uid", "package-name", "checksum"],
				because: "a compensating delete must be able to name the exact layer and its checksum");
		delete.InputSchema.Required.Should().NotContain(["schema-uid", "package-name", "checksum"],
			because: "an unguarded delete by name must keep working unchanged (AC3)");
		ToolContractDefinition update = response.Tools!.Single(tool => tool.Name == PageUpdateTool.ToolName);
		update.InputSchema.Properties.Select(property => property.Name).Should().Contain("remove-resources",
			because: "an agent must be able to undo resource registrations it added");
		update.InputSchema.Required.Should().NotContain("remove-resources",
			because: "an ordinary page save must not have to pass it (AC3)");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("On a fresh page: a resource key added by update-page is removed again by a checksum-guarded remove-resources and get-page no longer shows it (AC2); delete-schema with a stale checksum or another UId is refused and deletes nothing, and with the current UId, package and checksum deletes the page (AC1).")]
	[AllureTag(DeleteSchemaTool.DeleteSchemaToolName)]
	[AllureName("guarded compensation removes a page resource and deletes the page only while unchanged")]
	public async Task Compensation_Should_Remove_Resource_And_Delete_Page_Only_With_Matching_Guards() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("AllowDestructiveMcpTests is false — skipping the compensation scenario, which creates and deletes a page.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(
			settings,
			$"The compensation E2E requires the configured sandbox environment '{settings.Sandbox.EnvironmentName}' to be set and reachable.");
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(10));
		string schemaName = "UsrE2eCompensate" + Guid.NewGuid().ToString("N")[..12];
		string directory = CreateFixtureDirectory("guarded-compensation");
		bool deleted = false;
		try {
			string originalBody = await ArrangePageWithAddedKeyAsync(context, schemaName, environmentName, directory);
			PageGetResponse beforeRemoval = await GetPageAsync(context, schemaName, environmentName, directory);
			string checksum = beforeRemoval.Editable.Checksum;
			checksum.Should().NotBeNullOrWhiteSpace(because: "the removal is guarded by the page checksum");

			// Act + Assert: remove the added key while restoring the original body
			PageUpdateResponse removal = await UpdatePageAsync(context, new Dictionary<string, object?> {
				["schema-name"] = schemaName,
				["body"] = originalBody,
				["remove-resources"] = $"[\"{AddedKey}\"]",
				["checksum"] = checksum,
				["environment-name"] = environmentName,
				["output-directory"] = directory
			});
			AllureApi.Step("remove-resources removes the added key", () => {
				removal.Success.Should().BeTrue(because: $"the checksum is current. Error: {removal.Error}");
				removal.RemovedResourceKeys.Should().Equal([AddedKey],
					because: "the response must name the registration it removed");
			});
			JsonObject strings = await ReadResourceStringsAsync(context, schemaName, environmentName, directory);
			AllureApi.Step("get-page no longer shows the removed key (AC2)", () => {
				strings.Should().NotContainKey(AddedKey, because: "the registration was removed from the page schema");
			});

			// Act + Assert: guarded delete-schema
			PageGetResponse current = await GetPageAsync(context, schemaName, environmentName, directory);
			string schemaUId = current.Editable.EditableSchemaUId;
			string currentChecksum = current.Editable.Checksum;
			CommandExecutionEnvelope stale = await DeleteSchemaAsync(context, schemaName, environmentName,
				schemaUId, PackageName, "stale-" + currentChecksum);
			CommandExecutionEnvelope otherUId = await DeleteSchemaAsync(context, schemaName, environmentName,
				Guid.NewGuid().ToString(), null, currentChecksum);
			PageGetResponse afterRefusals = await GetPageAsync(context, schemaName, environmentName, directory);
			AllureApi.Step("A stale checksum and another UId are refused and delete nothing (AC1)", () => {
				stale.ExitCode.Should().NotBe(0, because: "the checksum does not match the stored one");
				OutputText(stale).Should().Contain("conflict: checksum-mismatch", because: "the refusal names its reason");
				otherUId.ExitCode.Should().NotBe(0, because: "no layer of the page has that UId");
				OutputText(otherUId).Should().Contain("conflict: schema-uid-mismatch", because: "the refusal names its reason");
				afterRefusals.Success.Should().BeTrue(because: "a refused delete leaves the page in place");
				afterRefusals.Editable.Checksum.Should().Be(currentChecksum, because: "a refused delete changes nothing");
			});
			CommandExecutionEnvelope accepted = await DeleteSchemaAsync(context, schemaName, environmentName,
				schemaUId, PackageName, currentChecksum);
			deleted = accepted.ExitCode == 0;
			AllureApi.Step("Matching UId, package and checksum delete the page", () => {
				accepted.ExitCode.Should().Be(0, because: $"every precondition matches. Output: {OutputText(accepted)}");
			});
		} finally {
			if (!deleted) {
				await DeletePageAsync(settings, schemaName, environmentName);
			}
		}
	}

	private static string OutputText(CommandExecutionEnvelope envelope) =>
		string.Join(Environment.NewLine, (envelope.Output ?? []).Select(message => message.Value));

	private static async Task<CommandExecutionEnvelope> DeleteSchemaAsync(ArrangeContext context, string schemaName,
		string environmentName, string? schemaUId, string? packageName, string? checksum) {
		Dictionary<string, object?> args = new() {
			["schema-name"] = schemaName,
			["environment-name"] = environmentName,
			["remote"] = true
		};
		if (schemaUId is not null) {
			args["schema-uid"] = schemaUId;
		}
		if (packageName is not null) {
			args["package-name"] = packageName;
		}
		if (checksum is not null) {
			args["checksum"] = checksum;
		}
		// A destructive tool that is not advertised is only reachable through the clio-run executor.
		return McpCommandExecutionParser.Extract(await context.Session.CallDestructiveAsync(
			DeleteSchemaTool.DeleteSchemaToolName, args, context.CancellationTokenSource.Token));
	}

	private static async Task<PageUpdateResponse> UpdatePageAsync(ArrangeContext context,
		Dictionary<string, object?> args) {
		CallToolResult result = await context.Session.CallToolAsync(PageUpdateTool.ToolName,
			new Dictionary<string, object?> { ["args"] = args }, context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(result);
	}

	private static async Task<PageGetResponse> GetPageAsync(
		ArrangeContext context, string schemaName, string environmentName, string directory) {
		CallToolResult result = await context.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["environment-name"] = environmentName,
					["output-directory"] = directory
				}
			},
			context.CancellationTokenSource.Token);
		result.IsError.Should().NotBeTrue(because: "get-page must return a structured payload");
		return EntitySchemaStructuredResultParser.Extract<PageGetResponse>(result);
	}

	// get-page writes the merged bundle to disk; its resource strings live under resources.strings.
	private static async Task<JsonObject> ReadResourceStringsAsync(
		ArrangeContext context, string schemaName, string environmentName, string directory) {
		PageGetResponse page = await GetPageAsync(context, schemaName, environmentName, directory);
		page.Success.Should().BeTrue(because: $"get-page is the readback source. Error: {page.Error}");
		JsonNode bundle = JsonNode.Parse(await File.ReadAllTextAsync(page.Files.BundleFile))!;
		JsonObject? strings = bundle["resources"]?["strings"]?.AsObject();
		strings.Should().NotBeNull(because: "the bundle must carry resources.strings for the readback to mean anything");
		return strings!;
	}

	/// <summary>Creates the page, adds a label that uses <see cref="AddedKey"/>, and returns the original body.</summary>
	private static async Task<string> ArrangePageWithAddedKeyAsync(
		ArrangeContext context, string schemaName, string environmentName, string directory) {
		return await AllureApi.Step("Arrange: create a fresh page and add one own resource key", async () => {
			CallToolResult created = await context.Session.CallToolAsync(PageCreateTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = schemaName,
						["template"] = "BlankPageTemplate",
						["package-name"] = PackageName,
						["environment-name"] = environmentName
					}
				}, context.CancellationTokenSource.Token);
			PageCreateResponse createResponse = EntitySchemaStructuredResultParser.Extract<PageCreateResponse>(created);
			createResponse.Success.Should().BeTrue(
				because: $"a fresh page isolates this test from other fixtures. Error: {createResponse.Error}");
			PageGetResponse original = await GetPageAsync(context, schemaName, environmentName, directory);
			original.Success.Should().BeTrue(because: $"the new page must be readable. Error: {original.Error}");
			string originalBody = await File.ReadAllTextAsync(original.Files.BodyFile);
			string labelDiff = "[{\"operation\":\"insert\",\"name\":\"UsrE2eCompensationLabel\",\"parentName\":\"MainContainer\"," +
				"\"propertyName\":\"items\",\"index\":0,\"values\":{\"type\":\"crt.Label\"," +
				"\"caption\":\"#ResourceString(" + AddedKey + ")#\"}}]";
			string body = Regex.Replace(originalBody,
				@"/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/[\s\S]*?/\*\*SCHEMA_VIEW_CONFIG_DIFF\*/",
				"/**SCHEMA_VIEW_CONFIG_DIFF*/" + labelDiff + "/**SCHEMA_VIEW_CONFIG_DIFF*/",
				RegexOptions.None, RegexTimeout);
			body.Should().NotBe(originalBody, because: "the arrange body must add the label that uses the key");
			PageUpdateResponse added = await UpdatePageAsync(context, new Dictionary<string, object?> {
				["schema-name"] = schemaName,
				["body"] = body,
				["resources"] = $"{{\"{AddedKey}\":\"Compensation label\"}}",
				["environment-name"] = environmentName,
				["output-directory"] = directory
			});
			added.Success.Should().BeTrue(because: $"update-page must register the key the test removes. Error: {added.Error}");
			JsonObject strings = await ReadResourceStringsAsync(context, schemaName, environmentName, directory);
			strings.Should().ContainKey(AddedKey, because: "the key must be registered before its removal can be proved");
			return originalBody;
		});
	}

	private static async Task DeletePageAsync(McpE2ESettings settings, string schemaName, string environmentName) {
		using CancellationTokenSource cleanupCts = new(TimeSpan.FromMinutes(2));
		try {
			ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(
				settings,
				["delete-schema", schemaName, "--remote", "-e", environmentName],
				cancellationToken: cleanupCts.Token);
			if (result.ExitCode != 0) {
				TestContext.Out.WriteLine(
					$"Cleanup: delete-schema {schemaName} exited with {result.ExitCode}; the page stays on the stand. {result.StandardError}");
			}
		} catch (OperationCanceledException) {
			TestContext.Out.WriteLine($"Cleanup: delete-schema {schemaName} timed out; the page stays on the stand.");
		}
	}
}
