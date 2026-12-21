using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Clio.Command.McpServer.Tools;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer;

/// <summary>
/// Collects the <see cref="McpToolDeclarationAttribute"/> declarations of every tool clio serves, keyed by
/// the tool's canonical name. This is the declaration-sourced half of <see cref="McpToolFactsReader"/>:
/// a migrated tool answers from its own attribute, and the catalog answers only for tools that have not
/// migrated yet (ADR mcp-contract-single-source, D1–D2).
/// </summary>
/// <remarks>
/// The scan walks every <c>[McpServerToolType]</c> class (<see cref="McpFeatureToggleFilter.GetAttributedTypes"/>,
/// with no feature gate, so a declaration on a tool that is switched off is still read) and enumerates its tool
/// methods with <c>McpToolInvokerRegistry</c>'s own <see cref="McpToolInvokerRegistry.EnumerateToolMethods"/>, so
/// a declaration is found exactly where a tool is served. A declaration is keyed by its explicit
/// <c>[McpServerTool(Name = …)]</c>; a deprecated alias method declares its facts once under its own name. Two
/// methods that declare under the same name fail the scan, as the registry fails on a duplicate tool name.
/// </remarks>
public static class McpToolDeclarationScanner {

	/// <summary>Scans the production assembly and returns every declared fact set by tool name (case-insensitive).</summary>
	/// <returns>The declarations by canonical tool name.</returns>
	public static IReadOnlyDictionary<string, McpToolFacts> Scan() =>
		Scan(typeof(McpToolDeclarationScanner).Assembly);

	/// <summary>
	/// Scans <paramref name="assembly"/> for tool methods carrying <see cref="McpToolDeclarationAttribute"/>.
	/// </summary>
	/// <param name="assembly">The assembly whose tool types are scanned.</param>
	/// <returns>The declarations by canonical tool name (case-insensitive).</returns>
	/// <exception cref="InvalidOperationException">Two methods declare facts under one tool name.</exception>
	public static IReadOnlyDictionary<string, McpToolFacts> Scan(Assembly assembly) => Scan(GetToolTypes(assembly));

	/// <summary>
	/// Scans <paramref name="toolTypes"/> for tool methods carrying <see cref="McpToolDeclarationAttribute"/>.
	/// </summary>
	/// <param name="toolTypes">The <c>[McpServerToolType]</c> classes to scan.</param>
	/// <returns>The declarations by canonical tool name (case-insensitive).</returns>
	/// <exception cref="InvalidOperationException">Two methods declare facts under one tool name.</exception>
	public static IReadOnlyDictionary<string, McpToolFacts> Scan(IEnumerable<Type> toolTypes) =>
		Collect(toolTypes, McpToolDeclarationReader.TryGetFacts, facts => facts is not null);

	/// <summary>
	/// Returns the declared passthrough posture of every scanned tool, keyed by the tool's canonical name.
	/// The passthrough classification guard reads this so a migrated tool's posture lives on its own
	/// declaration (ADR mcp-contract-single-source D5) instead of a parallel registry row.
	/// </summary>
	/// <param name="assembly">The assembly whose tool types are scanned.</param>
	/// <returns>The declared postures by canonical tool name; a tool that declares no posture is absent.</returns>
	/// <exception cref="InvalidOperationException">Two methods declare a posture under one tool name.</exception>
	public static IReadOnlyDictionary<string, McpToolPassthroughClassification> ScanPostures(Assembly assembly) =>
		ScanPostures(GetToolTypes(assembly));

	/// <summary>
	/// Returns the declared passthrough posture of every tool method of <paramref name="toolTypes"/>, keyed by
	/// the tool's canonical name.
	/// </summary>
	/// <param name="toolTypes">The <c>[McpServerToolType]</c> classes to scan.</param>
	/// <returns>The declared postures by canonical tool name; a tool that declares no posture is absent.</returns>
	/// <exception cref="InvalidOperationException">Two methods declare a posture under one tool name.</exception>
	public static IReadOnlyDictionary<string, McpToolPassthroughClassification> ScanPostures(IEnumerable<Type> toolTypes) =>
		Collect(toolTypes, McpToolDeclarationReader.GetPassthrough,
			posture => posture != McpToolPassthroughClassification.Unspecified);

	private static Type[] GetToolTypes(Assembly assembly) {
		ArgumentNullException.ThrowIfNull(assembly);
		return McpFeatureToggleFilter.GetAttributedTypes(assembly, typeof(McpServerToolTypeAttribute));
	}

	// The one traversal both scans share: every named tool method of the given types, each read once.
	private static Dictionary<string, TValue> Collect<TValue>(IEnumerable<Type> toolTypes,
		Func<MethodInfo, TValue> read, Func<TValue, bool> isDeclared) {
		ArgumentNullException.ThrowIfNull(toolTypes);
		Dictionary<string, TValue> declared = new(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, MethodInfo> declaringMethods = new(StringComparer.OrdinalIgnoreCase);
		foreach ((string name, MethodInfo method, TValue value) in EnumerateNamedToolMethods(toolTypes)
			.Select(pair => (pair.Name, pair.Method, Value: read(pair.Method)))
			.Where(entry => isDeclared(entry.Value))) {
			if (declaringMethods.TryGetValue(name, out MethodInfo first)) {
				if (IsSameMethod(first, method)) {
					continue;
				}
				throw new InvalidOperationException(
					$"MCP tool '{name}' is declared by more than one [McpToolDeclaration] method " +
					$"({first.DeclaringType?.FullName}.{first.Name} and {method.DeclaringType?.FullName}.{method.Name}). " +
					"Tool names must be unique; a deprecated name declares its facts on its own alias method under its own name.");
			}
			declaringMethods[name] = method;
			declared[name] = value;
		}
		return declared;
	}

	private static IEnumerable<(string Name, MethodInfo Method)> EnumerateNamedToolMethods(IEnumerable<Type> toolTypes) =>
		toolTypes
			.SelectMany(McpToolInvokerRegistry.EnumerateToolMethods)
			.Select(method => (Name: method.GetCustomAttribute<McpServerToolAttribute>()?.Name, Method: method))
			.Where(pair => !string.IsNullOrWhiteSpace(pair.Name));

	// An inherited tool method is reached once through its declaring type and once through each derived tool
	// type; that is one declaration, not two.
	private static bool IsSameMethod(MethodInfo left, MethodInfo right) =>
		left.Module == right.Module && left.MetadataToken == right.MetadataToken;
}
