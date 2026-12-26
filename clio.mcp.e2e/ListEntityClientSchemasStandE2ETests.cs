using System.Text.Json;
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
/// Sandbox-tier end-to-end test for the list-entity-client-schemas MCP tool: the display names of the record
/// types an entity has separate edit pages for. Nothing is written.
/// </summary>
/// <remarks>
/// The test reads <c>Activity</c>, because the CrtNUI package of every product registers its edit pages per
/// record type. It does not create an entity of its own: publishing a schema starts a global OData rebuild,
/// which automatic runs must not do. An entity without such pages fails the test, because a skip here would
/// again leave the display names unchecked.
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature(ListEntityClientSchemasTool.ToolName)]
[NonParallelizable]
public sealed class ListEntityClientSchemasStandE2ETests : McpContractFixtureBase {

	private const string TypedEntity = "Activity";
	private const string TypeLookup = "ActivityType";

	[Test]
	[Description("On a live site, every edit page registered for a record type of Activity carries the display name of that type, equal to the name of its ActivityType record (ENG-96553).")]
	[AllureTag(ListEntityClientSchemasTool.ToolName)]
	[AllureName("list-entity-client-schemas resolves the record type names of a typed entity")]
	[AllureDescription("Reads the ActivityType records with execute-esq, runs list-entity-client-schemas for Activity on the configured sandbox and verifies that it returns edit pages per record type and that each of them names its type column and carries the name of its ActivityType record.")]
	public async Task ListEntityClientSchemas_ShouldResolveTypeDisplayNames_WhenEntityHasPagesPerRecordType() {
		// Arrange
		string? environmentName = TestConfiguration.Load().Sandbox.EnvironmentName;
		if (string.IsNullOrWhiteSpace(environmentName)) {
			Assert.Ignore("Set McpE2E__Sandbox__EnvironmentName to a registered site to run the type display-name check.");
		}
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		Dictionary<Guid, string> typeNames = await AllureApi.Step("Arrange by reading the type names from the site",
			async () => await ReadTypeNamesAsync(context, environmentName!));

		// Act
		ListEntityClientSchemasResponse response = await AllureApi.Step("Act by invoking the tool for the typed entity",
			async () => await CallAsync<ListEntityClientSchemasResponse>(context, ListEntityClientSchemasTool.ToolName,
				new Dictionary<string, object?> {
					["entity-name"] = TypedEntity,
					["environment-name"] = environmentName
				}));
		List<MigrationEditPageInfo> typedPages = (response.EditPages ?? [])
			.Where(page => Guid.TryParse(page.TypeColumnValue, out _))
			.ToList();

		// Assert
		AllureApi.Step("Assert the entity resolves", () =>
			response.Success.Should().BeTrue(because: $"every product ships {TypedEntity}: {response.Error}"));
		AllureApi.Step("Assert the entity has edit pages per record type", () =>
			typedPages.Should().NotBeEmpty(
				because: $"CrtNUI registers {TypedEntity} edit pages per type, and without them this test checks nothing"));
		AllureApi.Step("Assert no display name is missing", () =>
			typedPages.Should().OnlyContain(page => !string.IsNullOrWhiteSpace(page.TypeColumnDisplayValue),
				because: "a page without the name of its type is the failure this test looks for"));
		AllureApi.Step("Assert every page carries the name of its type", () =>
			typedPages.Select(page => (page.TypeColumnValue, page.TypeColumnDisplayValue)).Should().Equal(
				typedPages.Select(page => (page.TypeColumnValue, typeNames.GetValueOrDefault(Guid.Parse(page.TypeColumnValue))!)),
				because: $"the display name is the name of the {TypeLookup} record the page is registered for"));
		AllureApi.Step("Assert every page names its type column", () =>
			typedPages.Should().OnlyContain(page => !string.IsNullOrWhiteSpace(page.TypeColumnUId),
				because: "a type value is readable only together with the column it belongs to"));
	}

	private static async Task<Dictionary<Guid, string>> ReadTypeNamesAsync(ArrangeContext context, string environmentName) {
		ExecuteEsqResponse response = await CallAsync<ExecuteEsqResponse>(context, ExecuteEsqTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = environmentName,
				["query"] = new Dictionary<string, object?> {
					["rootSchemaName"] = TypeLookup,
					["operationType"] = 0,
					["allColumns"] = false,
					["columns"] = new Dictionary<string, object?> {
						["items"] = new Dictionary<string, object?> {
							["Id"] = Column("Id"),
							["Name"] = Column("Name")
						}
					}
				}
			});
		response.Success.Should().BeTrue(because: $"the expected names come from {TypeLookup}: {response.Error}");
		Dictionary<Guid, string> names = response.Rows!.Value.EnumerateArray().ToDictionary(
			row => row.GetProperty("Id").GetGuid(),
			row => row.GetProperty("Name").GetString()!);
		names.Values.Should().NotContain(name => string.IsNullOrWhiteSpace(name),
			because: "an empty expected name would accept an unresolved display name");
		return names;
	}

	private static Dictionary<string, object?> Column(string path) => new() {
		["expression"] = new Dictionary<string, object?> {
			["expressionType"] = 0,
			["columnPath"] = path
		}
	};

	private static async Task<T> CallAsync<T>(ArrangeContext context, string toolName, Dictionary<string, object?> args) {
		CallToolResult callResult = await context.Session.CallToolAsync(
			toolName,
			new Dictionary<string, object?> { ["args"] = args },
			context.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(because: $"a well-formed {toolName} call returns a structured response");
		return EntitySchemaStructuredResultParser.Extract<T>(callResult);
	}
}
