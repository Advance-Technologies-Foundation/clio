namespace Clio.Tests.Command;

using System;
using Clio.Command;
using FluentAssertions;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ReplacingSchemaUIdTests {

	private const string Package = "7d535b7f-d6d1-43bc-bba1-1290f4f4be0f";
	private const string Page = "ClioMcp_BlankPageToSave";

	[Test]
	[Description("The same design package and page name always give the same replacing-schema UId, in every process.")]
	public void For_Should_BeStable_When_CalledTwiceWithTheSameInput() {
		// Arrange / Act
		string first = ReplacingSchemaUId.For(Package, Page);
		string second = ReplacingSchemaUId.For(Package, Page);

		// Assert
		first.Should().Be(second, because: "two concurrent first saves must name one schema (issue #2038)");
		Guid.TryParse(first, out _).Should().BeTrue(because: "Creatio stores the value as a Guid");
	}

	[Test]
	[Description("Case and Guid spelling do not change the UId: Creatio compares schema names and UIds case-insensitively.")]
	public void For_Should_IgnoreCaseAndGuidFormat_When_InputsNameTheSamePackageAndPage() {
		// Arrange
		string canonical = ReplacingSchemaUId.For(Package, Page);

		// Act
		string upperPackageInBraces = ReplacingSchemaUId.For("{" + Package.ToUpperInvariant() + "}", Page);
		string otherNameCase = ReplacingSchemaUId.For(Package, Page.ToUpperInvariant());

		// Assert
		upperPackageInBraces.Should().Be(canonical, because: "one package written two ways is still one package");
		otherNameCase.Should().Be(canonical, because: "one page name written in two cases is still one page");
	}

	[Test]
	[Description("Another package or another page gives another UId, so replacing schemas never collide across packages or pages.")]
	public void For_Should_Differ_When_PackageOrPageDiffers() {
		// Arrange
		string baseline = ReplacingSchemaUId.For(Package, Page);

		// Act
		string otherPackage = ReplacingSchemaUId.For("61f9d463-3489-4d4d-b93d-81aacd0960b3", Page);
		string otherPage = ReplacingSchemaUId.For(Package, Page + "2");

		// Assert
		otherPackage.Should().NotBe(baseline, because: "the unique index is per package, and so is the UId");
		otherPage.Should().NotBe(baseline, because: "every page of a package needs its own replacing schema");
	}

	[Test]
	[Description("The UId carries the RFC 9562 version 8 and variant bits of a name-based UUID.")]
	public void For_Should_SetVersion8AndRfcVariant() {
		// Act
		string uId = ReplacingSchemaUId.For(Package, Page);

		// Assert
		uId[14].Should().Be('8', because: "the version nibble marks a custom (SHA-256) name-based UUID");
		"89ab".Should().Contain(uId[19].ToString(), because: "the variant bits are 10xx");
	}

	[Test]
	[Description("A missing package or page name is a programming error, not a value to hash.")]
	public void For_Should_Throw_When_AnInputIsBlank() {
		// Act
		Action noPackage = () => ReplacingSchemaUId.For(" ", Page);
		Action noPage = () => ReplacingSchemaUId.For(Package, null);

		// Assert
		noPackage.Should().Throw<ArgumentException>(because: "a UId of no package would collide across packages");
		noPage.Should().Throw<ArgumentException>(because: "a UId of no page would collide across pages");
	}
}
