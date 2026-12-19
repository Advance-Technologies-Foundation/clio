using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class DownloadPackageToolTests : BaseClioModuleTests {

	private static readonly string Folder = Path.Combine(Path.GetTempPath(), "clio-download-package-tool");

	private IPackageZipFileDownloader _downloader;
	private IToolCommandResolver _resolver;
	private DownloadPackageTool _tool;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		_downloader = Substitute.For<IPackageZipFileDownloader>();
		_resolver = Substitute.For<IToolCommandResolver>();
		services.AddSingleton(_resolver);
		services.AddTransient<DownloadPackageTool>();
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		FileSystem.AddDirectory(Folder);
		_resolver.Resolve<IPackageZipFileDownloader>(Arg.Any<EnvironmentOptions>()).Returns(_downloader);
		_tool = Container.GetRequiredService<DownloadPackageTool>();
	}

	[TearDown]
	public override void TearDown() {
		_downloader.ClearReceivedCalls();
		_resolver.ClearReceivedCalls();
		base.TearDown();
	}

	[Test]
	[Description("The tool is a non-overwriting local write reached through clio-run, not a resident read tool.")]
	public void Download_ShouldAdvertiseALocalWrite_WhenTheAttributesAreInspected() {
		// Arrange
		MethodInfo method = typeof(DownloadPackageTool).GetMethod(nameof(DownloadPackageTool.Download))!;

		// Act
		McpServerToolAttribute attribute = method.GetCustomAttribute<McpServerToolAttribute>()!;

		// Assert
		attribute.Name.Should().Be("download-package", because: "the name is the contract hosts call");
		attribute.ReadOnly.Should().BeFalse(because: "the tool writes a local file");
		attribute.Destructive.Should().BeFalse(because: "it only reads the site and never overwrites a file");
		attribute.Idempotent.Should().BeFalse(because: "a repeated call refuses the existing file-name");
		attribute.OpenWorld.Should().BeFalse(because: "it talks only to the registered environment");
		McpToolExecutionAttribute execution = method.GetCustomAttribute<McpToolExecutionAttribute>()!;
		execution.Location.Should().Be(McpToolExecutionLocation.InProcess,
			because: "the download may run for its whole 600 s deadline, longer than any worker budget");
		execution.BudgetPolicy.Should().Be(McpToolBudgetPolicy.None, because: "the 600 s deadline bounds it in the host");
		execution.RequiresClientRequests.Should().Be(McpToolClientRequests.Progress,
			because: "the heartbeat keeps a client from giving up on a long download");
		McpCoreToolProfile.CoreToolTypes.Should().NotContain(typeof(DownloadPackageTool),
			because: "clio-run reaches this long-tail tool");
	}

	[Test]
	[Description("A valid call resolves this call's environment and reports the written file, its size and its hash.")]
	public async Task Download_ShouldReportTheWrittenFile_WhenTheDownloadSucceeds() {
		// Arrange
		string filePath = Path.Combine(Folder, "bundle.zip");
		_downloader.Download(Arg.Any<PackageZipDownloadRequest>(), Arg.Any<CancellationToken>())
			.Returns(new PackageZipDownloadReceipt(filePath, 42, new string('a', 64), ["UsrFirst", "UsrSecond"]));

		// Act
		DownloadPackageResult result = await _tool.Download(new("dev", ["UsrFirst", "UsrSecond"], Folder, "bundle.zip"));

		// Assert
		result.ExitCode.Should().Be(0, because: "the downloader wrote the file");
		result.ErrorCode.Should().BeNull(because: "a success carries no error code");
		result.FilePath.Should().Be(filePath, because: "the written path is reported");
		result.ByteCount.Should().Be(42, because: "the size is reported");
		result.Sha256.Should().Be(new string('a', 64), because: "the hash is reported");
		result.PackageNames.Should().Equal(["UsrFirst", "UsrSecond"], because: "the names are echoed");
		result.Output.Should().Contain(message => message.LogDecoratorType == LogDecoratorType.Info,
			because: "a success says what was written");
		_resolver.ReceivedCalls().SelectMany(call => call.GetArguments()).OfType<EnvironmentOptions>()
			.Should().OnlyContain(options => options.Environment == "dev",
				because: "the downloader is resolved for this call's environment");
		_downloader.Received(1).Download(Arg.Is<PackageZipDownloadRequest>(request =>
			request.FilePath == filePath && request.DestinationFolder == Folder
			&& request.PackageNames.SequenceEqual(new[] { "UsrFirst", "UsrSecond" })));
	}

	[TestCase("../escape.zip", PackageZipDownloadErrorCodes.PathOutsideFolder)]
	[TestCase("", PackageZipDownloadErrorCodes.InvalidArguments)]
	[Description("A bad file-name is refused before the environment is resolved, so it costs no request.")]
	public async Task Download_ShouldRefuseWithoutResolvingTheEnvironment_WhenTheFileNameIsBad(string fileName,
		string expectedCode) {
		// Act
		DownloadPackageResult result = await _tool.Download(new("dev", ["UsrFirst"], Folder, fileName));

		// Assert
		result.ExitCode.Should().Be(1, because: "the argument is refused");
		result.ErrorCode.Should().Be(expectedCode, because: "the code names the cause");
		result.Output.Should().Contain(message => message.LogDecoratorType == LogDecoratorType.Error,
			because: "the caller needs the reason");
		result.FilePath.Should().BeNull(because: "nothing was written");
		_resolver.ReceivedCalls().Should().BeEmpty(because: "no environment is resolved for a refused argument");
	}

	[Test]
	[Description("A missing environment-name is refused before anything else.")]
	public async Task Download_ShouldRefuse_WhenTheEnvironmentNameIsMissing() {
		// Act
		DownloadPackageResult result = await _tool.Download(new(" ", ["UsrFirst"], Folder, "a.zip"));

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.InvalidArguments, because: "the name is required");
		_resolver.ReceivedCalls().Should().BeEmpty(because: "there is no environment to resolve");
	}

	[Test]
	[Description("An environment that cannot be resolved is reported as environment-not-found.")]
	public async Task Download_ShouldReportEnvironmentNotFound_WhenTheEnvironmentCannotBeResolved() {
		// Arrange
		_resolver.Resolve<IPackageZipFileDownloader>(Arg.Any<EnvironmentOptions>())
			.Throws(new EnvironmentResolutionException("Environment 'nope' is not registered."));

		// Act
		DownloadPackageResult result = await _tool.Download(new("nope", ["UsrFirst"], Folder, "a.zip"));

		// Assert
		result.ExitCode.Should().Be(1, because: "nothing could be downloaded");
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.EnvironmentNotFound, because: "the code names the cause");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("not registered"),
			because: "the resolver's reason is passed on");
	}

	[Test]
	[Description("The downloader's error code and reason reach the caller unchanged.")]
	public async Task Download_ShouldPassOnTheErrorCode_WhenTheDownloaderRefuses() {
		// Arrange
		_downloader.Download(Arg.Any<PackageZipDownloadRequest>(), Arg.Any<CancellationToken>()).Throws(new PackageZipDownloadException(
			PackageZipDownloadErrorCodes.PackageNotFound, "Not installed on the site: UsrMissing."));

		// Act
		DownloadPackageResult result = await _tool.Download(new("dev", ["UsrMissing"], Folder, "a.zip"));

		// Assert
		result.ExitCode.Should().Be(1, because: "the download was refused");
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.PackageNotFound, because: "the code is passed on");
		result.PackageNames.Should().Equal(["UsrMissing"], because: "the names are echoed on failure too");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("UsrMissing"),
			because: "the reason is passed on");
	}

	[Test]
	[Description("A cancelled call reaches the downloader with its token and comes back as download-failed that says so, not as a thrown cancellation.")]
	public async Task Download_ShouldReportTheCancellation_WhenTheCallIsCancelled() {
		// Arrange
		using CancellationTokenSource cancellation = new();
		cancellation.Cancel();
		_downloader.Download(Arg.Any<PackageZipDownloadRequest>(), cancellation.Token)
			.Throws(new OperationCanceledException(cancellation.Token));

		// Act
		DownloadPackageResult result = await _tool.Download(new("dev", ["UsrFirst"], Folder, "a.zip"),
			cancellationToken: cancellation.Token);

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DownloadFailed, because: "no file was written");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("cancelled"),
			because: "the reason is the cancellation");
	}

	[Test]
	[Description("An unexpected failure inside the download is reported as download-failed, not thrown at the host.")]
	public async Task Download_ShouldReportDownloadFailed_WhenTheDownloaderThrowsUnexpectedly() {
		// Arrange
		_downloader.Download(Arg.Any<PackageZipDownloadRequest>(), Arg.Any<CancellationToken>()).Throws(new IOException("disk full"));

		// Act
		DownloadPackageResult result = await _tool.Download(new("dev", ["UsrFirst"], Folder, "a.zip"));

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DownloadFailed, because: "the download did not finish");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("disk full"),
			because: "the cause is reported");
	}

	[Test]
	[Description("An unknown or misspelled argument is refused instead of being dropped, before the environment is resolved.")]
	public async Task Download_ShouldRefuseAnUnknownArgument_WhenTheArgsCarryOne() {
		// Arrange
		DownloadPackageArgs args = new("dev", ["UsrFirst"], Folder, "a.zip") {
			ExtensionData = new Dictionary<string, JsonElement> { ["overwrite"] = JsonDocument.Parse("true").RootElement }
		};

		// Act
		DownloadPackageResult result = await _tool.Download(args);

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.InvalidArguments,
			because: "a dropped \"overwrite\" would let the caller believe it took effect");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("overwrite"),
			because: "the refusal names the unknown argument");
		_resolver.ReceivedCalls().Should().BeEmpty(because: "a refused argument costs no environment resolution");
	}

	[Test]
	[Description("Over the HTTP credential-passthrough edge the call is refused before anything else, since it writes on clio's machine.")]
	public async Task Download_ShouldRefuse_WhenTheCallComesOverCredentialPassthrough() {
		// Arrange
		ICredentialPassthroughToolGuard guard = Substitute.For<ICredentialPassthroughToolGuard>();
		guard.IsPassthroughActive.Returns(true);
		guard.BuildUnsupportedMessage(DownloadPackageTool.ToolName, Arg.Any<string>())
			.Returns("download-package is not supported under credential passthrough.");
		DownloadPackageTool tool = new(Container.GetRequiredService<ILogger>(), _resolver, FileSystem, guard);

		// Act
		DownloadPackageResult result = await tool.Download(new(null!, ["UsrFirst"], Folder, "a.zip"));

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.InvalidArguments,
			because: "the mode is refused before any argument is read");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("credential passthrough"),
			because: "the refusal says why");
		_resolver.ReceivedCalls().Should().BeEmpty(because: "no stored credentials are reached under passthrough");
	}

	[Test]
	[Description("A Safe environment's confirmation requirement met while the client is built comes back as environment-not-found with its reason.")]
	public async Task Download_ShouldReportEnvironmentNotFound_WhenTheSafeEnvironmentNeedsConfirmation() {
		// Arrange
		_resolver.Resolve<IPackageZipFileDownloader>(Arg.Any<EnvironmentOptions>())
			.Throws(new SafeEnvironmentConfirmationRequiredException("https://prod.example.com"));

		// Act
		DownloadPackageResult result = await _tool.Download(new("prod", ["UsrFirst"], Folder, "a.zip"));

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.EnvironmentNotFound,
			because: "clio's rules for the environment stopped the call");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("Safe environment confirmation"),
			because: "the reason is passed on");
		_downloader.DidNotReceiveWithAnyArgs().Download(default!);
	}

	[Test]
	[Description("Building the client can fail on the network (an external-access token exchange); that is download-failed, not environment-not-found, so a caller is not sent to re-register a valid environment.")]
	public async Task Download_ShouldReportDownloadFailed_WhenOpeningTheEnvironmentClientFails() {
		// Arrange
		_resolver.Resolve<IPackageZipFileDownloader>(Arg.Any<EnvironmentOptions>())
			.Throws(new System.Net.Http.HttpRequestException("The token endpoint could not be reached."));

		// Act
		DownloadPackageResult result = await _tool.Download(new("prod", ["UsrFirst"], Folder, "a.zip"));

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DownloadFailed,
			because: "the environment is registered; opening its client failed");
		result.Output.Should().Contain(message =>
				message.Value.ToString()!.Contains("could not be opened, so GetZipPackages was not called")
				&& message.Value.ToString()!.Contains("token endpoint could not be reached"),
			because: "the reason is passed on");
		_downloader.DidNotReceiveWithAnyArgs().Download(default!);
	}

	[Test]
	[Description("A Safe environment stops the call while the execution lock is taken, before the tool's own work; it still comes back as environment-not-found.")]
	public async Task Download_ShouldReportEnvironmentNotFound_WhenTheLockKeyCannotBeReadForASafeEnvironment() {
		// Arrange
		_resolver.GetTenantKey(Arg.Any<EnvironmentOptions>())
			.Throws(new SafeEnvironmentConfirmationRequiredException("https://prod.example.com"));

		// Act
		DownloadPackageResult result = await _tool.Download(new("prod", ["UsrFirst"], Folder, "a.zip"));

		// Assert
		result.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.EnvironmentNotFound,
			because: "the host gets a code instead of a protocol error, as the contract promises for a Safe environment");
		result.Output.Should().Contain(message => message.Value.ToString()!.Contains("Safe environment confirmation"),
			because: "the reason is passed on");
		_downloader.DidNotReceiveWithAnyArgs().Download(default!);
	}

	[Test]
	[Description("The wire names, written with the MCP server's own serializer options, are the ones get-tool-contract publishes and hosts parse.")]
	public void DownloadPackageResult_ShouldSerializeTheContractFieldNames_WhenWritten() {
		// Arrange
		DownloadPackageResult result = new(1, PackageZipDownloadErrorCodes.NotAZip, [], "/p/a.zip", 3, "ab", ["UsrFirst"]);

		// Act
		using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(result, BindingsModule.CreateMcpSerializerOptions()));

		// Assert
		document.RootElement.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(
			["exit-code", "error-code", "execution-log-messages", "file-path", "byte-count", "sha256", "package-names"],
			because: "these names are the tool's contract");
	}

	[Test]
	[Description("The tool declares its mechanical facts in its own attribute, so the catalog keeps no copy (single-source contract, ADR mcp-contract-single-source D1).")]
	public void Download_ShouldSourceItsFacts_WhenTheDeclarationAttributeIsRead() {
		// Arrange
		MethodInfo method = typeof(DownloadPackageTool).GetMethod(nameof(DownloadPackageTool.Download))!;

		// Act
		McpToolFacts facts = McpToolDeclarationReader.TryGetFacts(method);

		// Assert
		facts.Should().NotBeNull(because: "the tool carries [McpToolDeclaration] next to its method");
		facts.Effect.Should().Be(McpToolEffect.Read, because: "the call only reads the site");
		facts.EnvironmentImpact.Should().Be(McpToolEnvironmentImpact.None, because: "a download builds nothing");
		facts.Scope.Should().Be(McpToolScope.Environment, because: "the call names one registered environment");
		facts.Connections.Should().Be(McpToolConnections.None, because: "no connection is shown or changed");
		facts.HostPaths.Should().ContainSingle(path => path.Argument == "destination-folder"
			&& path.Kind == McpHostPathKind.Folder && path.Access == McpHostPathAccess.Write,
			because: "the folder the file lands in is a host path the declaration states");
		facts.NotHostPaths.Should().ContainSingle(path => path.Argument == "file-name",
			because: "file-name reads like a path but is a bare name the declaration explains");
		McpToolFactsReader.Catalog.Should().NotContainKey(DownloadPackageTool.ToolName,
			because: "the migrated tool's catalog entry is deleted; the attribute is the only copy");
	}

	[Test]
	[Description("The migration was exact: what the reader publishes for download-package equals, byte for byte, what the deleted catalog entry published.")]
	public void Download_ShouldPublishTheFactsOfItsDeletedCatalogEntry_WhenReadThroughTheFactsReader() {
		// Arrange — the catalog entry this tool had before it moved to [McpToolDeclaration], verbatim.
		const string deletedCatalogEntry = """
			{
			  "download-package": {"effect": "read", "rebuilds-environment": false, "scope": "environment", "connections": "none", "host-paths": [
			      {"argument": "destination-folder", "kind": "folder", "access": "write"}
			  ], "not-host-paths": [
			      {"argument": "file-name", "why": "a bare file name clio writes directly inside destination-folder; a directory part is refused"}
			  ]}
			}
			""";
		string golden = McpToolFactsReader.Parse(deletedCatalogEntry)[DownloadPackageTool.ToolName].ToJson().ToJsonString();

		// Act
		bool found = McpToolFactsReader.TryGet(DownloadPackageTool.ToolName, out McpToolFacts read);

		// Assert
		found.Should().BeTrue(because: "the tool declares its facts, so the reader must answer for it");
		read.ToJson().ToJsonString().Should().Be(golden,
			because: "_meta[\"clio/facts\"] and get-tool-contract detail=facts publish this JSON, so a migrated tool must publish exactly what its catalog entry did");
	}

	[Test]
	[Description("get-tool-contract publishes the curated contract with every error code the tool can return.")]
	public void ToolContract_ShouldPublishEveryErrorCode_WhenDownloadPackageIsRequested() {
		// Arrange
		string[] codes = typeof(PackageZipDownloadErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
			.Select(field => (string)field.GetRawConstantValue()!).ToArray();

		// Act
		ToolContractGetResponse response = ToolContractCatalog.GetContracts(["download-package"]);

		// Assert
		response.Success.Should().BeTrue(because: "the tool has a contract");
		ToolContractCatalog.CuratedToolNames.Should().Contain("download-package", because: "the contract is curated");
		ToolContractDefinition contract = response.Tools!.Single();
		contract.InputSchema.Required.Should().BeEquivalentTo(
			["environment-name", "package-names", "destination-folder", "file-name"],
			because: "every argument is required");
		contract.ErrorContract.Codes.Select(code => code.Code).Should().Contain(codes,
			because: "a host branches on every code the tool returns");
		contract.OutputContract.Fields.Select(field => field.Name).Should().BeEquivalentTo(
			["exit-code", "error-code", "execution-log-messages", "file-path", "byte-count", "sha256", "package-names"],
			because: "the contract lists exactly the fields the tool writes");
	}
}
