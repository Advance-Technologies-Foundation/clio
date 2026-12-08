using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Common;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using Clio.Package;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerStoredReads;

namespace Clio.Mcp.E2E;

/// <summary>
/// <c>create-dynamic-case</c> over the real MCP server: a dry run that writes nothing, a create that writes the case,
/// its settings rows and bindings and the record-page bar, an equivalent re-run that answers already-present, a
/// different order on the same object that is refused as case-exists, and refusals that write nothing. Then
/// <c>describe-dynamic-case</c> and <c>modify-dynamic-case</c> on a case each test creates without the bar: a read by
/// object, a reorder planned and written, a stage removed and added back, a final stage group, and disable / enable.
/// Then <c>modify-dynamic-case-as-new-version</c> and <c>set-active-dynamic-case-version</c>: a version planned and
/// created inactive, the family described, activated, re-activated as unchanged and rolled back to the root, and an
/// inactive version described and changed in place by name with <c>enabled</c> refused on it; a version without a
/// stage a running case sits in, refused without confirm-stage-records and saved with it; an activation refused for a
/// filter that overlaps another enabled case of the object; a version of a case in a package that does not accept
/// changes; and an activation of an unknown member.
/// </summary>
/// <remarks>
/// <para>Runs on the ProcessDesigner lane. Its seed ships in the AutoTestClioMcp 7.8.0 test package, which the
/// lane's stand installs: the object <see cref="Entity"/> with the lookup column <see cref="StageColumn"/> over
/// <see cref="StageLookup"/> (four values ordered by an integer position column that differs from both the display
/// and the creation order), a non-lookup column <see cref="TextColumn"/>, a tabbed Freedom UI record page
/// registered in its RelatedPage add-on, and no case on the object. The case itself is written to
/// <see cref="Package"/>. Without the object the tests ignore themselves on a developer stand and fail on the lane
/// (<c>McpE2E:RequireProcessBuilder</c>), where a missing seed means the stand content is broken, not that the
/// tests should be skipped. The same holds for fewer than two Contact records and for a record whose case never
/// starts running. The read-only-package test reads the environment's installed cases and ignores itself, on the lane
/// too, when none is an active case without steps in a package that does not accept changes: the suite cannot make
/// a package read-only. Locally it needs <c>McpE2E__Sandbox__EnvironmentName</c>,
/// <c>McpE2E__AllowDestructiveMcpTests=true</c>, a CrtProcessBuilder that carries BuildCase and the seed.</para>
/// <para>Cleanup follows the undo order the result enables, strictly in sequence: the link-row binding, the
/// settings-row binding only when this run CREATED the settings row (a reused row may hold other cases' link rows,
/// which deleting it would cascade away), the case schema, then the record page's own body restored. A replacing
/// page schema this run created is reported rather than deleted, because a delete by name can reach the base page.</para>
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[Category(McpE2ECategories.ProcessDesigner)]
[AllureFeature(CreateDynamicCaseTool.CreateDynamicCaseToolName)]
[NonParallelizable]
public sealed class CreateDynamicCaseToolE2ETests {

	/// <summary>The first CrtProcessBuilder that carries BuildCase.</summary>
	private const string MinimumPackageVersion = CreateDynamicCaseOptions.MinimumProcessBuilderVersion;

	/// <summary>The first CrtProcessBuilder that carries DescribeCase, ModifyCase and the case version operations.</summary>
	private const string CaseChangePackageVersion = DynamicCaseChangeRequirement.MinimumProcessBuilderVersion;

	/// <summary>
	/// The first CrtProcessBuilder that binds a renamed stage value and a settings row whose filter column it wrote into
	/// the case's package (ENG-106719). Not a clio floor: the case tools keep theirs, and an older package is refused by
	/// convergence with this clio's bundle.
	/// </summary>
	private const string StageValueBindingPackageVersion = "1.6.6.232";

	/// <summary>
	/// The first CrtProcessBuilder whose ModifyCase carries the object mode, a change of the object's stage or filter
	/// column (ENG-106401): clio's own column-change floor.
	/// </summary>
	private const string ColumnChangePackageVersion = DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion;

	/// <summary>The member only a describe result document carries; it has no outcome.</summary>
	private const string DescribeMarker = "cases";

	private const string Subject = "create-dynamic-case";
	private const string Package = "Custom";
	private const string Entity = "UsrDcmTOrder";
	private const string StageColumn = "UsrStatus";
	private const string StageLookup = "UsrDcmTStatus";

	/// <summary>The binding the case designer, and a stage rename since CrtProcessBuilder 1.6.6.232, binds renamed
	/// stage values into.</summary>
	private const string DcmDataBinding = StageLookup + "_Dcm_Data";

	/// <summary>The lookup's integer position column, passed explicitly: only unprefixed names (Position,
	/// StageOrder, Number, StageNumber) are detected without it, and a custom column carries the Usr prefix.</summary>
	private const string OrderColumn = "UsrPosition";
	private const string TextColumn = "UsrName";
	private const int StageCount = 4;

	/// <summary>
	/// The filter column of the filter-overlap case: every object inherits it, it is a lookup of Contact, and it is not
	/// the stage column, so the seed needs no column of its own for it.
	/// </summary>
	private const string FilterColumn = "CreatedBy";

	/// <summary>How long a record inserted next to an enabled case is given to show its running case.</summary>
	/// <summary>How often describe is read while the platform starts a new record's case in the background.</summary>
	private static readonly TimeSpan RunningCasePollInterval = TimeSpan.FromSeconds(2);

	/// <summary>Reads of describe before a case that never starts running gives up: about 30 seconds.</summary>
	private const int RunningCaseAttempts = 15;

	/// <summary>How many cases of other packages the read-only case search describes before it gives up.</summary>
	private const int VendorCaseCandidates = 25;

	[Test]
	[Description("A dry run plans the case in the lookup's position order and writes nothing: no case schema and no settings row for the object appear, and the log holds exactly the verdict and the result document.")]
	[AllureName("A dry run plans the case and writes nothing")]
	public async Task CreateDynamicCase_ShouldPlanAndWriteNothing_OnADryRun() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		int casesBefore = (await CaseSchemaRowsAsync(context)).GetArrayLength();
		int settingsBefore = (await SettingsRowsAsync(context)).GetArrayLength();

		// Act
		CallToolResult planned = await CallAsync(context, new Dictionary<string, object?> { ["dry-run"] = true });

		// Assert
		IgnoreWhenProcessBuilderIsBehind(ToolText(planned), MinimumPackageVersion);
		ShouldHaveLanded(planned, "a dry run that passes every check is a success");
		JsonObject result = ResultOf(planned);
		Text(result, "outcome").Should().Be("planned", because: "a dry run plans");
		Text(result["case"]!.AsObject(), "orderSource").Should().StartWith("orderColumn:",
			because: "the seeded lookup orders by an integer position column");
		result["case"]!["stages"]!.AsArray().Should().HaveCount(StageCount, because: "one stage per lookup value");
		Text(result["page"]!.AsObject(), "status").Should().Be("planned",
			because: "the page checks and the append dry run ran too");
		ShouldHoldOnlyTheVerdictAndThePlan(planned);
		(await CaseSchemaRowsAsync(context)).GetArrayLength().Should().Be(casesBefore, because: "a dry run writes no case");
		(await SettingsRowsAsync(context)).GetArrayLength().Should().Be(settingsBefore,
			because: "a dry run writes no settings row");
	}

	[Test]
	[Description("The lifecycle on one object: create writes the case in the package with four ordered stages, full-mesh connections and the designer colour, both settings rows and their bindings, and the bar on the record page; an equivalent re-run answers already-present for case and page and writes nothing; a different explicit order on the same object is refused as case-exists.")]
	[AllureName("create-dynamic-case creates, re-runs as already-present and refuses a different case")]
	public async Task CreateDynamicCase_ShouldCreate_ThenAnswerAlreadyPresent_ThenRefuseADifferentCase() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		string pageDirectory = ScratchDirectory.CreateUnderPhysicalTemp("clio-dynamic-case-e2e");
		JsonObject? created = null;
		PageGetResponse? pageBefore = null;
		string? bodyBefore = null;
		try {
			CallToolResult planCall = await CallAsync(context, new Dictionary<string, object?> { ["dry-run"] = true });
			IgnoreWhenProcessBuilderIsBehind(ToolText(planCall), MinimumPackageVersion);
			JsonObject plan = ResultOf(planCall);
			string? pageName = Text(plan["page"]!.AsObject(), "pageSchemaName");
			pageName.Should().NotBeNullOrWhiteSpace(because: "the seeded object has a registered record page");
			pageBefore = await GetPageAsync(context, pageName!, pageDirectory);
			// The MCP get-page answers with files, and a later read of the same page overwrites them.
			bodyBefore = await File.ReadAllTextAsync(pageBefore.Files.BodyFile);

			// Act
			CallToolResult createCall = await CallAsync(context, []);
			created = ResultOf(createCall);
			CallToolResult rerunCall = await CallAsync(context, []);
			JsonArray stages = created["case"]!["stages"]!.AsArray();
			List<string> reversed = stages.Select(stage => Text(stage!.AsObject(), "value")!).Reverse().ToList();
			CallToolResult differentCall = await CallAsync(context, new Dictionary<string, object?> {
				["stages"] = reversed.Select(value => new Dictionary<string, object?> { ["value"] = value }).ToArray()
			});

			// Assert
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			Text(created, "outcome").Should().Be("created", because: "nothing existed on the object");
			JsonObject caseBlock = created["case"]!.AsObject();
			Text(caseBlock, "packageName").Should().Be(Package, because: "the case lands in the requested package");
			caseBlock["enabled"]!.GetValue<bool>().Should().BeTrue(because: "the bar shows only an enabled case");
			caseBlock["activeVersion"]!.GetValue<bool>().Should().BeTrue(because: "the bar shows only the active version");
			stages.Should().HaveCount(StageCount, because: "one stage per lookup value");
			stages.Select(stage => Text(stage!.AsObject(), "color")).Should().OnlyContain(color => color == "#0C8701",
				because: "a null colour crashes the Freedom UI bar");
			caseBlock["connections"]!["count"]!.GetValue<int>().Should().Be(StageCount * (StageCount - 1),
				because: "every stage is reachable from every other");
			Text(caseBlock, "designerUrl").Should().Contain("vm=DcmDesigner#case/", because: "the case opens by UId");
			created["obligations"]!["compileRequired"]!.GetValue<bool>().Should().BeFalse(because: "a case is interpreted");
			Text(created["page"]!.AsObject(), "status").Should().Be("inserted", because: "the bar was added");
			await ShouldStoreTheCaseAsync(context, caseBlock, stages);
			await ShouldStoreTheSettingsAsync(context, created["settings"]!.AsObject());
			await ShouldCarryTheBarAsync(context, pageName!, pageDirectory);

			ShouldHaveLanded(rerunCall, "an equivalent re-run is a success");
			JsonObject rerun = ResultOf(rerunCall);
			Text(rerun, "outcome").Should().Be("already-present", because: "the equivalent case exists");
			Text(rerun["page"]!.AsObject(), "status").Should().Be("already-present", because: "the bar exists");

			ShouldBeRefusedOnce(differentCall, "another order is another case");
			Text(ResultOf(differentCall), "errorCode").Should().Be("case-exists",
				because: "create does not change an existing case; modify-dynamic-case does");
			(await CaseSchemaRowsAsync(context)).GetArrayLength().Should().Be(1,
				because: "neither the re-run nor the refusal wrote a second case");
		} finally {
			await CleanUpAsync(context, created, pageBefore, bodyBefore, pageDirectory);
			ScratchDirectory.TryDelete(pageDirectory);
		}
	}

	[Test]
	[Description("A column that is not a lookup is refused as column-not-lookup and an unknown stage value as stage-value-unknown; neither writes a case.")]
	[AllureName("create-dynamic-case refuses a non-lookup column and an unknown stage value")]
	public async Task CreateDynamicCase_ShouldRefuseAndWriteNothing_WhenTheColumnOrAStageIsWrong() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		int casesBefore = (await CaseSchemaRowsAsync(context)).GetArrayLength();
		int settingsBefore = (await SettingsRowsAsync(context)).GetArrayLength();

		// Act
		CallToolResult notLookup = await CallAsync(context, new Dictionary<string, object?> {
			["stage-column-name"] = TextColumn
		});
		// Two items: an explicit list of one stage is refused by its count (a case keeps 2 to 20) before its values.
		CallToolResult unknownValue = await CallAsync(context, new Dictionary<string, object?> {
			["stages"] = new[] { "No such stage", "Nor this one" }
		});

		// Assert
		IgnoreWhenProcessBuilderIsBehind(ToolText(notLookup), MinimumPackageVersion);
		ShouldBeRefusedOnce(notLookup, "a text column has no values to become stages");
		Text(ResultOf(notLookup), "errorCode").Should().Be("column-not-lookup", because: "the code names the reason");
		ShouldBeRefusedOnce(unknownValue, "a stage must name a lookup value");
		Text(ResultOf(unknownValue), "errorCode").Should().Be("stage-value-unknown", because: "the code names the reason");
		(await CaseSchemaRowsAsync(context)).GetArrayLength().Should().Be(casesBefore, because: "a refusal writes nothing");
		(await SettingsRowsAsync(context)).GetArrayLength().Should().Be(settingsBefore,
			because: "a refusal writes no settings row");
	}

	[Test]
	[Description("The filter arguments are bound over stdio and refused before any write: deactivate-unfiltered without a filter and filter with remove-filter as invalid-request by clio, a filter on a text column as filter-column-invalid by the server.")]
	[AllureName("create-dynamic-case and modify-dynamic-case refuse wrong filter arguments")]
	public async Task DynamicCase_ShouldRefuseWrongFilterArguments_AndWriteNothing() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		int casesBefore = (await CaseSchemaRowsAsync(context)).GetArrayLength();
		int settingsBefore = (await SettingsRowsAsync(context)).GetArrayLength();

		// Act
		CallToolResult deactivateAlone = await CallAsync(context, new Dictionary<string, object?> {
			["dry-run"] = true, ["deactivate-unfiltered"] = true
		});
		CallToolResult textFilter = await CallAsync(context, new Dictionary<string, object?> {
			["dry-run"] = true,
			["filter"] = new Dictionary<string, object?> { ["column"] = TextColumn, ["values"] = new[] { "x" } }
		});
		CallToolResult filterAndRemove = await ProcessDesignerE2EArrange.CallToolAsync(context,
			ModifyDynamicCaseTool.ModifyDynamicCaseToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["entity-schema-name"] = Entity,
				["dry-run"] = true,
				["filter"] = new Dictionary<string, object?> { ["column"] = TextColumn, ["values"] = new[] { "x" } },
				["remove-filter"] = true
			});

		// Assert
		IgnoreWhenProcessBuilderIsBehind(ToolText(textFilter), MinimumPackageVersion);
		ShouldBeRefused(deactivateAlone, "deactivate-unfiltered disables a case only to let a filtered one start");
		LogText(deactivateAlone).Should().Contain("[invalid-request]", because: "clio names the stable code");
		ShouldBeRefusedOnce(textFilter, "a filter column must be a lookup of the object");
		Text(ResultOf(textFilter), "errorCode").Should().Be("filter-column-invalid", because: "the code names the reason");
		ShouldBeRefused(filterAndRemove, "a filter and its removal contradict each other");
		LogText(filterAndRemove).Should().Contain("[invalid-request]", because: "clio names the stable code");
		(await CaseSchemaRowsAsync(context)).GetArrayLength().Should().Be(casesBefore, because: "a refusal writes nothing");
		(await SettingsRowsAsync(context)).GetArrayLength().Should().Be(settingsBefore,
			because: "a refusal writes no settings row");
	}

	[Test]
	[Description("The column-change arguments are bound over stdio and a malformed column change is refused invalid-request by clio before any server call: package-name without a column, a column change that names a case, a cleared stage column, and a column change sent with a case change. Nothing is written.")]
	[AllureName("modify-dynamic-case refuses a malformed column change")]
	public async Task ModifyDynamicCase_ShouldRefuseAMalformedColumnChange_AndWriteNothing() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync();
		int settingsBefore = (await SettingsRowsAsync(context)).GetArrayLength();
		(Dictionary<string, object?> Call, string Reason)[] calls = [
			(new() { ["entity-schema-name"] = Entity, ["package-name"] = Package }, "go with stage-column-name or filter-column-name"),
			(new() { ["case-name"] = Entity + "Case", ["stage-column-name"] = StageColumn },
				"name the object by entity-schema-name"),
			(new() { ["entity-schema-name"] = Entity, ["stage-column-name"] = "" }, "stage-column-name cannot be cleared"),
			(new() { ["entity-schema-name"] = Entity, ["filter-column-name"] = FilterColumn }, "package-name is required"),
			(new() { ["entity-schema-name"] = Entity, ["filter-column-name"] = FilterColumn, ["caption"] = "E2E" }, "sent alone"),
			// An empty filter-column-name must survive the stdio binding as "": only then is it a column change, which the
			// caption next to it makes clio refuse as one.
			(new() { ["entity-schema-name"] = Entity, ["filter-column-name"] = "", ["caption"] = "E2E" }, "sent alone")
		];

		// Act
		List<(CallToolResult Result, string Reason)> results = [];
		foreach ((Dictionary<string, object?> call, string reason) in calls) {
			call["environment-name"] = context.EnvironmentName;
			call["dry-run"] = true;
			results.Add((await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyDynamicCaseTool.ModifyDynamicCaseToolName, call), reason));
		}

		// Assert
		foreach ((CallToolResult result, string reason) in results) {
			ShouldBeRefused(result, "clio refuses a malformed column change before it reaches the package");
			LogText(result).Should().Contain("[invalid-request]", because: "clio names the stable code")
				.And.Contain(reason, because: "the refusal names the rule the call broke");
		}
		(await SettingsRowsAsync(context)).GetArrayLength().Should().Be(settingsBefore,
			because: "a refusal writes no settings row");
	}

	[Test]
	[Description("A filter-column-name change on an object with an enabled unfiltered case, as the Cases page does it: the dry run answers planned with settings.status planned, the new filter column and the case in deactivatedCases; the write without deactivate-cases is refused deactivation-confirmation-required with the same case, and nothing is written: the case stays enabled.")]
	[AllureName("modify-dynamic-case plans a filter-column-name change and asks before deactivating")]
	public async Task ModifyDynamicCase_ShouldPlanAColumnChange_AndAskBeforeDeactivating() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(ColumnChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			string caseName = CaseNameOf(created);
			// The settings row outlives the cases on it, so an earlier run may have set its filter column already; the
			// other Contact lookup of every object makes this a change whichever one is stored.
			string filterColumn = Text(created["settings"]!.AsObject(), "filterColumnName") == FilterColumn
				? "ModifiedBy"
				: FilterColumn;
			Dictionary<string, object?> columnChange = new() {
				["environment-name"] = context.EnvironmentName,
				["entity-schema-name"] = Entity,
				["filter-column-name"] = filterColumn,
				["package-name"] = Package,
				["dry-run"] = true
			};

			// Act
			CallToolResult planned = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyDynamicCaseTool.ModifyDynamicCaseToolName, columnChange);
			IgnoreWhenProcessBuilderIsBehind(ToolText(planned), ColumnChangePackageVersion);
			// The package refuses the write below only when the plan deactivates a case. A plan that lists none would
			// make it a real write of the shared sandbox's settings rows, which the cleanup does not put back, so the
			// write is sent only once the plan has listed this run's case.
			ShouldHaveLanded(planned, "a dry run needs no yes: it lists the cases the write would deactivate");
			JsonObject plan = ResultOf(planned);
			if (Text(plan, "outcome") != "planned" || !DeactivatedNames(plan).Contains(caseName)) {
				Assert.Fail($"The dry run did not list {caseName} to deactivate, so the unconfirmed write would change "
					+ $"the settings rows of {Entity}; it was not sent. The server said: {LogText(planned)}");
			}
			// A write without the user's yes: refused before anything is written, so the stand keeps its columns.
			columnChange["dry-run"] = false;
			CallToolResult unconfirmed = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyDynamicCaseTool.ModifyDynamicCaseToolName, columnChange);

			// Assert
			Text(plan, "outcome").Should().Be("planned", because: "a dry run writes nothing");
			JsonObject planSettings = plan["settings"]!.AsObject();
			Text(planSettings, "status").Should().Be("planned", because: "the rows are not written on a dry run");
			Text(planSettings, "filterColumnName").Should().Be(filterColumn,
				because: "settings shows the filter column the row would name");
			Text(planSettings, "stageColumnName").Should().Be(StageColumn, because: "the stage column is kept");
			DeactivatedNames(plan).Should().Contain(caseName, because: "the plan names the case it would deactivate");
			ShouldBeRefusedOnce(unconfirmed, "a column change deactivates the case, so the user agrees first");
			JsonObject refusal = ResultOf(unconfirmed);
			Text(refusal, "errorCode").Should().Be(DynamicCaseColumnChangeCodes.DeactivationConfirmationRequired,
				because: "the code names the yes that is missing");
			DeactivatedNames(refusal).Should().Contain(caseName, because: "the refusal lists the cases to show the user");
			Text(refusal["settings"]!.AsObject(), "status").Should().Be("planned",
				because: "a refusal awaiting the yes writes no row");
			JsonObject after = await DescribeCaseAsync(context, created);
			after["enabled"]!.GetValue<bool>().Should().BeTrue(because: "neither call deactivated anything");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A stage-column-name change on an object with an enabled case, dry run only: it answers planned with settings.status planned, the previous and the new stage column and the case in deactivatedCases, since a case on the old stage column cannot run on the new one; nothing is written and the case stays enabled.")]
	[AllureName("modify-dynamic-case plans a stage-column-name change")]
	public async Task ModifyDynamicCase_ShouldPlanAStageColumnChange_AndWriteNothing() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(ColumnChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			string caseName = CaseNameOf(created);
			// Any lookup of the object with a display column can be a stage column; it must not be the stored filter
			// column, which an earlier run may have set to either Contact lookup every object inherits.
			string stageColumn = Text(created["settings"]!.AsObject(), "filterColumnName") == "ModifiedBy"
				? "CreatedBy"
				: "ModifiedBy";

			// Act
			CallToolResult planned = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyDynamicCaseTool.ModifyDynamicCaseToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["entity-schema-name"] = Entity,
					["stage-column-name"] = stageColumn,
					["package-name"] = Package,
					["dry-run"] = true
				});

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(planned), ColumnChangePackageVersion);
			ShouldHaveLanded(planned, "a dry run needs no yes: it lists the cases the write would deactivate");
			JsonObject plan = ResultOf(planned);
			Text(plan, "outcome").Should().Be("planned", because: "a dry run writes nothing");
			JsonObject planSettings = plan["settings"]!.AsObject();
			Text(planSettings, "status").Should().Be("planned", because: "the rows are not written on a dry run");
			Text(planSettings, "previousStageColumnName").Should().Be(StageColumn,
				because: "settings names the stage column the row holds now");
			Text(planSettings, "stageColumnName").Should().Be(stageColumn,
				because: "settings shows the stage column the row would name");
			DeactivatedNames(plan).Should().Contain(caseName,
				because: "a case on the old stage column cannot run on the new one, so the plan deactivates it");
			JsonObject after = await DescribeCaseAsync(context, created);
			after["enabled"]!.GetValue<bool>().Should().BeTrue(because: "a dry run deactivated nothing");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	private static List<string> DeactivatedNames(JsonObject result) =>
		[.. (result["deactivatedCases"] as JsonArray ?? []).Select(item => Text(item!.AsObject(), "caseName")!)];

	[Test]
	[Description("describe-dynamic-case by object reads the case create wrote: one case, enabled, the stages in the UsrPosition order, no running case and no stage group.")]
	[AllureName("describe-dynamic-case reads a case by its object")]
	public async Task DescribeDynamicCase_ShouldReadTheCase_ByItsObject() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");

			// Act
			CallToolResult describeCall = await DescribeAsync(context, new Dictionary<string, object?> {
				["entity-schema-name"] = Entity
			});

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(describeCall), CaseChangePackageVersion);
			ShouldHaveLanded(describeCall, "the object has a case to read");
			JsonArray cases = ResultOf(describeCall, DescribeMarker)["cases"]!.AsArray();
			cases.Should().ContainSingle(because: "create wrote one case on the object");
			JsonObject described = cases[0]!.AsObject();
			Text(described, "schemaName").Should().Be(CaseNameOf(created), because: "it is the case create wrote");
			described["enabled"]!.GetValue<bool>().Should().BeTrue(because: "create enables the case");
			StageValues(described).Should().Equal(StageValues(created["case"]!.AsObject()),
				because: "the stages are read in the stored order, the lookup's UsrPosition order create wrote");
			(described["runningInstances"]?.GetValue<int>() ?? -1).Should().Be(0,
				because: "a case nothing has started yet has no running case");
			described["stages"]!.AsArray().Should().OnlyContain(stage => stage!["group"] == null,
				because: "create wrote no stage group");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("describe-dynamic-case answers records on every stage: the records that hold its value, finished cases included, a count from 0 up.")]
	[AllureName("describe-dynamic-case counts the records per stage")]
	public async Task DescribeDynamicCase_ShouldCountTheRecordsPerStage() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");

			// Act
			JsonObject described = await DescribeCaseAsync(context, created);

			// Assert
			described["stages"]!.AsArray().Should().OnlyContain(
				stage => stage!["records"] != null && stage["records"]!.GetValue<int>() >= 0,
				because: "every stage reports the records that hold its value, so a final stage records reached is not 0");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A stage caption renames the stage's lookup value for every record, so without confirm-value-rename it is refused value-rename-confirmation-required; a caption that is another value's name is refused stage-value-ambiguous even with the flag. Nothing is written: the stage and its value keep their names.")]
	[AllureName("modify-dynamic-case refuses a stage rename without the user's yes and to a taken name")]
	public async Task ModifyDynamicCase_ShouldRefuseAStageRename_WithoutTheUsersYesOrToATakenName() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			JsonObject caseBlock = created["case"]!.AsObject();
			List<string> stored = StageValues(caseBlock);
			string first = stored[0];
			string firstCaption = Text(StageOf(caseBlock, first), "caption")!;
			string secondCaption = Text(StageOf(caseBlock, stored[1]), "caption")!;

			// Act
			CallToolResult unconfirmedCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithCaption(stored, first, firstCaption + " E2E")
			});
			CallToolResult takenCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithCaption(stored, first, secondCaption),
				["confirm-value-rename"] = true
			});

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(unconfirmedCall), CaseChangePackageVersion);
			ShouldBeRefusedOnce(unconfirmedCall, "a value rename reaches every record, so the user agrees first");
			Text(ResultOf(unconfirmedCall), "errorCode").Should().Be("value-rename-confirmation-required",
				because: "the code names the yes that is missing");
			ShouldBeRefusedOnce(takenCall, "two values would read the same on the bar");
			Text(ResultOf(takenCall), "errorCode").Should().Be("stage-value-ambiguous",
				because: "the name is another value's");
			JsonObject after = await DescribeCaseAsync(context, created);
			Text(StageOf(after, first), "caption").Should().Be(firstCaption, because: "a refusal writes nothing");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A confirmed stage rename carries the renamed lookup value with the case's package, as the case designer does: the value's row is bound into Custom (as UsrDcmTStatus_Dcm_Data when Custom has no binding of the lookup), the binding ships the new name, only the display column Name is updated on install and Id stays the key; a second rename adds its row to the same binding and keeps the first.")]
	[AllureName("modify-dynamic-case binds a renamed stage value into the case's package")]
	public async Task ModifyDynamicCase_ShouldBindARenamedStageValue_IntoTheCasesPackage() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(StageValueBindingPackageVersion);
		JsonObject? created = null;
		Dictionary<string, string> originalCaptions = [];
		List<string> carriersBefore = [];
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), StageValueBindingPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			JsonObject caseBlock = created["case"]!.AsObject();
			List<string> stored = StageValues(caseBlock);
			string first = stored[0];
			string second = stored[1];
			// The names are read, not assumed, and a suffix an earlier run's failed revert left is dropped, so the revert
			// below heals the shared seed instead of stacking suffixes.
			originalCaptions[first] = WithoutRunSuffix(Text(StageOf(caseBlock, first), "caption")!);
			originalCaptions[second] = WithoutRunSuffix(Text(StageOf(caseBlock, second), "caption")!);
			string suffix = Guid.NewGuid().ToString("N")[..6];
			string firstRenamed = $"{originalCaptions[first]} {suffix}";
			string secondRenamed = $"{originalCaptions[second]} {suffix}";
			carriersBefore = await StageLookupCarriersAsync(context);
			if (carriersBefore.Count > 0 && !carriersBefore.Contains(DcmDataBinding)) {
				// The package routes each renamed row to the binding that already carries it, so with another binding of
				// the lookup in the case's package this test cannot tell which binding a row lands in.
				Assert.Ignore($"{Package} on '{context.EnvironmentName}' already binds {StageLookup} as "
					+ $"{string.Join(", ", carriersBefore)}; this test needs no binding of it, or only {DcmDataBinding}.");
			}

			// Act
			CallToolResult firstCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithCaptions(stored, new Dictionary<string, string> { [first] = firstRenamed }),
				["confirm-value-rename"] = true
			});
			IgnoreWhenProcessBuilderIsBehind(ToolText(firstCall), StageValueBindingPackageVersion);
			CallToolResult secondCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithCaptions(stored, new Dictionary<string, string> { [second] = secondRenamed }),
				["confirm-value-rename"] = true
			});

			// Assert
			ShouldHaveLanded(firstCall, "a confirmed rename to a free name is a valid change");
			Text(ResultOf(firstCall), "outcome").Should().Be("modified", because: "the value was renamed");
			(ResultOf(firstCall)["warnings"] as JsonArray ?? []).Should().BeEmpty(
				because: "a bind that fails keeps the rename and answers a warning; this one must not have failed");
			(await StageLookupCarriersAsync(context)).Should().Equal([DcmDataBinding],
				because: "with no other binding of the lookup in the case's package, the rename is bound under the designer's name");
			string.Join("\n", ResultOf(firstCall)["notes"]!.AsArray().Select(note => note!.GetValue<string>()))
				.Should().Contain($"'{DcmDataBinding}'", because: "the note names the binding that carries the new name");
			ShouldHaveLanded(secondCall, "a second confirmed rename is a valid change");
			string shipped = await ReadBindingTextAsync(context, DcmDataBinding);
			shipped.Should().ContainEquivalentOf($"Id={first}", because: "the first renamed value stays in the binding");
			shipped.Should().ContainEquivalentOf($"Id={second}",
				because: "a later rename adds its row to the binding and keeps the earlier one");
			shipped.Should().Contain($"Name={firstRenamed}", because: "the binding ships the first value's new name");
			shipped.Should().Contain($"Name={secondRenamed}", because: "the binding ships the second value's new name");
			Dictionary<string, (bool Force, bool Key)> columns = await BindingColumnsAsync(context, DcmDataBinding, Package);
			columns.Should().ContainKeys(["Id", "Name"], because: "the binding ships the row's key and its display column");
			columns["Name"].Force.Should().BeTrue(because: "installing the package elsewhere must bring the new name");
			columns["Id"].Key.Should().BeTrue(because: "the row is matched by its Id, so every record keeps its value");
			if (!carriersBefore.Contains(DcmDataBinding)) {
				columns.Where(column => column.Value.Force).Select(column => column.Key).Should().Equal(["Name"],
					because: "only the display column is forced: an install must not overwrite the target's other columns");
			}
		} finally {
			await RevertStageRenamesAsync(context, created, originalCaptions, carriersBefore);
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A filter written on a case's settings row re-binds the row so the filter column reaches another environment: settings.bindings names every binding the re-bind saved, each ships Filters updated on install with Id as the key; SysDcmSettings_<id>, refreshed, keeps every other column's flags, and when the re-bind created it, forces Filters only.")]
	[AllureName("modify-dynamic-case re-binds the settings row after a filter column write")]
	public async Task ModifyDynamicCase_ShouldRebindTheSettingsRow_WhenAFilterSetsItsColumn() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(StageValueBindingPackageVersion);
		JsonObject? created = null;
		string? settingsBinding = null;
		bool boundBefore = true;
		try {
			List<string> contacts = await ContactIdsAsync(context);
			if (contacts.Count < 1) {
				IgnoreOrFailOnTheLane($"A filtered case needs a Contact record on '{context.EnvironmentName}'; it has none.",
					"A deployed Creatio has contacts, so the lane's stand is broken.");
			}
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), StageValueBindingPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			JsonObject settings = created["settings"]!.AsObject();
			string settingsId = Text(settings, "sysDcmSettingsId")!;
			settingsBinding = $"SysDcmSettings_{Guid.Parse(settingsId):N}";
			// The settings row outlives the cases on it, so an earlier run may have set its filter column already; the
			// other Contact lookup of every object makes this call set the column whichever one is stored.
			string filterColumn = Text(settings, "filterColumnName") == FilterColumn ? "ModifiedBy" : FilterColumn;
			// SysDcmSettings_<id> is not unique across packages: an installed package may ship a binding of the same row
			// under the same name. Before, after and boundBefore are therefore read in the case's package only, so a copy
			// in another package neither mixes its flags in nor stops the cleanup of a binding this run added to Custom.
			Dictionary<string, (bool Force, bool Key)> before = await BindingColumnsAsync(context, settingsBinding, Package);
			boundBefore = before.Count > 0;

			// Act
			CallToolResult filterCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["filter"] = new Dictionary<string, object?> { ["column"] = filterColumn, ["values"] = new[] { contacts[0] } }
			});
			IgnoreWhenProcessBuilderIsBehind(ToolText(filterCall), StageValueBindingPackageVersion);

			// Assert
			ShouldHaveLanded(filterCall, $"a lookup of Contact is a valid filter column of {Entity}");
			JsonObject result = ResultOf(filterCall);
			Text(result, "outcome").Should().Be("modified", because: "the filter is new");
			(result["warnings"] as JsonArray ?? []).Should().BeEmpty(
				because: "a re-bind that fails keeps the filter and answers a warning; this one must not have failed");
			Text(result["settings"]!.AsObject(), "filterColumnName").Should().Be(filterColumn,
				because: "the settings row now names the filter column");
			List<string> saved = [.. result["settings"]!["bindings"]!.AsArray().Select(binding => binding!.GetValue<string>())];
			saved.Should().NotBeEmpty(because: "settings.bindings names the bindings the re-bind saved");
			if (boundBefore) {
				saved.Should().Contain(settingsBinding, because: "the re-bind refreshes every editable carrier of the row");
			}
			foreach (string binding in saved) {
				// A saved name may also be carried by a package the re-bind does not edit (a read-only one keeps its
				// flags), so the columns are read per package: some carrier must be the saved one, and the case's own
				// package, when it carries the name, always is.
				Dictionary<string, Dictionary<string, (bool Force, bool Key)>> carriers =
					await BindingColumnsByPackageAsync(context, binding);
				carriers.Should().NotBeEmpty(because: $"settings.bindings names {binding} only when the re-bind saved it");
				carriers.Should().Contain(carrier => IsSavedSettingsBinding(carrier.Value),
					because: $"the carrier of {binding} the re-bind saved forces Filters, so installing its package "
						+ "elsewhere brings the filter column, and keys the settings row by its Id");
				if (carriers.TryGetValue(Package, out Dictionary<string, (bool Force, bool Key)>? own)) {
					IsSavedSettingsBinding(own).Should().BeTrue(
						because: $"{Package} is the case's package and editable, so its {binding} is always re-bound");
				}
			}
			Dictionary<string, (bool Force, bool Key)> after = await BindingColumnsAsync(context, settingsBinding, Package);
			if (boundBefore) {
				after.Where(column => column.Key != "Filters").Should().BeEquivalentTo(
					before.Where(column => column.Key != "Filters"),
					because: "a refresh forces Filters and keeps every other column's flags");
			} else if (saved.Contains(settingsBinding)) {
				after.Where(column => column.Value.Force).Select(column => column.Key).Should().Equal(["Filters"],
					because: "a binding the re-bind creates forces Filters only, so it never overwrites the stage column");
			}
		} finally {
			// The case, its link row and (when this run created the settings row) the row's binding first, in the fixture's
			// undo order; then a SysDcmSettings_ binding the re-bind added to a reused row is deleted as a binding only, so
			// the shared settings row and the other cases' link rows on it stay.
			await CleanUpAsync(context, created, null, null, string.Empty);
			// A refused create answers no settings block and wrote nothing, so there is nothing to undo here; the
			// ShouldHaveLanded above has already failed the test with the refusal's code.
			bool reusedRow = created?["settings"] is JsonObject createdSettings
				&& Text(createdSettings, "status") != "created";
			if (!boundBefore && reusedRow && settingsBinding is not null) {
				await DeleteCasePackageBindingAsync(context, settingsBinding);
			}
			if (reusedRow) {
				await TestContext.Error.WriteLineAsync($"The reused settings row of {Entity} keeps the filter column this "
					+ "run set; the next filtered case on it sets its own.");
			}
		}
	}

	[Test]
	[Description("A modify-dynamic-case dry run that reorders the stages answers planned with the moves in the diff, logs only the verdict and the result document, and writes nothing: the stored order is unchanged.")]
	[AllureName("modify-dynamic-case plans a reorder and writes nothing")]
	public async Task ModifyDynamicCase_ShouldPlanAReorder_AndWriteNothing_OnADryRun() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());

			// Act
			CallToolResult planCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = SwapFirstTwo(stored),
				["dry-run"] = true
			});

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(planCall), CaseChangePackageVersion);
			ShouldHaveLanded(planCall, "a dry run that passes every check is a success");
			JsonObject plan = ResultOf(planCall);
			Text(plan, "outcome").Should().Be("planned", because: "a dry run plans");
			ShouldHoldOnlyTheVerdictAndThePlan(planCall);
			plan["diff"]!["moved"]!.AsArray().Should().NotBeEmpty(because: "two stages swap places");
			StageValues(await DescribeCaseAsync(context, created)).Should().Equal(stored,
				because: "a dry run writes nothing");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A reorder is written in place: modified, the case schema UId stays, the stored order follows the list, every stage keeps its UId and every stage still connects to every other; the same call again answers unchanged.")]
	[AllureName("modify-dynamic-case reorders in place and a re-run is unchanged")]
	public async Task ModifyDynamicCase_ShouldReorderInPlace_ThenAnswerUnchanged() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			Dictionary<string, string> uidsBefore = StageUIdsByValue(await DescribeCaseAsync(context, created));
			string[] reordered = SwapFirstTwo(StageValues(created["case"]!.AsObject()));

			// Act
			CallToolResult firstCall = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = reordered });
			CallToolResult secondCall = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = reordered });

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(firstCall), CaseChangePackageVersion);
			ShouldHaveLanded(firstCall, "a reorder of the stored stages is a valid change");
			Text(ResultOf(firstCall), "outcome").Should().Be("modified", because: "the order changed");
			JsonObject after = await DescribeCaseAsync(context, created);
			StageValues(after).Should().Equal(reordered, because: "the stored order follows the list");
			StageUIdsByValue(after).Should().Equal(uidsBefore,
				because: "a stage that stays keeps its UId, so a running case keeps its place");
			Text(after, "schemaUId").Should().Be(Text(created["case"]!.AsObject(), "schemaUId"),
				because: "the save is in place: the same case schema, not a new version");
			after["connections"]!["count"]!.GetValue<int>().Should().Be(reordered.Length * (reordered.Length - 1),
				because: "every stage still connects to every other and no connection is left dangling");
			ShouldHaveLanded(secondCall, "the same call again is a success");
			Text(ResultOf(secondCall), "outcome").Should().Be("unchanged", because: "nothing is left to change");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A stage left out of the list is removed and added back by naming it again: the re-added stage gets a new stage UId and the designer colour, keeps its lookup value, and the other stages keep their UIds.")]
	[AllureName("modify-dynamic-case removes a stage and adds it back")]
	public async Task ModifyDynamicCase_ShouldRemoveAStage_ThenAddItBack() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());
			Dictionary<string, string> uidsBefore = StageUIdsByValue(await DescribeCaseAsync(context, created));
			string removed = stored[1];

			// Act
			CallToolResult removeCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = stored.Where(value => value != removed).ToArray()
			});
			JsonObject afterRemove = await DescribeCaseAsync(context, created);
			CallToolResult addCall = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = stored.ToArray() });

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(removeCall), CaseChangePackageVersion);
			ShouldHaveLanded(removeCall, "a stage nothing sits in can be removed");
			ResultOf(removeCall)["diff"]!["removed"]!.AsArray()
				.Select(change => Text(change!.AsObject(), "value")).Should().Equal([removed],
					because: "the stage left out is the one removed");
			StageValues(afterRemove).Should().NotContain(removed, because: "the removal was stored");
			ShouldHaveLanded(addCall, "a lookup value of the stage column can be added");
			ResultOf(addCall)["diff"]!["added"]!.AsArray()
				.Select(change => Text(change!.AsObject(), "value")).Should().Equal([removed],
					because: "the value named again is the one added");
			JsonObject after = await DescribeCaseAsync(context, created);
			StageValues(after).Should().Equal(stored, because: "the stage is back in its place");
			JsonObject readded = StageOf(after, removed);
			Text(readded, "uId").Should().NotBe(uidsBefore[removed], because: "a re-added stage is a new stage");
			Text(readded, "color").Should().Be("#0C8701", because: "a new stage takes the designer colour");
			StageUIdsByValue(after).Where(pair => pair.Key != removed).Should()
				.BeEquivalentTo(uidsBefore.Where(pair => pair.Key != removed), because: "the other stages keep their UIds");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("Steps inside a stage: a dry run with a stage's steps and transitionType answers planned and writes nothing; the write stores two Perform task steps, the second after the first and with a hint, and the stage's transitionType, read back by describe-dynamic-case; the same call again, hint included, answers unchanged, and so does the stage's steps sent back as describe returns them, with no warning; a kept step sent back as describe returns it while the step it waited for is left out lands, the diff reports startsWithStage and removed, and describe shows the kept step starting with the stage.")]
	[AllureName("modify-dynamic-case plans, writes and describes the steps of a stage")]
	public async Task ModifyDynamicCase_ShouldPlanThenWriteTheStepsOfAStage() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());
			object[] withSteps = WithSteps(stored, stored[1], "afterRequired",
				Step("Check the order", required: true), Step("Send contract", after: "Check the order", hint: "Attach the price list"));

			// Act
			CallToolResult dryRun = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = withSteps, ["dry-run"] = true });
			JsonObject afterDryRun = await DescribeCaseAsync(context, created);
			CallToolResult write = await ModifyAsync(context, created, new Dictionary<string, object?> { ["stages"] = withSteps });
			JsonObject after = await DescribeCaseAsync(context, created);
			CallToolResult again = await ModifyAsync(context, created, new Dictionary<string, object?> { ["stages"] = withSteps });
			JsonNode described = StageOf(after, stored[1])["steps"]!.DeepClone();
			CallToolResult echo = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithDescribedSteps(stored, stored[1], described)
			});
			CallToolResult dropSource = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithDescribedSteps(stored, stored[1], new JsonArray(described[1]!.DeepClone()))
			});
			JsonObject afterDrop = await DescribeCaseAsync(context, created);

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(dryRun), CaseChangePackageVersion);
			ShouldHaveLanded(dryRun, "a Perform task step is a valid change");
			Text(ResultOf(dryRun), "outcome").Should().Be("planned", because: "a dry run only plans");
			StepsOf(StageOf(afterDryRun, stored[1])).Should().BeEmpty(because: "the dry run wrote nothing");
			ShouldHaveLanded(write, "the planned steps can be written");
			Text(ResultOf(write), "outcome").Should().Be("modified", because: "the steps were written");
			JsonObject stage = StageOf(after, stored[1]);
			Text(stage, "transitionType").Should().Be("afterRequired", because: "the stage moves on after its required steps");
			List<JsonObject> steps = StepsOf(stage);
			steps.Select(step => Text(step, "caption")).Should().Equal(["Check the order", "Send contract"],
				because: "the steps are stored in the order sent");
			steps.Should().OnlyContain(step => Text(step, "type") == "performTask", because: "both steps are Perform tasks");
			steps[0]["required"]!.GetValue<bool>().Should().BeTrue(because: "the first step was sent as required");
			steps[1]["required"]!.GetValue<bool>().Should().BeFalse(because: "a Perform task is optional by default");
			Text(steps[1], "after").Should().Be("Check the order", because: "the second step waits for the first");
			Text(steps[1], "hint").Should().Be("Attach the price list", because: "a Perform task's block is written");
			ShouldHaveLanded(again, "the same call again is a success");
			Text(ResultOf(again), "outcome").Should().Be("unchanged",
				because: "the steps are stored as sent, and a block equal to the stored one changes nothing");
			ShouldHaveLanded(echo, "describe's steps sent back are taken as they are");
			Text(ResultOf(echo), "outcome").Should().Be("unchanged",
				because: "what only describe reports is ignored, and every block is what the step stores");
			(ResultOf(echo)["warnings"] as JsonArray ?? []).Should().BeEmpty(
				because: "what only describe reports on a step is ignored without a warning: the whole-list rule makes the copy routine");
			ShouldHaveLanded(dropSource, "a step sent back as describe returns it may outlive the step it waited for");
			ResultOf(dropSource)["diff"]!["steps"]!.AsArray().Select(change => Text(change!.AsObject(), "change"))
				.Should().BeEquivalentTo(["startsWithStage", "removed"],
					because: "the step left out is removed, and the step that waited for it starts with the stage");
			List<JsonObject> left = StepsOf(StageOf(afterDrop, stored[1]));
			left.Select(step => Text(step, "caption")).Should().Equal(["Send contract"], because: "only the kept step stays");
			left[0]["after"].Should().BeNull(because: "the kept step starts with the stage once its earlier step is gone");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("Steps inside a stage (ENG-107646): a change that names another stage's steps leaves the steps of a stage it does not name as they are, and a stage's whole list without a stored step removes that step.")]
	[AllureName("modify-dynamic-case keeps the steps of a stage it does not name")]
	public async Task ModifyDynamicCase_ShouldKeepTheStepsOfAStageItDoesNotName() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());
			CallToolResult first = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithSteps(stored, stored[0], null, Step("Review the order"), Step("Call the client"))
			});
			IgnoreWhenProcessBuilderIsBehind(ToolText(first), CaseChangePackageVersion);
			ShouldHaveLanded(first, "the first stage takes two steps");

			// Act
			CallToolResult second = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithSteps(stored, stored[2], null, Step("Ship it"))
			});
			CallToolResult third = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithSteps(stored, stored[0], null, Step("Review the order"))
			});
			JsonObject after = await DescribeCaseAsync(context, created);

			// Assert
			ShouldHaveLanded(second, "another stage's steps can be written");
			ShouldHaveLanded(third, "a step left out of its stage's list is removed");
			StepsOf(StageOf(after, stored[0])).Select(step => Text(step, "caption")).Should().Equal(["Review the order"],
				because: "the second call did not name this stage, and the third left one step out");
			StepsOf(StageOf(after, stored[2])).Select(step => Text(step, "caption")).Should().Equal(["Ship it"],
				because: "the third call did not name this stage");
			ResultOf(third)["diff"]!["steps"]!.AsArray().Select(change => Text(change!.AsObject(), "change"))
				.Should().Equal(["removed"], because: "only the step left out changes");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("Step conditions (ENG-107647): a dry run with a step's condition writes nothing; the write stores the condition, which describe-dynamic-case returns by result and target stage; a result the step's task category does not offer is refused with nothing written; removing the step removes its condition and the case still saves.")]
	[AllureName("modify-dynamic-case writes, describes and removes a step's condition")]
	public async Task ModifyDynamicCase_ShouldWriteDescribeAndRemoveAStepCondition() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());
			string target = stored[^1];
			Dictionary<string, object?> check = Step("Check the order");
			check["conditions"] = new[] { new Dictionary<string, object?> { ["result"] = "Canceled", ["nextStage"] = target } };
			Dictionary<string, object?> unknown = Step("Check the order");
			unknown["conditions"] = new[] { new Dictionary<string, object?> { ["result"] = "Maybe later", ["nextStage"] = target } };

			// Act
			CallToolResult dryRun = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithSteps(stored, stored[1], null, check), ["dry-run"] = true
			});
			JsonObject afterDryRun = await DescribeCaseAsync(context, created);
			CallToolResult write = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = WithSteps(stored, stored[1], null, check) });
			JsonObject after = await DescribeCaseAsync(context, created);
			CallToolResult refused = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = WithSteps(stored, stored[1], null, unknown) });
			JsonObject afterRefusal = await DescribeCaseAsync(context, created);
			CallToolResult removed = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = WithSteps(stored, stored[1], null) });
			JsonObject afterRemoval = await DescribeCaseAsync(context, created);

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(dryRun), CaseChangePackageVersion);
			ShouldHaveLanded(dryRun, "a Perform task step takes a condition");
			Text(ResultOf(dryRun), "outcome").Should().Be("planned");
			StepsOf(StageOf(afterDryRun, stored[1])).Should().BeEmpty(because: "the dry run wrote nothing");
			ShouldHaveLanded(write, "the planned condition can be written");
			JsonObject step = StepsOf(StageOf(after, stored[1])).Single();
			JsonObject condition = step["conditions"]!.AsArray().Single()!.AsObject();
			Text(condition, "result").Should().Be("Canceled");
			Text(condition, "nextStage").Should().Be(Text(StageOf(after, target), "caption"),
				because: "the condition leads to the stage named");
			Text(ResultOf(refused), "outcome").Should().Be("refused");
			Text(ResultOf(refused), "errorCode").Should().Be("step-condition-invalid",
				because: "the task category offers no such result");
			JsonObject kept = StepsOf(StageOf(afterRefusal, stored[1])).Single()["conditions"]!.AsArray().Single()!.AsObject();
			Text(kept, "result").Should().Be("Canceled", because: "a refused change writes nothing");
			Text(kept, "nextStage").Should().Be(Text(StageOf(after, target), "caption"));
			ShouldHaveLanded(removed, "a step with a condition is removed with it");
			StepsOf(StageOf(afterRemoval, stored[1])).Should().BeEmpty();
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("Step types: an access-rights step without a filter is refused step-acts-on-all-records with nothing written, and the refusal carries the planned diff with that step added; a dry run with an approval (a condition on Positive) and an access-rights step on the contact who created the case's record writes nothing; the write stores both, describe returns each type's block, the approval's condition and the filter as [#Record.CreatedBy#], and the described steps sent back answer unchanged. Not covered on the lane: openEditPage and subProcess with inputs, because the AutoTestClioMcp seed ships no section page of its object for an Open edit page step to open and no business process with an input parameter to call; sendEmail, because the lane's stand has no mailbox to send from.")]
	[AllureName("modify-dynamic-case writes and describes an approval and an access-rights step")]
	public async Task ModifyDynamicCase_ShouldWriteAndDescribeTheApprovalAndAccessRightsSteps() {
		// Arrange
		// No openEditPage, subProcess or sendEmail step here: the seed has no section page of its object (an Open edit
		// page step takes only a page registered for a section), no process with an input parameter, and the lane's
		// stand has no mailbox.
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());
			string target = stored[^1];
			Dictionary<string, object?> approval = new() {
				["type"] = "approval",
				["caption"] = "Approve the order",
				["approval"] = new Dictionary<string, object?> {
					["object"] = Entity,
					["recordId"] = new Dictionary<string, object?> { ["recordId"] = "[#Record.Id#]" },
					["approver"] = new Dictionary<string, object?> { ["type"] = "user", ["employee"] = "Supervisor" }
				},
				["conditions"] = new[] { new Dictionary<string, object?> { ["result"] = "Positive", ["nextStage"] = target } }
			};
			// Contact, not the seeded object: an object without record permissions refuses any rights step as one that
			// changes nothing, before the all-records check (the seed's object has none; seen on the ProcessDesigner lane).
			Dictionary<string, object?> unfiltered = new() {
				["type"] = "changeAccessRights",
				["caption"] = "Lock the creator's contact",
				["accessRights"] = new Dictionary<string, object?> {
					["object"] = "Contact",
					["remove"] = new[] {
						new Dictionary<string, object?> {
							["operations"] = new[] { "delete" },
							["grantee"] = new Dictionary<string, object?> { ["type"] = "role", ["role"] = "All employees" }
						}
					}
				}
			};
			Dictionary<string, object?> filtered = new(unfiltered) {
				["filter"] = new Dictionary<string, object?> {
					["conditions"] = new[] { new Dictionary<string, object?> { ["column"] = "Id", ["value"] = "[#Record.CreatedBy#]" } }
				}
			};

			// Act
			CallToolResult everyRecord = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = WithSteps(stored, stored[1], null, unfiltered) });
			CallToolResult dryRun = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithSteps(stored, stored[1], null, approval, filtered), ["dry-run"] = true
			});
			JsonObject afterDryRun = await DescribeCaseAsync(context, created);
			CallToolResult write = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["stages"] = WithSteps(stored, stored[1], null, approval, filtered) });
			JsonObject after = await DescribeCaseAsync(context, created);
			CallToolResult again = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithDescribedSteps(stored, stored[1], StageOf(after, stored[1])["steps"]!.DeepClone())
			});

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(everyRecord), CaseChangePackageVersion);
			Text(ResultOf(everyRecord), "outcome").Should().Be("refused",
				because: "an access-rights step without a filter and without the user's separate yes is not written");
			Text(ResultOf(everyRecord), "errorCode").Should().Be("step-acts-on-all-records",
				because: "without a filter the step changes the rights on every record of the object");
			(ResultOf(everyRecord)["diff"]?["steps"] as JsonArray ?? []).Select(change => change!.AsObject())
				.Should().Contain(change => Text(change, "step") == "Lock the creator's contact" && Text(change, "change") == "added",
					because: "a refusal that follows the plan carries the planned diff, so the user sees what the yes covers");
			ShouldHaveLanded(dryRun, "an approval and a filtered access-rights step are valid steps");
			Text(ResultOf(dryRun), "outcome").Should().Be("planned",
				because: "a dry run with valid steps runs every check and only plans the change");
			StepsOf(StageOf(afterDryRun, stored[1])).Should().BeEmpty(because: "neither the refusal nor the dry run wrote");
			ShouldHaveLanded(write, "the planned steps can be written");
			List<JsonObject> steps = StepsOf(StageOf(after, stored[1]));
			steps.Select(step => Text(step, "type")).Should().Equal(["approval", "changeAccessRights"],
				because: "describe reports each stored step by its own type token, in the order the steps were sent");
			JsonObject approvalStep = steps[0];
			approvalStep["required"]!.GetValue<bool>().Should().BeTrue(because: "an approval is required by default");
			Text(approvalStep["approval"]!["approver"]!.AsObject(), "type").Should().Be("user",
				because: "describe returns the approval block with the approver type it was written with");
			Text(approvalStep["conditions"]!.AsArray().Single()!.AsObject(), "nextStage")
				.Should().Be(Text(StageOf(after, target), "caption"),
					because: "the approval's condition on Positive leads to the stage named, which describe names by caption");
			JsonObject condition = steps[1]["filter"]!["conditions"]!.AsArray().Single()!.AsObject();
			Text(condition, "column").Should().Be("Id",
				because: "describe returns the access-rights step's filter on the column it was written with");
			Text(condition, "value").Should().Be("[#Record.CreatedBy#]",
				because: "the filter names the contact who created the case's record");
			ShouldHaveLanded(again, "the described steps are valid steps");
			Text(ResultOf(again), "outcome").Should().Be("unchanged",
				because: "describe's steps sent back are the stored ones");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("successful=false on a stage outside the final group is refused as stage-group-invalid with nothing written; grouping the last two stages, the second unsuccessful, stores the group and the flag, read back by describe-dynamic-case from the saved case.")]
	[AllureName("modify-dynamic-case groups the final stages and refuses an unsuccessful non-final stage")]
	public async Task ModifyDynamicCase_ShouldGroupTheFinalStages_AndRefuseAnUnsuccessfulNonFinalStage() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());
			string parent = stored[^2];
			string member = stored[^1];

			// Act
			CallToolResult refusedCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = stored.Select<string, object>((value, index) => index == 0
					? new Dictionary<string, object?> { ["value"] = value, ["successful"] = false }
					: value).ToArray()
			});
			JsonObject afterRefusal = await DescribeCaseAsync(context, created);
			CallToolResult groupCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = stored.Select<string, object>(value => value == member
					? new Dictionary<string, object?> { ["value"] = value, ["group"] = parent, ["successful"] = false }
					: value).ToArray()
			});

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(refusedCall), CaseChangePackageVersion);
			ShouldBeRefusedOnce(refusedCall, "only a stage of the final group can end the case unsuccessfully");
			Text(ResultOf(refusedCall), "errorCode").Should().Be("stage-group-invalid",
				because: "the code names the reason");
			afterRefusal["stages"]!.AsArray().Should().OnlyContain(
				stage => stage!["successful"] == null || stage["successful"]!.GetValue<bool>(),
				because: "a refusal writes nothing");
			ShouldHaveLanded(groupCall, "the last two stages form the final group");
			Text(ResultOf(groupCall), "outcome").Should().Be("modified", because: "the group is new");
			JsonObject after = await DescribeCaseAsync(context, created);
			JsonObject grouped = StageOf(after, member);
			Text(grouped, "group").Should().Be(parent,
				because: "the member's stored ParentStageUId points at the parent stage, which describe names by value");
			grouped["successful"]!.GetValue<bool>().Should().BeFalse(because: "IsSuccessful was stored as false");
			StageOf(after, parent)["isFinal"]!.GetValue<bool>().Should().BeTrue(because: "the parent heads the final group");
			grouped["isFinal"]!.GetValue<bool>().Should().BeTrue(because: "a member of the final group is final");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("create-dynamic-case with group and successful on a stage builds the final group: describe-dynamic-case reads the member's group and successful=false, and both stages final.")]
	[AllureName("create-dynamic-case builds a final group")]
	public async Task CreateDynamicCase_ShouldBuildTheFinalGroup_WhenAStageNamesItsGroup() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult plannedCall = await CallAsync(context, new Dictionary<string, object?> {
				["dry-run"] = true, ["add-progress-bar"] = false
			});
			IgnoreWhenProcessBuilderIsBehind(ToolText(plannedCall), MinimumPackageVersion);
			ShouldHaveLanded(plannedCall, "the seeded object takes a case");
			List<string> values = StageValues(ResultOf(plannedCall)["case"]!.AsObject());
			string parent = values[^2];
			string member = values[^1];

			// Act
			CallToolResult createCall = await CallAsync(context, new Dictionary<string, object?> {
				["add-progress-bar"] = false,
				["stages"] = values.Select<string, object>(value => value == member
					? new Dictionary<string, object?> { ["value"] = value, ["group"] = parent, ["successful"] = false }
					: value).ToArray()
			});

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), CaseChangePackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the last two stages can form the final group on create");
			JsonObject after = await DescribeCaseAsync(context, created);
			JsonObject grouped = StageOf(after, member);
			Text(grouped, "group").Should().Be(parent, because: "the member's stored ParentStageUId points at the parent");
			grouped["successful"]!.GetValue<bool>().Should().BeFalse(because: "IsSuccessful was stored as false");
			grouped["isFinal"]!.GetValue<bool>().Should().BeTrue(because: "a member of the final group is final");
			StageOf(after, parent)["isFinal"]!.GetValue<bool>().Should().BeTrue(because: "the parent heads the final group");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("enabled=false disables the case and describe reads it disabled; enabled mixed with a caption is refused as invalid-request with nothing written; enabled=true enables it again.")]
	[AllureName("modify-dynamic-case disables and enables a case")]
	public async Task ModifyDynamicCase_ShouldDisableAndEnable_AndRefuseEnabledWithAnotherChange() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			string captionBefore = Text(created["case"]!.AsObject(), "caption")!;

			// Act
			CallToolResult disableCall = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["enabled"] = false });
			JsonObject afterDisable = await DescribeCaseAsync(context, created);
			CallToolResult mixedCall = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["enabled"] = true,
				["caption"] = captionBefore + " renamed"
			});
			JsonObject afterMixed = await DescribeCaseAsync(context, created);
			CallToolResult enableCall = await ModifyAsync(context, created,
				new Dictionary<string, object?> { ["enabled"] = true });
			JsonObject afterEnable = await DescribeCaseAsync(context, created);

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(disableCall), CaseChangePackageVersion);
			ShouldHaveLanded(disableCall, "an enabled case can be disabled");
			Text(ResultOf(disableCall), "outcome").Should().Be("modified", because: "the case was enabled");
			afterDisable["enabled"]!.GetValue<bool>().Should().BeFalse(because: "the disable was stored");
			ShouldBeRefusedOnce(mixedCall, "enabled is a save of its own");
			Text(ResultOf(mixedCall), "errorCode").Should().Be("invalid-request", because: "the code names the reason");
			afterMixed["enabled"]!.GetValue<bool>().Should().BeFalse(because: "a refusal writes nothing");
			Text(afterMixed, "caption").Should().Be(captionBefore, because: "a refusal writes nothing");
			ShouldHaveLanded(enableCall, "a disabled case with no other case on the object can be enabled");
			afterEnable["enabled"]!.GetValue<bool>().Should().BeTrue(because: "the enable was stored");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A change saved as a new version: the dry run plans an inactive version, names it by name only (no uId, no case schemaUId) and writes nothing, and the write saves it under that name; the write creates it inactive with a designer link while the case stays active; describe lists both members; the activation dry run writes nothing; each dry run logs only the verdict and the result document; the activation reads the version back as active; the same activation again, with an unneeded confirm-package-position, answers unchanged; activating the root goes back.")]
	[AllureName("modify-dynamic-case-as-new-version and set-active-dynamic-case-version: create, check, activate, go back")]
	public async Task DynamicCaseVersion_ShouldBeCreatedInactive_ThenActivated_ThenRolledBack() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		JsonObject? version = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			string rootName = CaseNameOf(created);
			string[] reordered = SwapFirstTwo(StageValues(created["case"]!.AsObject()));
			Dictionary<string, object?> change = new() { ["stages"] = reordered };

			// Act
			CallToolResult planCall = await NewVersionAsync(context, created, change, dryRun: true);
			JsonObject afterPlan = await DescribeCaseAsync(context, created);
			CallToolResult versionCall = await NewVersionAsync(context, created, change, dryRun: false);
			IgnoreWhenProcessBuilderIsBehind(ToolText(versionCall), CaseChangePackageVersion);
			// Assigned before the assertion, so a failed-leftover or unknown write still reaches the version cleanup.
			version = ResultOf(versionCall);
			ShouldHaveLanded(versionCall, "the active case can be changed as a new version");
			string versionName = Text(version["version"]!.AsObject(), "name")!;
			JsonObject afterVersion = await DescribeCaseAsync(context, created);
			CallToolResult activatePlanCall = await SetActiveAsync(context, versionName, dryRun: true);
			JsonObject afterActivatePlan = await DescribeCaseAsync(context, created);
			CallToolResult activateCall = await SetActiveAsync(context, versionName, dryRun: false);
			JsonObject afterActivate = await DescribeCaseAsync(context, created);
			CallToolResult againCall = await SetActiveAsync(context, versionName, dryRun: false,
				confirmPackagePosition: true);
			CallToolResult backCall = await SetActiveAsync(context, rootName, dryRun: false);
			JsonObject afterBack = await DescribeCaseAsync(context, created);

			// Assert
			IgnoreWhenProcessBuilderIsBehind(ToolText(planCall), CaseChangePackageVersion);
			ShouldHaveLanded(planCall, "a dry run of a valid version plans it");
			Text(ResultOf(planCall), "outcome").Should().Be("planned", because: "a dry run writes nothing");
			ShouldHoldOnlyTheVerdictAndThePlan(planCall);
			ResultOf(planCall)["version"]!["active"]!.GetValue<bool>().Should().BeFalse(
				because: "a version is always planned inactive");
			ResultOf(planCall)["version"]!.AsObject().ContainsKey("uId").Should().BeFalse(
				because: "the dry run's copy gets a UId per call that the write never saves, so the plan names none");
			ResultOf(planCall)["case"]!.AsObject().ContainsKey("schemaUId").Should().BeFalse(
				because: "the case block names the same unsaved copy");
			Text(ResultOf(planCall)["version"]!.AsObject(), "name").Should().Be(versionName,
				because: "the name is the handle: the write saves the version under the name the dry run planned");
			afterPlan["versions"].Should().BeNull(because: "the dry run wrote no version, so the case has no other member");
			Text(version, "outcome").Should().Be("version-created", because: "the version was saved");
			version["version"]!["active"]!.GetValue<bool>().Should().BeFalse(because: "creating never activates");
			Text(version["version"]!.AsObject(), "designerUrl").Should().NotBeNullOrWhiteSpace(
				because: "a saved version opens in the case designer, which is where the user checks it");
			Text(version, "sourceName").Should().Be(rootName, because: "the version is copied from the active case");
			Text(afterVersion, "schemaName").Should().Be(rootName, because: "describe by the root reads the root");
			afterVersion["activeVersion"]!.GetValue<bool>().Should().BeTrue(
				because: "the case stays active until the separate activation");
			StageValues(afterVersion).Should().NotEqual(reordered, because: "the change went to the version only");
			MembersOf(afterVersion).Should().BeEquivalentTo([rootName, versionName],
				because: "describe lists the whole family once it has a second member");
			ActiveMemberOf(afterVersion).Should().Be(rootName, because: "the root is still the platform's pick");
			ShouldHaveLanded(activatePlanCall, "the version can be activated");
			Text(ResultOf(activatePlanCall), "outcome").Should().Be("planned", because: "a dry run writes nothing");
			ShouldHoldOnlyTheVerdictAndThePlan(activatePlanCall);
			McpCommandExecutionParser.Extract(activatePlanCall).Output![0].Value.Should().Contain(
				$"'{rootName}' is still the active one",
				because: "a dry run switches nothing, and the verdict says which member is active now");
			new[] {
				ResultOf(activatePlanCall)["activeVersion"]!["active"]!.GetValue<bool>(),
				ResultOf(activatePlanCall)["previousActiveVersion"]!["active"]!.GetValue<bool>()
			}.Count(active => active).Should().Be(1, because: "a dry run never shows two members of a family active");
			ActiveMemberOf(afterActivatePlan).Should().Be(rootName, because: "the activation dry run wrote nothing");
			ShouldHaveLanded(activateCall, "the version can be activated");
			Text(ResultOf(activateCall), "outcome").Should().Be("activated", because: "the switch read back");
			Text(ResultOf(activateCall)["activeVersion"]!.AsObject(), "name").Should().Be(versionName,
				because: "the result names the member really active, as read back");
			ActiveMemberOf(afterActivate).Should().Be(versionName, because: "the switch was stored");
			ShouldHaveLanded(againCall, "activating the active member again is a success");
			Text(ResultOf(againCall), "outcome").Should().Be("unchanged",
				because: "the call is idempotent, and a package-position yes the switch does not need binds and changes nothing");
			ShouldHaveLanded(backCall, "the root is a member like any other, so activating it goes back");
			ActiveMemberOf(afterBack).Should().Be(rootName, because: "the rollback was stored");
		} finally {
			await CleanUpVersionAsync(context, created, version);
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("An inactive version is read by its own name with a note naming the active case, changed in place by name (it stays inactive), and refused invalid-request for enabled, writing nothing.")]
	[AllureName("describe and modify a dynamic case's inactive version by name")]
	public async Task DynamicCaseVersion_ShouldBeDescribedAndChangedInPlace_AndRefuseEnabled() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		JsonObject? version = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			string rootName = CaseNameOf(created);
			CallToolResult versionCall = await NewVersionAsync(context, created, [], dryRun: false);
			IgnoreWhenProcessBuilderIsBehind(ToolText(versionCall), CaseChangePackageVersion);
			version = ResultOf(versionCall);
			ShouldHaveLanded(versionCall, "an unchanged copy of the active case is a valid version");
			string versionName = Text(version["version"]!.AsObject(), "name")!;
			string captionBefore = Text(version["case"]!.AsObject(), "caption")!;
			Dictionary<string, object?> draft = new() {
				["environment-name"] = context.EnvironmentName,
				["case-name"] = versionName
			};

			// Act
			CallToolResult describeCall = await DescribeAsync(context, new Dictionary<string, object?> {
				["case-name"] = versionName
			});
			CallToolResult captionCall = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyDynamicCaseTool.ModifyDynamicCaseToolName,
				new Dictionary<string, object?>(draft) { ["caption"] = captionBefore + " draft" });
			CallToolResult enabledCall = await ProcessDesignerE2EArrange.CallToolAsync(context,
				ModifyDynamicCaseTool.ModifyDynamicCaseToolName,
				new Dictionary<string, object?>(draft) { ["enabled"] = false });
			JsonObject root = await DescribeCaseAsync(context, created);

			// Assert
			ShouldHaveLanded(describeCall, "any member of the family can be read by name");
			JsonObject described = ResultOf(describeCall, DescribeMarker)[DescribeMarker]!.AsArray()[0]!.AsObject();
			Text(described, "schemaName").Should().Be(versionName, because: "the version itself is read, not the root");
			described["activeVersion"]!.GetValue<bool>().Should().BeFalse(because: "the version was never activated");
			LogText(describeCall).Should().Contain($"is not the active version of its case; '{rootName}' (",
				because: "the note names the active member");
			ShouldHaveLanded(captionCall, "an inactive version is changed in place");
			Text(ResultOf(captionCall), "outcome").Should().Be("modified", because: "the caption changed");
			ResultOf(captionCall)["case"]!["activeVersion"]!.GetValue<bool>().Should().BeFalse(
				because: "an in-place change does not activate the version");
			ShouldBeRefusedOnce(enabledCall, "enabled lives on the active case");
			Text(ResultOf(enabledCall), "errorCode").Should().Be("invalid-request", because: "the code names the reason");
			Text(root, "caption").Should().NotEndWith(" draft", because: "the draft's change never reaches the root");
			root["enabled"]!.GetValue<bool>().Should().BeTrue(because: "the refused enabled wrote nothing");
		} finally {
			await CleanUpVersionAsync(context, created, version);
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A new version takes steps and a transitionType as modify-dynamic-case does: an access-rights step with no filter is refused step-acts-on-all-records without confirm-all-records, writing nothing, and is planned with it on a dry run that answers diff.steps; a performTask step with transitionType afterAll is saved into the inactive version, which describe reads back, while the active case keeps no steps.")]
	[AllureName("modify-dynamic-case-as-new-version takes steps, transitionType and confirm-all-records")]
	public async Task DynamicCaseVersion_ShouldTakeStepsAndTransitionType_AsOnModify() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		JsonObject? refused = null;
		JsonObject? planned = null;
		JsonObject? version = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			List<string> stored = StageValues(created["case"]!.AsObject());
			// Contact, not the seeded object, for the reason the access-rights test on modify-dynamic-case gives.
			Dictionary<string, object?> unfiltered = new() {
				["type"] = "changeAccessRights",
				["caption"] = "Lock the contact",
				["accessRights"] = new Dictionary<string, object?> {
					["object"] = "Contact",
					["remove"] = new[] {
						new Dictionary<string, object?> {
							["operations"] = new[] { "delete" },
							["grantee"] = new Dictionary<string, object?> { ["type"] = "role", ["role"] = "All employees" }
						}
					}
				}
			};
			Dictionary<string, object?> everyRecord = new() {
				["stages"] = WithSteps(stored, stored[1], null, unfiltered)
			};
			Dictionary<string, object?> withSteps = new() {
				["stages"] = WithSteps(stored, stored[0], "afterAll", Step("Call the client"))
			};

			// Act
			CallToolResult refusedCall = await NewVersionAsync(context, created, everyRecord, dryRun: false);
			IgnoreWhenProcessBuilderIsBehind(ToolText(refusedCall), CaseChangePackageVersion);
			// Kept for the cleanup: should the refusal regress, this call's version is on the shared seeded object.
			refused = ResultOf(refusedCall);
			JsonObject afterRefusal = await DescribeCaseAsync(context, created);
			CallToolResult plannedCall = await NewVersionAsync(context, created,
				new Dictionary<string, object?>(everyRecord) { ["confirm-all-records"] = true }, dryRun: true);
			planned = ResultOf(plannedCall);
			CallToolResult versionCall = await NewVersionAsync(context, created, withSteps, dryRun: false);
			// Assigned before the assertions, so a failed-leftover or unknown write still reaches the version cleanup.
			version = ResultOf(versionCall);
			JsonObject root = await DescribeCaseAsync(context, created);
			string? versionName = version["version"] is JsonObject block ? Text(block, "name") : null;
			JsonObject? described = string.IsNullOrWhiteSpace(versionName) ? null
				: await DescribeCaseAsync(context, new JsonObject {
					["case"] = new JsonObject { ["schemaName"] = versionName }
				});

			// Assert
			ShouldBeRefusedOnce(refusedCall, "an access-rights step with no filter needs the user's separate yes");
			Text(refused, "errorCode").Should().Be("step-acts-on-all-records",
				because: "the step changes the rights on every record of its object");
			afterRefusal["versions"].Should().BeNull(because: "a refused call writes no version");
			ShouldHaveLanded(plannedCall, "with the user's separate yes the step is a valid step of the version");
			Text(planned, "outcome").Should().Be("planned", because: "a dry run only plans the version");
			planned["diff"]?["steps"].Should().NotBeNull(because: "a version's dry run answers the step change");
			ShouldHaveLanded(versionCall, "a version takes steps and a transitionType as modify-dynamic-case does");
			Text(version, "outcome").Should().Be("version-created", because: "the version with its steps was saved");
			version["version"]!["active"]!.GetValue<bool>().Should().BeFalse(because: "creating never activates");
			described.Should().NotBeNull(because: "a saved version names its schema");
			JsonObject versionStage = StageOf(described!, stored[0]);
			StepsOf(versionStage).Select(step => Text(step, "caption")).Should().Equal(["Call the client"],
				because: "the step sent with the stage is stored in the version");
			Text(versionStage, "transitionType").Should().Be("afterAll",
				because: "the transition type sent with the stage is stored in the version");
			StepsOf(StageOf(root, stored[0])).Should().BeEmpty(
				because: "the active case keeps its own steps; the version's act once it is active");
		} finally {
			await CleanUpVersionAsync(context, created, refused);
			await CleanUpVersionAsync(context, created, planned);
			await CleanUpVersionAsync(context, created, version);
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A version without the stage a record with a running case sits in is refused stage-records-confirmation-required without confirm-stage-records and writes no version; with the flag it is created inactive with exactly one SysDcmSchemaInSettings link row, while the active case stays active with the stage and the same running cases.")]
	[AllureName("modify-dynamic-case-as-new-version needs confirm-stage-records to drop a stage with running cases")]
	public async Task DynamicCaseVersion_ShouldNeedConfirmStageRecords_ToDropAStageWithRunningCases() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		JsonObject? unconfirmed = null;
		JsonObject? version = null;
		string? recordId = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			string rootName = CaseNameOf(created);
			List<string> stored = StageValues(created["case"]!.AsObject());
			recordId = await InsertOrderAsync(context, stored[0]);
			JsonObject before = await WaitForRunningCaseAsync(context, created);
			string removed = Text(before["stages"]!.AsArray().Select(stage => stage!.AsObject())
				.First(stage => CountOf(stage, "runningInstances") > 0), "value")!;
			before["runningInstances"].Should().NotBeNull(because: "describe counts the case's running instances");
			int runningBefore = CountOf(before, "runningInstances");
			Dictionary<string, object?> change = new() {
				["stages"] = stored.Where(value => value != removed).ToArray()
			};

			// Act
			CallToolResult unconfirmedCall = await NewVersionAsync(context, created, change, dryRun: false);
			IgnoreWhenProcessBuilderIsBehind(ToolText(unconfirmedCall), CaseChangePackageVersion);
			// Kept for the cleanup: should the refusal regress, this call's version is on the shared seeded object.
			unconfirmed = ResultOf(unconfirmedCall);
			JsonObject afterRefusal = await DescribeCaseAsync(context, created);
			CallToolResult confirmedCall = await NewVersionAsync(context, created,
				new Dictionary<string, object?>(change) { ["confirm-stage-records"] = true }, dryRun: false);
			// Assigned before the assertions, so a failed-leftover or unknown write still reaches the version cleanup.
			version = ResultOf(confirmedCall);
			JsonObject after = await DescribeCaseAsync(context, created);

			// Assert
			ShouldBeRefusedOnce(unconfirmedCall, "a stage a record holds is dropped only with the user's yes");
			Text(unconfirmed, "errorCode").Should().Be("stage-records-confirmation-required",
				because: "the code names the confirmation the version needs");
			afterRefusal["versions"].Should().BeNull(because: "a refused call writes no version");
			ShouldHaveLanded(confirmedCall, "with the user's yes the version without the stage is saved");
			Text(version, "outcome").Should().Be("version-created", because: "the version was saved");
			version["version"]!["active"]!.GetValue<bool>().Should().BeFalse(because: "creating never activates");
			string? versionUId = Text(version["version"]!.AsObject(), "uId");
			versionUId.Should().NotBeNullOrWhiteSpace(because: "a saved version names its schema UId");
			(await LinkRowsOfAsync(context, versionUId!)).GetArrayLength().Should().Be(1,
				because: "the version gets its own link row, which the case designer needs, and only one");
			after["activeVersion"]!.GetValue<bool>().Should().BeTrue(
				because: "the active case stays active until the separate activation");
			ActiveMemberOf(after).Should().Be(rootName, because: "the root is still the platform's pick");
			StageValues(after).Should().Contain(removed, because: "the stage was dropped from the version only");
			CountOf(after, "runningInstances").Should().Be(runningBefore,
				because: "a running case keeps its version, so saving a version cancels or moves none");
		} finally {
			await CleanUpVersionAsync(context, created, unconfirmed);
			await CleanUpVersionAsync(context, created, version);
			// Deleting the case schema cancels and removes its running cases, so the record goes after it.
			await CleanUpAsync(context, created, null, null, string.Empty);
			await DeleteOrderAsync(context, recordId);
		}
	}

	[Test]
	[Description("A version whose filter shares a value with another enabled case of the object is saved inactive, and its activation is refused filter-overlap naming that case; nothing is written: the version stays inactive and gets no further link row, its root stays active, and the other case stays enabled and active.")]
	[AllureName("set-active-dynamic-case-version refuses a filter that overlaps another enabled case")]
	public async Task SetActiveDynamicCaseVersion_ShouldRefuseAFilterThatOverlapsAnotherEnabledCase() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? first = null;
		JsonObject? second = null;
		JsonObject? version = null;
		try {
			List<string> contacts = await ContactIdsAsync(context);
			if (contacts.Count < 2) {
				IgnoreOrFailOnTheLane($"The filter-overlap case splits two cases by '{FilterColumn}', which needs two "
					+ $"Contact records on '{context.EnvironmentName}'; it has {contacts.Count}.",
					"A deployed Creatio has more than two contacts, so the lane's stand is broken.");
			}
			CallToolResult firstCall = await CallAsync(context, new Dictionary<string, object?> {
				["add-progress-bar"] = false,
				["filter"] = FilterOf(contacts[0])
			});
			IgnoreWhenProcessBuilderIsBehind(ToolText(firstCall), MinimumPackageVersion);
			first = ResultOf(firstCall);
			ShouldHaveLanded(firstCall, $"the seeded object takes a case filtered by {FilterColumn}");
			CallToolResult secondCall = await CallAsync(context, new Dictionary<string, object?> {
				["add-progress-bar"] = false,
				["name"] = Entity + "CaseB",
				["filter"] = FilterOf(contacts[1])
			});
			second = ResultOf(secondCall);
			ShouldHaveLanded(secondCall, "a second case whose filter shares no value with the first one is allowed");
			string secondName = CaseNameOf(second);
			CallToolResult versionCall = await NewVersionAsync(context, second,
				new Dictionary<string, object?> { ["filter"] = FilterOf(contacts[0]) }, dryRun: false);
			IgnoreWhenProcessBuilderIsBehind(ToolText(versionCall), CaseChangePackageVersion);
			version = ResultOf(versionCall);
			ShouldHaveLanded(versionCall, "an overlap is an activation check: the version itself is saved inactive");
			string versionName = Text(version["version"]!.AsObject(), "name")!;
			string versionUId = Text(version["version"]!.AsObject(), "uId")!;
			int linksBefore = (await LinkRowsOfAsync(context, versionUId)).GetArrayLength();

			// Act
			CallToolResult activateCall = await SetActiveAsync(context, versionName, dryRun: false);
			JsonObject secondAfter = await DescribeCaseAsync(context, second);
			JsonObject firstAfter = await DescribeCaseAsync(context, first);
			JsonObject versionAfter = await DescribeCaseAsync(context,
				new JsonObject { ["case"] = new JsonObject { ["schemaName"] = versionName } });
			int linksAfter = (await LinkRowsOfAsync(context, versionUId)).GetArrayLength();

			// Assert
			ShouldBeRefusedOnce(activateCall, "a record that fits both filters would start two cases");
			Text(ResultOf(activateCall), "errorCode").Should().Be("filter-overlap",
				because: "the code names the overlap with the other enabled case");
			// The first case's name is a prefix of the second case's and of the version's, which the message names too.
			Text(ResultOf(activateCall), "errorMessage").Should().Contain($"Case '{CaseNameOf(first)}' already starts",
				because: "the refusal names the case the version would overlap");
			ActiveMemberOf(secondAfter).Should().Be(secondName, because: "a refused activation switches nothing");
			versionAfter["activeVersion"]!.GetValue<bool>().Should().BeFalse(because: "the refused version stays inactive");
			linksAfter.Should().Be(linksBefore, because: "the link row is ensured only after the checks pass");
			firstAfter["enabled"]!.GetValue<bool>().Should().BeTrue(because: "the other case is untouched");
			firstAfter["activeVersion"]!.GetValue<bool>().Should().BeTrue(because: "the other case is untouched");
		} finally {
			await CleanUpVersionAsync(context, second, version);
			// The second case reuses the settings row the first one created, so it goes first.
			await CleanUpAsync(context, second, null, null, string.Empty);
			await CleanUpAsync(context, first, null, null, string.Empty);
		}
	}

	[Test]
	[Description("A version of a case in a package that does not accept changes is refused package-name-required without package-name and dependencies-missing in a package that does not depend on the case's package, writing no version; in Custom, which depends on every installed package, it is created inactive and the read-only case stays active.")]
	[AllureName("modify-dynamic-case-as-new-version of a case in a read-only package")]
	public async Task DynamicCaseVersion_OfAReadOnlyCase_ShouldNeedAPackageThatDependsOnIt() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? root = null;
		JsonObject? noPackage = null;
		JsonObject? unrelated = null;
		JsonObject? version = null;
		List<string>? membersBefore = null;
		string? unrelatedPackage = null;
		// Already carrying the stock prefix, which create-package keeps as it is; a stand with another prefix answers
		// the name it made, which the cleanup then uses.
		string requestedPackage = "UsrClioE2EDcm" + Guid.NewGuid().ToString("N")[..8];
		try {
			JsonObject? vendor = await FindReadOnlyCaseAsync(context);
			if (vendor is null) {
				Assert.Ignore($"'{context.EnvironmentName}' has no active dynamic case in a package that does not accept "
					+ $"changes and holds no steps among the first {VendorCaseCandidates} cases outside {Package}; this "
					+ "case needs one, and the suite cannot make a package read-only.");
			}
			string vendorName = Text(vendor!, "schemaName")!;
			root = new JsonObject { ["case"] = new JsonObject { ["schemaName"] = vendorName } };
			membersBefore = MembersOf(vendor!);
			// Named before the call, so a package whose create answer is lost still reaches the cleanup.
			unrelatedPackage = requestedPackage;
			CreatePackageResponse packageCreated = await CreateUnrelatedPackageAsync(context, requestedPackage);
			// create-package prepends the environment's SchemaNamePrefix when the name lacks it, so the package is named
			// by what the answer says it made, for the version call and the cleanup.
			if (!string.IsNullOrWhiteSpace(packageCreated.PackageName)) {
				unrelatedPackage = packageCreated.PackageName;
			}
			packageCreated.Success.Should().BeTrue(because: "a package that declares no dependency is an arrange step; "
				+ "create-package answered: {0}", packageCreated.Error ?? "no error");
			packageCreated.PackageName.Should().NotBeNullOrWhiteSpace(
				because: "create-package names the package it made, which may carry the environment's prefix");

			// Act
			CallToolResult noPackageCall = await NewVersionAsync(context, root, [], dryRun: false);
			IgnoreWhenProcessBuilderIsBehind(ToolText(noPackageCall), CaseChangePackageVersion);
			// Both refusals are kept for the cleanup: should one regress, its version sits next to a vendor case.
			noPackage = ResultOf(noPackageCall);
			CallToolResult unrelatedCall = await NewVersionAsync(context, root,
				new Dictionary<string, object?> { ["package-name"] = unrelatedPackage }, dryRun: false);
			unrelated = ResultOf(unrelatedCall);
			JsonObject afterRefusals = await DescribeCaseAsync(context, root);
			CallToolResult customCall = await NewVersionAsync(context, root,
				new Dictionary<string, object?> { ["package-name"] = Package }, dryRun: false);
			// Assigned before the assertions, so a failed-leftover or unknown write still reaches the version cleanup.
			version = ResultOf(customCall);
			JsonObject after = await DescribeCaseAsync(context, root);

			// Assert
			ShouldBeRefusedOnce(noPackageCall, "a version cannot be saved into a package that does not accept changes");
			Text(noPackage, "errorCode").Should().Be("package-name-required",
				because: "the version needs a package the user names");
			ShouldBeRefusedOnce(unrelatedCall, "the version's package must see the case's object and first version");
			Text(unrelated, "errorCode").Should().Be("dependencies-missing",
				because: "a package that declares no dependency does not depend on the case's package");
			MembersOf(afterRefusals).Should().BeEquivalentTo(membersBefore, because: "a refused call writes no version");
			ShouldHaveLanded(customCall, $"{Package} depends on every installed package");
			Text(version, "outcome").Should().Be("version-created", because: "the version was saved");
			Text(version["version"]!.AsObject(), "packageName").Should().Be(Package,
				because: "the version is saved into the package named");
			version["version"]!["active"]!.GetValue<bool>().Should().BeFalse(because: "creating never activates");
			Text(version, "sourceName").Should().Be(vendorName, because: "the version is copied from the active case");
			after["activeVersion"]!.GetValue<bool>().Should().BeTrue(
				because: "the read-only case stays active until the separate activation");
		} finally {
			await CleanUpVersionAsync(context, root, noPackage);
			await CleanUpVersionAsync(context, root, unrelated);
			await CleanUpVersionAsync(context, root, version);
			await DeleteVersionsOutsideTheCleanupAsync(context, root, membersBefore,
				[noPackage, unrelated, version]);
			await DeletePackageAsync(context, unrelatedPackage);
		}
	}

	[Test]
	[Description("An activation by a name no case carries is refused version-not-found and writes nothing: the existing case keeps its members and its active version, and no link row is added.")]
	[AllureName("set-active-dynamic-case-version refuses an unknown version name")]
	public async Task SetActiveDynamicCaseVersion_ShouldRefuseAnUnknownName_AndWriteNothing() {
		// Arrange
		await using ProcessDesignerArrangeContext context = await StartAsync(CaseChangePackageVersion);
		JsonObject? created = null;
		try {
			CallToolResult createCall = await CallAsync(context, WithoutBar());
			IgnoreWhenProcessBuilderIsBehind(ToolText(createCall), MinimumPackageVersion);
			created = ResultOf(createCall);
			ShouldHaveLanded(createCall, "the seeded object takes a case");
			string unknownName = Entity + "CaseNoSuch" + Guid.NewGuid().ToString("N")[..8];
			JsonObject before = await DescribeCaseAsync(context, created);
			int linksBefore = (await AllLinkRowsAsync(context)).GetArrayLength();

			// Act
			CallToolResult activateCall = await SetActiveAsync(context, unknownName, dryRun: false);
			IgnoreWhenProcessBuilderIsBehind(ToolText(activateCall), CaseChangePackageVersion);
			JsonObject after = await DescribeCaseAsync(context, created);
			int linksAfter = (await AllLinkRowsAsync(context)).GetArrayLength();

			// Assert
			ShouldBeRefusedOnce(activateCall, "no case carries the name");
			Text(ResultOf(activateCall), "errorCode").Should().Be("version-not-found",
				because: "the code says the member to activate does not exist");
			after["activeVersion"]!.GetValue<bool>().Should().Be(before["activeVersion"]!.GetValue<bool>(),
				because: "a refused activation switches nothing");
			MembersOf(after).Should().BeEquivalentTo(MembersOf(before), because: "a refused activation writes no member");
			linksAfter.Should().Be(linksBefore, because: "a refused activation adds no link row");
		} finally {
			await CleanUpAsync(context, created, null, null, string.Empty);
		}
	}

	#region Methods: Arrange and calls

	private static async Task<ProcessDesignerArrangeContext> StartAsync(
		string minimumPackageVersion = MinimumPackageVersion) {
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Opt in with McpE2E__AllowDestructiveMcpTests: this fixture writes cases and their versions, "
				+ "settings rows, package bindings, a record page and records of the seeded object, a throwaway package, "
				+ "and an inactive version of an installed read-only case in Custom, each removed afterwards.");
		}
		// The lifecycle test makes about ten calls, a build among them, and its cleanup restores the page through the
		// same session: the three-minute default ran out before the restore ("A task was canceled").
		ProcessDesignerArrangeContext context = await ProcessDesignerE2EArrange.StartAsync(Subject,
			minimumPackageVersion, sessionTimeout: TimeSpan.FromMinutes(10));
		JsonElement entity = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysSchema",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("Name", Entity, SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", "EntitySchemaManager",
					SelectQueryHelper.TextDataValueType)
			], rowCount: 1), "the seeded object's SysSchema row");
		if (entity.GetArrayLength() == 0) {
			await context.DisposeAsync();
			string reason = $"The seeded object {Entity} is not on '{context.EnvironmentName}'. It ships in the "
				+ "AutoTestClioMcp 7.8.0 test package; install it, or create the object as the fixture remarks describe.";
			IgnoreOrFailOnTheLane(reason, "This lane installs AutoTestClioMcp, so a missing seed fails the run instead "
				+ "of skipping it.");
		}
		return context;
	}

	/// <summary>
	/// Ignores the test on a developer stand and fails it on the ProcessDesigner lane
	/// (<c>McpE2E:RequireProcessBuilder</c>), whose stand is built for this fixture, so missing content there is a
	/// broken stand, not a reason to skip.
	/// </summary>
	/// <param name="reason">What the environment lacks.</param>
	/// <param name="laneNote">Why the lane's stand should have it, appended when the test fails there.</param>
	private static void IgnoreOrFailOnTheLane(string reason, string laneNote) {
		if (TestConfiguration.Load().RequireProcessBuilder) {
			Assert.Fail(reason + " " + laneNote);
		}
		Assert.Ignore(reason);
	}

	private static async Task<CallToolResult> CallAsync(ProcessDesignerArrangeContext context,
		Dictionary<string, object?> extra) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["package-name"] = Package,
			["entity-schema-name"] = Entity,
			["stage-column-name"] = StageColumn,
			["order-column"] = OrderColumn
		};
		foreach (KeyValuePair<string, object?> pair in extra) {
			args[pair.Key] = pair.Value;
		}
		return await ProcessDesignerE2EArrange.CallToolAsync(context, CreateDynamicCaseTool.CreateDynamicCaseToolName,
			args);
	}

	// A case-change test needs no record page, and leaving the page alone keeps its cleanup to the case and its rows.
	private static Dictionary<string, object?> WithoutBar() => new() { ["add-progress-bar"] = false };

	private static async Task<CallToolResult> DescribeAsync(ProcessDesignerArrangeContext context,
		Dictionary<string, object?> identity) {
		Dictionary<string, object?> args = new() { ["environment-name"] = context.EnvironmentName };
		foreach (KeyValuePair<string, object?> pair in identity) {
			args[pair.Key] = pair.Value;
		}
		return await ProcessDesignerE2EArrange.CallToolAsync(context,
			DescribeDynamicCaseTool.DescribeDynamicCaseToolName, args);
	}

	/// <summary>The stored case as describe-dynamic-case reads it by name, after asserting the read landed.</summary>
	private static async Task<JsonObject> DescribeCaseAsync(ProcessDesignerArrangeContext context, JsonObject created) {
		CallToolResult described = await DescribeAsync(context, new Dictionary<string, object?> {
			["case-name"] = CaseNameOf(created)
		});
		ShouldHaveLanded(described, "the case this test created can be read by name");
		JsonArray cases = ResultOf(described, DescribeMarker)[DescribeMarker]!.AsArray();
		cases.Should().ContainSingle(because: "a case name names one case");
		return cases[0]!.AsObject();
	}

	private static async Task<CallToolResult> ModifyAsync(ProcessDesignerArrangeContext context, JsonObject created,
		Dictionary<string, object?> change) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["case-name"] = CaseNameOf(created)
		};
		foreach (KeyValuePair<string, object?> pair in change) {
			args[pair.Key] = pair.Value;
		}
		return await ProcessDesignerE2EArrange.CallToolAsync(context, ModifyDynamicCaseTool.ModifyDynamicCaseToolName,
			args);
	}

	private static async Task<CallToolResult> NewVersionAsync(ProcessDesignerArrangeContext context,
		JsonObject created, Dictionary<string, object?> change, bool dryRun) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["case-name"] = CaseNameOf(created),
			["dry-run"] = dryRun
		};
		foreach (KeyValuePair<string, object?> pair in change) {
			args[pair.Key] = pair.Value;
		}
		return await ProcessDesignerE2EArrange.CallToolAsync(context,
			ModifyDynamicCaseAsNewVersionTool.ModifyDynamicCaseAsNewVersionToolName, args);
	}

	private static Task<CallToolResult> SetActiveAsync(ProcessDesignerArrangeContext context, string versionName,
		bool dryRun, bool confirmPackagePosition = false) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["version-name"] = versionName,
			["dry-run"] = dryRun
		};
		if (confirmPackagePosition) {
			args["confirm-package-position"] = true;
		}
		return ProcessDesignerE2EArrange.CallToolAsync(context,
			SetActiveDynamicCaseVersionTool.SetActiveDynamicCaseVersionToolName, args);
	}

	/// <summary>The names of the case's version family members, as describe lists them.</summary>
	private static List<string> MembersOf(JsonObject caseBlock) =>
		[.. (caseBlock["versions"]?.AsArray() ?? []).Select(member => Text(member!.AsObject(), "name")!)];

	/// <summary>The member describe names as the platform's pick.</summary>
	private static string? ActiveMemberOf(JsonObject caseBlock) =>
		(caseBlock["versions"]?.AsArray() ?? []).Select(member => member!.AsObject())
			.Where(member => member["active"]!.GetValue<bool>())
			.Select(member => Text(member, "name"))
			.SingleOrDefault();

	private static string CaseNameOf(JsonObject created) => Text(created["case"]!.AsObject(), "schemaName")!;

	/// <summary>The stage lookup values of a case block, in the stored order.</summary>
	private static List<string> StageValues(JsonObject caseBlock) =>
		[.. caseBlock["stages"]!.AsArray().Select(stage => Text(stage!.AsObject(), "value")!)];

	/// <summary>Each stage's own UId by its lookup value, in the stored order.</summary>
	private static Dictionary<string, string> StageUIdsByValue(JsonObject caseBlock) =>
		caseBlock["stages"]!.AsArray().Select(stage => stage!.AsObject())
			.ToDictionary(stage => Text(stage, "value")!, stage => Text(stage, "uId")!);

	private static JsonObject StageOf(JsonObject caseBlock, string value) =>
		caseBlock["stages"]!.AsArray().Select(stage => stage!.AsObject())
			.Single(stage => Text(stage, "value") == value);

	private static string[] SwapFirstTwo(List<string> values) => [values[1], values[0], .. values.Skip(2)];

	/// <summary>The stored stages in order, the one named carrying a caption.</summary>
	private static object[] WithCaption(List<string> values, string value, string caption) =>
		WithCaptions(values, new Dictionary<string, string> { [value] = caption });

	/// <summary>A caption without the <c>" xxxxxx"</c> suffix a stage-rename run appends, which a failed revert leaves.</summary>
	private static string WithoutRunSuffix(string caption) => Regex.Replace(caption, " [0-9a-f]{6}$", string.Empty);

	/// <summary>The stored stages in order, each one named in <paramref name="captions"/> carrying its caption.</summary>
	private static object[] WithCaptions(List<string> values, IReadOnlyDictionary<string, string> captions) =>
		[.. values.Select<string, object>(stored => captions.TryGetValue(stored, out string? caption)
			? new Dictionary<string, object?> { ["value"] = stored, ["caption"] = caption }
			: stored)];

	/// <summary>
	/// A refused case call prints its reason once: the Error verdict names the stable code and points at the result
	/// document, whose errorMessage is the one copy of the reason and the remedy.
	/// </summary>
	private static void ShouldBeRefusedOnce(CallToolResult result, string because) {
		ShouldBeRefused(result, because);
		IReadOnlyList<CommandLogMessageEnvelope> log = McpCommandExecutionParser.Extract(result).Output ?? [];
		string? errorMessage = Text(ResultOf(result), "errorMessage");
		errorMessage.Should().NotBeNullOrWhiteSpace(because: "the document carries the reason and the remedy");
		CommandLogMessageEnvelope verdict = log.Should().ContainSingle(
			message => message.MessageType == LogDecoratorType.Error,
			because: "a refusal has one Error line, its verdict").Subject;
		verdict.Value.Should().StartWith("Refused [", because: "the verdict names the stable code");
		log.Where(message => message.Value?.TrimStart().StartsWith('{') != true).Should().NotContain(
			message => message.Value!.Contains(errorMessage!, StringComparison.Ordinal),
			because: "the reason travels once, in the document, not again in the verdict. The server said: {0}",
			LogText(result));
	}

	/// <summary>
	/// A dry run's log holds exactly two lines: the Info verdict, then the result document. Notes and warnings travel
	/// once, inside the document; asserting the count holds whether or not this stand's dry run returned any. When the
	/// document carries warnings, the verdict counts them, since no separate line does.
	/// </summary>
	private static void ShouldHoldOnlyTheVerdictAndThePlan(CallToolResult result) {
		IReadOnlyList<CommandLogMessageEnvelope> log = McpCommandExecutionParser.Extract(result).Output ?? [];
		log.Should().HaveCount(2, because: "the log holds the verdict and the result document only, with no second "
			+ "copy of a note or a warning. The server said: {0}", LogText(result));
		log[0].MessageType.Should().Be(LogDecoratorType.Info, because: "a planned dry run is a success");
		log[0].Value.Should().StartWith("Dry run:", because: "the verdict comes first");
		JsonObject document = JsonNode.Parse(log[1].Value!)!.AsObject();
		Text(document, "outcome").Should().Be("planned",
			because: "the result document follows the verdict and is the last line");
		int warnings = (document["warnings"] as JsonArray ?? new JsonArray())
			.Count(warning => !string.IsNullOrWhiteSpace(warning?.GetValue<string>()));
		if (warnings > 0) {
			log[0].Value.Should().Contain(warnings == 1 ? "1 warning in the result" : $"{warnings} warnings in the result",
				because: "the verdict is the one top-level line that says warnings wait in the document");
		} else {
			log[0].Value.Should().NotContain("in the result: show", because: "a dry run without warnings counts none");
		}
	}

	/// <summary>A Perform task step item as the package takes it.</summary>
	private static Dictionary<string, object?> Step(string caption, bool? required = null, string? after = null,
		string? hint = null) {
		Dictionary<string, object?> step = new() { ["type"] = "performTask", ["caption"] = caption };
		if (hint is not null) {
			step["hint"] = hint;
		}
		if (required.HasValue) {
			step["required"] = required.Value;
		}
		if (after is not null) {
			step["after"] = after;
		}
		return step;
	}

	/// <summary>The stored stages in order, the one named carrying its whole step list and a transition type.</summary>
	private static object[] WithSteps(List<string> values, string value, string? transitionType,
		params Dictionary<string, object?>[] steps) =>
		[.. values.Select<string, object>(stored => {
			if (stored != value) {
				return stored;
			}
			Dictionary<string, object?> item = new() { ["value"] = stored, ["steps"] = steps };
			if (transitionType is not null) {
				item["transitionType"] = transitionType;
			}
			return item;
		})];

	/// <summary>The stage list with <paramref name="value"/> carrying the steps exactly as describe returned them.</summary>
	private static object[] WithDescribedSteps(List<string> values, string value, JsonNode steps) =>
		[.. values.Select<string, object>(stored => stored != value
			? stored
			: new Dictionary<string, object?> { ["value"] = stored, ["steps"] = steps })];

	/// <summary>A described stage's steps; none when the stage has none.</summary>
	private static List<JsonObject> StepsOf(JsonObject stage) =>
		stage["steps"] is JsonArray steps ? [.. steps.Select(step => step!.AsObject())] : [];

	/// <summary>The result document: the one execution-log message that is a JSON object carrying an outcome.</summary>
	private static JsonObject ResultOf(CallToolResult result) => ResultOf(result, "outcome");

	/// <summary>The result document: the one execution-log message that is a JSON object carrying the marker.</summary>
	private static JsonObject ResultOf(CallToolResult result, string marker) {
		foreach (string line in LogText(result).Split('\n')) {
			if (!line.TrimStart().StartsWith('{')) {
				continue;
			}
			try {
				if (JsonNode.Parse(line) is JsonObject document && document.ContainsKey(marker)) {
					return document;
				}
			} catch (JsonException) {
				// Not the result document; keep looking.
			}
		}
		Assert.Fail($"The tool printed no result document. It said: {LogText(result)}");
		return null!;
	}

	/// <summary>A count member of a describe block; 0 when it is absent or not a number.</summary>
	private static int CountOf(JsonObject node, string key) =>
		node[key] is JsonValue value && value.TryGetValue(out int count) ? count : 0;

	/// <summary>Whether a member is the JSON value <c>true</c>.</summary>
	private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue(out bool flag) && flag;

	/// <summary>A filter on <see cref="FilterColumn"/> by one Contact Id.</summary>
	private static Dictionary<string, object?> FilterOf(string contactId) => new() {
		["column"] = FilterColumn,
		["values"] = new[] { contactId }
	};

	/// <summary>Up to two Contact Ids, the values of <see cref="FilterColumn"/>.</summary>
	private static async Task<List<string>> ContactIdsAsync(ProcessDesignerArrangeContext context) {
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("Contact",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")], [], rowCount: 2), "two contacts");
		return [.. rows.EnumerateArray().Select(row => TextOf(row, "Id")).Where(id => !string.IsNullOrWhiteSpace(id))];
	}

	/// <summary>Inserts one record of <see cref="Entity"/> in the stage value given, which starts the enabled case.</summary>
	private static async Task<string> InsertOrderAsync(ProcessDesignerArrangeContext context, string stageValueId) {
		CallToolResult result = await context.Session.CallToolAsync(ODataCreateTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["entity"] = Entity,
					["rows"] = new[] {
						new Dictionary<string, object?> {
							[TextColumn] = "clio e2e " + Guid.NewGuid().ToString("N")[..8],
							[StageColumn + "Id"] = stageValueId
						}
					}
				}
			}, context.CancellationTokenSource.Token);
		ODataCreateBatchResponse created = EntitySchemaStructuredResultParser.Extract<ODataCreateBatchResponse>(result);
		string? id = created.Results.FirstOrDefault(row => row.Success)?.Id;
		id.Should().NotBeNullOrWhiteSpace(because: "the record whose running case this case needs is an arrange step; "
			+ "the insert answered: {0}", created.Error);
		return id!;
	}

	/// <summary>
	/// The case as describe reads it once a stage holds a record with a running case. The platform starts a case for a
	/// new record in the background, so the read is repeated <see cref="RunningCaseAttempts"/> times; a case that never shows
	/// one ignores the test on a developer stand and fails it on the lane, since without it there is nothing for
	/// confirm-stage-records to guard.
	/// </summary>
	private static async Task<JsonObject> WaitForRunningCaseAsync(ProcessDesignerArrangeContext context,
		JsonObject created) {
		JsonObject described = await BoundedPollGate.PollUntilAsync(_ => DescribeCaseAsync(context, created),
			HasARunningCase, RunningCaseAttempts, RunningCasePollInterval, context.CancellationTokenSource.Token);
		if (!HasARunningCase(described)) {
			IgnoreOrFailOnTheLane($"A record of {Entity} inserted next to the enabled case showed no running case in "
				+ $"a stage within {RunningCaseAttempts * RunningCasePollInterval.TotalSeconds:0}s on "
				+ $"'{context.EnvironmentName}'; this case needs one.",
				"The lane's stand runs cases, so a case that never starts there is a failure, not a missing seed.");
		}
		return described;
	}

	/// <summary>Whether a stage of the described case holds a record with a running case.</summary>
	private static bool HasARunningCase(JsonObject described) =>
		described["stages"]!.AsArray().Select(stage => stage!.AsObject())
			.Any(stage => CountOf(stage, "runningInstances") > 0 && CountOf(stage, "records") > 0);

	/// <summary>
	/// An active case of another package whose package does not accept changes and whose stages hold no steps, as
	/// describe reads it; <see langword="null"/> when none of the first <see cref="VendorCaseCandidates"/> fits. A case
	/// with steps is passed over: a version of it in another package is refused steps-not-supported first. So is a case
	/// whose object has other than one settings row: a version of it is refused settings-conflict when the family is
	/// linked to none or to more than one of them, so the test keeps to objects with one row.
	/// </summary>
	private static async Task<JsonObject?> FindReadOnlyCaseAsync(ProcessDesignerArrangeContext context) {
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysSchema",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", "DcmSchemaManager",
					SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("SysPackage.Name", Package,
					SelectQueryHelper.TextDataValueType, ComparisonType: 4)
			], rowCount: 500), "the case schemas of other packages");
		IEnumerable<string> names = rows.EnumerateArray().Select(row => TextOf(row, "Name"))
			.Where(name => !string.IsNullOrWhiteSpace(name) && !name.StartsWith(Entity, StringComparison.Ordinal))
			.Distinct(StringComparer.Ordinal)
			.Take(VendorCaseCandidates);
		foreach (string name in names) {
			CallToolResult described = await DescribeAsync(context, new Dictionary<string, object?> {
				["case-name"] = name
			});
			IgnoreWhenProcessBuilderIsBehind(ToolText(described), CaseChangePackageVersion);
			JsonObject? caseBlock = DescribedCaseOrNull(described, out int settingsRows);
			if (caseBlock is null || settingsRows != 1 || !IsTrue(caseBlock["packageReadOnly"]) || !IsTrue(caseBlock["activeVersion"])) {
				continue;
			}
			bool hasSteps = caseBlock["stages"] is not JsonArray stages
				|| stages.Any(stage => IsTrue(stage?["hasSteps"]) || stage?["steps"] is JsonArray { Count: > 0 });
			if (!hasSteps) {
				return caseBlock;
			}
		}
		return null;
	}

	/// <summary>
	/// The one case a describe call read, or <see langword="null"/> when it was refused or read none; also the number
	/// of settings rows of the case's object.
	/// </summary>
	private static JsonObject? DescribedCaseOrNull(CallToolResult result, out int settingsRows) {
		settingsRows = 0;
		if (McpCommandExecutionParser.Extract(result).ExitCode != 0) {
			return null;
		}
		foreach (string line in LogText(result).Split('\n')) {
			if (!line.TrimStart().StartsWith('{')) {
				continue;
			}
			try {
				if (JsonNode.Parse(line) is JsonObject document && document[DescribeMarker] is JsonArray { Count: 1 } cases) {
					settingsRows = document["settings"] is JsonArray rows ? rows.Count : 0;
					return cases[0] as JsonObject;
				}
			} catch (JsonException) {
				// Not the result document; keep looking.
			}
		}
		return null;
	}

	/// <summary>
	/// An editable package that declares no dependency, so it depends on none of the packages a vendor case, its object
	/// or its settings row live in, whichever the case is (a dependency on CrtBase would reach some of them).
	/// </summary>
	private static async Task<CreatePackageResponse> CreateUnrelatedPackageAsync(ProcessDesignerArrangeContext context,
		string packageName) {
		CallToolResult result = await context.Session.CallDestructiveAsync(CreatePackageTool.CreatePackageToolName,
			new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["package-name"] = packageName,
				["description"] = "clio MCP e2e: a package that declares no dependency"
			}, context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<CreatePackageResponse>(result);
	}

	private static async Task<PageGetResponse> GetPageAsync(ProcessDesignerArrangeContext context, string pageName,
		string directory) {
		CallToolResult result = await context.Session.CallToolAsync(PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = pageName,
					["environment-name"] = context.EnvironmentName,
					["output-directory"] = directory
				}
			}, context.CancellationTokenSource.Token);
		PageGetResponse page = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(result);
		page.Success.Should().BeTrue(because: $"the record page must be readable: {page.Error}");
		return page;
	}

	#endregion

	#region Methods: Stored reads

	// By the default case name, which the tool derives from the object when no name is passed.
	private static Task<JsonElement> CaseSchemaRowsAsync(ProcessDesignerArrangeContext context) =>
		SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysSchema",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("Name", Entity + "Case",
					SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", "DcmSchemaManager",
					SelectQueryHelper.TextDataValueType)
			], rowCount: 10), "the object's case schemas");

	private static Task<JsonElement> SettingsRowsAsync(ProcessDesignerArrangeContext context) =>
		SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysDcmSettings",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
			[], rowCount: 1000), "the settings rows");

	/// <summary>The <c>SysDcmSchemaInSettings</c> link rows of one case schema, by its UId.</summary>
	private static Task<JsonElement> LinkRowsOfAsync(ProcessDesignerArrangeContext context, string schemaUId) =>
		SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysDcmSchemaInSettings",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("SysDcmSchemaUId", schemaUId,
					SelectQueryHelper.GuidDataValueType)
			], rowCount: 10), "the case's link rows");

	/// <summary>Every <c>SysDcmSchemaInSettings</c> link row, for a before/after count.</summary>
	private static Task<JsonElement> AllLinkRowsAsync(ProcessDesignerArrangeContext context) =>
		SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysDcmSchemaInSettings",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")], [], rowCount: 5000), "the link rows");

	/// <summary>The names of the bindings of <see cref="StageLookup"/> in <see cref="Package"/>.</summary>
	private static async Task<List<string>> StageLookupCarriersAsync(ProcessDesignerArrangeContext context) {
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysPackageSchemaData",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("SysSchema.Name", StageLookup,
					SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("SysPackage.Name", Package,
					SelectQueryHelper.TextDataValueType)
			], rowCount: 50), "the stage lookup's bindings in the case's package");
		return [.. rows.EnumerateArray().Select(row => TextOf(row, "Name")).Where(name => !string.IsNullOrWhiteSpace(name))
			.Distinct(StringComparer.Ordinal)];
	}

	/// <summary>
	/// The column flags of a binding in one package, by column name: whether an install updates the column and whether
	/// it is a key. Empty when the package has no binding of that name.
	/// </summary>
	/// <remarks>
	/// The package is required because no binding name is unique on its own: the platform keys a binding by its package
	/// and name, and a settings-row binding (<c>SysDcmSettings_&lt;id&gt;</c>) can be shipped under the same name by
	/// several packages. <see cref="BindingColumnsByPackageAsync"/> reads every carrier.
	/// </remarks>
	/// <param name="context">The arrange context.</param>
	/// <param name="bindingName">The binding's name.</param>
	/// <param name="packageName">The package to look in.</param>
	private static async Task<Dictionary<string, (bool Force, bool Key)>> BindingColumnsAsync(
		ProcessDesignerArrangeContext context, string bindingName, string packageName) =>
		(await BindingColumnsByPackageAsync(context, bindingName, packageName)).GetValueOrDefault(packageName) ?? [];

	/// <summary>
	/// The column flags of every binding of a name, by package and then by column name. Empty when no package carries
	/// a binding of that name.
	/// </summary>
	/// <param name="context">The arrange context.</param>
	/// <param name="bindingName">The binding's name.</param>
	/// <param name="packageName">Only this package; <see langword="null"/> for every package.</param>
	private static async Task<Dictionary<string, Dictionary<string, (bool Force, bool Key)>>> BindingColumnsByPackageAsync(
		ProcessDesignerArrangeContext context, string bindingName, string? packageName = null) {
		List<SelectQueryHelper.SelectQueryFilterDefinition> filters = [
			new("SysPackageSchemaData.Name", bindingName, SelectQueryHelper.TextDataValueType)
		];
		if (packageName is not null) {
			filters.Add(new("SysPackageSchemaData.SysPackage.Name", packageName, SelectQueryHelper.TextDataValueType));
		}
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery(
			"SysPackageSchemaDataColumn",
			[
				new SelectQueryHelper.SelectQueryColumnDefinition("SysPackageSchemaData.SysPackage.Name", "PackageName"),
				new SelectQueryHelper.SelectQueryColumnDefinition("ColumnName", "ColumnName"),
				new SelectQueryHelper.SelectQueryColumnDefinition("IsForceUpdate", "IsForceUpdate"),
				new SelectQueryHelper.SelectQueryColumnDefinition("IsKey", "IsKey")
			], filters, rowCount: 500), $"the columns of binding {bindingName}");
		return rows.EnumerateArray()
			.GroupBy(row => TextOf(row, "PackageName"), StringComparer.Ordinal)
			.ToDictionary(package => package.Key, package => package.ToDictionary(row => TextOf(row, "ColumnName"),
				row => (row.GetProperty("IsForceUpdate").GetBoolean(), row.GetProperty("IsKey").GetBoolean()),
				StringComparer.Ordinal), StringComparer.Ordinal);
	}

	/// <summary>Whether a settings-row binding's columns are what the re-bind saves: <c>Filters</c> forced, <c>Id</c> the key.</summary>
	private static bool IsSavedSettingsBinding(IReadOnlyDictionary<string, (bool Force, bool Key)> columns) =>
		columns.TryGetValue("Filters", out (bool Force, bool Key) filters) && filters.Force
		&& columns.TryGetValue("Id", out (bool Force, bool Key) id) && id.Key;

	/// <summary>The rows a binding of <see cref="Package"/> ships, as read-data-binding-db prints them.</summary>
	private static async Task<string> ReadBindingTextAsync(ProcessDesignerArrangeContext context, string bindingName) {
		CallToolResult read = await ProcessDesignerE2EArrange.CallToolAsync(context,
			ReadDataBindingDbTool.ReadDataBindingDbToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				["package-name"] = Package,
				["binding-name"] = bindingName
			});
		ShouldHaveLanded(read, $"binding {bindingName} exists in {Package}");
		return LogText(read);
	}

	private static async Task ShouldStoreTheCaseAsync(ProcessDesignerArrangeContext context, JsonObject caseBlock,
		JsonArray stages) {
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysSchema",
			[
				new SelectQueryHelper.SelectQueryColumnDefinition("MetaData", "MetaData"),
				new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", "PackageName")
			],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("UId", Text(caseBlock, "schemaUId")!,
					SelectQueryHelper.GuidDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", "DcmSchemaManager",
					SelectQueryHelper.TextDataValueType)
			], rowCount: 1), "the case's SysSchema row");
		rows.GetArrayLength().Should().Be(1, because: "the case is a DcmSchemaManager schema");
		TextOf(rows[0], "PackageName").Should().Be(Package, because: "the case is saved into the requested package");
		string metaData = DecodeMetaData(rows[0].GetProperty("MetaData"));
		foreach (JsonNode? stage in stages) {
			metaData.Should().Contain(Text(stage!.AsObject(), "value")!,
				because: "every stage stores its lookup value as StageRecordId");
		}
	}

	private static async Task ShouldStoreTheSettingsAsync(ProcessDesignerArrangeContext context, JsonObject settings) {
		JsonArray bindings = settings["bindings"]!.AsArray();
		string? linkId = Text(settings, "sysDcmSchemaInSettingsId");
		linkId.Should().NotBeNullOrWhiteSpace(because: "the designer opens a case only through its link row");
		JsonElement link = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysDcmSchemaInSettings",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
			[new SelectQueryHelper.SelectQueryFilterDefinition("Id", linkId!, SelectQueryHelper.GuidDataValueType)],
			rowCount: 1), "the link row");
		link.GetArrayLength().Should().Be(1, because: "the link row was written");
		bindings.Select(binding => binding!.GetValue<string>()).Should()
			.Contain(binding => binding.StartsWith("SysDcmSchemaInSettings_", StringComparison.Ordinal),
				because: "the link row is bound to the package");
		string? settingsId = Text(settings, "sysDcmSettingsId");
		settingsId.Should().NotBeNullOrWhiteSpace(because: "the designer needs the settings row the link points at");
		JsonElement settingsRow = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysDcmSettings",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
			[new SelectQueryHelper.SelectQueryFilterDefinition("Id", settingsId!, SelectQueryHelper.GuidDataValueType)],
			rowCount: 1), "the settings row");
		settingsRow.GetArrayLength().Should().Be(1, because: "the settings row exists");
		if (Text(settings, "status") == "created") {
			bindings.Select(binding => binding!.GetValue<string>()).Should()
				.Contain(binding => binding.StartsWith("SysDcmSettings_", StringComparison.Ordinal),
					because: "a settings row this call created is bound to the package");
		}
	}

	private static async Task ShouldCarryTheBarAsync(ProcessDesignerArrangeContext context, string pageName,
		string directory) {
		PageGetResponse page = await GetPageAsync(context, pageName, directory);
		string viewConfig = Regex.Replace(await File.ReadAllTextAsync(page.Files.BundleFile), @"\s+", string.Empty);
		viewConfig.Should().Contain("crt.EntityStageProgressBar", because: "the bar was appended to the record page");
		viewConfig.Should().Contain($"\"entityName\":\"{Entity}\"", because: "the bar names the case object");
		viewConfig.Should().Contain("\"saveOnChange\":false",
			because: "without save-on-change the bar keeps its default: a stage click only sets the field");
	}

	#endregion

	#region Methods: Cleanup

	// Strictly sequential and best-effort: each step reports its own failure instead of throwing, so one failed undo
	// neither hides the assertion that failed nor skips the steps after it.
	private static async Task CleanUpAsync(ProcessDesignerArrangeContext context, JsonObject? created,
		PageGetResponse? pageBefore, string? bodyBefore, string directory) {
		if (created is null
			|| Text(created, "outcome") is not ("created" or "created-page-failed" or "created-page-skipped")) {
			return;
		}
		JsonObject settings = created["settings"]!.AsObject();
		List<string> bindings = settings["bindings"]?.AsArray().Select(binding => binding!.GetValue<string>()).ToList()
			?? [];
		await RemoveBindingRowAsync(context, bindings, "SysDcmSchemaInSettings_",
			Text(settings, "sysDcmSchemaInSettingsId"));
		if (Text(settings, "status") == "created") {
			await RemoveBindingRowAsync(context, bindings, "SysDcmSettings_", Text(settings, "sysDcmSettingsId"));
		}
		string? caseName = Text(created["case"]!.AsObject(), "schemaName");
		if (!string.IsNullOrWhiteSpace(caseName)) {
			await DeleteProcessAsync(context.EnvironmentName, caseName);
		}
		await RestorePageAsync(context, pageBefore, bodyBefore, directory);
	}

	// A version goes before its root: the root is made active again first when it is not the active member (a version
	// may be the active one when an assertion failed half-way; a case nobody switched, a vendor case among them, is
	// not written, and should describe fail, set-active answers unchanged for a root that is still active), then the
	// version's own link-row binding, then the version schema. Deleting a case
	// schema removes its link row but leaves that row's package binding behind, so the binding goes first.
	private static async Task CleanUpVersionAsync(ProcessDesignerArrangeContext context, JsonObject? created,
		JsonObject? version) {
		// unknown counts too when the answer still names the version: the server answers it after a save it could not
		// read back, and the version is then on the shared seeded object.
		if (created is null || version is null
			|| Text(version, "outcome") is not ("version-created" or "failed-leftover" or "unknown")
			|| version["version"] is not JsonObject) {
			return;
		}
		try {
			string rootName = CaseNameOf(created);
			JsonObject? rootNow = DescribedCaseOrNull(await DescribeAsync(context, new Dictionary<string, object?> {
				["case-name"] = rootName
			}), out _);
			if (rootNow is null || ActiveMemberOf(rootNow) != rootName) {
				CallToolResult back = await SetActiveAsync(context, rootName, dryRun: false);
				if (McpCommandExecutionParser.Extract(back).ExitCode != 0) {
					await TestContext.Error.WriteLineAsync($"Could not activate the root again: {LogText(back)}");
				}
			}
		} catch (Exception exception) {
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			await TestContext.Error.WriteLineAsync($"Activating the root again failed: {exception.Message}");
		}
		JsonObject? settings = version["settings"]?.AsObject();
		List<string> bindings = settings?["bindings"]?.AsArray().Select(binding => binding!.GetValue<string>()).ToList()
			?? [];
		await RemoveBindingRowAsync(context, bindings, "SysDcmSchemaInSettings_",
			settings is null ? null : Text(settings, "sysDcmSchemaInSettingsId"));
		string? versionName = version["version"] is JsonObject block ? Text(block, "name") : null;
		if (!string.IsNullOrWhiteSpace(versionName)) {
			await DeleteProcessAsync(context.EnvironmentName, versionName);
		}
	}

	/// <summary>
	/// Deletes every member of <paramref name="root"/>'s family saved in <see cref="Package"/> that was not there before
	/// the test and that none of <paramref name="cleaned"/> names: a version whose answer was lost (a timeout, or no
	/// result document) and so never reached <see cref="CleanUpVersionAsync"/>. Best-effort like the rest of the
	/// cleanup: a failure is reported, never thrown.
	/// </summary>
	private static async Task DeleteVersionsOutsideTheCleanupAsync(ProcessDesignerArrangeContext context,
		JsonObject? root, List<string>? membersBefore, JsonObject?[] cleaned) {
		if (root is null || membersBefore is null) {
			return;
		}
		try {
			JsonObject? now = DescribedCaseOrNull(await DescribeAsync(context, new Dictionary<string, object?> {
				["case-name"] = CaseNameOf(root)
			}), out _);
			HashSet<string> known = [.. membersBefore, .. cleaned
				.Select(result => result?["version"] is JsonObject block ? Text(block, "name") : null)
				.OfType<string>()];
			IEnumerable<string> strays = (now?["versions"]?.AsArray() ?? []).Select(member => member!.AsObject())
				.Where(member => Text(member, "packageName") == Package)
				.Select(member => Text(member, "name"))
				.OfType<string>()
				.Where(name => !known.Contains(name));
			foreach (string stray in strays) {
				await TestContext.Error.WriteLineAsync($"Deleting the version {stray}, whose answer never arrived.");
				await DeleteProcessAsync(context.EnvironmentName, stray);
			}
		} catch (Exception exception) {
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			await TestContext.Error.WriteLineAsync($"Looking for versions the cleanup missed failed: {exception.Message}");
		}
	}

	/// <summary>
	/// Renames the stage values back to <paramref name="originalCaptions"/> (which binds the old names, as any rename
	/// does), then deletes the <see cref="DcmDataBinding"/> binding of <see cref="Package"/> when this run created it.
	/// A binding of the lookup that was there before keeps the renamed values' rows, under their original names, and
	/// the cleanup says so. Best-effort like the rest of the cleanup.
	/// </summary>
	private static async Task RevertStageRenamesAsync(ProcessDesignerArrangeContext context, JsonObject? created,
		Dictionary<string, string> originalCaptions, List<string> carriersBefore) {
		if (created is null || originalCaptions.Count == 0) {
			return;
		}
		try {
			CallToolResult back = await ModifyAsync(context, created, new Dictionary<string, object?> {
				["stages"] = WithCaptions(StageValues(created["case"]!.AsObject()), originalCaptions),
				["confirm-value-rename"] = true
			});
			if (McpCommandExecutionParser.Extract(back).ExitCode != 0) {
				await TestContext.Error.WriteLineAsync($"Could not rename the stage values back: {LogText(back)}");
			}
			List<string> carriersNow = await StageLookupCarriersAsync(context);
			if (!carriersBefore.Contains(DcmDataBinding) && carriersNow.Contains(DcmDataBinding)) {
				await DeleteCasePackageBindingAsync(context, DcmDataBinding);
			} else if (carriersBefore.Count > 0) {
				await TestContext.Error.WriteLineAsync($"{string.Join(", ", carriersBefore)} existed in {Package} before "
					+ $"this run; the rows of {string.Join(", ", originalCaptions.Keys)} it now carries, under their "
					+ "original names, stay.");
			}
		} catch (Exception exception) {
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			await TestContext.Error.WriteLineAsync($"Reverting the stage renames failed: {exception.Message}");
		}
	}

	/// <summary>
	/// Deletes a binding of <see cref="Package"/> with delete-data-binding-db, which keeps the bound records - unlike
	/// remove-data-binding-row-db, which deletes the record too. Does nothing when the binding is not there.
	/// Best-effort like the rest of the cleanup.
	/// </summary>
	private static async Task DeleteCasePackageBindingAsync(ProcessDesignerArrangeContext context, string bindingName) {
		try {
			if ((await BindingColumnsAsync(context, bindingName, Package)).Count == 0) {
				return;
			}
			CallToolResult deleted = await ProcessDesignerE2EArrange.CallToolAsync(context,
				DeleteDataBindingDbTool.DeleteDataBindingDbToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["package-name"] = Package,
					["binding-name"] = bindingName
				});
			if (McpCommandExecutionParser.Extract(deleted).ExitCode != 0) {
				await TestContext.Error.WriteLineAsync($"Could not delete binding {bindingName}: {LogText(deleted)}");
			}
		} catch (Exception exception) {
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			await TestContext.Error.WriteLineAsync($"Deleting binding {bindingName} failed: {exception.Message}");
		}
	}

	private static async Task RemoveBindingRowAsync(ProcessDesignerArrangeContext context, List<string> bindings,
		string prefix, string? keyValue) {
		string? binding = bindings.FirstOrDefault(name => name.StartsWith(prefix, StringComparison.Ordinal));
		if (binding is null || string.IsNullOrWhiteSpace(keyValue)) {
			return;
		}
		try {
			CallToolResult removed = await ProcessDesignerE2EArrange.CallToolAsync(context,
				RemoveDataBindingRowDbTool.RemoveDataBindingRowDbToolName, new Dictionary<string, object?> {
					["environment-name"] = context.EnvironmentName,
					["package-name"] = Package,
					["binding-name"] = binding,
					["key-value"] = keyValue
				});
			if (McpCommandExecutionParser.Extract(removed).ExitCode != 0) {
				await TestContext.Error.WriteLineAsync($"Could not remove binding row {binding}: {LogText(removed)}");
			}
		} catch (Exception exception) {
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			await TestContext.Error.WriteLineAsync($"Removing binding row {binding} failed: {exception.Message}");
		}
	}

	// Best-effort like the rest of the cleanup: a failure is reported, never thrown.
	private static async Task DeleteOrderAsync(ProcessDesignerArrangeContext context, string? recordId) {
		if (string.IsNullOrWhiteSpace(recordId)) {
			return;
		}
		try {
			CallToolResult deleted = await context.Session.CallToolAsync(ODataDeleteTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = context.EnvironmentName,
						["entity"] = Entity,
						["id"] = recordId,
						["confirm"] = true
					}
				}, context.CancellationTokenSource.Token);
			ODataWriteResponse response = EntitySchemaStructuredResultParser.Extract<ODataWriteResponse>(deleted);
			if (!response.Success) {
				await TestContext.Error.WriteLineAsync(
					$"Could not delete the {Entity} record {recordId}: {response.Error}");
			}
		} catch (Exception exception) {
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			await TestContext.Error.WriteLineAsync($"Deleting the {Entity} record {recordId} failed: {exception.Message}");
		}
	}

	private static async Task DeletePackageAsync(ProcessDesignerArrangeContext context, string? packageName) {
		if (string.IsNullOrWhiteSpace(packageName)) {
			return;
		}
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		string? cleanupError = await BoundedCleanup.RunAsync(
			async token => (await ClioCliCommandRunner.RunAsync(settings,
				["delete-pkg-remote", packageName, "-e", context.EnvironmentName], cancellationToken: token)).ExitCode,
			TimeSpan.FromMinutes(2), $"Deleting package {packageName}");
		if (cleanupError is not null) {
			await TestContext.Error.WriteLineAsync(cleanupError);
		}
	}

	private static async Task RestorePageAsync(ProcessDesignerArrangeContext context, PageGetResponse? pageBefore,
		string? bodyBefore, string directory) {
		if (pageBefore?.Page is null || bodyBefore is null) {
			return;
		}
		string pageName = pageBefore.Page.SchemaName;
		if (pageBefore.Editable is null) {
			await TestContext.Error.WriteLineAsync($"The progress bar was written into a replacing schema of "
				+ $"'{pageName}' in '{pageBefore.Page.DesignPackageName}' that this run created; delete it by hand.");
			return;
		}
		try {
			await GetPageAsync(context, pageName, directory);
			CallToolResult restored = await context.Session.CallToolAsync(PageUpdateTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = pageName,
						["body"] = bodyBefore,
						["environment-name"] = context.EnvironmentName,
						["output-directory"] = directory,
						// The body written back is the page's own; its pre-existing defects are not this run's to fix.
						["validate"] = false
					}
				}, context.CancellationTokenSource.Token);
			PageUpdateResponse response = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(restored);
			if (!response.Success) {
				await TestContext.Error.WriteLineAsync($"Could not restore '{pageName}': {response.Error}");
			}
		} catch (Exception exception) {
			// A failed restore is reported, not thrown, so the parser's payload dump would otherwise ship with a
			// green run.
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			await TestContext.Error.WriteLineAsync($"Restoring '{pageName}' failed: {exception.Message}");
		}
	}

	#endregion
}
