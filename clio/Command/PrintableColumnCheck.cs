using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.ProcessModel;

namespace Clio.Command;

/// <summary>What the column check found: errors refuse the call before any save, warnings go into the result.</summary>
/// <param name="Errors">Schemas and columns defined only outside the target's dependency closure.</param>
/// <param name="Warnings">References that could not be resolved or checked.</param>
internal sealed record PrintableColumnCheckResult(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

/// <summary>The target of a column check: the package that receives the bindings and its dependency closure.</summary>
/// <param name="Target">The target package.</param>
/// <param name="Closure">The target and every package it depends on, transitively.</param>
internal sealed record PrintableCheckScope(PrintablePackageInfo Target, IReadOnlyList<PrintablePackageInfo> Closure);

/// <summary>
/// Checks that every schema and column an MS Word printable references is available in the target package's dependency
/// closure (ADR D7): the report entity, the module entity, the field lists with their <c>subFilters</c>, the table parts'
/// <c>ObjectId</c>, <c>ReferenceColumn</c>, <c>ObjectColumnPath</c> and <c>FilterSettings</c>, and the bound columns.
/// </summary>
/// <remarks>
/// A UId is resolved on the environment's runtime schemas. Availability comes from the schema's <c>SysSchema</c> layers:
/// a schema is available when one of its layers is in the closure. A column is defined by the layers whose designer read
/// (in that layer package's context) lists it as an own column; it is available when one of those layers is in the
/// closure, and a column no layer owns comes from the parent schema. The designer composes the whole schema in any
/// package context, whatever that package depends on, so a read in the target's context cannot tell; only the own/inherited
/// split per layer can. Designer reads are made only for schemas with a layer outside the closure, and are cached for one
/// call with the runtime reads.
/// </remarks>
internal interface IPrintableColumnCheck {

	/// <summary>Checks one printable and its table parts.</summary>
	/// <param name="scope">The target package and its dependency closure.</param>
	/// <param name="printable">The printable.</param>
	/// <param name="tableParts">Its table parts.</param>
	/// <param name="references">What the printable references, as <see cref="IPrintableColumnReferenceReader"/> read it.</param>
	/// <param name="session">The per-call cache; pass the same instance for every printable of one call.</param>
	/// <returns>The errors and the warnings.</returns>
	PrintableColumnCheckResult Check(PrintableCheckScope scope, PrintableRow printable,
		IReadOnlyList<PrintableTablePartRow> tableParts, PrintableColumnReferenceSet references,
		PrintableColumnCheckSession session);

	/// <summary>Checks that the columns a binding delivers are available to the target.</summary>
	/// <param name="scope">The target package and its dependency closure.</param>
	/// <param name="schemaName">The bound entity schema.</param>
	/// <param name="columnNames">The bound columns.</param>
	/// <param name="session">The per-call cache.</param>
	/// <returns>The errors and the warnings.</returns>
	PrintableColumnCheckResult CheckBoundColumns(PrintableCheckScope scope, string schemaName,
		IReadOnlyCollection<string> columnNames, PrintableColumnCheckSession session);
}

/// <summary>The reads one <c>bind-printable</c> call caches: runtime schemas, designer schemas, schema names by UId.</summary>
internal sealed class PrintableColumnCheckSession {
	internal Dictionary<string, DataBindingSchema?> RuntimeSchemas { get; } = new(StringComparer.OrdinalIgnoreCase);
	/// <summary>The designer read of a schema in one layer package's context, keyed by schema name and package UId.</summary>
	internal Dictionary<(string Schema, Guid PackageUId), EntityDesignSchemaDto?> LayerDesignSchemas { get; } = [];
	internal Dictionary<Guid, string?> SchemaNames { get; } = [];
	internal Dictionary<string, IReadOnlyList<PrintablePackageInfo>> SchemaLayers { get; } = new(StringComparer.OrdinalIgnoreCase);
	internal Dictionary<string, IReadOnlyCollection<Guid>> BoundLookupIds { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <inheritdoc />
internal sealed class PrintableColumnCheck(
	IDataBindingSchemaClient schemaClient,
	IRemoteEntitySchemaDesignerClient designerClient,
	IPrintableBindingReader bindingReader) : IPrintableColumnCheck {

	/// <inheritdoc />
	public PrintableColumnCheckResult Check(PrintableCheckScope scope, PrintableRow printable,
		IReadOnlyList<PrintableTablePartRow> tableParts, PrintableColumnReferenceSet references,
		PrintableColumnCheckSession session) {
		Context context = new(scope, session);
		context.Warnings.AddRange(references.Warnings);
		string owner = $"printable '{printable.Caption}'";
		string? reportEntity = printable.EntityName;
		if (reportEntity is not null) {
			CheckSchemaAvailable(context, $"{owner} (entity)", reportEntity);
		}
		if (printable.ModuleEntitySchemaUId is { } moduleEntityUId) {
			CheckSchemaUId(context, $"{owner} (module entity)", moduleEntityUId);
		}
		foreach (PrintableSchemaReference schema in references.Schemas) {
			CheckSchemaUId(context, schema.Owner, schema.SchemaUId);
		}
		foreach (PrintableColumnReference column in references.Columns) {
			string? baseSchema = ResolveBase(context, column.Base, column.TablePartObjectUId, reportEntity);
			if (baseSchema is not null) {
				WalkPath(context, column.Owner, baseSchema, column.Segments);
			}
		}
		foreach (PrintableFilterReference filter in references.Filters) {
			string? baseSchema = ResolveBase(context, filter.Base, filter.TablePartObjectUId, reportEntity);
			string? rootSchema = baseSchema is null ? null : WalkPath(context, filter.Owner, baseSchema, filter.RootPath);
			if (rootSchema is not null) {
				CheckFilter(context, filter, rootSchema);
			}
		}
		return context.ToResult();
	}

	/// <inheritdoc />
	public PrintableColumnCheckResult CheckBoundColumns(PrintableCheckScope scope, string schemaName,
		IReadOnlyCollection<string> columnNames, PrintableColumnCheckSession session) {
		Context context = new(scope, session);
		DataBindingSchema? runtime = ReadRuntimeSchema(context, schemaName);
		if (runtime is null || !CheckSchemaAvailable(context, $"binding of '{schemaName}'", schemaName)) {
			return context.ToResult();
		}
		foreach (string columnName in columnNames) {
			DataBindingSchemaColumn? column = runtime.Columns.FirstOrDefault(candidate =>
				string.Equals(candidate.Name, columnName, StringComparison.OrdinalIgnoreCase));
			if (column is null) {
				context.Warnings.Add($"Schema '{schemaName}' has no column '{columnName}' to bind.");
				continue;
			}
			CheckColumnAvailable(context, $"bound column '{schemaName}.{columnName}'", runtime, column);
		}
		return context.ToResult();
	}

	private string? ResolveBase(Context context, PrintableReferenceBase referenceBase, Guid? tablePartObjectUId,
		string? reportEntity) {
		if (referenceBase == PrintableReferenceBase.ReportEntity) {
			return reportEntity;
		}
		return tablePartObjectUId is { } objectUId ? ReadSchemaName(context, objectUId) : null;
	}

	/// <summary>Walks a column path from <paramref name="schemaName"/> and checks every schema and column on it.</summary>
	/// <returns>The schema the path ends in, or <see langword="null"/> when the walk stopped on a finding.</returns>
	private string? WalkPath(Context context, string owner, string schemaName, IReadOnlyList<MetaPathSegment> segments) {
		string current = schemaName;
		for (int index = 0; index < segments.Count; index++) {
			DataBindingSchema? runtime = ReadRuntimeSchema(context, current);
			if (runtime is null) {
				context.Warnings.Add($"{owner}: schema '{current}' was not found on the environment, so the path was not checked.");
				return null;
			}
			WalkStep step = segments[index] switch {
				ColumnSegment forward => StepForward(context, owner, current, runtime, forward, index == segments.Count - 1),
				ReverseSegment reverse => StepReverse(context, owner, current, runtime, reverse),
				_ => WalkStep.Next(current)
			};
			if (step.IsEnd) {
				return step.Schema;
			}
			current = step.Schema;
		}
		return current;
	}

	/// <summary>One step of <see cref="WalkPath"/>: the schema the walk continues from, or the end of the walk with its
	/// result (<see langword="null"/> when the path could not be checked).</summary>
	private readonly record struct WalkStep(bool IsEnd, string? Schema) {
		public static WalkStep Next(string schema) => new(false, schema);
		public static WalkStep End(string? schema) => new(true, schema);
	}

	private WalkStep StepForward(Context context, string owner, string current, DataBindingSchema runtime,
		ColumnSegment forward, bool isLast) {
		DataBindingSchemaColumn? column = runtime.Columns.FirstOrDefault(candidate => candidate.UId == forward.ColumnUId);
		if (column is null) {
			context.Warnings.Add($"{owner}: column {forward.ColumnUId} was not found in schema '{current}'.");
			return WalkStep.End(null);
		}
		if (!CheckColumnAvailable(context, owner, runtime, column)) {
			return WalkStep.End(null);
		}
		if (isLast) {
			return WalkStep.End(current);
		}
		if (string.IsNullOrWhiteSpace(column.ReferenceSchemaName)) {
			context.Warnings.Add(
				$"{owner}: column '{current}.{column.Name}' is not a lookup, so the rest of the path was not checked.");
			return WalkStep.End(null);
		}
		return WalkStep.Next(column.ReferenceSchemaName);
	}

	private WalkStep StepReverse(Context context, string owner, string current, DataBindingSchema runtime,
		ReverseSegment reverse) {
		if (reverse.LeftColumnUId is { } leftColumnUId && !CheckLeftColumn(context, owner, current, runtime, leftColumnUId)) {
			return WalkStep.End(null);
		}
		string? reverseSchema = ReadSchemaName(context, reverse.SchemaUId);
		if (reverseSchema is null) {
			context.Warnings.Add($"{owner}: schema {reverse.SchemaUId} was not found on the environment.");
			return WalkStep.End(null);
		}
		if (!CheckSchemaAvailable(context, owner, reverseSchema)) {
			return WalkStep.End(null);
		}
		DataBindingSchema? reverseRuntime = ReadRuntimeSchema(context, reverseSchema);
		DataBindingSchemaColumn? back = reverseRuntime?.Columns.FirstOrDefault(candidate =>
			candidate.UId == reverse.ColumnUId);
		if (reverseRuntime is null || back is null) {
			context.Warnings.Add($"{owner}: column {reverse.ColumnUId} was not found in schema '{reverseSchema}'.");
			return WalkStep.End(null);
		}
		return CheckColumnAvailable(context, owner, reverseRuntime, back)
			? WalkStep.Next(reverseSchema)
			: WalkStep.End(null);
	}

	private bool CheckLeftColumn(Context context, string owner, string current, DataBindingSchema runtime,
		Guid leftColumnUId) {
		DataBindingSchemaColumn? left = runtime.Columns.FirstOrDefault(candidate => candidate.UId == leftColumnUId);
		if (left is null) {
			context.Warnings.Add($"{owner}: column {leftColumnUId} was not found in schema '{current}'.");
			return false;
		}
		return CheckColumnAvailable(context, owner, runtime, left);
	}

	private void CheckFilter(Context context, PrintableFilterReference filter, string rootSchema) {
		string current = rootSchema;
		string[] names = filter.ColumnPath.Split('.', StringSplitOptions.TrimEntries);
		DataBindingSchemaColumn? lastColumn = null;
		for (int index = 0; index < names.Length; index++) {
			DataBindingSchema? runtime = ReadRuntimeSchema(context, current);
			DataBindingSchemaColumn? column = runtime?.Columns.FirstOrDefault(candidate =>
				string.Equals(candidate.Name, names[index], StringComparison.OrdinalIgnoreCase));
			if (runtime is null || column is null) {
				context.Warnings.Add(
					$"{filter.Owner}: filter column '{filter.ColumnPath}' was not found from schema '{rootSchema}'.");
				return;
			}
			if (!CheckColumnAvailable(context, filter.Owner, runtime, column)) {
				return;
			}
			lastColumn = column;
			if (index < names.Length - 1) {
				if (string.IsNullOrWhiteSpace(column.ReferenceSchemaName)) {
					context.Warnings.Add(
						$"{filter.Owner}: filter column '{filter.ColumnPath}' passes through '{column.Name}', which is not a lookup.");
					return;
				}
				current = column.ReferenceSchemaName;
			}
		}
		string? lookupSchema = filter.ReferenceSchemaName ?? lastColumn?.ReferenceSchemaName;
		if (filter.LookupValues.Count == 0 || string.IsNullOrWhiteSpace(lookupSchema)) {
			return;
		}
		IReadOnlyCollection<Guid> bound = ReadBoundLookupIds(context, lookupSchema);
		foreach (Guid value in filter.LookupValues.Where(value => !bound.Contains(value))) {
			context.Warnings.Add(
				$"{filter.Owner}: filter value {value} of '{lookupSchema}' is not bound by any package the target depends on, "
				+ "so the filter may match nothing on another environment.");
		}
	}

	private void CheckSchemaUId(Context context, string owner, Guid schemaUId) {
		string? name = ReadSchemaName(context, schemaUId);
		if (name is null) {
			context.Warnings.Add($"{owner}: schema {schemaUId} was not found on the environment.");
			return;
		}
		CheckSchemaAvailable(context, owner, name);
	}

	/// <summary>Records an error when no layer of the schema is in the target's dependency closure.</summary>
	/// <returns><see langword="true"/> when the schema is available, or has no layer to check.</returns>
	private bool CheckSchemaAvailable(Context context, string owner, string schemaName) {
		IReadOnlyList<PrintablePackageInfo> layers = ReadSchemaLayers(context, schemaName);
		if (layers.Count == 0) {
			context.Warnings.Add($"{owner}: schema '{schemaName}' has no package layer, so its availability was not checked.");
			return true;
		}
		if (layers.Any(context.InClosure)) {
			return true;
		}
		context.AddError(
			$"{owner}: schema '{schemaName}' is not available in package '{context.Scope.Target.Name}' or its dependencies"
			+ DescribeMissingDependency(context, layers));
		return false;
	}

	/// <summary>Records an error when every layer that defines the column is outside the target's dependency closure.</summary>
	/// <returns><see langword="true"/> when the column is available.</returns>
	private bool CheckColumnAvailable(Context context, string owner, DataBindingSchema runtime, DataBindingSchemaColumn column) {
		if (!CheckSchemaAvailable(context, owner, runtime.Name)) {
			return false;
		}
		IReadOnlyList<PrintablePackageInfo> layers = ReadSchemaLayers(context, runtime.Name);
		List<PrintablePackageInfo> outside = layers.Where(layer => !context.InClosure(layer)).ToList();
		if (outside.Count == 0) {
			return true;
		}
		// The closure's layers first: usually the root layer owns the column, and one read settles it.
		List<PrintablePackageInfo> closureLayers = layers.Where(context.InClosure).ToList();
		if (closureLayers.Any(layer => OwnsColumn(context, runtime.Name, layer, column))) {
			return true;
		}
		// A column the parent schema defines (Id, CreatedOn and the like) is owned by no layer. One read of the parent
		// settles it; without it, every layer outside the closure would be read, at seconds per read.
		if (IsParentColumn(context, runtime.Name, closureLayers, column)) {
			return true;
		}
		List<PrintablePackageInfo> outsideDefiners = outside
			.Where(layer => OwnsColumn(context, runtime.Name, layer, column))
			.ToList();
		if (outsideDefiners.Count == 0) {
			return true;
		}
		context.AddError(
			$"{owner}: column '{runtime.Name}.{column.Name}' is not available in package '{context.Scope.Target.Name}' or "
			+ $"its dependencies{DescribeMissingDependency(context, outsideDefiners)}");
		return false;
	}

	/// <summary>Whether the schema's designer read in the layer package's context lists the column as an own column.</summary>
	private bool OwnsColumn(Context context, string schemaName, PrintablePackageInfo layer, DataBindingSchemaColumn column) =>
		ListsColumn(ReadLayerDesign(context, schemaName, layer)?.Columns, column);

	/// <summary>
	/// Whether the parent schema defines the column. The parent's name comes from a closure layer's designer read; the
	/// parent is read in that layer's package context, which depends on the parent's package.
	/// </summary>
	private bool IsParentColumn(Context context, string schemaName, IReadOnlyList<PrintablePackageInfo> closureLayers,
		DataBindingSchemaColumn column) {
		foreach (PrintablePackageInfo layer in closureLayers) {
			string? parentName = ReadLayerDesign(context, schemaName, layer)?.ParentSchema?.Name;
			if (string.IsNullOrWhiteSpace(parentName)) {
				continue;
			}
			EntityDesignSchemaDto? parent = ReadLayerDesign(context, parentName, layer);
			return parent is not null
				&& ListsColumn((parent.Columns ?? []).Concat(parent.InheritedColumns ?? []), column);
		}
		return false;
	}

	/// <summary>Reads the schema's designer item in the layer package's context, once per session.</summary>
	private EntityDesignSchemaDto? ReadLayerDesign(Context context, string schemaName, PrintablePackageInfo layer) {
		(string, Guid) key = (schemaName, layer.UId);
		if (context.Session.LayerDesignSchemas.TryGetValue(key, out EntityDesignSchemaDto? design)) {
			return design;
		}
		design = designerClient.TryGetSchemaDesignItem(
				new GetSchemaDesignItemRequestDto {
					Name = schemaName,
					PackageUId = layer.UId,
					UseFullHierarchy = true,
					Cultures = [EntitySchemaDesignerSupport.DefaultCultureName]
				},
				new RemoteCommandOptions())
			?.Schema;
		context.Session.LayerDesignSchemas[key] = design;
		if (design is null) {
			context.Warnings.Add($"Schema '{schemaName}' could not be read in the context of package '{layer.Name}', so the "
				+ "columns that package adds were not checked.");
		}
		return design;
	}

	private static bool ListsColumn(IEnumerable<EntitySchemaColumnDto>? columns, DataBindingSchemaColumn column) =>
		(columns ?? []).Any(candidate => candidate is not null
			&& (candidate.UId == column.UId
				|| string.Equals(candidate.Name, column.Name, StringComparison.OrdinalIgnoreCase)));

	private static string DescribeMissingDependency(Context context, IReadOnlyList<PrintablePackageInfo> definers) {
		List<string> names = definers.Select(package => package.Name)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		return $"; it is defined in {string.Join(", ", names.Select(name => $"'{name}'"))}. Add a dependency of "
			+ $"'{context.Scope.Target.Name}' on the package that defines it, then run the command again.";
	}

	private IReadOnlyList<PrintablePackageInfo> ReadSchemaLayers(Context context, string schemaName) {
		if (!context.Session.SchemaLayers.TryGetValue(schemaName, out IReadOnlyList<PrintablePackageInfo>? layers)) {
			layers = bindingReader.ReadSchemaLayers(schemaName);
			context.Session.SchemaLayers[schemaName] = layers;
		}
		return layers;
	}

	private DataBindingSchema? ReadRuntimeSchema(Context context, string schemaName) {
		if (context.Session.RuntimeSchemas.TryGetValue(schemaName, out DataBindingSchema? cached)) {
			return cached;
		}
		DataBindingSchema? schema;
		try {
			schema = schemaClient.Fetch(schemaName);
		} catch (InvalidOperationException) {
			schema = null;
		}
		context.Session.RuntimeSchemas[schemaName] = schema;
		return schema;
	}

	private string? ReadSchemaName(Context context, Guid schemaUId) {
		if (context.Session.SchemaNames.TryGetValue(schemaUId, out string? cached)) {
			return cached;
		}
		string? name = bindingReader.ReadSchemaName(schemaUId);
		context.Session.SchemaNames[schemaUId] = name;
		return name;
	}

	private IReadOnlyCollection<Guid> ReadBoundLookupIds(Context context, string schemaName) {
		if (context.Session.BoundLookupIds.TryGetValue(schemaName, out IReadOnlyCollection<Guid>? cached)) {
			return cached;
		}
		DataBindingSchema? runtime = ReadRuntimeSchema(context, schemaName);
		IReadOnlyCollection<Guid> ids = runtime is null
			? []
			: bindingReader.ReadSnapshotRowIds(schemaName, runtime.PrimaryColumnUId,
				context.Scope.Closure.Select(package => package.UId).ToList());
		context.Session.BoundLookupIds[schemaName] = ids;
		return ids;
	}

	private sealed class Context(PrintableCheckScope scope, PrintableColumnCheckSession session) {
		public PrintableCheckScope Scope { get; } = scope;
		public PrintableColumnCheckSession Session { get; } = session;
		public List<string> Errors { get; } = [];
		public List<string> Warnings { get; } = [];
		private readonly HashSet<Guid> _closure = [.. scope.Closure.Select(package => package.UId)];

		public bool InClosure(PrintablePackageInfo package) => _closure.Contains(package.UId);

		public void AddError(string error) {
			if (!Errors.Contains(error, StringComparer.Ordinal)) {
				Errors.Add(error);
			}
		}

		public PrintableColumnCheckResult ToResult() =>
			new(Errors, Warnings.Distinct(StringComparer.Ordinal).ToList());
	}
}
