using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Clio.Command.McpServer;

/// <summary>
/// The tool's ONE declaration of its mechanical facts: what the call does at most (<see cref="Effect"/> and
/// its <see cref="RebuildsEnvironment"/> / <see cref="Scope"/> / <see cref="Connections"/> companions), and the
/// tool's posture on the HTTP credential-passthrough edge (<see cref="Passthrough"/>). Which arguments name a
/// file or folder on the machine clio runs on (<see cref="McpToolHostPathFactAttribute"/>), which arguments only
/// read like a path (<see cref="McpToolNotHostPathFactAttribute"/>) and which argument values narrow the
/// tool-level facts (<see cref="McpToolArgumentFactAttribute"/>) are repeated attributes beside it.
/// </summary>
/// <remarks>
/// <para>
/// Prototype of the single-source contract (spec/adr/adr-mcp-contract-single-source.md): the attributes sit
/// NEXT TO the tool method they declare, so a tool carries its facts where a reviewer reads its behaviour.
/// <see cref="McpToolDeclarationReader"/> projects them, and <see cref="McpToolFactsReader"/> resolves a
/// declaration FIRST and falls back to the shipped catalog (<c>Data/mcp-tool-facts.json</c>) for tools that
/// have not migrated yet; the catalog is deleted by the PR that migrates the last tool.
/// </para>
/// <para>
/// Curated prose (flows, examples, anti-patterns, per-field warnings) is NOT declared here: it is authored
/// value in <c>ToolContractGetTool</c>, not duplication of the code.
/// </para>
/// <para>
/// An attribute argument is a constant, a typeof, or an array of an attribute parameter type — never an
/// arbitrary attribute instance — so every list axis is a repeated attribute on the tool method
/// (<see cref="AttributeUsageAttribute.AllowMultiple"/>), one per entry: a nested shape per fact, no parallel
/// arrays to misalign. The coverage test fails on an <c>Unspecified</c> value left undeclared on any of them.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class McpToolDeclarationAttribute : Attribute {

	/// <summary>What the call does, at most. <see cref="McpToolEffect.Unspecified"/> leaves it undeclared; the coverage test fails on it.</summary>
	public McpToolEffect Effect { get; set; }

	/// <summary>Whether the call builds or restarts the environment it names. <see cref="McpToolEnvironmentImpact.Unspecified"/> leaves it undeclared; the coverage test fails on it.</summary>
	public McpToolEnvironmentImpact RebuildsEnvironment { get; set; }

	/// <summary>The widest place the call reads or changes. <see cref="McpToolScope.Unspecified"/> leaves it undeclared; the coverage test fails on it.</summary>
	public McpToolScope Scope { get; set; }

	/// <summary>Whether the call shows or changes clio's connections. <see cref="McpToolConnections.Unspecified"/> leaves it undeclared; the coverage test fails on it.</summary>
	public McpToolConnections Connections { get; set; }

	/// <summary>
	/// The tool's posture on the HTTP credential-passthrough edge, read by the passthrough classification
	/// guard. The values are the guard's own classifications (see <see cref="McpToolPassthroughClassification"/>);
	/// <see cref="McpToolPassthroughClassification.Unspecified"/> leaves it undeclared, and the guard then fails
	/// unless a registry row covers the tool.
	/// </summary>
	public McpToolPassthroughClassification Passthrough { get; set; }
}

/// <summary>
/// One argument whose value names a file or folder on the machine clio runs on: a repeated declaration
/// attribute on the tool method, one per argument.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class McpToolHostPathFactAttribute : Attribute {

	/// <summary>Initializes the declaration for one argument.</summary>
	/// <param name="argument">The argument's name as a caller writes it: inside <c>args</c> for an args-record tool, the parameter name otherwise.</param>
	public McpToolHostPathFactAttribute(string argument) => Argument = argument;

	/// <summary>The argument's name as a caller writes it.</summary>
	public string Argument { get; }

	/// <summary>Whether it names a file, a folder, or either.</summary>
	public McpHostPathKind Kind { get; set; }

	/// <summary>What clio does there, at most.</summary>
	public McpHostPathAccess Access { get; set; }

	/// <summary>Whether the value holds several paths.</summary>
	public bool List { get; set; }

	/// <summary>
	/// What the value may be instead of a path: <see cref="McpToolHostPath.OrName"/>,
	/// <see cref="McpToolHostPath.OrUrl"/>, or <see langword="null"/> when it is always a path.
	/// </summary>
	public string Or { get; set; }

	/// <summary>Projects this declaration into the published <see cref="McpToolHostPath"/> record.</summary>
	/// <returns>The host-path record.</returns>
	public McpToolHostPath ToRecord() => new(Argument, Kind, Access, List, Or);
}

/// <summary>
/// One argument whose name reads like a path but whose value is not a path on this machine: a repeated
/// declaration attribute on the tool method, one per argument.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class McpToolNotHostPathFactAttribute : Attribute {

	/// <summary>Initializes the declaration for one argument.</summary>
	/// <param name="argument">The argument's name as a caller writes it.</param>
	/// <param name="why">What the value is instead: a URL, a path inside a package on the environment, a flag.</param>
	public McpToolNotHostPathFactAttribute(string argument, string why) {
		Argument = argument;
		Why = why;
	}

	/// <summary>The argument's name as a caller writes it.</summary>
	public string Argument { get; }

	/// <summary>What the value is instead.</summary>
	public string Why { get; }

	/// <summary>Projects this declaration into the published <see cref="McpToolNotHostPath"/> record.</summary>
	/// <returns>The not-host-path record.</returns>
	public McpToolNotHostPath ToRecord() => new(Argument, Why);
}

/// <summary>
/// One argument value that narrows the tool-level facts (a composite tool's <c>action: list</c> is a read, a
/// <c>dry-run</c> changes nothing): a repeated declaration attribute on the tool method, one per entry.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class McpToolArgumentFactAttribute : Attribute {

	/// <summary>Initializes the declaration for one argument value.</summary>
	/// <param name="argument">The argument's name as a caller writes it.</param>
	/// <param name="value">The value these facts apply to.</param>
	public McpToolArgumentFactAttribute(string argument, string value) {
		Argument = argument;
		Value = value;
	}

	/// <summary>The argument's name as a caller writes it.</summary>
	public string Argument { get; }

	/// <summary>The value these facts apply to.</summary>
	public string Value { get; }

	/// <summary>Whether they also apply when the call does not send the argument.</summary>
	public bool WhenAbsent { get; set; }

	/// <summary>
	/// What the call does with this value. Required: an entry that leaves it
	/// <see cref="McpToolEffect.Unspecified"/> does NOT take the tool's effect — it reads back unspecified and
	/// the coverage test fails on it, exactly as a catalog entry that leaves <c>effect</c> out.
	/// </summary>
	public McpToolEffect Effect { get; set; }

	/// <summary>Whether it builds or restarts the environment. Unspecified takes the tool's value.</summary>
	public McpToolEnvironmentImpact RebuildsEnvironment { get; set; }

	/// <summary>The widest place it reaches. Unspecified takes the tool's value.</summary>
	public McpToolScope Scope { get; set; }

	/// <summary>Whether it shows or changes connections. Unspecified takes the tool's value.</summary>
	public McpToolConnections Connections { get; set; }

	/// <summary>
	/// Projects this declaration into the published <see cref="McpToolArgumentFacts"/> record exactly as the
	/// catalog parser projects an entry: <see cref="Effect"/> as declared (never inherited), and every other
	/// unspecified field resolved against the tool's own facts.
	/// </summary>
	/// <param name="toolImpact">The tool-level environment impact.</param>
	/// <param name="toolScope">The tool-level scope.</param>
	/// <param name="toolConnections">The tool-level connections.</param>
	/// <returns>The argument-facts record.</returns>
	public McpToolArgumentFacts ToRecord(McpToolEnvironmentImpact toolImpact, McpToolScope toolScope,
		McpToolConnections toolConnections) => new(Argument, Value, WhenAbsent, Effect,
			RebuildsEnvironment == McpToolEnvironmentImpact.Unspecified ? toolImpact : RebuildsEnvironment,
			Scope == McpToolScope.Unspecified ? toolScope : Scope,
			Connections == McpToolConnections.Unspecified ? toolConnections : Connections);
}

/// <summary>
/// A tool method's posture on the HTTP credential-passthrough edge, as its own
/// <see cref="McpToolDeclarationAttribute"/> declares it. The non-zero values are exactly the classifications
/// of the passthrough classification guard's registry (<c>PassthroughClassification</c> in the tests), with
/// the same meanings, so a migrated tool's posture replaces its registry row value for value.
/// </summary>
public enum McpToolPassthroughClassification {
	/// <summary>No posture declared; the guard fails unless a registry row covers the tool.</summary>
	Unspecified = 0,

	/// <summary>
	/// Audited tool whose Creatio-reaching paths route through <c>IToolCommandResolver</c>. The guard requires a
	/// per-path, per-scenario coverage row for it.
	/// </summary>
	Routed = 1,

	/// <summary>
	/// Audited tool that fails fast under authorized passthrough (<c>ICredentialPassthroughToolGuard</c>)
	/// instead of routing. The guard requires a per-path, per-scenario coverage row for it.
	/// </summary>
	Guarded = 2,

	/// <summary>
	/// No Creatio credential is ever involved (telemetry, guidance, local infrastructure, local file lookups).
	/// No per-path coverage is required.
	/// </summary>
	NotEnvironmentSensitive = 3,

	/// <summary>
	/// Every other tool: one that was already passthrough-capable before the ENG-93347 audit (a <c>BaseTool</c>
	/// with the resolver, or a direct resolver call) or that refuses the passthrough edge up front, and was not
	/// part of the per-path audit. No per-path coverage is required.
	/// </summary>
	NotApplicable = 4
}

/// <summary>
/// The one owner of declaration reading: reads the declaration attributes of a tool method and projects them
/// — the declared facts and the declared passthrough posture. The scanner projects declarations over the
/// served tool set; readers resolve a declaration before the catalog (ADR mcp-contract-single-source D1–D2).
/// </summary>
public static class McpToolDeclarationReader {

	/// <summary>
	/// Returns the declared facts of <paramref name="toolMethod"/>: the singleton
	/// <see cref="McpToolDeclarationAttribute"/> plus the repeated fact attributes, ordered by argument (and an
	/// argument entry by value) exactly as the catalog parser orders them, so a migrated tool and a catalog entry
	/// of the same facts are equal.
	/// </summary>
	/// <param name="toolMethod">The method bearing <c>[McpServerTool(Name = …)]</c>.</param>
	/// <returns>The projected facts, or <see langword="null"/> when the method carries no <see cref="McpToolDeclarationAttribute"/>.</returns>
	public static McpToolFacts TryGetFacts(MethodInfo toolMethod) {
		ArgumentNullException.ThrowIfNull(toolMethod);
		McpToolDeclarationAttribute declaration = toolMethod.GetCustomAttribute<McpToolDeclarationAttribute>();
		if (declaration is null) {
			return null;
		}
		IReadOnlyList<Attribute> facts = GetDeclarationAttributes(toolMethod);
		return new McpToolFacts(declaration.Effect, declaration.RebuildsEnvironment, declaration.Scope,
			declaration.Connections,
			[.. facts.OfType<McpToolArgumentFactAttribute>()
				.Select(fact => fact.ToRecord(declaration.RebuildsEnvironment, declaration.Scope, declaration.Connections))
				.OrderBy(entry => entry.Argument, StringComparer.Ordinal)
				.ThenBy(entry => entry.Value, StringComparer.Ordinal)],
			[.. facts.OfType<McpToolHostPathFactAttribute>()
				.Select(fact => fact.ToRecord())
				.OrderBy(path => path.Argument, StringComparer.Ordinal)],
			[.. facts.OfType<McpToolNotHostPathFactAttribute>()
				.Select(fact => fact.ToRecord())
				.OrderBy(path => path.Argument, StringComparer.Ordinal)]);
	}

	/// <summary>
	/// Returns the declared passthrough posture of <paramref name="toolMethod"/>, or
	/// <see cref="McpToolPassthroughClassification.Unspecified"/> when the method carries no declaration or
	/// leaves the posture undeclared. The passthrough classification guard reads this: a declared tool states
	/// its posture here instead of keeping a parallel registry row.
	/// </summary>
	/// <param name="toolMethod">The method bearing <c>[McpServerTool(Name = …)]</c>.</param>
	/// <returns>The declared posture, or Unspecified.</returns>
	public static McpToolPassthroughClassification GetPassthrough(MethodInfo toolMethod) {
		ArgumentNullException.ThrowIfNull(toolMethod);
		return toolMethod.GetCustomAttribute<McpToolDeclarationAttribute>()?.Passthrough
			?? McpToolPassthroughClassification.Unspecified;
	}

	/// <summary>
	/// Returns every declaration attribute on <paramref name="toolMethod"/> — the singleton
	/// <see cref="McpToolDeclarationAttribute"/> and the repeated fact attributes — in declaration order.
	/// </summary>
	/// <param name="toolMethod">The tool method.</param>
	/// <returns>The declaration attributes; empty when the method declares nothing.</returns>
	public static IReadOnlyList<Attribute> GetDeclarationAttributes(MemberInfo toolMethod) {
		ArgumentNullException.ThrowIfNull(toolMethod);
		return [.. Attribute.GetCustomAttributes(toolMethod, inherit: false).Where(IsDeclarationAttribute)];
	}

	private static bool IsDeclarationAttribute(Attribute attribute) =>
		attribute is McpToolDeclarationAttribute or McpToolHostPathFactAttribute
			or McpToolNotHostPathFactAttribute or McpToolArgumentFactAttribute;
}
