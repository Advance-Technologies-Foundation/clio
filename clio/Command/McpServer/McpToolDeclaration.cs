using System;
using System.Collections.Generic;
using System.Reflection;

namespace Clio.Command.McpServer;

/// <summary>
/// The tool's ONE declaration of its mechanical facts: what the call does at most (<see cref="Effect"/> and
/// its <see cref="RebuildsEnvironment"/> / <see cref="Scope"/> / <see cref="Connections"/> companions), which
/// arguments name a file or folder on the machine clio runs on (<see cref="HostPathFact"/>), which arguments
/// only read like a path (<see cref="NotHostPathFact"/>), which argument values narrow the tool-level facts
/// (<see cref="ArgumentFact"/>), and the tool's posture on the HTTP credential-passthrough edge
/// (<see cref="Passthrough")).
/// </summary>
/// <remarks>
/// <para>
/// Prototype of the single-source contract (spec/adr/adr-mcp-contract-single-source.md): the attributes sit
/// NEXT TO the tool method they declare, so a tool carries its facts where a reviewer reads its behaviour.
/// <see cref="McpToolFactsReader"/> resolves a declaration FIRST and falls back to the shipped catalog
/// (<c>Data/mcp-tool-facts.json</c>) for tools that have not migrated yet; the catalog is deleted by the PR
/// that migrates the last tool.
/// </para>
/// <para>
/// Curated prose (flows, examples, anti-patterns, per-field warnings) is NOT declared here: it is authored
/// value in <c>ToolContractGetTool</c>, not duplication of the code.
/// </para>
/// <para>
/// An attribute argument is a constant, a typeof, or an array of an attribute type — never an arbitrary
/// attribute instance — so every list axis is a repeated attribute on the tool method
/// (<see cref="AttributeUsage.AllowMultiple"/>), one per entry: a nested shape per fact, no parallel arrays
/// to misalign. The coverage test fails on an <c>Unspecified</c> value left undeclared on any of them.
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
	/// guard: <see cref="McpToolPassthroughClassification.Routed"/> (routes through the resolver),
	/// <see cref="McpToolPassthroughClassification.NotApplicable"/> (the axis does not apply — the tool
	/// refuses passthrough up front or never touches Creatio), or
	/// <see cref="McpToolPassthroughClassification.Unspecified"/> (left undeclared — the guard fails on it
	/// unless a registry row covers the tool).
	/// </summary>
	public McpToolPassthroughClassification Passthrough { get; set; }

	/// <summary>
	/// Reads every declaration attribute on <paramref name="toolMethod"/> and projects the tool-level facts
	/// (the singleton <see cref="McpToolDeclarationAttribute"/> plus the repeated fact attributes), ordered by
	/// argument exactly as the catalog parser orders them, so a migrated tool and a catalog entry of the same
	/// facts are equal.
	/// </summary>
	/// <param name="toolMethod">The method bearing <c>[McpServerTool(Name = …)]</c>.</param>
	/// <returns>The declared facts, or null when the method carries no declaration.</returns>
	public static McpToolFacts TryGetFacts(MethodInfo toolMethod) {
		ArgumentNullException.ThrowIfNull(toolMethod);
		McpToolDeclarationAttribute declaration = toolMethod.GetCustomAttribute<McpToolDeclarationAttribute>();
		if (declaration is null) {
			return null;
		}
		IReadOnlyList<Attribute> facts = GetDeclarationAttributes(toolMethod);
		List<McpToolHostPath> hostPaths = [];
		List<McpToolNotHostPath> notHostPaths = [];
		List<McpToolArgumentFacts> byArgument = [];
		foreach (Attribute attribute in facts) {
			switch (attribute) {
				case McpToolHostPathFactAttribute hostPath:
					hostPaths.Add(hostPath.ToRecord());
					break;
				case McpToolNotHostPathFactAttribute notHostPath:
					notHostPaths.Add(notHostPath.ToRecord());
					break;
				case McpToolArgumentFactAttribute argumentFact:
					byArgument.Add(argumentFact.ToRecord(declaration.Effect, declaration.RebuildsEnvironment,
						declaration.Scope, declaration.Connections));
					break;
			}
		}
		hostPaths.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Argument, right.Argument));
		notHostPaths.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Argument, right.Argument));
		byArgument.Sort(static (left, right) => {
			int byArgumentName = StringComparer.Ordinal.Compare(left.Argument, right.Argument);
			return byArgumentName != 0 ? byArgumentName
				: StringComparer.Ordinal.Compare(left.Value ?? string.Empty, right.Value ?? string.Empty);
		});
		return new McpToolFacts(declaration.Effect, declaration.RebuildsEnvironment, declaration.Scope,
			declaration.Connections, byArgument, hostPaths, notHostPaths);
	}

	/// <summary>
	/// Reads the declared passthrough posture of <paramref name="toolMethod"/>, or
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
	/// Returns every declaration attribute on <paramref name="toolMethod"/>: the singleton
	/// <see cref="McpToolDeclarationAttribute"/> first, then the repeated fact attributes.
	/// </summary>
	/// <param name="toolMethod">The tool method.</param>
	/// <returns>The declaration attributes, in declaration order.</returns>
	public static IReadOnlyList<Attribute> GetDeclarationAttributes(MemberInfo toolMethod) {
		List<Attribute> attributes = [];
		foreach (Attribute attribute in toolMethod.GetCustomAttributes(inherit: false)) {
			if (attribute is McpToolDeclarationAttribute or McpToolHostPathFactAttribute
				or McpToolNotHostPathFactAttribute or McpToolArgumentFactAttribute) {
				attributes.Add(attribute);
			}
		}
		return attributes;
	}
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

	/// <summary>What the call does with this value. Unspecified takes the tool's value.</summary>
	public McpToolEffect Effect { get; set; }

	/// <summary>Whether it builds or restarts the environment. Unspecified takes the tool's value.</summary>
	public McpToolEnvironmentImpact RebuildsEnvironment { get; set; }

	/// <summary>The widest place it reaches. Unspecified takes the tool's value.</summary>
	public McpToolScope Scope { get; set; }

	/// <summary>Whether it shows or changes connections. Unspecified takes the tool's value.</summary>
	public McpToolConnections Connections { get; set; }

	/// <summary>
	/// Projects this declaration into the published <see cref="McpToolArgumentFacts"/> record, resolving every
	/// unspecified field against the tool's own facts exactly as the catalog parser does.
	/// </summary>
	/// <param name="toolEffect">The tool-level effect.</param>
	/// <param name="toolImpact">The tool-level environment impact.</param>
	/// <param name="toolScope">The tool-level scope.</param>
	/// <param name="toolConnections">The tool-level connections.</param>
	/// <returns>The argument-facts record.</returns>
	public McpToolArgumentFacts ToRecord(McpToolEffect toolEffect, McpToolEnvironmentImpact toolImpact,
		McpToolScope toolScope, McpToolConnections toolConnections) => new(Argument, Value, WhenAbsent,
			Effect == McpToolEffect.Unspecified ? toolEffect : Effect,
			RebuildsEnvironment == McpToolEnvironmentImpact.Unspecified ? toolImpact : RebuildsEnvironment,
			Scope == McpToolScope.Unspecified ? toolScope : Scope,
			Connections == McpToolConnections.Unspecified ? toolConnections : Connections);
}

/// <summary>
/// A tool method's posture on the HTTP credential-passthrough edge, as its own
/// <see cref="McpToolDeclarationAttribute"/> declares it: the values of the passthrough classification test's
/// registry, expressed on the declaration so a migrated tool stops keeping a parallel copy.
/// </summary>
public enum McpToolPassthroughClassification {
	/// <summary>No posture declared; the guard fails unless a registry row covers the tool.</summary>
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
/// Reads the declaration attributes of a tool method — the declared facts and the declared passthrough
/// posture. The scanner projects declarations over the served tool set; readers resolve a declaration before
/// the catalog (ADR mcp-contract-single-source D1–D2).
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
		return McpToolDeclarationAttribute.TryGetFacts(toolMethod);
	}

	/// <summary>
	/// Returns the declared passthrough posture of <paramref name="toolMethod"/>, or
	/// <see cref="McpToolPassthroughClassification.Unspecified"/> when the method carries no declaration or
	/// leaves the posture undeclared.
	/// </summary>
	/// <param name="toolMethod">The method bearing <c>[McpServerTool(Name = …)]</c>.</param>
	/// <returns>The declared posture, or Unspecified.</returns>
	public static McpToolPassthroughClassification GetPassthrough(MethodInfo toolMethod) {
		ArgumentNullException.ThrowIfNull(toolMethod);
		return toolMethod.GetCustomAttribute<McpToolDeclarationAttribute>()?.Passthrough
			?? McpToolPassthroughClassification.Unspecified;
	}
}

internal static class McpToolDeclarationAttributeExtensions {

	/// <summary>
	/// Returns every declaration attribute on <paramref name="member"/>: the singleton
	/// <see cref="McpToolDeclarationAttribute"/> first, then the repeated fact attributes.
	/// </summary>
	/// <param name="member">The tool method.</param>
	/// <returns>The declaration attributes, in declaration order.</returns>
	public static IReadOnlyList<Attribute> GetDeclarationAttributes(MemberInfo member) {
		List<Attribute> attributes = [];
		foreach (Attribute attribute in member.GetCustomAttributes(inherit: false)) {
			if (attribute is McpToolDeclarationAttribute or McpToolHostPathFactAttribute
				or McpToolNotHostPathFactAttribute or McpToolArgumentFactAttribute) {
				attributes.Add(attribute);
			}
		}
		return attributes;
	}
}