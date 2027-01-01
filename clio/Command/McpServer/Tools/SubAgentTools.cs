using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Clio.Command.SubAgentDesigner;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>Creates a Workflows-mode Creatio.ai Sub-agent, as the Sub-agent page creates one.</summary>
[McpServerToolType]
public sealed class CreateSubAgentTool(IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) {

	internal const string ToolName = "create-sub-agent";

	internal const string ValidHint = "Valid: environment-name, package-name, code, caption, prompt, description, "
		+ "status, inputs, outputs, culture.";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Creates a Workflows Sub-agent. It is the Creatio.ai Sub-agent with Where to use = Workflows, the kind a business process calls with the Call Creatio.ai element, exactly as the Sub-agent page creates one (the designer's own service, its default rights included). Prompt agents (chat) Sub-agents are out of scope.

				 Needs an explicit writable package-name, a code with the environment's schema-name prefix that no schema uses in any package, a caption, the prompt and a description the model reads to decide when the Sub-agent applies. Inputs and outputs take the types the page offers (a collection for inputs only); a bare 'Text' is refused as ambiguous, and so is a parameter name the Call Creatio.ai element uses (ExecutionStatus, ErrorMessage, ResponseText, Files1 and the like). A caption equal to another Active or In development Workflows Sub-agent's, in any active culture, is refused because it breaks the element's Sub-agent list. Status defaults to Active; In development is saved with a notice when the CanDevelopAISkills operation is missing. Every check runs before the first write. Returns the Sub-agent as it reads back: code, UId, package, caption, status, mode, inputs and outputs.
				 """)]
	/// <summary>Creates a Workflows Sub-agent in the environment the arguments name.</summary>
	/// <param name="args">What to create.</param>
	/// <returns>The Sub-agent as it reads back, or why nothing was created.</returns>
	public SubAgentResult CreateSubAgent(
		[Description("Parameters: environment-name, package-name, code, caption, prompt, description (required); status, inputs, outputs, culture (optional)")]
		[Required]
		CreateSubAgentArgs args) =>
		SubAgentToolRunner.Run(commandResolver, passthroughGuard, args?.EnvironmentName, args?.ExtensionData, ValidHint,
			designer => designer.Create(args));
}

/// <summary>Changes a Workflows-mode Creatio.ai Sub-agent: read, merge the fields sent, save the whole schema.</summary>
[McpServerToolType]
public sealed class ModifySubAgentTool(IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) {

	internal const string ToolName = "modify-sub-agent";

	internal const string ValidHint = "Valid: environment-name, code, package-name, caption, prompt, description, "
		+ "status, inputs, outputs, culture.";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Changes a Workflows Sub-agent. The Creatio.ai Sub-agent is found by code; changes caption, prompt, description, status, inputs or outputs. The stored Sub-agent is read, only the fields sent are changed, and the whole Sub-agent is saved, so its Where to use, LLM model, JSON response schema and other settings stay. prompt and description replace the stored text whole, and inputs and outputs are complete lists: a stored parameter left out is removed, [] removes all, an omitted list keeps them; a listed parameter without type keeps its stored type. outputs are refused for a Sub-agent that answers with a JSON structure. Read the Sub-agent with get-sub-agent first.

				 A Sub-agent in a read-only package (Creatio's or another vendor's) is changed as the Sub-agent page changes it: through a replacement in the writable package-name (an existing replacement there is updated), which every caller then runs, and which makes that package depend on the product package, or on the package of a replacement already there; the answer names the dependency the save added and how to undo the change. When the change touches inputs or outputs, changes the status or goes through a replacement, the answer lists every process version whose Call Creatio.ai elements call it (package, version, active, writable), so the callers can be checked with describe-business-process and re-synced; get-sub-agent lists them before the change. Caption, In development and list rules are those of create-sub-agent.
				 """)]
	/// <summary>Changes a Workflows Sub-agent in the environment the arguments name.</summary>
	/// <param name="args">What to change.</param>
	/// <returns>The Sub-agent as it reads back, its replacement and callers when they apply, or why nothing changed.</returns>
	public SubAgentResult ModifySubAgent(
		[Description("Parameters: environment-name, code (required); package-name, caption, prompt, description, status, inputs, outputs, culture (optional)")]
		[Required]
		ModifySubAgentArgs args) =>
		SubAgentToolRunner.Run(commandResolver, passthroughGuard, args?.EnvironmentName, args?.ExtensionData, ValidHint,
			designer => designer.Modify(args));
}

/// <summary>Reads a Workflows-mode Creatio.ai Sub-agent by code, or lists them, without touching the designer.</summary>
[McpServerToolType]
public sealed class GetSubAgentTool(IToolCommandResolver commandResolver,
	ICredentialPassthroughToolGuard passthroughGuard = null) {

	internal const string ToolName = "get-sub-agent";

	internal const string ValidHint = "Valid: environment-name, code, search, package-name, status.";

	/// <summary>
	/// How long a read by code waits for the callers scan, well inside the MCP read deadline. A scan past it goes on in
	/// the MCP server and fills the cache for the next read; that holds while this tool runs in the server process, not
	/// in a per-call worker (it is not in <c>McpWorkerCohort</c>).
	/// </summary>
	internal static readonly TimeSpan CallerScanBudget = TimeSpan.FromSeconds(60);

	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("""
				 Reads Workflows Sub-agents. With code, returns one Creatio.ai Sub-agent with the values in effect: caption, status, package, whether it is writable, description, prompt, and inputs and outputs with type, caption and description; a Sub-agent in a read-only package also lists its replacements. It also lists the process versions whose Call Creatio.ai elements call it (callers), so the user can weigh a change before it is saved; a first scan on an environment that outlasts 60 seconds leaves callers unknown, with a notice. Read it before modify-sub-agent, whose prompt, description, inputs and outputs replace the stored ones whole.

				 Without code, lists the Workflows Sub-agents (code, caption, status, package, writable, description, inputs and outputs by name and type, the parameters for the first 50 only), filtered by search (text the code or a caption in any culture contains), package-name and status. Reads through DataService only, never through the Sub-agent designer, so it writes nothing to the environment.
				 """)]
	/// <summary>Reads a Sub-agent or lists them in the environment the arguments name.</summary>
	/// <param name="args">The code, or the list filters.</param>
	/// <returns>The Sub-agent, the list, or why nothing was read.</returns>
	public SubAgentReadResult GetSubAgent(
		[Description("Parameters: environment-name (required); code, or the list filters search, package-name, status (optional)")]
		[Required]
		GetSubAgentArgs args) =>
		SubAgentToolRunner.Run<ISubAgentReader, SubAgentReadResult>(commandResolver, passthroughGuard,
			args?.EnvironmentName, args?.ExtensionData, ValidHint, reader => SubAgentReplyBudget.Fit(reader.Get(args, CallerScanBudget)),
			error => new SubAgentReadResult(false, error));
}

/// <summary>Resolves the environment's Sub-agent service and turns a failure into the tool's answer.</summary>
internal static class SubAgentToolRunner {

	/// <summary>Spellings agents use for the code, answered with a rename hint rather than bound.</summary>
	internal static readonly IReadOnlyDictionary<string, string> CodeAliases = WebServiceToolRunner.WithAliases(
		McpToolArgumentSupport.EnvironmentNameAliases,
		("sub-agent-code", "code"), ("subAgentCode", "code"), ("sub_agent_code", "code"),
		("package", "package-name"), ("packageName", "package-name"));

	/// <summary>Refuses unknown arguments, resolves the designer for the environment and runs the action.</summary>
	internal static SubAgentResult Run(IToolCommandResolver resolver,
		ICredentialPassthroughToolGuard passthroughGuard, string environmentName,
		IReadOnlyDictionary<string, JsonElement> extensionData, string validHint,
		Func<ISubAgentDesigner, SubAgentResult> action) =>
		Run(resolver, passthroughGuard, environmentName, extensionData, validHint, action,
			error => new SubAgentResult(false, error));

	/// <summary>Refuses unknown arguments, resolves the service for the environment and runs the action.</summary>
	/// <param name="failed">The answer for a refusal or a failure, from the redacted message.</param>
	internal static TResult Run<TService, TResult>(IToolCommandResolver resolver,
		ICredentialPassthroughToolGuard passthroughGuard, string environmentName,
		IReadOnlyDictionary<string, JsonElement> extensionData, string validHint, Func<TService, TResult> action,
		Func<string, TResult> failed) {
		try {
			WebServiceToolRunner.RejectUnknownArguments(extensionData, validHint, CodeAliases);
			if (passthroughGuard.IsTargetSiteMissing(environmentName)) {
				throw new ArgumentException("environment-name is required.");
			}
			return action(resolver.Resolve<TService>(new EnvironmentOptions { Environment = environmentName }));
		} catch (Exception exception) {
			return failed(SensitiveErrorTextRedactor.Redact(exception.Message));
		}
	}
}
