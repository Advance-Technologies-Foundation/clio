using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Clio.Command.McpServer;
using FluentAssertions;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The single-source declaration mechanism (ADR mcp-contract-single-source) over synthetic tools: the attribute
/// projection publishes exactly what the catalog parser publishes for the same facts, a declaration wins over a
/// catalog entry, the scanner fails on a doubly declared name, and no declaration attribute is silently ignored.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class McpToolDeclarationTests {

	private static Assembly ProductionAssembly => typeof(McpToolDeclarationScanner).Assembly;

	private static MethodInfo ToolMethod(Type fixtureType) =>
		fixtureType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
			.Single(method => method.GetCustomAttribute<McpServerToolAttribute>() is not null);

	[Test]
	[Description("A declaration with by-argument entries, list and alternative host paths and not-host paths, written in " +
		"any order, publishes byte for byte what the catalog parser publishes for the same facts — the migration of a tool " +
		"from the catalog to its attribute changes nothing a host reads.")]
	public void TryGetFacts_ShouldPublishWhatTheCatalogParserPublishes_WhenTheSameFactsAreDeclared() {
		// Arrange
		const string catalog = """
			{
			  "zz-declared-projection-tool": {"effect": "destroy", "rebuilds-environment": true, "scope": "environment", "connections": "none",
			    "by-argument": [
			      {"argument": "mode", "value": "wipe", "effect": "destroy"},
			      {"argument": "action", "value": "list", "effect": "read", "rebuilds-environment": false},
			      {"argument": "action", "value": "get", "effect": "read", "rebuilds-environment": false, "when-absent": true}],
			    "host-paths": [
			      {"argument": "source", "kind": "folder", "access": "read", "list": true, "or": "name"},
			      {"argument": "output-file", "kind": "file", "access": "write"}],
			    "not-host-paths": [
			      {"argument": "url", "why": "a web address, not a path"},
			      {"argument": "file-path", "why": "a path inside a package on the environment"}]}
			}
			""";
		McpToolFacts expected = McpToolFactsReader.Parse(catalog)[ProjectionFixtureTool.ToolName];

		// Act
		McpToolFacts declared = McpToolDeclarationReader.TryGetFacts(ToolMethod(typeof(ProjectionFixtureTool)));

		// Assert
		declared.Should().NotBeNull(because: "the method carries [McpToolDeclaration]");
		declared.ToJson().ToJsonString().Should().Be(expected.ToJson().ToJsonString(),
			because: "a migrated tool must publish exactly what its catalog entry did");
		declared.ByArgument.Select(entry => $"{entry.Argument}={entry.Value}").Should().Equal(
			["action=get", "action=list", "mode=wipe"],
			because: "entries are ordered by argument, then value, ordinally, as the catalog parser orders them");
		declared.HostPaths.Select(path => path.Argument).Should().Equal(["output-file", "source"],
			because: "host paths are ordered by argument");
		declared.NotHostPaths.Select(path => path.Argument).Should().Equal(["file-path", "url"],
			because: "not-host paths are ordered by argument");
	}

	[Test]
	[Description("An argument entry that leaves its effect out does NOT take the tool's effect: it reads back unspecified, " +
		"exactly as a catalog entry without 'effect' does, so the coverage test fails on the omission instead of publishing a " +
		"guessed rule. The other three fields still take the tool's value.")]
	public void TryGetFacts_ShouldLeaveTheEffectUnspecified_WhenAnArgumentEntryOmitsIt() {
		// Arrange
		MethodInfo method = ToolMethod(typeof(ArgumentWithoutEffectFixtureTool));
		McpToolFacts fromCatalog = McpToolFactsReader.Parse("""
			{"zz-argument-without-effect-tool": {"effect": "change", "rebuilds-environment": false, "scope": "environment", "connections": "none",
			  "by-argument": [{"argument": "dry-run", "value": "true"}]}}
			""")[ArgumentWithoutEffectFixtureTool.ToolName];

		// Act
		McpToolFacts declared = McpToolDeclarationReader.TryGetFacts(method);
		IReadOnlyList<string> failures = McpToolFactsCoverageTests.FindFactsFailures(
			[(ArgumentWithoutEffectFixtureTool.ToolName, McpServerTool.Create(method, target: null), declared)]);

		// Assert
		McpToolArgumentFacts entry = declared.ByArgument.Should().ContainSingle().Which;
		entry.Effect.Should().Be(McpToolEffect.Unspecified, because: "an omitted effect is an omission, not the tool's 'change'");
		entry.EnvironmentImpact.Should().Be(McpToolEnvironmentImpact.None, because: "the other fields still take the tool's value");
		entry.Scope.Should().Be(McpToolScope.Environment, because: "the other fields still take the tool's value");
		entry.Connections.Should().Be(McpToolConnections.None, because: "the other fields still take the tool's value");
		declared.ToJson().ToJsonString().Should().Be(fromCatalog.ToJson().ToJsonString(),
			because: "the attribute and the catalog read an omitted effect the same way");
		failures.Should().ContainSingle(because: "the coverage routine must reject the omission for a declared tool too")
			.Which.Should().Contain("dry-run=true: Effect").And.Contain("unspecified");
	}

	[Test]
	[Description("A tool's declaration wins over a catalog entry under the same name (whatever its case), and a tool with only " +
		"a catalog entry keeps it — the reader's resolution order, attribute first, catalog second.")]
	public void Merge_ShouldPreferTheDeclaration_WhenTheCatalogHoldsAnEntryUnderTheSameName() {
		// Arrange
		IReadOnlyDictionary<string, McpToolFacts> catalog = McpToolFactsReader.Parse("""
			{
			  "zz-migrated-tool": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"},
			  "zz-unmigrated-tool": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"}
			}
			""");
		McpToolFacts declaration = new(McpToolEffect.Change, McpToolEnvironmentImpact.None, McpToolScope.Environment,
			McpToolConnections.None, [], [], []);
		Dictionary<string, McpToolFacts> declarations = new(StringComparer.OrdinalIgnoreCase) { ["ZZ-MIGRATED-TOOL"] = declaration };

		// Act
		IReadOnlyDictionary<string, McpToolFacts> merged = McpToolFactsReader.Merge(declarations, catalog);

		// Assert
		merged.Should().HaveCount(2, because: "one name is in both sources and one only in the catalog");
		merged["zz-migrated-tool"].Should().BeSameAs(declaration, because: "the declaration is the source once a tool migrates");
		merged["zz-unmigrated-tool"].Should().BeSameAs(catalog["zz-unmigrated-tool"],
			because: "the catalog still answers for a tool that has not migrated");
	}

	[Test]
	[Description("The scanner keys each declaration by its tool name, skips a tool that declares nothing, and reads the " +
		"declared passthrough posture; an undeclared posture is absent.")]
	public void Scan_ShouldKeyDeclarationsByToolName_WhenRunOverToolTypes() {
		// Arrange
		Type[] types = [typeof(ProjectionFixtureTool), typeof(ArgumentWithoutEffectFixtureTool), typeof(UndeclaredFixtureTool)];

		// Act
		IReadOnlyDictionary<string, McpToolFacts> facts = McpToolDeclarationScanner.Scan(types);
		IReadOnlyDictionary<string, McpToolPassthroughClassification> postures = McpToolDeclarationScanner.ScanPostures(types);

		// Assert
		facts.Keys.Should().BeEquivalentTo([ProjectionFixtureTool.ToolName, ArgumentWithoutEffectFixtureTool.ToolName],
			because: "a tool without [McpToolDeclaration] has no declared facts");
		postures.Should().ContainSingle(because: "only one fixture declares its posture")
			.Which.Should().Be(new KeyValuePair<string, McpToolPassthroughClassification>(
				ProjectionFixtureTool.ToolName, McpToolPassthroughClassification.Routed));
	}

	[Test]
	[Description("Two methods that declare facts under one tool name fail the scan instead of the first one silently winning, " +
		"as McpToolInvokerRegistry fails on a duplicate tool name.")]
	public void Scan_ShouldFail_WhenTwoMethodsDeclareUnderOneToolName() {
		// Act
		Action act = () => McpToolDeclarationScanner.Scan([typeof(ProjectionFixtureTool), typeof(DuplicateNameFixtureTool)]);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a host would read either declaration")
			.WithMessage($"*'{ProjectionFixtureTool.ToolName}'*");
	}

	[Test]
	[Description("A tool method inherited by a derived tool type is reached through both types; that is one declaration, " +
		"not a duplicate.")]
	public void Scan_ShouldReadAnInheritedToolMethodOnce_WhenBaseAndDerivedTypesAreScanned() {
		// Act
		IReadOnlyDictionary<string, McpToolFacts> facts =
			McpToolDeclarationScanner.Scan([typeof(InheritedBaseFixtureTool), typeof(InheritedDerivedFixtureTool)]);

		// Assert
		facts.Should().ContainSingle(because: "the derived type serves the base type's one method")
			.Which.Key.Should().Be(InheritedBaseFixtureTool.ToolName);
	}

	[Test]
	[Description("No declaration attribute in clio is silently ignored: every fact attribute sits beside [McpToolDeclaration], " +
		"and every declaration sits on an [McpServerTool(Name = ...)] method of an [McpServerToolType] class, the only place the scanner reads.")]
	public void DeclarationAttributes_ShouldAllBeRead_WhenClioIsScanned() {
		// Act
		IReadOnlyList<string> failures = FindIgnoredDeclarations(ProductionAssembly.GetTypes());

		// Assert
		failures.Should().BeEmpty(because: $"an ignored declaration publishes nothing and fails no other test; failures: {string.Join(" | ", failures)}");
	}

	[Test]
	[Description("The ignored-declaration check has teeth: it reports fact attributes without [McpToolDeclaration], a " +
		"declaration on a tool method with no explicit name, one on a method that is not a tool, and one outside an " +
		"[McpServerToolType] class; and stays silent about a complete declaration.")]
	public void FindIgnoredDeclarations_ShouldReportEveryIgnoredAttribute_WhenRunOverSyntheticTypes() {
		// Act
		IReadOnlyList<string> failures = FindIgnoredDeclarations([
			typeof(FactsWithoutDeclarationFixtureTool), typeof(UnnamedToolFixtureTool), typeof(NotAToolFixture),
			typeof(NotAToolTypeFixture), typeof(ProjectionFixtureTool)
		]);

		// Assert
		failures.Should().HaveCount(4, because: "each of the four defective fixtures is ignored for one reason");
		failures.Should().ContainSingle(failure => failure.Contains(nameof(FactsWithoutDeclarationFixtureTool), StringComparison.Ordinal))
			.Which.Should().Contain("without [McpToolDeclaration]");
		failures.Should().ContainSingle(failure => failure.Contains(nameof(UnnamedToolFixtureTool), StringComparison.Ordinal))
			.Which.Should().Contain("explicit [McpServerTool(Name = ...)]");
		failures.Should().ContainSingle(failure => failure.Contains(nameof(NotAToolFixture), StringComparison.Ordinal))
			.Which.Should().Contain("explicit [McpServerTool(Name = ...)]");
		failures.Should().ContainSingle(failure => failure.Contains(nameof(NotAToolTypeFixture), StringComparison.Ordinal))
			.Which.Should().Contain("[McpServerToolType]");
		failures.Should().NotContain(failure => failure.Contains(nameof(ProjectionFixtureTool), StringComparison.Ordinal),
			because: "a complete declaration on a named tool method is read");
	}

	/// <summary>
	/// Every declaration attribute in <paramref name="types"/> that the scanner would never read: fact attributes on a
	/// method without <see cref="McpToolDeclarationAttribute"/>, and a declaration on a method that is not an
	/// <c>[McpServerTool(Name = ...)]</c> method of an <c>[McpServerToolType]</c> class (the scanner keys by that
	/// explicit name, while the runtime would serve an unnamed method under a derived one).
	/// </summary>
	internal static IReadOnlyList<string> FindIgnoredDeclarations(IEnumerable<Type> types) {
		const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
			BindingFlags.Static | BindingFlags.DeclaredOnly;
		List<string> failures = [];
		foreach (Type type in types) {
			foreach (MethodInfo method in type.GetMethods(flags)) {
				IReadOnlyList<Attribute> declarations = McpToolDeclarationReader.GetDeclarationAttributes(method);
				if (declarations.Count == 0) {
					continue;
				}
				string where = $"{type.FullName}.{method.Name}";
				if (!declarations.OfType<McpToolDeclarationAttribute>().Any()) {
					failures.Add($"{where} carries fact attributes without [McpToolDeclaration]: they are ignored.");
					continue;
				}
				if (string.IsNullOrWhiteSpace(method.GetCustomAttribute<McpServerToolAttribute>()?.Name)) {
					failures.Add($"{where} declares facts but has no explicit [McpServerTool(Name = ...)]: the scanner keys a " +
						"declaration by that name, so it is ignored.");
					continue;
				}
				if (!Attribute.IsDefined(type, typeof(McpServerToolTypeAttribute), inherit: true)) {
					failures.Add($"{where} declares facts outside an [McpServerToolType] class: the scanner never reads it.");
				}
			}
		}
		return failures;
	}

	[McpServerToolType]
	private static class ProjectionFixtureTool {
		internal const string ToolName = "zz-declared-projection-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool that declares every axis, written out of the catalog's order.")]
		[McpToolDeclaration(Effect = McpToolEffect.Destroy, RebuildsEnvironment = McpToolEnvironmentImpact.Rebuild,
			Scope = McpToolScope.Environment, Connections = McpToolConnections.None,
			Passthrough = McpToolPassthroughClassification.Routed)]
		[McpToolArgumentFact("mode", "wipe", Effect = McpToolEffect.Destroy)]
		[McpToolArgumentFact("action", "list", Effect = McpToolEffect.Read, RebuildsEnvironment = McpToolEnvironmentImpact.None)]
		[McpToolArgumentFact("action", "get", Effect = McpToolEffect.Read, RebuildsEnvironment = McpToolEnvironmentImpact.None,
			WhenAbsent = true)]
		[McpToolHostPathFact("source", Kind = McpHostPathKind.Folder, Access = McpHostPathAccess.Read, List = true,
			Or = McpToolHostPath.OrName)]
		[McpToolHostPathFact("output-file", Kind = McpHostPathKind.File, Access = McpHostPathAccess.Write)]
		[McpToolNotHostPathFact("url", "a web address, not a path")]
		[McpToolNotHostPathFact("file-path", "a path inside a package on the environment")]
		public static string Run(string action) => action;
	}

	[McpServerToolType]
	private static class ArgumentWithoutEffectFixtureTool {
		internal const string ToolName = "zz-argument-without-effect-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool whose argument entry leaves its effect out.")]
		[McpToolDeclaration(Effect = McpToolEffect.Change, RebuildsEnvironment = McpToolEnvironmentImpact.None,
			Scope = McpToolScope.Environment, Connections = McpToolConnections.None)]
		[McpToolArgumentFact("dry-run", "true")]
		public static string Run(string dryRun) => dryRun;
	}

	[McpServerToolType]
	private static class UndeclaredFixtureTool {
		[McpServerTool(Name = "zz-undeclared-tool", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool that declares nothing.")]
		public static string Run(string value) => value;
	}

	[McpServerToolType]
	private static class DuplicateNameFixtureTool {
		[McpServerTool(Name = ProjectionFixtureTool.ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool that declares facts under a name another fixture already declares.")]
		[McpToolDeclaration(Effect = McpToolEffect.Read, RebuildsEnvironment = McpToolEnvironmentImpact.None,
			Scope = McpToolScope.Local, Connections = McpToolConnections.None)]
		public static string Run(string value) => value;
	}

	[McpServerToolType]
	private class InheritedBaseFixtureTool {
		internal const string ToolName = "zz-inherited-declaration-tool";

		[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic instance tool method a derived tool type inherits.")]
		[McpToolDeclaration(Effect = McpToolEffect.Read, RebuildsEnvironment = McpToolEnvironmentImpact.None,
			Scope = McpToolScope.Local, Connections = McpToolConnections.None)]
		public string Run(string value) => value;
	}

	[McpServerToolType]
	private sealed class InheritedDerivedFixtureTool : InheritedBaseFixtureTool {
	}

	[McpServerToolType]
	private static class FactsWithoutDeclarationFixtureTool {
		[McpServerTool(Name = "zz-facts-without-declaration-tool", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool with a fact attribute but no [McpToolDeclaration].")]
		[McpToolHostPathFact("output-file", Kind = McpHostPathKind.File, Access = McpHostPathAccess.Write)]
		public static string Run(string outputFile) => outputFile;
	}

	[McpServerToolType]
	private static class UnnamedToolFixtureTool {
		[McpServerTool(ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool whose name the SDK derives, so the scanner cannot key its declaration.")]
		[McpToolDeclaration(Effect = McpToolEffect.Read, RebuildsEnvironment = McpToolEnvironmentImpact.None,
			Scope = McpToolScope.Local, Connections = McpToolConnections.None)]
		public static string Run(string value) => value;
	}

	[McpServerToolType]
	private static class NotAToolFixture {
		[McpToolDeclaration(Effect = McpToolEffect.Read, RebuildsEnvironment = McpToolEnvironmentImpact.None,
			Scope = McpToolScope.Local, Connections = McpToolConnections.None)]
		public static string Helper(string value) => value;
	}

	private static class NotAToolTypeFixture {
		[McpServerTool(Name = "zz-not-a-tool-type-tool", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool method outside an [McpServerToolType] class.")]
		[McpToolDeclaration(Effect = McpToolEffect.Read, RebuildsEnvironment = McpToolEnvironmentImpact.None,
			Scope = McpToolScope.Local, Connections = McpToolConnections.None)]
		public static string Run(string value) => value;
	}
}
