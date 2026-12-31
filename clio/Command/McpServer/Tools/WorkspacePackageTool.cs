using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool for workspace package creation.
/// </summary>
public class WorkspacePackageTool(
	AddPackageCommand addPackageCommand,
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<AddPackageOptions>(addPackageCommand, logger, commandResolver, passthroughGuard: passthroughGuard) {
	internal const string AddPackageToolName = "add-package";

	/// <summary>
	/// Adds a package to the specified workspace and optionally bootstraps follow-up configuration download.
	/// </summary>
	[McpServerTool(Name = AddPackageToolName, ReadOnly = false, Destructive = false, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Adds a package to a specified local workspace.
				 
				 The workspace path is required because the command updates local workspace state and may
				 trigger follow-up configuration download behavior. When `build-zip-path` is omitted, the
				 follow-up flow may need the requested environment to download configuration from Creatio.
				 Read get-guidance name=localizable-values before using or extending localization primitives
				 generated with `as-app`.
				 Without `as-app` the package has no compilable schema, so on Creatio 10.0.0.636 or later a
				 target-side compile skips it: read get-guidance name=assembly-package before pushing it.
				 With `as-app`, the generated source-code schema is prefixed with the target environment's
				 SchemaNamePrefix system setting; Creatio refuses a schema whose code does not start with it.
				 Pass `environment-name` so that value can be read, or `schema-name-prefix` to set it without
				 contacting Creatio. An EMPTY `schema-name-prefix` deliberately generates NO prefix and is
				 warned about in execution-log-messages, so omit the argument rather than sending an empty
				 string. With neither, the schema is generated unprefixed and a warning is logged.
				 """)]
	public CommandExecutionResult AddPackage(
		[Description("add-package parameters")] [Required] AddPackageArgs args
	) {
		AddPackageOptions options = new() {
			Name = args.Name,
			AsApp = args.AsApp ?? false,
			SchemaNamePrefix = args.SchemaNamePrefix,
			BuildZipPath = args.BuildZipPath,
			Environment = args.EnvironmentName,
			WorkspacePath = args.WorkspacePath
		};
		// The command switches the process working directory to the workspace. Calls that work on different sites do
		// not share a tenant lock, so the global one keeps them out of each other's workspace; see CwdLock.
		return ExecuteUnderTenantLock(options, () => {
			lock (McpToolExecutionLock.CwdLock) {
				return InternalExecute<AddPackageCommand>(options);
			}
		});
	}
}

/// <summary>
/// MCP tool for workspace test project creation.
/// </summary>
public class CreateTestProjectTool(
	CreateTestProjectCommand createTestProjectCommand,
	ILogger logger,
	IToolCommandResolver commandResolver)
	: BaseTool<CreateTestProjectOptions>(createTestProjectCommand, logger, commandResolver) {
	internal const string ToolName = "new-test-project";

	/// <summary>
	/// Creates a new test project for a package in the specified workspace.
	/// </summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false,
		OpenWorld = false)]
	// InProcess (the inventory's file-level heuristic said worker, and §4 pre-flagged this row):
	// CreateTestProjectCommand.Execute only writes templates and solution files. The
	// environment-name argument exists because the options inherit EnvironmentOptions; nothing on the path
	// holds an IApplicationClient, so the call can never block on Creatio.
	[McpToolExecution(
		Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Creates a new unit test project for a package in the specified local workspace.
				 
				 The workspace path is required because the command generates files under that workspace and
				 registers the test project in tests/UnitTests.slnx and MainSolution.slnx.
				 Existing project and fixture files are preserved; rerun to repair missing solution entries.
				 Use this scaffold before writing test cases; do not create a separate test project or harness.
				 """)]
	public CommandExecutionResult CreateTestProject(
		[Description("new-test-project parameters")] [Required] CreateTestProjectArgs args
	) {
		CreateTestProjectOptions options = new() {
			PackageName = args.PackageName,
			Environment = args.EnvironmentName,
			WorkspacePath = args.WorkspacePath
		};
		return InternalExecute<CreateTestProjectCommand>(options);
	}
}

/// <summary>MCP tool for creating a portable Creatio integration-test project.</summary>
public class CreateIntegrationTestProjectTool(
	CreateIntegrationTestProjectCommand command,
	ILogger logger)
	: BaseTool<CreateIntegrationTestProjectOptions>(command, logger) {
	internal const string ToolName = "new-integration-test-project";

	/// <summary>Creates a scenario-neutral integration-test project in a local clio workspace.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false,
		Idempotent = false, OpenWorld = false)]
	// InProcess (the inventory's file-level heuristic said worker): CreateIntegrationTestProjectOptions does
	// not inherit EnvironmentOptions, the tool takes no IToolCommandResolver and the generated project is
	// deliberately independent of the clio environment registry — nothing here resolves an environment.
	[McpToolExecution(
		Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
		Creates a portable NUnit, ATF.Repository, FluentAssertions, and Allure integration-test project.
		Read get-guidance name=integration-testing before adding scenario-specific tests. The generated
		project accepts Creatio URL, runtime, and password or access-token authentication from NUnit
		parameters or environment variables and does not depend on a local clio environment registry.
		Registers the project in tests/IntegrationTests.slnx and MainSolution.slnx.
		Use this scaffold before writing test cases; do not create a separate test project or harness.
		""")]
	public CommandExecutionResult Create(
		[Description("new-integration-test-project parameters")] [Required] CreateIntegrationTestProjectArgs args) {
		CreateIntegrationTestProjectOptions options = new() {
			PackageName = args.PackageName,
			TargetFramework = args.TargetFramework ?? "net10.0",
			WorkspacePath = args.WorkspacePath
		};
		return InternalExecute(options);
	}
}

/// <summary>
/// Arguments for the <c>add-package</c> MCP tool.
/// </summary>
public record AddPackageArgs(
	[property:JsonPropertyName("name")]
	[Description("Package name, 1 to 70 characters, starting with a letter or non-lone underscore and containing only letters, digits, and underscores")]
	[Required]
	string Name,

	[property:JsonPropertyName("workspace-path")]
	[Description("Absolute path to the local workspace")]
	[Required]
	string WorkspacePath,

	[property:JsonPropertyName("environment-name")]
	[Description("Creatio environment name used for follow-up download when needed")]
	string EnvironmentName = null,

	[property:JsonPropertyName("as-app")]
	[Description("Whether to create an application descriptor, backend localization schema, and injectable LocalizableString adapter")]
	bool? AsApp = null,

	[property:JsonPropertyName("build-zip-path")]
	[Description("Path to a Creatio zip file or extracted directory to get configuration from")]
	string BuildZipPath = null,

	[property:JsonPropertyName("schema-name-prefix")]
	[Description("Prefix for schemas generated by as-app. Omit to read SchemaNamePrefix from environment-name; an empty value deliberately generates no prefix")]
	string SchemaNamePrefix = null
);

/// <summary>
/// Arguments for the <c>new-test-project</c> MCP tool.
/// </summary>
public record CreateTestProjectArgs(
	[property:JsonPropertyName("package-name")]
	[Description("Workspace package name")]
	[Required]
	string PackageName,

	[property:JsonPropertyName("workspace-path")]
	[Description("Absolute path to the local workspace")]
	[Required]
	string WorkspacePath,

	[property:JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[property:Required]
	string EnvironmentName
);

/// <summary>Arguments for the <c>new-integration-test-project</c> MCP tool.</summary>
public record CreateIntegrationTestProjectArgs(
	[property: JsonPropertyName("package-name"), Description("Workspace package name"), Required]
	string PackageName,
	[property: JsonPropertyName("workspace-path"), Description("Absolute path to the local workspace"), Required]
	string WorkspacePath,
	[property: JsonPropertyName("target-framework"), Description("Generated project target framework; defaults to net10.0")]
	string TargetFramework = null);
