namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using CommandLine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Options for the <c>update-client-unit-schema</c> command.
/// </summary>
[Verb("update-client-unit-schema",
	Aliases = ["client-unit-schema-update"],
	HelpText = "Update the raw body of any client unit schema (classic 7x or Freedom UI) without Freedom UI bundle/marker validation")]
public class ClientUnitSchemaUpdateOptions : EnvironmentOptions {

	[Option("schema-name", Required = true, HelpText = "Client unit schema name")]
	public string SchemaName { get; set; }

	[Option("body", Required = false, HelpText = "New raw JavaScript body to save. Use body-file for large bodies.")]
	public string Body { get; set; }

	[Option("body-file", Required = false, HelpText = "Absolute path to a file whose contents are used as the new schema body. Takes precedence over --body when both are provided.")]
	public string BodyFile { get; set; }

	[Option("dry-run", Required = false, HelpText = "Validate and resolve the schema without saving")]
	public bool DryRun { get; set; }
}

/// <summary>
/// Saves raw client unit schema bodies (classic 7x mixins, utilities, modules, Freedom UI, etc.)
/// through <c>ClientUnitSchemaDesignerService</c>, bypassing the Freedom UI-specific marker
/// validation, field-binding checks, and bundle merging performed by <see cref="PageUpdateCommand"/>.
/// </summary>
public class ClientUnitSchemaUpdateCommand : Command<ClientUnitSchemaUpdateOptions> {

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly ILogger _logger;
	private readonly EnvironmentSettings _environmentSettings;
	private readonly IPlatformVersionResolverFactory _resolverFactory;
	private readonly IDocumentedRequestCatalog _documentedRequests;

	public ClientUnitSchemaUpdateCommand(
		IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder,
		ILogger logger,
		EnvironmentSettings environmentSettings,
		IPlatformVersionResolverFactory resolverFactory,
		IDocumentedRequestCatalog documentedRequests) {
		_applicationClient = applicationClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_logger = logger;
		_environmentSettings = environmentSettings;
		_resolverFactory = resolverFactory;
		_documentedRequests = documentedRequests;
	}

	public virtual bool TryUpdateSchema(
		ClientUnitSchemaUpdateOptions options,
		out ClientUnitSchemaUpdateResponse response) {
		try {
			if (string.IsNullOrWhiteSpace(options.SchemaName)) {
				response = new ClientUnitSchemaUpdateResponse {
					Success = false,
					Error = "schema-name is required"
				};
				return false;
			}
			if (!string.IsNullOrWhiteSpace(options.BodyFile)) {
				if (!System.IO.File.Exists(options.BodyFile)) {
					response = new ClientUnitSchemaUpdateResponse {
						Success = false,
						Error = $"body-file not found: '{options.BodyFile}'"
					};
					return false;
				}
				options.Body = System.IO.File.ReadAllText(options.BodyFile);
			}
			if (string.IsNullOrWhiteSpace(options.Body)) {
				response = new ClientUnitSchemaUpdateResponse {
					Success = false,
					Error = "body (or body-file) is required and must not be empty"
				};
				return false;
			}
			if (!TryResolveSchemaUId(options.SchemaName, out string schemaUId, out response)) {
				return false;
			}
			if (options.DryRun) {
				response = CreateSuccessResponse(options, dryRun: true);
				return true;
			}
			if (!TryLoadSchemaForSave(options.SchemaName, schemaUId, out JObject schemaToSave, out response)) {
				return false;
			}
			schemaToSave["body"] = options.Body;
			if (!TrySaveSchema(schemaToSave, out response)) {
				return false;
			}
			response = CreateSuccessResponse(options, dryRun: false);
			return true;
		}
		catch (Exception ex) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = ex.Message
			};
			return false;
		}
	}

	public override int Execute(ClientUnitSchemaUpdateOptions options) {
		bool success = TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);
		_logger.WriteInfo(JsonConvert.SerializeObject(response));
		return success ? 0 : 1;
	}

	private bool TryResolveSchemaUId(
		string schemaName,
		out string schemaUId,
		out ClientUnitSchemaUpdateResponse response) {
		// Resolve through the SAME deterministic top-layer resolution get-client-unit-schema uses.
		// A row-order-dependent single-row query here would read the top layer but WRITE a random
		// layer of a multi-package schema, corrupting a base layer with top-layer content.
		(string resolvedUId, string resolveError) = SchemaDesignerHelper.ResolveSchemaUId(
			_applicationClient,
			_serviceUrlBuilder,
			schemaName,
			SchemaDesignerKind.ClientUnit);
		if (resolveError != null) {
			schemaUId = null;
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = resolveError
			};
			return false;
		}
		schemaUId = resolvedUId;
		response = null;
		return true;
	}

	private bool TryLoadSchemaForSave(
		string schemaName,
		string schemaUId,
		out JObject schemaToSave,
		out ClientUnitSchemaUpdateResponse response) {
		// Route through the shared SchemaDesignerHelper.LoadSchema so load failures surface the designer
		// service's own errorInfo.message (permission / locked package / invalid UId) via single-sourced
		// routes and failure detection, instead of a hand-rolled hardcoded URL + generic message.
		(JObject schema, string error) = SchemaDesignerHelper.LoadSchema(
			_applicationClient,
			_serviceUrlBuilder,
			schemaUId,
			SchemaDesignerKind.ClientUnit,
			schemaName);
		if (error != null) {
			schemaToSave = null;
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = error
			};
			return false;
		}
		schemaToSave = schema;
		response = null;
		return true;
	}

	private bool TrySaveSchema(
		JObject schemaToSave,
		out ClientUnitSchemaUpdateResponse response) {
		// Route through the shared SchemaDesignerHelper.SaveSchema for single-sourced save route and error
		// parsing (errorInfo / validationErrors / addonsErrors) — same behavior the local BuildSaveErrorMessage
		// hand-rolled, now via PageSchemaMetadataHelper.ParseSaveErrorMessage.
		string error = SchemaDesignerHelper.SaveSchema(
			_applicationClient,
			_serviceUrlBuilder,
			schemaToSave,
			SchemaDesignerKind.ClientUnit,
			out bool outcomeUnknown);
		if (error == null) {
			response = null;
			return true;
		}
		// An unusable save answer says nothing about whether the schema was written, so the failure carries
		// that instead of reading as an observed rejection.
		response = new ClientUnitSchemaUpdateResponse {
			Success = false,
			Error = outcomeUnknown
				? $"{error} {SchemaDesignerHelper.SaveOutcomeUnknownNote}"
				: error
		};
		return false;
	}

	/// <summary>
	/// The code-quality warnings of a client-module body (<c>define("Name", [deps], function(...) { ... })</c>), formatted
	/// the way a page save returns them, so a module saved through this command is linted like the page that imports
	/// it. Empty when the body is not a client module (or does not parse) or breaks no rule; the lint never blocks the
	/// save.
	/// </summary>
	internal static List<string> ClientModuleLintWarnings(string body, PageLintOptions lintOptions) {
		PageBodyAstLinter.TryLintClientModuleBody(body, lintOptions, out IReadOnlyList<PageBodyLintFinding> findings);
		return findings.Select(PageBodyAstLinter.FormatFinding).ToList();
	}

	// The documented requests of the target environment's version, so undocumented-platform-api warns on save.
	// Fail-soft: a version probe that fails leaves the rule skipped and never fails the save.
	private PageLintOptions LoadLintOptions() {
		try {
			using IOwnedPlatformVersionResolver resolver = _resolverFactory.CreateOwned(_environmentSettings);
			PlatformVersionResolution resolution = resolver.ResolveAsync(CancellationToken.None).GetAwaiter().GetResult();
			return SaveLintOptions.ForTargetAsync(_documentedRequests, resolution?.ResolvedVersion).GetAwaiter().GetResult();
		} catch (Exception) {
			return PageLintOptions.Default;
		}
	}

	// The body is linted only for a response that reports success: a save that fails returns before any lint work.
	private ClientUnitSchemaUpdateResponse CreateSuccessResponse(
		ClientUnitSchemaUpdateOptions options,
		bool dryRun) {
		List<string> warnings = ClientModuleLintWarnings(options.Body, LoadLintOptions());
		return new ClientUnitSchemaUpdateResponse {
			Success = true,
			SchemaName = options.SchemaName,
			BodyLength = options.Body.Length,
			DryRun = dryRun,
			Warnings = warnings.Count > 0 ? warnings : null
		};
	}
}

/// <summary>Response envelope for the <c>update-client-unit-schema</c> command.</summary>
public sealed class ClientUnitSchemaUpdateResponse {

	[JsonProperty("success")]
	[System.Text.Json.Serialization.JsonPropertyName("success")]
	public bool Success { get; set; }

	[JsonProperty("schemaName")]
	[System.Text.Json.Serialization.JsonPropertyName("schemaName")]
	public string SchemaName { get; set; }

	[JsonProperty("bodyLength")]
	[System.Text.Json.Serialization.JsonPropertyName("bodyLength")]
	public int BodyLength { get; set; }

	[JsonProperty("dryRun")]
	[System.Text.Json.Serialization.JsonPropertyName("dryRun")]
	public bool DryRun { get; set; }

	[JsonProperty("error")]
	[System.Text.Json.Serialization.JsonPropertyName("error")]
	public string Error { get; set; }

	/// <summary>
	/// Code-quality warnings of a client-module body (the module lint of <c>validate-page</c>). They never block the
	/// save; omitted when there are none or the body is not a client module.
	/// </summary>
	[JsonProperty("warnings", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("warnings")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public List<string> Warnings { get; set; }
}
