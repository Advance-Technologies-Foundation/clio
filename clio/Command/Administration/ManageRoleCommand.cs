using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command.ObjectRights;
using Clio.Common;
using Clio.Common.ObjectRights;
using CommandLine;

namespace Clio.Command.Administration;

/// <summary>Role hierarchy and membership operations.</summary>
[Verb("manage-role", HelpText = "Inspect and manage organizational, functional and manager roles.")]
public sealed class ManageRoleOptions : EnvironmentOptions {
	/// <summary>Requires the guarded server deletion endpoint only when removing functional associations.</summary>
	[RequiresPackage("cliogate", "2.0.0.50", Hint = "Run clio install-gate for this environment.")]
	public bool RequiresAdministrationGate => Action == "remove-functional";
	/// <summary>Operation to perform.</summary>
	[Option("action", Required = true, HelpText = "list | create | update | delete | ensure-manager | add-member | remove-member | memberships | members | functional-roles | add-functional | remove-functional")]
	public string Action { get; set; }
	/// <summary>Role identity.</summary>
	[Option("id", HelpText = "Role GUID; supply a new GUID for create.")]
	public Guid Id { get; set; }
	/// <summary>Exact name filter or new name.</summary>
	[Option("name", HelpText = "Exact name filter, or name for create/update.")]
	public string Name { get; set; }
	/// <summary>Role type.</summary>
	[Option("type", HelpText = "0 organization, 1 division, 2 manager (list only), 3 team, 6 functional.")]
	public int? Type { get; set; }
	/// <summary>Parent role identity.</summary>
	[Option("parent-id", HelpText = "Parent role GUID for create/update; organizational role for ensure-manager.")]
	public Guid? ParentId { get; set; }
	/// <summary>User identity for membership operations.</summary>
	[Option("user-id", HelpText = "User GUID for add-member/remove-member/memberships.")]
	public Guid UserId { get; set; }
	/// <summary>Functional role to associate with the organizational role.</summary>
	[Option("functional-id", HelpText = "Functional role GUID for add-functional/remove-functional.")]
	public Guid FunctionalId { get; set; }
	/// <summary>Reads effective rather than direct memberships.</summary>
	[Option("effective", HelpText = "Read effective memberships, including inheritance and delegation.")]
	public bool Effective { get; set; }
	/// <summary>Read offset.</summary>
	[Option("offset", Default = 0, HelpText = "List offset.")]
	public int Offset { get; set; }
	/// <summary>Read page size.</summary>
	[Option("limit", Default = 100, HelpText = "List page size, from 1 to 200.")]
	public int Limit { get; set; } = 100;
	/// <summary>Package that receives a created functional role, so the role installs with the app.</summary>
	[Option("package", HelpText = "create only: also bind the new functional role (type 6) into this package (the app's), so it installs with the app and the rows that name it can be bound. Checked before the role is created.")]
	public string Package { get; set; }
	/// <summary>Explicit CLI apply intent.</summary>
	[Option("confirm", HelpText = "Apply a mutation.")]
	public bool Confirm { get; set; }
}

/// <summary>Executes role operations through native administration services.</summary>
public sealed class ManageRoleCommand(IAdministrationService administration, IRolePackageBinder packageBinder,
	ILogger logger) : Command<ManageRoleOptions> {
	private const string CreateAction = "create";

	/// <inheritdoc />
	public override int Execute(ManageRoleOptions options) {
		try {
			if (options.Action is not ("list" or "memberships" or "members" or "functional-roles") && !options.Confirm) {
				throw new ArgumentException("Mutations require --confirm.");
			}
			if (BindsToPackage(options)) {
				return CreateBound(options);
			}
			object result;
			switch (options.Action) {
				case "list": result = administration.ListUnits(options.Id == Guid.Empty ? null : options.Id, options.Name, options.Type, options.Offset, options.Limit, rolesOnly: true); break;
				case CreateAction: result = administration.CreateRole(options.Id, options.Name, options.Type ?? -1, options.ParentId ?? Guid.Empty); break;
				case "update": result = administration.UpdateRole(options.Id, options.Name, options.ParentId); break;
				case "delete": administration.DeleteRole(options.Id); result = new { id = options.Id, deleted = true }; break;
				case "ensure-manager": result = administration.EnsureManager(options.ParentId ?? Guid.Empty); break;
				case "add-member": result = administration.SetMembership(options.UserId, options.Id, false); break;
				case "remove-member": result = administration.SetMembership(options.UserId, options.Id, true); break;
				case "memberships": result = administration.GetMemberships(options.UserId, options.Effective, options.Offset, options.Limit); break;
				case "members": result = administration.GetMembers(options.Id, options.Effective, options.Offset, options.Limit); break;
				case "functional-roles": result = administration.GetFunctionalRoles(options.Id, options.Offset, options.Limit); break;
				case "add-functional": result = administration.SetFunctionalRole(options.Id, options.FunctionalId, false); break;
				case "remove-functional": result = administration.SetFunctionalRole(options.Id, options.FunctionalId, true); break;
				default: throw new ArgumentException("Unknown role action. See manage-role help for supported actions.");
			}
			logger.WriteInfo(JsonSerializer.Serialize(result));
			if (result is JsonElement state && state.ValueKind == JsonValueKind.Object
				&& state.TryGetProperty("completed", out JsonElement completed) && !completed.GetBoolean()) {
				logger.WriteError("The association was removed but follow-up processing failed. Inspect the receipt and effective membership; use role-redistribute if license reconciliation is required.");
				return 1;
			}
			return 0;
		} catch (Exception ex) when (ex is ArgumentException or AdministrationStateException) {
			logger.WriteError(ex.Message);
			return 1;
		} catch (Exception) {
			logger.WriteError("The role operation failed. Check permissions and inspect the role before retrying; partial changes may exist.");
			return 1;
		}
	}

	// An empty package is absent on every action, as an MCP client may send "" for an optional argument. A blank one
	// is ignored on another action too.
	private static bool BindsToPackage(ManageRoleOptions options) {
		bool blank = string.IsNullOrWhiteSpace(options.Package);
		if (string.IsNullOrEmpty(options.Package) || (options.Action != CreateAction && blank)) {
			return false;
		}
		if (options.Action != CreateAction) {
			throw new ArgumentException("package (--package on the command line) applies only to create.");
		}
		// A whitespace-only package would create the role unbound, which the caller who typed one did not ask for.
		if (blank) {
			throw new ArgumentException("package (--package on the command line) is blank: name the app's "
				+ "package that receives the role, or leave package out. Nothing was changed.");
		}
		return true;
	}

	private bool RoleExists(Guid id) {
		try {
			return administration.ListUnits(id, null, null, 0, 1).GetArrayLength() != 0;
		} catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			throw new ArgumentException("The site could not be read to check whether the role exists. Nothing was "
				+ "changed.", ex);
		}
	}

	// Every check of the binding runs before the role is created; only the binding itself can fail after it.
	private int CreateBound(ManageRoleOptions options) {
		Guid parentId = options.ParentId ?? Guid.Empty;
		int type = options.Type ?? -1;
		// A repeat of a create that went through must not reach the binding checks: their refusal would read as
		// "choose another name", and a new name with a new id makes a second role.
		if (RoleExists(options.Id)) {
			throw new AdministrationConflictException("The role ID already exists. Read it and use update explicitly; "
				+ "to bind an existing role, use create-data-binding-db.");
		}
		RolePackageTarget target = packageBinder.Prepare(options.Package.Trim(), options.Name, options.Id, type, parentId);
		if (target.Warning is not null) {
			logger.WriteWarning(target.Warning);
		}
		JsonElement role = administration.CreateRole(options.Id, options.Name, type, parentId);
		RolePackageBinding bound;
		bool unexpected = false;
		try {
			bound = packageBinder.Bind(target, options.Id);
		} catch (Exception ex) when (ex is not OperationCanceledException) {
			// The binder answers every failure of the site itself, so this is a fault of its own. The role exists now:
			// the caller still needs the step that completes it.
			logger.WriteDebug($"Binding the new role stopped on {ex.GetType().FullName}.");
			bound = new RolePackageBinding(RolePackageBindingStatus.Unconfirmed);
			unexpected = true;
		}
		foreach (string warning in bound.Warnings) {
			logger.WriteWarning(warning);
		}
		if (bound.Status != RolePackageBindingStatus.Bound) {
			logger.WriteInfo(JsonSerializer.Serialize(role));
			UnboundRole row = new(options.Id, options.Name, type, parentId, ConnectionType(role), true);
			string binding = $"package-name={target.PackageName}, schema-name={UnboundRoleFinder.AdminUnitSchema}, "
				+ $"binding-name={target.BindingName} and rows={UnboundRoleText.Rows([row])} (on the command line "
				+ "--package, --schema, --binding-name and --rows), with resolve-only first (an argument of the MCP tool)";
			logger.WriteError(NotBound(bound, target, parentId, binding, unexpected));
			return 1;
		}
		JsonNode answer = JsonNode.Parse(role.GetRawText());
		JsonObject result = answer as JsonObject ?? new JsonObject { ["role"] = answer };
		result["package-binding"] = new JsonObject {
			["package"] = target.PackageName,
			["binding-name"] = target.BindingName
		};
		logger.WriteInfo(result.ToJsonString());
		return 0;
	}

	private const string CreateOnce = "Do not create it again, its id exists now.";

	// What a role that is not (known to be) bound needs next. binding: the create-data-binding-db arguments that bind it.
	private static string NotBound(RolePackageBinding bound, RolePackageTarget target, Guid parentId, string binding,
		bool unexpected) {
		string package = target.PackageName;
		if (bound.Status == RolePackageBindingStatus.Unconfirmed) {
			string unknownBecause = unexpected
				? "binding it stopped on an unexpected error, before, during or after the write"
				: "the binding write got no verdict from the site, or the binding could not be read back";
			return $"The role was created, but whether it is bound to package '{package}' is NOT known: "
				+ $"{unknownBecause}. {CreateOnce} Read binding '{target.BindingName}' with read-data-binding-db; "
				+ $"check that it holds the role's row with all six columns (Id, Name, SysAdminUnitTypeValue, "
				+ $"ParentRole, ConnectionType, Active); if the role or a column is missing, save the binding with "
				+ $"create-data-binding-db with {binding}.";
		}
		if (bound.Status == RolePackageBindingStatus.Incomplete) {
			return $"The role was created and binding '{target.BindingName}' of package '{package}' was saved, but the "
				+ $"site did not store column(s) {string.Join(", ", bound.MissingColumns)}: an install would add the "
				+ $"role without them. {CreateOnce} Save the binding again with create-data-binding-db with {binding}, "
				+ "then read it with read-data-binding-db.";
		}
		string refused = $"The role was created, but it is NOT bound to package '{package}': the site refused the binding. "
			+ CreateOnce;
		UnboundRolesResult parent = bound.ParentCheck;
		string afterwards = $"Then bind the new role with create-data-binding-db with {binding}.";
		if (parent is not null && parent.Roles.Any(role => !role.ParentOnly)) {
			// The parent check before the create was not read, and the one after the refusal names the cause.
			return $"{refused} Its parent is in no package, so the site refuses the new role's row. "
				+ UnboundRoleText.Describe(parent.Roles, package, afterwards, UnboundRoleSubject.CreatedRoleParent)
				+ (parent.Error is null ? string.Empty : " The check did not finish, so another role may be missing too.");
		}
		return parent?.Error is not null
			? $"{refused} Whether a package carries its parent ({parentId}) could not be read, before the create or "
				+ "after the refusal: if none does, the site refuses the new role's row until the parent is bound, so bind "
				+ "the parent first. " + afterwards
			: $"{refused} Bind it with create-data-binding-db with {binding}.";
	}

	// The created role's connection type, or 0 when the site's answer does not carry one as a number.
	private static int ConnectionType(JsonElement role) {
		if (role.ValueKind != JsonValueKind.Object || !role.TryGetProperty("ConnectionType", out JsonElement connection)) {
			return 0;
		}
		return connection.ValueKind == JsonValueKind.Number && connection.TryGetInt32(out int value) ? value : 0;
	}
}
