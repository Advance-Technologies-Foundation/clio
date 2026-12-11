using System;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// create-app publishes its name length as numbers a host can check, and those numbers are the ones clio enforces.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class CreateAppNameLengthContractTests {

	private static ToolContractValidator NameLengthValidator() =>
		new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([ApplicationCreateTool.ApplicationCreateToolName], "full"))
			.Tools!.Single().InputSchema.Validators!
			.Single(validator => validator.Name == "length");

	[Test]
	[Description("The create-app contract states the name length as structured min-length and max-length on the name field.")]
	public void CreateApp_Contract_Should_State_The_Name_Length_As_Numbers() {
		// Act
		ToolContractValidator validator = NameLengthValidator();

		// Assert
		validator.Field.Should().Be("name", because: "the bound applies to the application name");
		validator.Code.Should().Be(ToolContractCatalog.InvalidNameLengthCode,
			because: "a host that refuses the call itself should report the same code each time");
		validator.MinLength.Should().Be(3, because: "Creatio refuses a shorter application name");
		validator.MaxLength.Should().Be(100, because: "Creatio refuses a longer application name");
		JsonSerializer.Serialize(validator).Should().Contain("\"min-length\":3").And.Contain("\"max-length\":100",
			because: "a host reads the wire names, not the C# properties");
	}

	[Test]
	[Description("A trimmed name exactly at either published bound is accepted, so the bounds are not stricter than clio.")]
	public void Names_At_The_Published_Bounds_Should_Be_Accepted() {
		// Arrange
		ToolContractValidator validator = NameLengthValidator();

		// Act
		Action shortest = () => ApplicationCreateService.EnsureNameLength("  " + new string('a', validator.MinLength!.Value) + "  ");
		Action longest = () => ApplicationCreateService.EnsureNameLength("  " + new string('a', validator.MaxLength!.Value) + "  ");

		// Assert
		shortest.Should().NotThrow(because: "a name of exactly min-length, white space trimmed, is one clio sends");
		longest.Should().NotThrow(because: "a name of exactly max-length, white space trimmed, is one clio sends");
	}

	[Test]
	[Description("A trimmed name one character past either published bound is refused, so the bounds are not looser than clio.")]
	public void Names_Past_The_Published_Bounds_Should_Be_Refused() {
		// Arrange
		ToolContractValidator validator = NameLengthValidator();

		// Act
		Action tooShort = () => ApplicationCreateService.EnsureNameLength(new string('a', validator.MinLength!.Value - 1));
		Action tooLong = () => ApplicationCreateService.EnsureNameLength(new string('a', validator.MaxLength!.Value + 1));

		// Assert
		tooShort.Should().Throw<ArgumentException>(because: "clio refuses a name shorter than min-length");
		tooLong.Should().Throw<ArgumentException>(because: "clio refuses a name longer than max-length");
	}

	[Test]
	[Description("Validators without a length bound do not grow by two null fields, so contracts near the inline budget stay where they were.")]
	public void Validators_Without_A_Bound_Should_Not_Serialize_Length_Fields() {
		// Arrange
		ToolContractValidator validator = new("enum", "unknown-event-name", "event_name");

		// Act
		string json = JsonSerializer.Serialize(validator);

		// Assert
		json.Should().NotContain("length", because: "an unbounded validator carries no length fields");
	}
}
