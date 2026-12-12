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
/// <param name="Properties">The OData property names the change added or retyped: a lookup column is selected as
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
/// <param name="Unreachable">The expectations whose probe could not run: the site refused it (401/403), answered
/// with no body (a connection fault) or with something that is not OData. Not a stale model, so they are not
/// waited for.</param>
/// <param name="BuildStatusReadable">Whether the environment answered <c>IsODataBuildRunning</c> with a usable
/// value at least once; <see langword="null"/> when the check did not ask (a single round). Platforms without the
/// method (8.3.4 answers 404) report <see langword="false"/>; the probe still decides.</param>
/// <param name="RebuildReRequested">Whether one more <c>RunODataBuild</c> was requested while the model stayed stale.</param>
/// <param name="Waited">Wall-clock time the check took.</param>
/// <param name="Probed">Whether at least one OData read ran; <see langword="false"/> when the status reported a
/// build running for the whole budget.</param>
/// <param name="Mode">How the check ran.</param>
public sealed record ODataModelFreshness(
	bool Confirmed,
	IReadOnlyList<ODataModelExpectation> NotConfirmed,
	IReadOnlyList<ODataModelExpectation> Unreachable,
	bool? BuildStatusReadable,
	bool RebuildReRequested,
	TimeSpan Waited,
	bool Probed,
	ODataModelCheckMode Mode);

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
/// 'X' on type '…'" (or a 500 while the build runs) until the build finishes. Measured on 8.3.4 (APD-20112): every
/// schema change was stale at once and fresh within 20-35 s; the first fresh answer takes 10-14 s, later ones
/// 0.1 s; one site stayed stale for more than ten minutes. 8.3.4 has no <c>IsODataBuildRunning</c> (404), so the
/// status method is only an optimisation here - while it says a build is running the probe is skipped - and never
/// the signal. The budget (<see cref="Budget"/>) sits well above the measured norm and bounds the whole check: every
/// request gets at most the time left. When the model is still stale once half the budget has passed, one more
/// <c>RunODataBuild</c> is requested, the way the designer's "Save and Publish" does. A probe the site refuses
/// (401/403), answers with no body (a connection fault) or answers with something that is not OData is reported as
/// unreachable at once, not waited for. Every fault is absorbed: the schema change is already saved, and this
/// check only decides what the caller is told about OData.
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
		CheckRun run = new(this, expectations, timeProvider.GetTimestamp(), cancellationToken);
		reportStage($"odata-model: checking {string.Join(", ", expectations.Select(e => e.EntityName))}");
		if (mode == ODataModelCheckMode.SingleRound) {
			run.ProbeRound();
			if (run.Pending.Count > 0) {
				run.ReRequest(reportStage);
			}
		} else {
			run.Poll(reportStage);
		}
		return new ODataModelFreshness(run.Pending.Count == 0 && run.Unreachable.Count == 0, run.Pending,
			run.Unreachable, mode == ODataModelCheckMode.SingleRound ? null : run.StatusReadable, run.ReRequested,
			run.Elapsed, run.Probed, mode);
	}

	/// <summary>The state of one check, bounded by <see cref="Budget"/> from its start.</summary>
	private sealed class CheckRun(ODataModelFreshnessCheck owner, IReadOnlyList<ODataModelExpectation> expectations,
		long startedAt, CancellationToken cancellationToken) {

		private bool _statusUnsupported;

		public List<ODataModelExpectation> Pending { get; } = [.. expectations];
		public List<ODataModelExpectation> Unreachable { get; } = [];
		public bool StatusReadable { get; private set; }
		public bool ReRequested { get; private set; }
		public bool Probed { get; private set; }
		public TimeSpan Elapsed => owner.Clock.GetElapsedTime(startedAt);
		private TimeSpan Remaining => Budget - Elapsed;

		public void Poll(Action<string> reportStage) {
			bool firstRound = true;
			while (Pending.Count > 0 && StartRound(firstRound)) {
				firstRound = false;
				// Time-based, whatever the status said: one more rebuild once half the budget has passed.
				if (!ReRequested && Elapsed >= ReRequestAfter) {
					ReRequest(reportStage);
				}
				if (ReadBuildRunning() != true) {
					ProbeRound();
				}
			}
		}

		// Pauses before every round but the first; false once the budget is spent.
		private bool StartRound(bool firstRound) {
			cancellationToken.ThrowIfCancellationRequested();
			if (!firstRound && Remaining > TimeSpan.Zero) {
				owner.Delay.Wait(PollInterval < Remaining ? PollInterval : Remaining);
				cancellationToken.ThrowIfCancellationRequested();
			}
			return Remaining > TimeSpan.Zero;
		}

		public void ProbeRound() {
			foreach (ODataModelExpectation expectation in Pending.ToList()) {
				cancellationToken.ThrowIfCancellationRequested();
				int? timeout = TimeoutWithinBudget(ProbeTimeoutMs);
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

		public void ReRequest(Action<string> reportStage) {
			int? timeout = TimeoutWithinBudget(RunBuildTimeoutMs);
			if (timeout is null) {
				return;
			}
			ReRequested = true;
			reportStage("odata-model: still stale, requesting one more OData rebuild");
			owner.RequestBuild(timeout.Value);
		}

		// The status read is an optimisation only: an unknown answer is remembered and the probe still decides.
		private bool? ReadBuildRunning() {
			int? timeout = _statusUnsupported ? null : TimeoutWithinBudget(StatusTimeoutMs);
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

		// The request's own timeout, cut to the time left; null once the budget is spent.
		private int? TimeoutWithinBudget(int timeoutMs) {
			double remainingMs = Math.Floor(Remaining.TotalMilliseconds);
			return remainingMs < 1 ? null : (int)Math.Min(timeoutMs, remainingMs);
		}
	}

	private ProbeResult Probe(ODataModelExpectation expectation, int timeoutMs) {
		if (!IsIdentifier(expectation.EntityName)) {
			return ProbeResult.Unreachable;
		}
		string body;
		try {
			body = client.ExecuteGetRequest(urlBuilder.Build(BuildProbePath(expectation)), timeoutMs,
				maxAttempts: 1, delaySec: 0);
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			return ProbeResult.Unreachable;
		}
		return ClassifyProbeAnswer(body, timedOutEarly: timeoutMs < ProbeTimeoutMs);
	}

	/// <summary>
	/// Reads a probe's answer. Fresh: an OData collection. Stale: an OData error (400 "Could not find a property",
	/// 404 for an entity set the model does not have yet, 500 while the build runs), or no body when the request had
	/// less than its full timeout because the budget ran out. Unreachable: a 401/403 or other error page, no body at
	/// all (the transport reports a connection fault, a DNS fault and a timeout that way), or anything else.
	/// </summary>
	private static ProbeResult ClassifyProbeAnswer(string? body, bool timedOutEarly) {
		if (string.IsNullOrWhiteSpace(body)) {
			return timedOutEarly ? ProbeResult.Stale : ProbeResult.Unreachable;
		}
		if (CreatioResponseError.TryClassifyMarkupError(body, out int? status)) {
			return status is 404 or >= 500 ? ProbeResult.Stale : ProbeResult.Unreachable;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(body);
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object) {
				return ProbeResult.Unreachable;
			}
			if (root.TryGetProperty("value", out JsonElement value) && value.ValueKind == JsonValueKind.Array) {
				return ProbeResult.Fresh;
			}
			return root.TryGetProperty("error", out _) ? ProbeResult.Stale : ProbeResult.Unreachable;
		} catch (JsonException) {
			return ProbeResult.Unreachable;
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
