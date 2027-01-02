using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.ProcessPageUsages;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that returns what <see cref="FindProcessPageUsagesTool"/> returns, with the usages written to a local file.
/// </summary>
/// <remarks>
/// A site can have hundreds of processes with such a step. Inline they take dozens of full replies, which the agent then
/// has to copy to a file itself to count and plan them. A separate tool, because the MCP safety annotations are static.
/// </remarks>
[McpServerToolType]
public sealed class FindProcessPageUsagesToFileTool(FindProcessPageUsagesTool search, IMcpOutputFileWriter fileWriter) {

	internal const string ToolName = "find-process-page-usages-to-file";

	/// <summary>How many unreadable schemas the answer names; the file names all of them.</summary>
	internal const int InlineUnreadable = 20;

	private const string ValidArguments = FindProcessPageUsagesTool.ValidArguments + ", output-file";

	private static readonly JsonSerializerOptions FileOptions = new() {
		WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <summary>Searches the processes and cases of a registered environment and writes the reply to a file.</summary>
	/// <param name="args">The find-process-page-usages arguments plus output-file.</param>
	/// <returns>The reply without its usages, with the path of the file that has them.</returns>
	// ReadOnly and Idempotent are FALSE because the call creates a local file and refuses an existing one.
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
	[McpToolDeclaration(Effect = McpToolEffect.Read,
		RebuildsEnvironment = McpToolEnvironmentImpact.None,
		Scope = McpToolScope.Environment, Connections = McpToolConnections.None,
		Passthrough = McpToolPassthroughClassification.NotApplicable)]
	[McpToolHostPathFact("output-file", Kind = McpHostPathKind.File, Access = McpHostPathAccess.Write)]
	[McpToolExecution(Location = McpToolExecutionLocation.Worker, Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None, BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Saves page steps to a file. Finds the process and case steps that open a page. Takes the find-process-page-usages arguments "
		+ "plus output-file and writes that tool's whole reply there as JSON; the answer is the same reply without usages: "
		+ "step-totals, unreadable-count, the first 20 unreadable-schemas, complete, continue-from and output-file. Use it to list the steps of a whole "
		+ "site, together with active-only: while complete is false, call again with the same arguments, continue-from and a "
		+ "NEW output-file, then join and count the files with a script. output-file is confined to the workspace or the OS "
		+ "temp directory and must not exist yet. Reads the site only.")]
	public ProcessPageUsageResult FindToFile(
		[Description("environment-name, output-file (required) and at least one of page-names, object-names, element-types; "
			+ "active-only, continue-from.")]
		[Required]
		FindProcessPageUsagesToFileArgs args) {
		if (args is null) {
			return new ProcessPageUsageResult(false, "args is required.");
		}
		// The path is checked before the search: a refused path must not cost a scan of up to 45 seconds.
		if (!fileWriter.TryResolve(args.OutputFile, out string path, out string error)) {
			return new ProcessPageUsageResult(false, error);
		}
		ProcessPageUsageResult result = search.Search(args, ValidArguments, null);
		if (!result.Success) {
			return result;
		}
		return fileWriter.TryWriteNew(path, JsonSerializer.SerializeToUtf8Bytes(result, FileOptions), out error)
			? result with {
				Usages = null, UnreadableSchemas = result.UnreadableSchemas?.Take(InlineUnreadable).ToList(), OutputFile = path
			}
			: new ProcessPageUsageResult(false, error);
	}
}

/// <summary>Arguments of <see cref="FindProcessPageUsagesToFileTool"/>.</summary>
public sealed record FindProcessPageUsagesToFileArgs : FindProcessPageUsagesArgs {

	/// <summary>Initializes the arguments; every search argument is as in <see cref="FindProcessPageUsagesArgs"/>.</summary>
	[JsonConstructor]
	public FindProcessPageUsagesToFileArgs(string environmentName, string[] pageNames = null, string[] objectNames = null,
		string[] elementTypes = null, string continueFrom = null, bool activeOnly = false)
		: base(environmentName, pageNames, objectNames, elementTypes, continueFrom, activeOnly) {
	}

	/// <summary>Path the reply is written to.</summary>
	[JsonPropertyName("output-file")]
	[Description("Path of the JSON file, confined to the workspace or the OS temp directory. The file must not exist yet: "
		+ "give every call its own path.")]
	[Required]
	public string OutputFile { get; init; }
}
