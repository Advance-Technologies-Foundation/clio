using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using System.Runtime.CompilerServices;

namespace Clio.Mcp.E2E.Support.Configuration;

internal static class TestConfiguration {

	/// <summary>The MCP response deadline, in seconds, pinned for every e2e-spawned server.</summary>
	internal const string SuiteResponseDeadlineSeconds = "150";

	/// <summary>
	/// The response deadline, in seconds, of a server whose tests run a <c>sync-schemas</c> batch on the stand. Such
	/// a batch publishes up to three schemas (25-45 s each) and then checks the OData model for up to 90 s
	/// (APD-20112), which can outlast the suite-wide pin; the call would then answer IN PROGRESS, and these tests
	/// assert the finished batch. Kept below the 8-minute per-test token and within the 600 s the server accepts.
	/// </summary>
	internal const string SchemaSyncResponseDeadlineSeconds = "420";

	/// <summary>
	/// Raises the suite-wide response deadline to <see cref="SchemaSyncResponseDeadlineSeconds"/>; an explicit value
	/// from configuration is preserved. Call it before the server starts.
	/// </summary>
	/// <param name="settings">The settings the server will be started with.</param>
	internal static void RaiseResponseDeadlineForSchemaSync(McpE2ESettings settings) {
		settings.ProcessEnvironmentVariables.TryGetValue(McpProgressHeartbeat.ResponseDeadlineOverrideEnvVar,
			out string? configured);
		if (string.IsNullOrWhiteSpace(configured) || configured == SuiteResponseDeadlineSeconds) {
			settings.ProcessEnvironmentVariables[McpProgressHeartbeat.ResponseDeadlineOverrideEnvVar] =
				SchemaSyncResponseDeadlineSeconds;
		}
	}

	private static string? _sharedClioHome;

	public static McpE2ESettings Load() {
		IConfigurationRoot configuration = new ConfigurationBuilder()
			.SetBasePath(TestContext.CurrentContext.TestDirectory)
			.AddJsonFile("appsettings.json", optional: true)
			.AddEnvironmentVariables()
			.Build();

		McpE2ESettings settings = new();
		configuration.GetSection("McpE2E").Bind(settings);

		// Suppress clio's background self-update for EVERY e2e-spawned clio process from a single
		// seam. Both spawn paths (ClioCliCommandRunner.RunAsync and McpServerSession) forward
		// settings.ProcessEnvironmentVariables to the child, and clio's ShouldSkipUpdateCheck honors
		// CLIO_NO_UPDATE_CHECK. This removes the "Updating clio ... in background" confound from
		// install-gate and keeps the suite from racing an in-flight self-update. An explicit value
		// from configuration is preserved.
		if (!settings.ProcessEnvironmentVariables.ContainsKey("CLIO_NO_UPDATE_CHECK")) {
			settings.ProcessEnvironmentVariables["CLIO_NO_UPDATE_CHECK"] = "true";
		}
		// Pin the MCP response deadline to its pre-ENG-102333 150 s for every e2e-spawned server. The stand tests
		// assert an operation's RESULT - a created section, a restart that is ready - and a real stand often takes
		// longer than the 45 s default to produce one, after which the tool answers "in progress" instead. The
		// default itself is covered by a test that clears this pin (CompileCreatioClientTimeoutE2ETests), and every
		// test of the deadline sets its own value. run-process reads it too (RunProcessTool.RunProcessResponseDeadline),
		// so its stand tests keep their verdicts as well. An explicit value from configuration is preserved.
		if (!settings.ProcessEnvironmentVariables.ContainsKey(McpProgressHeartbeat.ResponseDeadlineOverrideEnvVar)) {
			settings.ProcessEnvironmentVariables[McpProgressHeartbeat.ResponseDeadlineOverrideEnvVar] =
				SuiteResponseDeadlineSeconds;
		}
		if (!string.IsNullOrWhiteSpace(_sharedClioHome)) {
			settings.ProcessEnvironmentVariables["CLIO_HOME"] = _sharedClioHome;
		}

		return settings;
	}

	internal static void UseSharedClioHome(string clioHome) {
		ArgumentException.ThrowIfNullOrWhiteSpace(clioHome);
		_sharedClioHome = Path.GetFullPath(clioHome);
	}

	internal static void ClearSharedClioHome() => _sharedClioHome = null;

	/// <summary>Whether <paramref name="path"/> lies inside the clio home the whole suite shares.</summary>
	/// <param name="path">The file or directory to check.</param>
	/// <returns><see langword="true"/> for the shared home itself and everything under it.</returns>
	internal static bool IsInSharedClioHome(string path) {
		if (_sharedClioHome is null) {
			return false;
		}
		string relative = Path.GetRelativePath(_sharedClioHome, Path.GetFullPath(path));
		return !Path.IsPathRooted(relative) && relative != ".."
			&& !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
	}

	public static void EnsureSandboxIsConfigured(McpE2ESettings settings) {
		settings.Sandbox.EnvironmentName.Should().NotBeNullOrWhiteSpace(
			because: "destructive MCP tests need an explicit sandbox environment name");
		settings.Sandbox.SeedKeyPrefix.Should().NotBeNullOrWhiteSpace(
			because: "seeded Redis keys must use a predictable prefix for cleanup and diagnostics");
	}

	public static void RequirePostgreSqlSandbox(McpE2ESettings settings) {
		if (!string.Equals(settings.Sandbox.DatabaseProvider, "postgresql", StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(settings.Sandbox.DatabaseProvider, "postgres", StringComparison.OrdinalIgnoreCase)) {
			Assert.Ignore(
				"Set McpE2E__Sandbox__DatabaseProvider=postgresql to run PostgreSQL physical-table assertions.");
		}
	}

	public static string ResolveFreshClioProcessPath() {
		string? runtimeRepositoryRoot = ResolveRepositoryRootFromTestOutput();
		if (!string.IsNullOrWhiteSpace(runtimeRepositoryRoot)) {
			string? runtimeRepositoryPath = ResolveRepositoryProcessPath(runtimeRepositoryRoot);
			if (!string.IsNullOrWhiteSpace(runtimeRepositoryPath)) {
				return runtimeRepositoryPath;
			}
		}

		string? sourceRepositoryRoot = ResolveRepositoryRootFromSourceFile();
		if (!string.IsNullOrWhiteSpace(sourceRepositoryRoot)) {
			string? sourceRepositoryPath = ResolveRepositoryProcessPath(sourceRepositoryRoot);
			if (!string.IsNullOrWhiteSpace(sourceRepositoryPath)) {
				return sourceRepositoryPath;
			}
		}

		string? repositoryRoot = ResolveRepositoryRoot();
		if (!string.IsNullOrWhiteSpace(repositoryRoot)) {
			string? repositoryProcessPath = ResolveRepositoryProcessPath(repositoryRoot);
			if (!string.IsNullOrWhiteSpace(repositoryProcessPath)) {
				return repositoryProcessPath;
			}
		}

		string assemblyPath = typeof(McpServerCommand).Assembly.Location;
		if (!string.IsNullOrWhiteSpace(assemblyPath) && File.Exists(assemblyPath)) {
			return assemblyPath;
		}

		throw new InvalidOperationException(
			"Unable to resolve a fresh clio process path from the repository output or the loaded assembly.");
	}

	private static string? ResolveRepositoryRoot() {
		string[] candidateDirectories = [
			Path.GetDirectoryName(GetCurrentSourceFilePath()) ?? string.Empty,
			Environment.CurrentDirectory,
			TestContext.CurrentContext.TestDirectory
		];

		foreach (string candidateDirectory in candidateDirectories.Where(directory => !string.IsNullOrWhiteSpace(directory))) {
			for (DirectoryInfo? current = new(candidateDirectory); current is not null; current = current.Parent) {
				if (IsRepositoryRoot(current.FullName)) {
					return current.FullName;
				}
			}
		}

		return null;
	}

	private static string? ResolveRepositoryRootFromTestOutput() {
		string assemblyLocation = typeof(TestConfiguration).Assembly.Location;
		if (string.IsNullOrWhiteSpace(assemblyLocation)) {
			return null;
		}

		DirectoryInfo? current = new(Path.GetDirectoryName(assemblyLocation) ?? string.Empty);
		for (int step = 0; step < 4 && current is not null; step++) {
			current = current.Parent;
		}

		if (current is null) {
			return null;
		}

		return IsRepositoryRoot(current.FullName) ? current.FullName : null;
	}

	private static string? ResolveRepositoryRootFromSourceFile() {
		string sourceFilePath = GetCurrentSourceFilePath();
		if (string.IsNullOrWhiteSpace(sourceFilePath)) {
			return null;
		}

		DirectoryInfo? sourceDirectory = new(Path.GetDirectoryName(sourceFilePath) ?? string.Empty);
		DirectoryInfo? repositoryRoot = sourceDirectory.Parent?.Parent?.Parent;
		if (repositoryRoot is null) {
			return null;
		}

		return IsRepositoryRoot(repositoryRoot.FullName) ? repositoryRoot.FullName : null;
	}

	private static string? ResolveRepositoryProcessPath(string repositoryRoot) {
		(string configuration, string targetFramework) = ResolveCurrentBuildOutputLayout();
		string repositoryOutputDirectory = Path.Combine(repositoryRoot, "clio", "bin", configuration, targetFramework);
		string repositoryExecutablePath = Path.Combine(
			repositoryOutputDirectory,
			OperatingSystem.IsWindows() ? "clio.exe" : "clio.dll");
		if (File.Exists(repositoryExecutablePath)) {
			return repositoryExecutablePath;
		}

		string repositoryAssemblyPath = Path.Combine(repositoryOutputDirectory, "clio.dll");
		return File.Exists(repositoryAssemblyPath) ? repositoryAssemblyPath : null;
	}

	/// <summary>
	/// Derives the build configuration and target framework moniker from the running test
	/// assembly directory (for example <c>.../clio.mcp.e2e/bin/Debug/net10.0</c>) so the sibling
	/// clio output directory is resolved for the framework actually under test.
	/// </summary>
	private static (string Configuration, string TargetFramework) ResolveCurrentBuildOutputLayout() {
		string assemblyDirectory = Path.GetDirectoryName(typeof(TestConfiguration).Assembly.Location) ?? string.Empty;
		DirectoryInfo? targetFrameworkDirectory = string.IsNullOrWhiteSpace(assemblyDirectory)
			? null
			: new DirectoryInfo(assemblyDirectory);

		string targetFramework = targetFrameworkDirectory?.Name is { Length: > 0 } tfm ? tfm : "net10.0";
		string configuration = targetFrameworkDirectory?.Parent?.Name is { Length: > 0 } cfg ? cfg : "Debug";
		return (configuration, targetFramework);
	}

	private static bool IsRepositoryRoot(string directoryPath) {
		return File.Exists(Path.Combine(directoryPath, "Directory.Packages.props"))
			&& (File.Exists(Path.Combine(directoryPath, "clio.sln"))
				|| File.Exists(Path.Combine(directoryPath, "clio.slnx")));
	}

	private static string GetCurrentSourceFilePath([CallerFilePath] string sourceFilePath = "") {
		return sourceFilePath;
	}
}
