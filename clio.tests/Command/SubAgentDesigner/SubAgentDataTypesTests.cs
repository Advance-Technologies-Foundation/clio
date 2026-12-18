using System;
using Clio.Command.SubAgentDesigner;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.SubAgentDesigner;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SubAgentDataTypesTests {

	[TestCase("MaxSizeText", true, "c0f04627-4620-4bc0-84e5-9419dc8516b1")]
	[TestCase("unlimited text", true, "c0f04627-4620-4bc0-84e5-9419dc8516b1")]
	[TestCase("Text (500)", false, "5ca35f10-a101-4c67-a96a-383da6afacfc")]
	[TestCase("Currency", false, "969093e2-2b4e-463b-883a-3d3b8c61f0cd")]
	[TestCase("Collection", true, "651ec16f-d140-46db-b9e2-825c985a8ac2")]
	[TestCase("Text (500 characters)", false, "5ca35f10-a101-4c67-a96a-383da6afacfc")]
	[TestCase("Unlimited length text", true, "c0f04627-4620-4bc0-84e5-9419dc8516b1")]
	[TestCase("6b6b74e2-820d-490e-a017-2b73d4ccf2b0", false, "6b6b74e2-820d-490e-a017-2b73d4ccf2b0")]
	[Description("A page type resolves by name, alias, the caption the page shows or UId, ignoring case.")]
	public void Resolve_Should_Accept_Page_Types(string value, bool isInput, string expected) {
		// Act
		Guid? type = SubAgentDataTypes.Resolve(value, isInput, out string error);

		// Assert
		type.Should().Be(Guid.Parse(expected), because: "the page offers this type");
		error.Should().BeNull(because: "nothing is refused");
	}

	[TestCase("Text", true, "ambiguous")]
	[TestCase("CompositeObjectList", false, "an output cannot be a collection")]
	[TestCase("8b3f29bb-ea14-4ce5-a5c5-293a929b6ba2", true, "not one the Sub-agent page offers")]
	[TestCase("Lookup", true, "not one the Sub-agent page offers")]
	[Description("Bare Text, a collection output, the short Text UId and any type the page does not offer are refused with the allowed list.")]
	public void Resolve_Should_Refuse_Types_The_Page_Does_Not_Offer(string value, bool isInput, string reason) {
		// Act
		Guid? type = SubAgentDataTypes.Resolve(value, isInput, out string error);

		// Assert
		type.Should().BeNull(because: "the type is refused");
		error.Should().Contain(reason, because: "the refusal says why").And.Contain("Allowed:", because: "it lists the types");
	}

	[Test]
	[Description("A stored type is reported by its page name, Text by name, an unknown UId as itself.")]
	public void NameOf_Should_Name_Stored_Types() {
		// Assert
		SubAgentDataTypes.NameOf("8B3F29BB-EA14-4CE5-A5C5-293A929B6BA2").Should().Be("Text", because: "product Sub-agents use Text");
		SubAgentDataTypes.NameOf("5ca35f10-a101-4c67-a96a-383da6afacfc").Should().Be("LongText", because: "a page type has a name");
		SubAgentDataTypes.NameOf("00000000-0000-0000-0000-000000000001").Should().Be("00000000-0000-0000-0000-000000000001",
			because: "an unknown type is reported as stored");
	}
}
