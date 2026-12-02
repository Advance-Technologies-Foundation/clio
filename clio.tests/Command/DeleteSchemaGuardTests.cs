namespace Clio.Tests.Command;

using System;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class DeleteSchemaGuardTests {
	private const string TestBase = "http://test";
	private const string GetWorkspaceItemsUrl = TestBase + "/ServiceModel/WorkspaceExplorerService.svc/GetWorkspaceItems";
	private const string DeleteUrl = TestBase + "/ServiceModel/WorkspaceExplorerService.svc/Delete";
	private const string FileDesignModeUrl = TestBase + "/ServiceModel/WorkspaceExplorerService.svc/GetIsFileDesignMode";
	private const string SelectQueryUrl = TestBase + "/DataService/json/SyncReply/SelectQuery";
	private const string SchemaName = "UsrPageModule";
	private const string CustomUId = "22222222-2222-2222-2222-222222222222";
	private const string OtherUId = "44444444-4444-4444-4444-444444444444";
	private const string Checksum = "module-checksum";
	private const string WorkspaceRootPath = "workspace-root";
	private const string WorkspaceSettingsPath = "workspace-root/.clio/workspaceSettings.json";

	// Two layers with the same name: the agent created the one in "Custom"; the one in "Base" is not ours.
	private const string TwoLayersJson =
		$$"""
		{"items": [
		  {"id": "00000000-0000-0000-0000-000000000001", "uId": "{{OtherUId}}", "name": "{{SchemaName}}",
		   "packageUId": "00000000-0000-0000-0000-0000000000b1", "packageName": "Base", "type": 4},
		  {"id": "00000000-0000-0000-0000-000000000002", "uId": "{{CustomUId}}", "name": "{{SchemaName}}",
		   "packageUId": "00000000-0000-0000-0000-0000000000c1", "packageName": "Custom", "type": 4}
		]}
		""";

	private IApplicationClient _applicationClient;
	private IWorkspacePathBuilder _workspacePathBuilder;
	private IJsonConverter _jsonConverter;
	private IFileSystem _fileSystem;
	private ILogger _logger;
	private DeleteSchemaCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetWorkspaceItems).Returns(GetWorkspaceItemsUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.DeleteWorkspaceItem).Returns(DeleteUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetIsFileDesignMode).Returns(FileDesignModeUrl);
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_applicationClient.ExecutePostRequest(GetWorkspaceItemsUrl, Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(TwoLayersJson);
		_applicationClient.ExecutePostRequest(DeleteUrl, Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rowsAffected": 1}""");
		_applicationClient.ExecutePostRequest(FileDesignModeUrl, Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "value": false}""");
		StubStoredChecksum(Checksum);
		_workspacePathBuilder = Substitute.For<IWorkspacePathBuilder>();
		_jsonConverter = Substitute.For<IJsonConverter>();
		_fileSystem = Substitute.For<IFileSystem>();
		_logger = Substitute.For<ILogger>();
		_command = new DeleteSchemaCommand(
			_applicationClient,
			new EnvironmentSettings { Uri = TestBase, Login = "u", Password = "p", IsNetCore = true },
			serviceUrlBuilder, _workspacePathBuilder, _jsonConverter, _fileSystem,
			Substitute.For<IDeletedItemFileCleaner>()) {
			ApplicationClient = _applicationClient,
			Logger = _logger
		};
	}

	private void StubStoredChecksum(string checksum, bool rowExists = true) {
		string rows = !rowExists ? "[]"
			: checksum is null ? """[{"Checksum": null}]"""
			: $$"""[{"Checksum": "{{checksum}}"}]""";
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": {{rows}}}""");
	}

	private static DeleteSchemaOptions Guard(string schemaUId = null, string packageName = null,
		string checksum = null) =>
		new() { SchemaName = SchemaName, SchemaUId = schemaUId, PackageName = packageName, Checksum = checksum };

	private void AssertNotDeleted() =>
		_applicationClient.DidNotReceive().ExecutePostRequest(DeleteUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());

	[Test]
	[Description("With a matching UId, package and checksum the guarded delete removes exactly that layer.")]
	public void TryDeleteRemote_ShouldDeleteNamedLayer_WhenAllPreconditionsMatch() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard(CustomUId, "Custom", Checksum),
			out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeTrue(because: "every precondition matches the Custom layer");
		response.SchemaUId.Should().Be(CustomUId, because: "the layer named by schema-uid is the one deleted");
		response.PackageName.Should().Be("Custom", because: "the layer is stored in the named package");
		_applicationClient.Received(1).ExecutePostRequest(DeleteUrl,
			Arg.Is<string>(body => body.Contains(CustomUId) && !body.Contains(OtherUId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.Received(1).ExecutePostRequest(SelectQueryUrl,
			Arg.Is<string>(body => body.Contains(CustomUId) && body.Contains("SysPackage.Name") && body.Contains("Custom")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Without preconditions the first layer by name is deleted, as before (AC3).")]
	public void TryDeleteRemote_ShouldDeleteFirstLayerByName_WhenNoGuardGiven() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(SchemaName, out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeTrue(because: "an unguarded delete keeps its previous behaviour");
		response.SchemaUId.Should().Be(OtherUId, because: "the unguarded delete still takes the first layer by name");
		_applicationClient.DidNotReceive().ExecutePostRequest(SelectQueryUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("A stale checksum refuses the delete with checksum-mismatch and deletes nothing (AC1).")]
	public void TryDeleteRemote_ShouldRefuse_WhenChecksumIsStale() {
		// Arrange
		StubStoredChecksum("changed-meanwhile");

		// Act
		bool result = _command.TryDeleteRemote(Guard(CustomUId, "Custom", Checksum),
			out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "the schema changed since the checksum was taken");
		response.Error.Should().StartWith("Delete refused (conflict: checksum-mismatch)",
			because: "the refusal must carry the machine-readable reason");
		response.Error.Should().Contain("actualChecksum=changed-meanwhile",
			because: "the caller must see what the server holds");
		AssertNotDeleted();
	}

	[Test]
	[Description("A UId no layer of the name has refuses the delete with schema-uid-mismatch and deletes nothing (AC1).")]
	public void TryDeleteRemote_ShouldRefuse_WhenUIdBelongsToNoLayer() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard("99999999-9999-9999-9999-999999999999"),
			out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "no layer named UsrPageModule has that UId");
		response.Error.Should().StartWith("Delete refused (conflict: schema-uid-mismatch)",
			because: "the refusal must carry the machine-readable reason");
		response.Error.Should().Contain("Nothing was deleted", because: "the caller must know nothing changed");
		AssertNotDeleted();
	}

	[Test]
	[Description("Another layer's UId together with this layer's package refuses with package-mismatch (AC1).")]
	public void TryDeleteRemote_ShouldRefuse_WhenUIdIsAnotherLayersInThatPackage() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard(OtherUId, "Custom"),
			out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "the UId belongs to the Base layer, not to the Custom one");
		response.Error.Should().StartWith("Delete refused (conflict: package-mismatch)",
			because: "the refusal must carry the machine-readable reason");
		AssertNotDeleted();
	}

	[Test]
	[Description("A checksum alone does not pick between two layers with the same name.")]
	public void TryDeleteRemote_ShouldRefuse_WhenTargetIsAmbiguous() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard(checksum: Checksum),
			out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "two layers match and the guard does not say which one");
		response.Error.Should().StartWith("Delete refused (conflict: ambiguous-target)",
			because: "the refusal must carry the machine-readable reason");
		AssertNotDeleted();
	}

	[Test]
	[Description("A blank stored checksum refuses the delete: the guard fails closed.")]
	public void TryDeleteRemote_ShouldRefuse_WhenStoredChecksumIsBlank() {
		// Arrange
		StubStoredChecksum(null);

		// Act
		bool result = _command.TryDeleteRemote(Guard(CustomUId, checksum: Checksum),
			out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "a checksum that cannot be verified must not let an irreversible delete through");
		response.Error.Should().StartWith("Delete refused (conflict: checksum-unavailable)",
			because: "the refusal must carry the machine-readable reason");
		AssertNotDeleted();
	}

	[Test]
	[Description("A layer without a SysSchema row refuses a checksum-guarded delete.")]
	public void TryDeleteRemote_ShouldRefuse_WhenChecksumRowIsMissing() {
		// Arrange
		StubStoredChecksum(Checksum, rowExists: false);

		// Act
		bool result = _command.TryDeleteRemote(Guard(CustomUId, checksum: Checksum),
			out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "the checksum cannot be read, so it cannot be verified");
		response.Error.Should().StartWith("Delete refused (conflict: checksum-unavailable)",
			because: "the refusal must carry the machine-readable reason");
		AssertNotDeleted();
	}

	[Test]
	[Description("A schema-uid that is not a GUID is rejected before anything is deleted.")]
	public void TryDeleteRemote_ShouldReject_WhenUIdIsNotAGuid() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard("not-a-guid"), out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "the UId precondition cannot be evaluated");
		response.Error.Should().Contain("not a valid GUID", because: "the error must name the bad argument");
		AssertNotDeleted();
	}

	[Test]
	[Description("A guard argument passed with an empty value is refused instead of being read as no guard.")]
	public void TryDeleteRemote_ShouldRefuse_WhenChecksumIsBlank() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard(checksum: "  "), out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "a blank checksum would otherwise delete the first layer by name unguarded");
		response.Error.Should().Contain("checksum must not be empty", because: "the error must name the blank argument");
		AssertNotDeleted();
	}

	[Test]
	[Description("A package name alone deletes the one layer stored in that package, without a checksum read.")]
	public void TryDeleteRemote_ShouldDeleteLayerInPackage_WhenOnlyPackageNameGiven() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard(packageName: "Custom"), out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeTrue(because: "exactly one layer of the name is stored in Custom");
		response.SchemaUId.Should().Be(CustomUId, because: "the layer in the named package is the one deleted");
		_applicationClient.Received(1).ExecutePostRequest(DeleteUrl,
			Arg.Is<string>(body => body.Contains(CustomUId) && !body.Contains(OtherUId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(SelectQueryUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("A package name alone that holds no layer of the name refuses with package-mismatch.")]
	public void TryDeleteRemote_ShouldRefuse_WhenOnlyPackageNameMatchesNoLayer() {
		// Arrange: the two-layer environment from SetUp

		// Act
		bool result = _command.TryDeleteRemote(Guard(packageName: "Other"), out DeleteSchemaRemoteResponse response);

		// Assert
		result.Should().BeFalse(because: "no layer named UsrPageModule is stored in package Other");
		response.Error.Should().StartWith("Delete refused (conflict: package-mismatch)",
			because: "the refusal must carry the machine-readable reason");
		AssertNotDeleted();
	}

	[Test]
	[Description("The guard also applies in workspace mode: a UId no workspace layer has refuses with schema-uid-mismatch.")]
	public void Execute_ShouldRefuseWorkspaceDelete_WhenSchemaUIdDoesNotMatch() {
		// Arrange: the workspace holds only the Custom layer, the UId is the Base one
		_workspacePathBuilder.RootPath.Returns(WorkspaceRootPath);
		_workspacePathBuilder.WorkspaceSettingsPath.Returns(WorkspaceSettingsPath);
		_workspacePathBuilder.IsWorkspace.Returns(true);
		_fileSystem.ExistsDirectory(WorkspaceRootPath).Returns(true);
		_jsonConverter.DeserializeObjectFromFile<WorkspaceSettings>(WorkspaceSettingsPath)
			.Returns(new WorkspaceSettings { Packages = ["Custom"] });
		DeleteSchemaOptions options = Guard(OtherUId);

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().NotBe(0, because: "a refused delete must fail the command");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains("conflict: schema-uid-mismatch")));
		AssertNotDeleted();
	}

	[Test]
	[Description("The guard also applies in workspace mode: a stale checksum fails the command and deletes nothing.")]
	public void Execute_ShouldRefuseWorkspaceDelete_WhenChecksumIsStale() {
		// Arrange
		StubStoredChecksum("changed-meanwhile");
		_workspacePathBuilder.RootPath.Returns(WorkspaceRootPath);
		_workspacePathBuilder.WorkspaceSettingsPath.Returns(WorkspaceSettingsPath);
		_workspacePathBuilder.IsWorkspace.Returns(true);
		_fileSystem.ExistsDirectory(WorkspaceRootPath).Returns(true);
		_jsonConverter.DeserializeObjectFromFile<WorkspaceSettings>(WorkspaceSettingsPath)
			.Returns(new WorkspaceSettings { Packages = ["Custom"] });
		DeleteSchemaOptions options = Guard(CustomUId, "Custom", Checksum);

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().NotBe(0, because: "a refused delete must fail the command");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains("conflict: checksum-mismatch")));
		AssertNotDeleted();
	}

	[Test]
	[Description("The guard also applies in workspace mode: matching preconditions delete the layer.")]
	public void Execute_ShouldDeleteWorkspaceLayer_WhenPreconditionsMatch() {
		// Arrange
		_workspacePathBuilder.RootPath.Returns(WorkspaceRootPath);
		_workspacePathBuilder.WorkspaceSettingsPath.Returns(WorkspaceSettingsPath);
		_workspacePathBuilder.IsWorkspace.Returns(true);
		_fileSystem.ExistsDirectory(WorkspaceRootPath).Returns(true);
		_jsonConverter.DeserializeObjectFromFile<WorkspaceSettings>(WorkspaceSettingsPath)
			.Returns(new WorkspaceSettings { Packages = ["Custom"] });
		DeleteSchemaOptions options = Guard(CustomUId, "Custom", Checksum);

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "every precondition matches the workspace layer");
		_applicationClient.Received(1).ExecutePostRequest(DeleteUrl,
			Arg.Is<string>(body => body.Contains(CustomUId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}
}
