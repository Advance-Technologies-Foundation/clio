using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Derives a tool's <c>aliases</c> from the <see cref="McpArgumentAliasAttribute"/> marks on the records the tool
/// binds its arguments to, so the contract states the aliases the binding actually reads and cannot drift from it.
/// </summary>
/// <remarks>
/// A top-level argument alias has the scope <c>parameter</c>, the scope the curated contracts already use. An alias
/// inside an array of objects has the scope of that array, such as <c>columns[]</c>; deeper levels join with
/// <c>.</c>, such as <c>operations[].columns[]</c>; inside a single nested object the scope is the object's name.
/// </remarks>
internal static class McpArgumentAliasCatalog {

	/// <summary>The scope of an alias of a top-level argument.</summary>
	internal const string ParameterScope = "parameter";

	private const int MaxDepth = 4;

	/// <summary>
	/// Returns the aliases the binding of <paramref name="method"/>'s arguments declares, in declaration order.
	/// </summary>
	/// <param name="method">The MCP tool method.</param>
	internal static IReadOnlyList<ToolContractAlias> Derive(MethodInfo method) {
		ArgumentNullException.ThrowIfNull(method);
		List<ToolContractAlias> aliases = [];
		foreach (ParameterInfo parameter in method.GetParameters()) {
			if (IsArgumentRecord(parameter.ParameterType)) {
				Collect(parameter.ParameterType, string.Empty, aliases, [], 0);
			}
		}
		return aliases;
	}

	/// <summary>
	/// Returns <paramref name="contract"/> with the aliases derived for <paramref name="toolName"/> in its
	/// <c>aliases</c>. A derived alias replaces a hand-written one with the same scope, canonical name and alias,
	/// because the binding, not the hand-written copy, decides how the alias is read.
	/// </summary>
	/// <param name="toolName">The tool the contract describes.</param>
	/// <param name="contract">The resolved contract.</param>
	internal static ToolContractDefinition WithDerivedAliases(string toolName, ToolContractDefinition contract) {
		if (contract is null || !McpToolSchemaCatalog.TryGetToolMethod(toolName, out MethodInfo? method)) {
			return contract!;
		}
		IReadOnlyList<ToolContractAlias> derived = Derive(method);
		if (derived.Count == 0) {
			return contract;
		}
		List<ToolContractAlias> merged = [.. (contract.Aliases ?? []).Where(curated => !derived.Any(alias => SameAlias(alias, curated)))];
		merged.AddRange(derived);
		return contract with { Aliases = merged };
	}

	private static bool SameAlias(ToolContractAlias left, ToolContractAlias right) =>
		string.Equals(left.Scope, right.Scope, StringComparison.OrdinalIgnoreCase)
		&& string.Equals(left.CanonicalName, right.CanonicalName, StringComparison.OrdinalIgnoreCase)
		&& string.Equals(left.Alias, right.Alias, StringComparison.OrdinalIgnoreCase);

	private static void Collect(Type type, string scope, List<ToolContractAlias> aliases, HashSet<Type> path, int depth) {
		if (depth > MaxDepth || !path.Add(type)) {
			return;
		}
		foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
			string? jsonName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
			if (jsonName is null || property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) {
				continue;
			}
			if (property.GetCustomAttribute<McpArgumentAliasAttribute>() is { } mark) {
				aliases.Add(new ToolContractAlias(
					scope.Length == 0 ? ParameterScope : scope, mark.CanonicalName, jsonName, mark.Status, mark.Message));
				continue;
			}
			if (TryGetItemRecord(property.PropertyType, out Type? itemType)) {
				Collect(itemType, Join(scope, jsonName + "[]"), aliases, path, depth + 1);
			} else if (IsArgumentRecord(property.PropertyType)) {
				Collect(property.PropertyType, Join(scope, jsonName), aliases, path, depth + 1);
			}
		}
		path.Remove(type);
	}

	private static string Join(string scope, string name) => scope.Length == 0 ? name : $"{scope}.{name}";

	private static bool TryGetItemRecord(Type type, out Type itemType) {
		itemType = null!;
		if (type == typeof(string) || IsDictionary(type)) {
			return false;
		}
		Type? enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
			? type
			: type.GetInterfaces().FirstOrDefault(candidate =>
				candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>));
		if (enumerable is null) {
			return false;
		}
		itemType = enumerable.GetGenericArguments()[0];
		return IsArgumentRecord(itemType);
	}

	// A record clio binds JSON into: a class of clio's own assembly. Framework types (the MCP server, the
	// request context, JsonElement, dictionaries) carry no aliases.
	private static bool IsArgumentRecord(Type type) =>
		type.IsClass
		&& type != typeof(string)
		&& type.Assembly == typeof(McpArgumentAliasCatalog).Assembly
		&& !IsDictionary(type)
		&& !typeof(Delegate).IsAssignableFrom(type);

	private static bool IsDictionary(Type type) =>
		typeof(IDictionary).IsAssignableFrom(type)
		|| type.GetInterfaces().Append(type).Any(candidate => candidate.IsGenericType
			&& (candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>)
				|| candidate.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));
}
