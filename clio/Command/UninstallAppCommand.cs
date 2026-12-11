using ATF.Repository.Providers;
using Clio.Common;
using CommandLine;

namespace Clio.Command.PackageCommand;

[Verb("uninstall-app-remote", Aliases = new string[] { "uninstall" }, HelpText = "Uninstall application")]
public class UninstallAppOptions : BaseAppCommandOptions{}

	

public class UninstallAppCommand : BaseAppCommand<UninstallAppOptions>
{
	public UninstallAppCommand(IApplicationClient applicationClient, EnvironmentSettings settings, IDataProvider dataProvider, ApplicationManager applicationManager)
		: base(applicationClient, settings, dataProvider, applicationManager) {}
		

	protected override string ServicePath => @"/ServiceModel/AppInstallerService.svc/UninstallApp";
		
	protected override void ExecuteRemoteCommand(UninstallAppOptions options) {
		Logger.WriteInfo("Uninstalling application");
		base.ExecuteRemoteCommand(options);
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