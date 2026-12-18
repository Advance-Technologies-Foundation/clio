using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Clio.Command.ObjectRights;
using Clio.Common;
using Clio.Common.ObjectRights;

namespace Clio.Command.Administration;

/// <summary>Where a role that is about to be created is bound: decided, and checked, before the role exists.</summary>
/// <param name="PackageName">The package that receives the role's row.</param>
/// <param name="PackageUId">The UId of that package.</param>
/// <param name="BindingName">The binding that holds the row, <c>SysAdminUnit_&lt;role name&gt;</c>.</param>
/// <param name="Warning">What could not be checked; <see langword="null"/> when every check was made.</param>
public sealed record RolePackageTarget(string PackageName, Guid PackageUId, string BindingName, string Warning = null) {
	/// <summary>The new role's parent, checked again when the binding is refused after a parent check that was not read.</summary>
	public Guid ParentId { get; init; }
}

/// <summary>What became of the binding of a created role.</summary>
public enum RolePackageBindingStatus {
	/// <summary>The binding holds the role's row.</summary>
	Bound,
	/// <summary>The site refused the binding.</summary>
	Failed,
	/// <summary>The write got no verdict from the site, or the binding could not be read back: it may or may not hold
	/// the row.</summary>
	Unconfirmed,
	/// <summary>The binding holds the row, but the site did not store every column the row ships with.</summary>
	Incomplete
}

/// <summary>What became of the binding of a created role, and what the caller says next.</summary>
/// <param name="Status">What became of the binding.</param>
public sealed record RolePackageBinding(RolePackageBindingStatus Status) {
	/// <summary>The columns the read-back did not find; empty unless <see cref="RolePackageBindingStatus.Incomplete"/>.</summary>
	public IReadOnlyList<string> MissingColumns { get; init; } = [];

	/// <summary>What the save warned about, in clio's own words.</summary>
	public IReadOnlyList<string> Warnings { get; init; } = [];

	/// <summary>
	/// The parent check made again after the site refused the binding, when the check before the role was created
	/// was not read; <see langword="null"/> when it was not made.
	/// </summary>
	public UnboundRolesResult ParentCheck { get; init; }
}

/// <summary>
/// Binds a new functional role's <c>SysAdminUnit</c> row into the app's package, so the role installs with the app and
/// the rows that name it (object rights, workplace grants) can be bound too: Creatio refuses to bind a row whose role
/// no package carries.
/// </summary>
public interface IRolePackageBinder {

	/// <summary>
	/// Checks, before the role is created, that it can be bound: it is a functional role (an organizational role does
	/// not travel in a package), the package exists and accepts changes, a binding name is free in it (the role's
	/// letters, else its id), the binding's columns exist, and a package carries the parent role. Reads only. A parent check that cannot be read does not
	/// refuse: the answer's <see cref="RolePackageTarget.Warning"/> says so. No text of the site is put into a message.
	/// </summary>
	/// <param name="packageName">The package the role goes to.</param>
	/// <param name="roleName">The new role's name, from which the binding is named.</param>
	/// <param name="roleId">The new role's id.</param>
	/// <param name="type">The new role's <c>SysAdminUnitTypeValue</c>.</param>
	/// <param name="parentId">The new role's parent.</param>
	/// <returns>Where the role will be bound.</returns>
	/// <exception cref="ArgumentException">The role cannot be bound there; the message says why and what to do, and
	/// nothing was written.</exception>
	RolePackageTarget Prepare(string packageName, string roleName, Guid roleId, int type, Guid parentId);

	/// <summary>
	/// Saves a binding of <paramref name="target"/> that holds the role's row by its id, with every column of
	/// <see cref="UnboundRoleText.BoundColumns"/>, and reads it back: a column the site did not store answers
	/// <see cref="RolePackageBindingStatus.Incomplete"/>. The row is matched by id, never by name, and the live row is
	/// not written. A refused binding whose parent check was not read checks the parent again. Never throws for a
	/// failure of the site, and records no response of the site; the reason in <see cref="RolePackageBinding.ParentCheck"/>
	/// is the site's, for the caller to leave out.
	/// </summary>
	/// <param name="target">What <see cref="Prepare"/> answered.</param>
	/// <param name="roleId">The id of the role, created by now.</param>
	/// <returns>What became of the binding.</returns>
	RolePackageBinding Bind(RolePackageTarget target, Guid roleId);
}

/// <inheritdoc />
internal sealed class RolePackageBinder(
	IPackageTargetResolver targetResolver,
	IPackageDataBindingWriter bindingWriter,
	IUnboundRoleFinder unboundRoles) : IRolePackageBinder {

	private const int FunctionalRole = 6;
	private const int MaxNameInBinding = 50;

	/// <inheritdoc />
	public RolePackageTarget Prepare(string packageName, string roleName, Guid roleId, int type, Guid parentId) {
		if (type != FunctionalRole) {
			throw new ArgumentException("package (--package on the command line) binds only a functional role (type 6). "
				+ "An organizational role does not travel in a package: an install adds a role before it sets its parent, "
				+ "and the target's database can refuse an organizational role without one. Create a functional role for "
				+ "the app, or create this one without package. Nothing was changed.");
		}
		try {
			return PrepareTarget(packageName, roleName, roleId, parentId);
		} catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			throw new ArgumentException($"The site could not be read to check package '{packageName}' for the new "
				+ "role. Nothing was changed.", ex);
		}
	}

	private RolePackageTarget PrepareTarget(string packageName, string roleName, Guid roleId, Guid parentId) {
		PackageTargetResolution package = targetResolver.Resolve(packageName, requireEditable: true);
		if (!package.Success) {
			throw new ArgumentException(package.ResolutionFailed
				? $"{package.Error} Nothing was changed."
				: $"Package '{packageName}' could not be read from the site. Nothing was changed.");
		}
		string bindingName = FreeBindingName(package, roleName, roleId);
		try {
			bindingWriter.ProjectSchema(UnboundRoleFinder.AdminUnitSchema, UnboundRoleText.BoundColumns);
		} catch (InvalidOperationException ex) when (ex is not (WebException or IServiceVerdictFailure)) {
			throw new ArgumentException($"{UnboundRoleFinder.AdminUnitSchema} could not be read with the columns the "
				+ $"role's row ships with ({string.Join(", ", UnboundRoleText.BoundColumns)}). Nothing was changed.", ex);
		}
		return new RolePackageTarget(package.PackageName, package.PackageUId, bindingName,
			RefuseUnboundParent(package.PackageName, parentId)) { ParentId = parentId };
	}

	/// <inheritdoc />
	public RolePackageBinding Bind(RolePackageTarget target, Guid roleId) {
		bool writing = false;
		bool saved = false;
		List<string> warnings = [];
		// A refusal the writer records would reach the MCP answer as site-response, and manage-role shows no text of
		// the site: the scope keeps it out of the tool's own capture.
		using SiteResponseCapture.Scope siteResponse = SiteResponseCapture.Begin();
		try {
			DataBindingDbSchema schema =
				bindingWriter.ProjectSchema(UnboundRoleFinder.AdminUnitSchema, UnboundRoleText.BoundColumns);
			PackageRef package = new(target.PackageUId, target.PackageName);
			writing = true;
			Guid bindingUId = bindingWriter.SaveBindingWithInstallType(package, target.BindingName,
				new DataBindingContent(UnboundRoleFinder.AdminUnitSchema, schema, [roleId.ToString()]), null, RowById,
				PackageDataBindingWriter.DefaultInstallType, warnings);
			saved = true;
			// The platform can store fewer columns than it was sent, and a role without its type or parent arrives
			// wrong, so the answer rests on what was stored.
			StoredBindingShape stored = bindingWriter.ReadStoredShape(package, bindingUId);
			IReadOnlyList<string> said = InOwnWords(warnings, target);
			if (stored is null) {
				return new RolePackageBinding(RolePackageBindingStatus.Unconfirmed) { Warnings = said };
			}
			List<string> missing = DataBindingColumnRules.MissingStoredColumns(stored, schema);
			return new RolePackageBinding(missing.Count == 0
				? RolePackageBindingStatus.Bound
				: RolePackageBindingStatus.Incomplete) { MissingColumns = missing, Warnings = said };
		} catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			if (saved || (writing && ObjectRightsSupport.LeavesOutcomeUnknown(ex))) {
				return new RolePackageBinding(RolePackageBindingStatus.Unconfirmed) {
					Warnings = InOwnWords(warnings, target)
				};
			}
			return new RolePackageBinding(RolePackageBindingStatus.Failed) {
				ParentCheck = writing && target.Warning is not null
					? unboundRoles.Find([target.ParentId], UnboundRoleFinder.BeforeWriteCheckOptions())
					: null
			};
		}
	}

	// The marks of a binding saved without a policy: the row is matched by its id, and nothing is forced.
	private static readonly DataBindingColumnPolicy RowById = new(["Id"], []);

	// The environment's own save warning is site text: it is named, not shown. clio's own warnings pass as they are.
	private static IReadOnlyList<string> InOwnWords(IEnumerable<string> warnings, RolePackageTarget target) =>
		warnings.Select(warning => warning.Contains(PackageDataBindingWriter.EnvironmentSaveWarning, StringComparison.Ordinal)
				? $"The site saved binding '{target.BindingName}' with a warning of its own, which manage-role does not "
					+ "show. Read the binding with read-data-binding-db."
				: warning)
			.ToArray();

	// The role's own row names its parent, so it binds only when a package carries the parent too. Returns the warning
	// when that could not be read.
	private string RefuseUnboundParent(string packageName, Guid parentId) {
		UnboundRolesResult found = unboundRoles.Find([parentId], UnboundRoleFinder.BeforeWriteCheckOptions());
		string refusal = UnboundRoleText.Refusal(found, packageName, UnboundRoleSubject.RoleParent);
		if (refusal is not null) {
			throw new ArgumentException($"The new role could not be bound: its parent is in no package. {refusal}");
		}
		return found.Error is null
			? null
			: "Whether a package carries the parent role could not be read. If none does, binding the new role to "
				+ $"package '{packageName}' fails after the role is created, and the error names the call that binds it.";
	}

	// Named after the role's letters, or after its id when they are taken by another role's binding (two names can
	// share their ASCII letters) or there are none to use. Another binding is never overwritten.
	private string FreeBindingName(PackageTargetResolution package, string roleName, Guid roleId) {
		string letters = new((roleName ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray());
		string byId = PackageDataBindingNames.For(UnboundRoleFinder.AdminUnitSchema, roleId.ToString("N"));
		string byName = letters.Length is > 0 and <= MaxNameInBinding
			? PackageDataBindingNames.For(UnboundRoleFinder.AdminUnitSchema, letters)
			: byId;
		string[] candidates = byName == byId ? [byId] : [byName, byId];
		return candidates.FirstOrDefault(name => bindingWriter.FindBinding(package.PackageUId, name) is null)
			?? throw new ArgumentException($"Package '{package.PackageName}' already has a binding named '{byId}', "
				+ "which this call would overwrite. Nothing was changed.");
	}
}
