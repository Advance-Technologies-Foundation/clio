using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;

namespace Clio.Mcp.E2E;

/// <summary>
/// What the process-designer fixtures accept of an element's resource rows after the first save of its process. Creatio
/// builds differ in it, and one stand runs only one of them, so both answers are held here without a stand.
/// </summary>
[TestFixture]
[AllureNUnit]
[AllureFeature("process-designer stored reads")]
[Category("Unit")]
[Category("McpE2E.NoEnvironment")]
[Property("Module", "McpServer")]
public sealed class ProcessDesignerStoredReadsTests {
	private const string Caption = "BaseElements.SE1.Caption | en-US | SE1";
	private const string ActiveTemplateCaption = "BaseElements.SE1.Parameters.Body.Caption | en-US | Body";
	private const string InactiveTemplateCaption = "BaseElements.SE1.Parameters.Body.Caption | de-DE | Text";
	private const string SecondInactiveTemplateCaption = "BaseElements.SE1.Parameters.Body.Caption | fr-FR | Corps";
	private const string InactiveDisplayValue = "BaseElements.SE1.Parameters.Body.DisplayValue | de-DE | [#Text#]";

	private static readonly string[] Before =
		[Caption, ActiveTemplateCaption, InactiveTemplateCaption, SecondInactiveTemplateCaption, InactiveDisplayValue];

	private static readonly HashSet<string> ActiveCultures = new(StringComparer.Ordinal) { "en-US", "ru-RU" };

	private static IEnumerable<TestCaseData> AcceptedRows() {
		yield return new TestCaseData(arg: Before).SetArgDisplayNames("every row is kept");
		yield return new TestCaseData(arg: new[] { Caption, ActiveTemplateCaption, InactiveDisplayValue })
			.SetArgDisplayNames("the inactive cultures' template captions are dropped");
	}

	private static IEnumerable<TestCaseData> RefusedRows() {
		yield return new TestCaseData(arg: new[] { Caption, InactiveTemplateCaption, SecondInactiveTemplateCaption, InactiveDisplayValue })
			.SetArgDisplayNames("an active culture's caption is lost");
		yield return new TestCaseData(arg: new[] { Caption, ActiveTemplateCaption })
			.SetArgDisplayNames("a row that is no template caption is lost too");
		yield return new TestCaseData(arg: new[] { Caption, ActiveTemplateCaption, SecondInactiveTemplateCaption, InactiveDisplayValue })
			.SetArgDisplayNames("only some of the inactive captions are dropped");
		yield return new TestCaseData(arg: new[]
				{ Caption, ActiveTemplateCaption + "!", InactiveTemplateCaption, SecondInactiveTemplateCaption, InactiveDisplayValue })
			.SetArgDisplayNames("a value is changed");
		yield return new TestCaseData(arg: new[]
				{ Caption, ActiveTemplateCaption, InactiveTemplateCaption, SecondInactiveTemplateCaption, InactiveDisplayValue, InactiveDisplayValue })
			.SetArgDisplayNames("a row is added");
	}

	[TestCaseSource(nameof(AcceptedRows))]
	[Description("The rows after the first save are accepted when nothing changed, and when exactly the template captions of the inactive cultures are gone.")]
	[AllureName("Both answers of the platform's first save are accepted")]
	public void ExpectedRowsAfterFirstSave_ShouldAcceptTheRows_WhenThePlatformKeepsOrDropsTheInactiveCaptions(string[] after) {
		// Act
		IReadOnlyList<string> expected = ProcessDesignerStoredReads.ExpectedRowsAfterFirstSave(Before, after, ActiveCultures);

		// Assert
		after.Should().Equal(expected, because: "a Creatio build either keeps these captions or drops all of them");
	}

	[TestCaseSource(nameof(RefusedRows))]
	[Description("Any other difference in the rows after the first save is still a difference.")]
	[AllureName("Any other change of the stored rows is refused")]
	public void ExpectedRowsAfterFirstSave_ShouldRefuseTheRows_WhenAnythingElseChanged(string[] after) {
		// Act
		IReadOnlyList<string> expected = ProcessDesignerStoredReads.ExpectedRowsAfterFirstSave(Before, after, ActiveCultures);

		// Assert
		after.Should().NotEqual(expected, because: "the save may drop the inactive cultures' template captions and nothing else");
	}
}
