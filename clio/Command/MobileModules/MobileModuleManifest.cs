#nullable enable
using System.Collections.Generic;

namespace Clio.Command.MobileModules;

/// <summary>A view element that a mobile remote module registers in the app.</summary>
/// <param name="Type">The component type, for example <c>usr.DealSummary</c>.</param>
/// <param name="Inputs">Names of the inputs; <see langword="null"/> when the manifest does not say.</param>
/// <param name="Outputs">Names of the outputs; <see langword="null"/> when the manifest does not say.</param>
public sealed record MobileViewElementDeclaration(
	string Type, IReadOnlyList<string>? Inputs, IReadOnlyList<string>? Outputs);

/// <summary>
/// The part of <c>module-manifest.json</c> that clio reads. The build of a mobile remote module writes the file next to
/// <c>main.js</c>; an absent field means "not known", never "none".
/// </summary>
/// <param name="FilePath">Path of the manifest, relative to the workspace.</param>
/// <param name="Module">Name of the module; <see langword="null"/> when the manifest does not say.</param>
/// <param name="ViewElements">View elements of the module; <see langword="null"/> when the manifest does not say.</param>
public sealed record MobileModuleManifest(
	string FilePath, string? Module, IReadOnlyList<MobileViewElementDeclaration>? ViewElements);

/// <summary>The module manifests of one workspace, or the reason there are none.</summary>
public sealed record MobileModuleManifestSet {

	/// <summary>Why the requested workspace cannot be used; <see langword="null"/> when nothing is wrong.</summary>
	public string? Error { get; init; }

	/// <summary>Root of the workspace; <see langword="null"/> when no workspace was found.</summary>
	public string? WorkspaceRoot { get; init; }

	/// <summary>What the caller can do when <see cref="WorkspaceRoot"/> is <see langword="null"/>.</summary>
	public string? NoWorkspaceAdvice { get; init; }

	/// <summary>The manifests that were read.</summary>
	public IReadOnlyList<MobileModuleManifest> Manifests { get; init; } = [];

	/// <summary>One entry per manifest that is not used and per folder that is not read, with the reason.</summary>
	public IReadOnlyList<string> Warnings { get; init; } = [];

	/// <summary>Whether a folder, a link or a manifest could not be read, so the workspace may have more manifests than these.</summary>
	public bool HasUnreadPaths { get; init; }
}
