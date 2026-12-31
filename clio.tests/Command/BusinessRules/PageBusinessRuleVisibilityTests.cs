using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command.BusinessRules;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.BusinessRules;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageBusinessRuleVisibilityTests {

	private static JsonNode View(string visible) => JsonNode.Parse(
		"[{\"name\":\"Main\",\"type\":\"crt.FlexContainer\",\"items\":[{\"name\":\"DetailReason\",\"type\":\"crt.ComboBox\""
		+ visible + "}]}]")!;

	private static BusinessRule Rule(BusinessRuleAction action, bool? enabled = null) =>
		new("Detail reason", new BusinessRuleConditionGroup("AND", [
			new BusinessRuleCondition(new BusinessRuleExpression("AttributeValue", path: "PageParameters.Reason"), "equal",
				new BusinessRuleExpression("Const", value: JsonSerializer.SerializeToElement("Lost")))
		]), [action]) { Enabled = enabled };

	private static BusinessRuleAction Show(params string[] items) => new ShowElementBusinessRuleAction(items.ToList());
	private static BusinessRuleAction Hide(params string[] items) => new HideElementBusinessRuleAction(items.ToList());

	[TestCase("", TestName = "visible is not set")]
	[TestCase(",\"visible\":true", TestName = "visible is true")]
	[Description("Warns that a show-element rule changes nothing when the page shows the nested element anyway.")]
	public void Analyze_WhenElementIsVisibleAnyway_ReturnsWarning(string visible) {
		// Arrange
		BusinessRule rule = Rule(Show("DetailReason"));

		// Act
		IReadOnlyList<IReadOnlyList<string>> warnings = PageBusinessRuleVisibility.Analyze(View(visible), [], [rule]);

		// Assert
		warnings.Should().ContainSingle(because: "one rule was analyzed")
			.Which.Should().ContainSingle(because: "the element is also visible when the condition is false")
			.Which.Should().Contain("already-visible").And.Contain("'DetailReason'").And.Contain("hide-element",
				because: "the warning names its rule id, the element and the rule to write instead");
	}

	[TestCase(",\"visible\":false", TestName = "hidden by the page")]
	[TestCase(",\"visible\":\"$IsReasonVisible\"", TestName = "visibility bound to an attribute")]
	[Description("Does not warn when the page itself can hide the element.")]
	public void Analyze_WhenPageCanHideElement_ReturnsNoWarning(string visible) {
		// Arrange & Act
		IReadOnlyList<IReadOnlyList<string>> warnings =
			PageBusinessRuleVisibility.Analyze(View(visible), [], [Rule(Show("DetailReason"))]);

		// Assert
		warnings[0].Should().BeEmpty(because: "the rule can change what the user sees");
	}

	[TestCase(true, TestName = "hide rule is stored")]
	[TestCase(false, TestName = "hide rule is in the batch")]
	[Description("Does not warn when another enabled rule of the page hides the element.")]
	public void Analyze_WhenAnotherRuleHidesElement_ReturnsNoWarning(bool stored) {
		// Arrange
		BusinessRule hide = Rule(Hide("DetailReason"));
		BusinessRule show = Rule(Show("DetailReason"));

		// Act
		IReadOnlyList<IReadOnlyList<string>> warnings = stored
			? PageBusinessRuleVisibility.Analyze(View(""), [hide], [show])
			: PageBusinessRuleVisibility.Analyze(View(""), [], [show, hide]);

		// Assert
		warnings.Should().OnlyContain(item => item.Count == 0, because: "together the two rules can change the page");
	}

	[Test]
	[Description("Compares with the new version of an updated rule: turning the only hide rule into a show rule leaves nothing that hides the element.")]
	public void Analyze_WhenHideRuleIsUpdatedToShowRule_ReturnsWarning() {
		// Arrange
		BusinessRule stored = Rule(Hide("DetailReason")) with { Name = "Rule_Detail" };
		BusinessRule updated = Rule(Show("DetailReason")) with { Name = "Rule_Detail" };

		// Act
		IReadOnlyList<IReadOnlyList<string>> warnings =
			PageBusinessRuleVisibility.Analyze(View(""), [stored], [updated]);

		// Assert
		warnings[0].Should().ContainSingle(because: "the stored hide action is gone after the update");
	}

	[Test]
	[Description("Keeps the stored enabled value of an updated rule that omits it: a disabled show rule gets no warning.")]
	public void Analyze_WhenUpdatedRuleStaysDisabled_ReturnsNoWarning() {
		// Arrange
		BusinessRule stored = Rule(Show("DetailReason"), enabled: false) with { Name = "Rule_Detail" };
		BusinessRule updated = Rule(Show("DetailReason")) with { Name = "Rule_Detail" };

		// Act
		IReadOnlyList<IReadOnlyList<string>> warnings =
			PageBusinessRuleVisibility.Analyze(View(""), [stored], [updated]);

		// Assert
		warnings[0].Should().BeEmpty(because: "the update omits enabled, so the rule stays disabled");
	}

	[Test]
	[Description("Ignores a disabled hide rule, because it never runs, and does not warn about a disabled show rule.")]
	public void Analyze_WhenRulesAreDisabled_IgnoresThem() {
		// Arrange & Act
		IReadOnlyList<IReadOnlyList<string>> warnings = PageBusinessRuleVisibility.Analyze(View(""),
			[Rule(Hide("DetailReason"), enabled: false)],
			[Rule(Show("DetailReason")), Rule(Show("DetailReason"), enabled: false), null]);

		// Assert
		warnings.Select(item => item.Count).Should().Equal([1, 0, 0],
			because: "the disabled hide rule never hides the element, and a disabled or failed rule gets no warning");
	}
}
