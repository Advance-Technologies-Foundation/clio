using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Server;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool surface for user task creation.
/// </summary>
public class CreateUserTaskTool(
	CreateUserTaskCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver,
	IFileSystem fileSystem,
	IHttpContextAccessor httpContextAccessor = null,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<CreateUserTaskOptions>(command, logger, commandResolver) {

	internal const string CreateUserTaskToolName = "create-user-task";

	/// <summary>
	/// Creates a user task, optionally with its C# code and initial parameters. Does not compile.
	/// </summary>
	[McpServerTool(Name = CreateUserTaskToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Creates a process user task in a package. Its C# code and initial parameters are sent in the same call.
				 Read get-guidance name=process-custom-user-task first: when to choose a custom task, the class, the parameters.

				 The tool does not compile: the answer names the `compile-creatio` call the task needs before it can run.
				 Without `body` the task is created without code and does nothing when it runs; add the code later with `update-schema`.
				 `workspace-path` is optional. It is needed only to store parameter directions In and Out, together with file system
				 development mode on the environment; without them the parameters are saved as Variable, which maps both ways, and
				 the answer warns about it.
				 """)]
	public async Task<CommandExecutionResult> CreateUserTask(
		[Description("create-user-task parameters")] [Required] CreateUserTaskArgs args,
		CancellationToken cancellationToken = default
	) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError("args is required.");
		}
		if (UserTaskToolSupport.FindArgumentError(args.ExtensionData, args.GetType(), args.Parameters) is { } error) {
			return CommandExecutionResult.FromValidationError(error);
		}
		string body = args.Body;
		if (!string.IsNullOrWhiteSpace(args.BodyFile)) {
			(body, string bodyFileProblem) = await McpBodyFile
				.ReadAsync(args.BodyFile, fileSystem, httpContextAccessor, passthroughGuard, cancellationToken).ConfigureAwait(false);
			if (bodyFileProblem is not null) {
				return CommandExecutionResult.FromValidationError(bodyFileProblem);
			}
		}

		CreateUserTaskOptions options = new() {
			Code = args.Code,
			Package = args.PackageName,
			Title = args.Title,
			Description = args.Description,
			Body = body,
			Culture = string.IsNullOrWhiteSpace(args.Culture) ? "en-US" : args.Culture,
			ParameterDefinitions = UserTaskToolSupport.BuildDefinitions(args.Parameters),
			ParameterItemDefinitions = UserTaskToolSupport.BuildItemDefinitions(args.Parameters),
			SkipBuild = true,
			Environment = args.EnvironmentName,
			WorkspacePath = args.WorkspacePath
		};
		return InternalExecute<CreateUserTaskCommand>(options);
	}
}

/// <summary>
/// MCP tool surface for modifying parameters on an existing user task.
/// </summary>
public class ModifyUserTaskParametersTool(
	ModifyUserTaskParametersCommand command,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<ModifyUserTaskParametersOptions>(command, logger, commandResolver) {
	internal const string ModifyUserTaskParametersToolName = "modify-user-task-parameters";


	/// <summary>
	/// Adds and/or removes parameters on an existing user task. Does not compile.
	/// </summary>
	[McpServerTool(Name = ModifyUserTaskParametersToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Changes user task parameters.

				 It adds and removes parameters and sets directions, all in one call. Because it can remove parameters from an existing schema, treat it as destructive. The code of the task is kept.
				 Read get-guidance name=process-custom-user-task before changing a task that a process already uses.
				 The tool does not compile: the answer names the `compile-creatio` call the task needs before it can run.
				 Changing the direction of an existing parameter (also to Variable) or adding a parameter with direction In or Out needs `workspace-path` and file system development mode on the environment; other changes need neither.
				 """)]
	public CommandExecutionResult ModifyUserTaskParameters(
		[Description("modify-user-task-parameters parameters")] [Required] ModifyUserTaskParametersArgs args
	) {
		if (args is null) {
			return CommandExecutionResult.FromValidationError("args is required.");
		}
		if (UserTaskToolSupport.FindArgumentError(args.ExtensionData, args.GetType(), args.AddParameters,
				args.AddParameterItems, args.SetParameterDirections) is { } error) {
			return CommandExecutionResult.FromValidationError(error);
		}

		ModifyUserTaskParametersOptions options = new() {
			UserTaskName = args.UserTaskName,
			Culture = string.IsNullOrWhiteSpace(args.Culture) ? "en-US" : args.Culture,
			ParameterDefinitions = UserTaskToolSupport.BuildDefinitions(args.AddParameters),
			ParameterItemDefinitions = [
				.. UserTaskToolSupport.BuildItemDefinitions(args.AddParameters),
				.. UserTaskToolSupport.BuildItemDefinitions(args.AddParameterItems)
			],
			SkipBuild = true,
			RemoveParameters = args.RemoveParameterNames,
			SetDirections = UserTaskToolSupport.SerializeDirectionUpdates(args.SetParameterDirections),
			Environment = args.EnvironmentName,
			WorkspacePath = args.WorkspacePath
		};
		return InternalExecute<ModifyUserTaskParametersCommand>(options);
	}
}

internal static class UserTaskToolSupport {

	/// <summary>Maps parameters to typed definitions, so no value is turned into text and parsed again.</summary>
	public static IReadOnlyList<UserTaskParameterDefinition> BuildDefinitions(
		IEnumerable<UserTaskParameterArgs> parameters) =>
		[.. (parameters ?? []).Select(parameter => BuildDefinition(parameter, parent: null))];

	/// <summary>Maps the child items of parameters, at every depth, to typed definitions.</summary>
	public static IReadOnlyList<UserTaskParameterDefinition> BuildItemDefinitions(
		IEnumerable<UserTaskParameterArgs> parameters) =>
		[.. (parameters ?? []).SelectMany(parameter => BuildItemDefinitions(parameter.Code, parameter.Items))];

	/// <summary>Maps separately given child items, with their own children, to typed definitions.</summary>
	public static IReadOnlyList<UserTaskParameterDefinition> BuildItemDefinitions(
		IEnumerable<UserTaskParameterItemArgs> parameterItems) =>
		[.. (parameterItems ?? []).SelectMany(item => BuildItemDefinitions(item.ParentParameterName, [item.ToParameter()]))];

	public static IEnumerable<string> SerializeDirectionUpdates(IEnumerable<UserTaskParameterDirectionArgs> updates) {
		return updates?
			.Select(update => $"{update.ParameterName}={update.Direction}")
			.ToList();
	}

	/// <summary>
	/// Finds an argument the tool does not know, on the call itself or on any nested object. The binder drops such a
	/// key without an error, and a misspelled <c>direction</c> or <c>body</c> would then report success.
	/// </summary>
	/// <param name="extensionData">Unknown keys of the call.</param>
	/// <param name="argsType">Argument record of the call, for the list of valid names.</param>
	/// <param name="nested">Lists of nested argument objects.</param>
	/// <returns>The refusal text, or <see langword="null"/>.</returns>
	public static string FindArgumentError(IReadOnlyDictionary<string, JsonElement> extensionData, System.Type argsType,
		params IEnumerable<UserTaskNestedArgs>[] nested) {
		string error = McpToolArgumentSupport.BuildUnknownArgumentError(extensionData, DescribeValidNames(argsType));
		return error ?? nested.Select(FindNestedError).FirstOrDefault(nestedError => nestedError is not null);
	}

	private static string FindNestedError(IEnumerable<UserTaskNestedArgs> nested) {
		foreach (UserTaskNestedArgs item in nested ?? []) {
			if (item is null) {
				return "A list of parameters must not contain null.";
			}
			string error = McpToolArgumentSupport.BuildUnknownArgumentError(item.ExtensionData,
				DescribeValidNames(item.GetType()));
			if (error is not null) {
				return $"In '{McpToolArgumentSupport.DescribeCallerKey(item.DisplayName)}': {error}";
			}
			if (FindNestedError(item.Children) is { } childError) {
				return childError;
			}
		}
		return null;
	}

	private static string DescribeValidNames(System.Type argsType) =>
		"Valid: " + string.Join(", ", argsType.GetProperties()
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
			.Where(name => name is not null)) + ".";

	private static IEnumerable<UserTaskParameterDefinition> BuildItemDefinitions(string parent,
		IEnumerable<UserTaskParameterArgs> items) =>
		(items ?? []).SelectMany(item => BuildItemDefinitions(item.Code, item.Items)
			.Prepend(BuildDefinition(item, parent)));

	private static UserTaskParameterDefinition BuildDefinition(UserTaskParameterArgs parameter, string parent) =>
		UserTaskParameterDefinition.FromSettings(
			("parent", parent),
			("code", parameter.Code),
			("title", parameter.Title),
			("type", parameter.Type),
			("lookup", parameter.Lookup),
			("direction", parameter.Direction),
			("required", parameter.Required?.ToString()),
			("resulting", parameter.Resulting?.ToString()),
			("serializable", parameter.Serializable?.ToString()),
			("copyValue", parameter.CopyValue?.ToString()),
			("lazyLoad", parameter.LazyLoad?.ToString()),
			("containsPerformerId", parameter.ContainsPerformerId?.ToString()));
}

/// <summary>
/// A nested argument object that can carry unknown keys. A class and not an interface: the container registers every
/// class that implements a clio interface, and an argument record cannot be built by it.
/// </summary>
public abstract record UserTaskNestedArgs {

	/// <summary>Unknown arguments, refused with the valid names.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }

	/// <summary>How a refusal names this object.</summary>
	internal abstract string DisplayName { get; }

	/// <summary>Objects nested in this one.</summary>
	internal virtual IEnumerable<UserTaskNestedArgs> Children => [];
}

/// <summary>
/// Structured parameter input for MCP user task tools.
/// </summary>
public record UserTaskParameterArgs(
	[property:JsonPropertyName("code")]
	[Description("Parameter code")]
	[Required]
	string Code,

	[property:JsonPropertyName("title")]
	[Description("Parameter title")]
	[Required]
	string Title,

	[property:JsonPropertyName("type")]
	[Description("Parameter type. Supported values: Boolean, Date, DateTime, File (only for a child item of a composite list, also for one file), Float, Guid, Unique identifier, Integer, Lookup, Money, Serializable list of composite values, Text, Unlimited text (MaxSizeText), Time.")]
	[Required]
	string Type,

	[property:JsonPropertyName("lookup")]
	[Description("Required when type is Lookup. Use an entity schema name like Account or a schema UId.")]
	string Lookup = null,

	[property:JsonPropertyName("required")]
	[Description("Whether the parameter is required.")]
	bool? Required = null,

	[property:JsonPropertyName("direction")]
	[Description("Parameter direction. Supported values: In, Out, Variable, 0, 1, 2. Defaults to Variable when omitted. In and Out are stored only with workspace-path and file system development mode; else the parameter is saved as Variable, with a warning. Never stored for a child item.")]
	string Direction = null,

	[property:JsonPropertyName("resulting")]
	[Description("Marks THE ONE result of the element. Defaults to false; leave it out: every output can be mapped and used in a condition without it. With two, a process that has a condition after the task is refused.")]
	bool? Resulting = null,

	[property:JsonPropertyName("serializable")]
	[Description("Whether the parameter is serializable.")]
	bool? Serializable = null,

	[property:JsonPropertyName("copy-value")]
	[Description("Whether the parameter copies its value.")]
	bool? CopyValue = null,

	[property:JsonPropertyName("lazy-load")]
	[Description("Whether the parameter is lazy-loaded.")]
	bool? LazyLoad = null,

	[property:JsonPropertyName("contains-performer-id")]
	[Description("Whether the parameter contains performer id.")]
	bool? ContainsPerformerId = null,

	[property:JsonPropertyName("items")]
	[Description("Child items for parameters of type Serializable list of composite values.")]
	IEnumerable<UserTaskParameterArgs> Items = null
) : UserTaskNestedArgs {

	/// <summary>
	/// The keys of one parameter, for the description of a list of them: the contract of a hidden tool shows such a
	/// list as a plain array, so its description is the only place where a caller sees them.
	/// </summary>
	internal const string Shape = "{code, title, type, direction, required, lookup (object name, for type Lookup), items (same objects, for a list)}. "
		+ "type: Text, Unlimited text, Integer, Float, Money, Boolean, Date, DateTime, Time, Guid, Lookup, Serializable list of composite values, File (only in items). "
		+ "An output needs no mark to be mapped; for an e-mail body map it to a process parameter and use [[param:...]].";

	internal override string DisplayName => Code;

	internal override IEnumerable<UserTaskNestedArgs> Children => Items;
}

/// <summary>
/// Structured child item input for composite list user task parameters.
/// </summary>
public record UserTaskParameterItemArgs(
	[property:JsonPropertyName("parent-parameter-name")]
	[Description("Existing or newly added composite list parameter name that will own this item")]
	[Required]
	string ParentParameterName,

	[property:JsonPropertyName("code")]
	[Description("Child item code")]
	[Required]
	string Code,

	[property:JsonPropertyName("title")]
	[Description("Child item title")]
	[Required]
	string Title,

	[property:JsonPropertyName("type")]
	[Description("Child item type. Supported values: Boolean, Date, DateTime, File, Float, Guid, Unique identifier, Integer, Lookup, Money, Serializable list of composite values, Text, Unlimited text (MaxSizeText), Time.")]
	[Required]
	string Type,

	[property:JsonPropertyName("lookup")]
	[Description("Required when type is Lookup. Use an entity schema name like Account or a schema UId.")]
	string Lookup = null,

	[property:JsonPropertyName("required")]
	[Description("Whether the child item is required.")]
	bool? Required = null,

	[property:JsonPropertyName("direction")]
	[Description("Child item direction: In, Out, Variable, 0, 1, 2. The platform does not store it: child items are saved as Variable, with a warning.")]
	string Direction = null,

	[property:JsonPropertyName("resulting")]
	[Description("Whether the child item is marked as resulting.")]
	bool? Resulting = null,

	[property:JsonPropertyName("serializable")]
	[Description("Whether the child item is serializable.")]
	bool? Serializable = null,

	[property:JsonPropertyName("copy-value")]
	[Description("Whether the child item copies its value.")]
	bool? CopyValue = null,

	[property:JsonPropertyName("lazy-load")]
	[Description("Whether the child item is lazy-loaded.")]
	bool? LazyLoad = null,

	[property:JsonPropertyName("contains-performer-id")]
	[Description("Whether the child item contains performer id.")]
	bool? ContainsPerformerId = null,

	[property:JsonPropertyName("items")]
	[Description("Nested child items for composite list child items.")]
	IEnumerable<UserTaskParameterArgs> Items = null
) : UserTaskNestedArgs {

	internal override string DisplayName => Code;

	internal override IEnumerable<UserTaskNestedArgs> Children => Items;

	/// <summary>The item itself, without its parent.</summary>
	internal UserTaskParameterArgs ToParameter() => new(Code, Title, Type, Lookup, Required, Direction, Resulting,
		Serializable, CopyValue, LazyLoad, ContainsPerformerId, Items);
}

/// <summary>
/// Structured direction update input for existing user task parameters.
/// </summary>
public record UserTaskParameterDirectionArgs(
	[property:JsonPropertyName("parameter-name")]
	[Description("Existing parameter name")]
	[Required]
	string ParameterName,

	[property:JsonPropertyName("direction")]
	[Description("New parameter direction. Supported values: In, Out, Variable, 0, 1, 2.")]
	[Required]
	string Direction
) : UserTaskNestedArgs {

	internal override string DisplayName => ParameterName;
}

/// <summary>
/// Arguments for the <c>create-user-task</c> MCP tool.
/// </summary>
public record CreateUserTaskArgs(
	[property:JsonPropertyName("code")]
	[Description("User task schema code. The target environment's SchemaNamePrefix is prepended when the code does not already start with it, and its casing is canonicalized when it does, so the created schema may be named differently from this argument; an empty SchemaNamePrefix imposes no prefix; a SchemaNamePrefix that cannot itself begin a schema code - one starting with a digit or underscore, carrying any other character, or long enough to fill the 250-character schema-name column - fails the call, because no code can satisfy both Creatio and C#: correct that environment's system setting instead of retrying with another code")]
	[Required]
	string Code,

	[property:JsonPropertyName("package-name")]
	[Description("Name of the package that will own the user task")]
	[Required]
	string PackageName,

	[property:JsonPropertyName("title")]
	[Description("User task title")]
	[Required]
	string Title,

	[property:JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	string EnvironmentName,

	[property:JsonPropertyName("workspace-path")]
	[Description("Absolute path to a local workspace that has the package and is linked to the environment. Optional: needed only to store parameter directions In and Out.")]
	string WorkspacePath = null,

	[property:JsonPropertyName("description")]
	[Description("Optional user task description")]
	string Description = null,

	[property:JsonPropertyName("culture")]
	[Description("Culture for title, description, and parameter titles. Defaults to en-US.")]
	string Culture = null,

	[property:JsonPropertyName("parameters")]
	[Description("Optional initial parameters. Each: " + UserTaskParameterArgs.Shape)]
	IEnumerable<UserTaskParameterArgs> Parameters = null,

	[property:JsonPropertyName("body")]
	[Description("C# code of the task. Server code: ask the user before adding it. A `partial class <final task name>` in namespace Terrasoft.Core.Process.Configuration that overrides InternalExecute; parameters are properties of the class. It needs no other override, and a guessed one breaks the build. Another shape is refused with the expected skeleton, before anything is created.")]
	string Body = null,

	[property:JsonPropertyName("body-file")]
	[Description("Absolute local path to a file with the C# code, over stdio, or with request credentials over mcp-http --allow-host-files. Takes precedence over body when both are provided.")]
	string BodyFile = null
) {

	/// <summary>Unknown arguments, refused with the valid names.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>
/// Arguments for the <c>modify-user-task-parameters</c> MCP tool.
/// </summary>
public record ModifyUserTaskParametersArgs(
	[property:JsonPropertyName("user-task-name")]
	[Description("Existing user task schema name")]
	[Required]
	string UserTaskName,

	[property:JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	string EnvironmentName,

	[property:JsonPropertyName("workspace-path")]
	[Description("Absolute path to a local workspace that has the task's package and is linked to the environment. Optional: needed only to add a parameter with direction In or Out or to change a direction.")]
	string WorkspacePath = null,

	[property:JsonPropertyName("culture")]
	[Description("Culture for added parameter titles. Defaults to en-US.")]
	string Culture = null,

	[property:JsonPropertyName("add-parameters")]
	[Description("Parameters to add. Each: " + UserTaskParameterArgs.Shape)]
	IEnumerable<UserTaskParameterArgs> AddParameters = null,

	[property:JsonPropertyName("add-parameter-items")]
	[Description("Child items to add to a composite list parameter. Each: {parent-parameter-name, code, title, type}, more keys as in add-parameters.")]
	IEnumerable<UserTaskParameterItemArgs> AddParameterItems = null,

	[property:JsonPropertyName("remove-parameter-names")]
	[Description("Existing parameter names to remove from the user task.")]
	IEnumerable<string> RemoveParameterNames = null,

	[property:JsonPropertyName("set-parameter-directions")]
	[Description("Direction updates for existing parameters. Each: {parameter-name, direction}, direction In, Out or Variable.")]
	IEnumerable<UserTaskParameterDirectionArgs> SetParameterDirections = null
) {

	/// <summary>Unknown arguments, refused with the valid names.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}
