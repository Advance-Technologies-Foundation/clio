using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command.McpServer.Knowledge;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Diagnostics;
using Clio.Mcp.E2E.Support.Results;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>
/// A session whose completed tool calls can be observed, for diagnostics only. <c>SeededBlankPage.Lease</c>
/// depends on this instead of the session, so its attach and detach are unit-tested without a server.
/// </summary>
internal interface IToolResultObservable {

	/// <summary>Called with the tool name, its arguments and its result after every completed call.</summary>
	Action<string, IReadOnlyDictionary<string, object?>, CallToolResult>? ToolResultObserver { get; set; }
}

internal sealed class McpServerSession : IAsyncDisposable, IToolResultObservable {
	private const int MaxDiagnosticNotifications = 20;
	private readonly StdioClientTransport _transport;
	private readonly ConcurrentQueue<JsonNode> _capturedProgressParams = new();
	private readonly object _progressCapturedSignalLock = new();
	private TaskCompletionSource<bool> _progressCapturedSignal = CreateProgressCapturedSignal();
	private IAsyncDisposable? _progressCaptureRegistration;
	private bool _progressCaptureRegistered;
	private readonly ConcurrentQueue<JsonNode> _capturedLogParams = new();
	private IAsyncDisposable? _logCaptureRegistration;
	private bool _logCaptureRegistered;
	private HashSet<string>? _advertisedToolNames;
	private IReadOnlyCollection<string>? _reachableToolNames;
	private IReadOnlyList<ToolContractIndexEntry>? _toolContractIndex;

	private McpServerSession(McpClient client, StdioClientTransport transport) {
		Client = client;
		_transport = transport;
	}

	public McpClient Client { get; }

	/// <summary>
	/// Diagnostics only: called after every completed
	/// <see cref="CallToolAsync(string, IReadOnlyDictionary{string, object?}, CancellationToken)"/> with the
	/// tool name, its arguments and its result. An exception it throws is swallowed, so an observer can never
	/// change the outcome of a call. <c>SeededBlankPage.Lease</c> uses it to record what the saves of a test
	/// reported. The session can be shared by fixtures, so an observer must ignore calls that are not its own.
	/// </summary>
	public Action<string, IReadOnlyDictionary<string, object?>, CallToolResult>? ToolResultObserver { get; set; }

	public static async Task<McpServerSession> StartAsync(McpE2ESettings settings, CancellationToken cancellationToken) =>
		await StartAsync(settings, elicitationHandler: null, cancellationToken);

	/// <summary>
	/// Starts a clio MCP server session. When <paramref name="elicitationHandler"/> is supplied the
	/// client advertises the elicitation capability and routes server elicitation requests to that
	/// handler — letting a test exercise the elicitation path (for example a client that never
	/// answers, simulating a headless agent). When it is <see langword="null"/> the client behaves as
	/// before and does not advertise elicitation.
	/// </summary>
	/// <param name="standardErrorLines">
	/// Optional sink for the SERVER child's standard-error lines. Omitted by every fixture that does not
	/// care, so this is additive: the SDK simply does not wire the callback and behaviour is unchanged.
	/// <para>
	/// ENG-95885 review round 6: stderr is where the MCP host reads clio's advisory diagnostics, and it
	/// was the one delivery half no test could observe — an in-process test is never in MCP server mode,
	/// so the transport flag, the rate gate and the write itself were each pinned separately with the
	/// wiring between them unproven. This is the seam that closes it, and it needs no global state:
	/// <c>StdioClientTransportOptions.StandardErrorLines</c> is an <see cref="Action{T}"/> the SDK
	/// already offers.
	/// </para>
	/// </param>
	public static async Task<McpServerSession> StartAsync(
		McpE2ESettings settings,
		Func<ElicitRequestParams?, CancellationToken, ValueTask<ElicitResult>>? elicitationHandler,
		CancellationToken cancellationToken,
		Action<string>? standardErrorLines = null) {
		SuppressCuratedKnowledgeBootstrap(settings);
		ClioProcessDescriptor process = ClioExecutableResolver.Resolve(settings);
		StdioClientTransport transport = new(new StdioClientTransportOptions {
			Command = process.Command,
			Arguments = [.. process.Arguments],
			WorkingDirectory = process.WorkingDirectory,
			EnvironmentVariables = settings.ProcessEnvironmentVariables,
			Name = "clio-mcp-e2e",
			// The SDK never closes the child's stdin on dispose: StdioClientTransport.DisposeProcess goes
			// straight to KillTree(ShutdownTimeout), so this window is spent in full on EVERY disposal
			// regardless of how fast the server would have exited on its own (measured: 2035ms out of a
			// 2s setting, 280ms out of 250ms). clio's own EOF shutdown is not the bottleneck — a manual
			// stdin close makes the server exit in 0.27s. The window therefore only has to cover
			// KillTree itself, so keep it small; raising it costs the whole delta on every fixture.
			ShutdownTimeout = TimeSpan.FromMilliseconds(500),
			StandardErrorLines = standardErrorLines
		}, NullLoggerFactory.Instance);

		McpClientOptions options = new() {
			ProtocolVersion = settings.ProtocolVersion,
			// ENG-93885: settings.ClientInfo lets a fixture impersonate a specific real-world MCP client
			// (e.g. the CAADT 1.4.0 legacy stdio client) during the "initialize" handshake. Defaulting to
			// the harness's standard identity keeps every fixture that never sets it byte-for-byte unaffected.
			ClientInfo = settings.ClientInfo ?? new Implementation {
				Name = "clio.mcp.e2e",
				Version = "1.0.0"
			}
		};
		if (elicitationHandler is not null) {
			options.Capabilities = new ClientCapabilities { Elicitation = new ElicitationCapability() };
			options.Handlers = new McpClientHandlers { ElicitationHandler = elicitationHandler };
		}

		long startedAt = Stopwatch.GetTimestamp();
		McpClient client = await McpClient.CreateAsync(
			transport,
			options,
			NullLoggerFactory.Instance,
			cancellationToken);
		E2ETimingProbe.RecordSessionStart(Stopwatch.GetElapsedTime(startedAt));

		return new McpServerSession(client, transport);
	}

	private static void SuppressCuratedKnowledgeBootstrap(McpE2ESettings settings) {
		if (!settings.SuppressCuratedKnowledgeBootstrap
				|| !settings.ProcessEnvironmentVariables.TryGetValue("CLIO_HOME", out string? clioHome)
				|| string.IsNullOrWhiteSpace(clioHome)) {
			return;
		}
		string appSettingsPath = Path.Combine(clioHome, "appsettings.json");
		if (!File.Exists(appSettingsPath)) {
			return;
		}
		try {
			JsonObject root = JsonNode.Parse(File.ReadAllText(appSettingsPath))?.AsObject() ?? new JsonObject();
			JsonObject knowledge = root["knowledge"] as JsonObject ?? new JsonObject();
			root["knowledge"] = knowledge;
			JsonObject sources = knowledge["sources"] as JsonObject ?? new JsonObject();
			knowledge["sources"] = sources;
			if (sources.ContainsKey(CuratedKnowledgeSourceDefaults.Alias)) {
				return;
			}
			sources[CuratedKnowledgeSourceDefaults.Alias] = new JsonObject {
				["library-id"] = CuratedKnowledgeSourceDefaults.LibraryId,
				["type"] = KnowledgeSourceTypeNames.GitHubRelease,
				["location"] = CuratedKnowledgeSourceDefaults.Location,
				["repository-owner"] = CuratedKnowledgeSourceDefaults.RepositoryOwner,
				["repository-name"] = CuratedKnowledgeSourceDefaults.RepositoryName,
				["asset-name"] = CuratedKnowledgeSourceDefaults.AssetName,
				["enabled"] = false,
				["priority"] = CuratedKnowledgeSourceDefaults.Priority,
				["participation"] = "authoritative"
			};
			File.WriteAllText(appSettingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
		} catch (JsonException) {
			// Invalid-settings fixtures must reach the real server unchanged and assert its diagnostics.
		}
	}

	/// <summary>
	/// Registers a raw <c>notifications/message</c> handler so a test can assert what the server actually
	/// forwarded to the client's log pane. Idempotent - registering more than once per session is a no-op.
	/// </summary>
	/// <remarks>
	/// Needed because it is the ONLY sink a classified failure can reach when clio runs as an MCP server:
	/// the console is suppressed under MCP server mode and the log file exists only with <c>--log</c>. A
	/// correlation ID in a tool's failure envelope is only resolvable if it also arrives here.
	/// </remarks>
	public void StartCapturingLogNotifications() {
		if (_logCaptureRegistered) {
			return;
		}

		_logCaptureRegistered = true;
		_logCaptureRegistration = Client.RegisterNotificationHandler(
			NotificationMethods.LoggingMessageNotification, (notification, _) => {
			JsonNode? paramsNode = notification.Params?.DeepClone();
			if (paramsNode is not null) {
				_capturedLogParams.Enqueue(paramsNode);
			}

			return default;
		});
	}

	/// <summary>
	/// The raw <c>params</c> nodes of every <c>notifications/message</c> captured since
	/// <see cref="StartCapturingLogNotifications"/> was called, in arrival order.
	/// </summary>
	public IReadOnlyList<JsonNode> CapturedLogParams => [.. _capturedLogParams];

	/// <summary>
	/// Waits until a captured <c>notifications/message</c> satisfies <paramref name="predicate"/>, or the
	/// timeout elapses. Notification dispatch and tool completion are independent SDK continuations, so a
	/// finished tool call does not guarantee the handler has already run.
	/// </summary>
	public async Task<bool> WaitForCapturedLogAsync(
		Func<JsonNode, bool> predicate,
		TimeSpan timeout,
		CancellationToken cancellationToken) {
		DateTime deadline = DateTime.UtcNow + timeout;
		while (DateTime.UtcNow < deadline) {
			if (_capturedLogParams.Any(predicate)) {
				return true;
			}
			await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
		}
		return _capturedLogParams.Any(predicate);
	}

	/// <summary>
	/// Registers a RAW <c>notifications/progress</c> handler that captures the full notification
	/// <c>params</c> node (including <c>_meta</c>). The typed <see cref="IProgress{T}"/> overload of
	/// <see cref="CallToolAsync(string, IReadOnlyDictionary{string, object?}, IProgress{ProgressNotificationValue}, CancellationToken)"/>
	/// deserializes into <see cref="ProgressNotificationValue"/> and DROPS <c>_meta</c>, so a test that
	/// needs the typed <c>_meta.clioStageEvent</c> envelope must read the raw params captured here.
	/// Idempotent — registering more than once per session is a no-op.
	/// </summary>
	public void StartCapturingProgressNotifications() {
		if (_progressCaptureRegistered) {
			return;
		}

		_progressCaptureRegistered = true;
		_progressCaptureRegistration = Client.RegisterNotificationHandler(
			NotificationMethods.ProgressNotification, (notification, _) => {
			JsonNode? paramsNode = notification.Params?.DeepClone();
			if (paramsNode is not null) {
				_capturedProgressParams.Enqueue(paramsNode);
				SignalProgressCaptured();
			}

			return default;
		});
	}

	/// <summary>
	/// The raw <c>params</c> nodes of every <c>notifications/progress</c> captured since
	/// <see cref="StartCapturingProgressNotifications"/> was called, in arrival order.
	/// </summary>
	public IReadOnlyList<JsonNode> CapturedProgressParams => [.. _capturedProgressParams];

	/// <summary>
	/// Waits for asynchronously dispatched progress notifications to satisfy <paramref name="condition"/>,
	/// returning the snapshot that satisfied the condition. Tool completion and notification dispatch use
	/// independent SDK continuations, so a completed call does not guarantee that the raw notification handler
	/// has drained its queue yet. Throws a diagnostic <see cref="TimeoutException"/> when the condition remains
	/// unsatisfied after one final snapshot at the timeout boundary.
	/// </summary>
	public async Task<IReadOnlyList<JsonNode>> WaitForCapturedProgressAsync(
		ProgressToken progressToken,
		Func<IReadOnlyList<JsonNode>, bool> condition,
		TimeSpan timeout,
		CancellationToken cancellationToken) {
		ArgumentNullException.ThrowIfNull(condition);
		if (timeout <= TimeSpan.Zero) {
			throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Progress wait timeout must be positive.");
		}

		Stopwatch stopwatch = Stopwatch.StartNew();
		while (true) {
			cancellationToken.ThrowIfCancellationRequested();
			Task progressCaptured = GetProgressCapturedSignalTask();
			IReadOnlyList<JsonNode> snapshot = GetCapturedProgressParams(progressToken);
			if (condition(snapshot)) {
				return snapshot;
			}

			TimeSpan remaining = timeout - stopwatch.Elapsed;
			try {
				if (remaining <= TimeSpan.Zero) {
					throw new TimeoutException();
				}
				await progressCaptured.WaitAsync(remaining, cancellationToken);
			}
			catch (TimeoutException) {
				IReadOnlyList<JsonNode> finalSnapshot = GetCapturedProgressParams(progressToken);
				if (condition(finalSnapshot)) {
					return finalSnapshot;
				}

				throw new TimeoutException(BuildProgressTimeoutMessage(timeout, finalSnapshot));
			}
		}
	}

	private IReadOnlyList<JsonNode> GetCapturedProgressParams(ProgressToken progressToken) {
		return [.. _capturedProgressParams.Where(node => HasProgressToken(node, progressToken))];
	}

	internal static bool HasProgressToken(JsonNode node, ProgressToken expectedToken) {
		ProgressToken? capturedToken = node["progressToken"]?.Deserialize<ProgressToken>();
		return capturedToken.HasValue && capturedToken.Value.Equals(expectedToken);
	}

	private void SignalProgressCaptured() {
		TaskCompletionSource<bool> signal;
		lock (_progressCapturedSignalLock) {
			signal = _progressCapturedSignal;
			_progressCapturedSignal = CreateProgressCapturedSignal();
		}
		signal.TrySetResult(true);
	}

	private Task GetProgressCapturedSignalTask() {
		lock (_progressCapturedSignalLock) {
			return _progressCapturedSignal.Task;
		}
	}

	private static TaskCompletionSource<bool> CreateProgressCapturedSignal() =>
		new(TaskCreationOptions.RunContinuationsAsynchronously);

	private static string BuildProgressTimeoutMessage(TimeSpan timeout, IReadOnlyList<JsonNode> snapshot) {
		int omittedCount = Math.Max(0, snapshot.Count - MaxDiagnosticNotifications);
		IEnumerable<JsonNode> diagnosticTail = snapshot.Skip(omittedCount);
		string events = snapshot.Count == 0
			? "none"
			: string.Join(", ", diagnosticTail.Select(DescribeProgressNotification));
		string omitted = omittedCount == 0 ? string.Empty : $" {omittedCount} earlier notification(s) omitted.";
		return $"Timed out after {timeout.TotalSeconds:0.###} seconds waiting for MCP progress condition. "
			+ $"Captured {snapshot.Count} notification(s): {events}.{omitted}";
	}

	private static string DescribeProgressNotification(JsonNode node) {
		JsonNode? stageEvent = node["_meta"]?["clioStageEvent"];
		if (stageEvent is null) {
			return "untyped";
		}

		string eventType = stageEvent["eventType"]?.ToString() ?? "missing-event-type";
		string runId = stageEvent["runId"]?.ToString() ?? "missing-run-id";
		string sequence = stageEvent["sequence"]?.ToString() ?? "missing-sequence";
		string stageId = stageEvent["stage"]?["stageId"]?.ToString() ?? "none";
		string status = stageEvent["stage"]?["status"]?.ToString() ?? "none";
		string outcome = stageEvent["runCompleted"]?["outcome"]?.ToString() ?? "none";
		return $"{eventType}(runId={runId}, sequence={sequence}, stage={stageId}, status={status}, outcome={outcome})";
	}

	public async Task<IList<McpClientTool>> ListToolsAsync(CancellationToken cancellationToken) =>
		await Client.ListToolsAsync(cancellationToken: cancellationToken);

	public async Task<IList<McpClientResource>> ListResourcesAsync(CancellationToken cancellationToken) =>
		await Client.ListResourcesAsync(cancellationToken: cancellationToken);

	public async Task<ReadResourceResult> ReadResourceAsync(string uri, CancellationToken cancellationToken) =>
		await Client.ReadResourceAsync(uri, cancellationToken: cancellationToken);

	/// <summary>
	/// Invokes an MCP tool by its flat name, transparently honouring the lazy tool surface: a tool
	/// advertised in <c>tools/list</c> (resident) is called natively, while a hidden long-tail tool is
	/// dispatched through the <c>clio-run</c> executor with the equivalent
	/// <c>{"command":&lt;name&gt;,"args":{…}}</c> call shape. <c>clio-run</c> returns the target tool's
	/// <see cref="CallToolResult"/> verbatim (plus an out-of-band <c>_meta</c> audit entry), so
	/// envelope parsers observe the same payload either way.
	/// </summary>
	public async Task<CallToolResult> CallToolAsync(
		string toolName,
		IReadOnlyDictionary<string, object?> arguments,
		CancellationToken cancellationToken) {
		long startedAt = Stopwatch.GetTimestamp();
		try {
			CallToolResult result = await IsToolAdvertisedAsync(toolName, cancellationToken)
				? await Client.CallToolAsync(toolName, arguments, cancellationToken: cancellationToken)
				: await Client.CallToolAsync(
					ClioRunTool.ToolName,
					BuildClioRunArguments(toolName, arguments),
					cancellationToken: cancellationToken);
			NotifyToolResultObserver(toolName, arguments, result);
			return result;
		} finally {
			E2ETimingProbe.RecordToolCall(toolName, Stopwatch.GetElapsedTime(startedAt));
		}
	}

	private void NotifyToolResultObserver(
		string toolName, IReadOnlyDictionary<string, object?> arguments, CallToolResult result) {
		try {
			ToolResultObserver?.Invoke(toolName, arguments, result);
		} catch (Exception) {
			// Diagnostics must not fail the call they observe.
		}
	}

	/// <summary>
	/// Invokes a tool while forwarding the server's <c>notifications/progress</c> to
	/// <paramref name="progress"/>. The SDK generates a progress token for the request, so this
	/// overload is the way E2E tests observe the long-running heartbeat (ENG-91274). Applies the same
	/// resident-vs-<c>clio-run</c> routing as
	/// <see cref="CallToolAsync(string, IReadOnlyDictionary{string, object?}, CancellationToken)"/>;
	/// the retargeted request context keeps the caller's progress token, so heartbeats flow for
	/// dispatched long-tail tools too.
	/// </summary>
	public async Task<CallToolResult> CallToolAsync(
		string toolName,
		IReadOnlyDictionary<string, object?> arguments,
		IProgress<ProgressNotificationValue> progress,
		CancellationToken cancellationToken) {
		long startedAt = Stopwatch.GetTimestamp();
		try {
			if (await IsToolAdvertisedAsync(toolName, cancellationToken)) {
				return await Client.CallToolAsync(toolName, arguments, progress: progress, cancellationToken: cancellationToken);
			}
			return await Client.CallToolAsync(
				ClioRunTool.ToolName,
				BuildClioRunArguments(toolName, arguments),
				progress: progress,
				cancellationToken: cancellationToken);
		} finally {
			E2ETimingProbe.RecordToolCall(toolName, Stopwatch.GetElapsedTime(startedAt));
		}
	}

	/// <summary>
	/// Invokes a long-tail DESTRUCTIVE tool through the advertised, host-gated
	/// <c>clio-run-destructive</c> executor, returning the target tool's <see cref="CallToolResult"/>
	/// verbatim. Both <c>clio-run</c> and <c>clio-run-destructive</c> dispatch any target tool
	/// directly — neither refuses by target; the destructive gate is enforced at the HOST level via the
	/// tool's <c>Destructive=true</c> flag, not by the executor. <c>clio-run-destructive</c> is used here
	/// because it is the semantically-correct executor for a destructive long-tail tool (for example
	/// <c>dataforge-initialize</c> after it left the resident profile in ENG-92761).
	/// </summary>
	/// <param name="command">The destructive target tool name (the <c>command</c> for the executor).</param>
	/// <param name="args">The target tool's argument object, forwarded verbatim under <c>args</c>.</param>
	/// <param name="cancellationToken">Cancellation token for the call.</param>
	public async Task<CallToolResult> CallDestructiveAsync(
		string command,
		IReadOnlyDictionary<string, object?> args,
		CancellationToken cancellationToken) =>
		await Client.CallToolAsync(
			ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> {
				["command"] = command,
				["args"] = args
			},
			cancellationToken: cancellationToken);

	/// <summary>
	/// Invokes a tool by its BARE name with NO resident-vs-<c>clio-run</c> routing — the raw wire call
	/// an agent following static guidance would make. This is the entry point for testing the durable
	/// (forgiving) unmatched-name handler (ENG-93370), which must observe the unrouted name itself; the
	/// routed <see cref="CallToolAsync(string, IReadOnlyDictionary{string, object?}, CancellationToken)"/>
	/// would mask it behind <c>clio-run</c>.
	/// </summary>
	public async Task<CallToolResult> CallToolRawAsync(
		string toolName,
		IReadOnlyDictionary<string, object?> arguments,
		CancellationToken cancellationToken) =>
		await Client.CallToolAsync(toolName, arguments, cancellationToken: cancellationToken);

	/// <summary>
	/// Invokes a tool with an explicit progress token while leaving the raw progress-notification
	/// handler as the sole handler for <c>notifications/progress</c>. This mirrors ClioRing's call path
	/// and preserves notification <c>_meta</c>, which the SDK's typed <c>progress:</c> overload drops.
	/// </summary>
	public async Task<CallToolResult> CallToolWithRawProgressAsync(
		string toolName,
		IReadOnlyDictionary<string, object?> arguments,
		ProgressToken progressToken,
		CancellationToken cancellationToken) {
		RequestOptions options = new() {
			ProgressToken = progressToken
		};
		if (await IsToolAdvertisedAsync(toolName, cancellationToken)) {
			return await Client.CallToolAsync(
				toolName, arguments, options: options, cancellationToken: cancellationToken);
		}
		return await Client.CallToolAsync(
			ClioRunTool.ToolName,
			BuildClioRunArguments(toolName, arguments),
			options: options,
			cancellationToken: cancellationToken);
	}

	/// <summary>
	/// True when <paramref name="toolName"/> is advertised in <c>tools/list</c> (a resident tool on the
	/// lazy surface). The advertised set is fetched once per session — tool registration is fixed at
	/// server-process start, so the cache cannot go stale.
	/// </summary>
	public async Task<bool> IsToolAdvertisedAsync(string toolName, CancellationToken cancellationToken) {
		_advertisedToolNames ??= (await Client.ListToolsAsync(cancellationToken: cancellationToken))
			.Select(tool => tool.Name)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		return _advertisedToolNames.Contains(toolName);
	}

	/// <summary>
	/// Every tool name reachable through this server: the resident <c>tools/list</c> names unioned with
	/// the compact discovery index from <c>get-tool-contract</c> (the long tail dispatched via
	/// <c>clio-run</c>). This is the lazy-surface replacement for asserting flat advertisement — a tool
	/// "advertised" to an agent is one discoverable in the index, not necessarily resident.
	/// </summary>
	public async Task<IReadOnlyCollection<string>> ListReachableToolNamesAsync(CancellationToken cancellationToken) {
		if (_reachableToolNames is not null) {
			return _reachableToolNames;
		}
		IList<McpClientTool> tools = await Client.ListToolsAsync(cancellationToken: cancellationToken);
		HashSet<string> names = tools
			.Select(tool => tool.Name)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (ToolContractIndexEntry entry in await GetToolContractIndexAsync(cancellationToken)) {
			names.Add(entry.Name);
		}
		_reachableToolNames = names;
		return names;
	}

	/// <summary>
	/// The compact discovery index from <c>get-tool-contract</c> as per-tool objects
	/// (<c>detail=index-entries</c>), fetched once per session. Use it to assert per-tool discovery metadata (for
	/// example the <c>destructive</c> flag) for long-tail tools that no longer surface an MCP tool annotation via
	/// <c>tools/list</c>. A no-args call returns the same index as text lines, which carry no parseable flags.
	/// </summary>
	public async Task<IReadOnlyList<ToolContractIndexEntry>> GetToolContractIndexAsync(CancellationToken cancellationToken) {
		if (_toolContractIndex is not null) {
			return _toolContractIndex;
		}
		CallToolResult indexResult = await Client.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["detail"] = ToolContractCatalog.IndexEntriesDetail }
			},
			cancellationToken: cancellationToken);
		ToolContractGetResponse indexResponse =
			EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(indexResult);
		_toolContractIndex = indexResponse.Index ?? [];
		return _toolContractIndex;
	}

	// Maps a flat-name call onto the clio-run call shape. The common clio tool takes ONE record
	// parameter named `args`, so tests send {"args":{…}}; clio-run expects the TARGET tool's args
	// object (it re-wraps under the record parameter itself), so that inner object is forwarded.
	// Any other shape (multi-scalar parameters, or a deliberately malformed payload) is forwarded
	// as-is so clio-run's own binding surfaces the equivalent failure.
	private static Dictionary<string, object?> BuildClioRunArguments(
		string toolName,
		IReadOnlyDictionary<string, object?> arguments) {
		Dictionary<string, object?> wrapped = new() { ["command"] = toolName };
		// A call with NO top-level keys at all means the caller omitted the args wrapper entirely
		// (the "missing required args wrapper" binding-failure tests) — omit "args" here too so
		// clio-run's own dispatch fails binding the target's args record inside the retargeted
		// context, preserving that native failure instead of silently defaulting it. A call that
		// DOES carry an "args" key — even {"args":{}}, a deliberate no-op call with no properties —
		// forwards that value verbatim, so an intentionally empty args object still reaches the
		// target tool as an empty (not missing) object.
		if (arguments.Count == 0) {
			return wrapped;
		}
		wrapped["args"] = arguments.Count == 1 && arguments.TryGetValue("args", out object? inner)
			? inner
			: arguments;
		return wrapped;
	}

	public async ValueTask DisposeAsync() {
		if (_progressCaptureRegistration is not null) {
			await _progressCaptureRegistration.DisposeAsync();
		}
		if (_logCaptureRegistration is not null) {
			await _logCaptureRegistration.DisposeAsync();
		}
		long startedAt = Stopwatch.GetTimestamp();
		await Client.DisposeAsync();
		E2ETimingProbe.RecordSessionDispose(Stopwatch.GetElapsedTime(startedAt));
	}
}
