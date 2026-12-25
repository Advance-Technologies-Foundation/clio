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
	/// that is blank or cannot be read refuses the create, and so does a target package that does not rank above the
	/// parent's package in the package hierarchy (<c>SysPackage.HierarchyLevel</c>), or whose rank cannot be read.</returns>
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
		if (CheckTargetRanksAboveParent(options.TargetPackageUId, parent) is { } rankRefusal) {
			return rankRefusal;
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
	/// The hierarchy the parent is read from spans the whole environment, so its top layer can sit in a package
	/// that ranks above the target. The platform orders the layers of a page by <c>SysPackage.HierarchyLevel</c>,
	/// lowest first, in the designer and in the runtime bundle alike, and package dependencies do not decide it:
	/// <c>Custom</c> depends on <c>CrtCore</c> only and still ranks above most packages. A layer saved in the target
	/// replaces the parent only when the target's level is higher, so the create is refused otherwise, and when
	/// either level cannot be read.
	/// </summary>
	private PageConflictDetails CheckTargetRanksAboveParent(string targetPackageUId, PageDesignerHierarchySchema parent) {
		string targetPackageName = PageSchemaMetadataHelper.QueryPackageName(applicationClient, serviceUrlBuilder,
			targetPackageUId?.Trim());
		if (!string.IsNullOrWhiteSpace(targetPackageName)) {
			(int? targetLevel, _) = PageSchemaMetadataHelper.QueryPackageHierarchyLevel(applicationClient,
				serviceUrlBuilder, targetPackageName);
			(int? parentLevel, _) = targetLevel is null
				? (null, null)
				: PageSchemaMetadataHelper.QueryPackageHierarchyLevel(applicationClient, serviceUrlBuilder,
					parent.PackageName);
			if (targetLevel > parentLevel) {
				return null;
			}
		}
		return new PageConflictDetails {
			Reason = PageConflictReasons.ParentChanged,
			ExpectedSchemaUId = parent.UId,
			ExpectedPackageName = parent.PackageName,
			TargetPackageName = string.IsNullOrWhiteSpace(targetPackageName) ? targetPackageUId?.Trim() : targetPackageName
		};
	}

	private static bool UIdsMatch(string left, string right) =>
		Guid.TryParse(left, out Guid leftGuid) && Guid.TryParse(right, out Guid rightGuid) && leftGuid == rightGuid;
}
