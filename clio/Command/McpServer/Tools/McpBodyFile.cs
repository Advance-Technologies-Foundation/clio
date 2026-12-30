#nullable enable
using System;
using System.IO;
using System.IO.Abstractions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Reads the file that the <c>body-file</c> argument of an MCP call names. The file is on the machine that runs clio, so
/// only a client on that machine may name one, and only a local file of a bounded size that is not itself a link.
/// </summary>
internal static class McpBodyFile {

	/// <summary>Largest file that is read, in bytes.</summary>
	internal const int MaxBytes = 4 * 1024 * 1024;

	/// <summary>Refusal of a call that came over HTTP.</summary>
	internal const string HttpMessage = "body-file is supported only by the local stdio MCP transport.";

	/// <summary>Refusal of a relative or network path.</summary>
	internal const string NonLocalMessage = "body-file must be an absolute local path.";

	/// <summary>Refusal of a file that does not exist.</summary>
	internal const string MissingMessage = "body-file was not found.";

	/// <summary>Refusal of a file without text.</summary>
	internal const string EmptyMessage = "body-file is empty.";

	/// <summary>Refusal of a folder, a device, a link or a file that cannot be opened.</summary>
	internal const string UnreadableMessage = "body-file could not be read.";

	private static readonly string SizeMessage = $"body-file exceeds the {MaxBytes}-byte limit.";

	/// <summary>Reads the file once, or says why it is refused.</summary>
	/// <param name="bodyFile">The path the caller gave.</param>
	/// <param name="fileSystem">File system the file is on.</param>
	/// <param name="httpContextAccessor">Accessor of the HTTP request, absent on the stdio transport.</param>
	/// <param name="cancellationToken">Cancels the read.</param>
	/// <returns>The text and <see langword="null"/>, or an empty text and the reason of the refusal.</returns>
	internal static async Task<(string Body, string? Problem)> ReadAsync(string bodyFile, IFileSystem fileSystem,
		IHttpContextAccessor? httpContextAccessor, CancellationToken cancellationToken) {
		if (httpContextAccessor?.HttpContext is not null) {
			return (string.Empty, HttpMessage);
		}
		try {
			if (!IsAbsoluteLocalPath(bodyFile, fileSystem.Path)) {
				return (string.Empty, NonLocalMessage);
			}
			string path = fileSystem.Path.GetFullPath(bodyFile);
			if ((fileSystem.File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device)) != 0) {
				return (string.Empty, UnreadableMessage);
			}
			// This preflight is only a fast guard against directories and special zero-length files
			// such as Unix FIFOs, whose synchronous open can block. The opened handle below remains
			// authoritative for the size bound because the path may change between these operations.
			IFileInfo file = fileSystem.FileInfo.New(path);
			if (file.LinkTarget is not null) {
				return (string.Empty, UnreadableMessage);
			}
			if (!file.Exists) {
				return (string.Empty, MissingMessage);
			}
			if (FindSizeProblem(file.Length) is { } preflightProblem) {
				return (string.Empty, preflightProblem);
			}
			await using FileSystemStream stream = fileSystem.File.Open(
				path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			long length = stream.Length;
			if (FindSizeProblem(length) is { } sizeProblem) {
				return (string.Empty, sizeProblem);
			}
			byte[] bytes = new byte[checked((int)length)];
			await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
			using var memory = new MemoryStream(bytes, writable: false);
			using var reader = new StreamReader(memory, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
			string body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
			return string.IsNullOrWhiteSpace(body) ? (string.Empty, EmptyMessage) : (body, null);
		} catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) {
			return (string.Empty, MissingMessage);
		} catch (Exception exception) when (exception is IOException
				or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
			return (string.Empty, UnreadableMessage);
		}
	}

	private static string? FindSizeProblem(long length) => length switch {
		0 => EmptyMessage,
		> MaxBytes => SizeMessage,
		_ => null
	};

	private static bool IsAbsoluteLocalPath(string bodyFile, IPath path) =>
		path.IsPathFullyQualified(bodyFile) && !IsNetworkOrDevicePath(bodyFile)
			&& HasLocalRoot(path.GetFullPath(bodyFile), path);

	/// <summary>
	/// Whether Windows reads the path as a network or a raw path: any two leading separators ("\/server", "/\server") or
	/// the prefix "\??\". Ask before <see cref="IPath.GetFullPath(string)"/>: it opens a path that has a "~" to expand
	/// short names, so normalizing a network path already contacts its server.
	/// </summary>
	/// <param name="path">The path as the caller gave it.</param>
	internal static bool IsNetworkOrDevicePath(string path) {
		string start = path.TrimStart().Replace('/', '\\');
		return start.StartsWith(@"\\", StringComparison.Ordinal) || start.StartsWith(@"\??\", StringComparison.Ordinal);
	}

	/// <summary>Whether a normalized full path is on a drive or under the root folder of Unix.</summary>
	/// <param name="fullPath">A result of <see cref="IPath.GetFullPath(string)"/>.</param>
	/// <param name="path">Path rules of the file system.</param>
	internal static bool HasLocalRoot(string fullPath, IPath path) {
		string root = path.GetPathRoot(fullPath) ?? string.Empty;
		return root == "/" || (root.Length == 3 && char.IsAsciiLetter(root[0]) && root[1] == ':');
	}
}
