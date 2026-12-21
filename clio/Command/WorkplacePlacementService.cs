using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.ObjectRights;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// What to place where: one section, one navigation workplace, the roles that see it, and the package that ships
/// the result.
/// </summary>
/// <param name="EnvironmentName">Registered clio environment.</param>
/// <param name="PackageName">Package that ships every row; blank resolves the environment's current package.</param>
/// <param name="SectionCode">The section's <c>SysModule.Code</c>.</param>
/// <param name="WorkplaceName">Workplace to create or reuse, matched by name and client type.</param>
/// <param name="ClientType"><c>web</c> or <c>mobile</c>.</param>
/// <param name="Roles"><c>SysAdminUnit</c> names or ids that see the workplace; may be empty.</param>
/// <param name="RemoveFromMyApplications">Move the section's <c>My applications</c> placement instead of adding one.</param>
/// <param name="Position">Optional workplace position in the switcher.</param>
/// <param name="Mode">
/// <c>existing</c> (the workplace must already exist), <c>new</c> (create it; refused when a same-named workplace
/// exists that the target package does not already ship), <c>none</c> (write nothing, only report where the section is),
/// or blank to reuse the workplace when it exists and create it otherwise.
/// </param>
/// <param name="WorkplaceType">
/// <c>general</c>, <c>portal</c> or <c>self-service</c>: the type a created workplace gets, and the type a reused one
/// must already have (its type is never changed). Blank keeps the platform default on create and checks nothing.
/// </param>
public sealed record WorkplacePlacementRequest(
	string EnvironmentName,
	string PackageName,
	string SectionCode,
	string WorkplaceName,
	string ClientType,
	IReadOnlyList<string> Roles,
	bool RemoveFromMyApplications,
	int? Position,
	string Mode = null,
	string WorkplaceType = null);

/// <summary>A workplace that holds the section.</summary>
/// <param name="Id">Workplace id.</param>
/// <param name="Name">Workplace name.</param>
public sealed record WorkplaceLocation(
	[property: JsonPropertyName("id")] Guid Id,
	[property: JsonPropertyName("name")] string Name);

/// <summary>The workplace the section was placed in.</summary>
/// <param name="Id">Workplace id.</param>
/// <param name="Name">Workplace name.</param>
/// <param name="ClientType">Client type name (Web or Mobile).</param>
/// <param name="Type">
/// The workplace type read back: <c>general</c>, <c>portal</c> or <c>self-service</c>, another type's name, or null
/// when the type is empty.
/// </param>
/// <param name="Position">Position read back after the write.</param>
/// <param name="Created">Whether this call created the workplace (false: an existing one was reused).</param>
/// <param name="BindingName">
/// Data binding that ships the workplace row; null when another package ships it, so it was used but not bound.
/// </param>
public sealed record WorkplacePlacementWorkplace(
	[property: JsonPropertyName("id")] Guid Id,
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("client-type")] string ClientType,
	[property: JsonPropertyName("type")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Type,
	[property: JsonPropertyName("position")] int Position,
	[property: JsonPropertyName("created")] bool Created,
	[property: JsonPropertyName("binding-name")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string BindingName);

/// <summary>The section placement (<c>SysModuleInWorkplace</c> row).</summary>
/// <param name="SectionId">The <c>SysModule</c> id.</param>
/// <param name="Code">The section code.</param>
/// <param name="PlacementId">The <c>SysModuleInWorkplace</c> row id.</param>
/// <param name="Action"><c>moved</c>, <c>created</c> or <c>already-present</c>.</param>
/// <param name="BindingName">Data binding that ships the placement row; null when another package ships it.</param>
public sealed record WorkplacePlacementSection(
	[property: JsonPropertyName("section-id")] Guid SectionId,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("placement-id")] Guid PlacementId,
	[property: JsonPropertyName("action")] string Action,
	[property: JsonPropertyName("binding-name")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string BindingName);

/// <summary>One role grant (<c>SysAdminUnitInWorkplace</c> row).</summary>
/// <param name="Name">Role name.</param>
/// <param name="RoleId">The <c>SysAdminUnit</c> id.</param>
/// <param name="GrantId">The <c>SysAdminUnitInWorkplace</c> row id.</param>
/// <param name="Action"><c>granted</c> or <c>already-granted</c>.</param>
/// <param name="BindingName">Data binding that ships the grant row; null when another package ships it.</param>
public sealed record WorkplacePlacementRole(
	[property: JsonPropertyName("role-id")] Guid RoleId,
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("grant-id")] Guid GrantId,
	[property: JsonPropertyName("action")] string Action,
	[property: JsonPropertyName("binding-name")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string BindingName);

/// <summary>
/// A write the call started: a row upsert; with no <paramref name="Id"/>, the creation of an empty binding; or, with
/// <paramref name="Action"/> <c>binding-dropped</c>, the removal of a binding from the package (its rows stay on the
/// environment).
/// </summary>
/// <param name="Schema">Entity schema of the row or binding.</param>
/// <param name="Id">The written row id; null for a created or dropped binding.</param>
/// <param name="BindingName">The binding the row was upserted into, or that was created or dropped.</param>
/// <param name="Action"><c>binding-dropped</c> for a dropped binding; null for an upsert or a created binding.</param>
public sealed record WorkplacePlacementWrite(
	[property: JsonPropertyName("schema")] string Schema,
	[property: JsonPropertyName("id")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	Guid? Id,
	[property: JsonPropertyName("binding-name")] string BindingName,
	[property: JsonPropertyName("action")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Action = null);

/// <summary>
/// A binding of the target package that ships the <c>My applications</c> workplace, or a role grant on it, looked at
/// after a move out of <c>My applications</c>.
/// </summary>
/// <param name="BindingName">The binding.</param>
/// <param name="Schema"><c>SysWorkplace</c> or <c>SysAdminUnitInWorkplace</c>.</param>
/// <param name="Action"><c>dropped</c> (removed from the package; the rows stay on the environment) or <c>kept</c>.</param>
/// <param name="Reason">Why it was dropped or kept.</param>
public sealed record WorkplacePlacementSourceBinding(
	[property: JsonPropertyName("binding-name")] string BindingName,
	[property: JsonPropertyName("schema")] string Schema,
	[property: JsonPropertyName("action")] string Action,
	[property: JsonPropertyName("reason")] string Reason);

/// <summary>The outcome of <see cref="IWorkplacePlacementService.Place"/>.</summary>
/// <param name="PackageName">Package that ships every row.</param>
/// <param name="Workplace">The target workplace.</param>
/// <param name="Section">The section placement.</param>
/// <param name="Roles">The role grants this call asked for.</param>
/// <param name="Warnings">Non-fatal findings the caller should relay.</param>
/// <param name="SectionWorkplaces">Every workplace that holds the section after the call, read back.</param>
/// <param name="NextStep">After a write: how the user gets to see the change; null when nothing was written.</param>
/// <param name="Error">
/// Set when the call failed after its first write: what failed. <paramref name="Written"/> then lists what is already
/// on the environment, and <paramref name="Workplace"/>, <paramref name="Section"/> and
/// <paramref name="SectionWorkplaces"/> are null.
/// </param>
/// <param name="Written">Every write started before the failure, the failing one included; null on success.</param>
/// <param name="SourceBindings">
/// With <see cref="WorkplacePlacementRequest.RemoveFromMyApplications"/>: every binding of the target package that
/// ships <c>My applications</c> or a role grant on it, dropped or kept, with the reason; empty when there is none or
/// the flag is off.
/// </param>
/// <remarks>With mode <c>none</c>, <paramref name="PackageName"/>, <paramref name="Workplace"/> and
/// <paramref name="Section"/> are null and nothing was written.</remarks>
public sealed record WorkplacePlacementResult(
	string PackageName,
	WorkplacePlacementWorkplace Workplace,
	WorkplacePlacementSection Section,
	IReadOnlyList<WorkplacePlacementRole> Roles,
	IReadOnlyList<string> Warnings,
	IReadOnlyList<WorkplaceLocation> SectionWorkplaces,
	string NextStep = null,
	string Error = null,
	IReadOnlyList<WorkplacePlacementWrite> Written = null,
	IReadOnlyList<WorkplacePlacementSourceBinding> SourceBindings = null);

/// <summary>
/// Places a section in a navigation workplace, grants roles access to it, and ships every row it touches as a
/// package data binding.
/// </summary>
public interface IWorkplacePlacementService {

	/// <summary>
	/// Creates or reuses the workplace (matched by name and client type), places the section in it — moving the
	/// <c>My applications</c> placement when <see cref="WorkplacePlacementRequest.RemoveFromMyApplications"/> is
	/// set — grants the roles, binds every row into the package, and reads the result back. Re-running with the
	/// same request changes nothing. Nothing is deleted: a row the call does not own is left in place and reported
	/// as a warning. A move out of <c>My applications</c> is refused before any write when no role would see the
	/// target workplace, or when another package ships the moved row (installing it would undo the move). With that
	/// flag, once the target package places no section in <c>My applications</c> any more, the package's bindings to
	/// that workplace and to its role grants are dropped from the package (the workplace and the grants stay on the
	/// environment), so installing the package elsewhere no longer brings the shared workplace and its grants. An
	/// existing workplace another package ships is used but never bound into the target package, so installing
	/// either package cannot overwrite or remove the other's workplace; a position change for it is refused. A
	/// requested <see cref="WorkplacePlacementRequest.WorkplaceType"/> is set on a created workplace; a reused one of
	/// another type is refused before any write, because the type is never changed.
	/// </summary>
	/// <returns>
	/// The placement; or, when a step failed after the first write, a result whose
	/// <see cref="WorkplacePlacementResult.Error"/> says what failed and whose
	/// <see cref="WorkplacePlacementResult.Written"/> lists what is already on the environment. The navigation
	/// cache is reset in both cases, and a re-run converges.
	/// </returns>
	/// <exception cref="InvalidOperationException">
	/// A precondition failed. Every input (package, client type, section, roles) is resolved before the first
	/// write, so such a failure changes nothing. A role that no package carries is one: Creatio would refuse to bind
	/// its grant row, so the call is refused, naming the role and how to bind it.
	/// </exception>
	WorkplacePlacementResult Place(WorkplacePlacementRequest request);
}

/// <inheritdoc />
internal sealed class WorkplacePlacementService(
	IWorkplaceRepository repository,
	IDataBindingDbService dataBindingDbService,
	IPackageTargetResolver packageTargetResolver,
	INavigationCacheResetter navigationCacheResetter,
	IApplicationClient applicationClient,
	EnvironmentSettings environmentSettings,
	IUnboundRoleFinder unboundRoleFinder) : IWorkplacePlacementService {

	/// <summary>The binding <c>create-app</c> ships for <c>My applications</c>; culture-independent, unlike its name.</summary>
	internal const string MyApplicationsBindingName = "SysWorkplace_MyApps";

	/// <summary>The re-login instruction every navigation change needs.</summary>
	internal const string ReloginNote =
		"Workplace and section lists are cached per session: tell the user to log out and back in to see the change " +
		"(a browser refresh is not enough; no restart is needed).";

	// Per call: schema -> binding name -> bound row ids in the target package, so each binding is read once.
	private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _boundIds =
		new(StringComparer.OrdinalIgnoreCase);

	// Per call: every write made so far, reported when a later step fails.
	private readonly List<WorkplacePlacementWrite> _written = [];

	/// <summary>Name of the default workplace <c>create-app</c> places new sections in.</summary>
	internal const string MyApplicationsWorkplaceName = "My applications";

	internal const string WorkplaceSchema = "SysWorkplace";
	internal const string SectionPlacementSchema = "SysModuleInWorkplace";
	internal const string RoleGrantSchema = "SysAdminUnitInWorkplace";
	internal const string AdminUnitSchema = "SysAdminUnit";

	internal const string ActionMoved = "moved";
	internal const string ActionCreated = "created";
	internal const string ActionAlreadyPresent = "already-present";
	internal const string ActionGranted = "granted";
	internal const string ActionAlreadyGranted = "already-granted";

	internal const string SourceBindingDropped = "dropped";
	internal const string SourceBindingKept = "kept";
	internal const string WriteBindingDropped = "binding-dropped";

	private const string IdColumn = "Id";
	private const string WorkplaceColumn = WorkplaceSchema; // the lookup column is named after its schema

	internal const string ModeExisting = "existing";
	internal const string ModeNew = "new";
	internal const string ModeNone = "none";

	private static readonly Dictionary<string, string> ClientTypeNames = new(StringComparer.OrdinalIgnoreCase) {
		["web"] = "Web",
		["mobile"] = "Mobile"
	};

	private const string GeneralWorkplaceType = "general";

	/// <summary>
	/// The accepted workplace-type values: matched by the platform-seeded id, and by the culture-independent
	/// <c>SysWorkplaceType.Code</c> only when no seeded row exists and exactly one row carries the code.
	/// </summary>
	private static readonly IReadOnlyList<(string Value, int Code, Guid SeededId)> WorkplaceTypes = [
		(GeneralWorkplaceType, 0, new Guid("000a9225-728b-4778-a951-c42439ffe024")),
		("portal", 1, new Guid("111c7ff1-8224-45b0-a24e-fcc983fc0c70")),
		("self-service", 3, new Guid("a77fefc0-227d-4e21-9992-a9a7ee889e21"))
	];

	/// <inheritdoc />
	public WorkplacePlacementResult Place(WorkplacePlacementRequest request) {
		ArgumentNullException.ThrowIfNull(request);
		Validate(request);
		_boundIds.Clear();
		_written.Clear();
		List<string> warnings = [];
		string mode = NormalizeMode(request.Mode);
		if (mode == ModeNone) {
			// Leave the section where it is: nothing is resolved for writing and nothing is written.
			SectionModuleRecord unchanged = ResolveSection(request.SectionCode.Trim());
			return new WorkplacePlacementResult(null, null, null, [], warnings,
				ToLocations(repository.FindSectionPlacements(unchanged.Id)));
		}

		// Resolve every input before the first write, so a wrong argument changes nothing.
		PackageTargetResolution package = packageTargetResolver.Resolve(request.PackageName, requireEditable: true);
		if (!package.Success) {
			throw new InvalidOperationException(package.Error ?? "The target package could not be resolved.");
		}
		string clientTypeName = ClientTypeNames[request.ClientType.Trim()];
		Guid clientTypeId = repository.FindClientTypeId(clientTypeName)
			?? throw new InvalidOperationException(
				$"SysApplicationClientType '{clientTypeName}' was not found in the environment.");
		SectionModuleRecord section = ResolveSection(request.SectionCode.Trim());
		IReadOnlyList<AdminUnitRecord> roles = ResolveRoles(request.Roles ?? []);
		IReadOnlyList<WorkplaceTypeRecord> workplaceTypes = repository.FindWorkplaceTypes();
		Guid? requestedTypeId = ResolveWorkplaceType(request.WorkplaceType, workplaceTypes);
		string workplaceName = request.WorkplaceName.Trim();
		string bindingSuffix = BuildBindingSuffix(workplaceName, section.Code);
		HashSet<Guid> myApplicationsIds = FindMyApplicationsIds(request, clientTypeId);
		IReadOnlyList<WorkplaceJunctionRecord> sectionPlacements = repository.FindSectionPlacements(section.Id);
		HashSet<Guid> holdingSection = sectionPlacements.Select(row => row.WorkplaceId).ToHashSet();
		IReadOnlyList<WorkplaceRecord> existing = repository.FindWorkplaces(workplaceName, clientTypeId);
		// Prefer one of the requested type, then the one that already holds the section, so a re-run never spreads
		// the section over two of them.
		WorkplaceRecord reused = existing
			.OrderByDescending(record => requestedTypeId is null || record.TypeId == requestedTypeId)
			.ThenByDescending(record => holdingSection.Contains(record.Id))
			.FirstOrDefault();
		CheckModeAgainstExistingWorkplaces(request, package, mode, workplaceName, existing, reused);
		CheckWorkplaceType(reused, requestedTypeId, workplaceTypes);
		PackageBindingRecord workplaceOwner = FindForeignWorkplaceOwner(request, package, reused);
		CheckMoveBeforeWriting(request, package, roles, sectionPlacements, myApplicationsIds, reused);
		bool roleCheckUnread = RefuseUnboundRoles(roles, package, warnings);
		CheckRolesBindable(request, package, roles, reused, warnings);

		WorkplacePlacementResult placed;
		if (existing.Count > 1 && reused is not null) {
			warnings.Add($"{existing.Count} workplaces are named '{workplaceName}' for this client type " +
				$"({string.Join(", ", existing.Select(record => record.Id))}); {reused.Id} was used.");
		}
		try {
			WorkplaceState workplace = EnsureWorkplace(request, package, new WorkplaceKind(clientTypeId, requestedTypeId),
				bindingSuffix, reused, workplaceOwner, warnings);
			// Grant before placing: a failed grant then leaves the section where it was, not in a workplace nobody sees.
			List<WorkplacePlacementRole> grants = roles
				.Select(role => EnsureRoleGrant(request, package, workplace.Record.Id, role, bindingSuffix))
				.ToList();
			WorkplacePlacementSection placement = EnsureSectionPlacement(request, package, section, workplace.Record,
				sectionPlacements, myApplicationsIds, warnings);

			string placedType = DescribeWorkplaceType(workplace.Record.TypeId, workplaceTypes);
			if (placement.Action == ActionMoved && placedType is not null && placedType != GeneralWorkplaceType) {
				warnings.Add($"The section was moved out of '{MyApplicationsWorkplaceName}' into the {placedType} " +
					$"workplace '{workplace.Record.Name}', so internal users no longer reach it from " +
					$"'{MyApplicationsWorkplaceName}'. Pass remove-from-my-applications=false to keep it there too.");
			}
			ReadBack readBack = VerifyReadBack(section, workplace.Record, placement, grants);
			if (readBack.GrantCount == 0) {
				warnings.Add("The workplace has no role grant, so nobody sees it. Pass roles to grant access.");
			}
			// After the read-back, so a placement that did not land never costs the package its bindings.
			IReadOnlyList<WorkplacePlacementSourceBinding> sourceBindings =
				request.RemoveFromMyApplications && !myApplicationsIds.Contains(workplace.Record.Id)
					? ReleaseMyApplicationsBindings(request, package, myApplicationsIds,
						new PlacedRow(placement, workplace.Record.Id), warnings)
					: [];
			placed = new WorkplacePlacementResult(
				package.PackageName,
				new WorkplacePlacementWorkplace(workplace.Record.Id, workplace.Record.Name, clientTypeName,
					DescribeWorkplaceType(workplace.Record.TypeId, workplaceTypes), workplace.Record.Position,
					workplace.Created, workplace.BindingName),
				placement,
				grants,
				warnings,
				ToLocations(readBack.Placements),
				SourceBindings: sourceBindings);
		}
		catch (Exception ex) when (_written.Count > 0 && ex is not OperationCanceledException) {
			// Writes had started: report what is already on the environment instead of an error that reads as
			// "nothing changed", and still reset the navigation cache the written rows invalidate.
			string nextStep = ResetNavigationCache(warnings);
			return new WorkplacePlacementResult(package.PackageName, null, null, [], warnings, null, nextStep,
				$"{ex.Message} The call failed after its first write: the rows in 'written' are already on the " +
				"environment. " + (roleCheckUnread ? UnreadRoleCheckNextStep : "Re-run the same call to converge."),
				_written.ToList());
		}
		return placed with { NextStep = ResetNavigationCache(warnings) };
	}

	private string ResetNavigationCache(List<string> warnings) {
		string warning = navigationCacheResetter.TryReset(applicationClient, environmentSettings);
		if (!string.IsNullOrWhiteSpace(warning)) {
			warnings.Add(warning);
		}
		return $"{ReloginNote} {navigationCacheResetter.BuildBrowserSessionNote(environmentSettings)}";
	}

	/// <summary>
	/// The <c>My applications</c> workplaces of the client type: matched by the binding <c>create-app</c> ships for
	/// them (culture-independent) and by the en-US name.
	/// </summary>
	private HashSet<Guid> FindMyApplicationsIds(WorkplacePlacementRequest request, Guid clientTypeId) {
		HashSet<Guid> ids = repository.FindWorkplaces(MyApplicationsWorkplaceName, clientTypeId)
			.Select(workplace => workplace.Id).ToHashSet();
		if (ids.Count > 0) {
			return ids;
		}
		// The name is localizable: on a non-English profile, find the workplace through create-app's binding.
		foreach (string packageName in repository.FindPackagesShippingBinding(MyApplicationsBindingName)) {
			BoundBindingProjection binding = dataBindingDbService.ReadBinding(new ReadDataBindingDbOptions {
				Environment = request.EnvironmentName,
				PackageName = packageName,
				BindingName = MyApplicationsBindingName
			});
			foreach (IReadOnlyDictionary<string, string> row in binding.Rows) {
				if (row.TryGetValue("Id", out string value) && Guid.TryParse(value, out Guid id)
					&& repository.GetWorkplace(id)?.ClientTypeId == clientTypeId) {
					ids.Add(id);
				}
			}
			if (ids.Count > 0) {
				// Every app's binding names the same shared workplace; one hit is enough.
				break;
			}
		}
		return ids;
	}

	private static Guid? ResolveWorkplaceType(string value, IReadOnlyList<WorkplaceTypeRecord> types) {
		if (string.IsNullOrWhiteSpace(value)) {
			return null;
		}
		(string name, int code, Guid seededId) = FindKnownWorkplaceType(value);
		WorkplaceTypeRecord match = FindWorkplaceTypeRow(code, seededId, types);
		return match?.Id ?? throw new InvalidOperationException(
			$"Workplace type '{name}' (SysWorkplaceType code {code}) was not found in the environment.");
	}

	private static (string Value, int Code, Guid SeededId) FindKnownWorkplaceType(string value) =>
		WorkplaceTypes.FirstOrDefault(type =>
			string.Equals(type.Value, value.Trim(), StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// The row of a known workplace type: the platform-seeded id first; otherwise the only row that carries the code.
	/// Null when neither exists or the code is ambiguous.
	/// </summary>
	private static WorkplaceTypeRecord FindWorkplaceTypeRow(int code, Guid seededId,
		IReadOnlyList<WorkplaceTypeRecord> types) {
		WorkplaceTypeRecord seeded = types.FirstOrDefault(type => type.Id == seededId);
		if (seeded is not null) {
			return seeded;
		}
		List<WorkplaceTypeRecord> coded = types.Where(type => type.Code == code).ToList();
		return coded.Count == 1 ? coded[0] : null;
	}

	/// <summary>The workplace type as the argument spells it; another type by its name; null when empty.</summary>
	private static string DescribeWorkplaceType(Guid typeId, IReadOnlyList<WorkplaceTypeRecord> types) {
		if (typeId == Guid.Empty) {
			return null;
		}
		WorkplaceTypeRecord record = types.FirstOrDefault(type => type.Id == typeId);
		(string Value, int Code, Guid SeededId) known = WorkplaceTypes.FirstOrDefault(type =>
			type.SeededId == typeId || FindWorkplaceTypeRow(type.Code, type.SeededId, types)?.Id == typeId);
		return known.Value ?? record?.Name ?? typeId.ToString();
	}

	/// <summary>
	/// Refuses, before any write, to use an existing workplace whose type differs from the requested one: the type is
	/// never changed, and placing the section there would ship it to the wrong audience.
	/// </summary>
	private static void CheckWorkplaceType(WorkplaceRecord reused, Guid? requestedTypeId,
		IReadOnlyList<WorkplaceTypeRecord> types) {
		if (reused is null || requestedTypeId is null || reused.TypeId == requestedTypeId) {
			return;
		}
		string current = DescribeWorkplaceType(reused.TypeId, types) ?? "empty";
		string requested = DescribeWorkplaceType(requestedTypeId.Value, types);
		throw new InvalidOperationException(
			$"Workplace '{reused.Name}' ({reused.Id}) is of type {current}, not {requested}; this tool never changes " +
			"the type of an existing workplace, so nothing was written. Choose another workplace-name to create a " +
			$"{requested} workplace, or omit workplace-type to use this one as it is.");
	}

	private static string NormalizeMode(string mode) =>
		string.IsNullOrWhiteSpace(mode) ? null : mode.Trim().ToLowerInvariant();

	private void CheckModeAgainstExistingWorkplaces(WorkplacePlacementRequest request, PackageTargetResolution package,
		string mode, string workplaceName, IReadOnlyList<WorkplaceRecord> existing, WorkplaceRecord reused) {
		if (mode is null) {
			return;
		}
		if (mode == ModeExisting && existing.Count == 0) {
			throw new InvalidOperationException(
				$"No workplace named '{workplaceName}' exists for this client type; pass mode=new to create it.");
		}
		if (mode == ModeNew && existing.Count > 0) {
			// A re-run of an earlier mode=new call finds its own workplace already shipped by this package, even when
			// that call failed before placing the section. A same-named workplace made any other way is refused, and so
			// is a re-run that would use a same-named workplace other than its own (one of the requested type).
			bool ownRerun = reused is not null
				&& FindBindingContaining(request, package, WorkplaceSchema, reused.Id) is not null;
			if (!ownRerun) {
				throw new InvalidOperationException(
					$"A workplace named '{workplaceName}' already exists ({string.Join(", ", existing.Select(w => w.Id))}); " +
					"a second one with the same name would compete for every binding. Pass mode=existing to use it, " +
					"or choose another name.");
			}
		}
	}

	/// <summary>
	/// Refuses, before any write, a move out of <c>My applications</c> that would hide the section (no role sees the
	/// target) or that another package would undo on install (it ships the moved row).
	/// </summary>
	private void CheckMoveBeforeWriting(WorkplacePlacementRequest request, PackageTargetResolution package,
		IReadOnlyList<AdminUnitRecord> roles,
		IReadOnlyList<WorkplaceJunctionRecord> sectionPlacements, HashSet<Guid> myApplicationsIds,
		WorkplaceRecord reused) {
		if (!request.RemoveFromMyApplications) {
			return;
		}
		HashSet<Guid> holdingSection = sectionPlacements.Select(row => row.WorkplaceId).ToHashSet();
		if (reused is not null && (holdingSection.Contains(reused.Id) || myApplicationsIds.Contains(reused.Id))) {
			// Already placed in the target, or the target is My applications itself: nothing is moved.
			return;
		}
		WorkplaceJunctionRecord toMove = sectionPlacements
			.FirstOrDefault(row => myApplicationsIds.Contains(row.WorkplaceId));
		if (toMove is null) {
			return;
		}
		bool targetHasGrant = reused is not null && repository.FindRoleGrants(reused.Id).Count > 0;
		if (roles.Count == 0 && !targetHasGrant) {
			throw new InvalidOperationException(
				$"Moving the section out of '{MyApplicationsWorkplaceName}' into '{request.WorkplaceName.Trim()}', which no role sees, " +
				"would hide the app from everyone. Pass roles, or remove-from-my-applications=false to add a placement.");
		}
		// Checked even when the target package ships the row too: two packages shipping it is decided by install order.
		PackageBindingRecord owner = FindBindingInOtherPackage(request, package, SectionPlacementSchema, toMove.Id);
		if (owner is not null) {
			throw new InvalidOperationException(
				$"The section's '{MyApplicationsWorkplaceName}' placement {toMove.Id} is shipped by package " +
				$"'{owner.PackageName}' (binding {owner.BindingName}), so installing that package would undo the " +
				$"move. Pass package-name={owner.PackageName}, or remove-from-my-applications=false.");
		}
	}

	/// <summary>
	/// Refuses, before any write, a role whose grant this call would bind but whose <c>SysAdminUnit</c> row is bound
	/// neither in the target package nor in a package it depends on, directly or not: Creatio refuses to save such a
	/// grant into the binding ("Data is not bound for connected object"), which would fail the call after its first
	/// writes. A grant another package ships, or one the target package already binds, is not bound again and is not
	/// checked. When the bindings or the dependencies cannot be read, the call goes on with a warning.
	/// </summary>
	private void CheckRolesBindable(WorkplacePlacementRequest request, PackageTargetResolution package,
		IReadOnlyList<AdminUnitRecord> roles, WorkplaceRecord reused, List<string> warnings) {
		IReadOnlyList<AdminUnitRecord> toBind = RolesToBind(request, package, roles, reused);
		if (toBind.Count == 0) {
			return;
		}
		List<string> refused = [];
		List<string> unverified = [];
		try {
			HashSet<string> reach = PageSchemaMetadataHelper.PackageReach(package.PackageName,
				repository.FindPackageDependencies());
			IReadOnlyDictionary<Guid, IReadOnlyList<PackageBindingRecord>> bindings =
				repository.FindBindingsShippingRows(AdminUnitSchema, toBind.Select(role => role.Id).ToArray());
			foreach (AdminUnitRecord role in toBind) {
				UnboundRole unbound = FindUnbound(request, role, bindings.GetValueOrDefault(role.Id) ?? [], reach);
				if (unbound?.Unknown is not null) {
					unverified.Add($"{DescribeRole(role)} ({unbound.Unknown})");
				}
				else if (unbound is not null) {
					refused.Add(DescribeUnbindableRole(role, unbound, package.PackageName));
				}
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException) {
			unverified = toBind.Select(role => $"{DescribeRole(role)} ({ex.Message})").ToList();
			refused.Clear();
		}
		if (refused.Count > 0) {
			throw new InvalidOperationException(
				$"Nothing was written: Creatio binds a role grant into package '{package.PackageName}' only when the " +
				"role (its SysAdminUnit row) is bound in that package or in a package it depends on. " +
				string.Join(" ", refused) +
				(unverified.Count > 0 ? $" Not verified, check these too: {string.Join("; ", unverified)}." : ""));
		}
		if (unverified.Count > 0) {
			warnings.Add($"Whether these grants can be bound into package '{package.PackageName}' could not be " +
				$"verified: {string.Join("; ", unverified)}. A role whose SysAdminUnit is not bound in that package " +
				"or a dependency fails the call after its first writes.");
		}
	}

	/// <summary>The roles whose grant this call would bind into the target package.</summary>
	private IReadOnlyList<AdminUnitRecord> RolesToBind(WorkplacePlacementRequest request,
		PackageTargetResolution package, IReadOnlyList<AdminUnitRecord> roles, WorkplaceRecord reused) {
		if (roles.Count == 0 || reused is null) {
			return roles;
		}
		IReadOnlyList<WorkplaceJunctionRecord> grants = repository.FindRoleGrants(reused.Id);
		return roles.Where(role => grants.FirstOrDefault(grant => grant.TargetId == role.Id) is not { } grant
				|| (FindBindingContaining(request, package, RoleGrantSchema, grant.Id) is null
					&& FindBindingInOtherPackage(request, package, RoleGrantSchema, grant.Id) is null))
			.ToList();
	}

	/// <summary>
	/// Null when a package of <paramref name="reach"/> binds the role. A binding whose bound data could not be parsed
	/// is read on its own; one that still cannot be read leaves the answer unknown unless another binding settles it.
	/// </summary>
	private UnboundRole FindUnbound(WorkplacePlacementRequest request, AdminUnitRecord role,
		IReadOnlyList<PackageBindingRecord> bindings, HashSet<string> reach) {
		string unknown = null;
		foreach (PackageBindingRecord binding in bindings.Where(binding => reach.Contains(binding.PackageName))) {
			try {
				if (!binding.Unverified || BindingHoldsRow(request, binding, role.Id)) {
					return null;
				}
			}
			catch (Exception ex) when (ex is not OperationCanceledException) {
				unknown ??= $"binding {binding.BindingName} of package '{binding.PackageName}' could not be read: {ex.Message}";
			}
		}
		List<string> owners = [];
		List<string> mayOwn = [];
		foreach (PackageBindingRecord binding in bindings.Where(binding => !reach.Contains(binding.PackageName))) {
			try {
				if (!binding.Unverified || BindingHoldsRow(request, binding, role.Id)) {
					owners.Add(binding.PackageName);
				}
			}
			catch (Exception ex) when (ex is not OperationCanceledException) {
				mayOwn.Add(binding.PackageName);
			}
		}
		return new UnboundRole(DistinctNames(owners), DistinctNames(mayOwn.Except(owners, StringComparer.OrdinalIgnoreCase)),
			unknown);
	}

	private static List<string> DistinctNames(IEnumerable<string> packageNames) =>
		packageNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

	/// <summary>Reads a binding whose bound data the one-query read could not parse, and looks for the row in it.</summary>
	private bool BindingHoldsRow(WorkplacePlacementRequest request, PackageBindingRecord binding, Guid rowId) {
		string id = rowId.ToString();
		return dataBindingDbService.ReadBinding(new ReadDataBindingDbOptions {
				Environment = request.EnvironmentName,
				PackageName = binding.PackageName,
				BindingName = binding.BindingName
			}).Rows
			.Any(row => row.TryGetValue(IdColumn, out string boundId)
				&& string.Equals(boundId, id, StringComparison.OrdinalIgnoreCase));
	}

	private static string DescribeRole(AdminUnitRecord role) => $"'{role.Name}' ({role.Id})";

	private static string DescribeUnbindableRole(AdminUnitRecord role, UnboundRole unbound, string packageName) {
		if (unbound.OtherPackages.Count > 0) {
			string mayBind = unbound.MayBindPackages.Count > 0
				? $" Package(s) '{string.Join("', '", unbound.MayBindPackages)}' may bind it too (the binding could not be read)."
				: "";
			return $"Role {DescribeRole(role)} is bound in package(s) '{string.Join("', '", unbound.OtherPackages)}', " +
				$"which '{packageName}' does not depend on: add one of them as a dependency of '{packageName}' " +
				$"(add-package-dependency), then re-run.{mayBind}";
		}
		string liveOnlyFix = $"bind the role into '{packageName}' or a package it depends on first, or omit it and " +
			"grant it live-only by hand (workplaces-details).";
		return unbound.MayBindPackages.Count > 0
			? $"Role {DescribeRole(role)} is bound in no package '{packageName}' depends on. Package(s) " +
				$"'{string.Join("', '", unbound.MayBindPackages)}' may bind it (the binding could not be read): if one " +
				$"does, add it as a dependency of '{packageName}' (add-package-dependency); otherwise {liveOnlyFix}"
			: $"Role {DescribeRole(role)} is bound in no package (a live-only role): {liveOnlyFix}";
	}

	/// <summary>A role no package of the target's reach binds.</summary>
	/// <param name="OtherPackages">The packages outside the reach that bind it.</param>
	/// <param name="MayBindPackages">Packages outside the reach whose binding of the role could not be read.</param>
	/// <param name="Unknown">Why a binding of the reach could not be read; null when none.</param>
	private sealed record UnboundRole(IReadOnlyList<string> OtherPackages, IReadOnlyList<string> MayBindPackages,
		string Unknown);

	/// <summary>
	/// The package that ships the reused workplace when the target package does not: that workplace is used but
	/// not bound, and a position change for it is refused before any write.
	/// </summary>
	private PackageBindingRecord FindForeignWorkplaceOwner(WorkplacePlacementRequest request,
		PackageTargetResolution package, WorkplaceRecord reused) {
		if (reused is null || FindBindingContaining(request, package, WorkplaceSchema, reused.Id) is not null) {
			return null;
		}
		PackageBindingRecord owner = FindBindingInOtherPackage(request, package, WorkplaceSchema, reused.Id);
		if (owner is not null && request.Position is not null && request.Position != reused.Position) {
			throw new InvalidOperationException(
				$"Workplace '{reused.Name}' ({reused.Id}) is shipped by package '{owner.PackageName}', so its " +
				"position is not this package's to change. Omit position, or use a workplace of your own.");
		}
		return owner;
	}

	private PackageBindingRecord FindBindingInOtherPackage(WorkplacePlacementRequest request,
		PackageTargetResolution package, string schemaName, Guid rowId) {
		return repository.FindBindingsShippingRow(schemaName, rowId)
			.Where(binding => !string.Equals(binding.PackageName, package.PackageName, StringComparison.OrdinalIgnoreCase))
			.FirstOrDefault(binding => !binding.Unverified || BindingHoldsRow(request, binding, rowId));
	}

	private static IReadOnlyList<WorkplaceLocation> ToLocations(IReadOnlyList<WorkplaceJunctionRecord> placements) =>
		placements
			.GroupBy(row => row.WorkplaceId)
			.Select(group => new WorkplaceLocation(group.Key, group.First().WorkplaceName))
			.ToList();

	private static void Validate(WorkplacePlacementRequest request) {
		if (string.IsNullOrWhiteSpace(request.SectionCode)) {
			throw new InvalidOperationException("section-code is required.");
		}
		string mode = NormalizeMode(request.Mode);
		if (mode is not null and not (ModeExisting or ModeNew or ModeNone)) {
			throw new InvalidOperationException("mode must be 'existing', 'new' or 'none'.");
		}
		if (mode == ModeNone) {
			ValidateReportOnly(request);
			return;
		}
		if (string.IsNullOrWhiteSpace(request.WorkplaceName)) {
			throw new InvalidOperationException("workplace-name is required unless mode is 'none'.");
		}
		if (string.IsNullOrWhiteSpace(request.ClientType) || !ClientTypeNames.ContainsKey(request.ClientType.Trim())) {
			throw new InvalidOperationException("client-type must be 'web' or 'mobile'.");
		}
		if (!string.IsNullOrWhiteSpace(request.WorkplaceType) && FindKnownWorkplaceType(request.WorkplaceType).Value is null) {
			throw new InvalidOperationException(
				$"workplace-type must be one of: {string.Join(", ", WorkplaceTypes.Select(type => type.Value))}.");
		}
		if (request.Roles?.Any(string.IsNullOrWhiteSpace) == true) {
			throw new InvalidOperationException("roles must not contain blank entries.");
		}
		if (string.Equals(request.WorkplaceName.Trim(), MyApplicationsWorkplaceName, StringComparison.OrdinalIgnoreCase)
			&& request.RemoveFromMyApplications) {
			throw new InvalidOperationException(
				$"The target is '{MyApplicationsWorkplaceName}' itself; pass remove-from-my-applications=false.");
		}
	}

	/// <summary>mode=none writes nothing, so an argument that only a write would honour is refused.</summary>
	private static void ValidateReportOnly(WorkplacePlacementRequest request) {
		if (request.Roles is { Count: > 0 }) {
			throw new InvalidOperationException("mode=none writes nothing, so roles cannot be granted; omit roles.");
		}
		if (!string.IsNullOrWhiteSpace(request.WorkplaceType)) {
			throw new InvalidOperationException(
				"mode=none writes nothing, so no workplace type is set or checked; omit workplace-type.");
		}
	}

	private SectionModuleRecord ResolveSection(string code) {
		IReadOnlyList<SectionModuleRecord> candidates = repository.FindSectionsByCode(code);
		if (candidates.Count == 0) {
			throw new InvalidOperationException(
				$"No section with SysModule.Code '{code}' was found. Pass the section code, not its caption.");
		}
		if (candidates.Count == 1) {
			return candidates[0];
		}
		// Codes are not unique; the registration a workplace already uses is the real one.
		List<SectionModuleRecord> placed = candidates
			.Where(candidate => repository.FindSectionPlacements(candidate.Id).Count > 0)
			.ToList();
		if (placed.Count == 1) {
			return placed[0];
		}
		throw new InvalidOperationException(
			$"SysModule.Code '{code}' matches {candidates.Count} sections " +
			$"({string.Join(", ", candidates.Select(candidate => candidate.Id))}) and they cannot be told apart.");
	}

	// A grant row names its role, and Creatio binds the row only when a package carries that role: such a role would
	// fail the call after its first write, before the section is placed, and every repeat the same way. So any role in
	// no package is refused, a functional one with the step that binds it, any other with the advice to grant a
	// functional role. A check that cannot be read lets the call go on with a warning, and says so (true).
	private bool RefuseUnboundRoles(IReadOnlyList<AdminUnitRecord> roles, PackageTargetResolution package,
		List<string> warnings) {
		if (roles.Count == 0) {
			return false;
		}
		UnboundRolesResult found = unboundRoleFinder.Find(roles.Select(role => role.Id),
			UnboundRoleFinder.BeforeWriteCheckOptions());
		string refusal = UnboundRoleText.Refusal(found, package.PackageName, UnboundRoleSubject.Workplace);
		if (refusal is not null) {
			throw new InvalidOperationException(
				$"The role grants could not be bound to package '{package.PackageName}'. {refusal}");
		}
		if (found.Error is not null) {
			warnings.Add($"Whether a package carries every role could not be read ({found.Error}). If one is in no "
				+ "package, binding its grant fails after the first write.");
			return true;
		}
		return false;
	}

	// A role in no package fails every repeat the same way, so a re-run alone does not converge then.
	private const string UnreadRoleCheckNextStep = "Whether a package carries every granted role was not read (see "
		+ "warnings). If one is in no package, a re-run fails the same way unless its check is read, which then names "
		+ "the role before any write. Grant roles that a package carries instead (manage-role package creates the app's "
		+ "roles; an existing functional role under All employees, All external users or another such functional role "
		+ "is bound with create-data-binding-db; never bind an organizational role or a user), then re-run the call with "
		+ "those roles. The rows in 'written' stay: this call never deletes a row.";

	private IReadOnlyList<AdminUnitRecord> ResolveRoles(IReadOnlyList<string> roles) {
		List<AdminUnitRecord> resolved = [];
		foreach (string role in roles.Select(value => value.Trim())) {
			AdminUnitRecord record;
			if (Guid.TryParse(role, out Guid roleId)) {
				record = repository.GetAdminUnit(roleId)
					?? throw new InvalidOperationException($"No role with id '{roleId}' was found in SysAdminUnit.");
			}
			else {
				IReadOnlyList<AdminUnitRecord> matches = repository.FindAdminUnitsByName(role);
				record = matches.Count switch {
					0 => throw new InvalidOperationException($"No role named '{role}' was found in SysAdminUnit."),
					1 => matches[0],
					_ => throw new InvalidOperationException(
						$"Role name '{role}' matches {matches.Count} SysAdminUnit rows " +
						$"({string.Join(", ", matches.Select(match => match.Id))}); pass the id instead.")
				};
			}
			if (resolved.All(existing => existing.Id != record.Id)) {
				resolved.Add(record);
			}
		}
		return resolved;
	}

	private WorkplaceState EnsureWorkplace(WorkplacePlacementRequest request, PackageTargetResolution package,
		WorkplaceKind kind, string bindingSuffix, WorkplaceRecord reused, PackageBindingRecord foreignOwner,
		List<string> warnings) {
		(Guid clientTypeId, Guid? typeId) = kind;
		string workplaceName = request.WorkplaceName.Trim();
		if (foreignOwner is not null) {
			// Another package owns the row: binding it here too would let either install overwrite or remove it.
			warnings.Add($"Workplace '{reused.Name}' is shipped by package '{foreignOwner.PackageName}', so it was " +
				$"used but not bound into '{package.PackageName}'; an environment that installs '{package.PackageName}' " +
				$"needs '{foreignOwner.PackageName}' for the workplace.");
			return new WorkplaceState(reused, false, null);
		}
		bool created = reused is null;
		Guid workplaceId;
		string bindingName;
		if (created) {
			workplaceId = Guid.NewGuid();
			bindingName = WorkplaceBindingName(bindingSuffix);
			EnsureBinding(request, package, WorkplaceSchema, bindingName);
			// The live insert lets the platform assign Position, LoaderId and (unless requested) Type; they are read
			// back below.
			Dictionary<string, object> inserted = new() {
				["Id"] = workplaceId,
				["Name"] = workplaceName,
				["SysApplicationClientType"] = clientTypeId
			};
			if (typeId is not null) {
				inserted["Type"] = typeId.Value;
			}
			Upsert(request, package, WorkplaceSchema, bindingName, inserted);
		}
		else {
			workplaceId = reused.Id;
			bindingName = FindBindingContaining(request, package, WorkplaceSchema, workplaceId);
			if (bindingName is null) {
				bindingName = WorkplaceBindingName(bindingSuffix);
				EnsureBinding(request, package, WorkplaceSchema, bindingName);
				warnings.Add($"Workplace '{workplaceName}' already existed and was not shipped by package " +
					$"'{package.PackageName}'; it is now bound there, so installing the package ships it.");
			}
		}

		WorkplaceRecord record = repository.GetWorkplace(workplaceId)
			?? throw new InvalidOperationException($"Workplace {workplaceId} could not be read back.");
		if (created && typeId is not null && record.TypeId != typeId.Value) {
			// Shipping it would install a workplace of the wrong type, and a re-run would refuse it as never retyped.
			throw new InvalidOperationException(
				$"Workplace {workplaceId} was created with Type {record.TypeId}, not the requested {typeId.Value}; " +
				"the platform did not apply the requested type, so its binding was not written.");
		}
		int position = request.Position ?? record.Position;
		Dictionary<string, object> values = new() {
			["Id"] = record.Id,
			["Name"] = record.Name ?? workplaceName,
			["Position"] = position,
			["SysApplicationClientType"] = clientTypeId
		};
		// An install supplies no defaults: a binding without Type and LoaderId installs a broken workplace.
		if (record.TypeId != Guid.Empty) {
			values["Type"] = record.TypeId;
		}
		if (record.LoaderId != Guid.Empty) {
			values["LoaderId"] = record.LoaderId;
		}
		if (record.TypeId == Guid.Empty || record.LoaderId == Guid.Empty) {
			warnings.Add($"Workplace {record.Id} has an empty Type or LoaderId, so its binding cannot carry them " +
				"and installing the package elsewhere creates an incomplete workplace.");
		}
		Upsert(request, package, WorkplaceSchema, bindingName, values);
		WorkplaceRecord readBack = repository.GetWorkplace(workplaceId) ?? record;
		return new WorkplaceState(readBack, created, bindingName);
	}

	private WorkplacePlacementSection EnsureSectionPlacement(WorkplacePlacementRequest request,
		PackageTargetResolution package, SectionModuleRecord section, WorkplaceRecord target,
		IReadOnlyList<WorkplaceJunctionRecord> placements, HashSet<Guid> myApplicationsIds, List<string> warnings) {
		// The placements read before the first write: the workplace and grant writes do not change them.
		bool myApplicationsUnknown = myApplicationsIds.Count == 0;
		if (myApplicationsIds.Contains(target.Id)) {
			// The target is My applications itself: nothing to move out of.
			myApplicationsIds = [];
		}
		List<WorkplaceJunctionRecord> inMyApplications = placements
			.Where(placement => myApplicationsIds.Contains(placement.WorkplaceId))
			.ToList();
		WorkplaceJunctionRecord inTarget = placements.FirstOrDefault(placement => placement.WorkplaceId == target.Id);

		Guid placementId;
		string action;
		if (inTarget is not null) {
			placementId = inTarget.Id;
			action = ActionAlreadyPresent;
			if (request.RemoveFromMyApplications && inMyApplications.Count > 0) {
				warnings.Add($"The section is also in '{MyApplicationsWorkplaceName}' " +
					$"(row {string.Join(", ", inMyApplications.Select(row => row.Id))}); it was left there because " +
					"this tool never deletes a placement.");
			}
		}
		else if (request.RemoveFromMyApplications && inMyApplications.Count > 0) {
			placementId = inMyApplications[0].Id;
			action = ActionMoved;
			if (inMyApplications.Count > 1) {
				warnings.Add($"The section has {inMyApplications.Count} placements in '{MyApplicationsWorkplaceName}'; " +
					$"only {placementId} was moved.");
			}
		}
		else {
			placementId = Guid.NewGuid();
			action = ActionCreated;
			if (request.RemoveFromMyApplications && myApplicationsUnknown
				&& placements.Any(placement => placement.WorkplaceId != target.Id)) {
				warnings.Add($"'{MyApplicationsWorkplaceName}' could not be identified (no en-US name and no " +
					$"{MyApplicationsBindingName} binding), so the section was added to '{target.Name}', not moved; " +
					"it also stays in its other workplaces (see section-workplaces).");
			}
		}

		return WritePlacement(request, package, section, target, placementId, action);
	}

	/// <summary>Binds and upserts the placement row, unless another package ships it already in the target.</summary>
	private WorkplacePlacementSection WritePlacement(WorkplacePlacementRequest request,
		PackageTargetResolution package, SectionModuleRecord section, WorkplaceRecord target, Guid placementId,
		string action) {
		// A new row cannot be in any binding yet, so only an existing one is looked up.
		string bindingName = action == ActionCreated
			? null
			: FindBindingContaining(request, package, SectionPlacementSchema, placementId);
		if (action == ActionAlreadyPresent && bindingName is null
			&& FindBindingInOtherPackage(request, package, SectionPlacementSchema, placementId) is not null) {
			// Another package ships the placement already in the target: leave it to that package.
			return new WorkplacePlacementSection(section.Id, section.Code, placementId, action, null);
		}
		if (bindingName is null) {
			bindingName = $"{SectionPlacementSchema}_{BuildBindingSuffix(section.Code, section.Code)}";
			// A moved row no other package ships (checked before the first write) is now shipped from this one.
			EnsureBinding(request, package, SectionPlacementSchema, bindingName);
		}
		Upsert(request, package, SectionPlacementSchema, bindingName, new Dictionary<string, object> {
			["Id"] = placementId,
			[WorkplaceColumn] = target.Id,
			["SysModule"] = section.Id
		});
		return new WorkplacePlacementSection(section.Id, section.Code, placementId, action, bindingName);
	}

	private WorkplacePlacementRole EnsureRoleGrant(WorkplacePlacementRequest request, PackageTargetResolution package,
		Guid workplaceId, AdminUnitRecord role, string bindingSuffix) {
		WorkplaceJunctionRecord existing = repository.FindRoleGrants(workplaceId)
			.FirstOrDefault(grant => grant.TargetId == role.Id);
		Guid grantId = existing?.Id ?? Guid.NewGuid();
		string bindingName = existing is null ? null : FindBindingContaining(request, package, RoleGrantSchema, grantId);
		if (existing is not null && bindingName is null
			&& FindBindingInOtherPackage(request, package, RoleGrantSchema, grantId) is not null) {
			// Another package ships this grant: it already exists, and binding it here too would make two owners.
			return new WorkplacePlacementRole(role.Id, role.Name, grantId, ActionAlreadyGranted, null);
		}
		if (bindingName is null) {
			bindingName = $"{RoleGrantSchema}_{bindingSuffix}";
			EnsureBinding(request, package, RoleGrantSchema, bindingName);
		}
		Upsert(request, package, RoleGrantSchema, bindingName, new Dictionary<string, object> {
			["Id"] = grantId,
			[WorkplaceColumn] = workplaceId,
			["SysAdminUnit"] = role.Id
		});
		return new WorkplacePlacementRole(role.Id, role.Name, grantId,
			existing is null ? ActionGranted : ActionAlreadyGranted, bindingName);
	}

	/// <summary>
	/// Drops from the target package its bindings to the <c>My applications</c> workplace and to the role grants on it,
	/// once the package places no section there (APD-20804): app creation can leave both in the package, and installing
	/// the package elsewhere would otherwise bring the shared workplace and its grants along. Only the bindings leave
	/// the package: the workplace, the grants and every other row stay on the environment.
	/// </summary>
	/// <remarks>
	/// A drop needs a complete, confirmed read; anything less keeps every candidate binding and names why. The read
	/// is unknown when a binding list is incomplete (a nameless row, or the row limit reached), when a binding cannot
	/// be read or holds a row whose workplace cannot be read, or when the package's placements do not show the row
	/// this call just placed in the target (the positive proof that the read reflects the move). A binding is also
	/// kept while a placement the package ships is still in <c>My applications</c>, and when it ships other rows too.
	/// Every read comes before the first drop.
	/// </remarks>
	private List<WorkplacePlacementSourceBinding> ReleaseMyApplicationsBindings(WorkplacePlacementRequest request,
		PackageTargetResolution package, HashSet<Guid> myApplicationsIds, PlacedRow placed, List<string> warnings) {
		List<WorkplacePlacementSourceBinding> released = [];
		if (myApplicationsIds.Count == 0) {
			return released;
		}
		List<string> unknown = [];
		List<BoundRow> workplaceRows = ReadPackageRows(request, package, WorkplaceSchema, unknown);
		List<BoundRow> grantRows = ReadPackageRows(request, package, RoleGrantSchema, unknown);
		List<BoundRow> placementRows = ReadPackageRows(request, package, SectionPlacementSchema, unknown);
		// A row whose workplace cannot be read may be one to My applications: it makes the read unknown.
		unknown.AddRange(UnreadableRows(workplaceRows, IdColumn, "workplace"));
		unknown.AddRange(UnreadableRows(grantRows, WorkplaceColumn, "grant"));
		List<string> workplaceBindings = BindingsReferencing(workplaceRows, IdColumn, myApplicationsIds);
		List<string> grantBindings = BindingsReferencing(grantRows, WorkplaceColumn, myApplicationsIds);
		if (workplaceBindings.Count == 0 && grantBindings.Count == 0) {
			if (unknown.Count > 0) {
				warnings.Add($"Whether package '{package.PackageName}' ships bindings to '{MyApplicationsWorkplaceName}' " +
					$"could not be read ({string.Join("; ", unknown)}), so none was dropped.");
			}
			return released;
		}
		string keepAll = WhyMyApplicationsMustStay(package, placementRows, myApplicationsIds, placed, unknown);
		foreach (string bindingName in workplaceBindings) {
			List<string> others = OtherRows(workplaceRows, bindingName, IdColumn, myApplicationsIds);
			released.Add(Release(request, package, WorkplaceSchema, bindingName, keepAll ?? (others.Count == 0
				? null
				: $"it also ships workplace rows that are not '{MyApplicationsWorkplaceName}' ({string.Join(", ", others)}), " +
					"so dropping it would drop them from the package too")));
		}
		foreach (string bindingName in grantBindings) {
			List<string> others = OtherRows(grantRows, bindingName, WorkplaceColumn, myApplicationsIds);
			released.Add(Release(request, package, RoleGrantSchema, bindingName, keepAll ?? (others.Count == 0
				? null
				: $"it also ships grants that are not on '{MyApplicationsWorkplaceName}' ({string.Join(", ", others)}), " +
					"so dropping it would drop them from the package too")));
		}
		return released;
	}

	/// <summary>
	/// Every row of every binding the package ships for <paramref name="schemaName"/>. A list that may be
	/// incomplete, a list that cannot be read, and a binding that cannot be read, are added to
	/// <paramref name="unknown"/>, never skipped silently.
	/// </summary>
	private List<BoundRow> ReadPackageRows(WorkplacePlacementRequest request, PackageTargetResolution package,
		string schemaName, List<string> unknown) {
		List<BoundRow> rows = [];
		BindingNameList names;
		try {
			names = repository.ListBindingNames(package.PackageUId, schemaName);
		}
		catch (Exception ex) when (ex is not OperationCanceledException) {
			// The move has landed by now: an unreadable list keeps the bindings, it never fails the move.
			unknown.Add($"the package's {schemaName} bindings could not be listed: {ex.Message}");
			return rows;
		}
		if (names.Incomplete is not null) {
			unknown.Add(names.Incomplete);
		}
		foreach (string bindingName in names.Names) {
			try {
				rows.AddRange(ReadRows(request, package, bindingName).Select(row => new BoundRow(bindingName, row)));
			}
			catch (Exception ex) when (ex is not OperationCanceledException) {
				unknown.Add($"binding {bindingName} could not be read: {ex.Message}");
			}
		}
		return rows;
	}

	private static IEnumerable<string> UnreadableRows(List<BoundRow> rows, string column, string kind) =>
		rows.Where(entry => BoundReference(entry.Row, column) is null)
			.Select(entry => $"a {kind} row of binding {entry.Binding} has no readable {column}");

	private static List<string> BindingsReferencing(List<BoundRow> rows, string column, HashSet<Guid> myApplicationsIds) =>
		rows.Where(entry => BoundReference(entry.Row, column) is Guid id && myApplicationsIds.Contains(id))
			.Select(entry => entry.Binding)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.Order(StringComparer.OrdinalIgnoreCase)
			.ToList();

	/// <summary>
	/// Why the package's bindings to <c>My applications</c> must stay: the read is unknown, it does not show the row
	/// this call placed in the target, or a placement the package ships is still in <c>My applications</c> or has a
	/// workplace that cannot be read. Null only when the read is complete and confirms the package places nothing
	/// there.
	/// </summary>
	private static string WhyMyApplicationsMustStay(PackageTargetResolution package, List<BoundRow> placementRows,
		HashSet<Guid> myApplicationsIds, PlacedRow placed, List<string> unknown) {
		List<string> reasons = [.. unknown];
		bool confirmed = placed.Placement.BindingName is not null && placementRows.Exists(entry =>
			string.Equals(entry.Binding, placed.Placement.BindingName, StringComparison.OrdinalIgnoreCase)
			&& BoundReference(entry.Row, IdColumn) == placed.Placement.PlacementId
			&& BoundReference(entry.Row, WorkplaceColumn) == placed.WorkplaceId);
		if (!confirmed) {
			reasons.Add($"the package's placements could not be confirmed: its bindings do not show placement " +
				$"{placed.Placement.PlacementId} in the target workplace");
		}
		List<string> stillThere = [];
		List<string> unreadable = [];
		foreach (BoundRow entry in placementRows) {
			string label = $"{entry.Binding} row {entry.Row.GetValueOrDefault(IdColumn)}";
			Guid? workplaceId = BoundReference(entry.Row, WorkplaceColumn);
			if (workplaceId is null) {
				unreadable.Add(label);
			}
			else if (myApplicationsIds.Contains(workplaceId.Value)) {
				stillThere.Add(label);
			}
		}
		if (stillThere.Count > 0) {
			reasons.Add($"package '{package.PackageName}' still places a section in '{MyApplicationsWorkplaceName}' " +
				$"({string.Join(", ", stillThere)}), so it still needs the workplace");
		}
		if (unreadable.Count > 0) {
			reasons.Add($"the workplace of placements the package ships could not be read ({string.Join(", ", unreadable)}), " +
				$"so whether the package still uses '{MyApplicationsWorkplaceName}' is unknown");
		}
		return reasons.Count == 0 ? null : string.Join("; ", reasons);
	}

	private static List<string> OtherRows(List<BoundRow> rows, string bindingName, string column,
		HashSet<Guid> myApplicationsIds) =>
		rows.Where(entry => string.Equals(entry.Binding, bindingName, StringComparison.OrdinalIgnoreCase)
				&& !(BoundReference(entry.Row, column) is Guid id && myApplicationsIds.Contains(id)))
			.Select(entry => entry.Row.GetValueOrDefault(IdColumn) ?? "(no id)")
			.ToList();

	private WorkplacePlacementSourceBinding Release(WorkplacePlacementRequest request, PackageTargetResolution package,
		string schemaName, string bindingName, string keepReason) {
		if (keepReason is not null) {
			return new WorkplacePlacementSourceBinding(bindingName, schemaName, SourceBindingKept, keepReason);
		}
		// Recorded before the call, like every other write.
		_written.Add(new WorkplacePlacementWrite(schemaName, null, bindingName, WriteBindingDropped));
		dataBindingDbService.DeleteBinding(new DeleteDataBindingDbOptions {
			Environment = request.EnvironmentName,
			PackageName = package.PackageName,
			BindingName = bindingName
		});
		if (_boundIds.TryGetValue(schemaName, out Dictionary<string, HashSet<string>> cached)) {
			cached.Remove(bindingName);
		}
		return new WorkplacePlacementSourceBinding(bindingName, schemaName, SourceBindingDropped,
			$"package '{package.PackageName}' places no section in '{MyApplicationsWorkplaceName}' any more; only the " +
			"binding left the package, the workplace and its grants stay on the environment");
	}

	private IReadOnlyList<IReadOnlyDictionary<string, string>> ReadRows(WorkplacePlacementRequest request,
		PackageTargetResolution package, string bindingName) =>
		dataBindingDbService.ReadBinding(new ReadDataBindingDbOptions {
			Environment = request.EnvironmentName,
			PackageName = package.PackageName,
			BindingName = bindingName
		}).Rows;

	/// <summary>
	/// The id a bound column holds: the bare GUID, or the one the display read appends to a lookup's display value
	/// (<c>My applications (id)</c>); null when there is none.
	/// </summary>
	internal static Guid? BoundReference(IReadOnlyDictionary<string, string> row, string column) {
		if (!row.TryGetValue(column, out string value) || string.IsNullOrWhiteSpace(value)) {
			return null;
		}
		string text = value.Trim();
		if (Guid.TryParse(text, out Guid bare)) {
			return bare;
		}
		int open = text.LastIndexOf('(');
		return text.EndsWith(')') && open >= 0 && Guid.TryParse(text[(open + 1)..^1], out Guid appended)
			? appended
			: null;
	}

	private ReadBack VerifyReadBack(SectionModuleRecord section, WorkplaceRecord target,
		WorkplacePlacementSection placement, IReadOnlyList<WorkplacePlacementRole> grants) {
		IReadOnlyList<WorkplaceJunctionRecord> placements = repository.FindSectionPlacements(section.Id);
		if (!placements.Any(row => row.Id == placement.PlacementId && row.WorkplaceId == target.Id)) {
			throw new InvalidOperationException(
				$"Read-back failed: placement {placement.PlacementId} is not in workplace {target.Id}.");
		}
		HashSet<Guid> grantedRoles = repository.FindRoleGrants(target.Id).Select(grant => grant.TargetId).ToHashSet();
		WorkplacePlacementRole missing = grants.FirstOrDefault(grant => !grantedRoles.Contains(grant.RoleId));
		if (missing is not null) {
			throw new InvalidOperationException(
				$"Read-back failed: role '{missing.Name}' has no grant on workplace {target.Id}.");
		}
		return new ReadBack(placements, grantedRoles.Count);
	}

	private string FindBindingContaining(WorkplacePlacementRequest request, PackageTargetResolution package,
		string schemaName, Guid rowId) {
		string id = rowId.ToString();
		return LoadBindings(request, package, schemaName)
			.Where(binding => binding.Value.Contains(id))
			.Select(binding => binding.Key)
			.FirstOrDefault();
	}

	private Dictionary<string, HashSet<string>> LoadBindings(WorkplacePlacementRequest request,
		PackageTargetResolution package, string schemaName) {
		if (_boundIds.TryGetValue(schemaName, out Dictionary<string, HashSet<string>> cached)) {
			return cached;
		}
		Dictionary<string, HashSet<string>> bindings = new(StringComparer.OrdinalIgnoreCase);
		foreach (string bindingName in repository.FindBindingNames(package.PackageUId, schemaName)) {
			BoundBindingProjection binding = dataBindingDbService.ReadBinding(new ReadDataBindingDbOptions {
				Environment = request.EnvironmentName,
				PackageName = package.PackageName,
				BindingName = bindingName
			});
			bindings[bindingName] = binding.Rows
				.Select(row => row.TryGetValue("Id", out string boundId) ? boundId : null)
				.Where(boundId => !string.IsNullOrWhiteSpace(boundId))
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
		}
		_boundIds[schemaName] = bindings;
		return bindings;
	}

	private void EnsureBinding(WorkplacePlacementRequest request, PackageTargetResolution package, string schemaName,
		string bindingName) {
		Dictionary<string, HashSet<string>> bindings = LoadBindings(request, package, schemaName);
		if (bindings.ContainsKey(bindingName)) {
			return;
		}
		// Created empty on purpose: create-data-binding-db matches a row by Name before Id, which would bind a
		// different same-named workplace. Rows go in through the upsert, which matches by Id only.
		// Recorded before the call: a call that fails half-way may already have changed the environment.
		_written.Add(new WorkplacePlacementWrite(schemaName, null, bindingName));
		dataBindingDbService.CreateBinding(new CreateDataBindingDbOptions {
			Environment = request.EnvironmentName,
			PackageName = package.PackageName,
			SchemaName = schemaName,
			BindingName = bindingName
		});
		bindings[bindingName] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	}

	private void Upsert(WorkplacePlacementRequest request, PackageTargetResolution package, string schemaName,
		string bindingName, Dictionary<string, object> values) {
		// Recorded before the call: the upsert writes the live row before it saves the binding.
		_written.Add(new WorkplacePlacementWrite(schemaName, (Guid)values["Id"], bindingName));
		dataBindingDbService.UpsertRow(new UpsertDataBindingRowDbOptions {
			Environment = request.EnvironmentName,
			PackageName = package.PackageName,
			BindingName = bindingName,
			ValuesJson = JsonSerializer.Serialize(values)
		});
		foreach (Dictionary<string, HashSet<string>> bindings in _boundIds.Values) {
			if (bindings.TryGetValue(bindingName, out HashSet<string> ids)) {
				ids.Add(values["Id"].ToString());
			}
		}
	}

	/// <summary>
	/// The workplace binding name; never <see cref="MyApplicationsBindingName"/>, which identifies <c>My applications</c>.
	/// </summary>
	internal static string WorkplaceBindingName(string suffix) {
		string name = $"{WorkplaceSchema}_{suffix}";
		return string.Equals(name, MyApplicationsBindingName, StringComparison.OrdinalIgnoreCase)
			? $"{name}Workplace"
			: name;
	}

	/// <summary>
	/// Builds the per-table binding-name suffix from <paramref name="name"/>: its ASCII letters and digits, or
	/// <paramref name="fallback"/>'s when it has none.
	/// </summary>
	internal static string BuildBindingSuffix(string name, string fallback) {
		static string Clean(string value) {
			StringBuilder builder = new();
			foreach (char character in (value ?? string.Empty).Where(char.IsAsciiLetterOrDigit)) {
				builder.Append(character);
			}
			return builder.ToString();
		}
		string suffix = Clean(name);
		return suffix.Length > 0 ? suffix : Clean(fallback);
	}

	private sealed record WorkplaceState(WorkplaceRecord Record, bool Created, string BindingName);

	/// <summary>The client type a workplace is created with, and the requested type (null: platform default).</summary>
	private sealed record WorkplaceKind(Guid ClientTypeId, Guid? TypeId);

	/// <summary>One bound row and the binding that ships it.</summary>
	private sealed record BoundRow(string Binding, IReadOnlyDictionary<string, string> Row);

	/// <summary>The placement this call wrote and the workplace it is in: the positive proof a drop needs.</summary>
	private sealed record PlacedRow(WorkplacePlacementSection Placement, Guid WorkplaceId);

	private sealed record ReadBack(IReadOnlyList<WorkplaceJunctionRecord> Placements, int GrantCount);
}
