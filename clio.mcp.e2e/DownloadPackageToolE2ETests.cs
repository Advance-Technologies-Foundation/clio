using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using Clio.Package;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>The download-package result as a host reads it off the wire.</summary>
internal sealed record DownloadPackageWireResult(
	[property: JsonPropertyName("exit-code")] int ExitCode,
	[property: JsonPropertyName("error-code")] string? ErrorCode,
	[property: JsonPropertyName("execution-log-messages")] JsonElement[] Output,
	[property: JsonPropertyName("file-path")] string? FilePath,
	[property: JsonPropertyName("byte-count")] long? ByteCount,
	[property: JsonPropertyName("sha256")] string? Sha256,
	[property: JsonPropertyName("package-names")] string[]? PackageNames);

/// <summary>
/// End-to-end tests for download-package that need no Creatio environment: the tool is reachable through clio-run,
/// a file-name with a directory part is refused before any environment is resolved, and an unregistered environment
/// is reported as environment-not-found.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(DownloadPackageTool.ToolName)]
[Parallelizable(ParallelScope.Self)]
public sealed class DownloadPackageToolE2ETests : McpContractFixtureBase {

	private const string ToolName = DownloadPackageTool.ToolName;

	[Test]
	[AllureTag(ToolName)]
	[AllureName("download-package is discoverable on the lazy surface")]
	[Description("Starts the real clio MCP server and verifies download-package is reachable through clio-run.")]
	public async Task DownloadPackage_Should_Be_Discoverable_On_Lazy_Surface() {
		// Arrange
		await using ArrangeContext context = Arrange();

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName, because: "a host reaches the long-tail tool through clio-run");
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("download-package refuses a file-name outside the folder before resolving the environment")]
	[Description("Calls download-package with ../ in file-name and an unregistered environment, and verifies the path refusal comes first and writes nothing.")]
	public async Task DownloadPackage_Should_Refuse_A_FileName_Outside_The_Folder() {
		// Arrange
		await using ArrangeContext context = Arrange();
		string folder = CreateFixtureDirectory("download-package-outside");

		// Act
		DownloadPackageWireResult result = await DownloadAsync(context, $"missing-env-{Guid.NewGuid():N}",
			["UsrAnything"], folder, "../escape.zip");

		// Assert
		result.ExitCode.Should().Be(1, because: "the file would not be directly inside the folder");
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.PathOutsideFolder,
			because: "the path is checked before the environment is resolved");
		Directory.GetFileSystemEntries(Path.GetDirectoryName(folder)!, "escape.zip").Should().BeEmpty(
			because: "nothing is written outside the folder");
	}

	[Test]
	[AllureTag(ToolName)]
	[AllureName("download-package reports an unregistered environment as environment-not-found")]
	[Description("Calls download-package with valid arguments and an unregistered environment, and verifies the structured refusal.")]
	public async Task DownloadPackage_Should_Report_An_Unregistered_Environment() {
		// Arrange
		await using ArrangeContext context = Arrange();
		string folder = CreateFixtureDirectory("download-package-no-env");

		// Act
		DownloadPackageWireResult result = await DownloadAsync(context, $"missing-env-{Guid.NewGuid():N}",
			["UsrAnything"], folder, "UsrAnything.zip");

		// Assert
		result.ExitCode.Should().Be(1, because: "there is no environment to download from");
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.EnvironmentNotFound,
			because: "the environment name is not registered");
		Directory.GetFileSystemEntries(folder).Should().BeEmpty(because: "nothing was downloaded");
	}

	internal static async Task<DownloadPackageWireResult> DownloadAsync(ArrangeContext context, string environmentName,
		string[] packageNames, string folder, string fileName) {
		CallToolResult callResult = await context.Session.CallToolAsync(ToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["package-names"] = packageNames,
			["destination-folder"] = folder,
			["file-name"] = fileName
		}, context.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(because: "download-package answers with a structured result");
		return EntitySchemaStructuredResultParser.Extract<DownloadPackageWireResult>(callResult);
	}
}


/// <summary>
/// End-to-end tests for download-package against a loopback Creatio stub, so the success path runs in default CI: the
/// environment-relative GetZipPackages route, DI resolution and authentication through the real MCP server, the exact
/// bytes written with their hash, a sign-in page answered with 200, and an unknown package.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(DownloadPackageTool.ToolName)]
[NonParallelizable]
public sealed class DownloadPackageToolStubE2ETests {

	private const string PackageName = "UsrStubPackage";
	private const string StubHome = "clio-download-package-e2e";

	[Test]
	[AllureTag(DownloadPackageTool.ToolName)]
	[AllureName("download-package writes the stub site's zip unchanged and reports its hash")]
	[Description("Downloads a package from a loopback stub through the real MCP server and checks the file is the stub's answer byte for byte, the reported size and SHA-256 match it, and GetZipPackages received the package name.")]
	public async Task DownloadPackage_Should_Write_The_Sites_Zip_Unchanged() {
		byte[] zip = PackedZip(PackageName);
		string folder = NewFolder();
		try {
			await StubEnvironmentStand.RunAsync(StubHome, Stub(zip), async (session, environmentName, stub, token) => {
				// Act
				DownloadPackageWireResult result = await DownloadAsync(session, environmentName, PackageName, folder, token);
				IReadOnlyList<RecordedStubRequest> requests = await stub.GetRecordedRequestsAsync(token);

				// Assert
				string expectedPath = Path.Combine(folder, "stub.zip");
				result.ExitCode.Should().Be(0, because: string.Join(" ", result.Output.Select(m => m.ToString())));
				result.FilePath.Should().Be(expectedPath, because: "the file is written directly inside the folder");
				File.ReadAllBytes(expectedPath).Should().Equal(zip, because: "the site's answer is written as is");
				result.ByteCount.Should().Be(zip.LongLength, because: "the size is that of the written file");
				result.Sha256.Should().Be(Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant(),
					because: "the hash is that of the written bytes");
				requests.Should().Contain(request => request.Method == "POST"
						&& request.Url.EndsWith("/ServiceModel/PackageInstallerService.svc/GetZipPackages", StringComparison.Ordinal)
						&& request.Body == "[\"" + PackageName + "\"]",
					because: "the environment-relative route reaches the site with the names as pull-pkg sends them");
			});
		}
		finally {
			Directory.Delete(folder, recursive: true);
		}
	}

	[Test]
	[AllureTag(DownloadPackageTool.ToolName)]
	[AllureName("download-package discards a sign-in page the site answers with 200")]
	[Description("The stub answers GetZipPackages with an HTML sign-in page and status 200; the call reports not-a-zip and leaves the folder empty.")]
	public async Task DownloadPackage_Should_Discard_A_Sign_In_Page() {
		string folder = NewFolder();
		try {
			byte[] page = System.Text.Encoding.UTF8.GetBytes(
				"<!DOCTYPE html><html><form action=\"/Login/NuiLogin.aspx\"><input/></form></html>");
			await StubEnvironmentStand.RunAsync(StubHome, Stub(page), async (session, environmentName, _, token) => {
				// Act
				DownloadPackageWireResult result = await DownloadAsync(session, environmentName, PackageName, folder, token);

				// Assert
				result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.NotAZip,
					because: "a sign-in page is not the package, whatever its status");
				string.Join(" ", result.Output.Select(message => message.ToString())).Should().NotContain("NuiLogin",
					because: "a sign-in page's text never reaches the caller");
				Directory.GetFileSystemEntries(folder).Should().BeEmpty(because: "the discarded answer leaves no file");
			});
		}
		finally {
			Directory.Delete(folder, recursive: true);
		}
	}

	[Test]
	[AllureTag(DownloadPackageTool.ToolName)]
	[AllureName("download-package streams progress while a slow download runs")]
	[Description("The stub holds its GetZipPackages answer back for two seconds and the server's heartbeat interval is 0.05 s; the call, made through clio-run with a progress sink, succeeds and the client sees at least one notifications/progress.")]
	public async Task DownloadPackage_Should_Stream_Progress_While_The_Download_Runs() {
		string folder = NewFolder();
		try {
			await StubEnvironmentStand.RunAsync(StubHome,
				Stub(PackedZip(PackageName)) with { ZipPackagesAnswerDelayMilliseconds = 2000 },
				async (session, environmentName, _, token) => {
					// Act
					MessageCollectingProgress progress = new();
					DownloadPackageWireResult result =
						await DownloadAsync(session, environmentName, PackageName, folder, token, progress);

					// Assert
					result.ExitCode.Should().Be(0, because: string.Join(" ", result.Output.Select(m => m.ToString())));
					// Completion and notification dispatch use separate continuations, so wait for the beat rather than
					// reading the sink the moment the call returns.
					Func<Task> awaitFirstBeat = async () =>
						await progress.WaitForCountAsync(minimumCount: 1, TimeSpan.FromSeconds(30), token);
					await awaitFirstBeat.Should().NotThrowAsync(
						because: "a download the site is slow to answer must keep the client's inactivity timer reset");
				},
				serverEnvironmentVariables: new Dictionary<string, string> {
					[McpProgressHeartbeat.IntervalOverrideEnvVar] = "0.05"
				});
		}
		finally {
			Directory.Delete(folder, recursive: true);
		}
	}

	[Test]
	[AllureTag(DownloadPackageTool.ToolName)]
	[AllureName("download-package refuses a package the site does not have without calling GetZipPackages")]
	[Description("Asks the stub for a package its package list does not hold; the call reports package-not-found and GetZipPackages is never called.")]
	public async Task DownloadPackage_Should_Refuse_An_Unknown_Package_Before_The_Download() {
		string folder = NewFolder();
		try {
			await StubEnvironmentStand.RunAsync(StubHome, Stub(PackedZip(PackageName)),
				async (session, environmentName, stub, token) => {
					// Act
					DownloadPackageWireResult result = await DownloadAsync(session, environmentName, "UsrNotThere", folder, token);
					IReadOnlyList<RecordedStubRequest> requests = await stub.GetRecordedRequestsAsync(token);

					// Assert
					result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.PackageNotFound,
						because: "the site's package list does not hold the name");
					requests.Should().NotContain(request => request.Url.EndsWith("/GetZipPackages", StringComparison.Ordinal),
						because: "an unknown package is refused before the download");
					Directory.GetFileSystemEntries(folder).Should().BeEmpty(because: "nothing was downloaded");
				});
		}
		finally {
			Directory.Delete(folder, recursive: true);
		}
	}

	private static RuntimeDetectionStubServerConfiguration Stub(byte[] answer) =>
		new(NetCoreHealthEnabled: true, NetFrameworkHealthEnabled: false, NetCoreServiceEnabled: true,
			NetFrameworkServiceEnabled: false, ThemePackageName: PackageName,
			ZipPackagesAnswerBase64: Convert.ToBase64String(answer));

	private static async Task<DownloadPackageWireResult> DownloadAsync(McpServerSession session, string environmentName,
		string packageName, string folder, CancellationToken token, IProgress<ProgressNotificationValue>? progress = null) {
		Dictionary<string, object?> arguments = new() {
			["args"] = new Dictionary<string, object?> {
				["environment-name"] = environmentName,
				["package-names"] = new[] { packageName },
				["destination-folder"] = folder,
				["file-name"] = "stub.zip"
			}
		};
		CallToolResult callResult = progress is null
			? await session.CallToolAsync(DownloadPackageTool.ToolName, arguments, token)
			: await session.CallToolAsync(DownloadPackageTool.ToolName, arguments, progress, token);
		callResult.IsError.Should().NotBeTrue(because: "download-package answers with a structured result");
		return EntitySchemaStructuredResultParser.Extract<DownloadPackageWireResult>(callResult);
	}

	private static string NewFolder() {
		string folder = Path.Combine(Path.GetTempPath(), $"clio-download-package-e2e-{Guid.NewGuid():N}");
		Directory.CreateDirectory(folder);
		return folder;
	}

	private static byte[] PackedZip(params string[] packageNames) {
		using MemoryStream buffer = new();
		using (ZipArchive archive = new(buffer, ZipArchiveMode.Create, leaveOpen: true)) {
			foreach (string name in packageNames) {
				using Stream entry = archive.CreateEntry(name + ".gz").Open();
				entry.Write([0x1F, 0x8B, 0x08, 0x00]);
			}
		}
		return buffer.ToArray();
	}
}

/// <summary>
/// End-to-end proof on a disposable sandbox that download-package writes the zip GetZipPackages returns for a scratch
/// package, with the size and SHA-256 of the written bytes, and refuses an unknown package and an existing file.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature(DownloadPackageTool.ToolName)]
[NonParallelizable]
public sealed class DownloadPackageToolSandboxE2ETests : McpContractFixtureBase {

	private string _environmentName = null!;
	private McpE2ESettings _settings = null!;

	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		if (!settings.AllowDestructiveMcpTests || string.IsNullOrWhiteSpace(settings.Sandbox.EnvironmentName)) {
			Assert.Ignore("Configure an explicitly disposable sandbox and AllowDestructiveMcpTests=true.");
		}
		_environmentName = settings.Sandbox.EnvironmentName!;
		_settings = settings;
	}

	[Test]
	[AllureTag(DownloadPackageTool.ToolName)]
	[AllureName("download-package writes a scratch package's zip and its hash, and never overwrites it")]
	[Description("Creates a scratch package, downloads it, checks the zip holds the package and the reported size and SHA-256 match the file, then verifies a second call with the same file-name is refused.")]
	public async Task DownloadPackage_Should_Write_The_Package_Zip_And_Its_Hash() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(6));
		string folder = CreateFixtureDirectory("download-package-sandbox");
		string requestedName = "ClioE2EDl" + Guid.NewGuid().ToString("N")[..8];
		string? createdName = null;
		try {
			createdName = await CreateAsync(context, requestedName);

			// Act
			DownloadPackageWireResult downloaded = await DownloadPackageToolE2ETests.DownloadAsync(context,
				_environmentName, [createdName], folder, "scratch.zip");
			DownloadPackageWireResult repeated = await DownloadPackageToolE2ETests.DownloadAsync(context,
				_environmentName, [createdName], folder, "scratch.zip");

			// Assert
			string expectedPath = Path.Combine(folder, "scratch.zip");
			AllureApi.Step("Assert the zip was written with its size and hash", () => {
				downloaded.ExitCode.Should().Be(0, because: string.Join(" ", downloaded.Output.Select(m => m.ToString())));
				downloaded.FilePath.Should().Be(expectedPath, because: "the file is written directly inside the folder");
				byte[] bytes = File.ReadAllBytes(expectedPath);
				downloaded.ByteCount.Should().Be(bytes.LongLength, because: "the size is that of the written file");
				downloaded.Sha256.Should().Be(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
					because: "the hash is that of the written bytes");
				using ZipArchive archive = ZipFile.OpenRead(expectedPath);
				archive.Entries.Should().Contain(entry => string.Equals(entry.FullName, createdName + ".gz",
						StringComparison.OrdinalIgnoreCase),
					because: "GetZipPackages packs each package as a top-level <name>.gz, the layout the not-a-zip check relies on");
			});
			AllureApi.Step("Assert a second call with the same file-name is refused", () => {
				repeated.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DestinationExists,
					because: "an existing file is never overwritten");
				Directory.GetFileSystemEntries(folder).Should().Equal([expectedPath],
					because: "the refused call leaves no partial file");
			});
		}
		finally {
			// By the requested name too: create-package can create the package and still report Success=false, which
			// fails CreateAsync before createdName is set. A delete of a package that was never created only logs.
			await CleanupAsync(createdName ?? requestedName);
		}
	}

	[Test]
	[AllureTag(DownloadPackageTool.ToolName)]
	[AllureName("download-package refuses a package that is not installed")]
	[Description("Calls download-package with a name no package has and verifies the package-not-found refusal writes nothing.")]
	public async Task DownloadPackage_Should_Refuse_A_Package_That_Is_Not_Installed() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(4));
		string folder = CreateFixtureDirectory("download-package-unknown");
		string absentName = "ClioE2ENo" + Guid.NewGuid().ToString("N")[..8];

		// Act
		DownloadPackageWireResult result = await DownloadPackageToolE2ETests.DownloadAsync(context, _environmentName,
			[absentName], folder, "absent.zip");

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.PackageNotFound,
			because: "the name is not in the site's package list");
		result.Output.Select(m => m.ToString()).Should().Contain(message => message.Contains(absentName),
			because: "the refusal names the missing package");
		Directory.GetFileSystemEntries(folder).Should().BeEmpty(because: "nothing was downloaded");
	}

	private async Task<string> CreateAsync(ArrangeContext context, string packageName) {
		CallToolResult callResult = await context.Session.CallDestructiveAsync(CreatePackageTool.CreatePackageToolName,
			new Dictionary<string, object?> {
				["environment-name"] = _environmentName,
				["package-name"] = packageName,
				["description"] = "clio MCP e2e"
			}, context.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(because: "create-package returns a structured result");
		CreatePackageResponse created = EntitySchemaStructuredResultParser.Extract<CreatePackageResponse>(callResult);
		created.Success.Should().BeTrue(because: created.Error ?? "the scratch package is created for the download");
		return created.PackageName!;
	}

	private async Task CleanupAsync(string? packageName) {
		if (packageName is null) {
			return;
		}
		string? cleanupError = await BoundedCleanup.RunAsync(
			async token => (await ClioCliCommandRunner.RunAsync(_settings,
				["delete-pkg-remote", packageName, "-e", _environmentName], cancellationToken: token)).ExitCode,
			TimeSpan.FromMinutes(2), $"Deleting package {packageName}");
		if (cleanupError is not null) {
			TestContext.Progress.WriteLine(cleanupError);
		}
	}
}
