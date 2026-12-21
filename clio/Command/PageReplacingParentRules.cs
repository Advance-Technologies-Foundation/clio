namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// Stateless rules of the guarded create of a replacing page schema (ENG-109662): the argument consistency check
/// and the refusal text. They hold no dependency, so they stay static and outside the DI-resolved
/// <see cref="PageReplacingParentGuard"/>, which only reads Creatio.
/// </summary>
internal static class PageReplacingParentRules {
	/// <summary>
	/// Validates the combination of the parent preconditions with the other <c>update-page</c> arguments.
	/// </summary>
	/// <param name="options">The write request.</param>
	/// <returns><c>null</c> when the arguments are consistent; otherwise the error. Nothing is written then.</returns>
	internal static string ValidateArguments(PageUpdateOptions options) {
		List<(string Name, string Value)> guard = [
			("parent-schema-uid", options.ParentSchemaUId),
			("parent-package-name", options.ParentPackageName),
			("parent-checksum", options.ParentChecksum)
		];
		if (!options.HasParentGuard) {
			return null;
		}
		List<string> missing = guard.Where(pair => string.IsNullOrWhiteSpace(pair.Value)).Select(pair => pair.Name).ToList();
		if (missing.Count > 0) {
			return $"{string.Join(", ", missing)} must be passed with a value: parent-schema-uid, parent-package-name "
				+ "and parent-checksum guard the create together. Nothing was written.";
		}
		if (!Guid.TryParse(options.ParentSchemaUId, out _)) {
			return $"parent-schema-uid '{options.ParentSchemaUId.Trim()}' is not a valid GUID. Nothing was written.";
		}
		if (string.IsNullOrWhiteSpace(options.TargetPackageUId)) {
			return "parent-schema-uid / parent-package-name / parent-checksum create a replacing schema in the package "
				+ "you name: pass that package as target-package-uid. Nothing was written.";
		}
		if (!string.IsNullOrWhiteSpace(options.TargetSchemaUId)) {
			return "parent-schema-uid / parent-package-name / parent-checksum guard the create of a new replacing schema "
				+ "and cannot be combined with target-schema-uid, which writes into an existing schema. Nothing was written.";
		}
		if (options.Force) {
			return "parent-schema-uid / parent-package-name / parent-checksum cannot be combined with force: force skips "
				+ "the check they ask for. Nothing was written.";
		}
		if (!string.IsNullOrWhiteSpace(options.ExpectedChecksum)) {
			return "checksum (CLI: --expected-checksum) describes an existing editable schema, and a guarded create "
				+ "has none: pass the replaced layer's checksum as parent-checksum only. Nothing was written.";
		}
		return null;
	}

	/// <summary>
	/// Builds the error text of a refused guarded create.
	/// </summary>
	/// <param name="schemaName">The page schema name.</param>
	/// <param name="details">The refusal.</param>
	/// <returns>The message; it always states that nothing was written.</returns>
	internal static string DescribeRefusal(string schemaName, PageConflictDetails details) {
		string detail = details.Reason switch {
			PageConflictReasons.ParentChanged when details.TargetPackageName is not null =>
				$"the target package '{details.TargetPackageName}' does not rank above package "
				+ $"'{details.ExpectedPackageName}' of the parent layer uId={details.ExpectedSchemaUId} in the package "
				+ "hierarchy (SysPackage.HierarchyLevel), or a level could not be read; a layer saved there would rank "
				+ "below the parent instead of replacing it. Pick a target package that ranks above the parent's package, "
				+ "for example one that depends on it",
			PageConflictReasons.ParentChanged => details.ActualSchemaUId is null
				? "the layer the new schema would replace could not be read"
				: $"the layer the new schema would replace is now uId={details.ActualSchemaUId} in package "
					+ $"'{details.ActualPackageName}', not uId={details.ExpectedSchemaUId} in package "
					+ $"'{details.ExpectedPackageName}' (another layer was added or removed)",
			PageConflictReasons.ParentChecksumUnavailable =>
				$"the checksum of the parent layer uId={details.ExpectedSchemaUId} in package '{details.ExpectedPackageName}' "
				+ "is blank or could not be read, so parent-checksum cannot be verified",
			PageConflictReasons.ParentChecksumMismatch =>
				$"the parent layer uId={details.ExpectedSchemaUId} in package '{details.ExpectedPackageName}' changed since "
				+ $"it was read: expectedChecksum={details.ExpectedChecksum}, actualChecksum={details.ActualChecksum}",
			PageConflictReasons.SchemaCreatedExternally =>
				$"the target package already holds a layer of the page (uId={details.ActualSchemaUId}); a guarded create "
				+ "never writes into an existing schema",
			_ => details.Reason
		};
		return $"Create of the replacing schema of page '{schemaName}' refused (conflict: {details.Reason}): {detail}. "
			+ "Nothing was written. Re-read the page (get-page, get-page-hierarchy) and decide again; do not retry with "
			+ "the actual values without confirming the change they describe.";
	}
}
