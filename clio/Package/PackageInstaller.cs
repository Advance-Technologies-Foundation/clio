namespace Clio.Package
{
	using Clio.Common;
	using Clio.WebApplication;

	#region Class: PackageInstaller

	public class PackageInstaller : BasePackageInstaller, IPackageInstaller
	{
		#region Constructors: Public

		public PackageInstaller(IApplicationLogProvider applicationLogProvider, EnvironmentSettings environmentSettings,
				IApplicationClientFactory applicationClientFactory, IApplication application,
				IPackageArchiver packageArchiver, ISqlScriptExecutor scriptExecutor,
				IServiceUrlBuilder serviceUrlBuilder, IFileSystem fileSystem, ILogger logger, IPackageLockManager packageLockManager,
				IDesignNodeSessionGuard designNodeSessionGuard)
			: base(applicationLogProvider, environmentSettings, applicationClientFactory,  application,
				 packageArchiver,  scriptExecutor, serviceUrlBuilder,  fileSystem,  logger, packageLockManager,
				 designNodeSessionGuard) {
		}

		#endregion

		#region Properties: Protected

		protected override string InstallUrl => @"/ServiceModel/PackageInstallerService.svc/InstallPackage";

		// push-pkg upgrades installed apps, and only CreateBackup records them for restore-configuration.
		protected override bool AsksAppInfoBackupFirst => true;

		#endregion

		#region Methods: Protected

		protected override string GetRequestData(string fileName, PackageInstallOptions packageInstallOptions) =>
			packageInstallOptions == null
				? $"\"{fileName}\""
				: $" {{ \"zipPackageName\": \"{fileName}\", " +
				  "\"packageInstallOptions\": { " +
				  $"\"installSqlScript\": \"{packageInstallOptions.InstallSqlScript.ToString().ToLower()}\", " +
				  $"\"installPackageData\": \"{packageInstallOptions.InstallPackageData.ToString().ToLower()}\", " +
				  $"\"continueIfError\": \"{packageInstallOptions.ContinueIfError.ToString().ToLower()}\", " +
				  $"\"skipConstraints\": \"{packageInstallOptions.SkipConstraints.ToString().ToLower()}\", " +
				  $"\"skipValidateActions\": \"{packageInstallOptions.SkipValidateActions.ToString().ToLower()}\", " +
				  $"\"executeValidateActions\": \"{packageInstallOptions.ExecuteValidateActions.ToString().ToLower()}\", " +
				  $"\"isForceUpdateAllColumns\": \"{packageInstallOptions.IsForceUpdateAllColumns.ToString().ToLower()}\"  " +
				  " } }";

		#endregion

		#region Methods: Public

		public bool Install(string packagePath, EnvironmentSettings environmentSettings = null,
				PackageInstallOptions packageInstallOptions = null, string reportPath = null,
				bool createBackup = true)  {
			return InternalInstall(packagePath, environmentSettings, packageInstallOptions, reportPath, createBackup);
		}

		#endregion

	}

	#endregion

}