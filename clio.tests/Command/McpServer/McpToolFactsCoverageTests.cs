using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Keeps every MCP tool saying what it does (the catalog <c>Command/McpServer/Data/mcp-tool-facts.json</c>), so a host can treat a call by
/// clio's own facts instead of a list of tool names. A new tool that ships without its facts, or with facts its
/// standard MCP hints contradict, fails here.
/// </summary>
/// <remarks>
/// Every check is a routine that runs over the real catalog AND over synthetic tools, so a green result over the
/// catalog is shown not to be vacuous.
/// </remarks>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class McpToolFactsCoverageTests {

	/// <summary>
	/// A deprecated name registered as its own tool method that delegates to the canonical one. Both run the same
	/// code, so their facts must be identical.
	/// </summary>
	private static readonly (string Alias, string Canonical)[] MethodLevelAliasPairs = [
		("StopAllCreatio", "stop-all-creatio")
	];

	private static Assembly ProductionAssembly => typeof(McpFeatureToggleFilter).Assembly;

	private static McpToolInvokerRegistry BuildRegistryOverFullCatalog() {
		IServiceProvider provider = Substitute.For<IServiceProvider>();
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>()).Returns(true);
		return new McpToolInvokerRegistry(provider, ProductionAssembly, featureToggle, JsonSerializerOptions.Default);
	}

	// Every tool clio serves (every feature on) with its effective facts (its declaration, else its catalog entry), null
	// when it has neither.
	private static IReadOnlyList<(string Name, McpServerTool Tool, McpToolFacts Facts)> ReadCatalog() {
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();
		return [.. registry.ToolNames
			.OrderBy(name => name, StringComparer.Ordinal)
			.Select(name => {
				registry.TryGetTool(name, out McpServerTool tool);
				McpToolFactsReader.TryGet(name, out McpToolFacts facts);
				return (name, tool, facts);
			})];
	}

	// Every tool that declares its facts on its own method ([McpToolDeclaration]), by name.
	private static IReadOnlyDictionary<string, McpToolFacts> ReadDeclarations() => McpToolDeclarationScanner.Scan(ProductionAssembly);

	// A catalog for the synthetic tools below, parsed by the production parser, so the defects it holds are the kind a
	// real catalog edit can make.
	private const string SyntheticCatalog = """
		{
		  "zz-facts-declared-tool": {"effect": "destroy", "rebuilds-environment": false, "scope": "environment", "connections": "none",
		    "by-argument": [{"argument": "action", "value": "list", "effect": "read"}]},
		  "zz-facts-partial-tool": {"effect": "read", "rebuilds-environment": false, "scope": "local"},
		  "zz-facts-hint-contradiction-tool": {"effect": "destroy", "rebuilds-environment": false, "scope": "environment", "connections": "none"},
		  "zz-facts-wide-argument-tool": {"effect": "change", "rebuilds-environment": false, "scope": "environment", "connections": "none",
		    "by-argument": [{"argument": "mode", "value": "wipe", "effect": "destroy"}, {"argument": "missing", "value": "x", "effect": "read"}]},
		  "zz-facts-answer-only-tool": {"effect": "change", "rebuilds-environment": false, "scope": "environment", "connections": "none",
		    "by-argument": [{"argument": "dry-run", "value": "true", "effect": "read"}]},
		  "zz-facts-host-path-declared-tool": {"effect": "read", "rebuilds-environment": false, "scope": "environment", "connections": "none",
		    "host-paths": [{"argument": "outputFile", "kind": "file", "access": "write"}, {"argument": "source", "kind": "folder", "access": "read", "list": true, "or": "name"}],
		    "not-host-paths": [{"argument": "filePath", "why": "a path inside a package on the environment"}]},
		  "zz-facts-host-path-defect-tool": {"effect": "read", "rebuilds-environment": false, "scope": "environment", "connections": "none",
		    "host-paths": [{"argument": "missing", "kind": "file", "access": "read"}, {"argument": "both", "kind": "folder", "access": "write"},
		      {"argument": "twice", "kind": "file", "access": "read"}, {"argument": "twice", "kind": "file", "access": "write", "or": "anything"}],
		    "not-host-paths": [{"argument": "both", "why": "declared both ways"}, {"argument": "zipFile"}, {"argument": "absent", "why": "not an argument"}]},
		  "zz-facts-host-path-partial-tool": {"effect": "read", "rebuilds-environment": false, "scope": "environment", "connections": "none",
		    "host-paths": [{"argument": "outputFile", "kind": "file"}, {"argument": "source", "kind": "archive", "access": "read"}]},
		  "zz-facts-hint-careless-read-tool": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"},
		  "zz-facts-hint-quiet-rename-tool": {"effect": "change", "rebuilds-environment": false, "scope": "environment", "connections": "none"},
		  "zz-facts-hint-read-only-writer-tool": {"effect": "read", "rebuilds-environment": false, "scope": "environment", "connections": "none",
		    "host-paths": [{"argument": "outputFile", "kind": "file", "access": "write"}]},
		  "zz-facts-hint-unset-tool": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"},
		  "zz-facts-stale-entry": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"}
		}
		""";

	// The same triples for synthetic tool types (static methods, so the SDK builds them without a target), with their
	// facts from SyntheticCatalog.
	private static IReadOnlyList<(string Name, McpServerTool Tool, McpToolFacts Facts)> ReadSynthetic(params Type[] types) {
		IReadOnlyDictionary<string, McpToolFacts> catalog = McpToolFactsReader.Parse(SyntheticCatalog);
		return [.. types
			.SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
			.Where(method => method.GetCustomAttribute<McpServerToolAttribute>() is not null)
			.Select(method => {
				McpServerTool tool = McpServerTool.Create(method, target: null);
				string name = tool.ProtocolTool.Name;
				return (name, tool, catalog.TryGetValue(name, out McpToolFacts facts) ? facts : null);
			})];
	}

	/// <summary>Catalog entries for a tool clio does not serve: a renamed or removed tool must not leave one behind.</summary>
	internal static IReadOnlyList<string> FindStaleEntries(IEnumerable<string> catalogNames, IEnumerable<string> servedNames) =>
		FindStaleEntries(catalogNames.ToDictionary(name => name, _ => (McpToolFacts)null, StringComparer.OrdinalIgnoreCase),
			new Dictionary<string, McpToolFacts>(StringComparer.OrdinalIgnoreCase), servedNames);

	/// <summary>
	/// Catalog entries for a tool clio does not serve, plus entries the tool's own declaration attribute now
	/// sources (a migrated tool must not keep a stale catalog copy: ADR mcp-contract-single-source D2). For such an
	/// entry the failure also says whether the declaration and the entry publish the same facts, so a migration run
	/// with the entry still present shows whether the move was exact before the entry is deleted.
	/// </summary>
	internal static IReadOnlyList<string> FindStaleEntries(IReadOnlyDictionary<string, McpToolFacts> catalog,
		IReadOnlyDictionary<string, McpToolFacts> declarations, IEnumerable<string> servedNames) {
		HashSet<string> served = new(servedNames, StringComparer.OrdinalIgnoreCase);
		List<string> failures = [.. catalog.Keys
			.Where(name => !served.Contains(name))
			.OrderBy(name => name, StringComparer.Ordinal)
			.Select(name => $"mcp-tool-facts.json has an entry for '{name}', which clio does not serve.")];
		foreach (string name in catalog.Keys.Where(declarations.ContainsKey).OrderBy(name => name, StringComparer.Ordinal)) {
			string entry = catalog[name].ToJson().ToJsonString();
			string declared = declarations[name].ToJson().ToJsonString();
			failures.Add(string.Equals(entry, declared, StringComparison.Ordinal)
				? $"mcp-tool-facts.json still holds an entry for '{name}', which declares its facts in code; the two agree, so the move is exact (delete the entry)."
				: $"mcp-tool-facts.json still holds an entry for '{name}', which declares its facts in code, and the two DISAGREE, so the move is not exact (catalog: {entry}; declaration: {declared}).");
		}
		return failures;
	}

	#region Checking routine (runs against the real catalog AND against synthetic tools)

	/// <summary>One readable failure per problem; empty when every tool's facts are complete and consistent.</summary>
	internal static IReadOnlyList<string> FindFactsFailures(
		IEnumerable<(string Name, McpServerTool Tool, McpToolFacts Facts)> tools) {
		List<string> failures = [];
		foreach ((string name, McpServerTool tool, McpToolFacts facts) in tools) {
			if (facts is null) {
				failures.Add($"Tool '{name}' declares no facts ([McpToolDeclaration] on its method; an unmigrated tool's entry in Command/McpServer/Data/mcp-tool-facts.json): a host cannot tell what a call to it does.");
				continue;
			}
			if (facts.UnspecifiedFieldNames.Count > 0) {
				failures.Add($"Tool '{name}' leaves {string.Join(", ", facts.UnspecifiedFieldNames)} unspecified.");
				continue;
			}
			failures.AddRange(FindHintFailures(name, tool, facts));
			failures.AddRange(FindConsistencyFailures(name, facts.Effect, facts.EnvironmentImpact, facts.Connections, string.Empty));
			failures.AddRange(FindArgumentFailures(name, tool, facts));
			failures.AddRange(FindHostPathFailures(name, tool, facts));
		}
		return failures;
	}

	/// <summary>
	/// Tools whose readOnlyHint is false although their facts say they only read and write no host path, each with why
	/// the hint stays the more careful one. Each hands out or drops a credential, which the facts do not count as an
	/// effect (clio's own caches are not one), so a host that trusts the hint asks first.
	/// </summary>
	private static readonly IReadOnlyDictionary<string, string> CarefulReadOnlyHints = new Dictionary<string, string>(StringComparer.Ordinal) {
		["get-identity-assertion"] = "it issues a signed identity assertion for the signed-in user: a credential, though nothing is changed",
		["get-browser-session"] = "it signs in to the environment and keeps the session's cookies in clio's own cache: a credential",
		["clear-browser-session"] = "it deletes the cached browser session from clio's own cache: the next call signs in again"
	};

	/// <summary>
	/// Arguments whose confirmation lets a call overwrite data the environment shares at once: a call that passes one
	/// renames a lookup value for every record that holds it. A tool that takes one is destructiveHint=true, the
	/// (D) marker, unless it is listed in <see cref="ConfirmedLiveOverwrites"/>.
	/// </summary>
	private static readonly IReadOnlyList<string> LiveOverwriteArguments = ["confirm-value-rename"];

	/// <summary>
	/// Tools that take a <see cref="LiveOverwriteArguments"/> argument and stay destructiveHint=false, each with why
	/// (ADR adr-mcp-tool-facts D9). The hint is static, so true would put every call behind destructive consent,
	/// the dry run and the common add-only write included, for an overwrite only an explicit confirmation reaches.
	/// </summary>
	internal static readonly IReadOnlyDictionary<string, string> ConfirmedLiveOverwrites = new Dictionary<string, string>(StringComparer.Ordinal) {
		["modify-dynamic-case-as-new-version"] = "it adds an inactive case version; the one overwrite is a stage value "
			+ "rename, refused by the server without confirm-value-rename, which the description and the guide say to send "
			+ "only after the user's yes to a rename that acts at once for every record (owner's decision, adr-mcp-tool-facts D9)"
	};

	private static IEnumerable<string> FindHintFailures(string name, McpServerTool tool, McpToolFacts facts) {
		ModelContextProtocol.Protocol.ToolAnnotations annotations = tool.ProtocolTool.Annotations;
		bool? readOnlyHint = annotations?.ReadOnlyHint;
		bool? destructiveHint = annotations?.DestructiveHint;
		// An absent hint means MCP's default (read-only false, destructive true, idempotent false, open world true),
		// which is clio's statement only by accident: every tool states all four.
		string[] unset = [.. new (string Hint, bool? Value)[] {
				("readOnlyHint", readOnlyHint), ("destructiveHint", destructiveHint),
				("idempotentHint", annotations?.IdempotentHint), ("openWorldHint", annotations?.OpenWorldHint)
			}.Where(hint => hint.Value is null).Select(hint => hint.Hint)];
		if (unset.Length > 0) {
			yield return $"Tool '{name}' leaves {string.Join(", ", unset)} unset: an absent hint is MCP's default, not clio's statement.";
		}
		// MCP's readOnlyHint is "does not modify its environment": no change on the site and no file written on this
		// machine. The facts say both, so the hint must agree with them in either direction.
		string writtenHostPath = facts.HostPaths
			.Where(path => path.Access != McpHostPathAccess.Read)
			.Select(path => path.Argument)
			.FirstOrDefault();
		bool onlyReads = facts.Effect == McpToolEffect.Read && writtenHostPath is null;
		if (readOnlyHint == true && facts.Effect != McpToolEffect.Read) {
			yield return $"Tool '{name}' is readOnlyHint=true but its effect is {McpToolFacts.Name(facts.Effect)}.";
		}
		if (readOnlyHint == true && writtenHostPath is not null) {
			yield return $"Tool '{name}' is readOnlyHint=true but may write host path '{writtenHostPath}'.";
		}
		if (readOnlyHint == false && onlyReads && !CarefulReadOnlyHints.ContainsKey(name)) {
			yield return $"Tool '{name}' is readOnlyHint=false but its facts say it only reads and writes no host path: the facts miss what it changes, or the hint is wrong.";
		}
		// An absent destructiveHint means true in MCP, so only an explicit false contradicts a destroy.
		if (facts.Effect == McpToolEffect.Destroy && destructiveHint == false) {
			yield return $"Tool '{name}' is destroy but destructiveHint=false: the (D) marker would under-report it.";
		}
		string liveOverwrite = LiveOverwriteArguments.FirstOrDefault(ReadArgumentNames(tool.ProtocolTool.InputSchema).Contains);
		if (liveOverwrite is not null && destructiveHint == false && !ConfirmedLiveOverwrites.ContainsKey(name)) {
			yield return $"Tool '{name}' takes '{liveOverwrite}', which overwrites shared data at once, but is destructiveHint=false: "
				+ "mark it destructive, or list it in ConfirmedLiveOverwrites with why (ADR adr-mcp-tool-facts D9).";
		}
	}

	private static IEnumerable<string> FindConsistencyFailures(
		string name,
		McpToolEffect effect,
		McpToolEnvironmentImpact impact,
		McpToolConnections connections,
		string where) {
		if (effect == McpToolEffect.Read && impact == McpToolEnvironmentImpact.Rebuild) {
			yield return $"Tool '{name}'{where} is a read that rebuilds the environment.";
		}
		if (effect == McpToolEffect.Read && connections == McpToolConnections.Change) {
			yield return $"Tool '{name}'{where} is a read that changes connections.";
		}
	}

	/// <summary>Arguments that make a call only answer what it would do, so true is a read on every tool.</summary>
	private static readonly IReadOnlyList<string> AnswerOnlyArguments = ["resolve-only", "dry-run", "dryRun", "preview"];

	private static IEnumerable<string> FindArgumentFailures(string name, McpServerTool tool, McpToolFacts facts) {
		HashSet<string> arguments = ReadArgumentNames(tool.ProtocolTool.InputSchema);
		foreach (string argument in AnswerOnlyArguments.Where(arguments.Contains)) {
			if (facts.Effect != McpToolEffect.Read && !facts.ByArgument.Any(entry => entry.Argument == argument
				&& entry.Value == "true" && entry.Effect == McpToolEffect.Read)) {
				yield return $"Tool '{name}' takes '{argument}' but has no by-argument entry saying {argument}=true is a read: a host would ask for approval of a call that changes nothing.";
			}
		}
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		HashSet<string> absentDefaults = new(StringComparer.Ordinal);
		foreach (McpToolArgumentFacts entry in facts.ByArgument) {
			string where = $" with {entry.Argument}={entry.Value}";
			if (!arguments.Contains(entry.Argument)) {
				yield return $"Tool '{name}' narrows its facts by '{entry.Argument}', which is not one of its arguments.";
			}
			if (!seen.Add($"{entry.Argument}\u0000{entry.Value}")) {
				yield return $"Tool '{name}' declares{where} twice.";
			}
			if (entry.WhenAbsent && !absentDefaults.Add(entry.Argument)) {
				yield return $"Tool '{name}' marks more than one value of '{entry.Argument}' as its default (when-absent).";
			}
			if (entry.Effect > facts.Effect || entry.EnvironmentImpact > facts.EnvironmentImpact
				|| entry.Scope > facts.Scope || entry.Connections > facts.Connections) {
				yield return $"Tool '{name}'{where} is wider than the tool's own facts, which must be the widest.";
			}
			foreach (string failure in FindConsistencyFailures(name, entry.Effect, entry.EnvironmentImpact, entry.Connections, where)) {
				yield return failure;
			}
		}
	}

	// A name a host would read as a path. An argument with such a name is declared a host path or, with what it is
	// instead, not one; so a host that guesses by name has clio's answer for every argument it would guess on.
	private static readonly Regex PathLikeArgumentName = new(
		"(dir|directory|folder|destination|location|zip)s?$|path|file",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	private static IEnumerable<string> FindHostPathFailures(string name, McpServerTool tool, McpToolFacts facts) {
		HashSet<string> arguments = ReadArgumentNames(tool.ProtocolTool.InputSchema);
		HashSet<string> hostPaths = new(StringComparer.Ordinal);
		HashSet<string> notHostPaths = new(StringComparer.Ordinal);
		foreach (McpToolHostPath path in facts.HostPaths) {
			if (!arguments.Contains(path.Argument)) {
				yield return $"Tool '{name}' declares host path '{path.Argument}', which is not one of its arguments.";
			}
			if (!hostPaths.Add(path.Argument)) {
				yield return $"Tool '{name}' declares host path '{path.Argument}' twice.";
			}
			if (path.Or is not (null or McpToolHostPath.OrName or McpToolHostPath.OrUrl)) {
				yield return $"Tool '{name}' says host path '{path.Argument}' may instead be '{path.Or}', which is neither '{McpToolHostPath.OrName}' nor '{McpToolHostPath.OrUrl}'.";
			}
		}
		foreach (McpToolNotHostPath notPath in facts.NotHostPaths) {
			if (!arguments.Contains(notPath.Argument)) {
				yield return $"Tool '{name}' declares '{notPath.Argument}' not a host path, but it is not one of its arguments.";
			}
			if (!notHostPaths.Add(notPath.Argument)) {
				yield return $"Tool '{name}' declares '{notPath.Argument}' not a host path twice.";
			}
			if (hostPaths.Contains(notPath.Argument)) {
				yield return $"Tool '{name}' declares '{notPath.Argument}' both a host path and not one.";
			}
			if (string.IsNullOrWhiteSpace(notPath.Why)) {
				yield return $"Tool '{name}' declares '{notPath.Argument}' not a host path without saying what it is instead (why).";
			}
		}
		foreach (string argument in arguments
			.Where(argument => PathLikeArgumentName.IsMatch(argument)
				&& !hostPaths.Contains(argument) && !notHostPaths.Contains(argument))
			.OrderBy(argument => argument, StringComparer.Ordinal)) {
			yield return $"Tool '{name}' has the argument '{argument}', whose name reads like a path: declare it under host-paths or, with what it is instead, under not-host-paths.";
		}
	}

	// The names a caller writes: the top-level arguments and, for an args-record tool, the record's members.
	private static HashSet<string> ReadArgumentNames(JsonElement schema) {
		HashSet<string> names = new(StringComparer.Ordinal);
		if (!schema.TryGetProperty("properties", out JsonElement properties) || properties.ValueKind != JsonValueKind.Object) {
			return names;
		}
		foreach (JsonProperty property in properties.EnumerateObject()) {
			names.Add(property.Name);
			if (property.Value.ValueKind == JsonValueKind.Object
				&& property.Value.TryGetProperty("properties", out JsonElement members)
				&& members.ValueKind == JsonValueKind.Object) {
				foreach (JsonProperty member in members.EnumerateObject()) {
					names.Add(member.Name);
				}
			}
		}
		return names;
	}

	#endregion

	[Test]
	[Category("Unit")]
	[Description("Every enabled MCP tool declares all four facts, agrees with its standard readOnlyHint/destructiveHint, " +
		"narrows its facts only by its own arguments and only downwards, and the catalog names no tool clio does not serve. " +
		"A new tool without a catalog entry fails here.")]
	public void EveryEnabledTool_ShouldDeclareCompleteAndConsistentFacts() {
		// Arrange
		IReadOnlyList<(string Name, McpServerTool Tool, McpToolFacts Facts)> catalog = ReadCatalog();

		// Act
		IReadOnlyList<string> failures = [
			.. FindFactsFailures(catalog),
			.. FindStaleEntries(McpToolFactsReader.Catalog, ReadDeclarations(), catalog.Select(entry => entry.Name))
		];

		// Assert
		catalog.Count.Should().BeGreaterThan(200,
			because: "clio serves about 250 tools; a collapse would mean discovery broke, which would make this check vacuous");
		failures.Should().BeEmpty(
			because: "a host decides how to treat a call from these facts, so every tool must declare them and they must not contradict the standard hints");
	}

	[Test]
	[Category("Unit")]
	[Description("Every listed exception to the live-overwrite rule is still true: the tool is served, takes the confirmation argument, is a change, and is destructiveHint=false; a stale entry would excuse a tool that no longer needs it.")]
	public void ConfirmedLiveOverwrites_ShouldNameServedNonDestructiveChanges_ThatTakeTheConfirmation() {
		// Arrange
		Dictionary<string, (McpServerTool Tool, McpToolFacts Facts)> served = ReadCatalog()
			.ToDictionary(entry => entry.Name, entry => (entry.Tool, entry.Facts), StringComparer.Ordinal);

		// Act
		List<string> stale = [];
		foreach (string name in ConfirmedLiveOverwrites.Keys) {
			if (!served.TryGetValue(name, out (McpServerTool Tool, McpToolFacts Facts) entry)) {
				stale.Add($"'{name}' is not served");
				continue;
			}
			if (!LiveOverwriteArguments.Any(ReadArgumentNames(entry.Tool.ProtocolTool.InputSchema).Contains)) {
				stale.Add($"'{name}' takes no live-overwrite confirmation");
			}
			if (entry.Facts?.Effect != McpToolEffect.Change || entry.Tool.ProtocolTool.Annotations?.DestructiveHint != false) {
				stale.Add($"'{name}' is not a non-destructive change");
			}
		}

		// Assert
		ConfirmedLiveOverwrites.Should().NotBeEmpty(because: "the list records the one exception the facts ADR names");
		stale.Should().BeEmpty(because: "an exception that no longer holds must be removed, not kept as a silent excuse");
	}

	[Test]
	[Category("Unit")]
	[Description("The checking routine has teeth: over synthetic tools it reports a missing declaration, a partial one, a " +
		"destroy marked non-destructive, a read-only hint on a change, and argument entries that are unknown or wider than " +
		"the tool, and stays silent about a correct tool.")]
	public void FactsRoutine_ShouldReportEachKindOfDefect_WhenRunOverSyntheticTools() {
		// Arrange
		IReadOnlyList<(string Name, McpServerTool Tool, McpToolFacts Facts)> synthetic = ReadSynthetic(
			typeof(DeclaredFixtureTool),
			typeof(UndeclaredFixtureTool),
			typeof(PartialFixtureTool),
			typeof(HintContradictionFixtureTool),
			typeof(WideArgumentFixtureTool));

		// Act
		IReadOnlyList<string> failures = FindFactsFailures(synthetic);

		// Assert
		synthetic.Should().HaveCount(5, because: "every synthetic tool must be discovered, or this proof is itself vacuous");
		failures.Should().ContainSingle(failure => failure.Contains(UndeclaredFixtureTool.ToolName, StringComparison.Ordinal),
			because: "a tool with no catalog entry must be reported");
		failures.Should().ContainSingle(failure => failure.Contains(PartialFixtureTool.ToolName, StringComparison.Ordinal)
				&& failure.Contains(nameof(McpToolFacts.Connections), StringComparison.Ordinal),
			because: "a declaration that leaves a field out must be reported, naming the field");
		failures.Should().Contain(failure => failure.Contains(HintContradictionFixtureTool.ToolName, StringComparison.Ordinal)
				&& failure.Contains("destructiveHint=false", StringComparison.Ordinal),
			because: "a destroy whose hint says non-destructive would hide it from the (D) marker");
		failures.Should().Contain(failure => failure.Contains(WideArgumentFixtureTool.ToolName, StringComparison.Ordinal)
				&& failure.Contains("not one of its arguments", StringComparison.Ordinal),
			because: "an entry on an argument the tool does not take can never match a call");
		failures.Should().Contain(failure => failure.Contains(WideArgumentFixtureTool.ToolName, StringComparison.Ordinal)
				&& failure.Contains("wider than the tool", StringComparison.Ordinal),
			because: "an entry must only narrow, so a host that ignores entries is never less careful than one that reads them");
		failures.Should().NotContain(failure => failure.Contains(DeclaredFixtureTool.ToolName, StringComparison.Ordinal),
			because: "a correct declaration is not a failure, otherwise the routine would prove nothing");
	}

	[Test]
	[Category("Unit")]
	[Description("The MCP hint check has teeth: over synthetic tools it reports a readOnlyHint=false on a tool whose facts " +
		"say it only reads, a readOnlyHint=true on a tool that writes a file on this machine, and hints left unset, and stays " +
		"silent about a tool whose hints agree with its facts.")]
	public void FactsRoutine_ShouldReportHintsThatDisagreeWithFacts_WhenRunOverSyntheticTools() {
		// Arrange
		IReadOnlyList<(string Name, McpServerTool Tool, McpToolFacts Facts)> synthetic = ReadSynthetic(
			typeof(CarelessReadFixtureTool),
			typeof(ReadOnlyWriterFixtureTool),
			typeof(UnsetHintsFixtureTool),
			typeof(HostPathDeclaredFixtureTool),
			typeof(QuietRenameFixtureTool));

		// Act
		IReadOnlyList<string> failures = FindFactsFailures(synthetic);

		// Assert
		synthetic.Should().HaveCount(5, because: "every synthetic tool must be discovered, or this proof is itself vacuous");
		failures.Should().ContainSingle(failure => failure.Contains(QuietRenameFixtureTool.ToolName, StringComparison.Ordinal))
			.Which.Should().Contain("takes 'confirm-value-rename', which overwrites shared data at once, but is destructiveHint=false",
				because: "a confirmed rename overwrites a value every record shares, which the (D) marker exists to show");
		failures.Should().ContainSingle(failure => failure.Contains(CarelessReadFixtureTool.ToolName, StringComparison.Ordinal))
			.Which.Should().Contain("readOnlyHint=false but its facts say it only reads",
				because: "a host that trusts the hint would ask before a call that changes nothing, or the facts hide a change");
		failures.Should().ContainSingle(failure => failure.Contains(ReadOnlyWriterFixtureTool.ToolName, StringComparison.Ordinal))
			.Which.Should().Contain("readOnlyHint=true but may write host path 'outputFile'",
				because: "a file written on this machine modifies its environment, which MCP's read-only hint denies");
		failures.Should().ContainSingle(failure => failure.Contains(UnsetHintsFixtureTool.ToolName, StringComparison.Ordinal))
			.Which.Should().Contain("destructiveHint, idempotentHint, openWorldHint unset",
				because: "an absent hint is MCP's default, which clio never chose");
		failures.Should().NotContain(failure => failure.Contains(HostPathDeclaredFixtureTool.ToolName, StringComparison.Ordinal),
			because: "a tool that writes a host path and is not read-only agrees with its facts");
	}

	[Test]
	[Category("Unit")]
	[Description("Over a synthetic tool the routine reports an answer-only argument (preview) without a read entry, and stays silent about the one that has it (dry-run).")]
	public void FactsRoutine_ShouldReportAnAnswerOnlyArgument_WithoutAReadEntry() {
		// Arrange
		IReadOnlyList<(string Name, McpServerTool Tool, McpToolFacts Facts)> synthetic = ReadSynthetic(typeof(AnswerOnlyFixtureTool));

		// Act
		IReadOnlyList<string> failures = FindFactsFailures(synthetic);

		// Assert
		failures.Should().ContainSingle(because: "only one of its two answer-only arguments is undeclared")
			.Which.Should().Contain("takes 'preview' but has no by-argument entry",
				because: "a host would ask for approval of a call that changes nothing");
	}

	[TestCase("create-app")]
	[TestCase("create-app-section")]
	[TestCase("create-business-process")]
	[Category("Unit")]
	[Description("A resolve-only=true call of the create tools is a read that neither builds nor restarts the environment, although the real call of two of them does.")]
	public void ResolveOnly_ShouldBeAReadWithoutARebuild(string toolName) {
		// Act
		McpToolFacts facts = McpToolFactsReader.Declared[toolName];

		// Assert
		McpToolArgumentFacts entry = facts.ByArgument.Should().ContainSingle(
			candidate => candidate.Argument == "resolve-only" && candidate.Value == "true",
			because: "resolve-only writes nothing, so a host needs no change approval for it").Which;
		entry.Effect.Should().Be(McpToolEffect.Read, because: "the call only reads");
		entry.EnvironmentImpact.Should().Be(McpToolEnvironmentImpact.None, because: "a call that writes nothing builds nothing");
	}

	[Test]
	[Category("Unit")]
	[Description("The host-path check has teeth: over synthetic tools it reports an argument whose name reads like a " +
		"path and is declared neither way, a declaration on an argument the tool does not take, one made twice or both " +
		"ways, an unknown alternative to a path, a not-host-path without its reason, and a host path that leaves out or misspells its kind or access; " +
		"and stays silent about a tool that declares its paths and its look-alike.")]
	public void FactsRoutine_ShouldReportHostPathDefects_WhenRunOverSyntheticTools() {
		// Arrange
		IReadOnlyList<(string Name, McpServerTool Tool, McpToolFacts Facts)> synthetic = ReadSynthetic(
			typeof(HostPathDeclaredFixtureTool),
			typeof(HostPathDefectFixtureTool),
			typeof(HostPathPartialFixtureTool));

		// Act
		IReadOnlyList<string> failures = FindFactsFailures(synthetic);
		string[] defects = [.. failures.Where(failure => failure.Contains(HostPathDefectFixtureTool.ToolName, StringComparison.Ordinal))];

		// Assert
		synthetic.Should().HaveCount(3, because: "every synthetic tool must be discovered, or this proof is itself vacuous");
		defects.Should().Contain(failure => failure.Contains("'outputFile', whose name reads like a path", StringComparison.Ordinal),
			because: "an argument a host would read as a path must be declared one way or the other, so a new tool cannot hide one");
		defects.Should().Contain(failure => failure.Contains("host path 'missing', which is not one of its arguments", StringComparison.Ordinal),
			because: "a host path on an argument the tool does not take can never match a call");
		defects.Should().Contain(failure => failure.Contains("'absent' not a host path, but it is not one of its arguments", StringComparison.Ordinal),
			because: "a not-host-path on an argument the tool does not take is a leftover of a rename");
		defects.Should().Contain(failure => failure.Contains("host path 'twice' twice", StringComparison.Ordinal),
			because: "two declarations of one argument can disagree, and a host would read either");
		defects.Should().Contain(failure => failure.Contains("may instead be 'anything'", StringComparison.Ordinal),
			because: "a host acts on the alternative by its name, so an unknown one tells it nothing");
		defects.Should().Contain(failure => failure.Contains("'both' both a host path and not one", StringComparison.Ordinal),
			because: "an argument is a host path or it is not");
		defects.Should().Contain(failure => failure.Contains("'zipFile' not a host path without saying what it is instead", StringComparison.Ordinal),
			because: "the reason is what a reviewer checks the exemption against");
		failures.Should().ContainSingle(failure => failure.Contains(HostPathPartialFixtureTool.ToolName, StringComparison.Ordinal))
			.Which.Should().Contain("host path outputFile: Access", because: "a host path that leaves its access out says nothing a host can act on")
			.And.Contain("host path source: Kind", because: "a misspelled kind reads back as unspecified instead of a plausible default");
		failures.Should().NotContain(failure => failure.Contains(HostPathDeclaredFixtureTool.ToolName, StringComparison.Ordinal),
			because: "a tool that declares its host paths and its look-alike is correct");
	}

	[Test]
	[Category("Unit")]
	[Description("A catalog entry for a tool clio does not serve is reported, so a renamed or removed tool cannot leave a stale entry.")]
	public void StaleEntryRoutine_ShouldReportAnEntryForAToolClioDoesNotServe() {
		// Arrange
		IReadOnlyDictionary<string, McpToolFacts> catalog = McpToolFactsReader.Parse(SyntheticCatalog);

		// Act
		IReadOnlyList<string> failures = FindStaleEntries(catalog.Keys, [DeclaredFixtureTool.ToolName, PartialFixtureTool.ToolName,
			HintContradictionFixtureTool.ToolName, WideArgumentFixtureTool.ToolName, HostPathDeclaredFixtureTool.ToolName,
			HostPathDefectFixtureTool.ToolName, HostPathPartialFixtureTool.ToolName, CarelessReadFixtureTool.ToolName,
			ReadOnlyWriterFixtureTool.ToolName, UnsetHintsFixtureTool.ToolName, QuietRenameFixtureTool.ToolName, AnswerOnlyFixtureTool.ToolName]);

		// Assert
		failures.Should().ContainSingle(because: "only the stale entry names a tool that is not served")
			.Which.Should().Contain("zz-facts-stale-entry", because: "the failure must name the entry to remove");
	}

	[Test]
	[Category("Unit")]
	[Description("A catalog entry for a tool that declares its facts in code is reported, and the failure says whether the two agree, so a migration run with the entry still present shows whether the move was exact.")]
	public void StaleEntryRoutine_ShouldReportACatalogCopyOfADeclaredTool_AndSayWhetherTheyAgree() {
		// Arrange
		IReadOnlyDictionary<string, McpToolFacts> catalog = McpToolFactsReader.Parse("""
			{
			  "zz-moved-exactly": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"},
			  "zz-moved-wrongly": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"},
			  "zz-not-moved": {"effect": "read", "rebuilds-environment": false, "scope": "local", "connections": "none"}
			}
			""");
		Dictionary<string, McpToolFacts> declarations = new(StringComparer.OrdinalIgnoreCase) {
			["zz-moved-exactly"] = catalog["zz-moved-exactly"],
			["zz-moved-wrongly"] = new McpToolFacts(McpToolEffect.Change, McpToolEnvironmentImpact.None, McpToolScope.Local,
				McpToolConnections.None, [], [], [])
		};

		// Act
		IReadOnlyList<string> failures = FindStaleEntries(catalog, declarations, catalog.Keys);

		// Assert
		failures.Should().HaveCount(2, because: "both migrated tools keep a catalog copy and the unmigrated one is correct");
		failures.Should().ContainSingle(failure => failure.Contains("'zz-moved-exactly'", StringComparison.Ordinal))
			.Which.Should().Contain("the two agree", because: "an identical copy proves the move exact and only needs deleting");
		failures.Should().ContainSingle(failure => failure.Contains("'zz-moved-wrongly'", StringComparison.Ordinal))
			.Which.Should().Contain("DISAGREE", because: "a copy that differs means the declaration does not say what the entry said")
			.And.Contain("\"effect\":\"change\"", because: "the failure shows the declared value next to the catalog's");
		failures.Should().NotContain(failure => failure.Contains("'zz-not-moved'", StringComparison.Ordinal),
			because: "an unmigrated tool's catalog entry is its only source and is not stale");
	}

	[Test]
	[Category("Unit")]
	[Description("The JSON facts catalog can only shrink: every name in it is pinned in Fixtures/mcp-tool-facts-catalog-names.json, " +
		"so a new tool must declare its facts with [McpToolDeclaration] instead of adding a catalog entry.")]
	public void FactsCatalog_ShouldOnlyShrink_SoNewToolsDeclareByAttribute() {
		// Arrange
		using JsonDocument pinned = JsonDocument.Parse(System.IO.File.ReadAllBytes(System.IO.Path.Combine(
			TestContext.CurrentContext.TestDirectory, "Command", "McpServer", "Fixtures", "mcp-tool-facts-catalog-names.json")));
		HashSet<string> pinnedNames = new(pinned.RootElement.EnumerateArray().Select(name => name.GetString()), StringComparer.Ordinal);

		// Act
		string[] added = [.. McpToolFactsReader.Catalog.Keys.Where(name => !pinnedNames.Contains(name)).OrderBy(name => name, StringComparer.Ordinal)];

		// Assert
		pinnedNames.Should().NotBeEmpty(because: "an empty pin would make this check vacuous");
		added.Should().BeEmpty(
			because: "a new tool declares its facts with [McpToolDeclaration] on its own method (docs/knowledge/McpServer/a-tool-declares-its-facts-on-its-own-method.md); " +
				"the catalog only loses entries as tools migrate — remove a migrated name from the fixture too");
	}

	[Test]
	[Category("Unit")]
	[Description("A deprecated tool name registered as its own method declares exactly the facts of the tool it delegates to.")]
	public void MethodLevelAliases_ShouldDeclareTheFactsOfTheirCanonicalTool() {
		// Arrange
		IReadOnlyDictionary<string, McpToolFacts> declared = McpToolFactsReader.Declared;

		// Act & Assert
		foreach ((string alias, string canonical) in MethodLevelAliasPairs) {
			declared.Should().ContainKey(alias, because: $"the alias '{alias}' is still served and needs facts");
			declared.Should().ContainKey(canonical, because: $"the canonical tool '{canonical}' needs facts");
			declared[alias].ToJson().ToJsonString().Should().Be(declared[canonical].ToJson().ToJsonString(),
				because: $"'{alias}' runs the same code as '{canonical}', so a host must treat both the same");
		}
	}

	[McpServerToolType]
	private static class HostPathDeclaredFixtureTool {
		internal const string ToolName = "zz-facts-host-path-declared-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool that declares its host paths, one under a name that does not read like a path, and its look-alike.")]
		public static string Run(string outputFile, string source, string filePath) => outputFile + source + filePath;
	}

	[McpServerToolType]
	private static class HostPathDefectFixtureTool {
		internal const string ToolName = "zz-facts-host-path-defect-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool with an undeclared path-like argument and host-path declarations that are unknown, doubled, contradictory or unexplained.")]
		public static string Run(string outputFile, string both, string twice, string zipFile) => outputFile + both + twice + zipFile;
	}

	[McpServerToolType]
	private static class HostPathPartialFixtureTool {
		internal const string ToolName = "zz-facts-host-path-partial-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool whose host paths leave out an access and misspell a kind.")]
		public static string Run(string outputFile, string source) => outputFile + source;
	}

	[McpServerToolType]
	private static class DeclaredFixtureTool {
		internal const string ToolName = "zz-facts-declared-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Correctly declared synthetic tool.")]
		public static string Run(string action) => action;
	}

	[McpServerToolType]
	private static class UndeclaredFixtureTool {
		internal const string ToolName = "zz-facts-undeclared-tool";

		[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool with no catalog entry.")]
		public static string Run() => "undeclared";
	}

	[McpServerToolType]
	private static class PartialFixtureTool {
		internal const string ToolName = "zz-facts-partial-tool";

		[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool that leaves Connections out.")]
		public static string Run() => "partial";
	}

	[McpServerToolType]
	private static class HintContradictionFixtureTool {
		internal const string ToolName = "zz-facts-hint-contradiction-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic destroy whose hint says it is not destructive.")]
		public static string Run() => "contradiction";
	}

	[McpServerToolType]
	private static class WideArgumentFixtureTool {
		internal const string ToolName = "zz-facts-wide-argument-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool whose argument entries are unknown or wider than the tool.")]
		public static string Run(string mode) => mode;
	}

	[McpServerToolType]
	private static class AnswerOnlyFixtureTool {
		internal const string ToolName = "zz-facts-answer-only-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool with two answer-only arguments, one of them undeclared.")]
		public static string Run(AnswerOnlyFixtureArgs args) => $"{args.DryRun}{args.Preview}";
	}

	private sealed record AnswerOnlyFixtureArgs(
		[property: System.Text.Json.Serialization.JsonPropertyName("dry-run")] bool? DryRun,
		[property: System.Text.Json.Serialization.JsonPropertyName("preview")] bool? Preview);

	[McpServerToolType]
	private static class QuietRenameFixtureTool {
		internal const string ToolName = "zz-facts-hint-quiet-rename-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool that takes a live-overwrite confirmation but is not marked destructive.")]
		public static string Run(QuietRenameArgs args) => args.ConfirmValueRename.ToString();
	}

	private sealed record QuietRenameArgs(
		[property: System.Text.Json.Serialization.JsonPropertyName("confirm-value-rename")] bool ConfirmValueRename = false);

	[McpServerToolType]
	private static class CarelessReadFixtureTool {
		internal const string ToolName = "zz-facts-hint-careless-read-tool";

		[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic tool whose facts say it only reads, while its hint says it changes something.")]
		public static string Run() => "careless";
	}

	[McpServerToolType]
	private static class ReadOnlyWriterFixtureTool {
		internal const string ToolName = "zz-facts-hint-read-only-writer-tool";

		[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
		[System.ComponentModel.Description("Synthetic read-only tool that writes a file on this machine.")]
		public static string Run(string outputFile) => outputFile;
	}

	[McpServerToolType]
	private static class UnsetHintsFixtureTool {
		internal const string ToolName = "zz-facts-hint-unset-tool";

		[McpServerTool(Name = ToolName, ReadOnly = true)]
		[System.ComponentModel.Description("Synthetic tool that states only its read-only hint.")]
		public static string Run() => "unset";
	}
}
