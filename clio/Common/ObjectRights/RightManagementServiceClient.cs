using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Package;

namespace Clio.Common.ObjectRights;

/// <summary>
/// Reads object permissions for an entity, using the native Creatio
/// <c>RightManagementService.svc/GetAdministratedObject</c> service — the same service the System Designer "Object
/// permissions" section uses: the operation layer (SysEntitySchemaOperationRight, EVERY role's row in priority order)
/// and the record layer (the "Use record permissions" switch and the default record rules).
/// </summary>
public interface IObjectRightsReader {
	/// <summary>
	/// Reads the object permissions of the entity schema <paramref name="schemaName"/>: the operation switch and every
	/// role's row in priority order, the record switch and the default record rules, the column switch and every
	/// column's rows in stored position order, and a snapshot a save can write back. A failed read is reported in
	/// <see cref="ObjectRightsInfo.ReadError"/> and never as "not administered".
	/// </summary>
	/// <param name="schemaName">The entity schema name.</param>
	/// <param name="requestOptions">Timeout and retry settings.</param>
	/// <returns>The object's operation permissions, or why they could not be read.</returns>
	ObjectRightsInfo GetObjectRights(string schemaName, CreatioRequestOptions requestOptions);

	/// <summary>
	/// Finds the objects (entity schemas) whose title is <paramref name="title"/>, compared by the service. An object is
	/// returned once, whichever of its package layers carries the title; a name that is not a schema identifier is left
	/// out. A developer names an object by its title as often as by its code, and a title is not unique. At most 100
	/// objects are returned, so a count of more may be short.
	/// </summary>
	/// <param name="title">The title, as the caller passed it.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <returns>The objects with that title, ordered by code; empty when none has it.</returns>
	/// <exception cref="Exception">A service failure is thrown, unlike <see cref="GetObjectRights"/>, which reports it in
	/// its result: an empty answer must never stand for a lookup that failed.</exception>
	IReadOnlyList<ObjectTitleMatch> FindObjectsByTitle(string title, CreatioRequestOptions requestOptions);
}

/// <summary>
/// Saves a planned operation-permissions state through <c>RightManagementService.svc/SaveAdministratedObject</c>.
/// The writer holds no policy: it writes exactly the state it is given (see <see cref="IObjectRightsPlanner"/>).
/// </summary>
public interface IObjectRightsWriter {
	/// <summary>
	/// Writes <paramref name="switches"/> and <paramref name="after"/> onto the object read as
	/// <paramref name="snapshot"/>: only the rows the plan changes or adds. A row the plan leaves as it was read is
	/// sent exactly as read, including any field the projection cannot represent. A changed row is found by its grantee
	/// AND position, so two rows of one role are never merged; a planned row with no read row at its grantee and
	/// position is added there. No row is ever removed. The record, column and entity-operation collections are sent as
	/// null so the save leaves them alone.
	/// </summary>
	/// <param name="snapshot">The object as it was read.</param>
	/// <param name="switches">The switches to send, in place of those in <paramref name="snapshot"/>.</param>
	/// <param name="after">The planned state, for its rows.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <returns><see cref="ObjectRightsSaveResult.Saved"/> on success, otherwise why the save failed or was not sent, and
	/// whether no answer came (the save may then still land).</returns>
	ObjectRightsSaveResult Save(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches, ObjectRightsState after,
		CreatioRequestOptions requestOptions);

	/// <summary>
	/// Writes the rows of <paramref name="after"/> as the object's COMPLETE row list, in their planned order: the save
	/// replaces the stored list, so a row read but not planned is deleted, and a planned row keeps its read node — its id
	/// and every field the projection cannot represent — with only its position replaced. A planned row is matched to a
	/// read row by grantee and operations, in read order, so two rows of one role keep their relative order. Operations
	/// are never changed. The record, column and entity-operation collections are sent as null.
	/// </summary>
	/// <param name="snapshot">The object as it was read.</param>
	/// <param name="switches">The switches to send, in place of those in <paramref name="snapshot"/>.</param>
	/// <param name="after">The planned state: the rows read, reordered or with one left out.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <returns><see cref="ObjectRightsSaveResult.Saved"/> on success, otherwise why the save failed or was not sent —
	/// a planned row with no read row to carry it is not sent at all — and whether no answer came.</returns>
	ObjectRightsSaveResult SaveRowLayout(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		ObjectRightsState after, CreatioRequestOptions requestOptions);

	/// <summary>
	/// Writes the rows of <paramref name="after"/> as the object's COMPLETE row list, in their planned order, with
	/// <paramref name="switches"/>: each planned row with a source keeps that read row's node — its id and every field
	/// the projection cannot represent — with its position and four operation flags replaced; a planned row without a
	/// source is added. A read row no planned row names is deleted (the save replaces the list). The record, column and
	/// entity-operation collections are sent as null.
	/// </summary>
	/// <param name="snapshot">The object as it was read.</param>
	/// <param name="switches">The switches to send, in place of those in <paramref name="snapshot"/>.</param>
	/// <param name="after">The planned state, for its rows.</param>
	/// <param name="sources">Per row of <paramref name="after"/>, in its order, the row read that it rewrites, or
	/// <see langword="null"/> for a new row (see <see cref="ObjectRightsPlan.RowSources"/>).</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <returns><see cref="ObjectRightsSaveResult.Saved"/> on success, otherwise why the save failed or was not sent — a
	/// source that is not one of the rows read is not sent at all — and whether no answer came.</returns>
	ObjectRightsSaveResult SaveRows(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		ObjectRightsState after, IReadOnlyList<RoleOperationRights> sources, CreatioRequestOptions requestOptions);
}

/// <summary>
/// Saves a planned record-permissions state — the "Use record permissions" switch and the default record rules —
/// through <c>RightManagementService.svc/SaveAdministratedObject</c>. The writer holds no policy (see
/// <see cref="IDefaultRecordRightsPlanner"/>).
/// </summary>
public interface IDefaultRecordRightsWriter {
	/// <summary>
	/// Writes <paramref name="switches"/> and the rules of <paramref name="after"/> onto the object read as
	/// <paramref name="snapshot"/>. The platform REPLACES the whole rule list on save, so when the planned rules differ
	/// from the rules read, the save sends the FULL planned list: a rule the plan keeps is sent exactly as read (any
	/// field the projection cannot represent included), a changed rule is the read rule with its levels and flag
	/// replaced, a new rule is added, and a rule the plan drops is left out. When the planned rules equal the rules
	/// read, the list is sent as null ("leave untouched"). The operation, column and entity-operation collections are
	/// always sent as null; every other field round-trips as read.
	/// </summary>
	/// <param name="snapshot">The object as it was read.</param>
	/// <param name="switches">The switches to send, in place of those in <paramref name="snapshot"/>.</param>
	/// <param name="after">The planned record state, for its rules.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <returns><see cref="ObjectRightsSaveResult.Saved"/> on success, otherwise why the save failed or was not sent, and
	/// whether no answer came (the save may then still land).</returns>
	ObjectRightsSaveResult Save(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		DefaultRecordRightsState after, CreatioRequestOptions requestOptions);
}

/// <summary>
/// Saves a planned column-permissions state — the "Use column permissions" switch and the column rows — through
/// <c>RightManagementService.svc/SaveAdministratedObject</c>. The writer holds no policy (see
/// <see cref="IColumnRightsPlanner"/>).
/// </summary>
public interface IColumnRightsWriter {
	/// <summary>
	/// Writes <paramref name="switches"/> and <paramref name="columns"/> onto the object read as
	/// <paramref name="snapshot"/>. Measured on storage: a list gives each column IN it exactly the listed rows
	/// (<c>[]</c>: none) and each column of the object NOT in it the default row (All employees, edit, position 0);
	/// <see langword="null"/> leaves the stored rows alone.
	/// Each column is sent as <c>{columnUId, columnCaption, rights: [{position, rightLevel, sysAdminUnit: {id, name}}]}</c>.
	/// The operation, record and entity-operation collections are always sent as null.
	/// </summary>
	/// <param name="snapshot">The object as it was read.</param>
	/// <param name="switches">The switches to send, in place of those in <paramref name="snapshot"/>.</param>
	/// <param name="columns">The column list; <see langword="null"/> to leave the stored rows alone.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <returns><see cref="ObjectRightsSaveResult.Saved"/> when the service reported success — which it does even for
	/// rows it did not store, so the caller must read storage back — otherwise why the save failed or was not sent (a
	/// row without a position or a level is never sent).</returns>
	ObjectRightsSaveResult Save(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		IReadOnlyList<ColumnRights> columns, CreatioRequestOptions requestOptions);
}

/// <summary>
/// Resolves a SysAdminUnit (role or user) id to its name, to confirm that a grantee — or a default record rule's author —
/// exists before a write.
/// </summary>
public interface IGranteeLookup {
	/// <summary>
	/// Returns the name of the SysAdminUnit <paramref name="grantee"/>, or <see langword="null"/> when no such
	/// role or user exists.
	/// </summary>
	/// <param name="grantee">The SysAdminUnit id.</param>
	/// <param name="requestOptions">Timeout and retry settings.</param>
	/// <returns>The name, or <see langword="null"/>.</returns>
	string ResolveGranteeName(Guid grantee, CreatioRequestOptions requestOptions);

	/// <summary>
	/// Returns which of <paramref name="units"/> are for external (portal) users: <c>SysAdminUnit.ConnectionType</c> 1,
	/// as All external users and every portal role are. One query, whatever the number of units.
	/// </summary>
	/// <param name="units">The SysAdminUnit ids to classify.</param>
	/// <param name="requestOptions">Timeout, retry and deadline settings.</param>
	/// <returns>The external ones; empty when none is, or when <paramref name="units"/> is empty (no request is
	/// sent).</returns>
	/// <exception cref="Exception">A service failure is thrown: an empty answer must never stand for a lookup that
	/// failed, or an external role would be reported as internal.</exception>
	/// <exception cref="InvalidOperationException">The answer has no row for one of <paramref name="units"/>.</exception>
	IReadOnlySet<Guid> FindExternalUnits(IReadOnlyCollection<Guid> units, CreatioRequestOptions requestOptions);
}

/// <summary>
/// Client for the native Creatio <c>RightManagementService</c>. Resolves an entity schema name to its UId via
/// DataService (the clio name→UId convention), reads the object's operation rows, and saves a planned state.
/// </summary>
public class RightManagementServiceClient : CreatioServiceClient, IObjectRightsReader, IObjectRightsWriter,
	IDefaultRecordRightsWriter, IColumnRightsWriter, IGranteeLookup {

	private const string AdministratedByOperationsField = "administratedByOperations";
	private const string OperationRowsField = "entitySchemaOperationsRights";
	private const string AdministratedByRecordsField = "administratedByRecords";
	private const string RecordRulesField = "entitySchemaRecordDefRights";
	private const string AdministratedByColumnsField = "administratedByColumns";
	private const string ColumnRightsField = "entitySchemaColumnsRights";
	private const string ColumnUIdField = "columnUId";
	private const string RightLevelField = "rightLevel";

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _urlBuilder;

	/// <summary>Creates the client over the given application client and URL builder.</summary>
	/// <param name="applicationClient">The authenticated application client.</param>
	/// <param name="urlBuilder">Builds the service routes.</param>
	public RightManagementServiceClient(IApplicationClient applicationClient, IServiceUrlBuilder urlBuilder)
		: base(applicationClient, urlBuilder) {
		_applicationClient = applicationClient;
		_urlBuilder = urlBuilder;
	}

	/// <inheritdoc />
	public ObjectRightsInfo GetObjectRights(string schemaName, CreatioRequestOptions requestOptions) {
		(JsonObject node, string error, bool timedOut) = TryGetAdministratedObject(schemaName, requestOptions);
		if (node is null) {
			// error set = the object exists but could not be read (a service fault); error null = the schema
			// name resolved to no candidate at all (not found). Never report a failed read as "available".
			return error is not null
				? ObjectRightsInfo.ReadFailed(schemaName, error, timedOut)
				: new ObjectRightsInfo(false, schemaName, null, false, Array.Empty<RoleOperationRights>());
		}
		bool recordsListedOn = Flag(node, AdministratedByRecordsField);
		return new ObjectRightsInfo(true, Str(node["name"]) ?? schemaName, Str(node["caption"]),
			Flag(node, AdministratedByOperationsField), ProjectRoles(node), Snapshot: new ObjectRightsSnapshot(node),
			AdministratedByRecords: recordsListedOn, RecordRules: ProjectRecordRules(node),
			SchemaUId: Guid.TryParse(Str(node["uId"]), out Guid uId) ? uId : Guid.Empty,
			AdministratedByColumns: OptionalFlag(node, AdministratedByColumnsField), Columns: ProjectColumnRights(node),
			RecordPermissionsUnavailable: !recordsListedOn && Flag(node, "recordRightsDenied"));
	}

	/// <inheritdoc />
	public ObjectRightsSaveResult Save(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		ObjectRightsState after, CreatioRequestOptions requestOptions) {
		ArgumentNullException.ThrowIfNull(after);
		JsonObject payload = PayloadWith(snapshot, switches);
		if (payload[OperationRowsField] is not JsonArray rows) {
			rows = new JsonArray();
			payload[OperationRowsField] = rows;
		}
		string conflict = ApplyPlannedRows(rows, after.Roles);
		if (conflict is not null) {
			return new ObjectRightsSaveResult(conflict);
		}
		// Mirror the platform client: only the collection that changed (operation rights) is sent; the record,
		// column and entity-operation collections are sent as null ("leave untouched") so the save neither
		// re-processes nor risks clobbering them.
		payload[RecordRulesField] = null;
		payload[ColumnRightsField] = null;
		payload["entityOperationGrantees"] = null;
		return SendSave(payload, requestOptions);
	}

	/// <inheritdoc />
	public ObjectRightsSaveResult SaveRowLayout(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		ObjectRightsState after, CreatioRequestOptions requestOptions) {
		ArgumentNullException.ThrowIfNull(after);
		JsonObject payload = PayloadWith(snapshot, switches);
		List<(JsonObject Node, RoleOperationRights Read)> unused = ReadOperationRows(payload)
			.Select((node, index) => (node, ProjectRow(node, index)))
			.OrderBy(entry => entry.Item2.Position)
			.ToList();
		JsonArray rows = new();
		foreach (RoleOperationRights row in after.Roles.OrderBy(row => row.Position)) {
			int read = unused.FindIndex(entry => entry.Read.GrantsSameAs(row));
			if (read < 0) {
				return new ObjectRightsSaveResult($"the planned row {ObjectRightsSupport.FormatRow(row)} is not one of "
					+ "the rows read, so a move or a removal cannot carry it; nothing was sent");
			}
			// The node is detached from the read array before it joins the new one: a JsonNode has one parent.
			JsonObject node = unused[read].Node;
			unused.RemoveAt(read);
			node.Parent?.AsArray().Remove(node);
			node["position"] = row.Position;
			rows.Add(node);
		}
		payload[OperationRowsField] = rows;
		payload[RecordRulesField] = null;
		payload[ColumnRightsField] = null;
		payload["entityOperationGrantees"] = null;
		return SendSave(payload, requestOptions);
	}

	/// <inheritdoc />
	public ObjectRightsSaveResult SaveRows(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		ObjectRightsState after, IReadOnlyList<RoleOperationRights> sources, CreatioRequestOptions requestOptions) {
		ArgumentNullException.ThrowIfNull(after);
		ArgumentNullException.ThrowIfNull(sources);
		if (sources.Count != after.Roles.Count) {
			throw new ArgumentException("Every planned row needs its source (or null for a new row).", nameof(sources));
		}
		JsonObject payload = PayloadWith(snapshot, switches);
		List<(JsonObject Node, RoleOperationRights Read)> unused = ReadOperationRows(payload)
			.Select((node, index) => (node, ProjectRow(node, index)))
			.OrderBy(entry => entry.Item2.Position)
			.ToList();
		JsonArray rows = new();
		for (int index = 0; index < after.Roles.Count; index++) {
			RoleOperationRights row = after.Roles[index];
			RoleOperationRights source = sources[index];
			JsonObject node;
			if (source is null) {
				node = new JsonObject { ["sysAdminUnit"] = new JsonObject { ["id"] = row.GranteeId.ToString() } };
			} else {
				int read = unused.FindIndex(entry => entry.Read.SameRowAs(source));
				if (read < 0) {
					return new ObjectRightsSaveResult($"the row {ObjectRightsSupport.FormatRow(source)} is not one of the "
						+ "rows read, so it cannot be rewritten; nothing was sent");
				}
				// The node is detached from the read array before it joins the new one: a JsonNode has one parent.
				node = unused[read].Node;
				unused.RemoveAt(read);
				node.Parent?.AsArray().Remove(node);
			}
			node["position"] = row.Position;
			node[FieldOf(ObjectOperation.Read)] = row.CanRead;
			node[FieldOf(ObjectOperation.Create)] = row.CanCreate;
			node[FieldOf(ObjectOperation.Edit)] = row.CanEdit;
			node[FieldOf(ObjectOperation.Delete)] = row.CanDelete;
			rows.Add(node);
		}
		payload[OperationRowsField] = rows;
		payload[RecordRulesField] = null;
		payload[ColumnRightsField] = null;
		payload["entityOperationGrantees"] = null;
		return SendSave(payload, requestOptions);
	}

	/// <inheritdoc />
	public ObjectRightsSaveResult Save(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		DefaultRecordRightsState after, CreatioRequestOptions requestOptions) {
		ArgumentNullException.ThrowIfNull(after);
		JsonObject payload = PayloadWith(snapshot, switches);
		// The save replaces the whole rule list, so a changed list is sent in full; an unchanged one as null, which
		// leaves the stored rules alone and never re-sends a rule the plan did not touch.
		bool rulesChange = new DefaultRecordRightsState(after.AdministratedByRecords, ProjectRecordRules(payload))
			.RulesDifferFrom(after);
		payload[RecordRulesField] = rulesChange ? BuildRecordRules(payload, after.Rules) : null;
		payload[OperationRowsField] = null;
		payload[ColumnRightsField] = null;
		payload["entityOperationGrantees"] = null;
		return SendSave(payload, requestOptions);
	}

	/// <inheritdoc />
	public ObjectRightsSaveResult Save(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches,
		IReadOnlyList<ColumnRights> columns, CreatioRequestOptions requestOptions) {
		JsonObject payload = PayloadWith(snapshot, switches);
		if (columns is null) {
			payload[ColumnRightsField] = null;
		} else {
			JsonArray list = new();
			foreach (ColumnRights column in columns) {
				if (column.ColumnUId is not { } uId) {
					return new ObjectRightsSaveResult("a column without a UId cannot be sent; nothing was sent");
				}
				JsonArray rights = new();
				foreach (ColumnRightRow row in column.Rows) {
					if (row.Position is not { } position || row.Level is not { } level) {
						return new ObjectRightsSaveResult($"a row of column {uId} has no position or level, so it cannot "
							+ "be sent as stored; nothing was sent");
					}
					rights.Add(new JsonObject {
						["position"] = position,
						["rightLevel"] = (int)level,
						["sysAdminUnit"] = new JsonObject { ["id"] = row.GranteeId.ToString(), ["name"] = row.GranteeName }
					});
				}
				list.Add(new JsonObject {
					[ColumnUIdField] = uId.ToString(),
					["columnCaption"] = column.ColumnCaption,
					["rights"] = rights
				});
			}
			payload[ColumnRightsField] = list;
		}
		payload[OperationRowsField] = null;
		payload[RecordRulesField] = null;
		payload["entityOperationGrantees"] = null;
		return SendSave(payload, requestOptions);
	}

	// The object as read, with the switches to send. The service applies each of the three, so none is left as read.
	private static JsonObject PayloadWith(ObjectRightsSnapshot snapshot, ObjectPermissionSwitches switches) {
		ArgumentNullException.ThrowIfNull(snapshot);
		ArgumentNullException.ThrowIfNull(switches);
		JsonObject payload = snapshot.Node.DeepClone().AsObject();
		payload[AdministratedByOperationsField] = switches.Operations;
		payload[AdministratedByColumnsField] = switches.Columns;
		payload[AdministratedByRecordsField] = switches.Records;
		return payload;
	}

	// Read-modify-write is last-writer-wins: SaveAdministratedObject carries no version, so a change another client saves
	// between our read and our save is overwritten. The caller reads the object back and reports any difference from
	// the plan.
	// The save is sent exactly once, like the other clio writes (manage-access, the schema designer's save and build):
	// Creatio.Client re-sends a request after ANY exception, a timeout included, and a new row is sent without an id, so
	// a retry of a save the server already committed could add the row a second time.
	// A save the call's deadline leaves no time for is not sent at all, so its outcome is known: nothing changed.
	private ObjectRightsSaveResult SendSave(JsonObject payload, CreatioRequestOptions requestOptions) {
		if (requestOptions.Deadline is { IsSpent: true }) {
			return new ObjectRightsSaveResult("the call's time limit was spent before the save, so it was not sent");
		}
		try {
			GetAdministratedObjectNodeResponse response = PostAndDeserialize<GetAdministratedObjectNodeResponse>(
				ServiceUrlBuilder.KnownRoute.SaveAdministratedObject,
				new JsonObject { ["administratedObject"] = payload },
				requestOptions with { MaxAttempts = 1 });
			return response?.Success switch {
				true => ObjectRightsSaveResult.Saved,
				false => new ObjectRightsSaveResult(ServiceMessage(response.ErrorInfo?.Message,
					"SaveAdministratedObject reported failure.")),
				// JSON that is not the service's: a gateway can answer {"message": "..."} for a request it passed on.
				null => new ObjectRightsSaveResult("SaveAdministratedObject was answered without saying whether it "
					+ "succeeded", OutcomeUnknown: true)
			};
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			// No answer (a hang, or a connection that broke after the request went out) and an answer without a verdict
			// (a gateway's page) are not refusals: the server may have committed the save, and may even commit it after
			// the read-back.
			return new ObjectRightsSaveResult(ObjectRightsSupport.DisplayFailure(ex),
				ObjectRightsSupport.LeavesOutcomeUnknown(ex));
		}
	}

	/// <inheritdoc />
	public string ResolveGranteeName(Guid grantee, CreatioRequestOptions requestOptions) {
		object query = SelectQueryHelper.BuildSelectQuery(
			"SysAdminUnit",
			new[] { new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name") },
			new[] { new SelectQueryHelper.SelectQueryFilterDefinition("Id", grantee, SelectQueryHelper.GuidDataValueType) },
			1);
		CreatioRequestOptions sendOptions = requestOptions.ForNextRequest();
		GranteeSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<GranteeSelectResponse>(
			_applicationClient, _urlBuilder, query, sendOptions.TimeOut, sendOptions.MaxAttempts, sendOptions.RetryDelay);
		return response.Rows?.FirstOrDefault()?.Name;
	}

	/// <inheritdoc />
	public IReadOnlySet<Guid> FindExternalUnits(IReadOnlyCollection<Guid> units, CreatioRequestOptions requestOptions) {
		ArgumentNullException.ThrowIfNull(units);
		if (units.Count == 0) {
			return new HashSet<Guid>();
		}
		object query = SelectQueryHelper.BuildSelectQueryWithInFilter(
			"SysAdminUnit",
			new[] {
				new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
				new SelectQueryHelper.SelectQueryColumnDefinition("ConnectionType", "ConnectionType")
			},
			"Id",
			units.Distinct().Select(unit => unit.ToString()).ToArray(),
			SelectQueryHelper.GuidDataValueType,
			units.Count);
		CreatioRequestOptions sendOptions = requestOptions.ForNextRequest();
		UnitConnectionSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<UnitConnectionSelectResponse>(
			_applicationClient, _urlBuilder, query, sendOptions.TimeOut, sendOptions.MaxAttempts, sendOptions.RetryDelay);
		List<UnitConnectionRow> rows = response.Rows ?? new List<UnitConnectionRow>();
		// A unit the answer leaves out would otherwise be taken for internal, which hides exactly the change to portal
		// users the lookup exists to show.
		Guid[] missing = units.Distinct().Except(rows.Select(row => row.Id)).ToArray();
		if (missing.Length > 0) {
			throw new InvalidOperationException(
				$"SysAdminUnit has no row for {string.Join(", ", missing)}, so whether it is external is unknown.");
		}
		return rows.Where(row => row.ConnectionType == ExternalConnectionType).Select(row => row.Id).ToHashSet();
	}

	private const int ExternalConnectionType = 1;

	/// <inheritdoc />
	public IReadOnlyList<ObjectTitleMatch> FindObjectsByTitle(string title, CreatioRequestOptions requestOptions) {
		// Every package layer of an object is its own SysSchema row (Contact has dozens), and a replacing layer can carry
		// a title of its own, so the title is matched on any layer. The query is DISTINCT over name and title, so the row
		// cap counts objects, not layers: counting layers, one heavily layered object could push every other object with
		// the title past the cap, and a read by title would take that object for the only one.
		object query = SelectQueryHelper.BuildSelectQuery(
			"SysSchema",
			new[] {
				new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name", OrderDirection: 1, OrderPosition: 0),
				new SelectQueryHelper.SelectQueryColumnDefinition("Caption", "Caption")
			},
			new[] {
				new SelectQueryHelper.SelectQueryFilterDefinition("Caption", title, SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", "EntitySchemaManager", SelectQueryHelper.TextDataValueType)
			},
			TitleMatchRowCap,
			isDistinct: true);
		CreatioRequestOptions sendOptions = requestOptions.ForNextRequest();
		SchemaTitleSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<SchemaTitleSelectResponse>(
			_applicationClient, _urlBuilder, query, sendOptions.TimeOut, sendOptions.MaxAttempts, sendOptions.RetryDelay);
		// A name that is not a schema identifier could not be read or written by its code anyway.
		return (response.Rows ?? new List<SchemaTitleRow>())
			.Where(row => ObjectRightsSupport.TryNormalizeSchemaName(row.Name, out _))
			.GroupBy(row => row.Name.Trim(), StringComparer.OrdinalIgnoreCase)
			.Select(layers => new ObjectTitleMatch(layers.Key, layers.First().Caption))
			.ToList();
	}

	private const int TitleMatchRowCap = 100;

	// Returns the node of the first candidate UId that describes the object, or (null, error, timedOut): error null
	// means the schema name resolved to no candidate (not found); error set means the UId lookup failed or every
	// candidate answered with a fault. The FIRST candidate's error is kept: it is the base row, whose real cause (a
	// permission error, say) is what the caller needs, not the opaque "Request Error" page a later replacing layer
	// answers with. timedOut says the read ended on a hang; the error then names the hang too.
	private (JsonObject node, string error, bool timedOut) TryGetAdministratedObject(
		string schemaName, CreatioRequestOptions requestOptions) {
		IReadOnlyList<Guid> candidates;
		// Only the UId lookup is guarded here: each candidate's own call is guarded in TryFetchNode.
		try {
			candidates = ResolveEntitySchemaUIds(schemaName, requestOptions);
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			return (null, ObjectRightsSupport.DisplayFailure(ex), ObjectRightsSupport.IsTimeout(ex));
		}
		if (candidates.Count == 0) {
			return (null, null, false);
		}
		string firstError = null;
		foreach (Guid candidate in candidates) {
			if (TryFetchNode(candidate, requestOptions, out JsonObject node, out string error, out bool timedOut)) {
				return (node, null, false);
			}
			if (timedOut) {
				// A hang is not an answer from a wrong layer: the next candidate would only wait as long again. The error
				// names the hang, so a listing that stops on it does not read as stopping on the earlier fault.
				return (null, firstError is null ? error : ObjectRightsSupport.DisplayError($"{firstError}; then {error}"),
					true);
			}
			firstError ??= error;
		}
		return (null, firstError, false);
	}

	// Fetches GetAdministratedObject for one UId. Returns true with the administratedObject node on a clean success
	// (whether or not the object is administered by operations yet). Otherwise returns false with `error` set:
	// an HTTP fault (a wrong replacing-schema UId returns a non-JSON error page), an in-band success:false
	// (the .svc reports logical failures — permission, unknown schema, licensing — as HTTP 200 + errorInfo),
	// or an unexpected empty body. A failure is NEVER reported as "not administered / available".
	private bool TryFetchNode(Guid schemaUId, CreatioRequestOptions requestOptions, out JsonObject node,
		out string error, out bool timedOut) {
		node = null;
		error = null;
		timedOut = false;
		GetAdministratedObjectNodeResponse response;
		try {
			response = PostAndDeserialize<GetAdministratedObjectNodeResponse>(
				ServiceUrlBuilder.KnownRoute.GetAdministratedObject,
				new GetAdministratedObjectRequest { SchemaUId = schemaUId },
				requestOptions);
		}
		catch (Exception ex) when (ObjectRightsSupport.IsServiceFailure(ex)) {
			error = ObjectRightsSupport.DisplayFailure(ex);
			timedOut = ObjectRightsSupport.IsTimeout(ex);
			return false;
		}
		if (response is { Success: true } && response.AdministratedObject is not null) {
			node = response.AdministratedObject;
			return true;
		}
		error = response is { Success: false }
			? ServiceMessage(response.ErrorInfo?.Message, "GetAdministratedObject reported failure.")
			: "GetAdministratedObject returned no administrated object.";
		return false;
	}

	// Writes only what the plan changes. The rows read are first matched to the planned rows as a multiset by grantee,
	// position and operations: those are unchanged and stay exactly as read. Each planned row left over is either a
	// change to the one remaining read row of the same grantee at the same position, or a new row. Matching by grantee
	// alone would merge two rows of one role (the last planned one overwriting the first read one), which can widen
	// that role's access on a row nobody named. Returns why nothing may be sent, or null.
	private static string ApplyPlannedRows(JsonArray rows, IReadOnlyList<RoleOperationRights> planned) {
		List<(JsonObject Node, RoleOperationRights Read)> unmatched = rows.OfType<JsonObject>()
			.Select((node, index) => (node, ProjectRow(node, index)))
			.ToList();
		List<RoleOperationRights> changed = new();
		foreach (RoleOperationRights row in planned) {
			int same = unmatched.FindIndex(entry => entry.Read.SameRowAs(row));
			if (same >= 0) {
				unmatched.RemoveAt(same);
			} else {
				changed.Add(row);
			}
		}
		foreach (RoleOperationRights row in changed) {
			List<(JsonObject Node, RoleOperationRights Read)> candidates = unmatched
				.Where(entry => entry.Read.GranteeId == row.GranteeId && entry.Read.Position == row.Position)
				.ToList();
			if (candidates.Count > 1) {
				return $"{candidates.Count} rows of {ObjectRightsSupport.Display(row.GranteeName)} sit at position "
					+ $"{row.Position}, so the row to change is ambiguous; nothing was sent";
			}
			JsonObject node;
			if (candidates.Count == 1) {
				node = candidates[0].Node;
				unmatched.Remove(candidates[0]);
			} else {
				node = new JsonObject {
					["sysAdminUnit"] = new JsonObject { ["id"] = row.GranteeId.ToString() },
					["position"] = row.Position
				};
				rows.Add(node);
			}
			node[FieldOf(ObjectOperation.Read)] = row.CanRead;
			node[FieldOf(ObjectOperation.Create)] = row.CanCreate;
			node[FieldOf(ObjectOperation.Edit)] = row.CanEdit;
			node[FieldOf(ObjectOperation.Delete)] = row.CanDelete;
		}
		return null;
	}

	// The full planned rule list. A rule the plan keeps is the read node itself, so a field the projection does not know
	// round-trips; a changed rule is a copy of its read node with the levels and the flag replaced; a new rule is built
	// from the plan. A rule the plan dropped is simply not in the list, which deletes it (the save replaces the list).
	private static JsonArray BuildRecordRules(JsonObject node, IReadOnlyList<DefaultRecordRule> planned) {
		List<(JsonObject Node, DefaultRecordRule Read)> read = ReadRecordRuleNodes(node)
			.Select(rule => (rule, ProjectRecordRule(rule)))
			.ToList();
		JsonArray rules = new();
		foreach (DefaultRecordRule rule in planned) {
			int index = read.FindIndex(entry => entry.Read.SamePairAs(rule));
			JsonObject ruleNode = index >= 0
				? read[index].Node.DeepClone().AsObject()
				: new JsonObject {
					["authorSysAdminUnit"] = new JsonObject { ["id"] = rule.AuthorId.ToString() },
					["granteeSysAdminUnit"] = new JsonObject { ["id"] = rule.GranteeId.ToString() }
				};
			WriteChangedFields(ruleNode, index >= 0 ? read[index].Read : null, rule);
			if (index >= 0) {
				read.RemoveAt(index);
			}
			rules.Add(ruleNode);
		}
		return rules;
	}

	// Only what the plan changes is written: a field the change does not touch stays exactly as read.
	private static void WriteChangedFields(JsonObject ruleNode, DefaultRecordRule readRule, DefaultRecordRule rule) {
		IEnumerable<RecordOperation> changed = RecordRightNames.AllOperations
			.Where(operation => readRule is null || readRule.LevelOf(operation) != rule.LevelOf(operation));
		foreach (RecordOperation operation in changed) {
			ruleNode[LevelField(operation)] = (int)rule.LevelOf(operation);
		}
		if (readRule is null || readRule.DoNotApplyForManager != rule.DoNotApplyForManager) {
			ruleNode["doNotApplyForManager"] = rule.DoNotApplyForManager;
		}
	}

	// Every default record rule, in the order the service returned it. A missing level is "not set"; a stored number
	// outside 0..2 is kept as it is, so the planner can refuse to send it back. A level field the plan does not change is
	// never written (BuildRecordRules), so whatever the service stored there stays as it was.
	private static List<DefaultRecordRule> ProjectRecordRules(JsonObject node) =>
		ReadRecordRuleNodes(node).Select(ProjectRecordRule).ToList();

	private static IEnumerable<JsonObject> ReadRecordRuleNodes(JsonObject node) =>
		(node[RecordRulesField] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();

	private static DefaultRecordRule ProjectRecordRule(JsonObject rule) =>
		new(UnitId(rule["authorSysAdminUnit"]), Str(rule["authorSysAdminUnit"]?["name"]),
			UnitId(rule["granteeSysAdminUnit"]), Str(rule["granteeSysAdminUnit"]?["name"]),
			Level(rule, RecordOperation.Read), Level(rule, RecordOperation.Edit), Level(rule, RecordOperation.Delete),
			Flag(rule, "doNotApplyForManager"));

	private static Guid UnitId(JsonNode unit) => Guid.TryParse(Str(unit?["id"]), out Guid id) ? id : Guid.Empty;

	private static RecordRightLevel Level(JsonObject rule, RecordOperation operation) =>
		rule[LevelField(operation)] is JsonValue value && value.TryGetValue(out int level)
			? (RecordRightLevel)level
			: RecordRightLevel.NotSet;

	// The wire names of the three record levels.
	private static string LevelField(RecordOperation operation) => operation switch {
		RecordOperation.Read => "readRightLevel",
		RecordOperation.Edit => "editRightLevel",
		RecordOperation.Delete => "deleteRightLevel",
		_ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
	};

	// A failure is never reported with an empty message: an empty string would read as "no error" to a caller that
	// checks for null, and as nothing at all to the operator. The platform's text is rendered on one line.
	private static string ServiceMessage(string message, string fallback) =>
		string.IsNullOrWhiteSpace(message) ? fallback : ObjectRightsSupport.DisplayError(message);

	// Every column the service listed, in the order of its first entry, one entry per column UId: an entry that repeats a
	// UId is merged into the first, its rows added. A column entry that is not an object is skipped; a column with no
	// rights list (null or absent) has no rows; an entry whose UId is not a GUID stays on its own, with the UId as the
	// service returned it, and is never merged with another. Rows are in stored position order; which row wins for a user
	// in several roles is not measured for columns, so the order claims nothing more.
	private static List<ColumnRights> ProjectColumnRights(JsonObject node) {
		List<ColumnRights> columns = new();
		Dictionary<Guid, int> indexByUId = new();
		foreach (JsonObject column in (node[ColumnRightsField] as JsonArray)?.OfType<JsonObject>()
				?? Enumerable.Empty<JsonObject>()) {
			Guid? uId = Guid.TryParse(Str(column[ColumnUIdField]), out Guid parsed) ? parsed : null;
			string caption = Str(column["columnCaption"]);
			IEnumerable<ColumnRightRow> rows = ((column["rights"] as JsonArray)?.OfType<JsonObject>()
					?? Enumerable.Empty<JsonObject>())
				.Select(row => {
					(ColumnRightLevel? level, string unreadable) = ColumnLevel(row);
					return new ColumnRightRow(GranteeId(row), Str(row["sysAdminUnit"]?["name"]) ?? "(unknown)",
						Position(row), level, unreadable);
				});
			if (uId is { } known && indexByUId.TryGetValue(known, out int index)) {
				ColumnRights first = columns[index];
				columns[index] = first with {
					ColumnCaption = string.IsNullOrWhiteSpace(first.ColumnCaption) ? caption : first.ColumnCaption,
					Rows = InStoredOrder(first.Rows.Concat(rows))
				};
				continue;
			}
			if (uId is { } added) {
				indexByUId[added] = columns.Count;
			}
			columns.Add(new ColumnRights(uId, caption, InStoredOrder(rows),
				uId is null ? RawValue(column, ColumnUIdField) : null));
		}
		return columns;
	}

	// Lowest position first; a row without a readable position last, in the order the service listed it. Rows with the
	// same position keep the service's order.
	private static List<ColumnRightRow> InStoredOrder(IEnumerable<ColumnRightRow> rows) =>
		rows.OrderBy(row => row.Position is null).ThenBy(row => row.Position ?? 0).ToList();

	// The level of a row: the number the service returned (text that is a number is read as that number). A value that is
	// present but not a number has no level and is kept as returned; only an absent level is "no level". Neither is ever
	// shown as a level the service did not return, and a number outside the lookup is kept as it is.
	private static (ColumnRightLevel? Level, string Unreadable) ColumnLevel(JsonObject row) {
		if (!row.TryGetPropertyValue(RightLevelField, out JsonNode node)) {
			return (null, null);
		}
		if (node is JsonValue value && (value.TryGetValue(out int level)
				|| value.TryGetValue(out string text)
				&& int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out level))) {
			return ((ColumnRightLevel)level, null);
		}
		return (null, RawValue(row, RightLevelField));
	}

	// A field as the service returned it, for a value that could not be read: text as it is, anything else as its JSON
	// (null included); null when the field is absent.
	private static string RawValue(JsonObject node, string name) =>
		!node.TryGetPropertyValue(name, out JsonNode value) ? null
		: value is JsonValue text && text.TryGetValue(out string raw) ? raw
		: value?.ToJsonString() ?? "null";

	// A switch the answer may lack: null when it carries no boolean under that name, so a missing switch is never read
	// as OFF.
	private static bool? OptionalFlag(JsonObject node, string name) =>
		node[name] is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;

	// Every row, in priority order.
	private static List<RoleOperationRights> ProjectRoles(JsonObject node) =>
		ReadOperationRows(node)
			.Select(ProjectRow)
			.OrderBy(role => role.Position)
			.ToList();

	// One row, as the planner and the save see it. The service returns every row with its position; a row without a
	// readable one is placed at its index in the array, only so that it stays visible. The save matches rows with the
	// same projection, so it finds such a row again.
	private static RoleOperationRights ProjectRow(JsonObject row, int index) =>
		new(GranteeId(row), Str(row["sysAdminUnit"]?["name"]) ?? "(unknown)", Position(row) ?? index,
			Flag(row, FieldOf(ObjectOperation.Read)), Flag(row, FieldOf(ObjectOperation.Create)),
			Flag(row, FieldOf(ObjectOperation.Edit)), Flag(row, FieldOf(ObjectOperation.Delete)));

	private static IEnumerable<JsonObject> ReadOperationRows(JsonObject node) =>
		(node[OperationRowsField] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();

	private static int? Position(JsonObject row) =>
		row["position"] is JsonValue value && value.TryGetValue(out int position) ? position : null;

	private static Guid GranteeId(JsonObject row) =>
		Guid.TryParse(Str(row["sysAdminUnit"]?["id"]), out Guid id) ? id : Guid.Empty;

	private static bool Flag(JsonObject node, string name) =>
		node[name] is JsonValue value && value.TryGetValue(out bool flag) && flag;

	// Reads a JSON node as a string, or null if it is absent or not a string value (never throws on a
	// non-string value the platform might return).
	private static string Str(JsonNode node) =>
		node is JsonValue value && value.TryGetValue(out string text) ? text : null;

	// The wire names of the four operation flags.
	private static string FieldOf(ObjectOperation operation) => operation switch {
		ObjectOperation.Read => "canRead",
		ObjectOperation.Create => "canAppend",
		ObjectOperation.Edit => "canEdit",
		ObjectOperation.Delete => "canDelete",
		_ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null)
	};

	// Resolves an entity schema name to its candidate UId(s) via a DataService SelectQuery over SysSchema,
	// filtered to the EntitySchemaManager layer. A granted/extended schema has more than one row (base +
	// replacing layers); heavily layered OOTB objects (Contact, Account) can have many. The query is ORDERED
	// server-side by ExtendParent ascending — false first, i.e. the BASE row — BEFORE the row cap applies:
	// rowCount is applied to an otherwise unordered result, so without the order the base (administrable) row
	// can fall outside the window depending on the data (the same trap ClassicEntitySchemaQuery.ColumnOrderedAsc
	// documents). The server order is kept, so the base row is probed first and the replacing layers — which
	// fault on GetAdministratedObject — are only tried if it does not answer. Deterministic run to run.
	// The candidate UIds of a schema do not change within one command run, and the write path reads the same object
	// again after the save. The client is transient (resolved per command), so the cache never outlives a call.
	private readonly Dictionary<string, IReadOnlyList<Guid>> _schemaUIds = new(StringComparer.Ordinal);

	private IReadOnlyList<Guid> ResolveEntitySchemaUIds(string schemaName, CreatioRequestOptions requestOptions) {
		if (_schemaUIds.TryGetValue(schemaName, out IReadOnlyList<Guid> cached)) {
			return cached;
		}
		IReadOnlyList<Guid> resolved = QueryEntitySchemaUIds(schemaName, requestOptions);
		_schemaUIds[schemaName] = resolved;
		return resolved;
	}

	private IReadOnlyList<Guid> QueryEntitySchemaUIds(string schemaName, CreatioRequestOptions requestOptions) {
		object query = SelectQueryHelper.BuildSelectQuery(
			"SysSchema",
			new[] {
				new SelectQueryHelper.SelectQueryColumnDefinition("ExtendParent", "ExtendParent",
					OrderDirection: 1, OrderPosition: 0),
				new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId")
			},
			new[] {
				new SelectQueryHelper.SelectQueryFilterDefinition("Name", schemaName, SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", "EntitySchemaManager", SelectQueryHelper.TextDataValueType)
			},
			20);

		CreatioRequestOptions sendOptions = requestOptions.ForNextRequest();
		SchemaUIdSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<SchemaUIdSelectResponse>(
			_applicationClient, _urlBuilder, query, sendOptions.TimeOut, sendOptions.MaxAttempts, sendOptions.RetryDelay);

		return response.Rows is null
			? Array.Empty<Guid>()
			: response.Rows.Select(row => row.UId).Where(uId => uId != Guid.Empty).Distinct().ToList();
	}

	private sealed class GetAdministratedObjectNodeResponse
	{
		[JsonPropertyName("success")]
		public bool? Success { get; set; }

		[JsonPropertyName("errorInfo")]
		public ObjectRightsErrorInfo ErrorInfo { get; set; }

		[JsonPropertyName("administratedObject")]
		public JsonObject AdministratedObject { get; set; }
	}

	private sealed class ObjectRightsErrorInfo
	{
		[JsonPropertyName("message")]
		public string Message { get; set; }
	}

	private sealed class SchemaUIdSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto
	{
		[JsonPropertyName("rows")]
		public List<SchemaUIdRow> Rows { get; set; }
	}

	private sealed class SchemaUIdRow
	{
		[JsonPropertyName("UId")]
		public Guid UId { get; set; }
	}

	private sealed class SchemaTitleSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto
	{
		[JsonPropertyName("rows")]
		public List<SchemaTitleRow> Rows { get; set; }
	}

	private sealed class SchemaTitleRow
	{
		[JsonPropertyName("Name")]
		public string Name { get; set; }

		[JsonPropertyName("Caption")]
		public string Caption { get; set; }
	}

	private sealed class GranteeSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto
	{
		[JsonPropertyName("rows")]
		public List<GranteeRow> Rows { get; set; }
	}

	private sealed class GranteeRow
	{
		[JsonPropertyName("Name")]
		public string Name { get; set; }
	}

	private sealed class UnitConnectionSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto
	{
		[JsonPropertyName("rows")]
		public List<UnitConnectionRow> Rows { get; set; }
	}

	private sealed class UnitConnectionRow
	{
		[JsonPropertyName("Id")]
		public Guid Id { get; set; }

		[JsonPropertyName("ConnectionType")]
		public int ConnectionType { get; set; }
	}
}
