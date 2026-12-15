using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;
using FileSystem = System.IO.Abstractions.FileSystem;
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

	private string UnderAnchor(string relative) =>
		Path.Combine(_anchor, relative.Replace('/', Path.DirectorySeparatorChar));

	private PageFileWriter CreateWriter() => new(_fileSystem, CreateGate());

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
