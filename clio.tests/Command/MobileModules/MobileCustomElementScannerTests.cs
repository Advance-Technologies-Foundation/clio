using System.Linq;
using Clio.Command.MobileModules;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class MobileCustomElementScannerTests {

	[TestCase("""{"viewConfigDiff":[{"operation":"insert","values":{"type":"usr.A"}}]}""", "viewConfigDiff[0].values")]
	[TestCase("""{"viewConfigDiff":[{"operation":"insert","type":"usr.A"}]}""", "viewConfigDiff[0]")]
	[TestCase("""{"viewConfigDiff":[{},{"values":{"type":"crt.Column","items":[{"type":"crt.Label"},{"type":"usr.A"}]}}]}""",
		"viewConfigDiff[1].values.items[1]")]
	[TestCase("""{"viewConfigDiff":[{"values":{"type":"crt.List","itemLayout":{"body":{"type":"usr.A"}}}}]}""",
		"viewConfigDiff[0].values.itemLayout.body")]
	[TestCase("""{"viewConfig":{"type":"crt.Screen","items":[{"type":"usr.A"}]}}""", "viewConfig.items[0]")]
	[Description("Finds a custom element at any depth of the view sections and says where it is.")]
	public void Find_ShouldReturnThePath_WhenElementIsCustom(string body, string expectedPath) {
		// Act
		MobileCustomElement element = MobileCustomElementScanner.Find(body).Single();

		// Assert
		element.Type.Should().Be("usr.A", because: "that is the custom type in the body");
		element.Path.Should().Be(expectedPath, because: "the path leads the caller to the element");
	}

	[TestCase("""{"modelConfigDiff":[{"values":{"type":"usr.Source"}}],"viewModelConfigDiff":[{"values":{"type":"usr.X"}}]}""")]
	[TestCase("""{"viewConfigDiff":[{"values":{"type":"crt.Label","caption":"usr.A"}}]}""")]
	[TestCase("""{"viewConfigDiff":[{"values":{"type":{"name":"usr.A"}}}]}""")]
	[TestCase("[]")]
	[TestCase("{")]
	[TestCase("")]
	[TestCase(null)]
	[Description("A type outside the view sections, another property and an unreadable body are no custom elements.")]
	public void Find_ShouldReturnNothing_WhenNoCustomElement(string body) {
		// Act
		int count = MobileCustomElementScanner.Find(body).Count;

		// Assert
		count.Should().Be(0, because: "the body places no custom element on the page");
	}
}
