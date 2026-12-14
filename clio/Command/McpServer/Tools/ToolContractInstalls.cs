using System;
using System.Collections.Generic;
using Clio.Common;
using Clio.Project.NuGet;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Fills the <c>installs</c> field of the contracts of the tools that install a package clio carries, so a host's
/// approval card can say what the call installs ("CrtProcessBuilder 1.6.6.230, bundled in clio 8.1.0.173")
/// without keeping a table of its own.
/// </summary>
/// <remarks>
/// The field is filled when a contract is SERVED, never when the curated catalog is built: the catalog is a
/// static table built once per process, while the bundled archive is a content file that can be swapped
/// without a rebuild (spec/adr/adr-bundled-package-version-source-of-truth.md). The version therefore comes
/// from <see cref="IBundledPackageCatalog"/> on every lookup, and what that catalog caches is its own business.
/// </remarks>
internal static class ToolContractInstalls {

	/// <summary>The <c>source</c> of a package that ships inside the clio distribution.</summary>
	internal const string BundledSource = "bundled";

	// Tool name -> the bundled package it installs. Names come from BundledPackages, the single source of
	// a bundled package's identity.
	private static readonly IReadOnlyDictionary<string, string> PackageByTool =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
			[InstallProcessBuilderTool.InstallProcessBuilderToolName] = BundledPackages.ProcessBuilderPackageName,
			[InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName] =
				BundledPackages.DashboardsMigratorPackageName
		};

	/// <summary>
	/// Returns <paramref name="contract"/> with <c>installs</c> filled when its tool installs a bundled package,
	/// otherwise unchanged.
	/// </summary>
	/// <param name="contract">The resolved contract, full or not yet shortened.</param>
	/// <param name="bundledPackageCatalog">The catalog to read; <c>null</c> leaves the contract unchanged.</param>
	internal static ToolContractDefinition Apply(ToolContractDefinition contract,
		IBundledPackageCatalog? bundledPackageCatalog) {
		if (bundledPackageCatalog is null
			|| contract is null
			|| !PackageByTool.TryGetValue(contract.Name, out string? packageName)) {
			return contract;
		}
		return contract with { Installs = [Describe(packageName, bundledPackageCatalog)] };
	}

	private static ToolContractInstall Describe(string packageName, IBundledPackageCatalog catalog) {
		string clioVersion = ClioAssemblyVersion.Current;
		try {
			if (!catalog.IsBundled(packageName)) {
				return Unreadable(packageName, clioVersion,
					$"This clio installation does not list {packageName} among the packages it carries. "
					+ "Reinstall or update clio itself.");
			}
			return catalog.TryGetVersion(packageName, out PackageVersion version, out string diagnosis)
				// Sanitized as clio info prints it: the catalog is a READER and hands over whatever the descriptor
				// says, and this string ends up on a card a person reads.
				? new ToolContractInstall(packageName, TextUtilities.SanitizeVersionForDisplay(version),
					BundledSource, clioVersion)
				: Unreadable(packageName, clioVersion, diagnosis);
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			// A contract lookup never fails over this field, and an exception message is not an explanation a
			// person on the other side of an approval card can act on.
			return Unreadable(packageName, clioVersion,
				$"The version of the bundled {packageName} archive could not be read. Reinstall or update clio itself.");
		}
	}

	private static ToolContractInstall Unreadable(string packageName, string clioVersion, string? diagnosis) =>
		new(packageName, null, BundledSource, clioVersion,
			string.IsNullOrWhiteSpace(diagnosis)
				? $"The version of the bundled {packageName} archive could not be read. Reinstall or update clio itself."
				: diagnosis);
}
