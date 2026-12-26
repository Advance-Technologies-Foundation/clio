using System;
using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>
/// The region arithmetic of <see cref="BundledProcessBuilderSource"/>, over synthetic source, so a drift test
/// that fails on the real archive is known to be about the archive and not about this reader.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public class BundledProcessBuilderSourceTests {

	[Test]
	[Description("A contract class that nests a region of its own still yields the members after that nested region: the class region ends at the #endregion that balances it, not the first one.")]
	public void DataMemberNames_ShouldReadPastANestedRegion_WhenTheClassNestsOne() {
		// Arrange
		string source = string.Join("\n",
			"#region Class: ProbeDescriptor",
			"[DataMember(Name = \"first\")]",
			"#region Properties",
			"[DataMember(Name = \"nested\")]",
			"#endregion",
			"[DataMember(Name = \"last\")]",
			"#endregion",
			"#region Class: LaterDescriptor",
			"[DataMember(Name = \"later\")]",
			"#endregion",
			"");

		// Act
		IReadOnlyList<string> members = BundledProcessBuilderSource.DataMemberNames(source, "ProbeDescriptor");

		// Assert
		members.Should().Equal(["first", "nested", "last"],
			because: "a window cut at the nested #endregion would drop 'last' and a drift test would blame the shape, "
				+ "while a window run past the class's own #endregion would take 'later' from the next type");
	}

	[Test]
	[Description("A contract class whose region never balances answers no members rather than widening to the rest of the source, nested region or not.")]
	public void DataMemberNames_ShouldReturnNothing_WhenTheClassRegionNeverBalances() {
		// Arrange
		string source = string.Join("\n",
			"#region Class: ProbeDescriptor",
			"[DataMember(Name = \"first\")]",
			"#region Properties",
			"#endregion",
			"[DataMember(Name = \"fromAnotherType\")]",
			"");

		// Act
		IReadOnlyList<string> members = BundledProcessBuilderSource.DataMemberNames(source, "ProbeDescriptor");

		// Assert
		members.Should().BeEmpty(
			because: "taking the rest of the source as the window would let a member of any later type satisfy a probe");
	}

	[Test]
	[Description("The element type tokens are the constants of the ElementTypes class alone, whichever line ending the source uses: a constant of the next class is not a type, and a source without the class yields none.")]
	[TestCase("\n")]
	[TestCase("\r\n")]
	public void ElementTypeTokens_ShouldReadOnlyTheElementTypesClass(string newLine) {
		// Arrange
		string source = string.Join(newLine,
			"\t\tinternal static class ElementTypes",
			"\t\t{",
			"\t\t\tpublic const string First = \"first\";",
			"\t\t\t/// <summary>Remarks between constants.</summary>",
			"\t\t\tpublic const string Second = \"second\";",
			"\t\t}",
			"\t\tinternal static class Other",
			"\t\t{",
			"\t\t\tpublic const string Third = \"third\";",
			"\t\t}");

		// Act
		IReadOnlyList<string> tokens = BundledProcessBuilderSource.ElementTypeTokens(source);
		IReadOnlyList<string> withoutTheClass = BundledProcessBuilderSource.ElementTypeTokens("no such class");

		// Assert
		tokens.Should().Equal(["first", "second"],
			because: "a constant of a later class would make the vocabulary check demand an arm for a word that is no type");
		withoutTheClass.Should().BeEmpty(
			because: "the caller asserts on known tokens, so a moved class shows up there as a missing vocabulary");
	}

	[Test]
	[Description("A constant declared in a form the reader does not read is an error, not a shorter list: a type left out in silence would never be checked.")]
	[TestCase("internal const string Second = \"second\";")]
	[TestCase("public const string Second =\n\t\t\t\t\"second\";")]
	public void ElementTypeTokens_ShouldThrow_WhenAConstantCannotBeRead(string declaration) {
		// Arrange
		string source = "\t\tinternal static class ElementTypes\n\t\t{\n\t\t\tpublic const string First = \"first\";\n\t\t\t"
			+ declaration + "\n\t\t}\n";

		// Act
		Action act = () => BundledProcessBuilderSource.ElementTypeTokens(source);

		// Assert
		act.Should().Throw<InvalidOperationException>(
			because: "two constants are declared and one was read, so the vocabulary is incomplete");
	}
}
