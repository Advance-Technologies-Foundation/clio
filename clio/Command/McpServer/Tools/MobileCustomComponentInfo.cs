#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.MobileModules;

namespace Clio.Command.McpServer.Tools;

/// <summary>What a <c>get-component-info</c> call asked for.</summary>
internal sealed record MobileCustomComponentQuery(
	string? ComponentType, string? Composite, string? Search, string? WorkspacePath) {

	/// <summary>The requested type without surrounding spaces.</summary>
	internal string? Type => ComponentType?.Trim();

	/// <summary>Whether the call asks for the list and not for one type.</summary>
	internal bool IsList => string.IsNullOrEmpty(Type) || string.Equals(Type, "list", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Adds the custom components of the local module manifests to a mobile <c>get-component-info</c> response. Shared by the
/// MCP tool and the CLI command, so both answer the same.
/// </summary>
internal static class MobileCustomComponentInfo {

	/// <summary>Returns the response with the custom components that match the query.</summary>
	/// <param name="response">The response built from the mobile catalog.</param>
	/// <param name="manifestReader">Reads the module manifests.</param>
	/// <param name="query">What the caller asked for.</param>
	internal static ComponentInfoResponse AddTo(
		ComponentInfoResponse response, IMobileModuleManifestReader manifestReader, MobileCustomComponentQuery query) {
		bool canHaveComponents = CanHaveComponents(response, query);
		if (!canHaveComponents && string.IsNullOrWhiteSpace(query.WorkspacePath)) {
			return response;
		}
		MobileModuleManifestSet manifests = manifestReader.Read(query.WorkspacePath);
		if (manifests.Error is not null) {
			return new ComponentInfoResponse { Success = false, Mode = "list", Error = manifests.Error, Items = [] };
		}
		if (!canHaveComponents) {
			return response;
		}
		List<string> warnings = [.. manifests.Warnings];
		if (manifests.NoWorkspaceAdvice is not null) {
			warnings.Add($"Custom (usr.*) components are not listed: no clio workspace was found. {manifests.NoWorkspaceAdvice}");
		}
		List<CustomComponentInfo> components = FindComponents(manifests, query);
		ComponentInfoResponse answer = !query.IsList && components.Count > 0
			? new ComponentInfoResponse {
				Success = true, Mode = "detail", Count = components.Count, ComponentType = query.Type,
				ResolvedTargetVersion = response.ResolvedTargetVersion, ResolvedFrom = response.ResolvedFrom,
				ResolvedFromReason = response.ResolvedFromReason
			}
			: response;
		answer.CustomComponents = components.Count > 0 ? components : null;
		answer.CustomComponentsWarnings = warnings.Count > 0 ? warnings : null;
		return answer;
	}

	// A refused argument stays an error, also for a type that a manifest declares.
	private static bool CanHaveComponents(ComponentInfoResponse response, MobileCustomComponentQuery query) {
		if (!string.IsNullOrWhiteSpace(query.Composite)) {
			return false;
		}
		return query.IsList
			? response.Success
			: response.IsComponentNotFound && MobileCustomElementScanner.IsCustomType(query.Type);
	}

	private static List<CustomComponentInfo> FindComponents(MobileModuleManifestSet manifests, MobileCustomComponentQuery query) =>
		manifests.Manifests
			.SelectMany(manifest => (manifest.ViewElements ?? []).Select(element => new CustomComponentInfo(
				element.Type, manifest.Module, element.Inputs, element.Outputs, manifest.FilePath)))
			.Where(component => Matches(component.ComponentType, query))
			.ToList();

	private static bool Matches(string type, MobileCustomComponentQuery query) {
		if (!query.IsList) {
			return string.Equals(type, query.Type, StringComparison.Ordinal);
		}
		return string.IsNullOrWhiteSpace(query.Search)
			|| type.Contains(query.Search.Trim(), StringComparison.OrdinalIgnoreCase);
	}
}
