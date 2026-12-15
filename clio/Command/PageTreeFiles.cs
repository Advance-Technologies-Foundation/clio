using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Clio.Common;
using IFileSystem = System.IO.Abstractions.IFileSystem;
using IFileInfo = System.IO.Abstractions.IFileInfo;

namespace Clio.Command;

/// <summary>
/// The file rules every page operation follows inside <c>&lt;output-directory&gt;/.clio-pages</c>: no path below
/// the output directory may be a link, a file clio reads there must be a regular file, and a file clio writes there
/// is created exclusively under a temporary name and then renamed into place.
/// </summary>
/// <remarks>
/// <para>
/// get-page, update-page and sync-pages build every path as a string and hand it to file APIs that follow symbolic
/// links, junctions and other reparse points. A link at <c>.clio-pages</c>, <c>.staging</c>, <c>.locks</c>, a schema
/// folder or one of its files therefore sent the writes, the publish rename and the recursive delete wherever it
/// pointed, outside the output directory. Such a link can arrive with a cloned repository.
/// </para>
/// <para>
/// The output directory itself is not tested, only what lies below it, as in <see cref="FileSystemLinks"/>: it is
/// either named by the caller or the physical current directory, and a workspace that is itself a junction onto
/// another drive is an ordinary layout. Writing into it writes where the caller pointed.
/// </para>
/// <para>
/// The check is made right before each step, under the schema's interprocess gate where the step has one, and every
/// create, rename and delete walks its path again right before it runs. The gate holds back other clio processes
/// only: an agent's shell never takes it, and it is often sandboxed to the workspace while clio is not, so it is the
/// one party that may swap a folder for a link mid-call. Nothing is deleted recursively, because a recursive delete
/// walks a tree the agent controls by path string for as long as the agent makes it: clio deletes only the files it
/// names, one by one, then the folder if that left it empty. A folder whose contents are the agent's is renamed only
/// within the folder it is in (the previous page tree is retired as <c>.clio-pages/.old-{schema}-{hex}</c>), because a
/// rename within one folder cannot leave it, while a rename into another folder follows a link swapped in on that
/// path. What stays open is the instant between a walk and the single call after it: a create there makes one folder
/// or one exclusively created file under a name clio chose, the publish rename brings clio's staging folder in, and a
/// delete removes one file named like a page file or one empty folder.
/// </para>
/// <para>
/// <see cref="RefuseNonRegularFile"/> and the read after it are also check-then-open: a FIFO swapped in between them
/// blocks that read while the schema gate is held, so other clio calls on the same page wait out the gate's timeout.
/// That is a stall of the agent's own work, not a read or a write anywhere else; .NET has no non-blocking open.
/// </para>
/// </remarks>
internal static class PageTreeFiles {

	internal const string ClioPagesDirectoryName = ".clio-pages";
	internal const string StagingDirectoryName = ".staging";
	internal const string LocksDirectoryName = ".locks";
	internal const string GitIgnoreFileName = ".gitignore";

	/// <summary>
	/// The page files of one schema, as get-page, update-page and sync-pages lay them out.
	/// </summary>
	private static readonly string[] SchemaFileNames = ["body.js", "bundle.json", "meta.json"];

	/// <summary>
	/// Refuses when any path of <paramref name="schemaName"/>'s page tree below <paramref name="anchor"/> is a link:
	/// <c>.clio-pages</c>, its <c>.gitignore</c>, <c>.locks</c> and the schema's lock file, <c>.staging</c> and the
	/// schema's staging folder, the schema folder and its three files.
	/// </summary>
	/// <param name="fileSystem">The file system.</param>
	/// <param name="anchor">The output directory the <c>.clio-pages</c> tree lives in.</param>
	/// <param name="schemaName">The page schema name, already validated as a plain name.</param>
	/// <exception cref="IOException">A path of the tree is a link.</exception>
	internal static void RefuseLinks(IFileSystem fileSystem, string anchor, string schemaName) =>
		RefuseLinks(fileSystem, anchor, TreePaths(fileSystem, anchor, schemaName));

	/// <summary>
	/// Same as <see cref="RefuseLinks(IFileSystem, string, string)"/>, but answers <see langword="false"/> with the
	/// reason instead of throwing, for a link and for a path that could not be inspected alike.
	/// </summary>
	internal static bool TryRefuseLinks(IFileSystem fileSystem, string anchor, string schemaName, out string reason) {
		try {
			RefuseLinks(fileSystem, anchor, schemaName);
			reason = null;
			return true;
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
			or ArgumentException or NotSupportedException) {
			reason = exception.Message;
			return false;
		}
	}

	/// <summary>
	/// Refuses when any of <paramref name="paths"/>, or any folder between it and <paramref name="anchor"/>, is a
	/// link, and when a path is not under <paramref name="anchor"/> at all.
	/// </summary>
	/// <exception cref="IOException">A path is a link, or is not under <paramref name="anchor"/>.</exception>
	internal static void RefuseLinks(IFileSystem fileSystem, string anchor, IEnumerable<string> paths) {
		string root = fileSystem.Path.GetFullPath(anchor);
		string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
			+ Path.DirectorySeparatorChar;
		foreach (string path in paths) {
			string full = fileSystem.Path.GetFullPath(path);
			if (!FileSystemLinks.PathsEqual(full, root)
					&& !full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) {
				throw new IOException($"'{full}' is not under the output directory '{root}'.");
			}
			string link = FileSystemLinks.FindLinkWithin(fileSystem, anchor, path, throwWhenUnreadable: true);
			if (link is not null) {
				// The path relative to the output directory comes first: an MCP reply redacts absolute paths, and the
				// user still has to learn which link to remove.
				string relative = fileSystem.Path.GetRelativePath(fileSystem.Path.GetFullPath(anchor), link);
				throw new IOException(
					$"'{relative}' in the output directory ('{link}') is a symbolic link, junction or other reparse "
					+ "point. clio does not read or write page "
					+ "files through a link, because they would land wherever it points. Remove the link, or choose an "
					+ "output directory without one.");
			}
		}
	}

	/// <summary>
	/// The output directory of a <c>meta.json</c> path laid out as
	/// <c>&lt;anchor&gt;/.clio-pages/&lt;schema&gt;/meta.json</c>, with the schema folder name; <see langword="null"/>
	/// when the path is not laid out that way.
	/// </summary>
	internal static (string Anchor, string SchemaName)? TryGetLayout(IFileSystem fileSystem, string metaFilePath) {
		string schemaDir = fileSystem.Path.GetDirectoryName(fileSystem.Path.GetFullPath(metaFilePath));
		string pagesRoot = string.IsNullOrEmpty(schemaDir) ? null : fileSystem.Path.GetDirectoryName(schemaDir);
		string anchor = string.IsNullOrEmpty(pagesRoot) ? null : fileSystem.Path.GetDirectoryName(pagesRoot);
		if (string.IsNullOrEmpty(anchor)
			|| !string.Equals(fileSystem.Path.GetFileName(pagesRoot), ClioPagesDirectoryName, StringComparison.Ordinal)) {
			return null;
		}
		return (anchor, fileSystem.Path.GetFileName(schemaDir));
	}

	/// <summary>
	/// Refuses a link at <paramref name="metaFilePath"/> or at any folder of its page tree. When the path is not
	/// laid out under a <c>.clio-pages</c> folder, only the file and its own folder are tested.
	/// </summary>
	/// <exception cref="IOException">A path is a link.</exception>
	internal static void RefuseLinksAroundMetaFile(IFileSystem fileSystem, string metaFilePath) {
		(string Anchor, string SchemaName)? layout = TryGetLayout(fileSystem, metaFilePath);
		if (layout is { } known) {
			RefuseLinks(fileSystem, known.Anchor, known.SchemaName);
			return;
		}
		// The schema lock sits beside the schema folder as RunGated derives it: <parent>/.locks/<schema>.lock.
		string directory = fileSystem.Path.GetDirectoryName(fileSystem.Path.GetFullPath(metaFilePath));
		string parent = fileSystem.Path.GetDirectoryName(directory);
		string root = (parent is null ? null : fileSystem.Path.GetDirectoryName(parent)) ?? parent ?? directory;
		List<string> paths = [directory, metaFilePath];
		if (parent is not null) {
			paths.Add(fileSystem.Path.Combine(parent, LocksDirectoryName, $"{fileSystem.Path.GetFileName(directory)}.lock"));
		}
		RefuseLinks(fileSystem, root, paths);
	}

	/// <summary>
	/// Refuses to open <paramref name="path"/> unless it is a regular file with content. A directory, a device, a
	/// FIFO and a link are refused before the open: opening a FIFO for reading blocks until something writes to it.
	/// </summary>
	/// <remarks>
	/// A FIFO or a character device reports length 0 and no <see cref="FileAttributes.Device"/> on Unix, so an empty
	/// file is refused with them. An empty <c>meta.json</c> is unreadable anyway; the caller reports it the same way.
	/// </remarks>
	/// <exception cref="IOException">The path is not a regular file with content.</exception>
	internal static void RefuseNonRegularFile(IFileSystem fileSystem, string path) {
		IFileInfo info = fileSystem.FileInfo.New(path);
		bool regular = !fileSystem.Directory.Exists(path)
			&& info.Exists
			&& info.LinkTarget is null
			&& (info.Attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) == 0
			&& info.Length > 0;
		if (!regular) {
			throw new IOException(
				$"'{path}' is not a regular file with content (it is a folder, a device, a FIFO, a link or empty), so "
				+ "clio does not open it.");
		}
	}

	/// <summary>
	/// Writes <paramref name="content"/> to <paramref name="path"/> through a temporary file in the same folder,
	/// created exclusively (<see cref="FileMode.CreateNew"/>, which refuses any existing entry, a link included), and
	/// renames it over <paramref name="path"/>. A rename replaces the entry at the target name and never writes
	/// through it, so a reader sees the whole old file or the whole new one.
	/// </summary>
	/// <param name="fileSystem">The file system.</param>
	/// <param name="path">The file to replace or create.</param>
	/// <param name="content">The text to write, as UTF-8 without a byte-order mark.</param>
	/// <param name="overwrite">Whether an existing file at <paramref name="path"/> is replaced.</param>
	internal static void WriteFileAtomically(IFileSystem fileSystem, string path, string content, bool overwrite = true) {
		string directory = fileSystem.Path.GetDirectoryName(path);
		string temporary = fileSystem.Path.Combine(
			string.IsNullOrEmpty(directory) ? "." : directory,
			$".{fileSystem.Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
		try {
			WriteNewFile(fileSystem, temporary, content);
			fileSystem.File.Move(temporary, path, overwrite);
		} finally {
			if (fileSystem.File.Exists(temporary)) {
				fileSystem.File.Delete(temporary);
			}
		}
	}

	/// <summary>
	/// Creates <paramref name="path"/> exclusively and writes <paramref name="content"/> to it. Fails when any entry,
	/// a link included, already has that name.
	/// </summary>
	internal static void WriteNewFile(IFileSystem fileSystem, string path, string content) {
		// The (mode, access) overload shares nothing with other openers, as FileShare.None would.
		using Stream stream = fileSystem.File.Open(path, FileMode.CreateNew, FileAccess.Write);
		byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content ?? string.Empty);
		stream.Write(bytes, 0, bytes.Length);
	}

	private static IEnumerable<string> TreePaths(IFileSystem fileSystem, string anchor, string schemaName) {
		string root = fileSystem.Path.Combine(anchor, ClioPagesDirectoryName);
		string schemaDir = fileSystem.Path.Combine(root, schemaName);
		yield return fileSystem.Path.Combine(root, GitIgnoreFileName);
		yield return fileSystem.Path.Combine(root, LocksDirectoryName, $"{schemaName}.lock");
		yield return fileSystem.Path.Combine(root, StagingDirectoryName, schemaName);
		foreach (string file in SchemaFileNames) {
			yield return fileSystem.Path.Combine(schemaDir, file);
		}
	}
}
