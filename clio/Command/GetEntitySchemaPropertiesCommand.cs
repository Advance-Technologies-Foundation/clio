using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>
/// CLI options for reading remote entity schema properties.
/// </summary>
[Verb("get-entity-schema-properties", HelpText = "Get properties from a remote Creatio entity schema")]
public class GetEntitySchemaPropertiesOptions : RemoteCommandOptions
{
	/// <summary>Optional timeout in milliseconds for an internal effective-schema read; not a CLI option.</summary>
	internal int? RuntimeReadTimeoutMilliseconds { get; set; }

	/// <summary>
	/// Whether a merged read (no <see cref="Package"/>) also resolves the effective Enable live data update flag,
	/// at the cost of one extra designer read; not a CLI option. Internal callers that only need columns leave it off.
	/// </summary>
	internal bool ResolveEffectiveLiveEditing { get; set; }

	/// <summary>
	/// Whether titles and descriptions are read in the connected user's profile culture; not a CLI option. It needs
	/// options that name the environment, so internal callers that pass only a schema name leave it off.
	/// </summary>
	internal bool UseProfileCulture { get; set; }

	[Option("package", Required = false, HelpText =
		"Target package name. When omitted, returns the merged/effective schema with columns from ALL packages " +
		"(including customizations made in other packages). When provided, returns only that package layer's slice.")]
	public string Package { get; set; }

	[Option("package-name", Required = false, Hidden = true, HelpText = "Alias for --package")]
	public string? PackageNameAlias {
		get => Package;
		set { if (!string.IsNullOrEmpty(value)) Package = value; }
	}

	[Option("schema-name", Required = false, HelpText = "Entity schema name")]
	public string SchemaName { get; set; }

	/// <summary>
	/// Gets or sets whether only columns marked required in schema metadata are returned.
	/// </summary>
	[Option("required-only", Default = false, HelpText = "Return only columns marked required. Schema column counts remain unfiltered.")]
	public bool RequiredOnly { get; set; }

	[Option("name", Required = false, Hidden = true, HelpText = "Alias for --schema-name")]
	public string? SchemaNameAlias {
		get => SchemaName;
		set { if (!string.IsNullOrEmpty(value)) SchemaName = value; }
	}
}

/// <summary>
/// Prints summary properties and grouped column listings for a remote entity schema.
/// When <see cref="GetEntitySchemaPropertiesOptions.Package"/> is omitted, the merged/effective schema is
/// returned (columns from every package layer); when supplied, only that package layer's slice is returned.
/// </summary>
public class GetEntitySchemaPropertiesCommand : Command<GetEntitySchemaPropertiesOptions>
{
	/// <summary>
	/// Printed for Enable live data update when a merged read could not prove the effective value: the
	/// full-hierarchy read failed, or the site answered with one layer instead of the full hierarchy.
	/// </summary>
	internal const string MergedLiveEditingHint = "<unknown: the site did not return the full-hierarchy value>";

	private readonly IRemoteEntitySchemaColumnManager _columnManager;
	private readonly ILogger _logger;

	public GetEntitySchemaPropertiesCommand(IRemoteEntitySchemaColumnManager columnManager, ILogger logger) {
		_columnManager = columnManager;
		_logger = logger;
	}

	public override int Execute(GetEntitySchemaPropertiesOptions options) {
		try {
			options.ResolveEffectiveLiveEditing = true;
			options.UseProfileCulture = true;
			EntitySchemaPropertiesInfo properties = GetSchemaProperties(options);
			WriteSchemaProperties(properties, string.IsNullOrWhiteSpace(options.Package));
			return 0;
		} catch (Exception exception) {
			_logger.WriteError(exception.Message);
			return 1;
		}
	}

	internal virtual EntitySchemaPropertiesInfo GetSchemaProperties(GetEntitySchemaPropertiesOptions options) {
		Validate(options);
		EntitySchemaPropertiesInfo properties = _columnManager.GetSchemaProperties(options);
		return options.RequiredOnly
			? properties with { Columns = properties.Columns?.Where(column => column.Required).ToArray() ?? [] }
			: properties;
	}

	private static void Validate(GetEntitySchemaPropertiesOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			throw new ArgumentException("schema-name is required.");
		}
	}

	private void WriteSchemaProperties(EntitySchemaPropertiesInfo properties, bool isMergedRead) {
		_logger.WriteInfo("Entity schema properties");
		_logger.WriteInfo($"Name: {properties.Name}");
		_logger.WriteInfo($"Title: {FormatText(properties.Title)}");
		_logger.WriteInfo($"Description: {FormatText(properties.Description)}");
		_logger.WriteInfo($"Package: {properties.PackageName}");
		_logger.WriteInfo($"Parent schema: {FormatText(properties.ParentSchemaName)}");
		_logger.WriteInfo($"Extend parent: {FormatBoolean(properties.ExtendParent)}");
		_logger.WriteInfo($"Primary column: {FormatText(properties.PrimaryColumnName)}");
		_logger.WriteInfo($"Primary display column: {FormatText(properties.PrimaryDisplayColumnName)}");
		_logger.WriteInfo($"Own columns: {properties.OwnColumnCount}");
		_logger.WriteInfo($"Inherited columns: {properties.InheritedColumnCount}");
		_logger.WriteInfo($"Indexes: {FormatNullableCount(properties.IndexesCount)}");
		_logger.WriteInfo($"Track changes in DB: {FormatBoolean(properties.TrackChangesInDb)}");
		_logger.WriteInfo($"DB view: {FormatBoolean(properties.DbView)}");
		_logger.WriteInfo($"SSP available: {FormatBoolean(properties.SspAvailable)}");
		_logger.WriteInfo($"Virtual: {FormatBoolean(properties.Virtual)}");
		_logger.WriteInfo($"Use record deactivation: {FormatBoolean(properties.UseRecordDeactivation)}");
		_logger.WriteInfo($"Show in advanced mode: {FormatBoolean(properties.ShowInAdvancedMode)}");
		_logger.WriteInfo($"Administrated by operations: {FormatBoolean(properties.AdministratedByOperations)}");
		_logger.WriteInfo($"Administrated by columns: {FormatBoolean(properties.AdministratedByColumns)}");
		_logger.WriteInfo($"Administrated by records: {FormatBoolean(properties.AdministratedByRecords)}");
		_logger.WriteInfo($"Use deny record rights: {FormatBoolean(properties.UseDenyRecordRights)}");
		_logger.WriteInfo($"Use live editing: {FormatLiveEditing(properties.UseLiveEditing, isMergedRead)}");
		WriteColumnGroup("Own columns", properties.Columns?.Where(column => column.Source == "own") ?? []);
		WriteColumnGroup("Inherited columns", properties.Columns?.Where(column => column.Source == "inherited") ?? []);
	}

	private void WriteColumnGroup(string title, IEnumerable<EntitySchemaPropertyColumnInfo> columns) {
		List<EntitySchemaPropertyColumnInfo> columnList = columns.ToList();
		_logger.WriteInfo(title);
		if (columnList.Count == 0) {
			_logger.WriteInfo("<none>");
			return;
		}
		foreach (EntitySchemaPropertyColumnInfo column in columnList) {
			_logger.WriteInfo(FormatColumn(column));
		}
	}

	private static string FormatColumn(EntitySchemaPropertyColumnInfo column) {
		return
			$"- {column.Name} | title: {FormatText(column.Title)} | type: {column.Type} | required: {FormatBoolean(column.Required)} | indexed: {FormatBoolean(column.Indexed)} | reference schema: {FormatText(column.ReferenceSchemaName)} | description: {FormatText(column.Description)}";
	}

	private static string FormatBoolean(bool value) {
		return value ? "true" : "false";
	}

	private static string FormatBoolean(bool? value) {
		return value.HasValue ? FormatBoolean(value.Value) : "<unknown>";
	}

	/// <summary>
	/// A merged read reports Enable live data update as unknown only when the full-hierarchy read could not prove
	/// it, so a bare <c>&lt;unknown&gt;</c> there would hide why; name the reason instead.
	/// </summary>
	private static string FormatLiveEditing(bool? value, bool isMergedRead) {
		return !value.HasValue && isMergedRead ? MergedLiveEditingHint : FormatBoolean(value);
	}

	private static string FormatNullableCount(int? value) {
		return value.HasValue ? value.Value.ToString() : "<unknown>";
	}

	private static string FormatText(string? value) {
		return string.IsNullOrWhiteSpace(value) ? "<none>" : value;
	}
}
