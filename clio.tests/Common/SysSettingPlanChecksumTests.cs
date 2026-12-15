using Clio.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>ENG-108501: the plan-checksum that binds the confirmed delete to the preview the user agreed to.</summary>
[TestFixture]
[Property("Module", "Common")]
[Category("Unit")]
public sealed class SysSettingPlanChecksumTests {

	[Test]
	[Description("The checksum is sha256: followed by 64 lowercase hex digits.")]
	public void Compute_ShouldReturnPrefixedLowercaseHex_WhenCalled() {
		// Arrange
		const string url = "https://example.creatio.com";

		// Act
		string checksum = SysSettingPlanChecksum.Compute(url, "id", "UsrA");

		// Assert
		checksum.Should().MatchRegex("^sha256:[0-9a-f]{64}$",
			because: "the format is stable so an agent can pass it back unchanged");
	}

	[Test]
	[Description("The same facts give the same checksum, and the URL is compared ignoring case and a trailing slash.")]
	public void Compute_ShouldBeStable_WhenTheFactsAreTheSame() {
		// Arrange
		string first = SysSettingPlanChecksum.Compute("https://Example.creatio.com/", "id", "UsrA", "Text");

		// Act
		string second = SysSettingPlanChecksum.Compute("https://example.creatio.com", "id", "UsrA", "Text");

		// Assert
		second.Should().Be(first, because: "the same plan on the same environment must confirm");
	}

	[TestCase("https://other.creatio.com", "id", "UsrA", "Text")]
	[TestCase("https://example.creatio.com", "id2", "UsrA", "Text")]
	[TestCase("https://example.creatio.com", "id", "UsrB", "Text")]
	[TestCase("https://example.creatio.com", "id", "UsrA", "Integer")]
	[Description("A different environment or any different fact gives a different checksum.")]
	public void Compute_ShouldDiffer_WhenAnyFactDiffers(string url, string id, string code, string type) {
		// Arrange
		string baseline = SysSettingPlanChecksum.Compute("https://example.creatio.com", "id", "UsrA", "Text");

		// Act
		string changed = SysSettingPlanChecksum.Compute(url, id, code, type);

		// Assert
		changed.Should().NotBe(baseline,
			because: "a preview of another environment or another plan must not confirm this delete");
	}

	[Test]
	[Description("Parts are separated, so moving a character from one part to the next changes the checksum.")]
	public void Compute_ShouldDiffer_WhenPartsAreSplitDifferently() {
		// Arrange
		string joined = SysSettingPlanChecksum.Compute("https://example.creatio.com", "ab", "c");

		// Act
		string split = SysSettingPlanChecksum.Compute("https://example.creatio.com", "a", "bc");

		// Assert
		split.Should().NotBe(joined, because: "two different plans must not share a checksum");
	}
}
