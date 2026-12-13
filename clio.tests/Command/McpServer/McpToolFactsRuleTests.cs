using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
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

	/// <summary>The facts of one call by the published rule; <paramref name="call"/> holds the arguments it sends.</summary>
	internal static (McpToolEffect Effect, McpToolEnvironmentImpact Impact, McpToolScope Scope, McpToolConnections Connections)
		FactsOfCall(McpToolFacts facts, params (string Argument, string Value)[] call) {
		ILookup<string, string> sent = call.ToLookup(
			argument => argument.Argument, argument => argument.Value, StringComparer.OrdinalIgnoreCase);
		McpToolArgumentFacts[] matched = sent.Any(values => values.Count() > 1)
			? []
			: [.. facts.ByArgument.Where(entry => sent.Contains(entry.Argument)
				? string.Equals(sent[entry.Argument].Single(), entry.Value, StringComparison.OrdinalIgnoreCase)
				: entry.WhenAbsent)];
		McpToolArgumentFacts[] reads = [.. matched.Where(entry => entry.Effect == McpToolEffect.Read)];
		McpToolArgumentFacts[] deciding = reads.Length > 0 ? reads : matched;
		return deciding.Length == 0
			? (facts.Effect, facts.EnvironmentImpact, facts.Scope, facts.Connections)
			: (deciding.Max(entry => entry.Effect), deciding.Max(entry => entry.EnvironmentImpact),
				deciding.Max(entry => entry.Scope), deciding.Max(entry => entry.Connections));
	}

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

	// "a=1;b=2" as the arguments of a call.
	private static (string Argument, string Value)[] ParseArguments(string text) =>
		[.. text.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(pair => (pair.Split('=')[0], pair.Split('=')[1]))];

	private static IEnumerable<TestCaseData> PreviewCalls() {
		yield return new TestCaseData("set-object-rights", "").SetName("Preview_ObjectRights_Plain");
		yield return new TestCaseData("set-object-rights", "enable-operation-permissions=true")
			.SetName("Preview_ObjectRights_WithTheSwitch");
		yield return new TestCaseData("set-object-rights", "exclusive=true;remove-row=true")
			.SetName("Preview_ObjectRights_WithRemovals");
		yield return new TestCaseData("set-default-record-rights", "").SetName("Preview_DefaultRecordRights_Plain");
		yield return new TestCaseData("set-default-record-rights", "revoke=true").SetName("Preview_DefaultRecordRights_Revoke");
		yield return new TestCaseData("set-column-rights", "").SetName("Preview_ColumnRights_Plain");
	}

	[TestCaseSource(nameof(PreviewCalls))]
	[Category("Unit")]
	[Description("A preview of a rights change reads as a read that rebuilds nothing, whatever other arguments the call sends or leaves out; a host would otherwise ask for approval of a call that writes nothing.")]
	public void PreviewCall_ShouldBeARead_WhateverElseItSends(string toolName, string others) {
		// Arrange
		(string, string)[] call = [("preview", "true"), .. ParseArguments(others)];

		// Act
		var facts = FactsOfCall(Declared(toolName), call);

		// Assert
		facts.Effect.Should().Be(McpToolEffect.Read, because: "the command returns on preview before any write");
		facts.Impact.Should().Be(McpToolEnvironmentImpact.None, because: "a preview publishes nothing");
	}

	[TestCase("set-object-rights")]
	[TestCase("set-default-record-rights")]
	[Category("Unit")]
	[Description("The same call without preview, or with preview=false, is not a read.")]
	public void CallWithoutPreview_ShouldNotBeARead(string toolName) {
		// Act & Assert
		FactsOfCall(Declared(toolName)).Effect.Should().Be(McpToolEffect.Change, because: "a plain grant writes rows");
		FactsOfCall(Declared(toolName), ("preview", "false")).Effect.Should().Be(McpToolEffect.Change,
			because: "preview=false is the real call");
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

		// Act
		var call = FactsOfCall(facts, ("dry-run", "TRUE"), ("mode", "all"));

		// Assert
		call.Should().Be(
			(McpToolEffect.Read, McpToolEnvironmentImpact.None, McpToolScope.Environment, McpToolConnections.Read),
			because: "both read entries apply, and the widest of each fact is taken among them only");
	}

	[TestCase("odata-delete", "dry-run=true", "Read")]
	[TestCase("odata-delete", "dry-run=true;confirm=true", "Read")]
	[TestCase("odata-delete", "", "Read")]
	[TestCase("odata-delete", "confirm=true", "Destroy")]
	[TestCase("odata-delete", "Confirm=true", "Destroy")]
	[TestCase("set-object-rights", "preview=true;Preview=false;exclusive=true", "Destroy")]
	[TestCase("set-column-rights", "", "Destroy")]
	[TestCase("set-column-rights", "preview=false", "Destroy")]
	[TestCase("set-default-record-rights", "revoke=true", "Destroy")]
	[Category("Unit")]
	[Description("Each read entry holds on its own, whatever the letter case of the argument; a call that matches no entry, or sends one argument twice, keeps the tool's own, widest facts.")]
	public void Call_ShouldTakeItsEntriesFacts_OrTheToolsWhenNoneMatches(string toolName, string arguments, string effect) {
		// Arrange
		McpToolFacts declared = Declared(toolName);

		// Act
		var facts = FactsOfCall(declared, ParseArguments(arguments));

		// Assert
		facts.Effect.Should().Be(Enum.Parse<McpToolEffect>(effect),
			because: "only a value the catalog names narrows the tool's facts");
	}

	[Test]
	[Category("Unit")]
	[Description("clio binds an argument in any letter case, and the later of two spellings wins, so a host that compares names exactly would take a confirmed delete for an unconfirmed one.")]
	public void Binder_ShouldAcceptAnArgumentInAnyLetterCase() {
		// Arrange
		JsonSerializerOptions options = BindingsModule.CreateMcpSerializerOptions();

		// Act
		ODataDeleteArgs once = JsonSerializer.Deserialize<ODataDeleteArgs>("""{"entity":"Contact","environment-name":"e","Confirm":true}""", options);
		ODataDeleteArgs twice = JsonSerializer.Deserialize<ODataDeleteArgs>("""{"entity":"Contact","environment-name":"e","confirm":false,"Confirm":true}""", options);

		// Assert
		once.Confirm.Should().BeTrue(because: "the published rule tells a host that names match in any letter case");
		twice.Confirm.Should().BeTrue(because: "the first spelling does not decide, so a call that sends two keeps the tool's own facts");
	}

	[Test]
	[Category("Unit")]
	[Description("clio wraps a call that sends its arguments without args, so a host must look for a narrowing argument at the top level too.")]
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
		const string rule = "argument in any letter case, inside args or, when the call sends no args, beside the tool's "
			+ "other arguments (clio binds all of these), value compared case-insensitively, when-absent when it also applies "
			+ "to a call that leaves the argument out; when several match, the call is a read if any of them is, and only the "
			+ "read entries count; take the widest of each fact among the entries that count; when none matches, or the call "
			+ "sends one argument twice, the tool's own facts apply. A read entry holds whatever other arguments the call sends, "
			+ "in this and later versions.";

		// Act
		string published = ToolContractCatalog.FactsFieldDescription;

		// Assert
		published.Should().Contain(rule, because: "a host applies the rule as this text states it");
	}
}
