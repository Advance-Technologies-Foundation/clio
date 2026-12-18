using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Package;

[TestFixture]
[Category("Unit")]
[Property("Module", "Package")]
public sealed class PackageZipFileDownloaderTests {

	private const string GetZipPackagesRoute = "ServiceModel/PackageInstallerService.svc/GetZipPackages";

	private static readonly string Folder = Path.Combine(Path.GetTempPath(), "clio-download-package");

	// The layout GetZipPackages answers with: one top-level <name>.gz per package.
	private static readonly byte[] ZipBytes = PackedZip("UsrFirst", "UsrSecond");

	private MockFileSystem _fileSystem;
	private IApplicationClient _client;
	private IApplicationPackageListProvider _packageList;
	private PackageZipFileDownloader _downloader;

	[SetUp]
	public void SetUp() {
		_fileSystem = new MockFileSystem();
		_fileSystem.AddDirectory(Folder);
		_client = Substitute.For<IApplicationClient>();
		_packageList = Substitute.For<IApplicationPackageListProvider>();
		_packageList.GetPackages(Arg.Any<string>(), Arg.Any<int>()).Returns(Installed("UsrFirst", "UsrSecond", "CrtBase"));
		_downloader = new PackageZipFileDownloader(_client, _packageList, _fileSystem);
	}

	[Test]
	[Description("The site's answer is written to the caller's file byte for byte, and its size and SHA-256 are reported.")]
	public void Download_ShouldWriteTheAnswerUnchangedAndHashIt_WhenThePackagesAreInstalled() {
		// Arrange
		SiteAnswers(ZipBytes);
		PackageZipDownloadRequest request = Request(["UsrFirst", "UsrSecond"], "bundle.zip");

		// Act
		PackageZipDownloadReceipt receipt = _downloader.Download(request);

		// Assert
		string expectedPath = Path.Combine(Folder, "bundle.zip");
		receipt.FilePath.Should().Be(expectedPath, because: "the file is written directly inside the folder");
		_fileSystem.File.ReadAllBytes(expectedPath).Should().Equal(ZipBytes,
			because: "the site's answer is written as is");
		receipt.ByteCount.Should().Be(ZipBytes.Length, because: "the size is that of the written file");
		receipt.Sha256.Should().Be(Convert.ToHexString(SHA256.HashData(ZipBytes)).ToLowerInvariant(),
			because: "the hash is the lowercase hex SHA-256 of the written bytes");
		receipt.PackageNames.Should().Equal(["UsrFirst", "UsrSecond"], because: "the receipt names what was asked");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().Equal([expectedPath],
			because: "the partial file is renamed, not left beside the result");
	}

	[Test]
	[Description("All packages go to GetZipPackages in one call, as the JSON array pull-pkg sends, bounded by pull-pkg's 600 seconds.")]
	public void Download_ShouldPostThePackageNamesToGetZipPackages_WhenThePackagesAreInstalled() {
		// Arrange
		SiteAnswers(ZipBytes);

		// Act
		_downloader.Download(Request(["UsrFirst", "UsrSecond"], "bundle.zip"));

		// Assert
		_client.Received(1).DownloadFile(GetZipPackagesRoute, Arg.Any<string>(), "[\"UsrFirst\",\"UsrSecond\"]",
			600_000);
	}

	[Test]
	[Description("An unknown package is refused before GetZipPackages is called, and a name that differs only in case is suggested.")]
	public void Download_ShouldRefuseWithoutDownloading_WhenAPackageIsNotInstalled() {
		// Arrange
		PackageZipDownloadRequest request = Request(["UsrFirst", "usrsecond", "UsrMissing"], "bundle.zip");

		// Act
		Action act = () => _downloader.Download(request);

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "two names are not installed exactly as written").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.PackageNotFound, because: "the code names the cause");
		error.Message.Should().Contain("usrsecond, UsrMissing", because: "every missing name is listed")
			.And.Contain("UsrSecond", because: "the installed name that differs only in case is suggested");
		_client.DidNotReceiveWithAnyArgs().DownloadFile(default, default, default, default);
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "nothing was downloaded");
	}

	[TestCase("<!DOCTYPE html><html><form action=\"/Login/NuiLogin.aspx\">", "HTML")]
	[TestCase("{\"Message\":\"Authentication failed.\"}", "JSON")]
	[TestCase("", "empty")]
	[Description("An answer that is not a zip, such as a sign-in page, is discarded instead of being handed over as the package.")]
	public void Download_ShouldDiscardTheAnswer_WhenItIsNotAZip(string answer, string described) {
		// Arrange
		SiteAnswers(Encoding.UTF8.GetBytes(answer));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "the answer lacks the zip signature").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.NotAZip, because: "the code names the cause");
		error.Message.Should().Contain(described, because: "the message says what the site answered with");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "the discarded answer leaves no file");
	}

	[Test]
	[Description("An existing file is refused before any request and is left as it was.")]
	public void Download_ShouldRefuseWithoutDownloading_WhenTheFileExists() {
		// Arrange
		string existing = Path.Combine(Folder, "UsrFirst.zip");
		_fileSystem.AddFile(existing, new MockFileData("keep me"));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "an existing file is never overwritten")
			.Which.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DestinationExists,
				because: "the code names the cause");
		_fileSystem.File.ReadAllText(existing).Should().Be("keep me", because: "the existing file is untouched");
		_packageList.DidNotReceiveWithAnyArgs().GetPackages(default, default);
		_client.DidNotReceiveWithAnyArgs().DownloadFile(default, default, default, default);
	}

	[Test]
	[Description("A file that appears under the name during the download is kept, and the downloaded answer is discarded.")]
	public void Download_ShouldKeepTheOtherFile_WhenTheNameIsTakenDuringTheDownload() {
		// Arrange
		string destination = Path.Combine(Folder, "UsrFirst.zip");
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(call => {
				_fileSystem.File.WriteAllBytes(call.ArgAt<string>(1), ZipBytes);
				_fileSystem.File.WriteAllText(destination, "written by someone else");
			});

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "the rename never replaces a file")
			.Which.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DestinationExists,
				because: "the code names the cause");
		_fileSystem.File.ReadAllText(destination).Should().Be("written by someone else",
			because: "the other file is kept");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().Equal([destination],
			because: "the downloaded answer is deleted");
	}

	[Test]
	[Description("A failed download is reported as download-failed and leaves no partial file.")]
	public void Download_ShouldReportDownloadFailed_WhenTheSiteCallFails() {
		// Arrange
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(call => {
				_fileSystem.File.WriteAllBytes(call.ArgAt<string>(1), [0x50, 0x4B]);
				throw new WebException("The remote server returned an error: (500) Internal Server Error.", null,
					WebExceptionStatus.ProtocolError, null);
			});

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "the site call failed").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DownloadFailed, because: "the code names the cause");
		error.Message.Should().Contain("refused the download").And.Contain("(500)", because: "the site's refusal is reported");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "a partial answer is deleted");
	}

	[Test]
	[Description("A package list that cannot be read stops the call before the download.")]
	public void Download_ShouldReportDownloadFailed_WhenThePackageListCannotBeRead() {
		// Arrange
		_packageList.GetPackages(Arg.Any<string>(), Arg.Any<int>()).Throws(new InvalidOperationException("connection refused"));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "the names cannot be checked")
			.Which.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DownloadFailed,
				because: "the site could not be read");
		_client.DidNotReceiveWithAnyArgs().DownloadFile(default, default, default, default);
	}

	[TestCase("../escape.zip")]
	[TestCase("sub/UsrFirst.zip")]
	[TestCase("sub\\UsrFirst.zip")]
	[TestCase("..")]
	[TestCase(".")]
	[Description("A file-name with any directory part is refused, so the file can only land directly inside the folder.")]
	public void Create_ShouldRefusePathOutsideFolder_WhenTheFileNameHasADirectoryPart(string fileName) {
		// Act
		Action act = () => Request(["UsrFirst"], fileName);

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "the name is not a bare file name")
			.Which.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.PathOutsideFolder,
				because: "the code names the cause");
	}

	[Test]
	[Description("A rooted file-name is refused even when it points inside the folder.")]
	public void Create_ShouldRefusePathOutsideFolder_WhenTheFileNameIsRooted() {
		// Act
		Action act = () => Request(["UsrFirst"], Path.Combine(Folder, "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "a rooted name is a path, not a file name")
			.Which.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.PathOutsideFolder,
				because: "the code names the cause");
	}

	[TestCaseSource(nameof(InvalidArguments))]
	[Description("Missing or malformed arguments are refused before any request.")]
	public void Create_ShouldRefuseInvalidArguments_WhenAnArgumentIsMalformed(string[] packageNames, string folder,
		string fileName, string expectedText) {
		// Act
		Action act = () => PackageZipDownloadRequest.Create(_fileSystem, packageNames, folder, fileName);

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "the argument is refused").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.InvalidArguments, because: "the code names the cause");
		error.Message.Should().Contain(expectedText, because: "the message names the argument");
	}

	[Test]
	[Description("A valid request keeps the names in order and resolves the file directly inside the folder.")]
	public void Create_ShouldResolveTheFileInsideTheFolder_WhenTheArgumentsAreValid() {
		// Act
		PackageZipDownloadRequest request = Request(["UsrSecond", "UsrFirst"], "out.zip");

		// Assert
		request.FilePath.Should().Be(Path.Combine(Folder, "out.zip"), because: "the file sits directly in the folder");
		request.DestinationFolder.Should().Be(Folder, because: "the folder is kept as its full path");
		request.PackageNames.Should().Equal(["UsrSecond", "UsrFirst"], because: "the caller's order is kept");
	}

	[Test]
	[Description("The package-list read has its own 60-second deadline, since nothing else bounds it while the environment is locked.")]
	public void Download_ShouldBoundThePackageListRead_WhenItChecksTheNames() {
		// Arrange
		SiteAnswers(ZipBytes);

		// Act
		_downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		_packageList.Received(1).GetPackages("{}", 60_000);
	}

	[Test]
	[Description("A zip that lacks a requested package's <name>.gz is not the packages asked for and is discarded.")]
	public void Download_ShouldDiscardTheAnswer_WhenTheZipLacksAPackage() {
		// Arrange
		SiteAnswers(PackedZip("UsrFirst"));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst", "UsrSecond"], "bundle.zip"));

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "one requested package is not in the zip").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.NotAZip, because: "the answer is not the packages asked for");
		error.Message.Should().Contain("UsrSecond.gz", because: "the message names the missing entry");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "the discarded answer leaves no file");
	}

	[Test]
	[Description("An empty zip archive passes the signature check but holds no package, so it is discarded.")]
	public void Download_ShouldDiscardTheAnswer_WhenItIsAnEmptyArchive() {
		// Arrange
		SiteAnswers(PackedZip());

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "an empty archive is not the package")
			.Which.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.NotAZip, because: "the code names the cause");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "the discarded answer leaves no file");
	}

	[Test]
	[Description("An answer that starts like a zip but cannot be read as one is discarded.")]
	public void Download_ShouldDiscardTheAnswer_WhenTheZipCannotBeRead() {
		// Arrange
		SiteAnswers([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x7F]);

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "the bytes have the signature but no readable archive").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.NotAZip, because: "the code names the cause");
		error.Message.Should().Contain("cannot be read", because: "the message says the archive is unreadable");
	}

	[Test]
	[Description("A download that passes its deadline is reported as such, with the deadline named.")]
	public void Download_ShouldNameTheDeadline_WhenTheDownloadTimesOut() {
		// Arrange
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(_ => throw new WebException("A task was canceled.", null, WebExceptionStatus.Timeout, null));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "the deadline passed").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DownloadFailed, because: "the download did not finish");
		error.Message.Should().Contain("within 600 seconds", because: "\"A task was canceled\" never says it was a timeout");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "a timed-out download leaves no file");
	}

	[Test]
	[Description("A package list that does not answer in time is reported with its deadline named.")]
	public void Download_ShouldNameTheDeadline_WhenThePackageListTimesOut() {
		// Arrange
		_packageList.GetPackages(Arg.Any<string>(), Arg.Any<int>())
			.Throws(new TaskCanceledException("A task was canceled."));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "the list did not answer")
			.Which.Message.Should().Contain("within 60 seconds", because: "the message names the deadline");
		_client.DidNotReceiveWithAnyArgs().DownloadFile(default, default, default, default);
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "nothing was downloaded");
	}

	[Test]
	[Description("A refusal with a JSON body quotes the site's reason, so the caller sees why.")]
	public void Download_ShouldQuoteTheSitesReason_WhenARefusalCarriesJson() {
		// Arrange
		RefusalAnswers("application/json; charset=utf-8", "{\"Message\":\"Package UsrFirst is locked.\"}");

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "the site refused")
			.Which.Message.Should().Contain(
				"The site answered: [untrusted-source-text begin] {\"Message\":\"Package UsrFirst is locked.\"} [untrusted-source-text end]",
				because: "the reason is in the body, not in the status line, and it is fenced as the site's text");
	}

	[Test]
	[Description("A refusal with an HTML body, such as a sign-in page, is named and never quoted.")]
	public void Download_ShouldNotQuoteTheBody_WhenARefusalIsAnHtmlPage() {
		// Arrange
		RefusalAnswers("text/html", "<html><form action=\"/Login/NuiLogin.aspx\"><input name=\"session-marker\"/></form></html>");

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "the site refused").Which;
		error.Message.Should().Contain("(the answer is an HTML page)", because: "the kind of answer is named")
			.And.NotContain("session-marker", because: "a sign-in page's text never reaches the caller");
	}

	[Test]
	[Description("A plain-text refusal is quoted, and a long one is cut at 300 characters and marked as cut.")]
	public void Download_ShouldQuoteAtMost300Characters_WhenARefusalCarriesLongText() {
		// Arrange
		RefusalAnswers("text/plain", new string('x', 400));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		string message = act.Should().Throw<PackageZipDownloadException>(because: "the site refused").Which.Message;
		message.Should().EndWith($"The site answered: [untrusted-source-text begin] {new string('x', 300)}… [untrusted-source-text end]",
			because: "the excerpt is bounded so a large body cannot flood the caller");
	}

	[Test]
	[Description("A cut that would fall inside a surrogate pair drops the whole character instead of leaving half of it.")]
	public void Download_ShouldNotSplitACharacter_WhenTheExcerptCutFallsInsideASurrogatePair() {
		// Arrange
		RefusalAnswers("text/plain", new string('x', 299) + "\U0001F600" + new string('y', 50));

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		string message = act.Should().Throw<PackageZipDownloadException>(because: "the site refused").Which.Message;
		message.Should().EndWith($"The site answered: [untrusted-source-text begin] {new string('x', 299)}… [untrusted-source-text end]",
			because: "the 300th UTF-16 unit is the first half of the emoji, so the emoji is dropped whole");
	}

	[TestCase("application/octet-stream", Description = "A binary body is not text the caller can read.")]
	[TestCase("text/xml", Description = "An XML body is neither the JSON nor the plain text the site explains itself in.")]
	[Description("A refusal whose body is neither JSON nor plain text is reported without quoting the body.")]
	public void Download_ShouldNotQuoteTheBody_WhenARefusalIsNeitherJsonNorText(string contentType) {
		// Arrange
		RefusalAnswers(contentType, "<fault>session-marker</fault>");

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		string message = act.Should().Throw<PackageZipDownloadException>(because: "the site refused").Which.Message;
		message.Should().Contain("refused the download", because: "the refusal itself is still reported")
			.And.NotContain("The site answered", because: "only JSON and plain text are quoted")
			.And.NotContain("session-marker", because: "the body never reaches the caller");
	}

	[Test]
	[Description("A folder that cannot be written is refused before the site is asked anything.")]
	public void Download_ShouldRefuseBeforeAskingTheSite_WhenTheFolderCannotBeWritten() {
		// Arrange
		IFile file = Substitute.For<IFile>();
		file.Open(Arg.Any<string>(), FileMode.CreateNew, FileAccess.Write)
			.Throws(new UnauthorizedAccessException("Access to the path is denied."));
		PackageZipFileDownloader downloader = new(_client, _packageList, FileSystemWith(file));

		// Act
		Action act = () => downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		PackageZipDownloadException error = act.Should().Throw<PackageZipDownloadException>(
			because: "the folder cannot hold the file").Which;
		error.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.InvalidArguments,
			because: "nothing was asked of the site, so it is the caller's folder that has to change");
		error.Message.Should().Contain("cannot be written", because: "the message names the cause");
		_packageList.DidNotReceiveWithAnyArgs().GetPackages(default, default);
		_client.DidNotReceiveWithAnyArgs().DownloadFile(default, default, default, default);
	}

	[Test]
	[Description("A partial file that cannot be deleted does not replace the error the caller needs.")]
	public void Download_ShouldKeepTheRealError_WhenThePartialFileCannotBeDeleted() {
		// Arrange
		IFile file = Substitute.For<IFile>();
		file.Open(Arg.Any<string>(), FileMode.CreateNew, FileAccess.Write)
			.Returns(call => _fileSystem.File.Open(call.ArgAt<string>(0), FileMode.CreateNew, FileAccess.Write));
		file.Exists(Arg.Any<string>()).Returns(call => call.ArgAt<string>(0).EndsWith(".part", StringComparison.Ordinal));
		file.When(f => f.Delete(Arg.Any<string>())).Do(_ => throw new IOException("The file is in use."));
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(_ => throw new WebException("The remote server returned an error: (503) Service Unavailable.", null,
				WebExceptionStatus.ProtocolError, null));
		PackageZipFileDownloader downloader = new(_client, _packageList, FileSystemWith(file));

		// Act
		Action act = () => downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"));

		// Assert
		act.Should().Throw<PackageZipDownloadException>(because: "the cleanup failure must not surface instead")
			.Which.ErrorCode.Should().Be(PackageZipDownloadErrorCodes.DownloadFailed, because: "the site refused");
	}

	[Test]
	[Description("The answer is written in a fresh .clio-download-* folder inside the destination, not beside the caller's file, and that folder is removed.")]
	public void Download_ShouldWriteTheAnswerInAPrivateFolder_WhenItDownloads() {
		// Arrange
		string partialPath = null;
		UnixFileMode? folderMode = null;
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(call => {
				partialPath = call.ArgAt<string>(1);
				if (!OperatingSystem.IsWindows()) {
					folderMode = _fileSystem.File.GetUnixFileMode(Path.GetDirectoryName(partialPath));
				}
				_fileSystem.File.WriteAllBytes(partialPath, ZipBytes);
			});

		// Act
		_downloader.Download(Request(["UsrFirst", "UsrSecond"], "bundle.zip"));

		// Assert
		string partialFolder = Path.GetDirectoryName(partialPath);
		Path.GetDirectoryName(partialFolder).Should().Be(Folder, because: "the private folder sits in the destination");
		Path.GetFileName(partialFolder).Should().StartWith(".clio-download-",
			because: "the answer is never written directly beside the caller's file");
		if (!OperatingSystem.IsWindows()) {
			folderMode.Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
				because: "only clio's user can list or enter the folder the answer is written in");
		}
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().Equal([Path.Combine(Folder, "bundle.zip")],
			because: "the private folder is removed once the file is published");
	}

	[Test]
	[Description("A call cancelled before it starts asks nothing of the site and leaves nothing behind.")]
	public void Download_ShouldStopBeforeTheDownload_WhenTheCallIsCancelled() {
		// Arrange
		SiteAnswers(ZipBytes);
		using CancellationTokenSource cancellation = new();
		cancellation.Cancel();

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"), cancellation.Token);

		// Assert
		act.Should().Throw<OperationCanceledException>(because: "the call was cancelled");
		_packageList.DidNotReceiveWithAnyArgs().GetPackages(default, default);
		_client.DidNotReceiveWithAnyArgs().DownloadFile(default, default, default, default);
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(because: "nothing is left behind");
	}

	[Test]
	[Description("A call cancelled while the answer downloads does not publish file-name, and the answer is deleted.")]
	public void Download_ShouldNotPublish_WhenTheCallIsCancelledDuringTheDownload() {
		// Arrange
		using CancellationTokenSource cancellation = new();
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(call => {
				_fileSystem.File.WriteAllBytes(call.ArgAt<string>(1), PackedZip("UsrFirst"));
				cancellation.Cancel();
			});

		// Act
		Action act = () => _downloader.Download(Request(["UsrFirst"], "UsrFirst.zip"), cancellation.Token);

		// Assert
		act.Should().Throw<OperationCanceledException>(because: "the call was cancelled before the file was published");
		_fileSystem.Directory.GetFileSystemEntries(Folder).Should().BeEmpty(
			because: "file-name is not published and the answer is deleted");
	}

	private static IEnumerable<TestCaseData> InvalidArguments() {
		string missingFolder = Path.Combine(Folder, "missing");
		yield return new TestCaseData(null, Folder, "a.zip", "at least one").SetName("{m}(no names)");
		yield return new TestCaseData(Array.Empty<string>(), Folder, "a.zip", "at least one").SetName("{m}(empty names)");
		yield return new TestCaseData(new[] { "UsrFirst", " " }, Folder, "a.zip", "empty name").SetName("{m}(blank name)");
		yield return new TestCaseData(new[] { " UsrFirst" }, Folder, "a.zip", "white space").SetName("{m}(padded name)");
		yield return new TestCaseData(new[] { "UsrFirst", "UsrFirst" }, Folder, "a.zip", "more than once").SetName("{m}(repeated name)");
		yield return new TestCaseData(Enumerable.Range(0, PackageZipDownloadRequest.MaxPackageNames + 1)
			.Select(index => $"Usr{index}").ToArray(), Folder, "a.zip", "at most").SetName("{m}(too many names)");
		yield return new TestCaseData(new[] { "UsrFirst" }, null, "a.zip", "destination-folder is required").SetName("{m}(no folder)");
		yield return new TestCaseData(new[] { "UsrFirst" }, "relative/folder", "a.zip", "absolute").SetName("{m}(relative folder)");
		yield return new TestCaseData(new[] { "UsrFirst" }, missingFolder, "a.zip", "does not exist").SetName("{m}(missing folder)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, " ", "file-name is required").SetName("{m}(no file name)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, "a.zip ", "white space").SetName("{m}(padded file name)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, new string('a', 256), "longer than").SetName("{m}(long file name)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, new string('\u00e9', 128), "bytes in UTF-8").SetName("{m}(long multibyte file name)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, "pkg.zip.", "end with a dot").SetName("{m}(trailing dot)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, "NUL", "device name").SetName("{m}(device name)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, "com1.zip", "device name").SetName("{m}(device name with extension)");
		yield return new TestCaseData(new[] { "UsrFirst" }, Folder, "LPT\u00b9 .zip", "device name").SetName("{m}(superscript device name with a space)");
	}

	private PackageZipDownloadRequest Request(string[] packageNames, string fileName) =>
		PackageZipDownloadRequest.Create(_fileSystem, packageNames, Folder, fileName);

	private void SiteAnswers(byte[] answer) {
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(call => _fileSystem.File.WriteAllBytes(call.ArgAt<string>(1), answer));
	}

	private static IEnumerable<PackageInfo> Installed(params string[] names) =>
		names.Select(name => new PackageInfo(new PackageDescriptor { Name = name }, string.Empty, []));

	private void RefusalAnswers(string contentType, string body) {
		_client.When(client => client.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(_ => throw new WebException("The remote server returned an error: (500) Internal Server Error.", null,
				WebExceptionStatus.ProtocolError, new StubWebResponse(contentType, body)));
	}

	private System.IO.Abstractions.IFileSystem FileSystemWith(IFile file) {
		System.IO.Abstractions.IFileSystem fileSystem = Substitute.For<System.IO.Abstractions.IFileSystem>();
		fileSystem.File.Returns(file);
		fileSystem.Path.Returns(_fileSystem.Path);
		fileSystem.Directory.Returns(_fileSystem.Directory);
		return fileSystem;
	}

	private static byte[] PackedZip(params string[] packageNames) {
		using MemoryStream buffer = new();
		using (ZipArchive archive = new(buffer, ZipArchiveMode.Create, leaveOpen: true)) {
			foreach (string name in packageNames) {
				using Stream entry = archive.CreateEntry(name + ".gz").Open();
				entry.Write([0x1F, 0x8B, 0x08, 0x00]);
			}
		}
		return buffer.ToArray();
	}

	private sealed class StubWebResponse(string contentType, string body) : WebResponse {
		public override string ContentType => contentType;
		public override Stream GetResponseStream() => new MemoryStream(Encoding.UTF8.GetBytes(body), writable: false);
	}
}
