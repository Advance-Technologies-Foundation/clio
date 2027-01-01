using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool surface for Creatio compilation: full, one package, or the package a business process is in.
/// </summary>
[McpServerToolType]
public sealed class CompileCreatioTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	ICompileOperationRegistry registry)
{
	/// <summary>
	/// Stable MCP tool name for compilation operations.
	/// </summary>
	internal const string CompileCreatioToolName = "compile-creatio";

	/// <summary>The wire name of the one-package scope argument.</summary>
	internal const string PackageNameArgument = "package-name";

	/// <summary>The wire name of the business-process scope argument.</summary>
	internal const string ProcessNameArgument = "process-name";

	/// <summary>The wire name of the argument that builds only what has changed in one package.</summary>
	internal const string ChangedOnlyArgument = "changed-only";

	/// <summary>
	/// Test seam overriding the MCP response deadline passed to
	/// <see cref="McpProgressHeartbeat.RunWithProgressAndDeadlineAsync{TResult}(global::ModelContextProtocol.Server.McpServer, global::ModelContextProtocol.Protocol.ProgressToken?, string, System.Func{TResult}, System.TimeSpan?, CancellationToken, System.TimeSpan?)"/>.
	/// <see langword="null"/> in production (the default <see cref="McpProgressHeartbeat.DefaultResponseDeadline"/> applies);
	/// unit tests set a tiny value to deterministically exercise the deadline-exceeded in-progress branch
	/// without racing the real ceiling.
	/// </summary>
	internal TimeSpan? ResponseDeadlineOverride { get; set; }

	// OrdinalIgnoreCase on purpose: the binder matches names case-insensitively, so 'ProcessName' also misses the
	// hyphen and lands in the bag. Copying EnvironmentNameAliases under Ordinal would drop that spelling's hint.
	private static readonly Dictionary<string, string> LegacyAliases =
		new(McpToolArgumentSupport.EnvironmentNameAliases, StringComparer.OrdinalIgnoreCase) {
			["packageName"] = PackageNameArgument,
			["package_name"] = PackageNameArgument,
			["package"] = PackageNameArgument,
			["processName"] = ProcessNameArgument,
			["process_name"] = ProcessNameArgument,
			["process"] = ProcessNameArgument,
			["changedOnly"] = ChangedOnlyArgument,
			["changed_only"] = ChangedOnlyArgument
		};

	/// <summary>
	/// Compiles Creatio fully, one package, or the package a business process is in, for a registered environment.
	/// </summary>
	[McpServerTool(Name = CompileCreatioToolName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.Sticky,
		OperationFamily = McpToolOperationFamily.ConfigurationBuild,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillExtended,
		RequiresClientRequests = McpToolClientRequests.Progress,
		SharedFileResource = McpToolSharedFileResource.ConfigurationBuild,
		StartsOperation = true)]
	[Description("BEFORE CALLING: compilation is a HEAVY operation that forces a runtime reload affecting EVERY user connected to the environment. Every time (not once per session), first warn the user of that impact and ask whether to compile now or postpone; call this tool ONLY after the user confirms. A repeated or explicit request to compile is NOT itself that confirmation, and a prior in-session warning or answer is NOT standing consent — re-ask before every call, including an identical repeat. If the user postpones, do NOT call this tool — tell them it can be run later. Long-running, may take several minutes; recompiles a registered Creatio environment and forces a runtime reload. Omit both `package-name` and `process-name` to run a full compilation (`clio cc -e ENV_NAME --all`). Provide `package-name` to compile only one package; when that build ends within the MCP response deadline (45 s by default) the call returns its verdict and fails (exit-code 1) with the CSxxxx compiler diagnostics when the C# does not compile, the new code then not loaded. A package compile usually takes longer: the call then answers in-progress with exit-code 0, which is NOT a successful compile - poll compile-status for the exit code and the diagnostics. Provide `process-name` instead to compile the package a business process is in through CrtProcessBuilder 1.6.6.33+: that is the compile a Script Task or process methods saved by create/modify-business-process need, as does any edit of a process the runtime does not interpret, because on Creatio 10.x a `package-name` compile does not pick such a save up and a full one takes about 20 minutes; it answers with the compiler errors, the process's own first, and compiles nothing for an interpreted process without C#. On a .NET (Core) host a successful process-name compile WARNS that the process does not run the compiled code until the application restarts (the running application keeps the assembly it loaded at startup: until then the process runs its previous code, or - never loaded - refuses to start, a signal start left Running in the process log): ask the user - a restart reloads the application for every user - then call restart-by-environment-name, and only then verify on a run. Call only when: (1) C# schemas were added or modified - a business-process save or activation that warns the process cannot run \"until the configuration is compiled\" (C# it carries, or a version the runtime does not interpret) included, and then with `process-name`, except that a warning that the CLASS of a user task is not loaded asks for `package-name` with the package it names, and `changed-only` (the after-save script of a user task is C# of the process: `process-name`) - (2) `set-fsm-mode` has just been toggled, (3) the runtime reports a missing-in-runtime/schema-not-found error, or (4) a culture was just activated in the Languages section (full compile: omit `package-name` and `process-name`). Do NOT call after `create-app`, `update-page`, `sync-pages`, `update-entity-schema`, `create-page`, or any Freedom UI page-body edit — those changes are AMD modules applied at runtime and DDL is handled by `update-entity-schema`. Do NOT decide to compile a business process from a raw status column: never read the raw process record (odata/esq — e.g. `VwSysProcess`) to judge readiness — use `describe-business-process`. A freshly-saved process shows `NeedInstall`, `NeedUpdateSourceCode` and `NeedUpdateStructure` all = true, and NONE of them is a compile trigger (`NeedInstall` is a DB-install marker); inferring `compile` from a column NAME is the trap here. Within a process, compile ONLY when that warning came back - it does for C# YOU authored: a Script Task, process methods, a user task carrying an after-activity-save script (case (1) above), and for any edit of a process the runtime does not interpret - and it speaks for its own call only; everything else in an interpreted process (add/read/modify data, formulas, connections, signals, using an already-compiled user task) runs with no compile. A CUSTOM user-task SCHEMA is a separate obligation: creating or changing one needs a compile, `package-name` with `changed-only`, and until then a save that adds or changes an element on a NEW task warns, an element it did not touch does not (check `classLoaded` with `get-user-task-signature`), and a process on a CHANGED task runs its previous code without a warning. Long-running: streams notifications/progress while compiling. If the MCP response deadline is reached first, returns exit-code 0 with an in-progress note carrying an operation-id and started-utc — the compile has not finished, and the note does not say whether the environment has begun it; do NOT retry, poll compile-status instead. If YOUR client stops waiting first (for example 'Request timed out'), the compile may still be running too: do NOT call compile-creatio again — poll compile-status with the same environment-name. " + CompileStatusTool.HistoryAvailability + " If it answers not-found, it lists the environment's newest compilation-history rows with the time each finished - " + CompileStatusTool.HistoryRuleSummary)]
	public async Task<CommandExecutionResult> CompileCreatio(
		[Description("Compilation parameters")] [Required] CompileCreatioArgs args,
		global::ModelContextProtocol.Server.McpServer server = null,
		RequestContext<CallToolRequestParams> requestContext = null,
		CancellationToken cancellationToken = default)
	{
		if (args is null)
		{
			return new CommandExecutionResult(1, [new ErrorMessage("compile-creatio needs its args object.")]);
		}

		CommandExecutionResult? refusal = RefuseScope(args, ExplicitNullScope(requestContext?.Params?.Arguments),
			out string? packageName, out string? processName);
		if (refusal is not null)
		{
			return refusal;
		}

		string tenantKey = commandResolver.GetTenantKey(new EnvironmentOptions { Environment = args.EnvironmentName });

		// Compile<->compile mutual exclusion via a NARROW reservation, not the broad per-tenant execution
		// monitor (review Blocker, ENG-91315). The Creatio core itself serializes compilation and rejects a
		// second concurrent compile, so a same-tenant compile that arrives while one is running fails fast
		// here — matching that reject semantics — instead of queueing on a monitor that would also block
		// every unrelated same-tenant tool for the multi-minute (past-deadline detached) compile duration.
		// Reserved BEFORE registry.Begin so a rejected duplicate creates no tracked record (also curbs the
		// unbounded-record growth a bogus-env loop could cause).
		// TARGET key for the RESERVATION, tenant key for the REGISTRY — deliberately two keys, because they
		// answer different questions (cross-call-state §3). The registry answers "whose operation is this"
		// and stays per-tenant; the configuration build is server-wide, so its reservation must exclude
		// across principals AND must match the key the worker-routed path reserves under. When compile is
		// routed to a worker and install-process-builder is not, a tenant-keyed reservation here would stop
		// excluding it entirely.
		string buildKey = commandResolver.GetTargetKey(new EnvironmentOptions { Environment = args.EnvironmentName });
		// A request that brought its own credentials names no environment; the site's address stands in for the name.
		string siteName = string.IsNullOrWhiteSpace(args.EnvironmentName) ? buildKey : args.EnvironmentName;
		if (!McpToolExecutionLock.TryReserveConfigurationBuild(buildKey, out McpToolExecutionLock.BuildReservation reservation))
		{
			return new CommandExecutionResult(1, [
				new ErrorMessage(CompileAlreadyInProgressMessage(siteName))
			]);
		}

		CompileOperationRecord operation = registry.Begin(tenantKey, args.EnvironmentName, packageName, processName);

		try
		{
			return await McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(
				server,
				requestContext?.Params?.ProgressToken,
				CompileCreatioToolName,
				() => {
					// Resolution (Resolve<TCommand>) runs OUTSIDE Execute's own try/catch, so an unregistered
					// or otherwise unresolvable environment throws here rather than returning a result. Catch
					// it explicitly so registry.Finish always runs — otherwise the tracked operation would be
					// stuck Running forever for the single most common failure (a bad environment name).
					CommandExecutionResult result;
					try {
						result = ExecuteScopedCompile(args.EnvironmentName, packageName, processName,
							args.ChangedOnly == true);
					} catch (EnvironmentResolutionException exception) {
						result = CommandExecutionResult.FromResolverError(exception);
					} catch (Exception exception) {
						// FR-11 (ENG-93208): this passthrough-catch bypasses BaseTool's own exception filter, so
						// scrub the exception chain here too on a credential-passthrough request (same tenant-key
						// signal). Otherwise the raw text would surface unredacted and then be preserved in the
						// compile-status message tail. The trusted stdio / -e path stays full-fidelity.
						result = CommandExecutionResult.FromException(
							exception, redactSensitive: McpPassthroughRedaction.IsPassthroughKey(tenantKey));
					} finally {
						// Release the reservation where the ACTUAL compile work ends. This finally is inside the
						// heartbeat work delegate, so it runs on the (possibly detached, past-deadline)
						// continuation — spanning the real compile duration — and covers a resolution throw too
						// (which happens before Execute's own try/finally is ever entered).
						McpToolExecutionLock.ReleaseConfigurationBuild(buildKey, reservation);
					}
					registry.Finish(operation.OperationId, result.ExitCode, [.. result.Output],
						result.CompileOutcomeUnconfirmed);
					// No completion signal is sent from here (ADR rule 5). compile-creatio DOES have an
					// operation registry, but that registry lives in whichever process ran the tool — inside the
					// worker, once this tool routes to one — so the parent cannot read it to decide when to reap.
					// The private signal is the one thing that crosses the boundary. It is emitted by
					// WorkerOperationCompletionSignal's choke point, which the call-tool filter runs around EVERY
					// exit of this call — including the refusals above, which used to return without it and
					// strand the worker for its whole hard lifetime. The heartbeat helper below leases this work,
					// so a compile still running past the response deadline is not mistaken for one that ended.
					return result;
				},
				deadline: ResponseDeadlineOverride,
				cancellationToken: cancellationToken).ConfigureAwait(false);
		}
		catch (McpResponseDeadlineExceededException)
		{
			return CommandExecutionResult.FromInfo(
				BuildInProgressMessage(siteName, operation.OperationId, operation.StartedUtc));
		}
	}

	/// <summary>
	/// Refuses a scope the tool must not guess at - an unbound or legacy key, a package list, a blank
	/// <c>package-name</c> or <c>process-name</c>, or both at once - and normalizes the two scope arguments.
	/// Each of those, read as "omitted", would turn a scoped request into a FULL compile.
	/// </summary>
	/// <param name="args">The call's arguments.</param>
	/// <param name="explicitNullScope">The scope argument the call sent as an explicit JSON <c>null</c>, if any.</param>
	/// <param name="packageName">The trimmed package name, or <c>null</c> when omitted.</param>
	/// <param name="processName">The trimmed process code, or <c>null</c> when omitted.</param>
	/// <returns>The refusal, or <c>null</c> when the call may proceed.</returns>
	private static CommandExecutionResult? RefuseScope(CompileCreatioArgs args, string? explicitNullScope,
		out string? packageName, out string? processName)
	{
		// Refused, not dropped: the scope arguments are all optional, so a dropped 'process-name' or 'package-name'
		// leaves a call that means "compile everything" - a full compile reloading the runtime for every user.
		// Checked before the reservation and registry.Begin, so a refusal starts and tracks nothing.
		packageName = null;
		processName = null;
		string? unboundError = McpToolArgumentSupport.BuildLegacyAliasError(
			args.ExtensionData, LegacyAliases, ".",
			"Valid: environment-name, package-name, process-name, changed-only; omit both scope arguments for a full compile.");
		if (unboundError is not null)
		{
			return new CommandExecutionResult(1, [
				new ErrorMessage($"{unboundError} Nothing was compiled.")
			]);
		}

		if (!string.IsNullOrWhiteSpace(args.PackageName) && args.PackageName.Contains(',', StringComparison.Ordinal))
		{
			return new CommandExecutionResult(1, [
				new ErrorMessage("`package-name` must contain exactly one package name. Comma-separated package lists are not supported by `compile-creatio`.")
			]);
		}

		if (args.PackageName is not null && string.IsNullOrWhiteSpace(args.PackageName))
		{
			// The same rule as a blank process-name: an empty scoped request must not become a FULL compile.
			return new CommandExecutionResult(1, [
				new ErrorMessage("`package-name` is empty. Pass the package name, or omit the argument for a full compilation.")
			]);
		}

		packageName = string.IsNullOrWhiteSpace(args.PackageName) ? null : args.PackageName.Trim();
		if (args.ProcessName is not null && string.IsNullOrWhiteSpace(args.ProcessName))
		{
			// A blank process-name must not fall back to a FULL compile: the user consented to a scoped one.
			return new CommandExecutionResult(1, [
				new ErrorMessage("`process-name` is empty. Pass the business process code, or omit the argument for a full compilation.")
			]);
		}

		processName = string.IsNullOrWhiteSpace(args.ProcessName) ? null : args.ProcessName.Trim();
		if (explicitNullScope is not null && packageName is null && processName is null)
		{
			// Sent, but null, and no other scope left: the same refusal as a blank value, because a null binds to the
			// C# null an OMITTED argument binds to, and omitted means a FULL compile the user never agreed to. A null
			// beside a real scope is what clients that serialize every optional field send, and it is harmless.
			return new CommandExecutionResult(1, [
				new ErrorMessage($"`{explicitNullScope}` is null. Pass a value, or omit both scope arguments for a full compilation. Nothing was compiled.")
			]);
		}

		if (packageName is not null && processName is not null)
		{
			return new CommandExecutionResult(1, [
				new ErrorMessage("Provide only one of `package-name` or `process-name`: `process-name` already compiles the package the process is in.")
			]);
		}

		if (args.ChangedOnly == true && packageName is null)
		{
			// Without this the flag would be ignored, and a call without a scope would run a FULL compile.
			return new CommandExecutionResult(1, [
				new ErrorMessage("`changed-only` works only with `package-name`. Nothing was compiled.")
			]);
		}

		return null;
	}

	/// <summary>
	/// The scope argument - <c>package-name</c> or <c>process-name</c> - that the raw call arguments carry as an
	/// explicit JSON <c>null</c>.
	/// </summary>
	/// <remarks>
	/// Read from the raw arguments because the binder cannot tell: a present <c>null</c> and an absent key both bind
	/// the record's <c>string?</c> parameter to <c>null</c>, and neither reaches <see cref="CompileCreatioArgs.ExtensionData"/>.
	/// Keeping the parameters <c>string?</c> keeps the published input schema a string; the binder matches names
	/// case-insensitively, so this does too.
	/// </remarks>
	/// <param name="arguments">The call's raw arguments; <c>null</c> for a call made in process.</param>
	/// <returns>The argument's name as sent, or <c>null</c> when neither scope argument is an explicit null.</returns>
	internal static string? ExplicitNullScope(IDictionary<string, JsonElement>? arguments)
	{
		if (arguments is null || !arguments.TryGetValue("args", out JsonElement argsElement)
			|| argsElement.ValueKind != JsonValueKind.Object)
		{
			return null;
		}
		foreach (JsonProperty property in argsElement.EnumerateObject())
		{
			if (property.Value.ValueKind == JsonValueKind.Null
				&& (string.Equals(property.Name, ProcessNameArgument, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(property.Name, PackageNameArgument, StringComparison.OrdinalIgnoreCase)))
			{
				return property.Name;
			}
		}
		return null;
	}

	private CommandExecutionResult ExecuteScopedCompile(string environmentName, string? packageName, string? processName,
		bool changedOnly)
	{
		if (processName is not null)
		{
			return ExecuteProcessCompile(environmentName, processName);
		}
		return packageName is null
			? ExecuteFullCompile(environmentName)
			: ExecutePackageCompile(environmentName, packageName, changedOnly);
	}

	/// <summary>
	/// Builds the in-progress notice returned when compilation exceeds the MCP response deadline.
	/// Extracted as a pure function (rather than inlined in the catch block) so its wording is directly
	/// unit-testable without racing the real response-deadline timer.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <b>It does not say the compile was accepted (ENG-102333, QA).</b> At the deadline clio may still be logging in,
	/// or its build request may be queued on the environment, which on a busy stand starts the first project 50-80 s
	/// after the call. A client that then restarts this MCP server takes the request with it, and the compile never
	/// runs; an agent told "accepted" then read an earlier compile's green <c>last-compilation-log</c> verdict as its
	/// own. Even a sent request proves nothing: only a compilation-history row does, and that is what compile-status
	/// reads when it has lost the record.
	/// </para>
	/// <para>
	/// <c>started-utc</c> is the time the agent compares those rows with. Without it, an agent whose server restarted
	/// knows only roughly when it called.
	/// </para>
	/// </remarks>
	internal static string BuildInProgressMessage(string environmentName, string operationId, DateTime startedUtc) =>
		$"Compilation for '{environmentName}' (operation-id '{operationId}', started-utc "
		+ $"{startedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)}) "
		+ "was started and has not finished (MCP response deadline reached); this answer does not say whether the "
		+ "environment has begun the build. Poll compile-status with the "
		+ "same environment-name (or this operation-id) for its current state — do NOT retry compile-creatio: "
		+ "the Creatio core serializes compilation, so a second concurrent compile for the same environment is "
		+ "rejected, not queued. Do NOT issue other environment-bound calls (e.g. restart-by-environment-name) "
		+ "for this environment until compile-status reports completion. A full compilation typically takes 3-20 "
		+ "minutes; a process-name compile a few. If compile-status later answers not-found, judge this compile only "
		+ "by compilation-history rows that finished after started-utc, allowing a minute either way because the "
		+ "environment's clock can differ from this host's.";

	/// <summary>
	/// Message returned when a same-tenant compile is requested while one is already in flight. The compile
	/// path takes a narrow compile-scoped reservation (not the broad per-tenant monitor), so a duplicate is
	/// failed fast here rather than queued — matching the Creatio core's own reject-on-concurrent-compile
	/// behavior. Extracted for direct unit testing.
	/// </summary>
	internal static string CompileAlreadyInProgressMessage(string environmentName) =>
		$"THIS clio process is already running a compilation for '{environmentName}', so this request was "
		+ "not started. That is a local guard, not a server-wide one - a different clio process is not "
		+ "covered by it. What actually serializes concurrent builds is the Creatio platform, which rejects "
		+ "a second one on the node. Poll compile-status for the running operation and wait for it to "
		+ "finish before compiling again.";

	private CommandExecutionResult ExecuteFullCompile(string environmentName)
	{
		CompileConfigurationOptions options = new()
		{
			Environment = environmentName,
			All = true
		};
		CompileConfigurationCommand command = commandResolver.Resolve<CompileConfigurationCommand>(options);
		return Execute(command, options);
	}

	private CommandExecutionResult ExecutePackageCompile(string environmentName, string packageName, bool changedOnly)
	{
		// Wait = true: without it the command returns when the environment's compilation activity first
		// pauses, which can be before a later project - and its compile error - has been built (issue #1632).
		// An agent treats this tool's result as proof the C# compiled, so it gets the finished build's verdict.
		CompilePackageOptions options = new()
		{
			Environment = environmentName,
			PackageName = packageName,
			ChangedOnly = changedOnly,
			Wait = true
		};
		CompilePackageCommand command = commandResolver.Resolve<CompilePackageCommand>(options);
		return Execute(command, options);
	}

	// The package's own compile, not a platform build: on Creatio 10.x the platform's optimized builds compile only
	// packages a DESIGNER save marked, and a save through create/modify-business-process cannot mark one, so a
	// package-name compile left such an edit uncompiled on a stand (after 17 minutes of static content) while this
	// path compiled it in 3 min 21 s. The options carry [RequiresPackage] for the CompileProcess operation; this tool is not
	// a BaseTool, so the gate BaseTool applies to its commands is applied here, before any request is sent - and
	// inside Execute, after the session container is pinned, because the check itself queries the environment
	// through the same client a concurrent different-tenant Acquire could otherwise dispose.
	private CommandExecutionResult ExecuteProcessCompile(string environmentName, string processName)
	{
		CompileBusinessProcessOptions options = new()
		{
			Environment = environmentName,
			ProcessName = processName
		};
		IRequiredPackageChecker checker = commandResolver.Resolve<IRequiredPackageChecker>(options);
		CompileBusinessProcessCommand command = commandResolver.Resolve<CompileBusinessProcessCommand>(options);
		return Execute(command, options, preflight: () => checker.EnsureRequirements(options));
	}

	private CommandExecutionResult Execute<TOptions>(Command<TOptions> command, TOptions options,
		Action preflight = null)
	{
		int exitCode = -1;
		string tenantKey = options is EnvironmentOptions environmentOptions
			? commandResolver.GetTenantKey(environmentOptions)
			: McpToolExecutionLock.SharedFallbackKey;
		// Compile<->compile exclusion is handled by the narrow TryReserveConfigurationBuild reservation in the caller,
		// NOT by the broad per-tenant execution monitor: the multi-minute compile (detached past the MCP
		// response deadline) must not serialize unrelated same-tenant tools, and the core only forbids a
		// concurrent COMPILE (review Blocker, ENG-91315). So this path takes no GetLock. It still pins the
		// session container in-use for the compile duration (FR-08) so a concurrent different-tenant Acquire
		// cannot LRU-evict and dispose the resolved command's client mid-compile. Because no GetLock was
		// taken, the pin is released via the session-container-only path (MarkSessionContainerAvailable),
		// never MarkAvailable — the latter decrements the GetLock-owned in-use count and would
		// stray-decrement an unrelated holder (Finding 2).
		McpToolExecutionLock.MarkInUse(tenantKey);
		// CompileCreatioTool builds its result from logger.LogMessages, which ConsoleLogger only
		// populates while PreserveMessages is true. Set/restore it locally (like BaseTool,
		// SchemaSyncTool, EntitySchemaTool, AddItemModelTool) so compilation output is captured
		// regardless of transport: the stdio path sets the flag process-wide, the HTTP transport
		// does not, so relying on the global flag returns empty output over HTTP.
		bool previousPreserveMessages = logger.PreserveMessages;
		logger.PreserveMessages = true;
		// Self-captured like the log: the site's answer to a failed build is reported on this result, as
		// RunCommandUnderHeldLock does for the tools that run through it. A compile sends one write, the build
		// request: the history and status reads around it only read.
		using SiteResponseCapture.Scope siteResponses = SiteResponseCapture.Begin(soleWriteCall: true);
		try
		{
			preflight?.Invoke();
			exitCode = command.Execute(options);
			Thread.Sleep(500);
			// FR-11 (review): redact the self-captured snapshot on a passthrough request before it
			// crosses the MCP boundary — the main path does this via RunCommandUnderHeldLock, this
			// self-managed-capture tool must do it too. No-op off passthrough.
			CommandExecutionResult result = new(exitCode,
				[.. McpPassthroughRedaction.SanitizeAndRedact([.. logger.LogMessages], tenantKey)]) {
				SiteResponse = exitCode == 0 ? null : siteResponses.Last,
				Diagnostic = exitCode == 0 ? null : siteResponses.LastDiagnostic,
				CompileOutcomeUnconfirmed = command is CompileBusinessProcessCommand { LastOutcomeUnconfirmed: true }
			};
			logger.ClearMessages();
			return result;
		}
		catch (Exception exception)
		{
			List<LogMessage> logMessages = [
				.. McpPassthroughRedaction.SanitizeAndRedact([.. logger.LogMessages], tenantKey),
				new ErrorMessage(SensitiveErrorTextRedactor.Redact(exception.Message))];
			CommandExecutionResult result = new(1, logMessages) {
				SiteResponse = siteResponses.Last,
				Diagnostic = siteResponses.LastDiagnostic,
				CompileOutcomeUnconfirmed = exception is CompileRequestUnconfirmedException
					|| command is CompileBusinessProcessCommand { LastOutcomeUnconfirmed: true }
			};
			logger.ClearMessages();
			return result;
		}
		finally
		{
			logger.PreserveMessages = previousPreserveMessages;
			McpToolExecutionLock.MarkSessionContainerAvailable(tenantKey);
		}
	}
}

/// <summary>
/// MCP arguments for Creatio compilation operations.
/// </summary>
public sealed record CompileCreatioArgs(
	[property: JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	string EnvironmentName,

	[property: JsonPropertyName(CompileCreatioTool.PackageNameArgument)]
	[Description("Optional package name: compiles that one package. When both package-name and process-name are omitted, the tool performs a full compilation. Exclusive with process-name.")]
	string? PackageName = null,

	[property: JsonPropertyName(CompileCreatioTool.ProcessNameArgument)]
	[Description("Optional business process code. Compiles the package that process is in through the CrtProcessBuilder package - the compile a script task or process methods saved by create/modify-business-process need, as does any edit of a process the runtime does not interpret. Not for a warning that the class of a user task is not loaded: that one names the package-name to compile. Exclusive with package-name.")]
	string? ProcessName = null,

	[property: JsonPropertyName(CompileCreatioTool.ChangedOnlyArgument)]
	[Description("Optional, only with package-name: builds only what has changed and regenerates only the changed client content, so a .NET Framework site runs the new code within minutes instead of 15 or more. Use it after a custom user task was created or changed (on a core older than 10.2.261 run a full compile instead). Leave it out to repair client content.")]
	bool? ChangedOnly = null) {

	/// <summary>Overflow bag for JSON fields that bind to no parameter; any entry refuses the call before it compiles.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}
