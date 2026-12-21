using System;
using Clio.Common;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Tests.Command;

/// <summary>
/// Path-based stand-in for <see cref="IConfinedFolderCleaner"/>, backed by a mock file system.
/// </summary>
/// <remarks>
/// A mock file system has no folder handles, so the no-follow guarantee is proven on a real disk by
/// <c>ConfinedFolderCleanerTests</c> and <c>PageTreeLinkTests</c>.
/// </remarks>
internal sealed class MockConfinedFolderCleaner(IFileSystem fileSystem) : IConfinedFolderCleaner {

	/// <inheritdoc/>
	public void EmptyAndRemove(string root, string folder, Func<string, bool> isOwnFile) {
		foreach (string file in fileSystem.Directory.GetFiles(folder)) {
			if (isOwnFile(fileSystem.Path.GetFileName(file))) {
				fileSystem.File.Delete(file);
			}
		}
		fileSystem.Directory.Delete(folder, recursive: false);
	}
}
