using System;
using Ms = System.IO.Abstractions;

namespace Clio.Common;

/// <summary>
/// Tells a path on this machine from one that leads to a server or a device. Opening a path on a server sends the
/// credentials of this account to it, so ask before the file system is asked anything about a path from a caller.
/// </summary>
internal static class LocalPaths {

	/// <summary>
	/// Whether Windows reads the path as a network or a raw path: any two leading separators ("\/server", "/\server") or
	/// the prefix "\??\". Ask before <see cref="Ms.IPath.GetFullPath(string)"/>: it opens a path that has a "~" to expand
	/// short names, so normalizing a network path already contacts its server.
	/// </summary>
	/// <param name="path">The path as the caller gave it.</param>
	internal static bool IsNetworkOrDevicePath(string path) {
		string start = path.TrimStart().Replace('/', '\\');
		return start.StartsWith(@"\\", StringComparison.Ordinal) || start.StartsWith(@"\??\", StringComparison.Ordinal);
	}

	/// <summary>Whether a normalized full path is on a drive or under the root folder of Unix.</summary>
	/// <param name="fullPath">A result of <see cref="Ms.IPath.GetFullPath(string)"/>.</param>
	/// <param name="path">Path rules of the file system.</param>
	internal static bool HasLocalRoot(string fullPath, Ms.IPath path) {
		string root = path.GetPathRoot(fullPath) ?? string.Empty;
		return root == "/" || (root.Length == 3 && char.IsAsciiLetter(root[0]) && root[1] == ':');
	}
}
