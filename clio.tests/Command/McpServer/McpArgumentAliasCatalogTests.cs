using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The alias walk and merge of <see cref="McpArgumentAliasCatalog"/> on small records of this test assembly, so a
/// regression in depth, lists, cycles, sharing or the merge shows up here rather than only through the registry
/// (PR #2083 review).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class McpArgumentAliasCatalogTests {
	private static readonly Assembly Own = typeof(McpArgumentAliasCatalogTests).Assembly;

	private static MethodInfo Method(string name) =>
		typeof(SyntheticTools).GetMethod(name, BindingFlags.Public | BindingFlags.Static)!;

	[Test]
	[Description("A mark six records deep is derived, with the scope of every level: there is no depth cap that drops it.")]
	public void Derive_Should_Reach_A_Mark_At_Any_Depth() {
		// Act
		IReadOnlyList<ToolContractAlias> aliases = McpArgumentAliasCatalog.Derive(Method(nameof(SyntheticTools.Deep)), Own);

		// Assert
		aliases.Should().ContainSingle(because: "the one mark sits at the bottom of the chain")
			.Which.Scope.Should().Be("next.next.next.next.next", because: "each nested object adds its name");
	}

	[Test]
	[Description("A parameter that is a list of records is walked, its aliases scoped '<parameter>[]'.")]
	public void Derive_Should_Walk_A_List_Parameter() {
		// Act
		IReadOnlyList<ToolContractAlias> aliases = McpArgumentAliasCatalog.Derive(Method(nameof(SyntheticTools.List)), Own);

		// Assert
		aliases.Should().ContainSingle(because: "the item record carries one mark")
			.Which.Should().Be(new ToolContractAlias("items[]", "canonical", "legacy", McpArgumentAliasAttribute.Accepted, "m"),
				because: "the alias is bound inside the list");
	}

	[Test]
	[Description("A record that contains itself ends the walk and its mark is listed once.")]
	public void Derive_Should_Stop_At_A_Self_Referencing_Record() {
		// Act
		IReadOnlyList<ToolContractAlias> aliases = McpArgumentAliasCatalog.Derive(Method(nameof(SyntheticTools.Self)), Own);

		// Assert
		aliases.Should().ContainSingle(because: "the cycle is not walked again").Which.Scope.Should().Be(
			McpArgumentAliasCatalog.ParameterScope, because: "the mark is on the top-level record");
	}

	[Test]
	[Description("One record bound by two parameters lists its alias once.")]
	public void Derive_Should_List_A_Shared_Records_Alias_Once() {
		// Act
		IReadOnlyList<ToolContractAlias> aliases = McpArgumentAliasCatalog.Derive(Method(nameof(SyntheticTools.Shared)), Own);

		// Assert
		aliases.Should().ContainSingle(because: "the same alias at the same scope is one alias");
	}

	[Test]
	[Description("A derived alias replaces a hand-written one with the same scope, canonical name and alias; any other hand-written alias stays.")]
	public void WithDerivedAliases_Should_Replace_A_Curated_Twin_And_Keep_The_Rest() {
		// Arrange
		ToolContractDefinition contract = ToolContractCatalog.GetContracts(["create-entity-schema"],
			EmittedSchemaProbe.BuildProductionRegistry()).Tools.Single();
		ToolContractAlias stale = new(McpArgumentAliasCatalog.ParameterScope, "title-localizations", "title",
			McpArgumentAliasAttribute.Rejected, "stale");
		ToolContractAlias other = new(McpArgumentAliasCatalog.ParameterScope, "schema-name", "name-of-schema",
			McpArgumentAliasAttribute.Rejected, "hand-written");

		// Act
		ToolContractDefinition merged = McpArgumentAliasCatalog.WithDerivedAliases("create-entity-schema",
			contract with { Aliases = [stale, other] });

		// Assert
		merged.Aliases.Should().ContainSingle(alias => alias.Alias == "title" && alias.Scope == McpArgumentAliasCatalog.ParameterScope,
				because: "the derived alias replaces its curated twin")
			.Which.Status.Should().Be(McpArgumentAliasAttribute.Accepted, because: "the binding decides the status");
		merged.Aliases.Should().Contain(other, because: "a hand-written alias with no derived twin stays");
	}

	[Test]
	[Description("A null contract and an unknown tool pass through unchanged.")]
	public void WithDerivedAliases_Should_Pass_Through_A_Null_Contract_And_An_Unknown_Tool() {
		// Arrange
		ToolContractDefinition contract = ToolContractCatalog.GetContracts(["create-entity-schema"],
			EmittedSchemaProbe.BuildProductionRegistry()).Tools.Single();

		// Act
		ToolContractDefinition fromNull = McpArgumentAliasCatalog.WithDerivedAliases("create-entity-schema", null!);
		ToolContractDefinition fromUnknown = McpArgumentAliasCatalog.WithDerivedAliases("no-such-tool", contract);

		// Assert
		fromNull.Should().BeNull(because: "there is nothing to add aliases to");
		fromUnknown.Should().BeSameAs(contract, because: "an unknown tool has no binding to derive from");
	}

	public static class SyntheticTools {
		public static void Deep(DeepArgs args) { }
		public static void List(IReadOnlyList<MarkedArgs> items) { }
		public static void Self(SelfArgs args) { }
		public static void Shared(MarkedArgs first, MarkedArgs second) { }
	}

	public sealed record MarkedArgs {
		[JsonPropertyName("legacy"), McpArgumentAlias("canonical", McpArgumentAliasAttribute.Accepted, "m")]
		public string? Legacy { get; init; }
	}

	public sealed record SelfArgs {
		[JsonPropertyName("child")] public SelfArgs? Child { get; init; }
		[JsonPropertyName("legacy"), McpArgumentAlias("canonical", McpArgumentAliasAttribute.Accepted, "m")]
		public string? Legacy { get; init; }
	}

	public sealed record DeepArgs { [JsonPropertyName("next")] public Deep1? Next { get; init; } }
	public sealed record Deep1 { [JsonPropertyName("next")] public Deep2? Next { get; init; } }
	public sealed record Deep2 { [JsonPropertyName("next")] public Deep3? Next { get; init; } }
	public sealed record Deep3 { [JsonPropertyName("next")] public Deep4? Next { get; init; } }
	public sealed record Deep4 { [JsonPropertyName("next")] public MarkedAtBottom? Next { get; init; } }

	public sealed record MarkedAtBottom {
		[JsonPropertyName("legacy"), McpArgumentAlias("canonical", McpArgumentAliasAttribute.Accepted, "m")]
		public string? Legacy { get; init; }
	}
}
