using System;
using System.IO;
using System.Linq;
using Clio.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>
/// Real-disk coverage for <see cref="ConfinedFolderCleaner"/>: its guarantee rests on folder handles and on
/// per-platform flag values, and a wrong value deletes through a link without any error.
/// </summary>
/// <remarks>
/// Folder links are junctions on Windows, which any account may create, and symbolic links elsewhere. The name filter
/// runs after the folder was opened and before its file is deleted, so the swap cases use it to swap a folder there.
/// </remarks>
[TestFixture]
[Category("Integration")]
[Property("Module", "Common")]
public sealed class ConfinedFolderCleanerTests {

	private const string OwnFile = "body.js";
	private const string OutsideContent = "outside the root";

	private readonly IConfinedFolderCleaner _cleaner = new ConfinedFolderCleaner();
	private string _sandbox;
	private string _root;
	private string _outside;

	[SetUp]
	public void SetUp() {
		_sandbox = Path.Combine(Path.GetTempPath(), "cfc-" + Guid.NewGuid().ToString("N")[..8]);
		_root = Path.Combine(_sandbox, "ws");
		_outside = Path.Combine(_sandbox, "outside");
		Directory.CreateDirectory(_root);
		Directory.CreateDirectory(_outside);
	}

	[TearDown]
	public void TearDown() {
		try {
			// Links first, so the recursive delete below never meets one.
			foreach (string link in Directory.EnumerateDirectories(_sandbox, "*", new EnumerationOptions {
				RecurseSubdirectories = true, AttributesToSkip = 0
			}).Where(path => new DirectoryInfo(path).LinkTarget is not null).ToList()) {
				Directory.Delete(link, recursive: false);
			}
			Directory.Delete(_sandbox, recursive: true);
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			// Best-effort cleanup; a leftover temp folder must never fail a test.
		}
	}

	[Test]
	[Description("A folder that holds only accepted files is emptied and removed, and the folder above it stays.")]
	public void EmptyAndRemove_ShouldRemoveTheFolder_WhenItHoldsOnlyOwnFiles() {
		// Arrange
		string folder = CreateLeftover(_root);
		File.WriteAllText(Path.Combine(folder, "meta.json"), "{}");

		// Act
		_cleaner.EmptyAndRemove(_root, folder, _ => true);

		// Assert
		Directory.Exists(folder).Should().BeFalse(because: "every file in it was accepted");
		Directory.Exists(Path.GetDirectoryName(folder)).Should().BeTrue(because: "only the named folder is removed");
	}

	[Test]
	[Description("A file the filter rejects and a subfolder stay, so the folder stays too and the caller is told.")]
	public void EmptyAndRemove_ShouldKeepForeignEntries_AndReportTheFolderIsNotEmpty() {
		// Arrange
		string folder = CreateLeftover(_root);
		File.WriteAllText(Path.Combine(folder, "notes.txt"), "kept");
		Directory.CreateDirectory(Path.Combine(folder, "sub"));
		File.WriteAllText(Path.Combine(folder, "sub", OwnFile), "kept");

		// Act
		Action act = () => _cleaner.EmptyAndRemove(_root, folder, IsOwnFile);

		// Assert
		act.Should().Throw<IOException>(because: "a folder that still holds entries cannot be removed");
		File.Exists(Path.Combine(folder, OwnFile)).Should().BeFalse(because: "the accepted file is deleted");
		File.Exists(Path.Combine(folder, "notes.txt")).Should().BeTrue(because: "the filter rejected it");
		File.Exists(Path.Combine(folder, "sub", OwnFile)).Should().BeTrue(because: "a subfolder is never entered");
	}

	[Test]
	[Description("A file that another process holds open with full sharing does not keep its folder in place.")]
	public void EmptyAndRemove_ShouldRemoveTheFolder_WhenAFileInItIsOpenElsewhere() {
		// Arrange
		string folder = CreateLeftover(_root);
		using FileStream reader = new(Path.Combine(folder, OwnFile), FileMode.Open, FileAccess.Read,
			FileShare.ReadWrite | FileShare.Delete);

		// Act
		_cleaner.EmptyAndRemove(_root, folder, IsOwnFile);

		// Assert
		Directory.Exists(folder).Should().BeFalse(because: "a virus scanner or an indexer reading a file must not leave residue");
	}

	[Test]
	[Description("The root may itself be a link: it is where the caller pointed.")]
	public void EmptyAndRemove_ShouldWork_WhenTheRootIsReachedThroughALink() {
		// Arrange
		string folder = CreateLeftover(_root);
		string linkedRoot = Path.Combine(_sandbox, "ws-link");
		DirectoryLink.Create(linkedRoot, _root);

		// Act
		_cleaner.EmptyAndRemove(linkedRoot, Path.Combine(linkedRoot, Path.GetRelativePath(_root, folder)), IsOwnFile);

		// Assert
		Directory.Exists(folder).Should().BeFalse(because: "only links below the root are refused");
	}

	[TestCase("pages")]
	[TestCase("pages/staging")]
	[TestCase("pages/staging/leftover")]
	[Description("A link at any level below the root is refused and nothing behind it is deleted.")]
	public void EmptyAndRemove_ShouldRefuse_WhenAFolderBelowTheRootIsALink(string relativeLink) {
		// Arrange
		string outsideFolder = CreateLeftover(_outside);
		string link = Path.Combine(_root, relativeLink.Replace('/', Path.DirectorySeparatorChar));
		Directory.CreateDirectory(Path.GetDirectoryName(link)!);
		DirectoryLink.Create(link, Path.Combine(_outside, relativeLink.Replace('/', Path.DirectorySeparatorChar)));

		// Act
		Action act = () => _cleaner.EmptyAndRemove(_root, LeftoverUnder(_root), IsOwnFile);

		// Assert
		act.Should().Throw<IOException>(because: "a folder below the root is a link");
		File.ReadAllText(Path.Combine(outsideFolder, OwnFile)).Should().Be(OutsideContent,
			because: "nothing may be deleted through the link");
	}

	[TestCase("pages")]
	[TestCase("pages/staging")]
	[TestCase("pages/staging/leftover")]
	[Description("A folder swapped for a link after it was opened and before its file is deleted: the file behind the link stays. Windows refuses to rename a folder while a handle below it is open, even one that shares delete access, so there only the last folder can be swapped.")]
	public void EmptyAndRemove_ShouldDeleteNothingOutside_WhenAFolderIsSwappedBeforeTheFileDelete(string relativeSwapped) {
		// Arrange
		string outsideFolder = CreateLeftover(_outside);
		string folder = CreateLeftover(_root);
		string swapped = Path.Combine(_root, relativeSwapped.Replace('/', Path.DirectorySeparatorChar));
		string target = Path.Combine(_outside, relativeSwapped.Replace('/', Path.DirectorySeparatorChar));
		string moved = Path.Combine(_sandbox, "moved");
		bool canSwap = !OperatingSystem.IsWindows() || swapped == folder;
		bool didSwap = false;
		Exception renameRefused = null;

		// Act
		Action act = () => _cleaner.EmptyAndRemove(_root, folder, name => {
			try {
				Directory.Move(swapped, moved);
				DirectoryLink.Create(swapped, target);
				didSwap = true;
			} catch (IOException exception) {
				renameRefused = exception;
			}
			return IsOwnFile(name);
		});

		// Assert
		if (canSwap) {
			// A swapped ancestor leaves the open parent folder intact, so the removal still succeeds there.
			Exception thrown = Record(act);
			didSwap.Should().BeTrue(because: $"the swap has to happen between the open and the delete: {renameRefused}");
			(thrown is not null).Should().Be(swapped == folder && !OperatingSystem.IsWindows(),
				because: $"only Unix removes the folder by its name, and only a link at that name stops it: {thrown}");
			Directory.Exists(moved).Should().Be(!OperatingSystem.IsWindows(),
				because: "Windows removes the opened folder itself, wherever it was moved; Unix only empties it");
			if (Directory.Exists(moved)) {
				Directory.EnumerateFiles(moved, OwnFile, SearchOption.AllDirectories).Should().BeEmpty(
					because: "clio deletes its own file in the folder it opened, wherever that folder was moved");
			}
		} else {
			act.Should().NotThrow(because: "the folder stayed where it was");
			renameRefused.Should().NotBeNull(because: "the open handles below the folder block its rename");
			Directory.Exists(folder).Should().BeFalse(because: "the cleanup goes on as usual");
		}
		File.ReadAllText(Path.Combine(outsideFolder, OwnFile)).Should().Be(OutsideContent,
			because: "the delete must reach the folder that was opened, not the one the link points at");
	}

	[Test]
	[Description("The folder swapped for a link to an empty folder before the folder itself is removed: the empty folder behind the link stays.")]
	public void EmptyAndRemove_ShouldKeepTheEmptyFolderOutside_WhenTheFolderIsSwappedBeforeItsOwnRemoval() {
		// Arrange
		string folder = CreateLeftover(_root);
		string emptyOutside = Path.Combine(_outside, "empty");
		Directory.CreateDirectory(emptyOutside);

		// Act
		Record(() => _cleaner.EmptyAndRemove(_root, folder, name => {
			Directory.Move(folder, Path.Combine(_sandbox, "moved"));
			DirectoryLink.Create(folder, emptyOutside);
			return IsOwnFile(name);
		}));

		// Assert
		new DirectoryInfo(folder).LinkTarget.Should().NotBeNull(because: "the link that took the name is not clio's");
		Directory.Exists(emptyOutside).Should().BeTrue(because: "an empty folder behind the link is not clio's");
	}

	[Test]
	[Description("The folder replaced by another folder that holds a file before the folder itself is removed: the replacement stays.")]
	public void EmptyAndRemove_ShouldKeepTheReplacement_WhenAnotherFolderWithAFileTakesTheName() {
		// Arrange
		string folder = CreateLeftover(_root);
		string replacementFile = Path.Combine(folder, OwnFile);

		// Act
		Record(() => _cleaner.EmptyAndRemove(_root, folder, name => {
			Directory.Move(folder, Path.Combine(_sandbox, "moved"));
			Directory.CreateDirectory(folder);
			File.WriteAllText(replacementFile, "replacement");
			return IsOwnFile(name);
		}));

		// Assert
		File.ReadAllText(replacementFile).Should().Be("replacement",
			because: "the delete reaches only the folder that was opened, even when a file has the same name");
	}

	[Test]
	[Platform("Win")]
	[Description("The folder replaced by an empty folder before the folder itself is removed: Windows removes the opened folder through its handle and the replacement stays. Unix removes a folder only by name, so there an empty replacement goes.")]
	public void EmptyAndRemove_ShouldRemoveTheOpenedFolder_WhenAnEmptyFolderTakesItsName() {
		// Arrange
		string folder = CreateLeftover(_root);
		string moved = Path.Combine(_sandbox, "moved");

		// Act
		_cleaner.EmptyAndRemove(_root, folder, name => {
			Directory.Move(folder, moved);
			Directory.CreateDirectory(folder);
			return IsOwnFile(name);
		});

		// Assert
		Directory.Exists(folder).Should().BeTrue(because: "clio never opened the folder that took the name");
		Directory.Exists(moved).Should().BeFalse(because: "the folder clio opened and emptied is the one to remove");
	}

	[Test]
	[Platform(Exclude = "Win")]
	[Description("Linux and macOS remove a folder only by name: an empty folder that takes the name after the files are deleted is removed in place of the opened one, which stays empty. This is the documented limit of the Unix cleaner.")]
	public void EmptyAndRemove_ShouldRemoveTheEmptyReplacementByName_WhenAnEmptyFolderTakesItsNameOnUnix() {
		// Arrange
		string folder = CreateLeftover(_root);
		string moved = Path.Combine(_sandbox, "moved");

		// Act
		_cleaner.EmptyAndRemove(_root, folder, name => {
			Directory.Move(folder, moved);
			Directory.CreateDirectory(folder);
			return IsOwnFile(name);
		});

		// Assert
		Directory.Exists(folder).Should().BeFalse(because: "unlinkat removes whatever empty folder holds the name");
		Directory.Exists(moved).Should().BeTrue(because: "the opened folder cannot be removed through its descriptor");
		File.Exists(Path.Combine(moved, OwnFile)).Should().BeFalse(
			because: "its own files are still deleted through the descriptor opened before the swap");
	}

	[Test]
	[Platform("Win")]
	[Description("A process that works in the folder blocks its removal, but the files in it are still deleted.")]
	public void EmptyAndRemove_ShouldStillDeleteTheFiles_WhenTheFolderIsHeldOpenWithoutDeleteSharing() {
		// Arrange
		string folder = CreateLeftover(_root);
		using System.Diagnostics.Process holder = System.Diagnostics.Process.Start(
			new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c echo ready& pause") {
				WorkingDirectory = folder, RedirectStandardInput = true, RedirectStandardOutput = true,
				UseShellExecute = false
			});
		holder!.StandardOutput.ReadLine();

		try {
			// Act
			Action act = () => _cleaner.EmptyAndRemove(_root, folder, IsOwnFile);

			// Assert
			act.Should().Throw<IOException>(because: "the working directory of a process cannot be removed");
			File.Exists(Path.Combine(folder, OwnFile)).Should().BeFalse(because: "only the folder itself is held");
		} finally {
			holder.StandardInput.Close();
			holder.WaitForExit();
		}
	}

	[Test]
	[Platform("Win")]
	[Description("On Windows an emptied folder can be turned into a junction in place, without a rename: a delete relative to the handle opened before must not follow it.")]
	public void EmptyAndRemove_ShouldDeleteNothingOutside_WhenTheOpenFolderBecomesAJunctionInPlace() {
		// Arrange
		string outsideFolder = CreateLeftover(_outside);
		string folder = CreateLeftover(_root);

		// Act
		Action act = () => _cleaner.EmptyAndRemove(_root, folder, name => {
			File.Delete(Path.Combine(folder, name));
			JunctionInPlace.Set(folder, outsideFolder);
			return IsOwnFile(name);
		});

		// Assert
		act.Should().Throw<IOException>(because: "the folder no longer holds the file and is a link itself");
		File.ReadAllText(Path.Combine(outsideFolder, OwnFile)).Should().Be(OutsideContent,
			because: "the junction set on the open folder must not redirect the delete");
	}

	[Test]
	[Platform("Win")]
	[Description("A root on a network share is refused: the server resolves every name by path again, so there a folder handle protects nothing.")]
	public void EmptyAndRemove_ShouldRefuseAndDeleteNothing_WhenTheRootIsOnANetworkShare() {
		// Arrange
		string outsideFolder = CreateLeftover(_outside);
		string folder = CreateLeftover(_root);
		string sharedRoot = @"\\localhost\" + _root.Replace(':', '$');
		if (!Directory.Exists(sharedRoot)) {
			// The GitHub-hosted Windows runners reach the share, so a skip there would hide the only test of the refusal.
			const string unreachable = "This account cannot reach the administrative share of the local disk.";
			if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") {
				Assert.Fail(unreachable);
			}
			Assert.Ignore(unreachable);
		}

		// Act
		Action act = () => _cleaner.EmptyAndRemove(
			sharedRoot, Path.Combine(sharedRoot, Path.GetRelativePath(_root, folder)), name => {
				Directory.Move(folder, Path.Combine(_sandbox, "moved"));
				DirectoryLink.Create(folder, outsideFolder);
				return IsOwnFile(name);
			});

		// Assert
		act.Should().Throw<IOException>().WithMessage("*is not on a local disk*",
			because: "a delete on a share cannot be tied to the folder that was opened, so the root itself is refused");
		File.ReadAllText(Path.Combine(outsideFolder, OwnFile)).Should().Be(OutsideContent,
			because: "nothing may be deleted through the link");
		File.Exists(Path.Combine(folder, OwnFile)).Should().BeTrue(because: "the leftover stays where it is");
		Directory.Exists(Path.Combine(_sandbox, "moved")).Should().BeFalse(
			because: "the root is refused before any folder below it is looked at");
	}

	[Test]
	[Description("An output folder whose path is longer than the classic Windows limit is cleaned like any other.")]
	public void EmptyAndRemove_ShouldRemoveTheFolder_WhenTheRootPathIsLong() {
		// Arrange
		string root = Path.Combine(_root, new string('a', 120), new string('b', 120));
		string folder = CreateLeftover(root);

		// Act
		_cleaner.EmptyAndRemove(root, folder, IsOwnFile);

		// Assert
		Directory.Exists(folder).Should().BeFalse(because: "the length of the path must not leave residue behind");
	}

	[TestCase("")]
	[TestCase("..")]
	[TestCase("../outside")]
	[Description("The root itself and a folder outside it are refused.")]
	public void EmptyAndRemove_ShouldRefuse_WhenTheFolderIsNotBelowTheRoot(string relative) {
		// Arrange
		string outsideFile = Path.Combine(_outside, OwnFile);
		File.WriteAllText(outsideFile, OutsideContent);

		// Act
		Action act = () => _cleaner.EmptyAndRemove(_root, Path.Combine(_root, relative), IsOwnFile);

		// Assert
		act.Should().Throw<IOException>(because: "only a folder below the root may be removed");
		File.Exists(outsideFile).Should().BeTrue(because: "nothing outside the root may be deleted");
		Directory.Exists(_root).Should().BeTrue(because: "the root is never removed");
	}

	private static bool IsOwnFile(string name) => name is OwnFile or "meta.json";

	private static Exception Record(Action act) {
		try {
			act();
			return null;
		} catch (IOException exception) {
			return exception;
		}
	}

	private static string LeftoverUnder(string parent) => Path.Combine(parent, "pages", "staging", "leftover");

	private static string CreateLeftover(string parent) {
		string folder = LeftoverUnder(parent);
		Directory.CreateDirectory(folder);
		File.WriteAllText(Path.Combine(folder, OwnFile), OutsideContent);
		return folder;
	}
}
