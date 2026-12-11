namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Newtonsoft.Json.Linq;

/// <summary>
/// Guards the creation of a replacing page schema by the layer it replaces (ENG-109662): the write is refused unless
/// the parent layer the new schema would sit on is still the one the caller read, with the same checksum.
/// </summary>
public interface IPageReplacingParentGuard {
	/// <summary>
	/// Compares the parent layer the new replacing schema would sit on with the caller's
	/// <see cref="PageUpdateOptions.ParentSchemaUId"/>, <see cref="PageUpdateOptions.ParentPackageName"/> and
	/// <see cref="PageUpdateOptions.ParentChecksum"/>.
	/// </summary>
	/// <param name="options">The write request carrying the parent preconditions.</param>
	/// <param name="parent">The top layer of the page as seen from the target package: the layer the new replacing
	/// schema replaces. <c>null</c> when it could not be read.</param>
	/// <returns><c>null</c> when the parent still matches; otherwise the refusal. Fails closed: a parent checksum
	/// that is blank or cannot be read refuses the create.</returns>
	PageConflictDetails Check(PageUpdateOptions options, PageDesignerHierarchySchema parent);
}

/// <inheritdoc cref="IPageReplacingParentGuard"/>
public sealed class PageReplacingParentGuard(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: IPageReplacingParentGuard {

	private const string ChecksumColumnName = "Checksum";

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

	/// <inheritdoc />
	public PageConflictDetails Check(PageUpdateOptions options, PageDesignerHierarchySchema parent) {
		string expectedUId = options.ParentSchemaUId.Trim();
		string expectedPackage = options.ParentPackageName.Trim();
		string expectedChecksum = options.ParentChecksum.Trim();
		if (parent is null || !UIdsMatch(parent.UId, expectedUId)
			|| !string.Equals(parent.PackageName, expectedPackage, StringComparison.OrdinalIgnoreCase)) {
			return new PageConflictDetails {
				Reason = PageConflictReasons.ParentChanged,
				ExpectedSchemaUId = expectedUId,
				ExpectedPackageName = expectedPackage,
				ActualSchemaUId = parent?.UId,
				ActualPackageName = parent?.PackageName
			};
		}
		(JToken row, _) = PageSchemaMetadataHelper.QuerySysSchemaLayerRow(applicationClient, serviceUrlBuilder,
			Guid.Parse(expectedUId), expectedPackage, (ChecksumColumnName, ChecksumColumnName));
		string actualChecksum = row?[ChecksumColumnName]?.ToString();
		if (string.IsNullOrWhiteSpace(actualChecksum)) {
			return new PageConflictDetails {
				Reason = PageConflictReasons.ParentChecksumUnavailable,
				ExpectedChecksum = expectedChecksum,
				ExpectedSchemaUId = expectedUId,
				ExpectedPackageName = expectedPackage
			};
		}
		if (!string.Equals(actualChecksum, expectedChecksum, StringComparison.Ordinal)) {
			return new PageConflictDetails {
				Reason = PageConflictReasons.ParentChecksumMismatch,
				ExpectedChecksum = expectedChecksum,
				ActualChecksum = actualChecksum,
				ExpectedSchemaUId = expectedUId,
				ExpectedPackageName = expectedPackage
			};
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
			PageConflictReasons.ParentChanged => details.ActualSchemaUId is null
				? "the layer the new schema would replace could not be read"
				: $"the layer the new schema would replace is now uId={details.ActualSchemaUId} in package "
					+ $"'{details.ActualPackageName}', not uId={details.ExpectedSchemaUId} in package "
					+ $"'{details.ExpectedPackageName}' (another layer was added or removed, or the target package does "
					+ "not depend on the parent's package)",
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

	private static bool UIdsMatch(string left, string right) =>
		Guid.TryParse(left, out Guid leftGuid) && Guid.TryParse(right, out Guid rightGuid) && leftGuid == rightGuid;
}
