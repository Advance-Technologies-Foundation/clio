using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that updates the raw body of any client unit schema (classic 7x JS modules, mixins,
/// utilities, Freedom UI pages, etc.) via <c>ClientUnitSchemaDesignerService</c>,
/// bypassing Freedom UI-specific marker/bundle validation performed by <see cref="PageUpdateTool"/>.
/// </summary>
[McpServerToolType]
public sealed class ClientUnitSchemaUpdateTool(
	ClientUnitSchemaUpdateCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<ClientUnitSchemaUpdateOptions>(command, logger, commandResolver) {

	internal const string ToolName = "update-client-unit-schema";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Update the raw body of any client unit schema (classic 7x JS mixins/modules/utilities or Freedom UI) " +
		"without Freedom UI bundle/marker validation. Use when the target is not a Freedom UI page schema, e.g. 'NetworkUtilities'. " +
		"A schema name that exists in several packages resolves deterministically to the top (most-derived) layer — " +
		"the same layer get-client-unit-schema reads; pass `target-schema-uid` (or `target-package-uid`) to write one " +
		"specific existing layer instead. " +
		"GUARDED WRITE: pass the `checksum` get-client-unit-schema returned for that layer; when the server checksum " +
		"differs the write is refused with `conflict: true` + `conflictDetails` (the update-page shape) and nothing is " +
		"written — do NOT retry the same body: re-read, re-apply the change, retry with the new checksum. " +
		"`require-checksum: true` also refuses a write with no checksum or a blank server checksum. A guarded save " +
		"returns `schemaUId`, `packageUId`, `newChecksum` (the checksum for the next write) and `conflictCheck` " +
		"(`not-applied` means it was not compared). The check and the save are two calls: a save landing between " +
		"them is still overwritten. " +
		"Provide the body inline via `body` or, for large bodies, as an absolute file path via `body-file`. " +
		"A client-module body is linted like validate-page lints one; findings come back in `warnings` and never block the save. " +
		"Prefer `environment-name`; keep direct connection args only for bootstrap or emergency fallback flows.")]
	public ClientUnitSchemaUpdateResponse UpdateSchema(
		[Description("Parameters: schema-name (required); one of body or body-file (required); checksum, target-schema-uid or target-package-uid, require-checksum, dry-run (optional); environment-name preferred; uri/login/password emergency fallback only.")]
		[Required]
		ClientUnitSchemaUpdateArgs args) {
		ClientUnitSchemaUpdateOptions options = new() {
			SchemaName = args.SchemaName,
			Body = args.Body,
			BodyFile = args.BodyFile,
			DryRun = args.DryRun ?? false,
			ExpectedChecksum = args.Checksum,
			TargetSchemaUId = args.TargetSchemaUId,
			TargetPackageUId = args.TargetPackageUId,
			RequireChecksum = args.RequireChecksum ?? false,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};
		return ExecuteWithCleanLog(options, () => {
			ClientUnitSchemaUpdateCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<ClientUnitSchemaUpdateCommand>(options);
			}
			catch (Exception ex) {
				return new ClientUnitSchemaUpdateResponse { Success = false, Error = SensitiveErrorTextRedactor.Redact(ex.Message) };
			}
			resolvedCommand.TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);
			if (!string.IsNullOrEmpty(response?.Error)) {
				// The command's inner error can carry an HTTP/DataService message with the environment URI or host,
				// so redact before it lands in the MCP transcript (parity with the get-* schema tools).
				response.Error = SensitiveErrorTextRedactor.Redact(response.Error);
			}
			return response;
		});
	}
}

/// <summary>Arguments for the <c>update-client-unit-schema</c> MCP tool.</summary>
public sealed record ClientUnitSchemaUpdateArgs(
	[property: JsonPropertyName("schema-name")]
	[property: Description("Client unit schema name, e.g. 'NetworkUtilities'")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("body")]
	[property: Description("Full raw JavaScript body to save as the schema body. Optional when body-file is provided.")]
	string? Body = null,

	[property: JsonPropertyName("body-file")]
	[property: Description("Absolute path to a file whose contents are used as the new schema body. Recommended for large bodies (over a few KB). Takes precedence over body when both are provided.")]
	string? BodyFile = null,

	[property: JsonPropertyName("dry-run")]
	[property: Description("If true, validate and resolve the schema without saving. Default: false")]
	bool? DryRun = null,

	[property: JsonPropertyName("checksum")]
	[property: Description("Optional. The `checksum` from the get-client-unit-schema read this edit is based on. When the server checksum of the target layer differs, the write is refused with a conflict and nothing is written. Re-sending a conflict response's `actualChecksum` here is NOT a resolution - it discards the external change and needs explicit user confirmation.")]
	string? Checksum = null,

	[property: JsonPropertyName("target-schema-uid")]
	[property: Description("Optional. Exact layer to write: the `schemaUId` from get-client-unit-schema. Bypasses top-layer resolution; must be a layer of `schema-name`. Do not combine with target-package-uid.")]
	string? TargetSchemaUId = null,

	[property: JsonPropertyName("target-package-uid")]
	[property: Description("Optional. UId of the package whose EXISTING layer of `schema-name` is written. Never creates a new layer; refused when the package holds none. Do not combine with target-schema-uid.")]
	string? TargetPackageUId = null,

	[property: JsonPropertyName("require-checksum")]
	[property: Description("Optional. When true, a write without `checksum`, or against a layer whose server checksum is blank, is refused with a conflict instead of saving unchecked. Default: false")]
	bool? RequireChecksum = null
) : ConnectionArgsBase;
