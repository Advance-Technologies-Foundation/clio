using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Clio.Common;
using Clio.Common.Responses;
using Clio.Command.McpServer;

namespace Clio.Command.EntitySchemaDesigner;

/// <summary>
/// One OData entity a published schema change altered, with the OData property names an OData read must now be
/// able to select.
/// </summary>
/// <param name="EntityName">The OData entity set name, which is the entity schema name.</param>
/// <param name="Properties">The OData property names the change added or renamed: a lookup column is selected as
/// <c>&lt;Name&gt;Id</c>; binary columns are left out because selecting one fails on a fresh model too.</param>
public sealed record ODataModelExpectation(string EntityName, IReadOnlyList<string> Properties);

/// <summary>How long <see cref="IODataModelFreshnessCheck.WaitUntilFresh"/> may wait.</summary>
public enum ODataModelCheckMode {
	/// <summary>The call's own operations changed the OData model: poll until it serves them, within the budget.</summary>
	Poll,

	/// <summary>
	/// The call changed nothing OData sees (a re-submitted batch): probe once, request one more OData rebuild when the
	/// model is still stale, and answer at once.
	/// </summary>
	SingleRound
}

/// <summary>What <see cref="IODataModelFreshnessCheck.WaitUntilFresh"/> found.</summary>
/// <param name="Confirmed">Every expected entity answered an OData read of its expected properties.</param>
/// <param name="NotConfirmed">The expectations OData still did not serve when the check ended; empty when
/// confirmed.</param>
/// <param name="Unreachable">The expectations whose probe could not run: the site refused it (401/403), did not
/// answer (a connection fault) or answered with something that is not OData, a 404 and a 5xx aside. Not a stale
/// model, so they are not waited for.</param>
/// <param name="BuildStatusReadable">Whether the environment answered <c>IsODataBuildRunning</c> with a usable
/// value at least once; <see langword="null"/> when the check did not ask (a single round). Platforms without the
/// method (8.3.4 answers 404) report <see langword="false"/>; the probe still decides.</param>
/// <param name="RebuildReRequested">Whether one more <c>RunODataBuild</c> was requested while the model stayed stale.</param>
/// <param name="Waited">Wall-clock time the check took.</param>
/// <param name="Probed">Whether at least one OData read ran; <see langword="false"/> when the status reported a
/// build running for the whole budget.</param>
/// <param name="Mode">How the check ran.</param>
/// <param name="Fault">Set by the caller, never by the check itself: the error on clio's side that stopped the check,
/// redacted; <see langword="null"/> when it ran to its end. All expectations are then in
/// <paramref name="NotConfirmed"/>, and the other values say nothing about the model or about access to the site.</param>
public sealed record ODataModelFreshness(
	bool Confirmed,
	IReadOnlyList<ODataModelExpectation> NotConfirmed,
	IReadOnlyList<ODataModelExpectation> Unreachable,
	bool? BuildStatusReadable,
	bool RebuildReRequested,
	TimeSpan Waited,
	bool Probed,
	ODataModelCheckMode Mode,
	string? Fault = null);

/// <summary>
/// Waits, within a fixed budget, until the OData model serves the entities and columns a schema change added.
/// </summary>
public interface IODataModelFreshnessCheck {
	/// <summary>
	/// Probes each expectation with <c>GET odata/&lt;Entity&gt;?$select=Id,&lt;properties&gt;&amp;$top=0</c>. In
	/// <see cref="ODataModelCheckMode.Poll"/> it repeats until all answer or the budget is spent, requesting one more
	/// OData rebuild once half the budget has passed; in <see cref="ODataModelCheckMode.SingleRound"/> it probes once
	/// and requests the rebuild at once when the model is still stale.
	/// </summary>
	/// <param name="expectations">The entities and properties to confirm.</param>
	/// <param name="mode">How long the check may wait.</param>
	/// <param name="reportStage">Receives a progress line for the caller's progress channel.</param>
	/// <param name="cancellationToken">Ends the check early; it then throws
	/// <see cref="OperationCanceledException"/>.</param>
	/// <returns>What was confirmed and what was not.</returns>
	ODataModelFreshness WaitUntilFresh(IReadOnlyList<ODataModelExpectation> expectations, ODataModelCheckMode mode,
		Action<string> reportStage, CancellationToken cancellationToken);
}

/// <summary>
/// Default <see cref="IODataModelFreshnessCheck"/>: the OData read itself is the signal, on every platform.
/// </summary>
/// <remarks>
/// <c>RunODataBuild</c> only queues a background compilation, so a publish that requested it returns while OData
/// still serves the old model: an OData read selecting a new column answers 400 "Could not find a property named
/// 'X' on type '…'" (or a 500 while the build runs) until the build finishes, and a read of a new entity answers a
/// 404 with no OData body, so the probe reads the HTTP status. Measured on 8.3.4 (APD-20112): every
/// schema change was stale at once and fresh within 20-35 s; the first fresh answer takes 10-14 s, later ones
/// 0.1 s; one site stayed stale for more than ten minutes. 8.3.4 has no <c>IsODataBuildRunning</c> (404), so the
/// status method is only an optimisation here - while it says a build is running the probe is skipped - and never
/// the signal. The budget (<see cref="Budget"/>) sits well above the measured norm and bounds the whole check: every
/// request gets at most the time left. When the model is still stale once half the budget has passed, one more
/// <c>RunODataBuild</c> is requested, the way the designer's "Save and Publish" does. A probe the site refuses
/// (401/403), does not answer (a connection fault) or answers with something that is not OData, a 404 and a 5xx
/// aside, is reported as unreachable at once, not waited for. Every fault of a request is absorbed: the schema
/// change is already saved, and this check only decides what the caller is told about OData.
/// </remarks>
internal sealed partial class ODataModelFreshnessCheck(
	IApplicationClient client,
	IServiceUrlBuilder urlBuilder,
	IJsonConverter jsonConverter,
	IRetryDelay retryDelay,
	ILogger logger,
	TimeProvider timeProvider) : IODataModelFreshnessCheck {

	/// <summary>Pause between rounds.</summary>
	internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

	/// <summary>Wall-clock bound of the whole check, requests included.</summary>
	internal static readonly TimeSpan Budget = TimeSpan.FromSeconds(90);

	/// <summary>When one more OData rebuild is requested while the model is still stale.</summary>
	internal static readonly TimeSpan ReRequestAfter = Budget / 2;

	/// <summary>
	/// Wall-clock bound of a <see cref="ODataModelCheckMode.SingleRound"/> check, so a re-submit answers well inside
	/// the 45 s response deadline. Its probes stop <see cref="SingleRoundRebuildReserve"/> early, keeping time for the
	/// one rebuild request.
	/// </summary>
	internal static readonly TimeSpan SingleRoundBudget = TimeSpan.FromSeconds(20);

	/// <summary>The part of <see cref="SingleRoundBudget"/> kept for the rebuild request.</summary>
	internal static readonly TimeSpan SingleRoundRebuildReserve = TimeSpan.FromSeconds(5);

	/// <summary>
	/// The share of its timeout after which an empty answer or a thrown fault counts as a timeout (a slow site during
	/// the build, stale) rather than a connection fault (unreachable).
	/// </summary>
	private const double TimedOutShare = 0.9;

	/// <summary>Timeout of one probe: the first fresh answer was measured at 10-14 s.</summary>
	internal const int ProbeTimeoutMs = 20_000;

	internal const int StatusTimeoutMs = 10_000;
	internal const int RunBuildTimeoutMs = 30_000;
	private const string WorkspaceExplorerService = "ServiceModel/WorkspaceExplorerService.svc";

	private enum ProbeResult { Fresh, Stale, Unreachable }

	private TimeProvider Clock => timeProvider;

	private IRetryDelay Delay => retryDelay;

	/// <summary>
	/// The probe's request path: the entity set, <c>$select</c> of <c>Id</c> plus the expected properties, and
	/// <c>$top=0</c> so no row is read. The names are schema identifiers, so they go out unescaped.
	/// </summary>
	/// <param name="expectation">The entity and properties to probe.</param>
	/// <returns>The path relative to the site root, for <see cref="IServiceUrlBuilder.Build(string)"/>.</returns>
	internal static string BuildProbePath(ODataModelExpectation expectation) {
		IEnumerable<string> select = new[] { "Id" }
			.Concat(expectation.Properties.Where(p => !string.Equals(p, "Id", StringComparison.OrdinalIgnoreCase)))
			.Distinct(StringComparer.OrdinalIgnoreCase);
		return $"odata/{expectation.EntityName}?$select={string.Join(",", select)}&$top=0";
	}

	/// <summary>Whether a name can go into the probe URL unescaped.</summary>
	internal static bool IsIdentifier(string? name) => name is not null && IdentifierPattern().IsMatch(name);

	/// <inheritdoc />
	public ODataModelFreshness WaitUntilFresh(IReadOnlyList<ODataModelExpectation> expectations,
		ODataModelCheckMode mode, Action<string> reportStage, CancellationToken cancellationToken) {
		ArgumentNullException.ThrowIfNull(expectations);
		reportStage ??= static _ => { };
		bool singleRound = mode == ODataModelCheckMode.SingleRound;
		CheckRun run = new(this, expectations, new CheckLimits(
			singleRound ? SingleRoundBudget : Budget,
			singleRound ? SingleRoundRebuildReserve : TimeSpan.Zero,
			singleRound ? null : ReRequestAfter), reportStage, cancellationToken);
		reportStage($"odata-model: checking {string.Join(", ", expectations.Select(e => e.EntityName))}");
		if (singleRound) {
			run.ProbeRound();
			if (run.Pending.Count > 0) {
				run.ReRequest();
			}
		} else {
			run.Poll();
		}
		return new ODataModelFreshness(run.Pending.Count == 0 && run.Unreachable.Count == 0, run.Pending,
			run.Unreachable, mode == ODataModelCheckMode.SingleRound ? null : run.StatusReadable, run.ReRequested,
			run.Elapsed, run.Probed, mode);
	}

	/// <summary>The time limits of one check.</summary>
	/// <param name="Total">Wall-clock bound of the whole check, requests included.</param>
	/// <param name="ProbeReserve">Time at the end of the budget no probe or status read may use.</param>
	/// <param name="ReRequestAt">When one more rebuild is requested while still stale; null for none during the
	/// probes (a single round requests it after them).</param>
	private sealed record CheckLimits(TimeSpan Total, TimeSpan ProbeReserve, TimeSpan? ReRequestAt);

	/// <summary>The state of one check, bounded by its <see cref="CheckLimits.Total"/> from its start.</summary>
	private sealed class CheckRun(ODataModelFreshnessCheck owner, IReadOnlyList<ODataModelExpectation> expectations,
		CheckLimits limits, Action<string> reportStage, CancellationToken cancellationToken) {

		private readonly long _startedAt = owner.Clock.GetTimestamp();
		private bool _statusUnsupported;

		public List<ODataModelExpectation> Pending { get; } = [.. expectations];
		public List<ODataModelExpectation> Unreachable { get; } = [];
		public bool StatusReadable { get; private set; }
		public bool ReRequested { get; private set; }
		public bool Probed { get; private set; }
		public TimeSpan Elapsed => owner.Clock.GetElapsedTime(_startedAt);
		private TimeSpan Remaining => limits.Total - Elapsed;

		public void Poll() {
			bool firstRound = true;
			while (Pending.Count > 0 && StartRound(firstRound)) {
				firstRound = false;
				ReRequestWhenDue();
				if (ReadBuildRunning() != true) {
					ProbeRound();
				}
			}
		}

		// Pauses before every round but the first; false once the budget is spent.
		private bool StartRound(bool firstRound) {
			cancellationToken.ThrowIfCancellationRequested();
			if (!firstRound && Remaining > TimeSpan.Zero) {
				owner.Delay.Wait(PollInterval < Remaining ? PollInterval : Remaining, cancellationToken);
			}
			return Remaining > TimeSpan.Zero;
		}

		public void ProbeRound() {
			foreach (ODataModelExpectation expectation in Pending.ToList()) {
				cancellationToken.ThrowIfCancellationRequested();
				// Checked between probes too: one long round must not skip the halfway re-request.
				ReRequestWhenDue();
				int? timeout = TimeoutWithinBudget(ProbeTimeoutMs, limits.ProbeReserve);
				if (timeout is null) {
					return;
				}
				Probed = true;
				ProbeResult result = owner.Probe(expectation, timeout.Value);
				if (result == ProbeResult.Stale) {
					continue;
				}
				Pending.Remove(expectation);
				if (result == ProbeResult.Unreachable) {
					Unreachable.Add(expectation);
				}
			}
		}

		// Time-based, whatever the status said: one more rebuild once the re-request point has passed.
		private void ReRequestWhenDue() {
			if (!ReRequested && limits.ReRequestAt is { } due && Elapsed >= due) {
				ReRequest();
			}
		}

		public void ReRequest() {
			int? timeout = TimeoutWithinBudget(RunBuildTimeoutMs, TimeSpan.Zero);
			if (timeout is null) {
				return;
			}
			ReRequested = true;
			reportStage("odata-model: still stale, requesting one more OData rebuild");
			owner.RequestBuild(timeout.Value);
		}

		// The status read is an optimisation only: an unknown answer is remembered and the probe still decides.
		private bool? ReadBuildRunning() {
			int? timeout = _statusUnsupported ? null : TimeoutWithinBudget(StatusTimeoutMs, limits.ProbeReserve);
			if (timeout is null) {
				return null;
			}
			bool? running = owner.ReadBuildRunning(timeout.Value);
			if (running is null) {
				_statusUnsupported = true;
			} else {
				StatusReadable = true;
			}
			return running;
		}

		// The request's own timeout, cut to the time left before the reserve; null once that is spent.
		private int? TimeoutWithinBudget(int timeoutMs, TimeSpan reserve) {
			double remainingMs = Math.Floor((Remaining - reserve).TotalMilliseconds);
			return remainingMs < 1 ? null : (int)Math.Min(timeoutMs, remainingMs);
		}
	}

	private ProbeResult Probe(ODataModelExpectation expectation, int timeoutMs) {
		if (!IsIdentifier(expectation.EntityName)) {
			return ProbeResult.Unreachable;
		}
		SiteHttpResponse answer;
		long startedAt = timeProvider.GetTimestamp();
		try {
			answer = SiteCall.Get(client, urlBuilder.Build(BuildProbePath(expectation)), timeoutMs,
				maxAttempts: 1, delaySec: 0);
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			// A rejected sign-in is thrown, not answered with a 401. Polling a slow one would repeat it.
			return TimedOut(startedAt, timeoutMs) && !AuthenticationFailureClassifier.IsAuthenticationFailure(exception)
				? ProbeResult.Stale
				: ProbeResult.Unreachable;
		}
		return ClassifyProbeAnswer(answer, TimedOut(startedAt, timeoutMs));
	}

	private bool TimedOut(long startedAt, int timeoutMs) =>
		timeProvider.GetElapsedTime(startedAt).TotalMilliseconds >= timeoutMs * TimedOutShare;

	/// <summary>
	/// Reads a probe's answer. Fresh: an OData collection. Stale: an OData error (400 "Could not find a property",
	/// 500 while the build runs), a 404 (the model does not have the entity set yet) or a 5xx without an OData body,
	/// or no answer after the request used (nearly) its whole timeout - a slow site during the build. Unreachable: a
	/// 401/403, no answer that came back early (a connection or DNS fault), or anything else.
	/// </summary>
	/// <remarks>
	/// The HTTP status decides where the body is not OData, because the body cannot (APD-20112): .NET Framework
	/// answers a missing entity set (404) and a refused read (401) with the same "An error occurred" page, whose
	/// title names no status, and .NET answers both with no body.
	/// </remarks>
	private static ProbeResult ClassifyProbeAnswer(SiteHttpResponse answer, bool timedOut) {
		if (answer.StatusCode is 401 or 403) {
			return ProbeResult.Unreachable;
		}
		bool empty = string.IsNullOrWhiteSpace(answer.Body);
		if (!empty && ReadODataBody(answer.Body) is { } result) {
			return result;
		}
		// The status a page states in its title counts where the client reports none, or a success for an error page.
		int? status = answer.StatusCode;
		if (!empty && status is null or < 300) {
			CreatioResponseError.TryClassifyMarkupError(answer.Body, out status);
		}
		return status is 404 or >= 500 || (empty && timedOut) ? ProbeResult.Stale : ProbeResult.Unreachable;
	}

	// Fresh for an OData collection, stale for an OData error or for a routing miss that says the entity set has no
	// controller, null for any other body.
	private static ProbeResult? ReadODataBody(string body) {
		try {
			using JsonDocument document = JsonDocument.Parse(body);
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object) {
				return null;
			}
			if (root.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.Array) {
				return ProbeResult.Fresh;
			}
			if (root.TryGetProperty("error", out _)) {
				return ProbeResult.Stale;
			}
			CreatioResponseError.TryClassify(root, CreatioResponseContext.ODataPayload, out bool isUnregisteredEntity);
			return isUnregisteredEntity ? ProbeResult.Stale : null;
		} catch (JsonException) {
			return null;
		}
	}

	private bool? ReadBuildRunning(int timeoutMs) {
		try {
			string body = client.ExecutePostRequest(urlBuilder.Build($"{WorkspaceExplorerService}/IsODataBuildRunning"),
				"{}", timeoutMs, maxAttempts: 1, delaySec: 0);
			return string.IsNullOrWhiteSpace(body) ? null : jsonConverter.DeserializeObject<BoolResponse>(body)?.Value;
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			return null;
		}
	}

	private void RequestBuild(int timeoutMs) {
		try {
			client.ExecutePostRequest(urlBuilder.Build($"{WorkspaceExplorerService}/RunODataBuild"), "{}",
				timeoutMs, maxAttempts: 1, delaySec: 0);
			logger.WriteInfo("OData entities rebuild requested again: the OData model still lacked the published changes.");
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			logger.WriteWarning(
				$"Requesting the OData entities rebuild again failed: {SensitiveErrorTextRedactor.Redact(exception.Message)}");
		}
	}

	[GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,127}\z", RegexOptions.CultureInvariant)]
	private static partial Regex IdentifierPattern();
}
