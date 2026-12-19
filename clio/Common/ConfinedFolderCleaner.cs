using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Clio.Common;

/// <summary>
/// Removes a folder clio filled itself, in a tree another process of the same account may change while clio works.
/// </summary>
/// <remarks>
/// Every folder from the root down is opened without following a link, relative to the handle of the folder above it,
/// and every delete names an entry relative to such a handle. A folder swapped for a symbolic link or a junction
/// before it is opened is refused; swapped afterwards, the delete still reaches the folder that was opened. That is
/// the folder clio filled, even if it was moved away meanwhile, and never the one a link points at.
/// <para>
/// One step is weaker on Linux and macOS: they can remove a folder only by its name in the folder above. An empty
/// folder that took the name after the folder was opened is removed instead of the emptied one. A folder that holds
/// files stays, and so does a link.
/// </para>
/// <para>
/// Unlike <see cref="IConfinedFileAccess"/>, the root itself may be, or be reached through, a link: it is where the
/// caller pointed. Only what lies below it is checked.
/// </para>
/// </remarks>
public interface IConfinedFolderCleaner {

	/// <summary>
	/// Deletes the files directly in <paramref name="folder"/> whose name <paramref name="isOwnFile"/> accepts, then
	/// the folder if that left it empty. Never recursive.
	/// </summary>
	/// <param name="root">Folder the links are checked below.</param>
	/// <param name="folder">Folder to empty and remove; it must lie below <paramref name="root"/>.</param>
	/// <param name="isOwnFile">Tells from a file name whether the file may be deleted.</param>
	/// <exception cref="IOException">
	/// A folder below the root is a link, <paramref name="folder"/> is not below the root, the folder still holds other
	/// entries, the root is on a network share (Windows), or the file system refuses the operation. Files deleted
	/// before the failure stay deleted.
	/// </exception>
	void EmptyAndRemove(string root, string folder, Func<string, bool> isOwnFile);
}

/// <inheritdoc cref="IConfinedFolderCleaner"/>
/// <remarks>Dispatches to the platform implementation; the two differ in mechanism and in the one step described there.</remarks>
public sealed class ConfinedFolderCleaner : IConfinedFolderCleaner {

	private readonly IConfinedFolderCleaner _platform = CreatePlatformCleaner();

	private static IConfinedFolderCleaner CreatePlatformCleaner() =>
		OperatingSystem.IsWindows() ? new WindowsConfinedFolderCleaner() : new UnixConfinedFolderCleaner();

	/// <inheritdoc/>
	public void EmptyAndRemove(string root, string folder, Func<string, bool> isOwnFile) =>
		_platform.EmptyAndRemove(root, folder, isOwnFile);

	/// <summary>The folder names that lead from <paramref name="root"/> down to <paramref name="folder"/>.</summary>
	/// <param name="root">Folder to start from.</param>
	/// <param name="folder">Folder to reach.</param>
	/// <exception cref="IOException"><paramref name="folder"/> is not below <paramref name="root"/>.</exception>
	internal static string[] ComponentsBelow(string root, string folder) {
		string relative = Path.GetRelativePath(root, folder);
		string[] components = relative.Split(
			[Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
		if (Path.IsPathRooted(relative) || components.Length == 0 || components[0] is "." or "..") {
			throw new IOException($"'{folder}' is not below '{root}'.");
		}
		return components;
	}

	/// <summary>
	/// The names of the files in <paramref name="folder"/> that <paramref name="isOwnFile"/> accepts. The listing goes
	/// by path, so a link swapped in can make it name files of another folder; that is harmless, because a name is only
	/// ever deleted relative to the open handle.
	/// </summary>
	/// <param name="folder">Folder to list.</param>
	/// <param name="isOwnFile">Tells from a file name whether the file may be deleted.</param>
	internal static IEnumerable<string> OwnFileNames(string folder, Func<string, bool> isOwnFile) =>
		Directory.GetFiles(folder).Select(file => Path.GetFileName(file)).Where(isOwnFile);
}
