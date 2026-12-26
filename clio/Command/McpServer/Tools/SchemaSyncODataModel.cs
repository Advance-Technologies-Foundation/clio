using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Command.EntitySchemaDesigner;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The <c>odata-model</c> member of a <c>sync-schemas</c> reply: whether OData serves the entities and columns the
/// batch's operations name (APD-20112). Absent when the batch names nothing OData exposes.
/// </summary>
public sealed class SchemaSyncODataModel {

	/// <summary>Every checked entity answered an OData read of its columns, and no column is left unverified.</summary>
	[JsonPropertyName("confirmed")]
	public bool Confirmed { get; init; }

	/// <summary>The entities that were checked.</summary>
	[JsonPropertyName("checked")]
	public IReadOnlyList<string> Checked { get; init; } = [];

	/// <summary>The entities, with their columns, that OData did not serve yet when the check gave up, or that
	/// an error on clio's side left unchecked (the warning then names it).</summary>
	[JsonPropertyName("not-confirmed")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<SchemaSyncODataEntity>? NotConfirmed { get; init; }

	/// <summary>The entities, with their columns, whose OData read could not run (refused, no answer, not
	/// OData): an access or connection problem, not a stale model.</summary>
	[JsonPropertyName("unreachable")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<SchemaSyncODataEntity>? Unreachable { get; init; }

	/// <summary>Same-name type or reference changes: an OData read selects the column on the old model too, so it
	/// cannot confirm them.</summary>
	[JsonPropertyName("unverified")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<SchemaSyncODataEntity>? Unverified { get; init; }

	/// <summary><c>read</c> when the site reported its OData build status, <c>unavailable</c> when it has no
	/// usable status method (8.3.4 answers 404), <c>not-read</c> when the check did not ask (one probe round, or
	/// nothing to probe) or an error on clio's side stopped it; the OData read decides either way.</summary>
	[JsonPropertyName("build-status")]
	public string BuildStatus { get; init; } = string.Empty;

	/// <summary>Whether one more OData rebuild was requested while the model stayed stale.</summary>
	[JsonPropertyName("rebuild-re-requested")]
	public bool RebuildReRequested { get; init; }

	/// <summary>Seconds the check took.</summary>
	[JsonPropertyName("waited-seconds")]
	public int WaitedSeconds { get; init; }
}

/// <summary>One entity whose OData model is not confirmed, with the OData property names it did not serve.</summary>
/// <param name="Entity">The entity set name.</param>
/// <param name="Columns">The OData property names (a lookup as <c>&lt;Name&gt;Id</c>).</param>
public sealed record SchemaSyncODataEntity(
	[property: JsonPropertyName("entity")] string Entity,
	[property: JsonPropertyName("columns")] IReadOnlyList<string> Columns);

/// <summary>
/// What one <c>sync-schemas</c> operation tells the OData check: the columns it names, in order, and whether it
/// changed the OData model on this call. Derived from the operation itself, so a re-submitted batch whose
/// operations replay as already-satisfied checks the same columns.
/// </summary>
/// <param name="Entity">The entity schema name.</param>
/// <param name="ChangedModel">Whether this call changed what OData exposes (created, reconciled, or an applied
/// add, remove, rename or retype); only then may the check wait for the rebuild.</param>
/// <param name="Columns">The column steps, applied in order.</param>
internal sealed record SchemaSyncODataChange(string Entity, bool ChangedModel, IReadOnlyList<SchemaSyncODataColumnStep> Columns);

/// <summary>What one column step means for the OData check.</summary>
internal enum SchemaSyncODataColumnKind {
	/// <summary>The column must be selectable as <see cref="SchemaSyncODataColumnStep.Property"/>.</summary>
	Present,

	/// <summary>The column was renamed to <see cref="SchemaSyncODataColumnStep.NewColumn"/>.</summary>
	Renamed,

	/// <summary>The column is gone.</summary>
	Removed,

	/// <summary>A same-name type or reference change, which an OData read cannot confirm.</summary>
	Unverified
}

/// <summary>One column step of a <see cref="SchemaSyncODataChange"/>.</summary>
/// <param name="Kind">What the step means.</param>
/// <param name="Column">The column code the step names.</param>
/// <param name="Property">The OData property to select (a lookup as <c>&lt;Name&gt;Id</c>); null when it cannot be
/// probed (binary) or nothing is selected.</param>
/// <param name="NewColumn">The new column code of a rename.</param>
internal sealed record SchemaSyncODataColumnStep(SchemaSyncODataColumnKind Kind, string Column, string? Property = null,
	string? NewColumn = null);

/// <summary>
/// Folds the <see cref="SchemaSyncODataChange"/> of a batch's successful operations, in order, into what the OData
/// check probes: a later rename replaces the earlier name, a later remove drops it.
/// </summary>
internal sealed class SchemaSyncODataBatch {

	private readonly List<string> _entities = [];
	private readonly Dictionary<string, List<(string Column, string? Property)>> _present =
		new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, List<string>> _unverified = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Whether an operation of this call changed the OData model.</summary>
	public bool ChangedModel { get; private set; }

	/// <summary>Adds one operation's change.</summary>
	public void Add(SchemaSyncODataChange change) {
		string entity = change.Entity.Trim();
		if (!ODataModelFreshnessCheck.IsIdentifier(entity)) {
			// Never put an unvalidated name into the probe URL; such an entity is not checked.
			return;
		}
		ChangedModel |= change.ChangedModel;
		if (!_present.TryGetValue(entity, out List<(string Column, string? Property)>? present)) {
			present = [];
			_present[entity] = present;
			_unverified[entity] = [];
			_entities.Add(entity);
		}
		List<string> unverified = _unverified[entity];
		foreach (SchemaSyncODataColumnStep step in change.Columns) {
			int index = present.FindIndex(item => string.Equals(item.Column, step.Column, StringComparison.OrdinalIgnoreCase));
			switch (step.Kind) {
				case SchemaSyncODataColumnKind.Present when index < 0:
					present.Add((step.Column, step.Property));
					break;
				case SchemaSyncODataColumnKind.Renamed:
					unverified.RemoveAll(name => string.Equals(name, step.Column, StringComparison.OrdinalIgnoreCase));
					if (index >= 0) {
						present.RemoveAt(index);
					}
					present.Add((step.NewColumn ?? step.Column, step.Property));
					break;
				case SchemaSyncODataColumnKind.Removed:
					unverified.RemoveAll(name => string.Equals(name, step.Column, StringComparison.OrdinalIgnoreCase));
					if (index >= 0) {
						present.RemoveAt(index);
					}
					break;
				case SchemaSyncODataColumnKind.Unverified
					when !unverified.Contains(step.Column, StringComparer.OrdinalIgnoreCase):
					unverified.Add(step.Column);
					break;
			}
		}
	}

	/// <summary>The probes: per entity, the OData properties of its present columns, in the order named.</summary>
	public IReadOnlyList<ODataModelExpectation> BuildExpectations() =>
		[.. _entities
			.Where(entity => _present[entity].Count > 0)
			.Select(entity => new ODataModelExpectation(entity,
				[.. _present[entity].Select(item => item.Property).OfType<string>()
					.Where(property => !string.Equals(property, "Id", StringComparison.OrdinalIgnoreCase))
					.Distinct(StringComparer.OrdinalIgnoreCase)]))];

	/// <summary>The same-name type or reference changes, per entity.</summary>
	public IReadOnlyList<SchemaSyncODataEntity> BuildUnverified() =>
		[.. _entities.Where(entity => _unverified[entity].Count > 0)
			.Select(entity => new SchemaSyncODataEntity(entity, [.. _unverified[entity]]))];
}

/// <summary>
/// Turns the schema changes of one <c>sync-schemas</c> operation into the OData properties a read must be able to
/// select, and words the result of the check.
/// </summary>
internal static class SchemaSyncODataExpectations {

	/// <summary>
	/// The OData property name of a column, or <see langword="null"/> when it cannot be probed: a lookup is
	/// selected by its foreign key <c>&lt;Name&gt;Id</c>, and a binary column is left out because selecting one fails
	/// on a fresh model as well.
	/// </summary>
	/// <param name="columnName">The column code.</param>
	/// <param name="typeName">The column type as the caller or the server named it; may be null.</param>
	internal static string? ToODataProperty(string? columnName, string? typeName) {
		if (string.IsNullOrWhiteSpace(columnName) || !IsIdentifier(columnName.Trim())) {
			return null;
		}
		string name = columnName.Trim();
		if (EntitySchemaDesignerSupport.TryResolveDataValueType(typeName, out int dataValueType)) {
			if (EntitySchemaDesignerSupport.IsBinaryLikeDataValueType(dataValueType)) {
				return null;
			}
			if (EntitySchemaDesignerSupport.IsLookupTypeName(typeName)
				|| EntitySchemaDesignerSupport.IsImageLookupDataValueType(dataValueType)) {
				return $"{name}Id";
			}
		}
		return name;
	}

	/// <summary>
	/// What a requested update-entity column operation means for the OData check, or <see langword="null"/> for a
	/// change OData does not see (a caption, a default, required). An add or a rename names the column OData must
	/// serve; a remove drops it; a same-name type or reference change cannot be confirmed by an OData read.
	/// </summary>
	/// <param name="operation">The requested column operation.</param>
	/// <param name="existingType">The column's type on the server, used when the operation names none.</param>
	internal static SchemaSyncODataColumnStep? ToColumnStep(UpdateEntitySchemaOperationArgs operation,
		string? existingType) {
		string? column = operation.ResolveColumnName()?.Trim();
		if (string.IsNullOrEmpty(column) || !ChangesContract(operation)) {
			return null;
		}
		string action = operation.Action?.Trim() ?? string.Empty;
		string? type = operation.ResolveType() ?? existingType;
		if (action.Equals("remove", StringComparison.OrdinalIgnoreCase)) {
			return new SchemaSyncODataColumnStep(SchemaSyncODataColumnKind.Removed, column);
		}
		if (action.Equals("add", StringComparison.OrdinalIgnoreCase)) {
			return new SchemaSyncODataColumnStep(SchemaSyncODataColumnKind.Present, column, ToODataProperty(column, type));
		}
		string? newName = operation.NewName?.Trim();
		if (!string.IsNullOrEmpty(newName) && !string.Equals(newName, column, StringComparison.OrdinalIgnoreCase)) {
			// The new name is served only by a model rebuilt after the change, type change included.
			return new SchemaSyncODataColumnStep(SchemaSyncODataColumnKind.Renamed, column,
				ToODataProperty(newName, type), newName);
		}
		return new SchemaSyncODataColumnStep(SchemaSyncODataColumnKind.Unverified, column);
	}

	/// <summary>
	/// The change of a create-lookup/create-entity that succeeded: the entity must answer with Id and every
	/// requested column; the inherited lookups a reconcile redirected cannot be confirmed by a read.
	/// </summary>
	/// <param name="entity">The schema name.</param>
	/// <param name="changedModel">Whether this call created or reconciled the schema.</param>
	/// <param name="columns">The requested columns as (name, type).</param>
	/// <param name="redirected">The inherited lookups a reconcile redirected.</param>
	internal static SchemaSyncODataChange ForCreate(string entity, bool changedModel,
		IEnumerable<(string? Name, string? Type)> columns, IEnumerable<string> redirected) {
		List<SchemaSyncODataColumnStep> steps = [new(SchemaSyncODataColumnKind.Present, "Id", "Id")];
		foreach ((string? name, string? type) in columns) {
			if (!string.IsNullOrWhiteSpace(name)) {
				steps.Add(new SchemaSyncODataColumnStep(SchemaSyncODataColumnKind.Present, name.Trim(),
					ToODataProperty(name, type)));
			}
		}
		steps.AddRange(redirected.Select(name => new SchemaSyncODataColumnStep(SchemaSyncODataColumnKind.Unverified, name)));
		return new SchemaSyncODataChange(entity, changedModel, steps);
	}

	/// <summary>
	/// Whether a column operation changes the OData contract; mirrors
	/// <c>RemoteEntitySchemaColumnManager.ResolveODataContractImpact</c>, which decides whether the rebuild is requested.
	/// </summary>
	internal static bool ChangesContract(UpdateEntitySchemaOperationArgs operation) {
		string action = operation.Action?.Trim() ?? string.Empty;
		if (action.Equals("add", StringComparison.OrdinalIgnoreCase)
			|| action.Equals("remove", StringComparison.OrdinalIgnoreCase)) {
			return true;
		}
		return !string.IsNullOrWhiteSpace(operation.NewName)
			|| !string.IsNullOrWhiteSpace(operation.ResolveType())
			|| !string.IsNullOrWhiteSpace(operation.ReferenceSchemaName);
	}

	/// <summary>The top-level warning for one entity OData did not confirm (APD-20112 AC-3).</summary>
	/// <param name="expectation">The entity and columns that were not confirmed.</param>
	/// <param name="freshness">What the check found.</param>
	/// <param name="journaled">Whether the batch journal keeps the run, so that the same batch sent again answers its
	/// stored result instead of applying the batch; without it a re-submit runs the batch again, and seed-data rows
	/// that have neither a Name nor an Id are inserted again.</param>
	internal static string BuildNotConfirmedWarning(ODataModelExpectation expectation, ODataModelFreshness freshness,
		bool journaled) {
		string columns = string.Join(", ", expectation.Properties);
		string waited = Math.Round(freshness.Waited.TotalSeconds).ToString("0", CultureInfo.InvariantCulture);
		string reRequested = freshness.RebuildReRequested ? " and requested one more OData rebuild" : string.Empty;
		string what;
		if (freshness.Fault is not null) {
			what = $"The check stopped on an error on clio's side ({freshness.Fault.TrimEnd('.')}), not on an answer from "
				+ "the site, so clio does not know whether OData serves those columns.";
		} else if (freshness.Mode == ODataModelCheckMode.SingleRound) {
			what = $"This call changed nothing OData sees, so clio read OData once, without waiting{reRequested}; the "
				+ "read selecting those columns still failed.";
		} else if (freshness.Probed) {
			what = $"clio waited {waited} s{reRequested}, and an OData read selecting those columns still failed.";
		} else {
			what = $"clio waited {waited} s{reRequested}; the site reported an OData build running the whole time, so "
				+ "no OData read was tried.";
		}
		return $"the OData model of {expectation.EntityName} is not confirmed; OData reads of the new columns may fail "
			+ $"until it is rebuilt (columns: {columns}). {what} The schema change itself is saved and published. "
			+ (journaled
				? "To rebuild: submit this sync-schemas batch again in a minute, unchanged and without run-again (its "
					+ "schema operations are not applied again; it reads OData once and requests one more OData rebuild "
					+ "while the model is stale), "
				: "To rebuild: submit this sync-schemas batch again in a minute (its schema operations replay as "
					+ "already-satisfied; it reads OData once and requests one more OData rebuild while the model is "
					+ "stale; leave out seed-data rows that have neither a Name nor an Id, which would be inserted "
					+ "again), ")
			+ "or, with the user's OK, run compile-creatio (a full configuration build).";
	}

	/// <summary>The top-level warning for one entity whose OData read could not run.</summary>
	internal static string BuildUnreachableWarning(ODataModelExpectation expectation) =>
		$"the OData model of {expectation.EntityName} could not be checked (columns: "
		+ $"{string.Join(", ", expectation.Properties)}): the OData read was refused, got no answer or was not "
		+ "answered by OData. That is an access or connection problem, not a stale model, so clio did not wait for "
		+ "it. The schema change itself is saved and published. Check the environment's URL and credentials, for "
		+ $"example with odata-read on {expectation.EntityName}.";

	/// <summary>Builds the <c>odata-model</c> member from a finished check.</summary>
	/// <param name="checkedExpectations">What the check read.</param>
	/// <param name="freshness">What the check found.</param>
	/// <param name="unverified">The same-name changes a read cannot confirm.</param>
	/// <param name="checkedEntities">The entities the reply names as checked; by default those of
	/// <paramref name="checkedExpectations"/>. A stored result read again keeps the entities its batch checked.</param>
	internal static SchemaSyncODataModel ToModel(IReadOnlyList<ODataModelExpectation> checkedExpectations,
		ODataModelFreshness freshness, IReadOnlyList<SchemaSyncODataEntity> unverified,
		IReadOnlyList<string>? checkedEntities = null) =>
		new() {
			Confirmed = freshness.Confirmed && unverified.Count == 0,
			Checked = checkedEntities ?? [.. checkedExpectations.Select(e => e.EntityName)],
			NotConfirmed = freshness.NotConfirmed.Count == 0
				? null
				: [.. freshness.NotConfirmed.Select(e => new SchemaSyncODataEntity(e.EntityName, e.Properties))],
			Unreachable = freshness.Unreachable.Count == 0
				? null
				: [.. freshness.Unreachable.Select(e => new SchemaSyncODataEntity(e.EntityName, e.Properties))],
			Unverified = unverified.Count == 0 ? null : unverified,
			BuildStatus = freshness.BuildStatusReadable switch {
				true => "read",
				false => "unavailable",
				null => "not-read"
			},
			RebuildReRequested = freshness.RebuildReRequested,
			WaitedSeconds = (int)Math.Round(freshness.Waited.TotalSeconds)
		};

	/// <summary>
	/// What a stored <c>sync-schemas</c> result asks to read again when the same batch is sent again (APD-20112): the
	/// entities, with their columns, that its check did not confirm or could not run. A stored result is answered
	/// instead of running the batch, so without this read the warning's own recovery - submit the batch again - would
	/// answer the same stale warning forever. The names are validated again, because the record is read back from a
	/// file: when any entry is missing or names something that is not an identifier, nothing is read and the stored
	/// result is answered as it is, so a read of the valid part can never report the whole model as confirmed.
	/// </summary>
	/// <param name="stored">The stored result's <c>odata-model</c>; may be null.</param>
	/// <returns>The expectations to read again; empty when the stored check confirmed everything it could, or when
	/// the record cannot be trusted.</returns>
	internal static IReadOnlyList<ODataModelExpectation> ToRecheck(SchemaSyncODataModel? stored) {
		if (stored is null) {
			return [];
		}
		List<SchemaSyncODataEntity?> open = [.. stored.NotConfirmed ?? [], .. stored.Unreachable ?? []];
		return open.TrueForAll(IsTrustedEntry)
			? [.. open.Select(entity => new ODataModelExpectation(entity.Entity, entity.Columns))]
			: [];
	}

	// An entry read back from the journal file: present, with an identifier for its entity and for every column.
	private static bool IsTrustedEntry(SchemaSyncODataEntity? entity) {
		IReadOnlyList<string>? columns = entity?.Columns;
		return entity is not null && IsIdentifier(entity.Entity) && columns is not null && columns.All(IsIdentifier);
	}

	private static bool IsIdentifier(string name) => ODataModelFreshnessCheck.IsIdentifier(name);
}
