using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using CommandLine;
using Newtonsoft.Json.Linq;

namespace Clio.Command;

/// <summary>
/// Defines CLI options for creating a process user task schema.
/// </summary>
[Verb("add-user-task", HelpText = "Create a new ProcessUserTask schema in a package")]
public class CreateUserTaskOptions : RemoteCommandOptions {

	/// <summary>
	/// Gets or sets the user task schema code.
	/// </summary>
	[Value(0, MetaName = "Code", Required = true,
		HelpText = "User task code (schema/class name); the environment's SchemaNamePrefix is prepended when missing and its casing canonicalized when present, so the created schema may be named differently")]
	public string Code { get; set; }

	/// <summary>
	/// Gets or sets the name of the package that will own the task.
	/// </summary>
	[Option("package", Required = true, HelpText = "Package name")]
	public string Package { get; set; }

	/// <summary>
	/// Gets or sets the C# code of the task.
	/// </summary>
	[Option("body", Required = false,
		HelpText = "C# code of the task: 'partial class <final task name>' in namespace Terrasoft.Core.Process.Configuration that overrides InternalExecute. Without it the task does nothing. Use --body-file for a large body")]
	public string Body { get; set; }

	/// <summary>
	/// Gets or sets the path of a file with the C# code of the task.
	/// </summary>
	[Option("body-file", Required = false,
		HelpText = "Absolute path to a file with the C# code of the task. Takes precedence over --body when both are provided")]
	public string BodyFile { get; set; }

	/// <summary>
	/// Gets or sets the default localized title.
	/// </summary>
	[Option('t', "title", Required = true, HelpText = "Default localized title")]
	public string Title { get; set; }

	/// <summary>
	/// Gets or sets the default localized description.
	/// </summary>
	[Option('d', "description", Required = false, HelpText = "Default localized description")]
	public string Description { get; set; }

	/// <summary>
	/// Gets or sets the culture for default title and description values.
	/// </summary>
	[Option("culture", Required = false, Default = "en-US",
		HelpText = "Culture for --title and --description values")]
	public string Culture { get; set; }

	/// <summary>
	/// Gets or sets additional localized titles.
	/// </summary>
	[Option("title-localization", Required = false, Separator = ';',
		HelpText = "Additional title localization in <culture>=<value> format")]
	public IEnumerable<string> TitleLocalizations { get; set; }

	/// <summary>
	/// Gets or sets additional localized descriptions.
	/// </summary>
	[Option("description-localization", Required = false, Separator = ';',
		HelpText = "Additional description localization in <culture>=<value> format")]
	public IEnumerable<string> DescriptionLocalizations { get; set; }

	/// <summary>
	/// Gets or sets repeatable parameter definitions for the created user task.
	/// </summary>
	[Option("parameter", Required = false, Separator = '|',
		HelpText = "Parameter definition in 'code=<name>;title=<caption>;type=<type>[;lookup=<schemaName|schemaUId>][;direction=<In|Out|Variable|0|1|2>][;required=true][;resulting=true][;serializable=true][;copyValue=true][;lazyLoad=true][;containsPerformerId=true]' format. Use lookup only when type=Lookup. Separate multiple values with '|'")]
	public IEnumerable<string> Parameters { get; set; }

	/// <summary>
	/// Gets or sets child item definitions for serializable composite list parameters.
	/// </summary>
	[Option("parameter-item", Required = false, Separator = '|',
		HelpText = "Composite list item definition in 'parent=<listParameterName>;code=<name>;title=<caption>;type=<type>[;lookup=<schemaName|schemaUId>][;required=true][;resulting=true][;serializable=true][;copyValue=true][;lazyLoad=true][;containsPerformerId=true]' format. The parent parameter must be type=Serializable list of composite values. Separate multiple values with '|'")]
	public IEnumerable<string> ParameterItems { get; set; }

	/// <summary>
	/// Gets or sets the workspace root override used by MCP tools.
	/// </summary>
	[Option("workspace-path", Required = false, Hidden = true,
		HelpText = "Workspace path override. Intended for MCP usage.")]
	public string WorkspacePath { get; set; }

	/// <summary>
	/// Gets or sets whether the package is left uncompiled. The MCP tool always sets it: a build outlives an MCP
	/// call, and <c>compile-creatio</c> owns the user's consent and the polling.
	/// </summary>
	[Option("skip-build", Required = false, Hidden = true,
		HelpText = "Save the task without compiling the package. Intended for MCP usage.")]
	public bool SkipBuild { get; set; }

	/// <summary>
	/// Gets or sets typed parameter definitions; when set they are used instead of <see cref="Parameters"/>.
	/// </summary>
	public IReadOnlyList<UserTaskParameterDefinition> ParameterDefinitions { get; set; }

	/// <summary>
	/// Gets or sets typed list item definitions; when set they are used instead of <see cref="ParameterItems"/>.
	/// </summary>
	public IReadOnlyList<UserTaskParameterDefinition> ParameterItemDefinitions { get; set; }
}

/// <summary>
/// Creates a new process user task schema, with its code and parameters, and builds its package unless told not to.
/// </summary>
[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
	Justification = "Command composes its required collaborators (application client, URL builder, workspace path builder, JSON converter, file system, schema writer, parameter-direction applier, lookup-schema resolver, lint, package builder, sys-settings factory) via constructor injection; grouping them into a parameter object would hide which step of the create-save-build sequence each one serves and gain nothing behaviorally.")]
public class CreateUserTaskCommand : RemoteCommand<CreateUserTaskOptions> {

	private const string DefaultColor = "#839DC3";

	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly IWorkspacePathBuilder _workspacePathBuilder;
	private readonly IJsonConverter _jsonConverter;
	private readonly IFileSystem _fileSystem;
	private readonly IUserTaskSchemaWriter _schemaWriter;
	private readonly IUserTaskMetadataDirectionApplier _directionApplier;
	private readonly IUserTaskLookupSchemaResolver _userTaskLookupSchemaResolver;
	private readonly ICSharpSchemaSaveLint _saveLint;
	private readonly IPackageBuilder _packageBuilder;
	private readonly Func<EnvironmentSettings, ISysSettingsManager> _sysSettingsManagerFactory;

	/// <summary>
	/// Initializes a new instance of the <see cref="CreateUserTaskCommand"/> class.
	/// </summary>
	public CreateUserTaskCommand(IApplicationClient applicationClient, EnvironmentSettings settings,
		IServiceUrlBuilder serviceUrlBuilder, IWorkspacePathBuilder workspacePathBuilder,
		IJsonConverter jsonConverter, IFileSystem fileSystem, IUserTaskSchemaWriter schemaWriter,
		IUserTaskMetadataDirectionApplier directionApplier,
		IUserTaskLookupSchemaResolver userTaskLookupSchemaResolver, ICSharpSchemaSaveLint saveLint,
		IPackageBuilder packageBuilder, Func<EnvironmentSettings, ISysSettingsManager> sysSettingsManagerFactory)
		: base(applicationClient, settings) {
		_serviceUrlBuilder = serviceUrlBuilder;
		_workspacePathBuilder = workspacePathBuilder;
		_jsonConverter = jsonConverter;
		_fileSystem = fileSystem;
		_schemaWriter = schemaWriter;
		_directionApplier = directionApplier;
		_userTaskLookupSchemaResolver = userTaskLookupSchemaResolver;
		_saveLint = saveLint;
		_packageBuilder = packageBuilder;
		_sysSettingsManagerFactory = sysSettingsManagerFactory;
	}

	/// <inheritdoc />
	protected override void ExecuteRemoteCommand(CreateUserTaskOptions options) {
		// Everything that can refuse the call runs before the first write.
		bool hasWorkspace = UserTaskSchemaSupport.UseWorkspace(_workspacePathBuilder, options.WorkspacePath,
			allowCurrentDirectory: !options.SkipBuild);
		DataBindingPathGuard.RequirePlainName(options.Package, "Package name");
		string body = ReadBody(options);
		string taskName = ResolveUserTaskCode(options.Code);
		CheckBody(body, taskName);
		PackageDescriptor package = ResolvePackage(options.Package, hasWorkspace);
		IReadOnlyList<UserTaskParameterDefinition> definitions = UserTaskSchemaSupport
			.GetDefinitions(options.ParameterDefinitions, options.Parameters);
		IReadOnlyList<UserTaskParameterDefinition> itemDefinitions = UserTaskSchemaSupport
			.GetDefinitions(options.ParameterItemDefinitions, options.ParameterItems);
		JArray parameters = BuildParameters(options.Culture, taskName, definitions, itemDefinitions,
			package.UId);
		UserTaskDirectionPlan directions = UserTaskDirectionPlan.Create(_directionApplier, package.Name, taskName,
			hasWorkspace, UserTaskSchemaSupport.ExtractStoredDirections(definitions));
		RequireNameWithoutSourceCodeSchema(taskName);

		// Before the write: a later step can fail with the task already saved, and the warning is about that task.
		UserTaskSchemaSupport.WarnSeveralResults(Logger, taskName, parameters);
		JObject schema;
		try {
			schema = _schemaWriter.Create(package.UId,
				created => ApplyRequestedValues(created, options, package, parameters, taskName), body, RequestTimeout);
		} catch (UserTaskCodeNotConfirmedException exception) when (directions.Directions.Count > 0) {
			// Without the inner exception: the console would print its long text a second time.
			throw new UserTaskCodeNotConfirmedException($"{exception.Message} {directions.DescribeOwedDirections()}");
		}
		Logger.WriteInfo($"Created user task schema '{taskName}' ({schema["uId"]}).");
		if (body is null) {
			Logger.WriteInfo($"The user task '{taskName}' has no code yet, so it does nothing when it runs. Add the "
				+ "code with update-schema.");
		}
		directions.Store(_directionApplier, Logger);
		UserTaskSchemaSupport.WarnItemDirections(Logger, itemDefinitions);
		string packageName = schema["package"]?["name"]?.ToString() ?? package.Name;
		if (options.SkipBuild) {
			Logger.WriteInfo(UserTaskCompilation.DescribeOwedCompile(packageName, EnvironmentSettings.IsNetCore));
		} else {
			CommandSuccess = UserTaskCompilation.TryBuild(_packageBuilder, Logger, packageName, taskName,
				EnvironmentSettings.IsNetCore);
		}
	}

	private static string ReadBody(CreateUserTaskOptions options) {
		if (string.IsNullOrWhiteSpace(options.Body) && string.IsNullOrWhiteSpace(options.BodyFile)) {
			return null;
		}
		(string body, string error) = SchemaDesignerHelper.ResolveBody(options.Body, options.BodyFile);
		return error is null ? body : throw new InvalidOperationException(error);
	}

	private void CheckBody(string body, string taskName) {
		if (body is null) {
			return;
		}
		if (UserTaskBodyRules.FindProblem(body, taskName) is { } problem) {
			throw new InvalidOperationException(problem);
		}
		foreach (string warning in _saveLint.Lint(taskName, body)) {
			Logger.WriteWarning(warning);
		}
	}

	private JArray BuildParameters(string culture, string taskName,
		IReadOnlyList<UserTaskParameterDefinition> definitions, IReadOnlyList<UserTaskParameterDefinition> itemDefinitions, Guid packageUId) {
		UserTaskLookupSchema ResolveLookup(string lookup) =>
			_userTaskLookupSchemaResolver.Resolve(packageUId, lookup, RequestTimeout);
		JArray parameters = UserTaskSchemaSupport.ToJson(
			UserTaskSchemaSupport.BuildParameters(culture, taskName, definitions, ResolveLookup));
		UserTaskSchemaSupport.AttachParameterItems(parameters,
			UserTaskSchemaSupport.BuildParameterItems(culture, itemDefinitions, ResolveLookup));
		return parameters;
	}

	private static void ApplyRequestedValues(JObject schema, CreateUserTaskOptions options,
		PackageDescriptor package, JArray parameters, string taskName) {
		string color = schema["color"]?.ToString();
		color = string.IsNullOrWhiteSpace(color) ? DefaultColor : color;
		schema["name"] = taskName;
		schema["caption"] = UserTaskSchemaSupport.ToJson(UserTaskSchemaSupport.BuildLocalizableValues(options.Culture,
			options.Title, options.TitleLocalizations, allowEmptyPrimaryValue: false));
		schema["description"] = UserTaskSchemaSupport.ToJson(UserTaskSchemaSupport.BuildLocalizableValues(options.Culture,
			options.Description, options.DescriptionLocalizations, allowEmptyPrimaryValue: true));
		schema["parameters"] = parameters;
		schema["color"] = color;
		schema["partial"] = false;
		schema["userTask"] = true;
		schema["customEventHandler"] = false;
		schema["serializeToDB"] = true;
		schema["useFullHierarchy"] = false;
		schema["userLevelSchema"] = false;
		schema["isFullHierarchyDesignSchema"] = false;
		schema["forceSave"] = false;
		SetWhenMissing(schema, "body", string.Empty);
		foreach (string list in new[] { "localizableStrings", "optionalProperties" }) {
			SetWhenMissing(schema, list, new JArray());
		}
		foreach (string image in new[] { "smallSvgImage", "largeSvgImage", "titleSvgImage", "dcmSmallSvgImage" }) {
			SetWhenMissing(schema, image, new JObject { ["_isChanged"] = false, ["imageContent"] = null });
		}
		JObject packageJson = schema["package"] as JObject ?? [];
		// The lookup by name can ignore letter case; the compile that follows needs the name as the environment has it.
		string storedName = packageJson["name"]?.ToString();
		packageJson["name"] = string.Equals(storedName, package.Name, StringComparison.OrdinalIgnoreCase)
			? storedName
			: package.Name;
		packageJson["uId"] = package.UId.ToString();
		SetWhenMissing(packageJson, "type", (int)package.Type);
		schema["package"] = packageJson;
		schema["metaData"] = BuildMetaData(schema["uId"], taskName, package.UId, color);
	}

	private static void SetWhenMissing(JObject target, string key, JToken value) {
		if (target[key] is null or { Type: JTokenType.Null }) {
			target[key] = value;
		}
	}

	/// <summary>
	/// Resolves the user task code to create: ensures the target environment's schema-name prefix and
	/// validates that the result is a Latin identifier.
	/// </summary>
	/// <param name="code">Code supplied by the caller.</param>
	/// <returns>The code to write, carrying the environment's schema-name prefix.</returns>
	/// <remarks>
	/// Creatio validates a custom schema's code against the <c>SchemaNamePrefix</c> system setting, and that
	/// value is environment-specific - <c>Usr</c> is only the out-of-the-box default. Hardcoding <c>Usr</c>
	/// here made the command unusable on every environment configured otherwise: clio refused the code the
	/// server demanded, and the server refused the code clio demanded (ENG-104560). An empty setting means
	/// the environment imposes no prefix, so none is applied.
	/// </remarks>
	private const string CodeRuleMessage =
		"A user task code must start with a Latin letter and contain only Latin letters, digits, or "
		+ "underscore.";

	private string ResolveUserTaskCode(string code) {
		string normalizedCode = code?.Trim();
		if (string.IsNullOrWhiteSpace(normalizedCode)) {
			throw new InvalidOperationException("User task code cannot be empty.");
		}

		string schemaNamePrefix = ReadSchemaNamePrefix();
		if (!string.IsNullOrEmpty(schemaNamePrefix)) {
			EnsureSchemaNamePrefixIsUsable(schemaNamePrefix);
			normalizedCode = normalizedCode.StartsWith(schemaNamePrefix, StringComparison.OrdinalIgnoreCase)
				// Re-canonicalize casing: code 'usrMyTask' with prefix 'Usr' becomes 'UsrMyTask'.
				? schemaNamePrefix + normalizedCode[schemaNamePrefix.Length..]
				: schemaNamePrefix + normalizedCode;
		}

		if (!IsUsableSchemaCode(normalizedCode)) {
			throw new InvalidOperationException($"User task code '{normalizedCode}' is invalid. {CodeRuleMessage}");
		}

		// Runs AFTER the identifier check, and the order is load-bearing: Length counts UTF-16 code units,
		// which only equals "characters the column stores" once the value is proven pure ASCII. Hoisting
		// this up to fail faster would measure an astral-plane code at double its length.
		// Borrowed rather than restated: SysSchema.Name is one column, so one limit. The 251-character
		// refusal ("String or binary data would be truncated", 10.1.725) was measured on the add-package
		// path, not this one - what carries it across is that a process user task schema lands in the same
		// SysSchema.Name column, so the ceiling is the column's, not that command's.
		// It is checked here rather than left to the server because the server cannot refuse it cleanly:
		// ExecuteRemoteCommand creates the schema first and sends the name only in the save that follows,
		// so an over-long code is rejected with a schema already created, and the shortened retry meets the
		// leftover. The bound is the DATABASE column's; the metadata path this command later writes has its
		// own, platform-dependent ceiling that this check does not cover.
		// The resolved value is NOT quoted back. It carries the environment's prefix, so quoting it would
		// put a server-authored run into a diagnostic that the console and an MCP envelope both receive,
		// and neither clamps it - the length, the limit and the two halves to shorten are the diagnosis.
		if (normalizedCode.Length > PackageCreator.MaxSchemaNameLength) {
			throw new InvalidOperationException(
				$"The resolved user task code is {normalizedCode.Length} characters long; Creatio stores a "
				+ $"schema code in SysSchema.Name and accepts at most {PackageCreator.MaxSchemaNameLength}. "
				+ $"Shorten the code, or the environment's {SysSettingCodes.SchemaNamePrefix}.");
		}

		return normalizedCode;
	}

	/// <summary>
	/// Tells whether a value is usable as a Creatio schema code.
	/// </summary>
	/// <param name="value">Candidate code, assumed non-empty.</param>
	/// <returns><see langword="true"/> when Creatio can carry the value as a schema code.</returns>
	/// <remarks>
	/// <see cref="ClioIdentifier"/> owns the identifier pattern for the whole repository. It admits a
	/// leading underscore because a package may be named that way; a schema may not, so that one extra
	/// constraint is layered on top rather than restated as another copy of the pattern.
	/// </remarks>
	private static bool IsUsableSchemaCode(string value) =>
		// Length is tested here, not left to the two callers' own guarantees: a third caller would get an
		// IndexOutOfRangeException out of a validation predicate, and ClioIdentifier already null-checks.
		!string.IsNullOrEmpty(value) && char.IsAsciiLetter(value[0])
		&& ClioIdentifier.IsIdentifierFragment(value);

	/// <summary>
	/// Refuses a schema-name prefix that no user task code can be built from.
	/// </summary>
	/// <param name="schemaNamePrefix">The prefix read from the environment, non-empty.</param>
	/// <exception cref="InvalidOperationException">The prefix cannot begin a schema code.</exception>
	/// <remarks>
	/// The value is the environment's answer, not the caller's input, and until this check existed it was
	/// concatenated unexamined and then interpolated into the failing message verbatim. Two things went
	/// wrong with that. A prefix of <c>2024</c>, <c>_Usr</c> or <c>My-Co</c> made every add-user-task
	/// against that environment fail while BLAMING a code the caller never typed, which sends them to fix
	/// the wrong thing. And the message reaches an MCP envelope an agent reads as its own context, so
	/// arbitrary server-authored text had a path into it - the rule
	/// <c>docs/knowledge/Common/server-prose-never-reaches-a-non-debug-diagnostic-field.md</c> states.
	/// Refusing here fixes both: past this point the only server-authored contribution to any diagnostic
	/// is an <c>[A-Za-z][A-Za-z0-9_]*</c> run shorter than
	/// <see cref="PackageCreator.MaxSchemaNameLength"/>, and the value that failed is fenced as observed
	/// data rather than embedded as prose. The length half of that bound is load-bearing and was missed on
	/// the first pass: the charset alone leaves the SIZE of every later diagnostic to the server, and
	/// <c>[A-Za-z0-9_]</c> still spells a sentence when underscores stand in for spaces.
	/// <para>
	/// It refuses rather than degrading to no prefix the way <see cref="SchemaNamePrefixResolver"/> does.
	/// That resolver serves add-package, which generates locally and can hand back a warned, unprefixed
	/// package; this command's whole effect is a schema the server has to accept, and Creatio refuses a
	/// code that does not start with its own prefix. Proceeding would buy a confusing server-side refusal
	/// instead of a clear local one.
	/// </para>
	/// </remarks>
	private void EnsureSchemaNamePrefixIsUsable(string schemaNamePrefix) {
		// Strictly shorter, not "at most": a prefix that fills the column leaves no room for a code after
		// it, so every call against that environment would instead fail the length check below, which
		// names a resolved code the caller cannot shorten enough to help.
		if (IsUsableSchemaCode(schemaNamePrefix)
			&& schemaNamePrefix.Length < PackageCreator.MaxSchemaNameLength) {
			return;
		}

		throw new InvalidOperationException(
			$"The {SysSettingCodes.SchemaNamePrefix} system setting of {EnvironmentSettings?.Uri} is "
			// Not "(empty)": an empty value never reaches here, so the fallback can only be a value made
			// of characters that do not survive flattening - which is not the same thing as a blank setting.
			+ $"{UntrustedText.Fenced(schemaNamePrefix) ?? "(no printable characters)"}, which cannot begin "
			+ $"a user task code. {CodeRuleMessage} It must also stay under the "
			+ $"{PackageCreator.MaxSchemaNameLength} characters Creatio stores in SysSchema.Name, so that a "
			+ "code fits after it. No user task can be created against this environment until that setting "
			+ "is corrected.");
	}

	/// <summary>
	/// Reads the environment's schema-name prefix, or an empty prefix when this session cannot read
	/// system settings at all.
	/// </summary>
	/// <returns>The configured prefix, or <see cref="string.Empty"/> to impose none.</returns>
	/// <remarks>
	/// An external-access session cannot read the setting: ATF.Repository has no session-cookie
	/// constructor, so <c>BindingsModule.BuildRemoteDataProvider</c> fails closed with
	/// <see cref="NotSupportedException"/> rather than connecting as the wrong identity. add-user-task
	/// served those sessions before clio read this setting at all, so it uses the code exactly as
	/// supplied instead of refusing outright.
	/// </remarks>
	private string ReadSchemaNamePrefix() {
		if (!string.IsNullOrEmpty(EnvironmentSettings?.ExternalAccessToken)) {
			Logger.WriteWarning(
				"The SchemaNamePrefix system setting cannot be read on an external-access session, so the "
				+ "user task code is used exactly as supplied. Supply a code that already carries the "
				+ "environment's schema-name prefix.");
			return string.Empty;
		}

		return SysSettingCodes.ReadSchemaNamePrefix(_sysSettingsManagerFactory(EnvironmentSettings));
	}

	private PackageDescriptor ResolvePackage(string packageName, bool hasWorkspace) {
		return (hasWorkspace ? FindWorkspacePackage(packageName) : null) ?? QueryPackage(packageName);
	}

	private PackageDescriptor FindWorkspacePackage(string packageName) {
		string packageDescriptorPath =
			PackageUtilities.BuildPackageDescriptorPath(_workspacePathBuilder.BuildPackagePath(packageName));
		if (!_fileSystem.ExistsFile(packageDescriptorPath)) {
			return null;
		}
		return _jsonConverter.DeserializeObjectFromFile<PackageDescriptorDto>(packageDescriptorPath)?.Descriptor
			?? throw new InvalidOperationException(
				$"Package '{packageName}' has an invalid descriptor at '{packageDescriptorPath}'.");
	}

	private PackageDescriptor QueryPackage(string packageName) {
		string uId;
		string error;
		try {
			(uId, error) = PageSchemaMetadataHelper.QueryPackageUId(ApplicationClient, _serviceUrlBuilder, packageName,
				RequestTimeout);
		} catch (AggregateException exception) when (SchemaDesignerHelper.IsTransportFailure(exception)) {
			// The Creatio client reads Task.Result, so a lost connection arrives wrapped, and the query does not unwrap it.
			throw new InvalidOperationException($"Package '{packageName}' could not be looked up, because the environment "
				+ $"did not answer ({exception.GetBaseException().GetType().Name}). Nothing was created: check the "
				+ "connection and repeat the call.");
		}
		return error is null
			? new PackageDescriptor { Name = packageName, UId = Guid.Parse(uId) }
			: throw new InvalidOperationException(error);
	}

	// Creatio lets a user task and a C# source-code schema share a name. clio must not create such a pair: get-schema and
	// update-schema take the source-code schema first, so a repair of the task's code would overwrite that schema.
	private void RequireNameWithoutSourceCodeSchema(string taskName) {
		SchemaResolveResult sourceCode;
		try {
			sourceCode = SchemaDesignerHelper.ResolveSchemaUId(ApplicationClient, _serviceUrlBuilder, taskName,
				SchemaDesignerKind.SourceCode, RequestTimeout);
		} catch (Exception exception) when (SchemaDesignerHelper.IsTransportFailure(exception)) {
			throw new InvalidOperationException($"The name '{taskName}' could not be checked, because the environment did not "
				+ $"answer ({exception.GetBaseException().GetType().Name}). Nothing was created: check the connection and "
				+ "repeat the call.");
		}
		if (sourceCode.IsNotFound) {
			return;
		}
		throw new InvalidOperationException(sourceCode.Error is null
			? $"A C# source-code schema named '{taskName}' already exists. Nothing was created: choose another code, because "
				+ "get-schema and update-schema would read and change that schema instead of the user task."
			: $"The name '{taskName}' could not be checked. Nothing was created. {sourceCode.Error}");
	}

	private static string BuildMetaData(JToken schemaUId, string schemaName, Guid packageUId, string color) =>
		new JObject {
			["metaData"] = new JObject {
				["schema"] = new JObject {
					["managerName"] = SchemaDesignerKind.UserTask.ManagerName,
					["uId"] = schemaUId?.DeepClone(),
					["name"] = schemaName,
					["methods"] = new JArray(),
					["localizableStrings"] = new JArray(),
					["usings"] = new JArray(),
					["packageUId"] = packageUId.ToString(),
					["parameters"] = new JArray(),
					["color"] = color
				}
			}
		}.ToString(Newtonsoft.Json.Formatting.None);
}

internal sealed class LocalizableStringDto {
	[JsonPropertyName("cultureName")]
	public string CultureName { get; set; }

	[JsonPropertyName("value")]
	public string Value { get; set; }
}

internal sealed class UserTaskParameterDto {
	[JsonPropertyName("uId")]
	public Guid UId { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("caption")]
	public List<LocalizableStringDto> Caption { get; set; }

	[JsonPropertyName("itemProperties")]
	public List<UserTaskParameterDto> ItemProperties { get; set; }

	[JsonPropertyName("type")]
	public int Type { get; set; }

	[JsonPropertyName("value")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string Value { get; set; }

	[JsonPropertyName("lookup")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public Guid? ReferenceSchemaUId { get; set; }

	[JsonPropertyName("schema")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string ReferenceSchemaName { get; set; }

	[JsonPropertyName("required")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? Required { get; set; }

	[JsonPropertyName("resulting")]
	public bool Resulting { get; set; }

	[JsonPropertyName("containsPerformerId")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? ContainsPerformerId { get; set; }

	[JsonPropertyName("lazyLoad")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? LazyLoad { get; set; }

	[JsonPropertyName("serializable")]
	public bool Serializable { get; set; }

	[JsonPropertyName("copyValue")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public bool? CopyValue { get; set; }

	[JsonPropertyName("direction")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? Direction { get; set; }

	[JsonPropertyName("icon")]
	public string Icon { get; set; }
}

internal sealed record UserTaskParameterTypeDefinition(int TypeId, string Icon);

internal sealed record UserTaskParameterItemDefinition(string ParentParameterName, UserTaskParameterDto Parameter);

internal static class UserTaskSchemaSupport {
	private const string TextIcon = "data-type-text-icon.svg";

	/// <summary>Tells whether a workspace takes part in the call, and points the path builder at a named one.</summary>
	/// <param name="workspacePathBuilder">Workspace path builder.</param>
	/// <param name="workspacePath">Workspace the caller named, if any.</param>
	/// <param name="allowCurrentDirectory">
	/// Whether the current directory may be the workspace. Not for an MCP call: the directory of a server process
	/// says nothing about the caller.
	/// </param>
	/// <exception cref="InvalidOperationException">The named folder is not a workspace.</exception>
	internal static bool UseWorkspace(IWorkspacePathBuilder workspacePathBuilder, string workspacePath,
		bool allowCurrentDirectory) {
		if (string.IsNullOrWhiteSpace(workspacePath)) {
			return allowCurrentDirectory && workspacePathBuilder.IsWorkspace;
		}

		workspacePathBuilder.RootPath = workspacePath.Trim();
		return workspacePathBuilder.IsWorkspace
			? true
			: throw new InvalidOperationException(
				$"'{workspacePath.Trim()}' is not a clio workspace. Pass the workspace root, or leave the path out: it is "
				+ "needed only to store parameter directions.");
	}

	/// <summary>Picks the typed definitions when the caller gave them, else parses the text ones.</summary>
	internal static IReadOnlyList<UserTaskParameterDefinition> GetDefinitions(
		IReadOnlyList<UserTaskParameterDefinition> typed, IEnumerable<string> texts) =>
		typed ?? [.. (texts ?? []).Select(UserTaskParameterDefinition.Parse)];

	/// <summary>Warns that the platform has no place for the direction of a list item.</summary>
	internal static void WarnItemDirections(ILogger logger, IEnumerable<UserTaskParameterDefinition> itemDefinitions) {
		string names = string.Join(", ", itemDefinitions
			.Where(item => ReadDirection(item) is { } direction && direction != VariableDirection)
			.Select(item => item.Values.GetValueOrDefault("code")));
		if (names.Length > 0) {
			logger.WriteWarning($"The direction of list items is not stored ({names}): they are saved as Variable, which "
				+ "maps both ways.");
		}
	}

	/// <summary>Warns when more than one parameter of the task is marked as its result.</summary>
	/// <remarks>
	/// The platform reads the ONE result of an element and throws when it finds two. clio cannot clear the flag of an
	/// existing parameter, so the text names the way that works.
	/// </remarks>
	internal static void WarnSeveralResults(ILogger logger, string taskName, JArray parameters) {
		string[] names = parameters.OfType<JObject>()
			.Where(parameter => parameter["resulting"]?.Value<bool?>() == true)
			.Select(parameter => parameter["name"]?.ToString())
			.ToArray();
		if (names.Length > 1) {
			logger.WriteWarning($"User task '{taskName}' has more than one resulting parameter ({string.Join(", ", names)}). "
				+ "Creatio accepts one: a process that has a condition after this task is refused. Keep resulting on one "
				+ "parameter at most; every output can be mapped without it. To clear it on an existing parameter, remove and "
				+ "add that parameter in one call, then map it again in the processes that use the task.");
		}
	}

	/// <summary>Converts requested values to the JSON of the designer service.</summary>
	/// <remarks>The text of a value is kept: a title that looks like a date must not become one.</remarks>
	internal static JArray ToJson<T>(IEnumerable<T> values) {
		using Newtonsoft.Json.JsonTextReader reader = new(new System.IO.StringReader(JsonSerializer.Serialize(values))) {
			DateParseHandling = Newtonsoft.Json.DateParseHandling.None
		};
		return JArray.Load(reader);
	}

	private const int CompositeSerializableListTypeId = 39;
	private const int FileTypeId = 41;
	private const int VariableDirection = 2;
	private const string OtherIcon = "data-type-other-icon.svg";

	private static readonly string[] SupportedParameterTypeNames = [
		"Boolean",
		"Date",
		"DateTime",
		"File (list items only)",
		"Float",
		"Guid",
		"Integer",
		"Lookup",
		"Money",
		"Unique identifier",
		"Serializable list of composite values",
		"Text",
		"Unlimited text",
		"Time"
	];

	private static readonly Dictionary<string, UserTaskParameterTypeDefinition> SupportedParameterTypes =
		new(StringComparer.OrdinalIgnoreCase) {
			["Boolean"] = new(12, "data-type-boolean-icon.svg"),
			["Bool"] = new(12, "data-type-boolean-icon.svg"),
			["Date"] = new(8, "data-type-date-icon.svg"),
			["DateTime"] = new(7, "data-type-datetime-icon.svg"),
			["Float"] = new(5, "data-type-float1-icon.svg"),
			["Double"] = new(5, "data-type-float1-icon.svg"),
			["Guid"] = new(0, "data-type-guid-icon.svg"),
			["Unique identifier"] = new(0, "data-type-guid-icon.svg"),
			["UniqueIdentifier"] = new(0, "data-type-guid-icon.svg"),
			["File"] = new(FileTypeId, OtherIcon),
			["Integer"] = new(4, "data-type-integer-icon.svg"),
			["Int"] = new(4, "data-type-integer-icon.svg"),
			["Lookup"] = new(10, "data-type-lookup-icon.svg"),
			["Money"] = new(6, "data-type-currency-icon.svg"),
			["Decimal"] = new(6, "data-type-currency-icon.svg"),
			["Serializable list of composite values"] = new(CompositeSerializableListTypeId, OtherIcon),
			["SerializableListOfCompositeValues"] = new(CompositeSerializableListTypeId, OtherIcon),
			["SerializableCompositeValueList"] = new(CompositeSerializableListTypeId, OtherIcon),
			["CompositeValueList"] = new(CompositeSerializableListTypeId, OtherIcon),
			["Text"] = new(1, TextIcon),
			["String"] = new(1, TextIcon),
			["Unlimited text"] = new(29, TextIcon),
			["MaxSizeText"] = new(29, TextIcon),
			["Time"] = new(9, "data-type-time-icon.svg")
		};

	private static readonly string[] SupportedDirectionNames = [
		"In",
		"Out",
		"Variable"
	];

	private static readonly Dictionary<string, int> SupportedDirections =
		new(StringComparer.OrdinalIgnoreCase) {
			["0"] = 0,
			["In"] = 0,
			["1"] = 1,
			["Out"] = 1,
			["2"] = 2,
			["Variable"] = 2
		};

	private static readonly JsonSerializerOptions SerializerOptions = new() {
		PropertyNameCaseInsensitive = true
	};

	internal static List<UserTaskParameterDto> BuildParameters(string culture, string taskName,
		IEnumerable<UserTaskParameterDefinition> parameterDefinitions,
		Func<string, UserTaskLookupSchema> lookupSchemaResolver = null) {
		var parameters = new List<UserTaskParameterDto>();
		var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (UserTaskParameterDefinition parameterDefinition in parameterDefinitions) {
			UserTaskParameterDto parameter = ParseParameter(culture, parameterDefinition, lookupSchemaResolver,
				isCompositeListItem: false);
			EnsureCanNameAProperty(parameter.Name, taskName);
			if (!parameterNames.Add(parameter.Name)) {
				throw new InvalidOperationException(
					$"Parameter '{parameter.Name}' is defined more than once. Parameter names must be unique.");
			}

			parameters.Add(parameter);
		}

		return parameters;
	}

	/// <summary>
	/// Collects the directions that have to be stored separately, keyed by parameter name. Variable is left out: it is
	/// what the platform stores anyway.
	/// </summary>
	internal static Dictionary<string, int> ExtractStoredDirections(
		IEnumerable<UserTaskParameterDefinition> parameterDefinitions) {
		var directions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (UserTaskParameterDefinition parameterDefinition in parameterDefinitions) {
			if (ReadDirection(parameterDefinition) is { } direction && direction != VariableDirection) {
				directions[GetRequiredValue(parameterDefinition, "code").Trim()] = direction;
			}
		}

		return directions;
	}

	internal static List<UserTaskParameterItemDefinition> BuildParameterItems(string culture,
		IEnumerable<UserTaskParameterDefinition> itemDefinitions,
		Func<string, UserTaskLookupSchema> lookupSchemaResolver = null) =>
		[.. itemDefinitions.Select(definition => new UserTaskParameterItemDefinition(
			GetRequiredValue(definition, "parent").Trim(),
			ParseParameter(culture, definition, lookupSchemaResolver, isCompositeListItem: true)))];

	internal static void AttachParameterItems(JArray parameters,
		IEnumerable<UserTaskParameterItemDefinition> parameterItems) {
		foreach (UserTaskParameterItemDefinition parameterItem in parameterItems) {
			List<JObject> matchingParents = [.. FindParametersByName(parameters, parameterItem.ParentParameterName)];
			if (matchingParents.Count == 0) {
				throw new InvalidOperationException(
					$"Composite list parameter '{parameterItem.ParentParameterName}' was not found.");
			}

			if (matchingParents.Count > 1) {
				throw new InvalidOperationException(
					$"Composite list parameter '{parameterItem.ParentParameterName}' is ambiguous because it appears more than once.");
			}

			JObject parentParameter = matchingParents[0];
			if (parentParameter["type"]?.Value<int>() != CompositeSerializableListTypeId) {
				throw new InvalidOperationException(
					$"Parameter '{parameterItem.ParentParameterName}' is not type=Serializable list of composite values.");
			}

			if (parentParameter["itemProperties"] is not JArray items) {
				parentParameter["itemProperties"] = items = [];
			}

			if (FindByName(items, parameterItem.Parameter.Name) is not null) {
				throw new InvalidOperationException(
					$"Composite list parameter '{parameterItem.ParentParameterName}' already contains item '{parameterItem.Parameter.Name}'.");
			}

			items.Add(ToJson([parameterItem.Parameter])[0]);
		}
	}

	/// <summary>Finds a direct child of a parameter list by name, without case.</summary>
	internal static JObject FindByName(JArray parameters, string parameterName) =>
		parameters.OfType<JObject>().FirstOrDefault(parameter =>
			string.Equals(parameter["name"]?.ToString(), parameterName, StringComparison.OrdinalIgnoreCase));

	internal static List<LocalizableStringDto> BuildLocalizableValues(string culture, string primaryValue,
		IEnumerable<string> additionalValues, bool allowEmptyPrimaryValue) {
		var valuesByCulture = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		if (primaryValue is not null && (allowEmptyPrimaryValue || !string.IsNullOrWhiteSpace(primaryValue))) {
			valuesByCulture[culture] = primaryValue;
		}

		foreach ((string parsedCulture, string parsedValue) in (additionalValues ?? []).Select(ParseLocalization)) {
			valuesByCulture[parsedCulture] = parsedValue;
		}

		return valuesByCulture
			.Select(value => new LocalizableStringDto {
				CultureName = value.Key,
				Value = value.Value
			})
			.ToList();
	}

	internal static (string Culture, string Value) ParseLocalization(string localization) {
		if (string.IsNullOrWhiteSpace(localization)) {
			throw new ArgumentException("Localization value cannot be empty.", nameof(localization));
		}

		int separatorIndex = localization.IndexOf('=');
		if (separatorIndex < 0) {
			separatorIndex = localization.IndexOf(':');
		}

		if (separatorIndex <= 0) {
			throw new ArgumentException(
				$"Localization '{localization}' must be in '<culture>=<value>' format.",
				nameof(localization));
		}

		string culture = localization[..separatorIndex].Trim();
		string value = localization[(separatorIndex + 1)..].Trim();

		if (string.IsNullOrWhiteSpace(culture)) {
			throw new ArgumentException(
				$"Localization '{localization}' must contain a culture name.",
				nameof(localization));
		}

		return (culture, value);
	}

	internal static T Deserialize<T>(string json, string operation) {
		T result = JsonSerializer.Deserialize<T>(json, SerializerOptions);
		return result ?? throw new InvalidOperationException($"{operation} returned an empty response.");
	}

	private static UserTaskParameterDto ParseParameter(string culture, UserTaskParameterDefinition definition,
		Func<string, UserTaskLookupSchema> lookupSchemaResolver, bool isCompositeListItem) {
		string name = GetRequiredValue(definition, "code");
		string title = GetRequiredValue(definition, "title");
		string typeName = GetRequiredValue(definition, "type");
		UserTaskParameterTypeDefinition parameterType = ResolveParameterType(typeName);
		if (parameterType.TypeId == FileTypeId && !isCompositeListItem) {
			// The platform saves a top-level file parameter, and the generated class then breaks the build.
			throw new InvalidOperationException(
				$"Parameter '{name.Trim()}' cannot have type File: a file parameter breaks the build of the configuration. "
				+ "Use a parameter of type 'Serializable list of composite values' with a File item, also for one file.");
		}

		int direction = ReadDirection(definition) ?? VariableDirection;
		bool isLookup = string.Equals(typeName.Trim(), "Lookup", StringComparison.OrdinalIgnoreCase);
		bool isCompositeSerializableList = parameterType.TypeId == CompositeSerializableListTypeId;
		UserTaskLookupSchema lookupSchema = ResolveLookupSchema(definition, isLookup, lookupSchemaResolver);
		bool defaultSerializable = !(isCompositeListItem || isCompositeSerializableList);

		return new UserTaskParameterDto {
			UId = Guid.NewGuid(),
			Name = name.Trim(),
			Caption = [
				new LocalizableStringDto {
					CultureName = culture,
					Value = title
				}
			],
			ItemProperties = [],
			Type = parameterType.TypeId,
			ReferenceSchemaUId = lookupSchema?.UId,
			ReferenceSchemaName = null,
			Required = ReadBoolean(definition, "required"),
			Resulting = ReadBoolean(definition, "resulting") ?? false,
			ContainsPerformerId = ReadBoolean(definition, "containsPerformerId"),
			LazyLoad = ReadBoolean(definition, "lazyLoad"),
			Serializable = ReadBoolean(definition, "serializable") ?? defaultSerializable,
			CopyValue = ReadBoolean(definition, "copyValue"),
			Direction = direction,
			Icon = parameterType.Icon
		};
	}

	/// <summary>
	/// Refuses a parameter code that cannot name a property. The platform saves a dot, a reserved word and the name of
	/// the task itself, writes the code as it is into the generated class, and the build of the whole configuration
	/// then fails.
	/// </summary>
	private static void EnsureCanNameAProperty(string code, string taskName) {
		if (string.Equals(code, taskName, StringComparison.Ordinal)) {
			throw new InvalidOperationException(
				$"Parameter code '{code}' is the name of the user task. A property cannot have the name of its class, so "
				+ "the build of the configuration would fail. Use another code.");
		}

		if (ClioIdentifier.IsIdentifierFragment(code) && !ClioIdentifier.IsReservedWord(code)) {
			return;
		}

		string advice = code.Contains('.')
			? " To add a field to a list, add an item to the parameter of type "
				+ "'Serializable list of composite values' instead."
			: string.Empty;
		throw new InvalidOperationException(
			$"Parameter code '{code}' cannot name a property of the generated class. Use Latin letters, digits and "
			+ $"underscores, do not start with a digit, and do not use a reserved word of C#.{advice}");
	}

	private static IEnumerable<JObject> FindParametersByName(JArray parameters, string parameterName) {
		foreach (JObject parameter in parameters.OfType<JObject>()) {
			if (string.Equals(parameter["name"]?.ToString(), parameterName, StringComparison.OrdinalIgnoreCase)) {
				yield return parameter;
			}

			foreach (JObject nested in FindParametersByName(parameter["itemProperties"] as JArray ?? [], parameterName)) {
				yield return nested;
			}
		}
	}

	private static UserTaskLookupSchema ResolveLookupSchema(UserTaskParameterDefinition definition, bool isLookup,
		Func<string, UserTaskLookupSchema> lookupSchemaResolver) {
		bool hasLookup = definition.Values.TryGetValue("lookup", out string lookupValue)
			&& !string.IsNullOrWhiteSpace(lookupValue);
		if (!isLookup) {
			if (hasLookup) {
				throw new InvalidOperationException(
					$"Parameter definition '{definition.Label}' can only use 'lookup' when type=Lookup.");
			}

			return null;
		}

		if (!hasLookup) {
			throw new InvalidOperationException(
				$"Lookup parameter definition '{definition.Label}' must include a non-empty 'lookup' value.");
		}

		if (lookupSchemaResolver is null) {
			throw new InvalidOperationException(
				$"Lookup parameter definition '{definition.Label}' requires a lookup schema resolver.");
		}

		return lookupSchemaResolver(lookupValue.Trim());
	}

	private static string GetRequiredValue(UserTaskParameterDefinition definition, string key) {
		if (!definition.Values.TryGetValue(key, out string value) || string.IsNullOrWhiteSpace(value)) {
			throw new InvalidOperationException(
				$"Parameter definition '{definition.Label}' must include a non-empty '{key}' value.");
		}

		return value;
	}

	private static bool? ReadBoolean(UserTaskParameterDefinition definition, string key) {
		if (!definition.Values.TryGetValue(key, out string value)) {
			return null;
		}

		return bool.TryParse(value, out bool parsedValue)
			? parsedValue
			: throw new InvalidOperationException(
				$"Parameter definition '{definition.Label}' has invalid boolean value '{value}' for '{key}'.");
	}

	private static int? ReadDirection(UserTaskParameterDefinition definition) =>
		definition.Values.TryGetValue("direction", out string value) && !string.IsNullOrWhiteSpace(value)
			? ParseDirection(value, definition.Label)
			: null;

	internal static int ParseDirection(string value, string context) {
		string normalizedValue = value?.Trim();
		if (!string.IsNullOrWhiteSpace(normalizedValue) && SupportedDirections.TryGetValue(normalizedValue, out int direction)) {
			return direction;
		}

		throw new InvalidOperationException(
			$"Parameter definition '{context}' has invalid direction '{value}'. Supported values: {string.Join(", ", SupportedDirectionNames)} or 0, 1, 2.");
	}

	private static UserTaskParameterTypeDefinition ResolveParameterType(string typeName) {
		if (SupportedParameterTypes.TryGetValue(typeName.Trim(), out UserTaskParameterTypeDefinition parameterType)) {
			return parameterType;
		}

		throw new InvalidOperationException(
			$"Unsupported parameter type '{typeName}'. Supported types: {string.Join(", ", SupportedParameterTypeNames)}.");
	}
}
