using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Guards parameter directions, which the designer service has no field for: the ones a call does not name survive
/// because the whole loaded schema goes back, the ones it names go through the workspace metadata file.
/// </summary>
[TestFixture]
[Property("Module", "Command")]
public sealed class UserTaskDirectionPreservationTests : BaseCommandTests<ModifyUserTaskParametersOptions> {

	/// <summary>Why the environment or the workspace cannot store a direction.</summary>
	public enum Obstacle {
		/// <summary>File system development mode is off.</summary>
		FileDesignModeOff,

		/// <summary>The state of file system development mode could not be read.</summary>
		FileDesignModeUnknown,

		/// <summary>The workspace has no folder of the package.</summary>
		PackageFolderMissing,

		/// <summary>The call has no workspace.</summary>
		NoWorkspace,

		/// <summary>The saved task did not appear in the workspace.</summary>
		MetadataFileMissing,

		/// <summary>The workspace holds an older copy of the task, which the save did not write.</summary>
		MetadataFileNotWritten
	}

	private const string LoadedSchema = """
		{
			"name": "UsrTest",
			"uId": "2d3946f3-28d5-4560-bb34-f13d14572e96",
			"parentSchemaUId": "b1dc6d47-6a4c-4ee9-9b1e-0a0f0b5b4d11",
			"parameters": [
				{ "name": "Keep", "parentSchemaUId": "2d3946f3-28d5-4560-bb34-f13d14572e96" },
				{ "name": "Other", "parentSchemaUId": "2d3946f3-28d5-4560-bb34-f13d14572e96" }
			],
			"package": { "name": "TestPackage", "uId": "1d07fd0e-2ca4-4d20-93b4-eb5a795ea03f" }
		}
		""";

	// What the platform writes when it saves the task: it keeps the stored directions, and a new parameter has none.
	private const string ExportedMetadata =
		"""{"MetaData":{"Schema":{"FJ1":[{"A2":"Keep","L12":0},{"A2":"Other","L12":1},{"A2":"Added"}]}}}""";

	private readonly List<string> _warnings = [];
	private readonly List<string> _errors = [];
	private IApplicationClient _client;
	private IFileDesignModePackages _packages;
	private IPackageBuilder _builder;
	private IWorkspacePathBuilder _paths;
	private ModifyUserTaskParametersCommand _command;
	private string _metadataPath;
	private string _savedSchema;
	private bool _saveWritesFile;

	/// <inheritdoc />
	protected override void AdditionalRegistrations(IServiceCollection services) {
		base.AdditionalRegistrations(services);
		string root = Path.GetFullPath("direction-test-workspace");
		string settingsPath = Path.Combine(root, ".clio", "workspaceSettings.json");
		string packagePath = Path.Combine(root, "packages", "TestPackage");
		_metadataPath = Path.Combine(packagePath, "Schemas", "UsrTest", "metadata.json");
		FileSystem.AddFile(_metadataPath, new MockFileData(ExportedMetadata));
		_paths = Substitute.For<IWorkspacePathBuilder>();
		_paths.IsWorkspace.Returns(true);
		_paths.WorkspaceSettingsPath.Returns(settingsPath);
		_paths.BuildPackagePath("TestPackage").Returns(packagePath);
		var converter = Substitute.For<IJsonConverter>();
		converter.DeserializeObjectFromFile<WorkspaceSettings>(settingsPath)
			.Returns(new WorkspaceSettings { Packages = ["TestPackage"] });
		var routes = Substitute.For<IServiceUrlBuilder>();
		routes.Build(Arg.Any<string>()).Returns("Select");
		routes.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(call => call.Arg<ServiceUrlBuilder.KnownRoute>().ToString());

		_client = Substitute.For<IApplicationClient>();
		StubPost("GetWorkspaceItems",
			"""{"items":[{"name":"UsrTest","uId":"2d3946f3-28d5-4560-bb34-f13d14572e96","packageName":"TestPackage","type":8}]}""");
		StubPost("Select", """{"success":true,"rows":[{"UId":"2d3946f3-28d5-4560-bb34-f13d14572e96"}]}""");
		StubPost("GetUserTaskSchema", $$"""{"success":true,"schema":{{LoadedSchema}}}""");
		_client.ExecuteNonReplayablePostRequest("SaveUserTaskSchema", Arg.Any<string>(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>()).Returns(call => {
				_savedSchema = call.ArgAt<string>(1);
				if (_saveWritesFile) {
					FileSystem.File.SetLastWriteTimeUtc(_metadataPath, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
				}
				return """{"success":true}""";
			});
		_packages = Substitute.For<IFileDesignModePackages>();
		_packages.GetIsFileDesignModeEnabled().Returns(true);
		_packages.LoadPackagesToDb(Arg.Any<IReadOnlyCollection<string>>()).Returns(FileDesignModeLoadResult.Completed);
		_builder = Substitute.For<IPackageBuilder>();
		services.AddSingleton(_client);
		services.AddSingleton(_packages);
		services.AddSingleton(_builder);
		services.AddSingleton(_paths);
		services.AddSingleton(converter);
		services.AddSingleton(routes);
	}

	/// <inheritdoc />
	public override void Setup() {
		_warnings.Clear();
		_errors.Clear();
		_savedSchema = null;
		_saveWritesFile = true;
		base.Setup();
		var logger = Substitute.For<ILogger>();
		logger.When(sink => sink.WriteWarning(Arg.Any<string>())).Do(call => _warnings.Add(call.Arg<string>()));
		logger.When(sink => sink.WriteError(Arg.Any<string>())).Do(call => _errors.Add(call.Arg<string>()));
		_command = Container.GetRequiredService<ModifyUserTaskParametersCommand>();
		_command.Logger = logger;
	}

	/// <inheritdoc />
	public override void TearDown() {
		_client.ClearReceivedCalls();
		_packages.ClearReceivedCalls();
		_builder.ClearReceivedCalls();
		_paths.ClearReceivedCalls();
		base.TearDown();
	}

	/// <summary>Checks a parameter change that names no direction, or only the default one.</summary>
	[TestCase("")]
	[TestCase(";direction=Variable")]
	[Description("Keeps existing directions by sending back the references to the parent schema, and touches neither the workspace files nor file system development mode when the call stores no direction.")]
	public void Modify_ShouldNotUseWorkspaceFiles_WhenItStoresNoDirection(string direction) {
		// Arrange
		ModifyUserTaskParametersOptions options = Options(add: "code=Added;title=Added;type=Text" + direction);

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a parameter without a direction can be added on every environment");
		JsonNode saved = JsonNode.Parse(_savedSchema);
		saved!["parentSchemaUId"]!.GetValue<string>().Should().Be("b1dc6d47-6a4c-4ee9-9b1e-0a0f0b5b4d11",
			because: "without it the platform treats every parameter as new and drops its direction");
		saved["parameters"]!.AsArray().Take(2).Select(parameter => parameter!["parentSchemaUId"]?.GetValue<string>())
			.Should().AllBe("2d3946f3-28d5-4560-bb34-f13d14572e96",
				because: "a parameter keeps its direction only while the platform recognizes it as its own");
		_packages.ReceivedCalls().Should().BeEmpty(because: "nothing has to be stored through the file system");
		FileSystem.File.ReadAllText(_metadataPath).Should().Be(ExportedMetadata,
			because: "directions the call does not name are the platform's to keep");
		_warnings.Should().BeEmpty(because: "nothing was lost");
	}

	/// <summary>Checks that only the named directions change, and only one package is loaded.</summary>
	[TestCase("Keep=Out", 1)]
	[TestCase("keep=Variable", 2)]
	[TestCase(null, 0)]
	[Description("Writes only the named directions into the metadata file of the task and loads only its package into the database, before the one build.")]
	public void Modify_ShouldStoreNamedDirections_WhenTheWorkspaceIsLinked(string update, int expectedKeep) {
		// Arrange
		ModifyUserTaskParametersOptions options = Options(add: "code=Added;title=Added;type=Text;direction=In", update);

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "the workspace holds the package and file system development mode is on");
		StoredDirections().Should().BeEquivalentTo(
			new Dictionary<string, int> { ["Keep"] = expectedKeep, ["Other"] = 1, ["Added"] = 0 },
			because: "the named directions are stored and every other one keeps its value");
		_packages.ReceivedWithAnyArgs(1).LoadPackagesToDb();
		_builder.ReceivedWithAnyArgs(1).Build(default, default);
		Received.InOrder(() => {
			_packages.LoadPackagesToDb(Arg.Is<IReadOnlyCollection<string>>(names =>
				names != null && names.Count == 1 && names.Single() == "TestPackage"));
			_builder.Build(Arg.Any<IEnumerable<string>>(), Arg.Any<PackageCompilationWaitOptions>());
		});
		_warnings.Should().BeEmpty(because: "every direction was stored");
	}

	/// <summary>Checks a change whose direction part cannot be stored.</summary>
	[TestCase(Obstacle.FileDesignModeOff, "file system development mode is off")]
	[TestCase(Obstacle.FileDesignModeUnknown, "could not be read")]
	[TestCase(Obstacle.PackageFolderMissing, "the workspace has no folder of package 'TestPackage'")]
	[TestCase(Obstacle.NoWorkspace, "no workspace was given")]
	[TestCase(Obstacle.MetadataFileMissing, "the workspace is not linked to the environment")]
	[TestCase(Obstacle.MetadataFileNotWritten, "the workspace is not linked to the environment")]
	[Description("Saves the parameters and succeeds with a warning that names the directions when they cannot be stored.")]
	public void Modify_ShouldSaveAndWarn_WhenDirectionsCannotBeStored(Obstacle obstacle, string expectedReason) {
		// Arrange
		Arrange(obstacle);
		ModifyUserTaskParametersOptions options =
			Options(add: "code=Added;title=Added;type=Text;direction=In", update: "Keep=Out");

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "the task works without the directions, a direction that is not stored maps both ways");
		_savedSchema.Should().Contain("\"Added\"", because: "the parameter itself is saved");
		_warnings.Should().ContainSingle(because: "one warning covers all directions of the call")
			.Which.Should().ContainAll(["'Added'", "'Keep'", expectedReason],
				because: "the caller has to know which directions are missing and why");
		_packages.DidNotReceiveWithAnyArgs().LoadPackagesToDb();
		_builder.ReceivedWithAnyArgs(1).Build(default, default);
	}

	/// <summary>Checks a call that has nothing left to do without its directions.</summary>
	[TestCase(Obstacle.FileDesignModeOff, "file system development mode is off")]
	[TestCase(Obstacle.FileDesignModeUnknown, "could not be read")]
	[TestCase(Obstacle.PackageFolderMissing, "the workspace has no folder of package 'TestPackage'")]
	[TestCase(Obstacle.NoWorkspace, "no workspace was given")]
	[Description("Refuses a call that only sets directions before any write when they cannot be stored.")]
	public void Modify_ShouldRefuseBeforeAnyWrite_WhenItOnlySetsDirections(Obstacle obstacle, string expectedReason) {
		// Arrange
		Arrange(obstacle);
		ModifyUserTaskParametersOptions options = Options(add: null, update: "Keep=Out");

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "a call that can change nothing must not report success");
		_errors.Should().ContainSingle(because: "the caller gets one reason")
			.Which.Should().ContainAll(["Nothing was changed", expectedReason],
				because: "the caller has to know that a repeat is safe and what is missing");
		_savedSchema.Should().BeNull(because: "the task is not written for nothing");
		_builder.ReceivedCalls().Should().BeEmpty(because: "nothing changed, so there is nothing to build");
	}

	/// <summary>Checks a call whose only request turns out to be impossible after the save.</summary>
	[TestCase(Obstacle.MetadataFileMissing)]
	[TestCase(Obstacle.MetadataFileNotWritten)]
	[Description("Fails, builds nothing and leaves the workspace copy alone when a call that only sets directions finds an unlinked workspace.")]
	public void Modify_ShouldFail_WhenItOnlySetsDirectionsAndTheWorkspaceIsNotLinked(Obstacle obstacle) {
		// Arrange
		Arrange(obstacle);
		ModifyUserTaskParametersOptions options = Options(add: null, update: "Keep=Out");

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "the one thing the call asked for did not happen");
		_errors.Should().ContainSingle(because: "a failed call has to carry an error, not only an exit code")
			.Which.Should().ContainAll(["'Keep'", "not linked"], because: "the caller has to know what to change");
		if (obstacle == Obstacle.MetadataFileNotWritten) {
			FileSystem.File.ReadAllText(_metadataPath).Should().Be(ExportedMetadata,
				because: "the environment does not read this copy");
		}
		_packages.DidNotReceiveWithAnyArgs().LoadPackagesToDb();
		_builder.ReceivedCalls().Should().BeEmpty(because: "nothing changed, so there is nothing to build");
	}

	/// <summary>Checks a load that fails after the metadata file was changed.</summary>
	[TestCase(FileDesignModeLoadResult.FileDesignModeDisabled)]
	[TestCase(FileDesignModeLoadResult.FileDesignModeUnknown)]
	[TestCase(FileDesignModeLoadResult.LoadRefused)]
	[Description("Fails and builds nothing when the changed metadata file did not reach the database, and says that the task is saved.")]
	public void Modify_ShouldFail_WhenTheMetadataIsNotLoadedToTheDatabase(FileDesignModeLoadResult loadResult) {
		// Arrange
		_packages.LoadPackagesToDb(Arg.Any<IReadOnlyCollection<string>>()).Returns(loadResult);
		ModifyUserTaskParametersOptions options = Options(add: null, update: "Keep=Out");

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "a direction that is only in a file must not be reported as stored");
		_errors.Should().ContainSingle(because: "the caller gets one reason")
			.Which.Should().ContainAll(["is saved on the environment, so do not repeat the call", "--set-direction"],
				because: "the caller has to finish the job instead of starting it again");
		_builder.ReceivedCalls().Should().BeEmpty(because: "a build of the unchanged database copy would hide the problem");
	}

	private void Arrange(Obstacle obstacle) {
		switch (obstacle) {
			case Obstacle.FileDesignModeOff:
				_packages.GetIsFileDesignModeEnabled().Returns(false);
				break;
			case Obstacle.FileDesignModeUnknown:
				_packages.GetIsFileDesignModeEnabled().Returns((bool?)null);
				break;
			case Obstacle.PackageFolderMissing:
				FileSystem.Directory.Delete(_paths.BuildPackagePath("TestPackage"), recursive: true);
				_saveWritesFile = false;
				break;
			case Obstacle.NoWorkspace:
				_paths.IsWorkspace.Returns(false);
				break;
			case Obstacle.MetadataFileMissing:
				FileSystem.File.Delete(_metadataPath);
				_saveWritesFile = false;
				break;
			case Obstacle.MetadataFileNotWritten:
				_saveWritesFile = false;
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(obstacle), obstacle, "Unknown obstacle.");
		}
	}

	private Dictionary<string, int> StoredDirections() =>
		JsonNode.Parse(FileSystem.File.ReadAllText(_metadataPath))!["MetaData"]!["Schema"]!["FJ1"]!.AsArray()
			.Where(parameter => parameter!["L12"] is not null)
			.ToDictionary(parameter => parameter!["A2"]!.GetValue<string>(), parameter => parameter!["L12"]!.GetValue<int>());

	private void StubPost(string url, string answer) =>
		_client.ExecutePostRequest(url, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(answer);

	private static ModifyUserTaskParametersOptions Options(string add, string update = null) => new() {
		UserTaskName = "UsrTest",
		AddParameters = add is null ? null : [add],
		SetDirections = update is null ? null : [update]
	};
}
