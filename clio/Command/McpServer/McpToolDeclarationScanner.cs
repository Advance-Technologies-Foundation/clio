using System;
using System.Collections.Generic;
using System.Reflection;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer;

/// <summary>
/// Collects the <see cref="McpToolDeclarationAttribute"/> declarations of every tool clio serves, keyed by
/// the tool's canonical name. This is the declaration-sourced half of <see cref="McpToolFactsReader"/>:
/// a migrated tool answers from its own attribute, and the catalog answers only for tools that have not
/// migrated yet (ADR mcp-contract-single-source, D1–D2).
/// </summary>
/// <remarks>
/// The scan mirrors <c>McpToolInvokerRegistry</c>'s discovery (feature-enabled <c>[McpServerToolType]</c>
/// classes, all their <c>[McpServerTool]</c> methods) so a declaration is found exactly where a tool is
/// served. A tool that declares facts under two names (a deprecated alias method) declares them once per
/// name; the first declaration wins and a disagreement between the two is a test's job, not this scanner's.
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
	/// <returns>The declarations by canonical tool name (case-insensitive); first declaration per name wins.</returns>
	public static IReadOnlyDictionary<string, McpToolFacts> Scan(Assembly assembly) {
		ArgumentNullException.ThrowIfNull(assembly);
		Dictionary<string, McpToolFacts> declarations = new(StringComparer.OrdinalIgnoreCase);
		const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
			BindingFlags.Instance | BindingFlags.Static;
		foreach (Type toolType in assembly.GetTypes()) {
			if (toolType.GetCustomAttribute<McpServerToolTypeAttribute>() is null) {
				continue;
			}
			foreach (MethodInfo method in toolType.GetMethods(flags)) {
				McpServerToolAttribute toolAttribute = method.GetCustomAttribute<McpServerToolAttribute>();
				if (toolAttribute is null || string.IsNullOrWhiteSpace(toolAttribute.Name)) {
					continue;
				}
				McpToolFacts facts = McpToolDeclarationReader.TryGetFacts(method);
				if (facts is not null) {
					declarations.TryAdd(toolAttribute.Name, facts);
				}
			}
		}
		return declarations;
	}
}