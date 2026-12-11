using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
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

/// <summary>What <see cref="IODataModelFreshnessCheck.WaitUntilFresh"/> found.</summary>
/// <param name="Confirmed">Every expected entity answered an OData read of its expected properties.</param>
/// <param name="NotConfirmed">The expectations that never answered within the budget; empty when confirmed.</param>
/// <param name="BuildStatusReadable">Whether the environment answered <c>IsODataBuildRunning</c> with a usable
/// value at least once. Platforms without the method (8.3.4 answers 404) report <see langword="false"/>; the probe
/// still decides.</param>
/// <param name="RebuildReRequested">Whether one more <c>RunODataBuild</c> was requested while the model stayed stale.</param>
/// <param name="Waited">Wall-clock time the check took.</param>
public sealed record ODataModelFreshness(
	bool Confirmed,
	IReadOnlyList<ODataModelExpectation> NotConfirmed,
	bool BuildStatusReadable,
	bool RebuildReRequested,
	TimeSpan Waited);

/// <summary>
/// Waits, within a fixed budget, until the OData model serves the entities and columns a schema change added.
/// </summary>
public interface IODataModelFreshnessCheck {
	/// <summary>
	/// Probes each expectation with <c>GET odata/&lt;Entity&gt;?$select=Id,&lt;properties&gt;&amp;$top=0</c> until all
	/// answer or the budget is spent, requesting one more OData rebuild halfway through while the model is still stale.
	/// </summary>
	/// <param name="expectations">The entities and properties to confirm.</param>
	/// <param name="reportStage">Receives a progress line for the caller's progress channel.</param>
	/// <returns>What was confirmed and what was not.</returns>
	ODataModelFreshness WaitUntilFresh(IReadOnlyList<ODataModelExpectation> expectations, Action<string> reportStage);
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
/// the signal. The budget (<see cref="Budget"/>, at most <see cref="PollAttemptCount"/> rounds) sits well above the
/// measured norm; when the model is still stale after <see cref="ReRequestAfterAttempt"/> rounds and no build is
/// reported running, one more <c>RunODataBuild</c> is requested, the way the designer's "Save and Publish" does.
/// Every fault of a probe or a status read is absorbed: the schema change is already saved, and this check only
/// decides what the caller is told about OData.
/// </remarks>
internal sealed class ODataModelFreshnessCheck(
	IApplicationClient client,
	IServiceUrlBuilder urlBuilder,
	IJsonConverter jsonConverter,
	IRetryDelay retryDelay,
	ILogger logger) : IODataModelFreshnessCheck {

	/// <summary>Rounds after the first one; with <see cref="PollInterval"/> about 90 s of waiting.</summary>
	internal const int PollAttemptCount = 18;

	/// <summary>The round after which one more OData rebuild is requested while the model is still stale.</summary>
	internal const int ReRequestAfterAttempt = 9;

	/// <summary>Pause between rounds.</summary>
	internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

	/// <summary>Wall-clock bound of the whole check, probes included.</summary>
	internal static readonly TimeSpan Budget = TimeSpan.FromSeconds(90);

	/// <summary>Timeout of one probe: the first fresh answer was measured at 10-14 s.</summary>
	internal const int ProbeTimeoutMs = 20_000;

	private const int StatusTimeoutMs = 10_000;
	private const int RunBuildTimeoutMs = 30_000;
	private const string WorkspaceExplorerService = "ServiceModel/WorkspaceExplorerService.svc";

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

	/// <inheritdoc />
	public ODataModelFreshness WaitUntilFresh(IReadOnlyList<ODataModelExpectation> expectations,
		Action<string> reportStage) {
		ArgumentNullException.ThrowIfNull(expectations);
		reportStage ??= static _ => { };
		List<ODataModelExpectation> pending = [.. expectations];
		Stopwatch stopwatch = Stopwatch.StartNew();
		BuildStatus status = new();
		bool reRequested = false;
		reportStage($"odata-model: checking {string.Join(", ", pending.Select(e => e.EntityName))}");
		for (int attempt = 0; attempt <= PollAttemptCount && pending.Count > 0; attempt++) {
			if (attempt > 0) {
				if (stopwatch.Elapsed >= Budget) {
					break;
				}
				retryDelay.Wait(PollInterval);
			}
			if (ReadBuildRunning(status) == true) {
				continue;
			}
			// The re-request round is reached once, so the rebuild is requested at most once.
			reRequested |= ProbeAndReRequest(pending, attempt, reportStage);
		}
		stopwatch.Stop();
		return new ODataModelFreshness(pending.Count == 0, pending, status.Readable, reRequested, stopwatch.Elapsed);
	}

	/// <summary>What the status method has said so far during one check.</summary>
	private sealed class BuildStatus {
		/// <summary>It answered with a usable value at least once.</summary>
		public bool Readable { get; set; }

		/// <summary>It gave no usable answer once; it is not asked again during this check.</summary>
		public bool Unsupported { get; set; }
	}

	// The status read is an optimisation only: an unknown answer is remembered and the probe still decides.
	private bool? ReadBuildRunning(BuildStatus status) {
		if (status.Unsupported) {
			return null;
		}
		bool? running = ReadBuildRunning();
		if (running is null) {
			status.Unsupported = true;
		} else {
			status.Readable = true;
		}
		return running;
	}

	// Drops every fresh expectation; on the re-request round, with some still stale, requests one more rebuild.
	// Returns whether it requested one.
	private bool ProbeAndReRequest(List<ODataModelExpectation> pending, int attempt, Action<string> reportStage) {
		pending.RemoveAll(IsFresh);
		if (attempt != ReRequestAfterAttempt || pending.Count == 0) {
			return false;
		}
		reportStage("odata-model: still stale, requesting one more OData rebuild");
		RequestBuild();
		return true;
	}

	private bool IsFresh(ODataModelExpectation expectation) {
		try {
			string body = client.ExecuteGetRequest(urlBuilder.Build(BuildProbePath(expectation)), ProbeTimeoutMs,
				maxAttempts: 1, delaySec: 0);
			if (string.IsNullOrWhiteSpace(body)) {
				return false;
			}
			using JsonDocument document = JsonDocument.Parse(body);
			return document.RootElement.ValueKind == JsonValueKind.Object
				&& document.RootElement.TryGetProperty("value", out JsonElement value)
				&& value.ValueKind == JsonValueKind.Array;
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			return false;
		}
	}

	private bool? ReadBuildRunning() {
		try {
			string body = client.ExecutePostRequest(urlBuilder.Build($"{WorkspaceExplorerService}/IsODataBuildRunning"),
				"{}", StatusTimeoutMs, maxAttempts: 1, delaySec: 0);
			return string.IsNullOrWhiteSpace(body) ? null : jsonConverter.DeserializeObject<BoolResponse>(body)?.Value;
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			return null;
		}
	}

	private void RequestBuild() {
		try {
			client.ExecutePostRequest(urlBuilder.Build($"{WorkspaceExplorerService}/RunODataBuild"), "{}",
				RunBuildTimeoutMs, maxAttempts: 1, delaySec: 0);
			logger.WriteInfo("OData entities rebuild requested again: the OData model still lacked the published changes.");
		} catch (Exception exception) when (!McpExceptionPolicy.IsUnrecoverable(exception)) {
			logger.WriteWarning(
				$"Requesting the OData entities rebuild again failed: {SensitiveErrorTextRedactor.Redact(exception.Message)}");
		}
	}
}
