using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Command.McpServer.Tools;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Package;
using CommandLine;

namespace Clio.Command;

/// <summary>
/// Options for the <c>create-data-binding-db</c> command.
/// </summary>
[Verb("create-data-binding-db", HelpText = "Create a DB-first package data binding by saving data directly to the remote Creatio database")]
public class CreateDataBindingDbOptions : EnvironmentOptions {
	[Option("package", Required = true, HelpText = "Target package name")]
	public string PackageName { get; set; } = string.Empty;

	[Option("schema", Required = true, HelpText = "Entity schema name")]
	public string SchemaName { get; set; } = string.Empty;

	[Option("binding-name", Required = false, HelpText = "Binding folder name; defaults to <schema>")]
	public string? BindingName { get; set; }

	[Option("rows", Required = false, HelpText = "JSON array of row objects, each with a 'values' key containing column values and an optional 'localizations' key (culture -> column -> text)")]
	public string? RowsJson { get; set; }

	/// <summary>Gets or sets the complete set of "update on install" marks; null keeps the stored marks, an empty
	/// list clears them.</summary>
	[Option("force-update-columns", Required = false, Separator = ',', HelpText = "Comma-separated columns an install overwrites on an environment that already has the row: the complete set of 'update on install' marks, replacing the stored ones. The key columns are kept and cannot be listed; every listed column must be bound. \"\" clears every mark. Omitted: a re-save keeps the stored marks")]
	public IEnumerable<string>? ForceUpdateColumns { get; set; }

	/// <summary>Gets or sets whether the existing binding is re-saved as stored with its live rows.</summary>
	[Option("refresh", Required = false, HelpText = "Re-save the existing binding as stored (columns, keys, marks, install type) with the rows that still exist on the environment, so its snapshot takes the live values. Cannot be combined with --rows; --schema must be the binding's schema")]
	public bool Refresh { get; set; }

	/// <summary>
	/// Gets or sets whether the command only answers what it would do: the checks and reads of a real call run, and
	/// nothing is written. An argument of the MCP tool, not a command-line option.
	/// </summary>
	public bool ResolveOnly { get; set; }

	/// <summary>
	/// Gets or sets whether an earlier run may have written these rows already. A row that cannot be recognised in the
	/// table is then left out and named in <see cref="DataBindingDbOutcome.RowsLeftOut"/> instead of being inserted,
	/// maybe for the second time. Set by <c>sync-schemas</c>, not a command-line option.
	/// </summary>
	public bool MayBeRepeated { get; set; }
}

/// <summary>
/// Options for the <c>upsert-data-binding-row-db</c> command.
/// </summary>
[Verb("upsert-data-binding-row-db", HelpText = "Upsert a single row in a remote DB-first data binding")]
public class UpsertDataBindingRowDbOptions : EnvironmentOptions {
	[Option("package", Required = true, HelpText = "Target package name")]
	public string PackageName { get; set; } = string.Empty;

	[Option("binding-name", Required = true, HelpText = "Binding folder name")]
	public string BindingName { get; set; } = string.Empty;

	[Option("values", Required = true, HelpText = "Row values as JSON object keyed by column name")]
	public string ValuesJson { get; set; } = string.Empty;
}

/// <summary>
/// Options for the <c>remove-data-binding-row-db</c> command.
/// </summary>
[Verb("remove-data-binding-row-db", HelpText = "DELETE the live record and remove its row from a remote DB-first data binding (no confirmation, no undo)")]
public class RemoveDataBindingRowDbOptions : EnvironmentOptions {
	[Option("package", Required = true, HelpText = "Target package name")]
	public string PackageName { get; set; } = string.Empty;

	[Option("binding-name", Required = true, HelpText = "Binding folder name")]
	public string BindingName { get; set; } = string.Empty;

	[Option("key-value", Required = true, HelpText = "Primary-key value of the row to remove")]
	public string KeyValue { get; set; } = string.Empty;
}

/// <summary>
/// Options for the <c>delete-data-binding-db</c> command.
/// </summary>
[Verb("delete-data-binding-db", HelpText = "Delete a remote DB-first data binding from its package; the bound records stay in the table")]
public class DeleteDataBindingDbOptions : EnvironmentOptions {
	[Option("package", Required = true, HelpText = "Target package name")]
	public string PackageName { get; set; } = string.Empty;

	[Option("binding-name", Required = true, HelpText = "Binding folder name")]
	public string BindingName { get; set; } = string.Empty;
}

/// <summary>
///     Options for <see cref="ReadDataBindingDbCommand" />.
/// </summary>
[Verb("read-data-binding-db", Aliases = ["get-data-binding-db"],
	HelpText = "Read which columns a remote DB-first data binding actually ships")]
public class ReadDataBindingDbOptions : EnvironmentOptions {

	[Option("package", Required = true, HelpText = "Target package name")]
	public string PackageName { get; set; } = string.Empty;

	[Option("binding-name", Required = true, HelpText = "Binding folder name")]
	public string BindingName { get; set; } = string.Empty;

}

/// <summary>
/// Creates a DB-first package data binding by persisting data to the remote Creatio database.
/// </summary>
public class CreateDataBindingDbCommand(IDataBindingDbService dataBindingDbService, ILogger logger)
	: Command<CreateDataBindingDbOptions> {
	/// <summary>What the last <see cref="Execute"/> did, for a caller that reads it as data (the MCP tool).</summary>
	public DataBindingDbOutcome? Outcome { get; private set; }

	/// <inheritdoc />
	public override int Execute(CreateDataBindingDbOptions options) {
		Outcome = null;
		try {
			if (options.ResolveOnly) {
				DataBindingResolution resolution = dataBindingDbService.ResolveBinding(options);
				Outcome = new DataBindingDbOutcome {
					BindingName = resolution.BindingName,
					PackageName = options.PackageName,
					SchemaName = resolution.SchemaName,
					BindingUId = resolution.BindingUId,
					Columns = resolution.Columns,
					Resolution = resolution
				};
				// No row value goes to the log, unlike in the real call.
				logger.WriteInfo("Resolve-only: nothing was written to the site or the package. "
					+ "Send the same call without resolve-only to run it.");
				return 0;
			}
			DataBindingResult result = dataBindingDbService.CreateBinding(options);
			Outcome = new DataBindingDbOutcome {
				BindingName = result.BindingName,
				PackageName = options.PackageName,
				SchemaName = result.SchemaName,
				BindingUId = result.BindingUId,
				Columns = result.Columns,
				RowsCreated = result.CreatedRows,
				RowsSkipped = result.SkippedRows,
				RowsLeftOut = result.LeftOutRows
			};
			foreach (DataBindingCreatedRow row in result.CreatedRows) {
				string valuesPreview = string.Join(", ",
					row.Values
						.Where(kv => !string.Equals(kv.Key, "Id", StringComparison.OrdinalIgnoreCase))
						.Select(kv => $"{kv.Key}={kv.Value}"));
				logger.WriteInfo($"Created row: {row.Id} ({valuesPreview})");
			}
			foreach (DataBindingCreatedRow row in result.SkippedRows) {
				string valuesPreview = string.Join(", ",
					row.Values
						.Where(kv => !string.Equals(kv.Key, "Id", StringComparison.OrdinalIgnoreCase))
						.Select(kv => $"{kv.Key}={kv.Value}"));
				logger.WriteInfo($"Skipped existing row: {row.Id} ({valuesPreview})");
			}
			foreach (DataBindingLocalizationWrite localization in result.Localizations) {
				logger.WriteInfo(
					$"Localized row: {localization.RowId} ({localization.RowLabel}) [{localization.Culture}]: "
					+ string.Join(", ", localization.Columns));
			}
			foreach (DataBindingLocalizationWrite localization in result.Localizations.Where(write => !write.Verified)) {
				logger.WriteWarning(
					$"Row {localization.RowId} ({localization.RowLabel}) [{localization.Culture}] was written, but not "
					+ "verified: the site's default culture could not be read"
					+ (string.IsNullOrWhiteSpace(localization.UnverifiedReason) ? "" : $" ({localization.UnverifiedReason})")
					+ ", so the value could not be read back. Check the record in Creatio.");
			}
			if (result.Localizations.Count > 0) {
				logger.WriteInfo(
					$"Translations are stored on the records and in the per-culture data of binding "
					+ $"'{result.BindingName}' of package '{options.PackageName}'. A binding of another package that "
					+ "also carries these records keeps its previous translations until that binding is saved again.");
			}
			logger.WriteInfo("Done");
			return 0;
		}
		catch (Exception exception) {
			Outcome = DataBindingDbOutcome.FromFailure(exception, options.BindingName, options.PackageName);
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
/// Upserts a single row in a remote DB-first data binding.
/// </summary>
public class UpsertDataBindingRowDbCommand(IDataBindingDbService dataBindingDbService, ILogger logger)
	: Command<UpsertDataBindingRowDbOptions> {
	/// <summary>What the last <see cref="Execute"/> did, for a caller that reads it as data (the MCP tool).</summary>
	public DataBindingDbOutcome? Outcome { get; private set; }

	/// <inheritdoc />
	public override int Execute(UpsertDataBindingRowDbOptions options) {
		Outcome = null;
		try {
			dataBindingDbService.UpsertRow(options);
			Outcome = new DataBindingDbOutcome { BindingName = options.BindingName, PackageName = options.PackageName };
			logger.WriteInfo("Done");
			return 0;
		}
		catch (Exception exception) {
			Outcome = DataBindingDbOutcome.FromFailure(exception, options.BindingName, options.PackageName);
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
/// Removes a row from a remote DB-first data binding, and deletes the package schema data record when no
/// bound rows remain.
/// </summary>
public class RemoveDataBindingRowDbCommand(IDataBindingDbService dataBindingDbService, ILogger logger)
	: Command<RemoveDataBindingRowDbOptions> {
	/// <summary>What the last <see cref="Execute"/> did, for a caller that reads it as data (the MCP tool).</summary>
	public DataBindingDbOutcome? Outcome { get; private set; }

	/// <inheritdoc />
	public override int Execute(RemoveDataBindingRowDbOptions options) {
		Outcome = null;
		try {
			dataBindingDbService.RemoveRow(options);
			Outcome = new DataBindingDbOutcome { BindingName = options.BindingName, PackageName = options.PackageName };
			logger.WriteInfo("Done");
			return 0;
		}
		catch (Exception exception) {
			Outcome = DataBindingDbOutcome.FromFailure(exception, options.BindingName, options.PackageName);
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
/// Deletes a remote DB-first data binding from its package and leaves the bound records in the table.
/// </summary>
public class DeleteDataBindingDbCommand(IDataBindingDbService dataBindingDbService, ILogger logger)
	: Command<DeleteDataBindingDbOptions> {
	/// <summary>What the last <see cref="Execute"/> did, for a caller that reads it as data (the MCP tool).</summary>
	public DataBindingDbOutcome? Outcome { get; private set; }

	/// <inheritdoc />
	public override int Execute(DeleteDataBindingDbOptions options) {
		Outcome = null;
		try {
			int? boundRowCount = dataBindingDbService.DeleteBinding(options);
			Outcome = new DataBindingDbOutcome {
				BindingName = options.BindingName,
				PackageName = options.PackageName,
				BoundRowCount = boundRowCount
			};
			string rowWord = boundRowCount == 1 ? "row" : "rows";
			string boundRows = boundRowCount is null ? "" : $" ({boundRowCount} bound {rowWord})";
			logger.WriteInfo($"Deleted binding '{options.BindingName}' from package '{options.PackageName}'{boundRows}. "
				+ "The records stay in the table.");
			logger.WriteInfo("Done");
			return 0;
		}
		catch (Exception exception) {
			Outcome = DataBindingDbOutcome.FromFailure(exception, options.BindingName, options.PackageName);
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
///     Reports which columns a remote DB-first data binding ships, so the transfer contract can be checked without
///     exporting and unpacking the whole package.
/// </summary>
public class ReadDataBindingDbCommand(IDataBindingDbService dataBindingDbService, ILogger logger)
	: Command<ReadDataBindingDbOptions> {

	/// <summary>What the last <see cref="Execute"/> did, for a caller that reads it as data (the MCP tool).</summary>
	public DataBindingDbOutcome? Outcome { get; private set; }

	/// <inheritdoc />
	public override int Execute(ReadDataBindingDbOptions options) {
		Outcome = null;
		try {
			BoundBindingProjection projection = dataBindingDbService.ReadBinding(options);
			Outcome = new DataBindingDbOutcome {
				BindingName = projection.BindingName,
				PackageName = options.PackageName,
				SchemaName = projection.EntitySchemaName,
				BindingUId = projection.BindingUId,
				Columns = projection.GetColumns(),
				Rows = projection.Rows
			};
			logger.WriteInfo($"binding: {projection.BindingName}");
			logger.WriteInfo($"schema:  {projection.EntitySchemaName}");
			logger.WriteInfo($"uId:     {projection.BindingUId}");
			logger.WriteInfo($"rows:    {projection.Rows.Count}");
			IReadOnlyList<string> columns = projection.GetColumns();
			logger.WriteInfo($"columns ({columns.Count}): {string.Join(", ", columns)}");
			for (int index = 0; index < projection.Rows.Count; index++) {
				IReadOnlyDictionary<string, string> row = projection.Rows[index];
				string values = string.Join(", ", row.OrderBy(pair => pair.Key, StringComparer.Ordinal)
					.Select(pair => $"{pair.Key}={pair.Value}"));
				logger.WriteInfo($"row[{index}]: {values}");
			}
			return 0;
		}
		catch (Exception exception) {
			Outcome = DataBindingDbOutcome.FromFailure(exception, options.BindingName, options.PackageName);
			logger.WriteError(exception.Message);
			return 1;
		}
	}

}

/// <summary>
/// Shared DB-first data-binding service used by the CLI commands and MCP tools.
/// </summary>
public interface IDataBindingDbService {
	/// <summary>
	/// Creates a remote DB-first binding for the specified schema, or re-saves an existing one.
	/// </summary>
	/// <remarks>
	/// Every save keeps the columns the binding already stores, plus the primary key and the columns the rows
	/// reference; a binary column is bound with <c>null</c> and never written. <c>ForceUpdateColumns</c> replaces the
	/// "update on install" marks, and <c>Refresh</c> re-saves the binding as stored with its live rows, writing no row.
	/// </remarks>
	/// <exception cref="InvalidOperationException">The request is refused before any write, or the save succeeded but
	/// the post-save check found a column that is not stored; the message says which.</exception>
	DataBindingResult CreateBinding(CreateDataBindingDbOptions options);

	/// <summary>
	/// Answers what <see cref="CreateBinding"/> would do with the same options, and writes nothing: it runs the same
	/// checks and reads, and takes the same decision for every row. The answer is a snapshot of the site.
	/// </summary>
	/// <param name="options">The options of the real call.</param>
	/// <returns>The binding's identity and columns, and one entry per requested row.</returns>
	/// <exception cref="DataBindingDbException"><c>Refresh</c> is set too, or <c>RowsJson</c> has the wrong
	/// shape; refused before any read of the site.</exception>
	/// <exception cref="InvalidOperationException">The refusal <see cref="CreateBinding"/> gives before its first
	/// write.</exception>
	DataBindingResolution ResolveBinding(CreateDataBindingDbOptions options);

	/// <summary>
	/// Upserts a single row in a remote DB-first binding. The re-save keeps every stored column.
	/// </summary>
	/// <exception cref="InvalidOperationException">The request is refused, or the save succeeded but the post-save
	/// check found a column that is not stored; in that case the row write has already happened.</exception>
	void UpsertRow(UpsertDataBindingRowDbOptions options);

	/// <summary>
	/// Removes a row from a remote DB-first binding and deletes the package schema data record when empty. When rows
	/// remain, the binding is re-saved with every column it stores.
	/// </summary>
	/// <exception cref="InvalidOperationException">The request is refused, or the re-save succeeded but the post-save
	/// check found a column that is not stored.</exception>
	void RemoveRow(RemoveDataBindingRowDbOptions options);

	/// <summary>
	/// Deletes a remote DB-first binding (the package schema data record) from its package without touching
	/// the records it bound: they stay in the table. Works for a binding that holds rows and for an empty one.
	/// </summary>
	/// <param name="options">Environment, package name and binding name.</param>
	/// <returns>The number of rows the binding held when it was deleted; <see langword="null"/> when the site refused
	/// to read them, which is also written as a warning. The delete does not depend on them.</returns>
	/// <exception cref="InvalidOperationException">The package does not exist on the environment, or the
	/// binding does not exist in that package; nothing is deleted in either case.</exception>
	int? DeleteBinding(DeleteDataBindingDbOptions options);

	/// <summary>
	/// Reads what a remote DB-first binding actually ships: its entity schema and, per row, the exact set of
	/// bound columns.
	/// </summary>
	/// <remarks>
	///     A binding ships ONLY the columns it was created with, and that projection — not the live record — is what
	///     transfers to the next environment.
	/// </remarks>
	/// <exception cref="InvalidOperationException">The package or the binding does not exist on the environment.</exception>
	BoundBindingProjection ReadBinding(ReadDataBindingDbOptions options);
}

/// <summary>
///     What a DB-first data binding ships, as read back from the environment.
/// </summary>
/// <param name="BindingName">Binding folder name, i.e. the <c>SysPackageSchemaData.Name</c>.</param>
/// <param name="EntitySchemaName">Entity schema the binding carries rows for.</param>
/// <param name="BindingUId">Identifier of the package-schema-data record.</param>
/// <param name="Rows">One entry per bound row: the column names mapped to their bound values.</param>
public sealed record BoundBindingProjection(
	string BindingName,
	string EntitySchemaName,
	Guid BindingUId,
	IReadOnlyList<IReadOnlyDictionary<string, string>> Rows) {

	/// <summary>
	///     The column names the binding stores (<c>SysPackageSchemaDataColumn</c>). The row read hides some of them,
	///     binary columns among them, so <see cref="GetColumns"/> adds these.
	/// </summary>
	public IReadOnlyList<string> StoredColumns { get; init; } = [];

	/// <summary>
	///     Every column name the binding ships, across all rows and the stored columns, in stable order.
	/// </summary>
	public IReadOnlyList<string> GetColumns() =>
		Rows.SelectMany(row => row.Keys).Concat(StoredColumns).Distinct(StringComparer.Ordinal)
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();
}

public interface ILookupRegistrationService {
	void EnsureLookupRegistration(string packageName, string lookupSchemaName, string lookupTitle);
}

internal sealed class LookupRegistrationService(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IPackageDataBindingWriter bindingWriter,
	ILogger logger) : ILookupRegistrationService {
	private const string LookupSectionSchemaName = "Lookup";
	private static readonly HashSet<string> SkippedLookupBindingColumns = new(StringComparer.OrdinalIgnoreCase) {
		"CreatedBy",
		"ModifiedBy"
	};

	public void EnsureLookupRegistration(string packageName, string lookupSchemaName, string lookupTitle) {
		if (string.IsNullOrWhiteSpace(packageName)) {
			throw new InvalidOperationException("Package name is required for lookup registration.");
		}
		if (string.IsNullOrWhiteSpace(lookupSchemaName)) {
			throw new InvalidOperationException("Lookup schema name is required for lookup registration.");
		}

		string resolvedLookupTitle = string.IsNullOrWhiteSpace(lookupTitle)
			? lookupSchemaName
			: lookupTitle.Trim();
		PackageRef packageRef = bindingWriter.ResolvePackage(packageName);
		DataBindingDbSchema lookupBindingSchema =
			BuildLookupBindingSchema(bindingWriter.FetchSchema(LookupSectionSchemaName));
		DataBindingDbSchema registeredLookupSchema = bindingWriter.FetchSchema(lookupSchemaName);
		LookupRegistrationRow? lookupRegistrationRow = FindLookupRegistrationRow(registeredLookupSchema.EntitySchemaUId);
		string lookupRegistrationRowId = EnsureLookupRegistrationRow(
			lookupBindingSchema.SchemaColumns,
			registeredLookupSchema.EntitySchemaUId,
			resolvedLookupTitle,
			lookupRegistrationRow);
		string bindingName = BuildBindingName(lookupSchemaName);
		PackageDataBindingRef? existingBinding = bindingWriter.FindBinding(packageRef.UId, bindingName);
		if (existingBinding is not null &&
			!string.Equals(existingBinding.EntitySchemaName, LookupSectionSchemaName, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(
				string.IsNullOrWhiteSpace(existingBinding.EntitySchemaName)
					? $"Package schema data '{bindingName}' already exists, but the environment did not report "
						+ "which entity schema it delivers, so it cannot be confirmed as the Lookup binding."
					: $"Package schema data '{bindingName}' already exists for schema "
						+ $"'{existingBinding.EntitySchemaName}'.");
		}

		bindingWriter.SaveBinding(
			packageRef,
			bindingName,
			LookupSectionSchemaName,
			lookupBindingSchema,
			[lookupRegistrationRowId],
			existingBinding?.UId);
		logger.WriteInfo($"Lookup '{lookupSchemaName}' registered in Lookups.");
	}

	private LookupRegistrationRow? FindLookupRegistrationRow(Guid lookupSchemaUId) {
		LookupRegistrationSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<LookupRegistrationSelectResponse>(
			applicationClient,
			serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(
				LookupSectionSchemaName,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"SysEntitySchemaUId",
						lookupSchemaUId.ToString(),
						SelectQueryHelper.GuidDataValueType)
				]));
		if (response.Rows.Count > 1) {
			throw new InvalidOperationException(
				$"Lookup '{lookupSchemaUId}' already has multiple registrations in Lookup.");
		}

		LookupRegistrationRowDto? row = response.Rows.SingleOrDefault();
		if (row is null) {
			return null;
		}
		if (!Guid.TryParse(row.Id, out Guid parsedRowId)) {
			throw new InvalidOperationException(
				$"Lookup registration row for schema '{lookupSchemaUId}' returned an invalid Id.");
		}

		return new LookupRegistrationRow(parsedRowId, row.Name ?? string.Empty);
	}

	private string EnsureLookupRegistrationRow(
		IReadOnlyList<DataBindingSchemaColumn> lookupSchemaColumns,
		Guid lookupSchemaUId,
		string lookupTitle,
		LookupRegistrationRow? existingRow) {
		if (existingRow is null) {
			string rowId = Guid.NewGuid().ToString();
			SiteHttpResponse response = SiteCall.Post(applicationClient,
				serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Insert),
				BuildLookupInsertBody(rowId, lookupTitle, lookupSchemaUId, lookupSchemaColumns));
			DataServiceResponse.ThrowIfUnsuccessful(response, "InsertQuery");
			return rowId;
		}
		if (!string.Equals(existingRow.Name, lookupTitle, StringComparison.Ordinal)) {
			SiteHttpResponse response = SiteCall.Post(applicationClient,
				serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Update),
				BuildLookupUpdateBody(existingRow.RowId.ToString(), lookupTitle, lookupSchemaColumns));
			DataServiceResponse.ThrowIfUnsuccessful(response, "UpdateQuery");
		}

		return existingRow.RowId.ToString();
	}

	private static DataBindingDbSchema BuildLookupBindingSchema(DataBindingDbSchema schema) {
		List<DataBindingSchemaColumn> bindingColumns = schema.SchemaColumns
			.Where(column => !SkippedLookupBindingColumns.Contains(column.Name))
			.ToList();
		return new DataBindingDbSchema(
			schema.EntitySchemaUId,
			schema.SchemaName,
			bindingColumns.Select(column => column.Name).ToList(),
			bindingColumns);
	}

	private static string BuildLookupInsertBody(
		string rowId,
		string lookupTitle,
		Guid lookupSchemaUId,
		IReadOnlyList<DataBindingSchemaColumn> lookupSchemaColumns) {
		return JsonSerializer.Serialize(new {
			rootSchemaName = LookupSectionSchemaName,
			columnValues = new {
				items = new Dictionary<string, object> {
					["Id"] = CreateColumnValueExpression(
						ResolveInsertDataValueType("Id", lookupSchemaColumns),
						rowId),
					["Name"] = CreateColumnValueExpression(
						ResolveInsertDataValueType("Name", lookupSchemaColumns),
						lookupTitle),
					["SysEntitySchemaUId"] = CreateColumnValueExpression(
						ResolveInsertDataValueType("SysEntitySchemaUId", lookupSchemaColumns),
						lookupSchemaUId.ToString())
				}
			}
		});
	}

	private static string BuildLookupUpdateBody(
		string rowId,
		string lookupTitle,
		IReadOnlyList<DataBindingSchemaColumn> lookupSchemaColumns) {
		return JsonSerializer.Serialize(new {
			rootSchemaName = LookupSectionSchemaName,
			columnValues = new {
				items = new Dictionary<string, object> {
					["Name"] = CreateColumnValueExpression(
						ResolveInsertDataValueType("Name", lookupSchemaColumns),
						lookupTitle)
				}
			},
			filters = BuildPrimaryKeyFilter(rowId)
		});
	}

	private static object CreateColumnValueExpression(int dataValueType, string value) {
		return new {
			expressionType = 2,
			parameter = new {
				dataValueType,
				value
			}
		};
	}

	private static int ResolveInsertDataValueType(
		string columnName,
		IReadOnlyList<DataBindingSchemaColumn> schemaColumns) {
		DataBindingSchemaColumn? column = schemaColumns
			.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
		int dataValueType = column?.DataValueType ?? 1;
		if (dataValueType is 26 or 27 or 28 or 29 or 30) {
			dataValueType = 1;
		}

		return dataValueType;
	}

	private static object BuildPrimaryKeyFilter(string keyValue) {
		return new {
			filterType = 6,
			isEnabled = true,
			trimDateTimeParameterToDate = false,
			logicalOperation = 0,
			items = new {
				primaryFilter = new {
					filterType = 1,
					comparisonType = 3,
					isEnabled = true,
					trimDateTimeParameterToDate = false,
					leftExpression = new {
						expressionType = 0,
						columnPath = "Id"
					},
					rightExpression = new {
						expressionType = 2,
						parameter = new {
							dataValueType = 0,
							value = keyValue
						}
					}
				}
			}
		};
	}

	private static string BuildBindingName(string lookupSchemaName) {
		return $"Lookup_{lookupSchemaName}";
	}

	private sealed record LookupRegistrationRow(Guid RowId, string Name);

	private sealed class LookupRegistrationSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<LookupRegistrationRowDto> Rows { get; init; } = [];
	}

	private sealed class LookupRegistrationRowDto {
		[JsonPropertyName("Id")]
		public string? Id { get; init; }

		[JsonPropertyName("Name")]
		public string? Name { get; init; }
	}

}

[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
	Justification = "The service composes independent DI collaborators (client, URL builder, binding writer, localizer, "
		+ "column type resolver, snapshot reader, passthrough guard, logger); a parameter object would hide the injected "
		+ "contract without changing behaviour, as in the other commands with many collaborators.")]
internal sealed class DataBindingDbService(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IPackageDataBindingWriter bindingWriter,
	IDataBindingDbLocalizer localizer,
	IBindingBinaryColumnTypeResolver binaryColumnTypeResolver,
	IDataBindingSnapshotReader snapshotReader,
	ICredentialPassthroughToolGuard passthroughGuard,
	ILogger logger) : IDataBindingDbService {

	/// <summary>Creatio runtime <c>dataValueType</c> of a native Color column.</summary>
	private const int ColorRuntimeDataValueType = 18;

	/// <summary>
	/// Creatio runtime <c>dataValueType</c> of a binary column (Binary or File; the runtime cannot tell them apart). A
	/// binding carries its live value; the DB path never writes it.
	/// </summary>
	private const int BinaryRuntimeDataValueType = DataBindingColumnRules.BinaryRuntimeDataValueType;
	private const int DateTimeRuntimeDataValueType = 7;
	private const int DateRuntimeDataValueType = 8;
	private const int TimeRuntimeDataValueType = 9;

	/// <summary>
	/// Creatio runtime <c>dataValueType</c>s of text columns, as the platform's <c>DataValueType</c> enum numbers them:
	/// Text (1), HashText (23), SecureText (24), the sized text types 27-30 (ShortText, MediumText, MaxSizeText,
	/// LongText; normalized to Text for a query parameter), PhoneText (42), RichText (43), WebText (44) and EmailText
	/// (45). 26 is Mapping, not text, and 31-34 are Float1-4, numbers.
	/// </summary>
	internal static readonly IReadOnlyCollection<int> TextRuntimeDataValueTypes =
		new HashSet<int> { 1, 23, 24, 27, 28, 29, 30, 42, 43, 44, 45 };

	/// <inheritdoc />
	public DataBindingResult CreateBinding(CreateDataBindingDbOptions options) {
		List<DataBindingDbRowInput>? rowInputs = options.Refresh ? null : ParseRowsJson(options.RowsJson);
		(PackageRef packageRef, string bindingName, IReadOnlyList<string>? requestedMarks) = ResolveTarget(options);
		if (options.Refresh) {
			return RefreshBinding(options, packageRef, bindingName, requestedMarks);
		}

		BindingCreatePlan plan = PrepareCreate(
			options, rowInputs, packageRef, bindingName, requestedMarks, resolveOnly: false);
		IReadOnlyList<int> leftOutRows = options.MayBeRepeated ? FindUnrecognisableRows(plan) : [];
		if (leftOutRows.Count > 0 && leftOutRows.Count == plan.Rows.Count) {
			return new DataBindingResult(bindingName, [], [], []) {
				SchemaName = plan.Schema.SchemaName, BindingUId = plan.ExistingBindingUId, LeftOutRows = leftOutRows
			};
		}
		DataBindingDbSchema schema = plan.Schema;
		DataBindingDbSchema bindingSchema = plan.BindingSchema;
		List<string> boundRecordIds = plan.BoundRecordIds;
		(List<DataBindingCreatedRow> createdRows, List<DataBindingCreatedRow> skippedRows, List<string> rowIds) =
			ProcessRows(options.SchemaName, plan.Rows, schema, plan.SiteNames, boundRecordIds, leftOutRows);
		// Written before the binding is saved: the save takes the per-culture snapshot the package ships.
		IReadOnlyList<DataBindingLocalizationWrite> localizationWrites = [];
		Exception? localizationFailure = null;
		if (plan.LocalizationPlan is not null) {
			try {
				localizationWrites = localizer.Write(
					plan.LocalizationPlan, options.SchemaName,
					PairRowIds(rowIds, [.. plan.Localizations.Where((_, index) => !leftOutRows.Contains(index))]));
			}
			catch (Exception exception) when (exception is not OperationCanceledException) {
				// The rows are already in the table. Saving the binding anyway keeps them in the package, so a
				// failed translation never leaves inserted rows that no package ships.
				localizationFailure = exception;
			}
		}
		DataBindingDbSchema? savedSchema = null;
		Guid savedBindingUId = Guid.Empty;
		try {
			if (plan.ExistingBindingUId.HasValue) {
				bindingWriter.ResaveBinding(
					packageRef, bindingName, new DataBindingContent(options.SchemaName, bindingSchema, boundRecordIds),
					plan.ExistingBindingUId.Value, plan.StoredShape, plan.ColumnPolicy);
				savedBindingUId = plan.ExistingBindingUId.Value;
			} else {
				savedBindingUId = bindingWriter.SaveBinding(
					packageRef, bindingName, options.SchemaName, bindingSchema, boundRecordIds,
					columnPolicy: plan.ColumnPolicy);
			}
			savedSchema = bindingSchema;
		}
		catch (Exception exception) when (localizationFailure is not null && exception is not OperationCanceledException) {
			throw new DataBindingDbException(DataBindingDbException.TranslationsFailedBindingNotSaved,
				$"{localizationFailure.Message}{DescribeWrittenLocalizations(localizationFailure)}"
				+ $"{DescribeCreatedRows(createdRows)} Saving binding "
				+ $"'{bindingName}' of package '{options.PackageName}' then failed too, so the binding was NOT saved: "
				+ exception.Message,
				exception, [.. createdRows.Select(row => row.Id)]);
		}

		if (localizationFailure is not null) {
			throw new DataBindingDbException(DataBindingDbException.TranslationsFailedBindingSaved,
				$"{localizationFailure.Message}{DescribeWrittenLocalizations(localizationFailure)}"
				+ $"{DescribeCreatedRows(createdRows)} The rows and binding '{bindingName}' of package "
				+ $"'{options.PackageName}' were saved; run the same call again to retry the translations.",
				localizationFailure, [.. createdRows.Select(row => row.Id)]);
		}

		WarnUncarriedBinaryColumns(bindingName, schema, savedSchema);
		VerifySavedColumns(packageRef, bindingName, savedBindingUId, savedSchema);
		return new DataBindingResult(bindingName, createdRows, skippedRows, localizationWrites) {
			SchemaName = savedSchema.SchemaName,
			BindingUId = savedBindingUId,
			Columns = savedSchema.ColumnNames,
			LeftOutRows = leftOutRows
		};
	}

	/// <summary>
	/// The positions of the rows an earlier run may have written without a trace. A row is recognised in the table by its
	/// <c>Id</c>, or by its <c>Name</c> when the object has one and the read of the names was not cut at its limit.
	/// </summary>
	private static List<int> FindUnrecognisableRows(BindingCreatePlan plan) {
		bool hasName = plan.Schema.SchemaColumns
			.Any(column => string.Equals(column.Name, "Name", StringComparison.OrdinalIgnoreCase));
		return [.. Enumerable.Range(0, plan.Rows.Count).Where(index => !IsRecognisable(plan.Rows[index]))];

		bool IsRecognisable(Dictionary<string, JsonNode?> row) {
			if (Guid.TryParse(ReadSentRowId(row), out _)) {
				return true;
			}
			string? name = ReadRowName(row);
			return hasName && !string.IsNullOrWhiteSpace(name)
				&& (!plan.SiteNames.Incomplete || plan.SiteNames.IdsByName.ContainsKey(name));
		}
	}

	/// <inheritdoc />
	public DataBindingResolution ResolveBinding(CreateDataBindingDbOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		if (options.Refresh) {
			throw new DataBindingDbException(DataBindingDbException.Argument,
				"resolve-only cannot be combined with refresh: a refresh takes no rows, so there is nothing to resolve. "
				+ "Nothing was read or written. Send one of the two.");
		}

		List<DataBindingDbRowInput>? rowInputs = ParseRowsJson(options.RowsJson);
		(PackageRef packageRef, string bindingName, IReadOnlyList<string>? requestedMarks) = ResolveTarget(options);
		BindingCreatePlan plan = PrepareCreate(
			options, rowInputs, packageRef, bindingName, requestedMarks, resolveOnly: true);
		List<DataBindingResolvedRow> rows =
			DecideRows(options.SchemaName, plan.Rows, plan.SiteNames, ReadSentRowId, earlierRowsAreInserted: false)
				.Select(decision => DescribeDecision(decision, plan))
				.ToList();
		return new DataBindingResolution {
			BindingName = bindingName,
			SchemaName = plan.Schema.SchemaName,
			BindingUId = plan.ExistingBindingUId,
			Columns = plan.BindingSchema.ColumnNames,
			RowsAlreadyBound = plan.ExistingBindingUId.HasValue ? plan.BoundRecordIds.Count : null,
			NamesIncomplete = plan.SiteNames.Incomplete,
			Rows = rows
		};
	}

	/// <summary>The target of a create, a refresh or a resolve-only call: the package, the binding name and the
	/// requested "update on install" marks.</summary>
	private (PackageRef Package, string BindingName, IReadOnlyList<string>? RequestedMarks) ResolveTarget(
		CreateDataBindingDbOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		ValidateEnvironment(options);

		PackageRef packageRef = bindingWriter.ResolvePackage(options.PackageName);
		string bindingName = string.IsNullOrWhiteSpace(options.BindingName)
			? options.SchemaName
			: options.BindingName.Trim();
		return (packageRef, bindingName, DataBindingForceUpdateMarks.Normalize(options.ForceUpdateColumns));
	}

	/// <summary>
	/// Runs every check and read of a create that comes before its first write. It writes nothing, and resolve-only
	/// runs it too, so a refusal here is the same for both: keep writes out of it. A warning that reports a change needs
	/// its own text for <paramref name="resolveOnly"/>, where the change is not made.
	/// </summary>
	private BindingCreatePlan PrepareCreate(CreateDataBindingDbOptions options, List<DataBindingDbRowInput>? rowInputs,
		PackageRef packageRef, string bindingName, IReadOnlyList<string>? requestedMarks, bool resolveOnly) {
		DataBindingDbSchema schema = bindingWriter.FetchSchema(options.SchemaName);
		List<Dictionary<string, JsonNode?>>? rows = rowInputs?.Select(input => input.Values).ToList();
		ValidateRequestedBindingColumnsSupported(schema, rows);
		List<DataBindingRowLocalization> localizations = rowInputs?.Select(input => input.Localization).ToList() ?? [];
		DataBindingLocalizationPlan? localizationPlan = localizer.Validate(
			options.SchemaName, packageRef.UId, schema.SchemaColumns, localizations);
		if (localizationPlan is not null) {
			ValidateProfileCultureValues(rowInputs ?? [], localizationPlan.ProfileCulture);
		}

		PackageDataBindingRef? existingBinding = bindingWriter.FindBinding(packageRef.UId, bindingName);
		if (existingBinding is not null) {
			RefuseBindingOfAnotherSchema(existingBinding, bindingName, packageRef.Name, options.SchemaName,
				"No row was written; save the rows with create-data-binding-db and another binding name, or pass the schema the "
				+ "binding delivers.");
		}
		Guid? existingBindingUId = existingBinding?.UId;
		// Read what the binding stores before any row changes, so a failed read leaves nothing half-written.
		StoredBindingShape? storedShape = existingBindingUId.HasValue
			? bindingWriter.ReadStoredShape(packageRef, existingBindingUId.Value)
			: null;
		List<Dictionary<string, JsonNode?>> existingBoundRows = existingBindingUId.HasValue
			? bindingWriter.FetchBoundRows(existingBindingUId.Value)
			: [];
		List<string> boundRecordIds = ExtractBoundRecordIds(existingBoundRows);
		RefuseSecretSettingValueRows(options.SchemaName, existingBoundRows, rows);
		// Projected before any row is written: the rows add only their Id, which is always projected, and a refused
		// column or mark then leaves the table as it was.
		DataBindingDbSchema bindingSchema = BuildBindingSchemaProjection(
			schema, packageRef, storedShape, resolveOnly, existingBoundRows, rows, LocalizedColumnRowSet(localizations));
		DataBindingColumnPolicy? columnPolicy = BuildRequestedColumnPolicy(
			bindingName, packageRef.Name, bindingSchema, storedShape, requestedMarks, resolveOnly);

		SiteNames siteNames = ShouldFetchExistingNames(schema, rows)
			? FetchExistingEntityNames(options.SchemaName)
			: new SiteNames(new Dictionary<string, List<string>>(), Incomplete: false);
		return new BindingCreatePlan {
			Schema = schema,
			BindingSchema = bindingSchema,
			Rows = rows ?? [],
			Localizations = localizations,
			LocalizationPlan = localizationPlan,
			ExistingBindingUId = existingBindingUId,
			StoredShape = storedShape,
			BoundRecordIds = boundRecordIds,
			ColumnPolicy = columnPolicy,
			SiteNames = siteNames
		};
	}

	/// <summary>What a create found out before its first write.</summary>
	private sealed record BindingCreatePlan {
		/// <summary>The entity schema with every runtime column.</summary>
		public required DataBindingDbSchema Schema { get; init; }

		/// <summary>The columns the saved binding carries.</summary>
		public required DataBindingDbSchema BindingSchema { get; init; }

		public required List<Dictionary<string, JsonNode?>> Rows { get; init; }

		/// <summary>The translations of each row of <see cref="Rows"/>, by position.</summary>
		public required List<DataBindingRowLocalization> Localizations { get; init; }

		/// <summary><see langword="null"/> when no row asks for a translation.</summary>
		public DataBindingLocalizationPlan? LocalizationPlan { get; init; }

		public Guid? ExistingBindingUId { get; init; }

		public StoredBindingShape? StoredShape { get; init; }

		/// <summary>The ids the existing binding holds; the real call appends the requested rows to it.</summary>
		public required List<string> BoundRecordIds { get; init; }

		public DataBindingColumnPolicy? ColumnPolicy { get; init; }

		public required SiteNames SiteNames { get; init; }
	}

	/// <summary>The records of the entity table by Name, ignoring case, each Name with its ids in read order.</summary>
	/// <param name="IdsByName">Name to the ids of the records that carry it; a row binds to the first.</param>
	/// <param name="Incomplete">The read returned as many rows as it asked for, so records may be missing.</param>
	private sealed record SiteNames(IReadOnlyDictionary<string, List<string>> IdsByName, bool Incomplete);

	/// <summary>What a create does with one requested row.</summary>
	/// <param name="Index">The row's position in the request.</param>
	/// <param name="Id">The id the row ends up with; <see langword="null"/> only in resolve-only, when the real call
	/// would generate it.</param>
	/// <param name="MatchedBy"><see cref="DataBindingCreatedRow.MatchedByName"/> or
	/// <see cref="DataBindingCreatedRow.MatchedById"/>; <see langword="null"/> when the row is inserted.</param>
	/// <param name="MatchedRow">The earlier row of the request it matched, when no record of the site did.</param>
	private sealed record RowDecision(int Index, string? Id, string? MatchedBy = null, int? MatchedRow = null);

	private const int MaxNameCandidates = 10;

	private static DataBindingResolvedRow DescribeDecision(RowDecision decision, BindingCreatePlan plan) {
		Dictionary<string, JsonNode?> row = plan.Rows[decision.Index];
		bool matchedByName = decision.MatchedBy == DataBindingCreatedRow.MatchedByName;
		string? sentId = ReadSentRowId(row);
		List<string>? candidates = null;
		if (matchedByName && ReadRowName(row) is { } name) {
			plan.SiteNames.IdsByName.TryGetValue(name, out candidates);
		}
		bool ambiguous = candidates is { Count: > 1 };
		DataBindingRowLocalization localization = plan.Localizations[decision.Index];
		return new DataBindingResolvedRow {
			Index = decision.Index,
			Action = decision.MatchedBy is null ? DataBindingResolvedRow.Create : DataBindingResolvedRow.BindExisting,
			Id = decision.Id,
			MatchedBy = decision.MatchedBy,
			MatchedRow = decision.MatchedRow,
			RequestedId = matchedByName && sentId is not null && !IsSameId(sentId, decision.Id) ? sentId : null,
			NameCandidates = ambiguous ? candidates.Take(MaxNameCandidates).ToList() : null,
			NameCandidateCount = ambiguous ? candidates.Count : null,
			LocalizedColumns = plan.LocalizationPlan is not null && localization.Cultures.Count > 0
				? plan.LocalizationPlan.ColumnsByCulture(localization).ToDictionary(
					culture => culture.Culture, culture => culture.Columns)
				: null
		};
	}

	private static bool IsSameId(string left, string? right) =>
		Guid.TryParse(left, out Guid leftId) && Guid.TryParse(right, out Guid rightId)
			? leftId == rightId
			: string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Re-saves an existing binding as it is stored - columns, keys, marks and install type - with the bound rows that
	/// still exist on the environment, so the platform takes a fresh snapshot of their values.
	/// </summary>
	/// <exception cref="InvalidOperationException">The call names rows, the binding does not exist or delivers another
	/// schema, it stores no rows, or none of its rows exists any more; nothing is saved in any of these cases.</exception>
	private DataBindingResult RefreshBinding(CreateDataBindingDbOptions options, PackageRef packageRef, string bindingName,
		IReadOnlyList<string>? requestedMarks) {
		if (!string.IsNullOrWhiteSpace(options.RowsJson)) {
			throw new InvalidOperationException(
				"--refresh re-saves the binding with the rows it already stores; it cannot be combined with --rows. "
				+ "Add rows without --refresh, or with upsert-data-binding-row-db.");
		}
		PackageDataBindingRef existing = bindingWriter.FindBinding(packageRef.UId, bindingName)
			?? throw new InvalidOperationException(
				$"Binding '{bindingName}' does not exist in package '{packageRef.Name}', so there is nothing to refresh. "
				+ "Check the binding name, or create the binding without --refresh.");
		RefuseBindingOfAnotherSchema(existing, bindingName, packageRef.Name, options.SchemaName,
			"--refresh re-saves the binding as stored; pass its own schema.");

		StoredBindingShape? storedShape = bindingWriter.ReadStoredShape(packageRef, existing.UId);
		List<Dictionary<string, JsonNode?>> boundRows = bindingWriter.FetchBoundRows(existing.UId);
		List<string> boundIds = ExtractBoundRecordIds(boundRows);
		if (boundIds.Count == 0) {
			throw new InvalidOperationException(
				$"Binding '{bindingName}' of package '{packageRef.Name}' stores no rows, so there is nothing to refresh.");
		}
		IReadOnlyCollection<Guid> liveIds = bindingWriter.FindExistingRowIds(options.SchemaName,
			boundIds.Select(id => Guid.TryParse(id, out Guid parsed) ? parsed : Guid.Empty)
				.Where(id => id != Guid.Empty).Distinct().ToList());
		List<string> keptIds = boundIds
			.Where(id => Guid.TryParse(id, out Guid parsed) && liveIds.Contains(parsed))
			.ToList();
		if (keptIds.Count == 0) {
			throw new InvalidOperationException(
				$"None of the {boundIds.Count} row(s) of binding '{bindingName}' of package '{packageRef.Name}' exists in "
				+ $"'{options.SchemaName}' any more, so a refresh would ship an empty binding. Nothing was saved; delete "
				+ "the binding with delete-data-binding-db if it is no longer needed.");
		}
		foreach (string droppedId in boundIds.Except(keptIds, StringComparer.OrdinalIgnoreCase)) {
			logger.WriteWarning(
				$"Row '{droppedId}' of binding '{bindingName}' no longer exists in '{options.SchemaName}', so the "
				+ "refreshed binding no longer ships it.");
		}

		DataBindingDbSchema schema = bindingWriter.FetchSchema(options.SchemaName);
		HashSet<string> kept = new(keptIds, StringComparer.OrdinalIgnoreCase);
		List<Dictionary<string, JsonNode?>> keptRows = boundRows
			.Where(row => ExtractBoundRecordIds([row]).Any(kept.Contains))
			.ToList();
		// A refresh re-snapshots every live value, so the SecureText guard of the other DB-path saves applies here too.
		RefuseSecretSettingValueRows(options.SchemaName, keptRows);
		DataBindingDbSchema bindingSchema = BuildBindingSchemaProjection(
			schema, packageRef, storedShape, resolveOnly: false, keptRows);
		DataBindingColumnPolicy? columnPolicy = BuildRequestedColumnPolicy(
			bindingName, packageRef.Name, bindingSchema, storedShape, requestedMarks, resolveOnly: false);
		bindingWriter.ResaveBinding(packageRef, bindingName,
			new DataBindingContent(options.SchemaName, bindingSchema, keptIds), existing.UId, storedShape, columnPolicy);
		WarnUncarriedBinaryColumns(bindingName, schema, bindingSchema);
		VerifySavedColumns(packageRef, bindingName, existing.UId, bindingSchema);
		logger.WriteInfo($"Binding '{bindingName}' of package '{packageRef.Name}' refreshed with {keptIds.Count} row(s).");
		return new DataBindingResult(bindingName, [], [], []) {
			SchemaName = bindingSchema.SchemaName,
			BindingUId = existing.UId,
			Columns = bindingSchema.ColumnNames
		};
	}

	/// <summary>
	/// Refuses to save a binding under another schema than the one it stores: its bound ids are records of that
	/// schema's table. A schema the environment did not report cannot be confirmed, so it is refused too.
	/// </summary>
	private static void RefuseBindingOfAnotherSchema(PackageDataBindingRef existing, string bindingName,
		string packageName, string schemaName, string advice) {
		if (string.Equals(existing.EntitySchemaName, schemaName, StringComparison.OrdinalIgnoreCase)) {
			return;
		}
		throw new InvalidOperationException(string.IsNullOrWhiteSpace(existing.EntitySchemaName)
			? $"Binding '{bindingName}' of package '{packageName}' exists, but the environment did not report "
				+ $"which entity schema it delivers, so it cannot be confirmed as a binding of '{schemaName}'."
			: $"Binding '{bindingName}' of package '{packageName}' delivers schema '{existing.EntitySchemaName}', "
				+ $"not '{schemaName}'. {advice}");
	}

	/// <summary>
	/// Warns when a binding of <c>SysModuleReport</c> does not carry <c>File</c>: the package then ships the printables
	/// without their template, which the caller would otherwise learn only on the target. Only this column is named;
	/// other binary columns (<c>SysSettingsValue.BinaryValue</c>, a hidden legacy photo) are usually left out on purpose.
	/// </summary>
	private void WarnUncarriedBinaryColumns(string bindingName, DataBindingDbSchema schema,
		DataBindingDbSchema bindingSchema) {
		if (!string.Equals(schema.SchemaName, PrintableSchemaName, StringComparison.OrdinalIgnoreCase)
			|| !schema.SchemaColumns.Any(column => IsPrintableFile(column.Name)
				&& column.DataValueType == BinaryRuntimeDataValueType)
			|| bindingSchema.SchemaColumns.Any(column => IsPrintableFile(column.Name))) {
			return;
		}
		logger.WriteWarning(
			$"Binding '{bindingName}' does not carry binary column 'File' of '{PrintableSchemaName}', so the package ships "
			+ "the printables without their template. Bind printables with bind-printable, which binds the template and "
			+ "the table parts and checks the template; or name 'File' with a null value in a row of --rows (without "
			+ "--refresh), so that the binding stores its live value.");

		static bool IsPrintableFile(string name) => string.Equals(name, PrintableFileColumn, StringComparison.OrdinalIgnoreCase);
	}

	private const string PrintableSchemaName = "SysModuleReport";
	private const string PrintableFileColumn = "File";

	/// <summary>
	/// Builds the column policy for the marks a call set with <c>force-update-columns</c>: the stored key columns (or
	/// <c>Id</c> for a new binding) with exactly the requested marks. Warns about each stored mark the call cleared.
	/// </summary>
	/// <returns><see langword="null"/> when the call set no marks, so the writer keeps the stored ones.</returns>
	/// <exception cref="InvalidOperationException">A requested column is a key column or is not bound.</exception>
	private DataBindingColumnPolicy? BuildRequestedColumnPolicy(string bindingName, string packageName,
		DataBindingDbSchema bindingSchema, StoredBindingShape? storedShape, IReadOnlyList<string>? requestedMarks,
		bool resolveOnly) {
		if (requestedMarks is null && !resolveOnly) {
			// The save reads the stored policy itself then, and warns about the keys it no longer delivers.
			return null;
		}
		DataBindingColumnPolicy? stored = null;
		if (storedShape is not null) {
			stored = storedShape.ToColumnPolicy(bindingSchema, out IReadOnlyList<string> undeliveredKeys);
			if (undeliveredKeys.Count > 0) {
				logger.WriteWarning(
					PackageDataBindingWriter.BuildUndeliveredKeysWarning(bindingName, packageName, undeliveredKeys, resolveOnly));
			}
		}
		if (requestedMarks is null) {
			return null;
		}
		IReadOnlyCollection<string> keys = stored?.KeyColumns
			?? bindingSchema.SchemaColumns
				.Select(column => column.Name)
				.Where(name => string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase))
				.ToList();
		IReadOnlyList<string> marks = DataBindingForceUpdateMarks.Resolve(
			bindingName, requestedMarks, bindingSchema.SchemaColumns.Select(column => column.Name), keys);
		IReadOnlyList<string> cleared = DataBindingForceUpdateMarks.Cleared(stored?.ForceUpdateColumns ?? [], marks);
		if (cleared.Count > 0) {
			logger.WriteWarning(DataBindingForceUpdateMarks.BuildClearedWarning(bindingName, cleared, resolveOnly));
		}
		return new DataBindingColumnPolicy(keys, marks);
	}

	/// <summary>
	/// Names the rows this call inserted, so a caller whose translation write failed knows which records are new.
	/// </summary>
	private static string DescribeCreatedRows(IReadOnlyList<DataBindingCreatedRow> createdRows) =>
		createdRows.Count == 0
			? string.Empty
			: " Rows created by this call: " + string.Join(", ", createdRows.Select(row => row.Id)) + ".";

	/// <summary>
	/// Lists the rows and cultures a failed localization write had already written, so the caller knows which
	/// records now carry translations.
	/// </summary>
	private static string DescribeWrittenLocalizations(Exception localizationFailure) {
		if (localizationFailure is not DataBindingLocalizationException { Written.Count: > 0 } failure) {
			return string.Empty;
		}

		return " Translations already written: "
			+ string.Join("; ", failure.Written.Select(write =>
				$"{write.RowId} ({write.RowLabel}) [{write.Culture}]: {string.Join(", ", write.Columns)}"))
			+ ".";
	}

	/// <summary>
	/// Refuses a profile-culture translation that differs from the row's own value of the same column. The insert
	/// writes <c>values</c> in the profile culture, so a different translation would rename the record after the
	/// insert, and a re-run of the same call - which matches existing rows by <c>Name</c> - would insert a duplicate.
	/// A profile-culture translation of a column missing from <c>values</c> is refused too: on a row matched by
	/// <c>Id</c> it would rewrite the stored value, and translating adds cultures without rewriting the record.
	/// </summary>
	/// <exception cref="InvalidOperationException">A row's profile-culture translation differs from its value or has no
	/// value to match.</exception>
	private static void ValidateProfileCultureValues(IEnumerable<DataBindingDbRowInput> rowInputs, string profileCulture) {
		List<string> failures = [];
		foreach (DataBindingDbRowInput input in rowInputs) {
			KeyValuePair<string, IReadOnlyDictionary<string, string>> profileTranslations = input.Localization.Cultures
				.FirstOrDefault(culture => string.Equals(culture.Key, profileCulture, StringComparison.OrdinalIgnoreCase));
			if (profileTranslations.Value is null) {
				continue;
			}

			foreach ((string column, string translation) in profileTranslations.Value) {
				KeyValuePair<string, JsonNode?> value = input.Values.FirstOrDefault(pair =>
					string.Equals(pair.Key, column, StringComparison.OrdinalIgnoreCase));
				if (value.Key is null) {
					failures.Add(
						$"Row '{input.Localization.RowLabel}' [{profileCulture}] column '{column}': the profile culture "
						+ $"'{profileCulture}' takes its value from 'values', and 'values' has no '{column}'; drop it from "
						+ "'localizations' or pass the same value in 'values'.");
				} else if (!string.Equals(value.Value?.ToString(), translation, StringComparison.Ordinal)) {
					failures.Add(
						$"Row '{input.Localization.RowLabel}' [{profileCulture}] column '{column}': the translation "
						+ $"'{translation}' differs from the row value '{value.Value}'; the profile culture '{profileCulture}' "
						+ "takes its value from 'values', so drop it from 'localizations' or make the two equal.");
				}
			}
		}

		if (failures.Count > 0) {
			throw new InvalidOperationException(
				"Localizations were refused and nothing was written: " + string.Join(" ", failures));
		}
	}

	/// <summary>
	/// Pairs each requested row's translations with the record identifier <see cref="ProcessRows"/> resolved for it.
	/// </summary>
	private static List<(string RowId, DataBindingRowLocalization Localization)> PairRowIds(
		List<string> rowIds,
		List<DataBindingRowLocalization> localizations) {
		if (rowIds.Count != localizations.Count) {
			throw new InvalidOperationException(
				$"Resolved {rowIds.Count} record identifiers for {localizations.Count} requested rows.");
		}

		return rowIds.Zip(localizations).ToList();
	}

	/// <summary>
	/// A localized column ships only when the binding carries it, so a column that appears only in
	/// <c>localizations</c> joins the projection as if a row had referenced it.
	/// </summary>
	private static IEnumerable<Dictionary<string, JsonNode?>> LocalizedColumnRowSet(
		IEnumerable<DataBindingRowLocalization> localizations) {
		Dictionary<string, JsonNode?> columns = localizations
			.SelectMany(localization => localization.Cultures.Values)
			.SelectMany(values => values.Keys)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToDictionary(column => column, _ => (JsonNode?)null, StringComparer.OrdinalIgnoreCase);
		return SingleRowSet(columns);
	}

	private static bool ShouldFetchExistingNames(DataBindingDbSchema schema, List<Dictionary<string, JsonNode?>>? rows) {
		if (rows is not { Count: > 0 }) {
			return false;
		}
		bool schemaHasNameColumn = schema.SchemaColumns
			.Any(c => string.Equals(c.Name, "Name", StringComparison.OrdinalIgnoreCase));
		bool hasNamedRows = rows.Any(r => r.ContainsKey("Name"));
		return schemaHasNameColumn && hasNamedRows;
	}

	/// <summary>
	/// Decides what a create does with each requested row: bind it to the record its <c>Name</c> matches, else to the
	/// record its <c>Id</c> matches, else insert it. Earlier rows count: a later row matches the <c>Name</c> an earlier
	/// row brought and the <c>Id</c> an earlier row created. The real call and resolve-only both run this.
	/// </summary>
	/// <remarks>Lazy on purpose: the real call inserts a row before it asks for the next decision, so the <c>Id</c>
	/// read of a later row sees it. Enumerate it once.</remarks>
	/// <param name="schemaName">The entity schema whose table is read for an <c>Id</c>.</param>
	/// <param name="rows">The requested rows.</param>
	/// <param name="siteNames">The records of the table by <c>Name</c>.</param>
	/// <param name="getRowId">The id of a row: the sent one, or what stands for an id the call did not send.</param>
	/// <param name="earlierRowsAreInserted"><see langword="true"/> in the real call, where the table read finds the
	/// rows created so far; otherwise they are looked up among the earlier decisions.</param>
	/// <param name="leftOutRows">The positions of rows that are not written. They get no decision, and a later row with
	/// the same <c>Name</c> does not count as a repeat of them.</param>
	private IEnumerable<RowDecision> DecideRows(
		string schemaName,
		List<Dictionary<string, JsonNode?>> rows,
		SiteNames siteNames,
		Func<Dictionary<string, JsonNode?>, string?> getRowId,
		bool earlierRowsAreInserted,
		IReadOnlyList<int>? leftOutRows = null) {
		Dictionary<string, (string? Id, int Row)> earlierNames = new(StringComparer.OrdinalIgnoreCase);
		Dictionary<Guid, int> earlierCreatedIds = [];
		for (int index = 0; index < rows.Count; index++) {
			if (leftOutRows?.Contains(index) == true) {
				continue;
			}
			string? rowId = getRowId(rows[index]);
			string? rowName = ReadRowName(rows[index]);
			RowDecision decision = MatchByName(index, rowName, siteNames, earlierNames)
				?? MatchById(schemaName, index, rowId, earlierRowsAreInserted ? null : earlierCreatedIds)
				?? new RowDecision(index, rowId);
			if (decision.MatchedBy != DataBindingCreatedRow.MatchedByName && rowName is not null) {
				earlierNames[rowName] = (rowId, index);
			}
			if (decision.MatchedBy is null && Guid.TryParse(rowId, out Guid createdId)) {
				earlierCreatedIds.TryAdd(createdId, index);
			}
			yield return decision;
		}
	}

	private static RowDecision? MatchByName(int index, string? rowName, SiteNames siteNames,
		Dictionary<string, (string? Id, int Row)> earlierNames) {
		if (rowName is null) {
			return null;
		}
		if (siteNames.IdsByName.TryGetValue(rowName, out List<string>? ids)) {
			return new RowDecision(index, ids[0], DataBindingCreatedRow.MatchedByName);
		}
		return earlierNames.TryGetValue(rowName, out (string? Id, int Row) earlier)
			? new RowDecision(index, earlier.Id, DataBindingCreatedRow.MatchedByName, earlier.Row)
			: null;
	}

	// A row with no Name column (e.g. SysSchemaAdminUnitRight) is bound by its Id, the same way a named row is adopted
	// by its Name, instead of inserting a duplicate.
	private RowDecision? MatchById(string schemaName, int index, string? rowId, Dictionary<Guid, int>? notYetInsertedIds) {
		if (rowId is null) {
			return null;
		}
		if (RowExistsInTable(schemaName, rowId)) {
			return new RowDecision(index, rowId, DataBindingCreatedRow.MatchedById);
		}
		return notYetInsertedIds is not null && Guid.TryParse(rowId, out Guid id)
			&& notYetInsertedIds.TryGetValue(id, out int earlierRow)
			? new RowDecision(index, rowId, DataBindingCreatedRow.MatchedById, earlierRow)
			: null;
	}

	/// <returns>The created and the skipped rows, and the record identifier of every requested row that is not in
	/// <paramref name="leftOutRows"/>, in request order.</returns>
	private (List<DataBindingCreatedRow> CreatedRows, List<DataBindingCreatedRow> SkippedRows, List<string> RowIds) ProcessRows(
		string schemaName,
		List<Dictionary<string, JsonNode?>> rows,
		DataBindingDbSchema schema,
		SiteNames siteNames,
		List<string> boundRecordIds,
		IReadOnlyList<int> leftOutRows) {
		List<DataBindingCreatedRow> createdRows = [];
		List<DataBindingCreatedRow> skippedRows = [];
		List<string> rowIds = [];
		foreach (RowDecision decision in DecideRows(
			schemaName, rows, siteNames, EnsureRowId, earlierRowsAreInserted: true, leftOutRows)) {
			Dictionary<string, JsonNode?> row = rows[decision.Index];
			string rowId = decision.Id;
			if (decision.MatchedBy is null) {
				InsertEntityRow(schemaName, row, schema.SchemaColumns);
			}
			rowIds.Add(rowId);
			AddToBoundIds(boundRecordIds, rowId);
			Dictionary<string, string?> values = row.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString());
			if (decision.MatchedBy == DataBindingCreatedRow.MatchedByName) {
				values["Id"] = rowId;
			}
			(decision.MatchedBy is null ? createdRows : skippedRows).Add(
				new DataBindingCreatedRow(rowId, values, decision.MatchedBy, decision.Index));
		}
		return (createdRows, skippedRows, rowIds);
	}

	private static void AddToBoundIds(List<string> boundRecordIds, string id) {
		if (!boundRecordIds.Contains(id, StringComparer.OrdinalIgnoreCase)) {
			boundRecordIds.Add(id);
		}
	}

	public void UpsertRow(UpsertDataBindingRowDbOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		ValidateEnvironment(options);

		PackageRef packageRef = bindingWriter.ResolvePackage(options.PackageName);
		(string entitySchemaName, Guid bindingUId) = LookupBindingInfo(packageRef.UId, options.BindingName);
		// Read what the binding stores before the row changes, so a failed read leaves nothing half-written.
		StoredBindingShape? storedShape = bindingWriter.ReadStoredShape(packageRef, bindingUId);
		DataBindingDbSchema schema = bindingWriter.FetchSchema(entitySchemaName);
		Dictionary<string, JsonNode?> values = ParseValues(options.ValuesJson);
		ValidateRequestedBindingColumnsSupported(schema, [values]);

		string rowId = EnsureRowId(values);
		List<Dictionary<string, JsonNode?>> existingBoundRows = bindingWriter.FetchBoundRows(bindingUId);
		List<string> existingIds = ExtractBoundRecordIds(existingBoundRows);
		bool rowAlreadyBound = existingIds.Contains(rowId, StringComparer.OrdinalIgnoreCase);
		RefuseSecretSettingValueRows(entitySchemaName, existingBoundRows, SingleRowSet(values));
		// The projection can refuse (a stored secret column); decide it before the live row changes.
		DataBindingDbSchema bindingSchema = BuildBindingSchemaProjection(
			schema, packageRef, storedShape, resolveOnly: false, existingBoundRows, SingleRowSet(values));

		if (rowAlreadyBound || RowExistsInTable(entitySchemaName, rowId)) {
			// Update whether the row is already bound to this package OR exists in the table but is not yet
			// bound: only a row that exists in neither place is a genuine insert.
			UpdateEntityRow(entitySchemaName, rowId, values, schema.SchemaColumns);
		} else {
			InsertEntityRow(entitySchemaName, values, schema.SchemaColumns);
		}
		if (!rowAlreadyBound) {
			existingIds.Add(rowId);
		}

		bindingWriter.ResaveBinding(packageRef, options.BindingName,
			new DataBindingContent(schema.SchemaName, bindingSchema, existingIds), bindingUId, storedShape);
		VerifySavedColumns(packageRef, options.BindingName, bindingUId, bindingSchema);
	}

	/// <inheritdoc />
	public BoundBindingProjection ReadBinding(ReadDataBindingDbOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		ValidateEnvironment(options);

		PackageRef packageRef = bindingWriter.ResolvePackage(options.PackageName);
		(string entitySchemaName, Guid bindingUId) = LookupBindingInfo(packageRef.UId, options.BindingName);
		List<Dictionary<string, JsonNode?>> boundRows = bindingWriter.FetchBoundRows(bindingUId);
		StoredBindingShape? storedShape = bindingWriter.ReadStoredShape(packageRef, bindingUId);
		IReadOnlyList<StoredBindingColumn> storedColumns = storedShape?.Columns ?? [];
		IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> binarySizes =
			ReadBinaryValueSizes(packageRef.Name, options.BindingName, storedColumns);
		IReadOnlyList<IReadOnlyDictionary<string, string>> rows = boundRows
			.Select(row => (IReadOnlyDictionary<string, string>)WithBinaryValues(
				row.ToDictionary(pair => pair.Key, pair => FormatBoundValue(pair.Value), StringComparer.Ordinal),
				binarySizes))
			.ToArray();
		List<string> storedColumnNames = storedColumns
			.Select(column => column.Name)
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Distinct(StringComparer.Ordinal)
			.ToList();
		return new BoundBindingProjection(options.BindingName, entitySchemaName, bindingUId, rows) {
			StoredColumns = storedColumnNames
		};
	}

	/// <summary>
	/// Reads the decoded size of every binary value the binding stores, keyed by row <c>Id</c> and then by column
	/// name. The display read hides binary columns, so the sizes come from the stored snapshot
	/// (<c>SysPackageSchemaData.Data</c>); the content itself is never returned.
	/// </summary>
	private IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> ReadBinaryValueSizes(
		string packageName, string bindingName, IReadOnlyList<StoredBindingColumn> storedColumns) {
		Dictionary<Guid, string> binaryColumns = storedColumns
			.Where(column => DataValueTypeMap.IsBinary(column.DataValueTypeUId) && column.UId != Guid.Empty)
			.GroupBy(column => column.UId)
			.ToDictionary(group => group.Key, group => group.First().Name);
		if (binaryColumns.Count == 0) {
			return new Dictionary<string, IReadOnlyDictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
		}

		Guid? idColumnUId = storedColumns
			.FirstOrDefault(column => string.Equals(column.Name, "Id", StringComparison.OrdinalIgnoreCase))?.UId;
		Dictionary<string, IReadOnlyDictionary<string, long>> sizes = new(StringComparer.OrdinalIgnoreCase);
		JsonArray? packageData;
		try {
			DataBindingSnapshot snapshot = snapshotReader.Read(packageName, bindingName);
			// A stored snapshot can start with a byte-order mark (PostgreSQL), which the JSON parser rejects.
			string data = snapshot.Data.TrimStart(DataBindingSnapshotReader.SnapshotLeadingMarks);
			packageData = idColumnUId is null ? null : JsonNode.Parse(data)?["PackageData"] as JsonArray;
		}
		catch (Exception exception) when (exception is InvalidOperationException or JsonException) {
			logger.WriteWarning(
				$"The sizes of the binary values of binding '{bindingName}' could not be read, so they are not printed: "
				+ SensitiveErrorTextRedactor.Redact(exception.Message));
			return sizes;
		}
		if (packageData is null) {
			return sizes;
		}

		foreach (JsonNode? item in packageData) {
			if (item?["Row"] is not JsonArray cells) {
				continue;
			}

			Dictionary<string, long> rowSizes = ReadRowBinarySizes(cells, idColumnUId, binaryColumns, out string? rowId);
			if (!string.IsNullOrWhiteSpace(rowId)) {
				sizes[rowId] = rowSizes;
			}
		}

		return sizes;
	}

	/// <summary>Reads one stored row: its primary key and the decoded size of each of its binary values.</summary>
	private static Dictionary<string, long> ReadRowBinarySizes(JsonArray cells, Guid? idColumnUId,
		IReadOnlyDictionary<Guid, string> binaryColumns, out string? rowId) {
		rowId = null;
		Dictionary<string, long> rowSizes = new(StringComparer.Ordinal);
		foreach (JsonNode? cell in cells) {
			if (cell is not JsonObject cellObject
				|| !Guid.TryParse(cellObject["SchemaColumnUId"]?.ToString(), out Guid columnUId)) {
				continue;
			}

			if (columnUId == idColumnUId) {
				rowId = cellObject["Value"]?.ToString();
			} else if (binaryColumns.TryGetValue(columnUId, out string? columnName)) {
				rowSizes[columnName] = DecodedBase64Length(cellObject["Value"]?.ToString());
			}
		}
		return rowSizes;
	}

	/// <summary>The decoded length of a base64 value, counted without decoding it.</summary>
	private static long DecodedBase64Length(string? base64) {
		if (string.IsNullOrEmpty(base64)) {
			return 0;
		}

		int padding = 0;
		if (base64.EndsWith("==", StringComparison.Ordinal)) {
			padding = 2;
		}
		else if (base64.EndsWith('=')) {
			padding = 1;
		}
		return base64.Length / 4L * 3 - padding;
	}

	/// <summary>Adds each stored binary value of the row as <c>&lt;binary, N bytes&gt;</c>.</summary>
	private static Dictionary<string, string> WithBinaryValues(Dictionary<string, string> row,
		IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> binarySizes) {
		if (row.TryGetValue("Id", out string? rowId) && rowId is not null
			&& binarySizes.TryGetValue(rowId, out IReadOnlyDictionary<string, long>? rowSizes)) {
			foreach ((string column, long size) in rowSizes) {
				row[column] = $"<binary, {size} bytes>";
			}
		}

		return row;
	}

	/// <summary>
	///     Renders a bound value as text, collapsing a lookup envelope to <c>displayValue (value)</c>.
	/// </summary>
	private static string FormatBoundValue(JsonNode? value) {
		if (value is null) {
			return string.Empty;
		}
		if (value is not JsonObject envelope) {
			return value.ToString();
		}
		bool hasDisplayValue = envelope.TryGetPropertyValue("displayValue", out JsonNode? display);
		bool hasRawValue = envelope.TryGetPropertyValue("value", out JsonNode? raw);
		if (!hasDisplayValue && !hasRawValue) {
			return envelope.ToJsonString();
		}
		string displayValue = display?.ToString() ?? string.Empty;
		string rawValue = raw?.ToString() ?? string.Empty;
		if (string.IsNullOrEmpty(displayValue)) {
			return rawValue;
		}
		return string.IsNullOrEmpty(rawValue) ? displayValue : $"{displayValue} ({rawValue})";
	}

	/// <inheritdoc />
	public void RemoveRow(RemoveDataBindingRowDbOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		ValidateEnvironment(options);

		PackageRef packageRef = bindingWriter.ResolvePackage(options.PackageName);
		(string entitySchemaName, Guid bindingUId) = LookupBindingInfo(packageRef.UId, options.BindingName);
		List<Dictionary<string, JsonNode?>> boundRows = bindingWriter.FetchBoundRows(bindingUId);
		List<string> boundIds = ExtractBoundRecordIds(boundRows);

		if (!boundIds.Contains(options.KeyValue, StringComparer.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(
				$"Row with key '{options.KeyValue}' was not found in binding '{options.BindingName}'.");
		}

		boundIds.RemoveAll(id => string.Equals(id, options.KeyValue, StringComparison.OrdinalIgnoreCase));
		boundRows.RemoveAll(row =>
			row.TryGetValue("Id", out JsonNode? idNode) &&
			string.Equals(idNode?.ToString(), options.KeyValue, StringComparison.OrdinalIgnoreCase));
		StoredBindingShape? storedShape = null;
		DataBindingDbSchema? bindingSchema = null;
		if (boundIds.Count > 0) {
			RefuseSecretSettingValueRows(entitySchemaName, boundRows);
			// Read what the binding stores and decide the projection, which can refuse, before the row is deleted, so a
			// failed read or a refusal leaves nothing half-written.
			storedShape = bindingWriter.ReadStoredShape(packageRef, bindingUId);
			DataBindingDbSchema schema = bindingWriter.FetchSchema(entitySchemaName);
			bindingSchema = BuildBindingSchemaProjection(
				schema, packageRef, storedShape, resolveOnly: false, boundRows);
		}
		DeleteEntityRow(entitySchemaName, options.KeyValue);

		if (bindingSchema is null) {
			bindingWriter.DeleteBinding(packageRef, options.BindingName);
		}
		else {
			bindingWriter.ResaveBinding(packageRef, options.BindingName,
				new DataBindingContent(entitySchemaName, bindingSchema, boundIds), bindingUId, storedShape);
			VerifySavedColumns(packageRef, options.BindingName, bindingUId, bindingSchema);
		}
	}

	/// <inheritdoc />
	public int? DeleteBinding(DeleteDataBindingDbOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		ValidateEnvironment(options);

		PackageRef packageRef = bindingWriter.ResolvePackage(options.PackageName);
		(_, Guid bindingUId) = LookupBindingInfo(packageRef.UId, options.BindingName,
			$"Binding '{options.BindingName}' was not found in package '{options.PackageName}'. "
			+ "Nothing was deleted.");
		int? boundRowCount = null;
		string? unreadRows = null;
		try {
			boundRowCount = bindingWriter.FetchBoundRows(bindingUId).Count;
		}
		catch (Exception exception) when (exception is InvalidOperationException or JsonException) {
			// The rows are only counted for the message. Refusing here would leave a binding that can't be read, and
			// that blocks other commands, with no way to remove it.
			unreadRows = exception.Message;
		}
		bindingWriter.DeleteBinding(packageRef, options.BindingName);
		if (unreadRows is not null) {
			logger.WriteWarning(
				$"How many rows binding '{options.BindingName}' held is not known. {unreadRows}");
		}
		return boundRowCount;
	}

	private void ValidateEnvironment(EnvironmentOptions options) {
		if (passthroughGuard.IsTargetSiteMissing(options)) {
			throw new InvalidOperationException("--environment or --uri is required.");
		}
	}

	/// <summary>
	///     Builds a DataService DeleteQuery body for one row of a schema.
	/// </summary>
	/// <remarks>
	///     Both arguments are caller-controlled and never validated as a GUID, so they are JSON-escaped: a crafted
	///     value could otherwise close the string and inject sibling properties into the filter.
	/// </remarks>
	private static string BuildDeleteQueryBody(string rootSchemaName, string keyValue) {
		string escapedRootSchemaName = JsonEncodedText.Encode(rootSchemaName ?? string.Empty).ToString();
		string escapedKeyValue = JsonEncodedText.Encode(keyValue ?? string.Empty).ToString();
		return $$"""
			{
			  "__type":"Terrasoft.Nui.ServiceModel.DataContract.DeleteQuery",
			  "rootSchemaName":"{{escapedRootSchemaName}}",
			  "filters":{
			    "isEnabled":true,
			    "filterType":6,
			    "logicalOperation":0,
			    "trimDateTimeParameterToDate":false,
			    "items":{
			      "primaryFilter":{
			        "filterType":1,
			        "comparisonType":3,
			        "isEnabled":true,
			        "trimDateTimeParameterToDate":false,
			        "leftExpression":{
			          "expressionType":0,
			          "columnPath":"Id"
			        },
			        "rightExpression":{
			          "expressionType":2,
			          "parameter":{
			            "dataValueType":0,
			            "value":"{{escapedKeyValue}}"
			          }
			        }
			      }
			    }
			  }
			}
			""";
	}

	private (string EntitySchemaName, Guid BindingUId) LookupBindingInfo(Guid packageUId, string bindingName,
		string? notFoundMessage = null) {
		PackageDataBindingRef? binding = bindingWriter.FindBinding(packageUId, bindingName);
		if (binding is null) {
			throw new DataBindingDbException(DataBindingDbException.BindingNotFound,
				notFoundMessage ?? $"Binding '{bindingName}' was not found in the remote environment.");
		}

		return (string.IsNullOrWhiteSpace(binding.EntitySchemaName) ? bindingName : binding.EntitySchemaName,
			binding.UId);
	}

	private void DeleteEntityRow(string schemaName, string keyValue) {
		SiteHttpResponse response = SiteCall.Post(applicationClient,
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Delete),
			BuildDeleteQueryBody(schemaName, keyValue));
		DataServiceResponse.ThrowIfUnsuccessful(response, "DeleteQuery");
	}

	private void UpdateEntityRow(
		string rootSchemaName,
		string rowId,
		Dictionary<string, JsonNode?> values,
		IReadOnlyList<DataBindingSchemaColumn> schemaColumns) {
		var columnItems = new Dictionary<string, object>();
		foreach (KeyValuePair<string, JsonNode?> kv in values) {
			if (string.Equals(kv.Key, "Id", StringComparison.OrdinalIgnoreCase)) {
				continue;
			}

			int dataValueType = ResolveInsertDataValueType(kv.Key, schemaColumns);
			if (dataValueType == BinaryRuntimeDataValueType) {
				// Bound, never written: the binding snapshots the live value.
				continue;
			}

			columnItems[kv.Key] = new {
				expressionType = 2,
				parameter = new {
					dataValueType,
					value = BuildRowParameterValue(kv.Key, kv.Value, dataValueType)
				}
			};
		}

		if (columnItems.Count == 0) {
			return;
		}

		var body = new {
			rootSchemaName,
			columnValues = new { items = columnItems },
			filters = BuildPrimaryKeyFilter(rowId)
		};

		SiteHttpResponse response = SiteCall.Post(applicationClient,
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Update),
			JsonSerializer.Serialize(body));
		DataServiceResponse.ThrowIfUnsuccessful(response, "UpdateQuery");
	}

	private void InsertEntityRow(
		string rootSchemaName,
		Dictionary<string, JsonNode?> values,
		IReadOnlyList<DataBindingSchemaColumn> schemaColumns) {
		var columnItems = new Dictionary<string, object>();
		foreach (KeyValuePair<string, JsonNode?> kv in values) {
			int dataValueType = ResolveInsertDataValueType(kv.Key, schemaColumns);
			if (dataValueType == BinaryRuntimeDataValueType) {
				// Bound, never written: the binding snapshots the live value.
				continue;
			}

			columnItems[kv.Key] = new {
				expressionType = 2,
				parameter = new {
					dataValueType,
					value = BuildRowParameterValue(kv.Key, kv.Value, dataValueType)
				}
			};
		}

		var body = new {
			rootSchemaName,
			columnValues = new { items = columnItems }
		};

		SiteHttpResponse response = SiteCall.Post(applicationClient,
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Insert),
			JsonSerializer.Serialize(body));
		DataServiceResponse.ThrowIfUnsuccessful(response, "InsertQuery");
	}

	/// <summary>
	/// Shapes a row value for an Insert/Update query parameter, applying the Color, the date and time and the null
	/// rules at the DataService boundary.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A DateTime, Date or Time parameter is read by DataService as JSON, so the text has to arrive as a quoted JSON
	/// string. Bare text is refused there: <c>2026-01-01</c> as "Input string '2026-01-01' is not a valid number" and
	/// <c>2026-01-01T00:00:00</c> as "Value cannot be null".
	/// </para>
	/// <para>
	/// Every other value is written as its JSON node stringified. A null is written as an empty string only for a
	/// text column (<see cref="TextRuntimeDataValueTypes"/>), which stores "" for no value; every other type keeps
	/// null, because DataService reads "" for a lookup as the empty Guid and the insert fails on the foreign key.
	/// Color keeps its own rules: the parameter keeps <c>dataValueType</c> 18, so a number would be POSTed as "123"
	/// and an object as its JSON text, neither of which is a valid "#RRGGBB" literal. The local-file converter
	/// already refuses those shapes; this is the same rule for the DB-first create and upsert paths.
	/// </para>
	/// </remarks>
	internal static string? BuildRowParameterValue(string columnName, JsonNode? value, int dataValueType) =>
		dataValueType switch {
			ColorRuntimeDataValueType => ConvertColorValue(columnName, value),
			_ when IsDateOrTimeDataValueType(dataValueType) => ConvertDateOrTimeValue(columnName, value, dataValueType),
			_ when value is not null => value.ToString(),
			_ when TextRuntimeDataValueTypes.Contains(dataValueType) => "",
			_ => null
		};

	private static bool IsDateOrTimeDataValueType(int dataValueType) =>
		dataValueType is DateTimeRuntimeDataValueType or DateRuntimeDataValueType or TimeRuntimeDataValueType;

	/// <summary>
	/// Returns a DateTime, Date or Time value as the quoted JSON string DataService reads, preserving null, and
	/// rejects any other wire shape.
	/// </summary>
	private static string? ConvertDateOrTimeValue(string columnName, JsonNode? value, int dataValueType) {
		if (value is null) {
			//Preserved as null rather than "": an empty string is not a date, and DataService cannot read it as one.
			return null;
		}

		if (value is JsonValue jsonValue && jsonValue.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text)) {
			return JsonSerializer.Serialize(text);
		}

		string typeName = dataValueType switch {
			DateRuntimeDataValueType => "Date",
			TimeRuntimeDataValueType => "Time",
			_ => "DateTime"
		};
		throw new InvalidOperationException(
			$"Column '{columnName}' value '{value.ToJsonString()}' is not valid for data type '{typeName}'. "
			+ "Pass it as a string, for example \"2026-01-31T09:00:00.000\".");
	}

	/// <summary>
	/// Returns the hex literal of a Color value, preserving null, and rejects any other wire shape.
	/// </summary>
	private static string? ConvertColorValue(string columnName, JsonNode? value) {
		if (value is null) {
			//Preserved as null rather than "": an empty string is not a Color, and writing one turns an
			//explicit "no color" into malformed data on the column.
			return null;
		}

		if (value is JsonValue jsonValue && jsonValue.TryGetValue(out string? hexLiteral)) {
			return hexLiteral;
		}

		throw new InvalidOperationException(
			$"Column '{columnName}' value '{value.ToJsonString()}' is not valid for data type 'Color'.");
	}

	/// <summary>
	/// Resolves the Creatio <c>dataValueType</c> integer suitable for Insert/Update query parameters.
	/// Text subtypes are normalized to <c>1</c> (Text) because the DataService does not accept sub-type integers.
	/// </summary>
	private static int ResolveInsertDataValueType(
		string columnName,
		IReadOnlyList<DataBindingSchemaColumn> schemaColumns) {
		DataBindingSchemaColumn? col = schemaColumns
			.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
		int dataValueType = col?.DataValueType ?? 1;
		// Normalize text subtypes to 1 (Text) for Insert/Update query parameters
		if (dataValueType is 27 or 28 or 29 or 30) {
			dataValueType = 1;
		}

		return dataValueType;
	}

	private static object BuildPrimaryKeyFilter(string keyValue) => new {
		filterType = 6,
		isEnabled = true,
		trimDateTimeParameterToDate = false,
		logicalOperation = 0,
		items = new {
			primaryFilter = new {
				filterType = 1,
				comparisonType = 3,
				isEnabled = true,
				trimDateTimeParameterToDate = false,
				leftExpression = new {
					expressionType = 0,
					columnPath = "Id"
				},
				rightExpression = new {
					expressionType = 2,
					parameter = new {
						dataValueType = 0,
						value = keyValue
					}
				}
			}
		}
	};

	private static string? ReadRowName(Dictionary<string, JsonNode?> row) =>
		row.TryGetValue("Name", out JsonNode? nameNode) ? nameNode?.ToString() : null;

	/// <returns>The <c>Id</c> the row carries, as it was sent; <see langword="null"/> when it has none or a blank
	/// one.</returns>
	private static string? ReadSentRowId(Dictionary<string, JsonNode?> values) {
		string? sent = values.TryGetValue("Id", out JsonNode? idNode) ? idNode?.ToString() : null;
		return string.IsNullOrWhiteSpace(sent) ? null : sent;
	}

	private static string EnsureRowId(Dictionary<string, JsonNode?> values) {
		if (ReadSentRowId(values) is { } sentId) {
			return sentId;
		}

		string newId = Guid.NewGuid().ToString();
		values["Id"] = JsonValue.Create(newId);
		return newId;
	}

	private static List<string> ExtractBoundRecordIds(IEnumerable<Dictionary<string, JsonNode?>> rows) =>
		rows
			.Where(row => row.TryGetValue("Id", out JsonNode? idNode) && idNode is not null)
			.Select(row => row["Id"]!.GetValue<string>())
			.Where(id => !string.IsNullOrWhiteSpace(id))
			.ToList();

	private static void ValidateRequestedBindingColumnsSupported(
		DataBindingDbSchema schema,
		IEnumerable<Dictionary<string, JsonNode?>>? rows) {
		if (rows is null) {
			return;
		}

		foreach (KeyValuePair<string, JsonNode?> requested in rows.SelectMany(row => row)
			.Where(requested => !string.IsNullOrWhiteSpace(requested.Key))) {
			DataBindingSchemaColumn? column = schema.SchemaColumns
				.FirstOrDefault(col => string.Equals(col.Name, requested.Key, StringComparison.OrdinalIgnoreCase));
			if (column is not null) {
				ValidateRequestedValue(column, requested.Key, requested.Value);
			}
		}
	}

	private static void ValidateRequestedValue(DataBindingSchemaColumn column, string columnName, JsonNode? value) {
		if (column.DataValueType == BinaryRuntimeDataValueType) {
			RefuseBinaryValue(columnName, value);
			return;
		}

		PackageDataBindingWriter.ResolveBindingDataTypeValueUId(column);
		if (column.DataValueType == ColorRuntimeDataValueType) {
			//Checked here as well as at the write parameter so the whole request is rejected before
			//the first POST: validating only inside InsertEntityRow would leave earlier rows of the
			//same create already inserted on the stand when a later one carries a malformed Color.
			ConvertColorValue(columnName, value);
		}
		else if (IsDateOrTimeDataValueType(column.DataValueType)) {
			//Same reason as Color: a number or an object under a date column is refused before the first POST.
			ConvertDateOrTimeValue(columnName, value, column.DataValueType);
		}
	}

	/// <summary>
	/// Columns the platform reads while it saves a binding of the given schema, whether or not a row references them.
	/// Saving a <c>SysSettingsValue</c> binding runs <c>PackageSchemaDataUtilities.GetIsSecureSettings</c> (the
	/// SecureText re-encryption, on by default through <c>ReEncryptSecureSettingsValuesInPackageData</c>), which calls
	/// <c>GetIsColumnValueLoaded("SysSettingsId")</c> and <c>GetIsColumnValueLoaded("TextValue")</c>. Both throw
	/// <c>Value "..." was not found.</c> when the column is not in the binding, so they are always projected.
	/// </summary>
	private static readonly Dictionary<string, string[]> PlatformRequiredBindingColumns =
		new(StringComparer.OrdinalIgnoreCase) {
			["SysSettingsValue"] = ["SysSettings", "TextValue"]
		};

	private const string SysSettingsValueSchemaName = "SysSettingsValue";
	private const string SecureTextValueTypeName = "SecureText";

	/// <summary>
	/// Refuses a <c>SysSettingsValue</c> binding that would hold the value of a SecureText setting. The projection
	/// always carries <c>TextValue</c>, so such a row would ship the secret; <c>PackageDataBinder</c> refuses the same
	/// row for the same reason. Rows are matched by their own <c>Id</c> and by the <c>SysSettings</c> they name, because
	/// an adopted row may carry only its <c>Id</c> and a new row has no stored setting to read yet.
	/// </summary>
	/// <exception cref="InvalidOperationException">A row belongs to a SecureText setting.</exception>
	private void RefuseSecretSettingValueRows(string schemaName,
		params IEnumerable<Dictionary<string, JsonNode?>>?[] rowSets) {
		if (!string.Equals(schemaName, SysSettingsValueSchemaName, StringComparison.OrdinalIgnoreCase)) {
			return;
		}

		List<Dictionary<string, JsonNode?>> rows = rowSets.Where(set => set is not null).SelectMany(set => set).ToList();
		List<string> valueRowIds = ReadGuidValues(rows, "Id");
		List<string> settingIds = ReadGuidValues(rows, "SysSettings");
		HashSet<string> secretCodes = new(StringComparer.OrdinalIgnoreCase);
		if (valueRowIds.Count > 0) {
			secretCodes.UnionWith(FindSecureTextCodes(SysSettingsValueSchemaName, "SysSettings.", valueRowIds));
		}
		if (settingIds.Count > 0) {
			secretCodes.UnionWith(FindSecureTextCodes("SysSettings", string.Empty, settingIds));
		}
		if (secretCodes.Count == 0) {
			return;
		}

		throw new InvalidOperationException(
			$"System setting(s) {string.Join(", ", secretCodes.Order(StringComparer.OrdinalIgnoreCase).Select(code => $"'{code}'"))} "
			+ $"are {SecureTextValueTypeName}, and a secret value is never shipped in a package, so no "
			+ $"{SysSettingsValueSchemaName} row of them is bound. Ship only the definition (SysSettings_<Code>) and set "
			+ "the value on each environment with update-sys-setting.");
	}

	private IEnumerable<string> FindSecureTextCodes(string rootSchemaName, string settingPathPrefix,
		IReadOnlyList<string> ids) {
		SettingValueTypeResponse response = SelectQueryHelper.ExecuteSelectQuery<SettingValueTypeResponse>(
			applicationClient,
			serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQueryWithInFilter(
				rootSchemaName,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition($"{settingPathPrefix}Code", "Code"),
					new SelectQueryHelper.SelectQueryColumnDefinition($"{settingPathPrefix}ValueTypeName", "ValueTypeName")
				],
				"Id",
				ids,
				SelectQueryHelper.GuidDataValueType));
		return response.Rows
			.Where(row => string.Equals(row.ValueTypeName, SecureTextValueTypeName, StringComparison.OrdinalIgnoreCase))
			.Select(row => row.Code ?? string.Empty);
	}

	private static List<string> ReadGuidValues(IEnumerable<Dictionary<string, JsonNode?>> rows, string columnName) =>
		rows
			.Select(row => row.FirstOrDefault(pair => string.Equals(pair.Key, columnName, StringComparison.OrdinalIgnoreCase)).Value)
			.Select(node => node is JsonObject envelope && envelope.TryGetPropertyValue("value", out JsonNode? raw)
				? raw?.ToString()
				: node?.ToString())
			.Where(value => Guid.TryParse(value, out _))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

	/// <summary>
	/// Refuses a non-null value for a binary column. The DB path binds a binary column (its live value is
	/// snapshotted on save) but never writes one; the printable template is set with <c>upload-printable-template</c>.
	/// </summary>
	private static void RefuseBinaryValue(string columnName, JsonNode? value) {
		if (value is null) {
			return;
		}

		throw new InvalidOperationException(
			$"Column '{columnName}' is binary, and the DB path never writes a binary value. Pass null to bind the "
			+ "value the record already holds; to set the template file of an MS Word printable, use "
			+ "upload-printable-template.");
	}

	/// <summary>
	/// Builds the column set a save sends: the columns the binding already stores, the columns the request names and
	/// <see cref="PlatformRequiredBindingColumns"/>.
	/// </summary>
	/// <remarks>
	/// A stored column is matched to the runtime schema by column UId (by name when the UId does not match) and keeps
	/// its stored data-value type without a support check, so a binding that holds a column clio cannot write - a
	/// File template among them - keeps it. A stored column the schema no longer has is dropped with a warning: it
	/// would fail every later save. A requested column that is not stored is checked for support, and a new binary
	/// column takes File or Binary from the designer schema. The display read hides binary columns, so the stored
	/// rows, not the read, decide what an existing binding keeps.
	/// </remarks>
	private DataBindingDbSchema BuildBindingSchemaProjection(
		DataBindingDbSchema runtimeSchema,
		PackageRef package,
		StoredBindingShape? storedShape,
		bool resolveOnly,
		params IEnumerable<Dictionary<string, JsonNode?>>?[] rowSets) {
		HashSet<string> referencedColumns = CollectReferencedColumnNames(rowSets);
		if (PlatformRequiredBindingColumns.TryGetValue(runtimeSchema.SchemaName, out string[]? requiredColumns)) {
			referencedColumns.UnionWith(requiredColumns);
		}

		Dictionary<Guid, DataBindingSchemaColumn> projected = [];
		List<string> droppedColumns = [];
		foreach (StoredBindingColumn stored in storedShape?.Columns ?? []) {
			DataBindingSchemaColumn? runtimeColumn = DataBindingColumnRules.FindRuntimeColumn(runtimeSchema.SchemaColumns, stored);
			if (runtimeColumn is null) {
				droppedColumns.Add(string.IsNullOrWhiteSpace(stored.Name) ? stored.UId.ToString() : stored.Name);
				continue;
			}
			// A stored column keeps its stored type without a type check, except a hash or a secret: a re-save makes the
			// platform snapshot the live value into the package.
			DataBindingColumnRules.ThrowIfSecret(runtimeColumn);

			projected[runtimeColumn.UId] = stored.DataValueTypeUId == Guid.Empty
				? runtimeColumn
				: runtimeColumn with { TemplateDataTypeValueUId = stored.DataValueTypeUId };
		}

		List<DataBindingSchemaColumn> requested = SelectBindingSchemaColumns(runtimeSchema.SchemaColumns, referencedColumns)
			.Where(column => !projected.ContainsKey(column.UId))
			.Select(column => DataBindingColumnRules.WithBinaryColumnType(binaryColumnTypeResolver,
				runtimeSchema.SchemaName, package, column, logger.WriteWarning, resolveOnly))
			.ToList();
		ValidateBindingSchemaColumnsSupported(requested);
		foreach (DataBindingSchemaColumn column in requested) {
			projected[column.UId] = column;
		}

		if (droppedColumns.Count > 0) {
			logger.WriteWarning(
				$"Schema '{runtimeSchema.SchemaName}' no longer has column(s) {FormatNames(droppedColumns)} that the "
				+ (resolveOnly
					? "binding stores; the real call would drop them from the binding."
					: "binding stores; they were dropped from the binding."));
		}

		List<DataBindingSchemaColumn> projectedColumns = runtimeSchema.SchemaColumns
			.Where(column => projected.ContainsKey(column.UId))
			.Select(column => projected[column.UId])
			.ToList();
		return new DataBindingDbSchema(
			runtimeSchema.EntitySchemaUId,
			runtimeSchema.SchemaName,
			projectedColumns.Select(col => col.Name).ToList(),
			projectedColumns);
	}

	/// <summary>
	/// Re-reads the columns the binding stores after a save and fails when a projected column is missing. The save is
	/// already committed, so this reports rather than replays it.
	/// </summary>
	/// <exception cref="InvalidOperationException">A projected column is not stored.</exception>
	private void VerifySavedColumns(PackageRef package, string bindingName, Guid bindingUId,
		DataBindingDbSchema bindingSchema) {
		StoredBindingShape? saved = bindingWriter.ReadStoredShape(package, bindingUId);
		if (saved is null) {
			throw new InvalidOperationException(
				$"Binding '{bindingName}' of package '{package.Name}' was saved, but its registration was not found "
				+ "when it was read back.");
		}

		List<string> missing = DataBindingColumnRules.MissingStoredColumns(saved, bindingSchema);
		if (missing.Count > 0) {
			throw new InvalidOperationException(
				$"Binding '{bindingName}' of package '{package.Name}' was saved, but column(s) {FormatNames(missing)} "
				+ "are not stored.");
		}
	}

	private static string FormatNames(IEnumerable<string> names) =>
		string.Join(", ", names.Select(name => $"'{name}'"));

	private static IEnumerable<Dictionary<string, JsonNode?>> SingleRowSet(Dictionary<string, JsonNode?> row) {
		yield return row;
	}

	private static HashSet<string> CollectReferencedColumnNames(IEnumerable<Dictionary<string, JsonNode?>>?[] rowSets) {
		HashSet<string> referencedColumns = new(StringComparer.OrdinalIgnoreCase) { "Id" };
		foreach (IEnumerable<Dictionary<string, JsonNode?>>? rowSet in rowSets) {
			if (rowSet is null) {
				continue;
			}

			foreach (Dictionary<string, JsonNode?> row in rowSet) {
				foreach (string columnName in row.Keys.Where(name => !string.IsNullOrWhiteSpace(name))) {
					referencedColumns.Add(columnName);
				}
			}
		}

		return referencedColumns;
	}

	private static List<DataBindingSchemaColumn> SelectBindingSchemaColumns(
		IReadOnlyList<DataBindingSchemaColumn> runtimeSchemaColumns,
		HashSet<string> referencedColumns) =>
		runtimeSchemaColumns
			.Where(column => referencedColumns.Contains(column.Name))
			.ToList();

	private static void ValidateBindingSchemaColumnsSupported(IEnumerable<DataBindingSchemaColumn> schemaColumns) {
		foreach (DataBindingSchemaColumn schemaColumn in schemaColumns) {
			PackageDataBindingWriter.ResolveBindingDataTypeValueUId(schemaColumn);
		}
	}

	private const int ExistingNamesRowLimit = 10000;

	private SiteNames FetchExistingEntityNames(string schemaName) {
		EntityNameSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<EntityNameSelectResponse>(
			applicationClient,
			serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(
				schemaName,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")
				],
				[],
				ExistingNamesRowLimit));
		Dictionary<string, List<string>> idsByName = new(StringComparer.OrdinalIgnoreCase);
		foreach (EntityNameRowDto row in response.Rows.Where(r => !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.Id))) {
			if (!idsByName.TryGetValue(row.Name, out List<string>? ids)) {
				idsByName[row.Name] = ids = [];
			}
			ids.Add(row.Id);
		}
		return new SiteNames(idsByName, response.Rows.Count >= ExistingNamesRowLimit);
	}

	private bool RowExistsInTable(string schemaName, string rowId) {
		return Guid.TryParse(rowId, out Guid parsedRowId) && bindingWriter.RowExists(schemaName, parsedRowId);
	}

	private const string RowValuesKey = "values";
	private const string RowLocalizationsKey = "localizations";

	private static List<DataBindingDbRowInput>? ParseRowsJson(string? json) {
		if (string.IsNullOrWhiteSpace(json)) {
			return null;
		}

		JsonNode? node;
		try {
			node = JsonNode.Parse(json);
		}
		catch (JsonException exception) {
			throw RefusedRows($"--rows must contain valid JSON. {exception.Message}");
		}

		if (node is not JsonArray array) {
			throw RefusedRows("--rows must be a JSON array.");
		}

		List<DataBindingDbRowInput> result = [];
		foreach (JsonNode? item in array) {
			try {
				result.Add(ParseRow(item, result.Count));
			}
			catch (ArgumentException) {
				// JsonNode parses a repeated key and reports it only when the object is first read.
				throw RefusedRows(
					$"--rows item #{result.Count + 1} repeats a key. Send each key once. {ExpectedRowShape} Nothing was written.");
			}
		}

		return result;
	}

	private static DataBindingDbRowInput ParseRow(JsonNode? item, int index) {
		if (item is not JsonObject rowObj ||
			!rowObj.TryGetPropertyValue(RowValuesKey, out JsonNode? valuesNode) ||
			valuesNode is not JsonObject valuesObj) {
			//Refused rather than skipped: a skipped row leaves an empty binding behind and reports success, so a
			//caller who passed the columns directly never learns that nothing was bound.
			throw RefusedRows(
				$"--rows item #{index + 1} must be an object with a 'values' object that holds the column values, "
				+ $"for example {ExampleRows}. Nothing was written.");
		}

		RefuseUnknownRowKeys(rowObj, index);
		Dictionary<string, JsonNode?> values = valuesObj.ToDictionary(kv => kv.Key, kv => kv.Value);
		string rowLabel = DescribeRow(values, index);
		rowObj.TryGetPropertyValue(RowLocalizationsKey, out JsonNode? localizationsNode);
		return new DataBindingDbRowInput(
			values,
			new DataBindingRowLocalization(rowLabel, ParseRowLocalizations(localizationsNode, rowLabel)));
	}

	/// <summary>
	/// Refuses a key next to <c>values</c> and <c>localizations</c>: a column placed there, or a misspelled
	/// <c>localizations</c>, would otherwise be left out of a binding reported as saved.
	/// </summary>
	private static void RefuseUnknownRowKeys(JsonObject row, int index) {
		List<string> unknownKeys = row
			.Select(property => property.Key)
			.Where(key => key is not (RowValuesKey or RowLocalizationsKey))
			.ToList();
		if (unknownKeys.Count == 0) {
			return;
		}

		throw RefusedRows(
			$"--rows item #{index + 1} has unknown {(unknownKeys.Count == 1 ? "key" : "keys")} "
			+ $"{string.Join(", ", unknownKeys.Select(key => $"'{key}'"))}. {ExpectedRowShape} Nothing was written.");
	}

	private const string ExampleRows = "[{\"values\":{\"Name\":\"Row\"}}]";

	private const string ExpectedRowShape =
		"An item takes only 'values', which holds every column value, and an optional 'localizations', "
		+ $"for example {ExampleRows}.";

	private static DataBindingDbException RefusedRows(string message) =>
		new(DataBindingDbException.Argument, message);

	private static string DescribeRow(Dictionary<string, JsonNode?> values, int index) {
		foreach (string column in new[] { "Name", "Id" }) {
			if (values.TryGetValue(column, out JsonNode? node) && !string.IsNullOrWhiteSpace(node?.ToString())) {
				return node.ToString();
			}
		}

		return $"#{index + 1}";
	}

	/// <summary>
	/// Parses a row's <c>localizations</c>: culture → column → text value, the shape <c>create-data-binding</c>
	/// takes for its single row.
	/// </summary>
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Minor Code Smell", "S1481:Unused local variables should be removed",
		Justification = "False positive: cultureObject is enumerated by the deconstructing foreach below.")]
	private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ParseRowLocalizations(
		JsonNode? node,
		string rowLabel) {
		Dictionary<string, IReadOnlyDictionary<string, string>> cultures = new(StringComparer.OrdinalIgnoreCase);
		if (node is null) {
			return cultures;
		}

		JsonObject cultureObject = node as JsonObject
			?? throw RefusedRows(
				$"Row '{rowLabel}': 'localizations' must be a JSON object keyed by culture, then column name.");

		foreach ((string culture, JsonNode? columnsNode) in cultureObject) {
			JsonObject? columnObject = string.IsNullOrWhiteSpace(culture) ? null : columnsNode as JsonObject;
			if (columnObject is null) {
				throw RefusedRows(
					$"Row '{rowLabel}': 'localizations' entry '{culture}' must be a JSON object keyed by column name.");
			}

			Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
			foreach ((string column, JsonNode? valueNode) in columnObject) {
				if (valueNode is not JsonValue jsonValue || !jsonValue.TryGetValue(out string? text)) {
					throw RefusedRows(
						$"Row '{rowLabel}': the '{culture}' value of column '{column}' must be a string.");
				}

				values[column] = text;
			}

			if (values.Count > 0) {
				cultures[culture.Trim()] = values;
			}
		}

		return cultures;
	}

	private static Dictionary<string, JsonNode?> ParseValues(string json) {
		if (string.IsNullOrWhiteSpace(json)) {
			throw new InvalidOperationException("--values is required.");
		}

		JsonNode? node;
		try {
			node = JsonNode.Parse(json);
		}
		catch (JsonException exception) {
			throw new InvalidOperationException($"--values must contain valid JSON. {exception.Message}");
		}

		if (node is not JsonObject jsonObject) {
			throw new InvalidOperationException("--values must be a JSON object keyed by column name.");
		}

		return jsonObject.ToDictionary(kv => kv.Key, kv => kv.Value);
	}

	private sealed class EntityNameSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<EntityNameRowDto> Rows { get; init; } = [];
	}

	private sealed class SettingValueTypeResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<SettingValueTypeRowDto> Rows { get; init; } = [];
	}

	private sealed class SettingValueTypeRowDto {
		[JsonPropertyName("Code")]
		public string? Code { get; init; }

		[JsonPropertyName("ValueTypeName")]
		public string? ValueTypeName { get; init; }
	}

	private sealed class EntityNameRowDto {
		[JsonPropertyName("Name")]
		public string? Name { get; init; }

		[JsonPropertyName("Id")]
		public string? Id { get; init; }
	}
}

/// <summary>
/// Minimal schema descriptor used by the DB-first binding service.
/// </summary>
internal sealed record DataBindingDbSchema(
	Guid EntitySchemaUId,
	string SchemaName,
	IReadOnlyList<string> ColumnNames,
	IReadOnlyList<DataBindingSchemaColumn> SchemaColumns);

/// <summary>
/// Holds resolved package identity — UId and Name — needed by the SaveSchema endpoint.
/// </summary>
internal sealed record PackageRef(Guid UId, string Name);

/// <summary>
/// Per-column install-time matching policy for a DB-first binding: <see cref="KeyColumns"/> are the columns
/// the platform matches on when installing the binding onto a target environment, and
/// <see cref="ForceUpdateColumns"/> are the columns whose values overwrite the target row on install.
/// Without a policy a binding keys on the primary <c>Id</c> column and force-updates nothing — correct for
/// clio-generated rows whose Ids have no counterpart on the target. A policy is required to deliver an
/// environment-random row (for example a <c>SysSettingsValue</c> All-Users default row, whose Id differs per
/// environment) by its natural key with a forced value update, so install merges the existing row instead of
/// inserting a duplicate.
/// </summary>
internal sealed record DataBindingColumnPolicy(
	IReadOnlyCollection<string> KeyColumns,
	IReadOnlyCollection<string> ForceUpdateColumns);

/// <summary>
/// What a data-binding command did, as data: the binding it acted on, the rows it created, skipped or read, and on a
/// failure its stable <see cref="ErrorCode"/>. The command's log messages stay as they were; this is the same answer
/// for a caller that must not parse them.
/// </summary>
public sealed record DataBindingDbOutcome {

	/// <summary>The code of a failure no <see cref="DataBindingDbException"/> classifies.</summary>
	public const string Failed = "failed";

	/// <summary><c>null</c> on success; otherwise a <see cref="DataBindingDbException"/> code or <see cref="Failed"/>.</summary>
	public string? ErrorCode { get; init; }

	/// <summary>The binding the command acted on.</summary>
	public string? BindingName { get; init; }

	/// <summary>The binding's package.</summary>
	public string? PackageName { get; init; }

	/// <summary>The entity schema the binding carries rows for (read, create).</summary>
	public string? SchemaName { get; init; }

	/// <summary>The binding's package-schema-data identifier (read, create).</summary>
	public Guid? BindingUId { get; init; }

	/// <summary>The rows the call inserted (create).</summary>
	public IReadOnlyList<DataBindingCreatedRow>? RowsCreated { get; init; }

	/// <summary>The rows the call bound to existing records without writing them (create).</summary>
	public IReadOnlyList<DataBindingCreatedRow>? RowsSkipped { get; init; }

	/// <summary>The positions of the rows the call did not write, because nothing tells whether an earlier run already
	/// did (create with <see cref="CreateDataBindingDbOptions.MayBeRepeated"/>).</summary>
	public IReadOnlyList<int> RowsLeftOut { get; init; } = [];

	/// <summary>On a failed create, the ids of the rows it inserted before it failed.</summary>
	public IReadOnlyList<string>? CreatedRowIds { get; init; }

	/// <summary>The column names the binding ships (read, create).</summary>
	public IReadOnlyList<string>? Columns { get; init; }

	/// <summary>The bound rows, each as column name to value text (read).</summary>
	public IReadOnlyList<IReadOnlyDictionary<string, string>>? Rows { get; init; }

	/// <summary>The number of rows the deleted binding carried (delete); <see langword="null"/> when not known.</summary>
	public int? BoundRowCount { get; init; }

	/// <summary>What the call would do (create with resolve-only); <c>null</c> when the call was a real one.</summary>
	public DataBindingResolution? Resolution { get; init; }

	/// <summary>
	/// The outcome of a command that threw <paramref name="exception"/>, naming the binding and package the call
	/// was for, so a failure carries the same context as a success.
	/// </summary>
	public static DataBindingDbOutcome FromFailure(Exception exception, string? bindingName, string? packageName) {
		DataBindingDbOutcome outcome = new() {
			ErrorCode = Failed,
			BindingName = string.IsNullOrWhiteSpace(bindingName) ? null : bindingName,
			PackageName = string.IsNullOrWhiteSpace(packageName) ? null : packageName
		};
		if (exception is not DataBindingDbException classified) {
			return outcome;
		}
		IReadOnlyList<string>? createdRowIds = classified.CreatedRowIds.Count == 0 ? null : classified.CreatedRowIds;
		return outcome with { ErrorCode = classified.ErrorCode, CreatedRowIds = createdRowIds };
	}
}

/// <summary>
/// Result of a <see cref="DataBindingDbService.CreateBinding"/> operation.
/// </summary>
public sealed record DataBindingResult(
	string BindingName,
	IReadOnlyList<DataBindingCreatedRow> CreatedRows,
	IReadOnlyList<DataBindingCreatedRow> SkippedRows,
	IReadOnlyList<DataBindingLocalizationWrite> Localizations) {

	/// <summary>The entity schema of the saved binding, as the site spells it.</summary>
	public string? SchemaName { get; init; }

	/// <summary>The identifier of the saved binding.</summary>
	public Guid? BindingUId { get; init; }

	/// <summary>The columns the save sent; the read after the save found each of them stored.</summary>
	public IReadOnlyList<string>? Columns { get; init; }

	/// <summary>The positions of the requested rows that were not written, because nothing tells whether an earlier run
	/// already did.</summary>
	public IReadOnlyList<int> LeftOutRows { get; init; } = [];
}

/// <summary>
/// One requested row of <c>create-data-binding-db</c>: its column values and its translations.
/// </summary>
internal sealed record DataBindingDbRowInput(
	Dictionary<string, JsonNode?> Values,
	DataBindingRowLocalization Localization);

/// <summary>
/// Represents a single row created by <see cref="DataBindingDbService.CreateBinding"/>.
/// </summary>
/// <param name="Id">The row's id: the inserted id, or the id of the existing record the row was bound to.</param>
/// <param name="Values">The row's column values as text.</param>
/// <param name="MatchedBy">For a skipped row, how it matched an existing record: <see cref="MatchedByName"/> or
/// <see cref="MatchedById"/>; <c>null</c> for a created row.</param>
/// <param name="Index">The row's position in the request; <c>null</c> when the row does not come from one.</param>
public sealed record DataBindingCreatedRow(
	string Id,
	IReadOnlyDictionary<string, string?> Values,
	string? MatchedBy = null,
	int? Index = null) {

	/// <summary>The row's Name matched an existing record, whose id the row was bound to.</summary>
	public const string MatchedByName = "name";

	/// <summary>The row's Id matched an existing record.</summary>
	public const string MatchedById = "id";
}

/// <summary>
/// A data-binding refusal or failure with a stable <see cref="ErrorCode"/>, so a caller can branch on the code
/// instead of on the message, which stays as it was.
/// </summary>
public sealed class DataBindingDbException(string errorCode, string message, Exception? innerException = null,
	IReadOnlyList<string>? createdRowIds = null) : InvalidOperationException(message, innerException) {

	/// <summary>An argument has the wrong shape, or the arguments of the call do not go together.</summary>
	public const string Argument = "argument";

	/// <summary>The binding does not exist in the package.</summary>
	public const string BindingNotFound = "binding-not-found";

	/// <summary>The rows and the binding were saved, but a translation write failed; the same call retries it.</summary>
	public const string TranslationsFailedBindingSaved = "translations-failed-binding-saved";

	/// <summary>A translation write failed and saving the binding then failed too: the binding was not saved.</summary>
	public const string TranslationsFailedBindingNotSaved = "translations-failed-binding-not-saved";

	/// <summary>One of the codes above.</summary>
	public string ErrorCode { get; } = errorCode;

	/// <summary>The ids of the rows this call inserted before it failed; empty when it inserted none.</summary>
	public IReadOnlyList<string> CreatedRowIds { get; } = createdRowIds ?? [];
}
