using System;
using System.Collections.Generic;

namespace Clio.Common;

/// <summary>How the environment answered a <c>DeleteSysSettingRequest</c>.</summary>
public enum SysSettingDeleteCallKind {

	/// <summary>A 2xx answer (or an answer of unknown status) with a non-negative <c>rowsAffected</c>.</summary>
	Completed,

	/// <summary>403, or a body whose error code is <c>SecurityException</c>.</summary>
	Forbidden,

	/// <summary>Any other answer: another failure status, <c>success: false</c>, or a negative <c>rowsAffected</c>.</summary>
	Failed
}

/// <summary>The answer of one <c>DeleteSysSettingRequest</c>.</summary>
/// <remarks>
/// It never decides whether the setting is gone: <c>rowsAffected</c> is 0 both for a setting someone else deleted and
/// for a delete whose later cache step answered false, so the caller reads the database back.
/// </remarks>
/// <param name="Kind">How the call ended.</param>
/// <param name="RowsAffected">The platform's count for <see cref="SysSettingDeleteCallKind.Completed"/>; otherwise
/// <see langword="null"/>, because a failed call reports -1, which is not a count.</param>
/// <param name="StatusCode">The HTTP status, when the client keeps it.</param>
/// <param name="ServerMessage">The platform's own error text, unfenced; <see langword="null"/> when there is none.</param>
public sealed record SysSettingDeleteCall(SysSettingDeleteCallKind Kind, int? RowsAffected, int? StatusCode,
	string ServerMessage);

/// <summary>A package data binding row of <c>SysPackageSchemaData</c> with its package's columns.</summary>
/// <param name="UId">The binding's UId.</param>
/// <param name="Name">The binding name.</param>
/// <param name="Data">The bound data as stored: JSON text or base64 of it.</param>
/// <param name="PackageName">The package that holds the binding.</param>
/// <param name="PackageMaintainer">The package's maintainer.</param>
/// <param name="PackageInstallType">The package's install type; <see langword="null"/> when not returned.</param>
/// <param name="PackageIsLocked">The package's lock flag; <see langword="null"/> when not returned.</param>
public sealed record PackageBindingRow(Guid UId, string Name, string Data, string PackageName,
	string PackageMaintainer, int? PackageInstallType, bool? PackageIsLocked);

/// <summary>The package data bindings of one entity schema.</summary>
/// <param name="Rows">The bindings read.</param>
/// <param name="Truncated">Whether the read hit its row cap, so bindings may be missing.</param>
public sealed record PackageBindingRows(IReadOnlyList<PackageBindingRow> Rows, bool Truncated);

/// <summary>The value rows of one system setting.</summary>
/// <param name="Units">The value rows read, with their administration units.</param>
/// <param name="Truncated">Whether the read hit its row cap, so value rows may be missing.</param>
public sealed record SysSettingValueRows(IReadOnlyList<SysSettingValueUnit> Units, bool Truncated);
