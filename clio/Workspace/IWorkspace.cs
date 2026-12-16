namespace Clio.Workspaces
{
	using System.Collections.Generic;
	using Clio.Command;

	#region Interface: IWorkspace

	public interface IWorkspace
	{
		#region Properties: Public

		WorkspaceSettings WorkspaceSettings { get; }
		bool IsWorkspace { get; }

		#endregion

		#region Methods: Public

		void SaveWorkspaceSettings();
		void Create(string environmentName, bool isAddedPackageNames = false, bool force = false);

		/// <summary>
		/// The local checks <see cref="Create"/> runs first - not inside an existing workspace, no conflicting
		/// template folders - so a caller can run them before a step that needs the environment.
		/// </summary>
		/// <exception cref="System.InvalidOperationException">A check failed; the message says which.</exception>
		void ValidateCanCreate(bool force = false);
		void Restore(WorkspaceOptions restoreWorkspaceOptions);
		void Install(string creatioPackagesZipName = null, bool useApplicationInstaller = false,
			bool createBackup = true, bool allowPackagesOnlyBackup = false);
		void InstallUsingApplicationInstaller(string creatioPackagesZipName = null);
		void AddPackageIfNeeded(string packageName);
		void SaveWorkspaceEnvironment(string environmentName);
		void PublishZipToFolder(string zipFileName, string destionationFolderPath, bool overrideFile);
		string PublishToFolder(string workspacePath, string appStorePath, string appName, string appVersion, string branch = null);
		string PublishToFile(string workspacePath, string filePath, string appVersion);
		string GetWorkspaceApplicationCode();
		IEnumerable<string> GetFilteredPackages();

		/// <summary>
		/// Returns workspace packages plus external packages and their dependencies for publishing.
		/// </summary>
		IEnumerable<string> GetPublishPackages();
		#endregion

	}

	#endregion

}
