using System;
using Clio.Command.ProcessModel;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>Options for the <c>set-business-process-enabled</c> command.</summary>
/// <remarks>
/// Deliberately without <c>[RequiresPackage]</c>: the operation and the process library are part of every Creatio.
/// </remarks>
[Verb("set-business-process-enabled",
	HelpText = "Enable or disable a business process, with all its versions")]
public class SetBusinessProcessEnabledOptions : EnvironmentOptions {

	/// <summary>The process code.</summary>
	[Option("process-name", Required = false,
		HelpText = "Process code (schema name) of any version, not the caption. Give this or process-uid")]
	public string ProcessName { get; set; }

	/// <summary>The schema UId of the process.</summary>
	[Option("process-uid", Required = false,
		HelpText = "Schema UId of any version. Give this or process-name")]
	public string ProcessUid { get; set; }

	/// <summary>The requested state.</summary>
	[Option("enabled", Required = true, HelpText = "true enables the process, false disables it")]
	public bool? Enabled { get; set; }
}

/// <summary>Enables or disables a business process and reports the state read back from the environment.</summary>
public class SetBusinessProcessEnabledCommand(IProcessEnabledService service, ILogger logger)
	: Command<SetBusinessProcessEnabledOptions> {

	/// <inheritdoc />
	public override int Execute(SetBusinessProcessEnabledOptions options) {
		if (options.Enabled is not { } enabled) {
			logger.WriteError("enabled is required: true or false.");
			return 1;
		}
		bool hasName = !string.IsNullOrWhiteSpace(options.ProcessName);
		if (hasName == !string.IsNullOrWhiteSpace(options.ProcessUid)) {
			logger.WriteError(hasName
				? "Give only one of process-name and process-uid."
				: "Give process-name or process-uid.");
			return 1;
		}
		ProcessEnabledResult result;
		try {
			result = service.SetEnabled(new ProcessIdentity(options.ProcessName, options.ProcessUid, null), enabled);
		} catch (ProcessEnabledException exception) {
			logger.WriteError(exception.Message);
			return 1;
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// Only the first read gets here, so the message can say that nothing was sent.
			logger.WriteError("The process library could not be read, so nothing was changed: "
				+ (UntrustedText.Fenced(exception.Message) ?? exception.GetType().Name));
			return 1;
		}
		string state = enabled ? "enabled" : "disabled";
		if (!result.Changed) {
			logger.WriteInfo($"Process {ProcessEnabledService.Label(result.Name)} ({result.UId}) is already {state}. Nothing was changed.");
			return 0;
		}
		logger.WriteInfo($"Process {ProcessEnabledService.Label(result.Name)} ({result.UId}) is now {state}, with all its versions. "
			+ (enabled
				? "Signals can start it again, and the start timers of its active version are scheduled again."
				: "It does not start by hand, by a signal or by a timer. An enabled process that calls it as a sub-process "
					+ "still runs it, and running instances continue."));
		return 0;
	}
}
