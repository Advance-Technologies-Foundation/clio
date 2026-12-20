using System.Text.Json;
using Clio.Command.BusinessRules;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class BusinessRuleBatchResponseTests {

	[Test]
	[Description("ENG-95270: a static-filter rule's match count and warning reach the MCP wire; plain rules keep the old shape.")]
	public void From_Should_Carry_Static_Filter_Outcome_Only_When_Present() {
		// Arrange
		BusinessRuleBatchItemResult[] items = [
			new("Filtered", true, "BusinessRule_1", null, FilterMatchCount: 4),
			new("Unverified", true, "BusinessRule_2", null, Warning: "saved without running its filter"),
			new("Plain", true, "BusinessRule_3", null)
		];

		// Act
		string json = JsonSerializer.Serialize(BusinessRuleBatchResponse.From(items));

		// Assert
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement results = document.RootElement.GetProperty("results");
		results[0].GetProperty("filterMatchCount").GetInt32().Should().Be(4, because: "the agent reads the count from the tool result");
		results[1].GetProperty("warning").GetString().Should().Contain("without running", because: "an unverified filter is flagged");
		results[2].TryGetProperty("filterMatchCount", out _).Should().BeFalse(because: "rules without a static filter keep the previous result shape");
		results[2].TryGetProperty("warning", out _).Should().BeFalse(because: "absent fields are not written as null");
	}

	[Test]
	[Description("APD-21125 (D&M rehearsal PB-23): unverified counts only the failed rules a save may have kept, and "
		+ "follows failed at the head of the answer, where a host that reads only the head of a long answer finds it.")]
	public void From_Should_Count_Unverified_Rules_Right_After_Failed() {
		// Arrange
		BusinessRuleBatchItemResult[] items = [
			new("", false, null, "rule.caption is required."),
			new("Sent", false, null, "Add-on save failed.", Unverified: true),
			new("Saved", true, "BusinessRule_1", null)
		];

		// Act
		string json = JsonSerializer.Serialize(BusinessRuleBatchResponse.From(items));

		// Assert
		json.Should().StartWith("{\"succeeded\":1,\"failed\":2,\"unverified\":1,",
			because: "the count of rules that may be on the site sits right after failed");
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement results = document.RootElement.GetProperty("results");
		results[0].TryGetProperty("unverified", out _).Should().BeFalse(
			because: "a rule refused before the save is known not saved, and the field is left out");
		results[1].GetProperty("unverified").GetBoolean().Should().BeTrue(
			because: "the rule was sent in a save that got no confirmation");
		results[2].TryGetProperty("unverified", out _).Should().BeFalse(because: "a saved rule is not unverified");
	}

	[Test]
	[Description("APD-21125: the D&M answer, one rule refused for its caption, says no rule may be on the site.")]
	public void From_Should_Answer_Zero_Unverified_When_The_Only_Rule_Was_Refused_Before_The_Save() {
		// Act
		string json = JsonSerializer.Serialize(BusinessRuleBatchResponse.From(
			[new BusinessRuleBatchItemResult("", false, null, "rule.caption is required.")]));

		// Assert
		json.Should().StartWith("{\"succeeded\":0,\"failed\":1,\"unverified\":0,",
			because: "nothing was sent to the site, so nothing can be on it");
	}
}
