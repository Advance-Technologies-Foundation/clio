using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Prompts;

/// <summary>
/// Prompt helpers for user task MCP tools.
/// </summary>
[McpServerPromptType, Description("Prompts for creating and modifying process user tasks")]
public static class UserTaskPrompt {

	/// <summary>
	/// Builds a prompt that directs the agent to create a user task through MCP.
	/// </summary>
	[McpServerPrompt(Name = "create-user-task"), Description("Prompt to create a process user task")]
	public static string CreateUserTask(
		[Required]
		[Description("User task schema code; the target environment's SchemaNamePrefix is applied, so the created schema may be named differently")]
		string code,
		[Required]
		[Description("Package name")]
		string packageName,
		[Required]
		[Description("User task title")]
		string title,
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Description("Absolute path to a linked local workspace; needed only to store parameter directions")]
		string workspacePath = null,
		[Description("Optional user task description")]
		string description = null) =>
		$"""
		 Use clio mcp server `create-user-task` tool to create user task `{code}` in package
		 `{packageName}` for environment `{environmentName}` (workspace path: `{workspacePath ?? "<not provided>"}`).
		 Set the title to `{title}` and description to `{description ?? "<not provided>"}`.
		 clio applies the environment's SchemaNamePrefix to the code, so the schema that gets created may
		 not be named `{code}`; take the created name from the tool result rather than assuming it, and
		 use that name when calling `modify-user-task-parameters` afterwards. If the call is refused
		 because that setting cannot begin a schema code, the environment is misconfigured - report it
		 and stop, rather than retrying with a different code.
		 Read `get-guidance name=process-custom-user-task` first. The code of the task is server C#. Agree the code with the user, and send it as `body` or `body-file` in the same call; without it the task does nothing.
		 The tool does not compile. After it, and after every later change of the task, make the `compile-creatio`
		 call that its answer names. To change the code later use `get-schema` and `update-schema`.
		 Do not add the task to the process designer palette unless the user asks for it.
		 Include initial parameters only when they were explicitly requested, include parameter directions
		 when the requested task contract depends on them, and when a parameter type is `Lookup`
		 provide its `lookup` entity schema name or schema UId.
		 When a parameter type is `Serializable list of composite values`, include its child items
		 under `items`.
		 """;

	/// <summary>
	/// Builds a prompt that directs the agent to modify parameters on an existing user task.
	/// </summary>
	[McpServerPrompt(Name = "modify-user-task-parameters"),
		Description("Prompt to add or remove parameters on an existing process user task")]
	public static string ModifyUserTaskParameters(
		[Required]
		[Description("Existing user task schema name")]
		string userTaskName,
		[Required]
		[Description("Creatio environment name")]
		string environmentName,
		[Description("Absolute path to a linked local workspace; needed only to set parameter directions")]
		string workspacePath = null) =>
		$"""
		 Use clio mcp server `modify-user-task-parameters` tool to add and/or remove parameters on
		 existing user task `{userTaskName}` in environment `{environmentName}` (workspace path:
		 `{workspacePath ?? "<not provided>"}`).
		 Include parameter directions on added parameters when they were explicitly requested, use
		 direction updates for existing parameters when the request is to change input/output/variable
		 behavior without recreating the parameter, and provide `lookup` entity schema names or schema
		 UIds on added parameters whose type is `Lookup`.
		 Use `add-parameters[].items` when creating a new `Serializable list of composite values`
		 parameter with child items, and use `add-parameter-items` when adding child items to an
		 existing composite list parameter.
		 The tool does not compile. After it make the `compile-creatio` call that its answer names.
		 Because the tool can remove parameters from the schema, confirm the exact parameter changes
		 before using it destructively.
		 """;
}
