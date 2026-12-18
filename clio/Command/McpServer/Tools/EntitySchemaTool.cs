using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Single source of the "at least one of <c>column-name</c> / <c>name</c>" rule and the caller-facing message
/// that states it.
/// </summary>
/// <remarks>
/// Neither spelling is schema-required — the emitted MCP schema deliberately leaves both optional so a strict
/// client can validate a payload that sends either one (issue #947) — so the rule has to be enforced in code.
/// It fires from three surfaces (create columns, update operations, modify-entity-schema-column), and the
/// wording had already drifted between them ("missing the column code" vs "missing the target column"). Since
/// the whole point of the fix is caller-facing message quality, the message is owned here rather than repeated.
/// </remarks>
internal static class ColumnIdentityContract {
	/// <summary>
	/// Returns the trimmed column code, or throws naming both accepted spellings when neither was supplied.
	/// </summary>
	/// <param name="resolvedName">The already-resolved column code (canonical field, then alias).</param>
	/// <param name="context">Caller-facing prefix identifying which payload element is at fault.</param>
	/// <param name="parameterName">Argument name to attribute the <see cref="ArgumentException" /> to.</param>
	internal static string RequireColumnIdentity(string? resolvedName, string context, string parameterName) {
		string? trimmed = resolvedName?.Trim();
		if (string.IsNullOrWhiteSpace(trimmed)) {
			throw new ArgumentException(
				$"{context} is missing the target column. Send it as 'column-name' (or its alias 'name').",
				parameterName);
		}
		return trimmed;
	}
}

/// <summary>
/// MCP tool surface for remote entity schema creation.
/// </summary>
public sealed class CreateEntitySchemaTool(
	CreateEntitySchemaCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IOptionSuggestionService suggestionService,
	ISchemaEnrichmentService? enrichmentService = null)
	: BaseTool<CreateEntitySchemaOptions>(command, logger, commandResolver) {

	internal const string CreateEntitySchemaToolName = "create-entity-schema";

	/// <summary>
	/// Creates a remote entity schema in a package on the requested Creatio environment.
	/// </summary>
	[McpServerTool(Name = CreateEntitySchemaToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Creates a remote entity schema in an existing Creatio package through EntitySchemaDesignerService.

				 Use this when the schema should be created directly on the target environment instead of generating
				 local source files. The package must already exist on the target environment.
				 Set `is-db-view` to true to map to a separately provisioned SQL view without generating a table.
				 Set `is-virtual` to true only when the schema must not have a physical database table; it defaults to false.
				 Before setting `is-virtual` to true, call get-guidance with name virtual-entities and follow its
				 schema-before-executor, bounded-provider, authorization, and version-gated write rules.

				 The tool applies the DB structure and publishes the schema automatically, so the new entity is
				 immediately usable as a Lookup reference in sys-settings and lookup pickers — no compile needed.
				 Publishing also requests an OData entities rebuild, so the entity becomes reachable over OData
				 (/0/odata/<Entity>) without a compile. That rebuild is asynchronous (~1-2 min): a 404 from an
				 odata-* tool right after creation is the expected async gap — wait briefly and retry, do not compile.

				 A column whose name the parent schema already has is refused unless it sets `override: true`, which
				 redirects that inherited Lookup to `reference-schema-name` instead of adding a column (for example
				 Folder of a BaseItemInFolder child -> the entity's folder schema).

				 Entity business rules (conditional editability/required/values) are separate artifacts — call get-guidance with name business-rules to learn more. For the schema-design workflow call get-guidance with name app-modeling.
				 """)]
	public async Task<CommandExecutionResult> CreateEntitySchema(
		[Description("Parameters: environment-name, package-name, schema-name, title-localizations (all required); columns, parent-schema-name (optional, defaults to schema-name for replacements or BaseEntity otherwise), extend-parent (optional; an explicit parent must match schema-name)")] [Required] CreateEntitySchemaArgs args
	) {
		// ENG-103025: an empty call, or one missing a required argument, is answered with the required arguments
		// and a minimal valid call rather than reaching the enrichment lookup with null names.
		if (MissingCreateArguments(args) is { Count: > 0 } missing) {
			return CommandExecutionResult.FromValidationError(ToolMiniContract.ForCreateEntitySchema(missing));
		}
		// Checked before the DataForge lookup and the command, so a rejected payload contacts no environment.
		string? unknownFieldError = FindUnknownColumnFieldError(args.Columns, suggestionService);
		if (unknownFieldError is not null) {
			return new CommandExecutionResult(1, [new ErrorMessage(unknownFieldError)], null, null);
		}
		ApplicationDataForgeResult? dataForge = enrichmentService is not null
			? enrichmentService.Enrich(
				args.EnvironmentName,
				BuildCandidateTerms(args.SchemaName, args.TitleLocalizations))
			: null;
		try {
			CreateEntitySchemaOptions options = CreateOptions(
				args, args.ParentSchemaName, args.ExtendParent, args.IsVirtual, args.IsDBView);
			CommandExecutionResult result = InternalExecute<CreateEntitySchemaCommand>(options);
			return result with { DataForge = dataForge };
		} catch (Exception exception) {
			return new CommandExecutionResult(1, [new ErrorMessage(SensitiveErrorTextRedactor.Redact(exception.Message))], null, dataForge);
		}
	}

	internal const string TitleLocalizationsArgument = "title-localizations";

	/// <summary>
	/// Returns the refusal for the first column that carries an unknown field, or <see langword="null"/>.
	/// Shared by <c>create-entity-schema</c> and <c>create-lookup</c>, whose columns bind to the same record.
	/// </summary>
	internal static string? FindUnknownColumnFieldError(IEnumerable<CreateEntitySchemaColumnArgs>? columns,
		IOptionSuggestionService suggestionService) =>
		ColumnPayloadFieldContract.FindUnknownFieldError(columns, column => column.ExtensionData,
			index => $"Column payload at index {index}", suggestionService);

	/// <summary>
	/// The required arguments of <c>create-entity-schema</c> the call lacks. The title counts as supplied when
	/// <c>title-localizations</c> is non-empty or the legacy <c>title</c> is present, because the localization
	/// contract still owns the precise refusal for the legacy scalar.
	/// </summary>
	internal static List<string> MissingCreateArguments(CreateEntitySchemaArgs? args) {
		if (args is null) {
			return ["package-name", "schema-name", TitleLocalizationsArgument];
		}
		// environment-name is not checked here: under credential passthrough the caller must omit it, and the
		// resolver owns that refusal (as for create-app).
		List<string> missing = [];
		if (string.IsNullOrWhiteSpace(args.PackageName)) {
			missing.Add("package-name");
		}
		if (string.IsNullOrWhiteSpace(args.SchemaName)) {
			missing.Add("schema-name");
		}
		if ((args.TitleLocalizations is null || args.TitleLocalizations.Count == 0)
			&& string.IsNullOrWhiteSpace(args.LegacyTitle)) {
			missing.Add(TitleLocalizationsArgument);
		}
		return missing;
	}

	private static IReadOnlyList<string> BuildCandidateTerms(
		string? schemaName,
		IReadOnlyDictionary<string, string>? titleLocalizations) {
		return new[] { schemaName }
			.Concat(titleLocalizations?.Values ?? [])
			.Where(term => !string.IsNullOrWhiteSpace(term))
			.Select(term => term!.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	internal static CreateEntitySchemaOptions CreateOptions(
		EntitySchemaCreateArgsBase args,
		string? parentSchemaName,
		bool extendParent,
		bool isVirtual = false, bool? isDBView = null) {
		string context = $"Schema '{args.SchemaName}'";
		IReadOnlyDictionary<string, string> titleLocalizations = EntitySchemaLocalizationContract.RequireTitleLocalizations(
			args.TitleLocalizations,
			args.LegacyTitle,
			context);
		TitleLocalizationNormalizationResult titleNormalization =
			EntitySchemaDesignerSupport.NormalizeTitleLocalizations(
				titleLocalizations,
				null,
				TitleLocalizationsArgument);
		return new CreateEntitySchemaOptions {
			Package = args.PackageName,
			SchemaName = args.SchemaName,
			Title = titleNormalization.EffectiveTitle
				?? EntitySchemaLocalizationContract.GetDefaultTitle(titleLocalizations, context),
			TitleLocalizations = titleNormalization.Localizations ?? titleLocalizations,
			// Forward the parent unchanged. Defaulting an omitted parent to BaseEntity is applied in exactly one
			// place — CreateEntitySchemaCommand.NormalizeParentSchema, which every execution path (CLI and MCP)
			// runs — so the mapping layer must not re-implement the predicate and risk diverging from it.
			ParentSchemaName = parentSchemaName,
			ExtendParent = extendParent,
			IsVirtual = isVirtual,
			IsDBView = isDBView,
			Columns = SerializeColumns(args.Columns, context),
			Environment = args.EnvironmentName,
			CaptionCulture = args.CaptionCulture
		};
	}

	internal static IEnumerable<string>? SerializeColumns(
		IEnumerable<CreateEntitySchemaColumnArgs>? columns,
		string schemaContext) {
		return columns?
			.Select((column, index) => SerializeColumn(column, $"{schemaContext} column #{index + 1}"))
			.ToList();
	}

	private static string SerializeColumn(CreateEntitySchemaColumnArgs column, string context) {
		// Resolved and validated BEFORE the localization contract, which takes the column code as its en-US
		// fallback: with no code, that contract fails first and reports a missing en-US caption instead of the
		// real problem. `name` is not schema-required precisely because `column-name` is an equally valid
		// spelling, so the "at least one of the two" rule is enforced here (issue #947).
		string resolvedName = ColumnIdentityContract.RequireColumnIdentity(
			column.ResolveName(), context, nameof(column));
		if (column.Override == true) {
			return SerializeOverrideColumn(column, resolvedName, context);
		}
		// Type is checked here for the same reason as the code above: it is optional in the EMITTED SCHEMA so
		// the `data-value-type` alias stays usable, which means the "one of the two is required" rule has to
		// live in code or a typeless column would reach the creator and fail with a vaguer message.
		string? resolvedType = column.ResolveType()?.Trim();
		if (string.IsNullOrWhiteSpace(resolvedType)) {
			throw new ArgumentException(
				$"{context} is missing the column type. Send it as 'type' (or its alias 'data-value-type').",
				nameof(column));
		}
		IReadOnlyDictionary<string, string> titleLocalizations = EntitySchemaLocalizationContract.RequireTitleLocalizations(
			column.TitleLocalizations,
			column.LegacyTitle,
			column.LegacyCaption,
			resolvedName,
			context);
		string? resolvedReferenceSchemaName = column.ResolveReferenceSchemaName();
		// ResolveName(), not Name: the contract advertises `column-name` as the column identity field with
		// `name` as its alias, so a contract-following caller sends `column-name` — reading the raw Name here
		// serialized it as "name": null and the underlying creator rejected the whole batch (issue #947).
		return SerializeColumnSpec(column, resolvedName, isOverride: false, resolvedType, titleLocalizations,
			string.IsNullOrWhiteSpace(resolvedReferenceSchemaName) ? null : resolvedReferenceSchemaName.Trim());
	}

	// An override carries no type and keeps the inherited caption unless a title is sent, so neither is
	// defaulted here. Every other property is forwarded unchanged for the creator to refuse.
	private static string SerializeOverrideColumn(CreateEntitySchemaColumnArgs column, string resolvedName,
		string context) {
		bool hasTitle = column.TitleLocalizations != null || column.LegacyTitle != null || column.LegacyCaption != null;
		IReadOnlyDictionary<string, string>? titleLocalizations = hasTitle
			? EntitySchemaLocalizationContract.RequireTitleLocalizations(
				column.TitleLocalizations,
				column.LegacyTitle,
				column.LegacyCaption,
				resolvedName,
				context)
			: null;
		return SerializeColumnSpec(column, resolvedName, isOverride: true, column.ResolveType()?.Trim(),
			titleLocalizations, column.ResolveReferenceSchemaName()?.Trim());
	}

	private static string SerializeColumnSpec(CreateEntitySchemaColumnArgs column, string resolvedName,
		bool isOverride, string? type, IReadOnlyDictionary<string, string>? titleLocalizations,
		string? referenceSchemaName) {
		Dictionary<string, object?> spec = new() { ["name"] = resolvedName };
		if (isOverride) {
			spec["override"] = true;
		}
		spec["type"] = type;
		spec[TitleLocalizationsArgument] = titleLocalizations;
		spec["reference-schema-name"] = referenceSchemaName;
		spec["required"] = column.ResolveRequired();
		spec["default-value-source"] = column.DefaultValueSource;
		spec["default-value"] = column.DefaultValue;
		spec["default-value-config"] = column.DefaultValueConfig;
		spec["masked"] = column.Masked;
		spec["cloneable"] = column.Cloneable;
		return JsonSerializer.Serialize(spec);
	}
}

/// <summary>
/// MCP tool surface for remote lookup schema creation.
/// </summary>
public sealed class CreateLookupTool : BaseTool<CreateEntitySchemaOptions> {
	private readonly ILogger _logger;
	private readonly IToolCommandResolver _commandResolver;
	private readonly ISchemaEnrichmentService? _enrichmentService;
	private readonly IOptionSuggestionService _suggestionService;

	internal const string CreateLookupToolName = "create-lookup";
	private const string BaseLookupParentSchemaName = "BaseLookup";

	public CreateLookupTool(
		CreateEntitySchemaCommand command,
		ILogger logger,
		IToolCommandResolver commandResolver,
		IOptionSuggestionService suggestionService,
		ISchemaEnrichmentService? enrichmentService = null)
		: base(command, logger, commandResolver) {
		_logger = logger;
		_commandResolver = commandResolver;
		_suggestionService = suggestionService;
		_enrichmentService = enrichmentService;
	}

	/// <summary>
	/// Creates a remote lookup schema in a package on the requested Creatio environment.
	/// </summary>
	[McpServerTool(Name = CreateLookupToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Creates a remote lookup schema in an existing Creatio package through EntitySchemaDesignerService.

				 The schema always inherits from BaseLookup. Use this when the caller explicitly requested a lookup
				 entity instead of a generic entity schema. BaseLookup already provides Name and Description, so do
				 not send them as custom columns. Entity business rules are separate — call get-guidance with name business-rules.

				 The tool applies the DB structure and publishes the schema automatically, so the new lookup is
				 immediately usable as a Lookup reference in sys-settings and lookup pickers — no compile needed.
				 Publishing also requests an OData entities rebuild, so the lookup becomes reachable over OData
				 (/0/odata/<Entity>) without a compile. That rebuild is asynchronous (~1-2 min): a 404 from an
				 odata-* tool right after creation is the expected async gap — wait briefly and retry, do not compile.
				 """)]
	public async Task<CommandExecutionResult> CreateLookup(
		[Description("Parameters: environment-name, package-name, schema-name, title-localizations (all required); columns (optional)")] [Required] CreateLookupArgs args
	) {
		string? unknownFieldError = CreateEntitySchemaTool.FindUnknownColumnFieldError(args.Columns, _suggestionService);
		if (unknownFieldError is not null) {
			return new CommandExecutionResult(1, [new ErrorMessage(unknownFieldError)], null, null);
		}
		IReadOnlyList<string> lookupHints = new[] { args.SchemaName }
			.Concat((IEnumerable<string>?)args.TitleLocalizations?.Values ?? [])
			.Where(term => !string.IsNullOrWhiteSpace(term))
			.Select(term => term!.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		ApplicationDataForgeResult? dataForge = _enrichmentService is not null
			? _enrichmentService.Enrich(args.EnvironmentName, lookupHints, lookupHints)
			: null;
		try {
			ModelingGuardrails.EnsureLookupColumnsDoNotShadowInheritedBaseLookupColumns(args.Columns);
			CreateEntitySchemaOptions options = CreateEntitySchemaTool.CreateOptions(
				args,
				BaseLookupParentSchemaName,
				extendParent: false);
			string lookupTitle = EntitySchemaLocalizationContract.GetDefaultTitle(
				options.TitleLocalizations!,
				$"Lookup '{args.SchemaName}'");
			int exitCode = -1;
			return ExecuteUnderTenantLock(options, () => {
				// FR-11 (review): this tool self-captures and builds its own result inside the lock, so it
				// bypasses RunCommandUnderHeldLock's redaction — redact the snapshot here on a passthrough
				// request (no-op off passthrough). Same key the tenant lock resolves under.
				string tenantKey = ResolveTenantLockKey(options);
				bool previousPreserveMessages = _logger.PreserveMessages;
				_logger.PreserveMessages = true;
				// Self-captured like the log above: the site's answer to a failed create or registration is
				// reported on this tool's own result, as RunCommandUnderHeldLock does for the other tools.
				using SiteResponseCapture.Scope siteResponses = SiteResponseCapture.Begin();
				try {
					CreateEntitySchemaCommand resolvedCommand = ResolveCommand<CreateEntitySchemaCommand>(options);
					exitCode = resolvedCommand.Execute(options);
					if (exitCode == 0) {
						ILookupRegistrationService registrationService =
							_commandResolver.Resolve<ILookupRegistrationService>(options);
						registrationService.EnsureLookupRegistration(args.PackageName, args.SchemaName, lookupTitle);
					}

					CommandExecutionResult returnResult = new(
						exitCode,
						[.. McpPassthroughRedaction.SanitizeAndRedact([.. _logger.FlushAndSnapshotMessages(clearMessages: true)], tenantKey)],
						null,
						dataForge) {
						SiteResponse = exitCode == 0 ? null : siteResponses.Last,
						Diagnostic = exitCode == 0 ? null : siteResponses.LastDiagnostic
					};
					return returnResult;
				}
				catch (Exception exception) {
					List<LogMessage> logMessages = [.. McpPassthroughRedaction.SanitizeAndRedact([.. _logger.FlushAndSnapshotMessages(clearMessages: true)], tenantKey), new ErrorMessage(SensitiveErrorTextRedactor.Redact(exception.Message))];
					CommandExecutionResult returnResult = new(
						exitCode > 0 ? exitCode : 1,
						logMessages,
						null,
						dataForge) {
						SiteResponse = siteResponses.Last,
						Diagnostic = siteResponses.LastDiagnostic
					};
					return returnResult;
				}
				finally {
					_logger.PreserveMessages = previousPreserveMessages;
				}
			});
		} catch (Exception exception) {
			return new CommandExecutionResult(1, [new ErrorMessage(SensitiveErrorTextRedactor.Redact(exception.Message))], null, dataForge);
		}
	}
}

/// <summary>
/// MCP tool surface for batch remote entity schema column mutations.
/// </summary>
public sealed class UpdateEntitySchemaTool(
	UpdateEntitySchemaCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IOptionSuggestionService suggestionService,
	ISchemaEnrichmentService? enrichmentService = null)
	: BaseTool<UpdateEntitySchemaOptions>(command, logger, commandResolver) {

	internal const string UpdateEntitySchemaToolName = "update-entity-schema";

	/// <summary>
	/// Explains the missing <c>operations</c> argument, including where schema-level (non-column)
	/// changes such as the schema caption actually belong.
	/// </summary>
	internal const string MissingOperationsError =
		"update-entity-schema requires a non-empty 'operations' array - it applies COLUMN operations " +
		"(add/modify/remove) only. Pass at least one operation, for example " +
		"[{\"action\":\"add\",\"column-name\":\"UsrCode\",\"data-value-type\":\"Text\"," +
		"\"title-localizations\":{\"en-US\":\"Code\"}}]. " +
		"To change SCHEMA-level properties such as the schema caption or the primary display column, " +
		"use set-entity-schema-properties (title-localizations / primary-display-column) instead - " +
		"'title-localizations' on this tool is a per-COLUMN property and is ignored at schema level.";

	/// <summary>
	/// Applies a batch of add/modify/remove column operations to a remote entity schema.
	/// </summary>
	[McpServerTool(Name = UpdateEntitySchemaToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Applies a batch of add, modify, and remove column operations to a remote Creatio entity schema. " +
		"The batch is always published. An OData entities rebuild is requested only if at least one operation in the batch changes the published OData contract — adding or removing a column, renaming one (newName), or changing its type or reference schema; caption, description, default value, mask, usage type, and required changes leave the contract unchanged and do not trigger a rebuild. When a rebuild is requested, changed columns become reachable over OData (/0/odata/<Entity>) asynchronously (~1-2 min): a 404 (or \"The request is invalid\") from an odata-* tool right after a change is the expected async gap — wait briefly and retry, do not compile. " +
		"An INHERITED column can have only its caption/description overridden (title-localizations / description-localizations), and an inherited Lookup its reference-schema-name; its name, type, and flags stay read-only. " +
		"Entity business rules (conditional editability/required/values) are separate artifacts — call get-guidance with name business-rules to learn more. For the schema-design workflow call get-guidance with name app-modeling.")]
	public async Task<CommandExecutionResult> UpdateEntitySchema(
		[Description("Parameters: environment-name, package-name, schema-name, operations (all required)")] [Required] UpdateEntitySchemaArgs args) {
		ApplicationDataForgeResult? dataForge = null;
		if (args.Operations is null || !args.Operations.Any()) {
			// Without this, Enumerable.Select later throws the opaque "Value cannot be null. (Parameter
			// 'source')", which tells the caller nothing about what is missing. See issue #1320.
			return new CommandExecutionResult(1, [new ErrorMessage(MissingOperationsError)], null, null);
		}
		// Checked over the whole batch before the DataForge lookup and the command, so an unknown field in a later
		// operation leaves every operation unapplied, and a lone `colum-name` is named instead of reported missing.
		string? unknownFieldError = ColumnPayloadFieldContract.FindUnknownFieldError(
			args.Operations, operation => operation.ExtensionData, index => $"Operation payload at index {index}",
			suggestionService);
		if (unknownFieldError is not null) {
			return new CommandExecutionResult(1, [new ErrorMessage(unknownFieldError)], null, null);
		}
		try {
			if (enrichmentService is not null) {
				dataForge = enrichmentService.Enrich(
					args.EnvironmentName,
					BuildCandidateTerms(args),
					BuildLookupHints(args));
			}
		} catch {
			// DataForge enrichment is best-effort; failure must not block the mutation.
		}
		try {
			UpdateEntitySchemaOptions options = new() {
				Environment = args.EnvironmentName,
				Package = args.PackageName,
				SchemaName = args.SchemaName,
				Operations = SerializeOperations(args.Operations, args.SchemaName)
			};
			CommandExecutionResult result = InternalExecute<UpdateEntitySchemaCommand>(options);
			return result with {
				DataForge = dataForge,
				Note = result.ExitCode == 0 ? CommandExecutionResult.CompileNotRequiredNote : result.Note
			};
		} catch (Exception exception) {
			return new CommandExecutionResult(1, [new ErrorMessage(SensitiveErrorTextRedactor.Redact(exception.Message))], null, dataForge);
		}
	}

	private static IReadOnlyList<string> BuildCandidateTerms(UpdateEntitySchemaArgs args) {
		return new[] { args.SchemaName }
			.Concat(args.Operations
				.Where(op => string.Equals(op.Action, "add", StringComparison.OrdinalIgnoreCase)
					&& !string.IsNullOrWhiteSpace(op.ResolveColumnName()))
				.Select(op => op.ResolveColumnName()!.Trim()))
			.Where(term => !string.IsNullOrWhiteSpace(term))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	private static IReadOnlyList<string> BuildLookupHints(UpdateEntitySchemaArgs args) {
		return args.Operations
			.Where(op => string.Equals(op.Action, "add", StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(op.ResolveReferenceSchemaName()))
			.Select(op => op.ResolveReferenceSchemaName()!.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	internal static List<string> SerializeOperations(
		IEnumerable<UpdateEntitySchemaOperationArgs> operations,
		string schemaName) {
		return operations
			.Select((operation, index) =>
				JsonSerializer.Serialize(BuildOperationPayload(operation,
					$"Schema '{schemaName}' operation #{index + 1}")))
			.ToList();
	}

	internal static Dictionary<string, object?> BuildOperationPayload(
		UpdateEntitySchemaOperationArgs operation,
		string context) {
		// Checked before the localization contract, which uses the column name as its caption fallback and
		// would otherwise fail first and blame the caption. `column-name` is optional in the emitted schema on
		// purpose so its `name` alias stays usable, so this is where "at least one of the two" is enforced.
		string columnName =
			ColumnIdentityContract.RequireColumnIdentity(operation.ResolveColumnName(), context, nameof(operation));
		IReadOnlyDictionary<string, string>? titleLocalizations =
			EntitySchemaLocalizationContract.NormalizeMutationTitleLocalizations(
				operation.Action,
				operation.TitleLocalizations,
				operation.LegacyTitle,
				operation.LegacyCaption,
				columnName,
				context);
		IReadOnlyDictionary<string, string>? descriptionLocalizations =
			EntitySchemaLocalizationContract.NormalizeMutationDescriptionLocalizations(
				operation.Action,
				operation.DescriptionLocalizations,
				operation.LegacyDescription,
				context);
		return new Dictionary<string, object?> {
			["action"] = operation.Action,
			["column-name"] = columnName,
			["new-name"] = operation.NewName,
			["type"] = operation.ResolveType(),
			[CreateEntitySchemaTool.TitleLocalizationsArgument] = titleLocalizations,
			["description-localizations"] = descriptionLocalizations,
			["reference-schema-name"] = operation.ResolveReferenceSchemaName(),
			["required"] = operation.ResolveRequired(),
			["indexed"] = operation.Indexed,
			["cloneable"] = operation.Cloneable,
			["track-changes"] = operation.TrackChanges,
			["default-value"] = operation.DefaultValue,
			["default-value-source"] = operation.DefaultValueSource,
			["default-value-config"] = operation.DefaultValueConfig,
			["multiline-text"] = operation.MultilineText,
			["localizable-text"] = operation.LocalizableText,
			["accent-insensitive"] = operation.AccentInsensitive,
			["masked"] = operation.Masked,
			["format-validated"] = operation.FormatValidated,
			["use-seconds"] = operation.UseSeconds,
			["simple-lookup"] = operation.SimpleLookup,
			["cascade"] = operation.Cascade,
			["do-not-control-integrity"] = operation.DoNotControlIntegrity,
			["usage-type"] = operation.UsageType
		};
	}
}

/// <summary>
/// MCP tool surface for reading structured remote entity schema properties.
/// </summary>
public sealed class GetEntitySchemaPropertiesTool(
	GetEntitySchemaPropertiesCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<GetEntitySchemaPropertiesOptions>(command, logger, commandResolver) {

	internal const string GetEntitySchemaPropertiesToolName = "get-entity-schema-properties";

	/// <summary>
	/// Returns structured properties for a remote entity schema.
	/// </summary>
	[McpServerTool(Name = GetEntitySchemaPropertiesToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Returns structured properties for a remote Creatio entity schema. "
		+ "Omit package-name for the MERGED/EFFECTIVE view (columns from all packages) — use this for column discovery; "
		+ "an empty column list from a single-package read does NOT prove a column is absent. "
		+ "Merged view: effective use-live-editing (null = unknown). "
		+ "Supply package-name to read parent-schema-name, indexes-count, "
		+ "ssp-available, use-record-deactivation and use-deny-record-rights, all null in the merged view, "
		+ "and the authoritative primary-color-column-name (merged may miss it). virtual=true means no database table. "
		+ "Set required-only=true to return only columns marked required in schema metadata; column counts remain unfiltered. "
		+ "This does not evaluate dynamic business rules or whether a required column has a default value.")]
	public EntitySchemaPropertiesInfo GetEntitySchemaProperties(
		[Description("environment-name, schema-name (required); package-name (optional — omit for the merged all-packages view); required-only (optional boolean, default false)")] [Required] GetEntitySchemaPropertiesArgs args) {
		string? argumentError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, McpToolArgumentSupport.EnvironmentNameAliases, ".",
			"Valid: environment-name, schema-name, package-name, required-only.");
		if (argumentError is not null) {
			throw new ArgumentException(argumentError);
		}
		GetEntitySchemaPropertiesOptions options = new() {
			Environment = args.EnvironmentName,
			Package = args.PackageName,
			SchemaName = args.SchemaName,
			RequiredOnly = args.RequiredOnly,
			ResolveEffectiveLiveEditing = true,
			UseProfileCulture = true
		};

		GetEntitySchemaPropertiesCommand resolvedCommand = ResolveCommand<GetEntitySchemaPropertiesCommand>(options);
		return resolvedCommand.GetSchemaProperties(options);
	}
}

/// <summary>
/// MCP tool surface for setting schema-level properties on a remote entity schema.
/// </summary>
public sealed class SetEntitySchemaPropertiesTool(
	SetEntitySchemaPropertiesCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<SetEntitySchemaPropertiesOptions>(command, logger, commandResolver) {

	internal const string SetEntitySchemaPropertiesToolName = "set-entity-schema-properties";

	/// <summary>
	/// The MCP arguments that count as a property to set, at least one of which a call must supply
	/// (<see cref="SetEntitySchemaPropertiesOptions.HasAnyPropertyToSet"/>; a non-empty title-localizations map).
	/// get-tool-contract advertises them as the tool's any-of, so the contract states the rule the command enforces.
	/// </summary>
	internal static readonly IReadOnlyList<string> SettablePropertyNames = [
		"primary-display-column", "primary-color-column", "title-localizations", "is-db-view", "use-live-editing"
	];

	/// <summary>
	/// Sets schema-level properties on a remote entity schema.
	/// </summary>
	[McpServerTool(Name = SetEntitySchemaPropertiesToolName, ReadOnly = false, Destructive = true,
		Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Sets schema-level properties on a remote Creatio entity schema: primary-display-column (the own or "
		+ "inherited column, resolved by name, shown as the record's display value in lookups and links), "
		+ "primary-color-column (the own or inherited Color-typed column Freedom UI colors records from, e.g. lookup "
		+ "values; a non-Color column is refused) and title-localizations (the SCHEMA caption, per culture). The ONLY way to rename an existing schema's caption "
		+ "— update-entity-schema is per-COLUMN — which is what fixes a duplicate caption breaking a "
		+ "[#Lookup.<Caption>.<Value>#] process macro. Also accepts is-db-view to map to a separately provisioned SQL view; it does not convert tables or change is-virtual. "
		+ "Set use-live-editing for Enable live data update, which makes open pages automatically reread their record when it changes; "
		+ "it writes only the selected package layer. A layer switches the flag off for the runtime only when it depends "
		+ "on the package that holds true. Elsewhere, false persists without changing the runtime value. "
		+ "clio reads back the effective value and warns if it is still true. "
		+ "Saved and published; these properties do not appear in the OData "
		+ "contract, so setting them never triggers an OData entities rebuild. The write is verified by readback — a "
		+ "target that does not persist the value is reported as an error rather than a silent no-op. "
		+ "Read the values back with get-entity-schema-properties and package-name.")]
	public CommandExecutionResult SetEntitySchemaProperties(
		[Description("Required: environment-name, package-name, schema-name. Supply at least one of primary-display-column, primary-color-column, title-localizations, is-db-view or use-live-editing.")] [Required]
		SetEntitySchemaPropertiesArgs args) {
		try {
			// This tool is not resident, so no call reaches it through the flat-argument classifier, and the
			// serializer would otherwise drop a misspelled key (e.g. primary-colour-column) while the remaining
			// properties are saved and published - a success report on a write that ignored part of the request.
			string? argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(
				args.ExtensionData,
				$"Valid: environment-name, package-name, schema-name, {string.Join(", ", SettablePropertyNames)}. "
				+ "Nothing was saved.");
			if (argumentError is not null) {
				throw new ArgumentException(argumentError);
			}
			SetEntitySchemaPropertiesOptions options = new() {
				Environment = args.EnvironmentName,
				Package = args.PackageName,
				SchemaName = args.SchemaName,
				PrimaryDisplayColumn = args.PrimaryDisplayColumn,
				PrimaryColorColumn = args.PrimaryColorColumn,
				IsDBView = args.IsDBView,
				UseLiveEditing = args.UseLiveEditing,
				ParsedTitleLocalizations = args.TitleLocalizations is { Count: > 0 }
					? args.TitleLocalizations
					: null
			};
			return InternalExecute<SetEntitySchemaPropertiesCommand>(options);
		} catch (Exception exception) {
			return new CommandExecutionResult(1, [new ErrorMessage(SensitiveErrorTextRedactor.Redact(exception.Message))], null);
		}
	}
}

/// <summary>
/// MCP tool surface for finding entity schemas by name, pattern, or UId.
/// </summary>
public sealed class FindEntitySchemaTool(
	FindEntitySchemaCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<FindEntitySchemaOptions>(command, logger, commandResolver) {

	internal const string FindEntitySchemaToolName = "find-entity-schema";

	/// <summary>
	/// Finds entity schemas by exact name, substring pattern, or UId.
	/// </summary>
	[McpServerTool(Name = FindEntitySchemaToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Finds entity schemas without a package name. Returns schema, package, maintainer, parent, title. "
		+ "Empty pattern results get one broader check; capped checks fail. Use package-name in follow-ups. "
		+ "Select by exact schema-name, substring search-pattern, or uid.")]
	public IReadOnlyList<EntitySchemaSearchResult> FindEntitySchema(
		[Description(
			"Parameters: environment-name (required); exactly one of schema-name (exact match), "
			+ "search-pattern (case-insensitive contains), uid (Guid exact match)")]
		[Required]
		FindEntitySchemaArgs args) {
		FindEntitySchemaOptions options = new() {
			Environment = args.EnvironmentName,
			SchemaName = args.SchemaName,
			SearchPattern = args.SearchPattern,
			Uid = args.Uid
		};
		FindEntitySchemaCommand resolvedCommand = ResolveCommand<FindEntitySchemaCommand>(options);
		return resolvedCommand.FindSchemas(options);
	}
}


public sealed class GetEntitySchemaColumnPropertiesTool(
	GetEntitySchemaColumnPropertiesCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<GetEntitySchemaColumnPropertiesOptions>(command, logger, commandResolver) {

	internal const string GetEntitySchemaColumnPropertiesToolName = "get-entity-schema-column-properties";

	/// <summary>
	/// Returns structured properties for a remote entity schema column.
	/// </summary>
	[McpServerTool(Name = GetEntitySchemaColumnPropertiesToolName, ReadOnly = true, Destructive = false,
		Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Reads one column. Omit package-name for merged discovery; supply it for package-layer metadata. "
		+ "Merged track-changes, localizable-text and do-not-control-integrity are null; source means inheritance. "
		+ "default-value-config adds display-value for lookup Const records and native SystemValue source captions "
		+ "on supported column types, preserving GUIDs. Unavailable captions carry record-resolution (Const) or "
		+ "source-resolution (SystemValue); see get-tool-contract for markers. Captions identify sources, not "
		+ "evaluated defaults. Before edits, read get-guidance name=existing-app-maintenance.")]
	public EntitySchemaColumnPropertiesInfo GetEntitySchemaColumnProperties(
		[Description("Parameters: environment-name, schema-name, and column-name are required; package-name is optional for merged discovery")] [Required]
		GetEntitySchemaColumnPropertiesArgs args) {
		GetEntitySchemaColumnPropertiesOptions options = new() {
			Environment = args.EnvironmentName,
			Package = args.PackageName,
			SchemaName = args.SchemaName,
			ColumnName = args.ColumnName
		};

		GetEntitySchemaColumnPropertiesCommand resolvedCommand =
			ResolveCommand<GetEntitySchemaColumnPropertiesCommand>(options);
		return resolvedCommand.GetColumnProperties(options);
	}
}

/// <summary>
/// MCP tool surface for remote entity schema column mutations.
/// </summary>
public sealed class ModifyEntitySchemaColumnTool(ModifyEntitySchemaColumnCommand command, ILogger logger,
	IToolCommandResolver commandResolver, IOptionSuggestionService suggestionService) : BaseTool<ModifyEntitySchemaColumnOptions>(command, logger, commandResolver) {

	internal const string ModifyEntitySchemaColumnToolName = "modify-entity-schema-column";

	/// <summary>
	/// Adds, updates, or removes a remote entity schema column.
	/// </summary>
	[McpServerTool(Name = ModifyEntitySchemaColumnToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Adds, modifies, or removes a column in a remote Creatio entity schema. "
		+ "The change is always published. An OData entities rebuild is requested only when the mutation changes "
		+ "the published OData contract — adding or removing a column, renaming one (newName), or changing its "
		+ "type or reference schema; "
		+ "changing a column's caption, description, default value, mask, usage type, or required flag leaves the "
		+ "contract unchanged and does not trigger a rebuild. When a rebuild is requested, the column becomes "
		+ "reachable over OData (/0/odata/<Entity>) asynchronously (~1-2 min): a 404 (or \"The request is invalid\") "
		+ "from an odata-* tool right after the change is the expected async gap — wait briefly and retry, do not "
		+ "compile. Each call publishes once, so to change several columns at once batch them through "
		+ "update-entity-schema rather than one call per column. "
		+ "When setting a Const default on a lookup column, the referenced record's existence is validated "
		+ "before save: a GUID that does not exist in the referenced schema is rejected with a non-zero exit "
		+ "and the schema is not saved. The check is point-in-time (TOCTOU) and is skipped when the referenced "
		+ "record cannot be read. "
		+ "An INHERITED column can have only its caption/description overridden (title-localizations / "
		+ "description-localizations) on a replacing/child schema, and an inherited Lookup its "
		+ "reference-schema-name when the parent is virtual and the target inherits from the column's "
		+ "reference in the parent schema; its name, type, and flags stay read-only. "
		+ "Entity business rules are separate — call get-guidance with name business-rules.")]
	public CommandExecutionResult ModifyEntitySchemaColumn(
		[Description("Parameters: environment-name, package-name, schema-name, action, column-name (all required; column-name accepts the alias 'name'); type, title-localizations, description-localizations, reference-schema-name, and many flags (optional)")] [Required] ModifyEntitySchemaColumnArgs args) {
		// Checked before the column identity, so a lone `colum-name` is named instead of reported missing.
		string? unknownFieldError = ColumnPayloadFieldContract.FindUnknownFieldError(
			[args], payload => payload.ExtensionData, _ => ModifyEntitySchemaColumnToolName, suggestionService);
		if (unknownFieldError is not null) {
			return new CommandExecutionResult(1, [new ErrorMessage(unknownFieldError)], null, null);
		}
		try {
			// Enforced here because `column-name` is deliberately optional in the emitted schema so its
			// `name` alias stays usable by strict clients (see ColumnModificationArgsBase.ColumnName).
			string resolvedColumnName = ColumnIdentityContract.RequireColumnIdentity(
				args.ResolveColumnName(), ModifyEntitySchemaColumnToolName, nameof(args));
			string context = $"Column '{resolvedColumnName}' action '{args.Action}'";
			IReadOnlyDictionary<string, string>? titleLocalizations =
				EntitySchemaLocalizationContract.NormalizeMutationTitleLocalizations(
					args.Action,
					args.TitleLocalizations,
					args.LegacyTitle,
					args.LegacyCaption,
					resolvedColumnName,
					context);
			TitleLocalizationNormalizationResult titleNormalization =
				EntitySchemaDesignerSupport.NormalizeTitleLocalizations(
					titleLocalizations,
					null,
					CreateEntitySchemaTool.TitleLocalizationsArgument);
			ModifyEntitySchemaColumnOptions options = new() {
				Environment = args.EnvironmentName,
				Package = args.PackageName,
				SchemaName = args.SchemaName,
				Action = args.Action,
				ColumnName = resolvedColumnName,
				NewName = args.NewName,
				Type = args.ResolveType(),
				Title = titleNormalization.EffectiveTitle,
				TitleLocalizations = titleNormalization.Localizations,
				DescriptionLocalizations = EntitySchemaLocalizationContract.NormalizeMutationDescriptionLocalizations(
					args.Action,
					args.DescriptionLocalizations,
					args.LegacyDescription,
					context),
				ReferenceSchemaName = args.ResolveReferenceSchemaName(),
				Required = args.ResolveRequired(),
				Indexed = args.Indexed,
				Cloneable = args.Cloneable,
				TrackChanges = args.TrackChanges,
				DefaultValueSource = args.DefaultValueSource,
				DefaultValue = args.DefaultValue,
				DefaultValueConfig = args.DefaultValueConfig,
				MultilineText = args.MultilineText,
				LocalizableText = args.LocalizableText,
				AccentInsensitive = args.AccentInsensitive,
				Masked = args.Masked,
				FormatValidated = args.FormatValidated,
				UseSeconds = args.UseSeconds,
				SimpleLookup = args.SimpleLookup,
				Cascade = args.Cascade,
				DoNotControlIntegrity = args.DoNotControlIntegrity,
				CaptionCulture = args.CaptionCulture,
				UsageType = args.UsageType
			};
			return InternalExecute<ModifyEntitySchemaColumnCommand>(options);
		} catch (Exception exception) {
			return new CommandExecutionResult(1, [new ErrorMessage(SensitiveErrorTextRedactor.Redact(exception.Message))], null);
		}
	}
}

/// <summary>
/// Shared request contract for MCP tools that create remote entity schemas.
/// </summary>
public abstract record EntitySchemaCreateArgsBase(
	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the Creatio environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Entity schema name. " +
		"Must use the active SchemaNamePrefix as prefix (e.g. 'UsrAlpha' when prefix is 'Usr', 'MyPrefixAlpha' when prefix is 'MyPrefix'). " +
		"When `schema-name-prefix` is empty, use no prefix (plain PascalCase, e.g. 'Alpha'). " +
		"Read the prefix from the `schema-name-prefix` field returned by `get-app-info`, " +
		"or call `get-schema-name-prefix` if you have not called `get-app-info` yet.")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("title-localizations")]
	[property: Description("Entity schema title/caption localizations. Must include en-US. Each culture must exist in the environment's Languages section; an absent culture fails before saving.")]
	[property: Required]
	Dictionary<string, string> TitleLocalizations,

	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("columns")]
	[property: Description("Optional initial columns to add to the schema. " +
		"Column codes must also use the active SchemaNamePrefix (e.g. 'UsrEmail' when prefix is 'Usr'). " +
		"When `schema-name-prefix` is empty, use plain column names with no prefix. " +
		"Use the same prefix value from `schema-name-prefix`.")]
	IEnumerable<CreateEntitySchemaColumnArgs>? Columns = null
) {
	[property: JsonPropertyName("title")]
	[property: Description("Legacy scalar title, read as the en-US title when title-localizations has no en-US value. Prefer title-localizations.")]
	[property: McpArgumentAlias("title-localizations", McpArgumentAliasAttribute.Accepted,
		"Read as the en-US title when title-localizations has no en-US value; title-localizations wins.")]
	public string? LegacyTitle { get; init; }

	[property: JsonPropertyName("caption-culture")]
	[property: Description("Optional culture override for generated captions (e.g. 'en-US', 'uk-UA'). Precedence: caption-culture > detected profile culture > en-US. Skips the profile-culture lookup.")]
	public string? CaptionCulture { get; init; }
}

/// <summary>
/// Arguments for the <c>create-entity-schema</c> MCP tool.
/// </summary>
public sealed record CreateEntitySchemaArgs(
	string PackageName,
	string SchemaName,
	Dictionary<string, string> TitleLocalizations,
	string EnvironmentName,

	[property: JsonPropertyName("parent-schema-name")]
	[property: Description("Optional parent schema name. Defaults to schema-name for replacements, or BaseEntity otherwise. An explicit replacement parent must match schema-name.")]
	string? ParentSchemaName = null,

	[property: JsonPropertyName("extend-parent")]
	[property: Description("Create a same-name replacement in the target package. Omitted parent-schema-name is inferred from schema-name; an existing replacement in this package is rejected.")]
	bool ExtendParent = false,

	IEnumerable<CreateEntitySchemaColumnArgs>? Columns = null
) : EntitySchemaCreateArgsBase(PackageName, SchemaName, TitleLocalizations, EnvironmentName, Columns) {
	/// <summary>
	/// Gets whether the entity schema is virtual and must not have a physical database table.
	/// </summary>
	[property: JsonPropertyName("is-virtual")]
	[property: Description("Create a virtual entity schema without a physical database table. Defaults to false.")]
	public bool IsVirtual { get; init; }

	/// <summary>Gets the optional database-view flag; omission preserves inherited metadata.</summary>
	[JsonPropertyName("is-db-view")]
	[Description("Map to a separately provisioned SQL view. No table or SQL view is generated. Omit to preserve inherited metadata; ordinary entities default to false. Independent of is-virtual.")]
	public bool? IsDBView { get; init; }
}

/// <summary>
/// Arguments for the <c>create-lookup</c> MCP tool.
/// </summary>
public sealed record CreateLookupArgs(
	string PackageName,
	string SchemaName,
	Dictionary<string, string> TitleLocalizations,
	string EnvironmentName,

	IEnumerable<CreateEntitySchemaColumnArgs>? Columns = null
) : EntitySchemaCreateArgsBase(PackageName, SchemaName, TitleLocalizations, EnvironmentName, Columns);

/// <summary>
/// Shared request contract containing environment, package, and schema name properties.
/// </summary>
public abstract record EntitySchemaTargetArgsBase(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the Creatio environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Entity schema name")]
	[property: Required]
	string SchemaName
);

/// <summary>
/// Arguments for the <c>update-entity-schema</c> MCP tool.
/// </summary>
public sealed record UpdateEntitySchemaArgs(
	string EnvironmentName,
	string PackageName,
	string SchemaName,

	[property: JsonPropertyName("operations")]
	[property: Description("Batch column operations to apply in order.")]
	[property: Required]
	IEnumerable<UpdateEntitySchemaOperationArgs> Operations
) : EntitySchemaTargetArgsBase(EnvironmentName, PackageName, SchemaName);

/// <summary>
/// Structured column input for the <c>create-entity-schema</c> MCP tool.
/// </summary>
public sealed record CreateEntitySchemaColumnArgs(
	// Name and Type are declared nullable-with-default ON PURPOSE, even though a column needs both: the MCP
	// SDK derives the emitted schema's `required` array from non-nullable, non-defaulted positional
	// parameters, NOT from [Required]. While they were non-nullable, the schema demanded `name` and `type`
	// even though each has an equally valid alias (`column-name`, `data-value-type`), so a strict client that
	// validates against the schema would reject a contract-following payload before it ever reached the
	// resolvers. "At least one spelling of each" is enforced in SerializeColumn instead (issue #947).
	[property: JsonPropertyName("name")]
	[property: Description("Column code. Alias of the canonical 'column-name' — send either one, but at least " +
		"one is required. Must use the active SchemaNamePrefix as prefix " +
		"(e.g. 'UsrStatus' when prefix is 'Usr', 'MyStatus' when prefix is 'My'). " +
		"When `schema-name-prefix` is empty, use plain PascalCase with no prefix (e.g. 'Status'). " +
		"Use the same prefix value from `schema-name-prefix`.")]
	string? Name = null,

	[property: JsonPropertyName("type")]
	[property: Description("""
						  Column type. Supported values:
						  Guid, Text, ShortText, MediumText, LongText, MaxSizeText,
						  Text50, Text250, Text500, TextUnlimited, RichText, PhoneNumber, WebLink,
						  Integer, Float, Boolean, DateTime, Lookup,
						  Decimal0, Decimal1, Decimal2, Decimal3, Decimal4, Decimal8,
						  Currency0, Currency1, Currency2, Currency3,
						  Binary, Image, ImageLookup, File, SecureText, Email, Color.
						  Case-insensitive.
						  Date and Time are accepted but are ALIASES of DateTime: Creatio stores the column as
						  DateTime and reads it back as DateTime, so date-only or time-only intent is NOT preserved.
						  Color stores a hex color string (e.g. #RRGGBB) and is not a text column:
						  text-only options (multiline / accent-insensitive / format-validated / masked) do not apply.
						  Blob is also accepted as an alias for Binary.
						  ImageLink is also accepted as an alias for ImageLookup.
						  Encrypted and Password are accepted as aliases for SecureText.
						  EmailAddress is accepted as an alias for Email.
						  Money is accepted as an alias for Currency2 (the normal two-decimal Creatio money column),
						  and Decimal for Decimal2 (same as Float).
						  Most canonical names reported by the read tools (dataforge-get-table-columns, get-app-info)
						  are accepted here too: Float0-Float4/Float8 = Decimal0-Decimal4/Decimal8,
						  Money0/Money1/Money3 = Currency0/Currency1/Currency3,
						  PhoneText = PhoneNumber, WebText = WebLink, EmailText = Email.
						  Three read names mean a DIFFERENT type here, so do not echo a read value blindly:
						  'Float' (reported for the unbounded float, dataValueType 5) resolves to Decimal2, and
						  'Date'/'Time' resolve to DateTime. Read names of non-writable types (Enum, HashText,
						  Collection, Entity, StageIndicator, FileLocator, ...) are rejected outright.
						  For image/photo fields rendered by the crt.ImageInput Freedom UI component,
						  use ImageLookup ("Image link") — NOT the binary Image type, which crt.ImageInput
						  cannot read or write. ImageLookup references the SysImage schema automatically.
						  """)]
	string? Type = null,

	[property: JsonPropertyName("title-localizations")]
	[property: Description("Column title/caption localizations. OPTIONAL — when omitted, en-US is auto-derived from a scalar title/caption or the column name. Must include en-US when provided, and the en-US value must be English. Each culture must exist in the environment's Languages section; an absent culture fails before saving.")]
	Dictionary<string, string>? TitleLocalizations = null,

	[property: JsonPropertyName("reference-schema-name")]
	[property: Description("Required when type is Lookup. Use an entity schema name like Contact or Account. Do not set for ImageLookup — it references the SysImage schema automatically.")]
	string? ReferenceSchemaName = null
) {
	[property: JsonPropertyName("title")]
	[property: Description("Legacy scalar title, read as the en-US title when title-localizations has no en-US value. Prefer title-localizations.")]
	[property: McpArgumentAlias("title-localizations", McpArgumentAliasAttribute.Accepted,
		"Read as the en-US title when title-localizations has no en-US value; title-localizations wins.")]
	public string? LegacyTitle { get; init; }

	[property: JsonPropertyName("caption")]
	[property: Description("Legacy scalar caption, read as the en-US title when neither title-localizations nor title gives one. Prefer title-localizations.")]
	[property: McpArgumentAlias("title-localizations", McpArgumentAliasAttribute.Accepted,
		"Read as the en-US title when neither title-localizations nor title gives one.")]
	public string? LegacyCaption { get; init; }

	[property: JsonPropertyName("required")]
	[property: Description("Optional required flag for the created column.")]
	public bool? Required { get; init; }

	[property: JsonPropertyName("default-value-source")]
	[property: Description("Legacy default value source shorthand. Supported values: Const or None. Binary, Image, and File columns do not support Const. Use default-value-config for Settings, SystemValue, or Sequence.")]
	public string? DefaultValueSource { get; init; }

	[property: JsonPropertyName("default-value")]
	[property: Description("Legacy constant default value shorthand used together with default-value-source Const. Binary, Image, and File columns do not support constant defaults.")]
	public string? DefaultValue { get; init; }

	/// <summary>
	/// Gets the structured default value metadata used for non-legacy default scenarios.
	/// </summary>
	[property: JsonPropertyName("default-value-config")]
	[property: Description("Structured default value metadata. Settings value-source accepts code/name/id and resolves to code. SystemValue value-source accepts GUID/alias/caption and resolves to GUID.")]
	public EntitySchemaDefaultValueConfig? DefaultValueConfig { get; init; }

	[property: JsonPropertyName("masked")]
	[property: Description("Optional masked flag. Allowed for Text and SecureText columns.")]
	public bool? Masked { get; init; }

	[property: JsonPropertyName("cloneable")]
	[property: Description("Copy the value when a user copies a record. Omitted on a new column: true, as in Creatio, or false when its default is a Sequence (auto-number). A primary key is never copied.")]
	public bool? Cloneable { get; init; }

	/// <summary>
	/// Gets whether this entry overrides a lookup column inherited from the parent schema instead of adding a
	/// new column.
	/// </summary>
	[property: JsonPropertyName("override")]
	[property: Description("""
						  Set to true to redirect a Lookup column inherited from the parent schema to another reference
						  schema instead of adding a new column (e.g. Folder of a BaseItemInFolder child -> ContactFolder).
						  Send only name, override, reference-schema-name and optionally title-localizations; type,
						  required, defaults, masked and cloneable are refused. The parent must be virtual, the schema must not
						  replace its parent, and the target must be a non-virtual schema that inherits from the column's
						  reference in the parent schema. Omitted or false: a name that matches an inherited column is refused.
						  """)]
	public bool? Override { get; init; }

	/// <summary>
	/// Gets the read-shape alias for <c>type</c>. <c>get-app-info</c> reports the column type as
	/// <c>data-value-type</c>, so this lets that read shape be reused for a create/add without translation (ENG-90313).
	/// </summary>
	[property: JsonPropertyName("data-value-type")]
	[property: Description("Alias for type. Accepts the get-app-info read shape (which reports the column type as 'data-value-type').")]
	[property: McpArgumentAlias("type", McpArgumentAliasAttribute.Accepted,
		"Read as type; type wins when both are sent.")]
	public string? DataValueTypeAlias { get; init; }

	/// <summary>
	/// Gets the read-shape alias for <c>reference-schema-name</c>. <c>get-app-info</c> reports the lookup
	/// reference as <c>reference-schema</c>, so this lets that read shape be reused without translation (ENG-90313).
	/// </summary>
	[property: JsonPropertyName("reference-schema")]
	[property: Description("Alias for reference-schema-name. Accepts the get-app-info read shape (which reports the lookup reference as 'reference-schema').")]
	[property: McpArgumentAlias("reference-schema-name", McpArgumentAliasAttribute.Accepted,
		"Read as reference-schema-name; reference-schema-name wins when both are sent.")]
	public string? ReferenceSchemaAlias { get; init; }

	/// <summary>
	/// Resolves the effective column type, preferring the canonical <c>type</c> and falling back to the
	/// <c>data-value-type</c> read-shape alias.
	/// </summary>
	/// <returns>The canonical type, or the alias when the canonical field is absent.</returns>
	public string? ResolveType() =>
		!string.IsNullOrWhiteSpace(Type) ? Type : DataValueTypeAlias;

	/// <summary>
	/// Resolves the effective lookup reference schema name, preferring the canonical
	/// <c>reference-schema-name</c> and falling back to the <c>reference-schema</c> read-shape alias.
	/// </summary>
	/// <returns>The canonical reference schema name, or the alias when the canonical field is absent.</returns>
	public string? ResolveReferenceSchemaName() =>
		!string.IsNullOrWhiteSpace(ReferenceSchemaName) ? ReferenceSchemaName : ReferenceSchemaAlias;

	/// <summary>
	/// Gets the kebab-cased alias for <c>required</c>. Agents naturally spell the <c>IsRequired</c> flag as
	/// <c>is-required</c>, so this accepts that spelling instead of silently dropping it (ENG-90313).
	/// </summary>
	[property: JsonPropertyName("is-required")]
	[property: Description("Alias for required. Accepts the 'is-required' spelling agents commonly send.")]
	[property: McpArgumentAlias("required", McpArgumentAliasAttribute.Accepted,
		"Read as required; required wins when both are sent.")]
	public bool? IsRequiredAlias { get; init; }

	/// <summary>
	/// Resolves the effective required flag, preferring the canonical <c>required</c> and falling back to the
	/// <c>is-required</c> alias.
	/// </summary>
	/// <returns>The canonical required flag, or the alias when the canonical field is absent.</returns>
	public bool? ResolveRequired() => Required ?? IsRequiredAlias;

	/// <summary>
	/// Gets the <c>column-name</c> alias for <c>name</c>. The <c>get-tool-contract</c> output advertises
	/// <c>column-name</c> (alias <c>name</c>) for column identity, so an agent following the contract naturally
	/// puts <c>column-name</c> into the read/create-shape <c>columns[]</c> array. Accepting it here keeps that
	/// documented field working instead of silently dropping it (field-test defect #1).
	/// </summary>
	[property: JsonPropertyName("column-name")]
	[property: Description("Alias for name. Accepts the get-tool-contract column identity field 'column-name'.")]
	[property: McpArgumentAlias("name", McpArgumentAliasAttribute.Accepted,
		"Read as name; name wins when both are sent.")]
	public string? ColumnNameAlias { get; init; }

	/// <summary>
	/// Resolves the effective column code, preferring the canonical <c>name</c> and falling back to the
	/// <c>column-name</c> alias advertised by <c>get-tool-contract</c>.
	/// </summary>
	/// <returns>The canonical name, or the <c>column-name</c> alias when the canonical field is absent.</returns>
	public string? ResolveName() =>
		!string.IsNullOrWhiteSpace(Name) ? Name : ColumnNameAlias;

	/// <summary>
	/// Captures fields that match no known field, so the tool can reject them by name instead of dropping them
	/// (see <see cref="ColumnPayloadFieldContract"/>).
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Shared column-modification properties used by both single-column and batch MCP tools.
/// </summary>
public abstract record ColumnModificationArgsBase(
	[property: JsonPropertyName("action")]
	[property: Description("Column action: add, modify, or remove")]
	[property: Required]
	string Action,

	// Nullable-with-default for the same reason as CreateEntitySchemaColumnArgs.Name: the MCP SDK derives the
	// emitted schema's `required` array from non-nullable, non-defaulted positional parameters, so while this
	// was non-nullable the schema demanded `column-name` and a strict client could not use the advertised
	// `name` alias at all — breaking the get-app-info read-shape round-trip it exists for (ENG-90313 / #947).
	// "At least one of the two" is enforced where the name is resolved.
	[property: JsonPropertyName("column-name")]
	[property: Description("Target column name. Alias 'name' — send either one, but at least one is required.")]
	string? ColumnName = null,

	[property: JsonPropertyName("new-name")]
	[property: Description("New column name for rename operations")]
	string? NewName = null,

	[property: JsonPropertyName("type")]
	[property: Description("""
						   Column type. Supported values:
						   Guid, Integer, Float, Boolean, DateTime, Lookup,
						   Text, ShortText, MediumText, LongText, MaxSizeText,
						   Binary, Image, ImageLookup, File, Blob, SecureText,
						   Text50, Text250, Text500, TextUnlimited, PhoneNumber, WebLink, Email, RichText,
						   Decimal0, Decimal1, Decimal2, Decimal3, Decimal4, Decimal8,
						   Currency0, Currency1, Currency2, Currency3, Color.
						   Case-insensitive.
						   Date and Time are accepted but are ALIASES of DateTime: Creatio stores the column as
						   DateTime and reads it back as DateTime, so date-only or time-only intent is NOT preserved.
						   Money is accepted as an alias for Currency2 (the normal two-decimal Creatio money column),
						   and Decimal for Decimal2 (same as Float).
						   Most canonical names reported by the read tools (dataforge-get-table-columns, get-app-info)
						   are accepted here too: Float0-Float4/Float8 = Decimal0-Decimal4/Decimal8,
						   Money0/Money1/Money3 = Currency0/Currency1/Currency3,
						   PhoneText = PhoneNumber, WebText = WebLink, EmailText = Email.
						   Three read names mean a DIFFERENT type here, so do not echo a read value blindly:
						   'Float' (reported for the unbounded float, dataValueType 5) resolves to Decimal2, and
						   'Date'/'Time' resolve to DateTime. Read names of non-writable types (Enum, HashText,
						   Collection, Entity, StageIndicator, FileLocator, ...) are rejected outright.
						   Color stores a hex color string (e.g. #RRGGBB) and is not a text column:
						   text-only options (multiline / accent-insensitive / format-validated / masked) do not apply.
						   Encrypted and Password are accepted as aliases for SecureText.
						   ImageLink is accepted as an alias for ImageLookup.
						   EmailAddress is accepted as an alias for Email.
						   For image/photo fields bound to the crt.ImageInput component, use ImageLookup
						   ("Image link") — the binary Image type does not work with crt.ImageInput.
						   ImageLookup references the SysImage schema automatically (no reference-schema-name).
						   """)]
	string? Type = null,

	[property: JsonPropertyName("title-localizations")]
	[property: Description("Column title/caption localizations. OPTIONAL for add — when omitted, en-US is auto-derived from a scalar title/caption or the column name. Must include en-US when provided, and the en-US value must be English. Each culture must exist in the environment's Languages section; an absent culture fails before saving.")]
	Dictionary<string, string>? TitleLocalizations = null,

	[property: JsonPropertyName("description-localizations")]
	[property: Description("Column description localizations. Must include en-US when provided. Each culture must exist in the environment's Languages section; an absent culture fails before saving.")]
	Dictionary<string, string>? DescriptionLocalizations = null,

	[property: JsonPropertyName("reference-schema-name")]
	[property: Description("Lookup reference schema name")]
	string? ReferenceSchemaName = null,

	[property: JsonPropertyName("required")]
	[property: Description("Set the required flag")]
	bool? IsRequired = null,

	[property: JsonPropertyName("indexed")]
	[property: Description("Set the indexed flag")]
	bool? Indexed = null,

	[property: JsonPropertyName("cloneable")]
	[property: Description("Copy the value when a user copies a record. Omitted on a new column: true, as in Creatio, or false when its default is a Sequence (auto-number). Omitted on modify: unchanged, so send false when you make a column auto-numbered.")]
	bool? Cloneable = null,

	[property: JsonPropertyName("track-changes")]
	[property: Description("Set the track-changes flag")]
	bool? TrackChanges = null,

	[property: JsonPropertyName("default-value")]
	[property: Description("Legacy constant default value shorthand used together with default-value-source Const. Binary, Image, and File columns do not support constant defaults.")]
	string? DefaultValue = null,

	[property: JsonPropertyName("default-value-source")]
	[property: Description("Legacy default value source shorthand. Supported values: Const or None. Binary, Image, and File columns do not support Const. Use default-value-config for Settings, SystemValue, or Sequence.")]
	string? DefaultValueSource = null,

	[property: JsonPropertyName("multiline-text")]
	[property: Description("Set the multi-line text flag")]
	bool? MultilineText = null,

	[property: JsonPropertyName("localizable-text")]
	[property: Description("Set the localizable text flag")]
	bool? LocalizableText = null,

	[property: JsonPropertyName("accent-insensitive")]
	[property: Description("Set the accent-insensitive flag")]
	bool? AccentInsensitive = null,

	[property: JsonPropertyName("masked")]
	[property: Description("Set the masked flag")]
	bool? Masked = null,

	[property: JsonPropertyName("format-validated")]
	[property: Description("Set the format-validated flag")]
	bool? FormatValidated = null,

	[property: JsonPropertyName("use-seconds")]
	[property: Description("Set the use-seconds flag")]
	bool? UseSeconds = null,

	[property: JsonPropertyName("simple-lookup")]
	[property: Description("Set the simple-lookup flag")]
	bool? SimpleLookup = null,

	[property: JsonPropertyName("cascade")]
	[property: Description("Set the cascade-connection flag")]
	bool? Cascade = null,

	[property: JsonPropertyName("do-not-control-integrity")]
	[property: Description("Set the do-not-control-integrity flag")]
	bool? DoNotControlIntegrity = null
) {
	[property: JsonPropertyName("title")]
	[property: Description("Legacy scalar title. For add it is used only as an en-US fallback when title-localizations is omitted; prefer title-localizations.")]
	[property: McpArgumentAlias("title-localizations", McpArgumentAliasAttribute.Accepted,
		"Read only for action add, as the en-US title when title-localizations has no en-US value; refused for modify and remove.")]
	public string? LegacyTitle { get; init; }

	[property: JsonPropertyName("caption")]
	[property: Description("Legacy scalar caption alias. For add it is used only as an en-US fallback when title-localizations is omitted; prefer title-localizations.")]
	[property: McpArgumentAlias("title-localizations", McpArgumentAliasAttribute.Accepted,
		"Read only for action add, as the en-US title when neither title-localizations nor title gives one; refused for modify and remove.")]
	public string? LegacyCaption { get; init; }

	[property: JsonPropertyName("description")]
	[property: Description("Legacy scalar description. Not accepted by MCP. Use description-localizations instead.")]
	[property: McpArgumentAlias("description-localizations", McpArgumentAliasAttribute.Rejected,
		"Refused; send description-localizations.")]
	public string? LegacyDescription { get; init; }

	/// <summary>
	/// Gets the structured default value metadata used for non-legacy mutation scenarios.
	/// </summary>
	[property: JsonPropertyName("default-value-config")]
	[property: Description("Structured default value metadata. Settings value-source accepts code/name/id and resolves to code. SystemValue value-source accepts GUID/alias/caption and resolves to GUID.")]
	public EntitySchemaDefaultValueConfig? DefaultValueConfig { get; init; }

	/// <summary>
	/// Gets the read-shape alias for <c>column-name</c>. <c>get-app-info</c> reports the column identity as
	/// <c>name</c>, so this lets that read shape be sent back to <c>update-entity</c> without translation (ENG-90313).
	/// </summary>
	[property: JsonPropertyName("name")]
	[property: Description("Alias for column-name. Accepts the get-app-info read shape (which reports the column identity as 'name').")]
	[property: McpArgumentAlias("column-name", McpArgumentAliasAttribute.Accepted,
		"Read as column-name; column-name wins when both are sent.")]
	public string? NameAlias { get; init; }

	/// <summary>
	/// Gets the read-shape alias for <c>type</c>. <c>get-app-info</c> reports the column type as
	/// <c>data-value-type</c>, so this lets that read shape be sent back without translation (ENG-90313).
	/// </summary>
	[property: JsonPropertyName("data-value-type")]
	[property: Description("Alias for type. Accepts the get-app-info read shape (which reports the column type as 'data-value-type').")]
	[property: McpArgumentAlias("type", McpArgumentAliasAttribute.Accepted,
		"Read as type; type wins when both are sent.")]
	public string? DataValueTypeAlias { get; init; }

	/// <summary>
	/// Gets the read-shape alias for <c>reference-schema-name</c>. <c>get-app-info</c> reports the lookup
	/// reference as <c>reference-schema</c>, so this lets that read shape be sent back without translation (ENG-90313).
	/// </summary>
	[property: JsonPropertyName("reference-schema")]
	[property: Description("Alias for reference-schema-name. Accepts the get-app-info read shape (which reports the lookup reference as 'reference-schema').")]
	[property: McpArgumentAlias("reference-schema-name", McpArgumentAliasAttribute.Accepted,
		"Read as reference-schema-name; reference-schema-name wins when both are sent.")]
	public string? ReferenceSchemaAlias { get; init; }

	/// <summary>
	/// Resolves the effective target column name, preferring the canonical <c>column-name</c> and falling
	/// back to the <c>name</c> read-shape alias.
	/// </summary>
	/// <returns>The canonical column name, or the alias when the canonical field is absent.</returns>
	public string? ResolveColumnName() =>
		!string.IsNullOrWhiteSpace(ColumnName) ? ColumnName : NameAlias;

	/// <summary>
	/// Resolves the effective column type, preferring the canonical <c>type</c> and falling back to the
	/// <c>data-value-type</c> read-shape alias.
	/// </summary>
	/// <returns>The canonical type, or the alias when the canonical field is absent.</returns>
	public string? ResolveType() =>
		!string.IsNullOrWhiteSpace(Type) ? Type : DataValueTypeAlias;

	/// <summary>
	/// Resolves the effective lookup reference schema name, preferring the canonical
	/// <c>reference-schema-name</c> and falling back to the <c>reference-schema</c> read-shape alias.
	/// </summary>
	/// <returns>The canonical reference schema name, or the alias when the canonical field is absent.</returns>
	public string? ResolveReferenceSchemaName() =>
		!string.IsNullOrWhiteSpace(ReferenceSchemaName) ? ReferenceSchemaName : ReferenceSchemaAlias;

	/// <summary>
	/// Gets the kebab-cased alias for <c>required</c>. Agents naturally spell the <c>IsRequired</c> flag as
	/// <c>is-required</c>, so this accepts that spelling instead of silently dropping it (ENG-90313).
	/// </summary>
	[property: JsonPropertyName("is-required")]
	[property: Description("Alias for required. Accepts the 'is-required' spelling agents commonly send.")]
	[property: McpArgumentAlias("required", McpArgumentAliasAttribute.Accepted,
		"Read as required; required wins when both are sent.")]
	public bool? IsRequiredAlias { get; init; }

	/// <summary>
	/// Resolves the effective required flag, preferring the canonical <c>required</c> and falling back to the
	/// <c>is-required</c> alias.
	/// </summary>
	/// <returns>The canonical required flag, or the alias when the canonical field is absent.</returns>
	public bool? ResolveRequired() => IsRequired ?? IsRequiredAlias;

	[property: JsonPropertyName("caption-culture")]
	[property: Description("Optional culture override for the written column caption/description (e.g. 'en-US', 'uk-UA'). Precedence: caption-culture > detected profile culture > en-US. Skips the profile-culture lookup.")]
	public string? CaptionCulture { get; init; }

	/// <summary>
	/// Gets the column usage type (General/Advanced/None). Type-independent; case-insensitive. On modify the
	/// stored value is left unchanged when omitted.
	/// </summary>
	[property: JsonPropertyName("usage-type")]
	[property: Description("Column usage type: General (default), Advanced, or None. Case-insensitive; applies to any column type. On modify, the stored value is left unchanged when omitted.")]
	public string? UsageType { get; init; }

	/// <summary>
	/// Captures fields that match no known field, so the tool can reject them by name instead of dropping them
	/// (see <see cref="ColumnPayloadFieldContract"/>).
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Structured operation input for the <c>update-entity-schema</c> MCP tool.
/// </summary>
public sealed record UpdateEntitySchemaOperationArgs(
	string Action,
	// Nullable-with-default to match ColumnModificationArgsBase.ColumnName: this derived record is what STJ
	// binds, and the MCP SDK derives the emitted schema's `required` array from the DERIVED record's
	// non-nullable, non-defaulted positional parameters. Leaving it non-nullable here kept `column-name` in
	// `required` for BOTH surfaces this record backs (`update-entity-schema` operations and the
	// `sync-schemas` update-operations it embeds), so a strict client still rejected the `name`-only read
	// shape the contract advertises (PR #984 review).
	string? ColumnName = null,
	string? NewName = null,
	string? Type = null,
	Dictionary<string, string>? TitleLocalizations = null,
	Dictionary<string, string>? DescriptionLocalizations = null,
	string? ReferenceSchemaName = null,
	bool? IsRequired = null,
	bool? Indexed = null,
	bool? Cloneable = null,
	bool? TrackChanges = null,
	string? DefaultValue = null,
	string? DefaultValueSource = null,
	bool? MultilineText = null,
	bool? LocalizableText = null,
	bool? AccentInsensitive = null,
	bool? Masked = null,
	bool? FormatValidated = null,
	bool? UseSeconds = null,
	bool? SimpleLookup = null,
	bool? Cascade = null,
	bool? DoNotControlIntegrity = null
) : ColumnModificationArgsBase(Action, ColumnName, NewName, Type, TitleLocalizations, DescriptionLocalizations,
	ReferenceSchemaName, IsRequired, Indexed, Cloneable, TrackChanges, DefaultValue,
	DefaultValueSource, MultilineText, LocalizableText, AccentInsensitive, Masked,
	FormatValidated, UseSeconds, SimpleLookup, Cascade, DoNotControlIntegrity);

/// <summary>
/// Arguments for the <c>get-entity-schema-properties</c> MCP tool.
/// <c>package-name</c> is optional: omit it to read the merged/effective schema (columns from every package),
/// or supply it to read only that package layer's slice.
/// </summary>
/// <remarks>
/// This record intentionally does NOT extend <see cref="EntitySchemaTargetArgsBase"/>: that base marks
/// <c>package-name</c> as <c>[Required]</c>, whereas this tool makes the package optional (a <c>null</c>
/// <c>package-name</c> is the signal to return the merged all-packages view). The shared <c>environment-name</c>
/// and <c>schema-name</c> declarations are therefore duplicated here on purpose.
/// </remarks>
public sealed record GetEntitySchemaPropertiesArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Entity schema name")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Optional target package name. Omit to read the merged/effective schema with columns "
		+ "from ALL packages (recommended for column discovery). Supply only to inspect a single package layer's slice.")]
	string? PackageName = null,

	[property: JsonPropertyName("required-only")]
	[property: Description("Return only columns marked required in schema metadata. Default false. Schema column counts remain unfiltered; dynamic business rules and default values are not evaluated.")]
	bool RequiredOnly = false
) {
	/// <summary>
	/// Captures unsupported arguments so the tool can reject them with the valid field names.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Arguments for the <c>set-entity-schema-properties</c> MCP tool.
/// </summary>
/// <param name="UseLiveEditing">Enable live data update. Omission preserves the current value.</param>
public sealed record SetEntitySchemaPropertiesArgs(
	string EnvironmentName,
	string PackageName,
	string SchemaName,

	[property: JsonPropertyName("primary-display-column")]
	[property: Description("Column name (own or inherited) to set as the schema's primary-display column")]
	string? PrimaryDisplayColumn = null,

	[property: JsonPropertyName("title-localizations")]
	[property: Description("New SCHEMA caption per culture, e.g. {\"en-US\":\"Mention language\"}. Unlisted cultures keep their caption. Each culture must exist in the environment's Languages section; an absent culture fails before saving. At least one settable property is required.")]
	IReadOnlyDictionary<string, string>? TitleLocalizations = null,

	[property: JsonPropertyName("is-db-view")]
	[property: Description("Set or clear the DB-view flag; omitted preserves it. Does not create a SQL view, convert an existing table, or change is-virtual.")]
	bool? IsDBView = null,

	[property: JsonPropertyName("primary-color-column")]
	[property: Description("Column name (own or inherited) to set as the schema's color column - the column Freedom UI colors records (e.g. lookup values) from. It must be of type Color; a text column, even one named Color, is refused.")]
	string? PrimaryColorColumn = null,

	[property: JsonPropertyName("use-live-editing")]
	[property: Description("Optional. Set Enable live data update. When true, open pages automatically reread the record when it changes. Omit to preserve the current value.")]
	bool? UseLiveEditing = null
) : EntitySchemaTargetArgsBase(EnvironmentName, PackageName, SchemaName) {
	/// <summary>
	/// Captures unsupported arguments so the tool can reject them with the valid field names instead of
	/// silently dropping them on a published write.
	/// </summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Arguments for the <c>get-entity-schema-column-properties</c> MCP tool. Omit <c>package-name</c> to inspect
/// the merged runtime schema across all packages, or supply it to retain the package-scoped designer read.
/// </summary>
/// <remarks>
/// This record intentionally does not extend <see cref="EntitySchemaTargetArgsBase"/> because that base marks
/// <c>package-name</c> as required.
/// </remarks>
public sealed record GetEntitySchemaColumnPropertiesArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Optional package. Omit for merged runtime discovery; supply for authoritative package-layer metadata.")]
	string? PackageName = null,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Entity schema name")]
	[property: Required]
	string SchemaName = "",

	[property: JsonPropertyName("column-name")]
	[property: Description("Column name")]
	[property: Required]
	string ColumnName = ""
);

/// <summary>
/// Arguments for the <c>modify-entity-schema-column</c> MCP tool.
/// </summary>
public sealed record ModifyEntitySchemaColumnArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name on the Creatio environment")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Entity schema name")]
	[property: Required]
	string SchemaName,

	string Action,
	// Nullable-with-default for the same reason as UpdateEntitySchemaOperationArgs.ColumnName: this derived
	// record is the one STJ binds, so its own parameter nullability is what puts `column-name` into the
	// emitted schema's `required` array (PR #984 review).
	string? ColumnName = null,
	string? NewName = null,
	string? Type = null,
	Dictionary<string, string>? TitleLocalizations = null,
	Dictionary<string, string>? DescriptionLocalizations = null,
	string? ReferenceSchemaName = null,
	bool? IsRequired = null,
	bool? Indexed = null,
	bool? Cloneable = null,
	bool? TrackChanges = null,
	string? DefaultValue = null,
	string? DefaultValueSource = null,
	bool? MultilineText = null,
	bool? LocalizableText = null,
	bool? AccentInsensitive = null,
	bool? Masked = null,
	bool? FormatValidated = null,
	bool? UseSeconds = null,
	bool? SimpleLookup = null,
	bool? Cascade = null,
	bool? DoNotControlIntegrity = null
) : ColumnModificationArgsBase(Action, ColumnName, NewName, Type, TitleLocalizations, DescriptionLocalizations,
	ReferenceSchemaName, IsRequired, Indexed, Cloneable, TrackChanges, DefaultValue,
	DefaultValueSource, MultilineText, LocalizableText, AccentInsensitive, Masked,
	FormatValidated, UseSeconds, SimpleLookup, Cascade, DoNotControlIntegrity);


/// <summary>
/// Arguments for the <c>find-entity-schema</c> MCP tool.
/// </summary>
public sealed record FindEntitySchemaArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("schema-name")]
	[property: Description("Exact entity schema name to find (use instead of search-pattern or uid)")]
	string? SchemaName = null,

	[property: JsonPropertyName("search-pattern")]
	[property: Description("Case-insensitive substring to search in entity schema names (use instead of schema-name or uid)")]
	string? SearchPattern = null,

	[property: JsonPropertyName("uid")]
	[property: Description("Entity schema UId (Guid) for exact lookup (use instead of schema-name or search-pattern)")]
	string? Uid = null
);
