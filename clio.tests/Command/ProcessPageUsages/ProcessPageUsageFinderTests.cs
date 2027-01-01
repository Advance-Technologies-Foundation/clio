using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Command.ProcessPageUsages;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using static Clio.Tests.Command.ProcessPageUsages.ProcessPageMetadata;

namespace Clio.Tests.Command.ProcessPageUsages;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ProcessPageUsageFinderTests {

	private FakeSchemaSite _site;
	private FakeTimeProvider _time;
	private IPackageEditabilityCheck _editability;
	private ProcessPageUsageFinder _sut;
	private Guid _page;

	[SetUp]
	public void SetUp() {
		_site = new FakeSchemaSite();
		_time = new FakeTimeProvider();
		_editability = Substitute.For<IPackageEditabilityCheck>();
		_editability.ReadSystemMaintainer(Arg.Any<CreatioRequestOptions>()).Returns("Customer");
		_editability.Evaluate(default, default, default, default).ReturnsForAnyArgs(call =>
			new PackageEditability(call.ArgAt<string>(1) == "Customer", string.Empty));
		_sut = new ProcessPageUsageFinder(_site, _editability, _time);
		_page = _site.Add(FakeSchemaSite.Pages, "UsrPage", pageType: "EditViewModelSchema");
	}

	private Guid AddProcess(string name, params System.Text.Json.Nodes.JsonObject[] elements) =>
		_site.Add(FakeSchemaSite.Processes, name, Process(elements));

	private static ProcessPageUsageRequest ByPage(string page = "UsrPage", string continueFrom = null) =>
		new([page], ContinueFrom: continueFrom);

	[Test]
	[Description("A process version is reported with its package, version, active flag and writable flag, and the step with its page and page type.")]
	public void Find_ShouldDescribeTheVersionAndTheStep_WhenAStepOpensThePage() {
		// Arrange
		Guid step = Guid.NewGuid();
		Guid process = _site.Add(FakeSchemaSite.Processes, "UsrProcess", Process(PreconfiguredStep("Review", _page, step)),
			package: "UsrPackage", active: true, version: 3);
		_site.Add(FakeSchemaSite.Processes, "UsrOld", Process(PreconfiguredStep("Review", _page)), maintainer: "Creatio",
			active: false);

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		result.Usages.Should().HaveCount(2, because: "every version is stored as its own schema");
		ProcessPageUsage usage = result.Usages[0];
		usage.Should().BeEquivalentTo(new {
			Kind = "process", Code = "UsrProcess", Caption = "UsrProcess caption", UId = process, Version = 3,
			ActiveVersion = "active", Enabled = (bool?)true, Package = "UsrPackage", Writable = true
		}, because: "a later change needs the exact version and whether it can be edited");
		usage.Steps.Should().ContainSingle(because: "it has one step").Which.Should().BeEquivalentTo(new {
			Name = "Review", UId = step, Type = "preconfiguredPage", Container = "process", Match = "exact",
			Page = "UsrPage", PageUId = _page, PageUiType = "classic", HasResultBranches = false
		}, because: "the step is described by what it stores");
		(result.Usages[1].ActiveVersion, result.Usages[1].Writable).Should().Be(("inactive", false),
			because: "an inactive version in a vendor package is still reported");
		result.Complete.Should().BeTrue(because: "every schema was read");
	}

	[Test]
	[Description("step-totals counts the steps of the reply by page type and active version, and each version once per page type.")]
	public void Find_ShouldCountTheStepsOfTheReply_WhenStepsMatch() {
		// Arrange
		Guid freedom = _site.Add(FakeSchemaSite.Pages, "UsrFreedom", pageType: "AngularSchema");
		_site.Add(FakeSchemaSite.Processes, "UsrBoth", Process(PreconfiguredStep("A", _page), PreconfiguredStep("B", _page),
			PreconfiguredStep("C", freedom)), active: true);
		_site.Add(FakeSchemaSite.Processes, "UsrOld", Process(PreconfiguredStep("A", _page)), active: false);

		// Act
		ProcessPageUsageResult whole = _sut.Find(new ProcessPageUsageRequest(["UsrPage", "UsrFreedom"]));
		ProcessPageUsageResult cut = _sut.Find(new ProcessPageUsageRequest(["UsrPage", "UsrFreedom"]) {
			Fits = reply => reply.Usages.Count <= 1
		});

		// Assert
		whole.StepTotals.Should().Equal([
			new ProcessPageStepTotal("classic", "active", 2, 1),
			new ProcessPageStepTotal("classic", "inactive", 1, 1),
			new ProcessPageStepTotal("freedom", "active", 1, 1)
		], because: "a caller that counts the steps of a long reply by hand gets the numbers wrong");
		cut.StepTotals.Sum(total => total.Steps).Should().Be(3,
			because: "the totals of a cut reply cover only its own usages, so the replies can be added up");
	}

	[TestCase("AngularSchema", "freedom")]
	[TestCase("Module", "classic")]
	[TestCase("EditViewModelSchema", "classic")]
	[TestCase("MobileSchema", "unknown")]
	[TestCase("None", "unknown")]
	[TestCase(null, "unknown")]
	[Description("The page type comes from the page's stored schema type; a mobile or untyped page is unknown.")]
	public void Find_ShouldReportPageUiType_WhenSchemaTypeIsStored(string schemaType, string expected) {
		// Arrange
		Guid page = _site.Add(FakeSchemaSite.Pages, "UsrOther", pageType: schemaType);
		AddProcess("UsrProcess", PreconfiguredStep("Review", page));

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage("UsrOther"));

		// Assert
		result.Usages.Single().Steps.Single().PageUiType.Should().Be(expected,
			because: "a page of an unclear type must not be named classic or freedom");
	}

	[Test]
	[Description("Steps match any layer of a schema name, ignoring case, and the pages and objects sought are joined by OR.")]
	public void Find_ShouldMatchEveryLayer_WhenNameHasSeveralSchemas() {
		// Arrange
		Guid replacing = _site.Add(FakeSchemaSite.Pages, "UsrPage");
		Guid entity = _site.Add(FakeSchemaSite.Objects, "UsrOrder");
		AddProcess("UsrBase", PreconfiguredStep("A", _page));
		AddProcess("UsrReplacing", PreconfiguredStep("B", replacing));
		AddProcess("UsrByObject", Step("C", OpenEditPage, parameters: ("ObjectSchemaId", "1", entity.ToString())));
		AddProcess("UsrNeither", PreconfiguredStep("D", Guid.NewGuid()));

		// Act
		ProcessPageUsageResult result = _sut.Find(new ProcessPageUsageRequest(["UsrPage"], ["UsrOrder"]));

		// Assert
		result.Usages.Select(usage => usage.Code).Should().Equal(["UsrBase", "UsrReplacing", "UsrByObject"],
			because: "a step may store the UId of any layer, and either filter is enough");
		result.Usages[2].Steps.Single().Object.Should().Be("UsrOrder", because: "the object is named");
	}

	[Test]
	[Description("A step whose page comes from a formula is reported as a possible match; one without a page is not a match.")]
	public void Find_ShouldReportPossibleMatch_WhenPageIsDynamic() {
		// Arrange
		AddProcess("UsrDynamic", Step("A", PreconfiguredPage, parameters: ("ClientUnitSchemaUId", "3", "[#Page#]")));
		AddProcess("UsrUnset", Step("B", PreconfiguredPage));

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		ProcessPageUsage usage = result.Usages.Should().ContainSingle(because: "an unset page opens nothing").Which;
		usage.Code.Should().Be("UsrDynamic", because: "its page is known only at run time");
		usage.Steps.Single().Match.Should().Be("possible", because: "it may open the page sought");
	}

	[Test]
	[Description("A search by element type alone marks a page or object from a formula as possible, unlike an unset or constant one.")]
	public void Find_ShouldReportPossibleMatch_WhenOnlyTypesAreGivenAndPageOrObjectIsDynamic() {
		// Arrange
		AddProcess("UsrProcess",
			Step("DynamicPage", PreconfiguredPage, parameters: ("ClientUnitSchemaUId", "3", "[#Page#]")),
			Step("DynamicObject", PreconfiguredPage, parameters: ("EntitySchemaUId", "3", "[#Object#]")),
			Step("Unset", PreconfiguredPage),
			PreconfiguredStep("Constant", _page));

		// Act
		ProcessPageUsageResult result = _sut.Find(new ProcessPageUsageRequest(ElementTypes: ["preconfiguredPage"]));

		// Assert
		result.Usages.Single().Steps.Select(step => $"{step.Name}:{step.Match}").Should().BeEquivalentTo(
			["DynamicPage:possible", "DynamicObject:possible", "Unset:exact", "Constant:exact"],
			because: "only a run tells the page or object a formula gives, whatever the filter is");
	}

	[Test]
	[Description("Element types narrow a page filter and work alone, in any case; elements with a fixed page match it by name.")]
	public void Find_ShouldFilterByElementType_WhenTypesAreGiven() {
		// Arrange
		_site.Add(FakeSchemaSite.Pages, "AutoGeneratedPageV2");
		AddProcess("UsrProcess", PreconfiguredStep("A", _page), Step("B", UserQuestion), Step("C", AutoGeneratedPage));

		// Act
		ProcessPageUsageResult byType = _sut.Find(new ProcessPageUsageRequest(ElementTypes: ["USERQUESTION"]));
		ProcessPageUsageResult narrowed = _sut.Find(new ProcessPageUsageRequest(["UsrPage"], ElementTypes: ["userQuestion"]));
		ProcessPageUsageResult byFixedPage = _sut.Find(ByPage("AutoGeneratedPageV2"));

		// Assert
		byType.Usages.Single().Steps.Select(step => step.Name).Should().Equal(["B"], because: "only that type is asked for");
		narrowed.Usages.Should().BeEmpty(because: "the type narrows the page filter");
		byFixedPage.Usages.Single().Steps.Single().Should().BeEquivalentTo(
			new { Name = "C", Page = "AutoGeneratedPageV2", PageUiType = "classic" },
			because: "the element always opens that page");
	}

	[Test]
	[Description("Cases are searched after processes and take their version from their own version list.")]
	public void Find_ShouldSearchCases_WhenACaseStageHasTheStep() {
		// Arrange
		AddProcess("UsrProcess");
		_site.Add(FakeSchemaSite.Cases, "UsrCase", Case("Stage1", PreconfiguredStep("Review", _page)), version: 5);

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		ProcessPageUsage usage = result.Usages.Should().ContainSingle(because: "only the case opens the page").Which;
		(usage.Kind, usage.Version, usage.ActiveVersion).Should().Be(("case", 5, "active"),
			because: "cases have their own version list");
		usage.Steps.Single().ContainerName.Should().Be("Stage1", because: "the stage is named");
	}

	[TestCase(FakeSchemaSite.Processes)]
	[TestCase(FakeSchemaSite.Cases)]
	[Description("The active version of a disabled process or case says that it is disabled: it does not start, although it is the active one.")]
	public void Find_ShouldSayDisabled_WhenTheProcessOrCaseIsSwitchedOff(string manager) {
		// Arrange
		string metadata = manager == FakeSchemaSite.Processes
			? Process(PreconfiguredStep("Review", _page))
			: Case("Stage1", PreconfiguredStep("Review", _page));
		AddProcess("UsrOther");
		_site.Add(manager, "UsrDisabled", metadata, enabled: false);

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		ProcessPageUsage usage = result.Usages.Should().ContainSingle(because: "a disabled one still opens the page").Which;
		(usage.ActiveVersion, usage.Enabled).Should().Be(("active", false),
			because: "the active version alone would read as a process that runs");
	}

	[Test]
	[Description("A version the version list has no row for is unknown, with a notice, and never inactive.")]
	public void Find_ShouldReportUnknownVersion_WhenVersionListHasNoRow() {
		// Arrange
		_site.Add(FakeSchemaSite.Processes, "UsrProcess", Process(PreconfiguredStep("Review", _page)), active: null);

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		ProcessPageUsage usage = result.Usages.Single();
		(usage.ActiveVersion, usage.Version, usage.Enabled).Should().Be(("unknown", null, null),
			because: "the version that runs could be exactly this one");
		result.Notices.Should().Contain(notice => notice.Contains("active-version is unknown"),
			because: "a reader could otherwise skip the version");
	}

	[Test]
	[Description("An unreadable schema is counted and named, and the summary does not say that nothing was found on the site.")]
	public void Find_ShouldNameTheSchema_WhenMetadataIsUnreadable() {
		// Arrange
		AddProcess("UsrGood");
		_site.Add(FakeSchemaSite.Processes, "UsrHidden", string.Empty);
		_site.Add(FakeSchemaSite.Processes, "UsrBroken", $"{{ \"J6\": \"{PreconfiguredPage}\"");

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		result.UnreadableCount.Should().Be(2, because: "both may open the page");
		result.UnreadableSchemas.Select(schema => schema.Code).Should().Equal(["UsrHidden", "UsrBroken"],
			because: "the reader can check them by hand only by name");
		result.Summary.Should().Contain("does not cover every process").And.Contain("could not be read",
			because: "the reply must not read as if nothing used the page");
	}

	[Test]
	[Description("A schema the site listed but did not return is reported as unreadable.")]
	public void Find_ShouldReportTheSchema_WhenItIsMissingFromTheScan() {
		// Arrange
		AddProcess("UsrFirst");
		AddProcess("UsrLost", PreconfiguredStep("Review", _page));
		_site.HiddenFromScan.Add("UsrLost");

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		result.UnreadableSchemas.Single().Code.Should().Be("UsrLost", because: "nobody looked inside it");
	}

	[Test]
	[Description("Only a scan that read every schema in one call says that no process or case has such a step.")]
	public void Find_ShouldSayNothingUsesThePage_WhenEverySchemaWasRead() {
		// Arrange
		AddProcess("UsrProcess");

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		result.Summary.Should().Be("No matching step in any process or case the user can see.", because: "nothing was left out");
		result.Usages.Should().BeEmpty(because: "no step opens the page");
		result.ContinueFrom.Should().BeNull(because: "there is nothing left to search");
	}

	[Test]
	[Description("The scan stops when the next page would run over the budget, and the following calls go on without a repeat or a gap.")]
	public void Find_ShouldContinueWithoutRepeats_WhenTheBudgetStopsTheScan() {
		// Arrange
		for (int i = 0; i < 25; i++) {
			AddProcess($"UsrProcess{i:D3}", PreconfiguredStep("Review", _page));
		}
		_site.Add(FakeSchemaSite.Cases, "UsrCase", Case("Stage1", PreconfiguredStep("Review", _page)));
		_site.OnMetadataPage = _ => _time.Advance(TimeSpan.FromSeconds(30));
		List<ProcessPageUsageResult> replies = [];

		// Act
		string continueFrom = null;
		do {
			replies.Add(_sut.Find(ByPage(continueFrom: continueFrom) with { Budget = TimeSpan.FromSeconds(45) }));
			continueFrom = replies[^1].ContinueFrom;
		} while (continueFrom is not null && replies.Count < 10);

		// Assert
		replies.Select(reply => reply.SchemasSearched).Should().Equal([10, 10, 5, 1],
			because: "a page of 30 seconds leaves no room for a second one in 45 seconds");
		replies.Select(reply => reply.Complete).Should().Equal([false, false, false, true],
			because: "only the last reply reached the end");
		_site.MetadataRead.Should().OnlyHaveUniqueItems(because: "a continued scan reads no schema again").And
			.HaveCount(26, because: "and leaves none out");
		replies.SelectMany(reply => reply.Usages).Should().HaveCount(26, because: "every usage is in exactly one reply");
		replies[0].Summary.Should().Contain("not complete", because: "the rest is not known yet");
		replies[3].Summary.Should().Contain("only the schemas after continue-from",
			because: "the last reply alone does not speak for the site");
	}

	[Test]
	[Description("A continued scan that finds nothing does not claim that nothing uses the page.")]
	public void Find_ShouldNotSpeakForTheSite_WhenAContinuedScanFindsNothing() {
		// Arrange
		AddProcess("UsrFirst", PreconfiguredStep("Review", _page));
		AddProcess("UsrSecond");

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage(continueFrom: FakeSchemaSite.IdOf(2).ToString()));

		// Assert
		result.Usages.Should().BeEmpty(because: "the matching process comes before the point it continues from");
		result.Complete.Should().BeTrue(because: "the last schema was read");
		result.Summary.Should().Contain("does not cover every process", because: "the first process was not read here");
	}

	[Test]
	[Description("A reply over the size limit ends at an earlier schema, and the calls together return every usage once.")]
	public void Find_ShouldEndTheReplyEarlier_WhenItDoesNotFit() {
		// Arrange
		for (int i = 0; i < 7; i++) {
			AddProcess($"UsrProcess{i}", PreconfiguredStep("Review", _page));
		}
		_site.Add(FakeSchemaSite.Processes, "UsrHidden", string.Empty);
		List<ProcessPageUsageResult> replies = [];

		// Act
		string continueFrom = null;
		do {
			replies.Add(_sut.Find(ByPage(continueFrom: continueFrom) with {
				Fits = reply => reply.Usages.Count + reply.UnreadableSchemas.Count <= 3
			}));
			continueFrom = replies[^1].ContinueFrom;
		} while (continueFrom is not null && replies.Count < 10);

		// Assert
		replies.Select(reply => reply.Usages.Count).Should().Equal([3, 3, 1], because: "three findings fit in a reply");
		replies.SelectMany(reply => reply.Usages).Select(usage => usage.Code).Should().OnlyHaveUniqueItems(
			because: "a cut reply is continued right after its last schema");
		replies[^1].UnreadableSchemas.Should().ContainSingle(because: "unreadable schemas are part of the reply too");
		replies.Sum(reply => reply.SchemasSearched).Should().Be(8, because: "the replies cover the site without a gap");
	}

	[Test]
	[Description("The first schema with a finding is returned even when it alone is over the limit, so the search always advances.")]
	public void Find_ShouldReturnOneSchema_WhenNothingFits() {
		// Arrange
		AddProcess("UsrFirst", PreconfiguredStep("Review", _page));
		AddProcess("UsrSecond", PreconfiguredStep("Review", _page));

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with { Fits = _ => false });

		// Assert
		result.Usages.Single().Code.Should().Be("UsrFirst", because: "an empty reply would be asked for again forever");
		result.ContinueFrom.Should().NotBeNull(because: "the second process is still to come");
	}

	[Test]
	[Description("An unknown page or object is refused before any schema is read, and all unknown names are listed.")]
	public void Find_ShouldRefuse_WhenANameIsUnknown() {
		// Arrange
		AddProcess("UsrProcess");
		_site.Add(FakeSchemaSite.Objects, "UsrOnlyObject");

		// Act
		Action act = () => _sut.Find(new ProcessPageUsageRequest(["UsrPage", "UsrOnlyObject"], ["UsrNope"]));

		// Assert
		act.Should().Throw<ArgumentException>(because: "a misspelled name must not read as an unused page")
			.WithMessage("*page-names: 'UsrOnlyObject'*object-names: 'UsrNope'*Nothing was searched.*");
		_site.MetadataRead.Should().BeEmpty(because: "the refusal comes first");
	}

	[Test]
	[Description("A request without a filter, with an empty name, an unknown element type or an unknown continue-from is refused.")]
	public void Find_ShouldRefuse_WhenTheRequestIsNotUsable() {
		// Arrange
		AddProcess("UsrProcess");
		(ProcessPageUsageRequest Request, string Message)[] cases = [
			(new ProcessPageUsageRequest(), "Nothing to search for*"),
			(new ProcessPageUsageRequest([]), "Nothing to search for*"),
			(new ProcessPageUsageRequest([" "]), "page-names has an empty name*"),
			(new ProcessPageUsageRequest(ElementTypes: ["userTask"]), "Unknown element-types: 'userTask'. Valid: openEditPage,*"),
			(ByPage(continueFrom: "50"), "continue-from '50' is not a value*"),
			(ByPage(continueFrom: Guid.NewGuid().ToString()), "continue-from*Start again*")
		];

		// Act & Assert
		foreach ((ProcessPageUsageRequest request, string message) in cases) {
			Action act = () => _sut.Find(request);
			act.Should().Throw<ArgumentException>(because: "the search would otherwise answer another question")
				.WithMessage(message);
		}
		_site.MetadataRead.Should().BeEmpty(because: "every refusal comes before the scan");
	}

	[Test]
	[Description("A site that returns no process, or metadata of none, is refused as a rights problem.")]
	public void Find_ShouldFail_WhenTheUserMayNotReadProcesses() {
		// Act
		Action noProcess = () => _sut.Find(ByPage());
		noProcess.Should().Throw<InvalidOperationException>(because: "every site has processes")
			.WithMessage("*may not read them*");
		_site.Add(FakeSchemaSite.Processes, "UsrHidden", string.Empty);
		Action noMetadata = () => _sut.Find(ByPage());

		// Assert
		noMetadata.Should().Throw<InvalidOperationException>(because: "nothing at all was read")
			.WithMessage("*MetaData column*");
	}

	[Test]
	[Description("A refused read after the scan makes its fact unknown, with a notice, and keeps the usages.")]
	public void Find_ShouldKeepTheUsages_WhenALaterReadIsRefused() {
		// Arrange
		AddProcess("UsrProcess", PreconfiguredStep("Review", _page));
		_site.Refused.UnionWith(["SysSchemaProperty", "VwProcessLib"]);
		_editability.ReadSystemMaintainer().Returns(_ => throw new InvalidOperationException("no access"));

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		ProcessPageUsage usage = result.Usages.Should().ContainSingle(because: "the scan itself succeeded").Which;
		(usage.ActiveVersion, usage.Enabled, usage.Writable, usage.Steps.Single().PageUiType).Should().Be(
			("unknown", null, null, "unknown"),
			because: "a fact that could not be read is not guessed");
		result.Notices.Should().Contain(notice => notice.Contains("VwProcessLib"), because: "each lost fact is explained")
			.And.Contain(notice => notice.Contains("page-ui-type"), because: "each lost fact is explained")
			.And.Contain(notice => notice.Contains("writable"), because: "each lost fact is explained");
	}

	[Test]
	[Description("The reply warns that a page filter alone can miss an Open edit page step, and that Activity has further steps.")]
	public void Find_ShouldWarnAboutTheLimitsOfTheFilter_WhenItCanMissSteps() {
		// Arrange
		_site.Add(FakeSchemaSite.Objects, "Activity");
		AddProcess("UsrProcess");

		// Act
		ProcessPageUsageResult byPage = _sut.Find(ByPage());
		ProcessPageUsageResult byObject = _sut.Find(new ProcessPageUsageRequest(["UsrPage"], ["activity"]));

		// Assert
		byPage.Notices.Should().Contain(ProcessPageUsageFinder.OpenEditPageNeedsObject,
			because: "the stored page is not what decides at run time").And.Contain(ProcessPageUsageFinder.NotSearched,
			because: "scripts are never searched");
		byObject.Notices.Should().Contain(ProcessPageUsageFinder.OpenEditPageNeedsObject,
			because: "the object given may belong to another page").And.Contain(ProcessPageUsageFinder.ActivitySteps,
			because: "other steps open Activity pages as well");
	}

	[Test]
	[Description("Every request of a limited call has a deadline, longer for the reads after the scan; an unlimited call has none.")]
	public void Find_ShouldBoundEveryRequest_WhenABudgetIsSet() {
		// Arrange
		AddProcess("UsrProcess", PreconfiguredStep("Review", _page));

		// Act
		_sut.Find(ByPage() with { Budget = TimeSpan.FromSeconds(45) });
		_editability.Received(1).ReadSystemMaintainer(Arg.Is<CreatioRequestOptions>(options =>
			options.Deadline.Budget == TimeSpan.FromSeconds(53) && options.MaxAttempts == 1));
		List<(string Entity, RequestDeadline Deadline)> limited = [.. _site.Deadlines];
		_site.Deadlines.Clear();
		_sut.Find(ByPage());

		// Assert
		limited.Should().OnlyContain(read => read.Deadline != null, because: "one hung request would outlast the client");
		limited.Single(read => read.Entity == "MetaData").Deadline.Budget.Should().Be(TimeSpan.FromSeconds(45),
			because: "the scan ends at its budget");
		limited.Single(read => read.Entity == "VwProcessLib").Deadline.Budget.Should().Be(TimeSpan.FromSeconds(53),
			because: "the scan's result still has to be described");
		_site.Deadlines.Should().OnlyContain(read => read.Deadline == null, because: "a console search runs to the end");
	}

	[Test]
	[Description("A page that fails after others were read ends the reply there with a notice, and the next call goes on from it.")]
	public void Find_ShouldKeepWhatWasRead_WhenALaterPageFails() {
		// Arrange
		for (int i = 0; i < 60; i++) {
			AddProcess($"UsrProcess{i:D2}", PreconfiguredStep("Review", _page));
		}
		_site.OnMetadataPage = offset => {
			if (offset == 50) {
				throw new TimeoutException("connection lost");
			}
		};

		// Act
		ProcessPageUsageResult partial = _sut.Find(ByPage());
		Action failing = () => _sut.Find(ByPage(continueFrom: partial.ContinueFrom));
		failing.Should().Throw<TimeoutException>(because: "a call that read nothing has nothing to return");
		_site.OnMetadataPage = _ => { };
		ProcessPageUsageResult rest = _sut.Find(ByPage(continueFrom: partial.ContinueFrom));

		// Assert
		(partial.Success, partial.Complete, partial.Usages.Count).Should().Be((true, false, 50),
			because: "the first page is not lost");
		partial.Notices.Should().Contain(notice => notice.Contains("connection lost"), because: "the reason is told");
		(rest.Complete, rest.Usages.Count).Should().Be((true, 10), because: "the search goes on at the failed page");
	}

	[Test]
	[Description("active-only reads the metadata of the versions that can start now and of those the version list does not know, and nothing else.")]
	public void Find_ShouldReadOnlyVersionsThatCanStart_WhenActiveOnly() {
		// Arrange
		string metadata = Process(PreconfiguredStep("Review", _page));
		_site.Add(FakeSchemaSite.Processes, "UsrActive", metadata);
		_site.Add(FakeSchemaSite.Processes, "UsrInactive", metadata, active: false);
		_site.Add(FakeSchemaSite.Processes, "UsrDisabled", metadata, enabled: false);
		_site.Add(FakeSchemaSite.Processes, "UsrUnknown", metadata, active: null);
		_site.Add(FakeSchemaSite.Cases, "UsrInactiveCase", active: false);
		_site.Add(FakeSchemaSite.Cases, "UsrActiveCase");

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with { ActiveOnly = true });

		// Assert
		_site.MetadataRead.Should().BeEquivalentTo(["UsrActive", "UsrUnknown", "UsrActiveCase"],
			because: "reading the metadata is what takes the time");
		result.Usages.Select(usage => usage.Code).Should().Equal(["UsrActive", "UsrUnknown"],
			because: "a version the site has no row for may be the one that runs");
		(result.Complete, result.UnreadableCount, result.SchemasSearched).Should().Be((true, 0, 6),
			because: "a version left out on purpose is neither unread nor unreadable");
		result.Summary.Should().Contain("switched on", because: "the summary must not speak for the versions left out");
		result.Notices.Should().Contain(ProcessPageUsageFinder.ActiveOnly, because: "running instances keep an old version");
	}

	[Test]
	[Description("active-only never says that no process or case at all has the step.")]
	public void Find_ShouldNotSpeakForInactiveVersions_WhenActiveOnlyFindsNothing() {
		// Arrange
		_site.Add(FakeSchemaSite.Processes, "UsrInactive", Process(PreconfiguredStep("Review", _page)), active: false);

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with { ActiveOnly = true });

		// Assert
		result.Usages.Should().BeEmpty(because: "the only step is in an inactive version");
		result.Summary.Should().Be("No matching step in any active version of a process or case that is switched on the user can see.",
			because: "an inactive version still uses the page");
	}

	[Test]
	[Description("active-only stops at the budget and goes on from there, without a repeat or a gap.")]
	public void Find_ShouldContinueWithoutRepeats_WhenActiveOnlyStopsAtTheBudget() {
		// Arrange
		for (int i = 0; i < 120; i++) {
			_site.Add(FakeSchemaSite.Processes, $"UsrProcess{i:D3}", Process(PreconfiguredStep("Review", _page)), active: i % 2 == 0);
		}
		_site.OnMetadataPage = _ => _time.Advance(TimeSpan.FromSeconds(30));
		ProcessPageUsageRequest request = ByPage() with { ActiveOnly = true, Budget = TimeSpan.FromSeconds(45) };
		var codes = new List<string>();
		ProcessPageUsageResult result = null;

		// Act
		for (int call = 0; call < 20 && result?.Complete != true; call++) {
			result = _sut.Find(request with { ContinueFrom = result?.ContinueFrom });
			codes.AddRange(result.Usages.Select(usage => usage.Code));
		}

		// Assert
		result!.Complete.Should().BeTrue(because: "the calls together reach the last schema");
		codes.Should().Equal(Enumerable.Range(0, 60).Select(i => $"UsrProcess{i * 2:D3}"),
			because: "every active version is found once");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("On a site so slow that fifty schemas never fit into one call, a call keeps the small pages it read and the next one goes on after them.")]
	public void Find_ShouldKeepWhatWasRead_WhenALaterPageRunsOutOfTime(bool activeOnly) {
		// Arrange
		for (int i = 0; i < 50; i++) {
			AddProcess($"UsrProcess{i:D2}", PreconfiguredStep("Review", _page));
		}
		int pages = 0;
		_site.OnMetadataPage = _ => {
			bool isFirst = pages++ == 0;
			_time.Advance(TimeSpan.FromSeconds(isFirst ? 10 : 45));
			if (!isFirst) {
				throw new TimeoutException("timed out");
			}
		};

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with {
			ActiveOnly = activeOnly, Budget = TimeSpan.FromSeconds(45)
		});

		// Assert
		result.SchemasSearched.Should().Be(10, because: "the first page was read, although the second one was not");
		result.ContinueFrom.Should().NotBeNull(because: "the next call goes on after it instead of starting again");
		result.Usages.Should().HaveCount(10, because: "what was read is reported");
	}

	[Test]
	[Description("active-only fills every page with versions that can start, so skipped versions cost no request.")]
	public void Find_ShouldReadFullPages_WhenActiveOnlySkipsVersions() {
		// Arrange
		for (int i = 0; i < 50; i++) {
			_site.Add(FakeSchemaSite.Processes, $"UsrProcess{i:D2}", Process(PreconfiguredStep("Review", _page)), active: i % 2 == 0);
		}
		var pageStarts = new List<int>();
		_site.OnMetadataPage = _ => pageStarts.Add(_site.MetadataRead.Count);

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with { ActiveOnly = true, Budget = TimeSpan.FromSeconds(45) });

		// Assert
		pageStarts.Should().Equal([0, 10, 20], because: "25 versions can start, and a page takes ten of them");
		result.Usages.Should().HaveCount(25, because: "every version that can start is read");
		result.Complete.Should().BeTrue(because: "the search reached the last schema");
	}

	[Test]
	[Description("An active version whose metadata does not come back is named as not read.")]
	public void Find_ShouldReportTheSchema_WhenActiveOnlyMissesARow() {
		// Arrange
		AddProcess("UsrProcess", PreconfiguredStep("Review", _page));
		AddProcess("UsrRead");
		_site.HiddenFromScan.Add("UsrProcess");

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with { ActiveOnly = true });

		// Assert
		result.UnreadableSchemas.Select(schema => schema.Code).Should().Equal(["UsrProcess"],
			because: "a version that can start and was not read may have the step");
	}

	[Test]
	[Description("The rights problem is named with active-only too: a version it skips was not asked for its metadata, so it does not show that the user may read it.")]
	public void Find_ShouldFail_WhenActiveOnlyMayNotReadTheMetadata() {
		// Arrange
		for (int i = 0; i < 60; i++) {
			_site.Add(FakeSchemaSite.Processes, $"UsrProcess{i:D2}", string.Empty, active: i % 3 != 0);
		}

		// Act
		Action act = () => _sut.Find(ByPage() with { ActiveOnly = true });

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "nothing that was asked for could be read")
			.WithMessage("The metadata of none of the 40 *MetaData column*");
	}

	[Test]
	[Description("A call that stops early is refused for missing rights as well, although versions after the point it stopped at were skipped.")]
	public void Find_ShouldFail_WhenActiveOnlyStopsEarlyAndReadNoMetadata() {
		// Arrange
		for (int i = 0; i < 50; i++) {
			_site.Add(FakeSchemaSite.Processes, $"UsrProcess{i:D2}", string.Empty, active: i % 2 == 0);
		}
		_site.OnMetadataPage = _ => _time.Advance(TimeSpan.FromSeconds(30));

		// Act
		Action act = () => _sut.Find(ByPage() with { ActiveOnly = true, Budget = TimeSpan.FromSeconds(45) });

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the first ten versions had no metadata")
			.WithMessage("The metadata of none of the 10 *MetaData column*");
	}

	[TestCase("MetaData")]
	[TestCase("SysSchema")]
	[Description("When the time runs out before the first page is read, the error names the command line and says not to repeat the call at once.")]
	public void Find_ShouldPointToTheCommandLine_WhenNothingWasReadInTime(string slowRead) {
		// Arrange
		AddProcess("UsrProcess");
		void TimeOut() {
			_time.Advance(TimeSpan.FromSeconds(45));
			throw new TimeoutException("timed out");
		}
		if (slowRead == "MetaData") {
			_site.OnMetadataPage = _ => TimeOut();
		} else {
			_site.OnListing = TimeOut;
		}

		// Act
		Action act = () => _sut.Find(ByPage() with { Budget = TimeSpan.FromSeconds(45) });

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "nothing was read").WithMessage("*Do not repeat the call at once*command line*");
	}

	[Test]
	[Description("The slowest page so far, not the last one, decides whether another page fits.")]
	public void Find_ShouldStop_WhenAnEarlierPageWasSlow() {
		// Arrange
		for (int i = 0; i < 150; i++) {
			AddProcess($"UsrProcess{i:D3}");
		}
		_site.OnMetadataPage = offset => _time.Advance(TimeSpan.FromSeconds(offset == 0 ? 20 : 6));

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with { Budget = TimeSpan.FromSeconds(45) });

		// Assert
		result.SchemasSearched.Should().Be(20, because: "19 seconds are left, and a page took 20 before");
	}

	[Test]
	[Description("Schemas added and deleted between two calls neither repeat nor hide the schemas that were there all along.")]
	public void Find_ShouldContinueAtTheRightSchema_WhenTheSiteChangedBetweenCalls() {
		// Arrange
		for (int i = 0; i < 60; i++) {
			AddProcess($"UsrProcess{i:D2}", PreconfiguredStep("Review", _page));
		}
		ProcessPageUsageRequest limited = ByPage() with { Budget = TimeSpan.FromSeconds(45) };
		_site.OnMetadataPage = _ => _time.Advance(TimeSpan.FromSeconds(30));
		ProcessPageUsageResult first = _sut.Find(limited);

		// Act
		_site.Remove("UsrProcess03");
		_site.Remove("UsrProcess04");
		_site.AddFirst("UsrNew", Process(PreconfiguredStep("Review", _page)));
		ProcessPageUsageResult second = _sut.Find(limited with { ContinueFrom = first.ContinueFrom });

		// Assert
		second.Usages.Select(usage => usage.Code).Should().Equal(Enumerable.Range(10, 10).Select(i => $"UsrProcess{i:D2}"),
			because: "the call goes on after the last schema covered, wherever it is in the list now");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A schema added or deleted while the pages are read causes no repeat, and one that a shifted page left out is reported.")]
	public void Find_ShouldAccountForEverySchema_WhenTheSiteChangesDuringTheScan(bool added) {
		// Arrange
		for (int i = 0; i < 60; i++) {
			AddProcess($"UsrProcess{i:D2}", PreconfiguredStep("Review", _page));
		}
		_site.OnMetadataPage = offset => {
			if (offset == 50 && added) {
				_site.AddFirst("UsrNew", Process(PreconfiguredStep("Review", _page)));
			} else if (offset == 50) {
				_site.Remove("UsrProcess00");
			}
		};

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		result.Usages.Select(usage => usage.Code).Should().OnlyHaveUniqueItems(because: "a row that comes twice counts once");
		result.Usages.Select(usage => usage.Code).Concat(result.UnreadableSchemas.Select(schema => schema.Code))
			.Should().BeEquivalentTo(Enumerable.Range(0, 60).Select(i => $"UsrProcess{i:D2}"),
				because: "every schema listed at the start is either read or named as not read");
		result.UnreadableCount.Should().Be(added ? 0 : 1, because: "a deletion moves one row to a page already read");
	}

	[Test]
	[Description("A call with a size limit stops reading once the steps found would fill the reply.")]
	public void Find_ShouldStopReading_WhenTheReplyIsFull() {
		// Arrange
		for (int i = 0; i < 150; i++) {
			AddProcess($"UsrProcess{i:D3}", PreconfiguredStep("Review", _page));
		}

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage() with { Fits = _ => true });

		// Assert
		result.SchemasSearched.Should().Be(100, because: "two pages hold more steps than one reply");
		result.Complete.Should().BeFalse(because: "the third page was not read");
	}

	[Test]
	[Description("A package whose install type is hidden is reported as not checked, not as read-only.")]
	public void Find_ShouldReportWritableAsNull_WhenTheInstallTypeIsHidden() {
		// Arrange
		AddProcess("UsrProcess", PreconfiguredStep("Review", _page));
		_site.HideInstallType();

		// Act
		ProcessPageUsageResult result = _sut.Find(ByPage());

		// Assert
		result.Usages.Single().Writable.Should().BeNull(because: "nobody knows whether the package can be changed");
	}

	private sealed class FakeTimeProvider : TimeProvider {
		private long _timestamp;

		public override long GetTimestamp() => _timestamp;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		internal void Advance(TimeSpan by) => _timestamp += by.Ticks;
	}
}
