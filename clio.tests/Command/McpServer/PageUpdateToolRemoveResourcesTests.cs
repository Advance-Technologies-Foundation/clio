using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// ENG-108459: the <c>update-page</c> MCP argument <c>remove-resources</c> must bind on the wire and reach the
/// command, or the guarded removal of resource registrations is silently skipped.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageUpdateToolRemoveResourcesTests {

	[Test]
	[Description("remove-resources reaches PageUpdateOptions.RemoveResources unchanged, next to the checksum that guards it.")]
	public void BuildOptions_ShouldMapRemoveResources_WhenTheCallerSuppliesThem() {
		// Arrange
		PageUpdateArgs args = new(SchemaName: "Usr_FormPage", Body: "body") {
			EnvironmentName = "dev",
			Checksum = "4f3374af",
			RemoveResources = "[\"UsrAddedButton_caption\"]"
		};

		// Act
		PageUpdateOptions options = PageUpdateTool.BuildOptions(args);

		// Assert
		options.RemoveResources.Should().Be("[\"UsrAddedButton_caption\"]",
			because: "the command parses and applies the removal from this option");
		options.ExpectedChecksum.Should().Be("4f3374af",
			because: "the removal is guarded by the caller's checksum");
	}

	[Test]
	[Description("Omitting remove-resources leaves the option null, so an ordinary save removes nothing (AC3).")]
	public void BuildOptions_ShouldLeaveRemoveResourcesNull_WhenTheCallerOmitsThem() {
		// Arrange
		PageUpdateArgs args = new(SchemaName: "Usr_FormPage", Body: "body") { EnvironmentName = "dev" };

		// Act
		PageUpdateOptions options = PageUpdateTool.BuildOptions(args);

		// Assert
		options.RemoveResources.Should().BeNull(because: "a save without the argument must not remove anything");
	}

	[Test]
	[Description("The argument is exposed on the wire as \"remove-resources\" and is optional.")]
	public void PageUpdateArgs_ShouldExposeRemoveResourcesAsOptionalKebabCase_WhenInspected() {
		// Arrange
		PropertyInfo property = typeof(PageUpdateArgs).GetProperty(nameof(PageUpdateArgs.RemoveResources))!;
		ParameterInfo parameter = typeof(PageUpdateArgs).GetConstructors().Single()
			.GetParameters().Single(p => p.Name == nameof(PageUpdateArgs.RemoveResources));

		// Act
		string jsonName = property.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>().Single().Name;

		// Assert
		jsonName.Should().Be("remove-resources", because: "the MCP contract binds the argument by its wire name");
		parameter.HasDefaultValue.Should().BeTrue(
			because: "a parameter without a default is marked required, which would break every existing caller");
	}
}
