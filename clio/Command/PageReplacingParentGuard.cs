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
	/// that is blank or cannot be read refuses the create, and so does a target package that does not depend,
	/// directly or through other packages, on the parent's package, or whose dependencies cannot be read.</returns>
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
		if (CheckTargetDependsOnParent(options.TargetPackageUId, parent) is { } dependencyRefusal) {
			return dependencyRefusal;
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
	/// the target package does not depend on. A layer saved in the target would then rank below that parent
	/// instead of replacing it, so the create is refused unless the target reaches the parent's package through
	/// its package dependencies.
	/// </summary>
	private PageConflictDetails CheckTargetDependsOnParent(string targetPackageUId, PageDesignerHierarchySchema parent) {
		string targetPackageName = PageSchemaMetadataHelper.QueryPackageName(applicationClient, serviceUrlBuilder,
			targetPackageUId?.Trim());
		bool dependsOnParent = false;
		if (!string.IsNullOrWhiteSpace(targetPackageName)) {
			(IReadOnlyList<(string packageName, string dependsOnPackageName)> dependencies, string error) =
				PageSchemaMetadataHelper.QueryPackageDependencies(applicationClient, serviceUrlBuilder);
			dependsOnParent = string.IsNullOrWhiteSpace(error)
				&& DependsOn(targetPackageName, parent.PackageName, dependencies);
		}
		if (dependsOnParent) {
			return null;
		}
		return new PageConflictDetails {
			Reason = PageConflictReasons.ParentChanged,
			ExpectedSchemaUId = parent.UId,
			ExpectedPackageName = parent.PackageName,
			TargetPackageName = string.IsNullOrWhiteSpace(targetPackageName) ? targetPackageUId?.Trim() : targetPackageName
		};
	}

	private static bool DependsOn(string packageName, string dependencyName,
		IReadOnlyList<(string packageName, string dependsOnPackageName)> dependencies) {
		ILookup<string, string> direct = dependencies.ToLookup(d => d.packageName, d => d.dependsOnPackageName,
			StringComparer.OrdinalIgnoreCase);
		HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase) { packageName };
		Queue<string> pending = new([packageName]);
		while (pending.Count > 0) {
			foreach (string next in direct[pending.Dequeue()]) {
				if (string.Equals(next, dependencyName, StringComparison.OrdinalIgnoreCase)) {
					return true;
				}
				if (visited.Add(next)) {
					pending.Enqueue(next);
				}
			}
		}
		return false;
	}

	private static bool UIdsMatch(string left, string right) =>
		Guid.TryParse(left, out Guid leftGuid) && Guid.TryParse(right, out Guid rightGuid) && leftGuid == rightGuid;
}
