using System;
using System.Collections.Generic;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>
/// CLI options for setting schema-level properties on a remote Creatio entity schema.
/// </summary>
/// <remarks>
/// This is an extensible property bag: each settable schema-level property is a separate optional
/// <see cref="OptionAttribute"/>, and only the supplied ones are applied. New schema-level properties can be
/// added as further optional options without breaking the existing command/tool contract (ENG-93040 FR-11).
/// </remarks>
[Verb("set-entity-schema-properties", HelpText = "Set schema-level properties on a remote Creatio entity schema")]
public class SetEntitySchemaPropertiesOptions : RemoteCommandOptions
{
	/// <summary>
	/// Single source of truth for the "no settable property supplied" error, shared by the command-level
	/// <see cref="SetEntitySchemaPropertiesCommand.ValidateOptions"/> pre-check and the manager-level defensive
	/// re-check so the two layers cannot drift.
	/// </summary>
	internal const string NoPropertyToSetError =
		"At least one schema property to set is required " +
		"(for example --primary-display-column, --primary-color-column, --is-db-view, --use-live-editing, --title or --title-localizations).";

	/// <summary>
	/// Single source of truth for the "--title together with --title-localizations" rejection.
	/// The write path applies the map and IGNORES the scalar, so accepting both would report success
	/// on a request whose caption for the effective culture was never written.
	/// </summary>
	internal const string TitleAndTitleLocalizationsConflictError =
		"--title and --title-localizations are mutually exclusive. " +
		"Supply the scalar caption for the effective caption culture, " +
		"or list every culture you want to change in --title-localizations.";

	/// <summary>
	/// Single source of truth for the "raw --title-localizations JSON together with an already-populated
	/// <see cref="ParsedTitleLocalizations"/>" rejection. Only ONE of the two can be normalized and
	/// written, so accepting both dropped the raw JSON and still reported success on a published
	/// destructive write - the same defect class as
	/// <see cref="TitleAndTitleLocalizationsConflictError"/>, only silent.
	/// </summary>
	internal const string TitleLocalizationsSourceConflictError =
		"--title-localizations was supplied both as raw JSON and as an already-parsed map. " +
		"Supply exactly one of the two - the raw JSON would otherwise be discarded.";

	// Required is enforced in ValidateOptions (not via CommandLineParser's Required=true) so the hidden
	// --package-name / --name aliases work when used standalone — the parser enforces Required on the
	// canonical token's presence, which would reject an alias-only invocation. Mirrors ModifyEntitySchemaColumnOptions.
	[Option("package", Required = false, HelpText = "Target package name")]
	public string Package { get; set; }

	[Option("package-name", Required = false, Hidden = true, HelpText = "Alias for --package")]
	public string? PackageNameAlias {
		get => Package;
		set { if (!string.IsNullOrEmpty(value)) Package = value; }
	}

	[Option("schema-name", Required = false, HelpText = "Entity schema name")]
	public string SchemaName { get; set; }

	[Option("name", Required = false, Hidden = true, HelpText = "Alias for --schema-name")]
	public string? SchemaNameAlias {
		get => SchemaName;
		set { if (!string.IsNullOrEmpty(value)) SchemaName = value; }
	}

	[Option("primary-display-column", Required = false,
		HelpText = "Column name (own or inherited) to set as the primary-display column")]
	public string? PrimaryDisplayColumn { get; set; }

	/// <summary>
	/// Gets or sets the name of the column (own or inherited, of type <c>Color</c>) to set as the schema's
	/// color column - the column Freedom UI reads to color the schema's records, for example lookup values.
	/// </summary>
	[Option("primary-color-column", Required = false,
		HelpText = "Column name (own or inherited, of type Color) to set as the color column Freedom UI uses to color records")]
	public string? PrimaryColorColumn { get; set; }

	/// <summary>Gets or sets the database-view flag; omission preserves its current value.</summary>
	[Option("is-db-view", Required = false,
		HelpText = "Set the database-view flag (true or false); does not create SQL views or convert existing tables")]
	public bool? IsDBView { get; set; }

	/// <summary>
	/// Gets or sets the designer's Enable live data update flag. Omission preserves its current value.
	/// </summary>
	[Option("use-live-editing", Required = false,
		HelpText = "Set Enable live data update (true or false). When enabled, open pages automatically reread the record when it changes. Writes the selected package layer only. Omit to preserve the current value.")]
	public bool? UseLiveEditing { get; set; }

	/// <summary>
	/// Gets or sets the new schema caption for a single culture. Mutually exclusive with
	/// <see cref="TitleLocalizations"/>; supplying both is rejected by
	/// <see cref="SetEntitySchemaPropertiesCommand.ValidateOptions"/>.
	/// </summary>
	[Option("title", Required = false,
		HelpText = "New schema caption for the effective caption culture (see --caption-culture). "
			+ "Mutually exclusive with --title-localizations")]
	public string? Title { get; set; }

	/// <summary>
	/// Gets or sets the new schema caption per culture, as a JSON object such as
	/// <c>{"en-US":"Mention language"}</c>. Cultures that are not listed are left untouched.
	/// </summary>
	[Option("title-localizations", Required = false,
		HelpText = "New schema caption per culture as JSON, e.g. '{\"en-US\":\"Mention language\"}'. "
			+ "Mutually exclusive with --title. Each culture must exist in the Languages section")]
	public string? TitleLocalizations { get; set; }

	/// <summary>
	/// Gets or sets the culture used when only the scalar <see cref="Title"/> is supplied.
	/// Precedence: this override, then the connected user's profile culture, then <c>en-US</c>.
	/// </summary>
	[Option("caption-culture", Required = false,
		HelpText = "Culture used for a scalar --title (e.g. en-US). Precedence: this override > profile culture > en-US")]
	public string? CaptionCulture { get; set; }

	/// <summary>
	/// Gets the parsed <see cref="TitleLocalizations"/> map, or <c>null</c> when none was supplied.
	/// Set by the MCP tool and by <see cref="SetEntitySchemaPropertiesCommand.ValidateOptions"/>.
	/// </summary>
	public IReadOnlyDictionary<string, string>? ParsedTitleLocalizations { get; set; }

	/// <summary>
	/// Gets a value indicating whether any settable schema-level property was supplied.
	/// </summary>
	/// <remarks>
	/// Deliberately does NOT look at the raw <see cref="TitleLocalizations"/> JSON string: the write path
	/// acts on <see cref="ParsedTitleLocalizations"/> and <see cref="Title"/> only, so counting the
	/// unparsed string would let this guard pass on a request the manager then saves without any change.
	/// <see cref="SetEntitySchemaPropertiesCommand.ValidateOptions"/> populates the map before checking.
	/// </remarks>
	/// <summary>
	/// Gets or sets the schema's "Use operation permissions" switch (<c>administratedByOperations</c>, stored as the
	/// schema's D15 property). Not a CLI option: set-object-rights sets it when it turns operation permissions on or
	/// off, because RightManagementService.SaveAdministratedObject changes only the running application's copy of the
	/// switch and stores nothing. Omission preserves the current value.
	/// </summary>
	internal bool? AdministratedByOperations { get; set; }

	internal bool HasAnyPropertyToSet =>
		IsDBView.HasValue || UseLiveEditing.HasValue || AdministratedByOperations.HasValue || !string.IsNullOrWhiteSpace(PrimaryDisplayColumn)
		|| !string.IsNullOrWhiteSpace(PrimaryColorColumn)
		|| !string.IsNullOrWhiteSpace(Title)
		|| ParsedTitleLocalizations is { Count: > 0 };
}

/// <summary>
/// Sets schema-level properties on a remote entity schema through the Entity Schema Designer
/// save pipeline, then verifies the changes were persisted.
/// </summary>
public class SetEntitySchemaPropertiesCommand : Command<SetEntitySchemaPropertiesOptions>
{
	private readonly IRemoteEntitySchemaColumnManager _columnManager;
	private readonly ILogger _logger;

	/// <summary>
	/// Initializes a new instance of the <see cref="SetEntitySchemaPropertiesCommand"/> class.
	/// </summary>
	/// <param name="columnManager">Manager that applies and persists the schema-property change.</param>
	/// <param name="logger">Logger for progress and error output.</param>
	public SetEntitySchemaPropertiesCommand(IRemoteEntitySchemaColumnManager columnManager, ILogger logger) {
		_columnManager = columnManager;
		_logger = logger;
	}

	/// <inheritdoc />
	public override int Execute(SetEntitySchemaPropertiesOptions options) {
		try {
			ValidateOptions(options);
			_columnManager.SetSchemaProperties(options);
			_logger.WriteInfo("Done");
			return 0;
		} catch (Exception exception) {
			_logger.WriteError(exception.Message);
			return 1;
		}
	}

	internal static void ValidateOptions(SetEntitySchemaPropertiesOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		if (string.IsNullOrWhiteSpace(options.Package)) {
			throw new ArgumentException("package-name is required.");
		}
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			throw new ArgumentException("schema-name is required.");
		}
		if (!string.IsNullOrWhiteSpace(options.TitleLocalizations) && options.ParsedTitleLocalizations is not null) {
			// ParsedTitleLocalizations is a PUBLIC settable carrier, so a caller can populate it and still
			// pass the raw JSON. Only one of the two survives normalization below, so the other one is
			// dropped - on a published destructive write that reported success. Reject instead of guessing
			// which of the two the caller meant.
			throw new ArgumentException(
				SetEntitySchemaPropertiesOptions.TitleLocalizationsSourceConflictError, nameof(options));
		}
		if (!string.IsNullOrWhiteSpace(options.TitleLocalizations) && options.ParsedTitleLocalizations is null) {
			options.ParsedTitleLocalizations =
				EntitySchemaDesignerSupport.ParseLocalizationJson(options.TitleLocalizations, "title-localizations");
		} else if (options.ParsedTitleLocalizations is not null) {
			// The MCP tool hands the map over already deserialized. Normalize it through the SAME entry
			// point as the CLI's JSON string - including the culture-name check and the ENG-91044
			// script/culture guard - so an empty culture name, an unknown culture or a caption in the
			// wrong script is rejected up front on both surfaces instead of reaching the designer save
			// and failing only at the readback check.
			options.ParsedTitleLocalizations = EntitySchemaDesignerSupport.NormalizeSchemaCaptionLocalizations(
				options.ParsedTitleLocalizations, "title-localizations");
		}
		if (!string.IsNullOrWhiteSpace(options.Title) && options.ParsedTitleLocalizations is { Count: > 0 }) {
			// The write path applies the map and never the scalar, so accepting both silently dropped
			// --title on a published destructive write and still reported success.
			throw new ArgumentException(
				SetEntitySchemaPropertiesOptions.TitleAndTitleLocalizationsConflictError, nameof(options));
		}
		if (!options.HasAnyPropertyToSet) {
			throw new ArgumentException(SetEntitySchemaPropertiesOptions.NoPropertyToSetError, nameof(options));
		}
	}
}
