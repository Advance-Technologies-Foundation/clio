namespace Clio.Command;

using System;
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

	private static bool UIdsMatch(string left, string right) =>
		Guid.TryParse(left, out Guid leftGuid) && Guid.TryParse(right, out Guid rightGuid) && leftGuid == rightGuid;
}
