using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Acornima.Ast;
using Clio.Command.Filters;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
public sealed class PageValidateTool(
	IMobileComponentInfoCatalog mobileComponentCatalog,
	IComponentInfoCatalog webComponentCatalog,
	IFileSystem fileSystem,
	IPageDataSourceReferenceValidator dataSourceValidator,
	IDocumentedRequestCatalog documentedRequests,
	IHttpContextAccessor? httpContextAccessor = null) {

	internal const string ToolName = "validate-page";
	internal const int MaxBodyFileBytes = 4 * 1024 * 1024;
	private const string MissingBodyMessage = "Either 'body' or 'body-file' must provide page body content.";
	private const string MissingBodyFileMessage = "body-file was not found.";
	private const string EmptyBodyFileMessage = "body-file is empty.";
	private const string UnreadableBodyFileMessage = "body-file could not be read.";
	private const string NonLocalBodyFileMessage = "body-file must be an absolute local path.";
	private const string HttpBodyFileMessage = "body-file is supported only by the local stdio MCP transport.";

	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false,
		Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Validates a Freedom UI page body without saving. " + PageBodyAstLinter.DesignerSafetySummary + "Checks insert/move propertyName slots, web parent references (known-containers), markers, JS syntax, field/column bindings, handlers, converters, and validators; mobile disallowed constructs, diff application, `type` placement, Scaffold slot merges, action-button placement, and metric-widget config. Never rejects a data-source binding: one the body leaves undeclared only warns; update-page and sync-pages check it. Accepts inline body or local-stdio get-page files.bodyFile via body-file; inline wins. Run before update-page. See get-guidance page-schema-converters, page-schema-handlers, page-schema-validators, or mobile-page-modification.")]
	public async Task<PageValidateResponse> ValidatePage(
		[Description("Parameters: body or body-file; optional resources and version")]
		[Required] PageValidateArgs args,
		CancellationToken cancellationToken = default) {
		(string resolvedBody, PageValidateResponse? inputFailure) =
			await ResolveBodyAsync(args, cancellationToken).ConfigureAwait(false);
		if (inputFailure is not null) {
			return inputFailure;
		}
		string body = resolvedBody;
		if (PageSchemaTypeExtensions.FromBody(body) == PageSchemaType.Mobile) {
			return await ValidateMobileAsync(body, args, cancellationToken).ConfigureAwait(false);
		}
		// The documented requests of the target version feed `undocumented-platform-api`; without them the rule is
		// skipped, never guessed. Only the cached registry is read, so this advisory rule never makes the call wait
		// on the network before the syntax diagnostics.
		DocumentedRequestList documented =
			await documentedRequests.LoadCachedAsync(args.Version, cancellationToken).ConfigureAwait(false);
		PageLintOptions lintOptions = new() {DocumentedRequests = documented.Names};
		// A rule that could not run is said so, as lint-page does: a silent skip reads like a clean result.
		IReadOnlyList<LintPageSkippedRule>? skipped = documented.Names is null
			? [new LintPageSkippedRule(PageBodyAstLinter.RuleUndocumentedPlatformApi, documented.SkipReason)]
			: null;
		if (TryValidateClientModule(body, lintOptions, out PageValidateResponse? moduleResponse)) {
			return new PageValidateResponse {Valid = moduleResponse.Valid, Validation = moduleResponse.Validation, Skipped = skipped};
		}
		PageSyncValidationResult result = Validate(body, args.Resources, lintOptions);
		// Registry-driven chart-widget validation needs the (async, version-scoped) component catalog,
		// so it runs here rather than in the static content-validation pipeline. Fail-open inside.
		SchemaValidationResult chartResult =
			await ChartWidgetValidation.ValidateAsync(body, webComponentCatalog, args.Version, cancellationToken).ConfigureAwait(false);
		if (!chartResult.IsValid) {
			result = FoldInContentErrors(result, chartResult);
		}
		IReadOnlyList<string> filterShapeErrors = EsqFilterShapeError.ToMessages((WidgetFilterLocator.Locate(body) ?? [])
			.SelectMany(filter => EsqFilterReader.Read(filter.Group, filter.Path).ShapeErrors));
		if (filterShapeErrors.Count > 0) {
			result = FoldInContentErrors(result, new SchemaValidationResult { IsValid = false, Errors = [.. filterShapeErrors] });
		}
		// Same offline run-process structural gate on the web body — validate-page mirrors update-page (ENG-95822).
		SchemaValidationResult runProcessResult =
			SchemaValidationService.ValidateRunProcessButtonStructure(body);
		if (!runProcessResult.IsValid) {
			result = FoldInContentErrors(result, runProcessResult);
		}
		// GH-1752: the mandatory placement-slot rule of the save path (PageUpdateCommand).
		SchemaValidationResult slotResult = PagePlacementSlotValidation.Validate(body);
		if (!slotResult.IsValid) {
			result = FoldInContentErrors(result, slotResult);
		}
		// No environment here, so no inherited base: the check cannot reject, it only warns about bindings the body
		// does not declare itself.
		SchemaValidationResult dataSourceResult = dataSourceValidator.Validate(body, resolveTemplateModelConfig: null);
		if (dataSourceResult.Warnings.Count > 0) {
			result = new PageSyncValidationResult {
				MarkersOk = result.MarkersOk, JsSyntaxOk = result.JsSyntaxOk, ContentOk = result.ContentOk,
				Errors = result.Errors, Warnings = (result.Warnings ?? []).Concat(dataSourceResult.Warnings).ToList()
			};
		}
		if (result.JsSyntaxOk && result.MarkersOk && result.ContentOk) {
			SchemaValidationResult parents = PageParentNameValidation.Validate(body, args.KnownContainers);
			if (!parents.IsValid) result = FoldInContentErrors(result, parents);
			if (parents.Warnings.Count > 0) result = new PageSyncValidationResult {
				MarkersOk = result.MarkersOk, JsSyntaxOk = result.JsSyntaxOk, ContentOk = result.ContentOk,
				Errors = result.Errors, Warnings = (result.Warnings ?? []).Concat(parents.Warnings).ToList()
			};
		}
		return new PageValidateResponse {
			Valid = result.MarkersOk && result.JsSyntaxOk && result.ContentOk,
			Validation = result,
			Skipped = skipped
		};
	}

	// Mobile path: MobilePageValidation.RunAsync applies the diff sections through the faithful client-engine
	// clones (JsonDiffApplier / JsonPathDiffApplier) and returns any differ exception (e.g. a not-a-container
	// insert) to the caller for analysis — no heuristic body normalization.
	private async Task<PageValidateResponse> ValidateMobileAsync(
		string body, PageValidateArgs args, CancellationToken cancellationToken) {
		SchemaValidationService.TryParseResources(args.Resources, out Dictionary<string, string>? mobileResources, out _);
		// No base: validate-page has no schema/environment identity, so the apply-oracle seeds its own base.
		PageSyncValidationResult mobileResult = await MobilePageValidation.RunAsync(
			body, new MobileValidationCatalogs(mobileComponentCatalog, webComponentCatalog, args.Version),
			dataSourceValidator, mobileResources, cancellationToken: cancellationToken).ConfigureAwait(false);
		// Run-process button structure is a purely offline check (no environment), and validate-page is the
		// pre-flight the agent runs before update-page — so it must reach the same structural gate update-page
		// applies, otherwise a green validate-page misreads as "the button is wired" (ENG-95822). The mobile
		// apply-oracle does not cover it, so fold it in here for the mobile body too.
		SchemaValidationResult mobileRunProcessResult =
			SchemaValidationService.ValidateRunProcessButtonStructure(body);
		if (!mobileRunProcessResult.IsValid) {
			mobileResult = FoldInContentErrors(mobileResult, mobileRunProcessResult);
		}
		// GH-1752: the mandatory placement-slot rule of the save path (PageUpdateCommand). The mobile
		// apply-oracle cannot see it: against its empty base a move of a template element moves nothing.
		SchemaValidationResult mobileSlotResult = PagePlacementSlotValidation.Validate(body);
		if (!mobileSlotResult.IsValid) {
			mobileResult = FoldInContentErrors(mobileResult, mobileSlotResult);
		}
		return new PageValidateResponse {
			Valid = mobileResult.ContentOk,
			Validation = mobileResult
		};
	}

	private async Task<(string Body, PageValidateResponse? Failure)> ResolveBodyAsync(
		PageValidateArgs args,
		CancellationToken cancellationToken) {
		if (!string.IsNullOrWhiteSpace(args.Body)) {
			return (args.Body, null);
		}
		if (string.IsNullOrWhiteSpace(args.BodyFile)) {
			return (string.Empty, InvalidBodySource(MissingBodyMessage));
		}
		if (httpContextAccessor?.HttpContext is not null) {
			return (string.Empty, InvalidBodySource(HttpBodyFileMessage));
		}
		if (!IsAbsoluteLocalPath(args.BodyFile)) {
			return (string.Empty, InvalidBodySource(NonLocalBodyFileMessage));
		}
		return await ReadBodyFileAsync(args.BodyFile, cancellationToken).ConfigureAwait(false);
	}

	private async Task<(string Body, PageValidateResponse? Failure)> ReadBodyFileAsync(
		string bodyFilePath,
		CancellationToken cancellationToken) {
		try {
			string bodyFile = fileSystem.Path.GetFullPath(bodyFilePath);
			FileAttributes bodyFileAttributes = fileSystem.File.GetAttributes(bodyFile);
			if ((bodyFileAttributes & (FileAttributes.Directory | FileAttributes.Device)) != 0) {
				return (string.Empty, InvalidBodySource(UnreadableBodyFileMessage));
			}
			// This preflight is only a fast guard against directories and special zero-length files
			// such as Unix FIFOs, whose synchronous open can block. The opened handle below remains
			// authoritative for the size bound because the path may change between these operations.
			IFileInfo fileInfo = fileSystem.FileInfo.New(bodyFile);
			if (fileInfo.LinkTarget is not null) {
				return (string.Empty, InvalidBodySource(UnreadableBodyFileMessage));
			}
			if (!fileInfo.Exists) {
				return (string.Empty, InvalidBodySource(MissingBodyFileMessage));
			}
			if (fileInfo.Length == 0) {
				return (string.Empty, InvalidBodySource(EmptyBodyFileMessage));
			}
			if (fileInfo.Length > MaxBodyFileBytes) {
				return (string.Empty, InvalidBodySource(
					$"body-file exceeds the {MaxBodyFileBytes}-byte limit."));
			}
			await using FileSystemStream stream = fileSystem.File.Open(
				bodyFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			long bodyFileLength = stream.Length;
			if (bodyFileLength == 0) {
				return (string.Empty, InvalidBodySource(EmptyBodyFileMessage));
			}
			if (bodyFileLength > MaxBodyFileBytes) {
				return (string.Empty, InvalidBodySource(
					$"body-file exceeds the {MaxBodyFileBytes}-byte limit."));
			}
			byte[] bytes = new byte[checked((int)bodyFileLength)];
			await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
			using var memory = new MemoryStream(bytes, writable: false);
			using var reader = new StreamReader(memory, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
			string body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
			return string.IsNullOrWhiteSpace(body)
				? (string.Empty, InvalidBodySource(EmptyBodyFileMessage))
				: (body, null);
		} catch (FileNotFoundException) {
			return (string.Empty, InvalidBodySource(MissingBodyFileMessage));
		} catch (DirectoryNotFoundException) {
			return (string.Empty, InvalidBodySource(MissingBodyFileMessage));
		} catch (Exception exception) when (exception is IOException
				or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
			return (string.Empty, InvalidBodySource(UnreadableBodyFileMessage));
		}
	}

	private bool IsAbsoluteLocalPath(string bodyFile) =>
		fileSystem.Path.IsPathFullyQualified(bodyFile)
		&& !bodyFile.StartsWith(@"\\", StringComparison.Ordinal)
		&& !bodyFile.StartsWith("//", StringComparison.Ordinal);

	private static PageValidateResponse InvalidBodySource(string error) => new() {
		Valid = false,
		Validation = new PageSyncValidationResult {
			MarkersOk = false,
			JsSyntaxOk = false,
			ContentOk = false,
			Errors = [error]
		}
	};

	// The first warning of a client-module result, so a caller can tell it from a page result.
	internal const string ClientModuleNote =
		"client-module: validated as a client module (define() without page-schema markers whose factory returns no "
		+ "page sections); only the code-quality lint applies. Validate each module a page imports on its own.";

	// A client module (`define("Name", [deps], function (...) { ... })` with no page-schema markers) holds the logic a
	// page imports. It gets the code-quality lint and no page rule. A body that does not parse, or a page body that lost
	// its markers (its factory returns page sections), goes down the page path, which reports what is wrong with it.
	private static bool TryValidateClientModule(string body, PageLintOptions lintOptions,
		[NotNullWhen(true)] out PageValidateResponse? response) {
		response = null;
		if (!PageBodyAstLinter.TryLintClientModuleBody(body, lintOptions, out IReadOnlyList<PageBodyLintFinding> findings)) {
			return false;
		}
		response = new PageValidateResponse {
			Valid = true,
			Validation = new PageSyncValidationResult {
				MarkersOk = true,
				JsSyntaxOk = true,
				ContentOk = true,
				Warnings = [ClientModuleNote, ..findings.Select(PageBodyAstLinter.FormatFinding)]
			}
		};
		return true;
	}

	// Folds an extra content-validation result's errors into the envelope and forces ContentOk=false; shared by the
	// async chart-widget and run-process structural checks that run outside the static content-validation pipeline.
	private static PageSyncValidationResult FoldInContentErrors(
		PageSyncValidationResult result, SchemaValidationResult extraResult) {
		List<string> mergedErrors = result.Errors is null ? new List<string>() : new List<string>(result.Errors);
		mergedErrors.AddRange(extraResult.Errors);
		return new PageSyncValidationResult {
			MarkersOk = result.MarkersOk,
			JsSyntaxOk = result.JsSyntaxOk,
			ContentOk = false,
			Errors = mergedErrors.Count > 0 ? mergedErrors : null,
			Warnings = result.Warnings
		};
	}

	private static PageSyncValidationResult Validate(string body, string? resources, PageLintOptions lintOptions) {
		// Run the deterministic syntax parser first — same gate as PageUpdateTool
		// / PageSyncTool so the pre-flight tool catches the production-incident
		// shape (`await X = Y`) instead of letting the regex syntax validator
		// pass it as syntax-OK.
		PageBodySyntaxValidationResult parserResult = PageBodySyntaxValidator.ValidateAndParse(body, out Script parsedAst);
		if (!parserResult.IsValid) {
			string syntaxError = PageBodySyntaxValidator.FormatError(parserResult);
			return new PageSyncValidationResult {
				MarkersOk = false,
				JsSyntaxOk = false,
				ContentOk = false,
				Errors = [syntaxError]
			};
		}
		SchemaValidationResult markerResult = SchemaValidationService.ValidateMarkerIntegrity(body);
		// The legacy brace-counter ValidateJsSyntax is intentionally NOT
		// called here. Reaching this line means Acornima already parsed the
		// body successfully (PageBodySyntaxValidator above), so JS syntax is
		// guaranteed valid — the brace-counter would be a dead check.
		// JsSyntaxOk is reported as true in BuildResult below.
		SchemaValidationResult contentResult = markerResult.IsValid
			? SchemaValidationService.ValidateMarkerContent(body)
			: new SchemaValidationResult { IsValid = true };
		Dictionary<string, string>? explicitResources = TryParseExplicitResources(resources, contentResult);
		ContentValidationResults content = RunContentValidations(body, contentResult, explicitResources);
		PageSyncValidationResult result = BuildResult(markerResult, contentResult, content);
		// Fold AST lint findings into the validation envelope — same source of
		// truth the write-path tools use. Error-severity findings demote
		// ContentOk to false and join the Errors[] list; Warning-severity
		// findings join the Warnings[] list.
		return FoldInLintFindings(result, parsedAst, lintOptions);
	}

	private static PageSyncValidationResult FoldInLintFindings(PageSyncValidationResult result, Script parsedAst,
		PageLintOptions lintOptions) {
		if (parsedAst is null) {
			return result;
		}
		IReadOnlyList<PageBodyLintFinding> findings = PageBodyAstLinter.Lint(parsedAst, lintOptions);
		if (findings.Count == 0) {
			return result;
		}
		IReadOnlyList<PageBodyLintFinding> errors = findings.Where(f => f.Severity == LintSeverity.Error).ToArray();
		IReadOnlyList<PageBodyLintFinding> warnings = findings.Where(f => f.Severity == LintSeverity.Warning).ToArray();
		List<string> mergedErrors = result.Errors is null ? new List<string>() : new List<string>(result.Errors);
		List<string> mergedWarnings = result.Warnings is null ? new List<string>() : new List<string>(result.Warnings);
		if (errors.Count > 0) {
			mergedErrors.Add(PageBodyAstLinter.FormatErrors(errors));
		}
		if (warnings.Count > 0) {
			mergedWarnings.AddRange(warnings.Select(PageBodyAstLinter.FormatFinding));
		}
		return new PageSyncValidationResult {
			MarkersOk = result.MarkersOk,
			JsSyntaxOk = result.JsSyntaxOk,
			ContentOk = result.ContentOk && errors.Count == 0,
			Errors = mergedErrors.Count > 0 ? mergedErrors : null,
			Warnings = mergedWarnings.Count > 0 ? mergedWarnings : null
		};
	}

	private static ContentValidationResults RunContentValidations(
		string body,
		SchemaValidationResult contentResult,
		Dictionary<string, string>? explicitResources) =>
		new(
			Field: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateStandardFieldBindings(body, explicitResources)),
			InsertSelfConsistency: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateInsertedFieldSelfConsistency(body, explicitResources)),
			WidgetCaption: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateInsertedWidgetCaptionResourcesGrouped(body, explicitResources)),
			LocalizableText: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateLocalizableTextLiterals(body)),
			Binding: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateColumnBindings(body)),
			ConverterDecl: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateConverterDeclarations(body)),
			ConverterFunctionShape: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateConverterFunctionShape(body)),
			HandlerStructure: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateHandlerStructure(body)),
			ValidatorDecl: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateValidatorDeclarations(body)),
			ValidatorFactoryShape: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateCustomValidatorFactoryShape(body)),
			SchemaDeps: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateSchemaDepsCompleteness(body)),
			ContextAwait: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateContextAccessAwait(body)),
			GridSelection: RunContentValidation(contentResult,
				() => SchemaValidationService.ValidateGridSelectionWriteBack(body)));

	private static PageSyncValidationResult BuildResult(
		SchemaValidationResult markerResult,
		SchemaValidationResult contentResult,
		ContentValidationResults content) {
		List<string> errors = CollectErrors(
			markerResult, contentResult,
			content.Field, content.InsertSelfConsistency, content.LocalizableText,
			content.ConverterDecl, content.ConverterFunctionShape,
			content.HandlerStructure, content.ValidatorDecl, content.ValidatorFactoryShape);
		var warnings = new List<string>();
		warnings.AddRange(content.Field.Warnings);
		if (!content.Binding.IsValid) {
			warnings.AddRange(content.Binding.Errors);
		}
		// Widget-caption resolvability is a body-only PRE-FLIGHT heuristic here (validate-page has no schema
		// context, so it cannot see keys a prior save already registered). Surface it as a warning; the
		// authoritative hard gate runs on the save path (PageUpdateCommand) against the final merged set.
		// It arrives as ONE warning that states the rule once and lists every unresolved binding.
		if (!content.WidgetCaption.IsValid) {
			warnings.AddRange(content.WidgetCaption.Errors);
		}
		warnings.AddRange(content.SchemaDeps.Warnings);
		warnings.AddRange(content.ContextAwait.Warnings);
		warnings.AddRange(content.GridSelection.Warnings);
		bool contentOk = contentResult.IsValid && content.Field.IsValid && content.InsertSelfConsistency.IsValid &&
			content.LocalizableText.IsValid &&
			content.ConverterDecl.IsValid &&
			content.ConverterFunctionShape.IsValid && content.HandlerStructure.IsValid &&
			content.ValidatorDecl.IsValid && content.ValidatorFactoryShape.IsValid;
		return new PageSyncValidationResult {
			MarkersOk = markerResult.IsValid,
			// Acornima already parsed the body successfully upstream, so JS
			// syntax is true unconditionally on this path. The dead
			// brace-counter ValidateJsSyntax call was removed.
			JsSyntaxOk = true,
			ContentOk = contentOk,
			Errors = errors.Count > 0 ? errors : null,
			Warnings = warnings.Count > 0 ? warnings : null
		};
	}

	private static Dictionary<string, string>? TryParseExplicitResources(
		string? resources, SchemaValidationResult contentResult) {
		if (!contentResult.IsValid) {
			return null;
		}
		if (SchemaValidationService.TryParseResources(resources, out Dictionary<string, string>? explicitResources, out _)) {
			return explicitResources;
		}
		contentResult.IsValid = false;
		contentResult.Errors.Add("resources must be a valid JSON object string");
		return null;
	}

	private static List<string> CollectErrors(params SchemaValidationResult[] results) {
		var errors = new List<string>();
		foreach (SchemaValidationResult result in results) {
			if (!result.IsValid) {
				errors.AddRange(result.Errors);
			}
		}
		return errors;
	}

	private static SchemaValidationResult RunContentValidation(
		SchemaValidationResult contentResult,
		Func<SchemaValidationResult> validation) =>
		contentResult.IsValid ? validation() : new SchemaValidationResult { IsValid = true };

	private sealed record ContentValidationResults(
		SchemaValidationResult Field,
		SchemaValidationResult InsertSelfConsistency,
		SchemaValidationResult WidgetCaption,
		SchemaValidationResult LocalizableText,
		SchemaValidationResult Binding,
		SchemaValidationResult ConverterDecl,
		SchemaValidationResult ConverterFunctionShape,
		SchemaValidationResult HandlerStructure,
		SchemaValidationResult ValidatorDecl,
		SchemaValidationResult ValidatorFactoryShape,
		SchemaValidationResult SchemaDeps,
		SchemaValidationResult ContextAwait,
		SchemaValidationResult GridSelection);
}

/// <summary>
/// Inputs for client-side Freedom UI page validation.
/// </summary>
public sealed record PageValidateArgs(
	[property: JsonPropertyName("body")]
	[property: Description("Inline page body; takes precedence over body-file.")]
	string? Body = null,

	[property: JsonPropertyName("resources")]
	[property: Description(McpToolDescriptions.PageResources)]
	string? Resources = null,

	[property: JsonPropertyName("version")]
	[property: Description("Target platform version for chart and mobile validation; prefer resolvedTargetVersion from get-component-info. Omitted or unavailable versions use the latest catalog.")]
	string? Version = null,

	[property: JsonPropertyName("body-file")]
	[property: Description("Absolute local stdio path, normally get-page files.bodyFile.")]
	string? BodyFile = null,
	[property: JsonPropertyName("known-containers")]
	[property: Description("Inherited element names from the page bundle. Omitted: unresolved parents warn because template context is unknown. Supplied (including []): unresolved parents fail.")]
	IReadOnlyList<string>? KnownContainers = null
);

public sealed class PageValidateResponse {

	[JsonPropertyName("valid")]
	public bool Valid { get; init; }

	[JsonPropertyName("validation")]
	public PageSyncValidationResult Validation { get; init; }

	/// <summary>
	/// The lint rules that did not run on this body, and why: <c>undocumented-platform-api</c> when the request
	/// registry of the version is not in the local cache or the request guide is missing. Omitted when every rule ran.
	/// </summary>
	[JsonPropertyName("skipped")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<LintPageSkippedRule>? Skipped { get; init; }
}
