using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>
/// Identity of a package data binding that already exists in the remote environment.
/// </summary>
/// <param name="UId">The <c>SysPackageSchemaData</c> record UId a re-save must reuse.</param>
/// <param name="EntitySchemaName">Name of the entity schema the binding delivers, as the environment reports it.</param>
public sealed record PackageDataBindingRef(Guid UId, string EntitySchemaName);

/// <summary>
/// Reads and writes Creatio package data bindings (<c>SysPackageSchemaData</c>) in a remote environment.
/// Owns everything that is the same for every binding regardless of what it delivers: resolving the target
/// package, resolving and projecting the runtime entity schema, finding an existing binding so a re-save
/// updates it in place, posting SaveSchema, and deleting a binding without touching the rows it delivered.
/// </summary>
/// <remarks>
/// Deliberately knows nothing about which rows belong in a binding or when a name collision matters:
/// choosing rows, install-time matching policies, and collision handling belong to the callers above it.
/// This contract takes no CLI options type and parses no JSON payload, so it is callable from ordinary typed
/// code as well as from a command that parsed its arguments first.
/// </remarks>
internal interface IPackageDataBindingWriter {

	/// <summary>
	/// Resolves a package name to the UId and canonical name the binding endpoints need. A locked package is
	/// not refused here: the binding write is this caller's only effect on the environment, so whether the
	/// package accepts it is left to the write rather than pre-judged by an extra read.
	/// </summary>
	/// <param name="packageName">Name of a package installed in the remote environment.</param>
	/// <returns>The resolved package identity.</returns>
	/// <exception cref="InvalidOperationException">
	/// Thrown when <paramref name="packageName"/> is blank — a binding is always written into a package the
	/// caller chose, never into an environment-level default — and when the name resolves to no usable target.
	/// </exception>
	PackageRef ResolvePackage(string packageName);

	/// <summary>
	/// Fetches an entity schema's full runtime column set.
	/// </summary>
	/// <param name="schemaName">Name of the entity schema.</param>
	/// <returns>The schema descriptor carrying every runtime column.</returns>
	DataBindingDbSchema FetchSchema(string schemaName);

	/// <summary>
	/// Fetches an entity schema and reduces it to <paramref name="columnNames"/>, requiring every requested
	/// column to be present. Projections are cached per writer instance, so one command run that delivers
	/// several folders from the same projection fetches the runtime schema once.
	/// </summary>
	/// <param name="schemaName">Name of the entity schema.</param>
	/// <param name="columnNames">The columns the binding must deliver.</param>
	/// <returns>The schema descriptor reduced to the requested columns.</returns>
	/// <exception cref="InvalidOperationException">
	/// Thrown when the environment's schema lacks any requested column. A silently reduced projection is
	/// never acceptable: dropping a key column degrades a natural-key binding into a wildcard that
	/// force-updates every row of the entity on the install target, and dropping a value column ships an
	/// empty snapshot. Both failures are invisible until install, so an absent column is a hard error.
	/// </exception>
	DataBindingDbSchema ProjectSchema(string schemaName, IReadOnlyCollection<string> columnNames);

	/// <summary>
	/// Reads the registration of <paramref name="bindingName"/> in the package, with the entity schema it
	/// delivers, so a re-save updates it in place and a caller can detect a name collision with a binding it
	/// does not own.
	/// </summary>
	/// <param name="packageUId">UId of the package that owns the binding.</param>
	/// <param name="bindingName">The binding folder name.</param>
	/// <returns>The existing binding, or <see langword="null"/> when the package has no binding by that name.</returns>
	/// <exception cref="InvalidOperationException">
	/// Thrown when the name has more than one registration in the package — a re-save could not tell which one
	/// to update — or when the registration carries no reusable UId, which would make a re-save register a
	/// second binding under the same name instead of updating the one that is already there.
	/// </exception>
	PackageDataBindingRef FindBinding(Guid packageUId, string bindingName);

	/// <summary>
	/// Creates or refreshes a binding: posts SaveSchema with the desired bound-record set under
	/// <paramref name="existingBindingUId"/> when one was found, or as a new registration otherwise.
	/// Passing a reduced <paramref name="boundRecordIds"/> set drops rows from the binding; an empty set is
	/// not how a binding is removed — use <see cref="DeleteBinding"/> for that.
	/// </summary>
	/// <remarks>
	/// The platform saves the binding to the database only. When file system development mode is enabled,
	/// or its state cannot be read, a warning is logged after the save naming the package folder on disk
	/// that does not have the change and the command that writes it there (<c>pkg-to-file-system</c>).
	/// The warning never fails the save.
	/// <para>
	/// SaveSchema replaces a binding's whole column description and install type. A re-save of an existing
	/// binding therefore keeps what the binding stores (see <see cref="ReadStoredShape"/>): its install type
	/// always, and, without an explicit <paramref name="columnPolicy"/>, its key and "update on install" marks.
	/// Without that, a row upsert into a binding written by the case designer or the case tools would silently
	/// drop the mark that makes an install rename the value on the target environment.
	/// </para>
	/// </remarks>
	/// <param name="package">The package that receives the binding.</param>
	/// <param name="bindingName">The binding folder name.</param>
	/// <param name="entitySchemaName">Name of the entity schema the binding delivers.</param>
	/// <param name="schema">The projected schema describing the columns the binding delivers.</param>
	/// <param name="boundRecordIds">Ids of the rows the binding delivers.</param>
	/// <param name="existingBindingUId">UId of the binding to update in place, or null to create one.</param>
	/// <param name="columnPolicy">
	/// Optional install-time matching policy. Omit it for rows whose Ids the install target shares; supply
	/// one to deliver an environment-random row by its natural key. Omitting it on a re-save keeps the stored
	/// marks rather than resetting them.
	/// </param>
	/// <returns>The UId of the saved binding: <paramref name="existingBindingUId"/>, or the UId of the new
	/// registration, so a caller can read back what the platform stored.</returns>
	/// <exception cref="InvalidOperationException">
	/// Thrown when the environment rejects the save, and when the delivered columns carry no key the install
	/// target could match the rows on — neither <c>Id</c> nor a <paramref name="columnPolicy"/> key column.
	/// </exception>
	Guid SaveBinding(
		PackageRef package,
		string bindingName,
		string entitySchemaName,
		DataBindingDbSchema schema,
		IReadOnlyList<string> boundRecordIds,
		Guid? existingBindingUId = null,
		DataBindingColumnPolicy columnPolicy = null);

	/// <summary>
	/// Creates or refreshes a binding like <see cref="SaveBinding"/>, with <paramref name="installType"/> instead of the
	/// stored install type, so a caller that owns the binding's settings can reset a reused binding.
	/// </summary>
	/// <param name="package">The package that receives the binding.</param>
	/// <param name="bindingName">The binding folder name.</param>
	/// <param name="content">The entity, the projected schema and the ids of the rows the binding delivers.</param>
	/// <param name="existingBindingUId">UId of the binding to update in place, or null to create one.</param>
	/// <param name="columnPolicy">The key and "update on install" marks to save.</param>
	/// <param name="installType">The install type to save.</param>
	/// <param name="warnings">Receives the warnings of the save (the environment's own save warning and the package
	/// folder warning) instead of the log, so the caller can return them with its result.</param>
	/// <returns>The UId of the saved binding.</returns>
	/// <exception cref="InvalidOperationException">Thrown when the environment rejects the save.</exception>
	Guid SaveBindingWithInstallType(
		PackageRef package,
		string bindingName,
		DataBindingContent content,
		Guid? existingBindingUId,
		DataBindingColumnPolicy columnPolicy,
		int installType,
		ICollection<string> warnings);

	/// <summary>
	/// Re-saves the existing binding <paramref name="bindingUId"/> with a stored shape the caller read with
	/// <see cref="ReadStoredShape"/> before it changed any row, so a failed read cannot leave a changed row behind
	/// a stale binding. Keeps the stored install type, key and "update on install" marks, as
	/// <see cref="SaveBinding"/> does without a column policy.
	/// </summary>
	/// <param name="package">The package that owns the binding.</param>
	/// <param name="bindingName">The binding folder name.</param>
	/// <param name="content">The entity, the projected schema and the ids of the rows the binding delivers.</param>
	/// <param name="bindingUId">UId of the binding to update in place.</param>
	/// <param name="storedShape">
	/// What the binding stores; <see langword="null"/> when <see cref="ReadStoredShape"/> found no registration,
	/// and the writer then reads it again itself.
	/// </param>
	/// <param name="columnPolicy">
	/// The key and "update on install" marks to save instead of the stored ones; <see langword="null"/> keeps the
	/// stored marks. The stored install type is kept either way.
	/// </param>
	/// <exception cref="InvalidOperationException">Thrown when the environment rejects the save.</exception>
	void ResaveBinding(
		PackageRef package,
		string bindingName,
		DataBindingContent content,
		Guid bindingUId,
		StoredBindingShape storedShape,
		DataBindingColumnPolicy columnPolicy = null);

	/// <summary>
	/// Reads what an existing binding of <paramref name="package"/> stores that SaveSchema would otherwise reset:
	/// its install type and its columns with their key and "update on install" marks and their stored data-value type.
	/// </summary>
	/// <param name="package">The package that owns the binding; the read is limited to it.</param>
	/// <param name="bindingUId">UId of the binding.</param>
	/// <returns>The stored shape, or <see langword="null"/> when the package has no binding with that UId.</returns>
	StoredBindingShape ReadStoredShape(PackageRef package, Guid bindingUId);

	/// <summary>
	/// Deletes the package's registration of <paramref name="bindingName"/>. Removes only the registration —
	/// the rows the binding delivered stay in the environment. The endpoint keys on (package, name) alone, so
	/// a caller that must not destroy a binding it does not own has to check <see cref="FindBinding"/> first.
	/// </summary>
	/// <remarks>
	/// Like <see cref="SaveBinding"/>, this changes the database only, and logs the same file system
	/// development mode warning: the package folder on disk still carries the binding.
	/// </remarks>
	/// <param name="package">The package that owns the binding.</param>
	/// <param name="bindingName">The binding folder name.</param>
	/// <exception cref="InvalidOperationException">Thrown when the environment rejects the delete.</exception>
	void DeleteBinding(PackageRef package, string bindingName);

	/// <summary>
	/// Returns whether a row with the given primary key exists in the entity table, so a caller can tell a
	/// bindable row from a dangling id. A failed probe is propagated rather than reported as "absent".
	/// </summary>
	/// <param name="schemaName">Name of the entity schema to probe.</param>
	/// <param name="rowId">Primary key of the row.</param>
	/// <returns><see langword="true"/> when the row exists.</returns>
	bool RowExists(string schemaName, Guid rowId);

	/// <summary>
	/// Returns which of <paramref name="rowIds"/> still exist in the entity table, in one read. A failed read is
	/// propagated rather than reported as "absent".
	/// </summary>
	/// <param name="schemaName">Name of the entity schema to probe.</param>
	/// <param name="rowIds">Primary keys to look for.</param>
	/// <returns>The ids found, as the table spells them.</returns>
	IReadOnlyCollection<Guid> FindExistingRowIds(string schemaName, IReadOnlyCollection<Guid> rowIds);

	/// <summary>
	/// Reads the rows a binding stores, as the package will ship them — not the live rows of the entity
	/// table, so a row whose live record is gone is still listed.
	/// </summary>
	/// <param name="bindingUId">UId of the binding (<see cref="PackageDataBindingRef.UId"/>).</param>
	/// <returns>The stored rows, each a column-name to value map; empty when the binding stores none.</returns>
	/// <exception cref="InvalidOperationException">The site refused the read or its answer does not confirm it.</exception>
	List<Dictionary<string, JsonNode>> FetchBoundRows(Guid bindingUId);

	/// <summary>
	/// Reads the rows a binding stores, like <see cref="FetchBoundRows(Guid)"/>, within the timeout and deadline of
	/// <paramref name="requestOptions"/>, so the read shares the budget of the call that sends it.
	/// </summary>
	/// <param name="bindingUId">UId of the binding (<see cref="PackageDataBindingRef.UId"/>).</param>
	/// <param name="requestOptions">Timeout, retries and deadline of the read; <see langword="null"/> for an
	/// unbounded read.</param>
	/// <returns>The stored rows, each a column-name to value map; empty when the binding stores none.</returns>
	/// <exception cref="TimeoutException">The deadline is spent, so the read was not sent.</exception>
	/// <exception cref="InvalidOperationException">The site refused the read or its answer does not confirm it.</exception>
	List<Dictionary<string, JsonNode>> FetchBoundRows(Guid bindingUId, CreatioRequestOptions requestOptions);
}

/// <inheritdoc />
internal sealed class PackageDataBindingWriter(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IPackageTargetResolver targetResolver,
	IDataBindingSchemaClient schemaClient,
	IFileDesignModeStateReader fileDesignModeStateReader,
	ILogger logger) : IPackageDataBindingWriter {

	private const string PackageSchemaDataSchema = "SysPackageSchemaData";
	private const string PackageSchemaDataColumnSchema = "SysPackageSchemaDataColumn";

	/// <summary>The install type of a new binding: install the rows on every package installation.</summary>
	internal const int DefaultInstallType = 0;

	/// <summary>The words of the save warning that carries the environment's own text, so a caller that shows no text of
	/// the site can tell it from clio's warnings.</summary>
	internal const string EnvironmentSaveWarning = "was saved with a warning from the environment";

	/// <summary>
	/// The command that writes a database-only binding change into the package folder on disk. Its CLI
	/// verb and its MCP tool share this name.
	/// </summary>
	internal const string FileSystemExportCommandName = "pkg-to-file-system";

	/// <summary>
	/// The command that loads the package folders on disk into the database. Named in the warning because it
	/// makes the database match the disk, so it must not run before the export.
	/// </summary>
	internal const string FileSystemImportCommandName = "pkg-to-db";

	/// <summary>
	/// The command that writes one database binding into the package folder on disk without exporting the rest
	/// of the environment (with <c>--from-environment</c>). Its CLI verb and its MCP tool share this name.
	/// </summary>
	internal const string SingleBindingExportCommandName = "create-data-binding";

	private readonly Dictionary<string, DataBindingDbSchema> _projectedSchemas = new(StringComparer.Ordinal);

	private bool _fileDesignModeStateRead;
	private bool? _isFileDesignModeEnabled;

	/// <inheritdoc />
	public PackageRef ResolvePackage(string packageName) {
		if (string.IsNullOrWhiteSpace(packageName)) {
			throw new InvalidOperationException("Package name is required to write a package data binding.");
		}
		PackageTargetResolution resolution = targetResolver.Resolve(packageName);
		if (!resolution.Success) {
			throw new InvalidOperationException(resolution.Error);
		}
		return new PackageRef(resolution.PackageUId, resolution.PackageName);
	}

	/// <inheritdoc />
	public DataBindingDbSchema FetchSchema(string schemaName) {
		DataBindingSchema schema = schemaClient.Fetch(schemaName);
		return new DataBindingDbSchema(
			schema.UId,
			schema.Name,
			schema.Columns.Select(column => column.Name).ToList(),
			schema.Columns);
	}

	/// <inheritdoc />
	public DataBindingDbSchema ProjectSchema(string schemaName, IReadOnlyCollection<string> columnNames) {
		string projectionKey = $"{schemaName}({string.Join(",", columnNames)})";
		if (_projectedSchemas.TryGetValue(projectionKey, out DataBindingDbSchema cached)) {
			return cached;
		}
		DataBindingSchema schema = schemaClient.Fetch(schemaName);
		HashSet<string> requested = new(columnNames, StringComparer.OrdinalIgnoreCase);
		List<DataBindingSchemaColumn> projected = schema.Columns
			.Where(column => requested.Contains(column.Name))
			.ToList();

		HashSet<string> found = projected.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
		List<string> missingColumns = columnNames
			.Where(name => !found.Contains(name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (missingColumns.Count > 0) {
			throw new InvalidOperationException(
				$"Schema '{schemaName}' on this environment is missing column(s) required by the data " +
				$"binding: {string.Join(", ", missingColumns)}. Binding a partial projection would ship an " +
				"incomplete or wildcard-matching binding, so the operation was stopped.");
		}
		DataBindingDbSchema projectedSchema = new(
			schema.UId, schema.Name, projected.Select(column => column.Name).ToList(), projected);
		_projectedSchemas[projectionKey] = projectedSchema;
		return projectedSchema;
	}

	/// <inheritdoc />
	public PackageDataBindingRef FindBinding(Guid packageUId, string bindingName) {
		PackageSchemaDataResponse response = SelectQueryHelper.ExecuteSelectQuery<PackageSchemaDataResponse>(
			applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(
				PackageSchemaDataSchema,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysSchema.Name", "EntitySchemaName")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"Name", bindingName, SelectQueryHelper.TextDataValueType),
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"SysPackage.UId", packageUId.ToString(), SelectQueryHelper.GuidDataValueType)
				]));
		if (response.Rows.Count > 1) {
			throw new InvalidOperationException(
				$"Package data binding '{bindingName}' has multiple registrations in package '{packageUId}'.");
		}
		PackageSchemaDataDto row = response.Rows.FirstOrDefault();
		if (row is null) {
			return null;
		}
		if (!Guid.TryParse(row.UId, out Guid bindingUId) || bindingUId == Guid.Empty) {
			throw new InvalidOperationException(
				$"Package data binding '{bindingName}' in package '{packageUId}' carries an unusable UId " +
				$"'{row.UId}', so a re-save could not update it in place.");
		}
		return new PackageDataBindingRef(bindingUId, row.EntitySchemaName);
	}

	/// <inheritdoc />
	public Guid SaveBinding(
		PackageRef package,
		string bindingName,
		string entitySchemaName,
		DataBindingDbSchema schema,
		IReadOnlyList<string> boundRecordIds,
		Guid? existingBindingUId = null,
		DataBindingColumnPolicy columnPolicy = null) =>
		SaveBindingCore(new BindingSaveRequest {
			Package = package,
			BindingName = bindingName,
			EntitySchemaName = entitySchemaName,
			Schema = schema,
			BoundRecordIds = boundRecordIds,
			ExistingBindingUId = existingBindingUId,
			ColumnPolicy = columnPolicy
		}, storedShape: null);

	/// <inheritdoc />
	public Guid SaveBindingWithInstallType(
		PackageRef package,
		string bindingName,
		DataBindingContent content,
		Guid? existingBindingUId,
		DataBindingColumnPolicy columnPolicy,
		int installType,
		ICollection<string> warnings) =>
		SaveBindingCore(new BindingSaveRequest {
			Package = package,
			BindingName = bindingName,
			EntitySchemaName = content.EntitySchemaName,
			Schema = content.Schema,
			BoundRecordIds = content.BoundRecordIds,
			ExistingBindingUId = existingBindingUId,
			ColumnPolicy = columnPolicy ?? throw new ArgumentNullException(nameof(columnPolicy)),
			InstallType = installType,
			Warnings = warnings ?? throw new ArgumentNullException(nameof(warnings))
		}, storedShape: null);

	/// <inheritdoc />
	public void ResaveBinding(
		PackageRef package,
		string bindingName,
		DataBindingContent content,
		Guid bindingUId,
		StoredBindingShape storedShape,
		DataBindingColumnPolicy columnPolicy = null) =>
		_ = SaveBindingCore(new BindingSaveRequest {
			Package = package,
			BindingName = bindingName,
			EntitySchemaName = content.EntitySchemaName,
			Schema = content.Schema,
			BoundRecordIds = content.BoundRecordIds,
			ExistingBindingUId = bindingUId,
			ColumnPolicy = columnPolicy
		}, storedShape);

	private Guid SaveBindingCore(BindingSaveRequest request, StoredBindingShape storedShape) {
		StoredBindingShape stored = storedShape;
		if (stored is null && request.ExistingBindingUId.HasValue && request.InstallType is null) {
			// An explicit policy replaces the stored marks, so only the install type is needed then.
			stored = ReadStoredShape(request.Package, request.ExistingBindingUId.Value,
				includeColumns: request.ColumnPolicy is null);
		}
		DataBindingColumnPolicy effectivePolicy = request.ColumnPolicy;
		if (effectivePolicy is null && stored is not null) {
			effectivePolicy = stored.ToColumnPolicy(request.Schema, out IReadOnlyList<string> undeliveredKeys);
			if (undeliveredKeys.Count > 0) {
				logger.WriteWarning(BuildUndeliveredKeysWarning(request.BindingName, request.Package.Name, undeliveredKeys));
			}
		}
		Guid bindingUId = request.ExistingBindingUId ?? Guid.NewGuid();
		string requestBody = BuildSaveSchemaDataRequest(
			request with { ColumnPolicy = effectivePolicy, ExistingBindingUId = bindingUId },
			request.InstallType ?? stored?.InstallType ?? DefaultInstallType);
		SiteHttpResponse response = SiteCall.Post(applicationClient,
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveSchemaData), requestBody);
		DataServiceResponse.ThrowIfUnsuccessful(response, "SaveSchema");
		// The save is committed here: a platform warning is reported, never thrown, so no caller replays it.
		string platformWarning = DataServiceResponse.ReadSuccessWarning(response.Body);
		Action<string> warn = request.Warnings is null ? logger.WriteWarning : request.Warnings.Add;
		if (!string.IsNullOrWhiteSpace(platformWarning)) {
			warn($"Data binding '{request.BindingName}' of package '{request.Package.Name}' {EnvironmentSaveWarning}: "
				+ platformWarning);
		}
		WarnIfPackageFolderIsNotUpdated(request.Package, request.BindingName,
			request.ExistingBindingUId.HasValue ? BindingChange.Refreshed : BindingChange.Created, warn);
		return bindingUId;
	}

	/// <summary>Builds the warning for stored key columns a save no longer delivers, so the binding keys on Id.</summary>
	/// <param name="bindingName">The binding folder name.</param>
	/// <param name="packageName">The package that owns the binding.</param>
	/// <param name="undeliveredKeys">The stored key columns the save does not deliver.</param>
	/// <param name="resolveOnly">The call only answers what it would do, so nothing was saved.</param>
	internal static string BuildUndeliveredKeysWarning(string bindingName, string packageName,
		IReadOnlyList<string> undeliveredKeys, bool resolveOnly = false) =>
		$"Data binding '{bindingName}' of package '{packageName}' stores key column(s) " +
		$"{string.Join(", ", undeliveredKeys)} that " +
		(resolveOnly
			? "the real call would no longer deliver, so it would key on Id."
			: "this save no longer delivers, so it now keys on Id. Its 'update on install' marks are kept.");

	// The binding delete is sent once and never retried.
	private const int DeleteBindingAttempts = 1;

	/// <inheritdoc />
	public void DeleteBinding(PackageRef package, string bindingName) {
		string body = JsonSerializer.Serialize(new {
			packageUId = package.UId.ToString(),
			packageSchemaDataName = bindingName
		});
		SiteHttpResponse response = SiteCall.Post(applicationClient,
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.DeletePackageSchemaData), body,
			maxAttempts: DeleteBindingAttempts);
		// The delete is the one write of delete-data-binding-db, which declares it; in another tool's longer
		// sequence (remove-data-binding-row-db) that declaration is absent, so the refusal proves nothing there.
		DataServiceResponse.ThrowIfUnsuccessful(response, "DeletePackageSchemaDataRequest", DeleteBindingAttempts);
		WarnIfPackageFolderIsNotUpdated(package, bindingName, BindingChange.Removed, logger.WriteWarning);
	}

	/// <summary>
	/// Logs a warning when the change just made may be missing from the package folder on disk. The
	/// platform's binding endpoints write to the database only; in file system development mode the package
	/// folder is what gets committed, so without this warning a binding that "succeeded" never reaches the
	/// next environment. The state is read once per writer instance; the writer is transient, so a caller
	/// that resolves it again reads the state again.
	/// </summary>
	private void WarnIfPackageFolderIsNotUpdated(PackageRef package, string bindingName, BindingChange change,
		Action<string> warn) {
		if (!_fileDesignModeStateRead) {
			_isFileDesignModeEnabled = ReadFileDesignModeState();
			_fileDesignModeStateRead = true;
		}
		if (_isFileDesignModeEnabled == false) {
			return;
		}
		warn(BuildPackageFolderWarning(_isFileDesignModeEnabled, package.Name, bindingName, change));
	}

	/// <summary>
	/// Reads the file system development mode state for the warning, treating every failure as an unknown
	/// state. The binding has already been committed when this runs: an exception escaping here would report
	/// that committed write as failed, and a caller such as <c>sync-schemas</c> seed-data would then replay a
	/// non-idempotent insert and duplicate rows. Only out-of-memory propagates, since nothing can continue then.
	/// </summary>
	private bool? ReadFileDesignModeState() {
		try {
			return fileDesignModeStateReader.GetIsFileDesignModeEnabled();
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			return null;
		}
	}

	/// <summary>Builds the warning text for a binding change the package folder on disk does not have.</summary>
	/// <param name="isFileDesignModeEnabled"><see langword="true"/> when enabled; <see langword="null"/> when unknown.</param>
	/// <param name="packageName">Package that owns the binding.</param>
	/// <param name="bindingName">The binding folder name.</param>
	/// <param name="change">What happened to the binding in the database.</param>
	internal static string BuildPackageFolderWarning(
		bool? isFileDesignModeEnabled, string packageName, string bindingName, BindingChange change) {
		string folder = $"Pkg/{packageName}/Data/{bindingName}";
		string verb = change switch {
			BindingChange.Created => "created in",
			BindingChange.Refreshed => "re-saved in",
			_ => "removed from"
		};
		// A removed binding has nothing left to read back, so only the environment-wide export applies to it.
		string singleBindingRemedy = string.Empty;
		string exportPurpose = "To write the database state to disk";
		if (change != BindingChange.Removed) {
			singleBindingRemedy =
				$"To write only this binding to disk, run {SingleBindingExportCommandName} with --from-environment " +
				$"(CLI: clio {SingleBindingExportCommandName} -e <environment> --package {packageName} " +
				$"--binding-name {bindingName} --from-environment, with --workspace-path when the current " +
				$"directory is not the workspace; MCP: {SingleBindingExportCommandName} with from-environment " +
				"true). It replaces only that binding folder, as the package export writes it. ";
			exportPurpose = "To write the database state of every package to disk instead";
		}
		string remedy = singleBindingRemedy +
			$"{exportPurpose}, run {FileSystemExportCommandName} for this environment " +
			$"(CLI: clio {FileSystemExportCommandName} -e <environment>; MCP: clio-run with command " +
			$"{FileSystemExportCommandName}). It rewrites " +
			"every package folder on disk from the database, except client modules and C# source code, and " +
			"removes on-disk items the database does not have, so commit or copy on-disk work that is not in " +
			$"the database yet before running it. Run it before the next {FileSystemImportCommandName}, which " +
			"makes the database match the files on disk.";
		if (isFileDesignModeEnabled is null) {
			return $"Data binding '{bindingName}' of package '{packageName}' was {verb} the database, but clio " +
				"could not read whether file system development mode is enabled on this environment. If it is, " +
				$"the package folder on disk ({folder}) was not updated. {remedy}";
		}
		string consequence = change switch {
			BindingChange.Created => "a commit of that package ships it without this binding",
			BindingChange.Refreshed => "a commit of that package carries the binding as the last export wrote it",
			_ => "a commit of that package still ships the removed binding"
		};
		return $"File system development mode is enabled: data binding '{bindingName}' of package " +
			$"'{packageName}' was {verb} the database only. The package folder on disk ({folder}) was not " +
			$"updated by this change, so {consequence}. {remedy}";
	}

	/// <summary>What happened to a binding in the database.</summary>
	internal enum BindingChange {
		/// <summary>A new binding registration was saved.</summary>
		Created,

		/// <summary>An existing binding registration was saved again, with new rows or columns or unchanged.</summary>
		Refreshed,

		/// <summary>The binding registration was deleted.</summary>
		Removed
	}

	private static string BuildGetBoundSchemaDataBody(Guid bindingUId) =>
		$$"""{"uId":"{{bindingUId}}"}""";

	/// <inheritdoc />
	public List<Dictionary<string, JsonNode>> FetchBoundRows(Guid bindingUId) => FetchBoundRows(bindingUId, null);

	/// <inheritdoc />
	public List<Dictionary<string, JsonNode>> FetchBoundRows(Guid bindingUId, CreatioRequestOptions requestOptions) {
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetBoundSchemaData);
		string body = BuildGetBoundSchemaDataBody(bindingUId);
		CreatioRequestOptions send = requestOptions?.ForNextRequest();
		string response = send is null
			? applicationClient.ExecutePostRequest(url, body)
			: applicationClient.ExecutePostRequest(url, body, send.TimeOut, send.MaxAttempts, send.RetryDelay);
		// A refused read must not look like a binding without rows: a caller would re-save the binding without the rows
		// it holds, or report a record as bound nowhere.
		string operation = $"Reading the rows of data binding {bindingUId} (GetBoundSchemaData)";
		if (string.IsNullOrWhiteSpace(response)) {
			throw new InvalidOperationException($"{operation} failed: the environment answered with an empty body.");
		}
		DataServiceResponse.ThrowIfUnsuccessful(response, operation);

		using JsonDocument document = JsonDocument.Parse(response);
		if (!document.RootElement.TryGetProperty("items", out JsonElement itemsElement)) {
			// An error body can come without a 'success' flag, so only a confirmed read without items is an empty binding.
			return document.RootElement.TryGetProperty("success", out _)
				? []
				: throw new InvalidOperationException(
					$"{operation} failed: the environment's answer has neither rows nor a 'success' flag.");
		}

		// items is an inline array or a JSON-encoded (double-encoded) one. Any other shape is refused, never read as
		// "no rows": a caller would re-save the binding without the rows it holds, or drop a binding it still needs.
		List<Dictionary<string, JsonNode>> result = [];
		if (itemsElement.ValueKind == JsonValueKind.String) {
			string itemsJson = itemsElement.GetString();
			if (string.IsNullOrWhiteSpace(itemsJson)) {
				// Blank text is no rows only beside success:true; without it it proves nothing (APD-20804).
				return document.RootElement.TryGetProperty("success", out JsonElement success)
					&& success.ValueKind == JsonValueKind.True
						? result
						: throw new InvalidOperationException(
							$"{operation} failed: 'items' is blank and the answer does not say success:true, so the "
							+ "rows it holds are unknown.");
			}

			using JsonDocument itemsDocument = ParseItems(itemsJson, operation);
			ParseBoundRowsFromArray(itemsDocument.RootElement, result, operation);
		}
		else {
			ParseBoundRowsFromArray(itemsElement, result, operation);
		}

		return result;
	}

	private static JsonDocument ParseItems(string itemsJson, string operation) {
		try {
			return JsonDocument.Parse(itemsJson);
		}
		catch (JsonException) {
			throw new InvalidOperationException($"{operation} failed: its 'items' text is not JSON.");
		}
	}

	private static void ParseBoundRowsFromArray(
		JsonElement arrayElement,
		List<Dictionary<string, JsonNode>> result,
		string operation) {
		if (arrayElement.ValueKind != JsonValueKind.Array) {
			throw new InvalidOperationException(
				$"{operation} failed: 'items' is {DescribeKind(arrayElement.ValueKind)}, not a list of rows, so the rows "
				+ "it holds are unknown.");
		}

		foreach (JsonElement item in arrayElement.EnumerateArray()) {
			if (item.ValueKind != JsonValueKind.Object) {
				throw new InvalidOperationException(
					$"{operation} failed: a row in 'items' is {DescribeKind(item.ValueKind)}, not an object.");
			}
			Dictionary<string, JsonNode> row = [];
			foreach (JsonProperty property in item.EnumerateObject()) {
				row[property.Name] = JsonNode.Parse(property.Value.GetRawText());
			}

			result.Add(row);
		}
	}

	private static string DescribeKind(JsonValueKind kind) => kind switch {
		JsonValueKind.Object => "an object",
		JsonValueKind.String => "a string",
		JsonValueKind.Number => "a number",
		JsonValueKind.True or JsonValueKind.False => "a boolean",
		JsonValueKind.Null => "null",
		JsonValueKind.Array => "a list",
		_ => "missing"
	};

	/// <inheritdoc />
	public bool RowExists(string schemaName, Guid rowId) {
		EntityRowIdResponse response = SelectQueryHelper.ExecuteSelectQuery<EntityRowIdResponse>(
			applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(
				schemaName,
				[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"Id", rowId.ToString(), SelectQueryHelper.GuidDataValueType)
				]));
		return response.Rows.Any(row => !string.IsNullOrWhiteSpace(row.Id));
	}

	/// <inheritdoc />
	public IReadOnlyCollection<Guid> FindExistingRowIds(string schemaName, IReadOnlyCollection<Guid> rowIds) {
		if (rowIds.Count == 0) {
			return [];
		}
		EntityRowIdResponse response = SelectQueryHelper.ExecuteSelectQuery<EntityRowIdResponse>(
			applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQueryWithInFilter(
				schemaName,
				[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
				"Id",
				rowIds.Select(id => id.ToString()).ToList(),
				SelectQueryHelper.GuidDataValueType));
		return response.Rows
			.Select(row => Guid.TryParse(row.Id, out Guid id) ? id : Guid.Empty)
			.Where(id => id != Guid.Empty)
			.ToHashSet();
	}

	/// <summary>Builds the SaveSchema payload for a package data binding with the default install type.</summary>
	internal static string BuildSaveSchemaDataRequest(
		PackageRef packageRef,
		string bindingName,
		string entitySchemaName,
		DataBindingDbSchema schema,
		List<string> boundRecordIds,
		Guid? existingBindingUId = null,
		DataBindingColumnPolicy columnPolicy = null) =>
		BuildSaveSchemaDataRequest(new BindingSaveRequest {
			Package = packageRef,
			BindingName = bindingName,
			EntitySchemaName = entitySchemaName,
			Schema = schema,
			BoundRecordIds = boundRecordIds,
			ExistingBindingUId = existingBindingUId,
			ColumnPolicy = columnPolicy
		}, DefaultInstallType);

	/// <summary>Builds the SaveSchema payload for a package data binding.</summary>
	/// <param name="request">The binding to save, with the column policy to apply.</param>
	/// <param name="installType">The install type to send.</param>
	internal static string BuildSaveSchemaDataRequest(BindingSaveRequest request, int installType) {
		PackageRef packageRef = request.Package;
		string bindingName = request.BindingName;
		string entitySchemaName = request.EntitySchemaName;
		DataBindingDbSchema schema = request.Schema;
		List<string> boundRecordIds = request.BoundRecordIds.ToList();
		DataBindingColumnPolicy columnPolicy = request.ColumnPolicy;
		string schemaDataUId = (request.ExistingBindingUId ?? Guid.NewGuid()).ToString();

		HashSet<string> keyColumns = null;
		HashSet<string> forceUpdateColumns = null;
		if (columnPolicy is not null) {
			keyColumns = new HashSet<string>(columnPolicy.KeyColumns, StringComparer.OrdinalIgnoreCase);
			forceUpdateColumns = new HashSet<string>(columnPolicy.ForceUpdateColumns, StringComparer.OrdinalIgnoreCase);
			ValidateColumnPolicy(schema, keyColumns, forceUpdateColumns);
		}

		var columnsArray = schema.SchemaColumns.Select(col => new {
			id = Guid.NewGuid().ToString(),
			uId = col.UId.ToString(),
			isForceUpdate = forceUpdateColumns?.Contains(col.Name) ?? false,
			isKey = keyColumns is null
				? string.Equals(col.Name, "Id", StringComparison.OrdinalIgnoreCase)
				: keyColumns.Contains(col.Name),
			name = col.Name,
			caption = col.Name,
			dataValueTypeUId = ResolveBindingDataTypeValueUId(col).ToString()
		}).ToArray();
		if (!columnsArray.Any(column => column.isKey)) {
			throw new InvalidOperationException(
				$"Binding '{bindingName}' would deliver schema '{entitySchemaName}' with no key column, so the " +
				"install target would match every row of the entity instead of the delivered one. Include the Id " +
				"column in the delivered set, or supply a column policy naming the natural key.");
		}

		var payload = new {
			uId = schemaDataUId,
			name = bindingName,
			package = new {
				uId = packageRef.UId.ToString(),
				name = packageRef.Name
			},
			entitySchemaUId = schema.EntitySchemaUId.ToString(),
			entitySchemaName,
			installType,
			columns = columnsArray,
			boundRecordIds = boundRecordIds.ToArray()
		};

		return JsonSerializer.Serialize(payload);
	}

	/// <summary>
	/// Resolves a column's data-value-type identifier for the binding payload: the identifier the caller already
	/// decided (the type a binding stores, or the designer type of a binary column) when there is one, otherwise the
	/// identifier of its runtime type.
	/// </summary>
	internal static Guid ResolveBindingDataTypeValueUId(DataBindingSchemaColumn column) {
		if (column.TemplateDataTypeValueUId is { } decided && decided != Guid.Empty) {
			return decided;
		}
		try {
			return DataValueTypeMap.FromRuntimeValueType(column.DataValueType);
		}
		catch (InvalidOperationException exception) {
			throw new InvalidOperationException(
				$"Column '{column.Name}' uses unsupported runtime dataValueType '{column.DataValueType}' for DB-first binding generation.",
				exception);
		}
	}

	private static void ValidateColumnPolicy(
		DataBindingDbSchema schema,
		HashSet<string> keyColumns,
		HashSet<string> forceUpdateColumns) {
		if (keyColumns.Count == 0) {
			throw new InvalidOperationException("A data-binding column policy must declare at least one key column.");
		}

		HashSet<string> schemaColumnNames = schema.SchemaColumns
			.Select(col => col.Name)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		List<string> missingColumns = keyColumns.Concat(forceUpdateColumns)
			.Where(name => !schemaColumnNames.Contains(name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (missingColumns.Count > 0) {
			throw new InvalidOperationException(
				$"Data-binding column policy references columns not present in schema '{schema.SchemaName}': " +
				$"{string.Join(", ", missingColumns)}.");
		}

		List<string> keyedAndForced = keyColumns
			.Where(forceUpdateColumns.Contains)
			.ToList();
		if (keyedAndForced.Count > 0) {
			throw new InvalidOperationException(
				"A data-binding key column cannot also be force-updated: " +
				$"{string.Join(", ", keyedAndForced)}.");
		}
	}

	private sealed class PackageSchemaDataResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<PackageSchemaDataDto> Rows { get; init; } = [];
	}

	private sealed class PackageSchemaDataDto {
		[JsonPropertyName("UId")]
		public string UId { get; init; }

		[JsonPropertyName("EntitySchemaName")]
		public string EntitySchemaName { get; init; }
	}

	/// <inheritdoc />
	public StoredBindingShape ReadStoredShape(PackageRef package, Guid bindingUId) =>
		ReadStoredShape(package, bindingUId, includeColumns: true);

	/// <summary>
	/// Reads the install type and, when <paramref name="includeColumns"/> is set, the column marks the
	/// package's binding stores. The registration is matched by UId within the package, and its columns by the
	/// registration Id, so a UId shared with another package's registration never contributes marks.
	/// </summary>
	private StoredBindingShape ReadStoredShape(PackageRef package, Guid bindingUId, bool includeColumns) {
		StoredRegistrationResponse registration = SelectQueryHelper.ExecuteSelectQuery<StoredRegistrationResponse>(
			applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(
				PackageSchemaDataSchema,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("InstallType", "InstallType")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"UId", bindingUId.ToString(), SelectQueryHelper.GuidDataValueType),
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"SysPackage.UId", package.UId.ToString(), SelectQueryHelper.GuidDataValueType)
				]));
		if (registration.Rows.Count > 1) {
			throw new InvalidOperationException(
				$"Package data binding '{bindingUId}' has multiple registrations in package '{package.Name}', so " +
				"it is not clear which stored column marks to keep.");
		}
		StoredRegistrationDto registrationRow = registration.Rows.FirstOrDefault();
		if (registrationRow is null) {
			return null;
		}
		if (!includeColumns) {
			return new StoredBindingShape(registrationRow.InstallType, []);
		}
		StoredColumnResponse columns = SelectQueryHelper.ExecuteSelectQuery<StoredColumnResponse>(
			applicationClient, serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(
				PackageSchemaDataColumnSchema,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("PackageSchemaColumnUId", "ColumnUId"),
					new SelectQueryHelper.SelectQueryColumnDefinition("ColumnName", "ColumnName"),
					new SelectQueryHelper.SelectQueryColumnDefinition("IsKey", "IsKey"),
					new SelectQueryHelper.SelectQueryColumnDefinition("IsForceUpdate", "IsForceUpdate"),
					new SelectQueryHelper.SelectQueryColumnDefinition("DataValueTypeUId", "DataValueTypeUId")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"SysPackageSchemaData.Id", registrationRow.Id.ToString(), SelectQueryHelper.GuidDataValueType)
				]));
		return new StoredBindingShape(
			registrationRow.InstallType,
			columns.Rows
				.Select(column => new StoredBindingColumn(
					column.ColumnUId, column.ColumnName, column.IsKey, column.IsForceUpdate, column.DataValueTypeUId))
				.ToList());
	}

	private sealed class StoredRegistrationResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<StoredRegistrationDto> Rows { get; init; } = [];
	}

	private sealed class StoredRegistrationDto {
		[JsonPropertyName("Id")]
		public Guid Id { get; init; }

		[JsonPropertyName("InstallType")]
		public int InstallType { get; init; }
	}

	private sealed class StoredColumnResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<StoredColumnDto> Rows { get; init; } = [];
	}

	private sealed class StoredColumnDto {
		[JsonPropertyName("ColumnUId")]
		public Guid ColumnUId { get; init; }

		[JsonPropertyName("ColumnName")]
		public string ColumnName { get; init; }

		[JsonPropertyName("IsKey")]
		public bool IsKey { get; init; }

		[JsonPropertyName("IsForceUpdate")]
		public bool IsForceUpdate { get; init; }

		[JsonPropertyName("DataValueTypeUId")]
		public Guid DataValueTypeUId { get; init; }
	}

	private sealed class EntityRowIdResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<EntityRowIdDto> Rows { get; init; } = [];
	}

	private sealed class EntityRowIdDto {
		[JsonPropertyName("Id")]
		public string Id { get; init; }
	}
}

/// <summary>What a binding save delivers: the entity, the projected schema of its columns and the ids of its rows.</summary>
/// <param name="EntitySchemaName">Name of the entity schema the binding delivers.</param>
/// <param name="Schema">The projected schema describing the columns the binding delivers.</param>
/// <param name="BoundRecordIds">Ids of the rows the binding delivers.</param>
internal sealed record DataBindingContent(
	string EntitySchemaName,
	DataBindingDbSchema Schema,
	IReadOnlyList<string> BoundRecordIds);

/// <summary>What an existing package data binding stores that SaveSchema would otherwise reset.</summary>
/// <param name="InstallType">The stored install type.</param>
/// <param name="Columns">The stored columns with their key and "update on install" marks; empty when only the
/// install type was read.</param>
internal sealed record StoredBindingShape(int InstallType, IReadOnlyList<StoredBindingColumn> Columns) {

	/// <summary>
	/// Builds the column policy that keeps the stored marks for the columns <paramref name="schema"/> delivers.
	/// A stored column is matched to a delivered one by column UId, the way the platform matches them, and by
	/// name when the UId does not match. When every stored key column is delivered, they stay the key; when one
	/// is not, a narrower key would match more target rows than the stored one, so the policy keys on <c>Id</c>
	/// instead and names the undelivered key columns in <paramref name="undeliveredKeys"/>. "Update on install"
	/// marks are kept either way, except on a key column, which cannot also be force-updated.
	/// </summary>
	/// <returns>The policy, or <see langword="null"/> when no column marks are stored or no usable key is
	/// delivered.</returns>
	internal DataBindingColumnPolicy ToColumnPolicy(DataBindingDbSchema schema, out IReadOnlyList<string> undeliveredKeys) {
		undeliveredKeys = [];
		if (Columns.Count == 0) {
			return null;
		}
		List<(StoredBindingColumn Stored, string Delivered)> matched = Columns
			.Select(column => (Stored: column, Delivered: FindDelivered(schema, column)))
			.ToList();
		List<(StoredBindingColumn Stored, string Delivered)> storedKeys = matched.Where(m => m.Stored.IsKey).ToList();
		HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
		if (storedKeys.Count > 0 && storedKeys.All(m => m.Delivered is not null)) {
			keys.UnionWith(storedKeys.Select(m => m.Delivered));
		} else {
			undeliveredKeys = storedKeys
				.Where(m => m.Delivered is null)
				.Select(m => string.IsNullOrWhiteSpace(m.Stored.Name) ? m.Stored.UId.ToString() : m.Stored.Name)
				.ToList();
			string idColumn = schema.SchemaColumns
				.Select(column => column.Name)
				.FirstOrDefault(name => string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase));
			if (idColumn is null) {
				return null;
			}
			keys.Add(idColumn);
		}
		List<string> forceUpdate = matched
			.Where(m => m.Stored.IsForceUpdate && m.Delivered is not null && !keys.Contains(m.Delivered))
			.Select(m => m.Delivered)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		return new DataBindingColumnPolicy(keys.ToList(), forceUpdate);
	}

	private static string FindDelivered(DataBindingDbSchema schema, StoredBindingColumn stored) {
		DataBindingSchemaColumn byUId = stored.UId == Guid.Empty
			? null
			: schema.SchemaColumns.FirstOrDefault(column => column.UId == stored.UId);
		if (byUId is not null) {
			return byUId.Name;
		}
		return string.IsNullOrWhiteSpace(stored.Name)
			? null
			: schema.SchemaColumns
				.FirstOrDefault(column => string.Equals(column.Name, stored.Name, StringComparison.OrdinalIgnoreCase))
				?.Name;
	}
}

/// <summary>One stored binding column with its marks.</summary>
/// <param name="UId">The entity schema column UId the binding column stands for.</param>
/// <param name="Name">The stored column name; it may be stale or empty.</param>
/// <param name="IsKey">Whether an install matches target rows on this column.</param>
/// <param name="IsForceUpdate">Whether an install overwrites this column on an existing target row.</param>
/// <param name="DataValueTypeUId">The data-value type the binding stores for the column; <see cref="Guid.Empty"/> when
/// it was not read.</param>
internal sealed record StoredBindingColumn(
	Guid UId, string Name, bool IsKey, bool IsForceUpdate, Guid DataValueTypeUId = default);

/// <summary>One binding save: the target binding, the rows and columns it delivers, and its column policy.</summary>
internal sealed record BindingSaveRequest {
	/// <summary>The package that receives the binding.</summary>
	public required PackageRef Package { get; init; }

	/// <summary>The binding folder name.</summary>
	public required string BindingName { get; init; }

	/// <summary>Name of the entity schema the binding delivers.</summary>
	public required string EntitySchemaName { get; init; }

	/// <summary>The projected schema describing the columns the binding delivers.</summary>
	public required DataBindingDbSchema Schema { get; init; }

	/// <summary>Ids of the rows the binding delivers.</summary>
	public required IReadOnlyList<string> BoundRecordIds { get; init; }

	/// <summary>UId of the binding to update in place, or null to create one.</summary>
	public Guid? ExistingBindingUId { get; init; }

	/// <summary>The install-time matching policy, or null for the stored marks or the defaults.</summary>
	public DataBindingColumnPolicy ColumnPolicy { get; init; }

	/// <summary>The install type to save, or null to keep the stored one (the default for a new binding).</summary>
	public int? InstallType { get; init; }

	/// <summary>Receives the save's warnings; null writes them to the log.</summary>
	public ICollection<string>? Warnings { get; init; }
}
