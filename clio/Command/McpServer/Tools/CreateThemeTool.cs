using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.Theming;
using Clio.Theming;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that creates a custom Creatio theme on a target environment via the native <c>ThemeService</c>,
/// returning a structured result with the theme id. The CSS is either supplied inline or, in the brand mode,
/// built server-side from the brand colours and fonts in the same call.
/// </summary>
public class CreateThemeTool(
	CreateThemeCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) : BaseTool<CreateThemeOptions>(command, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "create-theme";

	private readonly IToolCommandResolver _commandResolver = commandResolver;

	/// <summary>Stable, caller-facing error-code prefixes carried in the failure message of <c>create-theme</c>.</summary>
	internal static class ErrorCodes {
		internal const string CssSourceConflict = "theme-css-source-conflict";
		internal const string CssSourceMissing = "theme-css-source-missing";
		internal const string BrandPrimaryMissing = "theme-brand-primary-missing";
		internal const string BuildFailed = "theme-build-failed";
	}

	/// <summary>The brand parameters named by the mutual-exclusion failure, in the order the schema advertises them.</summary>
	internal const string BrandParameterNames =
		"primary, secondary, accent, success, error, heading-font, body-font, font-weights";

	/// <summary>The argument roster returned when a caller sends an unrecognised field name.</summary>
	internal const string ValidArgumentNames =
		"Valid: environment-name, css-content, css-class-name, caption, id, package-name, "
		+ BrandParameterNames + ", background-image-id, background-color, keep-icon-background.";

	private static readonly Dictionary<string, string> LegacyAliases =
		new(McpToolArgumentSupport.EnvironmentNameAliases, StringComparer.Ordinal) {
			["cssContent"] = "css-content",
			["css_content"] = "css-content",
			["cssClassName"] = "css-class-name",
			["css_class_name"] = "css-class-name",
			["packageName"] = "package-name",
			["package_name"] = "package-name",
			["headingFont"] = "heading-font",
			["heading_font"] = "heading-font",
			["bodyFont"] = "body-font",
			["body_font"] = "body-font",
			["fontWeights"] = "font-weights",
			["font_weights"] = "font-weights",
			["backgroundImageId"] = "background-image-id",
			["background_image_id"] = "background-image-id",
			["backgroundColor"] = "background-color",
			["background_color"] = "background-color",
			["keepIconBackground"] = "keep-icon-background",
			["keep_icon_background"] = "keep-icon-background"
		};

	/// <summary>Creates the theme on the target environment and returns a structured result carrying the effective theme id.</summary>
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true),
	 Description("Create a custom Creatio theme (background optional) on a registered environment via the native ThemeService. " +
		"Requires Creatio " + ThemeServiceRequirement.MinVersion + " or later on the target environment. " +
		"Returns { success, id, background-image-package?, panel-icon-background?, warnings?, error? } where id is " +
		"the created theme's id, auto-generated when omitted. " +
		"The theme CSS is supplied inline via css-content, OR built server-side from brand colours and fonts " +
		"(primary, secondary, accent, success, error, heading-font, body-font, font-weights) and created " +
		"in one call — provide exactly one of css-content / primary. In brand mode custom font families are " +
		"checked against Google Fonts over the network (a short bounded probe): a family the catalog does not " +
		"publish gets no @import plus a warning, and an unverifiable probe keeps the import plus a warning. " +
		"The inline css-content path stays tenant-only (no Google Fonts probe) — OpenWorld reflects the brand-mode probe only. " +
		"An optional theme background is at most one of background-image-id (an image from upload-image) or " +
		"background-color, and needs Creatio " + ThemeServiceRequirement.BackgroundMinVersion + " or later, checked " +
		"before any write. It turns the environment-wide UsePanelIconBackground feature off for All employees " +
		"unless keep-icon-background is true, and an image joins the shell background gallery before the create. " +
		"The background is bound into the theme's package: an image with its gallery membership, and the " +
		"UsePanelIconBackground off state for an image or a color. " +
		"background-image-package names the package the image was bound into, and panel-icon-background is off or " +
		"kept when a background was set; problems after the create come back in warnings. " +
		"This description is authoritative for create-theme's CSS sources, font-name contract, and error codes; " +
		"get-guidance theming covers the surrounding workflow (apply, default theme, deletion).")]
	public CreateThemeResult CreateTheme(
		[Description("Parameters: environment-name (required), css-content (inline mode) or primary (brand mode) — exactly one of the two, " +
			"css-class-name, caption, id, package-name, secondary, accent, success, error, heading-font, body-font, font-weights, " +
			"background-image-id, background-color, keep-icon-background (all optional).")]
		[Required] CreateThemeArgs args) {
		string? aliasError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, LegacyAliases, ".", ValidArgumentNames);
		if (!string.IsNullOrWhiteSpace(aliasError)) {
			return CreateThemeResult.Failure(aliasError);
		}
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			return CreateThemeResult.Failure("environment-name is required and cannot be empty.");
		}
		bool hasCssContent = !string.IsNullOrWhiteSpace(args.CssContent);
		bool brandMode = !string.IsNullOrWhiteSpace(args.Primary);
		if (hasCssContent && HasAnyBrandParameter(args)) {
			return CreateThemeResult.Failure(
				$"{ErrorCodes.CssSourceConflict}: css-content and the brand parameters ({BrandParameterNames}) " +
				"are mutually exclusive. Provide inline CSS or brand colours, not both.");
		}
		if (!hasCssContent && !brandMode) {
			return CreateThemeResult.Failure(HasAnyBrandParameter(args)
				? $"{ErrorCodes.BrandPrimaryMissing}: primary is required for the brand mode — the other brand parameters " +
					"only refine the palette derived from it or select the build template. Pass primary, or provide css-content instead."
				: $"{ErrorCodes.CssSourceMissing}: provide either css-content (inline CSS) or primary (brand colours; " +
					"clio builds the theme CSS server-side and creates the theme in one call).");
		}
		if (!ThemeBackground.TryParse(args.BackgroundImageId, args.BackgroundColor, allowRemoval: false, out _,
				out string backgroundError)) {
			return CreateThemeResult.Failure(backgroundError);
		}
		CreateThemeOptions options = new() {
			Environment = args.EnvironmentName,
			Caption = args.Caption,
			CssClassName = args.CssClassName,
			CssContent = args.CssContent,
			Id = args.Id,
			PackageName = args.PackageName,
			BackgroundImageId = args.BackgroundImageId,
			BackgroundColor = args.BackgroundColor,
			KeepIconBackground = args.KeepIconBackground ?? false
		};
		return brandMode ? ExecuteBrandMode(options, args) : ExecuteInlineMode(options);
	}

	private CreateThemeResult ExecuteBrandMode(CreateThemeOptions options, CreateThemeArgs args) {
		IReadOnlyList<string> buildWarnings = null;
		bool faultBelongsToBuildPhase = false;
		return ExecuteResolved<CreateThemeCommand, CreateThemeResult>(options,
			(resolvedCommand, gateResolution) => {
				faultBelongsToBuildPhase = true;
				if (!TryBuildBrandCss(args, gateResolution, out string css, out buildWarnings, out string buildError)) {
					return CreateThemeResult.Failure(
						$"{ErrorCodes.BuildFailed}: {SensitiveErrorTextRedactor.Redact(buildError)}", buildWarnings);
				}
				faultBelongsToBuildPhase = false;
				options.CssContent = css;
				return CreateTheme(resolvedCommand, options, buildWarnings);
			},
			error => CreateThemeResult.Failure(
				faultBelongsToBuildPhase ? $"{ErrorCodes.BuildFailed}: {error}" : error, buildWarnings));
	}

	private CreateThemeResult ExecuteInlineMode(CreateThemeOptions options) {
		return ExecuteResolved<CreateThemeCommand, CreateThemeResult>(options,
			resolvedCommand => CreateTheme(resolvedCommand, options, buildWarnings: null),
			error => CreateThemeResult.Failure(error));
	}

	private static CreateThemeResult CreateTheme(CreateThemeCommand command, CreateThemeOptions options,
		IReadOnlyList<string> buildWarnings) {

		if (!command.TryCreateTheme(options, out string createdId, out string errorMessage,
				out ThemeBackgroundOutcome backgroundOutcome)) {
			return CreateThemeResult.Failure(
				string.IsNullOrWhiteSpace(errorMessage)
					? "CreateTheme returned success=false."
					: SensitiveErrorTextRedactor.Redact(errorMessage),
				buildWarnings);
		}
		return CreateThemeResult.Successful(createdId,
			[.. buildWarnings ?? [], .. SensitiveErrorTextRedactor.RedactAll(backgroundOutcome.Warnings)],
			backgroundOutcome);
	}

	private static bool HasAnyBrandParameter(CreateThemeArgs args) {
		return !string.IsNullOrWhiteSpace(args.Primary)
			|| !string.IsNullOrWhiteSpace(args.Secondary)
			|| !string.IsNullOrWhiteSpace(args.Accent)
			|| !string.IsNullOrWhiteSpace(args.Success)
			|| !string.IsNullOrWhiteSpace(args.Error)
			|| !string.IsNullOrWhiteSpace(args.HeadingFont)
			|| !string.IsNullOrWhiteSpace(args.BodyFont)
			|| args.FontWeights is { Length: > 0 };
	}

	private bool TryBuildBrandCss(CreateThemeArgs args, CreatioVersionResolution gateResolution, out string css,
		out IReadOnlyList<string> warnings, out string error) {
		EnvironmentOptions environmentOptions = new() { Environment = args.EnvironmentName };
		string gateVersion = gateResolution?.Version?.ToString();
		EnvironmentSettings resolvedSettings = gateVersion is null
			? _commandResolver.Resolve<EnvironmentSettings>(environmentOptions)
			: null;
		BuildThemeOptions buildOptions = new() {
			Primary = args.Primary,
			Secondary = args.Secondary,
			Accent = args.Accent,
			Success = args.Success,
			Error = args.Error,
			CssClassName = args.CssClassName,
			Caption = args.Caption,
			Id = args.Id,
			HeadingFont = args.HeadingFont,
			BodyFont = args.BodyFont,
			FontWeights = args.FontWeights,
			Version = gateVersion
		};
		BuildThemeCommand buildCommand = _commandResolver.Resolve<BuildThemeCommand>(environmentOptions);
		return buildCommand.TryBuildTheme(buildOptions, resolvedSettings, out css, out _, out warnings, out error);
	}
}

/// <summary>
/// MCP arguments for the <c>create-theme</c> tool.
/// </summary>
public sealed record CreateThemeArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description("Registered clio environment name.")]
	[property: Required]
	string? EnvironmentName = null,

	[property: JsonPropertyName("css-content")]
	[property: Description("Inline theme CSS content (max 1 MiB); must not be empty when supplied. Mutually exclusive with the brand parameters (primary, secondary, accent, success, error, heading-font, body-font, font-weights): provide inline CSS or brand colours, not both.")]
	string? CssContent = null,

	[property: JsonPropertyName("css-class-name")]
	[property: Description("CSS class applied when the theme is active (^[A-Za-z][A-Za-z0-9_-]*$, max 100); derived from caption (lowercased and hyphenated) when omitted — pass caption and omit this to let clio derive it.")]
	string? CssClassName = null,

	[property: JsonPropertyName("caption")]
	[property: Description("Human-readable theme name/caption (max 250); clio derives css-class-name from it (lowercased and hyphenated) when css-class-name is omitted.")]
	string? Caption = null,

	[property: JsonPropertyName("id")]
	[property: Description("Theme id — must be a GUID; an auto-generated UUID is used and returned when omitted.")]
	string? Id = null,

	[property: JsonPropertyName("package-name")]
	[property: Description("Owning package name; the environment's CurrentPackageId system setting is used when omitted.")]
	string? PackageName = null,

	[property: JsonPropertyName("primary")]
	[property: Description("Brand primary colour (#rrggbb, #rgb, rgb(), hsl(), or a named colour); enables the brand mode — clio builds the theme CSS server-side and creates it in one call, so the CSS never enters the agent context. Mutually exclusive with css-content.")]
	string? Primary = null,

	[property: JsonPropertyName("background-image-id")]
	[property: Description("Id of an image uploaded with upload-image, set as the theme background.")]
	string? BackgroundImageId = null,

	[property: JsonPropertyName("background-color")]
	[property: Description("Solid theme background color: #RGB, #RRGGBB or #RRGGBBAA.")]
	string? BackgroundColor = null,

	[property: JsonPropertyName("keep-icon-background")]
	[property: Description("When true, leaves the UsePanelIconBackground feature as is, although the panel's icon background can hide the theme background.")]
	bool? KeepIconBackground = null
) : ThemeBrandArgs {
	/// <summary>Overflow bag for unknown JSON fields; drives the legacy-alias rename hints.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>
/// Structured result of the <c>create-theme</c> MCP tool.
/// </summary>
public sealed record CreateThemeResult {
	/// <summary>Whether the theme was created.</summary>
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>The effective theme id (supplied or auto-generated); omitted on failure.</summary>
	[JsonPropertyName("id")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Id { get; init; }

	/// <summary>The package that now ships the background image; omitted when no image was bound.</summary>
	[JsonPropertyName("background-image-package")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string BackgroundImagePackage { get; init; }

	/// <summary>The UsePanelIconBackground state after a background was set: <c>off</c> or <c>kept</c>; omitted when no background was set or the state is unknown.</summary>
	[JsonPropertyName("panel-icon-background")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string PanelIconBackground { get; init; }

	/// <summary>Non-fatal advisories from the brand-mode CSS build and the background steps; omitted when there are none.</summary>
	[JsonPropertyName("warnings")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string> Warnings { get; init; }

	/// <summary>The failure message; omitted on success.</summary>
	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Error { get; init; }

	/// <summary>Creates a success result carrying the effective theme id, the background outcome, and any non-fatal advisories.</summary>
	public static CreateThemeResult Successful(string id, IReadOnlyList<string> warnings = null,
		ThemeBackgroundOutcome background = null) {
		return new CreateThemeResult {
			Success = true,
			Id = id,
			BackgroundImagePackage = background?.ImagePackage,
			PanelIconBackground = background?.PanelIconBackground,
			Warnings = warnings is { Count: > 0 } ? warnings : null
		};
	}

	/// <summary>
	/// Creates a failure result carrying the diagnostic message and any non-fatal advisories already raised —
	/// a brand-mode build can succeed (emitting advisories) and the subsequent create still fail, and the
	/// advisories are the caller's only signal about the CSS that was built.
	/// </summary>
	public static CreateThemeResult Failure(string error, IReadOnlyList<string> warnings = null) {
		return new CreateThemeResult {
			Success = false,
			Error = string.IsNullOrWhiteSpace(error) ? "unknown" : error,
			Warnings = warnings is { Count: > 0 } ? warnings : null
		};
	}
}
