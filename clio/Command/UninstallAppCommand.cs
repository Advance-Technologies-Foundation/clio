using System;
using ATF.Repository.Providers;
using Clio.Common;
using CommandLine;

namespace Clio.Command.PackageCommand;

[Verb("uninstall-app-remote", Aliases = new string[] { "uninstall" }, HelpText = "Uninstall application")]
public class UninstallAppOptions : BaseAppCommandOptions{}

	

public class UninstallAppCommand : BaseAppCommand<UninstallAppOptions>
{
	private readonly IApplicationDeletionVerifier _deletionVerifier;

	public UninstallAppCommand(IApplicationClient applicationClient, EnvironmentSettings settings,
		IDataProvider dataProvider, ApplicationManager applicationManager,
		IApplicationDeletionVerifier deletionVerifier = null)
		: base(applicationClient, settings, dataProvider, applicationManager) {
		_deletionVerifier = deletionVerifier;
	}

	/// <summary>
	/// Gets or sets whether the command records the application before the uninstall and reads it back after.
	/// The <c>delete-app</c> MCP tool turns it off: it runs the same snapshot and read-back itself, as phases of
	/// its structured response.
	/// </summary>
	public bool VerifyRemoval { get; set; } = true;

	protected override string ServicePath => @"/ServiceModel/AppInstallerService.svc/UninstallApp";

	/// <summary>
	/// UninstallApp answers success while leaving rows behind (a SysPackage row that breaks the next create-app of
	/// the same name), so a success is confirmed by reading SysInstalledApp, SysPackage and SysSchema back.
	/// </summary>
	protected override void ExecuteRemoteCommand(UninstallAppOptions options) {
		Logger.WriteInfo("Uninstalling application");
		ApplicationDeletionSnapshot snapshot = TakeSnapshot(options);
		base.ExecuteRemoteCommand(options);
		if (snapshot is null || !CommandSuccess) {
			return;
		}
		ApplicationDeletionReadBack readBack;
		try {
			readBack = _deletionVerifier.ReadBack(snapshot);
		} catch (Exception exception) {
			// The uninstall stands; only its verification failed, as on the MCP surface.
			Logger.WriteWarning("Could not verify the removal after the uninstall: "
				+ ApplicationDeletionReadBack.RedactReason(exception));
			return;
		}
		try {
			readBack = _deletionVerifier.ResetConfigurationCache(readBack) ?? readBack;
		} catch (Exception exception) {
			readBack = readBack with {
				Warnings = [..readBack.Warnings, ApplicationDeletionReadBack.DescribeCacheNotReset(exception)]
			};
		}
		foreach (ApplicationDeletionLeftover leftover in readBack.Leftovers) {
			Logger.WriteError($"The uninstall left {leftover.Kind} row '{leftover.Name}' in the environment.");
		}
		if (readBack.Leftovers.Count > 0) {
			CommandSuccess = false;
		}
		foreach (string warning in readBack.Warnings) {
			Logger.WriteWarning(warning);
		}
	}

	private ApplicationDeletionSnapshot TakeSnapshot(UninstallAppOptions options) {
		if (!VerifyRemoval || _deletionVerifier is null) {
			return null;
		}
		try {
			return _deletionVerifier.Snapshot(options.Name);
		} catch (Exception exception) {
			Logger.WriteWarning("Could not read the application before the uninstall, so its removal is not "
				+ $"verified: {ApplicationDeletionReadBack.RedactReason(exception)}");
			return null;
		}
	}

	/// <summary>
	/// Creatio answers a refused uninstall with HTTP 200 and <c>success:false</c>: without reading the body,
	/// the command printed "Done" and exited 0 while the application stayed installed.
	/// </summary>
	protected override void ProceedResponse(string response, UninstallAppOptions options) {
		if (AppInstallerServiceResponse.TryGetRefusal(response, out string reason)) {
			Logger.WriteError($"The environment refused to uninstall application '{options.Name}': {reason}");
			CommandSuccess = false;
		}
	}

}