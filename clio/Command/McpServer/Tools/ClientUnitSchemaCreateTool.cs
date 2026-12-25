using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

[McpServerToolType]
public sealed class ClientUnitSchemaCreateTool(
	ClientUnitSchemaCreateCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<ClientUnitSchemaCreateOptions>(command, logger, commandResolver) {

	internal const string ToolName = "create-client-unit-schema";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Create a new JavaScript (ClientUnit) schema. Use this for utility/helper JS modules — not Freedom UI pages (use create-page for those). The name is refused when any schema in any package, layer or manager type already has it; the error names that schema's manager type, package and UId. Returns the new module's `schemaUId`, `packageUId` and `checksum`, the checksum read back by UId after the save. If the read-back or the post-save name check fails, `success` is false and `schemaUId` still names the created module; nothing is deleted. The `checksum` is read in a separate request, so it can already belong to another editor's change. Before the first guarded write, read the module with get-client-unit-schema, base the edit on that body, and pass that read's `schemaUId` and `checksum` to update-client-unit-schema as target-schema-uid and checksum. Prefer `environment-name`; keep direct connection args only for bootstrap flows.")]
	public ClientUnitSchemaCreateResponse CreateClientUnitSchema(
		[Description("Parameters: schema-name, package-name (required); caption, description (optional); environment-name preferred; uri/login/password emergency fallback only.")]
		[Required] ClientUnitSchemaCreateArgs args) {
		ClientUnitSchemaCreateOptions options = new() {
			SchemaName = args.SchemaName,
			PackageName = args.PackageName,
			Caption = args.Caption,
			Description = args.Description,
			Environment = args.EnvironmentName,
			Uri = args.Uri,
			Login = args.Login,
			Password = args.Password
		};
		return ExecuteWithCleanLog(options, () => {
			ClientUnitSchemaCreateCommand resolvedCommand;
			try {
				resolvedCommand = ResolveCommand<ClientUnitSchemaCreateCommand>(options);
			} catch (Exception ex) {
				return new ClientUnitSchemaCreateResponse { Success = false, Error = SensitiveErrorTextRedactor.Redact(ex.Message) };
			}
			resolvedCommand.TryCreate(options, out ClientUnitSchemaCreateResponse response);
			return response;
		});
	}
}

public sealed record ClientUnitSchemaCreateArgs(
	[property: JsonPropertyName("schema-name")]
	[property: Description("New JavaScript schema name, e.g. 'UsrMyHelper'. Must start with a letter; letters, digits and underscores only.")]
	[property: Required]
	string SchemaName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Target package name that will own the new schema.")]
	[property: Required]
	string PackageName
) : SchemaCreateBaseArgs;
