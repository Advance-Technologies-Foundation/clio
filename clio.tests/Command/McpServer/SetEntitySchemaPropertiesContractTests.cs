using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Holds the get-tool-contract envelope of set-entity-schema-properties equal to the rule the command enforces:
/// at least one settable schema property must be supplied, or the call is refused before any site call.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class SetEntitySchemaPropertiesContractTests {

	private const string ToolName = SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName;
	private static readonly string[] TargetNames = ["environment-name", "package-name", "schema-name"];

	[Test]
	[Category("Unit")]
	[Description("get-tool-contract states the at-least-one-property rule of set-entity-schema-properties as an any-of with one group per settable property, so a caller or gateway reading the contract knows a target-only call is refused.")]
	public void Contract_Should_StateAtLeastOneSettableProperty_AsAnyOf() {
		// Arrange
		McpToolInvokerRegistry registry = EmittedSchemaProbe.BuildProductionRegistry();

		// Act
		ToolContractDefinition contract = ToolContractCatalog.GetContracts([ToolName], registry).Tools!.Single();

		// Assert
		contract.InputSchema.AnyOf.Should().NotBeNull(
			because: "a call naming only the target schema is refused with NoPropertyToSetError, and the contract must say so");
		contract.InputSchema.AnyOf!.Should().OnlyContain(group => group.Count == 1,
			because: "any one settable property is enough, so each group holds exactly one name");
		contract.InputSchema.AnyOf.Select(group => group.Single()).Should().BeEquivalentTo(
			["primary-display-column", "primary-color-column", "title-localizations", "is-db-view", "use-live-editing"],
			because: "these are the MCP arguments HasAnyPropertyToSet counts");
		contract.InputSchema.Required.Should().BeEquivalentTo(TargetNames,
			because: "the settable properties stay individually optional; only the target is required");
	}

	[Test]
	[Category("Unit")]
	[Description("Each name in the any-of, sent alone, satisfies the command's HasAnyPropertyToSet, and every other advertised non-target argument sent alone does not, so the contract group and the enforced rule cannot drift apart.")]
	public void AnyOfGroup_Should_MatchTheEnforcedRule_ForEveryAdvertisedArgument() {
		// Arrange
		McpToolInvokerRegistry registry = EmittedSchemaProbe.BuildProductionRegistry();
		ToolContractDefinition contract = ToolContractCatalog.GetContracts([ToolName], registry).Tools!.Single();
		HashSet<string> anyOfNames = [.. (contract.InputSchema.AnyOf ?? []).SelectMany(group => group)];
		using JsonDocument emitted = EmittedSchemaProbe.EmittedInputSchema(ToolName);
		JsonElement argsSchema = EmittedSchemaProbe.EffectiveArgumentSchema(emitted.RootElement);
		string[] advertised = [.. argsSchema.GetProperty("properties").EnumerateObject()
			.Select(property => property.Name)
			.Where(name => !TargetNames.Contains(name))];

		// Act
		Dictionary<string, bool> satisfiesRule = advertised.ToDictionary(
			name => name,
			name => CaptureOptions(name, argsSchema)?.HasAnyPropertyToSet ?? false);

		// Assert
		advertised.Should().NotBeEmpty(because: "the tool advertises settable properties to check");
		satisfiesRule.Where(pair => pair.Value).Select(pair => pair.Key).Should().BeEquivalentTo(anyOfNames,
			because: "the any-of must name exactly the arguments that, sent alone, let the command proceed");
		CaptureOptions(null, argsSchema)!.HasAnyPropertyToSet.Should().BeFalse(
			because: "a target-only call is the one the any-of exists to rule out");
	}

	[Test]
	[Category("Unit")]
	[Description("An at-least-one-of rule is refused, not merged, for a tool whose contract already has an any-of (the connection alternative), because one any-of list is one disjunction and cannot state both rules.")]
	public void WithAtLeastOneOf_Should_Throw_WhenSchemaAlreadyHasAnyOf() {
		// Arrange
		ToolInputSchemaContract withConnectionAnyOf = new(
			["schema-name"], [], ToolContractCatalog.EnvironmentOrExplicitConnectionRequirements());
		Dictionary<string, IReadOnlyList<string>> rules = new() { ["some-tool"] = ["a", "b"] };

		// Act
		System.Action act = () => McpToolRegistrySchemaContract.WithAtLeastOneOf("some-tool", withConnectionAnyOf, rules);

		// Assert
		act.Should().Throw<System.InvalidOperationException>()
			.WithMessage("*'some-tool' already has an any-of*",
				because: "silently replacing or extending the connection any-of would change what both rules mean");
	}

	[Test]
	[Category("Unit")]
	[Description("A tool without an at-least-one-of rule keeps its input schema unchanged.")]
	public void WithAtLeastOneOf_Should_ReturnSchemaUnchanged_ForToolWithoutRule() {
		// Arrange
		ToolInputSchemaContract schema = new(
			["schema-name"], [], ToolContractCatalog.EnvironmentOrExplicitConnectionRequirements());

		// Act
		ToolInputSchemaContract result = McpToolRegistrySchemaContract.WithAtLeastOneOf(
			"other-tool", schema, new Dictionary<string, IReadOnlyList<string>> { ["some-tool"] = ["a"] });

		// Assert
		result.Should().BeSameAs(schema, because: "only a tool with a registered rule gains an any-of");
	}

	private static SetEntitySchemaPropertiesOptions? CaptureOptions(string? argumentName, JsonElement argsSchema) {
		Dictionary<string, object> payload = new() {
			["environment-name"] = "dev",
			["package-name"] = "UsrPkg",
			["schema-name"] = "UsrVehicle"
		};
		if (argumentName is not null) {
			payload[argumentName] = SampleValue(argsSchema.GetProperty("properties").GetProperty(argumentName));
		}
		SetEntitySchemaPropertiesArgs args = JsonSerializer.Deserialize<SetEntitySchemaPropertiesArgs>(
			JsonSerializer.Serialize(payload))!;
		CapturingCommand command = new();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<SetEntitySchemaPropertiesCommand>(Arg.Any<SetEntitySchemaPropertiesOptions>()).Returns(command);
		new SetEntitySchemaPropertiesTool(command, ConsoleLogger.Instance, resolver).SetEntitySchemaProperties(args);
		return command.CapturedOptions;
	}

	private static object SampleValue(JsonElement propertySchema) =>
		McpToolRegistrySchemaContract.ReadType(propertySchema) switch {
			"boolean" => false,
			"object" => new Dictionary<string, string> { ["en-US"] = "Vehicle" },
			_ => "UsrName"
		};

	private sealed class CapturingCommand()
		: SetEntitySchemaPropertiesCommand(Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>()) {
		public SetEntitySchemaPropertiesOptions? CapturedOptions { get; private set; }

		public override int Execute(SetEntitySchemaPropertiesOptions options) {
			CapturedOptions = options;
			return 0;
		}
	}
}
