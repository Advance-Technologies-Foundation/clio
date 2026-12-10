using System;
using System.Collections.Generic;
using System.Reflection;

namespace Clio.Command.McpServer;

/// <summary>
/// The tool's ONE declaration of its mechanical facts: what the call does at most (<see cref="Effect"/>,
/// <see cref="Scope"/>, <see cref="Connections"/>, <see cref="RebuildsEnvironment"/>), which arguments name a file
/// or folder on the machine clio runs on (<see cref="HostPaths"/>), which arguments only read like a path
/// (<see cref="NotHostPaths"/>), and the tool's posture on the HTTP credential-passthrough edge
/// (<see cref="Passthrough"/>).
/// </summary>
/// <remarks>
/// <para>
/// Prototype of the single-source contract (spec/adr/adr-mcp-contract-single-source.md): the attribute sits
/// NEXT TO the tool method it declares, so a tool carries its facts where a reviewer reads its behaviour.
/// <see cref="McpToolFactsReader"/> resolves an attribute declaration FIRST and falls back to the shipped
/// catalog (<c>Data/mcp-tool-facts.json</c>) for tools that have not migrated yet; a coverage test fails when
/// the two disagree, and the catalog is deleted by the PR that migrates the last tool.
/// </para>
/// <para>
/// Curated prose (flows, examples, anti-patterns, per-field warnings) is NOT declared here: it is authored
/// value in <c>ToolContractGetTool</c>, not duplication of the code.
/// </para>
/// <para>
/// Attribute arguments must be compile-time constants, so the host-path lists use a parallel-array convention:
/// <see cref="HostPathArguments"/> / <see cref="HostPathKinds"/> / <see cref="HostPathAccesses"/> /
/// <see cref="HostPathLists"/> / <see cref="HostPathOrs"/> carry one entry per host path at the same index
/// (a null <c>Or</c> entry means "always a path"; an empty <c>Lists</c> entry means false).
/// <see cref="NotHostPathArguments"/> / <see cref="NotHostPathWhys"/> follow the same convention.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class McpToolDeclarationAttribute : Attribute {

	/// <summary>What the call does, at most. <see cref="McpToolEffect.Unspecified"/> leaves it undeclared.</summary>
	public McpToolEffect Effect { get; set; }

	/// <summary>
	/// Whether the call builds or restarts the environment it names. An attribute argument cannot be a
	/// nullable bool, so EVERY declaration must state it explicitly; there is no default.
	/// </summary>
	public bool RebuildsEnvironment { get; set; }

	/// <summary>The widest place the call reads or changes.</summary>
	public McpToolScope Scope { get; set; }

	/// <summary>Whether the call shows or changes clio's connections.</summary>
	public McpToolConnections Connections { get; set; }

	/// <summary>
	/// The argument names whose value directs clio to a file or folder on this machine, one per index with
	/// <see cref="HostPathKinds"/> / <see cref="HostPathAccesses"/> / <see cref="HostPathLists"/> / <see cref="HostPathOrs"/>.
	/// </summary>
	public string[] HostPathArguments { get; set; }

	/// <summary>Whether each <see cref="HostPathArguments"/> entry names a file, a folder, or either.</summary>
	public McpHostPathKind[] HostPathKinds { get; set; }

	/// <summary>What clio does at each <see cref="HostPathArguments"/> entry, at most.</summary>
	public McpHostPathAccess[] HostPathAccesses { get; set; }

	/// <summary>Whether each host-path value holds several paths. Defaults to false per entry.</summary>
	public bool[] HostPathLists { get; set; }

	/// <summary>
	/// What each host-path value may be instead of a path: <see cref="McpToolHostPath.OrName"/>,
	/// <see cref="McpToolHostPath.OrUrl"/>, or null when it is always a path.
	/// </summary>
	public string[] HostPathOrs { get; set; }

	/// <summary>The argument names whose value reads like a path but is not one on this machine.</summary>
	public string[] NotHostPathArguments { get; set; }

	/// <summary>What each <see cref="NotHostPathArguments"/> value is instead, same index.</summary>
	public string[] NotHostPathWhys { get; set; }

	/// <summary>
	/// The tool's posture on the HTTP credential-passthrough edge, for the passthrough classification test:
	/// <see cref="McpToolPassthroughClassification.Routed"/> (routes through the resolver), <c>NotApplicable</c>
	/// (the axis does not apply — the tool refuses passthrough up front or never touches Creatio), or
	/// <see cref="McpToolPassthroughClassification.Unspecified"/> (the test registry decides).
	/// </summary>
	public McpToolPassthroughClassification Passthrough { get; set; }

	/// <summary>
	/// Projects this attribute into the published <see cref="McpToolFacts"/> shape, ordered by argument exactly
	/// as the catalog parser orders it, so a migrated tool and a catalog entry of the same facts are equal.
	/// </summary>
	/// <param name="attribute">The attribute instance.</param>
	/// <returns>The facts the declaration states.</returns>
	public McpToolFacts ToFacts() {
		IReadOnlyList<McpToolHostPath> paths = BuildHostPaths();
		IReadOnlyList<McpToolNotHostPath> notPaths = BuildNotHostPaths();
		return new McpToolFacts(Effect,
			RebuildsEnvironment ? McpToolEnvironmentImpact.Rebuild : McpToolEnvironmentImpact.None,
			Scope, Connections, [], paths, notPaths);
	}

	private IReadOnlyList<McpToolHostPath> BuildHostPaths() {
		string[] arguments = HostPathArguments ?? [];
		McpHostPathKind[] kinds = HostPathKinds ?? [];
		McpHostPathAccess[] accesses = HostPathAccesses ?? [];
		bool[] lists = HostPathLists ?? [];
		string[] ors = HostPathOrs ?? [];
		McpToolHostPath[] paths = new McpToolHostPath[arguments.Length];
		for (int index = 0; index < arguments.Length; index++) {
			paths[index] = new McpToolHostPath(arguments[index],
				index < kinds.Length ? kinds[index] : McpHostPathKind.Unspecified,
				index < accesses.Length ? accesses[index] : McpHostPathAccess.Unspecified,
				index < lists.Length && lists[index],
				index < ors.Length ? ors[index] : null);
		}
		Array.Sort(paths, static (left, right) => StringComparer.Ordinal.Compare(left.Argument, right.Argument));
		return paths;
	}

	private IReadOnlyList<McpToolNotHostPath> BuildNotHostPaths() {
		string[] arguments = NotHostPathArguments ?? [];
		string[] whys = NotHostPathWhys ?? [];
		McpToolNotHostPath[] paths = new McpToolNotHostPath[arguments.Length];
		for (int index = 0; index < arguments.Length; index++) {
			paths[index] = new McpToolNotHostPath(arguments[index], index < whys.Length ? whys[index] : null);
		}
		Array.Sort(paths, static (left, right) => StringComparer.Ordinal.Compare(left.Argument, right.Argument));
		return paths;
	}
}

/// <summary>
/// A tool method's posture on the HTTP credential-passthrough edge, as its own
/// <see cref="McpToolDeclarationAttribute"/> declares it: the values of the passthrough classification test's
/// registry, expressed on the declaration so a migrated tool stops keeping a parallel copy.
/// </summary>
public enum McpToolPassthroughClassification {
	/// <summary>No posture declared on the attribute; the test registry decides.</summary>
	Unspecified = 0,

	/// <summary>
	/// Audited class c1/c2/matrix tool: its Creatio-reaching paths route through <c>IToolCommandResolver</c>.
	/// </summary>
	Routed = 1,

	/// <summary>
	/// The passthrough axis does not apply: the tool refuses passthrough up front, or never touches Creatio.
	/// </summary>
	NotApplicable = 2
}

/// <summary>
/// Reads the <see cref="McpToolDeclarationAttribute"/> of a tool method, when it carries one.
/// </summary>
public static class McpToolDeclarationReader {

	/// <summary>
	/// Returns the declared facts of <paramref name="toolMethod"/>, or <see langword="null"/> when the method
	/// carries no declaration attribute.
	/// </summary>
	/// <param name="toolMethod">The method bearing <c>[McpServerTool(Name = …)]</c>.</param>
	/// <returns>The projected facts, or null.</returns>
	public static McpToolFacts TryGetFacts(MethodInfo toolMethod) {
		ArgumentNullException.ThrowIfNull(toolMethod);
		return toolMethod.GetCustomAttribute<McpToolDeclarationAttribute>()?.ToFacts();
	}
}