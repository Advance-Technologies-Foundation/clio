using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using CommandLine;
using Newtonsoft.Json.Linq;

namespace Clio.Command;

/// <summary>
/// Defines CLI options for modifying parameters on an existing user task.
/// </summary>
[Verb("modify-user-task-parameters",
	HelpText = "Add or remove parameters on an existing user task")]
public class ModifyUserTaskParametersOptions : RemoteCommandOptions {

	/// <summary>
	/// Gets or sets the existing user task schema name.
	/// </summary>
	[Value(0, MetaName = "UserTaskName", Required = true, HelpText = "Existing user task schema name")]
	public string UserTaskName { get; set; }

	/// <summary>
	/// Gets or sets parameter definitions to add.
	/// </summary>
	[Option("add-parameter", Required = false, Separator = '|',
		HelpText = "Parameter definition in 'code=<name>;title=<caption>;type=<type>[;lookup=<schemaName|schemaUId>][;direction=<In|Out|Variable|0|1|2>][;required=true][;resulting=true][;serializable=true][;copyValue=true][;lazyLoad=true][;containsPerformerId=true]' format. Use lookup only when type=Lookup. Separate multiple values with '|'")]
	public IEnumerable<string> AddParameters { get; set; }

	/// <summary>
	/// Gets or sets composite list item definitions to add to existing or newly added list parameters.
	/// </summary>
	[Option("add-parameter-item", Required = false, Separator = '|',
		HelpText = "Composite list item definition in 'parent=<listParameterName>;code=<name>;title=<caption>;type=<type>[;lookup=<schemaName|schemaUId>][;required=true][;resulting=true][;serializable=true][;copyValue=true][;lazyLoad=true][;containsPerformerId=true]' format. The parent parameter must be type=Serializable list of composite values. Separate multiple values with '|'")]
	public IEnumerable<string> AddParameterItems { get; set; }

	/// <summary>
	/// Gets or sets parameter names to remove.
	/// </summary>
	[Option("remove-parameter", Required = false, Separator = '|',
		HelpText = "Parameter name to remove. Separate multiple values with '|'")]
	public IEnumerable<string> RemoveParameters { get; set; }

	/// <summary>
	/// Gets or sets direction updates for existing parameters.
	/// </summary>
	[Option("set-direction", Required = false, Separator = '|',
		HelpText = "Set direction for an existing parameter in '<name>=<In|Out|Variable|0|1|2>' format. Separate multiple values with '|'")]
	public IEnumerable<string> SetDirections { get; set; }

	/// <summary>
	/// Gets or sets the culture used for added parameter titles.
	/// </summary>
	[Option("culture", Required = false, Default = "en-US",
		HelpText = "Culture for added parameter titles")]
	public string Culture { get; set; }

	/// <summary>
	/// Gets or sets the workspace root override used by MCP tools.
	/// </summary>
	[Option("workspace-path", Required = false, Hidden = true,
		HelpText = "Workspace path override. Intended for MCP usage.")]
	public string WorkspacePath { get; set; }

	/// <summary>
	/// Gets or sets whether the package is left uncompiled. The MCP tool always sets it.
	/// </summary>
	[Option("skip-build", Required = false, Hidden = true,
		HelpText = "Save the task without compiling the package. Intended for MCP usage.")]
	public bool SkipBuild { get; set; }

	/// <summary>
	/// Gets or sets typed parameter definitions; when set they are used instead of <see cref="AddParameters"/>.
	/// </summary>
	public IReadOnlyList<UserTaskParameterDefinition> ParameterDefinitions { get; set; }

	/// <summary>
	/// Gets or sets typed list item definitions; when set they are used instead of <see cref="AddParameterItems"/>.
	/// </summary>
	public IReadOnlyList<UserTaskParameterDefinition> ParameterItemDefinitions { get; set; }
}

/// <summary>
/// Adds or removes parameters on an existing user task schema.
/// </summary>
[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
	Justification = "Command composes its required collaborators via constructor injection, like CreateUserTaskCommand.")]
public class ModifyUserTaskParametersCommand : RemoteCommand<ModifyUserTaskParametersOptions> {
	/// <summary><c>WorkspaceItemType.ProcessUserTaskSchema</c> of the platform.</summary>
	private const int UserTaskItemType = 8;

	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly IWorkspacePathBuilder _workspacePathBuilder;
	private readonly IJsonConverter _jsonConverter;
	private readonly IUserTaskSchemaWriter _schemaWriter;
	private readonly IUserTaskMetadataDirectionApplier _directionApplier;
	private readonly IUserTaskLookupSchemaResolver _userTaskLookupSchemaResolver;
	private readonly IPackageBuilder _packageBuilder;

	/// <summary>
	/// Initializes a new instance of the <see cref="ModifyUserTaskParametersCommand"/> class.
	/// </summary>
	public ModifyUserTaskParametersCommand(IApplicationClient applicationClient, EnvironmentSettings settings,
		IServiceUrlBuilder serviceUrlBuilder, IWorkspacePathBuilder workspacePathBuilder,
		IJsonConverter jsonConverter, IUserTaskSchemaWriter schemaWriter,
		IUserTaskMetadataDirectionApplier directionApplier,
		IUserTaskLookupSchemaResolver userTaskLookupSchemaResolver, IPackageBuilder packageBuilder)
		: base(applicationClient, settings) {
		_serviceUrlBuilder = serviceUrlBuilder;
		_workspacePathBuilder = workspacePathBuilder;
		_jsonConverter = jsonConverter;
		_schemaWriter = schemaWriter;
		_directionApplier = directionApplier;
		_userTaskLookupSchemaResolver = userTaskLookupSchemaResolver;
		_packageBuilder = packageBuilder;
	}

	/// <inheritdoc />
	protected override void ExecuteRemoteCommand(ModifyUserTaskParametersOptions options) {
		bool hasWorkspace = UserTaskSchemaSupport.UseWorkspace(_workspacePathBuilder, options.WorkspacePath,
			allowCurrentDirectory: !options.SkipBuild);
		string userTaskName = options.UserTaskName?.Trim();
		if (string.IsNullOrWhiteSpace(userTaskName)) {
			throw new InvalidOperationException("User task name cannot be empty.");
		}

		List<string> parameterNamesToRemove = NormalizeRemoveParameterNames(options.RemoveParameters);
		IReadOnlyList<UserTaskParameterDefinition> definitions = UserTaskSchemaSupport
			.GetDefinitions(options.ParameterDefinitions, options.AddParameters);
		IReadOnlyList<UserTaskParameterDefinition> itemDefinitions = UserTaskSchemaSupport
			.GetDefinitions(options.ParameterItemDefinitions, options.AddParameterItems);
		Dictionary<string, int> directionUpdates = NormalizeDirectionUpdates(options.SetDirections);
		bool changesParameters = parameterNamesToRemove.Count > 0 || definitions.Count > 0 || itemDefinitions.Count > 0;
		if (!changesParameters && directionUpdates.Count == 0) {
			throw new InvalidOperationException(
				"Specify at least one `--add-parameter`, `--add-parameter-item`, `--remove-parameter`, or `--set-direction` operation.");
		}

		// The whole loaded schema goes back, so everything the call does not name - code, directions - is kept.
		JObject schema = _schemaWriter.Load(FindUserTaskUId(userTaskName, hasWorkspace), userTaskName, RequestTimeout);
		string taskName = schema["name"]?.ToString() ?? userTaskName;
		(string packageName, Guid packageUId) = ReadPackage(schema, taskName);
		JArray parameters = ApplyParameterChanges(schema, taskName, parameterNamesToRemove,
			UserTaskSchemaSupport.BuildParameters(options.Culture, taskName, definitions, ResolveLookup), directionUpdates);
		UserTaskSchemaSupport.AttachParameterItems(parameters,
			UserTaskSchemaSupport.BuildParameterItems(options.Culture, itemDefinitions, ResolveLookup));
		UserTaskDirectionPlan directions = UserTaskDirectionPlan.Create(_directionApplier, packageName, taskName,
			hasWorkspace, MergeDirections(UserTaskSchemaSupport.ExtractStoredDirections(definitions), directionUpdates));
		if (!changesParameters && directions.Obstacle is not null) {
			throw new InvalidOperationException(
				$"Nothing was changed on user task '{taskName}': its parameter directions cannot be stored, because "
				+ $"{directions.Obstacle}. Storing a direction needs a workspace that holds the package and file system "
				+ "development mode on the environment.");
		}
		if (changesParameters) {
			// Before the write: a later step can fail with the task already saved, and the warning is about that task.
			UserTaskSchemaSupport.WarnSeveralResults(Logger, taskName, parameters);
		}

		_schemaWriter.Save(schema, RequestTimeout);
		Logger.WriteInfo($"Updated user task schema '{taskName}' ({schema["uId"]}).");
		bool directionsStored = directions.Store(_directionApplier, Logger, isWholeRequest: !changesParameters);
		if (!changesParameters && !directionsStored) {
			// The directions were the whole request, and the error above says why they are not there.
			CommandSuccess = false;
			return;
		}
		UserTaskSchemaSupport.WarnItemDirections(Logger, itemDefinitions);
		if (options.SkipBuild) {
			Logger.WriteInfo(UserTaskCompilation.DescribeOwedCompile(packageName, EnvironmentSettings.IsNetCore));
		} else {
			CommandSuccess = UserTaskCompilation.TryBuild(_packageBuilder, Logger, packageName, taskName,
				EnvironmentSettings.IsNetCore);
		}

		UserTaskLookupSchema ResolveLookup(string lookup) =>
			_userTaskLookupSchemaResolver.Resolve(packageUId, lookup, RequestTimeout);
	}

	private static (string Name, Guid UId) ReadPackage(JObject schema, string taskName) {
		JObject package = schema["package"] as JObject;
		string name = package?["name"]?.ToString();
		return !string.IsNullOrWhiteSpace(name) && Guid.TryParse(package["uId"]?.ToString(), out Guid uId)
			? (name, uId)
			: throw new InvalidOperationException($"The environment did not say which package owns user task '{taskName}'.");
	}

	private string FindUserTaskUId(string userTaskName, bool hasWorkspace) {
		if (hasWorkspace) {
			return FindWorkspaceUserTaskItem(userTaskName, GetWorkspacePackages()).UId.ToString();
		}
		(string schemaUId, string error) = SchemaDesignerHelper.ResolveSchemaUId(ApplicationClient, _serviceUrlBuilder,
			userTaskName, SchemaDesignerKind.UserTask, RequestTimeout);
		return error is null ? schemaUId : throw new InvalidOperationException(error);
	}

	private HashSet<string> GetWorkspacePackages() {
		WorkspaceSettings workspaceSettings =
			_jsonConverter.DeserializeObjectFromFile<WorkspaceSettings>(_workspacePathBuilder.WorkspaceSettingsPath);
		IEnumerable<string> packages = workspaceSettings?.Packages ?? [];
		HashSet<string> workspacePackages = new(packages, StringComparer.OrdinalIgnoreCase);
		if (workspacePackages.Count == 0) {
			throw new InvalidOperationException("The current workspace does not contain any packages.");
		}
		return workspacePackages;
	}

	private WorkspaceExplorerItemDto FindWorkspaceUserTaskItem(string userTaskName, HashSet<string> workspacePackages) {
		string getWorkspaceItemsUrl = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetWorkspaceItems);
		string responseJson = ApplicationClient.ExecutePostRequest(getWorkspaceItemsUrl, string.Empty, RequestTimeout,
			MaxAttempts, DelaySec);
		WorkspaceItemsResponse response =
			UserTaskSchemaSupport.Deserialize<WorkspaceItemsResponse>(responseJson, "GetWorkspaceItems");

		List<WorkspaceExplorerItemDto> matches = (response.Items ?? [])
			.Where(item => item.Type == UserTaskItemType && workspacePackages.Contains(item.PackageName)
				&& string.Equals(item.Name, userTaskName, StringComparison.OrdinalIgnoreCase))
			.ToList();

		if (matches.Count == 0) {
			throw new InvalidOperationException(
				$"User task '{userTaskName}' is not part of the current workspace.");
		}

		if (matches.Count > 1) {
			string packages = string.Join(", ", matches.Select(item => item.PackageName).Distinct(StringComparer.OrdinalIgnoreCase));
			throw new InvalidOperationException(
				$"User task '{userTaskName}' exists in multiple workspace packages: {packages}. Update is ambiguous.");
		}

		return matches[0];
	}

	private static List<string> NormalizeRemoveParameterNames(IEnumerable<string> removeParameters) {
		var normalizedNames = new List<string>();
		var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string parameterName in removeParameters ?? []) {
			string normalizedName = parameterName?.Trim();
			if (string.IsNullOrWhiteSpace(normalizedName)) {
				throw new InvalidOperationException("Remove parameter name cannot be empty.");
			}

			if (!knownNames.Add(normalizedName)) {
				throw new InvalidOperationException(
					$"Parameter '{normalizedName}' is listed more than once for removal.");
			}

			normalizedNames.Add(normalizedName);
		}

		return normalizedNames;
	}

	private static Dictionary<string, int> NormalizeDirectionUpdates(IEnumerable<string> setDirections) {
		var directionUpdates = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (string directionUpdate in setDirections ?? []) {
			if (string.IsNullOrWhiteSpace(directionUpdate)) {
				throw new InvalidOperationException("Set direction value cannot be empty.");
			}

			int separatorIndex = directionUpdate.IndexOf('=');
			if (separatorIndex <= 0) {
				separatorIndex = directionUpdate.IndexOf(':');
			}

			if (separatorIndex <= 0) {
				throw new InvalidOperationException(
					$"Set direction value '{directionUpdate}' must be in '<name>=<direction>' format.");
			}

			string parameterName = directionUpdate[..separatorIndex].Trim();
			string directionValue = directionUpdate[(separatorIndex + 1)..].Trim();
			if (string.IsNullOrWhiteSpace(parameterName)) {
				throw new InvalidOperationException(
					$"Set direction value '{directionUpdate}' must include a parameter name.");
			}

			int direction = UserTaskSchemaSupport.ParseDirection(directionValue, directionUpdate);
			if (!directionUpdates.TryAdd(parameterName, direction)) {
				throw new InvalidOperationException(
					$"Parameter '{parameterName}' is listed more than once for direction updates.");
			}
		}

		return directionUpdates;
	}

	private static JArray ApplyParameterChanges(JObject schema, string taskName, List<string> parameterNamesToRemove,
		List<UserTaskParameterDto> parametersToAdd, Dictionary<string, int> directionUpdates) {
		if (schema["parameters"] is not JArray parameters) {
			schema["parameters"] = parameters = [];
		}

		foreach (string parameterName in parameterNamesToRemove) {
			GetExisting(parameters, parameterName, taskName).Remove();
		}

		foreach (JToken parameter in UserTaskSchemaSupport.ToJson(parametersToAdd)) {
			string parameterName = parameter["name"]?.ToString();
			if (UserTaskSchemaSupport.FindByName(parameters, parameterName) is not null) {
				throw new InvalidOperationException(
					$"Parameter '{parameterName}' already exists on user task '{taskName}'.");
			}

			parameters.Add(parameter);
		}

		foreach (string parameterName in directionUpdates.Keys) {
			GetExisting(parameters, parameterName, taskName);
		}

		return parameters;
	}

	private static JObject GetExisting(JArray parameters, string parameterName, string taskName) =>
		UserTaskSchemaSupport.FindByName(parameters, parameterName)
		?? throw new InvalidOperationException(
			$"Parameter '{parameterName}' does not exist on user task '{taskName}'.");

	private static Dictionary<string, int> MergeDirections(Dictionary<string, int> added, Dictionary<string, int> updated) {
		var merged = new Dictionary<string, int>(added, StringComparer.OrdinalIgnoreCase);
		foreach ((string parameterName, int direction) in updated) {
			merged[parameterName] = direction;
		}

		return merged;
	}
}
