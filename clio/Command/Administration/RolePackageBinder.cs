using System;
using System.Linq;
using Clio.Command.ObjectRights;
using Clio.Common;

namespace Clio.Command.Administration;

/// <summary>Where a role that is about to be created is bound: decided, and checked, before the role exists.</summary>
/// <param name="PackageName">The package that receives the role's row.</param>
/// <param name="PackageUId">The UId of that package.</param>
/// <param name="BindingName">The binding that holds the row, <c>SysAdminUnit_&lt;role name&gt;</c>.</param>
public sealed record RolePackageTarget(string PackageName, Guid PackageUId, string BindingName);

/// <summary>
/// Binds a new functional role's <c>SysAdminUnit</c> row into the app's package, so the role installs with the app and
/// the rows that name it (object rights, workplace grants) can be bound too: Creatio refuses to bind a row whose role
/// no package carries.
/// </summary>
public interface IRolePackageBinder {

	/// <summary>
	/// Checks, before the role is created, that it can be bound: it is a functional role (an organizational role does
	/// not travel in a package), the package exists and accepts changes, the binding name is free in it, the binding's
	/// columns exist, and a package carries the parent role. Reads only.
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
	/// <see cref="UnboundRoleText.BoundColumns"/>. The row is matched by id, never by name, and the live row is not
	/// written. Never throws for a failure of the site.
	/// </summary>
	/// <param name="target">What <see cref="Prepare"/> answered.</param>
	/// <param name="roleId">The id of the role, created by now.</param>
	/// <returns><see langword="true"/> when the binding was saved.</returns>
	bool Bind(RolePackageTarget target, Guid roleId);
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
			throw new ArgumentException("package binds only a functional role (type 6). An organizational role does not "
				+ "travel in a package: an install adds a role before it sets its parent, and the target's database can "
				+ "refuse an organizational role without one. Create a functional role for the app, or create this one "
				+ "without package. Nothing was changed.");
		}
		PackageTargetResolution package = targetResolver.Resolve(packageName, requireEditable: true);
		if (!package.Success) {
			throw new ArgumentException($"{package.Error} Nothing was changed.");
		}
		string bindingName = $"{UnboundRoleFinder.AdminUnitSchema}_{NameInBinding(roleName, roleId)}";
		if (bindingWriter.FindBinding(package.PackageUId, bindingName) is not null) {
			throw new ArgumentException($"Package '{package.PackageName}' already has a binding named '{bindingName}', "
				+ "which this call would overwrite. Nothing was changed: give the role another name.");
		}
		try {
			bindingWriter.ProjectSchema(UnboundRoleFinder.AdminUnitSchema, UnboundRoleText.BoundColumns);
		} catch (InvalidOperationException ex) {
			throw new ArgumentException($"The role's row cannot be bound on this site: {ex.Message} Nothing was changed.",
				ex);
		}
		RefuseUnboundParent(package.PackageName, parentId);
		return new RolePackageTarget(package.PackageName, package.PackageUId, bindingName);
	}

	/// <inheritdoc />
	public bool Bind(RolePackageTarget target, Guid roleId) {
		try {
			bindingWriter.SaveBinding(new PackageRef(target.PackageUId, target.PackageName), target.BindingName,
				UnboundRoleFinder.AdminUnitSchema,
				bindingWriter.ProjectSchema(UnboundRoleFinder.AdminUnitSchema, UnboundRoleText.BoundColumns),
				[roleId.ToString()]);
			return true;
		} catch (Exception ex) when (ex is not OperationCanceledException) {
			return false;
		}
	}

	// The role's own row names its parent, so it binds only when a package carries the parent too.
	private void RefuseUnboundParent(string packageName, Guid parentId) {
		UnboundRolesResult found = unboundRoles.Find([parentId], null);
		if (found.Roles.Count > 0) {
			throw new ArgumentException("The new role could not be bound: its parent is in no package. "
				+ UnboundRoleText.Describe(found.Roles, packageName, "Then make this call.")
				+ " Nothing was changed.");
		}
		if (found.Error is not null) {
			throw new ArgumentException("Whether a package carries the parent role could not be read "
				+ $"({found.Error}), and a parent in no package would leave the new role out of package "
				+ $"'{packageName}'. Nothing was changed. Make the call again.");
		}
	}

	private static string NameInBinding(string roleName, Guid roleId) {
		string letters = new((roleName ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray());
		return letters.Length is > 0 and <= MaxNameInBinding ? letters : roleId.ToString("N");
	}
}
