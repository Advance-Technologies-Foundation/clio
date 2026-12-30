using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using Clio.Tests.Infrastructure;
using Clio.Workspaces;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class UserTaskMetadataDirectionApplierTests {

	private const string PackageName = "MyPackage";
	private const string TaskName = "UsrBankCheck";
	private const string Metadata = """
		{"MetaData":{"Schema":{"A2":"UsrBankCheck","FJ1":[{"A2":"Number","L2":"keep"},{"A2":"IsValid","L12":0},{"A2":"Reason","L12":2}]}}}
		""";

	private static readonly string PackagePath = TestFileSystem.GetRootedPath("workspace", "packages", PackageName);
	private static readonly string MetadataPath = Path.Combine(PackagePath, "Schemas", TaskName, "metadata.json");

	private MockFileSystem _files;
	private IFileDesignModePackages _packages;
	private IWorkspacePathBuilder _workspace;
	private UserTaskMetadataDirectionApplier _applier;

	[SetUp]
	public void SetUp() {
		_files = TestFileSystem.MockFileSystem();
		_packages = Substitute.For<IFileDesignModePackages>();
		_packages.LoadPackagesToDb(Arg.Any<IReadOnlyCollection<string>>()).Returns(FileDesignModeLoadResult.Completed);
		_workspace = Substitute.For<IWorkspacePathBuilder>();
		_workspace.BuildPackagePath(PackageName).Returns(PackagePath);
		_applier = new UserTaskMetadataDirectionApplier(_workspace, _files, _packages, Substitute.For<ILogger>());
	}

	[Test]
	[Description("Writes the directions into the metadata file, changes nothing else there, and then loads only the package of the task.")]
	public void Store_ShouldPatchFileAndLoadOnePackage_WhenTaskIsInWorkspace() {
		// Arrange
		_files.AddFile(MetadataPath, new MockFileData(Metadata));
		string fileAtLoad = null;
		_packages.LoadPackagesToDb(Arg.Any<IReadOnlyCollection<string>>()).Returns(_ => {
			fileAtLoad = _files.File.ReadAllText(MetadataPath);
			return FileDesignModeLoadResult.Completed;
		});

		// Act
		string problem = _applier.Store(PackageName, TaskName, new Dictionary<string, int> { ["number"] = 0, ["IsValid"] = 1 },
			writtenBeforeSave: null);

		// Assert
		problem.Should().BeNull(because: "the directions are stored");
		JObject expected = JObject.Parse("""
			{"MetaData":{"Schema":{"A2":"UsrBankCheck","FJ1":[{"A2":"Number","L2":"keep","L12":0},{"A2":"IsValid","L12":1},{"A2":"Reason","L12":2}]}}}
			""");
		JToken.DeepEquals(JObject.Parse(fileAtLoad), expected).Should().BeTrue(
			because: $"the load must find only the requested directions changed, but the file was {fileAtLoad}");
		_packages.ReceivedCalls().Should().ContainSingle(because: "one load is enough")
			.Which.GetArguments()[0].Should().BeAssignableTo<IReadOnlyCollection<string>>(
				because: "a load without names overwrites database-only changes of every package")
			.Which.Should().Equal([PackageName], because: "the packages of other people must not be loaded");
	}

	[Test]
	[Description("Returns the reason and loads nothing when the saved task did not appear in the workspace.")]
	public void Store_ShouldReturnReason_WhenWorkspaceIsNotLinked() {
		// Arrange
		_files.AddDirectory(PackagePath);

		// Act
		string problem = _applier.Store(PackageName, TaskName, new Dictionary<string, int> { ["Number"] = 0 }, null);

		// Assert
		problem.Should().Contain("not linked", because: "the task works without the direction, so this is a warning and not a failure");
		_packages.ReceivedCalls().Should().BeEmpty(because: "nothing was changed that has to be loaded");
	}

	[Test]
	[Description("Returns the reason and leaves the file alone when the save did not write it, because the environment does not read that copy.")]
	public void Store_ShouldReturnReason_WhenTheSaveDidNotWriteTheFile() {
		// Arrange
		_files.AddFile(MetadataPath, new MockFileData(Metadata));
		DateTime? writtenBeforeSave = _applier.FindMetadataWriteTime(PackageName, TaskName);

		// Act
		string problem = _applier.Store(PackageName, TaskName, new Dictionary<string, int> { ["Number"] = 0 }, writtenBeforeSave);

		// Assert
		writtenBeforeSave.Should().NotBeNull(because: "the workspace holds an older copy of the task");
		problem.Should().Contain("not linked", because: "a changed copy would be reported as stored and never reach the database");
		_files.File.ReadAllText(MetadataPath).Should().Be(Metadata, because: "the copy belongs to the caller");
		_packages.ReceivedCalls().Should().BeEmpty(because: "nothing was changed that has to be loaded");
	}

	[TestCase(FileDesignModeLoadResult.LoadRefused, "refused")]
	[TestCase(FileDesignModeLoadResult.FileDesignModeDisabled, "mode is off")]
	[TestCase(FileDesignModeLoadResult.FileDesignModeUnknown, "could not be read")]
	[Description("Fails when the file is changed but the package is not loaded, and says that the task is saved and how to finish.")]
	public void Store_ShouldThrow_WhenPackageIsNotLoaded(FileDesignModeLoadResult loadResult, string reason) {
		// Arrange
		_files.AddFile(MetadataPath, new MockFileData(Metadata));
		_packages.LoadPackagesToDb(Arg.Any<IReadOnlyCollection<string>>()).Returns(loadResult);

		// Act
		Action act = () => _applier.Store(PackageName, TaskName, new Dictionary<string, int> { ["Number"] = 0 }, null);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the file and the database differ now")
			.WithMessage($"*is saved on the environment, so do not repeat the call*{reason}*--set-direction*",
				because: "the next load would change the task silently, so the caller has to finish the step");
	}

	[Test]
	[Description("Changes neither the file nor the database when one of the parameters is not in the metadata.")]
	public void Store_ShouldChangeNothing_WhenParameterIsUnknown() {
		// Arrange
		_files.AddFile(MetadataPath, new MockFileData(Metadata));

		// Act
		string problem = _applier.Store(PackageName, TaskName,
			new Dictionary<string, int> { ["Number"] = 0, ["Missing"] = 1 }, null);

		// Assert
		problem.Should().Contain("'Missing' was not found", because: "the task is saved, and the caller has to know which name is wrong");
		_files.File.ReadAllText(MetadataPath).Should().Be(Metadata, because: "half of the directions is worse than none");
		_packages.ReceivedCalls().Should().BeEmpty(because: "there is nothing to load");
	}

	[Test]
	[Description("Returns the reason and loads nothing when the metadata file is read-only, because the task itself is saved and still needs a build.")]
	public void Store_ShouldReturnReason_WhenTheFileCannotBeWritten() {
		// Arrange
		_files.AddFile(MetadataPath, new MockFileData(Metadata) { Attributes = FileAttributes.ReadOnly });

		// Act
		string problem = _applier.Store(PackageName, TaskName, new Dictionary<string, int> { ["Number"] = 0 }, null);

		// Assert
		problem.Should().Contain("could not be changed", because: "the caller has to know what to repair");
		_packages.ReceivedCalls().Should().BeEmpty(because: "nothing was changed that has to be loaded");
	}

	private static IEnumerable<TestCaseData> LostLoadAnswers() {
		yield return new TestCaseData(new AggregateException(new System.Net.Http.HttpRequestException("reset")))
			.SetArgDisplayNames("lost connection");
		yield return new TestCaseData(new Newtonsoft.Json.JsonReaderException("Unexpected character: <."))
			.SetArgDisplayNames("error page instead of JSON");
		yield return new TestCaseData(new NullReferenceException()).SetArgDisplayNames("empty answer");
	}

	[TestCaseSource(nameof(LostLoadAnswers))]
	[Description("Says that the result is unknown and how to finish when the load request gives no usable answer.")]
	public void Store_ShouldThrow_WhenTheLoadAnswerIsLost(Exception failure) {
		// Arrange
		_files.AddFile(MetadataPath, new MockFileData(Metadata));
		_packages.LoadPackagesToDb(Arg.Any<IReadOnlyCollection<string>>()).Returns(
			_ => throw failure);

		// Act
		Action act = () => _applier.Store(PackageName, TaskName, new Dictionary<string, int> { ["Number"] = 0 }, null);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the file and the database may differ now")
			.WithMessage("*is saved on the environment*its result is unknown*--set-direction*",
				because: "the caller must neither create the task again nor trust the direction");
	}

	[TestCase(true, true, null)]
	[TestCase(true, false, "mode is off")]
	[TestCase(true, null, "could not be read")]
	[TestCase(false, true, "no folder of package 'MyPackage'")]
	[Description("Finds no obstacle only when the workspace has the package and file system development mode is on.")]
	public void FindObstacle_ShouldNameWhatIsMissing(bool hasFolder, bool? isFileDesignMode, string expected) {
		// Arrange
		if (hasFolder) {
			_files.AddDirectory(PackagePath);
		}
		_packages.GetIsFileDesignModeEnabled().Returns(isFileDesignMode);

		// Act
		string obstacle = _applier.FindObstacle(PackageName);

		// Assert
		if (expected is null) {
			obstacle.Should().BeNull(because: "both conditions are met");
		} else {
			obstacle.Should().Contain(expected, because: "the caller has to know what to change");
		}
		_packages.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IFileDesignModePackages.LoadPackagesToDb))
			.Should().Be(0, because: "this is a question, not a change");
	}

	[TestCase("..", TaskName)]
	[TestCase(PackageName, "../Other")]
	[Description("Refuses a package or task name that is not a plain folder name before it becomes a path.")]
	public void Store_ShouldThrow_WhenNameIsNotPlain(string packageName, string taskName) {
		// Act
		Action act = () => _applier.Store(packageName, taskName, new Dictionary<string, int> { ["Number"] = 0 }, null);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the names become folders of the workspace")
			.WithMessage("*is not a plain folder name*", because: "the caller has to know what is wrong with the name");
		_workspace.ReceivedCalls().Should().BeEmpty(because: "no path may be built from an unchecked name");
	}
}
