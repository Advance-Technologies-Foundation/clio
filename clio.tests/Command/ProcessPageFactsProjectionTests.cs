namespace Clio.Tests.Command;

using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>
/// Tests for <see cref="ProcessPageFactsProjection"/> — the projection of a merged Freedom UI page bundle into the
/// facts a Pre-configured page process element needs.
/// <para>These rules were transcribed from the shipped process-designer bundle and verified against a
/// designer-built element, so the tests encode the MEASURED behaviour. The scope filter and the caption
/// composition in particular are the two an independent re-derivation gets wrong.</para>
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public class ProcessPageFactsProjectionTests {

	#region Methods: Private

	private static JObject Bundle(string viewConfig = "[]", string dataSources = "{}", string strings = "{}") =>
		JObject.Parse($$"""
			{
				"viewConfig": {{viewConfig}},
				"modelConfig": { "dataSources": {{dataSources}} },
				"resources": { "strings": {{strings}} }
			}
			""");

	#endregion

	#region Methods: Tests — data sources

	[Test]
	[Description("Only PAGE-scoped entity data sources are reported. The view-element-scoped ones behind lists and detail grids are excluded — including them would generate element parameters the page never fills.")]
	public void Project_ShouldReturnOnlyPageScopedEntityDataSources() {
		// Arrange — the shape measured on a real record page: one page-scoped source plus list-scoped ones.
		JObject bundle = Bundle(dataSources: """
			{
				"PDS": { "type": "crt.EntityDataSource", "scope": "page",
					"config": { "entitySchemaName": "ServiceItem" } },
				"CasesListDS": { "type": "crt.EntityDataSource", "scope": "viewElement",
					"config": { "entitySchemaName": "Case" } },
				"AttachmentListDS": { "type": "crt.EntityDataSource", "scope": "viewElement",
					"config": { "entitySchemaName": "ServiceItemFile" } }
			}
			""");

		// Act
		(_, List<ProcessPageDataSource> dataSources) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		dataSources.Should().HaveCount(1,
			because: "only the page-scoped entity source qualifies; the list ones are view-element scoped");
		dataSources[0].Name.Should().Be("PDS",
			because: "the source's own key is what the runtime tag's middle segment carries");
		dataSources[0].EntitySchemaName.Should().Be("ServiceItem",
			because: "the entity types the generated parameter and resolves the record's primary column");
	}

	[Test]
	[Description("A page-scoped data source of another type is not an entity data source and is skipped.")]
	public void Project_ShouldSkipNonEntityDataSources() {
		// Arrange
		JObject bundle = Bundle(dataSources: """
			{
				"Lookup": { "type": "crt.LookupDataSource", "scope": "page",
					"config": { "entitySchemaName": "Contact" } }
			}
			""");

		// Act
		(_, List<ProcessPageDataSource> dataSources) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		dataSources.Should().BeEmpty(
			because: "a source the designer's own filter rejects would generate a parameter nothing ever fills");
	}

	#endregion

	#region Methods: Tests — buttons

	[Test]
	[Description("A button is reported with the designer's caption composition — the resolved caption and the element name joined — and with the clicked event and its request.")]
	public void Project_ShouldComposeCaptionFromResolvedTextAndElementName() {
		// Arrange
		JObject bundle = Bundle(
			viewConfig: """
				[{ "type": "crt.Button", "name": "SaveButton", "caption": "$Resources.Strings.SaveButton",
					"clicked": { "request": "crt.SaveRecordRequest" } }]
				""",
			strings: """{ "SaveButton": { "en-US": "Apply", "ru-RU": "Применить" } }""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Should().HaveCount(1,
			because: "one crt.Button node produces exactly one entry");
		buttons[0].Name.Should().Be("SaveButton",
			because: "the element identifies a button by this name and the runtime tag is composed from it");
		buttons[0].Caption.Should().Be("Apply | SaveButton",
			because: "the designer stores the resolved caption and the element name together");
		buttons[0].Event.Should().Be("clicked",
			because: "the card writes only this event, and the stored tag is '<name>_clicked'");
		buttons[0].Requests.Should().Equal(["crt.SaveRecordRequest"],
			because: "the handler's request is what decides whether the button can complete the page");
	}

	[Test]
	[Description("The other shipped resource-macro form resolves too, and a requested culture is honoured.")]
	public void Project_ShouldResolveResourceStringMacroInRequestedCulture() {
		// Arrange
		JObject bundle = Bundle(
			viewConfig: """
				[{ "type": "crt.Button", "name": "BackButton", "caption": "#ResourceString(BackButton)#",
					"clicked": { "request": "crt.ClosePageRequest" } }]
				""",
			strings: """{ "BackButton": { "en-US": "Back", "de-DE": "Zurück" } }""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle, "de-DE");

		// Assert
		buttons[0].Caption.Should().Be("Zurück | BackButton",
			because: "the caption is resolved in the requested culture before the designer's composition");
	}

	[Test]
	[Description("A caption whose resource key is absent falls back to the raw text rather than reporting an empty caption.")]
	public void Project_ShouldFallBackToRawCaptionWhenResourceMissing() {
		// Arrange
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.Button", "name": "CustomButton", "caption": "$Resources.Strings.Absent",
				"clicked": { "request": "crt.SaveRecordRequest" } }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons[0].Caption.Should().Be("$Resources.Strings.Absent | CustomButton",
			because: "an unresolvable macro is reported verbatim rather than silently blanked");
	}

	[Test]
	[Description("Buttons are found however deeply they are nested in the merged view config, since the merge flattens nothing.")]
	public void Project_ShouldFindNestedButtons() {
		// Arrange
		JObject bundle = Bundle(viewConfig: """
			{ "items": [ { "items": [
				{ "type": "crt.Button", "name": "SaveButton", "caption": "Save",
					"clicked": { "request": "crt.SaveRecordRequest" } } ] } ] }
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Should().HaveCount(1,
			because: "one crt.Button node produces exactly one entry");
		buttons[0].Name.Should().Be("SaveButton",
			because: "the element identifies a button by this name and the runtime tag is composed from it");
	}

	[Test]
	[Description("A menu button contributes one entry per LEAF menu item, marked as a menu item, with the caption path carried down. None of them is a completing candidate, whatever its handler issues: the shell completes a step only from a button.")]
	public void Project_ShouldExpandMenuButtonIntoMenuItems_ThatAreNotCandidates() {
		// Arrange
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.Button", "name": "ActionsButton", "caption": "Actions", "clickMode": "menu",
				"menuItems": [
					{ "name": "ApproveItem", "caption": "Approve",
						"clicked": { "request": "crt.SaveRecordRequest" } },
					{ "name": "RejectItem", "caption": "Reject",
						"clicked": { "request": "crt.ClosePageRequest" } } ] }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Select(button => button.Name).Should().Equal(["ApproveItem", "RejectItem"],
			because: "a menu button contributes one entry per LEAF item, not one for the menu");
		buttons[0].Caption.Should().Be("Actions | Approve | ApproveItem",
			because: "the caption path walks parent to leaf, the composition the designer's card stores");
		buttons.Should().NotContain(button => button.Name == "ActionsButton",
			because: "the menu itself is not pressable in the sense that completes the page");
		buttons.Should().OnlyContain(button => button.IsMenuItem,
			because: "a caller has to tell a menu item from a button to explain why it cannot be chosen");
		buttons.Should().NotContain(button => ProcessPageFactsProjection.IsCompletingCandidate(button),
			because: "a step that relies on a menu item waits forever, even when the item saves the page");
		buttons.Should().OnlyContain(button => ProcessPageFactsProjection.IsMenuItemThatLooksCompleting(button),
			because: "both items issue a completing request, so a caller could take them for completing buttons");
	}

	[Test]
	[Description("Every named menu entry is kept as a menu item, so its name is never reported as missing from the page. Labels and dividers cannot be pressed, so they do not look like completing buttons; an entry of a custom type or of no type does.")]
	public void Project_ShouldKeepEveryNamedMenuEntry_AndTellThePressableOnes() {
		// Arrange
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.Button", "name": "ActionsButton", "caption": "Actions", "clickMode": "menu",
				"menuItems": [
					{ "type": "crt.MenuLabel", "name": "DecisionLabel", "caption": "Decision" },
					{ "type": "crt.MenuItem", "name": "ApproveItem", "caption": "Approve" },
					{ "type": "crt.MenuDivider", "name": "Divider" },
					{ "type": "usr.CustomItem", "name": "CustomItem", "caption": "Custom" },
					{ "name": "RejectItem", "caption": "Reject" } ] }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Select(button => button.Name).Should().Equal(
			["DecisionLabel", "ApproveItem", "Divider", "CustomItem", "RejectItem"],
			because: "the page does carry these names");
		buttons.Should().OnlyContain(button => button.IsMenuItem, because: "none of them is a button");
		buttons.Where(ProcessPageFactsProjection.IsMenuItemThatLooksCompleting).Select(button => button.Name)
			.Should().Equal(["ApproveItem", "CustomItem", "RejectItem"],
				because: "only the entries a user can press are worth a warning");
	}

	[Test]
	[Description("A menu item never hides a button of the same name, in either order: the button is the one that can complete the step. It issues a non-completing request here, so nothing but its being a button puts it first.")]
	[TestCase(true)]
	[TestCase(false)]
	public void Project_ShouldKeepTheButton_WhenAMenuItemHasTheSameName(bool menuFirst) {
		// Arrange
		const string menu = """
			{ "type": "crt.Button", "name": "ActionsButton", "clickMode": "menu", "menuItems": [
				{ "type": "crt.MenuItem", "name": "SaveButton", "clicked": { "request": "crt.SaveRecordRequest" } } ] }
			""";
		const string button = """
			{ "type": "crt.Button", "name": "SaveButton", "clicked": { "request": "crt.PrintRequest" } }
			""";
		JObject bundle = Bundle(viewConfig: menuFirst ? $"[{menu},{button}]" : $"[{button},{menu}]");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Should().ContainSingle(because: "a name is reported once")
			.Which.IsMenuItem.Should().BeFalse(because: "the page does have a button of this name");
	}

	[Test]
	[Description("A split button has its own click action and a menu beside it, so it contributes itself as a button and its items as menu items. A shipped page keeps 'save a new version' in such a menu, and its name must not be reported as missing from the page.")]
	[TestCase("\"clickMode\": \"default\",")]
	[TestCase("")]
	public void Project_ShouldReportASplitButtonAndItsMenuItems(string clickMode) {
		// Arrange
		JObject bundle = Bundle(viewConfig: $$"""
			[{ "type": "crt.Button", "name": "SaveButton", "caption": "Save", {{clickMode}}
				"clicked": { "request": "crt.SaveRecordRequest" },
				"menuItems": [ { "type": "crt.MenuItem", "name": "SaveNewVersionItem", "caption": "New version",
					"clicked": { "request": "crt.SaveRecordRequest" } } ] }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Where(ProcessPageFactsProjection.IsCompletingCandidate).Select(button => button.Name)
			.Should().Equal(["SaveButton"], because: "the button itself saves the page and completes the step");
		buttons.Where(ProcessPageFactsProjection.IsMenuItemThatLooksCompleting).Select(button => button.Caption)
			.Should().Equal(["Save | New version | SaveNewVersionItem"],
				because: "the item saves the page too, so a caller has to be told that it does not complete the step");
	}

	[Test]
	[Description("A nested menu carries the whole caption path down to the leaf.")]
	public void Project_ShouldCarryCaptionPathThroughNestedMenus() {
		// Arrange
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.Button", "name": "ActionsButton", "caption": "Actions", "clickMode": "menu",
				"menuItems": [ { "name": "MoreMenu", "caption": "More", "items": [
					{ "name": "ArchiveItem", "caption": "Archive",
						"clicked": { "request": "crt.ClosePageRequest" } } ] } ] }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Should().HaveCount(1,
			because: "only the leaf is addressable; the menus above it raise nothing");
		buttons[0].Caption.Should().Be("Actions | More | Archive | ArchiveItem",
			because: "every level of the menu path is kept, so a nested item stays identifiable");
	}

	[Test]
	[Description("The same button reported from two containers collapses to ONE entry. Measured on a live 8.1.3 stand: Accounts_FormPage carries ActionButtonsContainer in BOTH MainHeaderTop and ActionContainer, so Save/Cancel/Close each appear twice (7 nodes, 4 distinct). The element identifies a button by name, and the server keys its id-reuse map by name, so emitting both would write two items that collapse onto one id.")]
	public void Project_ShouldCollapseTheSameButtonReportedFromTwoContainers() {
		// Arrange — the real shape, trimmed to the two containers that carry the duplicate.
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.FlexContainer", "name": "MainHeaderTop", "items": [
				{ "type": "crt.FlexContainer", "name": "ActionButtonsContainer", "items": [
					{ "type": "crt.Button", "name": "SaveButton", "caption": "Save",
						"clicked": { "request": "crt.SaveRecordRequest" } },
					{ "type": "crt.Button", "name": "CloseButton", "caption": "Close",
						"clicked": { "request": "crt.ClosePageRequest" } } ] } ] },
			 { "type": "crt.GridContainer", "name": "ActionContainer", "items": [
				{ "type": "crt.FlexContainer", "name": "ActionButtonsContainer", "items": [
					{ "type": "crt.Button", "name": "SaveButton", "caption": "Save",
						"clicked": { "request": "crt.SaveRecordRequest" } },
					{ "type": "crt.Button", "name": "CloseButton", "caption": "Close",
						"clicked": { "request": "crt.ClosePageRequest" } } ] } ] }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Select(button => button.Name).Should().Equal(["SaveButton", "CloseButton"],
			because: "two containers carrying the same button is one button, in the order first seen");
	}

	[Test]
	[Description("A LATER, WEAKER copy must not clobber the informative one already kept — the collapse replaces only on a strictly higher rank, and keep-last would pass the keep-most-informative test by luck of ordering while dropping crt.SaveRecordRequest whenever the weak copy happens to walk second. Also pins that replacement keeps the first-seen POSITION.")]
	public void Project_ShouldKeepTheInformativeCopyWhenTheWeakerDuplicateWalksSecond() {
		// Arrange — the mirror of the keep-most-informative test: candidate copy FIRST, weak copy last,
		// with another button between them to make the kept position observable.
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.FlexContainer", "name": "Header", "items": [
				{ "type": "crt.Button", "name": "SaveButton", "caption": "Save",
					"clicked": { "request": "crt.SaveRecordRequest" } },
				{ "type": "crt.Button", "name": "CloseButton", "caption": "Close",
					"clicked": { "request": "crt.ClosePageRequest" } } ] },
			 { "type": "crt.GridContainer", "name": "Actions", "items": [
				{ "type": "crt.Button", "name": "SaveButton", "caption": "Save",
					"clicked": { "request": "crt.PrintRequest" } } ] }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Select(button => button.Name).Should().Equal(["SaveButton", "CloseButton"],
			because: "replacement never moves a button from where it was first seen");
		buttons[0].Requests.Should().Equal(["crt.SaveRecordRequest"],
			because: "a later weaker copy must not clobber the completing copy already kept");
	}

	[Test]
	[Description("When a duplicated button's copies DIFFER, the collapse keeps the most informative one, not the first: walk order is JSON property order, which means nothing, and keep-first could drop a real completing button from the candidate list entirely — the first copy carries a non-completing request while its twin carries crt.SaveRecordRequest.")]
	public void Project_ShouldPreferTheInformativeCopyWhenDuplicatesDiffer() {
		// Arrange — first occurrence is NOT a candidate (a foreign request); the second is.
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.FlexContainer", "name": "Header", "items": [
				{ "type": "crt.Button", "name": "SaveButton", "caption": "Save",
					"clicked": { "request": "crt.PrintRequest" } } ] },
			 { "type": "crt.GridContainer", "name": "Actions", "items": [
				{ "type": "crt.Button", "name": "SaveButton", "caption": "Save",
					"clicked": { "request": "crt.SaveRecordRequest" } } ] }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Should().ContainSingle(
			because: "two containers carrying the same button is one button");
		buttons[0].Requests.Should().Equal(["crt.SaveRecordRequest"],
			because: "the completing copy must win the collapse, or the button vanishes from the candidates");
	}

	[Test]
	[Description("A button with no click handler reports no requests — which still leaves it eligible, matching the designer's rule for a custom button that only runs code.")]
	public void Project_ShouldReportNoRequestsForHandlerlessButton() {
		// Arrange
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.Button", "name": "CustomButton", "caption": "Do it" }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons[0].Requests.Should().BeEmpty(
			because: "a handlerless button declares none, which the card's own rule admits");
		ProcessPageFactsProjection.IsCompletingCandidate(buttons[0]).Should().BeTrue(
			because: "a custom button that only runs code can still be chosen to complete the page");
	}

	[Test]
	[Description("A nameless button is skipped: the name is the identity the process element stores, so an entry without one could not be applied.")]
	public void Project_ShouldSkipNamelessButton() {
		// Arrange
		JObject bundle = Bundle(viewConfig: """
			[{ "type": "crt.Button", "caption": "Anonymous", "clicked": { "request": "crt.SaveRecordRequest" } }]
			""");

		// Act
		(List<ProcessPageButton> buttons, _) = ProcessPageFactsProjection.Project(bundle);

		// Assert
		buttons.Should().BeEmpty(
			because: "a node without a name cannot be stored on the element or matched at run time");
	}

	#endregion

	#region Methods: Tests — eligibility

	[TestCase("crt.SaveRecordRequest", true)]
	[TestCase("crt.ClosePageRequest", true)]
	[TestCase("crt.CancelRecordChangesRequest", true)]
	[TestCase("crt.CreateRecordRequest", false)]
	[TestCase("crt.UpdateRecordRequest", false)]
	[Description("Eligibility follows the designer's allow-list exactly: save, close and cancel-changes complete the page; any other request does not.")]
	public void IsCompletingCandidate_ShouldFollowRequestAllowList(string request, bool expected) {
		// Arrange
		ProcessPageButton button = new() { Name = "Button", Requests = [request] };

		// Act / Assert
		ProcessPageFactsProjection.IsCompletingCandidate(button).Should().Be(expected);
	}

	#endregion

}
