namespace Clio.Tests.Command;

using System.Collections.Generic;
using Clio.Command;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageResourceRemovalTests {

	[TestCase(null)]
	[TestCase("")]
	[TestCase("  ")]
	[Description("An absent remove-resources argument parses to an empty key list, so a save removes nothing.")]
	public void TryParse_ShouldReturnNoKeys_WhenPayloadIsAbsent(string payload) {
		// Arrange: payload from the test case

		// Act
		bool parsed = PageResourceRemoval.TryParse(payload, out IReadOnlyList<string> keys);

		// Assert
		parsed.Should().BeTrue(because: "omitting the argument is valid");
		keys.Should().BeEmpty(because: "nothing was asked to be removed");
	}

	[TestCase("{\"key\": 1}")]
	[TestCase("\"UsrKey\"")]
	[TestCase("[1]")]
	[TestCase("[null]")]
	[TestCase("[\"\"]")]
	[TestCase("[\" \"]")]
	[TestCase("[\"UsrKey\"")]
	[Description("Anything but a JSON array of non-empty strings is rejected.")]
	public void TryParse_ShouldReject_WhenPayloadIsNotAnArrayOfKeys(string payload) {
		// Arrange: payload from the test case

		// Act
		bool parsed = PageResourceRemoval.TryParse(payload, out IReadOnlyList<string> keys);

		// Assert
		parsed.Should().BeFalse(because: "the payload is not a JSON array of non-empty key strings");
		keys.Should().BeEmpty(because: "a rejected payload yields no keys");
	}

	[Test]
	[Description("Keys are trimmed and deduplicated in request order.")]
	public void TryParse_ShouldTrimAndDeduplicate_WhenKeysRepeat() {
		// Arrange
		const string payload = "[\" UsrA \", \"UsrB\", \"UsrA\"]";

		// Act
		bool parsed = PageResourceRemoval.TryParse(payload, out IReadOnlyList<string> keys);

		// Assert
		parsed.Should().BeTrue(because: "the payload is a valid array of keys");
		keys.Should().Equal(["UsrA", "UsrB"], because: "a repeated key is removed once");
	}

	[Test]
	[Description("Apply removes every entry with a requested name, keeps the others, and reports keys it did not find.")]
	public void Apply_ShouldRemoveNamedEntries_AndReportMissingKeys() {
		// Arrange
		JArray strings = JArray.Parse("""
			[{"name": "UsrA", "values": []}, {"name": "UsrB", "values": []}, {"values": []}, {"name": "UsrA", "values": []}]
			""");

		// Act
		PageResourceRemovalResult result = PageResourceRemoval.Apply(strings, ["UsrA", "UsrMissing"]);

		// Assert
		result.Removed.Should().Equal(["UsrA"], because: "UsrA is registered, even twice");
		result.NotFound.Should().Equal(["UsrMissing"], because: "UsrMissing is not registered on the schema");
		result.LocalizableStrings.Should().HaveCount(2, because: "UsrB and the nameless entry are kept");
		strings.Should().HaveCount(4, because: "the input array is not modified");
	}

	[Test]
	[Description("Apply on a schema without localizableStrings removes nothing and reports every key as not found.")]
	public void Apply_ShouldReportAllMissing_WhenSchemaHasNoStrings() {
		// Arrange
		string[] keys = ["UsrA"];

		// Act
		PageResourceRemovalResult result = PageResourceRemoval.Apply(null, keys);

		// Assert
		result.Removed.Should().BeEmpty(because: "there was nothing to remove");
		result.NotFound.Should().Equal(["UsrA"], because: "the key is not registered");
		result.LocalizableStrings.Should().BeEmpty(because: "the schema has no entries");
	}

	[Test]
	[Description("FindConflicts names both a key the body references and a key also passed in resources.")]
	public void FindConflicts_ShouldNameBothReasons_WhenBothApply() {
		// Arrange
		string[] keys = ["UsrInBody", "UsrInResources", "UsrFree"];
		HashSet<string> bodyKeys = ["UsrInBody"];
		Dictionary<string, string> resources = new() { ["UsrInResources"] = "Caption" };

		// Act
		string error = PageResourceRemoval.FindConflicts(keys, bodyKeys, resources);

		// Assert
		error.Should().Contain("UsrInBody", because: "the body still references it")
			.And.Contain("UsrInResources", because: "resources also passes it")
			.And.NotContain("UsrFree", because: "a key with no conflict is not named");
	}

	[Test]
	[Description("FindConflicts returns null when no key is referenced or re-added.")]
	public void FindConflicts_ShouldReturnNull_WhenNoKeyConflicts() {
		// Arrange
		string[] keys = ["UsrFree"];

		// Act
		string error = PageResourceRemoval.FindConflicts(keys, new HashSet<string>(), null);

		// Assert
		error.Should().BeNull(because: "the key can be removed safely");
	}
}
