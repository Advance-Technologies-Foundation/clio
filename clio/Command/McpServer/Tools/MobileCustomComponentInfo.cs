#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.MobileModules;

namespace Clio.Command.McpServer.Tools;

/// <summary>What a <c>get-component-info</c> call asked for.</summary>
internal sealed record MobileCustomComponentQuery(
	string? ComponentType, string? Composite, string? Search, string? WorkspacePath);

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
		string? type = query.ComponentType?.Trim();
		bool isList = string.IsNullOrEmpty(type) || string.Equals(type, "list", StringComparison.OrdinalIgnoreCase);
		// Only an answer of the catalog names where its version came from; a refused argument does not, and stays an error.
		bool isNotInCatalog = !response.Success && response.ResolvedFrom is not null;
		bool canHaveComponents = string.IsNullOrWhiteSpace(query.Composite)
			&& (isList ? response.Success : isNotInCatalog && MobileCustomElementScanner.IsCustomType(type));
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
		List<CustomComponentInfo> components = manifests.Manifests
			.SelectMany(manifest => (manifest.ViewElements ?? []).Select(element => new CustomComponentInfo(
				element.Type, manifest.Module, element.Inputs, element.Outputs, manifest.FilePath)))
			.Where(component => isList
				? string.IsNullOrWhiteSpace(query.Search)
					|| component.ComponentType.Contains(query.Search.Trim(), StringComparison.OrdinalIgnoreCase)
				: string.Equals(component.ComponentType, type, StringComparison.Ordinal))
			.ToList();
		ComponentInfoResponse answer = !isList && components.Count > 0
			? new ComponentInfoResponse {
				Success = true, Mode = "detail", Count = components.Count, ComponentType = type,
				ResolvedTargetVersion = response.ResolvedTargetVersion, ResolvedFrom = response.ResolvedFrom,
				ResolvedFromReason = response.ResolvedFromReason
			}
			: response;
		answer.CustomComponents = components.Count > 0 ? components : null;
		answer.CustomComponentsWarnings = warnings.Count > 0 ? warnings : null;
		return answer;
	}
}
