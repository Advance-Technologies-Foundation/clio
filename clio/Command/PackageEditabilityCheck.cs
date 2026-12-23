using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>Whether a package accepts changes, and why not when it does not.</summary>
/// <param name="IsEditable"><see langword="true"/> when the package accepts changes.</param>
/// <param name="Reason">Why the package is not editable; empty when it is.</param>
public sealed record PackageEditability(bool IsEditable, string Reason);

/// <summary>
/// The one rule that decides whether a package is editable, as the platform decides it: its <c>Maintainer</c> equals the
/// <c>Maintainer</c> system setting and its <c>InstallType</c> is 0.
/// </summary>
/// <remarks>
/// The platform compares the two maintainer values exactly (<c>SysPackage.Maintainer</c> against the setting), so a value
/// that differs only by case or by surrounding spaces is a foreign package. An unset setting makes no package editable,
/// rather than matching every package with a blank maintainer.
/// <para>Users: <c>bind-printable</c>, and the <c>editable</c> flag of <c>update-sys-setting-definition</c>'s package
/// bindings. The application target resolver keeps its own, trimming comparison, because app
/// creation has always matched a setting with stray spaces. <c>PackageDeletionPreflight</c> also keeps its own rule: it
/// answers "is this package foreign, so a delete must be confirmed", where an unset setting leaves the install type to
/// decide instead of refusing every package.</para>
/// </remarks>
public interface IPackageEditabilityCheck {

	/// <summary>Reads the environment's <c>Maintainer</c> system setting through DataService.</summary>
	/// <param name="requestOptions">The timeout and deadline of the read; <see langword="null"/> sets no limit.</param>
	/// <returns>The setting value as stored, or <see langword="null"/> when it is not set.</returns>
	string? ReadSystemMaintainer(CreatioRequestOptions? requestOptions = null);

	/// <summary>Decides whether a package is editable.</summary>
	/// <param name="packageName">The package name, used in the reason.</param>
	/// <param name="packageMaintainer">The package's <c>SysPackage.Maintainer</c>.</param>
	/// <param name="installType">The package's <c>SysPackage.InstallType</c>.</param>
	/// <param name="systemMaintainer">The <c>Maintainer</c> system setting, as <see cref="ReadSystemMaintainer"/> read it.</param>
	/// <returns>The decision, with the reason when the package is not editable.</returns>
	PackageEditability Evaluate(string packageName, string? packageMaintainer, int installType, string? systemMaintainer);
}

/// <inheritdoc />
internal sealed class PackageEditabilityCheck(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: IPackageEditabilityCheck {

	/// <summary>The <c>InstallType</c> of a package that was not installed from an archive.</summary>
	internal const int EditableInstallType = 0;

	/// <summary>
	/// Stands for an <c>InstallType</c> that the environment did not return, for example when column rights hide it.
	/// Such a package is never editable: the check fails closed.
	/// </summary>
	internal const int UnknownInstallType = -1;

	/// <summary>The code of the system setting a package's maintainer is compared with.</summary>
	internal const string MaintainerSettingCode = "Maintainer";

	/// <inheritdoc />
	public string? ReadSystemMaintainer(CreatioRequestOptions? requestOptions = null) {
		SettingValueResponse response = SelectQueryHelper.ExecuteSelectQuery<SettingValueResponse>(
			applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery("SysSettingsValue",
				[new SelectQueryHelper.SelectQueryColumnDefinition("TextValue", "TextValue")],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("SysSettings.Code", MaintainerSettingCode,
						SelectQueryHelper.TextDataValueType)
				],
				rowCount: 2), requestOptions);
		return (response?.Rows ?? [])
			.Select(row => row.TextValue)
			.FirstOrDefault(value => !string.IsNullOrEmpty(value));
	}

	/// <inheritdoc />
	public PackageEditability Evaluate(string packageName, string? packageMaintainer, int installType,
		string? systemMaintainer) {
		if (string.IsNullOrEmpty(systemMaintainer)) {
			return new PackageEditability(false,
				$"the {MaintainerSettingCode} system setting is not set, so no package of this environment is editable");
		}
		if (installType == UnknownInstallType) {
			return new PackageEditability(false,
				$"the install type of package '{packageName}' could not be read, so it is not treated as editable");
		}
		if (installType != EditableInstallType) {
			return new PackageEditability(false,
				$"package '{packageName}' was installed from an archive or by a third party (InstallType {installType})");
		}
		if (!IsEditable(packageMaintainer, installType, systemMaintainer)) {
			return new PackageEditability(false,
				$"package '{packageName}' has maintainer '{packageMaintainer}', and the {MaintainerSettingCode} system "
				+ $"setting is '{systemMaintainer}'");
		}
		return new PackageEditability(true, string.Empty);
	}

	/// <summary>The editability rule: exact maintainer match, install type 0, and a set system maintainer.</summary>
	/// <param name="packageMaintainer">The package's maintainer.</param>
	/// <param name="installType">The package's install type.</param>
	/// <param name="systemMaintainer">The <c>Maintainer</c> system setting.</param>
	/// <returns><see langword="true"/> when the package is editable.</returns>
	internal static bool IsEditable(string? packageMaintainer, int? installType, string? systemMaintainer) =>
		!string.IsNullOrEmpty(systemMaintainer)
		&& installType == EditableInstallType
		&& string.Equals(packageMaintainer, systemMaintainer, StringComparison.Ordinal);

	private sealed class SettingValueResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<SettingValueRow> Rows { get; init; } = [];
	}

	private sealed class SettingValueRow {
		[JsonPropertyName("TextValue")]
		public string? TextValue { get; init; }
	}
}
