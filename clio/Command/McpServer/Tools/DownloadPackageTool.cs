using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using Clio.Package;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that downloads installed packages from a site as one zip, through the same
/// <c>PackageInstallerService.svc/GetZipPackages</c> call <c>pull-pkg</c> makes, and reports the file's SHA-256.
/// </summary>
/// <remarks>
/// MCP-only: <c>pull-pkg</c> stays the CLI verb. This tool adds what a host needs that the verb does not give: a
/// destination confined to one folder, a refusal of an unknown package before the download, a refusal of an
/// answer that is not a zip, and the hash of what was written.
/// </remarks>
[McpServerToolType]
public sealed class DownloadPackageTool(
	ILogger logger,
	IToolCommandResolver commandResolver,
	IFileSystem fileSystem,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<DownloadPackageOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "download-package";

	internal const string ValidArguments = "environment-name, package-names, destination-folder, file-name";

	private const string PassthroughAlternativeGuidance =
		"It writes a file on the machine clio runs on; call it over stdio from a host that shares that file system.";

	private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

	/// <summary>Downloads the packages as one zip into a new file and returns its path, size and SHA-256.</summary>
	/// <param name="args">The environment, the packages and the destination.</param>
	/// <param name="server">The MCP server the progress heartbeat is sent through.</param>
	/// <param name="requestContext">The request whose progress token the heartbeat uses.</param>
	/// <param name="cancellationToken">
	/// Stops the heartbeat, and stops the call after the package list is read and before the file is published. A
	/// download in progress runs on to its own deadline; a cancelled call never publishes file-name.
	/// </param>
	/// <returns>The written file's path, size and SHA-256, or the error code and reason.</returns>
	// ReadOnly and Idempotent are FALSE because the call creates a local file and refuses an existing one, so a retry
	// with the same file-name fails instead of repeating the download. The site itself is only read.
	// InProcess: the download may run for its whole 600 s deadline, and no worker budget is that long (120 s for a
	// per-call worker, 105 s for a sticky one), so a worker would be killed mid-download with its .part file left
	// behind. In the host the download is bounded by its own deadline. Progress: the heartbeat keeps a client from
	// giving up on a silent call while a large zip downloads.
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
	// The tool's ONE declaration of its mechanical facts (ADR mcp-contract-single-source): readers project
	// from here, and the mcp-tool-facts.json entry is the migration shim this prototype retires for this tool.
	// Passthrough NotApplicable: it refuses the passthrough edge up front (RejectIfPassthroughUnsupported: it
	// writes on clio's machine with stored credentials); otherwise the BaseTool path (ResolveFromCallContainer).
	// Added after the ENG-93347 audit, so it has no per-path coverage rows.
	[McpToolDeclaration(Effect = McpToolEffect.Read,
		RebuildsEnvironment = McpToolEnvironmentImpact.None,
		Scope = McpToolScope.Environment, Connections = McpToolConnections.None,
		Passthrough = McpToolPassthroughClassification.NotApplicable)]
	[McpToolHostPathFact("destination-folder", Kind = McpHostPathKind.Folder, Access = McpHostPathAccess.Write)]
	[McpToolNotHostPathFact("file-name",
		"a bare file name clio writes directly inside destination-folder; a directory part is refused")]
	[McpToolExecution(Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable, OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.Progress, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Downloads installed packages from a registered environment as one zip, through the same " +
		"PackageInstallerService.svc/GetZipPackages call pull-pkg makes, and writes the site's answer unchanged. " +
		"Reads the site only. Writes one new file, file-name, directly inside destination-folder: a file-name with " +
		"a directory part, a trailing dot or a device name Windows reserves (NUL, aux.zip) is refused on every " +
		"platform, and an existing file is never overwritten. Every package must be installed " +
		"(names are case-sensitive); an unknown one is refused before the download. An answer that is not a zip holding " +
		"every package is discarded. The download is bounded at 600 seconds, as pull-pkg's, and streams " +
		"notifications/progress while it runs; a cancelled call never publishes file-name, and a call cut short by a " +
		"host restart can leave a .clio-download-* folder in destination-folder. Returns file-path, byte-count and sha256, or error-code and the reason. " +
		"Unknown or misspelled argument names are refused.")]
	public async Task<DownloadPackageResult> Download(
		[Description("Parameters: environment-name, package-names, destination-folder, file-name (all required).")]
		[Required]
		DownloadPackageArgs args,
		global::ModelContextProtocol.Server.McpServer server = null,
		RequestContext<CallToolRequestParams> requestContext = null,
		CancellationToken cancellationToken = default) {
		// It writes on clio's machine with a registered environment's stored credentials, so the HTTP passthrough edge,
		// whose caller owns neither, is refused before anything else.
		CommandExecutionResult rejection = RejectIfPassthroughUnsupported(ToolName, PassthroughAlternativeGuidance);
		if (rejection is not null) {
			return Failure(PackageZipDownloadErrorCodes.InvalidArguments, FirstMessage(rejection), args?.PackageNames);
		}
		if (args is null) {
			return Failure(PackageZipDownloadErrorCodes.InvalidArguments, "args is required.", null);
		}
		// Long-tail (clio-run): the serializer would drop a misspelled key such as "overwrite" or "environmentName"
		// without a word, and the caller would believe it took effect.
		string unknownArgument = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData, ValidArguments);
		if (!string.IsNullOrWhiteSpace(unknownArgument)) {
			return Failure(PackageZipDownloadErrorCodes.InvalidArguments, unknownArgument, args.PackageNames);
		}
		if (string.IsNullOrWhiteSpace(args.EnvironmentName)) {
			return Failure(PackageZipDownloadErrorCodes.InvalidArguments, "environment-name is required.",
				args.PackageNames);
		}
		PackageZipDownloadRequest request;
		try {
			// The path and the names are checked before the environment is resolved, so a bad argument costs no request.
			request = PackageZipDownloadRequest.Create(_fileSystem, args.PackageNames, args.DestinationFolder,
				args.FileName);
		}
		catch (PackageZipDownloadException ex) {
			return Failure(ex.ErrorCode, ex.Message, args.PackageNames);
		}
		DownloadPackageOptions options = new() { Environment = args.EnvironmentName };
		// ExecuteWithCleanLog runs inside the heartbeat's work delegate, so the execution lock is held on one thread for
		// the whole synchronous download and never across an await.
		return await McpProgressHeartbeat.RunWithProgressAsync(
			server,
			requestContext?.Params?.ProgressToken,
			ToolName,
			() => DownloadUnderLock(options, request, cancellationToken),
			cancellationToken).ConfigureAwait(false);
	}

	private DownloadPackageResult DownloadUnderLock(DownloadPackageOptions options, PackageZipDownloadRequest request,
		CancellationToken cancellationToken) {
		try {
			return ExecuteWithCleanLog(options, () => Download(options, request, cancellationToken));
		}
		catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			// Download catches what its own work throws, so what escapes here comes from taking the execution lock, whose
			// key is read from the environment: a Safe environment's confirmation requirement, an unknown name or a
			// broken settings file.
			return EnvironmentFailure(ex, request.PackageNames);
		}
	}

	private DownloadPackageResult Download(DownloadPackageOptions options, PackageZipDownloadRequest request,
		CancellationToken cancellationToken) {
		IPackageZipFileDownloader downloader;
		try {
			downloader = ResolveFromCallContainer<IPackageZipFileDownloader>(options);
		}
		catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			return EnvironmentFailure(ex, request.PackageNames);
		}
		try {
			PackageZipDownloadReceipt receipt = downloader.Download(request, cancellationToken);
			return new DownloadPackageResult(0, null,
				[new InfoMessage($"Downloaded {receipt.PackageNames.Count} package(s) to {receipt.FilePath} " +
					$"({receipt.ByteCount} bytes, sha256 {receipt.Sha256}).")],
				receipt.FilePath, receipt.ByteCount, receipt.Sha256, receipt.PackageNames);
		}
		catch (PackageZipDownloadException ex) {
			return Failure(ex.ErrorCode, SensitiveErrorTextRedactor.Redact(ex.Message), request.PackageNames);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			return Failure(PackageZipDownloadErrorCodes.DownloadFailed,
				"The call was cancelled, so file-name was not created.", request.PackageNames);
		}
		catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			return Failure(PackageZipDownloadErrorCodes.DownloadFailed,
				SensitiveErrorTextRedactor.Redact($"The download failed: {ex.Message}"), request.PackageNames);
		}
	}

	// Only an environment that is not registered, or that clio's rules refuse, is environment-not-found. Building the
	// environment's client can also fail on the network: an external-access token is exchanged with the site right
	// away, so an expired token or an unreachable site lands here too, and calling that "not registered" would send the
	// caller to re-register a valid environment.
	private static DownloadPackageResult EnvironmentFailure(Exception exception, IReadOnlyList<string> packageNames) =>
		exception is EnvironmentResolutionException or SafeEnvironmentConfirmationRequiredException
			? Failure(PackageZipDownloadErrorCodes.EnvironmentNotFound,
				SensitiveErrorTextRedactor.Redact(exception.Message), packageNames)
			: Failure(PackageZipDownloadErrorCodes.DownloadFailed,
				SensitiveErrorTextRedactor.Redact(
				$"The environment's client could not be opened, so GetZipPackages was not called: {exception.Message}"),
				packageNames);

	private static string FirstMessage(CommandExecutionResult result) =>
		result.Output?.FirstOrDefault()?.Value?.ToString() ?? "This call is not supported over the credential-passthrough edge.";

	private static DownloadPackageResult Failure(string errorCode, string message, IReadOnlyList<string> packageNames) =>
		new(1, errorCode, [new ErrorMessage(message)], null, null, null, packageNames);
}

/// <summary>The environment a <see cref="DownloadPackageTool"/> call resolves; the tool has no CLI verb.</summary>
public sealed class DownloadPackageOptions : EnvironmentOptions {
}

/// <summary>Arguments of <see cref="DownloadPackageTool"/>.</summary>
/// <param name="EnvironmentName">Registered Creatio environment.</param>
/// <param name="PackageNames">Installed package names, downloaded together as one zip.</param>
/// <param name="DestinationFolder">Absolute path of an existing folder.</param>
/// <param name="FileName">Bare name of the new file inside the folder.</param>
public sealed record DownloadPackageArgs(
	[property: JsonPropertyName("environment-name"), Required,
		Description("Registered Creatio environment name.")]
	string EnvironmentName,
	[property: JsonPropertyName("package-names"), Required,
		Description("One or more installed package names (at most 100), case-sensitive. They are downloaded together as one zip.")]
	string[] PackageNames,
	[property: JsonPropertyName("destination-folder"), Required,
		Description("Absolute path of an existing folder, used as given (a link in it is followed). The file is written directly inside it.")]
	string DestinationFolder,
	[property: JsonPropertyName("file-name"), Required,
		Description("Bare name of the new file, such as UsrPkg.zip: no directory part, and no file of that name may exist yet.")]
	string FileName) {

	/// <summary>Overflow bag for unknown JSON fields; a non-empty bag refuses the call.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>What <see cref="DownloadPackageTool"/> wrote, or why it wrote nothing.</summary>
/// <param name="ExitCode">Zero on success; one on failure.</param>
/// <param name="ErrorCode">One of <see cref="PackageZipDownloadErrorCodes"/> on failure; null on success.</param>
/// <param name="Output">Information or error messages.</param>
/// <param name="FilePath">Absolute path of the written zip on success.</param>
/// <param name="ByteCount">Its size in bytes on success.</param>
/// <param name="Sha256">Lowercase hex SHA-256 of its bytes on success.</param>
/// <param name="PackageNames">The package names as requested.</param>
public sealed record DownloadPackageResult(
	[property: JsonPropertyName("exit-code")] int ExitCode,
	[property: JsonPropertyName("error-code")] string ErrorCode,
	[property: JsonPropertyName("execution-log-messages")] LogMessage[] Output,
	[property: JsonPropertyName("file-path")] string FilePath,
	[property: JsonPropertyName("byte-count")] long? ByteCount,
	[property: JsonPropertyName("sha256")] string Sha256,
	[property: JsonPropertyName("package-names")] IReadOnlyList<string> PackageNames);
