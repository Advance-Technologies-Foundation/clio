using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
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
	/// Tools with a <c>read</c> entry on one argument and a wider entry on another, so the rule decides between them.
	/// Each was read in the code: the command returns on that value before any write, whatever else the call sends.
	/// </summary>
	private static readonly string[] ReadOverOtherArguments = ["set-default-record-rights", "set-object-rights"];

	/// <summary>The facts of one call by the published rule; <paramref name="call"/> holds the arguments it sends.</summary>
	internal static (McpToolEffect Effect, McpToolEnvironmentImpact Impact, McpToolScope Scope, McpToolConnections Connections)
		FactsOfCall(McpToolFacts facts, params (string Argument, string Value)[] call) {
		McpToolArgumentFacts[] matched = [.. facts.ByArgument.Where(entry => {
			string[] sent = [.. call.Where(argument => argument.Argument == entry.Argument).Select(argument => argument.Value)];
			return sent.Length == 0 ? entry.WhenAbsent : sent.Contains(entry.Value, StringComparer.OrdinalIgnoreCase);
		})];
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

	private static bool HasReadOverAnotherArgument(McpToolFacts facts) =>
		facts.ByArgument.Any(read => read.Effect == McpToolEffect.Read
			&& facts.ByArgument.Any(other => other.Effect != McpToolEffect.Read && other.Argument != read.Argument));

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
		(string, string)[] call = [("preview", "true"), .. others
			.Split(';', StringSplitOptions.RemoveEmptyEntries)
			.Select(pair => (pair.Split('=')[0], pair.Split('=')[1]))];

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

	[Test]
	[Category("Unit")]
	[Description("odata-delete with dry-run=true and no confirm matches two read entries and is a read.")]
	public void ODataDeleteDryRun_ShouldBeARead_WhenConfirmIsLeftOut() {
		// Act & Assert
		FactsOfCall(Declared("odata-delete"), ("dry-run", "true")).Effect.Should().Be(McpToolEffect.Read,
			because: "neither a dry run nor an unconfirmed call deletes a record");
	}

	[Test]
	[Category("Unit")]
	[Description("A read entry wins over the entries of other arguments, so a tool that gains such a pair must be read in the code first and then listed here.")]
	public void ReadEntriesBesideWiderOnes_ShouldBeReviewed() {
		// Act
		string[] found = [.. McpToolFactsReader.Declared
			.Where(tool => HasReadOverAnotherArgument(tool.Value))
			.Select(tool => tool.Key)
			.Order(StringComparer.Ordinal)];

		// Assert
		found.Should().Equal(ReadOverOtherArguments,
			because: "a read entry says the call writes nothing whatever else it sends; check that in the command, then list the tool");
	}

	[Test]
	[Category("Unit")]
	[Description("get-tool-contract states the rule a host follows: a matching read entry decides, otherwise the widest of each fact.")]
	public void FactsDescription_ShouldStateThatAReadEntryWins() {
		// Assert
		ToolContractCatalog.FactsFieldDescription.Should().Contain(
			"when several match, the call is a read if any of them is, and only the read entries count; take the widest of each fact among the entries that count",
			because: "a host applies the rule as this text states it");
	}
}
