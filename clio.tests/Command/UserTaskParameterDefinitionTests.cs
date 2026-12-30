using System;
using System.Collections.Generic;
using Clio.Command;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class UserTaskParameterDefinitionTests {

	[Test]
	[Description("Parses the text form with either separator, spaces around the parts, keys in any case, and an equals sign inside a value.")]
	public void Parse_ShouldReadSettings_WhenTextIsValid() {
		// Arrange
		const string text = " Code = Amount ; TITLE=a=b;type:Money;;lookup=";

		// Act
		UserTaskParameterDefinition definition = UserTaskParameterDefinition.Parse(text);

		// Assert
		definition.Values.Should().BeEquivalentTo(
			new Dictionary<string, string> { ["Code"] = "Amount", ["TITLE"] = "a=b", ["type"] = "Money", ["lookup"] = "" },
			because: "only the first separator of a pair splits it");
		definition.Values["code"].Should().Be("Amount", because: "keys are compared without case");
		definition.Label.Should().Be(text, because: "a message about a text definition quotes what the caller typed");
	}

	[TestCase(null, "cannot be empty")]
	[TestCase("  ", "cannot be empty")]
	[TestCase("code=A;title", "<key>=<value>")]
	[TestCase("=A", "<key>=<value>")]
	[TestCase("code=A; =B", "<key>=<value>")]
	[Description("Refuses text that is empty or has a part without a key.")]
	public void Parse_ShouldThrow_WhenTextIsMalformed(string text, string expected) {
		// Act
		Action act = () => UserTaskParameterDefinition.Parse(text);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a dropped setting would create another parameter than requested")
			.Which.Message.Should().Contain(expected, because: "the caller has to see the expected form");
	}

	[Test]
	[Description("Keeps typed values unchanged, leaves out the ones without a value, and is named by its code.")]
	public void FromSettings_ShouldKeepValuesUnparsed_WhenTheyContainSeparators() {
		// Act
		UserTaskParameterDefinition definition = UserTaskParameterDefinition.FromSettings(
			("code", "Amount"), ("title", " Sum; net = gross - tax: total "), ("lookup", null), ("direction", " "));

		// Assert
		definition.Values.Should().BeEquivalentTo(
			new Dictionary<string, string> { ["code"] = "Amount", ["title"] = " Sum; net = gross - tax: total " },
			because: "typed values are not text to parse, and an absent setting must take its default");
		definition.Values["CODE"].Should().Be("Amount", because: "keys are compared without case, as in the text form");
		definition.Label.Should().Be("Amount", because: "a message names the parameter by its code");
	}

	[Test]
	[Description("Has a readable name for messages when the code is missing.")]
	public void FromSettings_ShouldHaveLabel_WhenCodeIsMissing() {
		// Act
		UserTaskParameterDefinition definition = UserTaskParameterDefinition.FromSettings(("title", "Amount"));

		// Assert
		definition.Label.Should().Be("(no code)", because: "the message about the missing code still has to name something");
	}
}
