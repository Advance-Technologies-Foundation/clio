using ATF.Repository.Providers;
using ATF.Repository;
using Clio.Common;
using CommandLine;
using CreatioModel;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Clio.UserEnvironment;
using k8s.Models;
using YamlDotNet.Serialization;
using Clio.Command.PackageCommand;

namespace Clio.Command
{
	[Verb("clone-env", Aliases = new[] { "clone", "clone-environment" },
		HelpText = "Clone one environment to another")]
	internal class CloneEnvironmentOptions : ShowDiffEnvironmentsOptions
	{
		[Option("allow-packages-only-backup", Required = false,
			HelpText = "When explicitly set to true and Creatio refuses the app-aware backup of the combined archive "
				+ "with ValidateException, as it does when its packages carry more than one app's descriptor, back up "
				+ "the packages only and install. restore-configuration cannot put those apps' installed-app records "
				+ "back from that backup")]
		public bool? AllowPackagesOnlyBackup { get; set; }
	}

	internal class CloneEnvironmentCommand : BaseDataContextCommand<CloneEnvironmentOptions>
	{
		private ShowDiffEnvironmentsCommand showDiffEnvironmentsCommand;
		private ApplyEnvironmentManifestCommand applyEnvironmentManifestCommand;
		private PullPkgCommand pullPkgCommand;
		private PushPackageCommand pushPackageCommand;
		private PingAppCommand pingAppCommand;
		private readonly IEnvironmentManager environmentManager;
		private readonly ICompressionUtilities _compressionUtilities;
		private readonly IWorkingDirectoriesProvider _workingDirectoriesProvider;
		private readonly IFileSystem _fileSystem;
		private readonly ISettingsRepository settingsRepository;

		public CloneEnvironmentCommand(ShowDiffEnvironmentsCommand showDiffEnvironmentsCommand,
			ApplyEnvironmentManifestCommand applyEnvironmentManifestCommand, PullPkgCommand pullPkgCommand,
			PushPackageCommand pushPackageCommand, IEnvironmentManager environmentManager, ILogger logger,
			IDataProvider provider, ICompressionUtilities compressionUtilities,
			IWorkingDirectoriesProvider workingDirectoriesProvider, IFileSystem fileSystem,
			ISettingsRepository settingsRepository, PingAppCommand pingAppCommand)
			: base(provider, logger) {
			this.showDiffEnvironmentsCommand = showDiffEnvironmentsCommand;
			this.applyEnvironmentManifestCommand = applyEnvironmentManifestCommand;
			this.pullPkgCommand = pullPkgCommand;
			this.environmentManager = environmentManager;
			_compressionUtilities = compressionUtilities;
			_workingDirectoriesProvider = workingDirectoriesProvider;
			_fileSystem = fileSystem;
			this.settingsRepository = settingsRepository;
			if (this.settingsRepository == null) {
				this.pushPackageCommand = pushPackageCommand;
				this.pullPkgCommand = pullPkgCommand;
				this.applyEnvironmentManifestCommand = applyEnvironmentManifestCommand;
				this.showDiffEnvironmentsCommand = showDiffEnvironmentsCommand;
				this.pingAppCommand = pingAppCommand;
			}
		}

		public override int Execute(CloneEnvironmentOptions options) {
			var useTempDirectory = string.IsNullOrEmpty(options.WorkingDirectory);
			string workingDirectoryPath = useTempDirectory
					? _workingDirectoriesProvider.CreateTempDirectory()
					: options.WorkingDirectory;
			if (this.settingsRepository != null) {
				var sourceBindingModule = new BindingsModule().Register(settingsRepository.GetEnvironment(options.Source));
				this.showDiffEnvironmentsCommand = sourceBindingModule.GetRequiredService<ShowDiffEnvironmentsCommand>();
				this.pullPkgCommand = sourceBindingModule.GetRequiredService<PullPkgCommand>();
				var targetBindingModule = new BindingsModule().Register(settingsRepository.GetEnvironment(options.Target));
				this.pushPackageCommand = targetBindingModule.GetRequiredService<PushPackageCommand>();
				this.applyEnvironmentManifestCommand = targetBindingModule.GetRequiredService<ApplyEnvironmentManifestCommand>();
				this.pingAppCommand = targetBindingModule.GetRequiredService<PingAppCommand>();
			}
			var selectedMaintainers = string.IsNullOrWhiteSpace(options.Maintainer) ? null : options.Maintainer.Split(',',StringSplitOptions.TrimEntries);
			var excludedMaintainers = string.IsNullOrWhiteSpace(options.ExcludeMaintainer) ? null : options.ExcludeMaintainer.Split(',',StringSplitOptions.TrimEntries);
			if (selectedMaintainers != null && excludedMaintainers != null) {
				throw new ArgumentException("Argument 'Maintainer' cannot be specified with argument 'ExcludeMaintainer'.");		
			}
			try {
				options.FileName = Path.Combine(workingDirectoryPath, $"from_{options.Source}_to_{options.Target}.yaml");
				showDiffEnvironmentsCommand.Execute(options);
				var diffManifest = environmentManager.LoadEnvironmentManifestFromFile(options.FileName);
				string sourceZipPackagePath = Path.Combine(workingDirectoryPath, "SourceZipPackages");
				_fileSystem.CreateDirectory(sourceZipPackagePath);
				int packagesCount = diffManifest.Packages.Count;
				var diffPackages = diffManifest.Packages.Where(p => selectedMaintainers == null ? true : selectedMaintainers.Contains(p.Maintainer))
					.Where(p => excludedMaintainers == null ? true : !excludedMaintainers.Contains(p.Maintainer));
				PullPackages(options, diffPackages, packagesCount, sourceZipPackagePath);
				string sourceGzPackages = Path.Combine(workingDirectoryPath, "SourceGzPackages");
				int number = 1;
				foreach (var package in diffPackages) {
					string packageZipPath = Path.Combine(sourceZipPackagePath, $"{package.Name}.zip");
					string progress = $"({number++} from {packagesCount})";
					Logger.WriteInfo($"Start unzip package: {package.Name} {progress}");
					_compressionUtilities.Unzip(packageZipPath, sourceGzPackages);
					Logger.WriteInfo($"Done unzip package: {package.Name} {progress}");
				}
				_fileSystem.CreateDirectory(sourceGzPackages);
				Logger.WriteInfo($"Start zip packages");
				string commonPackagesZipPath = Path.Combine(workingDirectoryPath,
					$"from_{options.Source}_to_{options.Target}.zip");
				_compressionUtilities.Zip(sourceGzPackages, commonPackagesZipPath);
				Logger.WriteInfo($"Done zip packages");
				PushPackages(options, commonPackagesZipPath);
				var pingCommandOptions = new PingAppOptions() {
					Environment = options.Target
				};
				//pingAppCommand.Execute(pingCommandOptions);
				//var applyEnvironmentManifestOptions = new ApplyEnvironmentManifestOptions() {
				//	Environment = options.Target,
				//	ManifestFilePath = options.FileName
				//};
				//applyEnvironmentManifestCommand.Execute(applyEnvironmentManifestOptions);
			} finally {
				if (useTempDirectory) {
					_workingDirectoriesProvider.DeleteDirectoryIfExists(workingDirectoryPath);
				}
			}
			Logger.WriteInfo("Done");
			return 0;
		}

		/// <summary>Pulls each package from the source into <paramref name="destinationPath"/>, stopping at the first that fails.</summary>
		private void PullPackages(CloneEnvironmentOptions options, IEnumerable<CreatioManifestPackage> packages,
			int packagesCount, string destinationPath) {
			int number = 1;
			foreach (string packageName in packages.Select(package => package.Name)) {
				PullPkgOptions pullPkgOptions = new() {
					Environment = options.Source,
					Name = packageName,
					DestPath = destinationPath
				};
				string progress = $"({number++} from {packagesCount})";
				Logger.WriteInfo($"Start pull package: {packageName} {progress}");
				// pull-pkg reports a failed download through its exit code and its own [ERR] line; going on would
				// fail later at the unzip with a missing archive, or clone an incomplete set of packages.
				if (pullPkgCommand.Execute(pullPkgOptions) != 0) {
					throw new InvalidOperationException(
						$"Package {packageName} was not pulled from {options.Source}, so the environment was not cloned.");
				}
				Logger.WriteInfo($"Done pull package: {packageName} {progress}");
			}
		}

		/// <summary>Installs the combined archive on the target, and stops the clone when push-pkg reports a failure.</summary>
		private void PushPackages(CloneEnvironmentOptions options, string packagesZipPath) {
			PushPkgOptions pushPackageOptions = new() {
				Environment = options.Target,
				Name = packagesZipPath,
				AllowPackagesOnlyBackup = options.AllowPackagesOnlyBackup
			};
			// push-pkg reports a failed installation on the target through its exit code and its own [ERR] lines,
			// like pull-pkg; ignoring it reported a clone that installed nothing as a success.
			if (pushPackageCommand.Execute(pushPackageOptions) != 0) {
				throw new InvalidOperationException(
					$"Packages from {options.Source} may not have been installed in {options.Target}, so the environment was not cloned.");
			}
		}

	}
}

