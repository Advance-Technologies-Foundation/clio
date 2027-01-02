using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.MobilePageConverter;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Common;
using Clio.Common.Telemetry;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class ToolContractGetToolTests {

	[TestCase(ApplicationCreateTool.ApplicationCreateToolName)]
	[TestCase(ApplicationSectionCreateTool.ApplicationSectionCreateToolName)]
	[TestCase(ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName)]
	[Category("Unit")]
	[Description("Tells agents in the curated contracts of the menu-changing tools that only clio's session is cleared and that next-step carries the in-tab call for a stale browser tab.")]
	public void MenuChangingToolContracts_ShouldAnnounceNextStepForStaleBrowserTabs(string toolName) {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Description.Should().Contain("clio's own Creatio session",
			because: "the agent must know which session the tool refreshes");
		contract.Description.Should().Contain("websocket",
			because: "the agent must know why an open browser tab can keep the old menu");
		contract.Description.Should().Contain("Never clear Redis",
			because: "clearing Redis logs out every user and is not the fix for a stale menu");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(["warnings", "next-step"],
			because: "both fields are returned by the tool and the curated contract is the only one agents read");
	}

	[Test]
	[Category("Unit")]
	[Description("Tells agents in the curated push-workspace contract that a newly pushed package comes out locked and points them to create-package.")]
	public void PushWorkspaceContract_ShouldWarnThatNewPackagesComeOutLocked() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result =
			tool.GetToolContracts(new ToolContractGetArgs([PushWorkspaceTool.PushWorkspaceToolName]));

		// Assert
		string description = result.Tools!.Single().Description;
		description.Should().Contain("InstallType 1", because: "the agent must know the package will not be editable");
		description.Should().Contain("create-package", because: "the agent needs the tool that creates an editable package");
	}

	[Test]
	[Category("Unit")]
	[Description("Issue #1749: the curated push-workspace contract tells agents that a Schemas/Data folder without descriptor.json fails the push before anything is installed, and what to do about it.")]
	public void PushWorkspaceContract_ShouldDescribeTheDescriptorPreflight() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result =
			tool.GetToolContracts(new ToolContractGetArgs([PushWorkspaceTool.PushWorkspaceToolName]));

		// Assert
		string description = result.Tools!.Single().Description;
		description.Should().Contain("descriptor.json", because: "the agent must learn which folders fail the push");
		description.Should().Contain("installs nothing", because: "the agent must know the environment was not changed");
		description.Should().Contain("only Localization files, delete the folder",
			because: "the agent needs the remedy for a leftover rather than a retry of the same push");
		description.Should().Contain("restore its descriptor.json and do not delete it",
			because: "deleting a folder that still holds the element can remove the element from the environment");
	}

	[Test]
	[Category("Unit")]
	[Description("The find-entity-schema contract says that a missing title is absent and that a title equal to the schema name proves nothing.")]
	public void FindEntitySchemaContract_ShouldExplainTitle_WhenRequested() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result =
			tool.GetToolContracts(new ToolContractGetArgs([FindEntitySchemaTool.FindEntitySchemaToolName]));

		// Assert
		string description = result.Tools!.Single().OutputContract.Fields.Single(field => field.Name == "title").Description;
		description.Should().Contain("Absent when the site stores none",
			because: "the agent must not read a missing field as an error");
		description.Should().Contain("does not prove that someone set it",
			because: "the platform can store the schema name as the title");
	}

	[Test]
	[Category("Unit")]
	[Description("The curated push-workspace contract tells agents that a backup Creatio does not confirm fails the push, and that skip-backup is only for a backup Creatio refuses.")]
	public void PushWorkspaceContract_ShouldDescribeTheUnconfirmedBackupAndWhenToSkipIt() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result =
			tool.GetToolContracts(new ToolContractGetArgs([PushWorkspaceTool.PushWorkspaceToolName]));

		// Assert
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Description.Should().Contain("does not confirm the backup before it",
			because: "the agent must learn that an unconfirmed backup fails the push with exit code 1");
		contract.InputSchema.Properties.Single(field => field.Name == "skip-backup").Description
			.Should().Contain("only when Creatio refuses the backup",
				because: "the agent should not skip the backup by default");
	}

	[Test]
	[Category("Unit")]
	[Description("Publishes a curated place-section-in-workplace contract whose required fields match the tool and which carries the confirm-with-the-user and re-login duties.")]
	public void PlaceSectionInWorkplaceContract_ShouldCarryRequiredFieldsAndDuties() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result =
			tool.GetToolContracts(new ToolContractGetArgs([PlaceSectionInWorkplaceTool.ToolName]));

		// Assert
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().Equal(["environment-name", "section-code"],
			because: "the contract must list exactly the arguments the tool refuses to run without");
		contract.Description.Should().Contain("Confirm the target workplace and the roles with the user",
			because: "a grant changes who sees data, so the agent must ask first");
		contract.Description.Should().Contain("log out and back in",
			because: "navigation lists are cached per session");
		contract.Description.Should().Contain("never deletes",
			because: "the agent must know the tool cannot remove a placement or grant");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(["writes-started", "written"],
			because: "a failure after the first write must be distinguishable from one that changed nothing");
		contract.InputSchema.Properties.Single(field => field.Name == "workplace-type").Description
			.Should().Contain("never changed", because: "the agent must know an existing workplace is not retyped");
		contract.Description.Should().Contain("refused before any write unless its SysAdminUnit row is bound in package-name or a package it depends on",
			because: "the agent must know a role it cannot bind is refused, not half-granted");
		contract.Description.Should().Contain("add-package-dependency",
			because: "the agent must know the fix for a role a non-dependency package binds");
		contract.InputSchema.Properties.Single(field => field.Name == "roles").Description
			.Should().Contain("refused before any write", because: "the roles field states its own precondition");
	}

	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

	[Test, Category("Unit")]
	[Description("Batch discovery explains nested typed values and prefers the canonical executor for writes.")]
	public void BatchContract_ShouldDescribeOperations_AndPreferCanonicalExecutor() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([DataServiceBatchTool.ToolName])).Tools!.Single();
		// Assert
		contract.PreferredFlow.Tools.Should().Equal([ClioRunTool.ToolName, DataServiceBatchTool.ToolName],
			because: "write callers should not be directed to a deprecated alias");
		string description = contract.InputSchema.Properties.Single(field => field.Name == "operations").Description;
		foreach (string field in new[] { "operation:", "schema-name:", "record-id:", "values:", "data-value-type:", "value:" }) {
			description.Should().Contain(field, because: "a caller must be able to construct nested operations from discovery alone");
		}
	}

	[TestCase(null)]
	[TestCase("full")]
	[Category("Unit")]
	[Description("The batch contract carries one operation's schema: it takes no other keys, its values stay open to any column name, and values is not required because a delete has none.")]
	public void BatchContract_ShouldPublishTheClosedSchemaOfAnOperation(string detail) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([DataServiceBatchTool.ToolName], detail)).Tools!.Single();
		// Assert
		JsonElement operation = contract.InputSchema.Properties.Single(field => field.Name == "operations").Items!.Value;
		operation.GetProperty("additionalProperties").ValueKind.Should().Be(JsonValueKind.False, because: "clio refuses any other key");
		operation.GetProperty("properties").EnumerateObject().Select(property => property.Name).Should()
			.Equal(["operation", "schema-name", "record-id", "values"], because: "these are the keys an operation takes, and the overflow bag is not one of them");
		operation.GetProperty("required").EnumerateArray().Select(name => name.GetString()).Should()
			.Equal(["operation", "schema-name", "record-id"], because: "a delete is sent without values");
		JsonElement column = operation.GetProperty("properties").GetProperty("values").GetProperty("additionalProperties");
		column.ValueKind.Should().Be(JsonValueKind.Object, because: "a column may have any name");
		column.GetProperty("additionalProperties").ValueKind.Should().Be(JsonValueKind.False, because: "a typed value takes no other key");
	}

	[Test]
	[Category("Unit")]
	[Description("An array field whose items clio does not close has no items in its contract, so a caller holding a call to the contract never refuses a key clio ignores.")]
	public void Contracts_ShouldPublishItems_OnlyForAnItemWhoseUnknownKeysAreRefused() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		// Act
		string[] names = tool.GetToolContracts(new ToolContractGetArgs(null, "index-entries")).Index!.Select(entry => entry.Name).ToArray();
		string[] withItems = tool.GetToolContracts(new ToolContractGetArgs(names, "full")).Tools!
			.SelectMany(contract => contract.InputSchema.Properties.Where(field => field.Items is not null)
				.Select(field => $"{contract.Name}.{field.Name}")).ToArray();
		// Assert
		withItems.Should().Equal([$"{DataServiceBatchTool.ToolName}.operations"], because: "it is the only item record marked with RefusesUnknownKeys");
	}

	[Test]
	[Category("Unit")]
	[Description("No emitted tool schema refuses unknown keys that clio would accept, so a strict caller refuses nothing clio accepts elsewhere.")]
	public void EmittedSchemas_ShouldCloseOnlyTheRecordsMarkedAsRefusingUnknownKeys() {
		// Arrange
		IMcpToolInvokerRegistry registry = BuildInvokerRegistry();
		static int Closed(JsonElement node) => node.ValueKind switch {
			JsonValueKind.Object => node.EnumerateObject().Sum(member =>
				(member.Name == "additionalProperties" && member.Value.ValueKind == JsonValueKind.False ? 1 : 0) + Closed(member.Value)),
			JsonValueKind.Array => node.EnumerateArray().Sum(Closed),
			_ => 0
		};
		// Act
		Dictionary<string, int> closed = registry.ToolNames
			.Select(name => (Name: name, Count: registry.TryGetTool(name, out McpServerTool found) ? Closed(found.ProtocolTool.InputSchema) : 0))
			.Where(item => item.Count > 0)
			.ToDictionary(item => item.Name, item => item.Count);
		// Assert
		// merge-creatio-artifact binds with JsonUnmappedMemberHandling.Disallow, so the serializer refuses its unknown keys.
		closed.Should().Equal(new Dictionary<string, int> { [DataServiceBatchTool.ToolName] = 2, ["merge-creatio-artifact"] = 1 },
			because: "only a record whose unknown keys clio refuses is closed; every other object stays open as clio binds it");
	}

	[Test]
	[Category("Unit")]
	[Description("A record marked as refusing unknown keys collects them; without the bag they would be dropped while the schema says they are refused.")]
	public void RefusesUnknownKeys_ShouldMarkOnlyRecordsThatCollectThem() {
		// Arrange
		Type[] marked = typeof(RefusesUnknownKeysAttribute).Assembly.GetTypes()
			.Where(type => type.IsDefined(typeof(RefusesUnknownKeysAttribute), inherit: false)).ToArray();
		// Act
		Type[] withoutBag = marked.Where(type => !type.GetProperties()
			.Any(property => property.IsDefined(typeof(JsonExtensionDataAttribute), inherit: false))).ToArray();
		// Assert
		marked.Should().Contain(typeof(DataServiceBatchOperation), because: "the batch refuses unknown operation keys");
		withoutBag.Should().BeEmpty(because: "the mark states what clio does, and clio cannot refuse a key it never saw");
	}


	[Test]
	[Category("Unit")]
	[TestCase(CreateDataBindingTool.CreateDataBindingToolName)]
	[TestCase(AddDataBindingRowTool.AddDataBindingRowToolName)]
	[TestCase(RemoveDataBindingRowTool.RemoveDataBindingRowToolName)]
	[Description("Local binding contracts consistently describe and illustrate the workspace root rather than a package directory.")]
	public void GetToolContracts_ShouldIdentifyWorkspaceRoot_WhenLocalBindingIsRequested(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();

		// Assert
		contract.InputSchema.Properties.Single(field => field.Name == "workspace-path").Description.Should()
			.Contain(".clio/workspaceSettings.json", because: "callers need the marker that identifies the root")
			.And.Contain("packages/<package-name>", because: "the package path is resolved beneath the root")
			.And.Contain("not the package directory", because: "the reported ambiguity must be removed");
		contract.Examples.Should().NotBeEmpty(because: "binding callers need a working example");
		contract.Examples.Should().OnlyContain(example => Equals(example.Arguments["workspace-path"], "<workspace-root>"),
			because: "every local binding example must use the same unambiguous root placeholder");
	}

	[Test]
	[Category("Unit")]
	[TestCase("set-sys-setting")]
	[TestCase("SET-SYS-SETTING")]
	[Description("A set-system-setting miss ranks the registered update tool before read/create lexical matches.")]
	public void GetToolContracts_ShouldSuggestUpdateFirst_WhenSetVerbIsRequested(string requestedName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([requestedName]));

		// Assert
		result.Success.Should().BeFalse(because: "suggesting a tool must not turn a miss into a successful lookup");
		result.Error!.Suggestions!.First().Should().Be(SysSettingUpdateTool.UpdateSysSettingToolName,
			because: "the exact subject with synonymous update intent should precede a read tool");
		result.Error.Suggestions.Should().NotContain(requestedName.ToLowerInvariant(),
			because: "an unknown name must never suggest itself");
	}

	[Test]
	[Category("Unit")]
	[TestCase(false)]
	[TestCase(true)]
	[Description("Retains valid contracts regardless of where unknown names occur in a batch and deduplicates names.")]
	public void GetToolContracts_ShouldRetainResolvedContracts_WhenBatchContainsUnknownNames(bool unknownFirst) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string known = SysSettingUpdateTool.UpdateSysSettingToolName;
		string[] names = unknownFirst
			? ["update-pgae", known, "missing-tool-two", " UPDATE-PGAE ", known.ToUpperInvariant()]
			: [known, "update-pgae", "missing-tool-two", " UPDATE-PGAE ", known.ToUpperInvariant()];

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(names));

		// Assert
		result.Success.Should().BeTrue(because: "a resolved contract makes a mixed lookup useful");
		result.Tools!.Select(item => item.Name).Should().Equal([known],
			because: "unknown guesses must not discard valid contracts or introduce duplicates");
		result.Error.Should().BeNull(because: "individual misses belong in not-found for a partial success");
		result.NotFound!.Select(item => item.Name).Should().Equal(["update-pgae", "missing-tool-two"],
			because: "each distinct miss must be reported in request order");
		result.NotFound[0].Error.Suggestions.Should().Contain(PageUpdateTool.ToolName,
			because: "suggestions must correspond to the individual miss");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns every unresolved name while preserving the original top-level error when all names miss.")]
	public void GetToolContracts_ShouldReturnAllMisses_WhenNoNamesResolve() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(["update-pgae", "missing-tool-two"]));

		// Assert
		result.Success.Should().BeFalse(because: "no requested contract resolved");
		result.Tools.Should().BeNull(because: "the existing all-miss contract has no tools payload");
		result.NotFound.Should().HaveCount(2, because: "both misses need independent diagnostics");
		result.Error.Should().Be(result.NotFound![0].Error,
			because: "existing clients must retain the first tool-not-found error");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects malformed names before resolving any contracts, even in a mixed batch.")]
	public void GetToolContracts_ShouldRejectWholeRequest_WhenBatchContainsBlankName() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName, " "]));

		// Assert
		result.Success.Should().BeFalse(because: "blank names remain invalid input rather than lookup misses");
		result.Tools.Should().BeNull(because: "input validation must precede lookup");
		result.NotFound.Should().BeNull(because: "invalid input must not be reported as an unknown tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Omits the additive not-found field from successful responses without misses.")]
	public void GetToolContracts_ShouldOmitNotFound_WhenAllNamesResolve() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		string json = JsonSerializer.Serialize(tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName])));
		using JsonDocument document = JsonDocument.Parse(json);

		// Assert
		document.RootElement.TryGetProperty("not-found", out _).Should().BeFalse(
			because: "existing successful response shapes must remain unchanged");
	}

	// Builds the same REAL invoker registry BuildToolWithRegistry wraps in a tool, so contracts for
	// uncurated tools derive from the same MCP tool input schema clio-run dispatches against (Codex
	// review #1, story-6). Exposed separately so ENG-93885 tests can call ToolContractCatalog.GetContracts
	// directly against the registry without going through the tool's requestContext plumbing.
	private static McpToolInvokerRegistry BuildInvokerRegistry() => BuildInvokerRegistry(disabledToolTypes: null);

	// Same registry, but with the given tool types feature-toggled OFF so ENG-93885 tests can exercise a
	// realistic mixed-toggle production state (some experimental/gated tools disabled) rather than only the
	// all-enabled universe. The registry keeps exactly McpFeatureToggleFilter.GetEnabledTypes, so a disabled
	// type never lands in registry.ToolNames.
	private static McpToolInvokerRegistry BuildInvokerRegistry(IReadOnlyCollection<Type>? disabledToolTypes) {
		IServiceProvider provider = Substitute.For<IServiceProvider>();
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>()).Returns(true);
		if (disabledToolTypes is not null) {
			foreach (Type disabled in disabledToolTypes) {
				featureToggle.IsEnabled(disabled).Returns(false);
			}
		}
		return new McpToolInvokerRegistry(
			provider,
			typeof(SchemaSyncTool).Assembly,
			featureToggle,
			JsonSerializerOptions.Default);
	}

	// Builds the get-tool-contract tool over the REAL invoker registry so contracts for uncurated tools
	// derive from the same MCP tool input schema clio-run dispatches against (Codex review #1, story-6).
	private static ToolContractGetTool BuildToolWithRegistry() {
		return new ToolContractGetTool(BuildInvokerRegistry());
	}

	// The per-tool flags (resident, destructive, contract-available, aliases) are asserted on the object index;
	// since ENG-102796 a no-names call returns it only for this detail value, and lines by default.
	private static readonly ToolContractGetArgs IndexEntriesArgs = new(Detail: ToolContractCatalog.IndexEntriesDetail);

	private static string ToolIndexLineName(string line) => line[..line.IndexOfAny([' ', ':'])];

	[Test]
	[Category("Unit")]
	[Description("Advertises a stable MCP tool name for get-tool-contract.")]
	public void ToolContractGet_Should_Advertise_Stable_Tool_Name() {
		// Arrange

		// Act
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ToolContractGetTool)
			.GetMethod(nameof(ToolContractGetTool.GetToolContracts))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Assert
		attribute.Name.Should().Be(ToolContractGetTool.ToolName,
			because: "the MCP tool name must stay stable for clients that bootstrap from the contract tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Publishes package-name as optional and explains the merged column discovery limitations.")]
	public void ToolContractGet_Should_Describe_Merged_Column_Discovery() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([
			GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName
		])).Tools!.Single();

		// Assert
		contract.InputSchema.Required.Should().NotContain("package-name",
			because: "the curated contract must agree with the emitted schema's merged-discovery option");
		contract.InputSchema.Required.Should().Contain(["environment-name", "schema-name", "column-name"],
			because: "only package scope is optional");
		contract.Description.Should().Contain("track-changes",
			because: "callers must be warned which merged-mode properties are unknown rather than false");
		contract.Description.Should().Contain("parent-schema inheritance",
			because: "merged source semantics must not be mistaken for package ownership");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(["column-name", "type"],
			because: "the curated output contract must use the DTO's serialized property names");
		contract.OutputContract.Fields.Select(field => field.Name).Should().NotContain(["name", "data-value-type"],
			because: "clients must not be directed to output fields the tool never serializes");
		contract.Examples.Should().Contain(example => !example.Arguments.ContainsKey("package-name"),
			because: "at least one canonical example must demonstrate package-free discovery");
	}

	[Test]
	[Category("Unit")]
	[Description("Publishes the explicit supported and not-implemented Creatio merge surface through get-tool-contract.")]
	public void ToolContractGet_Should_Return_Canonical_Creatio_Merge_Contract() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			CreatioArtifactMergeTool.ToolName
		]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.Name.Should().Be(CreatioArtifactMergeTool.ToolName,
			because: "the resident merge tool must have a stable discoverable contract");
		contract.InputSchema.Required.Should().BeEquivalentTo(
			["artifact-path", "base-content", "ours-content", "theirs-content"],
			because: "all three Git stages and the classification path are the minimal merge input");
		contract.InputSchema.Properties.Select(field => field.Name).Should().Contain("descriptor-content",
			because: "metadata and data bindings require explicit inline descriptor evidence");
		contract.Description.Should().Contain("EntitySchema",
			because: "agents must see the supported schema slice before calling");
		contract.Description.Should().Contain("ProcessSchema metadata/descriptors/resources, C#, and SQL return status 'not-implemented'",
			because: "agents must see the recognized roadmap exclusions before calling");
		contract.Description.Should().Contain("Merge for <artifact-kind> is not implemented yet.",
			because: "agents must see the exact roadmap refusal before calling");
		contract.Description.Should().Contain("do not choose a side before the user answers",
			because: "agents must preserve the human decision boundary for true semantic conflicts");
		contract.OutputContract.Fields.Single(field => field.Name == "diagnostics").Description.Should()
			.Contain("ready-to-ask question",
				because: "the agent must know where the human-readable conflict question is returned");
		contract.OutputContract.Fields.Single(field => field.Name == "status").Description.Should()
			.Contain("resolved",
				because: "the caller must branch on the documented domain-status set");
		contract.OutputContract.Fields.Single(field => field.Name == "status").Description.Should()
			.Contain("conflicts-remain",
				because: "the caller must distinguish marker content from clean resolved content");
		contract.OutputContract.Fields.Single(field => field.Name == "status").Description.Should()
			.Contain("not-implemented",
				because: "the caller must distinguish planned schema support from unknown shapes");
		contract.Preconditions.Should().Contain(item => item.Contains("4 MiB", StringComparison.Ordinal),
			because: "the bounded inline input contract should be discoverable before execution");
	}

	// Codex review #1 (PR #743): in lazy mode the long tail is hidden from tools/list but stays
	// invokable via clio-run / clio-run-destructive. The review claimed high-impact hidden tools have
	// NO discoverable contract. They DO: get-tool-contract resolves a contract entry for every one
	// (curated, or auto-generated from the tool input schema). This guard refutes the "no contract"
	// claim and pins it against regression.
	[Test]
	[Category("Unit")]
	[TestCase("stop-creatio")]
	[TestCase("stop-all-creatio")]
	[TestCase("clear-redis-db-by-environment")]
	[TestCase("restart-by-environment-name")]
	[TestCase("uninstall-creatio")]
	[TestCase("sync-schemas")]
	[TestCase("sync-pages")]
	[TestCase("odata-read")]
	[TestCase("execute-esq")]
	[TestCase("create-user-task")]
	[TestCase("create-entity-business-rules")]
	[Description("Every hidden, clio-run-invokable tool resolves to a contract entry with a schema via get-tool-contract, so a lazy-mode client always has something to inspect before dispatch.")]
	public void ToolContractGet_Should_ResolveContract_ForHiddenInvokableTool(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		result.Success.Should().BeTrue(
			because: $"'{toolName}' is invokable via clio-run and must expose a discoverable contract in lazy mode");
		result.Tools.Should().NotBeNullOrEmpty(
			because: "a known invokable tool must return a contract entry, not an empty result");
		ToolContractDefinition entry = result.Tools!.Single();
		entry.Name.Should().Be(toolName, because: "the returned contract must be for the requested tool");
		entry.InputSchema.Should().NotBeNull(because: "the contract must carry an argument schema object");
	}

	// Arg-bearing tools must expose a USABLE (non-empty) property schema, not an empty fallback.
	// story-6 (Codex review #1, gap closed): uncurated contracts are now derived from the SAME registered
	// MCP tool input schema clio-run dispatches against. The single-scalar env tools (stop-creatio,
	// clear-redis-db-by-environment, restart-by-environment-name) — which the lossy reflection fallback
	// dropped to an EMPTY property list — now expose their real `environmentName` property, so they are
	// merged into this non-empty coverage set alongside the richer arg-bearing tools.
	[Test]
	[Category("Unit")]
	[TestCase("stop-creatio")]
	[TestCase("clear-redis-db-by-environment")]
	[TestCase("restart-by-environment-name")]
	[TestCase("sync-schemas")]
	[TestCase("sync-pages")]
	[TestCase("odata-read")]
	[TestCase("execute-esq")]
	[TestCase("create-user-task")]
	[TestCase("create-entity-business-rules")]
	[Description("An arg-bearing hidden tool exposes a non-empty property schema via get-tool-contract, so the client can build a valid clio-run call.")]
	public void ToolContractGet_Should_ReturnNonEmptyProperties_ForArgBearingHiddenTool(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		result.Tools.Should().NotBeNullOrEmpty(because: "a known invokable tool must return a contract entry");
		result.Tools!.Single().InputSchema.Properties.Should().NotBeEmpty(
			because: "an arg-bearing tool must expose a usable property schema, not an empty fallback");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the curated odata-read input contract aligned with every bound ODataReadArgs JSON member.")]
	public void ToolContractGet_Should_Keep_ODataRead_Input_Contract_In_Sync_With_Args() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] boundArgumentNames = typeof(ODataReadArgs)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([ODataReadTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.InputSchema.Properties.Select(property => property.Name).Should().BeEquivalentTo(boundArgumentNames,
			because: "the curated contract must advertise every argument the real stdio binder accepts and no stale arguments");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain("total-count",
			because: "a requested total must be discoverable separately from page count");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain("status-code",
			because: "odata-read is long-tail, so this curated entry is the whole description a caller gets - a "
				+ "response member the caller cannot learn about from tools/list has to be pinned here");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain("entity",
			because: "the failure echoes the entity set back and a contract-following caller must be able to expect it");
		contract.Aliases.Should().Contain(alias => alias.Alias == "filter" && alias.Status == "rejected",
			because: "the removed raw filter must be explicitly rejected in the discoverable contract");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the curated odata-read-to-file input contract aligned with every bound ODataReadToFileArgs JSON member, including the inherited query arguments.")]
	public void ToolContractGet_Should_Keep_ODataReadToFile_Input_Contract_In_Sync_With_Args() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] boundArgumentNames = typeof(ODataReadToFileArgs)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([ODataReadToFileTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.InputSchema.Properties.Select(property => property.Name).Should().BeEquivalentTo(boundArgumentNames,
			because: "the curated contract must advertise every argument the real stdio binder accepts and no stale arguments");
		contract.InputSchema.Required.Should().Contain("output-file",
			because: "the file destination is what separates this tool from odata-read");
	}

	[TestCase(ExecuteEsqToFileTool.ToolName, typeof(ExecuteEsqToFileArgs))]
	[TestCase(ComponentInfoToFileTool.ToolName, typeof(ComponentInfoToFileArgs))]
	[TestCase(RequestInfoToFileTool.ToolName, typeof(RequestInfoToFileArgs))]
	[TestCase(ListEntityClientSchemasToFileTool.ToolName, typeof(ListEntityClientSchemasToFileArgs))]
	[TestCase(ListEntityClientSchemasTool.ToolName, typeof(ListEntityClientSchemasArgs))]
	[Category("Unit")]
	[Description("Keeps each curated *-to-file contract, and the list-entity-client-schemas contract it is built from, set-equal with the JSON members its arguments bind, so the curated literal cannot advertise an argument the binder drops.")]
	public void ToolContractGet_Should_Keep_FileTwin_Input_Contract_In_Sync_With_Args(string toolName, Type argsType) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] boundArgumentNames = argsType
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();

		// Assert
		boundArgumentNames.Should().NotBeEmpty(because: "an empty reflected set would make the comparison pass vacuously");
		contract.Name.Should().Be(toolName, because: "the curated contract, not the reflection fallback, must be served");
		contract.InputSchema.Properties.Select(property => property.Name).Should().BeEquivalentTo(boundArgumentNames,
			because: "the curated contract must advertise every argument the real stdio binder accepts and no stale ones");
	}

	[Test]
	[Category("Unit")]
	[Description("The output contracts of execute-esq-to-file, list-entity-client-schemas-to-file and the curated list-entity-client-schemas describe every field their success responses carry on the wire, so a renamed response member cannot leave the contract naming a field that no longer exists.")]
	public void ToolContractGet_Should_Describe_Every_Wire_Field_Of_The_Typed_File_Twins() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		(string ToolName, string WireJson)[] samples = [
			(ExecuteEsqToFileTool.ToolName,
				McpResponseBaseline.Serialize(new ExecuteEsqResponse(true, null, 2, null, OutputFile: "/tmp/rows.json"))),
			(ListEntityClientSchemasToFileTool.ToolName, McpResponseBaseline.Serialize(new ListEntityClientSchemasToFileResponse(
				true, "Contract", "uid", "/tmp/pages.json", new PageKindCounts(1, 1, 0, 0), new PageKindCounts(2, 1, 1, 0),
				["warning"], "note", null))),
			(ListEntityClientSchemasTool.ToolName, ListEntityClientSchemasToolTests.PinnedWireJson)
		];

		foreach ((string toolName, string wireJson) in samples) {
			// Act
			ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();
			string[] wireFields = JsonDocument.Parse(wireJson).RootElement
				.EnumerateObject().Select(property => property.Name).ToArray();

			// Assert
			wireFields.Should().BeSubsetOf(contract.OutputContract.Fields.Select(field => field.Name),
				because: $"every field {toolName} returns must be described by its contract");
		}
	}

	[TestCase(ComponentInfoToFileTool.ToolName)]
	[TestCase(RequestInfoToFileTool.ToolName)]
	[Category("Unit")]
	[Description("The info file twins describe documentationFile and documentationSections, the names the projection writes, and no longer describe documentation.")]
	public void ToolContractGet_Should_Describe_The_Documentation_Projection_Fields(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		string[] fields = tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single()
			.OutputContract.Fields.Select(field => field.Name).ToArray();

		// Assert
		fields.Should().Contain([DocumentationFileProjection.DocumentationFileFieldName, DocumentationFileProjection.DocumentationSectionsFieldName],
			because: "the contract must name the fields the twin returns in place of documentation");
		fields.Should().NotContain(DocumentationFileProjection.DocumentationFieldName,
			because: "the twin never returns documentation inline");
	}

	[TestCase(ExecuteEsqTool.ToolName, ExecuteEsqToFileTool.ToolName)]
	[TestCase(ComponentInfoTool.ToolName, ComponentInfoToFileTool.ToolName)]
	[TestCase(RequestInfoTool.ToolName, RequestInfoToFileTool.ToolName)]
	[TestCase(ListEntityClientSchemasTool.ToolName, ListEntityClientSchemasToFileTool.ToolName)]
	[Category("Unit")]
	[Description("Each inline read tool keeps output-file off its contract and names its *-to-file twin, and the twin requires output-file.")]
	public void ToolContractGet_Should_Point_Inline_Read_At_Its_File_Twin(string inlineName, string twinName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition inline = tool.GetToolContracts(new ToolContractGetArgs([inlineName])).Tools!.Single();
		ToolContractDefinition twin = tool.GetToolContracts(new ToolContractGetArgs([twinName])).Tools!.Single();

		// Assert
		inline.InputSchema.Properties.Should().NotContain(property => property.Name == "output-file",
			because: "the read-only tool does not take a file destination");
		inline.FallbackFlow.SelectMany(flow => flow.Tools).Should().Contain(twinName,
			because: "a caller with a large result must be pointed at the tool that writes it to a file");
		twin.InputSchema.Required.Should().Contain("output-file",
			because: "the file destination is what separates the twin from the inline tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps output-file off the odata-read contract, so the read-only tool is never advertised as taking a file destination it rejects.")]
	public void ToolContractGet_Should_Not_Advertise_Output_File_On_ODataRead() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([ODataReadTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.InputSchema.Properties.Should().NotContain(property => property.Name == "output-file",
			because: "odata-read rejects output-file; advertising it would send callers into a guaranteed failure");
		contract.Description.Should().Contain(ODataReadToFileTool.ToolName,
			because: "a caller with a large response must be pointed at the tool that does take a file destination");
	}

	[Test]
	[Category("Unit")]
	[Description("Publishes the enforced odata-create row ceiling in the curated contract, so a caller can batch before an all-or-nothing rejection.")]
	public void ToolContractGet_Should_Publish_The_ODataCreate_Row_Ceiling() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([ODataCreateTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.Preconditions.Should().Contain(ODataCreateTool.RowCountLimitDescription,
			because: "the contract and the runtime limit must be built from the same wording, not restated");
		contract.InputSchema.Properties.Single(property => property.Name == "rows").Description.Should()
			.Contain(ODataCreateTool.MaxRowCountText,
				because: "the argument a caller fills in has to state the count limit it is checked against");
	}

	// PR #1356 review (d-krestov, Gate 3) - update-page has a CURATED contract, so
	// TryResolveFullContract serves the hand-written ToolContractCatalog literal and never looks at
	// PageUpdateArgs. A spot check for `checksum` therefore passes verbatim with PageUpdateArgs.Checksum
	// DELETED, while the caller's baseline is silently dropped - precisely the failure issue #1320
	// reports. This is the curated-vs-reflection parity oracle update-page was missing; it mirrors the
	// ODataReadArgs and PageGetArgs oracles above.
	[Test]
	[Category("Unit")]
	[Description("Keeps the curated update-page input contract set-EQUAL with every bound PageUpdateArgs JSON member, so deleting a bound argument (or leaving a new one unpublished) fails instead of passing on the hand-written catalog literal (PR #1356 review).")]
	public void ToolContractGet_Should_Keep_PageUpdate_Input_Contract_In_Sync_With_Args() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] boundArgumentNames = typeof(PageUpdateArgs)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		boundArgumentNames.Should().NotBeEmpty(
			because: "an empty reflected set would make the set-equality assertion below pass vacuously");
		boundArgumentNames.Should().Contain("checksum",
			because: "PageUpdateArgs must bind the conflict baseline the caller pins - if this member disappears the curated literal alone would keep advertising it, which is the silent drop issue #1320 reports");
		contract.InputSchema.Properties.Select(property => property.Name).Should()
			.BeEquivalentTo(boundArgumentNames,
			because: "the curated update-page contract must advertise every argument the real stdio binder accepts and no stale ones - a curated literal that outlives its bound member advertises an argument that is silently dropped, and one that lags leaves a new argument undiscoverable");
	}

	// Pins the Codex #1 fix: the uncurated contract for a single-scalar env tool now derives from the real
	// dispatched MCP input schema, exposing the `environmentName` property the lossy reflection fallback
	// dropped. This is the exact mismatch the review flagged — advertised contract vs what clio-run accepts.
	[Test]
	[Category("Unit")]
	[Description("get-tool-contract derives stop-creatio's contract from the real dispatched MCP input schema and exposes the environmentName property, matching what clio-run actually accepts.")]
	public void ToolContractGet_Should_ExposeEnvironmentNameProperty_ForStopCreatio() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(["stop-creatio"]));

		// Assert
		result.Success.Should().BeTrue(
			because: "stop-creatio is invokable via clio-run-destructive and must expose a discoverable contract");
		ToolContractDefinition entry = result.Tools!.Single();
		entry.InputSchema.Properties.Select(property => property.Name).Should().Contain("environmentName",
			because: "the contract must derive from the real dispatched MCP schema, which carries the environmentName argument clio-run binds");
		entry.InputSchema.Required.Should().NotContain("environmentName",
			because: "a request that brings its own credentials names no environment and must reach the tool's own refusal, so the derived contract must not mark it required");
	}

	// Pins the issue #952 secondary defect: a registry-derived (uncurated, hidden) tool that returns a
	// CommandExecutionResult used to advertise `success == false` as its only failure signal — a field
	// that envelope never carries — so an agent watching for it saw every failure as a success.
	[Test]
	[Category("Unit")]
	[TestCase("pkg-to-db")]
	[TestCase("pkg-to-file-system")]
	[Description("An uncurated tool that returns a command execution result advertises the command-execution-result failure signals instead of a success field it never emits.")]
	public void ToolContractGet_Should_AdvertiseCommandExecutionFailureSignals_ForUncuratedCommandTool(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		result.Success.Should().BeTrue(
			because: $"{toolName} is invokable through clio-run and must expose a discoverable contract");
		ToolContractDefinition entry = result.Tools!.Single();
		entry.OutputContract.Kind.Should().Be("command-execution-result",
			because: "the tool returns the command execution envelope, not a tool-native response");
		entry.OutputContract.FailureSignals.Should().BeEquivalentTo(
			["exit-code != 0", "execution-log-messages[*].message-type == Error"],
			because: "an agent must be pointed at the two fields the command execution envelope actually carries");
	}

	// Guards the blast radius of the issue #952 output-contract change: BuildOutputContract keys the
	// advertised output shape on a McpToolSchemaCatalog lookup, so a regression in that lookup would flip
	// EVERY registry-derived contract back to the tool-native-response default at once, silently. The
	// reflection catalog enumerates every [McpServerTool] method in the assembly while the invoker
	// registry additionally filters by feature toggle, so the catalog is a superset and no dispatchable
	// tool may fall back.
	[Test]
	[Category("Unit")]
	[Description("Every tool the invoker registry can dispatch resolves an output contract in the reflection catalog, so no registry-derived contract falls back to the tool-native-response default.")]
	public void ToolContractGet_Should_ResolveOutputContractForEveryDispatchableTool() {
		// Arrange
		McpToolInvokerRegistry registry = BuildInvokerRegistry();

		// Act
		string[] unresolved = registry.ToolNames
			.Where(toolName => !McpToolSchemaCatalog.TryGetOutputContract(toolName, out _))
			.OrderBy(toolName => toolName, StringComparer.Ordinal)
			.ToArray();

		// Assert
		registry.ToolNames.Should().NotBeEmpty(
			because: "the assertion below is only meaningful when the registry actually discovered tools");
		unresolved.Should().BeEmpty(
			because: "a dispatchable tool whose name does not resolve in the reflection catalog silently " +
			"reverts to advertising `success == false`, the exact defect GitHub issue #952 reported");
	}

	[Test]
	[Category("Unit")]
	[Description("An output contract lookup for a name that is not a registered MCP tool reports a miss, which is what makes the registry contract builder fall back to its defensive tool-native-response default.")]
	public void ToolContractGet_Should_ReportOutputContractMiss_ForUnregisteredToolName() {
		// Arrange
		const string unregisteredToolName = "clio-tests-not-a-registered-mcp-tool";

		// Act
		bool resolved = McpToolSchemaCatalog.TryGetOutputContract(unregisteredToolName, out ToolOutputContract contract);

		// Assert
		resolved.Should().BeFalse(
			because: "a name that no MCP tool declares must not resolve an output contract");
		contract.Should().BeNull(
			because: "the miss must leave no contract behind for the caller to publish as if it were reflected");
	}

	[Test]
	[Category("Unit")]
	[Description("The compile-creatio contract carries a create-business-process anti-pattern so an agent is told a process is interpreted and its NeedInstall flag is not a compile trigger (ENG-95706).")]
	public void ToolContractGet_CompileCreatio_Should_WarnAgainstCompilingAfterProcessCreation() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName]));

		// Assert
		result.Success.Should().BeTrue(because: "compile-creatio must resolve to a curated contract");
		ToolContractDefinition entry = result.Tools!.Single();
		entry.AntiPatterns.Should().NotBeNull(because: "the compile-creatio contract enumerates unnecessary-compile anti-patterns");
		ToolAntiPattern processAntiPattern = entry.AntiPatterns!
			.Single(pattern => pattern.Pattern.Contains(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool.CreateBusinessProcessToolName, StringComparison.Ordinal));
		processAntiPattern.Why.Should().Contain("NeedInstall",
			because: "the anti-pattern must name the NeedInstall flag as the false compile trigger it is, so an agent does not force a compile off it");
		processAntiPattern.Why.Should().Contain("Script Task",
			because: "the anti-pattern must state that only a Script Task (custom C#) makes a process need compilation");
		entry.Preconditions.Should().NotBeNull(because: "the compile-creatio contract enumerates when a compile is allowed");
		entry.Preconditions!.Should().Contain(
			precondition => precondition.Contains(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool.CreateBusinessProcessToolName, StringComparison.Ordinal)
				&& precondition.Contains("Script Task", StringComparison.Ordinal),
			because: "the process precondition must keep the Script-Task carve-out explicit so it cannot silently regress into a blanket 'never compile after a process' prohibition");
	}

	[TestCase("create-entity-business-rules", "short", new[] { "caption", "condition", "actions" })]
	[TestCase("create-page-business-rules", "short", new[] { "caption", "condition", "actions" })]
	[TestCase("update-entity-business-rules", "short", new[] { "caption", "condition", "actions", "name" })]
	[TestCase("update-page-business-rules", "short", new[] { "caption", "condition", "actions", "name" })]
	[TestCase("create-entity-business-rules", "full", new[] { "caption", "condition", "actions" })]
	[TestCase("update-page-business-rules", "full", new[] { "caption", "condition", "actions", "name" })]
	[Category("Unit")]
	[Description("APD-21168: the four business-rule write contracts publish the keys every item of 'rules' must carry, with name only on the update tools, so a caller reads them from clio instead of keeping its own copy.")]
	public void ToolContractGet_BusinessRuleWriteTools_Should_Publish_Rule_Item_Required_Keys(string toolName,
		string detail, string[] expected) {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName], detail));

		// Assert
		result.Success.Should().BeTrue(because: $"{toolName} must resolve to a curated contract");
		result.Tools!.Single().InputSchema.Properties.Single(field => field.Name == "rules").ItemRequired.Should()
			.BeEquivalentTo(expected, because: "the contract publishes the keys clio refuses a rule without");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21168: the published rule item keys come from the [Required] members of the bound item types, so a key added to or removed from the binding moves the contract with it.")]
	public void ToolContractGet_RuleItemRequired_Should_Follow_The_Bound_Item_Types() {
		// Arrange
		ToolContractGetTool tool = new();
		IReadOnlyList<string> entityKeys = ToolContractCatalog.RequiredJsonKeys(typeof(EntityBusinessRuleMcpContract));
		IReadOnlyList<string> pageKeys = ToolContractCatalog.RequiredJsonKeys(typeof(PageBusinessRuleMcpContract));

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			CreateEntityBusinessRuleTool.BusinessRuleCreateToolName,
			CreatePageBusinessRuleTool.BusinessRuleCreateToolName
		], ToolContractShortForm.FullDetail));

		// Assert
		result.Tools!.Single(entry => entry.Name == CreateEntityBusinessRuleTool.BusinessRuleCreateToolName)
			.InputSchema.Properties.Single(field => field.Name == "rules").ItemRequired.Should()
			.Equal(entityKeys, because: "the entity create contract is read from the entity rule item type");
		result.Tools!.Single(entry => entry.Name == CreatePageBusinessRuleTool.BusinessRuleCreateToolName)
			.InputSchema.Properties.Single(field => field.Name == "rules").ItemRequired.Should()
			.Equal(pageKeys, because: "the page create contract is read from the page rule item type");
		entityKeys.Should().NotContain(ToolContractCatalog.BusinessRuleUpdateMatchKey,
			because: "name is shared with create, so only the update contracts add it");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21168: the rule item keys are serialized as item-required on the rules field, and a field without such keys carries no item-required key at all.")]
	public void ToolContractGet_ItemRequired_Should_Serialize_Only_When_Published() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(
			[CreateEntityBusinessRuleTool.BusinessRuleCreateToolName], ToolContractShortForm.FullDetail));
		JsonElement properties = JsonSerializer.SerializeToElement(result.Tools!.Single().InputSchema)
			.GetProperty("properties");

		// Assert
		JsonElement rules = properties.EnumerateArray().Single(field => field.GetProperty("name").GetString() == "rules");
		rules.GetProperty("item-required").EnumerateArray().Select(key => key.GetString()).Should()
			.Equal(["caption", "condition", "actions"], because: "the wire shape carries the keys under item-required");
		properties.EnumerateArray().Where(field => field.GetProperty("name").GetString() != "rules")
			.Where(field => field.TryGetProperty("item-required", out JsonElement _)).Should().BeEmpty(
				because: "a field with no published item keys must not carry an empty or null item-required");
	}

	[Test]
	[Category("Unit")]
	[Description("The default create-page-business-rules contract lookup keeps the rejected condition attributes whole, so an agent that does not ask for detail=full still learns what the page validator rejects.")]
	public void ToolContractGet_CreatePageBusinessRules_Default_Detail_Should_Keep_Rejected_Attributes() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs([CreatePageBusinessRuleTool.BusinessRuleCreateToolName], "short"));

		// Assert
		result.Success.Should().BeTrue(because: "create-page-business-rules must resolve to a curated contract");
		result.Tools!.Single().InputSchema.Properties.Single(field => field.Name == "rules").Description.Should()
			.Contain(PageBusinessRuleContractText.RejectedConditionAttributes,
				because: "the rejected half is worded as a duty, which the short form keeps whole");
	}

	[Test]
	[Category("Unit")]
	[Description("The create-page-business-rules contract states the accepted and rejected condition attributes the page validator enforces and no longer forbids '<data source>.<column>' paths such as PDS.Priority, which the validator accepts.")]
	public void ToolContractGet_CreatePageBusinessRules_Should_Match_Page_Validator_Attributes() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs([CreatePageBusinessRuleTool.BusinessRuleCreateToolName], ToolContractShortForm.FullDetail));

		// Assert
		result.Success.Should().BeTrue(because: "create-page-business-rules must resolve to a curated contract");
		ToolContractDefinition entry = result.Tools!.Single();
		entry.InputSchema.Properties.Single(field => field.Name == "rules").Description.Should()
			.Contain(PageBusinessRuleContractText.ConditionAttributes,
				because: "the contract must state the same accepted and rejected attributes as the tool description")
			.And.NotContain("not datasource paths like PDS.Priority",
				because: "the page validator accepts '<data source>.<column>' paths");
		entry.AntiPatterns!.Should().NotContain(pattern => pattern.Pattern.Contains("PDS.Priority", StringComparison.Ordinal),
			because: "a '<data source>.<column>' path is accepted, so it is no anti-pattern");
		entry.AntiPatterns!.Should().Contain(pattern => pattern.Pattern.Contains("virtual view-model attribute", StringComparison.Ordinal),
			because: "the anti-pattern names the attributes the page validator actually rejects");
	}

	[Test]
	[Category("Unit")]
	[Description("GitHub #1150: the curated update-page contract states that an append dry run projects the merge and returns appendProjection, and declares that field in the output envelope. update-page is non-resident, so this curated entry — not the tool's [Description] attribute — is the whole description an agent reads.")]
	public void ToolContractGet_Should_State_That_An_Append_DryRun_Projects_The_Merge() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(because: "update-page must resolve to a curated contract");
		ToolContractDefinition entry = result.Tools!.Single();
		ToolContractField dryRunField = entry.InputSchema.Properties.Single(field => field.Name == "dry-run");
		dryRunField.Description.Should().Contain("appendProjection",
			because: "a dry run that names nothing the write would change is the #1150 report; the contract has to point at the field that does");
		dryRunField.Description.Should().Contain("not an offline check",
			because: "an append dry run now costs a schema fetch and can fail, so a caller planning around a free local validation must be told");
		dryRunField.Description.Should().Contain("fails here too",
			because: "an append the save would reject must be known to fail the dry run, or the check keeps giving the false reassurance it was added to remove");
		ToolContractField projectionField =
			entry.OutputContract.Fields.Single(field => field.Name == "appendProjection");
		projectionField.Description.Should().Contain("projectedOperationCount",
			because: "the count the reporter compared against their expected total is what makes the projection actionable");
		projectionField.Description.Should().Contain("droppedOperations",
			because: "a loss sourced from the SERVER body must be named, not left to be derived from the counts");
		projectionField.Description.Should().Contain("NOT a loss",
			because: "a replaced operation survives with the caller's values; conflating it with a drop would make every ordinary append look lossy");
		projectionField.Description.Should().Contain("collapsedIncomingOperations",
			because: "the caller-side loss channel is the likeliest one to hit and an agent cannot act on a field the contract never names");
		projectionField.Description.Should().Contain("viewConfigDiffApplied",
			because: "an agent must be able to tell that the counts describe an array the write discards");
		projectionField.Description.Should().Contain("THREE DISTINCT LOSS CHANNELS",
			because: "the first version of this contract claimed the dropped set was the only way an append loses an operation, which was false and is exactly what a reader carries forward");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical clio MCP full contract set when the request omits tool names and asks for detail=full (legacy back-compat behavior).")]
	public void ToolContractGet_Should_Return_Canonical_Contracts_When_Request_Is_Empty_And_DetailIsFull() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(Detail: "full"));

		// Assert
		result.Success.Should().BeTrue(
			because: "an empty request with detail=full should still be a valid bootstrap entry point for canonical full-contract discovery");
		result.Error.Should().BeNull(
			because: "a successful bootstrap lookup should not return a structured error");
		result.Index.Should().BeNull(
			because: "detail=full preserves the legacy behavior and must not emit the compact index alongside the full contracts");
		result.ToolIndex.Should().BeNull(
			because: "detail=full must not emit the line index alongside the full contracts either");
		result.Tools.Should().NotBeNull(
			because: "the detail=full bootstrap response should include the canonical full contract set");
		result.Tools!.Select(contract => contract.Name).Should().Contain([
				GuidanceGetTool.ToolName,
				ExecuteEsqTool.ToolName,
				SettingsHealthTool.ToolName,
				ApplicationGetListTool.ApplicationGetListToolName,
				ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
				ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName,
				CreateEntityBusinessRuleTool.BusinessRuleCreateToolName,
				CreatePageBusinessRuleTool.BusinessRuleCreateToolName,
				DataForgeTool.DataForgeContextToolName,
				ODataReadTool.ToolName,
				PageSyncTool.ToolName,
				PageUpdateTool.ToolName,
				ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
				SchemaNamePrefixTool.GetSchemaNamePrefixToolName
			],
			because: "the canonical contract set should include bootstrap diagnostics, read-only Data Forge discovery/context tools, the key existing-app discovery and page mutation tools, and the prefix discovery tool");
		result.Tools!.Select(contract => contract.Name).Should().NotContain([
				DataForgeTool.DataForgeInitializeToolName,
				DataForgeTool.DataForgeUpdateToolName
			],
			because: "destructive Data Forge maintenance tools should stay available only through explicit contract lookup rather than the default bootstrap set");
		result.Tools!.Select(contract => contract.Name).Should().NotContain(ToolContractGetTool.ToolName,
			because: "get-tool-contract should not include itself in the default returned contract set");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the compact index of all canonical tools as one tool-index line per tool plus a legend (Tools and Index null) when the request omits tool names and detail.")]
	public void ToolContractGet_Should_Return_Compact_Index_When_Request_Is_Empty() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs());

		// Assert
		result.Success.Should().BeTrue(
			because: "a no-args request is the default compact-discovery entry point");
		result.Error.Should().BeNull(
			because: "a successful index lookup should not return a structured error");
		result.Tools.Should().BeNull(
			because: "the compact index must NOT pay for the heavy full contracts — that is the whole point of defer_loading");
		result.Index.Should().BeNull(
			because: "the per-tool objects are ~47 KB and spill in an agent CLI; the default reply carries only the line index");
		result.Legend.Should().NotBeNullOrWhiteSpace(
			because: "the (R)/(D) markers on each line mean nothing to an agent without the legend beside them");
		result.ToolIndex.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index so an agent can see what tools exist");
		result.ToolIndex!.Select(ToolIndexLineName).Should().Contain([
				GuidanceGetTool.ToolName,
				ExecuteEsqTool.ToolName,
				SettingsHealthTool.ToolName,
				ApplicationGetListTool.ApplicationGetListToolName,
				CreateEntityBusinessRuleTool.BusinessRuleCreateToolName,
				PageSyncTool.ToolName,
				PageUpdateTool.ToolName,
				ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
				SchemaNamePrefixTool.GetSchemaNamePrefixToolName
			],
			because: "the line index must cover the same canonical tool surface the object index does");
		result.ToolIndex!.Select(ToolIndexLineName).Should().NotContain(ToolContractGetTool.ToolName,
			because: "get-tool-contract should not index itself in the default discovery set");
	}

	[Test]
	[Category("Unit")]
	[Description("detail=index-entries returns the compact index as per-tool objects under index (names, one-line purpose, flags), without the line index or the legend - the shape the index had before the line form became the default.")]
	public void ToolContractGet_Should_Return_Index_Objects_When_Detail_Is_IndexEntries() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Success.Should().BeTrue(
			because: "detail=index-entries is a valid discovery call");
		result.Tools.Should().BeNull(
			because: "the object index must not pay for the heavy full contracts either");
		result.ToolIndex.Should().BeNull(
			because: "a caller that asked for the objects parses them and gains nothing from a second copy of the index as lines");
		result.Legend.Should().BeNull(
			because: "the legend explains the line markers and travels only with the lines");
		result.Index.Should().NotBeNullOrEmpty(
			because: "detail=index-entries must populate the object index so a program can read the per-tool flags");
		result.Index!.Select(entry => entry.Name).Should().Contain([
				GuidanceGetTool.ToolName,
				ExecuteEsqTool.ToolName,
				SettingsHealthTool.ToolName,
				ApplicationGetListTool.ApplicationGetListToolName,
				CreateEntityBusinessRuleTool.BusinessRuleCreateToolName,
				PageSyncTool.ToolName,
				PageUpdateTool.ToolName,
				ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
				SchemaNamePrefixTool.GetSchemaNamePrefixToolName
			],
			because: "the compact index must cover the same canonical tool surface the full default used to expose");
		result.Index!.Select(entry => entry.Name).Should().NotContain(ToolContractGetTool.ToolName,
			because: "get-tool-contract should not index itself in the default discovery set");
		result.Index!.Should().OnlyContain(entry => !string.IsNullOrWhiteSpace(entry.Purpose),
			because: "every index entry must carry a non-empty one-line purpose so the agent can choose a tool without the full schema");
		result.Index!.Should().OnlyContain(entry => entry.Purpose.Length <= 120,
			because: "the purpose must be truncated to a single short line to keep the index cheap");
		result.Index!.Should().OnlyContain(entry => entry.ContractAvailable,
			because: "every canonical index entry has a full curated contract reachable by naming the tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the compact line index (ToolIndex populated, Tools null) when called with a null args object, proving the no-arguments discovery call is null-safe and yields the index path.")]
	public void ToolContractGet_Should_Return_Compact_Index_When_Args_Is_Null() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(null);

		// Assert
		result.Should().NotBeNull(
			because: "a null args object is the natural no-arguments discovery call and must not throw");
		result.Success.Should().BeTrue(
			because: "the no-arguments discovery call is the default compact-discovery entry point");
		result.Error.Should().BeNull(
			because: "a successful index lookup should not return a structured error");
		result.Tools.Should().BeNull(
			because: "the no-arguments call must yield the compact index, not the heavy full contracts");
		result.ToolIndex.Should().BeEquivalentTo(tool.GetToolContracts(new ToolContractGetArgs()).ToolIndex,
			options => options.WithStrictOrdering(),
			because: "a null args object must resolve to the same compact index as an omitted-tool-names call");
		result.ToolIndex!.Select(ToolIndexLineName).Should().NotContain(ToolContractGetTool.ToolName,
			because: "get-tool-contract should not index itself in the default discovery set");
	}

	[Test]
	[Category("Unit")]
	[Description("Every tool-index line renders its object-index entry: 'name (R)(D) [aka ...]: purpose', markers only for resident and destructive tools, in the same order as the object index.")]
	public void ToolContractGet_Should_Render_Each_Index_Entry_As_One_Line() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse lines = tool.GetToolContracts(new ToolContractGetArgs());
		ToolContractGetResponse objects = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		lines.ToolIndex.Should().HaveSameCount(objects.Index!,
			because: "both shapes enumerate the same tool universe, one line per object");
		lines.ToolIndex!.Select(ToolIndexLineName).Should().Equal(objects.Index!.Select(entry => entry.Name),
			because: "the lines keep the ordinal name order the object index is pinned to, so the prefix stays stable for prompt caching");
		lines.ToolIndex.Should().Equal(objects.Index!.Select(ToolContractCatalog.BuildToolIndexLine),
			because: "the default reply must be exactly the object index rendered line by line, not a separately built list that can drift from it");
		string listApps = lines.ToolIndex!.Single(line => ToolIndexLineName(line) == ApplicationGetListTool.ApplicationGetListToolName);
		listApps.Should().StartWith(ApplicationGetListTool.ApplicationGetListToolName + " (R): ",
			because: "list-apps is resident and read-only, so it carries (R) and no (D)");
		string addDependency = lines.ToolIndex!.Single(line =>
			ToolIndexLineName(line) == AddPackageDependencyTool.AddPackageDependencyToolName);
		addDependency.Should().StartWith(AddPackageDependencyTool.AddPackageDependencyToolName + ": ",
			because: "add-package-dependency is a non-destructive long-tail tool, so its line carries no marker and is reached through clio-run");
		string stopCreatio = lines.ToolIndex!.Single(line => ToolIndexLineName(line) == "stop-creatio");
		stopCreatio.Should().StartWith("stop-creatio (D): ",
			because: "stop-creatio is a destructive long-tail tool, so it carries (D) and no (R)");
		lines.ToolIndex!.Should().Contain(line => line.Contains(" (R)(D): ", StringComparison.Ordinal),
			because: "a resident destructive tool carries both markers, (R) first, so the legend's 'name (R)(D)' order holds");
	}

	[Test]
	[Category("Unit")]
	[TestCase(true, " (D): ", TestName = "ToolIndexLine_DestructiveTool_IsMarked")]
	[TestCase(null, " (D): ", TestName = "ToolIndexLine_UnknownDestructiveHint_IsMarkedFailClosed")]
	[TestCase(false, "probe-tool: ", TestName = "ToolIndexLine_NonDestructiveTool_IsNotMarked")]
	[Description("A tool-index line carries (D) when the tool is destructive AND when its destructive hint is unknown (no invoker registry): the marker fails closed, as the named path's ResolveDestructive(...) ?? true does, so an unknown tool never reads as safe.")]
	public void BuildToolIndexLine_ShouldMarkDestructive_FailingClosed_WhenHintIsUnknown(
		bool? destructive, string expectedFragment) {
		// Arrange
		ToolContractIndexEntry entry = new("probe-tool", "Probes something.", ContractAvailable: true,
			Resident: false, Destructive: destructive);

		// Act
		string line = ToolContractCatalog.BuildToolIndexLine(entry);

		// Assert
		line.Should().Contain(expectedFragment,
			because: "only a tool KNOWN to be non-destructive may drop the (D) marker; an unknown hint is treated as destructive");
	}

	[Test]
	[Category("Unit")]
	[Description("A tool with a deprecated alias keeps it on its tool-index line, so an agent holding the old name from guidance finds the tool instead of concluding it is gone.")]
	public void ToolContractGet_Should_Keep_Deprecated_Aliases_On_The_Index_Line() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		KeyValuePair<string, IReadOnlyList<string>> seeded = McpToolCompatibilityCatalog.SeedAliasesByCanonical.First();

		// Act
		string line = tool.GetToolContracts(new ToolContractGetArgs()).ToolIndex!
			.Single(item => ToolIndexLineName(item) == seeded.Key);

		// Assert
		line.Should().Contain($" [aka {string.Join(", ", seeded.Value)}]: ",
			because: $"'{seeded.Key}' has deprecated names that still resolve, and the line index is where an agent looks for them");
	}

	[Test]
	[Category("Unit")]
	[TestCase("Short purpose.", "Short purpose.", TestName = "ToolIndexPurpose_ShortPurposeIsKept")]
	[TestCase("Exactly forty-eight characters long, no cut here",
		"Exactly forty-eight characters long, no cut here", TestName = "ToolIndexPurpose_AtTheLimitIsKept")]
	[TestCase("Builds a business process on a Creatio environment from a descriptor.",
		"Builds a business process on a Creatio…", TestName = "ToolIndexPurpose_CutAtTheLastWordThatFits")]
	[TestCase("Reads one record, then returns its columns, related rows and rights.",
		"Reads one record, then returns its columns…", TestName = "ToolIndexPurpose_TrailingPunctuationIsDropped")]
	[TestCase("Supercalifragilisticexpialidocious-and-a-very-long-identifier-that-has-no-space",
		"Supercalifragilisticexpialidocious-and-a-very-l…", TestName = "ToolIndexPurpose_OneLongWordIsCutInside")]
	[Description("A tool-index purpose is cut to at most 48 characters, ellipsis included, at the last word boundary that leaves room for the ellipsis, without a dangling separator before it.")]
	public void CutToolIndexPurpose_ShouldCutAtAWordBoundary_WhenPurposeIsLongerThanTheLimit(
		string purpose, string expected) {
		// Arrange
		// (synthetic purpose supplied by the test case)

		// Act
		string cut = ToolContractCatalog.CutToolIndexPurpose(purpose);

		// Assert
		cut.Should().Be(expected,
			because: "a purpose cut mid-word or ending in ', …' reads as noise; the cut is at the last whole word");
		cut.Length.Should().BeLessThanOrEqualTo(ToolContractCatalog.MaxToolIndexPurposeLength,
			because: "the 48-character cap includes the ellipsis, which is what keeps the line index under the inline budget");
	}

	[Test]
	[Category("Unit")]
	[Description("A purpose with no word boundary whose cut would fall between the two halves of a surrogate pair is cut before the pair, so the tool-index line never carries a lone surrogate.")]
	public void CutToolIndexPurpose_ShouldNotSplitASurrogatePair_WhenTheCutFallsInsideIt() {
		// Arrange
		string prefix = new('a', ToolContractCatalog.MaxToolIndexPurposeLength - 2);
		string purpose = prefix + "\U0001F600" + "tail";

		// Act
		string cut = ToolContractCatalog.CutToolIndexPurpose(purpose);

		// Assert
		cut.Should().Be(prefix + "…",
			because: "the high surrogate sits on the last kept position and its low half on the first dropped one, so the whole pair is dropped");
		cut.Any(char.IsSurrogate).Should().BeFalse(
			because: "a lone surrogate is not valid UTF-16 and turns into a replacement character or an encoder error on the wire");
	}

	[Test]
	[Category("Unit")]
	[Description("The legend explains the line format and both markers, and keeps the 'resident=true' wording the core-rules guidance (mirrored verbatim in another repository) relies on.")]
	public void ToolContractGet_Should_Explain_The_Line_Markers_In_The_Legend() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		string? legend = tool.GetToolContracts(new ToolContractGetArgs()).Legend;

		// Assert
		legend.Should().Contain("(R) = resident, resident=true in detail=index-entries",
			because: "core-rules tells agents resident tools are the ones with resident=true in this index, and that sentence is mirrored verbatim elsewhere; the legend keeps it true without editing either copy");
		legend.Should().Contain("(D) = destructive",
			because: "an agent must be able to tell from the line alone that a tool may delete or overwrite data");
		legend.Should().Contain("a line without (D) can still write",
			because: "the flag is the MCP destructive hint, and tools such as install-gate write with it false; a legend "
				+ "that defined only (D) would let an agent read every other line as read-only");
		legend.Should().Contain("clio-run",
			because: "a tool without (R) is not in tools/list and is reachable only through the clio-run executor");
		legend.Should().Contain(ToolContractCatalog.IndexEntriesDetail,
			because: "a caller that needs the flags as data must learn from the reply itself how to ask for the objects");
	}

	[Test]
	[Category("Unit")]
	[Description("Populates the destructive safety flag in the compact index from the MCP tool annotation when an invoker registry is available.")]
	public void ToolContractGet_Should_Populate_Destructive_Flag_In_Index_When_Registry_Available() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		result.Index!.Should().OnlyContain(entry => entry.Destructive != null,
			because: "with an invoker registry the destructive hint is cheaply available for every indexed tool");
		ToolContractIndexEntry executeEsq = result.Index!.Single(entry => entry.Name == ExecuteEsqTool.ToolName);
		executeEsq.Destructive.Should().BeFalse(
			because: "execute-esq is a read-only ESQ query tool annotated as non-destructive");
	}

	[Test]
	[Category("Unit")]
	[Description("get-request-info appears in the compact discovery index as a resident, non-destructive tool, matching its membership in McpCoreToolProfile.CoreToolTypes and its ReadOnly=true / Destructive=false MCP annotation.")]
	public void ToolContractGet_Should_MarkRequestInfo_Resident_And_NonDestructive_InIndex() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		ToolContractIndexEntry requestInfo = result.Index!.Single(entry => entry.Name == RequestInfoTool.ToolName);
		requestInfo.Resident.Should().BeTrue(
			because: "get-request-info is a member of McpCoreToolProfile.CoreToolTypes, so it ships resident in tools/list");
		requestInfo.Destructive.Should().BeFalse(
			because: "get-request-info is annotated ReadOnly=true, Destructive=false on its MCP tool method");
	}

	// ENG-92761 (F2): the compact index must let an agent tell WHICH tools are called natively (present
	// in tools/list) vs. reached only through clio-run, without depending on an invoker registry.
	[Test]
	[Category("Unit")]
	[Description("A core tool (list-apps) is marked resident=true in the compact index, matching its membership in McpCoreToolProfile.CoreToolTypes.")]
	public void ToolContractGet_Should_MarkResident_True_ForCoreToolInIndex() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		ToolContractIndexEntry listApps = result.Index!.Single(entry => entry.Name == ApplicationGetListTool.ApplicationGetListToolName);
		listApps.Resident.Should().BeTrue(
			because: "list-apps is declared on ApplicationGetListTool, a member of McpCoreToolProfile.CoreToolTypes");
	}

	[Test]
	[Category("Unit")]
	[Description("A long-tail tool (sync-schemas) is marked resident=false in the compact index, matching its absence from McpCoreToolProfile.CoreToolTypes and AlwaysOnLazyToolTypes.")]
	public void ToolContractGet_Should_MarkResident_False_ForLongTailToolInIndex() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		ToolContractIndexEntry syncSchemas = result.Index!.Single(entry => entry.Name == SchemaSyncTool.ToolName);
		syncSchemas.Resident.Should().BeFalse(
			because: "sync-schemas is hidden from tools/list and reachable only via clio-run/clio-run-destructive");
	}

	[Test]
	[Category("Unit")]
	[Description("The always-on lazy-mode executors (clio-run, clio-run-destructive) surface in the compact index as resident=true, matching McpCoreToolProfile.AlwaysOnLazyToolTypes.")]
	public void ToolContractGet_Should_MarkResident_True_ForAlwaysOnExecutorsInIndex() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		result.Index!.Single(entry => entry.Name == ClioRunTool.ToolName).Resident.Should().BeTrue(
			because: "clio-run is one of the always-on lazy-mode executor types");
		result.Index!.Single(entry => entry.Name == ClioRunDestructiveTool.ToolName).Resident.Should().BeTrue(
			because: "clio-run-destructive is one of the always-on lazy-mode executor types");
	}

	[Test]
	[Category("Unit")]
	[Description("get-tool-contract itself is classified resident=true by McpCoreToolProfile even though it is excluded from its own compact index (a tool does not index itself).")]
	public void McpCoreToolProfile_Should_ClassifyGetToolContract_AsResident() {
		// Arrange

		// Act
		bool isResident = McpCoreToolProfile.IsResident(ToolContractGetTool.ToolName);

		// Assert
		isResident.Should().BeTrue(
			because: "get-tool-contract is both a core tool and an always-on lazy-mode discovery surface");
	}

	[Test]
	[Category("Unit")]
	[Description("Adding the resident flag does not disturb the compact index's ordinal name ordering, which must stay deterministic for prompt-cache prefix stability.")]
	public void ToolContractGet_Should_KeepIndexOrdering_Stable_AfterAddingResidentFlag() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		result.Index!.Select(entry => entry.Name).Should().BeInAscendingOrder(StringComparer.Ordinal,
			because: "the index must stay ordinally sorted by name so its prefix is stable for prompt caching");
	}

	[Test]
	[Category("Unit")]
	[Description("Serializes the compact index to materially fewer bytes than the full contract dump, proving the token win.")]
	public void ToolContractGet_Should_Serialize_Index_Much_Smaller_Than_Full_Contracts() {
		// Arrange
		ToolContractGetTool tool = new();
		JsonSerializerOptions options = new(JsonSerializerDefaults.Web);

		// Act
		ToolContractGetResponse indexResult = tool.GetToolContracts(new ToolContractGetArgs());
		ToolContractGetResponse fullResult = tool.GetToolContracts(new ToolContractGetArgs(Detail: "full"));
		int indexLength = JsonSerializer.Serialize(indexResult, options).Length;
		int fullLength = JsonSerializer.Serialize(fullResult, options).Length;

		// Assert
		indexLength.Should().BeLessThan(fullLength / 5,
			because: "the compact index must be a fraction of the full contract payload to justify the defer_loading default");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical compile-creatio contract with explicit preconditions and anti-patterns so callers can decide when compilation is required.")]
	public void ToolContractGet_Should_Return_CompileCreatio_Contract_With_Preconditions_And_AntiPatterns() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			CompileCreatioTool.CompileCreatioToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "compile-creatio is part of the canonical executable contract surface");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(CompileCreatioTool.CompileCreatioToolName);
		contract.Preconditions.Should().NotBeNullOrEmpty(
			because: "the contract must spell out when compilation is actually required");
		contract.Preconditions!.Should().Contain(precondition => precondition.Contains("set-fsm-mode", StringComparison.Ordinal),
			because: "FSM-mode toggles are a canonical trigger for full compilation");
		contract.Preconditions!.Should().Contain(precondition => precondition.Contains("C# schemas", StringComparison.Ordinal),
			because: "C# schema changes are the primary precondition for package compilation");
		contract.Preconditions!.Should().Contain(precondition => precondition.Contains("postpone", StringComparison.Ordinal),
			because: "the contract must require the user to be warned and to confirm-now-or-postpone before compilation (ENG-93157)");
		contract.AntiPatterns.Should().NotBeNullOrEmpty(
			because: "the contract must call out flows where compilation is never required");
		contract.AntiPatterns!.Should().Contain(pattern => pattern.Pattern.Contains(PageUpdateTool.ToolName, StringComparison.Ordinal),
			because: "page-body edits applied through update-page must never be followed by compile-creatio");
		contract.AntiPatterns!.Should().Contain(pattern => pattern.Pattern.Contains(ApplicationCreateTool.ApplicationCreateToolName, StringComparison.Ordinal),
			because: "create-app never requires a follow-up compilation");
	}

	[Test]
	[Category("Unit")]
	[Description("Every argument compile-creatio binds is in its contract: the tool is long-tail, so an agent learns its arguments from get-tool-contract, and a field missing there is a mode nobody can find - process-name was missed that way once.")]
	public void ToolContractGet_CompileCreatio_Should_ListEveryArgumentTheToolBinds() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] boundNames = typeof(CompileCreatioArgs).GetConstructors().Single().GetParameters()
			.Select(parameter => typeof(CompileCreatioArgs).GetProperty(parameter.Name!)!
				.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false)
				.Cast<System.Text.Json.Serialization.JsonPropertyNameAttribute>().Single().Name)
			.ToArray();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(
			new ToolContractGetArgs([CompileCreatioTool.CompileCreatioToolName])).Tools!.Single();

		// Assert
		contract.InputSchema.Properties.Select(field => field.Name).Should().BeEquivalentTo(boundNames,
			because: "the contract and the arguments the tool binds must list the same fields");
		contract.Examples.Should().Contain(example => example.Arguments.ContainsKey("process-name"),
			because: "the process mode needs an example, or an agent keeps reaching for package-name");
		contract.Preconditions!.Should().Contain(precondition => precondition.Contains("pass `process-name`", StringComparison.Ordinal),
			because: "the business-process precondition says which argument a process compile takes");
	}

	[Test]
	[Category("Unit")]
	[Description("The create-app contract requires the navigation placement and audience decision BEFORE the call, because the tool itself places the section in the administrators-only My applications workplace.")]
	public void ToolContractGet_Should_Require_NavigationPlacement_Before_ApplicationCreate() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationCreateTool.ApplicationCreateToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "create-app is part of the canonical executable contract surface");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Preconditions.Should().NotBeNullOrEmpty(
			because: "a live run built the whole app before asking where it belonged, so the requirement must be attached to the call that causes it");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains("BEFORE this call", StringComparison.Ordinal),
			because: "the ordering is the substance of the requirement — asking afterwards makes the user re-decide finished work");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains("System administrators", StringComparison.Ordinal),
			because: "the reason the decision cannot be deferred is that the default placement is visible to administrators only");
		contract.Preconditions!.Should().Contain(
			precondition => precondition.Contains("get-guidance name=workplaces", StringComparison.Ordinal),
			because: "the contract states the requirement; the workplaces guide owns the option set and the write recipes");
		contract.AntiPatterns!.Should().Contain(
			pattern => pattern.Pattern.Contains("THEN ask which workplace", StringComparison.Ordinal),
			because: "the observed failure order must be named as an anti-pattern, not only implied by the precondition");
	}

	[Test]
	[Category("Unit")]
	[Description("The published odata-read contract names every error-code the tool can emit, so an agent can branch on the code instead of matching the English sentence.")]
	public void ToolContractGet_Should_Publish_Every_ODataRead_Error_Code() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] emittedCodes = typeof(ODataReadErrorCodes)
			.GetFields(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)
			.Where(field => field.IsLiteral && field.FieldType == typeof(string))
			.Select(field => (string)field.GetRawConstantValue()!)
			.ToArray();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([ODataReadTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		emittedCodes.Should().NotBeEmpty(
			because: "the reflection that drives this assertion must actually find the codes, or the test would pass vacuously");
		contract.ErrorContract.Codes.Select(code => code.Code).Should().Contain(emittedCodes,
			because: "issue #1407 reports that the contract advertised structured codes the tool never emitted; the published set must cover every code the tool can return");
		string fileModeCodes = tool.GetToolContracts(new ToolContractGetArgs([ODataReadToFileTool.ToolName])).Tools!.Single()
			.OutputContract.Fields.Single(field => field.Name == "error-code").Description;
		string readDescription = typeof(ODataReadTool).GetMethod(nameof(ODataReadTool.Read))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
		string memberDescription = typeof(ODataReadResponse).GetProperty(nameof(ODataReadResponse.ErrorCode))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
		foreach (string list in new[] { fileModeCodes, readDescription, memberDescription }) {
			list.Should().ContainAll(emittedCodes, because: "every hand-written list of the codes must name the same set");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The published odata-read contract advertises the correlation-id and error-code response members core-rules and this tool promise on every call.")]
	public void ToolContractGet_Should_Publish_ODataRead_Diagnostic_Members() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([ODataReadTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(["correlation-id", "error-code"],
			because: "a member an agent is told to branch on has to be discoverable in the contract, which is the only description a non-resident tool ever shows");
		contract.Description.Should().Contain("correlation-id",
			because: "the curated description wins over the [Description] attribute, so the promise has to be stated here as well");
	}

	[Test]
	[Category("Unit")]
	[Description("The odata-read contract warns against filtering on a raw foreign-key column and names the navigation path to use instead.")]
	public void ToolContractGet_Should_Warn_About_Raw_Lookup_Column_Filters() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([ODataReadTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.AntiPatterns!.Should().Contain(pattern => pattern.Why.Contains("navigation path", StringComparison.Ordinal),
			because: "filtering on AccountId instead of Account/Id is the failure issue #1407 reports, and the contract is where an agent can learn it before paying for the round trip");
	}

	[Test]
	[Category("Unit")]
	[TestCase("odata-read")]
	[TestCase("odata-create")]
	[Description("Both odata-read and odata-create contracts carry the shared unregistered-entity anti-pattern derived from the same hint constant, so an agent gets consistent contract-level steering for the routing-error failure both tools can hit.")]
	public void ToolContractGet_Should_Return_Odata_Contract_With_UnregisteredEntity_AntiPattern(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		ToolContractDefinition contract = result.Tools!.Single();
		contract.AntiPatterns.Should().NotBeNullOrEmpty(
			because: $"'{toolName}' funnels through the shared TryDetect routing-error path and must advertise the unregistered-entity anti-pattern");
		contract.AntiPatterns!.Should().Contain(pattern => pattern.Why.Contains(CreatioResponseError.UnregisteredEntityHint, StringComparison.Ordinal),
			because: "the anti-pattern rationale must be derived from the shared UnregisteredEntityHint constant so the two contracts cannot drift from the runtime hint");
		if (toolName == "odata-read") {
			contract.AntiPatterns.Should().Contain(pattern => pattern.Why.Contains("execute-esq", StringComparison.Ordinal),
				because: "odata-read needs the ESQ escape route when the requested schema is not exposed over OData");
		} else {
			contract.AntiPatterns.Should().NotContain(pattern => pattern.Why.Contains("execute-esq", StringComparison.Ordinal),
				because: "odata-create cannot replace a failed create with a read-only ESQ operation");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical execute-esq contract with its required inputs, rows/count/success output, and the get-guidance preferred flow.")]
	public void ToolContractGet_Should_Return_ExecuteEsq_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ExecuteEsqTool.ToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "execute-esq is part of the executable clio MCP contract surface and must be discoverable by contract lookup");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(ExecuteEsqTool.ToolName,
			because: "the contract name must stay stable for callers that bootstrap from the contract tool");
		contract.InputSchema.Required.Should().Contain("query",
			because: "execute-esq cannot run without a SelectQuery");
		contract.InputSchema.Required.Should().Contain("environment-name",
			because: "execute-esq must target a registered environment");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "rows",
			because: "a successful query returns the rows array");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "count",
			because: "a successful query reports the number of returned rows");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "success",
			because: "the envelope must expose the success flag");
		contract.OutputContract.Fields.Should().Contain(field =>
			field.Name == "error-class" && field.Description.Contains("result-too-large", StringComparison.Ordinal),
			because: "the contract must advertise the machine-readable oversized-result recovery signal");
		contract.Description.Should().Contain("get-guidance",
			because: "the contract should steer callers to read the esq guidance before composing a query");
		contract.Description.Should().Contain(ExecuteEsqTool.MaxResponseSizeBytes.ToString(),
			because: "the agent-facing contract must state the executable response budget");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical get-guidance contract so callers can retrieve guidance through a tool instead of docs URI routing.")]
	public void ToolContractGet_Should_Return_Guidance_Get_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			GuidanceGetTool.ToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-guidance is part of the executable clio MCP contract surface");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().BeEmpty(
			because: "a call without a name is answered with the guide catalog, so a host enforcing the contract must accept it");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "name"
				&& field.Description.StartsWith("Optional", StringComparison.Ordinal)
				&& field.Description.Contains("catalog", StringComparison.Ordinal),
			because: "the name stays the documented selector, and the contract says what omitting it returns");
		contract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "name" &&
				field.Description.Contains("page-modification", StringComparison.Ordinal) &&
				field.Description.Contains("page-schema-handlers", StringComparison.Ordinal) &&
				field.Description.Contains("page-schema-validators", StringComparison.Ordinal),
			because: "the contract should advertise the stable guidance-name selector");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "guidance",
			because: "successful lookups should return the resolved article payload");
		contract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "diagnostics" && field.Description.Contains("observed data", StringComparison.Ordinal),
			because: "an agent reading this field must be told by the contract that its content comes from "
				+ "the configured repository rather than from clio");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "catalog",
			because: "name=list is how an agent discovers the active guides");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "available-guides",
			because: "get-guidance no longer returns the unbounded name dump");
		contract.Examples.Any(example =>
			example.Arguments.TryGetValue("name", out object? value)
			&& string.Equals(value?.ToString(), "page-schema-handlers", StringComparison.Ordinal)).Should().BeTrue(
			because: "the contract should advertise the canonical handler guidance lookup example");
		contract.Examples.Any(example =>
			example.Arguments.TryGetValue("name", out object? value)
			&& string.Equals(value?.ToString(), "page-modification", StringComparison.Ordinal)).Should().BeTrue(
			because: "the contract should advertise the canonical general page modification guidance lookup example");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical create-entity-business-rule contract with generated-name rejection, actual response fields, and entity-rule workflow guidance.")]
	public void ToolContractGet_Should_Return_BusinessRuleCreate_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			CreateEntityBusinessRuleTool.BusinessRuleCreateToolName
		], ToolContractShortForm.FullDetail));

		// Assert
		result.Success.Should().BeTrue(
			because: "tool-contract-get should expose the create-entity-business-rule contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().Contain(["environment-name", "package-name", "entity-schema-name", "rules"],
			because: "entity-business-rule creation requires environment package entity and rules payload");
		contract.InputSchema.Validators.Should().Contain(validator =>

				validator.Name == "enum" &&
				validator.Field == "rules[*].condition.logicalOperation",
			because: "the contract should validate the target architecture logicalOperation field");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].condition.conditions[*].comparisonType",
			because: "the contract should validate target-architecture comparisonType fields");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "conditional-field" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression" &&
				validator.Context!.Contains("Omit or null for is-filled-in and is-not-filled-in", StringComparison.Ordinal),
			because: "the contract should advertise the unary-versus-binary rightExpression rule");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "comparison-family" &&
				validator.Field == "rules[*].condition.conditions[*]" &&
				validator.Context!.Contains("date/time left attributes", StringComparison.Ordinal),
			because: "the contract should advertise the numeric and date/time scope of relational comparisons");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "comparison-family" &&
				validator.Code == "unsupported-equality-operands" &&
				validator.Field == "rules[*].condition.conditions[*]" &&
				validator.Context!.Contains("RichText or Image", StringComparison.Ordinal),
			because: "the contract should advertise Creatio's equality limitation for rich text and image columns");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "date-time-constant" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.value" &&
				validator.Context!.Contains("timezone suffix", StringComparison.Ordinal),
			because: "the contract should explicitly require timezone-aware DateTime and Time constants");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "lookup-record" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.value" &&
				validator.Context!.Contains(ODataReadTool.ToolName, StringComparison.Ordinal),
			because: "the contract should tell callers to resolve lookup condition constants with odata-read");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].actions[*].type",
			because: "the contract should validate target-architecture action type fields");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].actions[*].type" &&
				validator.Context!.Contains("set-values", StringComparison.Ordinal),
			because: "the contract should advertise the Set values action type");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-shape" &&
				validator.Field == "rules[*].actions[*].items[*]" &&
				validator.Context!.Contains("forward reference paths like LookupColumn.SourceColumn", StringComparison.Ordinal),
			because: "the contract should advertise AttributeValue source assignments in the current set-values scope");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-constant" &&
				validator.Field == "rules[*].actions[*].items[*].value.value" &&
				validator.Context!.Contains("GUID string constants for Lookup targets", StringComparison.Ordinal),
			because: "the contract should document typed constant payloads for set-values including lookup targets");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-constant" &&
				validator.Context!.Contains("To CLEAR a Lookup target", StringComparison.Ordinal) &&
				validator.Context!.Contains("Other target types reject an empty value", StringComparison.Ordinal),
			because: "the business-rule tools are not resident, so this curated entry is the contract an agent actually reads - ENG-106293 was a discoverability failure and the clearing form must not drift back out of it");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-formula" &&
				validator.Field == "rules[*].actions[*].items[*].value.expression" &&
				validator.Context!.Contains("ExpressionService.svc/Validate", StringComparison.Ordinal),
			because: "the contract should document remote formula validation after expression-schema translation");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "lookup-record" &&
				validator.Field == "rules[*].actions[*].items[*].value.value" &&
				validator.Context!.Contains(ODataReadTool.ToolName, StringComparison.Ordinal),
			because: "the contract should tell callers to resolve lookup set-values constants with odata-read");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "lookup-record" &&
				validator.Field == "rules[*].actions[*].items[*].value.value" &&
				validator.Context!.Contains("Clearing a Lookup resolves no record", StringComparison.Ordinal),
			because: "the same entry must carve out clearing, or it keeps sending agents to look up an Id for a value that names no record");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "set-values-shape" &&
				validator.Context!.Contains("direct-field arithmetic expression", StringComparison.Ordinal),
			because: "the contract should document the current simple direct-field formula scope");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].condition.conditions[*].comparisonType" &&
				validator.Context!.Contains("greater-than-or-equal", StringComparison.Ordinal),
			because: "the contract should advertise the full supported comparison set");
		contract.Defaults.Should().BeEmpty(
			because: "the contract should not have defaults after enabled was removed");
		contract.Aliases.Should().BeEmpty(
			because: "the contract should avoid duplicating rejected aliases already represented by the runtime tool schema");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "succeeded",
			because: "the batch output contract advertises the succeeded count the tool returns");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "failed",
			because: "the batch output contract advertises the failed count");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "results",
			because: "the batch output contract advertises the per-rule results array");
		contract.OutputContract.Kind.Should().Be("business-rule-batch-result",
			because: "create-entity-business-rules returns the batch result payload");
		contract.OutputContract.SuccessField.Should().BeNull(
			because: "batch result payloads do not include a single success field");
		contract.OutputContract.FailureSignals.Should().Contain("failed > 0",
			because: "contract-driven clients should detect batch failures from the failed count");
		contract.OutputContract.FailureSignals.Should().NotContain("success == false",
			because: "create-entity-business-rules does not emit a single success field");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "rule",
			because: "tool-contract-get should not advertise a structured rule payload that create-entity-business-rules does not return");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "package-u-id",
			because: "tool-contract-get should not advertise package identifiers that the create-entity-business-rule tool does not return");
		contract.OutputContract.Fields.Should().NotContain(field => field.Name == "entity-schema-u-id",
			because: "tool-contract-get should not advertise entity identifiers that the create-entity-business-rule tool does not return");
		contract.PreferredFlow.Tools.Should().Equal(
				new[] {
					ApplicationGetListTool.ApplicationGetListToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName,
					ToolContractGetTool.ToolName,
					GuidanceGetTool.ToolName,
					CreateEntityBusinessRuleTool.BusinessRuleCreateToolName
				},
				because: "the contract should advertise app discovery before business-rule creation when the entity belongs to an existing app");
		contract.FallbackFlow.Should().Contain(flow =>
				flow.Tools.SequenceEqual(new[] {
					ApplicationGetListTool.ApplicationGetListToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName,
					FindEntitySchemaTool.FindEntitySchemaToolName,
					DataForgeTool.DataForgeFindTablesToolName,
					GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
					ODataReadTool.ToolName,
					CreateEntityBusinessRuleTool.BusinessRuleCreateToolName
				}),
			because: "the contract should advertise entity discovery through find-entity or Data Forge when the entity is not part of the app context");
		contract.FallbackFlow.Should().Contain(flow =>
				flow.Tools.SequenceEqual(new[] {
					ApplicationCreateTool.ApplicationCreateToolName,
					FindEntitySchemaTool.FindEntitySchemaToolName,
					DataForgeTool.DataForgeFindTablesToolName,
					GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
					CreateEntityBusinessRuleTool.BusinessRuleCreateToolName
				}),
			because: "the contract should advertise the non-existing-application guidance path before rule creation");
		bool hasLookupExample = contract.Examples.Any(example =>
			FirstRule(example) is Dictionary<string, object?> rule
			&& rule.TryGetValue("condition", out object? conditionValue)
			&& conditionValue is Dictionary<string, object?> condition
			&& condition.TryGetValue("conditions", out object? conditionsValue)
			&& conditionsValue is object[] conditions
			&& conditions.Single() is Dictionary<string, object?> predicate
			&& predicate.TryGetValue("rightExpression", out object? rightExpressionValue)
			&& rightExpressionValue is Dictionary<string, object?> rightExpression
			&& rightExpression.TryGetValue("value", out object? lookupValueObject)
			&& lookupValueObject?.ToString() == "00000000-0000-0000-0000-000000000001"
			);
		hasLookupExample.Should().BeTrue(
			because: "the contract should document that lookup constants are passed as raw GUID strings");
		bool hasUnaryExample = contract.Examples.Any(example =>
			FirstRule(example) is Dictionary<string, object?> rule
			&& rule.TryGetValue("condition", out object? conditionValue)
			&& conditionValue is Dictionary<string, object?> condition
			&& condition.TryGetValue("conditions", out object? conditionsValue)
			&& conditionsValue is object[] conditions
			&& conditions.Single() is Dictionary<string, object?> predicate
			&& predicate.TryGetValue("comparisonType", out object? comparisonTypeValue)
			&& comparisonTypeValue?.ToString() == "is-filled-in"
			&& !predicate.ContainsKey("rightExpression"));
		hasUnaryExample.Should().BeTrue(
			because: "the contract should include a unary filled-in example without rightExpression");
		bool hasRelationalExample = contract.Examples.Any(example =>
			FirstRule(example) is Dictionary<string, object?> rule
			&& rule.TryGetValue("condition", out object? conditionValue)
			&& conditionValue is Dictionary<string, object?> condition
			&& condition.TryGetValue("conditions", out object? conditionsValue)
			&& conditionsValue is object[] conditions
			&& conditions.Single() is Dictionary<string, object?> predicate
			&& predicate.TryGetValue("comparisonType", out object? comparisonTypeValue)
			&& comparisonTypeValue?.ToString() == "less-than-or-equal");
		hasRelationalExample.Should().BeTrue(
			because: "the contract should include a relational example for numeric or date/time comparisons");
		bool hasBooleanExample = contract.Examples.Any(example =>
			FirstRule(example) is Dictionary<string, object?> rule
			&& rule.TryGetValue("condition", out object? conditionValue)
			&& conditionValue is Dictionary<string, object?> condition
			&& condition.TryGetValue("conditions", out object? conditionsValue)
			&& conditionsValue is object[] conditions
			&& conditions.Single() is Dictionary<string, object?> predicate
			&& predicate.TryGetValue("rightExpression", out object? rightExpressionValue)
			&& rightExpressionValue is Dictionary<string, object?> rightExpression
			&& rightExpression.TryGetValue("value", out object? constantValue)
			&& constantValue is true);
		hasBooleanExample.Should().BeTrue(
			because: "the contract should include a boolean constant example using a JSON boolean literal");
		bool hasNumericExample = contract.Examples.Any(example =>
			FirstRule(example) is Dictionary<string, object?> rule
			&& rule.TryGetValue("condition", out object? conditionValue)
			&& conditionValue is Dictionary<string, object?> condition
			&& condition.TryGetValue("conditions", out object? conditionsValue)
			&& conditionsValue is object[] conditions
			&& conditions.Single() is Dictionary<string, object?> predicate
			&& predicate.TryGetValue("comparisonType", out object? comparisonTypeValue)
			&& comparisonTypeValue?.ToString() == "greater-than-or-equal"
			&& predicate.TryGetValue("rightExpression", out object? rightExpressionValue)
			&& rightExpressionValue is Dictionary<string, object?> rightExpression
			&& rightExpression.TryGetValue("value", out object? constantValue)
			&& constantValue is 1000000);
		hasNumericExample.Should().BeTrue(
			because: "the contract should include a numeric threshold example using a JSON numeric literal");
		bool hasTimezoneAwareTimeExample = contract.Examples.Any(example =>
			FirstRule(example) is Dictionary<string, object?> rule
			&& rule.TryGetValue("condition", out object? conditionValue)
			&& conditionValue is Dictionary<string, object?> condition
			&& condition.TryGetValue("conditions", out object? conditionsValue)
			&& conditionsValue is object[] conditions
			&& conditions.Single() is Dictionary<string, object?> predicate
			&& predicate.TryGetValue("rightExpression", out object? rightExpressionValue)
			&& rightExpressionValue is Dictionary<string, object?> rightExpression
			&& rightExpression.TryGetValue("value", out object? constantValue)
			&& string.Equals(constantValue?.ToString(), "12:00:00+02:00", StringComparison.Ordinal));
		hasTimezoneAwareTimeExample.Should().BeTrue(
			because: "the contract should show a timezone-aware Time constant example for coding agents");
		bool hasSetValuesExample = contract.Examples.Any(HasSetValuesConstantExample);
		hasSetValuesExample.Should().BeTrue(
			because: "the contract should include a set-values example with text number boolean Date DateTime Time and lookup constants");
		bool hasSetValuesFormulaExample = contract.Examples.Any(HasSetValuesFormulaExample);
		hasSetValuesFormulaExample.Should().BeTrue(
			because: "the contract should include a set-values formula example using direct field names");
		bool hasSetValuesAttributeExample = contract.Examples.Any(HasSetValuesAttributeExample);
		hasSetValuesAttributeExample.Should().BeTrue(
			because: "the contract should include a set-values AttributeValue example using a forward reference source path");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical create-page-business-rule contract with page attribute validation and page-action workflow guidance.")]
	public void ToolContractGet_Should_Return_PageBusinessRuleCreate_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			CreatePageBusinessRuleTool.BusinessRuleCreateToolName
		], ToolContractShortForm.FullDetail));

		// Assert
		result.Success.Should().BeTrue(
			because: "tool-contract-get should expose the create-page-business-rule contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().Contain(["environment-name", "package-name", "rules"],
			because: "page-business-rule creation requires environment package and rules payload");
		contract.InputSchema.Required.Should().NotContain("page-schema-name",
			because: "the page schema may arrive under the accepted 'schema-name' alias, so a client validating against the advertised schema must not reject that call");
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "page-schema-name" && alias.Alias == "schema-name" && alias.Status == "accepted",
			because: "an alias the server honors must be discoverable in the contract agents read before calling");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "enum" &&
				validator.Field == "rules[*].actions[*].type" &&
				validator.Context!.Contains("hide-element", StringComparison.Ordinal) &&
				validator.Context.Contains("show-element", StringComparison.Ordinal) &&
				validator.Context.Contains("make-editable", StringComparison.Ordinal) &&
				validator.Context.Contains("make-read-only", StringComparison.Ordinal) &&
				validator.Context.Contains("make-required", StringComparison.Ordinal) &&
				validator.Context.Contains("make-optional", StringComparison.Ordinal),
			because: "the page rule contract should advertise all supported page actions");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "page-element" &&
				validator.Field == "rules[*].actions[*].items" &&
				validator.Context!.Contains("recursive get-page bundle.viewConfig", StringComparison.Ordinal),
			because: "the contract should direct callers to recursive page element discovery");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "page-attribute" &&
				validator.Field == "rules[*].condition.conditions[*].leftExpression.path",
			because: "page rule conditions must use declared page view-model attributes");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "conditional-field" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression" &&
				validator.Context!.Contains("Omit or null for is-filled-in and is-not-filled-in", StringComparison.Ordinal),
			because: "page rules share the business-rule unary-versus-binary rightExpression contract");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "comparison-family" &&
				validator.Code == "unsupported-relational-operands" &&
				validator.Field == "rules[*].condition.conditions[*]" &&
				validator.Context!.Contains("date/time left attributes", StringComparison.Ordinal),
			because: "page rules share the numeric and date/time scope for relational comparisons");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "date-time-constant" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.value" &&
				validator.Context!.Contains("timezone suffix", StringComparison.Ordinal),
			because: "page rules share the DateTime and Time constant timezone requirement");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "lookup-record" &&
				validator.Field == "rules[*].condition.conditions[*].rightExpression.value" &&
				validator.Context!.Contains(ODataReadTool.ToolName, StringComparison.Ordinal),
			because: "page rules should tell callers to resolve lookup condition constants with odata-read");
		contract.OutputContract.Kind.Should().Be("business-rule-batch-result",
			because: "create-page-business-rules returns the batch result payload");
		contract.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName,
					ToolContractGetTool.ToolName,
					GuidanceGetTool.ToolName,
					CreatePageBusinessRuleTool.BusinessRuleCreateToolName
				},
				because: "the contract should require page discovery before rule creation");
		bool hasHideElementExample = contract.Examples.Any(HasPageActionExample("hide-element"));
		hasHideElementExample.Should().BeTrue(
			because: "the contract should include a hide-element page rule example");
		bool hasShowElementExample = contract.Examples.Any(HasPageActionExample("show-element"));
		hasShowElementExample.Should().BeTrue(
			because: "the contract should include a show-element page rule example");
		bool hasMakeEditableExample = contract.Examples.Any(HasPageActionExample("make-editable"));
		hasMakeEditableExample.Should().BeTrue(
			because: "the contract should include a make-editable page rule example");
		bool hasMakeReadOnlyExample = contract.Examples.Any(HasPageActionExample("make-read-only"));
		hasMakeReadOnlyExample.Should().BeTrue(
			because: "the contract should include a make-read-only page rule example");
		bool hasMakeRequiredExample = contract.Examples.Any(HasPageActionExample("make-required"));
		hasMakeRequiredExample.Should().BeTrue(
			because: "the contract should include a make-required page rule example");
		bool hasMakeOptionalExample = contract.Examples.Any(HasPageActionExample("make-optional"));
		hasMakeOptionalExample.Should().BeTrue(
			because: "the contract should include a make-optional page rule example");
	}

	private static Dictionary<string, object?>? FirstRule(ToolContractExample example) =>
		example.Arguments.TryGetValue("rules", out object? value) && value is object[] { Length: > 0 } rules
			? rules[0] as Dictionary<string, object?>
			: null;

	private static Func<ToolContractExample, bool> HasPageActionExample(string actionType) =>
		example =>
			FirstRule(example) is Dictionary<string, object?> rule
			&& rule.TryGetValue("actions", out object? actionsValue)
			&& actionsValue is object[] actions
			&& actions.OfType<Dictionary<string, object?>>().Any(action =>
				string.Equals(action["type"]?.ToString(), actionType, StringComparison.Ordinal));

	private static bool HasSetValuesConstantExample(ToolContractExample example) {
		if (FirstRule(example) is not Dictionary<string, object?> rule
			|| !rule.TryGetValue("actions", out object? actionsValue)
			|| actionsValue is not object[] actions
			|| actions.SingleOrDefault() is not Dictionary<string, object?> action
			|| !string.Equals(action["type"]?.ToString(), "set-values", StringComparison.Ordinal)
			|| !action.TryGetValue("items", out object? itemsValue)
			|| itemsValue is not object[] items) {
			return false;
		}

		object?[] values = items
			.OfType<Dictionary<string, object?>>()
			.Select(item => item["value"])
			.OfType<Dictionary<string, object?>>()
			.Select(valueExpression => valueExpression["value"])
			.ToArray();
		return values.Contains("Ready")
			&& values.Contains(42)
			&& values.Contains(true)
			&& values.Contains("2025-01-01")
			&& values.Contains("12:00:00+02:00")
			&& values.Contains("2025-01-01T00:00:00Z")
			&& values.Contains("00000000-0000-0000-0000-000000000001");
	}

	private static bool HasSetValuesFormulaExample(ToolContractExample example) {
		if (FirstRule(example) is not Dictionary<string, object?> rule
			|| !rule.TryGetValue("actions", out object? actionsValue)
			|| actionsValue is not object[] actions
			|| actions.SingleOrDefault() is not Dictionary<string, object?> action
			|| !string.Equals(action["type"]?.ToString(), "set-values", StringComparison.Ordinal)
			|| !action.TryGetValue("items", out object? itemsValue)
			|| itemsValue is not object[] items) {
			return false;
		}

		return items
			.OfType<Dictionary<string, object?>>()
			.Select(item => item["value"])
			.OfType<Dictionary<string, object?>>()
			.Any(valueExpression =>
				string.Equals(valueExpression["type"]?.ToString(), "Formula", StringComparison.Ordinal)
				&& string.Equals(valueExpression["expression"]?.ToString(), "UsrEstimatedEffort + UsrExtraEffort",
					StringComparison.Ordinal));
	}

	private static bool HasSetValuesAttributeExample(ToolContractExample example) {
		if (FirstRule(example) is not Dictionary<string, object?> rule
			|| !rule.TryGetValue("actions", out object? actionsValue)
			|| actionsValue is not object[] actions
			|| actions.SingleOrDefault() is not Dictionary<string, object?> action
			|| !string.Equals(action["type"]?.ToString(), "set-values", StringComparison.Ordinal)
			|| !action.TryGetValue("items", out object? itemsValue)
			|| itemsValue is not object[] items) {
			return false;
		}

		return items
			.OfType<Dictionary<string, object?>>()
			.Select(item => item["value"])
			.OfType<Dictionary<string, object?>>()
			.Any(valueExpression =>
				string.Equals(valueExpression["type"]?.ToString(), "AttributeValue", StringComparison.Ordinal)
				&& string.Equals(valueExpression["path"]?.ToString(), "CreatedBy.Age", StringComparison.Ordinal));
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the structured check-settings-health output contract for bootstrap diagnostics.")]
	public void ToolContractGet_Should_Advertise_Settings_Health_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SettingsHealthTool.ToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the check-settings-health contract should be available through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "status",
			because: "bootstrap diagnostics should advertise their high-level health state");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "settings-file-path",
			because: "bootstrap diagnostics should expose the appsettings.json file path");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "repairs-applied",
			because: "bootstrap diagnostics should expose automatic repairs in structured form");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "can-execute-env-tools",
			because: "bootstrap diagnostics should tell callers whether named-environment tools can run");
	}

	[Test]
	[Category("Unit")]
	[Description("The curated get-page output contract describes exactly the properties PageGetResponse can serialize - derived from the TYPE, not from a hand-typed envelope, so a new or renamed property fails this test instead of drifting out of the contract (issue #1185, PR #1351 review).")]
	public void ToolContractGet_Should_Describe_GetPage_Success_Envelope_As_Serialized_By_The_Tool() {
		// Arrange
		ToolContractGetTool tool = new();
		// The oracle is the TYPE, not an instance. A hand-built envelope is a second copy of the very shape
		// this test exists to pin: assigning a new property in PageGetTool.GetPage would leave the copy - and
		// therefore the test - unchanged, and the contract would drift again silently. Reflection over
		// PageGetResponse cannot go stale that way, and it is also immune to the second trap: whether `error`
		// carries WhenWritingNull is a serializer detail of one INSTANCE, while the contract must describe the
		// property either way (the failure path does return it).
		// The CLI/MCP split is declared on the properties themselves ([CliOnlyEnvelopeProperty] on Raw and
		// Bundle) rather than restated here, so a NEW response property is required in the contract by
		// default and only a deliberate CLI-only addition opts out - which is exactly the drift issue #1185
		// reported, made machine-checkable.
		HashSet<string> mcpEnvelopeProperties = typeof(PageGetResponse)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>()?.Condition
				is not JsonIgnoreCondition.Always)
			.Where(property => property.GetCustomAttribute<CliOnlyEnvelopePropertyAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToHashSet(StringComparer.Ordinal);

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageGetTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-page is a curated tool and its contract must resolve");
		ToolContractDefinition pageGetContract = result.Tools!.Single();
		HashSet<string> contractFields = pageGetContract.OutputContract.Fields
			.Select(field => field.Name)
			.ToHashSet(StringComparer.Ordinal);
		contractFields.Should().BeEquivalentTo(mcpEnvelopeProperties,
			because: "the published get-page contract must describe exactly the properties the response type can serialize - the drift between them is the defect reported in issue #1185");
		pageGetContract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "raw" && field.Description.Contains("schema-uid"),
			because: "raw.body is returned inline only by the exact layer read (ENG-109662); the default read materializes it at files.bodyFile");
		contractFields.Should().NotContain("bundle",
			because: "the successful MCP envelope materializes the merged bundle at files.bundleFile instead of inlining it");
		pageGetContract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "files" && field.Description.Contains("bodyFile"),
			because: "callers need the contract to name the property that carries the editable JavaScript source path");
		// PR #1351 review - the INPUT half is derived from PageGetArgs by reflection, not spot-checked. A
		// `Contain(name == "output-directory")` cannot fail for the NEXT property added to the record, which is
		// exactly how this defect arose: OutputDirectory existed and was simply never published. Mirrors the
		// ODataReadArgs oracle above.
		string[] boundPageGetArguments = typeof(PageGetArgs)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();
		boundPageGetArguments.Should().NotBeEmpty(
			because: "an empty reflected set would make the equivalence assertion below pass vacuously");
		boundPageGetArguments.Should().Contain("output-directory",
			because: "PageGetArgs binds the anchor parameter, and it is the one issue #1185 reported as unpublished");
		pageGetContract.InputSchema.Properties.Select(property => property.Name).Should()
			.BeEquivalentTo(boundPageGetArguments,
			because: "the curated contract must advertise every argument the real binder accepts and no stale ones - a spot check leaves the next unpublished property undiscoverable, which is the defect issue #1185 reported");
	}

	[Test]
	[Category("Unit")]
	[Description("TC-U-25: the localize-page contract advertises exactly the arguments LocalizePageArgs binds, requires only schema-name and culture, and describes exactly the fields LocalizePageResponse serializes.")]
	public void GetToolContract_ShouldDescribeLocalizePage_WhenRequested() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] boundArguments = typeof(LocalizePageArgs)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();
		string[] responseFields = typeof(LocalizePageResponse)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([LocalizePageTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(because: "localize-page has a curated contract");
		ToolContractDefinition contract = result.Tools!.Single();
		boundArguments.Should().HaveCount(9, because: "an empty or partial reflected set would make the equivalence below vacuous");
		contract.InputSchema.Properties.Select(property => property.Name).Should().BeEquivalentTo(boundArguments,
			because: "the contract must advertise every argument the binder accepts and no other");
		contract.InputSchema.Required.Should().BeEquivalentTo(["schema-name", "culture"],
			because: "resources and caption are optional; omitting both is the report-only call");
		contract.OutputContract.Fields.Select(field => field.Name).Should().BeEquivalentTo(responseFields,
			because: "the contract must describe exactly the envelope the command returns, so CLI and MCP agree");
		contract.Description.Should().Contain("get-guidance name=page-schema-translation",
			because: "the contract carries the same guidance trigger as the tool description");
		contract.Description.Should().Contain("Languages section",
			because: "the absent-culture failure mode must be stated in the contract");
	}

	[Test]
	[Category("Unit")]
	[Description("The sync-schemas contract states the SysCulture rule for localization maps: an absent culture fails before any save, an inactive one is written with a warning.")]
	public void GetToolContract_ShouldStateCultureRule_WhenSyncSchemasRequested() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName])).Tools!.Single();
		string operations = contract.InputSchema.Properties.Single(property => property.Name == "operations").Description;

		// Assert
		operations.Should().Contain("Languages section (SysCulture)",
			because: "an agent must know that a culture has to exist before it is sent in title-localizations");
		operations.Should().Contain("an inactive one is written with a warning",
			because: "an inactive culture is accepted, which the agent must not read as a failure");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21902: the sync-schemas contract names one way to rebuild a stale OData model - the same batch again - and does not advise compile-creatio.")]
	public void GetToolContract_ShouldAdviseOnlyTheSameBatch_WhenSyncSchemasLeavesODataNotConfirmed() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName])).Tools!.Single();
		string warnings = contract.OutputContract.Fields.Single(field => field.Name == "warnings").Description;

		// Assert
		warnings.Should().Contain("submit the same batch again, unchanged and without `run-again`",
			because: "that call requests the OData rebuild again");
		warnings.Should().NotContain("compile-creatio",
			because: "a full compile does not restore a stale model on .NET");
	}

	[Test]
	[Category("Unit")]
	[Description("A successful get-page envelope whose best-effort checksum probe returned nothing omits the `editable` key entirely, and the contract says so - an agent must read its absence as 'baseline unavailable', not as 'no editable schema exists' (PR #1351 review).")]
	public void ToolContractGet_Should_Document_GetPage_Editable_As_Optional() {
		// Arrange
		ToolContractGetTool tool = new();
		PageGetResponse degradedEnvelope = new() {
			Success = true,
			Page = new PageMetadataInfo { SchemaName = "UsrTaskApp_FormPage" },
			Editable = null,
			Files = new PageGetFilesInfo { BodyFile = "body.js", BundleFile = "bundle.json", MetaFile = "meta.json" }
		};

		// Act
		HashSet<string> serializedKeys = JsonSerializer
			.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(degradedEnvelope))!
			.Keys
			.ToHashSet(StringComparer.Ordinal);
		ToolContractDefinition pageGetContract = tool
			.GetToolContracts(new ToolContractGetArgs([PageGetTool.ToolName])).Tools!.Single();

		// Assert
		serializedKeys.Should().NotContain("editable",
			because: "PageGetResponse.Editable carries JsonIgnore(WhenWritingNull), so a failed checksum probe omits the key rather than writing null");
		serializedKeys.Should().Contain("success",
			because: "the degraded capture is still a SUCCESSFUL get-page - which is exactly why the contract must not promise `editable` unconditionally");
		pageGetContract.OutputContract.Fields.Single(field => field.Name == "editable").Description.Should()
			.Contain("OPTIONAL",
			because: "an agent that reads editable.editableSchemaExists to choose create-vs-update must be told the key can be absent");
		// PR #1351 review - a positive assertion over the text that actually ships. The previous
		// NotContain named a literal present nowhere in the contract, so it could not fail: a rewrite that
		// again promised `editable` unconditionally ("always returns page, files and editable") passed it
		// untouched.
		pageGetContract.Description.Should().Contain("present only when",
			because: "the description must state the CONDITION under which `editable` appears, not merely avoid one phrasing of an unconditional promise");
		pageGetContract.Description.Should().NotContain("always returns",
			because: "no wording of an unconditional promise is acceptable for a best-effort capture");
	}

	[Test]
	[Category("Unit")]
	[Description("The get-page contract states that the tool REPLACES .clio-pages/{schema-name}/ on every call and that the returned paths live on the MCP server host - both are agent-facing consequences the earlier contract omitted (PR #1351 review).")]
	public void ToolContractGet_Should_Disclose_GetPage_Directory_Replacement_And_Path_Locality() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractDefinition pageGetContract = tool
			.GetToolContracts(new ToolContractGetArgs([PageGetTool.ToolName])).Tools!.Single();
		string filesDescription = pageGetContract.OutputContract.Fields.Single(field => field.Name == "files").Description;

		// Assert
		pageGetContract.Description.Should().Contain("REPLACES",
			because: "get-page deletes .clio-pages/{schema-name}/ recursively before rewriting it, so an agent editing body.js in place loses the edit on the next call");
		filesDescription.Should().Contain("deleted and rewritten",
			because: "the field that publishes the edit target must carry the warning about that target being replaced");
		filesDescription.Should().Contain("MCP SERVER host",
			because: "a remote mcp-http client receives absolute paths it cannot open, and the contract must say so rather than silently pointing at an unreachable path");
		// PR #1351 review - what an ordinary MCP session reads is the RESIDENT [Description] on PageGetTool.GetPage
		// that `tools/list` serves, not this curated get-tool-contract entry. Both agent-facing consequences must
		// be in that attribute too, or the two halves of the same contract disagree.
		string residentDescription = typeof(PageGetTool)
			.GetMethod(nameof(PageGetTool.GetPage))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!
			.Description;
		residentDescription.Should().Contain("REPLACES",
			because: "tools/list serves this attribute, so the destroyed-in-place-edit warning has to be here and not only in the curated contract");
		residentDescription.Should().Contain("MCP SERVER host",
			because: "a remote client reading only tools/list must still learn the returned paths are not on its own filesystem");
		residentDescription.Should().Contain("Destructive=false",
			because: "the replacement is confined to the clio-owned .clio-pages scratch tree, and the payload's Destructive=false is only defensible if the description says so");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns maintenance-oriented canonical flows for discovery inspection and canonical page mutation tools.")]
	public void ToolContractGet_Should_Return_Maintenance_Oriented_Canonical_Flows() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationGetListTool.ApplicationGetListToolName,
			PageListTool.ToolName,
			PageGetTool.ToolName,
			PageSyncTool.ToolName,
			PageUpdateTool.ToolName,
			ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
		], ToolContractShortForm.FullDetail));

		// Assert
		result.Success.Should().BeTrue(
			because: "the requested maintenance-oriented contracts are all registered by clio MCP");
		ToolContractDefinition[] contracts = result.Tools!.ToArray();
		ToolContractDefinition applicationListContract = contracts.Single(contract => contract.Name == ApplicationGetListTool.ApplicationGetListToolName);
		applicationListContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					ApplicationGetListTool.ApplicationGetListToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName
				},
				because: "application discovery should flow into application inspection for existing-app edits");
		applicationListContract.Examples.Should().ContainSingle(example =>
				example.Arguments.Keys.SequenceEqual(new[] { "environment-name" }),
			because: "list-apps should advertise the minimal top-level payload explicitly");
		ToolContractDefinition pageListContract = contracts.Single(contract => contract.Name == PageListTool.ToolName);
			pageListContract.PreferredFlow.Tools.Should().Equal(
					new[] {
						PageListTool.ToolName,
						PageGetTool.ToolName,
						PageSyncTool.ToolName,
						PageGetTool.ToolName
					},
					because: "list-pages should advertise the canonical clio page workflow after discovery");
			pageListContract.Aliases.Should().Contain(alias =>
					alias.CanonicalName == "code"
					&& alias.Alias == "app-code"
					&& alias.Status == "rejected",
				because: "list-pages should reject the legacy app-code selector through the canonical contract");
			pageListContract.FallbackFlow.Should().Contain(flow => flow.Tools.SequenceEqual(new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName,
					PageUpdateTool.ToolName,
					PageGetTool.ToolName
				}),
				because: "list-pages should keep the legacy update-page fallback as a single-save sequence after discovery");
		ToolContractDefinition pageGetContract = contracts.Single(contract => contract.Name == PageGetTool.ToolName);
		pageGetContract.Description.Should().Contain("page-modification",
			because: "get-page should route planned body edits to the general page modification guide through the contract surface");
		pageGetContract.Description.Should().NotContain("page-schema-resources",
			because: "get-page should route through the general page-modification guide instead of a localizable-string leaf guide");
		pageGetContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName,
					PageSyncTool.ToolName,
					PageGetTool.ToolName
				},
				because: "get-page should advertise sync-pages as the canonical save path after inspection");
		ToolContractDefinition pageSyncContract = contracts.Single(contract => contract.Name == PageSyncTool.ToolName);
		pageSyncContract.Description.Should().Contain("page-modification",
			because: "sync-pages should route body and resource-payload edits through the general page modification guide");
		pageSyncContract.Description.Should().NotContain("page-schema-resources",
			because: "sync-pages should avoid surfacing localizable-string leaf guidance directly in the broad contract description");
		pageSyncContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageListTool.ToolName,
					PageGetTool.ToolName,
					PageSyncTool.ToolName,
					PageGetTool.ToolName
				},
				because: "sync-pages should advertise itself as the canonical page write path");
		ToolContractDefinition pageUpdateContract = contracts.Single(contract => contract.Name == PageUpdateTool.ToolName);
		pageUpdateContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					PageGetTool.ToolName,
					PageUpdateTool.ToolName,
					PageGetTool.ToolName
				},
				because: "update-page still needs a concrete fallback flow for callers that explicitly require it");
		pageUpdateContract.Deprecations.Should().ContainSingle(deprecation =>
				deprecation.ReplacementTools.SequenceEqual(new[] { PageSyncTool.ToolName }) &&
				deprecation.Message.Contains("fallback"),
			because: "update-page should advertise sync-pages as the canonical replacement");
		pageUpdateContract.FallbackFlow.Should().Contain(flow => flow.Tools.SequenceEqual(new[] {
				PageListTool.ToolName,
				PageGetTool.ToolName,
				PageSyncTool.ToolName,
				PageGetTool.ToolName
			}),
			because: "update-page should point callers back to the canonical sync-pages workflow");
		pageSyncContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "pages" &&
				field.Description.Contains("get-page.files.bodyFile") &&
				field.Description.Contains("localizable string"),
			because: "sync-pages should advertise the materialized body file as the source of page write payloads and clarify resources as localizable strings");
		pageSyncContract.InputSchema.Properties.Should().NotContain(field =>
				field.Name == "pages" &&
				field.Description.Contains("raw.body"),
			because: "get-page no longer returns raw.body over MCP, so sync-pages must not point callers at it");
		pageUpdateContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "body" &&
				field.Description.Contains("get-page.files.bodyFile"),
			because: "update-page should advertise the materialized body file as the source of fallback single-page saves");
		pageUpdateContract.InputSchema.Properties.Single(field => field.Name == "force").Description
			.Should().Contain("explicit checksum is still compared",
				because: "the contract must distinguish skipping the disk baseline from disabling a caller-pinned checksum on redirected writes");
		// validate-page is the third consumer in the get-page handoff. Keep its explicit body-file input pinned so
		// callers do not have to inline or re-escape the materialized page body.
		ToolContractDefinition pageValidateContract = tool
			.GetToolContracts(new ToolContractGetArgs([PageValidateTool.ToolName])).Tools!.Single();
		string pageValidateBodyFileDescription = pageValidateContract.InputSchema.Properties
			.Single(field => field.Name == "body-file").Description;
		pageValidateBodyFileDescription.Should().Contain("get-page",
			because: "the loop is composable when the contract names the file source get-page materializes");
		pageValidateBodyFileDescription.Should().Contain("files.bodyFile",
			because: "callers should pass the exact path returned by get-page without guessing a directory");
		pageValidateBodyFileDescription.Should().NotContain("raw.body",
			because: "get-page no longer returns raw.body over MCP, so validate-page must not point callers at it - the same drift the sync-pages guard above catches");
		pageUpdateContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "resources" &&
				field.Description.Contains("JSON object string"),
			because: "update-page should clarify the concrete resources payload shape");
		pageUpdateContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "validate" &&
				field.Description.Contains("pre-existing"),
			because: "update-page should expose the guarded validation escape hatch in its curated contract");
		pageUpdateContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "mode" &&
				field.Description.Contains("SCHEMA_VALIDATORS", StringComparison.Ordinal) &&
				field.Description.Contains("incoming wins", StringComparison.Ordinal),
			because: "append callers must know that validator declarations merge by type key instead of being discarded");
		ToolContractDefinition modifyColumnContract = contracts.Single(contract => contract.Name == ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName);
		modifyColumnContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
					ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName,
					GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName
				},
				because: "single-column schema edits should inspect current metadata first and read it back after saving");
		modifyColumnContract.FallbackFlow.Should().Contain(flow => flow.Tools.SequenceEqual(new[] {
				SchemaSyncTool.ToolName
			}),
			because: "modify-entity-schema-column should still advertise sync-schemas when the work expands into a multi-step ordered schema plan");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-107381: the create-app-section contract documents the optional package-name precondition and reports the landing package instead of a primary package; get-app-info documents package-role.")]
	public void ToolContractGet_ShouldDescribePackageTargeting_WhenCreateAppSectionAndGetAppInfoAreRequested() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
			ApplicationGetInfoTool.ApplicationGetInfoToolName
		]));

		// Assert
		ToolContractDefinition create = result.Tools!.Single(contract =>
			contract.Name == ApplicationSectionCreateTool.ApplicationSectionCreateToolName);
		create.InputSchema.Properties.Single(field => field.Name == "package-name").Description
			.Should().Contain("current package",
				because: "the argument is only satisfiable when it names the application's current package");
		create.InputSchema.Required.Should().NotContain("package-name", because: "package-name is optional");
		create.OutputContract.Fields.Single(field => field.Name == "package-name").Description
			.Should().Contain("created in",
				because: "the output package is where the section landed, not the app's primary package");
		ToolContractDefinition getInfo = result.Tools!.Single(contract =>
			contract.Name == ApplicationGetInfoTool.ApplicationGetInfoToolName);
		getInfo.OutputContract.Fields.Select(field => field.Name).Should().Contain("package-role",
			because: "get-app-info reports whether the primary or the current package was read");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical existing-app section-create contract with selector rules, scalar validation, defaults, and preferred flow guidance.")]
	public void ToolContractGet_Should_Return_ApplicationSectionCreate_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationSectionCreateTool.ApplicationSectionCreateToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-tool-contract should expose the create-app-section contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
			because: "the requested tool contract should be returned verbatim");
		contract.InputSchema.Required.Should().Contain(["application-code", "caption"],
			because: "section-create requires application-code and caption as the minimal payload");
		contract.InputSchema.Required.Should().NotContain("environment-name",
			because: "environment-name is schema-optional (FR-05a, ENG-93347): passthrough supplies the tenant via the X-Integration-Credentials header, while non-passthrough requiredness is enforced by the resolver at runtime");
		contract.InputSchema.AnyOf.Should().BeNullOrEmpty(
			because: "section-create now uses a single required application-code selector");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "forbid-fields" &&
				validator.Fields!.Contains("title-localizations"),
			because: "the contract should reject localization maps on the scalar section-create tool");
		contract.Defaults.Should().Contain(defaultValue =>
				defaultValue.Name == "with-mobile-pages" &&
				defaultValue.Value == "true",
			because: "section-create should document its mobile-enabled default explicitly");
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "application-code" &&
				alias.Alias == "app-code" &&
				alias.Status == "rejected",
			because: "the contract should reject legacy app-code naming for the section-create tool");
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "application-code" &&
				alias.Alias == "application-id" &&
				alias.Status == "rejected",
			because: "the contract should reject the removed application-id selector explicitly");
		contract.PreferredFlow.Tools.Should().Equal(
				new[] {
					ApplicationGetListTool.ApplicationGetListToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName,
					ApplicationSectionCreateTool.ApplicationSectionCreateToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName
				},
				because: "section-create should advertise the canonical discover-inspect-mutate-verify flow for existing apps");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "section",
			because: "the output contract should advertise the created section payload explicitly");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "entity",
			because: "the output contract should advertise the created or targeted entity payload explicitly");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical existing-app section-update contract with selector rules, scalar partial-update validation, and preferred flow guidance.")]
	public void ToolContractGet_Should_Return_ApplicationSectionUpdate_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-tool-contract should expose the update-app-section contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName,
			because: "the requested tool contract should be returned verbatim");
		contract.InputSchema.Required.Should().Contain(["application-code", "section-code"],
			because: "section-update requires application-code and section-code as the selector payload");
		contract.InputSchema.Required.Should().NotContain("environment-name",
			because: "environment-name is schema-optional (FR-05a, ENG-93347): passthrough supplies the tenant via the X-Integration-Credentials header, while non-passthrough requiredness is enforced by the resolver at runtime");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "caption",
			because: "section-update should advertise caption as an optional mutable field");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "description",
			because: "section-update should advertise description as an optional mutable field");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "icon-id",
			because: "section-update should advertise icon-id as an optional mutable field");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "icon-background",
			because: "section-update should advertise icon-background as an optional mutable field");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "caption-culture",
			because: "TC-U-50: section-update should advertise caption-culture for writing the title in another language (ENG-90576 D11)");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "caption-culture-value",
			because: "TC-U-50: section-update should return the stored caption in the requested culture");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "forbid-fields" &&
				validator.Fields!.Contains("title-localizations"),
			because: "the contract should reject localization maps on the scalar section-update tool");
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "section-code" &&
				alias.Alias == "sectionCode" &&
				alias.Status == "rejected",
			because: "the contract should reject camelCase section selectors in favor of kebab-case");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "previous-section",
			because: "section-update should return the section metadata before the update for auditability");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "section",
			because: "section-update should return the section metadata after the update");
		contract.PreferredFlow.Tools.Should().Equal(
				new[] {
					ApplicationGetListTool.ApplicationGetListToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName,
					ApplicationSectionUpdateTool.ApplicationSectionUpdateToolName
				},
				because: "section-update should advertise the canonical discover-inspect-mutate flow for existing section metadata edits");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical existing-app section-delete contract with environment-name schema-optional (FR-05a, ENG-93347).")]
	public void ToolContractGet_Should_Return_ApplicationSectionDelete_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationSectionDeleteTool.ApplicationSectionDeleteToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-tool-contract should expose the delete-app-section contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(ApplicationSectionDeleteTool.ApplicationSectionDeleteToolName,
			because: "the requested tool contract should be returned verbatim");
		contract.InputSchema.Required.Should().Contain(["application-code", "section-code"],
			because: "section-delete requires application-code and section-code as the selector payload");
		contract.InputSchema.Required.Should().NotContain("environment-name",
			because: "environment-name is schema-optional (FR-05a, ENG-93347): passthrough supplies the tenant via the X-Integration-Credentials header, while non-passthrough requiredness is enforced by the resolver at runtime");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical existing-app section-list contract with environment-name schema-optional (FR-05a, ENG-93347).")]
	public void ToolContractGet_Should_Return_ApplicationSectionGetList_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationSectionGetListTool.ApplicationSectionGetListToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-tool-contract should expose the list-app-sections contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(ApplicationSectionGetListTool.ApplicationSectionGetListToolName,
			because: "the requested tool contract should be returned verbatim");
		contract.InputSchema.Required.Should().Contain(["application-code"],
			because: "section-list requires application-code as the selector payload");
		contract.InputSchema.Required.Should().NotContain("environment-name",
			because: "environment-name is schema-optional (FR-05a, ENG-93347): passthrough supplies the tenant via the X-Integration-Credentials header, while non-passthrough requiredness is enforced by the resolver at runtime");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the inherited lookup override on create-entity-schema columns and sync-schemas operations, and not on create-lookup columns.")]
	public void ToolContractGet_Should_Advertise_Inherited_Lookup_Override_Only_Where_It_Applies() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] requestedTools = [
			SchemaSyncTool.ToolName,
			CreateLookupTool.CreateLookupToolName,
			CreateEntitySchemaTool.CreateEntitySchemaToolName
		];

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(requestedTools, ToolContractShortForm.FullDetail));

		// Assert
		result.Success.Should().BeTrue(because: "all three schema contracts should be served");
		string FieldDescription(string toolName, string fieldName) => result.Tools!
			.Single(contract => contract.Name == toolName)
			.InputSchema.Properties.Single(field => field.Name == fieldName).Description;
		FieldDescription(CreateEntitySchemaTool.CreateEntitySchemaToolName, "columns")
			.Should().Contain("`override: true`",
				because: "create-entity-schema columns must name the flag that redirects an inherited lookup");
		FieldDescription(CreateLookupTool.CreateLookupToolName, "columns")
			.Should().NotContain("override",
				because: "a create-lookup schema has a BaseLookup parent, so the override does not apply to it");
		FieldDescription(SchemaSyncTool.ToolName, "operations")
			.Should().Contain("create-entity `columns` item with `override: true`",
				because: "sync-schemas create-entity accepts the same override column as create-entity-schema");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the full canonical entity-schema contract surface with authoritative flows and metadata from clio.")]
	public void ToolContractGet_Should_Return_Canonical_EntitySchema_Surface() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] requestedTools = [
			SchemaSyncTool.ToolName,
			CreateLookupTool.CreateLookupToolName,
			CreateEntitySchemaTool.CreateEntitySchemaToolName,
			UpdateEntitySchemaTool.UpdateEntitySchemaToolName,
			GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
			GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
			ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
		];

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(requestedTools, ToolContractShortForm.FullDetail));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-tool-contract should expose the full canonical entity/schema MCP surface from clio");
		result.Tools.Should().NotBeNull(
			because: "successful canonical surface lookup should include contract definitions");
		result.Tools!.Select(contract => contract.Name).Should().BeEquivalentTo(requestedTools,
			because: "the canonical entity/schema tool surface should be retrievable as one consistent contract set");
		result.Tools.Should().OnlyContain(contract =>
				contract.OutputContract != null
				&& contract.ErrorContract != null
				&& contract.PreferredFlow != null
				&& contract.FallbackFlow != null,
			because: "each canonical schema tool contract should publish output, error, and flow metadata");
		result.Tools.Should().Contain(contract =>
				contract.Name == SchemaSyncTool.ToolName
				&& contract.PreferredFlow.Tools.SequenceEqual(new[] {
					ApplicationCreateTool.ApplicationCreateToolName,
					SchemaSyncTool.ToolName,
					ApplicationGetInfoTool.ApplicationGetInfoToolName
				}),
			because: "sync-schemas should advertise the canonical batched entity workflow");
		result.Tools.Should().Contain(contract =>
				contract.Name == CreateLookupTool.CreateLookupToolName
				&& contract.PreferredFlow.Tools.SequenceEqual(new[] { SchemaSyncTool.ToolName }),
			because: "create-lookup should advertise sync-schemas as the preferred canonical path");
		result.Tools.Should().Contain(contract =>
				contract.Name == CreateEntitySchemaTool.CreateEntitySchemaToolName
				&& contract.PreferredFlow.Tools.SequenceEqual(new[] { SchemaSyncTool.ToolName }),
			because: "create-entity-schema should advertise sync-schemas as the preferred canonical path");
		result.Tools.Should().Contain(contract =>
				contract.Name == UpdateEntitySchemaTool.UpdateEntitySchemaToolName
				&& contract.PreferredFlow.Tools.SequenceEqual(new[] {
					GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName,
					UpdateEntitySchemaTool.UpdateEntitySchemaToolName,
					GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName
				}),
			because: "update-entity-schema should advertise the canonical inspect-mutate-verify flow");
		ToolContractDefinition createEntityContract = result.Tools.Single(contract =>
			contract.Name == CreateEntitySchemaTool.CreateEntitySchemaToolName);
		createEntityContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "is-virtual" && field.Type == "boolean",
			because: "the standalone create contract must advertise virtual entity creation");
		createEntityContract.Defaults.Should().Contain(defaultValue =>
				defaultValue.Name == "is-virtual" && defaultValue.Value == "false",
			because: "persistent entity creation must remain the documented default");
		createEntityContract.Description.Should().Contain("get-guidance with name virtual-entities",
			because: "the standalone contract should route virtual schema work to its canonical guide");
		ToolContractDefinition syncContract = result.Tools.Single(contract =>
			contract.Name == SchemaSyncTool.ToolName);
		syncContract.Defaults.Should().Contain(defaultValue =>
				defaultValue.Name == "operations[*].is-virtual" && defaultValue.Value == "false",
			because: "batched create-entity operations must document the same persistent default");
		syncContract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "sync-schemas-virtual-entity-seed-rows"
				&& validator.Code == "invalid-workflow-shape",
			because: "the contract must reject seed rows before creating a virtual schema that has no table");
		syncContract.Description.Should().Contain("get-guidance with name virtual-entities",
			because: "the batched contract should route virtual schema work to its canonical guide");
		syncContract.Description.Should().ContainAll(["INLINE seed-rows of a create whose schema was already there are finished", "`not-done`"],
			because: "a caller whose batch was cut off has to learn that the repeat writes the missing rows and names the ones it left out");
		ToolContractDefinition propertiesContract = result.Tools.Single(contract =>
			contract.Name == GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName);
		propertiesContract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "virtual" && field.Type == "boolean",
			because: "schema readback must advertise the virtual flag for verification");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical local binding contract surface with workflow routing and workspace-path validation guidance.")]
	public void ToolContractGet_Should_Return_Canonical_Local_Binding_Surface() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] requestedTools = [
			CreateDataBindingTool.CreateDataBindingToolName,
			AddDataBindingRowTool.AddDataBindingRowToolName,
			RemoveDataBindingRowTool.RemoveDataBindingRowToolName
		];

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(requestedTools));

		// Assert
		result.Success.Should().BeTrue(
			because: "the authoritative local binding surface should be served by clio");
		result.Tools.Should().NotBeNull(
			because: "a successful lookup should return the requested local binding contracts");
		result.Tools!.Select(contract => contract.Name).Should().Equal(requestedTools,
			because: "the response should preserve the requested local binding tool order");

		ToolContractDefinition createContract = result.Tools.Single(contract =>
			contract.Name == CreateDataBindingTool.CreateDataBindingToolName);
		createContract.Description.Should().Contain("data-bindings",
			because: "create-data-binding should route callers to the canonical binding guide");
		createContract.InputSchema.Required.Should().Equal(["package-name", "workspace-path"],
			because: "create-data-binding requires package-name and workspace-path; schema-name is required only without from-environment");
		createContract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "require-schema-name-or-from-environment"
				&& validator.Fields != null
				&& validator.Fields.SequenceEqual(new[] { "schema-name", "from-environment" }),
			because: "the conditional schema-name requirement must stay machine-readable (ENG-106290)");
		createContract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "from-environment-requires-environment-and-binding"
				&& validator.Fields != null
				&& validator.Fields.SequenceEqual(new[] { "from-environment", "environment-name", "binding-name", "schema-name" }),
			because: "from-environment reads the binding from the environment, so it needs both (ENG-106290)");
		createContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "from-environment" && field.Type == "boolean"
				&& field.Description.Contains("platform package export", StringComparison.Ordinal),
			because: "create-data-binding advertises the single-binding route from the environment (ENG-106290)");
		createContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "environment-name" &&
				field.Description.Contains("Required when schema-name is not SysSettings", StringComparison.Ordinal),
			because: "create-data-binding should advertise that runtime schemas require environment-name on the MCP surface");
		createContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "workspace-path" &&
				field.Description.Contains("Absolute local workspace root containing .clio/workspaceSettings.json", StringComparison.Ordinal),
			because: "create-data-binding should canonically describe the local workspace requirement");
		createContract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "require-environment-name-for-runtime-schema"
				&& validator.Code == "missing-required-parameter"
				&& validator.Required == true
				&& validator.Fields != null
				&& validator.Fields.SequenceEqual(new[] { "schema-name", "environment-name" })
				&& validator.Context != null
				&& validator.Context.Contains("SysSettings", StringComparison.Ordinal)
				&& !validator.Context.Contains("SysModule", StringComparison.Ordinal),
			because: "create-data-binding should expose a machine-readable conditional requirement for runtime schemas");
		createContract.Defaults.Should().Contain(defaultValue =>
				defaultValue.Name == "install-type" &&
				defaultValue.Value == "0",
			because: "create-data-binding should advertise the default install-type");
		createContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					CreateDataBindingTool.CreateDataBindingToolName,
					AddDataBindingRowTool.AddDataBindingRowToolName
				},
				because: "create-data-binding should advertise the local create-then-edit artifact flow");
		createContract.FallbackFlow.Should().Contain(flow => flow.Tools.SequenceEqual(new[] {
				SchemaSyncTool.ToolName
			}),
			because: "create-data-binding should point callers back to sync-schemas when lookup work can stay batched");

		ToolContractDefinition addContract = result.Tools.Single(contract =>
			contract.Name == AddDataBindingRowTool.AddDataBindingRowToolName);
		addContract.Description.Should().Contain("data-bindings",
			because: "add-data-binding-row should route callers to the canonical binding guide");
		addContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					CreateDataBindingTool.CreateDataBindingToolName,
					AddDataBindingRowTool.AddDataBindingRowToolName
				},
				because: "add-data-binding-row should advertise the create-then-edit local artifact flow");

		ToolContractDefinition removeContract = result.Tools.Single(contract =>
			contract.Name == RemoveDataBindingRowTool.RemoveDataBindingRowToolName);
		removeContract.Description.Should().Contain("data-bindings",
			because: "remove-data-binding-row should route callers to the canonical binding guide");
		removeContract.InputSchema.Properties.Should().Contain(field => field.Name == "key-value",
			because: "remove-data-binding-row should continue advertising the canonical key-value parameter name");
		removeContract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "workspace-path" &&
				alias.Alias == "workspacePath",
			because: "remove-data-binding-row should reject the camelCase workspace path alias explicitly");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical DB-first binding contract surface with explicit fallback, lifecycle, and failure guidance.")]
	public void ToolContractGet_Should_Return_Canonical_DbFirst_Binding_Surface() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] requestedTools = [
			CreateDataBindingDbTool.CreateDataBindingDbToolName,
			UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName,
			RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName
		];

		// Act
		// In full: the three contracts together are over the inline budget, so a default lookup shortens the largest.
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs(requestedTools, ToolContractShortForm.FullDetail));

		// Assert
		result.Success.Should().BeTrue(
			because: "the authoritative DB-first binding surface should be served by clio");
		result.Tools.Should().NotBeNull(
			because: "a successful lookup should return the requested DB-first binding contracts");
		result.Tools!.Select(contract => contract.Name).Should().Equal(requestedTools,
			because: "the response should preserve the requested DB-first binding tool order");

		ToolContractDefinition createContract = result.Tools.Single(contract =>
			contract.Name == CreateDataBindingDbTool.CreateDataBindingDbToolName);
		createContract.Description.Should().Contain("data-bindings",
			because: "create-data-binding-db should route callers to the canonical binding guide");
		createContract.Description.Should().Contain("every column the binding already stores",
			because: "create-data-binding-db should explain that a re-save keeps the stored columns");
		createContract.Description.Should().Contain("primary key and the columns the rows reference",
			because: "create-data-binding-db should explain which requested columns join the binding metadata");
		createContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					SchemaSyncTool.ToolName
				},
				because: "create-data-binding-db should advertise sync-schemas as the canonical batched path");
		createContract.Deprecations.Should().ContainSingle(
			because: "create-data-binding-db should advertise that it is a fallback or standalone path");
		createContract.Deprecations[0].Message.Should().Contain("fallback",
			because: "the deprecation guidance should explicitly frame create-data-binding-db as a fallback");
		createContract.Deprecations[0].Message.Should().Contain("seed-rows",
			because: "the deprecation guidance should point callers at inline seed-rows inside sync-schemas");
		createContract.Deprecations[0].Message.Should().Contain("direct SQL",
			because: "the deprecation guidance should keep standalone lookup seeding on the MCP surface");
		createContract.Deprecations[0].Message.Should().Contain("get-guidance",
			because: "the deprecation guidance should route callers to the canonical binding guide");
		createContract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "rows" &&
				field.Description.Contains("{\"values\":{\"<column>\":<value>}}", StringComparison.Ordinal) &&
				field.Description.Contains("projected", StringComparison.Ordinal),
			because: "create-data-binding-db should canonically describe the required rows[].values shape");
		createContract.Examples.Should().Contain(example =>
				example.Arguments["rows"] != null &&
				example.Arguments["rows"].ToString()!.Contains("In Progress", StringComparison.Ordinal),
			because: "create-data-binding-db should advertise a realistic multi-row lookup seeding example");

		ToolContractDefinition upsertContract = result.Tools.Single(contract =>
			contract.Name == UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName);
		upsertContract.Description.Should().Contain("data-bindings",
			because: "upsert-data-binding-row-db should route callers to the canonical binding guide");
		upsertContract.Description.Should().Contain("keeps every stored column plus the primary key and the columns of the upsert payload",
			because: "upsert-data-binding-row-db should explain how projected binding metadata is rebuilt");
		upsertContract.PreferredFlow.Tools.Should().Equal(
				new[] {
					CreateDataBindingDbTool.CreateDataBindingDbToolName,
					UpsertDataBindingRowDbTool.UpsertDataBindingRowDbToolName
				},
				because: "upsert-data-binding-row-db should advertise the required create-then-upsert sequence");
		upsertContract.ErrorContract.Codes.Should().Contain(code => code.Code == "binding-not-found",
			because: "upsert-data-binding-row-db should document the missing-binding failure mode");

		ToolContractDefinition removeContract = result.Tools.Single(contract =>
			contract.Name == RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName);
		removeContract.Description.Should().Contain("data-bindings",
			because: "remove-data-binding-row-db should route callers to the canonical binding guide");
		removeContract.Description.Should().Contain("re-saved with every column it stores",
			because: "remove-data-binding-row-db should explain how projected binding metadata is rebuilt after deletion");
		removeContract.Description.Should().Contain("package schema data record",
			because: "remove-data-binding-row-db should document the last-row lifecycle cleanup");
		removeContract.InputSchema.Properties.Should().Contain(field => field.Name == "key-value",
			because: "remove-data-binding-row-db should continue advertising the canonical key-value parameter name");
	}

	private static void AssertDescribesClientUnitSchemaKinds(string text, string surface) {
		text.Should().Contain("client-unit (JavaScript) schemas",
			because: $"{surface} must say the items are client-unit schemas, not only Freedom UI pages (ENG-108051)");
		text.Should().Contain("Freedom UI web and mobile pages",
			because: $"{surface} must name both Freedom UI page kinds the query returns");
		text.Should().Contain("Classic modules and details",
			because: $"{surface} must say Classic schemas come back too, as the SR-01570906 Classic detail did");
		text.Should().Contain("No item carries a type field",
			because: $"{surface} must say an agent cannot read the kind from the item");
		text.Should().Contain("get-page",
			because: $"{surface} must name get-page as the authoritative source of the page kind");
		text.Should().Contain("page.schema-type",
			because: $"{surface} must name the get-page field that carries the page kind");
		text.Should().Contain("unknown",
			because: $"{surface} must name the unknown schema-type case");
		text.Should().Contain("a failed read leaves the type unconfirmed",
			because: $"{surface} must say an unknown or failed get-page read does not confirm a Freedom UI page");
		text.Should().ContainEquivalentOf("get-page replaces .clio-pages",
			because: $"{surface} must warn that the get-page type check replaces the local page copy (review F1)");
		text.Should().Contain("separate output-directory",
			because: $"{surface} must say how to classify without losing in-place edits (review F1)");
		text.Should().Contain("get-client-unit-schema",
			because: $"{surface} must say how to inspect a Classic schema from the listed item");
		text.Should().Contain("clio-run",
			because: $"{surface} must give the route to get-client-unit-schema, which is not in tools/list (review F2)");
		text.Should().Contain("uId as schema-uid",
			because: $"{surface} must say which item field feeds get-client-unit-schema");
	}

	[Test]
	[Category("Unit")]
	[Description("The list-pages description served by tools/list and its get-tool-contract summary describe the results as client-unit schemas of several kinds and name where the kind is confirmed (ENG-108051 AC-1).")]
	public void ListPages_Description_And_Contract_Should_Describe_Client_Unit_Schema_Kinds() {
		// Arrange
		ToolContractGetTool tool = new();
		string residentDescription = typeof(PageListTool)
			.GetMethod(nameof(PageListTool.ListPages))!
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!
			.Description;

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageListTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(because: "the list-pages contract is registered by clio MCP");
		ToolContractDefinition contract = result.Tools!.Single();
		residentDescription.Should().NotContain("Lists Freedom UI pages",
			because: "tools/list must no longer claim every item is a Freedom UI page");
		AssertDescribesClientUnitSchemaKinds(residentDescription, "the resident list-pages description");
		contract.Description.Should().NotContain("Lists Freedom UI pages",
			because: "the curated contract must no longer claim every item is a Freedom UI page");
		AssertDescribesClientUnitSchemaKinds(contract.Description, "the list-pages contract summary");
	}

	[TestCase(ApplicationCreateTool.ApplicationCreateToolName)]
	[TestCase(ApplicationGetInfoTool.ApplicationGetInfoToolName)]
	[Category("Unit")]
	[Description("The pages field of the create-app and get-app-info contracts, read through the same query as list-pages, describes the items the same way (ENG-108051 AC-2).")]
	public void Application_Contract_Pages_Field_Should_Describe_Client_Unit_Schema_Kinds(string toolName) {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		result.Success.Should().BeTrue(because: $"the {toolName} contract is registered by clio MCP");
		string pagesDescription = result.Tools!.Single().OutputContract.Fields
			.Single(field => field.Name == "pages").Description;
		pagesDescription.Should().NotContain("Freedom UI pages using",
			because: $"the {toolName} pages field must no longer claim every item is a Freedom UI page");
		AssertDescribesClientUnitSchemaKinds(pagesDescription, $"the {toolName} pages field");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises enriched get-app-info output fields for installed application identity.")]
	public void ToolContractGet_Should_Advertise_Application_Info_Identity_Fields() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationGetInfoTool.ApplicationGetInfoToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the get-app-info contract should be available through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-id",
			because: "the contract should advertise the installed application identifier");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-name",
			because: "the contract should advertise the installed application display name");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-code",
			because: "the contract should advertise the installed application code");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "application-version",
			because: "the contract should advertise the installed application version");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "schema-name-prefix",
			because: "the contract should advertise the active SchemaNamePrefix so agents know the correct prefix for subsequent schema names");
		contract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "entities" && field.Description.Contains("`virtual`", StringComparison.Ordinal),
			because: "get-app-info should document virtual status within each entity result");
		contract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "entities" &&
				field.Description.Contains("default-value-config", StringComparison.Ordinal) &&
				field.Description.Contains("stable record GUID", StringComparison.Ordinal) &&
				field.Description.Contains("sequence-prefix", StringComparison.Ordinal),
			because: "the get-app-info contract must document the typed column default so a defaulted column round-trips to sync-schemas (issue #969)");
		contract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "entities" &&
				field.Description.Contains("None", StringComparison.Ordinal),
			because: "the contract must tell the agent how to remove a default via source: None (issue #969)");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the sync-schemas default-value fields for columns and update-operations, including the lookup record-GUID Const rule and default removal.")]
	public void ToolContractGet_Should_Advertise_Sync_Schemas_Default_Value_Fields() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SchemaSyncTool.ToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the sync-schemas contract should be available through get-tool-contract");
		ToolContractField operationsField = result.Tools!.Single().InputSchema.Properties
			.Single(field => field.Name == "operations");
		operationsField.Description.Should().Contain("default-value-config",
			because: "the structured default-value field is the primary way to declare a column default and must be discoverable in the contract (issue #969)");
		operationsField.Description.Should().Contain("STABLE RECORD GUID",
			because: "a lookup Const default is the stable record GUID and the contract must say so");
		operationsField.Description.Should().Contain("Sequence",
			because: "Sequence defaults (sequence-prefix + sequence-number-of-chars) are accepted and must be documented");
		operationsField.Description.Should().Contain("SystemValue",
			because: "SystemValue defaults (value-source = system value GUID) are accepted and must be documented");
		operationsField.Description.Should().Contain("None",
			because: "explicit default removal via source: None must be documented");
		operationsField.Description.Should().Contain("default-value-source",
			because: "the legacy Const/None shorthand remains accepted and must stay documented");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises the canonical create-app validators aliases and preferred flow through get-tool-contract.")]
	public void ToolContractGet_Should_Advertise_Application_Create_Canonical_Rules() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationCreateTool.ApplicationCreateToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the create-app contract should be available through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "canonical-main-entity-name",
			because: "create-app should advertise the canonical main entity field in its response shape");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "schema-name-prefix",
			because: "create-app should advertise the active SchemaNamePrefix so agents know the correct prefix for all subsequent schema codes");
		contract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "dataforge" &&
				field.Description.Contains("context-summary", StringComparison.Ordinal),
			because: "create-app should advertise the built-in Data Forge diagnostics block in its response contract");
		contract.InputSchema.Validators.Should().ContainSingle(validator =>
				validator.Name == "forbid-fields"
				&& validator.Fields!.Contains("title-localizations")
				&& validator.Fields.Contains("descriptionLocalizations"),
			because: "create-app should advertise forbidden localization maps through the canonical contract");
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "code"
				&& alias.Alias == "app-code"
				&& alias.Status == "rejected",
			because: "create-app should reject legacy alias parameters through the canonical contract");
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "name"
				&& alias.Alias == "app-name"
				&& alias.Status == "rejected",
			because: "create-app should reject legacy alias parameters through the canonical contract");
		contract.PreferredFlow.Tools.Should().Equal(
			new[] {
				ApplicationCreateTool.ApplicationCreateToolName,
				SchemaSyncTool.ToolName,
				ApplicationGetInfoTool.ApplicationGetInfoToolName
			},
			because: "create-app should advertise the canonical create -> sync-schemas -> refresh flow");
		contract.FallbackFlow.Should().Contain(flow => flow.Tools.SequenceEqual(new[] {
				ApplicationGetListTool.ApplicationGetListToolName,
				ApplicationGetInfoTool.ApplicationGetInfoToolName
			}),
			because: "create-app should advertise the canonical existing-app fallback flow");
		contract.Examples.Should().ContainSingle(example =>
				example.Summary.Contains("top-level payload", StringComparison.Ordinal),
			because: "create-app should advertise the minimal top-level request shape explicitly");
		contract.AntiPatterns.Should().NotBeNullOrEmpty(
			because: "create-app should advertise known anti-patterns so agents avoid wasted round-trips");
		contract.AntiPatterns.Should().Contain(ap =>
				ap.Pattern.Contains("create-app-section", StringComparison.Ordinal) &&
				ap.Why.Contains("canonical-main-entity-name", StringComparison.Ordinal),
			because: "create-app should explicitly warn against the create-app → create-app-section → delete-app-section waste pattern");
		contract.OutputContract.Fields.Should().Contain(field =>
				field.Name == "canonical-main-entity-name" &&
				field.Description.Contains("sync-schemas", StringComparison.Ordinal) &&
				field.Description.Contains("create-app-section", StringComparison.Ordinal),
			because: "canonical-main-entity-name description should guide the agent to use sync-schemas and warn against create-app-section");
		contract.PreferredFlow.Notes.Should().Contain("create-app-section",
			because: "the preferred-flow notes should explicitly warn against calling create-app-section for a single-section app");
		contract.Defaults.Should().Contain(defaultValue =>
				defaultValue.Name == "with-mobile-pages" &&
				defaultValue.Value == "true",
			because: "create-app should document its mobile-enabled default explicitly so the MCP surface stays consistent with create-app-section");
	}

	[Test]
	[Category("Unit")]
	[Description("Verifies that create-app-section preferred-flow notes contain the guard against calling it directly after create-app.")]
	public void ToolContractGet_Should_Advertise_ApplicationSectionCreate_PostCreateApp_Guard() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ApplicationSectionCreateTool.ApplicationSectionCreateToolName
		]));

		// Assert
		ToolContractDefinition contract = result.Tools!.Single();
		contract.PreferredFlow.Notes.Should().Contain("create-app",
			because: "create-app-section preferred-flow should warn that it must not be called directly after create-app for the primary section");
		contract.PreferredFlow.Notes.Should().Contain("canonical-main-entity-name",
			because: "the guard should redirect the agent to canonical-main-entity-name as the correct alternative");
		contract.PreferredFlow.Notes.Should().Contain("second or subsequent",
			because: "the notes should make clear that create-app-section is only for adding additional sections");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the full Data Forge contract surface through explicit lookup while keeping maintenance tools out of the default bootstrap set.")]
	public void ToolContractGet_Should_Return_Full_DataForge_Surface_On_Explicit_Lookup() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] requestedTools = [
			DataForgeTool.DataForgeStatusToolName,
			DataForgeTool.DataForgeFindTablesToolName,
			DataForgeTool.DataForgeFindLookupsToolName,
			DataForgeTool.DataForgeGetRelationsToolName,
			DataForgeTool.DataForgeGetTableColumnsToolName,
			DataForgeTool.DataForgeContextToolName,
			DataForgeTool.DataForgeInitializeToolName,
			DataForgeTool.DataForgeUpdateToolName
		];

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(requestedTools));

		// Assert
		result.Success.Should().BeTrue(
			because: "the full Data Forge surface should remain available through explicit get-tool-contract lookup");
		result.Tools.Should().NotBeNull(
			because: "explicit Data Forge lookup should return the requested contracts");
		result.Tools!.Select(contract => contract.Name).Should().Equal(requestedTools,
			because: "the response should preserve the requested Data Forge tool order");
		result.Tools.Should().Contain(contract =>
				contract.Name == DataForgeTool.DataForgeInitializeToolName &&
				contract.OutputContract.Fields.Any(field => field.Name == "status"),
			because: "the maintenance initialize contract should remain available through explicit lookup");
		result.Tools.Should().Contain(contract =>
				contract.Name == DataForgeTool.DataForgeUpdateToolName &&
				contract.OutputContract.Fields.Any(field => field.Name == "status"),
			because: "the maintenance update contract should remain available through explicit lookup");
		result.Tools.Should().OnlyContain(contract =>
				contract.Description.Contains("Creatio platform version 10.0.0 or later"),
			because: "DataForge contracts should advertise the Creatio platform requirement");
		result.Tools.Should().Contain(contract =>
				contract.Name == DataForgeTool.DataForgeStatusToolName &&
				contract.PreferredFlow != null &&
				contract.PreferredFlow.Notes.Contains("whether Data Forge discovery is available"),
			because: "the dataforge-status preferred flow should explain when to call it");
		ToolContractDefinition columnsContract = result.Tools.Single(contract =>
			contract.Name == DataForgeTool.DataForgeGetTableColumnsToolName);
		columnsContract.Description.Should().Contain("logical columns of a Creatio table",
			because: "dataforge-get-table-columns should advertise the caller-facing result");
		columnsContract.Description.Should().Contain("lookup targets",
			because: "column metadata includes reference-schema hints that callers use during modeling");
		ToolContractDefinition contextContract = result.Tools.Single(contract =>
			contract.Name == DataForgeTool.DataForgeContextToolName);
		contextContract.Description.Should().Contain("compact Data Forge context package",
			because: "dataforge-context should be framed as an aggregated planning result");
		contextContract.Description.Should().Contain("similar tables, lookup matches, relation paths, table columns, and readiness status",
			because: "the contract should list the planning artifacts the caller receives");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns structured unknown tool suggestions when the requested tool name is misspelled.")]
	public void ToolContractGet_Should_Return_Structured_Error_For_Unknown_Tool() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			"update-pgae"
		]));

		// Assert
		result.Success.Should().BeFalse(
			because: "a misspelled tool name should fail contract lookup");
		result.Tools.Should().BeNull(
			because: "no contract payload should be returned when the lookup fails");
		result.Error.Should().NotBeNull(
			because: "the tool should return a structured error envelope for unknown names");
		result.Error!.Code.Should().Be("tool-not-found",
			because: "unknown tool names should map to the tool-not-found error code");
		result.Error.Suggestions.Should().Contain(PageUpdateTool.ToolName,
			because: "the error should suggest the closest matching registered tool name");
		result.Error.Message.Should().Contain("get-tool-contract",
			because: "the tool-not-found message must point the agent at the discovery tool when its guess (and suggestions) miss");
		result.Error.Message.Should().Contain("compact index of every tool",
			because: "the discovery hint must name the cheap compact-index path for in-band recovery");
	}

	[Test]
	[Category("Unit")]
	[Description("Uses the canonical required field name in the modify-entity-schema-column contract.")]
	public void ToolContractGet_Should_Use_Canonical_Required_Key_For_Modify_Entity_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ModifyEntitySchemaColumnTool.ModifyEntitySchemaColumnToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the modify-entity-schema-column contract lookup should succeed");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "required",
			because: "the contract should advertise the canonical required field name");
		contract.InputSchema.Properties.Should().NotContain(field => field.Name == "is-required",
			because: "legacy aliases should not be exposed as canonical request fields");
		contract.Examples.SelectMany(example => example.Arguments.Keys).Should().Contain("required",
			because: "the examples should use the canonical required field name");
		contract.Examples.SelectMany(example => example.Arguments.Keys).Should().NotContain("is-required",
			because: "the examples should not teach callers to use the removed legacy alias");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns field-level validation errors when the request contains blank tool names.")]
	public void ToolContractGet_Should_Return_Field_Level_Error_For_Blank_Tool_Name() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			" "
		]));

		// Assert
		result.Success.Should().BeFalse(
			because: "blank tool names are invalid input");
		result.Error.Should().NotBeNull(
			because: "invalid input should return a structured validation error");
		result.Error!.Code.Should().Be("missing-required-parameter",
			because: "blank tool names should be treated as missing required values");
		result.Error.FieldErrors.Should().ContainSingle(
			because: "the validation error should identify the exact offending entry");
		result.Error.FieldErrors![0].Field.Should().Be("tool-names[0]",
			because: "the field path should point to the blank element inside tool-names");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the get-schema-name-prefix contract so contract-driven clients can discover its input and response shape before invoking it.")]
	public void ToolContractGet_Should_Return_GetSchemaNamePrefix_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SchemaNamePrefixTool.GetSchemaNamePrefixToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-schema-name-prefix is a registered clio MCP tool and its contract should be discoverable through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().Contain("environment-name",
			because: "get-schema-name-prefix requires the target environment to resolve the active SchemaNamePrefix setting");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "schema-name-prefix",
			because: "the contract should advertise the schema-name-prefix field so callers know how to read the returned prefix");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "success",
			because: "the contract should advertise the success field so callers can detect failures structurally");
		contract.Examples.Should().NotBeEmpty(
			because: "the contract should include at least one example showing the minimal required input shape");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns structured invalid-parameter-alias error when caller sends camelCase legacy aliases instead of tool-names")]
	public void ToolContractGet_Should_Return_Alias_Error_For_Legacy_CamelCase_Args() {
		ToolContractGetTool tool = new();
		var element = System.Text.Json.JsonDocument.Parse("\"list-pages\"").RootElement;
		ToolContractGetArgs args = new() {
			ExtensionData = new System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement> {
				["toolName"] = element
			}
		};

		ToolContractGetResponse result = tool.GetToolContracts(args);

		result.Success.Should().BeFalse(
			because: "unknown args should not silently fall back to listing all tools");
		result.Error.Should().NotBeNull(
			because: "legacy alias failures should return structured error details");
		result.Error!.Code.Should().Be("invalid-parameter-alias",
			because: "legacy camelCase args should be reported as alias errors");
		result.Error.Message.Should().Contain("tool-names",
			because: "the error should teach the caller the canonical argument name");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns structured error listing valid args when caller sends an entirely unknown key")]
	public void ToolContractGet_Should_Report_Unknown_Args_With_Valid_List() {
		ToolContractGetTool tool = new();
		var element = System.Text.Json.JsonDocument.Parse("\"list-pages\"").RootElement;
		ToolContractGetArgs args = new() {
			ExtensionData = new System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement> {
				["foo"] = element
			}
		};

		ToolContractGetResponse result = tool.GetToolContracts(args);

		result.Success.Should().BeFalse(
			because: "unknown args should not silently fall back to listing all tools");
		result.Error!.Message.Should().Contain("'foo'",
			because: "unknown args should be quoted back so the caller sees what was rejected");
		result.Error.Message.Should().Contain("tool-names",
			because: "the error should point to the canonical valid args");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves contracts from a flat top-level 'tool-names' array sent without the nested 'args' wrapper (field-test defect #4).")]
	public void ToolContractGet_Should_Resolve_Contracts_From_Flat_ToolNames() {
		// Arrange
		ToolContractGetTool tool = new();
		JsonElement flat = JsonDocument.Parse("[\"get-tool-contract\"]").RootElement;
		ToolContractGetArgs args = new() {
			ExtensionData = new Dictionary<string, JsonElement> {
				["tool-names"] = flat
			}
		};

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(args);

		// Assert
		result.Success.Should().BeTrue(
			because: "a flat top-level 'tool-names' (no nested 'args' wrapper) must resolve contracts instead of failing");
		result.Tools.Should().ContainSingle(contract => contract.Name == ToolContractGetTool.ToolName,
			because: "the flat-shape tool name must resolve to its contract");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves named contracts from a flat 'tool-names' sent alongside a co-key 'detail' (no nested 'args' wrapper) instead of mis-reporting 'tool-names' as an unknown arg.")]
	public void ToolContractGet_Should_Resolve_Contracts_From_Flat_ToolNames_When_Detail_CoKey_Present() {
		// Arrange
		ToolContractGetTool tool = new();
		JsonElement flatNames = JsonDocument.Parse("[\"get-tool-contract\"]").RootElement;
		JsonElement flatDetail = JsonDocument.Parse("\"full\"").RootElement;
		ToolContractGetArgs args = new() {
			ExtensionData = new Dictionary<string, JsonElement> {
				["tool-names"] = flatNames,
				["detail"] = flatDetail
			}
		};

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(args);

		// Assert
		result.Success.Should().BeTrue(
			because: "a co-present flat 'detail' key must not block recovery of flat 'tool-names'");
		result.Error.Should().BeNull(
			because: "the canonical 'tool-names' key must never be reported as an unknown arg when a 'detail' co-key is present");
		result.Tools.Should().ContainSingle(contract => contract.Name == ToolContractGetTool.ToolName,
			because: "named tool-names must resolve their full contract even when 'detail' is also supplied");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves a contract from a flat scalar 'name' sent without the nested 'args' wrapper (field-test defect #4).")]
	public void ToolContractGet_Should_Resolve_Contract_From_Flat_Name_Scalar() {
		// Arrange
		ToolContractGetTool tool = new();
		JsonElement flat = JsonDocument.Parse("\"get-tool-contract\"").RootElement;
		ToolContractGetArgs args = new() {
			ExtensionData = new Dictionary<string, JsonElement> {
				["name"] = flat
			}
		};

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(args);

		// Assert
		result.Success.Should().BeTrue(
			because: "a flat scalar 'name' must resolve a single contract instead of failing");
		result.Tools.Should().ContainSingle(contract => contract.Name == ToolContractGetTool.ToolName,
			because: "the flat 'name' value must resolve to its contract");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the helpful 'Expected args shape' hint for a genuinely-unknown wrong-shape key instead of an opaque error (field-test defect #4).")]
	public void ToolContractGet_Should_Return_Expected_Shape_Hint_For_Wrong_Shape() {
		// Arrange
		ToolContractGetTool tool = new();
		JsonElement element = JsonDocument.Parse("\"list-pages\"").RootElement;
		ToolContractGetArgs args = new() {
			ExtensionData = new Dictionary<string, JsonElement> {
				["wrong-shape"] = element
			}
		};

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(args);

		// Assert
		result.Success.Should().BeFalse(
			because: "an unknown key is not a recoverable flat shape");
		result.Error!.Message.Should().Contain("Expected args shape",
			because: "the wrong-shape path must surface the helpful expected-shape hint rather than an opaque error");
		result.Error.Message.Should().Contain("tool-names",
			because: "the hint must teach the canonical tool-names array shape");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical create-sys-setting contract with reference-schema-name as an input field and warning in the output envelope.")]
	public void ToolContractGet_Should_Return_CreateSysSetting_Contract_With_ReferenceSchemaName_And_Warning() {
		ToolContractGetTool tool = new();

		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SysSettingCreateTool.CreateSysSettingToolName
		]));

		result.Success.Should().BeTrue(
			because: "create-sys-setting is part of the executable clio MCP contract surface");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "reference-schema-name",
			because: "the contract must advertise reference-schema-name so contract-driven clients can discover the Lookup creation path");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "warning",
			because: "the contract must advertise the optional partial-success warning that the tool actually returns when the row is created but the initial value cannot be applied");
		contract.InputSchema.Properties.Select(field => field.Name).Should().NotContain("Binary",
			because: "Binary is intentionally excluded from the advertised value-type-name surface");
	}

	[Test]
	[Category("Unit")]
	[Description("The create-sys-setting contract tells callers that the setting exists only on the target environment and routes shipping it with a package through the SysSettings / SysSettingsValue binding pair.")]
	public void ToolContractGet_Should_Return_CreateSysSetting_Contract_With_Package_Binding_Flow() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SysSettingCreateTool.CreateSysSettingToolName
		]));

		// Assert
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Description.Should().Contain("exists only on the target environment",
			because: "an agent that stops after create-sys-setting ships package code that reads a setting the next environment does not have");
		contract.Description.Should().Contain("name=sys-settings",
			because: "the description must route to the guide that owns the shipping procedure");
		contract.PreferredFlow.Tools.Should().Equal(
			[
				SysSettingCreateTool.CreateSysSettingToolName,
				SysSettingUpdateTool.UpdateSysSettingToolName,
				CreateDataBindingDbTool.CreateDataBindingDbToolName,
				ReadDataBindingDbTool.ReadDataBindingDbToolName
			],
			because: "the preferred flow must continue past the environment write to the package bindings and their read-back");
		contract.PreferredFlow.Notes.Should().ContainAll(
			["SysSettings_<Code>", "SysSettingsValue_<Code>", "binding-name", "TextValue", "set the value first"],
			because: "the notes must carry the binding names and the two rules whose omission makes the binding fail or ship an empty value");
		contract.Description.Should().Contain("For SecureText, ship only SysSettings_<Code>",
			because: "an agent that reads only the contract must not ship a value encrypted by the source environment");
		contract.PreferredFlow.Notes.Should().Contain("re-run create-data-binding-db for SysSettingsValue_<Code>",
			because: "the value binding is a snapshot, so a changed value ships only after it is bound again");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the update-sys-setting-definition contract: required environment-name and code, the four properties and dry-run, the result envelope fields and the get-then-update flow.")]
	public void ToolContractGet_Should_Return_UpdateSysSettingDefinition_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SysSettingDefinitionUpdateTool.UpdateSysSettingDefinitionToolName
		]));

		// Assert
		result.Success.Should().BeTrue(because: "the long-tail tool is reachable only through its contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.InputSchema.Required.Should().BeEquivalentTo(["environment-name", "code"],
			because: "every other argument is optional");
		contract.InputSchema.Properties.Select(property => property.Name).Should().BeEquivalentTo(
			["environment-name", "code", "name", "description", "is-cacheable", "is-personal", "dry-run"],
			because: "the contract lists exactly the arguments the tool accepts");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["status", "changed", "before", "after", "value-unchanged", "user-or-role-value-count",
				"duplicate-name-codes", "package-bindings", "warnings", "correlation-id"],
			because: "an agent reads the facts and warnings from these fields");
		contract.Description.Should().Contain("Never changes the value",
			because: "the contract must keep the value boundary visible");
		contract.PreferredFlow!.Tools.Should().Equal(
			[SysSettingGetTool.GetSysSettingToolName, SysSettingDefinitionUpdateTool.UpdateSysSettingDefinitionToolName],
			because: "the setting is read before it is changed");
		contract.PreferredFlow.Notes.Should().Contain("read-data-binding-db",
			because: "an unverified binding is checked before its package is changed");
		contract.Examples.Should().ContainSingle(because: "the contract shows one rename");
	}

	[Test]
	[Category("Unit")]
	[Description("Every status and warning kind update-sys-setting-definition can return is named in its contract, so the hand-written lists cannot fall behind the constants.")]
	public void ToolContractGet_ShouldNameEveryDefinitionStatusAndWarningKind_WhenNewOnesAreAdded() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] statuses = ConstantValues(typeof(SysSettingDefinitionStatuses));
		string[] warningKinds = ConstantValues(typeof(SysSettingDefinitionWarningKinds));

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([
			SysSettingDefinitionUpdateTool.UpdateSysSettingDefinitionToolName
		])).Tools!.Single();

		// Assert
		string[] statusTokens = KebabTokens(contract.OutputContract.Fields.Single(field => field.Name == "status").Description);
		string[] warningTokens = KebabTokens(contract.OutputContract.Fields.Single(field => field.Name == "warnings").Description);
		statuses.Should().NotBeEmpty(because: "the reflection must find the status constants");
		statusTokens.Should().Contain(statuses,
			because: "an agent branches on the status, and a status missing from the contract has no documented meaning");
		warningKinds.Should().NotBeEmpty(because: "the reflection must find the warning-kind constants");
		warningTokens.Should().Contain(warningKinds,
			because: "an agent reports each warning kind, and an unlisted kind reads as an unknown one");
	}

	// Whole kebab-case words, so a kind that is the prefix of another (duplicate-name, duplicate-name-not-checked)
	// is not found inside the longer one.
	private static string[] KebabTokens(string text) =>
		Regex.Matches(text, "[a-z]+(?:-[a-z]+)*", RegexOptions.None, RegexTimeout)
			.Select(match => match.Value)
			.ToArray();

	private static string[] ConstantValues(Type holder) =>
		holder.GetFields(BindingFlags.Public | BindingFlags.Static)
			.Where(field => field.IsLiteral && field.FieldType == typeof(string))
			.Select(field => (string)field.GetRawConstantValue()!)
			.ToArray();

	[Test]
	[Category("Unit")]
	[Description("The get-sys-setting contract lists the definition fields the tool now returns with the value.")]
	public void ToolContractGet_Should_List_Definition_Fields_In_GetSysSetting_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SysSettingGetTool.GetSysSettingToolName
		]));

		// Assert
		result.Tools!.Single().OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["id", "name", "description", "value-type-name", "reference-schema-name", "is-cacheable", "is-personal",
				"is-ssp-available"],
			because: "an agent reads the stored properties before it changes them");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical list-sys-settings contract documenting that Binary settings are listed (value shown as <binary>) and written via value-file-path.")]
	public void ToolContractGet_Should_Return_ListSysSettings_Contract_With_Binary_Note() {
		ToolContractGetTool tool = new();

		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			SysSettingsListTool.ListSysSettingsToolName
		]));

		result.Success.Should().BeTrue(
			because: "list-sys-settings is part of the executable clio MCP contract surface");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Description.Should().Contain("Binary",
			because: "the description must call out Binary handling so contract-driven clients understand how those entries behave in the list");
		contract.Description.Should().Contain("value-file-path",
			because: "the description must point callers at the write path (update-sys-setting with value-file-path) since Binary values are listed but shown as <binary>, not readable");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical install-gate contract so an MCP-only agent can discover the cliogate remediation tool.")]
	public void ToolContractGet_Should_Return_InstallGate_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			InstallGateTool.InstallGateToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "install-gate must be discoverable through get-tool-contract so gate-dependent flows are completable from MCP");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(InstallGateTool.InstallGateToolName,
			because: "the requested tool contract should be returned verbatim");
		contract.InputSchema.Required.Should().ContainSingle(required => required == "environment-name",
			because: "install-gate targets one registered environment");
		contract.OutputContract.Kind.Should().Be("command-execution-result",
			because: "install-gate returns the standard command execution result payload");
		contract.PreferredFlow.Tools.Should().Equal(
			new[] {
				InstallGateTool.InstallGateToolName,
				RestoreWorkspaceTool.RestoreWorkspaceToolName
			},
			because: "the contract should advertise installing the gate before retrying the gate-dependent flow");
		contract.Description.Should().Contain("ASK THE USER BEFORE EVERY CALL",
			because: "an agent that reads only the contract must also learn that the install needs the user's approval");
		contract.Description.Should().Contain("restarts the site",
			because: "the contract must say why the approval is needed");
		contract.Preconditions.Should().Contain(precondition => precondition.Contains("approved", StringComparison.Ordinal),
			because: "the user's approval is a precondition of the call, not something the refusal implies");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical install-process-builder contract, whose flow stops at itself and whose rationale must not claim the tool can tell which build is serving.")]
	public void ToolContractGet_Should_Return_InstallProcessBuilder_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			InstallProcessBuilderTool.InstallProcessBuilderToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "install-process-builder is non-resident, so this curated contract is the only "
				+ "description of the remediation an agent ever receives");
		ToolContractDefinition contract = result.Tools!.Single();
		// The CURATED string, which is what an agent actually reads: install-process-builder is deliberately
		// non-resident, so it is never in tools/list and this contract is its only description. The tool's
		// [Description] attribute is NOT merged in - a change made there alone ships invisible, which is what
		// happened when the downgrade refusal was added and this contract kept saying the tool always installs.
		// The E2E pins the same claims, but E2E is advisory and cannot fail a merge.
		string curatedDescription = Regex.Replace(contract.Description, @"\s+", " ", RegexOptions.None, RegexTimeout);
		curatedDescription.Should().MatchRegex(@"(?i)\brefuses\b[^.]*\bnewer\b",
			because: "a case where the tool does NOT install must be discoverable, or an agent meets the refusal "
				+ "as a surprise. There are TWO — an environment already ahead, and a malformed bundled version "
				+ "— and this regex covers the first; the second is pinned below. Do not reword either into a "
				+ "claim that exactly one exists: the contract said that after the second refusal shipped");
		curatedDescription.Should().MatchRegex(@"(?i)update clio",
			because: "stating the refusal without the remedy just produces a retry loop");
		curatedDescription.Should().NotMatchRegex(@"(?i)no skip|always installs|never refuses",
			because: "the contradicting claim is the regression that actually shipped; a positive-match-only "
				+ "guard stays green while the same description asserts both halves");
		curatedDescription.Should().NotMatchRegex(@"(?i)\b(one|1) (case|exception)\b|but one\b",
			because: "there are TWO refusals now. The 'exactly one' framing survived the first refusal being "
				+ "added and had to be caught in review twice, so it is banned rather than trusted to whoever "
				+ "edits this string next");
		curatedDescription.Should().MatchRegex(@"(?i)pre-release suffix",
			because: "the second refusal is reachable from MCP — the tool builds its own options and Force "
				+ "defaults to false — so an agent that meets it must find it in the only description it gets");
		curatedDescription.Should().NotMatchRegex(@"(?i)--force",
			because: "the contract must not hand an agent the literal bypass invocation right after telling it "
				+ "not to work around the refusal");
		// The no-duration guard has to live on THIS surface too, and the same reasoning as above applies with
		// more force: the tool is non-resident, so the curated contract is the only description an agent ever
		// receives, and a figure quoted here reaches the user as a promise about a duration that is a property
		// of the target, not of clio. The patterns are shared with InstallProcessBuilderToolTests rather than
		// restated, because two copies of a ban drift and the [Description] copy already proved that a claim
		// can walk past a guard phrased slightly differently.
		curatedDescription.Should().NotMatchRegex(InstallProcessBuilderToolTests.DurationRangePattern,
			because: "an agent once read '~15-75 s' out of a description and repeated it to a user as a "
				+ "promise; elapsed time depends on the target's configuration size, host and load");
		curatedDescription.Should().NotMatchRegex(InstallProcessBuilderToolTests.DurationFigurePattern,
			because: "a single figure is the same promise as a range, only harder to spot");
		curatedDescription.Should().MatchRegex(InstallProcessBuilderToolTests.AskBeforeEveryCallPattern,
			because: "ENG-102116: this contract is the only description a caller of the non-resident tool gets, "
				+ "and clio-run collapses its Destructive annotation, so a host that auto-allows clio-run runs it "
				+ "unprompted: the consent rule has to be stated here or nowhere");
		curatedDescription.Should().MatchRegex(InstallProcessBuilderToolTests.ConfigurationBuildAndRestartPattern,
			because: "the cost the user is asked to accept must be named, not implied");
		curatedDescription.Should().NotMatchRegex(InstallProcessBuilderToolTests.RefusalAsPermissionPattern,
			because: "a refusal means the install is needed, never that the user approved it");
		contract.Preconditions.Should().Contain(precondition => precondition.Contains(InstallProcessBuilderToolTests.ApprovalPreconditionMarker),
			because: "an agent checking preconditions before the call must meet the approval among them");
		contract.PreferredFlow.Notes.Should().NotMatchRegex(
			InstallProcessBuilderToolTests.DurationRangePattern,
			because: "the flow notes are read alongside the description and carry the same weight, so a "
				+ "duration banned from one must not be reachable through the other");
		contract.PreferredFlow.Notes.Should().NotMatchRegex(
			InstallProcessBuilderToolTests.DurationFigurePattern,
			because: "same surface, same promise — a figure here is what an agent quotes when the description "
				+ "declines to give one");
		contract.Name.Should().Be(InstallProcessBuilderTool.InstallProcessBuilderToolName,
			because: "the requested tool contract should be returned verbatim");
		contract.InputSchema.Required.Should().ContainSingle(required => required == "environment-name",
			because: "the package ships inside clio, so the target environment is the only thing to supply");
		contract.PreferredFlow.Tools.Should().Equal(
			new[] { InstallProcessBuilderTool.InstallProcessBuilderToolName },
			because: "the flow must stop at this tool: any of the gated process tools may have sent "
				+ "the caller here, so the contract cannot name which call to retry");
		// A CLAIM-shaped guard, not a phrase ban — and note what CANNOT work here. The previous form banned
		// the literal "which build is serving", and a reworded copy walked past it: the shipped note went
		// back to "the NEW build is serving: it compares the version the serving build reports against the
		// one it installed", so this test and its E2E mirror both passed green over the one claim they exist
		// to block. Widening the ban to "which build" is WRONG too: a correct note has to be able to say
		// "does not prove WHICH build is serving", and a regex cannot tell an assertion from its negation.
		// So ban only the verb no correct phrasing needs — both false versions claimed a COMPARISON — and
		// separately require the limit to be stated, which catches the other failure mode: silence.
		contract.PreferredFlow.Notes.Should().NotMatchRegex(@"(?i)compar",
			because: "the tool compares nothing: the probe is the package's ungated Ping, which proves an "
				+ "assembly exists and answers, not which sources it was built from. A version-reporting "
				+ "operation was built for that and DROPPED — for a source-only package the reported version "
				+ "could only come from a hand-maintained duplicate in the shipped sources, since the assembly "
				+ "version belongs to the platform and descriptor.json never reaches the target's build "
				+ "directory (both measured on a stand)");
		contract.PreferredFlow.Notes.Should().MatchRegex(@"(?i)does not prove|stale|only once the functionality",
			because: "banning the false claim is not sufficient — the note must positively carry the LIMIT, or "
				+ "the next rewrite satisfies the ban by saying nothing at all and an agent is left assuming "
				+ "the strong reading again");
	}
	[Test]
	[Category("Unit")]
	[Description("Exposes curated contracts for the deploy lifecycle tools so the most consequential tools are discoverable.")]
	public void ToolContractGet_Should_Return_Curated_Lifecycle_Contracts() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] requestedTools = [
			AssertInfrastructureTool.AssertInfrastructureToolName,
			ShowPassingInfrastructureTool.ShowPassingInfrastructureToolName,
			FindEmptyIisPortTool.FindEmptyIisPortToolName,
			InstallerCommandTool.DeployCreatioToolName,
			RestoreWorkspaceTool.RestoreWorkspaceToolName,
			PushWorkspaceTool.PushWorkspaceToolName
		];

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(requestedTools));

		// Assert
		result.Success.Should().BeTrue(
			because: "all six deploy lifecycle tools must be discoverable through get-tool-contract");
		result.Tools!.Select(contract => contract.Name).Should().BeEquivalentTo(requestedTools,
			because: "the curated lifecycle contract set should be retrievable as one consistent set");

		ToolContractDefinition deploy = result.Tools!.Single(contract =>
			contract.Name == InstallerCommandTool.DeployCreatioToolName);
		deploy.InputSchema.Required.Should().Equal(["siteName", "zipFile"],
			because: "deploy-creatio can select a local IIS port from the configured range when sitePort is omitted");
		deploy.OutputContract.Kind.Should().Be("command-execution-result",
			because: "deploy-creatio returns the standard command execution result payload");
		deploy.PreferredFlow.Tools.Should().Equal(
			new[] {
				AssertInfrastructureTool.AssertInfrastructureToolName,
				ShowPassingInfrastructureTool.ShowPassingInfrastructureToolName,
				InstallerCommandTool.DeployCreatioToolName
			},
			because: "deploy-creatio should advertise the required preflight without making optional port inspection mandatory");
		deploy.Preconditions.Should().NotBeNullOrEmpty(
			because: "the most consequential tool must spell out its preconditions");

		ToolContractDefinition restore = result.Tools!.Single(contract =>
			contract.Name == RestoreWorkspaceTool.RestoreWorkspaceToolName);
		restore.InputSchema.Required.Should().Contain(["environment-name", "workspace-path"],
			because: "restore-workspace needs the environment and the local workspace path");
		restore.Preconditions.Should().Contain(precondition =>
			precondition.Contains("cliogate", StringComparison.Ordinal) &&
			precondition.Contains("install-gate", StringComparison.Ordinal),
			because: "restore-workspace should tell callers how to satisfy the cliogate prerequisite");
		restore.Description.Should().Contain("the packages are restored without them",
			because: "a missing cliogate is a warning on a successful restore, not a failure, and the caller must expect that");
		restore.Description.Should().Contain("ask the user first",
			because: "the install that the warning names restarts the site");
		restore.Description.Should().Contain("workspaceSettings.json",
			because: "the contract should not imply that restore-workspace downloads every package in the environment");
		restore.Preconditions.Should().Contain(precondition =>
			precondition.Contains("none are eligible", StringComparison.Ordinal) &&
			precondition.Contains("does not clear or delete", StringComparison.Ordinal),
			because: "callers should understand the successful warning and directory-preservation behavior before invoking restore-workspace");

		ToolContractDefinition assert = result.Tools!.Single(contract =>
			contract.Name == AssertInfrastructureTool.AssertInfrastructureToolName);
		assert.InputSchema.Properties.Should().BeEmpty(
			because: "assert-infrastructure takes no parameters");
		assert.OutputContract.Fields.Should().Contain(field => field.Name == "database-candidates",
			because: "assert-infrastructure should advertise the normalized database candidates it returns");
	}
	[Test]
	[Category("Unit")]
	[Description("Falls back to a schema-derived contract for a registered tool that has no curated contract instead of returning tool-not-found.")]
	public void ToolContractGet_Should_Fall_Back_To_Schema_For_Uncurated_Registered_Tool() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			DownloadConfigurationTool.DownloadConfigurationByEnvironmentToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "a registered-but-uncurated tool should resolve through the input-schema fallback");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(DownloadConfigurationTool.DownloadConfigurationByEnvironmentToolName,
			because: "the fallback should return the requested tool verbatim");
		contract.Description.Should().Contain("Auto-generated from the tool input schema",
			because: "the fallback contract should mark itself as schema-derived so callers know it is uncurated");
		contract.InputSchema.Properties.Select(field => field.Name).Should().Contain(["environment-name", "workspace-path"],
			because: "the fallback should surface the tool's real input fields from its args record");
		contract.InputSchema.Required.Should().Contain(["environment-name", "workspace-path"],
			because: "the fallback should detect [Required] declared on the args constructor parameters");
	}
	[Test]
	[Category("Unit")]
	[Description("Still returns tool-not-found with suggestions for a name that matches no registered tool.")]
	public void ToolContractGet_Should_Return_NotFound_For_Unknown_Tool() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			"definitely-not-a-real-tool"
		]));

		// Assert
		result.Success.Should().BeFalse(
			because: "a name that matches no curated and no registered tool must still fail");
		result.Error!.Code.Should().Be("tool-not-found",
			because: "the fallback must not mask genuinely unknown tool names");
		result.Error.Suggestions.Should().NotBeNullOrEmpty(
			because: "the error should still offer nearest-name suggestions");
		result.Error.Message.Should().EndWith(ToolContractGetTool.DiscoveryHint,
			because: "the discovery hint must trail the tool-not-found message so a missed guess has the full-catalog path");
		result.Error.Message.Should().Contain("compact index of every tool",
			because: "the hint must name the cheap compact-index discovery route");
	}
	[Test]
	[Category("Unit")]
	[Description("Returns the canonical list-creatio-builds contract so an agent can discover the build-discovery tool.")]
	public void ToolContractGet_Should_Return_ListCreatioBuilds_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ListCreatioBuildsTool.ListCreatioBuildsToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "list-creatio-builds must be discoverable through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(ListCreatioBuildsTool.ListCreatioBuildsToolName,
			because: "the requested tool contract should be returned verbatim");
		contract.InputSchema.Properties.Should().BeEmpty(
			because: "list-creatio-builds takes no parameters and reads the configured products folder");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "builds",
			because: "the contract should advertise the discovered build archives");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "products-folder",
			because: "the contract should advertise the resolved products folder so a stale configuration is visible");
		contract.PreferredFlow.Tools.Should().Equal(
			new[] {
				ListCreatioBuildsTool.ListCreatioBuildsToolName,
				InstallerCommandTool.DeployCreatioToolName
			},
			because: "build discovery should flow into deploy-creatio with the chosen archive");
	}

	// Codex review #2 (PR #743): the no-args compact index was built ONLY from the curated canonical set,
	// so a lazy-mode client following the "compact index of every tool" guidance could not discover the
	// hidden long tail (stop-creatio, add-package-dependency, ...) it must reach through clio-run. The
	// index now spans EVERY invokable tool (curated core + registry-invokable hidden tools). This guard
	// pins the union behavior and refutes the "hidden tools omitted from the index" regression.
	[Test]
	[Category("Unit")]
	[Description("The no-args compact index includes hidden long-tail tools (stop-creatio, add-package-dependency) alongside the curated core, so a lazy-mode client can discover every invokable tool from the index.")]
	public void ToolContractGet_Should_Include_HiddenInvokableTools_In_Compact_Index() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Success.Should().BeTrue(
			because: "the no-args request is the default compact-discovery entry point");
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		IReadOnlyList<ToolContractIndexEntry> index = result.Index!;
		index.Select(entry => entry.Name).Should().Contain([
				"stop-creatio",
				AddPackageDependencyTool.AddPackageDependencyToolName
			],
			because: "the compact index must list hidden, clio-run-invokable tools so a lazy-mode client can discover them without already knowing the exact name");
		index.Select(entry => entry.Name).Should().Contain([
				GuidanceGetTool.ToolName,
				PageUpdateTool.ToolName
			],
			because: "extending the index to the long tail must not drop the curated core tools");
	}

	[Test]
	[Category("Unit")]
	[Description("The hidden long-tail entries in the no-args compact index carry a non-empty purpose and the correct destructive flag derived from the tool annotation.")]
	public void ToolContractGet_Should_Populate_Purpose_And_Destructive_For_HiddenIndexEntries() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		IReadOnlyList<ToolContractIndexEntry> index = result.Index!;
		ToolContractIndexEntry stopCreatio = index.Single(entry => entry.Name == "stop-creatio");
		stopCreatio.Purpose.Should().NotBeNullOrWhiteSpace(
			because: "a hidden tool must carry a non-empty one-line purpose so the agent can choose it without the full schema");
		stopCreatio.Destructive.Should().BeTrue(
			because: "stop-creatio is annotated Destructive = true on its MCP tool method");
		stopCreatio.ContractAvailable.Should().BeTrue(
			because: "stop-creatio resolves a registry-derived contract, so its index entry is expandable");
		ToolContractIndexEntry addDependency = index.Single(entry =>
			entry.Name == AddPackageDependencyTool.AddPackageDependencyToolName);
		addDependency.Purpose.Should().NotBeNullOrWhiteSpace(
			because: "add-package-dependency must carry a non-empty one-line purpose distilled from its description");
		addDependency.Destructive.Should().BeFalse(
			because: "add-package-dependency is annotated Destructive = false on its MCP tool method");
	}

	[Test]
	[Category("Unit")]
	[Description("Every no-args compact index entry built over the real registry keeps a one-line purpose under the length cap, even after extending the index to the hidden long tail.")]
	public void ToolContractGet_Should_Keep_Index_Compact_When_Including_HiddenTools() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		result.Index!.Should().OnlyContain(entry => !string.IsNullOrWhiteSpace(entry.Purpose),
			because: "every index entry — curated or hidden — must carry a non-empty one-line purpose");
		result.Index!.Should().OnlyContain(entry => entry.Purpose.Length <= 120,
			because: "the purpose must stay a single short line so the long-tail index remains cheap");
	}

	// PR #743 follow-up: the uncurated registry/reflection contract appends an "Auto-generated … no curated
	// contract yet" note to its Description. Because a hidden tool's raw description often has no terminating
	// period (e.g. stop-creatio's "Stops Creatio instance by environment name"), BuildPurpose could not cut
	// at a sentence boundary and the index one-liner leaked the meta-note (e.g. "Stops Creatio instance by
	// environment name Auto-ge…"). The note describes the ABSENCE of curation, not what the tool does, so it
	// is noise in a compact index. These guards pin: (a) the index one-liner is noteless functional text,
	// and (b) the FULL named contract still carries the note.
	[Test]
	[Category("Unit")]
	[Description("A hidden long-tail tool's compact-index purpose carries only the raw functional description, never the uncurated 'Auto-generated … no curated contract' note.")]
	public void ToolContractGet_Should_Strip_UncuratedNote_From_HiddenIndexPurpose() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		ToolContractIndexEntry stopCreatio = result.Index!.Single(entry => entry.Name == "stop-creatio");
		stopCreatio.Purpose.Should().NotContain("Auto-generated",
			because: "the compact index one-liner must describe what the tool does, not announce that no curated contract exists");
		stopCreatio.Purpose.Should().NotContain("no curated contract",
			because: "the absence-of-curation meta-note is noise in a compact discovery index");
		stopCreatio.Purpose.Should().Be("Stops Creatio instance by environment name",
			because: "the purpose must be the tool's raw functional description, not the description merged with and truncated against the meta-note");
	}

	[Test]
	[Category("Unit")]
	[Description("A hidden tool with a no-period description (add-package-dependency) yields a noteless functional compact-index purpose, proving the strip is independent of sentence-boundary detection.")]
	public void ToolContractGet_Should_Strip_UncuratedNote_From_HiddenIndexPurpose_When_Description_Has_No_SentenceBreak() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		result.Index.Should().NotBeNullOrEmpty(
			because: "the no-args default must populate the compact index");
		ToolContractIndexEntry addDependency = result.Index!.Single(entry =>
			entry.Name == AddPackageDependencyTool.AddPackageDependencyToolName);
		addDependency.Purpose.Should().NotContain("Auto-generated",
			because: "stripping the note must not depend on the description ending in a sentence-terminating period");
		addDependency.Purpose.Should().NotContain("no curated contract",
			because: "the meta-note must be removed before the purpose is distilled, for every uncurated tool");
		addDependency.Purpose.Should().StartWith("Adds one or more package dependencies",
			because: "the purpose must be distilled from the tool's own functional description");
	}

	[Test]
	[Category("Unit")]
	[Description("The FULL named contract for a hidden long-tail tool still carries the 'Auto-generated … no curated contract' note, proving the note was stripped only from the compact index, not from the full contract.")]
	public void ToolContractGet_Should_Keep_UncuratedNote_In_FullNamedContract_ForHiddenTool() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(["stop-creatio"]));

		// Assert
		result.Success.Should().BeTrue(
			because: "stop-creatio is invokable via clio-run-destructive and must expose a discoverable full contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Description.Should().Contain("Auto-generated",
			because: "the full named contract must keep the note so a caller knows the contract is auto-derived, not curated");
		contract.Description.Should().Contain("no curated contract",
			because: "the note correctly signals the uncurated nature only in the full contract; the index one-liner stays noteless");
		contract.Description.Should().StartWith("Stops Creatio instance by environment name",
			because: "the full contract still leads with the tool's functional description before the appended note");
	}

	[Test]
	[Category("Unit")]
	[Description("Returns the canonical get-component-info contract with composite= in the input schema, "
		+ "composite-mode output fields, a composite example, and a synthesize anti-pattern. "
		+ "Agents that call get-tool-contract to introspect get-component-info must see composite= "
		+ "so they know to call composite=\"Expanded list\" instead of component-type=\"Expanded list\".")]
	public void ToolContractGet_Should_Return_ComponentInfo_Contract_With_Composite_Parameter() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ComponentInfoTool.ToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-component-info is a canonical clio MCP tool and must be discoverable through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(ComponentInfoTool.ToolName,
			because: "the contract name must stay stable for clients that bootstrap from the contract tool");

		contract.InputSchema.Properties.Should().Contain(field => field.Name == "composite",
			because: "agents calling get-tool-contract must see composite= so they know the parameter exists "
				+ "and call composite=\"Expanded list\" instead of component-type=\"Expanded list\"");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "component-type",
			because: "the component-type parameter must remain documented alongside composite");
		contract.InputSchema.Validators.Should().NotBeNull(
			because: "composite and component-type are mutually exclusive and the constraint must be machine-readable");
		contract.InputSchema.Validators!.Should().Contain(v =>
				v.Fields != null && v.Fields.Contains("composite") && v.Fields.Contains("component-type"),
			because: "the mutually-exclusive validator must name both fields so agents know they cannot be combined");

		contract.OutputContract.Fields.Should().Contain(field => field.Name == "documentation",
			because: "composite detail mode returns the assembly recipe in the documentation field");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "composites",
			because: "list mode returns a composites array so agents can discover composite captions");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "caption",
			because: "composite detail mode echoes the matched composite caption");

		contract.Examples.Should().Contain(example => example.Arguments.ContainsKey("composite"),
			because: "the contract must include a composite= example so agents have a concrete call to follow");

		contract.AntiPatterns.Should().NotBeNull(
			because: "an anti-pattern is required to stop agents from synthesizing the composite structure from memory");
		contract.AntiPatterns!.Should().Contain(p =>
				p.Why.Contains("synthesize", StringComparison.OrdinalIgnoreCase) ||
				p.Pattern.Contains("synthesize", StringComparison.OrdinalIgnoreCase),
			because: "the anti-pattern must explicitly warn against synthesizing instead of following the documentation field");
	}

	[Test]
	[Category("Unit")]
	[Description("The get-component-info contract advertises 'component-name' (plus its camelCase/snake_case spellings) as a rejected alias of 'component-type', so a contract-driven validator steers an agent that reaches for the wrong-WORD selector to the canonical parameter instead of a generic 'unknown parameter' guess.")]
	[TestCase("component-name")]
	[TestCase("componentName")]
	[TestCase("component_name")]
	public void ToolContractGet_Should_Advertise_ComponentName_As_Rejected_Alias_Of_ComponentType(string spelling) {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([
			ComponentInfoTool.ToolName
		]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-component-info must be discoverable through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Aliases.Should().Contain(alias =>
				alias.Alias == spelling
				&& alias.CanonicalName == "component-type"
				&& alias.Status == "rejected"
				&& alias.Message.Contains("component-type"),
			because: "an agent that passes the wrong-WORD selector must be redirected to 'component-type' rather than left to guess");
	}

	[Test]
	[Category("Unit")]
	[Description("Load-bearing premise for the discovery-gating hardening: with every toggle enabled, the registry-derived compact index is a superset of the toggle-blind McpToolSchemaCatalog reflection set - the only catalog name absent from the index is get-tool-contract itself, which never indexes itself. Guards against a future registration-path divergence silently shrinking the Ring-consumed index below the reflection catalog.")]
	public void ToolContractGet_IndexNames_Should_BeSuperset_Of_SchemaCatalog_When_AllTogglesEnabled() {
		// Arrange - every tool type enabled.
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse index = tool.GetToolContracts(IndexEntriesArgs);
		string[] missing = McpToolSchemaCatalog.RegisteredToolNames
			.Except(index.Index!.Select(entry => entry.Name), StringComparer.OrdinalIgnoreCase)
			.ToArray();

		// Assert
		index.Index.Should().NotBeNullOrEmpty(because: "the no-args call must produce the compact index");
		missing.Should().BeEquivalentTo(new[] { ToolContractGetTool.ToolName },
			because: "the only reflection-catalog tool absent from the fully-enabled compact index is get-tool-contract (deliberately excluded from indexing itself); every other tool the toggle-blind schema catalog knows must also be in the registry-derived index, so dropping the schema-catalog union from the index cannot lose a tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Degraded path: with a null invoker registry, get-tool-contract falls back to the toggle-blind McpToolSchemaCatalog on all three discovery surfaces - an uncurated-but-registered tool still resolves by named lookup, is suggested for a near-miss, and appears in the compact index.")]
	public void ToolContractGet_Should_ResolveUncuratedTool_ViaSchemaCatalog_ForLookupSuggestionsAndIndex_When_RegistryNull() {
		// Arrange - no invoker registry, so the schema-catalog fallback governs discovery.
		ToolContractGetTool tool = new();
		string toolName = DownloadConfigurationTool.DownloadConfigurationByEnvironmentToolName;

		// Act - named lookup.
		ToolContractGetResponse lookup = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert - resolves via the reflection-catalog fallback.
		lookup.Success.Should().BeTrue(
			because: "with no registry the reflection-catalog fallback resolves an uncurated registered tool");
		lookup.Tools!.Single().Name.Should().Be(toolName,
			because: "the fallback returns the requested tool verbatim");

		// Act - near-miss suggestions.
		ToolContractGetResponse miss = tool.GetToolContracts(new ToolContractGetArgs([toolName + "x"]));

		// Assert - the real name is suggested from the schema-catalog pool.
		miss.Success.Should().BeFalse(because: "a near-miss name matches no tool");
		miss.Error!.Code.Should().Be("tool-not-found", because: "an unknown name must fail as tool-not-found");
		miss.Error.Suggestions.Should().Contain(toolName,
			because: "with a null registry BuildSuggestions draws its pool from McpToolSchemaCatalog.RegisteredToolNames, so the near-miss surfaces the real uncurated name");

		// Act - compact index.
		ToolContractGetResponse index = tool.GetToolContracts(IndexEntriesArgs);

		// Assert - present in the index via the schema-catalog union.
		index.Index!.Select(entry => entry.Name).Should().Contain(toolName,
			because: "with a null registry BuildIndexToolNames unions CanonicalToolNames with the schema catalog, so an uncurated registered tool still appears in the compact index");
	}

	[Test]
	[Category("Unit")]
	[Description("Pins the curated get-request-info contract: input args, the environment-name/version mutual-exclusion validator, the rejected kebab-case aliases, the output envelope fields, and the memory-authored-params anti-pattern.")]
	public void ToolContractGet_Should_Return_RequestInfo_Contract() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([RequestInfoTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(
			because: "get-request-info has a curated contract discoverable through get-tool-contract");
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Name.Should().Be(RequestInfoTool.ToolName,
			because: "the returned contract must be for the requested tool");
		contract.InputSchema.Properties.Select(field => field.Name).Should().Contain(
			["request-type", "search", "environment-name", "version", "uri", "login", "password"],
			because: "the contract must advertise every authorable input argument");
		contract.InputSchema.Validators.Should().Contain(validator =>
				validator.Name == "mutually-exclusive"
				&& validator.Context!.Contains("mutually exclusive", StringComparison.OrdinalIgnoreCase),
			because: "environment-name and version are mutually exclusive, and the contract must advertise that rule");
		contract.Aliases.Should().Contain(alias =>
				alias.Alias == "requestType"
				&& alias.CanonicalName == "request-type"
				&& alias.Status == "rejected",
			because: "the camelCase requestType selector must be advertised as rejected in favor of request-type");
		contract.Aliases.Should().Contain(alias =>
				alias.Alias == "environmentName"
				&& alias.CanonicalName == "environment-name"
				&& alias.Status == "rejected",
			because: "the camelCase environmentName selector must be advertised as rejected in favor of environment-name");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["success", "mode", "parameters", "baseParameters", "documentation", "requiresVersionConfirmation", "resolvedFrom"],
			because: "the contract must document the request-catalog output envelope: the authorable parameters map, the separate platform-injected baseParameters, per-request documentation, the version resolver tier, and the latest-fallback hard stop");
		contract.OutputContract.Fields.Should().Contain(field => field.Name == "parameters"
				&& field.Description.Contains("valueSource", StringComparison.Ordinal),
			because: "the parameters field must explain the valueSource probe annotation so an agent fills environment-dependent values from the named probe, never from memory");
		ToolContractField baseParameters = contract.OutputContract.Fields.Single(field => field.Name == "baseParameters");
		baseParameters.Description.Should().Contain("Current BaseRequest fields and producer metadata",
			because: "the contract must describe a producer-driven field surface instead of a fixed BaseRequest list");
		baseParameters.Description.Should().Contain("deprecated/deprecationReason",
			because: "the contract must tell agents to honor producer deprecation metadata");
		baseParameters.Description.Should().Contain("honor that guidance",
			because: "publishing deprecation keys is insufficient unless the contract tells agents to act on them");
		baseParameters.Description.Should().Contain("must NEVER be passed via params",
			because: "producer-owned BaseRequest fields are not part of the authorable request surface");
		baseParameters.Description.Should().NotContainAny(["$context", "scopes", "$initialEvent"],
			because: "the contract prose must not restore a fixed list of known producer fields");
		// Kamil review (PR #1626): entry-level deprecated/deprecationReason were added to both
		// RequestInfoResponse and RequestInfoListItem without being declared here, so the curated
		// envelope was incomplete on the detail side and factually wrong about list items — an agent
		// filtering the catalog listing had no declared field to filter on. Pinned so the two wire
		// fields cannot drift back out of the declaration.
		ToolContractField items = contract.OutputContract.Fields.Single(field => field.Name == "items");
		items.Description.Should().Contain("deprecated/deprecationReason",
			because: "list items carry entry-level deprecation metadata, and browse-time filtering is the reason it is emitted in list mode at all");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["deprecated", "deprecationReason"],
			because: "detail mode emits entry-level deprecation on the wire, so the curated envelope must declare both fields rather than leaving an agent to discover them");
		ToolContractField deprecated = contract.OutputContract.Fields.Single(field => field.Name == "deprecated");
		deprecated.Description.Should().Contain("honor that guidance",
			because: "declaring the deprecation flag is insufficient unless the contract tells agents to act on it, matching the baseParameters precedent");
		contract.OutputContract.Fields.Single(field => field.Name == "deprecationReason")
			.Description.Should().Contain("honor that guidance",
				because: "the reason names the replacement request, which is the actionable half of the deprecation signal");
		contract.AntiPatterns.Should().NotBeNullOrEmpty(
			because: "the contract must carry anti-patterns steering agents away from inventing request names and values");
		contract.AntiPatterns!.Should().Contain(pattern =>
				pattern.Pattern.Contains("memory", StringComparison.OrdinalIgnoreCase),
			because: "authoring request names or params from memory is the core anti-pattern the catalog exists to prevent");
	}

	[Test]
	[Category("Unit")]
	[Description("The curated modify-entity-schema-column contract declares every canonical parameter the tool actually accepts, so a caller can construct a valid mutation from the contract alone instead of discovering parameters by trial and error (issue #955).")]
	public void ToolContractGet_Should_DeclareEveryCanonicalParameter_ForModifyEntitySchemaColumn() {
		// Arrange — canonical parameters are derived from the args record itself rather than a hand-kept list,
		// so adding a parameter without contracting it fails here. Alias-only properties are identified by their
		// CLR naming convention (`*Alias` / `Legacy*`) and are advertised through the contract's aliases block,
		// not as fields.
		ToolContractGetTool tool = BuildToolWithRegistry();
		IReadOnlyList<string> canonicalParameters = typeof(ModifyEntitySchemaColumnArgs)
			.GetProperties()
			.Where(property => !property.Name.EndsWith("Alias", StringComparison.Ordinal)
				&& !property.Name.StartsWith("Legacy", StringComparison.Ordinal))
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Select(name => name!)
			.ToList();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs(["modify-entity-schema-column"]));

		// Assert
		canonicalParameters.Should().NotBeEmpty(
			because: "the reflection must actually find the parameters, otherwise this guard passes vacuously");
		IEnumerable<string> declaredFields = result.Tools!.Single().InputSchema.Properties.Select(field => field.Name);
		declaredFields.Should().Contain(canonicalParameters,
			because: "an agent must be able to construct a valid schema mutation from the authoritative contract " +
				"alone — an undeclared parameter is invisible and effectively unusable");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify-entity-schema-column contract states the column identity requirement as an any-of over both accepted spellings, so a strict client validating against the contract does not reject the get-app-info readback shape the runtime accepts (ENG-90313).")]
	public void ToolContractGet_Should_AcceptEitherColumnIdentitySpelling_ForModifyEntitySchemaColumn() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs(["modify-entity-schema-column"]));

		// Assert
		ToolInputSchemaContract inputSchema = result.Tools!.Single().InputSchema;
		inputSchema.Required.Should().NotContain("column-name",
			because: "the emitted MCP schema no longer requires it — a contract that still does would make a " +
				"name-only readback payload fail validation before the runtime resolver ever sees it");
		inputSchema.Required.Should().Contain(["environment-name", "package-name", "schema-name", "action"],
			because: "relaxing the column identity must not silently relax the parameters that stay mandatory");
		inputSchema.AnyOf.Should().NotBeNullOrEmpty(
			because: "'at least one of column-name / name' has to be expressed somewhere the client can read");
		inputSchema.AnyOf!.Should().HaveCount(2,
				because: "the rule is exactly two alternatives — a third group would advertise a spelling the " +
					"runtime resolver does not accept, and one group would collapse the either-or into a demand")
			.And.ContainSingle(group => group.SequenceEqual(new[] { "column-name" }),
				because: "the canonical spelling must stand alone as a sufficient identity, not only in a pair")
			.And.ContainSingle(group => group.SequenceEqual(new[] { "name" }),
				because: "the alias must be equally sufficient on its own, which is the whole point of the any-of");
		inputSchema.Properties.Select(field => field.Name).Should().Contain(["column-name", "name"],
			because: "an any-of group naming an undeclared property is unusable by a validating client");
	}

	[Test]
	[Category("Unit")]
	[Description("The honored 'name' spelling of the column identity is published as an accepted alias, so an agent scanning the contract's aliases finds every spelling it may send in one place instead of reading the any-of and the field descriptions for the honored ones (PR #1352 review).")]
	public void ToolContractGet_Should_PublishHonoredColumnIdentityAlias_ForModifyEntitySchemaColumn() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs(["modify-entity-schema-column"]));

		// Assert
		ToolContractDefinition contract = result.Tools!.Single();
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "column-name" && alias.Alias == "name" && alias.Status == "accepted",
			because: "the runtime resolves 'name' as the column identity, so the aliases array — the one place an " +
				"agent looks for spellings it may send — must say so rather than leaving it to the any-of");
		contract.Aliases.Should().Contain(alias =>
				alias.CanonicalName == "column-name" && alias.Alias == "columnName" && alias.Status == "rejected",
			because: "publishing the honored alias must not displace the rejected camelCase one — the two carry " +
				"opposite instructions and a reader needs both");
		contract.Aliases!.Where(alias => alias.Alias == "name")
			.Should().OnlyContain(alias => alias.Status == "accepted",
				because: "one spelling cannot be both honored and refused — a stale rejected entry beside the " +
					"accepted one would tell an agent not to send a call the tool answers");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify-entity-schema-column contract enumerates the accepted column types and maps the Creatio display name Money onto the command value Currency2, so the vocabulary is discoverable without provoking a failed write (issue #955).")]
	public void ToolContractGet_Should_EnumerateColumnTypes_ForModifyEntitySchemaColumn() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs(["modify-entity-schema-column"]));

		// Assert
		ToolContractField typeField = result.Tools!.Single().InputSchema.Properties
			.Single(field => field.Name == "type");
		typeField.Description.Should().Contain("Currency2",
			because: "the accepted values must be enumerated in the contract, not only in the runtime rejection");
		typeField.Description.Should().Contain("Money",
			because: "the Creatio display name a caller reaches for must be connected to the command value");
		typeField.Description.Should().Contain("DateTime",
			because: "Date/Time collapse to DateTime, and the contract must say so rather than advertising them " +
				"as distinct types that round-trip");
	}

	[Test]
	[Category("Unit")]
	[Description("The preferred batch schema contract exposes the same accepted column types and temporal alias caveat as the individual column tool.")]
	public void ToolContractGet_ShouldDescribeTemporalAliases_WhenSyncSchemasIsRequested() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(because: "agents must discover column limitations before writing schemas");
		string description = result.Tools!.Single().InputSchema.Properties.Single(field => field.Name == "operations").Description;
		description.Should().Contain("Accepted values:", because: "the batch write path must expose its column vocabulary");
		description.Should().Contain("Date and Time are accepted but are aliases of DateTime",
			because: "both temporal aliases lose their distinct schema type");
		description.Should().Contain("readback tools report it as DateTime",
			because: "successful writing does not prove date-only intent survived");
		description.Should().Contain("pickerType: \"date\"",
			because: "date-only UI intent requires explicit picker configuration");
	}

	// ENG-93885: IsLegacyStdioClient must match the CAADT 1.4.0 stdio fallback client's exact reported
	// identity (name="mcp_client", version="1.0", both ordinal) and nothing else - not a version prefix,
	// not an empty version, not a different client name.
	[Test]
	[Category("Unit")]
	[TestCase("mcp_client", "1.0", true)]
	[TestCase("mcp_client", "1.0.0", false)]
	[TestCase("mcp_client", "", false)]
	[TestCase("clio.mcp.e2e", "1.0.0", false)]
	[TestCase("some_other_client", "1.0", false)]
	[TestCase("MCP_CLIENT", "1.0", false)]
	[Description("IsLegacyStdioClient returns true only for the exact legacy CAADT 1.4.0 identity (name=mcp_client, version=1.0, both ordinal) - a version bump such as 1.0.0, an empty version, or a different client name must all opt OUT of the legacy branch.")]
	public void IsLegacyStdioClient_Should_MatchOnlyExactLegacyIdentity(string name, string version, bool expected) {
		// Arrange
		Implementation clientInfo = new() { Name = name, Version = version };

		// Act
		bool result = ToolContractGetTool.IsLegacyStdioClient(clientInfo);

		// Assert
		result.Should().Be(expected,
			because: $"IsLegacyStdioClient must return {expected} for clientInfo name='{name}', version='{version}'");
	}

	[Test]
	[Category("Unit")]
	[Description("IsLegacyStdioClient returns false for a null clientInfo (handshake identity unavailable), never defaulting an unknown client onto the legacy branch.")]
	public void IsLegacyStdioClient_Should_ReturnFalse_ForNullClientInfo() {
		// Arrange
		Implementation? clientInfo = null;

		// Act
		bool result = ToolContractGetTool.IsLegacyStdioClient(clientInfo);

		// Assert
		result.Should().BeFalse(
			because: "a null clientInfo means the handshake identity is unavailable and must never be treated as the legacy client");
	}

	// ENG-93885 AC-6 drift guard: this is the critical regression guard. legacyNoNamesFullShape=true must
	// restore SET-EQUIVALENCE with the compact index's name universe (curated + registry-derived long
	// tail) - not merely a non-empty subset. Before this feature, a no-names request always returned the
	// compact index for every client, so this assertion would have failed against the pre-fix code: the
	// old code path had no way to produce a non-null Tools array here at all.
	[Test]
	[Category("Unit")]
	[Description("ToolContractCatalog.GetContracts(legacyNoNamesFullShape:true) returns full tool contracts whose name set is EXACTLY equal (case-insensitive, no extra, no missing) to the compact index's name set built from the same registry - the legacy stdio client must see the full enumerable surface, not a narrowed subset.")]
	public void ToolContractCatalog_GetContracts_LegacyFullShape_NameSet_Should_Equal_IndexNameSet() {
		// Arrange
		McpToolInvokerRegistry registry = BuildInvokerRegistry();

		// Act
		ToolContractGetResponse legacyFullResult = ToolContractCatalog.GetContracts(
			null, registry, detail: null, legacyNoNamesFullShape: true);
		ToolContractGetResponse indexResult = ToolContractCatalog.GetContracts(
			null, registry, detail: ToolContractCatalog.IndexEntriesDetail, legacyNoNamesFullShape: false);

		// Assert
		legacyFullResult.Success.Should().BeTrue(
			because: "a no-names request from the legacy client must still succeed");
		legacyFullResult.Tools.Should().NotBeNullOrEmpty(
			because: "the legacy client must receive a non-empty full tools array instead of the compact index");
		legacyFullResult.Tools!.Should().OnlyContain(tool => tool.InputSchema != null,
			because: "every legacy full-shape entry must carry a real input schema, not a stub");
		legacyFullResult.Index.Should().BeNull(
			because: "the legacy full-shape response must not also carry the compact index");
		legacyFullResult.ToolIndex.Should().BeNull(
			because: "the legacy full-shape response must not carry the line form of the compact index either");
		indexResult.Index.Should().NotBeNullOrEmpty(
			because: "the same registry with legacyNoNamesFullShape=false must still yield the ordinary compact index");

		IEnumerable<string> legacyNames = legacyFullResult.Tools!.Select(tool => tool.Name);
		IEnumerable<string> indexNames = indexResult.Index!.Select(entry => entry.Name);
		legacyNames.Should().BeEquivalentTo(indexNames,
			because: "the legacy client's full-shape name set must be set-EQUAL with the compact index universe (curated + registry-derived long tail) - no extra tools, no missing tools, not a subset");
	}

	[Test]
	[Category("Unit")]
	[Description("Mixed-toggle drift guard (reviewer finding, ENG-93885): with a feature-gated uncurated tool family toggled OFF, the legacy full-shape name set stays set-EQUAL with the compact index, the disabled tool leaks into NEITHER set (no toggle-blind reflection re-entry via the live registry), and the toggle is proven non-vacuous against the all-enabled registry. Complements the all-enabled set-equality test, which only exercised the toggle-on universe.")]
	public void ToolContractCatalog_GetContracts_LegacyFullShape_NameSet_Should_Equal_IndexNameSet_UnderMixedFeatureToggles() {
		// Arrange: disable the whole feature-gated deploy-identity tool family so the registry is in a
		// realistic mixed-toggle production state, not the all-enabled state BuildInvokerRegistry forces
		// by default. None of these names is in CanonicalToolNames, so index membership comes only via
		// registry.ToolNames and must vanish when the feature flag is off. Note: deploy-identity itself
		// IS curated (Contracts[DeployIdentityTool.DeployIdentityToolName]) though non-canonical, so for
		// it the theoretical leak vector is the curated Contracts lookup; its siblings (for example
		// get-identity-service-config) are genuinely uncurated and could only leak via the toggle-blind
		// reflection catalog.
		Type[] disabledToolTypes = [
			typeof(DeployIdentityTool),
			typeof(GetIdentityServiceConfigTool),
			typeof(ResolveOAuthSystemUserTool),
			typeof(VerifyOAuthAppTool),
			typeof(CreateServerToServerOAuthAppTool),
			typeof(CreateOAuthTechnicalUserTool)
		];
		McpToolInvokerRegistry allEnabledRegistry = BuildInvokerRegistry();
		McpToolInvokerRegistry mixedToggleRegistry = BuildInvokerRegistry(disabledToolTypes);
		const string disabledToolName = DeployIdentityTool.DeployIdentityToolName;

		// Act
		ToolContractGetResponse legacyFullResult = ToolContractCatalog.GetContracts(
			null, mixedToggleRegistry, detail: null, legacyNoNamesFullShape: true);
		ToolContractGetResponse indexResult = ToolContractCatalog.GetContracts(
			null, mixedToggleRegistry, detail: ToolContractCatalog.IndexEntriesDetail, legacyNoNamesFullShape: false);
		ToolContractGetResponse allEnabledIndexResult = ToolContractCatalog.GetContracts(
			null, allEnabledRegistry, detail: ToolContractCatalog.IndexEntriesDetail, legacyNoNamesFullShape: false);

		// Assert
		IReadOnlyList<string> legacyNames = legacyFullResult.Tools!.Select(tool => tool.Name).ToList();
		IReadOnlyList<string> indexNames = indexResult.Index!.Select(entry => entry.Name).ToList();
		IReadOnlyList<string> allEnabledIndexNames = allEnabledIndexResult.Index!.Select(entry => entry.Name).ToList();

		legacyNames.Should().BeEquivalentTo(indexNames,
			because: "even with a feature-gated tool family OFF the legacy full-shape universe must stay set-EQUAL with the compact index - both enumerate the same feature-filtered BuildIndexToolNames, and legacy drops only names TryResolveFullContract cannot build (here: none)");
		indexNames.Should().NotContain(disabledToolName,
			because: "a feature-toggle-OFF uncurated tool must not appear in the compact index built from a live, feature-filtered registry");
		legacyNames.Should().NotContain(disabledToolName,
			because: "the toggle-blind reflection catalog must NOT leak a feature-gated-OFF tool back into legacy visibility - TryResolveFullContract only reaches reflection on the null-registry path, which does not fire here");
		allEnabledIndexNames.Should().Contain(disabledToolName,
			because: "the same tool IS visible when its feature flag is on - proving the toggle, not a typo, drove its absence from the mixed-toggle sets above (non-vacuous guard)");
		indexNames.Count.Should().BeLessThan(allEnabledIndexNames.Count,
			because: "disabling the deploy-identity family must actually shrink the visible tool universe");
	}

	[Test]
	[Category("Unit")]
	[Description("Degraded no-registry path (toolInvokerRegistry: null): the legacy full-shape name set stays set-EQUAL with the compact index name set - both fall back to the same toggle-blind reflection universe. This is the only condition under which the reflection fallback can fire on the legacy branch, previously asserted only by prose in ResolveNoNamesContracts.")]
	public void ToolContractCatalog_GetContracts_LegacyFullShape_NameSet_Should_Equal_IndexNameSet_WithoutRegistry() {
		// Arrange: no registry - the ctor accepts null, and only then does BuildIndexToolNames fall back
		// to the toggle-blind reflection catalog on both the index and the legacy full-shape paths.

		// Act
		ToolContractGetResponse legacyFullResult = ToolContractCatalog.GetContracts(
			null, toolInvokerRegistry: null, detail: null, legacyNoNamesFullShape: true);
		ToolContractGetResponse indexResult = ToolContractCatalog.GetContracts(
			null, toolInvokerRegistry: null, detail: ToolContractCatalog.IndexEntriesDetail, legacyNoNamesFullShape: false);

		// Assert
		legacyFullResult.Success.Should().BeTrue(
			because: "a no-names legacy request must still succeed on the degraded no-registry path");
		legacyFullResult.Tools.Should().NotBeNullOrEmpty(
			because: "the legacy client must still receive a full tools array when no invoker registry is available");
		legacyFullResult.Index.Should().BeNull(
			because: "the legacy full-shape response must not also carry the compact index on the no-registry path");
		legacyFullResult.ToolIndex.Should().BeNull(
			because: "the legacy full-shape response must not carry the line index on the no-registry path either");
		indexResult.Index.Should().NotBeNullOrEmpty(
			because: "the compact index must still be built from the reflection catalog when no invoker registry is available");

		IEnumerable<string> legacyNames = legacyFullResult.Tools!.Select(tool => tool.Name);
		IEnumerable<string> indexNames = indexResult.Index!.Select(entry => entry.Name);
		legacyNames.Should().BeEquivalentTo(indexNames,
			because: "on the no-registry path both branches enumerate the same reflection universe, so the legacy full-shape name set must stay set-EQUAL with the compact index name set");
	}

	[Test]
	[Category("Unit")]
	[Description("ToolContractCatalog.GetContracts(legacyNoNamesFullShape:false) - the default, non-legacy-client path - returns the compact index (as tool-index lines since ENG-102796), never full contracts.")]
	public void ToolContractCatalog_GetContracts_Should_ReturnCompactIndex_When_LegacyFlagFalse() {
		// Arrange
		McpToolInvokerRegistry registry = BuildInvokerRegistry();

		// Act
		ToolContractGetResponse result = ToolContractCatalog.GetContracts(
			null, registry, detail: null, legacyNoNamesFullShape: false);

		// Assert
		result.Success.Should().BeTrue(
			because: "a no-names, non-full-detail, non-legacy request is a valid discovery call");
		result.ToolIndex.Should().NotBeNullOrEmpty(
			because: "the default non-legacy no-names request must still return the compact index (ENG-90312 behavior, unaffected by ENG-93885)");
		result.Tools.Should().BeNull(
			because: "the default non-legacy no-names request must not pay for full contracts");
	}

	[Test]
	[Category("Unit")]
	[Description("detail=index-entries returns the object index even for the legacy stdio client, as detail=full does: an explicit detail value names the shape it wants, and client detection only decides the default.")]
	public void ToolContractCatalog_GetContracts_IndexEntries_Should_BeUnaffected_By_LegacyFlag() {
		// Arrange
		McpToolInvokerRegistry registry = BuildInvokerRegistry();

		// Act
		ToolContractGetResponse legacyTrue = ToolContractCatalog.GetContracts(
			null, registry, detail: ToolContractCatalog.IndexEntriesDetail, legacyNoNamesFullShape: true);
		ToolContractGetResponse legacyFalse = ToolContractCatalog.GetContracts(
			null, registry, detail: ToolContractCatalog.IndexEntriesDetail, legacyNoNamesFullShape: false);

		// Assert
		legacyTrue.Tools.Should().BeNull(
			because: "an explicit detail=index-entries request is not the legacy client's default no-names call");
		legacyTrue.Index.Should().NotBeNullOrEmpty(
			because: "the legacy client asking for detail=index-entries must get the object index, and two empty indexes would make the comparison below vacuous");
		legacyTrue.Index.Should().BeEquivalentTo(legacyFalse.Index, options => options.WithStrictOrdering(),
			because: "the legacy flag must not change what an explicit detail=index-entries request returns");
	}

	[Test]
	[Category("Unit")]
	[Description("detail=full stays scoped to the static curated CanonicalToolNames set (Index null) regardless of legacyNoNamesFullShape - the ticket's AC-3 guard against conflating an explicit detail=full request with the legacy full-shape branch, which covers the larger curated+long-tail universe.")]
	public void ToolContractCatalog_GetContracts_DetailFull_Should_BeUnaffected_By_LegacyFlag() {
		// Arrange
		McpToolInvokerRegistry registry = BuildInvokerRegistry();

		// Act
		ToolContractGetResponse legacyTrue = ToolContractCatalog.GetContracts(
			null, registry, detail: "full", legacyNoNamesFullShape: true);
		ToolContractGetResponse legacyFalse = ToolContractCatalog.GetContracts(
			null, registry, detail: "full", legacyNoNamesFullShape: false);
		ToolContractGetResponse legacyFullShapeResult = ToolContractCatalog.GetContracts(
			null, registry, detail: null, legacyNoNamesFullShape: true);

		// Assert
		legacyTrue.Index.Should().BeNull(
			because: "detail=full never carries the compact index, regardless of legacyNoNamesFullShape");
		legacyFalse.Index.Should().BeNull(
			because: "detail=full never carries the compact index, regardless of legacyNoNamesFullShape");
		new[] { legacyTrue.ToolIndex, legacyFalse.ToolIndex }.Should().AllSatisfy(lines => lines.Should().BeNull(
			because: "detail=full never carries the line index either, regardless of legacyNoNamesFullShape"));
		legacyTrue.Tools.Should().NotBeNullOrEmpty(
			because: "detail=full must still return the curated full-contract set when legacyNoNamesFullShape is true");
		legacyTrue.Tools!.Select(tool => tool.Name).Should().BeEquivalentTo(
			legacyFalse.Tools!.Select(tool => tool.Name),
			because: "legacyNoNamesFullShape must not affect the explicit detail=full branch at all - both bool values must resolve the identical curated set");
		legacyTrue.Tools!.Select(tool => tool.Name).Should().NotBeEquivalentTo(
			legacyFullShapeResult.Tools!.Select(tool => tool.Name),
			because: "detail=full (static curated CanonicalToolNames only) must stay a strictly smaller, differently-scoped set than the legacyNoNamesFullShape no-names branch (curated + registry-derived long tail) - the two must never be conflated");
	}

	[Test]
	[Category("Unit")]
	[Description("An explicit tool-names request returns the identical named-tool contract regardless of legacyNoNamesFullShape - the bool governs only the no-names branch (AC-3).")]
	public void ToolContractCatalog_GetContracts_NamedTools_Should_BeUnaffected_By_LegacyFlag() {
		// Arrange
		McpToolInvokerRegistry registry = BuildInvokerRegistry();
		string[] toolNames = [ExecuteEsqTool.ToolName];

		// Act
		ToolContractGetResponse legacyTrue = ToolContractCatalog.GetContracts(
			toolNames, registry, detail: null, legacyNoNamesFullShape: true);
		ToolContractGetResponse legacyFalse = ToolContractCatalog.GetContracts(
			toolNames, registry, detail: null, legacyNoNamesFullShape: false);

		// Assert
		legacyTrue.Success.Should().BeTrue(because: "a named-tool lookup must succeed regardless of legacyNoNamesFullShape");
		legacyFalse.Success.Should().BeTrue(because: "a named-tool lookup must succeed regardless of legacyNoNamesFullShape");
		legacyTrue.Tools!.Single().Name.Should().Be(ExecuteEsqTool.ToolName,
			because: "the named-tools branch must return the requested tool's contract");
		legacyTrue.Should().BeEquivalentTo(legacyFalse,
			because: "the named-tools branch is fully deterministic and must be completely independent of legacyNoNamesFullShape");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises body-file as the stateless handoff from get-page without incorrectly requiring inline body.")]
	public void ToolContractGet_ShouldAdvertiseBodyFile_WhenValidatePageContractIsRequested() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(
			new ToolContractGetArgs([PageValidateTool.ToolName]));
		ToolContractDefinition contract = result.Tools!.Single();

		// Assert
		contract.InputSchema.Required.Should().BeEmpty(
			because: "body and body-file are alternatives that the runtime validates as a one-of requirement");
		contract.InputSchema.AnyOf.Should().BeEquivalentTo(
			[new[] { "body" }, new[] { "body-file" }],
			because: "the served schema must express the same alternative-input rule that runtime validation enforces");
		contract.InputSchema.Properties.Should().Contain(field =>
				field.Name == "body-file" && field.Description.Contains("files.bodyFile"),
			because: "callers must be able to pass the exact path returned by get-page without guessing an output directory");
		contract.InputSchema.Properties.Should().Contain(field => field.Name == "version",
			because: "the curated contract must expose the version argument accepted by validate-page");
		contract.Examples.Should().Contain(example => example.Arguments.ContainsKey("body-file"),
			because: "the served contract should demonstrate the file-based handoff for large page bodies");
	}

	[Test]
	[Category("Unit")]
	[Description("GetToolContracts derives legacyNoNamesFullShape end-to-end from a live RequestContext whose ClientInfo matches the legacy CAADT 1.4.0 stdio identity, dispatching a no-names call to full tool contracts instead of the compact index.")]
	public void ToolContractGet_Should_ReturnFullShape_ForLegacyClientInfo_EndToEnd() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		ModelContextProtocol.Server.McpServer server = Substitute.For<ModelContextProtocol.Server.McpServer>();
		server.ClientInfo.Returns(new Implementation { Name = "mcp_client", Version = "1.0" });
		JsonRpcRequest jsonRpcRequest = new() { Method = "tools/call" };
		RequestContext<CallToolRequestParams> requestContext = new(
			server,
			jsonRpcRequest,
			new CallToolRequestParams { Name = ToolContractGetTool.ToolName });

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs(), requestContext);

		// Assert
		result.Success.Should().BeTrue(
			because: "a legacy-client no-names request must still succeed");
		result.Tools.Should().NotBeNullOrEmpty(
			because: "the legacy stdio client's ClientInfo must be detected end-to-end so the no-names call returns full tool contracts, not the compact index");
		result.Index.Should().BeNull(
			because: "the legacy client's full-shape response must not also carry the compact index");
		result.ToolIndex.Should().BeNull(
			because: "the legacy client's full-shape response must not carry the line index either");
	}

	[Test]
	[Category("Unit")]
	[Description("validate-page's curated contract states the either-or shape in the machine-readable any-of, not only in English inside a field description (PR #1352 review; AC-1297).")]
	public void ToolContractGet_Should_Publish_AnyOf_For_ValidatePage_BodyInputs() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([
			PageValidateTool.ToolName
		])).Tools!.Single();

		// Assert — emptying `required` without adding `any-of` made the contract contradict itself: the machine
		// list said nothing was required while the `body` description said one of the two was. Only a consumer
		// that parses English inside a description recovered the truth.
		contract.InputSchema.Required.Should().NotContain("body",
			because: "either input alone is a complete call, so neither may be unconditionally required");
		contract.InputSchema.Required.Should().NotContain("body-file",
			because: "requiring the alternative would mirror the same defect");
		contract.InputSchema.AnyOf.Should().NotBeNull(
			because: "the either-or requirement has a first-class slot and must not live only in prose");
		contract.InputSchema.AnyOf!.Select(group => string.Join(",", group)).Should().BeEquivalentTo(
			["body", "body-file"],
			because: "the two accepted shapes are 'body alone' and 'body-file alone'");
		contract.InputSchema.Properties.Select(field => field.Name).Should().Contain(["body", "body-file"],
			because: "both inputs must still be advertised for the any-of groups to name anything");
	}

	[TestCase(CreatePageBusinessRuleTool.BusinessRuleCreateToolName)]
	[TestCase(ReadPageBusinessRuleTool.ToolName)]
	[TestCase(UpdatePageBusinessRuleTool.ToolName)]
	[TestCase(DeletePageBusinessRuleTool.ToolName)]
	[Category("Unit")]
	[Description("Each page business-rule contract publishes the page-schema-name / schema-name either-or as any-of, so the alias relaxation is machine-readable rather than described in prose (PR #1352 review).")]
	public void ToolContractGet_Should_Publish_AnyOf_For_PageSchemaNameAlias(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();

		// Assert
		contract.InputSchema.Required.Should().NotContain("page-schema-name",
			because: "the alias is advertised as equally valid, so the canonical spelling is not mandatory");
		contract.InputSchema.AnyOf.Should().NotBeNull(
			because: "a field description saying 'the alias is accepted in its place' is not a contract a " +
				"client can validate against");
		contract.InputSchema.AnyOf!.Select(group => string.Join(",", group)).Should().BeEquivalentTo(
			["page-schema-name", "schema-name"],
			because: "exactly one of the two spellings identifies the page");
	}

	[Test]
	[Category("Unit")]
	[TestCase(SchemaNamePrefixTool.GetSchemaNamePrefixToolName,
		TestName = "GetSchemaNamePrefixContractCarriesTheEmptyVersusFailureRule")]
	[TestCase(SysSettingGetTool.GetSysSettingToolName,
		TestName = "GetSysSettingContractCarriesTheEmptyVersusFailureRule")]
	[Description("get-tool-contract restates each tool's description in its own literal, so the sys-settings reading rule - an empty value only ever arrives with success:true, a rejected session is success:false - must be present in BOTH places or an agent reading the contract is told something the tool no longer does.")]
	public void ToolContract_Should_Carry_The_Empty_Versus_Failure_Rule(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition contract =
			tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();

		// Assert
		contract.Description.Should().Contain("success:true",
			because: "the contract has to say that an empty read is a SUCCESSFUL read, otherwise an agent reads emptiness as ambiguous");
		contract.Description.Should().Contain("success:false",
			because: "a rejected session is now a reported failure rather than an empty value (issue #1371), and the contract is where an agent learns that");
		contract.Description.Should().Contain("authentication error",
			because: "the contract must name the diagnosis the caller will actually receive");
	}

	[Test]
	[Category("Unit")]
	[Description("The curated update-page contract describes the append merge identity as (operation, name) — the shipped agent-facing claim, since update-page is non-resident and the [Description] attribute is never merged in (GitHub #1132)")]
	public void ToolContractGet_Should_Describe_UpdatePage_Mode_With_Operation_And_Name_Identity() {
		// Arrange
		// update-page is NOT in McpCoreToolProfile.CoreToolTypes, so the curated Contracts entry is the
		// ENTIRE description an agent ever reads. Pinning it here is mandatory: editing the tool's
		// [Description] attribute alone ships nothing, and without this assertion the curated string can
		// silently rot back to the pre-#1132 "dedupe by name" claim the code no longer implements.
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the update-page contract must be resolvable through get-tool-contract");
		ToolContractField modeField = result.Tools!.Single(contract => contract.Name == PageUpdateTool.ToolName)
			.InputSchema.Properties.Single(field => field.Name == "mode");
		modeField.Description.Should().Contain("`operation` and `name`",
			because: "an agent must be told the append merge identity is the operation AND the name, so it can predict which existing entries a fragment replaces");
		modeField.Description.Should().Contain("does not collide with is preserved",
			because: "the safety guarantee the issue disputed — an unrelated append never drops an existing operation — must be stated on the surface agents actually read");
		modeField.Description.Should().Contain("The one exception",
			because: "the merger DOES drop a further existing entry of a superseded identity; promising unqualified preservation would repeat the #1132 defect of shipping a claim the code does not honour");
		modeField.Description.Should().NotContain("dedupe by `name`",
			because: "the pre-#1132 claim describes behaviour the merger no longer has and caused the silent loss of an existing move operation");
	}

	[Test]
	[Category("Unit")]
	[TestCase(SchemaNamePrefixTool.GetSchemaNamePrefixToolName,
		TestName = "GetSchemaNamePrefixContractDeclaresTheFailureEnvelopeFields")]
	[TestCase(SysSettingGetTool.GetSysSettingToolName,
		TestName = "GetSysSettingContractDeclaresTheFailureEnvelopeFields")]
	[TestCase(SysSettingsListTool.ListSysSettingsToolName,
		TestName = "ListSysSettingsContractDeclaresTheFailureEnvelopeFields")]
	[TestCase(SysSettingCreateTool.CreateSysSettingToolName,
		TestName = "CreateSysSettingContractDeclaresTheFailureEnvelopeFields")]
	[TestCase(SysSettingUpdateTool.UpdateSysSettingToolName,
		TestName = "UpdateSysSettingContractDeclaresTheFailureEnvelopeFields")]
	[Description("Issue #1329 added error-category, cause, recovery-action and correlation-id to every sys-setting failure envelope; get-tool-contract restates the output shape in its own literal, so a field the tool returns and the contract omits is a field no agent knows to read.")]
	public void ToolContract_Should_Declare_The_Sys_Setting_Failure_Envelope_Fields(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition contract =
			tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();

		// Assert
		string[] fieldNames = [.. contract.OutputContract.Fields.Select(field => field.Name)];
		fieldNames.Should().Contain("error-category",
			because: "an agent branches on the failure class rather than parsing the message");
		fieldNames.Should().Contain("cause",
			because: "the actionable cause used to be discarded by CategorizeError (issue #1329)");
		fieldNames.Should().Contain("recovery-action",
			because: "the envelope has to name the next step, not only the failure");
		fieldNames.Should().Contain("correlation-id",
			because: "#1222 requires a correlation ID so the caller can point an operator at the log line");
		// PR #1373 review (Blocker) - the field-name assertions above could not catch the drift that shipped: the
		// error-category DESCRIPTION enumerated the branch values and had already lost `Configuration`, the value
		// ISysSettingFailureClassifier.Categorize returns for every EnvironmentResolutionException. Reflected over the constants so the
		// next category cannot reopen it.
		string errorCategoryDescription = contract.OutputContract.Fields
			.Single(field => field.Name == "error-category").Description;
		string[] declaredCategories = [.. typeof(SysSettingErrorCategories)
			.GetFields(BindingFlags.Public | BindingFlags.Static)
			.Where(field => field.IsLiteral && field.FieldType == typeof(string))
			.Select(field => (string)field.GetRawConstantValue()!)];
		declaredCategories.Should().NotBeEmpty(
			because: "an empty reflected set would make the enumeration assertion below pass vacuously");
		foreach (string category in declaredCategories) {
			errorCategoryDescription.Should().Contain(category,
				because: $"an agent branching on error-category meets '{category}' at runtime, and an undeclared value sends it down its generic path - the looping behaviour issue #1329 exists to remove");
		}
		// PR #1373 review - the cause field must NOT advertise a trust label the classifier does not keep:
		// ISysSettingFailureClassifier.Categorize's ProviderFailure arm sets Cause from the provider's message, which is built from the
		// environment's HTTP response.
		string causeDescription = contract.OutputContract.Fields
			.Single(field => field.Name == "cause").Description;
		causeDescription.Should().NotContain("Never composed from server prose",
			because: "the ProviderFailure and Validation arms echo upstream text into cause, and an agent that reads it as trusted local guidance is the prompt-injection surface issue #1333 exists to close");
		causeDescription.Should().Contain("treated as DATA",
			because: "where the cause does echo upstream text the contract has to say so explicitly");
	}

	[Test]
	[Category("Unit")]
	[Description("The curated update-page contract discloses that the differ applies whole operation groups in a fixed order, so an operation preserved beside another for one name can be silently dropped (GitHub #1240)")]
	public void ToolContractGet_Should_Disclose_ApplyOrder_Inertness_In_UpdatePage_Mode() {
		// Arrange
		// Same reason the identity test above is mandatory: update-page is non-resident, so this curated
		// string is the only description an agent receives. #1132 shipped a merger that PRESERVES both
		// operations, which reads as "both take effect" — it is not true, and the contract has to say so.
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the update-page contract must be resolvable through get-tool-contract");
		ToolContractField modeField = result.Tools!.Single(contract => contract.Name == PageUpdateTool.ToolName)
			.InputSchema.Properties.Single(field => field.Name == "mode");
		modeField.Description.Should().Contain("whole operation GROUPS in a fixed order",
			because: "an agent that believes the array is applied in order will keep authoring a transform beside an insert and keep wondering why nothing happened");
		modeField.Description.Should().Contain("silently dropped",
			because: "preserved-but-inert is the exact confusion #1240 filed; naming the outcome is what makes the warning actionable");
		modeField.Description.Should().Contain("not append-specific",
			because: "the inertness comes from the differ, not the merger, so a hand-authored 'replace' body produces it too — scoping the caveat to append would mislead");
	}

	[Test]
	[Category("Unit")]
	[Description("The curated update-page output contract declares the warnings array the envelope carries, so an agent knows to read it")]
	public void ToolContractGet_Should_Declare_Warnings_In_UpdatePage_Output_Envelope() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageUpdateTool.ToolName]));

		// Assert
		result.Success.Should().BeTrue(
			because: "the update-page contract must be resolvable through get-tool-contract");
		ToolContractField warningsField = result.Tools!.Single(contract => contract.Name == PageUpdateTool.ToolName)
			.OutputContract.Fields.Single(field => field.Name == "warnings");
		warningsField.Description.Should().Contain("never retry on a warning",
			because: "these findings are advisory and the save already succeeded; an agent that reads a warning as a failure will re-save and can trip conflict detection");
		warningsField.Description.Should().Contain("When `success` is true the save already succeeded",
			because: "GH-1753: a rejected save can carry warnings too, so the contract must not promise a save whenever warnings exist");
		warningsField.Description.Should().Contain("breaks the page",
			because: "GH-1753: on a dry run a merge the runtime throws on is only a warning, and the agent must learn the real save is rejected");
		result.Tools!.Single(contract => contract.Name == PageUpdateTool.ToolName)
			.OutputContract.Fields.Single(field => field.Name == "error").Description.Should().Contain("rejects a save",
				because: "GH-1753: the error field must name the config-merge rejection cause");
	}

	// The sync-pages contract is curated too, and its per-page members live in the PROSE of the `pages`
	// field rather than as top-level schema properties - so the set-equality oracle above has no
	// equivalent here, and a new per-page argument can be bound and still be undiscoverable. issue #1464
	// added `checksum` to PageSyncPageInput; without this the curated literal would keep describing a
	// page item that has no way to pin a conflict baseline.
	[Test]
	[Category("Unit")]
	[Description("Every bound PageSyncPageInput JSON member is named in the curated sync-pages `pages` description, so a per-page argument cannot be bound and left undiscoverable by the contract a lazy-mode client inspects before dispatch (issue #1464).")]
	public void ToolContractGet_Should_Describe_Every_PageSyncPageInput_Member() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] boundMemberNames = typeof(PageSyncPageInput)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([PageSyncTool.ToolName]));
		string pagesDescription = result.Tools!.Single().InputSchema.Properties
			.Single(property => property.Name == "pages").Description;

		// Assert
		boundMemberNames.Should().Contain("checksum",
			because: "an empty or checksum-less reflected set would make the assertion below pass vacuously - and sync-pages without a per-page conflict baseline is the defect issue #1464 closes");
		foreach (string memberName in boundMemberNames) {
			pagesDescription.Should().Contain(memberName,
				because: $"the curated sync-pages contract must name the bound per-page argument '{memberName}' - a client that cannot discover it cannot pass it");
		}
	}

	// Synthetic input, deliberately NOT a production description. Driving these cases through a real
	// tool's [Description] would pin the rules to prose that a reword silently removes: only `e.g.`
	// occurs in any description today, so `i.e.` and `vs.` would have no coverage at all, and — measured
	// — both production tools whose purpose the abbreviation fix repaired end at the 120-char truncation
	// rather than at a sentence, so an assertion over them cannot tell "the scan resumed correctly" from
	// "the scan abandoned the description and the cap cut it".
	[Test]
	[Category("Unit")]
	[TestCase("Reads a value (e.g. A). Then stops.", "Reads a value (e.g. A).", TestName = "Purpose_ResumesAfter_EG")]
	[TestCase("Reads a value (i.e. A). Then stops.", "Reads a value (i.e. A).", TestName = "Purpose_ResumesAfter_IE")]
	[TestCase("Compares A vs. B. Then stops.", "Compares A vs. B.", TestName = "Purpose_ResumesAfter_VS")]
	[TestCase("Reads a value (E.G. A). Then stops.", "Reads a value (E.G. A).", TestName = "Purpose_AbbreviationIsCaseInsensitive")]
	[TestCase("Look at code.g. Then stops.", "Look at code.g.", TestName = "Purpose_WholeTokenGuard_NotAnAbbreviation")]
	[TestCase("e.g. this opens with one. Then stops.", "e.g. this opens with one.", TestName = "Purpose_AbbreviationAtStartOfText")]
	[TestCase("Ends with e.g.", "Ends with e.g.", TestName = "Purpose_AbbreviationAtEndOfText")]
	[TestCase("Lists a, b, etc. Then stops.", "Lists a, b, etc.", TestName = "Purpose_EtcIsDeliberatelyNotSentenceSafe")]
	[TestCase("Plain sentence. Second one.", "Plain sentence.", TestName = "Purpose_OrdinarySentenceBreakStillWins")]
	[Description("The compact-index purpose ends at the first REAL sentence break: an abbreviation that is never sentence-final is skipped and the scan resumes, a whole-token lookalike is not, and the ambiguous 'etc.' deliberately still terminates.")]
	public void BuildPurpose_ShouldEndAtTheFirstRealSentenceBreak_WhenDescriptionContainsAbbreviations(
		string description, string expectedPurpose) {
		// Arrange
		// (synthetic description supplied by the test case)

		// Act
		string purpose = ToolContractCatalog.BuildPurpose(description);

		// Assert
		purpose.Should().Be(expectedPurpose,
			because: "skipping an abbreviation must RESUME the scan, not abandon it - abandoning silently degrades every purpose to a 120-character truncation of the whole description, which reads as the same truncated thought the skip exists to prevent");
	}

	[Test]
	[Category("Unit")]
	[Description("A first sentence longer than the purpose cap whose hard cut would fall between the two halves of a surrogate pair is cut before the pair, so the detail=index-entries purpose never carries a lone surrogate.")]
	public void BuildPurpose_ShouldNotSplitASurrogatePair_WhenTheCapFallsInsideIt() {
		// Arrange
		string prefix = new('a', ToolContractCatalog.MaxPurposeLength - 2);
		string description = prefix + "\U0001F600" + "tail.";

		// Act
		string purpose = ToolContractCatalog.BuildPurpose(description);

		// Assert
		purpose.Should().Be(prefix + "…",
			because: "the high surrogate sits on the last kept position and its low half on the first dropped one, so the whole pair is dropped");
		purpose.Any(char.IsSurrogate).Should().BeFalse(
			because: "a lone surrogate is not valid UTF-16 and turns into a replacement character or an encoder error on the wire");
	}

	[Test]
	[Category("Unit")]
	// validate-process-graph is deliberately NOT in this list any more. ENG-96389 round 2 rewrote its
	// first sentence into a self-contained purpose that fits the cap, which is the better repair: the
	// abbreviation skip kept the example but only relocated the truncation to mid-identifier. Its
	// one-liner is pinned exactly in the repaired-purpose table below instead. get-user-culture still
	// leads with an example, so it remains the real-corpus guard for the skip itself.
	[TestCase(GetUserCultureTool.ToolName, TestName = "AbbreviationSurvivesInPurpose_GetUserCulture")]
	[Description("The production description whose compact-index purpose was cut at 'e.g.' now carries the example through, guarding the real corpus rather than a synthetic string.")]
	public void GetToolContracts_ShouldCarryTheExampleIntoPurpose_WhenDescriptionUsesAnAbbreviation(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string description = tool.GetToolContracts(new ToolContractGetArgs([toolName]))
			.Tools!.Single().Description;

		// Act
		string purpose = ToolContractCatalog.BuildPurpose(description);
		ToolContractIndexEntry entry = tool.GetToolContracts(IndexEntriesArgs).Index!.Single(item => item.Name == toolName);

		// Assert
		// The falsifying assertion, and it must be the one under Assert: `purpose` is what the splitter
		// produced, so a description reworded to move `e.g.` past the first sentence fails HERE. The
		// index check below cannot carry that weight - once a purpose reaches the 120-character cap,
		// NotEndWith holds for any text whatsoever (measured: both tools truncate), so on its own it is
		// a vacuous pass dressed as a guard.
		purpose.Should().Contain("e.g. ",
			because: $"'{toolName}' must still carry its example through the first sentence the splitter reads; a reword that moves the abbreviation out of that sentence must fail here rather than silently disarm this test");
		entry.Purpose.TrimEnd('…').TrimEnd().Should().NotEndWith("e.g.",
			because: $"'{toolName}' index purpose '{entry.Purpose}' must not stop AT the marker it introduces - note this holds trivially for a purpose that reaches the cap, so it is a companion to the assertion above, never a substitute");
	}

	[Test]
	[Category("Unit")]
	[TestCase(CreateBusinessProcessTool.CreateBusinessProcessToolName, TestName = "AccessRightsConsentSurvives_CreateBusinessProcess")]
	[TestCase(ModifyBusinessProcessTool.ModifyBusinessProcessToolName, TestName = "AccessRightsConsentSurvives_ModifyBusinessProcess")]
	[Description("The accessRights destructive-consent warning is still present in the served contract after ENG-96389 moved it out of first position, so a later trim cannot drop it unnoticed.")]
	public void GetToolContracts_ShouldStillCarryTheAccessRightsConsentWarning_WhenContractIsResolved(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		string description = tool.GetToolContracts(new ToolContractGetArgs([toolName]))
			.Tools!.Single().Description;

		// Assert
		// ENG-96389 demoted this warning from first position so the compact index could advertise what
		// the tool DOES. Demoting it made it droppable: the purpose pins check only the FIRST sentence,
		// so a later "trim this 30 000-character description" edit that keeps the opening line and loses
		// the buried warning would pass every other guard here. The element changes who can read, edit
		// or delete LIVE records and has no output parameters to report what it did, so the consent gate
		// is the only thing standing between an agent and a silent permission change.
		description.Should().Contain("BEFORE CALLING with an accessRights block",
			because: $"'{toolName}' must keep its destructive-consent warning wherever it sits in the description; moving it off the first sentence must not make it deletable without a test noticing");
		description.Should().Contain("get an explicit yes",
			because: "the warning is only a gate if it still demands confirmation - keeping the heading while losing the instruction would satisfy a substring check and change nothing for the agent");
	}

	// NOTE: the "an ordinary sentence break still wins" claim is proven by the synthetic
	// Purpose_OrdinarySentenceBreakStillWins case above, not by a production description. An earlier
	// revision pinned page-validate's index line for this - but page-validate is CURATED, so that pin
	// asserted ToolContractCatalog's handwritten string and said nothing about the attribute path this
	// rule governs, while a copy-edit to unrelated curated wording would have failed a test whose name
	// is about abbreviations and sent the next author to the wrong file.

	// Pins the repaired one-liner for every tool ENG-96389 changed, mirroring the stop-creatio convention
	// earlier in this fixture. The uniqueness guard below is NOT a substitute: reverting a single
	// description restores the old warning-first purpose, which is still byte-distinct from every other
	// one, so uniqueness stays green while the defect returns on exactly the tool it was found on.
	//
	// compile-creatio is in this table for the OPPOSITE reason. It is the one tool of the six that HAS a
	// curated ToolContractCatalog entry, so its index line comes from the curated string and its
	// [Description] attribute is never consulted - see
	// docs/knowledge/McpServer/curated-tool-contract-wins-over-the-description-attribute.md. The expected
	// value below is that CURATED sentence, which already reads as a purpose. Editing the attribute could
	// not have moved it, and ENG-96389 initially did exactly that; pinning it here makes the inertness
	// executable instead of something the next author has to rediscover.
	[Test]
	[Category("Unit")]
	[TestCase(CreateBusinessProcessTool.CreateBusinessProcessToolName,
		"Build a business process on a Creatio environment from a declarative JSON descriptor.",
		TestName = "PurposePinned_CreateBusinessProcess")]
	[TestCase(ModifyBusinessProcessTool.ModifyBusinessProcessToolName,
		"Edit an EXISTING business process on a Creatio environment by applying an ordered JSON array of operations.",
		TestName = "PurposePinned_ModifyBusinessProcess")]
	[TestCase(ClearRedisTool.ClearRedisByEnvironmentName,
		"Empties the redis database used by a creatio instance identified by its REGISTERED ENVIRONMENT NAME.",
		TestName = "PurposePinned_ClearRedisByEnvironment")]
	[TestCase(ClearRedisTool.ClearRedisByCredentialsToolName,
		"Empties the redis database used by a creatio instance identified by RAW CREDENTIALS - url, username and password.",
		TestName = "PurposePinned_ClearRedisByCredentials")]
	[TestCase(CompileCreatioTool.CompileCreatioToolName,
		"Recompiles a registered Creatio environment and forces a runtime reload.",
		TestName = "PurposePinned_CompileCreatio_ComesFromTheCuratedContract")]
	[TestCase(ValidateProcessGraphTool.ToolName,
		"Validates a process graph.",
		TestName = "PurposePinned_ValidateProcessGraph")]
	[Description("Each tool whose compact-index one-liner ENG-96389 examined advertises that exact purpose, so reverting a single description fails here instead of hiding behind the uniqueness guard.")]
	public void GetToolContracts_ShouldAdvertiseTheRepairedPurpose_WhenCompactIndexIsBuilt(
		string toolName, string expectedPurpose) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractIndexEntry entry = tool.GetToolContracts(IndexEntriesArgs).Index!.Single(item => item.Name == toolName);

		// Assert
		entry.Purpose.Should().Be(expectedPurpose,
			because: $"'{toolName}' must lead with what it DOES on the only discovery surface a non-resident tool has; a warning-first or shared one-liner is the defect ENG-96389 removed");
	}

	[Test]
	[Category("Unit")]
	[Description("No two tools share a compact-index purpose, so every tool is distinguishable on the only discovery surface a non-resident tool has.")]
	public void GetToolContracts_ShouldGiveEveryToolADistinctPurpose_WhenCompactIndexIsBuilt() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractIndexEntry[] entries = tool.GetToolContracts(IndexEntriesArgs).Index!.ToArray();

		// Assert
		entries.Should().NotBeEmpty(
			because: "the compact index enumerates every tool this guard has to cover");
		entries.Select(entry => entry.Purpose).Should().OnlyHaveUniqueItems(
			because: "two tools sharing a byte-identical one-liner are indistinguishable in the index - which is what happened when create-business-process and modify-business-process both opened with the same accessRights warning, so a description must lead with what its tool DOES");
	}

	[Test]
	[Category("Unit")]
	[Description("get-mobile-page-conversion-guide appears in the compact discovery index as a non-resident, non-destructive tool - after GA (ENG-94638) it is ungated but deliberately still long-tail, so the index is the only place a caller learns it exists.")]
	public void GetContracts_ShouldIndexMobilePageConversionGuide_AsNonResidentNonDestructiveTool() {
		// Arrange
		// Over the DEFAULT surface, not a bare tool: the index's destructive hint is derived from the
		// invoker registry, so a registry-less tool reports null for every tool and would prove nothing.
		string toolName = MobilePageConversionGuideTool.ToolName;
		IServiceProvider provider = Substitute.For<IServiceProvider>();
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>())
			.Returns(call => McpProfileGatingTests.DefaultSurfaceEnabled(call.Arg<Type>()));
		McpToolInvokerRegistry registry = new(
			provider,
			typeof(MobilePageConversionGuideTool).Assembly,
			featureToggle,
			JsonSerializerOptions.Default);
		ToolContractGetTool tool = new(registry);

		// Act
		ToolContractGetResponse response = tool.GetToolContracts(IndexEntriesArgs);

		// Assert
		ToolContractIndexEntry entry = response.Index.SingleOrDefault(item =>
			string.Equals(item.Name, toolName, StringComparison.OrdinalIgnoreCase));
		entry.Should().NotBeNull(
			because: "an ungated converter that never sits in tools/list is discoverable only through the get-tool-contract index");
		entry!.Resident.Should().BeFalse(
			because: "MobilePageConversionGuideTool is deliberately absent from McpCoreToolProfile.CoreToolTypes - a single-skill niche path must not cost every session context");
		entry.ContractAvailable.Should().BeTrue(
			because: "a curated contract exists, so the index must tell a caller the full shape can be fetched");
		entry.Destructive.Should().BeFalse(
			because: "THIS is the GA guard, and the only assertion here that is one. Name, Resident and ContractAvailable all resolve from static tables and survive a re-gate; the destructive hint is resolved from the FEATURE-FILTERED invoker registry and fails CLOSED, so a re-gated tool keeps its index entry but reports destructive=true. Do not relax this to NotBeTrue()");
	}

	[Test]
	[Category("Unit")]
	[Description("get-mobile-page-conversion-guide resolves to a CURATED contract that states the advisory-only semantics and the Freedom-UI-web-only precondition, so a caller does not mistake the guide tool for a page builder and skip create-page/validate-page.")]
	public void GetContracts_ShouldReturnCuratedContract_ForMobilePageConversionGuide() {
		// Arrange
		string toolName = MobilePageConversionGuideTool.ToolName;
		ToolContractGetTool tool = new();

		// Act
		ToolContractGetResponse response = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		response.Success.Should().BeTrue(
			because: "a curated tool name must resolve on the first step of the curated -> registry -> reflection cascade");
		response.Tools.Should().ContainSingle(
			because: "exactly one contract was requested");
		ToolContractDefinition contract = response.Tools![0];
		contract.Description.Should().Contain("writes nothing",
			because: "the advisory semantics are the whole point of this tool - a caller that misses them will wait for a page the tool never builds");
		// Against the EMITTED schema, not a hand-copied literal. The repo's curated-vs-emitted guard
		// (EmittedSchemaRequiredContractTests) is scoped to RESIDENT tools on purpose, and this tool is
		// deliberately non-resident - so it is the first curated contract that guard does not cover, and
		// without this the curated Required set could drift from the tool silently.
		using JsonDocument emitted = EmittedSchemaProbe.EmittedInputSchema(toolName);
		string[] emittedRequired = [.. EmittedSchemaProbe
			.RequiredNames(EmittedSchemaProbe.EffectiveArgumentSchema(emitted.RootElement))
			.OrderBy(name => name, StringComparer.Ordinal)];
		string[] curatedRequired = [.. (contract.InputSchema.Required ?? [])
			.OrderBy(name => name, StringComparer.Ordinal)];
		curatedRequired.Should().Equal(emittedRequired,
			because: "a curated contract that demands a different argument set from the one clio-run actually dispatches against sends the agent to build a payload the tool rejects");
		contract.InputSchema.AnyOf.Should().NotBeNullOrEmpty(
			because: "this tool takes environment-name OR an explicit uri+login+password, and McpToolRegistrySchemaContract names it as a genuine connection fallback - the registry-derived contract published that alternative, so the curated one must not drop it");
		contract.Preconditions.Should().NotBeNullOrEmpty(
			because: "the Freedom-UI-web-only precondition must travel with the contract - a Classic page has to be migrated first and an already-mobile page is rejected");
	}

	[Test]
	[Category("Unit")]
	[Description("Meters every get-tool-contract response, a named batch and the compact index alike, at the size the agent receives (ENG-100157).")]
	public void GetToolContracts_ShouldMeterEveryResponse_WhenAMeterIsSupplied() {
		// Arrange
		ServedContentMeter meter = new();
		ToolContractGetTool tool = new(null, meter);

		// Act
		ToolContractGetResponse named = tool.GetToolContracts(new ToolContractGetArgs([SendTelemetryTool.ToolName]));
		ToolContractGetResponse index = tool.GetToolContracts();

		// Assert
		meter.TryGetSnapshot(out ServedContentSnapshot served).Should().BeTrue(
			because: "contract responses are content this session served");
		served.ContractReads.Should().Be(2,
			because: "both responses reached the agent");
		served.ContractBytes.Should().Be(McpResultBytes(named) + McpResultBytes(index),
			because: "the count is the size of the result text the agent reads, serialized with the MCP result options");
		served.GuidanceReads.Should().Be(0,
			because: "a contract read is not a guidance read");
	}

	private static long McpResultBytes(ToolContractGetResponse response) =>
		Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(response, Clio.BindingsModule.CreateMcpSerializerOptions()));

	[TestCase("create-data-binding-db", new[] { "error-code", "binding-name", "package-name", "rows-created", "rows-skipped", "created-row-ids",
		"schema-name", "binding-uid", "columns", "resolve-only", "binding-exists", "names-incomplete", "rows-already-bound", "rows-resolved" })]
	[TestCase("upsert-data-binding-row-db", new[] { "error-code", "binding-name", "package-name" })]
	[TestCase("remove-data-binding-row-db", new[] { "error-code", "binding-name", "package-name" })]
	[TestCase("delete-data-binding-db", new[] { "error-code", "binding-name", "package-name", "bound-row-count" })]
	[Category("Unit")]
	[Description("Each data-binding contract lists error-code and its own result fields under their wire names and types, read from DataBindingDbExecutionResult (PR #2084 review).")]
	public void ToolContractGet_Should_List_Each_DataBinding_Tools_Own_Result_Fields(string toolName, string[] expectedFields) {
		// Arrange
		ToolContractGetTool tool = new();
		Dictionary<string, string> wireTypes = typeof(DataBindingDbExecutionResult).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			.Select(property => (Property: property,
				Name: property.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name))
			.Where(entry => entry.Name is not null)
			.ToDictionary(entry => entry.Name!, entry => {
				Type type = Nullable.GetUnderlyingType(entry.Property.PropertyType) ?? entry.Property.PropertyType;
				return type switch {
					_ when type == typeof(string) || type == typeof(Guid) => "string",
					_ when type == typeof(int) => "number",
					_ when type == typeof(bool) => "boolean",
					_ => "array"
				};
			});

		// Act
		ToolContractGetResponse result = tool.GetToolContracts(new ToolContractGetArgs([toolName]));

		// Assert
		IReadOnlyList<ToolContractField> fields = result.Tools!.Single().OutputContract.Fields;
		string[] dataBindingFields = fields.Select(field => field.Name).Where(wireTypes.ContainsKey).ToArray();
		dataBindingFields.Should().BeEquivalentTo(expectedFields,
			because: "each tool lists error-code and only the result fields it answers");
		foreach (ToolContractField field in fields.Where(field => wireTypes.ContainsKey(field.Name))) {
			field.Type.Should().Be(wireTypes[field.Name], because: $"'{field.Name}' is advertised with its wire type");
		}
	}
}
