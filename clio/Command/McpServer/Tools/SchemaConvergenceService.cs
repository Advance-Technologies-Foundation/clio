using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Discriminates how a <c>sync-schemas</c> create operation must converge against the current
/// server state of the target schema.
/// </summary>
public enum SchemaConvergenceOutcome {
	/// <summary>The schema is absent and must be created.</summary>
	Create,

	/// <summary>The schema already exists in the target package and must be converged: the missing columns are added, and an inherited lookup whose requested override reference differs from the stored one is redirected.</summary>
	Reconcile,

	/// <summary>The schema already exists in the target package and matches the requested shape; no mutation is required.</summary>
	AlreadySatisfied,

	/// <summary>The requested schema durably collides with an existing schema (different package, or an incompatible parent/kind in the target package), or names an existing column with another type.</summary>
	Collision
}

/// <summary>
/// The target schema a <c>sync-schemas</c> create operation intends to converge to. Data-only carrier.
/// </summary>
/// <param name="EnvironmentName">The environment the operation resolves under.</param>
/// <param name="PackageName">The target package the caller intends to own the schema.</param>
/// <param name="SchemaName">The requested schema name.</param>
/// <param name="RequestedParentSchemaName">The requested parent schema (e.g. <c>BaseLookup</c> for a lookup); may be <see langword="null"/>.</param>
/// <param name="IsLookup">Whether the operation is a <c>create-lookup</c>.</param>
/// <param name="ExtendParent">Whether the operation creates a REPLACEMENT schema (a same-name schema in the target package that shadows a same-name base schema in a lower package).</param>
/// <param name="RequestedColumns">The columns requested for the schema.</param>
/// <param name="IsDBView">Optional requested database-view kind; omission does not constrain existing metadata.</param>
/// <param name="RequestedTitleLocalizations">The requested schema title by culture; a create never renames an existing schema, so a value that differs from the stored one in the same culture is a collision.</param>
public sealed record SchemaConvergenceTarget(
	string EnvironmentName,
	string PackageName,
	string SchemaName,
	string? RequestedParentSchemaName,
	bool IsLookup,
	bool ExtendParent,
	IReadOnlyList<CreateEntitySchemaColumnArgs> RequestedColumns,
	bool? IsDBView = null,
	IReadOnlyDictionary<string, string>? RequestedTitleLocalizations = null);

/// <summary>
/// The convergence plan computed from the current server state of a target schema. Data-only carrier.
/// </summary>
/// <param name="Outcome">How the operation must converge.</param>
/// <param name="ColumnsToAdd">The requested columns that are absent on the server and must be added (empty unless <see cref="SchemaConvergenceOutcome.Reconcile"/>).</param>
/// <param name="ColumnsToModify">The redirects of inherited lookups the request overrides; the reconcile write path applies them (via <c>UpdateEntitySchemaCommand</c>) alongside <see cref="ColumnsToAdd"/>. An existing column of another type is never among them: it is a collision.</param>
/// <param name="CollisionPackageName">The owning package of the colliding schema; set only when <see cref="Outcome"/> is <see cref="SchemaConvergenceOutcome.Collision"/>, and null when only columns collide.</param>
/// <param name="Error">A user-friendly <c>Error: {message}</c> string; set only when <see cref="Outcome"/> is <see cref="SchemaConvergenceOutcome.Collision"/>.</param>
/// <param name="Warning">Set when the title could not be compared, so the caller learns that a new title may not have been applied.</param>
public sealed record SchemaConvergencePlan(
	SchemaConvergenceOutcome Outcome,
	IReadOnlyList<CreateEntitySchemaColumnArgs> ColumnsToAdd,
	IReadOnlyList<UpdateEntitySchemaOperationArgs> ColumnsToModify,
	string? CollisionPackageName,
	string? Error,
	string? Warning = null);

/// <summary>
/// Reads the current server state of a target schema and computes the convergence delta for a
/// <c>sync-schemas</c> create operation (create-if-absent, add-missing-columns, or fail on a durable
/// collision). All reads go through the existing environment-scoped commands server-side, so no new
/// backend endpoint and no extra MCP round-trip are introduced.
/// </summary>
public interface ISchemaConvergenceService {
	/// <summary>
	/// Classifies the target schema against its current server state and returns the convergence plan.
	/// </summary>
	/// <param name="target">The schema the caller intends to converge to.</param>
	/// <returns>A plan describing whether to create, reconcile, no-op, or fail on a durable collision.</returns>
	SchemaConvergencePlan Classify(SchemaConvergenceTarget target);

	/// <summary>
	/// Reads the current column set of a schema keyed by column name (case-insensitive) for the per-column
	/// reconcile of an <c>update-entity</c> operation. This is the merged view of all packages;
	/// <see cref="ReadPackageColumns"/> follows only when a File or Binary column is compared. It never reads existence/package and never issues a mutation. Returns an empty
	/// map when the schema has no columns.
	/// </summary>
	/// <param name="environmentName">The environment the read resolves under.</param>
	/// <param name="schemaName">The schema whose columns are read.</param>
	/// <returns>The existing columns keyed by name (case-insensitive).</returns>
	IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> ReadColumns(string environmentName, string schemaName);

	/// <summary>
	/// Reads the columns of a schema as one package holds them, inherited ones included. Unlike
	/// <see cref="ReadColumns"/> it tells a File column from a Binary one.
	/// </summary>
	/// <param name="environmentName">The environment the read resolves under.</param>
	/// <param name="packageName">The package that holds the schema.</param>
	/// <param name="schemaName">The schema whose columns are read.</param>
	/// <returns>The columns keyed by name (case-insensitive).</returns>
	IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> ReadPackageColumns(string environmentName,
		string packageName, string schemaName);
}

/// <summary>
/// Default <see cref="ISchemaConvergenceService"/> implementation. Existence, owning package, and parent
/// are read globally via <see cref="FindEntitySchemaCommand"/> (the only surface that can see a
/// cross-package collision); column detail is read via <see cref="GetEntitySchemaPropertiesCommand"/>
/// in the merged/effective view so a column present in any package layer is not treated as absent.
/// </summary>
public sealed class SchemaConvergenceService(IToolCommandResolver commandResolver) : ISchemaConvergenceService {

	/// <inheritdoc/>
	public SchemaConvergencePlan Classify(SchemaConvergenceTarget target) {
		ArgumentNullException.ThrowIfNull(target);
		IReadOnlyList<CreateEntitySchemaColumnArgs> requestedColumns = target.RequestedColumns ?? [];

		EntitySchemaSearchResult? existing = FindExistingSchema(target);
		if (existing is null) {
			// Absent → create. The create command applies the requested columns inline, so the plan
			// carries no add/modify delta.
			return new SchemaConvergencePlan(SchemaConvergenceOutcome.Create, [], [], null, null);
		}

		// Compare the CALLER-SUPPLIED package trimmed so a stray leading/trailing space in the requested
		// package does not spuriously mismatch the (untrimmed) server value and manufacture a cross-package
		// collision. Only the comparison is normalized; the real server value is preserved for CollisionPackageName/error text.
		bool inTargetPackage = string.Equals(existing.PackageName, target.PackageName?.Trim(), StringComparison.OrdinalIgnoreCase);
		if (!inTargetPackage) {
			// A REPLACEMENT schema (extend-parent) is by definition a same-name schema created in the
			// target package that shadows a same-name base schema in a LOWER package. On the first run the
			// replacement does not yet exist in the target package, so the only match is the base row in a
			// different package — that is the schema to replace (create), NOT a durable collision. When
			// extend-parent is false, a same-name schema in another package IS the masked-collision hole.
			if (target.ExtendParent) {
				return new SchemaConvergencePlan(SchemaConvergenceOutcome.Create, [], [], null, null);
			}
			string message =
				$"Error: schema '{target.SchemaName}' already exists in package '{existing.PackageName}'. "
				+ "Reuse the existing schema by referencing it without creation, or delete the stale version before recreating.";
			return new SchemaConvergencePlan(SchemaConvergenceOutcome.Collision, [], [], existing.PackageName, message);
		}

		string? propertyConflict = DescribePropertyConflict(target, out string? titleWarning);
		if (propertyConflict is not null) {
			return new SchemaConvergencePlan(SchemaConvergenceOutcome.Collision, [], [], existing.PackageName, propertyConflict);
		}
		if (target.ExtendParent && !string.Equals(existing.ParentSchemaName, target.SchemaName, StringComparison.OrdinalIgnoreCase)) {
			return new SchemaConvergencePlan(SchemaConvergenceOutcome.Collision, [], [], existing.PackageName,
				$"Error: schema '{target.SchemaName}' already exists in package '{existing.PackageName}' but is not a same-name replacement. "
				+ "Choose a different target package to create the replacement.");
		}

		// Same package: a mismatched immediate parent means the caller asked for a different kind of
		// schema than what already exists (e.g. a BaseEntity-derived entity vs. the requested BaseLookup).
		// Fail explicitly instead of reconciling lookup columns onto the wrong-kind schema. A replacement
		// (extend-parent) legitimately derives from the same-name base schema, so the parent gate does not
		// apply to it — the existing target-package row is the caller's replacement to reconcile.
		if (!target.ExtendParent && HasIncompatibleParent(target.RequestedParentSchemaName, existing.ParentSchemaName)) {
			string message =
				$"Error: schema '{target.SchemaName}' already exists in package '{existing.PackageName}' with parent "
				+ $"'{existing.ParentSchemaName}', which is incompatible with the requested parent '{target.RequestedParentSchemaName}'. "
				+ "Delete the stale schema before recreating, or target a different schema name.";
			return new SchemaConvergencePlan(SchemaConvergenceOutcome.Collision, [], [], existing.PackageName, message);
		}

		return PlanColumns(target, existing, requestedColumns) with { Warning = titleWarning };
	}

	/// <summary>Returns the error for a title or is-db-view value that differs from the existing schema, or null.</summary>
	private string? DescribePropertyConflict(SchemaConvergenceTarget target, out string? titleWarning) {
		titleWarning = null;
		// A replacement layer may hold a title the site copied from its parent, so only a plain create is compared.
		bool comparesTitle = !target.ExtendParent && target.RequestedTitleLocalizations is { Count: > 0 };
		if (!target.IsDBView.HasValue && !comparesTitle) {
			return null;
		}
		GetEntitySchemaPropertiesOptions options = new() {
			Environment = target.EnvironmentName,
			Package = target.PackageName,
			SchemaName = target.SchemaName
		};
		EntitySchemaPropertiesInfo? properties = ReadPackageProperties(options, mustRead: target.IsDBView.HasValue,
			out titleWarning);
		if (properties is null) {
			return null;
		}
		string? titleError = comparesTitle
			? DescribeTitleChange(target.SchemaName, target.RequestedTitleLocalizations, properties.TitleLocalizations)
			: null;
		if (titleError is not null) {
			return titleError;
		}
		return target.IsDBView.HasValue && properties.DbView != target.IsDBView.Value
			? $"Error: schema '{target.SchemaName}' has a different is-db-view value. "
				+ "Use set-entity-schema-properties to explicitly change its storage kind."
			: null;
	}

	private EntitySchemaSearchResult? FindExistingSchema(SchemaConvergenceTarget target) {
		FindEntitySchemaOptions findOptions = new() {
			Environment = target.EnvironmentName,
			SchemaName = target.SchemaName
		};
		FindEntitySchemaCommand findCommand = commandResolver.Resolve<FindEntitySchemaCommand>(findOptions);
		IReadOnlyList<EntitySchemaSearchResult> results = findCommand.FindSchemas(findOptions);
		// Prefer the row in the target package: if the caller's schema already exists in the target
		// package, that IS the caller's schema (reconcile), even if a same-named schema also exists
		// elsewhere. Only when no row lives in the target package is a match a cross-package collision.
		// Trim the CALLER-SUPPLIED package for the comparison only (server rows keep their real value) so a
		// requested package with stray whitespace still matches its target-package row instead of falling
		// through to a different-package row.
		string? targetPackage = target.PackageName?.Trim();
		return results.FirstOrDefault(result =>
				string.Equals(result.PackageName, targetPackage, StringComparison.OrdinalIgnoreCase))
			// FindSchemas has no ORDER BY, so with the schema present in SEVERAL non-target packages the
			// fallback row (and therefore the package named in the collision error) would be arbitrary and could
			// differ between two identical calls. Classification is unaffected — any non-target row is the same
			// cross-package collision — but the reported package must be stable, so order by package name.
			?? results.OrderBy(result => result.PackageName, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
	}

	// The title check alone must not turn a replay that used to succeed into a failure, so a read made only for it
	// is skipped with a warning when it fails; the is-db-view check still needs it. A transient network fault is
	// rethrown: the tool retries the whole classify, and the next read can still catch the title change.
	private EntitySchemaPropertiesInfo? ReadPackageProperties(GetEntitySchemaPropertiesOptions options, bool mustRead,
		out string? titleWarning) {
		titleWarning = null;
		try {
			return commandResolver.Resolve<GetEntitySchemaPropertiesCommand>(options).GetSchemaProperties(options);
		} catch (Exception ex) when (!mustRead && !McpExceptionPolicy.IsUnrecoverable(ex)
			&& !TransientNetworkFailureClassifier.IsTransient(ex)) {
			titleWarning = $"The stored title of the existing schema '{options.SchemaName}' could not be read "
				+ $"({ex.Message}), so it was not compared with the requested title. A create never renames an existing "
				+ "schema: check the title with get-entity-schema-properties and rename it with set-entity-schema-properties.";
			return null;
		}
	}

	// APD-21115: a create of an existing schema converges its columns only and never applies the title, so a title
	// that differs from the stored one would be dropped while the call reports success. Only en-US is compared: every
	// create carries it, and the site never fills it from the parent schema, while another culture can hold a title
	// it copied from the parent (see InheritedSchemaTitle), which would read as a rename nobody asked for.
	private static string? DescribeTitleChange(string schemaName, IReadOnlyDictionary<string, string> requested,
		IReadOnlyDictionary<string, string>? stored) {
		if (stored is null || stored.Count == 0) {
			return null;
		}
		List<string> changes = [];
		foreach ((string culture, string value) in requested) {
			if (!string.Equals(culture.Trim(), EntitySchemaDesignerSupport.DefaultCultureName, StringComparison.OrdinalIgnoreCase)
				|| string.IsNullOrWhiteSpace(value) || !stored.TryGetValue(culture.Trim(), out string? current)) {
				continue;
			}
			if (!string.Equals(value.Trim(), current.Trim(), StringComparison.Ordinal)) {
				changes.Add($"{culture.Trim()}: '{current.Trim()}' -> '{value.Trim()}'");
			}
		}
		return changes.Count == 0
			? null
			: $"Error: schema '{schemaName}' already exists with another title ({string.Join("; ", changes)}). "
				+ "This operation changed nothing: a create converges the columns of an existing schema and never renames it. "
				+ "To rename it, call set-entity-schema-properties with title-localizations; to add columns, repeat this "
				+ "operation with the stored title or send an update-entity operation.";
	}

	private static bool HasIncompatibleParent(string? requestedParent, string? existingParent) {
		if (string.IsNullOrWhiteSpace(requestedParent) || string.IsNullOrWhiteSpace(existingParent)) {
			return false;
		}
		// Trim the CALLER-SUPPLIED parent for the comparison only so a requested parent with stray whitespace
		// is not misclassified as an incompatible-parent collision against the (untrimmed) server value.
		return !string.Equals(requestedParent.Trim(), existingParent, StringComparison.OrdinalIgnoreCase);
	}

	// An override converges only on a column the schema inherits; an absent or own column of that name is
	// refused with the create-entity-schema message instead of being added or reported as satisfied.
	private SchemaConvergencePlan PlanColumns(SchemaConvergenceTarget target, EntitySchemaSearchResult existing,
		IReadOnlyList<CreateEntitySchemaColumnArgs> requestedColumns) {
		if (requestedColumns.Count == 0) {
			return new SchemaConvergencePlan(SchemaConvergenceOutcome.AlreadySatisfied, [], [], null, null);
		}

		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> existingColumns = FileColumnTypes.WithStoredTypes(
			ReadColumns(target.EnvironmentName, target.SchemaName),
			requestedColumns.Select(column => (column.ResolveName(), column.ResolveType())),
			() => ReadPackageColumns(target.EnvironmentName, existing.PackageName, target.SchemaName));
		List<CreateEntitySchemaColumnArgs> columnsToAdd = [];
		List<UpdateEntitySchemaOperationArgs> columnsToModify = [];
		List<ColumnTypeCollision> typeCollisions = [];
		foreach (CreateEntitySchemaColumnArgs column in requestedColumns) {
			string? columnName = column.ResolveName()?.Trim();
			if (string.IsNullOrWhiteSpace(columnName)) {
				continue;
			}
			existingColumns.TryGetValue(columnName, out EntitySchemaPropertyColumnInfo? existingColumn);
			if (column.Override == true) {
				string? overrideError = AddOverrideRedirect(target.SchemaName, existing.ParentSchemaName, columnName, column,
					existingColumn, columnsToModify);
				if (overrideError != null) {
					return new SchemaConvergencePlan(SchemaConvergenceOutcome.Collision, [], [], existing.PackageName,
						$"Error: {overrideError}");
				}
				continue;
			}
			if (existingColumn is null) {
				columnsToAdd.Add(column);
				continue;
			}
			// Compare by resolved DataValueType ordinal (not friendly-name string) so a column whose read-back
			// vocabulary diverges from the request vocabulary (e.g. text50 read back as ShortText) does not collide
			// with the request that created it.
			if (!EntitySchemaDesignerSupport.AreColumnTypesEquivalent(column.ResolveType(), existingColumn.Type)) {
				typeCollisions.Add(new ColumnTypeCollision(columnName, existingColumn.Type, column.ResolveType()));
			}
		}
		if (typeCollisions.Count > 0) {
			// The whole operation is refused, so the caller decides about the type before anything is saved.
			return new SchemaConvergencePlan(SchemaConvergenceOutcome.Collision, [], [], null,
				$"Error: column collision on schema '{target.SchemaName}': {ColumnTypeCollision.Describe(typeCollisions)}. "
				+ "This operation changed nothing. A create never changes the type of an existing column. "
				+ ColumnTypeCollision.DescribeRemedy(typeCollisions, "To change it, send an 'update-entity' operation "
					+ "with an explicit 'modify' action, or use a different column name."));
		}
		return columnsToAdd.Count == 0 && columnsToModify.Count == 0
			? new SchemaConvergencePlan(SchemaConvergenceOutcome.AlreadySatisfied, [], [], null, null)
			: new SchemaConvergencePlan(SchemaConvergenceOutcome.Reconcile, columnsToAdd, columnsToModify, null, null);
	}

	// An override item carries no type; it converges on the inherited column's reference schema only: a title
	// sent with it is applied on create and not compared on an existing schema. Returns the refusal, or null
	// after adding the redirect a differing reference needs.
	private static string? AddOverrideRedirect(string schemaName, string? parentSchemaName, string columnName,
		CreateEntitySchemaColumnArgs column, EntitySchemaPropertyColumnInfo? existingColumn,
		List<UpdateEntitySchemaOperationArgs> columnsToModify) {
		if (existingColumn is null) {
			return EntitySchemaDesignerSupport.BuildOverrideOfMissingColumnMessage(schemaName, parentSchemaName,
				columnName);
		}
		if (!IsInheritedColumn(existingColumn)) {
			return EntitySchemaDesignerSupport.BuildOverrideOfOwnColumnMessage(schemaName, columnName);
		}
		if (string.IsNullOrWhiteSpace(column.ResolveReferenceSchemaName())) {
			return EntitySchemaDesignerSupport.BuildOverrideWithoutReferenceMessage(columnName);
		}
		if (!HasSameReference(column, existingColumn)) {
			columnsToModify.Add(ToInheritedReferenceModifyOperation(column));
		}
		return null;
	}

	/// <inheritdoc/>
	public IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> ReadColumns(string environmentName, string schemaName) {
		// Merged/effective view (no package supplied): columns from every package layer, so a column
		// present in a lower layer is not misclassified as absent and re-added.
		return ReadColumns(new GetEntitySchemaPropertiesOptions {
			Environment = environmentName,
			SchemaName = schemaName
		});
	}

	/// <inheritdoc/>
	public IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> ReadPackageColumns(string environmentName,
		string packageName, string schemaName) {
		return ReadColumns(new GetEntitySchemaPropertiesOptions {
			Environment = environmentName,
			Package = packageName,
			SchemaName = schemaName
		});
	}

	private Dictionary<string, EntitySchemaPropertyColumnInfo> ReadColumns(GetEntitySchemaPropertiesOptions options) {
		GetEntitySchemaPropertiesCommand command = commandResolver.Resolve<GetEntitySchemaPropertiesCommand>(options);
		EntitySchemaPropertiesInfo properties = command.GetSchemaProperties(options);
		Dictionary<string, EntitySchemaPropertyColumnInfo> columns = new(StringComparer.OrdinalIgnoreCase);
		foreach (EntitySchemaPropertyColumnInfo column in properties.Columns ?? []) {
			// A null/blank column name would throw on the dictionary key; skip it and keep reconciling the
			// remaining columns rather than aborting the whole read.
			if (string.IsNullOrWhiteSpace(column.Name)) {
				continue;
			}
			columns[column.Name] = column;
		}
		return columns;
	}

	private static bool IsInheritedColumn(EntitySchemaPropertyColumnInfo column) {
		return string.Equals(column.Source, RemoteEntitySchemaColumnManager.InheritedColumnSource, StringComparison.OrdinalIgnoreCase);
	}

	private static bool HasSameReference(CreateEntitySchemaColumnArgs column, EntitySchemaPropertyColumnInfo existingColumn) {
		return string.Equals(column.ResolveReferenceSchemaName()?.Trim(), existingColumn.ReferenceSchemaName?.Trim(),
			StringComparison.OrdinalIgnoreCase);
	}

	// Carries only the column name and reference schema: every other property of an inherited column is read-only.
	private static UpdateEntitySchemaOperationArgs ToInheritedReferenceModifyOperation(CreateEntitySchemaColumnArgs column) {
		return new UpdateEntitySchemaOperationArgs(
			Action: "modify",
			ColumnName: column.ResolveName() ?? string.Empty,
			ReferenceSchemaName: column.ResolveReferenceSchemaName()?.Trim());
	}
}
