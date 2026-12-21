namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Newtonsoft.Json;

/// <summary>
/// Merges the module imports of an append fragment into a web page: the <c>SCHEMA_DEPS</c> module list and
/// the <c>SCHEMA_ARGS</c> arguments that <c>define()</c> binds to those modules by position.
/// </summary>
internal static class PageModuleImportMerger {

	private const string DepsMarker = "SCHEMA_DEPS";
	private const string ArgsMarker = "SCHEMA_ARGS";

	private static readonly ImportSource Fragment =
		new("append fragment", $"Correct {DepsMarker} and {ArgsMarker} in the fragment.");

	private static readonly ImportSource StoredBody =
		new("page's stored body", "Read the body with get-page, correct it and save it with mode 'replace'.");

	/// <summary>
	/// Adds the fragment's imports that the page does not have yet.
	/// </summary>
	/// <param name="currentDeps">The page's <c>SCHEMA_DEPS</c> content, or <see langword="null"/> without that pair.</param>
	/// <param name="currentArgs">The page's <c>SCHEMA_ARGS</c> content, or <see langword="null"/> without that pair.</param>
	/// <param name="incomingDeps">The fragment's <c>SCHEMA_DEPS</c> content, or <see langword="null"/> without that pair.</param>
	/// <param name="incomingArgs">The fragment's <c>SCHEMA_ARGS</c> content, or <see langword="null"/> without that pair.</param>
	/// <param name="mergedDeps">The new <c>SCHEMA_DEPS</c> content when the method returns <see langword="true"/>.</param>
	/// <param name="mergedArgs">
	/// The new <c>SCHEMA_ARGS</c> content when the method returns <see langword="true"/>, or <see langword="null"/>
	/// when the page has no such pair and no import needs an argument.
	/// </param>
	/// <returns><see langword="true"/> when the page's imports change.</returns>
	/// <exception cref="PageModuleImportException">
	/// The imports cannot be read, or the fragment contradicts the page: one module under two aliases, or one
	/// alias for two modules.
	/// </exception>
	public static bool TryMerge(string currentDeps, string currentArgs, string incomingDeps, string incomingArgs,
		out string mergedDeps, out string mergedArgs) {
		mergedDeps = currentDeps;
		mergedArgs = currentArgs;
		List<ModuleImport> incoming = ReadImports(incomingDeps, incomingArgs, Fragment);
		if (incoming.Count == 0) {
			return false;
		}
		List<ModuleImport> merged = ReadImports(currentDeps, currentArgs, StoredBody);
		bool changed = false;
		foreach (ModuleImport import in incoming) {
			changed |= AddImport(merged, import);
		}
		if (!changed) {
			return false;
		}
		mergedDeps = "[" + string.Join(", ", merged.Select(import => JsonConvert.ToString(import.Module))) + "]";
		string argumentList = string.Join(", ", merged.Where(import => import.Alias is not null).Select(import => import.Alias));
		if (currentArgs is null && argumentList.Length == 0) {
			return true;
		}
		mergedArgs = currentArgs is null || HasOwnParentheses(currentArgs) ? $"({argumentList})" : argumentList;
		return true;
	}

	private static bool AddImport(List<ModuleImport> imports, ModuleImport incoming) {
		List<ModuleImport> sameModule = imports.Where(import => import.Module == incoming.Module).ToList();
		if (incoming.Alias is null) {
			if (sameModule.Count > 0) {
				return false;
			}
			imports.Add(incoming);
			return true;
		}
		if (sameModule.Contains(incoming)) {
			return false;
		}
		ModuleImport otherAlias = sameModule.Find(import => import.Alias is not null);
		if (otherAlias is not null) {
			throw new PageModuleImportException(
				$"The module '{incoming.Module}' is imported as '{otherAlias.Alias}' and as '{incoming.Alias}'. "
				+ $"Use '{otherAlias.Alias}' in the fragment's {ArgsMarker} and in its code.");
		}
		ModuleImport otherModule = imports.Find(import => import.Alias == incoming.Alias);
		if (otherModule is not null) {
			throw new PageModuleImportException(
				$"The argument '{incoming.Alias}' names both '{otherModule.Module}' and '{incoming.Module}'. "
				+ $"Use another name for '{incoming.Module}' in the fragment's {ArgsMarker} and in its code.");
		}
		// define() binds arguments by position, so every module with an argument stays ahead of those without one.
		imports.RemoveAll(import => import.Module == incoming.Module);
		imports.Insert(imports.Count(import => import.Alias is not null), incoming);
		return true;
	}

	private static List<ModuleImport> ReadImports(string deps, string args, ImportSource source) {
		List<string> modules = ReadModules(deps, source);
		List<string> aliases = ReadAliases(args, source);
		if (aliases.Count > modules.Count) {
			throw new PageModuleImportException(
				$"The {source.Name} has more arguments in {ArgsMarker} ({aliases.Count}) than modules in {DepsMarker} "
				+ $"({modules.Count}), so an argument has no module. {source.Correction}");
		}
		return modules
			.Select((module, index) => new ModuleImport(module, index < aliases.Count ? aliases[index] : null))
			.ToList();
	}

	private static List<string> ReadModules(string deps, ImportSource source) {
		if (string.IsNullOrWhiteSpace(deps)) {
			return [];
		}
		if (ParseExpression($"({deps})") is not ArrayExpression array
			|| array.Elements.Any(element => element is not Literal { Value: string })) {
			throw new PageModuleImportException(
				$"The {source.Name} has a {DepsMarker} section that is not an array of module name strings. {source.Correction}");
		}
		return array.Elements.Select(element => (string)((Literal)element).Value).ToList();
	}

	private static List<string> ReadAliases(string args, ImportSource source) {
		if (string.IsNullOrWhiteSpace(args)) {
			return [];
		}
		string parameters = HasOwnParentheses(args) ? args : $"({args})";
		if (ParseExpression($"(function{parameters} {{}})") is not FunctionExpression function
			|| function.Params.Any(parameter => parameter is not Identifier)) {
			throw new PageModuleImportException(
				$"The {source.Name} has a {ArgsMarker} section that is not a list of argument names. {source.Correction}");
		}
		return function.Params.Select(parameter => ((Identifier)parameter).Name).ToList();
	}

	private static Expression ParseExpression(string source) {
		try {
			Script script = new Parser().ParseScript(source);
			return script.Body.Count == 1 && script.Body[0] is ExpressionStatement statement
				? statement.Expression
				: null;
		} catch (SyntaxErrorException) {
			return null;
		}
	}

	private static bool HasOwnParentheses(string args) => args.TrimStart().StartsWith('(');

	private sealed record ModuleImport(string Module, string Alias);

	private sealed record ImportSource(string Name, string Correction);
}

/// <summary>
/// The module imports of an append cannot be merged. The message names the import and the correction, so a caller
/// shows it without the general marker-pair hint of other merge failures.
/// </summary>
internal sealed class PageModuleImportException : InvalidOperationException {

	/// <summary>Creates the exception with a complete, actionable message.</summary>
	/// <param name="message">What is wrong with the imports and how to correct it.</param>
	public PageModuleImportException(string message) : base(message) { }
}
