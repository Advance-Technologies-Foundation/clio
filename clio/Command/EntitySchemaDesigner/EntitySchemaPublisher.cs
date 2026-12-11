using System;
using System.Diagnostics;
using System.Globalization;
using Clio.Common;

namespace Clio.Command.EntitySchemaDesigner;

/// <summary>
/// Publishes saved entity-schema changes and, when the change is visible in the OData contract,
/// requests the OData entities rebuild.
/// </summary>
internal interface IEntitySchemaPublisher
{
	/// <summary>
	/// Publishes the configuration so a saved schema or column compiles into it, then requests the OData
	/// entities rebuild when <paramref name="impact"/> says the OData contract changed.
	/// </summary>
	/// <param name="options">Remote command options identifying the target environment.</param>
	/// <param name="schemaName">Schema whose changes are being published, used in progress messages.</param>
	/// <param name="savedContext">What was saved, phrased for the failure message.</param>
	/// <param name="impact">Whether the saved change alters the published OData contract.</param>
	/// <param name="deadline">The caller's own time limit, or <see langword="null"/> for none. When given, the
	/// publish request gets what is left of it after the OData gate, less <paramref name="reserve"/>, and is not sent
	/// when nothing is left.</param>
	/// <param name="reserve">The time the caller still needs after the publish (its read-backs).</param>
	void PublishSavedChanges(RemoteCommandOptions options, string schemaName, string savedContext,
		ODataContractImpact impact, RequestDeadline deadline = null, TimeSpan reserve = default);
}

/// <inheritdoc />
internal sealed class EntitySchemaPublisher : IEntitySchemaPublisher
{
	internal const string ODataBuildRequestFailedWarningFragment = "requesting the OData entities rebuild failed";

	private readonly IRemoteEntitySchemaDesignerClient _client;
	private readonly IODataBuildGate _oDataBuildGate;
	private readonly ILogger _logger;

	public EntitySchemaPublisher(IRemoteEntitySchemaDesignerClient client, IODataBuildGate oDataBuildGate,
		ILogger logger) {
		_client = client;
		_oDataBuildGate = oDataBuildGate;
		_logger = logger;
	}

	/// <inheritdoc />
	public void PublishSavedChanges(RemoteCommandOptions options, string schemaName, string savedContext,
		ODataContractImpact impact, RequestDeadline deadline = null, TimeSpan reserve = default) {
		// A rebuild left running by an earlier mutation holds the configuration metadata file open, and a
		// publish that starts inside that window fails on a sharing violation. Wait it out first.
		// A caller whose limit is already used up does not start the gate's probes either.
		ThrowWhenNoTimeLeft(deadline, reserve, schemaName, savedContext);
		_oDataBuildGate.WaitUntilIdle(options, schemaName);
		int? timeoutMilliseconds = null;
		if (deadline is not null) {
			TimeSpan left = ThrowWhenNoTimeLeft(deadline, reserve, schemaName, savedContext);
			timeoutMilliseconds = (int)Math.Min(left.TotalMilliseconds,
				RemoteEntitySchemaDesignerClient.PublishConfigurationTimeoutMs);
		}
		Stopwatch stopwatch = Stopwatch.StartNew();
		try {
			_client.PublishConfigurationChanges(options, timeoutMilliseconds);
		} catch (Exception exception) {
			throw new InvalidOperationException(
				$"Schema '{schemaName}' {savedContext}, but publishing the configuration failed: {exception.Message} " +
				"Until the configuration is built (for example via compile-creatio), it stays invisible to lookup " +
				"pickers, sys-setting reference schema lists, and OData.",
				exception);
		}
		stopwatch.Stop();
		_logger.WriteInfo(
			$"Schema '{schemaName}' published in {stopwatch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s.");
		if (impact == ODataContractImpact.Unchanged) {
			// Nothing to rebuild: the published contract is identical to the one already on disk, so the
			// 90-120s background compilation would produce the same document and only get in the way of the
			// next publish. See ODataContractImpact for what the contract actually carries.
			return;
		}
		try {
			_client.RunODataBuild(options);
			_logger.WriteInfo($"OData entities rebuild requested for '{schemaName}'.");
		} catch (Exception odataException) when (ODataBuildFaults.IsExpected(odataException)) {
			_logger.WriteWarning(
				$"Schema '{schemaName}' was published, but {ODataBuildRequestFailedWarningFragment}: " +
				$"{odataException.Message} It is usable; it may not be reachable over OData until an OData build runs.");
		}
	}

	// What is left of the caller's limit for the publish; throws when nothing is.
	private static TimeSpan ThrowWhenNoTimeLeft(RequestDeadline deadline, TimeSpan reserve, string schemaName,
		string savedContext) {
		if (deadline is null) {
			return TimeSpan.MaxValue;
		}
		TimeSpan left = deadline.Remaining - reserve;
		if (left <= TimeSpan.Zero) {
			throw new InvalidOperationException(
				$"Schema '{schemaName}' {savedContext}, but the call's time limit of "
				+ $"{deadline.Budget.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s ran out before the "
				+ "publish could be sent; the publish was not sent.");
		}
		return left;
	}
}
