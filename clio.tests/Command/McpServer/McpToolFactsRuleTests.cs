using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Pins how a host reads the facts of one call when several <c>by-argument</c> entries match it
/// (<c>spec/adr/adr-mcp-tool-facts.md</c> D2): a matching <c>read</c> entry wins over the others.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class McpToolFactsRuleTests {

	/// <summary>
	/// Each <c>read</c> entry that has a wider entry on another argument beside it, with those arguments, so the rule
	/// decides between them. Each was read in the code: the command returns on that value before any write, whatever
	/// the other arguments are.
	/// </summary>
	private static readonly string[] ReviewedReadsBesideWiderEntries = [
		"set-default-record-rights: preview=true over revoke",
		"set-object-rights: preview=true over disable-operation-permissions, enable-operation-permissions, exclusive, remove-row"
	];

	/// <summary>The facts of one direct call of a served tool by the published rule.</summary>
	/// <param name="toolName">The tool.</param>
	/// <param name="argumentsJson">The call's <c>arguments</c> object, as a caller sends it.</param>
	internal static (McpToolEffect Effect, McpToolEnvironmentImpact Impact, McpToolScope Scope, McpToolConnections Connections)
		FactsOfCall(string toolName, string argumentsJson) {
		Registry.Value.TryGetTool(toolName, out McpServerTool tool).Should().BeTrue(because: $"clio serves {toolName}");
		return FactsOfCall(Declared(toolName), tool.ProtocolTool.InputSchema, argumentsJson);
	}

	private static (McpToolEffect Effect, McpToolEnvironmentImpact Impact, McpToolScope Scope, McpToolConnections Connections)
		FactsOfCall(McpToolFacts facts, JsonElement inputSchema, string argumentsJson) {
		using JsonDocument call = JsonDocument.Parse(argumentsJson);
		Dictionary<string, string> sent = new(StringComparer.Ordinal);
		McpToolArgumentFacts[] matched = TryReadArguments(inputSchema, call.RootElement, sent)
			? [.. facts.ByArgument.Where(entry => sent.TryGetValue(entry.Argument, out string value)
				? string.Equals(value, entry.Value, StringComparison.OrdinalIgnoreCase)
				: entry.WhenAbsent)]
			: [];
		McpToolArgumentFacts[] reads = [.. matched.Where(entry => entry.Effect == McpToolEffect.Read)];
		McpToolArgumentFacts[] deciding = reads.Length > 0 ? reads : matched;
		return deciding.Length == 0
			? (facts.Effect, facts.EnvironmentImpact, facts.Scope, facts.Connections)
			: (deciding.Max(entry => entry.Effect), deciding.Max(entry => entry.EnvironmentImpact),
				deciding.Max(entry => entry.Scope), deciding.Max(entry => entry.Connections));
	}

	// Collects the arguments a call sends; false when one is not in the schema under exactly that name and place, or is
	// sent twice. Only the args record is a place of its own: the members of other objects are one argument's value.
	private static bool TryReadArguments(JsonElement schema, JsonElement call, Dictionary<string, string> sent) {
		JsonElement listed = schema.GetProperty("properties");
		foreach (JsonProperty argument in call.EnumerateObject()) {
			if (!listed.TryGetProperty(argument.Name, out JsonElement argumentSchema)
				|| !sent.TryAdd(argument.Name, argument.Value.ToString())) {
				return false;
			}
			if (argument.Name == "args" && argumentSchema.TryGetProperty("properties", out _)
				&& (argument.Value.ValueKind != JsonValueKind.Object
					|| !TryReadArguments(argumentSchema, argument.Value, sent))) {
				return false;
			}
		}
		return true;
	}

	private static readonly Lazy<McpToolInvokerRegistry> Registry = new(() => {
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>()).Returns(true);
		return new McpToolInvokerRegistry(Substitute.For<IServiceProvider>(), typeof(McpFeatureToggleFilter).Assembly,
			featureToggle, JsonSerializerOptions.Default);
	});

	private static McpToolFacts Declared(string toolName) {
		McpToolFactsReader.TryGet(toolName, out McpToolFacts facts).Should().BeTrue(because: $"{toolName} declares its facts");
		return facts;
	}

	private static IEnumerable<string> ReadsBesideWiderEntries(string toolName, McpToolFacts facts) =>
		from read in facts.ByArgument
		where read.Effect == McpToolEffect.Read
		let wider = facts.ByArgument
			.Where(other => other.Effect != McpToolEffect.Read && other.Argument != read.Argument)
			.Select(other => other.Argument)
			.Distinct()
			.Order(StringComparer.Ordinal)
			.ToArray()
		where wider.Length > 0
		select $"{toolName}: {read.Argument}={read.Value} over {string.Join(", ", wider)}";

	[TestCase("set-object-rights", """{"args":{"preview":true}}""", TestName = "Preview_ObjectRights_Plain")]
	[TestCase("set-object-rights", """{"args":{"preview":true,"enable-operation-permissions":true}}""",
		TestName = "Preview_ObjectRights_WithTheSwitch")]
	[TestCase("set-object-rights", """{"args":{"preview":true,"exclusive":true,"remove-row":true}}""",
		TestName = "Preview_ObjectRights_WithRemovals")]
	[TestCase("set-default-record-rights", """{"args":{"preview":true}}""", TestName = "Preview_DefaultRecordRights_Plain")]
	[TestCase("set-default-record-rights", """{"args":{"preview":true,"revoke":true}}""",
		TestName = "Preview_DefaultRecordRights_Revoke")]
	[TestCase("set-column-rights", """{"args":{"preview":true}}""", TestName = "Preview_ColumnRights_Plain")]
	[Category("Unit")]
	[Description("A preview of a rights change reads as a read that rebuilds nothing, whatever other arguments the call sends or leaves out; a host would otherwise ask for approval of a call that writes nothing.")]
	public void PreviewCall_ShouldBeARead_WhateverElseItSends(string toolName, string arguments) {
		// Act
		var facts = FactsOfCall(toolName, arguments);

		// Assert
		facts.Effect.Should().Be(McpToolEffect.Read, because: "the command returns on preview before any write");
		facts.Impact.Should().Be(McpToolEnvironmentImpact.None, because: "a preview publishes nothing");
	}

	[TestCase("set-object-rights")]
	[TestCase("set-default-record-rights")]
	[Category("Unit")]
	[Description("The same call without preview, or with preview=false, is not a read.")]
	public void CallWithoutPreview_ShouldNotBeARead(string toolName) {
		// Act
		var plain = FactsOfCall(toolName, """{"args":{}}""");
		var notAPreview = FactsOfCall(toolName, """{"args":{"preview":false}}""");

		// Assert
		plain.Effect.Should().Be(McpToolEffect.Change, because: "a plain grant writes rows");
		notAPreview.Effect.Should().Be(McpToolEffect.Change, because: "preview=false is the real call");
	}

	[Test]
	[Category("Unit")]
	[Description("When several read entries match, each fact is the widest among them, and a wider entry that also matches does not count.")]
	public void SeveralReadEntries_ShouldGiveTheWidestFactAmongThem() {
		// Arrange
		McpToolFacts facts = McpToolFactsReader.Parse("""
			{"zz-tool": {"effect": "destroy", "rebuilds-environment": true, "scope": "machine", "connections": "change", "by-argument": [
			  {"argument": "dry-run", "value": "true", "effect": "read", "rebuilds-environment": false, "scope": "environment", "connections": "none"},
			  {"argument": "confirm", "value": "false", "when-absent": true, "effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "read"},
			  {"argument": "mode", "value": "all", "effect": "destroy"}]}}
			""")["zz-tool"];
		using JsonDocument schema = JsonDocument.Parse("""{"properties":{"dry-run":{},"confirm":{},"mode":{}}}""");

		// Act
		var call = FactsOfCall(facts, schema.RootElement, """{"dry-run":true,"mode":"ALL"}""");

		// Assert
		call.Should().Be(
			(McpToolEffect.Read, McpToolEnvironmentImpact.None, McpToolScope.Environment, McpToolConnections.Read),
			because: "both read entries apply, and the widest of each fact is taken among them only");
	}

	[TestCase("odata-delete", """{"args":{"dry-run":true}}""", "Read")]
	[TestCase("odata-delete", """{"args":{"dry-run":true,"confirm":true}}""", "Read")]
	[TestCase("odata-delete", """{"args":{"entity":"Contact"}}""", "Read")]
	[TestCase("odata-delete", """{"args":{"confirm":true}}""", "Destroy")]
	[TestCase("set-column-rights", """{"args":{}}""", "Destroy")]
	[TestCase("set-column-rights", """{"args":{"preview":false}}""", "Destroy")]
	[TestCase("set-default-record-rights", """{"args":{"revoke":true}}""", "Destroy")]
	[TestCase("link-from-repository-by-environment", """{"dryRun":true}""", "Read")]
	[TestCase("link-from-repository-by-env-package-path", """{"dryRun":true}""", "Read")]
	[TestCase("link-from-repository-unlocked", """{"dryRun":true}""", "Read")]
	[Category("Unit")]
	[Description("Each read entry holds on its own, and a call that matches no entry keeps the tool's own, widest facts.")]
	public void Call_ShouldTakeItsEntriesFacts_OrTheToolsWhenNoneMatches(string toolName, string arguments, string effect) {
		// Act
		var facts = FactsOfCall(toolName, arguments);

		// Assert
		facts.Effect.Should().Be(Enum.Parse<McpToolEffect>(effect),
			because: "only a value the catalog names narrows the tool's facts");
	}

	[TestCase("odata-delete", """{"args":{"Confirm":true}}""", TestName = "OddCall_AnotherLetterCase")]
	[TestCase("odata-delete", """{"entity":"Contact","confirm":true}""", TestName = "OddCall_WithoutArgs")]
	[TestCase("odata-delete", """{"args":{"entity":"Contact","zz-unknown":1}}""", TestName = "OddCall_UnknownName")]
	[TestCase("odata-delete", """{"args":{"dry-run":true,"zz-unknown":1}}""", TestName = "OddCall_UnknownNameBesideADryRun")]
	[TestCase("odata-delete", """{"args":{"dry-run":true,"dry-run":false}}""", TestName = "OddCall_SentTwice")]
	[TestCase("odata-delete", """{"args":"{}"}""", TestName = "OddCall_ArgsIsNotAnObject")]
	[TestCase("set-object-rights", """{"args":{"preview":true,"Preview":false,"exclusive":true}}""",
		TestName = "OddCall_TwoSpellings")]
	[TestCase("link-from-repository-by-environment", """{"DryRun":true}""", TestName = "OddCall_ParameterInAnotherLetterCase")]
	[TestCase("link-from-repository-by-environment", """{"args":{"dryRun":true}}""", TestName = "OddCall_ParameterInsideArgs")]
	[Category("Unit")]
	[Description("No entry counts, when-absent ones included, for a call whose arguments are not exactly the ones the input schema lists, each once and in its place; the tool's own facts apply.")]
	public void CallThatDoesNotFollowTheSchema_ShouldKeepTheToolsOwnFacts(string toolName, string arguments) {
		// Arrange
		McpToolFacts declared = Declared(toolName);

		// Act
		var facts = FactsOfCall(toolName, arguments);

		// Assert
		facts.Should().Be((declared.Effect, declared.EnvironmentImpact, declared.Scope, declared.Connections),
			because: "clio may bind such an argument or drop it, so a host must not narrow on it");
		declared.Effect.Should().Be(McpToolEffect.Destroy, because: "a wrong read would matter for these tools");
	}

	[Test]
	[Category("Unit")]
	[Description("Why the rule is strict: clio binds a member of an args record in any letter case, and the later of two spellings wins, so a host that took Confirm for an absent confirm would let a delete run as a read.")]
	public void Binder_ShouldAcceptAnArgsMemberInAnyLetterCase() {
		// Arrange
		JsonSerializerOptions options = BindingsModule.CreateMcpSerializerOptions();

		// Act
		ODataDeleteArgs once = JsonSerializer.Deserialize<ODataDeleteArgs>("""{"entity":"Contact","environment-name":"e","Confirm":true}""", options);
		ODataDeleteArgs twice = JsonSerializer.Deserialize<ODataDeleteArgs>("""{"entity":"Contact","environment-name":"e","confirm":false,"Confirm":true}""", options);

		// Assert
		once.Confirm.Should().BeTrue(because: "the confirmation reaches the tool in another letter case");
		twice.Confirm.Should().BeTrue(because: "the first spelling does not decide");
	}

	[Test]
	[Category("Unit")]
	[Description("Why the rule is strict: clio wraps a call that sends its arguments without args, so a confirmation outside args still reaches the tool.")]
	public void Binder_ShouldAcceptArgumentsWithoutTheArgsWrapper() {
		// Arrange
		MethodInfo method = typeof(ODataDeleteTool).GetMethods()
			.Single(candidate => candidate.GetCustomAttribute<McpServerToolAttribute>()?.Name == "odata-delete");
		CallToolRequestParams call = new() {
			Name = "odata-delete",
			Arguments = new Dictionary<string, JsonElement> {
				["entity"] = JsonSerializer.SerializeToElement("Contact"),
				["confirm"] = JsonSerializer.SerializeToElement(true)
			}
		};

		// Act
		bool refused = McpToolErrorFilter.TryRefuseArguments(call, method, out _, out _);

		// Assert
		refused.Should().BeFalse(because: "every argument is one of the tool's own");
		call.Arguments["args"].GetProperty("confirm").GetBoolean().Should().BeTrue(
			because: "the confirmation reaches the tool although the call sent no args");
	}

	[Test]
	[Category("Unit")]
	[Description("A read entry wins over the entries of other arguments, so each such entry, and each argument it wins over, must be read in the code first and then listed here.")]
	public void ReadEntriesBesideWiderOnes_ShouldBeReviewed() {
		// Arrange
		IReadOnlyDictionary<string, McpToolFacts> catalog = McpToolFactsReader.Declared;

		// Act
		string[] found = [.. catalog
			.SelectMany(tool => ReadsBesideWiderEntries(tool.Key, tool.Value))
			.Order(StringComparer.Ordinal)];

		// Assert
		found.Should().Equal(ReviewedReadsBesideWiderEntries,
			because: "a read entry says the call writes nothing whatever else it sends; check that in the command, then list the entry");
	}

	[Test]
	[Category("Unit")]
	[Description("get-tool-contract states the rule a host follows: a matching read entry decides, otherwise the widest of each fact.")]
	public void FactsDescription_ShouldStateThatAReadEntryWins() {
		// Arrange
		const string rule = "Entries count only when the call spells every argument exactly as the tool's input schema does, "
			+ "sends it once and puts it where the schema does (for a call through clio-run, directly in clio-run's args); "
			+ "otherwise, and when none matches, the tool's own facts apply. When several match, the call is a read if any of "
			+ "them is, and only the read entries count; take the widest of each fact among the entries that count. A read entry "
			+ "holds whatever other arguments of the schema the call sends, in this and later versions.";

		// Act
		string published = ToolContractCatalog.FactsFieldDescription;

		// Assert
		published.Should().Contain(rule, because: "a host applies the rule as this text states it");
	}
}
