using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using ATF.Repository;
using ATF.Repository.Providers;
using Clio.Common;
using CommandLine;
using CreatioModel;
using OneOf.Types;

namespace Clio.Command.PackageCommand;

public class BaseAppCommandOptions : RemoteCommandOptions
{

	[Value(0, MetaName = "Name", Required = true, HelpText = "Application name")]
	public string Name
	{
		get; set;
	}
}

public class BaseAppCommand<T>: RemoteCommand<T> where T : BaseAppCommandOptions 
{

	private readonly IDataProvider _dataProvider;
	protected readonly ApplicationManager _applicationManager;

	public BaseAppCommand(IApplicationClient applicationClient, EnvironmentSettings environmentSettings, 
		IDataProvider dataProvider, ApplicationManager applicationManager) 
		: base(applicationClient, environmentSettings){
		_dataProvider = dataProvider;
		_applicationManager = applicationManager;
	}

	protected List<SysInstalledApp> GetApplicationList() => InstalledAppLookup.ReadAll(_dataProvider);

		
	protected SysInstalledApp GetAppFromAppName(string name){
		var app = GetApplicationList()
			.FirstOrDefault(a => InstalledAppLookup.Matches(a, name));
		if (app == null) {
			throw new ItemNotFoundException($"Application with name '{name}' not found.");
		}
		return app;
	}
		
	protected Guid GetAppIdFromAppName(string name) => GetAppFromAppName(name).Id;

	protected override string GetRequestData(T options) {
		if (Guid.TryParse(options.Name, out Guid appid)) {
			return "\"" + appid + "\"";
		} else {
			return "\"" + GetAppIdFromAppName(options.Name) + "\"";
		}
	}

}

/// <summary>
/// How the application commands find an installed application by its name or code. <c>delete-app</c>'s snapshot
/// uses the same source and match, so it records the application the uninstall removes.
/// </summary>
internal static class InstalledAppLookup
{

	/// <summary>Reads every installed application through the data provider.</summary>
	internal static List<SysInstalledApp> ReadAll(IDataProvider dataProvider) =>
		AppDataContextFactory.GetAppDataContext(dataProvider)
			.Models<SysInstalledApp>()
			.ToList();

	/// <summary>Whether the application's name or code equals <paramref name="name"/>, ignoring case.</summary>
	internal static bool Matches(SysInstalledApp app, string name) =>
		string.Equals(app.Name?.ToUpper(), name.ToUpper(), StringComparison.Ordinal)
		|| string.Equals(app.Code?.ToUpper(), name.ToUpper(), StringComparison.Ordinal);
}
