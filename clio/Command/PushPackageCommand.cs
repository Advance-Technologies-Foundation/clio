namespace Clio.Command
{
	using System;
	using System.Collections.Generic;
	using System.Linq;
	using System.Threading.Tasks;
	using Clio.Common;
	using Clio.Package;
	using CommandLine;

	#region Class: PushPkgOptions

	[Verb("push-pkg", Aliases = new string[] { "install", "push" }, HelpText = "Install package on a web application")]
	public class PushPkgOptions : InstallOptions
	{
		#region Properties: Public

		[Option("install-sql-script", Required = false, HelpText = "Install sql script")]
		public bool? InstallSqlScript { get; set; }

		[Option("InstallSqlScript", Required = false, Hidden = true, HelpText = "Alias for --install-sql-script")]
		public bool? InstallSqlScriptAlias {
			get => InstallSqlScript;
			set { InstallSqlScript = value; }
		}

		[Option("install-package-data", Required = false, HelpText = "Install package data")]
		public bool? InstallPackageData { get; set; }

		[Option("InstallPackageData", Required = false, Hidden = true, HelpText = "Alias for --install-package-data")]
		public bool? InstallPackageDataAlias {
			get => InstallPackageData;
			set { InstallPackageData = value; }
		}

		[Option("continue-if-error", Required = false, HelpText = "Continue if error")]
		public bool? ContinueIfError { get; set; }

		[Option("ContinueIfError", Required = false, Hidden = true, HelpText = "Alias for --continue-if-error")]
		public bool? ContinueIfErrorAlias {
			get => ContinueIfError;
			set { ContinueIfError = value; }
		}

		[Option("skip-constraints", Required = false, HelpText = "Skip constraints")]
		public bool? SkipConstraints { get; set; }

		[Option("SkipConstraints", Required = false, Hidden = true, HelpText = "Alias for --skip-constraints")]
		public bool? SkipConstraintsAlias {
			get => SkipConstraints;
			set { SkipConstraints = value; }
		}

		[Option("skip-validate-actions", Required = false, HelpText = "Skip validate actions")]
		public bool? SkipValidateActions { get; set; }

		[Option("SkipValidateActions", Required = false, Hidden = true, HelpText = "Alias for --skip-validate-actions")]
		public bool? SkipValidateActionsAlias {
			get => SkipValidateActions;
			set { SkipValidateActions = value; }
		}

		[Option("execute-validate-actions", Required = false, HelpText = "Execute validate actions")]
		public bool? ExecuteValidateActions { get; set; }

		[Option("ExecuteValidateActions", Required = false, Hidden = true, HelpText = "Alias for --execute-validate-actions")]
		public bool? ExecuteValidateActionsAlias {
			get => ExecuteValidateActions;
			set { ExecuteValidateActions = value; }
		}

		[Option("is-force-update-all-columns", Required = false, HelpText = "Is force update all columns")]
		public bool? IsForceUpdateAllColumns { get; set; }

		[Option("IsForceUpdateAllColumns", Required = false, Hidden = true, HelpText = "Alias for --is-force-update-all-columns")]
		public bool? IsForceUpdateAllColumnsAlias {
			get => IsForceUpdateAllColumns;
			set { IsForceUpdateAllColumns = value; }
		}

		[Option("id", Required = false, HelpText = "Marketplace application id")]
		public IEnumerable<int> MarketplaceIds { get; set; }

		[Option("force-compilation", Required = false, HelpText = "Runs compilation after install package")]
		public bool ForceCompilation { get; set; }

		[Option("skip-backup", Required = false, HelpText = "Skip package backup before install when explicitly set to true")]
		public bool? SkipBackup { get; set; }

		[Option("allow-packages-only-backup", Required = false,
			HelpText = "When explicitly set to true and Creatio refuses the app-aware backup with ValidateException, "
				+ "as it does for an archive whose packages carry more than one app's descriptor, back up the "
				+ "packages only and install. restore-configuration cannot put those apps' installed-app records back "
				+ "from that backup")]
		public bool? AllowPackagesOnlyBackup { get; set; }

		#endregion

	}

	#endregion

	#region Class: PushPackageCommand

	public class PushPackageCommand : Command<PushPkgOptions>
	{
		#region Fields: Private
		private readonly EnvironmentSettings _environmentSettings;
		private readonly IPackageInstaller _packageInstaller;
		private readonly IMarketplace _marketplace;
		private readonly ICompileConfigurationCommand _compileConfigurationCommand;
		private readonly ILogger _logger;
		private readonly PackageInstallOptions _packageInstallOptionsDefault = new PackageInstallOptions();
		#endregion

		#region Constructors: Public

		public PushPackageCommand() { } // for tests

		public PushPackageCommand(EnvironmentSettings environmentSettings, IPackageInstaller packageInstaller,
				IMarketplace marketplace, ICompileConfigurationCommand compileConfigurationCommand, ILogger logger) {
			environmentSettings.CheckArgumentNull(nameof(environmentSettings));
			packageInstaller.CheckArgumentNull(nameof(packageInstaller));
			compileConfigurationCommand.CheckArgumentNull(nameof(compileConfigurationCommand));
			_environmentSettings = environmentSettings;
			_packageInstaller = packageInstaller;
			_marketplace = marketplace;
			_compileConfigurationCommand = compileConfigurationCommand;
			_logger = logger;
		}

		#endregion

		#region Methods: Private
		private PackageInstallOptions ExtractPackageInstallOptions(PushPkgOptions options)
		{
			var packageInstallOptions = new PackageInstallOptions {
				InstallSqlScript = options.InstallSqlScript ?? true,
				InstallPackageData = options.InstallPackageData ?? true,
				ContinueIfError = options.ContinueIfError ?? true,
				SkipConstraints = options.SkipConstraints ?? false,
				SkipValidateActions = options.SkipValidateActions ?? false,
				ExecuteValidateActions = options.ExecuteValidateActions ?? false,
				IsForceUpdateAllColumns = options.IsForceUpdateAllColumns ?? false
			};
			return packageInstallOptions == _packageInstallOptionsDefault
				? null
				: packageInstallOptions;
		}
		#endregion

		#region Methods: Public

		/// <summary>
		/// Executes the push package command with the specified options.
		/// </summary>
		/// <param name="options">The options for the push package command.</param>
		/// <returns>Returns 0 if the command executed successfully, otherwise returns 1.</returns>
		/// <remarks>
		/// This method installs a package on a web application. If `MarketplaceIds` are provided, it installs the package
		/// for each ID. If `ForceCompilation` is true and the installation is successful, it compiles the configuration.
		/// </remarks>
		public override int Execute(PushPkgOptions options)
		{
			PackageInstallOptions packageInstallOptions = ExtractPackageInstallOptions(options);
			bool createBackup = options.SkipBackup != true;
			List<int> failedMarketplaceIds = new();
			try
			{
				bool success = options.MarketplaceIds != null && options.MarketplaceIds.Any()
					? InstallMarketplaceApplications(options, packageInstallOptions, createBackup,
						failedMarketplaceIds)
					: _packageInstaller.Install(options.Name, _environmentSettings, packageInstallOptions,
						options.ReportPath, createBackup, options.AllowPackagesOnlyBackup == true);
				if (options.ForceCompilation && success) {
					CompileConfigurationOptions compileOptions = CreateFromPushPkgOptions(options);
					success &= _compileConfigurationCommand.Execute(compileOptions) == 0;
				}
				if (success) {
					_logger.WriteLine("Done");
				} else {
					_logger.WriteError(BuildFailureMessage(options, failedMarketplaceIds));
				}
				return success ? 0 : 1;
			}
			catch (PackageItemDescriptorMissingException e)
			{
				// A pre-flight refusal from packing a package folder: the message names every folder to fix, so
				// the type name and stack trace written below for unexpected failures would only bury it.
				_logger.WriteError(e.Message);
				return 1;
			}
			catch (Exception e)
			{
				string message = string.IsNullOrWhiteSpace(e.Message)
					? "no error message was provided."
					: e.Message;
				_logger.WriteError($"{e.GetType().Name}: {message}");
				if (!string.IsNullOrWhiteSpace(e.StackTrace)) {
					_logger.WriteError(e.StackTrace);
				}
				return 1;
			}
		}

		/// <summary>
		/// Installs every requested marketplace application and records the ids that failed.
		/// </summary>
		/// <param name="options">The options the command was invoked with.</param>
		/// <param name="packageInstallOptions">Install options passed to the package installer.</param>
		/// <param name="createBackup">Whether a package backup is created before each installation.</param>
		/// <param name="failedMarketplaceIds">Collects the ids whose installation failed.</param>
		/// <returns><c>true</c> only when every requested application installed.</returns>
		private bool InstallMarketplaceApplications(PushPkgOptions options,
			PackageInstallOptions packageInstallOptions, bool createBackup, List<int> failedMarketplaceIds) {
			bool success = true;
			foreach (int marketplaceId in options.MarketplaceIds) {
				string fullPath = string.Empty;
				Task.Run(async () => {
					fullPath = await _marketplace.GetFileByIdAsync(marketplaceId);
				}).Wait();
				bool loopSuccess = _packageInstaller.Install(fullPath, _environmentSettings,
					packageInstallOptions, options.ReportPath, createBackup, options.AllowPackagesOnlyBackup == true);
				if (loopSuccess) {
					_logger.WriteLine($"Done installing app by id: {marketplaceId}");
				} else {
					_logger.WriteError($"Error installing app by id: {marketplaceId}");
					failedMarketplaceIds.Add(marketplaceId);
				}
				success &= loopSuccess;
			}
			return success;
		}

		/// <summary>
		/// Builds the closing failure line so that it always names what failed instead of printing a bare
		/// "Error". The command is invoked either with a package name or with marketplace application
		/// ids, so both have to be covered.
		/// </summary>
		/// <param name="options">The options the command was invoked with.</param>
		/// <param name="failedMarketplaceIds">
		/// Marketplace application ids whose installation failed. Only the failed ones belong here, so that
		/// a partially failed batch does not accuse the applications that installed fine.
		/// </param>
		/// <returns>A non-empty message naming the package or the marketplace ids that failed.</returns>
		internal static string BuildFailureMessage(PushPkgOptions options,
			IReadOnlyCollection<int> failedMarketplaceIds = null) =>
			BuildFailureMessage(options?.Name, failedMarketplaceIds);

		/// <summary>
		/// Builds the closing failure line from the identity of what was being installed.
		/// </summary>
		/// <param name="packageName">Name or path the command was invoked with; may be <c>null</c>.</param>
		/// <param name="failedMarketplaceIds">
		/// Marketplace application ids whose installation failed; <c>null</c> when the command did not
		/// install from the marketplace.
		/// </param>
		/// <returns>A non-empty message naming the package or the marketplace ids that failed.</returns>
		/// <remarks>
		/// The line carries the identity only. The reason is already on the preceding line, written by
		/// <c>BasePackageInstaller</c> as "Package installation failed: &lt;reason&gt;", and repeating the
		/// phrase made the closing line less informative than the one above it. It also used to end with
		/// "See the installation log above.", which was wrong on the path where the package was never
		/// found and no installation ran at all. Shared with <c>install-application</c>, which reaches the
		/// same failure through the same installer, so both verbs close with the same wording.
		/// </remarks>
		internal static string BuildFailureMessage(string packageName,
			IReadOnlyCollection<int> failedMarketplaceIds = null) {
			if (!string.IsNullOrWhiteSpace(packageName)) {
				return $"Failed package: \"{packageName}\".";
			}
			return failedMarketplaceIds is {Count: > 0}
				? $"Failed marketplace application id(s): {string.Join(", ", failedMarketplaceIds)}."
				: "Package installation failed.";
		}

		/// <summary>
		/// Builds the compile options for the <c>--force-compilation</c> in-process compile. <c>IsSilent</c>
		/// is set because <c>--force-compilation</c> already expresses the intent to compile, so the internal
		/// compile must run without the interactive heavy-operation prompt (ENG-93157, RC-10/RC-16). Without
		/// it an interactive <c>push-package --force-compilation</c> that declined the prompt would postpone
		/// the compile yet still report success. Centralizing the flag here (rather than at the call site)
		/// keeps the "in-process callers compile silently" invariant guarded by a single testable helper.
		/// </summary>
		internal static CompileConfigurationOptions CreateFromPushPkgOptions(EnvironmentOptions options) {
			return new CompileConfigurationOptions {
				Environment = options.Environment,
				Login = options.Login,
				Password = options.Password,
				Uri = options.Uri,
				All = true,
				IsSilent = true,
			};
		}

		#endregion
	}

	#endregion

}
