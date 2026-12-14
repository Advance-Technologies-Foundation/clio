using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
public sealed class PageGetTool(
	PageGetCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IPageFileWriter pageFileWriter)
	: BaseTool<PageGetOptions>(command, logger, commandResolver) {

	internal const string ToolName = "get-page";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
	// SharedFileResource: the .clio-pages/{schema}/meta.json baseline this tool writes is the same file
	// update-page and sync-pages read-modify-write, so once the call runs outside the host two processes can
	// race it (inventory §5.3).
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.ClioPages)]
	// The tools/list payload is byte-budgeted (McpProfileGatingTests, 32768 B cap), so this
	// description stays terse while still carrying the agent-facing consequences
	// ToolContractGetToolTests pins here; the full contract lives in ToolContractCatalog.BuildPageGet.
	[Description(
		"Get a Freedom UI page: writes body.js (editable body), bundle.json, meta.json to .clio-pages/{schema-name}/, returns paths. " +
		"REPLACES that directory every call (recursive delete; Destructive=false): in-place edits are lost; use update-page/sync-pages. " +
		"Paths: MCP SERVER host. " +
		"output-directory anchors it at your project root. " +
		"page.packageChoice.required: ask which package to write to. " +
		"BEFORE editing, call get-guidance `page-modification` (`mobile-page-modification` for schema-type mobile); follow its pre-edit checklist.")]
	public PageGetResponse GetPage(
		[Description("schema-name (required); environment-name preferred; uri/login/password fallback only.")]
		[Required] PageGetArgs args) {
		// The page files go to .clio-pages/{schema-name}; a name that is not a plain name is refused before
		// Creatio is asked. PageFileWriter keeps its own, stricter check for the write itself.
		if (PageBaselineStore.DescribeSchemaNameRefusal(args.SchemaName) is { } schemaNameRefusal) {
			return new PageGetResponse { Success = false, Error = schemaNameRefusal };
		}
		PageGetOptions options = new() {
			SchemaName = args.SchemaName,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password,
			SchemaUId = args.SchemaUId,
			PackageName = args.PackageName
		};
		return ExecuteWithCleanLog(options, () => {
			PageGetCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<PageGetCommand>(options);
			} catch (Exception ex) {
				return new PageGetResponse { Success = false, Error = SensitiveErrorTextRedactor.Redact(ex.Message) };
			}
			resolvedCommand.TryGetPage(options, out PageGetResponse response);
			if (!response.Success) {
				return response;
			}
			if (options.IsExactLayerRead) {
				// ENG-109662: the layer's own body travels inline. Writing it to .clio-pages/{schema-name}/ would
				// replace the name-keyed baseline that update-page and sync-pages compare against with another layer's.
				return new PageGetResponse {
					Success = true,
					Page = response.Page.ForResponse(args.IncludeOperations ?? false),
					Raw = response.Raw,
					Editable = response.Editable,
					Warnings = response.Warnings
				};
			}
			PageGetResponse written = pageFileWriter.WritePageFiles(
				response, args.SchemaName, args.EnvironmentName, args.Uri, args.OutputDirectory);
			if (!written.Success) {
				return written;
			}
			// Compact the MCP envelope: the heavy bundle/raw payloads now live on disk
			// (bundle.json/body.js), so the tool returns metadata + file paths only — mirroring
			// the prior WriteFilesAndCompact behavior.
			return new PageGetResponse {
				Success = true,
				// ENG-103023: the operation list is opt-in. A page's own body routinely names dozens of
				// components, meta.json (files.metaFile) carries them all, and the reply carries the counts.
				Page = written.Page.ForResponse(args.IncludeOperations ?? false),
				Editable = written.Editable,
				Files = written.Files,
				Warnings = written.Warnings
			};
		});
	}
}

/// <summary>
/// Arguments for the <c>get-page</c> MCP tool.
/// </summary>
public sealed record PageGetArgs(
	[property: JsonPropertyName("schema-name")]
	[property: Description("Freedom UI page schema name, e.g. 'UsrMyApp_FormPage'")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("output-directory")]
	[property: Description("Optional. Anchors .clio-pages output (your project root); default: auto-detected workspace root.")]
	string? OutputDirectory = null,

	[property: JsonPropertyName("include-operations")]
	[property: Description("true lists page.ownBodySummary.viewConfigDiffOps; default: viewConfigDiffOpCounts per type. meta.json has all.")]
	bool? IncludeOperations = null,

	[property: JsonPropertyName("schema-uid")]
	[property: Description("One layer (+package-name): raw.body inline, no files.")]
	string? SchemaUId = null,

	[property: JsonPropertyName("package-name")]
	[property: Description("Package of that layer.")]
	string? PackageName = null
) : ConnectionArgsBase;
