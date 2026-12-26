using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Command;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
public sealed class SchemaUpdateTool(
	SourceCodeSchemaUpdateCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<SourceCodeSchemaUpdateOptions>(command, logger, commandResolver) {

	internal const string ToolName = "update-schema";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(
		"Updates the C# code of a schema or a user task. The name is a source-code schema, or a process user task (a name that no " +
		"source-code schema has is looked up among user tasks); `schemaKind` in the answer says which. It saves through the schema designer service and does not compile. " +
		"For a user task: it is server code, so ask the user before changing it; the body must be `partial class " +
		"<task name>` in namespace Terrasoft.Core.Process.Configuration that overrides InternalExecute (not when the task keeps that method in the schema `<task name>Partial`), else the call is refused, dry-run included " +
		"(a partial task without that schema gets a warning); " +
		"`note` then names the compile call the task needs before it runs. " +
		"Provide the body inline via `body` or, for large bodies, as an absolute file path via `body-file`. " +
		"The body is linted before the save, dry-run included (csharp-netframework-api, csharp-schema-prefix against the " +
		"environment's SchemaNamePrefix, csharp-in-process-counter); findings come back in `warnings` and never fail the save. " +
		"Prefer `environment-name`; keep direct connection args only for bootstrap or emergency fallback flows.")]
	public SourceCodeSchemaUpdateResponse UpdateSchema(
		[Description("Parameters: schema-name (required); one of body or body-file (required); dry-run (optional); environment-name preferred; uri/login/password emergency fallback only.")]
		[Required]
		SchemaUpdateArgs args) {
		SourceCodeSchemaUpdateOptions options = new() {
			SchemaName = args.SchemaName,
			Body = args.Body,
			BodyFile = args.BodyFile,
			DryRun = args.DryRun ?? false,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};
		return ExecuteWithCleanLog(options, () => {
			SourceCodeSchemaUpdateCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<SourceCodeSchemaUpdateCommand>(options);
			}
			catch (Exception ex) {
				return new SourceCodeSchemaUpdateResponse { Success = false, Error = SensitiveErrorTextRedactor.Redact(ex.Message) };
			}
			resolvedCommand.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);
			return response;
		});
	}
}

public sealed record SchemaUpdateArgs(
	[property: JsonPropertyName("schema-name")]
	[property: Description("Name of the C# source-code schema or process user task, e.g. 'UsrMyHelper'")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("body")]
	[property: Description("Full C# body to save as the schema body. Optional when body-file is provided.")]
	string? Body = null,

	[property: JsonPropertyName("body-file")]
	[property: Description("Absolute path to a file whose contents are used as the new schema body. Recommended for large bodies (over a few KB). Takes precedence over body when both are provided.")]
	string? BodyFile = null,

	[property: JsonPropertyName("dry-run")]
	[property: Description("If true, validate and resolve the schema without saving. Default: false")]
	bool? DryRun = null
) : ConnectionArgsBase;
