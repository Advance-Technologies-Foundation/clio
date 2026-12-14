using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>Options of <c>bind-printable</c>.</summary>
[Verb("bind-printable", HelpText = "Bind MS Word printables, their table parts and templates into a package")]
public sealed class BindPrintableOptions : EnvironmentOptions {

	/// <summary>Gets or sets the package that receives the bindings.</summary>
	[Option("package", Required = true, HelpText = "Target package name; it must be editable")]
	public string PackageName { get; set; } = string.Empty;

	/// <summary>Gets or sets the printable ids; exclusive with <see cref="EntityName"/>.</summary>
	[Option("printable-id", Required = false, Separator = ',',
		HelpText = "Comma-separated MS Word printable ids (the templateId of list-printables). Exclusive with --entity-name")]
	public IEnumerable<string>? PrintableIds { get; set; }

	/// <summary>Gets or sets the entity whose MS Word printables are bound; exclusive with <see cref="PrintableIds"/>.</summary>
	[Option("entity-name", Required = false,
		HelpText = "Bind every MS Word printable of this entity, except those bound only in non-editable packages. Exclusive with --printable-id")]
	public string? EntityName { get; set; }
}

/// <summary>What <c>bind-printable</c> binds: the printables named by id, or every MS Word printable of one entity.</summary>
/// <param name="PackageName">The package that receives the bindings.</param>
/// <param name="PrintableIds">The printable ids; empty in entity mode.</param>
/// <param name="EntityName">The entity; <see langword="null"/> in id mode.</param>
public sealed record BindPrintableRequest(string PackageName, IReadOnlyList<string> PrintableIds, string? EntityName);

/// <summary>One printable <c>bind-printable</c> bound.</summary>
/// <param name="Id">The printable id.</param>
/// <param name="Caption">The printable caption.</param>
/// <param name="TablePartCount">How many table parts of it are bound.</param>
/// <param name="TemplateSha256">The SHA-256 (lowercase hex) of the template file the binding stores, which the
/// post-check compared with the printable's live template.</param>
public sealed record BoundPrintable(
	[property: JsonPropertyName("id")] Guid Id,
	[property: JsonPropertyName("caption")] string Caption,
	[property: JsonPropertyName("table-part-count")] int TablePartCount,
	[property: JsonPropertyName("template-sha256")] string TemplateSha256);

/// <summary>A printable that was already in a report binding this call re-saved; the save carries it again.</summary>
/// <param name="Id">The printable id.</param>
/// <param name="Caption">The printable caption.</param>
/// <param name="TemplateSha256">The SHA-256 (lowercase hex) of the template file the binding now stores for it.</param>
public sealed record CarriedPrintable(
	[property: JsonPropertyName("id")] Guid Id,
	[property: JsonPropertyName("caption")] string Caption,
	[property: JsonPropertyName("template-sha256")] string TemplateSha256);

/// <summary>The binding pair of one entity.</summary>
/// <param name="Entity">The entity.</param>
/// <param name="ReportBinding">The <c>SysModuleReport</c> binding name.</param>
/// <param name="TableBinding">The <c>SysModuleReportTable</c> binding name; <see langword="null"/> when no table part is
/// bound.</param>
/// <param name="Printables">The printables this call selected.</param>
/// <param name="BoundPrintableCount">How many printables the report binding holds, the earlier ones included.</param>
/// <param name="ReportModifiedOnUtc">The report binding's new <c>ModifiedOnUtc</c>.</param>
/// <param name="TableModifiedOnUtc">The table binding's new <c>ModifiedOnUtc</c>.</param>
public sealed record EntityPrintableBinding(
	[property: JsonPropertyName("entity")] string Entity,
	[property: JsonPropertyName("report-binding")] string ReportBinding,
	[property: JsonPropertyName("table-binding")] string? TableBinding,
	[property: JsonPropertyName("printables")] IReadOnlyList<BoundPrintable> Printables,
	[property: JsonPropertyName("bound-printable-count")] int BoundPrintableCount,
	[property: JsonPropertyName("report-modified-on-utc")] string? ReportModifiedOnUtc,
	[property: JsonPropertyName("table-modified-on-utc")] string? TableModifiedOnUtc) {

	/// <summary>
	/// The printables the report binding already held that this call did not select. The save re-snapshots them too,
	/// so the package ships their current template and an install updates them; they passed the same template checks.
	/// </summary>
	[JsonPropertyName("carried-printables")]
	public IReadOnlyList<CarriedPrintable> CarriedPrintables { get; init; } = [];
}

/// <summary>What <c>bind-printable</c> saved.</summary>
/// <param name="Package">The target package.</param>
/// <param name="Bindings">The binding pair of each entity.</param>
/// <param name="DependenciesAdded">Package dependencies the environment added to the target during the call.</param>
/// <param name="DependenciesRemoved">Package dependencies that disappeared from the target during the call.</param>
/// <param name="Warnings">Reuse, skip and column-check warnings.</param>
public sealed record PrintableBindingReceipt(
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("bindings")] IReadOnlyList<EntityPrintableBinding> Bindings,
	[property: JsonPropertyName("dependencies-added")] IReadOnlyList<string> DependenciesAdded,
	[property: JsonPropertyName("dependencies-removed")] IReadOnlyList<string> DependenciesRemoved,
	[property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings);

/// <summary>A refusal or a failure of <c>bind-printable</c>; its message names what was changed and the remedy.</summary>
public sealed class PrintableBindingException(string message) : InvalidOperationException(message);

/// <summary>
/// Binds MS Word printables into a package: one <c>SysModuleReport_&lt;Entity&gt;</c> and one
/// <c>SysModuleReportTable_&lt;Entity&gt;</c> binding per entity, with the template file, the table parts and the
/// column set and marks of ADR D5.
/// </summary>
/// <remarks>
/// <para>Every check runs before the first save: the target is editable, no selected row is bound in another editable
/// package, a row bound only in non-editable packages is in the target's dependency closure, every referenced schema and
/// column is available in that closure, each printable's module row is bound there, and every template is non-empty.
/// </para>
/// <para>A re-run adds ids and never drops one. A binding of the target package that already holds a selected printable
/// of the entity is reused, and is reset to install type 0, key <c>Id</c> and the D5 marks. A binding created by this
/// call is deleted when a later step fails; one that existed before is kept, and the failure says so. A caller's
/// cancellation is honored until the first save and ignored from then on; the CLI command and the MCP tool pass none, so
/// for them the call runs to its end unless its process ends (the MCP tool runs in the server process, which sets it no
/// time limit; a client that restarts the server ends it). Saving a
/// report binding re-snapshots every printable it holds, so the printables it already held pass the template checks
/// too and are listed as carried. Concurrent runs on one package are last-writer-wins.</para>
/// </remarks>
public interface IPrintableBinder {

	/// <summary>Binds the printables of <paramref name="request"/>.</summary>
	/// <param name="request">What to bind and where.</param>
	/// <param name="cancellationToken">Honored until the first save, also between template downloads.</param>
	/// <returns>What was saved.</returns>
	/// <exception cref="PrintableBindingException">The call was refused, or a step after the first save failed.</exception>
	PrintableBindingReceipt Bind(BindPrintableRequest request, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
internal sealed class PrintableBinder(
	IPrintableBindingReader reader,
	IPackageEditabilityCheck editabilityCheck,
	IPrintableColumnReferenceReader referenceReader,
	IPrintableColumnCheck columnCheck,
	IPackageDataBindingWriter bindingWriter,
	IBindingBinaryColumnTypeResolver binaryColumnTypeResolver) : IPrintableBinder {

	internal const string ReportSchema = "SysModuleReport";
	internal const string TableSchema = "SysModuleReportTable";
	internal const string NothingChanged = "Nothing was changed.";

	/// <summary>The platform exception a save raises when it cannot add the dependencies a binding needs.</summary>
	private const string AutoAddDependenciesException = "AutoAddPackageDependencies";
	internal const string DoNotExport = "Do not export the package before a successful re-run.";

	private const string IdColumn = "Id";
	private const string FileColumn = "File";
	private const string ModuleSchema = "SysModule";
	private static readonly Guid MsWordTypeId = Guid.Parse(ListPrintablesCommand.MsWordPrintableTypeId);
	private const int EditableInstallType = PackageEditabilityCheck.EditableInstallType;

	/// <summary>The columns of the report binding besides <c>Id</c> (ADR D5).</summary>
	internal static readonly IReadOnlyList<string> ReportColumns = [
		"Caption", "Type", "SysEntitySchema", "SysModule", "ShowInCard", "ShowInSection", "ConvertInPDF",
		"TypeColumnValue", "MacrosList", "MacrosSettings", FileColumn, "FileName"
	];

	/// <summary>The force-updated columns of the report binding: all but <c>Id</c> and <c>Caption</c>.</summary>
	internal static readonly IReadOnlyList<string> ReportForceColumns = ReportColumns.Where(name => name != "Caption").ToList();

	/// <summary>The columns of the table part binding besides <c>Id</c>; all of them are force-updated.</summary>
	internal static readonly IReadOnlyList<string> TableColumns = [
		"SysModuleReport", "Name", "Caption", "ObjectId", "ReferenceColumn", "ReferenceColumnCaption", "ObjectColumnPath",
		"ObjectColumnCaption", "IsEmptyTableHide", "MacrosList", "MacrosSettings", "Filter", "FilterSettings"
	];

	/// <summary>Columns never bound: a contact lookup fails the platform's reference check on install.</summary>
	internal static readonly IReadOnlyList<string> NeverBoundColumns = ["CreatedBy", "ModifiedBy"];


	/// <inheritdoc />
	public PrintableBindingReceipt Bind(BindPrintableRequest request, CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(request);
		List<string> warnings = [];
		CallPlan plan;
		try {
			plan = PlanCall(request, warnings, cancellationToken);
		} catch (Exception exception) when (exception is not PrintableBindingException
			and not OperationCanceledException and not OutOfMemoryException) {
			// Nothing has been saved yet, so every failure of the reads is a refusal, and the caller can rely on it.
			throw Refuse($"The printables could not be read: {exception.Message}");
		}
		(PrintablePackageInfo target, CallScope call, List<EntityPlan> plans, Dictionary<Guid, string> templateHashes,
			IReadOnlyList<string> dependenciesBefore) = plan;
		List<EntityPrintableBinding> results = [];
		Dictionary<Guid, PrintableRow> checkedRows = plans.SelectMany(entityPlan => entityPlan.Printables.Concat(entityPlan.Carried))
			.DistinctBy(row => row.Id)
			.ToDictionary(row => row.Id);
		// From the first save on, cancellation is ignored: stopping between two saves leaves half a pair.
		foreach (EntityPlan entityPlan in plans) {
			results.Add(SaveEntity(call, entityPlan, templateHashes, checkedRows, results, dependenciesBefore));
		}
		List<string> added = [];
		List<string> removed = [];
		try {
			(added, removed) = DiffDependencies(dependenciesBefore, reader.ReadDirectDependencyNames(target.UId));
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			warnings.Add($"Every binding was saved, but the package dependencies could not be read afterwards: "
				+ $"{exception.Message}");
		}
		return new PrintableBindingReceipt(target.Name, results, added, removed, warnings.Distinct(StringComparer.Ordinal).ToList());
	}

	/// <summary>Everything a call decides before its first save.</summary>
	private sealed record CallPlan(PrintablePackageInfo Target, CallScope Call, List<EntityPlan> Plans,
		Dictionary<Guid, string> TemplateHashes, IReadOnlyList<string> DependenciesBefore);

	/// <summary>Reads, checks and plans the call; it sends no write.</summary>
	private CallPlan PlanCall(BindPrintableRequest request, List<string> warnings, CancellationToken cancellationToken) {
		IReadOnlyList<Guid> requestedIds = ParseRequest(request);

		PrintablePackageInfo target = reader.ReadPackage(request.PackageName)
			?? throw Refuse($"Package '{request.PackageName}' was not found on the environment.");
		string? systemMaintainer = ReadSystemMaintainer(target);
		PackageEditability editability = editabilityCheck.Evaluate(target.Name, target.Maintainer, target.InstallType,
			systemMaintainer);
		if (!editability.IsEditable) {
			throw Refuse($"Package '{target.Name}' is not editable: {editability.Reason}.");
		}
		IReadOnlyList<PrintablePackageInfo> closure;
		try {
			closure = reader.ReadDependencyClosure(target);
		} catch (InvalidOperationException exception) {
			throw Refuse(exception.Message);
		}
		CallScope call = new(target, new PackageRef(target.UId, target.Name), systemMaintainer,
			[.. closure.Select(package => package.UId)], warnings);
		cancellationToken.ThrowIfCancellationRequested();

		BindingIndex reportIndex = new(reader, reader.ReadBindings(ReportSchema));
		List<PrintableRow> printables = Select(call, request, requestedIds, reportIndex);
		IReadOnlyList<PrintableTablePartRow> tableParts = reader.ReadTableParts(printables.Select(row => row.Id).ToList());
		BindingIndex tableIndex = new(reader, reader.ReadBindings(TableSchema));
		CheckTablePartCollisions(call, tableParts, printables, tableIndex);
		cancellationToken.ThrowIfCancellationRequested();

		List<EntityPlan> plans = printables
			.GroupBy(row => row.EntityName, StringComparer.OrdinalIgnoreCase)
			.Select(group => PlanEntity(call, group.Key, group.ToList(), tableParts, reportIndex, tableIndex))
			.ToList();
		plans = AttachCarried(ShareBindingIds(plans), printables, warnings);
		CheckColumns(new PrintableCheckScope(target, closure), printables, tableParts, plans, warnings);
		CheckModules(call, printables);
		Dictionary<Guid, string> templateHashes = ReadTemplateHashes(printables, cancellationToken);
		ReadCarriedTemplateHashes(plans, templateHashes, cancellationToken);
		cancellationToken.ThrowIfCancellationRequested();

		IReadOnlyList<string> dependenciesBefore = reader.ReadDirectDependencyNames(target.UId);
		return new CallPlan(target, call, plans, templateHashes, dependenciesBefore);
	}

	/// <summary>
	/// Reads the <c>Maintainer</c> system setting. A user without system administrator rights usually cannot read it,
	/// so a failure is refused with that cause instead of the generic "could not be read" of the other reads.
	/// </summary>
	private string? ReadSystemMaintainer(PrintablePackageInfo target) {
		try {
			return editabilityCheck.ReadSystemMaintainer();
		} catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException) {
			throw Refuse(
				$"The Maintainer system setting could not be read, so whether package '{target.Name}' is editable cannot "
				+ $"be checked: {DescribeCause(exception)}. The usual cause is that the user of this environment has no "
				+ "system administrator rights; binding printables into a package needs a user who has them, so ask the "
				+ "user to run it as one.");
		}
	}

	private static IReadOnlyList<Guid> ParseRequest(BindPrintableRequest request) {
		if (string.IsNullOrWhiteSpace(request.PackageName)) {
			throw Refuse("Pass the target package.");
		}
		List<string> rawIds = (request.PrintableIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
			.Select(id => id.Trim()).ToList();
		bool hasEntity = !string.IsNullOrWhiteSpace(request.EntityName);
		if (rawIds.Count > 0 && hasEntity) {
			throw Refuse("Pass printable ids or an entity name, not both.");
		}
		if (rawIds.Count == 0 && !hasEntity) {
			throw Refuse("Pass printable ids or an entity name.");
		}
		List<string> invalid = rawIds.Where(id => !Guid.TryParse(id, out _)).ToList();
		if (invalid.Count > 0) {
			throw Refuse($"Printable id(s) {Quote(invalid)} are not GUIDs.");
		}
		return rawIds.Select(Guid.Parse).Distinct().ToList();
	}

	private List<PrintableRow> Select(CallScope call, BindPrintableRequest request, IReadOnlyList<Guid> requestedIds,
		BindingIndex reportIndex) {
		bool entityMode = requestedIds.Count == 0;
		List<PrintableRow> rows = entityMode
			? ReadEntityPrintables(request.EntityName.Trim())
			: ReadRequestedPrintables(requestedIds);

		List<PrintableRow> selected = [];
		List<PrintableRow> skipped = [];
		foreach (PrintableRow row in rows) {
			Placement placement = Place(call, row.Id, reportIndex);
			if (placement.EditableOwner is { } owner) {
				throw Refuse(
					$"Printable {Describe(row)} is already bound in package '{owner.Name}', which is editable; clio never moves "
					+ $"a row between packages. Remove it from the binding of '{owner.Name}' first, or bind it there.");
			}
			if (placement.NonEditableOnly.Count > 0) {
				if (entityMode) {
					skipped.Add(row);
					continue;
				}
				RequireDependencies(call, $"Printable {Describe(row)}", placement.NonEditableOnly);
			}
			selected.Add(row);
		}
		if (skipped.Count > 0) {
			call.Warnings.Add(
				$"Skipped printable(s) bound only in non-editable packages: {Describe(skipped)}. Name them with --printable-id "
				+ "to bind them; the target must then depend on those packages.");
		}
		if (selected.Count == 0) {
			throw Refuse(
				$"Every MS Word printable of entity '{request.EntityName.Trim()}' is bound only in non-editable packages, so "
				+ $"each was skipped: {Describe(skipped)}. Name them with --printable-id to bind them.");
		}
		return selected;
	}

	private List<PrintableRow> ReadEntityPrintables(string entity) {
		List<PrintableRow> rows = reader.ReadMsWordPrintables()
			.Where(row => string.Equals(row.EntityName, entity, StringComparison.OrdinalIgnoreCase))
			.OrderBy(row => row.Caption, StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (rows.Count == 0) {
			throw Refuse($"No MS Word printable of entity '{entity}' was found.");
		}
		return rows;
	}

	private List<PrintableRow> ReadRequestedPrintables(IReadOnlyList<Guid> requestedIds) {
		List<PrintableRow> rows = reader.ReadPrintables(requestedIds).ToList();
		List<Guid> missing = requestedIds.Where(id => rows.All(row => row.Id != id)).ToList();
		List<string> refusals = [];
		if (missing.Count > 0) {
			refusals.Add($"not found: {Quote(missing)}");
		}
		List<PrintableRow> otherType = rows.Where(row => row.TypeId != MsWordTypeId).ToList();
		if (otherType.Count > 0) {
			refusals.Add($"not MS Word printables: {Describe(otherType)}");
		}
		List<PrintableRow> noEntity = rows.Where(row => row.EntityName is null).ToList();
		if (noEntity.Count > 0) {
			refusals.Add($"with neither an entity nor a module entity: {Describe(noEntity)}");
		}
		if (refusals.Count > 0) {
			throw Refuse($"Printable(s) refused - {string.Join("; ", refusals)}.");
		}
		return rows;
	}

	private void CheckTablePartCollisions(CallScope call, IReadOnlyList<PrintableTablePartRow> tableParts,
		IReadOnlyList<PrintableRow> printables, BindingIndex tableIndex) {
		foreach (PrintableTablePartRow tablePart in tableParts) {
			Placement placement = Place(call, tablePart.Id, tableIndex);
			string owner = $"table part '{tablePart.Name}' ({tablePart.Id}) of printable "
				+ Describe(printables.First(row => row.Id == tablePart.PrintableId));
			if (placement.EditableOwner is { } editable) {
				throw Refuse(
					$"The {owner} is already bound in package '{editable.Name}', which is editable; clio never moves a row "
					+ $"between packages. Remove it from the binding of '{editable.Name}' first.");
			}
			if (placement.NonEditableOnly.Count > 0) {
				RequireDependencies(call, $"The {owner}", placement.NonEditableOnly);
			}
		}
	}

	private Placement Place(CallScope call, Guid rowId, BindingIndex index) {
		List<PrintablePackageInfo> others = index.PackagesHolding(rowId)
			.Where(package => package.UId != call.Target.UId)
			.ToList();
		PrintablePackageInfo? editable = others.FirstOrDefault(package => editabilityCheck
			.Evaluate(package.Name, package.Maintainer, package.InstallType, call.SystemMaintainer).IsEditable);
		if (editable is not null) {
			return new Placement(editable, []);
		}
		bool inTarget = index.PackagesHolding(rowId).Any(package => package.UId == call.Target.UId);
		return new Placement(null, inTarget ? [] : others);
	}

	private static void RequireDependencies(CallScope call, string owner, IReadOnlyList<PrintablePackageInfo> packages) {
		PrintablePackageInfo target = call.Target;
		List<string> missing = packages.Where(package => !call.ClosureUIds.Contains(package.UId))
			.Select(package => package.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (missing.Count > 0) {
			throw Refuse(
				$"{owner} is bound only in non-editable package(s) {Quote(missing)}, which '{target.Name}' does not depend on, "
				+ $"so its install order is undefined. Add a dependency of '{target.Name}' on {Quote(missing)}, then run the "
				+ "command again.");
		}
	}

	private EntityPlan PlanEntity(CallScope call, string entity, List<PrintableRow> printables,
		IReadOnlyList<PrintableTablePartRow> allTableParts, BindingIndex reportIndex, BindingIndex tableIndex) {
		List<string> warnings = call.Warnings;
		List<PrintableTablePartRow> tableParts = allTableParts
			.Where(part => printables.Any(row => row.Id == part.PrintableId)).ToList();
		BindingTarget report = ChooseBinding(entity, ReportSchema, printables.Select(row => row.Id).ToList(), call.Target,
			reportIndex);
		// With no table part selected, the table binding is saved only when the target already has one to keep current.
		BindingTarget? table = tableParts.Count == 0
			? ChooseNamed(entity, TableSchema, call.Target, tableIndex)
			: ChooseBinding(entity, TableSchema, tableParts.Select(part => part.Id).ToList(), call.Target, tableIndex);
		List<Guid> reportIds = MergeIds(report, printables.Select(row => row.Id), entity, ReportSchema, warnings);
		Projection reportProjection = Project(report, call.Package, ReportColumns, ReportForceColumns, warnings);
		TablePlan? tablePlan = null;
		if (table is not null) {
			List<Guid> tableIds = MergeIds(table, tableParts.Select(part => part.Id), entity, TableSchema, warnings);
			if (tableIds.Count > 0) {
				tablePlan = new TablePlan(table, tableIds,
					Project(table, call.Package, TableColumns, TableColumns, warnings));
			}
		}
		return new EntityPlan(entity, printables, tableParts, report, reportIds, reportProjection, tablePlan);
	}

	private BindingTarget ChooseBinding(string entity, string schemaName, IReadOnlyList<Guid> selectedIds,
		PrintablePackageInfo target, BindingIndex index) {
		List<PrintableSchemaBinding> holding = index.TargetBindingsHolding(target.UId, selectedIds);
		if (holding.Count > 1) {
			throw Refuse(
				$"The selected rows of entity '{entity}' are split across bindings {Quote(holding.Select(binding => binding.Name))} "
				+ $"of schema '{schemaName}' in package '{target.Name}'. Merge them into one binding, or bind the printables "
				+ "of each binding in a separate call.");
		}
		if (holding.Count == 1) {
			return new BindingTarget(holding[0].Name, schemaName, holding[0].UId, index.BoundIds(holding[0]));
		}
		BindingTarget? named = ChooseNamed(entity, schemaName, target, index);
		return named ?? new BindingTarget($"{schemaName}_{entity}", schemaName, null, []);
	}

	private BindingTarget? ChooseNamed(string entity, string schemaName, PrintablePackageInfo target, BindingIndex index) {
		string name = $"{schemaName}_{entity}";
		PackageDataBindingRef? existing = bindingWriter.FindBinding(target.UId, name);
		if (existing is null) {
			return null;
		}
		if (!string.Equals(existing.EntitySchemaName, schemaName, StringComparison.OrdinalIgnoreCase)) {
			throw Refuse(
				$"Package '{target.Name}' already has a binding '{name}' of schema '{existing.EntitySchemaName}'. Rename or "
				+ "delete that binding, then run the command again.");
		}
		return new BindingTarget(name, schemaName, existing.UId, index.BoundIds(
			new PrintableSchemaBinding(existing.UId, name, schemaName, target)));
	}

	private List<Guid> MergeIds(BindingTarget binding, IEnumerable<Guid> selectedIds, string entity, string schemaName,
		List<string> warnings) {
		List<Guid> ids = [.. binding.StoredIds];
		foreach (Guid id in selectedIds.Where(id => !ids.Contains(id))) {
			ids.Add(id);
		}
		if (binding.StoredIds.Count > 0) {
			IReadOnlyCollection<Guid> live = bindingWriter.FindExistingRowIds(schemaName, binding.StoredIds.ToList());
			List<Guid> gone = binding.StoredIds.Where(id => !live.Contains(id)).ToList();
			if (gone.Count > 0) {
				warnings.Add(
					$"Binding '{binding.Name}' of entity '{entity}' holds id(s) {Quote(gone)} that no longer exist on the "
					+ "environment; they stay bound and an install skips them.");
			}
		}
		return ids;
	}

	private void CheckColumns(PrintableCheckScope scope, IReadOnlyList<PrintableRow> printables,
		IReadOnlyList<PrintableTablePartRow> tableParts, IReadOnlyList<EntityPlan> plans, List<string> warnings) {
		PrintableColumnCheckSession session = new();
		List<string> errors = [];
		foreach (PrintableRow printable in printables) {
			List<PrintableTablePartRow> own = tableParts.Where(part => part.PrintableId == printable.Id).ToList();
			PrintableColumnCheckResult result = columnCheck.Check(scope, printable, own, referenceReader.Read(printable, own),
				session);
			errors.AddRange(result.Errors);
			warnings.AddRange(result.Warnings);
		}
		// Every column a save sends: the D5 columns and the ones a reused binding already stores.
		IEnumerable<(string Schema, IReadOnlyList<string> Columns)> bound = plans
			.Select(plan => (ReportSchema, plan.ReportProjection.Schema.ColumnNames))
			.Concat(plans.Where(plan => plan.Table is not null)
				.Select(plan => (TableSchema, plan.Table.Projection.Schema.ColumnNames)));
		foreach (IGrouping<string, (string Schema, IReadOnlyList<string> Columns)> schema in bound.GroupBy(entry =>
			entry.Schema)) {
			List<string> columns = schema.SelectMany(entry => entry.Columns)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			PrintableColumnCheckResult result = columnCheck.CheckBoundColumns(scope, schema.Key, columns, session);
			errors.AddRange(result.Errors);
			warnings.AddRange(result.Warnings);
		}
		if (errors.Count > 0) {
			throw Refuse(
				$"The printable(s) reference schemas or columns that package '{scope.Target.Name}' cannot reach through its "
				+ $"dependencies: {string.Join(" ", errors.Distinct(StringComparer.Ordinal))}");
		}
	}

	private void CheckModules(CallScope call, IReadOnlyList<PrintableRow> printables) {
		PrintablePackageInfo target = call.Target;
		List<PrintableRow> withModule = printables.Where(row => row.ModuleId is not null).ToList();
		if (withModule.Count == 0) {
			return;
		}
		Guid primaryColumnUId = bindingWriter.FetchSchema(ModuleSchema).SchemaColumns
			.First(column => string.Equals(column.Name, IdColumn, StringComparison.OrdinalIgnoreCase)).UId;
		IReadOnlyCollection<Guid> bound = reader.ReadSnapshotRowIds(ModuleSchema, primaryColumnUId, call.ClosureUIds);
		List<PrintableRow> unbound = withModule.Where(row => !bound.Contains(row.ModuleId.Value)).ToList();
		if (unbound.Count > 0) {
			throw Refuse(
				$"The module of printable(s) {string.Join(", ", unbound.Select(row => $"{Describe(row)} (module {row.ModuleId})"))} "
				+ $"is not bound in package '{target.Name}' or in a package it depends on, and the environment refuses to "
				+ "bind a row whose lookup it cannot deliver. Bind the SysModule row, or add a dependency on the package that "
				+ "binds it, then run the command again.");
		}
	}

	private Dictionary<Guid, string> ReadTemplateHashes(IReadOnlyList<PrintableRow> printables,
		CancellationToken cancellationToken) {
		Dictionary<Guid, string> hashes = [];
		List<PrintableRow> empty = [];
		List<string> notDocx = [];
		foreach (PrintableRow printable in printables) {
			cancellationToken.ThrowIfCancellationRequested();
			TemplateCheck check = CheckTemplate(printable, reader.ReadTemplate(printable.Id), hashes, quoteUntrusted: false);
			if (check.Verdict == TemplateVerdict.Empty) {
				empty.Add(printable);
			} else if (check.Verdict == TemplateVerdict.NotDocx) {
				notDocx.Add($"{Describe(printable)} starts with {check.Prefix}");
			}
		}
		if (empty.Count > 0) {
			throw Refuse(
				$"Printable(s) {Describe(empty)} have no template. Upload one with upload-printable-template, then run the "
				+ "command again.");
		}
		if (notDocx.Count > 0) {
			throw Refuse($"The template of printable(s) {string.Join("; ", notDocx)} is not a .docx document. Check it "
				+ "with download-printable-template, then run the command again.");
		}
		return hashes;
	}

	/// <summary>What <see cref="CheckTemplate"/> found in one template.</summary>
	private enum TemplateVerdict {
		/// <summary>A non-empty .docx document; its hash was added.</summary>
		Passed,
		/// <summary>No bytes.</summary>
		Empty,
		/// <summary>Bytes that are not a .docx document; <see cref="TemplateCheck.Prefix"/> quotes their start.</summary>
		NotDocx
	}

	/// <summary>The verdict on one template, and the quoted start of the bytes when it is not a .docx document.</summary>
	private sealed record TemplateCheck(TemplateVerdict Verdict, string? Prefix = null);

	/// <summary>
	/// Applies the template rule to one printable: a non-empty .docx document. Adds its hash when it passes. A template
	/// the caller did not select is quoted as untrusted text.
	/// </summary>
	private static TemplateCheck CheckTemplate(PrintableRow printable, byte[] template, Dictionary<Guid, string> hashes,
		bool quoteUntrusted) {
		if (template.Length == 0) {
			return new TemplateCheck(TemplateVerdict.Empty);
		}
		if (PrintableDocumentFormat.Detect(template) != PrintableDocumentFormat.Docx) {
			string prefix = PrintableDocumentFormat.QuotePrefix(template);
			return new TemplateCheck(TemplateVerdict.NotDocx,
				quoteUntrusted ? SensitiveErrorTextRedactor.RedactUntrustedOrNull(prefix) ?? prefix : prefix);
		}
		hashes[printable.Id] = PrintableDocumentFormat.Sha256(template);
		return new TemplateCheck(TemplateVerdict.Passed);
	}

	/// <summary>
	/// Gives each report binding the MS Word printables it already holds that the call did not select: the save
	/// re-snapshots them, so they are checked and listed like the selected ones. They are listed under the LAST plan
	/// that saves the binding, whose post-check sees the final snapshot. A held row of another type is re-saved as it is,
	/// with a warning. Ids that no longer exist are left out; the merge already warned about them.
	/// </summary>
	private List<EntityPlan> AttachCarried(List<EntityPlan> plans, IReadOnlyList<PrintableRow> selected,
		List<string> warnings) {
		HashSet<Guid> selectedIds = [.. selected.Select(row => row.Id)];
		List<Guid> heldIds = plans.SelectMany(plan => plan.ReportIds).Where(id => !selectedIds.Contains(id)).Distinct()
			.ToList();
		if (heldIds.Count == 0) {
			return plans;
		}
		Dictionary<Guid, PrintableRow> rows = reader.ReadPrintables(heldIds)
			.GroupBy(row => row.Id)
			.ToDictionary(group => group.Key, group => group.First());
		List<PrintableRow> otherType = rows.Values.Where(row => row.TypeId != MsWordTypeId).ToList();
		if (otherType.Count > 0) {
			warnings.Add($"Printable(s) {Describe(otherType)} are held by a binding this call re-saves but are not MS Word "
				+ "printables; they are re-saved as they are, without the template check.");
		}
		Dictionary<string, int> lastPlan = new(StringComparer.OrdinalIgnoreCase);
		for (int index = 0; index < plans.Count; index++) {
			lastPlan[plans[index].Report.Name] = index;
		}
		return plans.Select((plan, index) => plan with {
				Carried = lastPlan[plan.Report.Name] == index
					? plan.ReportIds
						.Where(id => !selectedIds.Contains(id) && rows.TryGetValue(id, out PrintableRow? row)
							&& row.TypeId == MsWordTypeId)
						.Select(id => rows[id])
						.ToList()
					: []
			})
			.ToList();
	}

	/// <summary>
	/// Applies the template rule of the selected printables to the carried ones, and adds their hashes for the
	/// post-check. A carried printable with no template or a non-.docx one refuses the call: saving the binding would
	/// ship it again and an install would update it.
	/// </summary>
	private void ReadCarriedTemplateHashes(IReadOnlyList<EntityPlan> plans, Dictionary<Guid, string> hashes,
		CancellationToken cancellationToken) {
		List<string> problems = [];
		List<string> bindings = [];
		foreach (EntityPlan plan in plans.Where(plan => plan.Carried.Count > 0)) {
			List<string> planProblems = plan.Carried
				.Select(printable => CheckCarriedTemplate(plan, printable, hashes, cancellationToken))
				.OfType<string>()
				.ToList();
			if (planProblems.Count > 0) {
				problems.AddRange(planProblems);
				bindings.Add(plan.Report.Name);
			}
		}
		if (problems.Count > 0) {
			throw Refuse(
				$"Binding(s) {Quote(bindings)} also hold printables this call did not select. Saving the binding ships them "
				+ "again and an install updates them, but their template is missing or not a .docx document: "
				+ $"{string.Join("; ", problems)}. Upload a .docx template to each with upload-printable-template, or take "
				+ "them out of the package (delete the binding pair with delete-data-binding-db, then bind the printables "
				+ "to keep again), then run the command again.");
		}
	}

	/// <summary>Reads and checks the template of one carried printable.</summary>
	/// <returns><see langword="null"/> when it passes; otherwise the problem, naming the printable.</returns>
	private string? CheckCarriedTemplate(EntityPlan plan, PrintableRow printable, Dictionary<Guid, string> hashes,
		CancellationToken cancellationToken) {
		cancellationToken.ThrowIfCancellationRequested();
		byte[] template;
		try {
			template = reader.ReadTemplate(printable.Id);
		} catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException) {
			throw Refuse($"The template of printable {Describe(printable)}, which binding '{plan.Report.Name}' already "
				+ $"holds and this call would save again, could not be read: {DescribeCause(exception)}.");
		}
		TemplateCheck check = CheckTemplate(printable, template, hashes, quoteUntrusted: true);
		return check.Verdict switch {
			TemplateVerdict.Passed => null,
			TemplateVerdict.Empty => $"{Describe(printable)} has no template",
			_ => $"{Describe(printable)} starts with {check.Prefix}"
		};
	}

	private EntityPrintableBinding SaveEntity(CallScope call, EntityPlan plan, Dictionary<Guid, string> templateHashes,
		IReadOnlyDictionary<Guid, PrintableRow> checkedRows, IReadOnlyList<EntityPrintableBinding> completed,
		IReadOnlyList<string> dependenciesBefore) {
		PackageRef package = call.Package;
		SaveTracker tracker = new(plan, completed, call.Warnings);
		try {
			DataBindingDbSchema reportSchema = plan.ReportProjection.Schema;
			tracker.Step = SaveStep.Report;
			Guid reportUId = Save(plan.Report, package, reportSchema, plan.ReportIds, plan.ReportProjection.Policy, tracker,
				isReport: true);
			VerifySaved(package, plan.Report.Name, reportUId, reportSchema);

			if (plan.Table is { } table) {
				tracker.Step = SaveStep.Table;
				Guid tableUId = Save(table.Binding, package, table.Projection.Schema, table.Ids, table.Projection.Policy,
					tracker, isReport: false);
				VerifySaved(package, table.Binding.Name, tableUId, table.Projection.Schema);
			}

			tracker.Step = SaveStep.PostCheck;
			PrintableBindingSnapshot reportSnapshot = reader.ReadSnapshot(package.Name, plan.Report.Name,
				ColumnUId(reportSchema, IdColumn), ColumnUId(reportSchema, FileColumn));
			CheckReportSnapshot(plan, reportSnapshot, templateHashes, checkedRows);
			PrintableBindingSnapshot? tableSnapshot = null;
			if (plan.Table is { } checkedTable) {
				tableSnapshot = reader.ReadSnapshot(package.Name, checkedTable.Binding.Name,
					ColumnUId(checkedTable.Projection.Schema, IdColumn), Guid.Empty);
				List<PrintableTablePartRow> unbound = plan.TableParts.Where(part => !tableSnapshot.RowIds.Contains(part.Id)).ToList();
				if (unbound.Count > 0) {
					throw new PostCheckException(
						$"table part(s) {Quote(unbound.Select(part => $"{part.Name} ({part.Id})"))} are not in the snapshot of "
						+ $"binding '{checkedTable.Binding.Name}'");
				}
			}
			return new EntityPrintableBinding(plan.Entity, plan.Report.Name, plan.Table?.Binding.Name,
				plan.Printables.Select(row => new BoundPrintable(row.Id, row.Caption,
					plan.TableParts.Count(part => part.PrintableId == row.Id), reportSnapshot.FileHashes[row.Id])).ToList(),
				plan.ReportIds.Count, FormatModifiedOn(reportSnapshot.ModifiedOnUtc),
				FormatModifiedOn(tableSnapshot?.ModifiedOnUtc)) {
				CarriedPrintables = plan.Carried
					.Select(row => new CarriedPrintable(row.Id, row.Caption, reportSnapshot.FileHashes[row.Id])).ToList()
			};
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			throw Fail(tracker, package, exception, call.Target, dependenciesBefore);
		}
	}

	private Guid Save(BindingTarget binding, PackageRef package, DataBindingDbSchema schema, IReadOnlyList<Guid> ids,
		DataBindingColumnPolicy policy, SaveTracker tracker, bool isReport) {
		tracker.AnySaveSent = true;
		Guid uid = bindingWriter.SaveBindingWithInstallType(package, binding.Name,
			new DataBindingContent(binding.SchemaName, schema, ids.Select(id => id.ToString()).ToList()), binding.ExistingUId,
			policy, EditableInstallType, tracker.Warnings);
		if (binding.ExistingUId is null) {
			if (isReport) {
				tracker.ReportCreatedUId = uid;
			} else {
				tracker.TableCreatedUId = uid;
			}
		}
		if (isReport) {
			tracker.ReportSaved = true;
		} else {
			tracker.TableSaved = true;
		}
		return uid;
	}

	/// <summary>Builds the column set of a save: the D5 columns plus the columns the binding already stores, with key
	/// <c>Id</c>, the D5 marks on the D5 columns and the stored marks on the others.</summary>
	private Projection Project(BindingTarget binding, PackageRef package, IReadOnlyList<string> columns,
		IReadOnlyList<string> forceColumns, List<string> warnings) {
		DataBindingDbSchema runtime = bindingWriter.FetchSchema(binding.SchemaName);
		StoredBindingShape? stored = binding.ExistingUId is { } uid ? bindingWriter.ReadStoredShape(package, uid) : null;
		HashSet<string> d5 = new([IdColumn, .. columns], StringComparer.OrdinalIgnoreCase);
		Dictionary<Guid, DataBindingSchemaColumn> projected = [];
		HashSet<string> keptForce = new(StringComparer.OrdinalIgnoreCase);
		List<string> dropped = ProjectStoredColumns(binding, runtime, stored, d5, projected, keptForce);
		AddRequiredColumns(binding, package, runtime, d5, projected, warnings);
		if (dropped.Count > 0) {
			warnings.Add($"Binding '{binding.Name}': column(s) {Quote(dropped)} were dropped from the binding.");
		}
		if (stored is not null) {
			ReportResetSettings(binding, stored, d5, forceColumns, warnings);
		}
		List<DataBindingSchemaColumn> ordered = runtime.SchemaColumns
			.Where(column => projected.ContainsKey(column.UId))
			.Select(column => projected[column.UId])
			.ToList();
		DataBindingColumnPolicy policy = new([IdColumn],
			forceColumns.Concat(keptForce).Distinct(StringComparer.OrdinalIgnoreCase)
				.Where(name => ordered.Any(column => string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase)))
				.ToList());
		return new Projection(new DataBindingDbSchema(runtime.EntitySchemaUId, runtime.SchemaName,
			ordered.Select(column => column.Name).ToList(), ordered), policy);
	}

	/// <summary>Projects the stored columns that still exist and may be bound; returns the names of the dropped ones.</summary>
	private static List<string> ProjectStoredColumns(BindingTarget binding, DataBindingDbSchema runtime,
		StoredBindingShape? stored, HashSet<string> d5, Dictionary<Guid, DataBindingSchemaColumn> projected,
		HashSet<string> keptForce) {
		List<string> dropped = [];
		foreach (StoredBindingColumn column in stored?.Columns ?? []) {
			DataBindingSchemaColumn? runtimeColumn = DataBindingColumnRules.FindRuntimeColumn(runtime.SchemaColumns, column);
			if (runtimeColumn is null || NeverBoundColumns.Contains(runtimeColumn.Name, StringComparer.OrdinalIgnoreCase)) {
				dropped.Add(runtimeColumn?.Name ?? DescribeStoredColumn(column));
				continue;
			}
			RefuseSecret(runtimeColumn, binding.Name);
			projected[runtimeColumn.UId] = column.DataValueTypeUId == Guid.Empty
				? runtimeColumn
				: runtimeColumn with { TemplateDataTypeValueUId = column.DataValueTypeUId };
			if (column.IsForceUpdate && !d5.Contains(runtimeColumn.Name)) {
				keptForce.Add(runtimeColumn.Name);
			}
		}
		return dropped;
	}

	private static string DescribeStoredColumn(StoredBindingColumn column) =>
		string.IsNullOrWhiteSpace(column.Name) ? column.UId.ToString() : column.Name;

	/// <summary>Adds the columns the binding always carries (D5) that the stored shape did not already project.</summary>
	private void AddRequiredColumns(BindingTarget binding, PackageRef package, DataBindingDbSchema runtime,
		HashSet<string> d5, Dictionary<Guid, DataBindingSchemaColumn> projected, List<string> warnings) {
		foreach (string name in d5) {
			DataBindingSchemaColumn runtimeColumn = runtime.SchemaColumns.FirstOrDefault(column =>
					string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase))
				?? throw Refuse($"Schema '{binding.SchemaName}' has no column '{name}' on this environment.");
			if (projected.ContainsKey(runtimeColumn.UId)) {
				continue;
			}
			RefuseSecret(runtimeColumn, binding.Name);
			DataBindingSchemaColumn withType = DataBindingColumnRules.WithBinaryColumnType(binaryColumnTypeResolver,
				binding.SchemaName, package, runtimeColumn, warnings.Add);
			// Called for its refusal of a type a binding cannot carry; the planning catch makes it a refusal.
			_ = PackageDataBindingWriter.ResolveBindingDataTypeValueUId(withType);
			projected[withType.UId] = withType;
		}
	}

	private static void ReportResetSettings(BindingTarget binding, StoredBindingShape stored,
		HashSet<string> d5Columns, IReadOnlyList<string> forceColumns, List<string> warnings) {
		if (stored.InstallType != EditableInstallType) {
			warnings.Add($"Binding '{binding.Name}' had install type {stored.InstallType}; it is now {EditableInstallType}.");
		}
		List<string> keys = stored.Columns.Where(column => column.IsKey).Select(column => column.Name).ToList();
		if (keys.Count > 0 && !(keys.Count == 1 && string.Equals(keys[0], IdColumn, StringComparison.OrdinalIgnoreCase))) {
			warnings.Add($"Binding '{binding.Name}' keyed on {Quote(keys)}; it now keys on Id.");
		}
		List<string> marked = forceColumns.Where(name => !stored.Columns.Any(column =>
			column.IsForceUpdate && string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase))).ToList();
		if (marked.Count > 0) {
			warnings.Add($"Binding '{binding.Name}': column(s) {Quote(marked)} are now updated on install.");
		}
		List<string> unmarked = stored.Columns
			.Where(column => column.IsForceUpdate && d5Columns.Contains(column.Name)
				&& !forceColumns.Contains(column.Name, StringComparer.OrdinalIgnoreCase))
			.Select(column => column.Name).ToList();
		if (unmarked.Count > 0) {
			warnings.Add($"Binding '{binding.Name}': column(s) {Quote(unmarked)} are no longer updated on install.");
		}
	}

	/// <summary>Refuses a hash or a secret column before any save, with the call's refusal suffix.</summary>
	private static void RefuseSecret(DataBindingSchemaColumn column, string bindingName) {
		try {
			DataBindingColumnRules.ThrowIfSecret(column, bindingName);
		} catch (InvalidOperationException exception) {
			throw Refuse(exception.Message);
		}
	}

	private void VerifySaved(PackageRef package, string bindingName, Guid bindingUId, DataBindingDbSchema schema) {
		StoredBindingShape? saved = bindingWriter.ReadStoredShape(package, bindingUId);
		if (saved is null) {
			throw new PostCheckException($"binding '{bindingName}' was saved, but its registration was not found when it was read back");
		}
		List<string> missing = DataBindingColumnRules.MissingStoredColumns(saved, schema);
		if (missing.Count > 0) {
			throw new PostCheckException($"binding '{bindingName}' was saved, but column(s) {Quote(missing)} are not stored");
		}
	}

	private static void CheckReportSnapshot(EntityPlan plan, PrintableBindingSnapshot snapshot,
		Dictionary<Guid, string> templateHashes, IReadOnlyDictionary<Guid, PrintableRow> checkedRows) {
		foreach (PrintableRow printable in plan.Printables.Concat(plan.Carried)) {
			if (!snapshot.RowIds.Contains(printable.Id)) {
				throw new PostCheckException(
					$"printable {Describe(printable)} is not in the snapshot of binding '{plan.Report.Name}'");
			}
			if (!snapshot.FileHashes.TryGetValue(printable.Id, out string? stored)) {
				throw new PostCheckException(
					$"the snapshot of binding '{plan.Report.Name}' holds no template file for printable {Describe(printable)}");
			}
			if (!string.Equals(stored, templateHashes[printable.Id], StringComparison.OrdinalIgnoreCase)) {
				throw new PostCheckException(
					$"the template of printable {Describe(printable)} changed during the run; run again");
			}
		}
		// A binding two entities share is saved once per entity: this save re-snapshots the rows an earlier plan checked.
		HashSet<Guid> own = [.. plan.Printables.Concat(plan.Carried).Select(row => row.Id)];
		foreach (Guid id in plan.ReportIds.Where(id => !own.Contains(id) && templateHashes.ContainsKey(id))) {
			if (!snapshot.FileHashes.TryGetValue(id, out string? stored)
				|| !string.Equals(stored, templateHashes[id], StringComparison.OrdinalIgnoreCase)) {
				string printable = checkedRows.TryGetValue(id, out PrintableRow? row) ? Describe(row) : $"'{id}'";
				throw new PostCheckException(
					$"the template of printable {printable} changed during the run; run again");
			}
		}
	}

	/// <summary>Builds the failure of a save step: deletes what this call created, names what stays, and lists the
	/// dependency difference.</summary>
	private PrintableBindingException Fail(SaveTracker tracker, PackageRef package, Exception exception,
		PrintablePackageInfo target, IReadOnlyList<string> dependenciesBefore) {
		string cause = DescribeCause(exception);
		List<string> parts = [];
		string? lead = exception.Message.Contains(AutoAddDependenciesException, StringComparison.OrdinalIgnoreCase)
			? $"The environment refused to add the package dependencies binding '{CurrentBinding(tracker)}' needs: {cause}."
			: null;
		parts.Add(lead ?? $"Binding '{CurrentBinding(tracker)}' of package '{package.Name}' failed at {DescribeStep(tracker.Step)}: {cause}.");

		DeleteCreated(tracker, package, parts);
		string? unclear = DescribeUnclearSave(tracker, package);
		if (unclear is not null) {
			parts.Add(unclear);
		}
		string? kept = DescribeKeptSaved(tracker);
		if (kept is not null) {
			parts.Add(kept);
		}
		if (tracker.Completed.Count > 0) {
			parts.Add($"The bindings of entity(ies) {Quote(tracker.Completed.Select(binding => binding.Entity))} were saved "
				+ "completely.");
		}
		parts.Add(DescribeDependencyChange(target, dependenciesBefore, tracker));
		List<string> warnings = tracker.Warnings.Distinct(StringComparer.Ordinal).ToList();
		if (warnings.Count > 0) {
			parts.Add($"Warnings so far: {string.Join(" ", warnings)}");
		}
		return new PrintableBindingException(string.Join(" ", parts.Where(part => !string.IsNullOrEmpty(part))));
	}

	/// <summary>Deletes the bindings this call created and adds to <paramref name="parts"/> what was deleted, what was
	/// already gone and what could not be deleted.</summary>
	private void DeleteCreated(SaveTracker tracker, PackageRef package, List<string> parts) {
		EntityPlan plan = tracker.Plan;
		List<string> deleted = [];
		List<string> gone = [];
		List<string> deleteFailures = [];
		if (tracker.TableCreatedUId is { } tableUId && plan.Table is not null) {
			TryDelete(package, plan.Table.Binding.Name, tableUId, deleted, gone, deleteFailures);
		}
		if (tracker.ReportCreatedUId is { } reportUId) {
			TryDelete(package, plan.Report.Name, reportUId, deleted, gone, deleteFailures);
		}
		if (deleted.Count > 0) {
			parts.Add($"Binding(s) {Quote(deleted)} created by this call were deleted.");
		}
		if (gone.Count > 0) {
			parts.Add($"Binding(s) {Quote(gone)} created by this call were no longer in the package, so nothing was deleted.");
		}
		if (deleteFailures.Count > 0) {
			parts.Add($"Deleting what this call created failed too: {string.Join("; ", deleteFailures)}. Delete it with "
				+ $"delete-data-binding-db --package {package.Name} --binding-name <name>. {DoNotExport}");
		}
	}

	/// <summary>Names the bindings that existed before, were saved and so were kept; null when there are none.</summary>
	private static string? DescribeKeptSaved(SaveTracker tracker) {
		EntityPlan plan = tracker.Plan;
		List<string> keptSaved = [];
		if (tracker.ReportSaved && tracker.ReportCreatedUId is null) {
			keptSaved.Add(plan.Report.Name);
		}
		if (tracker.TableSaved && tracker.TableCreatedUId is null && plan.Table is not null) {
			keptSaved.Add(plan.Table.Binding.Name);
		}
		if (keptSaved.Count == 0) {
			return null;
		}
		string notSaved = plan.Table is not null && !tracker.TableSaved
			? $"; binding '{plan.Table.Binding.Name}' was not saved"
			: string.Empty;
		return $"Binding(s) {Quote(keptSaved)} existed before and were saved, so they were kept{notSaved}. {DoNotExport}";
	}

	/// <summary>Deletes a binding this call created, but only while the package still registers it under the UId the
	/// save returned: another run may have replaced it since.</summary>
	private void TryDelete(PackageRef package, string bindingName, Guid createdUId, List<string> deleted,
		List<string> gone, List<string> failures) {
		try {
			PackageDataBindingRef? current = bindingWriter.FindBinding(package.UId, bindingName);
			if (current is null) {
				gone.Add(bindingName);
				return;
			}
			if (current.UId != createdUId) {
				failures.Add($"binding '{bindingName}' is no longer the one this call created (UId {createdUId}), so it was "
					+ "not deleted");
				return;
			}
			bindingWriter.DeleteBinding(package, bindingName);
			deleted.Add(bindingName);
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			failures.Add($"binding '{bindingName}': {exception.Message}");
		}
	}

	/// <summary>
	/// Names a binding whose create save failed but which the package registers now: the save may have been committed
	/// before its answer was lost, so the binding is reported, not deleted.
	/// </summary>
	private string? DescribeUnclearSave(SaveTracker tracker, PackageRef package) {
		BindingTarget? pending = tracker.Step switch {
			SaveStep.Report when !tracker.ReportSaved => tracker.Plan.Report,
			SaveStep.Table when !tracker.TableSaved => tracker.Plan.Table?.Binding,
			_ => null
		};
		if (pending is not { ExistingUId: null }) {
			return null;
		}
		try {
			if (bindingWriter.FindBinding(package.UId, pending.Name) is null) {
				return null;
			}
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			return $"Whether binding '{pending.Name}' was created could not be read: {exception.Message}. {DoNotExport}";
		}
		return $"Binding '{pending.Name}' exists in package '{package.Name}' now: its save may have been committed before the "
			+ $"failure. Run the command again, or delete it with delete-data-binding-db --package {package.Name} "
			+ $"--binding-name {pending.Name}. {DoNotExport}";
	}

	private string DescribeDependencyChange(PrintablePackageInfo target, IReadOnlyList<string> before, SaveTracker tracker) {
		IReadOnlyList<string> after;
		try {
			after = reader.ReadDirectDependencyNames(target.UId);
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			return $"The package dependencies could not be read after the failure: {exception.Message}";
		}
		(List<string> added, List<string> removed) = DiffDependencies(before, after);
		if (added.Count == 0 && removed.Count == 0) {
			return tracker.AnySaveSent || tracker.Completed.Count > 0 ? "No package dependency changed." : NothingChanged;
		}
		List<string> change = [];
		if (added.Count > 0) {
			change.Add($"added {Quote(added)}");
		}
		if (removed.Count > 0) {
			change.Add($"removed {Quote(removed)}");
		}
		return $"The environment changed the dependencies of '{target.Name}': {string.Join("; ", change)}.";
	}

	private static (List<string> Added, List<string> Removed) DiffDependencies(IReadOnlyList<string> before,
		IReadOnlyList<string> after) =>
		(after.Except(before, StringComparer.OrdinalIgnoreCase).ToList(),
			before.Except(after, StringComparer.OrdinalIgnoreCase).ToList());

	private static string CurrentBinding(SaveTracker tracker) =>
		tracker.Step == SaveStep.Table && tracker.Plan.Table is not null ? tracker.Plan.Table.Binding.Name : tracker.Plan.Report.Name;

	private static string DescribeStep(SaveStep step) => step switch {
		SaveStep.Report => "the save of the printables",
		SaveStep.Table => "the save of the table parts",
		SaveStep.PostCheck => "the check after the saves",
		_ => "the preparation of the save"
	};

	private static string DescribeCause(Exception exception) => exception.Message.TrimEnd('.');

	private static Guid ColumnUId(DataBindingDbSchema schema, string name) =>
		schema.SchemaColumns.FirstOrDefault(column => string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase))?.UId
		?? Guid.Empty;

	/// <summary>Formats a descriptor's <c>ModifiedOnUtc</c> (<c>/Date(ms)/</c>, as the package export writes it) as an
	/// ISO 8601 UTC time; any other value is returned as it is.</summary>
	internal static string? FormatModifiedOn(string? raw) {
		if (string.IsNullOrWhiteSpace(raw)) {
			return raw;
		}
		Match match = Regex.Match(raw, @"^/Date\((-?\d+)([+-]\d{4})?\)/$", RegexOptions.None, TimeSpan.FromSeconds(1));
		return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign,
			CultureInfo.InvariantCulture, out long milliseconds)
			? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime
				.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
			: raw;
	}


	private static PrintableBindingException Refuse(string message) => new($"{message} {NothingChanged}");

	private static string Describe(PrintableRow row) => $"'{row.Caption}' ({row.Id})";

	private static string Describe(IEnumerable<PrintableRow> rows) => string.Join(", ", rows.Select(Describe));

	private static string Quote<T>(IEnumerable<T> values) => string.Join(", ", values.Select(value => $"'{value}'"));

	private sealed record Placement(PrintablePackageInfo? EditableOwner, IReadOnlyList<PrintablePackageInfo> NonEditableOnly);

	/// <summary>
	/// Gives every plan that saves through the same binding the union of the ids those plans send. One stored binding
	/// can hold printables of several entities; each plan is built from the ids stored before the call, so without the
	/// union the later save would drop the ids the earlier save added.
	/// </summary>
	private static List<EntityPlan> ShareBindingIds(List<EntityPlan> plans) {
		Dictionary<string, List<Guid>> reportIds = Union(plans.Select(plan => (plan.Report, plan.ReportIds)));
		Dictionary<string, List<Guid>> tableIds = Union(plans
			.Where(plan => plan.Table is not null)
			.Select(plan => (plan.Table.Binding, plan.Table.Ids)));
		return plans.Select(plan => plan with {
				ReportIds = reportIds[plan.Report.Name],
				Table = plan.Table is null ? null : plan.Table with { Ids = tableIds[plan.Table.Binding.Name] }
			})
			.ToList();

		static Dictionary<string, List<Guid>> Union(IEnumerable<(BindingTarget Binding, IReadOnlyList<Guid> Ids)> entries) {
			Dictionary<string, List<Guid>> result = new(StringComparer.OrdinalIgnoreCase);
			foreach ((BindingTarget binding, IReadOnlyList<Guid> ids) in entries) {
				if (!result.TryGetValue(binding.Name, out List<Guid>? union)) {
					union = [];
					result[binding.Name] = union;
				}
				union.AddRange(ids.Where(id => !union.Contains(id)));
			}
			return result;
		}
	}

	private sealed record BindingTarget(string Name, string SchemaName, Guid? ExistingUId, IReadOnlyCollection<Guid> StoredIds);

	/// <summary>The state one call shares across its steps.</summary>
	/// <param name="Target">The target package.</param>
	/// <param name="Package">The target as the binding writer addresses it.</param>
	/// <param name="SystemMaintainer">The <c>Maintainer</c> system setting, read once.</param>
	/// <param name="ClosureUIds">The target and every package it depends on.</param>
	/// <param name="Warnings">The warnings the receipt returns.</param>
	private sealed record CallScope(PrintablePackageInfo Target, PackageRef Package, string? SystemMaintainer,
		HashSet<Guid> ClosureUIds, List<string> Warnings);

	private sealed record EntityPlan(
		string Entity,
		IReadOnlyList<PrintableRow> Printables,
		IReadOnlyList<PrintableTablePartRow> TableParts,
		BindingTarget Report,
		IReadOnlyList<Guid> ReportIds,
		Projection ReportProjection,
		TablePlan? Table) {

		/// <summary>The printables the report binding already holds that the call did not select.</summary>
		public IReadOnlyList<PrintableRow> Carried { get; init; } = [];
	}

	/// <summary>The table binding of an entity: absent when the entity has no table part to bind.</summary>
	private sealed record TablePlan(BindingTarget Binding, IReadOnlyList<Guid> Ids, Projection Projection);

	private sealed record Projection(DataBindingDbSchema Schema, DataBindingColumnPolicy Policy);

	private enum SaveStep { Prepare, Report, Table, PostCheck }

	private sealed class SaveTracker(EntityPlan plan, IReadOnlyList<EntityPrintableBinding> completed,
		List<string> warnings) {
		public EntityPlan Plan { get; } = plan;
		/// <summary>The call's warnings; the saves add the environment's own save warnings here.</summary>
		public List<string> Warnings { get; } = warnings;
		public IReadOnlyList<EntityPrintableBinding> Completed { get; } = [.. completed];
		public SaveStep Step { get; set; } = SaveStep.Prepare;
		public bool AnySaveSent { get; set; }
		/// <summary>The UId of the report binding this call created; <see langword="null"/> when it reused one.</summary>
		public Guid? ReportCreatedUId { get; set; }
		/// <summary>The UId of the table binding this call created; <see langword="null"/> when it reused one.</summary>
		public Guid? TableCreatedUId { get; set; }
		public bool ReportSaved { get; set; }
		public bool TableSaved { get; set; }
	}

	private sealed class PostCheckException(string message) : InvalidOperationException(message);

	/// <summary>The bindings of one schema with their bound ids, read once per call.</summary>
	private sealed class BindingIndex(IPrintableBindingReader reader, IReadOnlyList<PrintableSchemaBinding> bindings) {
		private readonly Dictionary<Guid, IReadOnlyCollection<Guid>> _boundIds = [];

		public IReadOnlyCollection<Guid> BoundIds(PrintableSchemaBinding binding) {
			if (!_boundIds.TryGetValue(binding.UId, out IReadOnlyCollection<Guid>? ids)) {
				ids = reader.ReadBoundIds(binding);
				_boundIds[binding.UId] = ids;
			}
			return ids;
		}

		public IEnumerable<PrintablePackageInfo> PackagesHolding(Guid rowId) =>
			bindings.Where(binding => BoundIds(binding).Contains(rowId)).Select(binding => binding.Package);

		public List<PrintableSchemaBinding> TargetBindingsHolding(Guid packageUId, IReadOnlyCollection<Guid> ids) =>
			bindings.Where(binding => binding.Package.UId == packageUId && BoundIds(binding).Any(id => ids.Contains(id)))
				.ToList();
	}
}

/// <summary>CLI adapter of <see cref="IPrintableBinder"/>.</summary>
public sealed class BindPrintableCommand(IPrintableBinder binder, ILogger logger) : Command<BindPrintableOptions> {

	/// <summary>Prints the receipt with quotes and non-ASCII text as they are, not escaped.</summary>
	private static readonly JsonSerializerOptions ReceiptJsonOptions = new() {
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <inheritdoc />
	public override int Execute(BindPrintableOptions options) {
		try {
			logger.WriteInfo(JsonSerializer.Serialize(Bind(options), ReceiptJsonOptions));
			return 0;
		} catch (InvalidOperationException exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}

	/// <summary>Runs the binding for the CLI and the MCP tool.</summary>
	/// <remarks>The receipt carries the saves' own warnings - the environment's save warnings and the file system
	/// development mode warning - so a caller that reads only the receipt still sees them.</remarks>
	/// <param name="options">The options.</param>
	/// <returns>What was saved.</returns>
	public PrintableBindingReceipt Bind(BindPrintableOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		return binder.Bind(new BindPrintableRequest(options.PackageName, (options.PrintableIds ?? []).ToList(),
			options.EntityName));
	}
}
