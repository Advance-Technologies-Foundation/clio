using System;
using CreatioModel;

namespace Clio.Package
{

	#region Interface: IPackageDownloader

	public interface IApplicationInstaller
	{

		#region Methods: Public

		/// <param name="allowPackagesOnlyBackup">Whether a backup of the packages only may replace the app-aware backup
		/// Creatio refuses with ValidateException, as it does for an archive whose packages carry more than one app's descriptor. Without it that refusal
		/// stops the installation.</param>
		bool Install(string packagePath, EnvironmentSettings environmentSettings = null,
			string reportPath = null, bool? checkCompilationErrors = null, bool createBackup = true,
			bool allowPackagesOnlyBackup = false);

		bool UnInstall(SysInstalledApp appInfo, EnvironmentSettings environmentSettings = null,
			string reportPath = null);

		#endregion

	}

	#endregion

}