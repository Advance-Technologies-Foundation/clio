using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Command.RuntimeVerification;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.RuntimeVerification;

/// <summary>page-smoke decides list or form from the schema chain of a page, as list-pages reports it.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageSmokeModeClassifierTests {

	private static PageListItem Row(string schema, string parent, string package = "UsrPackage") => new() {
		SchemaName = schema,
		ParentSchemaName = parent,
		PackageName = package,
		UId = Guid.NewGuid().ToString()
	};

	// The rows list-pages would return for each schema name, keyed the way the classifier asks for them.
	private static Func<string, IReadOnlyList<PageListItem>> Pages(params PageListItem[] rows) {
		ILookup<string, PageListItem> bySchema = rows.ToLookup(row => row.SchemaName, StringComparer.OrdinalIgnoreCase);
		return name => bySchema[name].ToList();
	}

	[Test]
	[Description("When the list-pages lookup fails, the page is opened as a form page and the warning says the mode could not be read and why.")]
	public void Classify_Should_Open_As_A_Form_And_Warn_When_The_Lookup_Fails() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> failing = _ => throw new PageSmokeModeLookupException("the query failed");

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("ConfActivityLog_ListPage", failing);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "the mode is unknown, so the existing form path is kept");
		decision.Warning.Should().Be(
			"Could not read page 'ConfActivityLog_ListPage' to tell its mode (the query failed); it is opened as a form page.",
			because: "the caller must be told the mode was a fallback and why");
	}

	[TestCase("ListPageV3Template")]
	[TestCase("ListPageV2Template")]
	[TestCase("ListFreedomTemplate")]
	[TestCase("BaseGridSectionTemplate")]
	[Description("A page whose parent is one of the list templates is a list page, whichever of them it is built on.")]
	public void Classify_Should_Detect_A_Page_Built_On_A_List_Template(string template) {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(Row("ConfActivityLog_ListPage", template, "Terrasoft"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("ConfActivityLog_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.List, because: "the list template is the page's parent");
		decision.Warning.Should().BeNull(because: "the mode was read from the page, not guessed");
	}

	[Test]
	[Description("A page built on another named page is a list page when that page is built on a list template.")]
	public void Classify_Should_Follow_A_Named_Parent_To_A_List_Template() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(
			Row("UsrOrders_ListPage", "UsrBaseOrders_ListPage"),
			Row("UsrBaseOrders_ListPage", "ListPageV3Template", "Terrasoft"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("UsrOrders_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.List, because: "the named parent is built on a list template");
	}

	[Test]
	[Description("A same-named override in another package is skipped, and the base page of the same name decides the mode.")]
	public void Classify_Should_Skip_A_Same_Named_Override_And_Use_The_Base_Row() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(
			Row("Opportunities_ListPage", "Opportunities_ListPage", "UsrPackage"),
			Row("Opportunities_ListPage", "ListPageV3Template", "Terrasoft"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("Opportunities_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.List, because: "the base row of the same name is a list page");
	}

	[Test]
	[Description("A same-named override with no base row to lead anywhere is not a list page; the walk does not loop on it.")]
	public void Classify_Should_Not_Loop_On_A_Same_Named_Override_Without_A_Base() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(Row("Opportunities_ListPage", "Opportunities_ListPage"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("Opportunities_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "no row in the chain reaches a list template");
		decision.Warning.Should().BeNull(because: "the page was found, and a form is the ordinary answer");
	}

	[Test]
	[Description("A page built on a form template is a form page, and no warning is raised.")]
	public void Classify_Should_Return_Form_For_A_Form_Page() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(Row("UsrOrders_FormPage", "BaseFormPageTemplate", "Terrasoft"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("UsrOrders_FormPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "no list template is in the chain");
		decision.Warning.Should().BeNull(because: "the page was read and is a form");
	}

	[TestCase("BaseMobileListTemplate")]
	[TestCase("BaseMobilePageTemplate")]
	[TestCase("MobilePageWithTabsFreedomTemplate")]
	[Description("A page built on a mobile template, directly or through a named parent, is refused: it opens in neither web route, and the refusal says it is a mobile page.")]
	public void Classify_Should_Refuse_A_Mobile_Page(string template) {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(
			Row("UsrOrders_MobileList", "UsrBase_MobileList", "Custom"),
			Row("UsrBase_MobileList", template, "Terrasoft"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("UsrOrders_MobileList", rowsOf);

		// Assert
		decision.Refusal.Should().Contain("is a mobile page (built on " + template + ")",
			because: "a mobile page would only time out on a web route, so it is refused with the reason");
		decision.IsRead.Should().BeFalse(because: "a refused page carries no usable mode");
	}

	[Test]
	[Description("A page the environment does not list is refused at once, and the refusal points at the exact, case-sensitive name.")]
	public void Classify_Should_Refuse_A_Missing_Page_And_Mention_The_Case() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages();

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("configactivitylog_listpage", rowsOf);

		// Assert
		decision.Refusal.Should().Be(
			"Page 'configactivitylog_listpage' was not found on the environment, so nothing was opened. Schema names are "
			+ "case-sensitive on some databases: copy the exact name from list-pages.",
			because: "a missing page would only wait out the whole timeout, and a wrong case is the usual cause");
		decision.Warning.Should().BeNull(because: "the refusal, not a warning, carries the reason");
	}

	[Test]
	[Description("A failed lookup of one named parent does not decide the mode when another row of the page proves a list page, whatever the row order.")]
	public void Classify_Should_Return_List_When_A_Sibling_Row_Proves_It_Despite_A_Failing_Parent_Lookup() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> pages = Pages(
			Row("UsrOrders_ListPage", "UsrBroken_ListPage"),
			Row("UsrOrders_ListPage", "ListPageV3Template", "Terrasoft"));
		Func<string, IReadOnlyList<PageListItem>> rowsOf = name => name == "UsrBroken_ListPage"
			? throw new PageSmokeModeLookupException("the query failed")
			: pages(name);

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("UsrOrders_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.List, because: "the second row proves a list page, so the failed lookup does not decide");
		decision.Warning.Should().BeNull(because: "the mode was read from the page, and no fallback happened");
	}

	[Test]
	[Description("A failed lookup of a named parent, with no row that proves a list page, opens the page as a form and says why.")]
	public void Classify_Should_Warn_When_A_Named_Parent_Lookup_Fails_And_No_Row_Proves_A_List() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> pages = Pages(Row("UsrOrders_ListPage", "UsrBroken_ListPage"));
		Func<string, IReadOnlyList<PageListItem>> rowsOf = name => name == "UsrBroken_ListPage"
			? throw new PageSmokeModeLookupException("the query failed")
			: pages(name);

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("UsrOrders_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "no row proves a list page, so the form path is kept");
		decision.Warning.Should().Be(
			"Could not read page 'UsrOrders_ListPage' to tell its mode (the query failed); it is opened as a form page.",
			because: "the caller must be told the mode was a fallback and why");
	}

	[Test]
	[Description("A parent shared by two branches is looked up once, not once per branch.")]
	public void Classify_Should_Look_Up_A_Shared_Parent_Once() {
		// Arrange
		int sharedLookups = 0;
		Func<string, IReadOnlyList<PageListItem>> pages = Pages(
			Row("UsrOrders_FormPage", "UsrLeft_FormPage"),
			Row("UsrOrders_FormPage", "UsrRight_FormPage"),
			Row("UsrLeft_FormPage", "UsrShared_FormPage"),
			Row("UsrRight_FormPage", "UsrShared_FormPage"),
			Row("UsrShared_FormPage", "BaseFormPageTemplate", "Terrasoft"));
		Func<string, IReadOnlyList<PageListItem>> rowsOf = name => {
			if (string.Equals(name, "UsrShared_FormPage", StringComparison.OrdinalIgnoreCase)) {
				sharedLookups++;
			}
			return pages(name);
		};

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("UsrOrders_FormPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "no branch reaches a list template");
		sharedLookups.Should().Be(1, because: "the second branch reuses the rows of the shared parent instead of querying them again");
	}

	[Test]
	[Description("A parent shared by two branches whose lookup fails is also asked for once, so the second branch does not query it again.")]
	public void Classify_Should_Look_Up_A_Failing_Shared_Parent_Once() {
		// Arrange
		int sharedLookups = 0;
		Func<string, IReadOnlyList<PageListItem>> pages = Pages(
			Row("UsrOrders_ListPage", "UsrLeft_ListPage"),
			Row("UsrOrders_ListPage", "UsrRight_ListPage"),
			Row("UsrLeft_ListPage", "UsrShared_ListPage"),
			Row("UsrRight_ListPage", "UsrShared_ListPage"));
		Func<string, IReadOnlyList<PageListItem>> rowsOf = name => {
			if (string.Equals(name, "UsrShared_ListPage", StringComparison.OrdinalIgnoreCase)) {
				sharedLookups++;
				throw new PageSmokeModeLookupException("the query failed");
			}
			return pages(name);
		};

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("UsrOrders_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "no branch reaches a list template, and the failed lookup cannot prove one");
		decision.Warning.Should().Be(
			"Could not read page 'UsrOrders_ListPage' to tell its mode (the query failed); it is opened as a form page.",
			because: "the caller must be told the mode was a fallback and why");
		sharedLookups.Should().Be(1, because: "the failed answer is kept too, so the second branch does not query the shared parent again");
	}

	[Test]
	[Description("The walk through named parents stops after three of them, so a list template four named parents up does not make the page a list page.")]
	public void Classify_Should_Stop_Following_Named_Parents_After_Three() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(
			Row("Chain0_ListPage", "Chain1_ListPage"),
			Row("Chain1_ListPage", "Chain2_ListPage"),
			Row("Chain2_ListPage", "Chain3_ListPage"),
			Row("Chain3_ListPage", "Chain4_ListPage"),
			Row("Chain4_ListPage", "ListPageV3Template", "Terrasoft"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("Chain0_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "the list template is past the depth bound of three named parents");
	}

	[Test]
	[Description("A list template three named parents up is still reached, so the bound does not cut a real chain short.")]
	public void Classify_Should_Reach_A_List_Template_Three_Named_Parents_Up() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> rowsOf = Pages(
			Row("Chain0_ListPage", "Chain1_ListPage"),
			Row("Chain1_ListPage", "Chain2_ListPage"),
			Row("Chain2_ListPage", "Chain3_ListPage"),
			Row("Chain3_ListPage", "ListPageV3Template", "Terrasoft"));

		// Act
		PageSmokeModeDecision decision = PageSmokeModeClassifier.Classify("Chain0_ListPage", rowsOf);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.List, because: "the list template is within the depth bound");
	}
}
