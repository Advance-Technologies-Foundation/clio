using System;
using System.IO;
using Ms = System.IO.Abstractions;

namespace Clio.Common;

/// <summary>
/// Tells whether a path, or a segment between a confinement root and a path, is a symbolic link, a
/// junction or another reparse point that leads elsewhere. Shared by <see cref="FileSystem"/> and by code
/// that works on <see cref="Ms.IFileSystem"/> directly, so every caller reads a link the same way.
/// </summary>
internal static class FileSystemLinks {

	internal static bool HasLinkWithin(Ms.IFileSystem fileSystem, string confinementRoot, string path) =>
		FindLinkWithin(fileSystem, confinementRoot, path) is not null;

	/// <summary>
	/// The first segment, walking up from <paramref name="path"/> to <paramref name="confinementRoot"/>
	/// (exclusive), that is a link; <see langword="null"/> when there is none or the path is not under the
	/// root. When the walk leaves the root without meeting it, the path itself is answered, so a caller that
	/// refuses on a non-null answer fails closed.
	/// </summary>
	/// <param name="fileSystem">The file system.</param>
	/// <param name="confinementRoot">The root; it is not tested itself.</param>
	/// <param name="path">The path to walk up from.</param>
	/// <param name="throwWhenUnreadable">
	/// When a segment cannot be inspected, rethrow the probe's own error instead of answering that segment as a
	/// link. For a caller that reports the reason: "access denied" read as "is a link" sends the user after a link
	/// that is not there.
	/// </param>
	internal static string FindLinkWithin(Ms.IFileSystem fileSystem, string confinementRoot, string path,
		bool throwWhenUnreadable = false) {
		if (string.IsNullOrWhiteSpace(confinementRoot) || string.IsNullOrWhiteSpace(path)) {
			return null;
		}
		string fullRoot = fileSystem.Path.GetFullPath(confinementRoot);
		string current = fileSystem.Path.GetFullPath(path);
		if (!IsAtOrUnder(current, fullRoot)) {
			//Not under this root, so this root does not confine it - the caller's lexical check owns
			//that case. Walking up anyway would probe every ancestor up to the filesystem root.
			return null;
		}
		while (true) {
			//Root-equality is tested FIRST so the walk terminates at the root instead of probing it.
			//The root is the workspace's own layout: a `packages` folder that is itself a junction onto
			//another drive is an ordinary setup, and link-testing it made the command refuse every
			//conversion in that layout. No caller passes path == confinementRoot, so stopping here
			//opens no hole - every caller passes a segment below the root.
			if (PathsEqual(current, fullRoot)) {
				return null;
			}
			if (throwWhenUnreadable ? IsLinkOrThrow(fileSystem, current) : IsLink(fileSystem, current)) {
				return current;
			}
			string parent = fileSystem.Path.GetDirectoryName(current);
			if (string.IsNullOrEmpty(parent) || PathsEqual(parent, current)) {
				//The walk left the root without meeting it, so nothing here proves the path is confined.
				return path;
			}
			current = parent;
		}
	}

	//Both separators count as one: on Windows Path.GetDirectoryName rewrites '/' to '\', so a root given as
	//"/work" comes back from the walk as "\work" and must still be met.
	internal static bool PathsEqual(string left, string right) =>
		string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

	/// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or below it, either separator counting.</summary>
	internal static bool IsAtOrUnder(string path, string root) {
		string normalizedRoot = Normalize(root);
		string normalizedPath = Normalize(path);
		return string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase)
			|| normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
	}

	private static string Normalize(string path) =>
		path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);

	/// <summary>
	/// Tells whether the path itself is a link. A link whose target is gone still answers true:
	/// a write through it creates the target outside the confined folder.
	/// </summary>
	internal static bool IsLink(Ms.IFileSystem fileSystem, string path) {
		try {
			return IsLinkOrThrow(fileSystem, path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
			or ArgumentException or NotSupportedException or NotImplementedException) {
			//Nothing could be read about this segment, so nothing proves it is a real directory.
			return true;
		}
	}

	/// <summary>
	/// Same answer as <see cref="IsLink"/>, but a path that cannot be inspected throws the probe's own error.
	/// </summary>
	internal static bool IsLinkOrThrow(Ms.IFileSystem fileSystem, string path) {
		Ms.IFileSystemInfo info = fileSystem.Directory.Exists(path)
			? fileSystem.DirectoryInfo.New(path)
			: fileSystem.FileInfo.New(path);
		if (info.LinkTarget is not null) {
			return true;
		}
		//Attributes of a path that does not exist come back as (FileAttributes)(-1), which carries
		//every bit including ReparsePoint, so existence has to be settled before they are read.
		if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) == 0) {
			return false;
		}
		//A reparse point whose target could not be read. On Windows that is a dangling or cyclic link, or
		//an entry no pathname follows: a cloud-files placeholder (OneDrive), a dedup or ProjFS entry. Only
		//a symbolic link or a junction leads elsewhere, so ask the tag; an unreadable tag fails closed.
		return !OperatingSystem.IsWindows()
			|| !WindowsConfinedFileAccess.TryGetReparseTag(path, out uint tag)
			|| tag is WindowsConfinedFileAccess.ReparseTagSymlink or WindowsConfinedFileAccess.ReparseTagMountPoint;
	}
}
