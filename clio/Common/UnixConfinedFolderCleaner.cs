using System;
using Flags = Clio.Common.UnixConfinedFileAccess.Flags;
using Interop = Clio.Common.UnixConfinedFileAccess.Interop;
using DirectoryDescriptor = Clio.Common.UnixConfinedFileAccess.DirectoryDescriptor;

namespace Clio.Common;

/// <summary>
/// Unix implementation of <see cref="IConfinedFolderCleaner"/>: descends with <c>openat</c> and
/// <c>O_NOFOLLOW</c>, then deletes with <c>unlinkat</c>, which never follows a link at the name it is given.
/// </summary>
internal sealed class UnixConfinedFolderCleaner : IConfinedFolderCleaner {

	/// <inheritdoc/>
	public void EmptyAndRemove(string root, string folder, Func<string, bool> isOwnFile) {
		string[] components = ConfinedFolderCleaner.ComponentsBelow(root, folder);
		using DirectoryDescriptor parent = OpenParent(root, components);
		string name = components[^1];
		using (DirectoryDescriptor target = OpenChild(parent, name)) {
			foreach (string file in ConfinedFolderCleaner.OwnFileNames(folder, isOwnFile)) {
				Unlink(target, file, 0);
			}
		}
		// No Unix call removes a folder through its own descriptor, and comparing identities first would leave a gap
		// before the removal. The call takes an empty folder only and refuses a link, so no content can be lost.
		Unlink(parent, name, Interop.RemoveDirectory);
	}

	private static void Unlink(DirectoryDescriptor parent, string name, int flags) {
		if (Interop.UnlinkAtNative(parent.Value, name, flags) != 0) {
			throw UnixConfinedFileAccess.LastError(name, "delete");
		}
	}

	private static DirectoryDescriptor OpenParent(string root, string[] components) {
		int rootFd = Interop.Open(root, Flags.ReadOnly | Flags.Directory | Flags.CloseOnExec);
		if (rootFd < 0) {
			throw UnixConfinedFileAccess.LastError(root, "open");
		}
		DirectoryDescriptor current = new(rootFd);
		foreach (string component in components[..^1]) {
			// Disposed whether the child opens or not; only the last descriptor is handed out.
			using DirectoryDescriptor above = current;
			current = OpenChild(above, component);
		}
		return current;
	}

	private static DirectoryDescriptor OpenChild(DirectoryDescriptor parent, string name) {
		int fd = UnixConfinedFileAccess.OpenComponent(parent.Value, name);
		return fd < 0 ? throw UnixConfinedFileAccess.LastError(name, "open") : new DirectoryDescriptor(fd);
	}
}
