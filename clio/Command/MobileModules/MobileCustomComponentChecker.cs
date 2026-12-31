#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Clio.Command.MobileModules;

/// <summary>A save of a mobile page, as the custom component check sees it.</summary>
/// <param name="Body">The body that would be written.</param>
/// <param name="ReadStoredBodies">
/// Reads the bodies the page is stored with. Called only when the body has custom elements; a <see langword="null"/> or
/// unreadable body has no elements, so every type then counts as new.
/// </param>
public sealed record MobileCustomComponentSave(string Body, Func<IEnumerable<string?>> ReadStoredBodies) {

	/// <summary>The workspace with the module manifests; blank searches from the current directory upwards.</summary>
	public string? WorkspacePath { get; init; }

	/// <summary>The custom types that the user agreed to.</summary>
	public IReadOnlyCollection<string> ConfirmedTypes { get; init; } = [];

	/// <summary>Whether to check the types against the module manifests. The confirmation is always checked.</summary>
	public bool CheckManifests { get; init; } = true;
}

/// <summary>What the custom component check found.</summary>
public sealed record MobileCustomComponentReport {

	/// <summary>A report without findings.</summary>
	public static readonly MobileCustomComponentReport Empty = new();

	/// <summary>Why the given workspace cannot be used; it fails a dry run too.</summary>
	public string? WorkspaceError { get; init; }

	/// <summary>Reasons to refuse the save.</summary>
	public IReadOnlyList<string> Errors { get; init; } = [];

	/// <summary>Findings that do not stop the save.</summary>
	public IReadOnlyList<string> Warnings { get; init; } = [];

	/// <summary>The new custom types of the page that the user agreed to.</summary>
	public IReadOnlyList<string> ConfirmedTypes { get; init; } = [];
}

/// <summary>
/// Checks the custom (<c>usr.*</c>) view elements of a mobile page: the local module manifests must declare a type that
/// the page does not have yet, and the user must have agreed to it.
/// </summary>
public interface IMobileCustomComponentChecker {

	/// <summary>Checks a body that is not being saved. Reports only warnings, or the workspace error.</summary>
	/// <param name="body">The mobile page body.</param>
	/// <param name="workspacePath">The workspace; blank searches from the current directory upwards.</param>
	MobileCustomComponentReport CheckBody(string body, string? workspacePath);

	/// <summary>Checks a body that is about to be saved.</summary>
	/// <param name="save">The body, the stored bodies of the page and what the caller passed.</param>
	MobileCustomComponentReport CheckSave(MobileCustomComponentSave save);
}

/// <inheritdoc cref="IMobileCustomComponentChecker"/>
public sealed class MobileCustomComponentChecker(IMobileModuleManifestReader manifestReader) : IMobileCustomComponentChecker {

	internal const string ConfirmationRequiredMarker = "custom-component-confirmation-required";
	internal const string NotDeclaredMarker = "custom-component-not-declared";

	private const int MaxPathsPerType = 5;

	/// <inheritdoc/>
	public MobileCustomComponentReport CheckBody(string body, string? workspacePath) {
		IReadOnlyList<CustomType> types = GetTypes(body);
		if (types.Count == 0 && string.IsNullOrWhiteSpace(workspacePath)) {
			return MobileCustomComponentReport.Empty;
		}
		MobileModuleManifestSet manifests = manifestReader.Read(workspacePath);
		if (manifests.Error is not null) {
			return new MobileCustomComponentReport { WorkspaceError = manifests.Error };
		}
		bool knowsAllElements = KnowsAllElements(manifests);
		return new MobileCustomComponentReport {
			Warnings = types.Count == 0 ? [] : [
				.. manifests.Warnings,
				.. FindUndeclared(types, manifests).Select(type => knowsAllElements
					? $"{Describe(type)} was not found in the local module manifests. update-page and sync-pages refuse it when "
						+ "it is new on the page. Check the type, or build the module and copy its module-manifest.json to the package."
					: DescribeUnchecked(type, manifests))
			]
		};
	}

	/// <inheritdoc/>
	public MobileCustomComponentReport CheckSave(MobileCustomComponentSave save) {
		IReadOnlyList<CustomType> types = GetTypes(save.Body);
		MobileModuleManifestSet manifests = !string.IsNullOrWhiteSpace(save.WorkspacePath) || (save.CheckManifests && types.Count > 0)
			? manifestReader.Read(save.WorkspacePath)
			: new MobileModuleManifestSet();
		if (manifests.Error is not null) {
			return new MobileCustomComponentReport { WorkspaceError = manifests.Error };
		}
		if (types.Count == 0) {
			return MobileCustomComponentReport.Empty;
		}
		HashSet<string> stored = save.ReadStoredBodies()
			.SelectMany(MobileCustomElementScanner.Find).Select(element => element.Type).ToHashSet(StringComparer.Ordinal);
		HashSet<string> confirmed = save.ConfirmedTypes.OfType<string>().Select(type => type.Trim()).ToHashSet(StringComparer.Ordinal);
		ILookup<bool, CustomType> newTypes = types.Where(type => !stored.Contains(type.Name))
			.ToLookup(type => confirmed.Contains(type.Name));

		List<string> errors = [];
		List<string> warnings = [];
		HashSet<CustomType> refused = [];
		if (save.CheckManifests) {
			warnings.AddRange(manifests.Warnings);
			bool knowsAllElements = KnowsAllElements(manifests);
			foreach (CustomType type in FindUndeclared(types, manifests)) {
				if (!knowsAllElements) {
					warnings.Add(DescribeUnchecked(type, manifests));
				} else if (stored.Contains(type.Name)) {
					warnings.Add($"{Describe(type)} was not found in the local module manifests. The page already has it, so it is kept.");
				} else {
					refused.Add(type);
					errors.Add($"{NotDeclaredMarker}: {Describe(type)} is new on the page and no module manifest in the workspace "
						+ "declares it, so the app would not render it. Check the type, or build the module and copy its "
						+ "module-manifest.json to the package. confirm-custom-components does not lift this check.");
				}
			}
		}
		// The user is not asked about a type that the manifest check already refused: it may be a typo.
		if (newTypes[false].Where(type => !refused.Contains(type)).ToList() is { Count: > 0 } unconfirmed) {
			errors.Add(DescribeUnconfirmed(unconfirmed));
		}
		return new MobileCustomComponentReport {
			Errors = errors,
			Warnings = warnings,
			ConfirmedTypes = newTypes[true].Select(type => type.Name).ToList()
		};
	}

	private static string DescribeUnconfirmed(IReadOnlyCollection<CustomType> types) =>
		$"{ConfirmationRequiredMarker}: the page adds custom components that the user has not confirmed: "
		+ $"{string.Join("; ", types.Select(DescribeName))}. Ask the user: a custom component is code to build and maintain, and "
		+ "its properties cannot be edited in Mobile Designer, so name the built-in components you considered. "
		+ "Only after an explicit yes, repeat the call "
		+ $"and add {string.Join(", ", types.Select(type => $"'{type.Name}'"))} to confirm-custom-components, next to the types "
		+ "it already has. "
		+ "If the user declines, offer a solution with built-in components.";

	private static string DescribeUnchecked(CustomType type, MobileModuleManifestSet manifests) {
		string reason;
		if (manifests.WorkspaceRoot is null) {
			reason = $"no clio workspace was found. {manifests.NoWorkspaceAdvice}".TrimEnd();
		} else if (manifests.Manifests.Count == 0) {
			reason = $"the workspace '{manifests.WorkspaceRoot}' has no usable module-manifest.json.";
		} else if (manifests.HasUnreadPaths) {
			reason = "a part of the workspace was not read, and a module there may declare it.";
		} else {
			reason = "a module manifest does not list its view elements: "
				+ $"{string.Join(", ", manifests.Manifests.Where(manifest => manifest.ViewElements is null).Select(manifest => $"'{manifest.FilePath}'"))}.";
		}
		return $"{Describe(type)} was not checked: {reason}";
	}

	private static bool KnowsAllElements(MobileModuleManifestSet manifests) =>
		manifests.Manifests.Count > 0 && !manifests.HasUnreadPaths && manifests.Manifests.All(manifest => manifest.ViewElements is not null);

	private static IEnumerable<CustomType> FindUndeclared(IEnumerable<CustomType> types, MobileModuleManifestSet manifests) {
		HashSet<string> declared = manifests.Manifests.SelectMany(manifest => manifest.ViewElements ?? [])
			.Select(element => element.Type).ToHashSet(StringComparer.Ordinal);
		return types.Where(type => !declared.Contains(type.Name));
	}

	private static List<CustomType> GetTypes(string body) =>
		MobileCustomElementScanner.Find(body)
			.GroupBy(element => element.Type, StringComparer.Ordinal)
			.Select(group => new CustomType(group.Key, group.Select(element => element.Path).ToList()))
			.ToList();

	private static string Describe(CustomType type) => $"Custom component {DescribeName(type)}";

	private static string DescribeName(CustomType type) {
		string paths = string.Join(", ", type.Paths.Take(MaxPathsPerType));
		int rest = type.Paths.Count - MaxPathsPerType;
		return $"'{type.Name}' ({paths}{(rest > 0 ? $" and {rest} more" : string.Empty)})";
	}

	private sealed record CustomType(string Name, IReadOnlyList<string> Paths);
}
