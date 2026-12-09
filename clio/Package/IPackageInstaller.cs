namespace Clio.Package
{

	#region Interface: IPackageDownloader

	public interface IPackageInstaller
	{

		#region Methods: Public

		/// <param name="allowPackagesOnlyBackup">Whether a backup of the packages only may replace the app-aware backup
		/// Creatio refuses with ValidateException, as it does for an archive whose packages carry more than one app's
		/// descriptor. Without it that refusal stops the installation.</param>
		bool Install(string packagePath, EnvironmentSettings environmentSettings = null,
			PackageInstallOptions packageInstallOptions = null, string reportPath = null, bool createBackup = true,
			bool allowPackagesOnlyBackup = false);

		#endregion

	}

	#endregion

}