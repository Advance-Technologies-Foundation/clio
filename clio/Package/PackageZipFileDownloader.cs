using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Clio.Command.McpServer;
using Clio.Common;
using IAbstractionsFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Package;

/// <summary>
/// The stable codes a package zip download fails with, so a caller can branch on a code instead of a sentence.
/// </summary>
public static class PackageZipDownloadErrorCodes {

	/// <summary>
	/// An argument is missing, malformed or unknown, destination-folder cannot be written, or the call came over the HTTP
	/// credential-passthrough edge, which this download does not support. Nothing was sent to the site.
	/// </summary>
	public const string InvalidArguments = "invalid-arguments";

	/// <summary>The file name would place the file outside the destination folder; nothing was sent to the site.</summary>
	public const string PathOutsideFolder = "path-outside-folder";

	/// <summary>A file or folder already holds the destination path; it is never overwritten.</summary>
	public const string DestinationExists = "destination-exists";

	/// <summary>
	/// The environment is not registered, or clio's rules for it (such as a Safe environment's confirmation) stopped
	/// the call. GetZipPackages was not called.
	/// </summary>
	public const string EnvironmentNotFound = "environment-not-found";

	/// <summary>A requested package is not installed on the site; GetZipPackages was not called.</summary>
	public const string PackageNotFound = "package-not-found";

	/// <summary>
	/// The environment's client could not be opened (an external-access token exchange may have reached the site), the
	/// site's package list could not be read, or the download failed, passed its deadline or was cancelled. file-name
	/// was not created.
	/// </summary>
	public const string DownloadFailed = "download-failed";

	/// <summary>
	/// The site's answer is not a zip archive holding every requested package (a sign-in page, an empty archive); it was
	/// discarded.
	/// </summary>
	public const string NotAZip = "not-a-zip";
}

/// <summary>A package zip download refused or failed with one of <see cref="PackageZipDownloadErrorCodes"/>.</summary>
public sealed class PackageZipDownloadException : Exception {

	/// <summary>Initializes a new instance.</summary>
	/// <param name="errorCode">One of <see cref="PackageZipDownloadErrorCodes"/>.</param>
	/// <param name="message">The caller-facing reason.</param>
	/// <param name="innerException">The failure that caused it, if any.</param>
	public PackageZipDownloadException(string errorCode, string message, Exception innerException = null)
		: base(message, innerException) {
		ErrorCode = errorCode;
	}

	/// <summary>One of <see cref="PackageZipDownloadErrorCodes"/>.</summary>
	public string ErrorCode { get; }
}

/// <summary>A validated package zip download: the packages and the one file they are written to.</summary>
/// <param name="PackageNames">The package names, in the order the caller sent them.</param>
/// <param name="DestinationFolder">The absolute, existing folder the file must stay in.</param>
/// <param name="FilePath">The absolute path of the file, directly inside <paramref name="DestinationFolder"/>.</param>
public sealed record PackageZipDownloadRequest(
	IReadOnlyList<string> PackageNames,
	string DestinationFolder,
	string FilePath) {

	/// <summary>The most package names one download accepts.</summary>
	public const int MaxPackageNames = 100;

	/// <summary>The longest file name accepted, in UTF-8 bytes: the Linux and macOS limit, and within the Windows one.</summary>
	public const int MaxFileNameLength = 255;

	/// <summary>
	/// Validates the arguments without touching the site, so a bad path or name never costs a request.
	/// </summary>
	/// <param name="fileSystem">The file system the folder is checked against.</param>
	/// <param name="packageNames">One or more package names.</param>
	/// <param name="destinationFolder">An absolute path to an existing folder.</param>
	/// <param name="fileName">A bare file name; any directory part is refused.</param>
	/// <returns>The validated request.</returns>
	/// <exception cref="PackageZipDownloadException">An argument is refused.</exception>
	public static PackageZipDownloadRequest Create(IAbstractionsFileSystem fileSystem,
		IReadOnlyList<string> packageNames, string destinationFolder, string fileName) {
		ArgumentNullException.ThrowIfNull(fileSystem);
		IReadOnlyList<string> names = ValidatePackageNames(packageNames);
		string folder = ValidateFolder(fileSystem, destinationFolder);
		string filePath = ValidateFileName(fileSystem, folder, fileName);
		return new PackageZipDownloadRequest(names, folder, filePath);
	}

	private static IReadOnlyList<string> ValidatePackageNames(IReadOnlyList<string> packageNames) {
		if (packageNames is null || packageNames.Count == 0) {
			throw Invalid("package-names must hold at least one package name.");
		}
		if (packageNames.Count > MaxPackageNames) {
			throw Invalid($"package-names holds {packageNames.Count} names; one download accepts at most {MaxPackageNames}.");
		}
		if (packageNames.Any(string.IsNullOrWhiteSpace)) {
			throw Invalid("package-names must not hold an empty name.");
		}
		string padded = packageNames.FirstOrDefault(name => name != name.Trim());
		if (padded is not null) {
			throw Invalid($"Package name '{padded}' has leading or trailing white space.");
		}
		string repeated = packageNames.GroupBy(name => name, StringComparer.Ordinal)
			.FirstOrDefault(group => group.Count() > 1)?.Key;
		if (repeated is not null) {
			throw Invalid($"Package name '{repeated}' is listed more than once.");
		}
		return packageNames.ToArray();
	}

	private static string ValidateFolder(IAbstractionsFileSystem fileSystem, string destinationFolder) {
		if (string.IsNullOrWhiteSpace(destinationFolder)) {
			throw Invalid("destination-folder is required.");
		}
		if (!fileSystem.Path.IsPathFullyQualified(destinationFolder)) {
			throw Invalid("destination-folder must be an absolute path.");
		}
		string folder = fileSystem.Path.TrimEndingDirectorySeparator(fileSystem.Path.GetFullPath(destinationFolder));
		if (!fileSystem.Directory.Exists(folder)) {
			throw Invalid("destination-folder does not exist or is not a folder.");
		}
		return folder;
	}

	private static string ValidateFileName(IAbstractionsFileSystem fileSystem, string folder, string fileName) {
		if (string.IsNullOrWhiteSpace(fileName)) {
			throw Invalid("file-name is required.");
		}
		if (fileName != fileName.Trim()) {
			throw Invalid("file-name has leading or trailing white space.");
		}
		if (Encoding.UTF8.GetByteCount(fileName) > MaxFileNameLength) {
			throw Invalid($"file-name is longer than {MaxFileNameLength} bytes in UTF-8.");
		}
		// Both separators are refused on every platform, so one name means the same file on Windows and Unix.
		if (fileName is "." or ".." || fileName.IndexOfAny(['/', '\\']) >= 0
			|| fileSystem.Path.IsPathRooted(fileName)) {
			throw OutsideFolder();
		}
		if (fileName.IndexOfAny(fileSystem.Path.GetInvalidFileNameChars()) >= 0) {
			throw Invalid("file-name holds a character a file name cannot have.");
		}
		// Refused on every platform, so one name means the same file on Windows and Unix: Windows drops a trailing dot
		// (pkg.zip. would be written as pkg.zip) and opens a device for a reserved name (NUL, COM1.zip), which would
		// fail only at the publish, after the whole download.
		if (fileName.EndsWith('.')) {
			throw Invalid("file-name must not end with a dot.");
		}
		if (IsReservedDeviceName(fileName)) {
			throw Invalid($"file-name '{fileName}' is a device name Windows reserves; choose another name.");
		}
		string filePath = fileSystem.Path.GetFullPath(fileSystem.Path.Combine(folder, fileName));
		string parent = fileSystem.Path.GetDirectoryName(filePath);
		if (!string.Equals(parent, folder, StringComparison.Ordinal)) {
			throw OutsideFolder();
		}
		if (!string.Equals(fileSystem.Path.GetFileName(filePath), fileName, StringComparison.Ordinal)) {
			throw Invalid("file-name would be stored under a different name on this file system; choose another name.");
		}
		return filePath;
	}

	private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase) {
		"CON", "PRN", "AUX", "NUL",
		"COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
		"LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
		"CONIN$", "CONOUT$"
	};

	// Windows reads the part before the first dot, without trailing spaces, as the device: NUL, nul.zip and COM1 .txt.
	private static bool IsReservedDeviceName(string fileName) {
		int dot = fileName.IndexOf('.');
		string stem = (dot < 0 ? fileName : fileName[..dot]).TrimEnd(' ');
		return ReservedDeviceNames.Contains(stem);
	}

	private static PackageZipDownloadException Invalid(string message) =>
		new(PackageZipDownloadErrorCodes.InvalidArguments, message);

	private static PackageZipDownloadException OutsideFolder() =>
		new(PackageZipDownloadErrorCodes.PathOutsideFolder,
			"file-name must be a bare file name inside destination-folder, with no directory part.");
}

/// <summary>The zip a download wrote: where it is, its size and its SHA-256.</summary>
/// <param name="FilePath">The absolute path of the zip.</param>
/// <param name="ByteCount">Its size in bytes.</param>
/// <param name="Sha256">The lowercase hex SHA-256 of its bytes.</param>
/// <param name="PackageNames">The packages it holds, as requested.</param>
public sealed record PackageZipDownloadReceipt(
	string FilePath,
	long ByteCount,
	string Sha256,
	IReadOnlyList<string> PackageNames);

/// <summary>
/// Downloads packages from a site as one zip through <c>PackageInstallerService.svc/GetZipPackages</c>, the call
/// <c>pull-pkg</c> makes, and writes the site's answer to the file unchanged.
/// </summary>
public interface IPackageZipFileDownloader {

	/// <summary>
	/// Checks that every package is installed, downloads them as one zip into a new file and returns its hash.
	/// It only reads the site; the file is the one thing it writes.
	/// </summary>
	/// <param name="request">The validated request.</param>
	/// <param name="cancellationToken">
	/// Checked after the package list is read and before the file is published. A download in progress runs to its own
	/// deadline; a call cancelled during it leaves no file under the caller's name.
	/// </param>
	/// <returns>The written file's path, size and SHA-256.</returns>
	/// <exception cref="PackageZipDownloadException">The download was refused or failed; no file is left behind.</exception>
	/// <exception cref="OperationCanceledException">The call was cancelled; no file is left behind.</exception>
	PackageZipDownloadReceipt Download(PackageZipDownloadRequest request, CancellationToken cancellationToken = default);
}


/// <inheritdoc />
public sealed class PackageZipFileDownloader(
	IApplicationClient applicationClient,
	IApplicationPackageListProvider packageListProvider,
	IAbstractionsFileSystem fileSystem) : IPackageZipFileDownloader {

	/// <summary>
	/// The deadline of the GetZipPackages download, across the send and every read of the answer: the bound pull-pkg gives
	/// the same call (<c>Program.DownloadZipPackagesInternal</c>), instead of the transport's 100-second default.
	/// </summary>
	internal const int DownloadTimeoutMilliseconds = 600_000;

	/// <summary>
	/// The deadline of the package-list read. It runs under the environment's execution lock with no other bound, so
	/// a site that accepts the request and never answers would otherwise hold every call to that environment.
	/// </summary>
	internal const int PackageListTimeoutMilliseconds = 60_000;

	/// <summary>The most characters of a refused answer's text that a failure message quotes.</summary>
	internal const int MaxAnswerExcerptLength = 300;

	private static readonly byte[] LocalFileHeader = [0x50, 0x4B, 0x03, 0x04];
	private static readonly byte[] EmptyArchiveHeader = [0x50, 0x4B, 0x05, 0x06];

	private readonly IApplicationClient _applicationClient =
		applicationClient ?? throw new ArgumentNullException(nameof(applicationClient));
	private readonly IApplicationPackageListProvider _packageListProvider =
		packageListProvider ?? throw new ArgumentNullException(nameof(packageListProvider));
	private readonly IAbstractionsFileSystem _fileSystem =
		fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

	/// <inheritdoc />
	public PackageZipDownloadReceipt Download(PackageZipDownloadRequest request,
		CancellationToken cancellationToken = default) {
		ArgumentNullException.ThrowIfNull(request);
		EnsureDestinationIsFree(request.FilePath);
		// The site's answer lands in a private name first, so a failed or refused answer never appears under the
		// caller's name and an existing file is never replaced. Creating it before the site is asked proves the folder
		// can be written, so a read-only folder costs no request.
		string partialFolder = _fileSystem.Path.Combine(request.DestinationFolder, $".clio-download-{Guid.NewGuid():N}");
		string partialPath = _fileSystem.Path.Combine(partialFolder, $"{Guid.NewGuid():N}.part");
		try {
			// Inside the try, so a folder whose mode cannot be narrowed is removed again rather than left behind.
			CreatePartialFolder(partialFolder);
			CreatePartialFile(partialPath);
			cancellationToken.ThrowIfCancellationRequested();
			EnsurePackagesExist(request.PackageNames);
			cancellationToken.ThrowIfCancellationRequested();
			DownloadTo(partialPath, request.PackageNames);
			(long byteCount, string sha256) = DescribeArchive(partialPath, request.PackageNames);
			cancellationToken.ThrowIfCancellationRequested();
			Publish(partialPath, request.FilePath);
			return new PackageZipDownloadReceipt(request.FilePath, byteCount, sha256, request.PackageNames);
		}
		finally {
			DeleteQuietly(partialPath, partialFolder);
		}
	}

	private void EnsureDestinationIsFree(string filePath) {
		if (_fileSystem.File.Exists(filePath) || _fileSystem.Directory.Exists(filePath)) {
			throw DestinationExists();
		}
	}

	// The answer is written in a fresh folder only clio's user can enter (0700 on Unix). The client opens the .part by
	// path again when the answer arrives, and that open follows a link. In a shared folder without the sticky bit,
	// another user could otherwise swap the .part for a link in that gap and have the site's bytes written over a file
	// clio's user owns. Inside a 0700 folder with a random name, nobody else can list it, so nobody can name that link.
	private void CreatePartialFolder(string partialFolder) {
		try {
			_fileSystem.Directory.CreateDirectory(partialFolder);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			throw CannotWrite(ex);
		}
		if (OperatingSystem.IsWindows()) {
			return;
		}
		// Narrowed right after it is created: under any usual umask nobody else could write into it even in that gap,
		// and from here on nobody else can list it.
		try {
			_fileSystem.File.SetUnixFileMode(partialFolder,
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			// A file system without Unix permissions (vfat, exFAT, some SMB mounts) cannot keep the answer private.
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.InvalidArguments,
				"destination-folder does not support owner-only permissions, so the download could not be kept private "
				+ $"and nothing was asked of the site: {ex.Message}", ex);
		}
	}

	private void CreatePartialFile(string partialPath) {
		try {
			using Stream created = _fileSystem.File.Open(partialPath, FileMode.CreateNew, FileAccess.Write);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			throw CannotWrite(ex);
		}
	}

	private static PackageZipDownloadException CannotWrite(Exception ex) =>
		new(PackageZipDownloadErrorCodes.InvalidArguments,
			$"destination-folder cannot be written, so nothing was asked of the site: {ex.Message}", ex);

	// A file that cannot be deleted (Windows antivirus holding it, for one) must not replace the error the caller needs.
	private void DeleteQuietly(string partialPath, string partialFolder) {
		try {
			if (_fileSystem.File.Exists(partialPath)) {
				_fileSystem.File.Delete(partialPath);
			}
			// Not recursive: the folder holds the .part only, and a recursive delete is never run on a path that
			// another user might have replaced.
			if (_fileSystem.Directory.Exists(partialFolder)) {
				_fileSystem.Directory.Delete(partialFolder, recursive: false);
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			// The private .clio-download-* folder is all that can remain; file-name was never created.
		}
	}

	private void EnsurePackagesExist(IReadOnlyList<string> packageNames) {
		HashSet<string> installed;
		try {
			installed = _packageListProvider.GetPackages("{}", PackageListTimeoutMilliseconds)
				.Select(package => package.Descriptor?.Name)
				.Where(name => !string.IsNullOrEmpty(name))
				.ToHashSet(StringComparer.Ordinal);
		}
		catch (Exception ex) when (IsTimeout(ex)) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.DownloadFailed,
				$"The site's package list did not answer within {PackageListTimeoutMilliseconds / 1000} seconds, so nothing was downloaded.",
				ex);
		}
		catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.DownloadFailed,
				$"The site's package list could not be read, so nothing was downloaded: {ex.Message}", ex);
		}
		string[] missing = packageNames.Where(name => !installed.Contains(name)).ToArray();
		if (missing.Length == 0) {
			return;
		}
		string[] nearMatches = missing
			.Select(name => installed.FirstOrDefault(candidate =>
				string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)))
			.Where(candidate => candidate is not null)
			.ToArray();
		string hint = nearMatches.Length == 0
			? string.Empty
			: $" Package names are case-sensitive; the site has {string.Join(", ", nearMatches)}.";
		throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.PackageNotFound,
			$"Not installed on the site: {string.Join(", ", missing)}. Nothing was downloaded.{hint}");
	}

	private void DownloadTo(string partialPath, IReadOnlyList<string> packageNames) {
		string route = ServiceUrlBuilder.KnownRoutes[ServiceUrlBuilder.KnownRoute.GetZipPackage];
		string requestData = JsonSerializer.Serialize(packageNames);
		try {
			_applicationClient.DownloadFile(route, partialPath, requestData, DownloadTimeoutMilliseconds);
		}
		catch (Exception ex) when (IsTimeout(ex)) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.DownloadFailed,
				$"The site did not return the packages within {DownloadTimeoutMilliseconds / 1000} seconds.", ex);
		}
		catch (WebException ex) when (ex.Status == WebExceptionStatus.ProtocolError) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.DownloadFailed,
				$"The site refused the download: {ex.Message}{DescribeRefusal(ex.Response)}", ex);
		}
		catch (Exception ex) when (!McpExceptionPolicy.IsUnrecoverable(ex)) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.DownloadFailed,
				$"The download did not complete: {ex.Message}", ex);
		}
	}

	// The legacy client throws WebException(ProtocolError) for a non-2xx answer and keeps its body in Response. A JSON
	// or plain-text body carries the site's reason; an HTML page, a sign-in page above all, is named and not quoted.
	private static string DescribeRefusal(WebResponse response) {
		if (response is null) {
			return string.Empty;
		}
		string contentType = response.ContentType ?? string.Empty;
		if (contentType.Contains("html", StringComparison.OrdinalIgnoreCase)) {
			return " (the answer is an HTML page)";
		}
		if (!contentType.Contains("json", StringComparison.OrdinalIgnoreCase)
			&& !contentType.Contains("text/plain", StringComparison.OrdinalIgnoreCase)) {
			return string.Empty;
		}
		try {
			using Stream body = response.GetResponseStream();
			using StreamReader reader = new(body);
			char[] buffer = new char[MaxAnswerExcerptLength + 1];
			int read = reader.ReadBlock(buffer, 0, buffer.Length);
			string excerpt = TextUtilities.TruncateWithoutSplittingSurrogatePair(
				new string(buffer, 0, read), MaxAnswerExcerptLength);
			// The site wrote this text and a model reads it, so it is fenced as data, with control and bidi
			// characters collapsed, as the repository quotes every site-authored text.
			string quoted = SensitiveErrorTextRedactor.RedactUntrustedOrNull(
				read > MaxAnswerExcerptLength ? excerpt + "…" : excerpt);
			return quoted is null ? string.Empty : $" The site answered: {quoted}";
		}
		catch (Exception ex) when (ex is IOException or NotSupportedException or ObjectDisposedException) {
			return string.Empty;
		}
	}

	private static bool IsTimeout(Exception exception) {
		for (Exception current = exception; current is not null; current = current.InnerException) {
			if (current is TimeoutException or OperationCanceledException
				|| current is WebException { Status: WebExceptionStatus.Timeout }) {
				return true;
			}
		}
		return false;
	}

	private (long ByteCount, string Sha256) DescribeArchive(string partialPath, IReadOnlyList<string> packageNames) {
		using Stream stream = _fileSystem.File.OpenRead(partialPath);
		byte[] header = new byte[LocalFileHeader.Length];
		int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
		if (read < header.Length
			|| !(header.AsSpan().SequenceEqual(LocalFileHeader) || header.AsSpan().SequenceEqual(EmptyArchiveHeader))) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.NotAZip,
				$"The site's answer ({stream.Length} bytes) is not a zip archive{DescribeContent(header, read)}, so it was discarded.");
		}
		stream.Position = 0;
		EnsureEveryPackageIsPacked(stream, packageNames);
		stream.Position = 0;
		byte[] hash = SHA256.HashData(stream);
		return (stream.Length, Convert.ToHexString(hash).ToLowerInvariant());
	}

	// GetZipPackages packs each package as a top-level <name>.gz, the layout pull-pkg --unzip extracts. A zip without
	// one of them (an empty archive among others) is not the packages that were asked for.
	private static void EnsureEveryPackageIsPacked(Stream stream, IReadOnlyList<string> packageNames) {
		HashSet<string> entries;
		try {
			using ZipArchive archive = new(stream, ZipArchiveMode.Read, leaveOpen: true);
			entries = archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
		}
		// ArgumentException too: a malformed central directory can surface as an out-of-range value, not only as
		// InvalidDataException. Either way the answer is not a readable zip and is discarded.
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.NotAZip,
				$"The site's answer starts like a zip archive but cannot be read as one ({ex.Message}), so it was discarded.", ex);
		}
		string[] missing = packageNames.Where(name => !entries.Contains(name + ".gz")).ToArray();
		if (missing.Length > 0) {
			throw new PackageZipDownloadException(PackageZipDownloadErrorCodes.NotAZip,
				$"The site's zip does not hold {string.Join(", ", missing.Select(name => name + ".gz"))}, so it was discarded.");
		}
	}

	private static string DescribeContent(byte[] header, int read) {
		if (read == 0) {
			return " (it is empty)";
		}
		return (char)header[0] switch {
			'<' => " (it is an HTML or XML page, such as a sign-in page)",
			'{' or '[' => " (it is JSON, such as an error answer)",
			_ => string.Empty
		};
	}

	private void Publish(string partialPath, string filePath) {
		try {
			_fileSystem.File.Move(partialPath, filePath, overwrite: false);
		}
		catch (IOException) when (_fileSystem.File.Exists(filePath) || _fileSystem.Directory.Exists(filePath)) {
			throw DestinationExists();
		}
	}

	private static PackageZipDownloadException DestinationExists() =>
		new(PackageZipDownloadErrorCodes.DestinationExists,
			"A file or folder already has this name in destination-folder; choose a new file-name.");
}
