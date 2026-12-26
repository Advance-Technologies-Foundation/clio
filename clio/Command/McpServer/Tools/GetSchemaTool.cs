using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
public sealed class GetSchemaTool(
	GetSourceCodeSchemaCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<GetSourceCodeSchemaOptions>(command, logger, commandResolver) {

	internal const string ToolName = "get-schema";

	// ReadOnly=false: with output-file set the tool writes the schema body to disk (a side effect), so it must
	// not advertise readOnlyHint=true. Destructive stays false — the write is confined to a trusted workspace
	// anchor or the OS temp directory (OutputPathConfinement, symlinks resolved), rejected before any write
	// otherwise. ReadOnly is not consumed by ClioRing (it parses only {Resident, Destructive}), so this flip
	// changes no Ring-consumed contract.
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
	// SharedFileResource stays None: the optional output-file write is caller-chosen and confined, and no other
	// tool reads it back, so there is no shared artifact two processes would read-modify-write.
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Reads the C# code of a schema or a user task. Returns the body and metadata of a source-code schema or of a process user task from a remote Creatio environment. " +
		"A name that no source-code schema has is looked up among user tasks; `schemaKind` says which of the two it is. " +
		"Use before update-schema to inspect current content. " +
		"`caption` is in the connected user's profile culture, else en-US, else the first culture returned. " +
		"Prefer `environment-name`; keep direct connection args only for bootstrap or emergency fallback flows.")]
	public GetSourceCodeSchemaResponse GetSchema(
		[Description("Parameters: schema-name (required); output-file (optional); environment-name preferred; uri/login/password emergency fallback only.")]
		[Required]
		GetSchemaArgs args) {
		GetSourceCodeSchemaOptions options = new() {
			SchemaName = args.SchemaName,
			OutputFile = args.OutputFile,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};
		return ExecuteWithCleanLog(options, () => {
			GetSourceCodeSchemaCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<GetSourceCodeSchemaCommand>(options);
			}
			catch (Exception ex) {
				return new GetSourceCodeSchemaResponse { Success = false, Error = SensitiveErrorTextRedactor.Redact(ex.Message) };
			}
			resolvedCommand.TryGetSchema(options, out GetSourceCodeSchemaResponse response);
			return response;
		});
	}
}

public sealed record GetSchemaArgs(
	[property: JsonPropertyName("schema-name")]
	[property: Description("Name of the C# source-code schema or process user task, e.g. 'UsrMyHelper'")]
	[property: Required]
	string SchemaName
) : SchemaGetBaseArgs;
