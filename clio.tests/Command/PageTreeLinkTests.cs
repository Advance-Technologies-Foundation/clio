using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using FileSystem = System.IO.Abstractions.FileSystem;
using IDirectory = System.IO.Abstractions.IDirectory;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Tests.Command;

/// <summary>
/// get-page, update-page and sync-pages on a real disk, with a link planted in the <c>.clio-pages</c> tree. Before the
/// fix every path there was opened through APIs that follow links, so a link sent the writes, the publish rename and
/// the recursive delete outside the output directory. Each test plants the link the way a cloned repository would and
/// checks that the call is refused and the folder the link points at is left exactly as it was.
/// </summary>
/// <remarks>
/// Folder links are symbolic links on macOS and Linux and junctions on Windows (a junction needs no privilege, so it is
/// what an unprivileged account can plant). File links are symbolic links everywhere; where the account may not create
/// one, the test is ignored.
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageTreeLinkTests {

	private const string SchemaName = "Usr_FormPage";
	private const string Sentinel = "keep.txt";
	private const string SentinelContent = "outside the output directory";

	private readonly IFileSystem _fileSystem = new FileSystem();
	private string _sandbox;
	private string _anchor;
	private string _outside;

	[SetUp]
	public void SetUp() {
		// Deliberately NOT canonicalized: on macOS the temp folder is reached through /var -> /private/var, a link
		// ABOVE the output directory, and the page tree must still work there.
		_sandbox = Path.Combine(Path.GetTempPath(), "ptl-" + Guid.NewGuid().ToString("N")[..8]);
		_anchor = Path.Combine(_sandbox, "ws");
		_outside = Path.Combine(_sandbox, "outside");
		Directory.CreateDirectory(_anchor);
		Directory.CreateDirectory(_outside);
		File.WriteAllText(Path.Combine(_outside, Sentinel), SentinelContent);
	}

	[TearDown]
	public void TearDown() {
		try {
			// Links first, so the recursive delete below never meets one.
			foreach (string entry in Directory.EnumerateFileSystemEntries(_sandbox, "*", SearchOption.AllDirectories)
				.Where(IsLinkEntry).OrderByDescending(path => path.Length).ToList()) {
				DeleteLinkEntry(entry);
			}
			Directory.Delete(_sandbox, recursive: true);
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			// Best-effort cleanup; a leftover temp folder must never fail a test.
		}
	}

	[TestCase(".clio-pages")]
	[TestCase(".clio-pages/.staging")]
	[TestCase(".clio-pages/.staging/" + SchemaName)]
	[TestCase(".clio-pages/.locks")]
	[TestCase(".clio-pages/" + SchemaName)]
	[Description("get-page refuses a page tree with a folder link at any level and writes, moves or deletes nothing in the folder it points at.")]
	public void WritePageFiles_ShouldRefuseAndLeaveTheTargetAlone_WhenAPageTreeFolderIsALink(string relativeLink) {
		// Arrange
		string link = UnderAnchor(relativeLink);
		Directory.CreateDirectory(Path.GetDirectoryName(link)!);
		CreateDirectoryLink(link, _outside);

		// Act
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		written.Success.Should().BeFalse(because: "a page file written through the link would land outside the output directory");
		written.Error.Should().Contain(link, because: "the error must name the link so the user can remove it")
			.And.Contain("symbolic link, junction", because: "the error must say why the path is refused");
		AssertOutsideUntouched();
	}

	[Test]
	[Description("The root of the link walk is met whichever separator a path uses: on Windows GetDirectoryName rewrites '/' to '\\', and a root given with '/' must still end the walk instead of failing closed.")]
	public void PathChecks_ShouldTreatBothSeparatorsAlike() {
		// Arrange
		string root = $"{Path.AltDirectorySeparatorChar}work";
		string sameRoot = $"{Path.DirectorySeparatorChar}work";
		string below = $"{Path.DirectorySeparatorChar}work{Path.DirectorySeparatorChar}.clio-pages";

		// Act / Assert
		FileSystemLinks.PathsEqual(root, sameRoot).Should().BeTrue();
		FileSystemLinks.IsAtOrUnder(below, root).Should().BeTrue();
		FileSystemLinks.IsAtOrUnder($"{Path.DirectorySeparatorChar}workshop", root).Should().BeFalse(
			because: "a sibling whose name starts with the root's name is not under it");
	}

	[TestCase("body.js")]
	[TestCase("bundle.json")]
	[Description("get-page refuses a page file that is a link and leaves the file it points at unchanged.")]
	public void WritePageFiles_ShouldRefuseAndLeaveTheTargetAlone_WhenAPageFileIsALink(string fileName) {
		// Arrange
		string schemaDir = UnderAnchor($".clio-pages/{SchemaName}");
		Directory.CreateDirectory(schemaDir);
		string link = Path.Combine(schemaDir, fileName);
		CreateFileLinkOrIgnore(link, Path.Combine(_outside, Sentinel));

		// Act
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		written.Success.Should().BeFalse(because: "a page file that is a link is not clio's");
		written.Error.Should().Contain(link, because: "the error must name the link");
		AssertOutsideUntouched();
	}

	[Test]
	[Description("The staging purge deletes only folder names clio gives, and never through a link among the leftovers.")]
	public void WritePageFiles_ShouldPurgeOnlyItsOwnLeftovers_AndNeverThroughALink() {
		// Arrange
		string stagingRoot = UnderAnchor($".clio-pages/.staging/{SchemaName}");
		Directory.CreateDirectory(stagingRoot);
		string ownLeftover = Path.Combine(stagingRoot, "0123abcd");
		string ownRetired = UnderAnchor($".clio-pages/.old-{SchemaName}-89abcdef");
		string olderLayoutRetired = Path.Combine(stagingRoot, "old-76543210");
		string foreign = Path.Combine(stagingRoot, "notes");
		foreach (string folder in new[] { ownLeftover, ownRetired, olderLayoutRetired, foreign }) {
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, "body.js"), "x");
		}
		string linkedLeftover = Path.Combine(stagingRoot, "fedcba98");
		CreateDirectoryLink(linkedLeftover, _outside);

		// Act
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		written.Success.Should().BeTrue(because: "a link among the leftovers is not on any path the writes take: " + written.Error);
		Directory.Exists(ownLeftover).Should().BeFalse(because: "a staging folder of an interrupted run is clio's residue");
		Directory.Exists(ownRetired).Should().BeFalse(because: "a retired generation of an interrupted run is clio's residue");
		Directory.Exists(olderLayoutRetired).Should().BeFalse(
			because: "earlier clio versions retired the previous generation under .staging, and that residue is clio's too");
		Directory.Exists(foreign).Should().BeTrue(because: "a folder clio never names is not clio's to delete");
		IsLinkEntry(linkedLeftover).Should().BeTrue(because: "the link itself is left where it is");
		AssertOutsideUntouched();
	}

	[Test]
	[Description("The staging purge never recurses: in a leftover it deletes only the files clio writes, and a folder it did not make keeps the leftover in place.")]
	public void WritePageFiles_ShouldDeleteOnlyItsOwnFiles_FromAStagingLeftover() {
		// Arrange
		string leftover = UnderAnchor($".clio-pages/.staging/{SchemaName}/deadbeef");
		Directory.CreateDirectory(Path.Combine(leftover, "sub"));
		File.WriteAllText(Path.Combine(leftover, "body.js"), "x");
		File.WriteAllText(Path.Combine(leftover, $".body.js.{new string('a', 32)}.tmp"), "x");
		File.WriteAllText(Path.Combine(leftover, "sub", "f"), "kept");

		// Act
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		written.Success.Should().BeTrue(because: written.Error);
		File.Exists(Path.Combine(leftover, "body.js")).Should().BeFalse(because: "body.js is a file clio writes");
		Directory.GetFiles(leftover).Should().BeEmpty(because: "clio's temp files go too");
		File.ReadAllText(Path.Combine(leftover, "sub", "f")).Should().Be("kept",
			because: "a folder clio did not make is never entered, so a link swapped into it mid-delete reaches nothing");
	}

	[Test]
	[Description("A re-fetch retires the previous page folder without recursing: clio's files go, a folder kept in it stays in the retired folder.")]
	public void WritePageFiles_ShouldKeepAForeignFolder_InTheRetiredTree() {
		// Arrange
		string schemaDir = UnderAnchor($".clio-pages/{SchemaName}");
		Directory.CreateDirectory(Path.Combine(schemaDir, "notes"));
		File.WriteAllText(Path.Combine(schemaDir, "body.js"), "old");
		File.WriteAllText(Path.Combine(schemaDir, "meta.json"), "{}");
		File.WriteAllText(Path.Combine(schemaDir, "notes", "f"), "kept");
		string rootDir = UnderAnchor(".clio-pages");

		// Act
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		written.Success.Should().BeTrue(because: written.Error);
		Directory.Exists(Path.Combine(schemaDir, "notes")).Should().BeFalse(because: "the schema folder is the fresh generation");
		string[] retired = Directory.GetDirectories(rootDir, $".old-{SchemaName}-*");
		retired.Should().ContainSingle(because: "the retired folder still holds a folder clio did not make");
		Directory.GetFiles(retired[0]).Should().BeEmpty(because: "clio's own files are deleted from the retired folder");
		File.ReadAllText(Path.Combine(retired[0], "notes", "f")).Should().Be("kept",
			because: "clio never deletes recursively in a tree the agent can change");
	}

	[Test]
	[Description("A staging folder swapped for a link after the check under the gate, while the purge lists it, is not deleted through, and the new staging folder is not created through it.")]
	public void WritePageFiles_ShouldNotDeleteThroughALink_SwappedInWhileThePurgeLists() {
		// Arrange
		string stagingRoot = UnderAnchor($".clio-pages/.staging/{SchemaName}");
		Directory.CreateDirectory(stagingRoot);
		string victim = Path.Combine(_outside, "a1b2c3d4");
		Directory.CreateDirectory(victim);
		File.WriteAllText(Path.Combine(victim, Sentinel), SentinelContent);
		// A file clio itself would delete from a leftover: it must survive because nothing is deleted through
		// the link, not because the delete is non-recursive.
		File.WriteAllText(Path.Combine(victim, "body.js"), SentinelContent);
		bool swapped = false;
		IFileSystem swapping = SwapOnFirstListing(stagingRoot, () => {
			Directory.Move(stagingRoot, stagingRoot + "-moved");
			CreateDirectoryLink(stagingRoot, _outside);
			swapped = true;
		});

		// Act
		PageGetResponse written = new PageFileWriter(swapping, new ConfinedFolderCleaner(), CreateGate())
			.WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		swapped.Should().BeTrue(because: "the test has to reach the purge's listing");
		written.Success.Should().BeFalse(because: "the staging path now leads outside the output directory");
		Directory.EnumerateFileSystemEntries(_outside).Select(Path.GetFileName)
			.Should().BeEquivalentTo([Sentinel, "a1b2c3d4"], because: "nothing may be created or deleted through the link");
		File.ReadAllText(Path.Combine(victim, Sentinel)).Should().Be(SentinelContent,
			because: "a folder with a clio-like name behind the link must survive the purge");
		File.ReadAllText(Path.Combine(victim, "body.js")).Should().Be(SentinelContent,
			because: "a page-named file behind the link is not clio's either");
	}

	[Test]
	[Description("The staging folder swapped for a link just before the retire rename: the previous page tree is retired inside .clio-pages, never into the folder the link points at, and the failed publish puts it back.")]
	public void WritePageFiles_ShouldRetireInsideTheOutputDirectory_WhenStagingIsSwappedForALinkBeforeTheRename() {
		// Arrange
		string schemaDir = UnderAnchor($".clio-pages/{SchemaName}");
		Directory.CreateDirectory(Path.Combine(schemaDir, "notes"));
		File.WriteAllText(Path.Combine(schemaDir, "body.js"), "old");
		File.WriteAllText(Path.Combine(schemaDir, "notes", "f"), "kept");
		string stagingRoot = UnderAnchor($".clio-pages/.staging/{SchemaName}");
		bool swapped = false;
		IFileSystem swapping = SwapOnFirstMove(() => {
			Directory.Move(stagingRoot, stagingRoot + "-moved");
			CreateDirectoryLink(stagingRoot, _outside);
			swapped = true;
		});

		// Act
		PageGetResponse written = new PageFileWriter(swapping, new ConfinedFolderCleaner(), CreateGate())
			.WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		swapped.Should().BeTrue(because: "the test has to reach the retire rename");
		written.Success.Should().BeFalse(because: "the new staging folder is no longer where clio wrote it");
		AssertOutsideUntouched();
		File.ReadAllText(Path.Combine(schemaDir, "notes", "f")).Should().Be("kept",
			because: "the user's page tree must come back from its retired name inside .clio-pages");
		File.ReadAllText(Path.Combine(schemaDir, "body.js")).Should().Be("old");
	}

	[Test]
	[Description("get-page refuses a .gitignore that is a link and does not create the file it points at.")]
	public void WritePageFiles_ShouldRefuseAndCreateNothing_WhenTheGitIgnoreIsALink() {
		// Arrange
		Directory.CreateDirectory(UnderAnchor(".clio-pages"));
		string link = UnderAnchor(".clio-pages/.gitignore");
		string target = Path.Combine(_outside, "created-through-the-link");
		CreateFileLinkOrIgnore(link, target);

		// Act
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);

		// Assert
		written.Success.Should().BeFalse(because: "the hygiene file is written through the link otherwise");
		written.Error.Should().Contain(link, because: "the error must name the link");
		File.Exists(target).Should().BeFalse(because: "nothing may be created where the link points");
		AssertOutsideUntouched("created-through-the-link");
	}

	[Test]
	[Description("A link ABOVE the output directory, or at the output directory itself, is where the caller pointed: get-page writes there as before.")]
	public void WritePageFiles_ShouldWrite_WhenTheOutputDirectoryIsReachedThroughALink() {
		// Arrange
		string linkedAnchor = Path.Combine(_sandbox, "ws-link");
		CreateDirectoryLink(linkedAnchor, _anchor);

		// Act
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, linkedAnchor);

		// Assert
		written.Success.Should().BeTrue(because: written.Error);
		File.Exists(UnderAnchor($".clio-pages/{SchemaName}/meta.json")).Should().BeTrue(
			because: "the page files land in the folder the output directory names");
	}

	[TestCase("meta.json")]
	[TestCase("schema folder")]
	[Description("update-page's baseline refresh refuses a meta.json, or a schema folder, that is a link, and leaves the file it points at unchanged.")]
	public void RefreshExistingBaseline_ShouldRefuseAndLeaveTheTargetAlone_WhenTheBaselineIsReachedThroughALink(string what) {
		// Arrange
		string metaFile = PlantLinkedBaseline(what, out string link, out string outsideMeta);
		byte[] before = File.ReadAllBytes(outsideMeta);

		// Act
		string warning = PageBaselineStore.RefreshExistingBaseline(_fileSystem, CreateGate(), metaFile,
			new PageBaselineInfo { SchemaName = SchemaName, EnvironmentName = "dev", Checksum = "after-save" });

		// Assert
		warning.Should().NotBeNull(because: "the refresh must not land and the caller must be told")
			.And.Contain(link, because: "the warning must name the link");
		File.ReadAllBytes(outsideMeta).Should().Equal(before, because: "the file the link points at must not be rewritten");
		Directory.GetFiles(Path.GetDirectoryName(outsideMeta)!).Should().HaveCount(2,
			because: "no temp file may be left where the link points");
	}

	[TestCase("meta.json")]
	[TestCase("schema folder")]
	[Description("update-page's baseline removal refuses a meta.json, or a schema folder, that is a link, and leaves the file it points at unchanged.")]
	public void DeleteBaseline_ShouldRefuseAndLeaveTheTargetAlone_WhenTheBaselineIsReachedThroughALink(string what) {
		// Arrange
		string metaFile = PlantLinkedBaseline(what, out string link, out string outsideMeta);
		byte[] before = File.ReadAllBytes(outsideMeta);

		// Act
		string warning = PageBaselineStore.DeleteBaseline(_fileSystem, CreateGate(), metaFile);

		// Assert
		warning.Should().NotBeNull().And.Contain(link, because: "the warning must name the link");
		File.ReadAllBytes(outsideMeta).Should().Equal(before, because: "the file the link points at must not be rewritten");
	}

	[Test]
	[Description("sync-pages and get-page write meta.json through WriteMetaAtomically: a schema folder that is a link is refused before the temp file is created.")]
	public void WriteMetaAtomically_ShouldRefuseAndCreateNothing_WhenTheSchemaFolderIsALink() {
		// Arrange
		Directory.CreateDirectory(UnderAnchor(".clio-pages"));
		string link = UnderAnchor($".clio-pages/{SchemaName}");
		CreateDirectoryLink(link, _outside);

		// Act
		Action write = () => PageBaselineStore.WriteMetaAtomically(_fileSystem, Path.Combine(link, "meta.json"),
			new PageMetaFileModel { FetchedAt = "now" });

		// Assert
		write.Should().Throw<IOException>().WithMessage($"*{link}*symbolic link, junction*");
		AssertOutsideUntouched();
	}

	[Test]
	[Description("A FIFO at meta.json is refused before it is opened: opening one for reading blocks until something writes to it.")]
	public void TryReadMetaFile_ShouldRefuseAFifo_WithoutBlocking() {
		if (OperatingSystem.IsWindows()) {
			Assert.Ignore("A FIFO is a Unix file type.");
		}
		// Arrange
		string metaFile = WriteBaseline();
		File.Delete(metaFile);
		RunOrFail("mkfifo", metaFile);

		// Act
		Task<(PageMetaFileModel Meta, string Warning)> read = Task.Run(() => {
			PageMetaFileModel meta = PageBaselineStore.TryReadMetaFile(_fileSystem, CreateGate(), metaFile, out string warning);
			return (meta, warning);
		});
		bool finished = read.Wait(TimeSpan.FromSeconds(20));
		if (!finished) {
			// Unblock the reader so the test process can end.
			using FileStream writer = new(metaFile, FileMode.Open, FileAccess.Write);
		}

		// Assert
		finished.Should().BeTrue(because: "the read must not block on a FIFO");
		read.Result.Meta.Should().BeNull();
		read.Result.Warning.Should().Contain("not a regular file", because: "the warning must say why the baseline was not read");
	}

	[Test]
	[Description("A folder at meta.json is refused as not a regular file, with that reason in the warning.")]
	public void RefreshExistingBaseline_ShouldRefuse_WhenMetaJsonIsAFolder() {
		// Arrange
		string metaFile = WriteBaseline();
		File.Delete(metaFile);
		Directory.CreateDirectory(metaFile);

		// Act
		string warning = PageBaselineStore.RefreshExistingBaseline(_fileSystem, CreateGate(), metaFile,
			new PageBaselineInfo { SchemaName = SchemaName, EnvironmentName = "dev", Checksum = "after-save" });

		// Assert
		warning.Should().Contain("not a regular file", because: "the warning must say why the baseline was not refreshed");
		Directory.Exists(metaFile).Should().BeTrue(because: "the folder must be left as it is");
	}

	// Writes a real baseline with get-page, then replaces meta.json or the whole schema folder with a link to a copy
	// outside the output directory.
	private string PlantLinkedBaseline(string what, out string link, out string outsideMeta) {
		string metaFile = WriteBaseline();
		string schemaDir = Path.GetDirectoryName(metaFile)!;
		outsideMeta = Path.Combine(_outside, "meta.json");
		File.Copy(metaFile, outsideMeta);
		if (what == "meta.json") {
			File.Delete(metaFile);
			link = metaFile;
			CreateFileLinkOrIgnore(link, outsideMeta);
		} else {
			Directory.Delete(schemaDir, recursive: true);
			link = schemaDir;
			CreateDirectoryLink(link, _outside);
		}
		return metaFile;
	}

	private string WriteBaseline() {
		PageGetResponse written = CreateWriter().WritePageFiles(CreateResponse(), SchemaName, "dev", null, _anchor);
		written.Success.Should().BeTrue(because: written.Error);
		return written.Files.MetaFile;
	}

	private void AssertOutsideUntouched(params string[] alsoAbsent) {
		Directory.EnumerateFileSystemEntries(_outside).Select(Path.GetFileName).Should().BeEquivalentTo([Sentinel],
			because: "nothing may be written, moved or deleted in the folder the link points at");
		File.ReadAllText(Path.Combine(_outside, Sentinel)).Should().Be(SentinelContent);
		foreach (string name in alsoAbsent) {
			File.Exists(Path.Combine(_outside, name)).Should().BeFalse();
		}
	}

	// The real file system, except that the first folder rename runs a swap just before it renames.
	private IFileSystem SwapOnFirstMove(Action swap) => Wrap(null, null, swap);

	// The real file system, except that the first listing of the staging folder runs a swap just before it lists,
	// the way an agent's shell could between clio's check and its listing.
	private IFileSystem SwapOnFirstListing(string stagingRoot, Action swap) => Wrap(stagingRoot, swap, null);

	private IFileSystem Wrap(string listedPath, Action swapOnListing, Action swapOnMove) {
		IDirectory real = _fileSystem.Directory;
		IDirectory directory = Substitute.For<IDirectory>();
		directory.GetCurrentDirectory().Returns(_ => real.GetCurrentDirectory());
		directory.Exists(Arg.Any<string>()).Returns(call => real.Exists(call.Arg<string>()));
		directory.CreateDirectory(Arg.Any<string>()).Returns(call => real.CreateDirectory(call.Arg<string>()));
		directory.When(d => d.Delete(Arg.Any<string>(), Arg.Any<bool>()))
			.Do(call => real.Delete(call.ArgAt<string>(0), call.ArgAt<bool>(1)));
		bool moved = false;
		directory.When(d => d.Move(Arg.Any<string>(), Arg.Any<string>()))
			.Do(call => {
				if (!moved && swapOnMove is not null) {
					moved = true;
					swapOnMove();
				}
				real.Move(call.ArgAt<string>(0), call.ArgAt<string>(1));
			});
		directory.GetFiles(Arg.Any<string>()).Returns(call => real.GetFiles(call.Arg<string>()));
		bool done = false;
		directory.GetDirectories(Arg.Any<string>()).Returns(call => {
			string path = call.Arg<string>();
			if (!done && swapOnListing is not null
					&& string.Equals(Path.GetFullPath(path), Path.GetFullPath(listedPath), StringComparison.Ordinal)) {
				done = true;
				swapOnListing();
			}
			return real.GetDirectories(path);
		});
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		fileSystem.Path.Returns(_fileSystem.Path);
		fileSystem.File.Returns(_fileSystem.File);
		fileSystem.FileInfo.Returns(_fileSystem.FileInfo);
		fileSystem.DirectoryInfo.Returns(_fileSystem.DirectoryInfo);
		fileSystem.FileStream.Returns(_fileSystem.FileStream);
		fileSystem.Directory.Returns(directory);
		return fileSystem;
	}

	private string UnderAnchor(string relative) =>
		Path.Combine(_anchor, relative.Replace('/', Path.DirectorySeparatorChar));

	private PageFileWriter CreateWriter() => new(_fileSystem, new ConfinedFolderCleaner(), CreateGate());

	private InterprocessFileGate CreateGate() => new(_fileSystem);

	private static PageGetResponse CreateResponse() =>
		new() {
			Success = true,
			Page = new PageMetadataInfo { SchemaName = SchemaName },
			Bundle = new PageBundleInfo { Name = SchemaName },
			Raw = new PageRawInfo { Body = "define(\"Usr_FormPage\", [], function() { return {}; });" },
			Editable = new PageEditableSchemaInfo {
				EditableSchemaExists = true,
				EditableSchemaUId = "11111111-2222-3333-4444-555555555555",
				Checksum = "checksum-1",
				ModifiedOn = "2026-12-15T09:00:00"
			}
		};

	// A junction on Windows, which any account may create; a symbolic link elsewhere.
	private static void CreateDirectoryLink(string link, string target) {
		if (OperatingSystem.IsWindows()) {
			RunOrFail("cmd.exe", "/c", "mklink", "/J", link, target);
			return;
		}
		Directory.CreateSymbolicLink(link, target);
	}

	private static void CreateFileLinkOrIgnore(string link, string target) {
		try {
			File.CreateSymbolicLink(link, target);
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			Assert.Ignore("This account may not create a file symbolic link: " + exception.Message);
		}
	}

	private static void RunOrFail(string fileName, params string[] arguments) {
		ProcessStartInfo start = new(fileName) { RedirectStandardOutput = true, RedirectStandardError = true };
		foreach (string argument in arguments) {
			start.ArgumentList.Add(argument);
		}
		using Process process = Process.Start(start)!;
		string error = process.StandardError.ReadToEnd();
		process.WaitForExit();
		process.ExitCode.Should().Be(0, because: $"{fileName} must succeed to set up the test: {error}");
	}

	private static bool IsLinkEntry(string path) {
		FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
		return info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
	}

	private static void DeleteLinkEntry(string path) {
		if (Directory.Exists(path)) {
			// Removes the link or junction itself, never what it points at.
			Directory.Delete(path, recursive: false);
		} else {
			File.Delete(path);
		}
	}
}
