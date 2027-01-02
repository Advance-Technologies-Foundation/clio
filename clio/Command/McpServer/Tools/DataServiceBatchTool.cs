using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>Environment-aware native DataService batch adapter.</summary>
[McpServerToolType]
public sealed class DataServiceBatchTool(DataServiceBatchCommand command, ILogger logger, IToolCommandResolver resolver,
	TimeProvider time,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<DataServiceBatchOptions>(command, logger, resolver, passthroughGuard: passthroughGuard) {
	internal const string ToolName = "execute-dataservice-batch";
	/// <summary>Submits a bounded explicit-record batch once.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(Location = McpToolExecutionLocation.Worker, Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None, BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.Progress, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Write 1–100 explicit records through native DataService batching. Continues after item errors; no atomicity guarantee or automatic retry. " +
		"Sends the rows in parts of 20 within clio's response deadline less 5 s (40 s by default and in a worker, at most 100 s): a part with no answer is unknown (the site may still be writing it), the rows after it are failed with \"not sent: part K ...\", and its inserts are read back once by Id. " +
		"Inspect per-item completed/failed/unknown outcomes and read records back before resubmission. Use native sequence enrollment for participant lifecycle changes; read get-guidance name=sequences for sequence work.")]
	public async Task<DataServiceBatchResult> Execute([Required] DataServiceBatchArgs args,
		global::ModelContextProtocol.Server.McpServer server = null,
		RequestContext<CallToolRequestParams> requestContext = null,
		CancellationToken cancellationToken = default) {
		// The budget counts from here: the wait for the tenant lock and the command's setup come off it.
		long entered = time.GetTimestamp();
		if (IsTargetSiteMissing(args.EnvironmentName)) {
			throw new ArgumentException("environment-name is required.");
		}
		// Before the environment is resolved or its lock awaited: a malformed batch needs neither.
		DataServiceBatchService.EnsureKnownKeys(args.Operations ?? []);
		DataServiceBatchOptions options = new() { Environment = args.EnvironmentName };
		// The rows go in parts inside a budget tied to the response deadline (DataServiceBatchService). A progress
		// notification goes out after each part and on the heartbeat between them. A cancelled call sends no further part.
		return await McpProgressHeartbeat.RunWithProgressAsync(
			server,
			requestContext?.Params?.ProgressToken,
			ToolName,
			(Action<string> report) => ExecuteUnderTenantLock(options,
				() => ResolveCommand<DataServiceBatchCommand>(options).ExecuteBatch(args.Operations, report,
					time.GetElapsedTime(entered), cancellationToken)),
			cancellationToken).ConfigureAwait(false);
	}
}

/// <summary>Explicit environment and bounded record writes.</summary>
public sealed record DataServiceBatchArgs(
	[property: JsonPropertyName("environment-name"), Required, Description("Registered Creatio environment.")] string EnvironmentName,
	[property: JsonPropertyName("operations"), Required, MinLength(1), MaxLength(100), Description("Each item: {operation: insert|update|delete, schema-name: object schema name, record-id: nonempty UUID, values: {columnName: {data-value-type: integer, value: scalar or null}}}. Any other key refuses the whole batch before any request. Insert/update require 1–50 values; delete omits values. Update/delete target record-id only; values cannot replace Id. Types: 0 UUID, 1 text (including rich text), 4 integer, 5 float, 6 money, 7 datetime, 8 date, 9 time (7–9: plain string, e.g. 2026-01-31T09:00:00; clio adds JSON quoting), 10 lookup UUID, 12 boolean. Read back affected records before retrying.")] DataServiceBatchOperation[] Operations);
