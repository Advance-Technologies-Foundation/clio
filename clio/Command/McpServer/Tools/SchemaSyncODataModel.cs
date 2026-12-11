using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clio.Command.EntitySchemaDesigner;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The <c>odata-model</c> member of a <c>sync-schemas</c> reply: whether OData already serves the entities and
/// columns the batch changed (APD-20112). Absent when the batch changed nothing OData exposes.
/// </summary>
public sealed class SchemaSyncODataModel {

	/// <summary>Every changed entity answered an OData read of its new columns.</summary>
	[JsonPropertyName("confirmed")]
	public bool Confirmed { get; init; }

	/// <summary>The entities that were checked.</summary>
	[JsonPropertyName("checked")]
	public IReadOnlyList<string> Checked { get; init; } = [];

	/// <summary>The entities, with their columns, that OData did not serve yet when the check gave up.</summary>
	[JsonPropertyName("not-confirmed")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<SchemaSyncODataEntity>? NotConfirmed { get; init; }

	/// <summary><c>read</c> when the site reported its OData build status, <c>unavailable</c> when it has no
	/// usable status method (8.3.4 answers 404); the OData read decides either way.</summary>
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
/// The OData expectations a tenant still has to confirm, kept across <c>sync-schemas</c> calls in this clio process.
/// </summary>
/// <remarks>
/// A call that answered IN PROGRESS lost its reply, and a call whose check ran out of budget left the model stale.
/// Either way the caller re-submits the batch, whose schema operations then replay as already-satisfied and change
/// nothing - so without this ledger the re-run would have nothing to check and would report plain success while
/// OData is still stale. Entries leave the ledger only when a probe confirms them. It is in-process only: a clio
/// restart forgets it, which costs the re-check, never a false failure.
/// </remarks>
public sealed class SchemaSyncODataLedger {

	/// <summary>The process-wide ledger the MCP server uses.</summary>
	internal static SchemaSyncODataLedger Shared { get; } = new();

	private readonly Dictionary<string, Dictionary<string, List<string>>> _pending =
		new(StringComparer.OrdinalIgnoreCase);
	private readonly object _sync = new();

	/// <summary>Adds an expectation for <paramref name="tenantKey"/>, merging columns of an entity already pending.</summary>
	internal void Add(string tenantKey, ODataModelExpectation expectation) {
		lock (_sync) {
			if (!_pending.TryGetValue(tenantKey, out Dictionary<string, List<string>>? entities)) {
				entities = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
				_pending[tenantKey] = entities;
			}
			if (!entities.TryGetValue(expectation.EntityName, out List<string>? columns)) {
				columns = [];
				entities[expectation.EntityName] = columns;
			}
			// Kept in the order the caller named them, so the warning lists them the way the batch did.
			columns.AddRange(expectation.Properties.Where(property =>
				!columns.Contains(property, StringComparer.OrdinalIgnoreCase)));
		}
	}

	/// <summary>The expectations still pending for <paramref name="tenantKey"/>.</summary>
	internal IReadOnlyList<ODataModelExpectation> Pending(string tenantKey) {
		lock (_sync) {
			return _pending.TryGetValue(tenantKey, out Dictionary<string, List<string>>? entities)
				? [.. entities.Select(pair => new ODataModelExpectation(pair.Key, [.. pair.Value]))]
				: [];
		}
	}

	/// <summary>Replaces the pending set of <paramref name="tenantKey"/> with what a check left unconfirmed.</summary>
	internal void Replace(string tenantKey, IReadOnlyList<ODataModelExpectation> stillPending) {
		lock (_sync) {
			_pending.Remove(tenantKey);
		}
		foreach (ODataModelExpectation expectation in stillPending) {
			Add(tenantKey, expectation);
		}
	}
}

/// <summary>
/// Turns the schema changes of one <c>sync-schemas</c> operation into the OData properties a read must be able to
/// select, and words the result of the check.
/// </summary>
internal static partial class SchemaSyncODataExpectations {

	/// <summary>
	/// The OData property name of a column, or <see langword="null"/> when it cannot be probed: a lookup is
	/// selected by its foreign key <c>&lt;Name&gt;Id</c>, and a binary column is left out because selecting one fails
	/// on a fresh model as well.
	/// </summary>
	/// <param name="columnName">The column code.</param>
	/// <param name="typeName">The column type as the caller or the server named it; may be null.</param>
	internal static string? ToODataProperty(string? columnName, string? typeName) {
		if (string.IsNullOrWhiteSpace(columnName) || !IdentifierPattern().IsMatch(columnName.Trim())) {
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
	/// The OData property an add, rename or retype makes selectable, or <see langword="null"/> for a remove (nothing
	/// new to select) or a change OData does not see.
	/// </summary>
	/// <param name="operation">The applied column operation.</param>
	/// <param name="existingType">The column's type before the change, used when the operation names none.</param>
	internal static string? ToODataProperty(UpdateEntitySchemaOperationArgs operation, string? existingType) {
		if (!ChangesContract(operation)
			|| string.Equals(operation.Action?.Trim(), "remove", StringComparison.OrdinalIgnoreCase)) {
			return null;
		}
		string? name = !string.IsNullOrWhiteSpace(operation.NewName) ? operation.NewName : operation.ResolveColumnName();
		return ToODataProperty(name, operation.ResolveType() ?? existingType);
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
	internal static string BuildNotConfirmedWarning(ODataModelExpectation expectation, ODataModelFreshness freshness) {
		string columns = string.Join(", ", expectation.Properties);
		string reRequested = freshness.RebuildReRequested ? ", requested one more OData rebuild," : string.Empty;
		return $"the OData model of {expectation.EntityName} is not confirmed; OData reads of the new columns may fail "
			+ $"until it is rebuilt (columns: {columns}). clio waited "
			+ $"{Math.Round(freshness.Waited.TotalSeconds).ToString("0", CultureInfo.InvariantCulture)} s{reRequested} "
			+ $"and an OData read selecting those columns still failed. The schema change itself is saved and published. "
			+ "To rebuild: submit this sync-schemas batch again in a minute (its schema operations replay as "
			+ "already-satisfied, it checks the OData model again and requests one more OData rebuild while the model "
			+ "is stale), or, with the user's OK, run compile-creatio (a full configuration build).";
	}

	/// <summary>Builds the <c>odata-model</c> member from a finished check.</summary>
	internal static SchemaSyncODataModel ToModel(IReadOnlyList<ODataModelExpectation> checkedExpectations,
		ODataModelFreshness freshness) =>
		new() {
			Confirmed = freshness.Confirmed,
			Checked = [.. checkedExpectations.Select(e => e.EntityName)],
			NotConfirmed = freshness.Confirmed
				? null
				: [.. freshness.NotConfirmed.Select(e => new SchemaSyncODataEntity(e.EntityName, e.Properties))],
			BuildStatus = freshness.BuildStatusReadable ? "read" : "unavailable",
			RebuildReRequested = freshness.RebuildReRequested,
			WaitedSeconds = (int)Math.Round(freshness.Waited.TotalSeconds)
		};

	[GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,127}\z", RegexOptions.CultureInvariant)]
	private static partial Regex IdentifierPattern();
}
