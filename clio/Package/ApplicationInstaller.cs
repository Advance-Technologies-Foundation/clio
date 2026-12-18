using System.IO;
using System.IO.Abstractions;
using System.Text.Json;
using Clio.Requests;
using CreatioModel;
using Clio.Common;
using Clio.WebApplication;
using IFileSystem = Clio.Common.IFileSystem;

namespace Clio.Package
{

	public class ApplicationInstaller : BasePackageInstaller, IApplicationInstaller
	{
		#region Fields: Private
		
		private bool? _checkCompilationErrors;
		
		#endregion

		#region Constructors: Public

		public ApplicationInstaller(IApplicationLogProvider applicationLogProvider, EnvironmentSettings environmentSettings,
			IApplicationClientFactory applicationClientFactory, IApplication application,
			IPackageArchiver packageArchiver, ISqlScriptExecutor scriptExecutor,
			IServiceUrlBuilder serviceUrlBuilder, IFileSystem fileSystem, ILogger logger, IPackageLockManager packageLockManager,
			IDesignNodeSessionGuard designNodeSessionGuard)
			: base(applicationLogProvider, environmentSettings, applicationClientFactory, application,
				packageArchiver, scriptExecutor, serviceUrlBuilder, fileSystem, logger, packageLockManager,
				designNodeSessionGuard) { }

		#endregion

		#region Properties: Protected

		protected override string InstallUrl => @"/ServiceModel/AppInstallerService.svc/InstallAppFromFile";

		protected string UnInstallUrl => @"/ServiceModel/AppInstallerService.svc/UninstallApp";

		/// <inheritdoc />
		protected override bool ThrowInvalidGZipArchiveInstallException => true;

		#endregion

		#region Methods: Private

		private bool InternalUnInstall(SysInstalledApp appInfo, EnvironmentSettings environmentSettings){
			using IOwnedApplicationClient client = _applicationClientFactory.CreateOwnedClient(environmentSettings);
			string completeUrl = GetCompleteUrl(UnInstallUrl, environmentSettings);
			_logger.WriteInfo($"Uninstalling {appInfo.Code}");
			string result = client.ExecutePostRequest(completeUrl, "\"" + appInfo.Id + "\"");
			// HTTP 200 with success:false is Creatio's refusal; reporting it as uninstalled hid it.
			if (AppInstallerServiceResponse.TryGetRefusal(result, out string reason)) {
				_logger.WriteError($"The environment refused to uninstall application {appInfo.Code}: {reason}");
				return false;
			}
			_logger.WriteInfo($"Application {appInfo.Code} uninstalled");
			return true;
		}

		#endregion

		#region Methods: Protected

		protected override string GetRequestData(string fileName, PackageInstallOptions packageInstallOptions) {
			IFileInfo fileInfo = _fileSystem.GetFilesInfos(fileName);
			string code = _fileSystem.GetFileNameWithoutExtension(fileInfo);
			InstallAppRequest request = new() {
				Name = code,
				Code = code,
				ZipPackageName = fileName,
				LastUpdateString = 0,
				CheckCompilationErrors = _checkCompilationErrors
			};
			return JsonSerializer.Serialize(request);
		}

		#endregion

		#region Methods: Public

		public bool Install(string packagePath, EnvironmentSettings environmentSettings = null,
			string reportPath = null, bool? checkCompilationErrors = null, bool createBackup = true,
			bool allowPackagesOnlyBackup = false)
		{
			_checkCompilationErrors = checkCompilationErrors;
			return InternalInstall(packagePath, environmentSettings, null, reportPath, createBackup,
				allowPackagesOnlyBackup);
		}

		public bool UnInstall(SysInstalledApp appInfo, EnvironmentSettings environmentSettings = null,
			string reportPath = null){
			return InternalUnInstall(appInfo, environmentSettings);
		}

		#endregion

	}
}
