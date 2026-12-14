using System;
using System.Collections.Generic;

namespace Clio.Common;

/// <summary>
/// One value row of a system setting (<c>SysSettingsValue</c>) as read before and after a definition change.
/// </summary>
/// <remarks>
/// Every mapped column is kept so two snapshots compare by value: equal snapshots of the same row Id prove that
/// the row was not written. <see cref="ModifiedOn"/> also covers the Binary value, which is not mapped.
/// </remarks>
/// <param name="Id">The row Id.</param>
/// <param name="SysAdminUnitId">The user or role the value belongs to; All employees for the default.</param>
/// <param name="IsDef">The platform's default-row flag.</param>
/// <param name="TextValue">The text value.</param>
/// <param name="IntegerValue">The integer value.</param>
/// <param name="FloatValue">The decimal value.</param>
/// <param name="BooleanValue">The boolean value.</param>
/// <param name="DateTimeValue">The date and time value.</param>
/// <param name="GuidValue">The lookup value.</param>
/// <param name="ModifiedOn">When the row was last written.</param>
public sealed record SysSettingValueRowSnapshot(
	Guid Id,
	Guid SysAdminUnitId,
	bool IsDef,
	string TextValue,
	int IntegerValue,
	decimal FloatValue,
	bool BooleanValue,
	DateTime DateTimeValue,
	Guid GuidValue,
	DateTime ModifiedOn) {

	//TextValue holds a SecureText setting's stored secret, and the generated ToString would print it wherever the
	//row is formatted.
	private bool PrintMembers(System.Text.StringBuilder builder) {
		builder.Append($"Id = {Id}, SysAdminUnitId = {SysAdminUnitId}, ModifiedOn = {ModifiedOn:O}");
		return true;
	}
}

/// <summary>
/// The stored definition of a system setting and its value rows.
/// </summary>
/// <param name="Id">The setting Id.</param>
/// <param name="Code">The code as stored.</param>
/// <param name="Name">The name in the connected user's culture.</param>
/// <param name="Description">The description in the connected user's culture; empty when none.</param>
/// <param name="ValueTypeName">The stored value type name, for example <c>Text</c> or <c>Lookup</c>.</param>
/// <param name="ReferenceSchemaUId">The lookup's entity schema UId; <see cref="Guid.Empty"/> when not set.</param>
/// <param name="ReferenceSchemaName">The lookup's entity schema name; <see langword="null"/> when not set.</param>
/// <param name="IsCacheable">The caching flag.</param>
/// <param name="IsPersonal">The "save value for current user" flag.</param>
/// <param name="IsSSPAvailable">The "allow reading for portal users" flag.</param>
/// <param name="ValueRows">Every value row of the setting, in no particular order.</param>
public sealed record SysSettingDefinitionSnapshot(
	Guid Id,
	string Code,
	string Name,
	string Description,
	string ValueTypeName,
	Guid ReferenceSchemaUId,
	string ReferenceSchemaName,
	bool IsCacheable,
	bool IsPersonal,
	bool IsSSPAvailable,
	IReadOnlyList<SysSettingValueRowSnapshot> ValueRows);

/// <summary>
/// The complete definition sent to <c>UpdateSysSettingRequest</c>.
/// </summary>
/// <param name="Id">The setting Id.</param>
/// <param name="Code">The code to store; the stored code, so its case cannot change.</param>
/// <param name="Name">The name to store.</param>
/// <param name="Description">The description to store; empty clears it.</param>
/// <param name="ValueTypeName">The value type to store; the stored one.</param>
/// <param name="ReferenceSchemaUId">The lookup's entity schema UId to store; <see cref="Guid.Empty"/> sends none.</param>
/// <param name="IsCacheable">The caching flag to store.</param>
/// <param name="IsPersonal">The "save value for current user" flag to store.</param>
/// <param name="IsSSPAvailable">The portal flag to store; the stored one.</param>
public sealed record SysSettingDefinitionWrite(
	Guid Id,
	string Code,
	string Name,
	string Description,
	string ValueTypeName,
	Guid ReferenceSchemaUId,
	bool IsCacheable,
	bool IsPersonal,
	bool IsSSPAvailable);

/// <summary>
/// A package data binding of <c>SysSettings</c> that ships a setting's definition row.
/// </summary>
/// <param name="PackageName">The package that holds the binding.</param>
/// <param name="BindingName">The binding name.</param>
/// <param name="Maintainer">The package maintainer.</param>
/// <param name="InstallType">The package install type; 0 is a package developed on this environment.</param>
/// <param name="Unverified">Whether the binding's data could not be parsed, so it may or may not ship the row.</param>
public sealed record SysSettingDefinitionBinding(
	string PackageName,
	string BindingName,
	string Maintainer,
	int? InstallType,
	bool Unverified);
