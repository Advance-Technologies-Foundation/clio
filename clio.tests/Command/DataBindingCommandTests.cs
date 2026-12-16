using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.IO.Abstractions.TestingHelpers;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using Clio.Workspaces;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
internal sealed class CreateDataBindingCommandTests : BaseCommandTests<CreateDataBindingOptions> {
	private static readonly string WorkspaceRoot = Path.Combine(Path.GetTempPath(), $"clio-create-data-binding-command-{Guid.NewGuid():N}");
	private const string PackageName = "TestPkg";
	private const string BindingName = "SysSettings";

	private CreateDataBindingCommand _command = null!;
	private IApplicationClient _applicationClient = null!;
	private ILogger _logger = null!;
	private IWorkspacePathBuilder _workspacePathBuilder = null!;
	private IBindingBinaryColumnTypeResolver _binaryColumnTypeResolver = null!;
	private static readonly Guid FileTypeUId = Guid.Parse("ba40cfc5-f554-4c26-8f57-1bb29cf43c4e");
	private static readonly Guid BinaryTypeUId = Guid.Parse("b7342b7a-5dde-40de-aa7c-24d2a57b3202");
	private static readonly Guid ImageContentTypeUId = Guid.Parse("fa6e6e49-b996-475e-a77e-73904e4c5a88");

	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<CreateDataBindingCommand>();
		_binaryColumnTypeResolver.Resolve(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>())
			.Returns((BinaryTypeUId, true));
	}

	public override void TearDown() {
		base.TearDown();
		_applicationClient.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		_workspacePathBuilder.ClearReceivedCalls();
		_binaryColumnTypeResolver.ClearReceivedCalls();
	}

	protected override MockFileSystem CreateFs() {
		return new MockFileSystem(new Dictionary<string, MockFileData> {
			[WorkspacePath(".clio", "workspaceSettings.json")] = new("{}"),
			[WorkspacePath("packages", PackageName, "descriptor.json")] = new("{}"),
			[WorkspacePath("packages", PackageName, "Localization", "keep.json")] = new("{}"),
			[WorkspacePath("assets", "icon.png")] = new(new byte[] { 1, 2, 3 }),
			[Path.Combine(Path.GetTempPath(), "outside", "icon.png")] = new(new byte[] { 9, 9, 9 }),
			[Path.Combine(OutsideRoot, "Data", "keep.json")] = new("{}")
		}, WorkspaceRoot);
	}

	private static readonly string OutsideRoot = Path.Combine(Path.GetTempPath(), $"clio-create-data-binding-outside-{Guid.NewGuid():N}");

	private void AssertRefused(int result, string expectedMessagePart, string because) =>
		DataBindingRefusedInput.AssertRefused(_logger, result, expectedMessagePart, because);

	private static CreateDataBindingOptions ImageBindingOptions(string imageValue) => new() {
		Environment = "dev",
		PackageName = PackageName,
		SchemaName = "UsrImageBinding",
		ValuesJson = JsonSerializer.Serialize(new Dictionary<string, string> {
			["Name"] = "UsrImageBinding row",
			["UsrImage"] = imageValue
		})
	};

	[TestCaseSource(typeof(DataBindingRefusedInput), nameof(DataBindingRefusedInput.NameCases), new object[] { true })]
	[Description("Refuses a package or binding name that is not a plain folder name before reading or writing any file, so the binding cannot land outside packages/<package-name>/Data, and '..' cannot turn the recursive Localization delete on the package folder.")]
	public void Execute_ShouldRefuseName_WhenItIsNotAPlainFolderName(string argument, string value) {
		// Arrange
		Dictionary<string, string> before = DataBindingRefusedInput.Snapshot(FileSystem);
		CreateDataBindingOptions options = argument == "package"
			? new() { PackageName = value, SchemaName = BindingName }
			: new() { PackageName = PackageName, SchemaName = BindingName, BindingName = value };

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "is not a plain folder name", "the name becomes a folder under the workspace packages folder");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "a refused name must not create, change or delete any file");
	}

	[Test]
	[Description("Refuses a schema name that would become the binding folder name when binding-name is omitted, before any Creatio request.")]
	public void Execute_ShouldRefuseSchemaNameAsBindingName_WhenItIsNotAPlainFolderName() {
		// Arrange
		CreateDataBindingOptions options = new() { Environment = "dev", PackageName = PackageName, SchemaName = "../Escape" };

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "is not a plain folder name", "the schema name is the default binding folder name");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[TestCaseSource(typeof(DataBindingRefusedInput), nameof(DataBindingRefusedInput.NotCultureNames))]
	[Description("Refuses a localization key that is not a culture name before writing any file, because the key becomes the file name data.<culture>.json.")]
	public void Execute_ShouldRefuseLocalizationCulture_WhenItIsNotACultureName(string culture) {
		// Arrange
		Dictionary<string, string> before = DataBindingRefusedInput.Snapshot(FileSystem);
		CreateDataBindingOptions options = new() {
			PackageName = PackageName, SchemaName = BindingName,
			ValuesJson = """{"Code":"UsrLocalized"}""",
			LocalizationsJson = DataBindingRefusedInput.LocalizationsFor(culture)
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "is not a culture name", "the culture key becomes part of a file name");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "a refused culture must not create, change or delete any file");
	}

	[TestCase("packages")]
	[TestCase("package")]
	[Description("Refuses a packages folder or a package folder that is a symbolic link out of the workspace before writing any binding file through it: the MCP caller names the workspace and can plant either link.")]
	public void Execute_ShouldRefuseLinkedFolder_WhenItLeadsOutOfTheWorkspace(string linkedFolder) {
		// Arrange
		string workspace = linkedFolder == "packages" ? Path.Combine(OutsideRoot, "linked-workspace") : WorkspaceRoot;
		if (linkedFolder == "packages") {
			FileSystem.AddFile(Path.Combine(workspace, ".clio", "workspaceSettings.json"), new MockFileData("{}"));
			FileSystem.AddDirectory(Path.Combine(OutsideRoot, "elsewhere", "LinkedPkg"));
			FileSystem.Directory.CreateSymbolicLink(Path.Combine(workspace, "packages"), Path.Combine(OutsideRoot, "elsewhere"));
		} else {
			FileSystem.Directory.CreateSymbolicLink(WorkspacePath("packages", "LinkedPkg"), Path.Combine(OutsideRoot, "Data"));
		}
		Dictionary<string, string> before = DataBindingRefusedInput.Snapshot(FileSystem);
		CreateDataBindingOptions options = new() { PackageName = "LinkedPkg", SchemaName = BindingName, WorkspacePath = workspace };

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "symbolic link", "a write through the link would land outside the workspace");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "the refusal comes before any folder or file is created");
	}

	[Test]
	[Description("Refuses an existing binding whose Localization folder is a symbolic link out of the workspace, before the recursive Localization delete could run on the link's target.")]
	public void Execute_ShouldRefuseLocalizationFolder_WhenItIsASymbolicLink() {
		// Arrange
		FileSystem.AddFile(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json"), new MockFileData("{}"));
		FileSystem.Directory.CreateSymbolicLink(
			WorkspacePath("packages", PackageName, "Data", BindingName, "Localization"), Path.Combine(OutsideRoot, "Data"));
		Dictionary<string, string> before = DataBindingRefusedInput.Snapshot(FileSystem);
		CreateDataBindingOptions options = new() { PackageName = PackageName, SchemaName = BindingName, ValuesJson = """{"Code":"UsrLinked"}""" };

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "symbolic link", "deleting or writing through the link would reach outside the workspace");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "the file at the link's target and the binding must stay as they were");
	}

	[TestCase("icon.png")]
	[TestCase("missing.png")]
	[Description("Refuses an image path outside the workspace with the same message whether or not the file exists, so the answer does not reveal which files exist outside the workspace.")]
	public void Execute_ShouldRefuseImagePathOutsideWorkspace_WhetherOrNotTheFileExists(string fileName) {
		// Arrange
		string outsidePath = Path.Combine(Path.GetTempPath(), "outside", fileName);

		// Act
		int result = _command.Execute(ImageBindingOptions(outsidePath));

		// Assert
		AssertRefused(result, $"Image file path must stay inside the workspace: {outsidePath}",
			"the confinement decision comes before any look at the file");
	}

	[Test]
	[Description("Keeps a base64 image value that starts with '/', as JPEG data does, instead of reading it as a path outside the workspace.")]
	public void Execute_ShouldKeepBase64ImageValue_WhenItLooksLikeARootedPath() {
		// Arrange
		const string base64Jpeg = "/9j/4AAQSkZJRg==";

		// Act
		int result = _command.Execute(ImageBindingOptions(base64Jpeg));

		// Assert
		result.Should().Be(0, because: "an image-content column accepts base64 data as it is");
		FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrImageBinding", "data.json"))
			.Should().Contain($"\"Value\": \"{base64Jpeg}\"", because: "the base64 value is written unchanged");
	}

	[TestCase("linked.png")]
	[TestCase("missing.png")]
	[Description("Refuses an image path that passes through a symbolic link inside the workspace, the same way whether or not a file exists behind it, so the binding cannot copy an outside file into data.json or reveal it.")]
	public void Execute_ShouldRefuseImagePath_WhenItPassesThroughASymbolicLink(string fileName) {
		// Arrange
		FileSystem.File.CreateSymbolicLink(WorkspacePath("assets", "linked.png"), Path.Combine(Path.GetTempPath(), "outside", "icon.png"));
		FileSystem.Directory.CreateSymbolicLink(WorkspacePath("linked-folder"), Path.Combine(Path.GetTempPath(), "outside"));
		string imagePath = fileName == "linked.png" ? Path.Combine("assets", fileName) : Path.Combine("linked-folder", fileName);

		// Act
		int result = _command.Execute(ImageBindingOptions(imagePath));

		// Assert
		AssertRefused(result, "symbolic link", "the link's target is outside the workspace");
		FileSystem.Directory.Exists(WorkspacePath("packages", PackageName, "Data", "UsrImageBinding")).Should().BeFalse(
			because: "the refusal comes before any binding file is written");
	}

	private static string WorkspacePath(params string[] segments) {
		string path = WorkspaceRoot;
		foreach (string segment in segments) {
			path = Path.Combine(path, segment);
		}
		return path;
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(callInfo => BuildApplicationClientResponse(
				callInfo.ArgAt<string>(0),
				callInfo.ArgAt<string>(1)));
		_logger = Substitute.For<ILogger>();
		_workspacePathBuilder = Substitute.For<IWorkspacePathBuilder>();
		_workspacePathBuilder.RootPath.Returns(WorkspaceRoot);

		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("http://localhost/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select)
			.Returns("http://localhost/0/DataService/json/SyncReply/SelectQuery");

		containerBuilder.AddTransient(_ => _applicationClient);
		containerBuilder.AddTransient(_ => _logger);
		containerBuilder.AddTransient(_ => _workspacePathBuilder);
		containerBuilder.AddTransient(_ => serviceUrlBuilder);
		_binaryColumnTypeResolver = Substitute.For<IBindingBinaryColumnTypeResolver>();
		containerBuilder.AddTransient(_ => _binaryColumnTypeResolver);
	}

	private void ArrangeExistingSysSettingsMarks(params string[] markedColumns) {
		var columns = markedColumns.Select(column => new Dictionary<string, object> {
			["ColumnName"] = column, ["IsForceUpdate"] = true, ["IsKey"] = false
		});
		string descriptor = JsonSerializer.Serialize(new Dictionary<string, object> {
			["Descriptor"] = new Dictionary<string, object> {
				["UId"] = "dd30882b-d0c4-448c-a885-e19cd9d723de",
				["Name"] = BindingName,
				["Schema"] = new Dictionary<string, object> { ["Name"] = "SysSettings" },
				["Columns"] = columns
			}
		});
		FileSystem.AddFile(WorkspacePath("packages", PackageName, "Data", BindingName, "descriptor.json"),
			new MockFileData(descriptor));
	}

	private Dictionary<string, bool> ReadDescriptorMarks() {
		using JsonDocument descriptor = JsonDocument.Parse(FileSystem.File.ReadAllText(
			WorkspacePath("packages", PackageName, "Data", BindingName, "descriptor.json")));
		return descriptor.RootElement.GetProperty("Descriptor").GetProperty("Columns").EnumerateArray().ToDictionary(
			column => column.GetProperty("ColumnName").GetString()!,
			column => column.GetProperty("IsForceUpdate").GetBoolean());
	}

	private static CreateDataBindingOptions SysSettingsMarksOptions(string[]? forceUpdateColumns) => new() {
		PackageName = PackageName,
		SchemaName = "SysSettings",
		ValuesJson = """{"Code":"UsrTestSetting","Name":"Test setting"}""",
		ForceUpdateColumns = forceUpdateColumns
	};

	[Test]
	[Description("Writes the requested 'update on install' marks into the descriptor of a new local binding.")]
	public void Execute_Should_Write_The_Requested_Marks_Into_The_Descriptor() {
		// Arrange
		CreateDataBindingOptions options = SysSettingsMarksOptions(["Name"]);

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "marking a bound column is a supported call");
		Dictionary<string, bool> marks = ReadDescriptorMarks();
		marks["Name"].Should().BeTrue(because: "the listed column is updated on install");
		marks["Code"].Should().BeFalse(because: "a column the list omits carries no mark");
	}

	[Test]
	[Description("Replaces the marks of the existing descriptor with the requested ones and warns about the mark it cleared.")]
	public void Execute_Should_Replace_The_Descriptor_Marks_And_Warn_About_A_Cleared_One() {
		// Arrange
		ArrangeExistingSysSettingsMarks("Code");

		// Act
		int result = _command.Execute(SysSettingsMarksOptions(["Name"]));

		// Assert
		result.Should().Be(0, because: "replacing the marks of an existing binding is a supported call");
		Dictionary<string, bool> marks = ReadDescriptorMarks();
		marks["Name"].Should().BeTrue(because: "the list is the complete set of marks");
		marks["Code"].Should().BeFalse(because: "a stored mark the list omits is cleared");
		LoggedWarnings().Should().Contain(warning => warning.Contains("'Code'") && warning.Contains("on install"),
			because: "each cleared mark is named");
	}

	[Test]
	[Description("Clears every mark of the existing descriptor when force-update-columns is given as an empty value.")]
	public void Execute_Should_Clear_Every_Descriptor_Mark_When_The_List_Is_Empty() {
		// Arrange
		ArrangeExistingSysSettingsMarks("Code", "Name");

		// Act
		int result = _command.Execute(SysSettingsMarksOptions([""]));

		// Assert
		result.Should().Be(0, because: "clearing the marks is a supported call");
		ReadDescriptorMarks().Values.Should().OnlyContain(mark => !mark, because: "an empty list clears every mark");
		LoggedWarnings().Should().Contain(warning => warning.Contains("'Code'") && warning.Contains("'Name'"),
			because: "every cleared mark is named");
	}

	[Test]
	[Description("Keeps the marks of the existing descriptor when force-update-columns is omitted, instead of resetting them.")]
	public void Execute_Should_Keep_The_Descriptor_Marks_When_The_Option_Is_Omitted() {
		// Arrange
		ArrangeExistingSysSettingsMarks("Name");

		// Act
		int result = _command.Execute(SysSettingsMarksOptions(null));

		// Assert
		result.Should().Be(0, because: "regenerating a binding without marks is a supported call");
		ReadDescriptorMarks()["Name"].Should().BeTrue(because: "an omitted option keeps the stored marks");
	}

	[TestCase("Id", "key columns")]
	[TestCase("Description", "not bound")]
	[Description("Refuses force-update-columns that names the key column or a column the local binding does not carry, and writes nothing.")]
	public void Execute_Should_Refuse_A_Key_Or_Unbound_Column_In_The_Marks(string column, string reason) {
		// Arrange
		CreateDataBindingOptions options = SysSettingsMarksOptions([column]);

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "a mark on a key or an unbound column cannot be written");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains($"'{column}'") && message.Contains(reason)));
		FileSystem.Directory.Exists(WorkspacePath("packages", PackageName, "Data", BindingName)).Should().BeFalse(
			because: "the marks are checked before any file is written");
	}

	[Test]
	[Description("Refuses force-update-columns together with from-environment, which writes the stored marks as they are.")]
	public void Execute_Should_Refuse_Marks_With_From_Environment() {
		// Arrange
		CreateDataBindingOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = BindingName, FromEnvironment = true,
			ForceUpdateColumns = ["Name"]
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "an exported binding keeps its stored marks");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains("--force-update-columns")));
	}

	private static CreateDataBindingOptions BinaryBindingOptions(Dictionary<string, string>? values) => new() {
		Environment = "dev",
		PackageName = PackageName,
		SchemaName = "UsrBinaryBinding",
		ValuesJson = values is null ? null : JsonSerializer.Serialize(values)
	};

	private Guid ReadDescriptorColumnType(string bindingName, string columnName) {
		using JsonDocument descriptor = JsonDocument.Parse(FileSystem.File.ReadAllText(
			WorkspacePath("packages", PackageName, "Data", bindingName, "descriptor.json")));
		JsonElement column = descriptor.RootElement.GetProperty("Descriptor").GetProperty("Columns").EnumerateArray()
			.Single(item => item.GetProperty("ColumnName").GetString() == columnName);
		return column.GetProperty("DataTypeValueUId").GetGuid();
	}

	private IEnumerable<string> LoggedWarnings() =>
		_logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteWarning))
			.Select(call => call.GetArguments()[0]?.ToString() ?? string.Empty);

	[Test]
	[Description("Writes a binary column of designer type File with the File type identifier and the bytes of a workspace file as base64.")]
	public void Execute_Should_Write_A_File_Column_From_A_Workspace_File_With_The_Designer_Type() {
		// Arrange
		_binaryColumnTypeResolver.Resolve("UsrBinaryBinding", "UsrFile", Arg.Any<Guid>()).Returns((FileTypeUId, true));
		CreateDataBindingOptions options = BinaryBindingOptions(new Dictionary<string, string> {
			["Name"] = "Template row",
			["UsrFile"] = Path.Combine("assets", "icon.png")
		});

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a binary column filled from a workspace file is a supported value");
		ReadDescriptorColumnType("UsrBinaryBinding", "UsrFile").Should().Be(FileTypeUId,
			because: "the runtime reports File and Binary alike, so the designer type decides the identifier");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrBinaryBinding", "data.json"));
		dataJson.Should().Contain("\"Value\": \"AQID\"",
			because: "the file bytes are written as base64");
		LoggedWarnings().Should().NotContain(message => message.Contains("UsrFile"),
			because: "the designer answered, so there is nothing to warn about");
	}

	[Test]
	[Description("Falls back to the Binary type identifier with a warning when the designer schema cannot tell File from Binary.")]
	public void Execute_Should_Bind_A_Binary_Column_As_Binary_With_A_Warning_When_The_Designer_Does_Not_Answer() {
		// Arrange
		_binaryColumnTypeResolver.Resolve("UsrBinaryBinding", "UsrFile", Arg.Any<Guid>()).Returns((BinaryTypeUId, false));
		CreateDataBindingOptions options = BinaryBindingOptions(new Dictionary<string, string> {
			["Name"] = "Template row",
			["UsrFile"] = Convert.ToBase64String([7, 7])
		});

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a base64 binary value needs no designer read to be written");
		ReadDescriptorColumnType("UsrBinaryBinding", "UsrFile").Should().Be(BinaryTypeUId,
			because: "Binary is the map default for runtime 13");
		LoggedWarnings().Should().Contain(message => message.Contains("UsrFile") && message.Contains("Binary"),
			because: "the caller must know the column type was not read from the designer");
	}

	[Test]
	[Description("Refuses a binary value read from a workspace file over the binding value limit, before the file is read, naming the file and the limit.")]
	public void Execute_Should_Refuse_A_Binary_File_Over_The_Size_Limit() {
		// Arrange
		string bigFile = WorkspacePath("assets", "big.bin");
		FileSystem.File.WriteAllBytes(bigFile, new byte[SysSettingsManager.MaxBinaryValueBytes + 1]);
		_binaryColumnTypeResolver.Resolve("UsrBinaryBinding", "UsrFile", Arg.Any<Guid>()).Returns((FileTypeUId, true));
		CreateDataBindingOptions options = BinaryBindingOptions(new Dictionary<string, string> {
			["Name"] = "Template row",
			["UsrFile"] = Path.Combine("assets", "big.bin")
		});

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "a value over the limit would exhaust memory and never install");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains(bigFile) && message.Contains("10 MB")));
		FileSystem.Directory.Exists(WorkspacePath("packages", PackageName, "Data", "UsrBinaryBinding")).Should().BeFalse(
			because: "nothing is written after the refusal");
	}

	[Test]
	[Description("Refuses a binary value that names a file outside the workspace, naming the path.")]
	public void Execute_Should_Refuse_A_Binary_File_Outside_The_Workspace() {
		// Arrange
		string outsideFile = Path.Combine(Path.GetTempPath(), "outside", "icon.png");
		CreateDataBindingOptions options = BinaryBindingOptions(new Dictionary<string, string> {
			["Name"] = "Template row",
			["UsrFile"] = outsideFile
		});

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "must stay inside the workspace", "a binding reads files from its workspace only");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains(outsideFile)));
	}

	[Test]
	[Description("Refuses a binary value that names a missing workspace file, naming the path.")]
	public void Execute_Should_Refuse_A_Missing_Binary_File() {
		// Arrange
		CreateDataBindingOptions options = BinaryBindingOptions(new Dictionary<string, string> {
			["Name"] = "Template row",
			["UsrFile"] = Path.Combine("assets", "missing.docx")
		});

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "binary file was not found", "a missing file must not be written as its path text");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains("missing.docx")));
	}

	[Test]
	[Description("Skips a column of a type a binding cannot carry in template mode, with a warning that names it, and still writes the binding.")]
	public void Execute_Should_Skip_An_Unsupported_Column_With_A_Warning_In_Template_Mode() {
		// Arrange
		CreateDataBindingOptions options = BinaryBindingOptions(null);

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "template mode binds every column it can and skips the rest");
		LoggedWarnings().Should().Contain(message => message.Contains("UsrObject"),
			because: "the skipped column is named");
		string descriptor = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrBinaryBinding", "descriptor.json"));
		descriptor.Should().NotContain("UsrObject", because: "a column of an unsupported type is not bound");
		descriptor.Should().Contain("UsrFile", because: "a binary column is a supported column in template mode");
	}

	[Test]
	[Description("Still fails when explicit values name a column of a type a binding cannot carry.")]
	public void Execute_Should_Fail_When_Values_Name_An_Unsupported_Column() {
		// Arrange
		CreateDataBindingOptions options = BinaryBindingOptions(new Dictionary<string, string> {
			["Name"] = "Template row",
			["UsrObject"] = "value"
		});

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "'15'", "a column the caller asked for explicitly is not silently dropped");
	}

	[Test]
	[Description("Rejects an explicitly supplied package directory with the missing workspace marker and root-path guidance before writing binding files.")]
	public void Execute_ShouldExplainWorkspaceRoot_WhenPackageDirectoryIsSupplied() {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName,
			SchemaName = "SysSettings",
			WorkspacePath = WorkspacePath("packages", PackageName)
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "the package directory is not a workspace root");
		_logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteError))
			.Select(call => call.GetArguments()[0]?.ToString()).Should().Contain(message =>
				message != null && message.Contains(WorkspacePath("packages", PackageName, ".clio", "workspaceSettings.json"))
				&& message.Contains("not the package directory") && message.Contains("packages/<package-name>"),
				because: "the diagnostic must identify the missing marker and explain the correct argument");
		FileSystem.Directory.Exists(WorkspacePath("packages", PackageName, "Data")).Should().BeFalse(
			because: "invalid workspace input must fail before any binding output is created");
	}

	[Test]
	[Description("Includes columns requested only by localizations without inventing base-row values, and shares the generated primary key across cultures.")]
	public void Execute_ShouldIncludeLocalizationOnlyColumns_WhenValuesOmitThem() {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName, SchemaName = BindingName,
			ValuesJson = """{"Code":"UsrLocalizedSetting"}""",
			LocalizationsJson = """{"en-US":{"Name":"Setting"},"de-DE":{"Description":"Beschreibung","name":"Einstellung"}}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "localization columns do not require duplicate base values");
		string bindingPath = WorkspacePath("packages", PackageName, "Data", BindingName);
		using JsonDocument descriptor = JsonDocument.Parse(FileSystem.File.ReadAllText(Path.Combine(bindingPath, "descriptor.json")));
		JsonElement[] columns = descriptor.RootElement.GetProperty("Descriptor").GetProperty("Columns").EnumerateArray().ToArray();
		columns.Select(column => column.GetProperty("ColumnName").GetString()).Should().BeEquivalentTo(
			new[] { "Id", "Code", "Name", "Description" }, because: "the projection is the union of values and all cultures plus the key");
		string keyUid = columns.Single(column => column.GetProperty("IsKey").GetBoolean()).GetProperty("ColumnUId").GetString()!;
		using JsonDocument data = JsonDocument.Parse(FileSystem.File.ReadAllText(Path.Combine(bindingPath, "data.json")));
		JsonElement[] baseRow = data.RootElement.GetProperty("PackageData")[0].GetProperty("Row").EnumerateArray().ToArray();
		baseRow.Should().HaveCount(2, because: "localization-only columns must not introduce null or empty base values");
		string key = baseRow.Single(value => value.GetProperty("SchemaColumnUId").GetString() == keyUid).GetProperty("Value").GetString()!;
		foreach (string culture in new[] { "en-US", "de-DE" }) {
			using JsonDocument localized = JsonDocument.Parse(FileSystem.File.ReadAllText(Path.Combine(bindingPath, "Localization", $"data.{culture}.json")));
			localized.RootElement.GetProperty("PackageData")[0].GetProperty("Row")[0].GetProperty("Value").GetString()
				.Should().Be(key, because: "each culture must reference the generated base-row identity");
		}
	}

	[TestCase("{", "{}")]
	[TestCase("{}", "{")]
	[TestCase("{\"Unknown\":1}", "{}")]
	[TestCase("{\"Code\":\"Changed\"}", "{\"en-US\":{\"Name\":\"Valid first culture\"},\"de-DE\":{\"Unknown\":\"Invalid\"}}")]
	[TestCase("{\"Code\":\"Changed\"}", "{\"en-US\":{\"IsPersonal\":true}}")]
	[Description("Rejects invalid values or localizations without creating a partial binding or modifying any existing binding files.")]
	public void Execute_ShouldPreserveArtifacts_WhenInputValidationFails(string values, string localizations) {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName, SchemaName = BindingName,
			ValuesJson = values, LocalizationsJson = localizations
		};
		string bindingPath = WorkspacePath("packages", PackageName, "Data", BindingName);

		// Act
		int newResult = _command.Execute(options);

		// Assert
		newResult.Should().Be(1, because: "invalid input must be rejected");
		FileSystem.Directory.Exists(bindingPath).Should().BeFalse(because: "validation must finish before creating the binding directory");

		// Arrange
		FileSystem.AddFile(Path.Combine(bindingPath, "descriptor.json"), new MockFileData("""{"Descriptor":{"UId":"dd30882b-d0c4-448c-a885-e19cd9d723de","Schema":{"Name":"SysSettings"}}}"""));
		FileSystem.AddFile(Path.Combine(bindingPath, "data.json"), new MockFileData("original data"));
		FileSystem.AddFile(Path.Combine(bindingPath, "filter.json"), new MockFileData("original filter"));
		FileSystem.AddFile(Path.Combine(bindingPath, "Localization", "data.fr-FR.json"), new MockFileData("original localization"));
		Dictionary<string, string> original = FileSystem.Directory.GetFiles(bindingPath, "*", SearchOption.AllDirectories)
			.ToDictionary(path => path, path => FileSystem.File.ReadAllText(path));

		// Act
		int existingResult = _command.Execute(options);

		// Assert
		existingResult.Should().Be(1, because: "regeneration must reject the same invalid input");
		FileSystem.Directory.GetFiles(bindingPath, "*", SearchOption.AllDirectories).ToDictionary(path => path, path => FileSystem.File.ReadAllText(path))
			.Should().BeEquivalentTo(original, because: "failed regeneration must preserve every file and its exact content");
	}

	[Test]
	[Description("Creates descriptor, data, filter, and default localization files for a built-in templated schema without requiring Creatio access.")]
	public void Execute_Should_Create_Template_Files_From_Offline_Template_When_Values_Are_Not_Provided() {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName,
			SchemaName = "SysSettings"
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "template generation should succeed for a valid workspace package and runtime schema");
		FileSystem.FileExists(WorkspacePath("packages", PackageName, "Data", BindingName, "descriptor.json")).Should().BeTrue(
			because: "create-data-binding should write the descriptor file");
		FileSystem.FileExists(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json")).Should().BeTrue(
			because: "create-data-binding should write the package data file");
		FileSystem.FileExists(WorkspacePath("packages", PackageName, "Data", BindingName, "filter.json")).Should().BeTrue(
			because: "create-data-binding should always create filter.json");
		FileSystem.FileExists(WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.en-US.json")).Should().BeTrue(
			because: "template mode should scaffold the default localization file");

		string descriptorJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "descriptor.json"));
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json"));
		descriptorJson.Should().Contain("\"Name\": \"SysSettings\"",
			because: "the generated descriptor should use the default binding folder name");
		descriptorJson.Should().Contain("\"ColumnName\": \"ReferenceSchemaUId\"",
			because: "template mode should include all columns defined by the built-in template metadata");
		descriptorJson.Should().Contain("\"ColumnName\": \"IsSSPAvailable\"",
			because: "template mode should include all columns defined by the built-in template metadata");
		descriptorJson.Should().Contain("\"UId\": \"27aeadd6-d508-4572-8061-5b55b667c902\"",
			because: "the generated descriptor should use the built-in template schema identity");
		descriptorJson.Should().NotContain("\"ColumnName\": \"CreatedOn\"",
			because: "offline template mode should not depend on runtime-only mock columns");
		dataJson.Should().Contain("\"SchemaColumnUId\": \"ae0e45ca-c495-4fe7-a39d-3ab7278e1617\"",
			because: "template mode should include the primary key column row entry");
		dataJson.Should().Contain("\"Value\": \"\"",
			because: "template mode should create empty placeholder values");
		FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "filter.json")).Should().BeEmpty(
			because: "filter.json should be created as an empty file");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("Creates a binding from explicit values and localizations using the built-in template metadata, auto-generating a GUID primary key when the payload omits it while keeping only the requested columns plus the primary key in the descriptor and data files.")]
	public void Execute_Should_Create_Binding_From_Explicit_Values() {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName,
			SchemaName = "SysSettings",
			ValuesJson = """{"Code":"UsrTestSetting","Name":"Test setting"}""",
			LocalizationsJson = """{"ru-RU":{"Name":"Тестовая настройка"}}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "explicit row generation should succeed for known columns");
		string descriptorJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "descriptor.json"));
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json"));
		string localizationJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.ru-RU.json"));
		string? generatedId = null;
		foreach (JsonElement rowValue in JsonDocument.Parse(dataJson).RootElement.GetProperty("PackageData")[0].GetProperty("Row").EnumerateArray()) {
			if (rowValue.GetProperty("SchemaColumnUId").GetString() == "ae0e45ca-c495-4fe7-a39d-3ab7278e1617") {
				generatedId = rowValue.GetProperty("Value").GetString();
				break;
			}
		}
		string? localizedName = JsonDocument.Parse(localizationJson)
			.RootElement.GetProperty("PackageData")[0]
			.GetProperty("Row")[1]
			.GetProperty("Value")
			.GetString();

		descriptorJson.Should().Contain("\"ColumnName\": \"Id\"",
			because: "the explicit descriptor should still include the primary key column");
		descriptorJson.Should().Contain("\"ColumnName\": \"Code\"",
			because: "the explicit descriptor should include requested business columns");
		descriptorJson.Should().Contain("\"ColumnName\": \"Name\"",
			because: "the explicit descriptor should include requested business columns");
		descriptorJson.Should().NotContain("\"ColumnName\": \"CreatedOn\"",
			because: "explicit value mode should not silently add unrelated runtime schema columns");
		Guid.TryParse(generatedId, out _).Should().BeTrue(
			because: "create-data-binding should auto-generate a GUID primary key when the values payload omits it");
		dataJson.Should().Contain("UsrTestSetting",
			because: "the row payload should preserve provided values");
		localizedName.Should().Be("Тестовая настройка",
			because: "provided localized values should be written to the culture-specific file");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("Rejects payload columns that are not present in the built-in template instead of writing a partially invalid binding.")]
	public void Execute_Should_Fail_When_Values_Contain_Unknown_Column() {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName,
			SchemaName = "SysSettings",
			ValuesJson = """{"Id":"4f41bcc2-7ed0-45e8-a1fd-474918966d15","Missing":"x"}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "unknown runtime schema columns should be rejected before files are written");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("Column 'Missing'")));
	}

	[Test]
	[Description("Creates a SysModule binding from the built-in offline template and preserves the checked-in image data-type identifiers for Image16 and Image20 without calling Creatio.")]
	public void Execute_Should_Create_SysModule_Template_With_Image_DataType_Guids() {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName,
			SchemaName = "SysModule"
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "the built-in SysModule template should allow offline binding creation");
		string descriptorJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "SysModule", "descriptor.json"));
		descriptorJson.Should().Contain("\"ColumnName\": \"Image16\"",
			because: "the SysModule template should include the small image column");
		descriptorJson.Should().Contain("\"ColumnName\": \"Image20\"",
			because: "the SysModule template should include the medium image column");
		descriptorJson.Should().Contain("\"DataTypeValueUId\": \"fa6e6e49-b996-475e-a77e-73904e4c5a88\"",
			because: "Image16 and Image20 must keep the filesystem-compatible image-content data type identifier from the checked-in binding");
		descriptorJson.Should().Contain("\"DataTypeValueUId\": \"b039feb0-ee7c-4884-8aa6-d6d45d84316f\"",
			because: "Logo and Image32 must keep the checked-in image-reference data type identifier from the checked-in binding");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("Writes the caller-provided DisplayValue for generic runtime lookup columns when create-data-binding receives the structured object payload shape.")]
	public void Execute_Should_Write_Caller_Provided_DisplayValue_For_Runtime_Lookup_Columns() {
		// Arrange
		CreateDataBindingOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "UsrLookupBinding",
			ValuesJson =
				"""{"Name":"Lookup row","StatusId":{"value":"b659d704-3955-e011-981f-00155d043204","displayValue":"Provided status"}}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "structured lookup payloads with explicit displayValue should be accepted");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrLookupBinding", "data.json"));
		dataJson.Should().Contain("\"DisplayValue\": \"Provided status\"",
			because: "lookup columns should preserve the caller-supplied display value");
		string descriptorJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrLookupBinding", "descriptor.json"));
		descriptorJson.Should().NotContain("ReferenceSchemaName",
			because: "the platform descriptor reader rejects generator-only lookup hints");
		dataJson.Should().Contain("b659d704-3955-e011-981f-00155d043204",
			because: "excluding the lookup hint must preserve the referenced row identity");
	}

	[Test]
	[Description("Resolves DisplayValue from Creatio for lookup columns during create-data-binding when the caller supplies only the lookup identifier and runtime access is available.")]
	public void Execute_Should_Resolve_DisplayValue_For_Lookup_Columns_When_Runtime_Access_Is_Available() {
		// Arrange
		CreateDataBindingOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "UsrLookupBinding",
			ValuesJson =
				"""{"Name":"Lookup row","StatusId":"5d4f7d77-286a-4f02-9fa0-4cb4d1c0d111"}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "create-data-binding should backfill display values when the runtime schema and select query are available");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrLookupBinding", "data.json"));
		dataJson.Should().Contain("\"DisplayValue\": \"Resolved status\"",
			because: "lookup rows should serialize the resolved display text alongside the identifier");
	}

	[Test]
	[Description("Base64-encodes a local file path when create-data-binding writes a generic runtime image-content column instead of requiring the caller to supply an already encoded string.")]
	public void Execute_Should_Encode_Image_File_For_Runtime_Image_Content_Column() {
		// Arrange
		CreateDataBindingOptions options = ImageBindingOptions(Path.Combine("assets", "icon.png"));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "create-data-binding should accept a local image file path for runtime image-content columns");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrImageBinding", "data.json"));
		dataJson.Should().Contain("\"SchemaColumnUId\": \"66666666-6666-6666-6666-666666666666\"",
			because: "the selected image-content column should be written to the row payload");
		dataJson.Should().Contain("\"Value\": \"AQID\"",
			because: "the command should base64-encode the file bytes for image-content values");
		ReadDescriptorColumnType("UsrImageBinding", "UsrImage").Should().Be(ImageContentTypeUId,
			because: "runtime type 14 maps to ImageContent by itself, so this column needs no designer read");
		_binaryColumnTypeResolver.DidNotReceiveWithAnyArgs().Resolve(default!, default!, default);
	}

	[Test]
	[Description("Requires --environment or --uri for schemas that are not covered by the built-in offline template catalog.")]
	public void Execute_Should_Fail_Without_Environment_For_NonTemplated_Schema() {
		// Arrange
		CreateDataBindingOptions options = new() {
			PackageName = PackageName,
			SchemaName = "UsrOfflineOnly"
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "non-templated schemas still need a runtime schema source from Creatio");
		_logger.Received(1).WriteError("create-data-binding requires --environment or --uri.");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("Parses the lowercase --environment alias for create-data-binding so the CLI contract matches the documented command plan instead of relying on the legacy inherited long option name.")]
	public void Parse_Should_Map_Lowercase_Environment_Alias() {
		// Arrange
		string[] arguments = [
			"--environment", "dev",
			"--package", PackageName,
			"--schema", "SysSettings"
		];
		CreateDataBindingOptions? parsedOptions = null;

		// Act
		ParserResult<CreateDataBindingOptions> parseResult = Parser.Default.ParseArguments<CreateDataBindingOptions>(arguments)
			.WithParsed(result => parsedOptions = result);

		// Assert
		parseResult.Tag.Should().Be(ParserResultType.Parsed,
			because: "the documented lowercase --environment alias should be accepted by the command-line parser");
		parsedOptions.Should().NotBeNull(
			because: "a successful parse should produce create-data-binding options");
		parsedOptions!.Environment.Should().Be("dev",
			because: "the lowercase alias should populate the inherited environment option used by command execution");
	}

	private const string SchemaResponseJson = """
	{
	  "schema": {
	    "columns": {
	      "Items": {
	        "ae0e45ca-c495-4fe7-a39d-3ab7278e1617": {
	          "uId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	          "name": "Id",
	          "dataValueType": 0
	        },
	        "e80190a5-03b2-4095-90f7-a193a960adee": {
	          "uId": "e80190a5-03b2-4095-90f7-a193a960adee",
	          "name": "CreatedOn",
	          "dataValueType": 7
	        },
	        "736c30a7-c0ec-4fa9-b034-2552b319b633": {
	          "uId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
	          "name": "Name",
	          "dataValueType": 28
	        },
	        "13aad544-ec30-4e76-a373-f0cff3202e24": {
	          "uId": "13aad544-ec30-4e76-a373-f0cff3202e24",
	          "name": "Code",
	          "dataValueType": 27
	        }
	      }
	    },
	    "primaryColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	    "uId": "27aeadd6-d508-4572-8061-5b55b667c902",
	    "name": "SysSettings"
	  },
	  "success": true
	}
	""";

	private const string LookupBindingSchemaResponseJson = """
	{
	  "schema": {
	    "columns": {
	      "Items": {
	        "ae0e45ca-c495-4fe7-a39d-3ab7278e1617": {
	          "uId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	          "name": "Id",
	          "dataValueType": 0
	        },
	        "736c30a7-c0ec-4fa9-b034-2552b319b633": {
	          "uId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
	          "name": "Name",
	          "dataValueType": 28
	        },
	        "11111111-1111-1111-1111-111111111111": {
	          "uId": "11111111-1111-1111-1111-111111111111",
	          "name": "StatusId",
	          "dataValueType": 10,
	          "referenceSchemaName": "UsrStatus"
	        }
	      }
	    },
	    "primaryColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	    "uId": "22222222-2222-2222-2222-222222222222",
	    "name": "UsrLookupBinding"
	  },
	  "success": true
	}
	""";

	private const string BinaryBindingSchemaResponseJson = """
	{
	  "schema": {
	    "columns": {
	      "Items": {
	        "ae0e45ca-c495-4fe7-a39d-3ab7278e1617": {
	          "uId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	          "name": "Id",
	          "dataValueType": 0
	        },
	        "736c30a7-c0ec-4fa9-b034-2552b319b633": {
	          "uId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
	          "name": "Name",
	          "dataValueType": 28
	        },
	        "88888888-8888-8888-8888-888888888888": {
	          "uId": "88888888-8888-8888-8888-888888888888",
	          "name": "UsrFile",
	          "dataValueType": 13
	        },
	        "99999999-9999-9999-9999-999999999999": {
	          "uId": "99999999-9999-9999-9999-999999999999",
	          "name": "UsrObject",
	          "dataValueType": 15
	        }
	      }
	    },
	    "primaryColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	    "uId": "12121212-1212-1212-1212-121212121212",
	    "name": "UsrBinaryBinding"
	  },
	  "success": true
	}
	""";

	private const string ImageBindingSchemaResponseJson = """
	{
	  "schema": {
	    "columns": {
	      "Items": {
	        "ae0e45ca-c495-4fe7-a39d-3ab7278e1617": {
	          "uId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	          "name": "Id",
	          "dataValueType": 0
	        },
	        "736c30a7-c0ec-4fa9-b034-2552b319b633": {
	          "uId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
	          "name": "Name",
	          "dataValueType": 28
	        },
	        "66666666-6666-6666-6666-666666666666": {
	          "uId": "66666666-6666-6666-6666-666666666666",
	          "name": "UsrImage",
	          "dataValueType": 14
	        }
	      }
	    },
	    "primaryColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	    "uId": "77777777-7777-7777-7777-777777777777",
	    "name": "UsrImageBinding"
	  },
	  "success": true
	}
	""";

	private const string StatusSchemaResponseJson = """
	{
	  "schema": {
	    "columns": {
	      "Items": {
	        "33333333-3333-3333-3333-333333333333": {
	          "uId": "33333333-3333-3333-3333-333333333333",
	          "name": "Id",
	          "dataValueType": 0
	        },
	        "44444444-4444-4444-4444-444444444444": {
	          "uId": "44444444-4444-4444-4444-444444444444",
	          "name": "Name",
	          "dataValueType": 28
	        }
	      }
	    },
	    "primaryColumnUId": "33333333-3333-3333-3333-333333333333",
	    "primaryDisplayColumnName": "Name",
	    "uId": "55555555-5555-5555-5555-555555555555",
	    "name": "UsrStatus"
	  },
	  "success": true
	}
	""";

	private const string StatusSelectResponseJson = """
	{
	  "rows": [
	    {
	      "Name": "Resolved status"
	    }
	  ]
	}
	""";

	private static string BuildApplicationClientResponse(string url, string requestBody) {
		if (url.Contains("SelectQuery", StringComparison.Ordinal) &&
			requestBody.Contains("\"rootSchemaName\": \"UsrStatus\"", StringComparison.Ordinal)) {
			return StatusSelectResponseJson;
		}

		if (requestBody.Contains("\"Name\":\"UsrLookupBinding\"", StringComparison.Ordinal)) {
			return LookupBindingSchemaResponseJson;
		}

		if (requestBody.Contains("\"Name\":\"UsrImageBinding\"", StringComparison.Ordinal)) {
			return ImageBindingSchemaResponseJson;
		}

		if (requestBody.Contains("\"Name\":\"UsrBinaryBinding\"", StringComparison.Ordinal)) {
			return BinaryBindingSchemaResponseJson;
		}

		if (requestBody.Contains("\"Name\":\"UsrStatus\"", StringComparison.Ordinal)) {
			return StatusSchemaResponseJson;
		}

		return SchemaResponseJson;
	}
}

[TestFixture]
internal sealed class AddDataBindingRowCommandTests : BaseCommandTests<AddDataBindingRowOptions> {
	private static readonly string WorkspaceRoot = Path.Combine(Path.GetTempPath(), $"clio-add-data-binding-row-command-{Guid.NewGuid():N}");
	private const string PackageName = "TestPkg";
	private const string BindingName = "SysSettings";

	private AddDataBindingRowCommand _command = null!;
	private ILogger _logger = null!;
	private IWorkspacePathBuilder _workspacePathBuilder = null!;

	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<AddDataBindingRowCommand>();
	}

	public override void TearDown() {
		base.TearDown();
		_logger.ClearReceivedCalls();
		_workspacePathBuilder.ClearReceivedCalls();
	}

	protected override MockFileSystem CreateFs() {
		return new MockFileSystem(new Dictionary<string, MockFileData> {
			[WorkspacePath(".clio", "workspaceSettings.json")] = new("{}"),
			[WorkspacePath("packages", PackageName, "descriptor.json")] = new("{}"),
			[WorkspacePath("assets", "icon.png")] = new(new byte[] { 1, 2, 3 }),
			[WorkspacePath("packages", PackageName, "Data", BindingName, "descriptor.json")] = new("""
			{
			  "Descriptor": {
			    "UId": "c653d44c-9c7c-125d-e269-b9257b353ff9",
			    "Name": "SysSettings",
			    "InstallType": 0,
			    "Schema": {
			      "UId": "27aeadd6-d508-4572-8061-5b55b667c902",
			      "Name": "SysSettings"
			    },
			    "Columns": [
			      {
			        "ColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			        "IsForceUpdate": false,
			        "IsKey": true,
			        "ColumnName": "Id",
			        "DataTypeValueUId": "23018567-a13c-4320-8687-fd6f9e3699bd"
			      },
			      {
			        "ColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			        "IsForceUpdate": false,
			        "IsKey": false,
			        "ColumnName": "Name",
			        "DataTypeValueUId": "ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd"
			      }
			    ]
			  }
			}
			"""),
			[WorkspacePath("packages", PackageName, "Data", BindingName, "data.json")] = new("""
			{
			  "PackageData": [
			    {
			      "Row": [
			        {
			          "SchemaColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			          "Value": "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
			        },
			        {
			          "SchemaColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			          "Value": "Old name"
			        }
			      ]
			    }
			  ]
			}
			"""),
			[WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.en-US.json")] = new("""
			{
			  "PackageData": [
			    {
			      "Row": [
			        {
			          "SchemaColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			          "ColumnName": "Id",
			          "Value": "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
			        },
			        {
			          "SchemaColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			          "ColumnName": "Name",
			          "Value": "Old name"
			        }
			      ]
			    }
			  ]
			}
			""")
			,
			[WorkspacePath("packages", PackageName, "Data", "UsrImageBinding", "descriptor.json")] = new("""
			{
			  "Descriptor": {
			    "UId": "0c75996c-164e-af1b-81c9-c0fa2c3ab0ab",
			    "Name": "UsrImageBinding",
			    "InstallType": 0,
			    "Schema": {
			      "UId": "77777777-7777-7777-7777-777777777777",
			      "Name": "UsrImageBinding"
			    },
			    "Columns": [
			      {
			        "ColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			        "IsForceUpdate": false,
			        "IsKey": true,
			        "ColumnName": "Id",
			        "DataTypeValueUId": "23018567-a13c-4320-8687-fd6f9e3699bd"
			      },
			      {
			        "ColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			        "IsForceUpdate": false,
			        "IsKey": false,
			        "ColumnName": "Name",
			        "DataTypeValueUId": "ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd"
			      },
			      {
			        "ColumnUId": "66666666-6666-6666-6666-666666666666",
			        "IsForceUpdate": false,
			        "IsKey": false,
			        "ColumnName": "UsrImage",
			        "DataTypeValueUId": "fa6e6e49-b996-475e-a77e-73904e4c5a88"
			      }
			    ]
			  }
			}
			"""),
			[WorkspacePath("packages", PackageName, "Data", "UsrImageBinding", "data.json")] = new("""
			{
			  "PackageData": []
			}
			"""),
			[WorkspacePath("packages", PackageName, "Data", "UsrLookupBinding", "descriptor.json")] = new("""
			{
			  "Descriptor": {
			    "UId": "0c75996c-164e-af1b-81c9-c0fa2c3ab0ac",
			    "Name": "UsrLookupBinding",
			    "InstallType": 0,
			    "Schema": {
			      "UId": "22222222-2222-2222-2222-222222222222",
			      "Name": "UsrLookupBinding"
			    },
			    "Columns": [
			      {
			        "ColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			        "IsForceUpdate": false,
			        "IsKey": true,
			        "ColumnName": "Id",
			        "DataTypeValueUId": "23018567-a13c-4320-8687-fd6f9e3699bd"
			      },
			      {
			        "ColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			        "IsForceUpdate": false,
			        "IsKey": false,
			        "ColumnName": "Name",
			        "DataTypeValueUId": "ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd"
			      },
			      {
			        "ColumnUId": "11111111-1111-1111-1111-111111111111",
			        "IsForceUpdate": false,
			        "IsKey": false,
			        "ColumnName": "StatusId",
			        "DataTypeValueUId": "b295071f-7ea9-4e62-8d1a-919bf3732ff2"
			      }
			    ]
			  }
			}
			"""),
			[WorkspacePath("packages", PackageName, "Data", "UsrLookupBinding", "data.json")] = new("""
			{
			  "PackageData": []
			}
			""")
		}, WorkspaceRoot);
	}

	private static string WorkspacePath(params string[] segments) {
		string path = WorkspaceRoot;
		foreach (string segment in segments) {
			path = Path.Combine(path, segment);
		}
		return path;
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_logger = Substitute.For<ILogger>();
		_workspacePathBuilder = Substitute.For<IWorkspacePathBuilder>();
		_workspacePathBuilder.RootPath.Returns(WorkspaceRoot);

		containerBuilder.AddTransient(_ => _logger);
		containerBuilder.AddTransient(_ => _workspacePathBuilder);
	}

	[Test]
	[Description("Replaces the existing row that has the same primary-key value instead of appending a duplicate row.")]
	public void Execute_Should_Upsert_Row_By_Primary_Key() {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName,
			BindingName = BindingName,
			ValuesJson = """{"Id":"4f41bcc2-7ed0-45e8-a1fd-474918966d15","Name":"New name"}""",
			LocalizationsJson = """{"en-US":{"Name":"Localized name"}}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "add-data-binding-row should replace existing rows when the primary key already exists");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json"));
		string localizationJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.en-US.json"));
		dataJson.Should().Contain("New name",
			because: "the existing binding row should be updated with the new payload");
		dataJson.Should().NotContain("Old name",
			because: "upsert should replace the previous row instead of appending a second row");
		localizationJson.Should().Contain("Localized name",
			because: "culture-specific rows should be updated together with the main data row");
	}

	[Test]
	[Description("Generates a GUID primary key for add-data-binding-row when the payload omits it, then appends the new row to the binding data file.")]
	public void Execute_Should_Generate_Primary_Key_When_Adding_Row_Without_Id() {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName,
			BindingName = BindingName,
			ValuesJson = """{"Name":"Generated key row"}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "add-data-binding-row should generate a GUID primary key when the descriptor primary key is omitted");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json"));
		dataJson.Should().Contain("Generated key row",
			because: "the newly added row should preserve the requested business-column payload");
		int guidCount = 0;
		foreach (JsonElement row in JsonDocument.Parse(dataJson).RootElement.GetProperty("PackageData").EnumerateArray()) {
			foreach (JsonElement rowValue in row.GetProperty("Row").EnumerateArray()) {
				if (rowValue.GetProperty("SchemaColumnUId").GetString() == "ae0e45ca-c495-4fe7-a39d-3ab7278e1617") {
					Guid.TryParse(rowValue.GetProperty("Value").GetString(), out _).Should().BeTrue(
						because: "every row should keep a valid GUID primary key after add-data-binding-row completes");
					guidCount++;
				}
			}
		}
		guidCount.Should().Be(2,
			because: "the command should append one additional keyed row rather than dropping the existing one");
	}

	[Test]
	[Description("Treats a null primary key in add-data-binding-row as missing and generates a GUID instead of writing an empty key.")]
	public void Execute_Should_Generate_Primary_Key_When_Adding_Row_With_Null_Id() {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName,
			BindingName = BindingName,
			ValuesJson = """{"Id":null,"Name":"Null key row"}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a null GUID primary key should be treated as missing and regenerated");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json"));
		dataJson.Should().Contain("Null key row",
			because: "the row payload should still be written after the generated key is injected");
		dataJson.Should().NotContain("\"Value\": null",
			because: "the primary key should not be serialized as a null value");
	}

	[Test]
	[Description("Base64-encodes a local file path when add-data-binding-row writes a generic image-content column instead of requiring a pre-encoded string.")]
	public void Execute_Should_Encode_Image_File_For_Image_Content_Column() {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName,
			BindingName = "UsrImageBinding",
			ValuesJson = JsonSerializer.Serialize(new Dictionary<string, string> {
				["Name"] = "UsrImageBinding row",
				["UsrImage"] = Path.Combine("assets", "icon.png")
			})
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "add-data-binding-row should accept a local image file path for image-content columns");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrImageBinding", "data.json"));
		dataJson.Should().Contain("\"Value\": \"AQID\"",
			because: "the command should base64-encode the file bytes before writing the binding row");
	}

	[Test]
	[Description("Writes caller-provided DisplayValue for local lookup columns when add-data-binding-row receives the structured object payload shape.")]
	public void Execute_Should_Write_Caller_Provided_DisplayValue_For_Local_Lookup_Columns() {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName,
			BindingName = "UsrLookupBinding",
			ValuesJson =
				"""{"Name":"Lookup row","StatusId":{"value":"b659d704-3955-e011-981f-00155d043204","displayValue":"Status display"}}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "local add-data-binding-row should keep explicit display values for lookup columns");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "UsrLookupBinding", "data.json"));
		dataJson.Should().Contain("\"DisplayValue\": \"Status display\"",
			because: "lookup rows should serialize the provided display text");
	}

	[Test]
	[Description("Rejects non-null local lookup payloads without DisplayValue during add-data-binding-row because the command works only from local binding files and cannot resolve display text remotely.")]
	public void Execute_Should_Fail_When_Local_Lookup_DisplayValue_Is_Missing() {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName,
			BindingName = "UsrLookupBinding",
			ValuesJson = """{"Name":"Lookup row","StatusId":"b659d704-3955-e011-981f-00155d043204"}"""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "local add-data-binding-row cannot infer lookup display text from the descriptor alone");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("StatusId") &&
			message.Contains("requires displayValue")));
	}

	private void AssertRefused(int result, string expectedMessagePart, string because) =>
		DataBindingRefusedInput.AssertRefused(_logger, result, expectedMessagePart, because);

	private int ExecuteAndSnapshot(AddDataBindingRowOptions options, out Dictionary<string, string> before) {
		before = DataBindingRefusedInput.Snapshot(FileSystem);
		return _command.Execute(options);
	}

	[TestCaseSource(typeof(DataBindingRefusedInput), nameof(DataBindingRefusedInput.NameCases), new object[] { false })]
	[Description("Refuses a package or binding name that is not a plain folder name before reading or writing any file, so data.json is never rewritten in another folder.")]
	public void Execute_ShouldRefuseName_WhenItIsNotAPlainFolderName(string argument, string value) {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = argument == "package" ? value : PackageName,
			BindingName = argument == "binding" ? value : BindingName,
			ValuesJson = """{"Name":"Row"}"""
		};

		// Act
		int result = ExecuteAndSnapshot(options, out Dictionary<string, string> before);

		// Assert
		AssertRefused(result, "is not a plain folder name", "the name becomes a folder under the workspace packages folder");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "a refused name must not change any file");
	}

	[TestCaseSource(typeof(DataBindingRefusedInput), nameof(DataBindingRefusedInput.NotCultureNames))]
	[Description("Refuses a localization key that is not a culture name before data.json is written, so an existing JSON file elsewhere is never read and replaced.")]
	public void Execute_ShouldRefuseLocalizationCulture_WhenItIsNotACultureName(string culture) {
		// Arrange
		FileSystem.AddFile(DataBindingRefusedInput.OutsideVictimPath, new MockFileData("""{"PackageData":[]}"""));
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName, BindingName = BindingName,
			ValuesJson = """{"Name":"Row"}""",
			LocalizationsJson = DataBindingRefusedInput.LocalizationsFor(culture)
		};

		// Act
		int result = ExecuteAndSnapshot(options, out Dictionary<string, string> before);

		// Assert
		AssertRefused(result, "is not a culture name", "the culture key becomes part of a file name");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "neither data.json nor a file outside the binding may change");
	}

	[TestCase("data.json", null)]
	[TestCase("Localization", "data.de-DE.json")]
	[Description("Refuses data.json or a culture file that is a symbolic link out of the workspace before anything is written, so the row is not merged into the link's target.")]
	public void Execute_ShouldRefuseBindingFile_WhenItIsASymbolicLink(string folderOrFile, string? cultureFile) {
		// Arrange
		FileSystem.AddFile(DataBindingRefusedInput.OutsideVictimPath, new MockFileData("""{"PackageData":[]}"""));
		string linkPath = cultureFile is null
			? WorkspacePath("packages", PackageName, "Data", BindingName, folderOrFile)
			: WorkspacePath("packages", PackageName, "Data", BindingName, folderOrFile, cultureFile);
		FileSystem.File.Delete(linkPath);
		FileSystem.File.CreateSymbolicLink(linkPath, DataBindingRefusedInput.OutsideVictimPath);
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName, BindingName = BindingName,
			ValuesJson = """{"Name":"Row"}""",
			LocalizationsJson = """{"de-DE":{"Name":"Zeile"}}"""
		};

		// Act
		int result = ExecuteAndSnapshot(options, out Dictionary<string, string> before);

		// Assert
		AssertRefused(result, "symbolic link", "a write through the link would land outside the workspace");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "the refusal comes before data.json or any culture file is written");
	}

	[Test]
	[Description("Refuses a localized image path outside the workspace before data.json is written, so a refused culture value leaves no half-applied row behind.")]
	public void Execute_ShouldRefuseLocalizedImagePath_BeforeDataJsonIsWritten() {
		// Arrange
		AddDataBindingRowOptions options = new() {
			PackageName = PackageName, BindingName = "UsrImageBinding",
			ValuesJson = """{"Name":"Row"}""",
			LocalizationsJson = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string>> {
				["en-US"] = new() { ["UsrImage"] = Path.Combine(Path.GetTempPath(), "outside", "missing.png") }
			})
		};

		// Act
		int result = ExecuteAndSnapshot(options, out Dictionary<string, string> before);

		// Assert
		AssertRefused(result, "Image file path must stay inside the workspace", "the localized value is a path outside the workspace");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "every localized value is converted before data.json is written");
	}
}

[TestFixture]
internal sealed class RemoveDataBindingRowCommandTests : BaseCommandTests<RemoveDataBindingRowOptions> {
	private static readonly string WorkspaceRoot = Path.Combine(Path.GetTempPath(), $"clio-remove-data-binding-row-command-{Guid.NewGuid():N}");
	private const string PackageName = "TestPkg";
	private const string BindingName = "SysSettings";

	private RemoveDataBindingRowCommand _command = null!;
	private ILogger _logger = null!;
	private IWorkspacePathBuilder _workspacePathBuilder = null!;

	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<RemoveDataBindingRowCommand>();
	}

	public override void TearDown() {
		base.TearDown();
		_logger.ClearReceivedCalls();
		_workspacePathBuilder.ClearReceivedCalls();
	}

	protected override MockFileSystem CreateFs() {
		return new MockFileSystem(new Dictionary<string, MockFileData> {
			[WorkspacePath(".clio", "workspaceSettings.json")] = new("{}"),
			[WorkspacePath("packages", PackageName, "descriptor.json")] = new("{}"),
			[WorkspacePath("packages", PackageName, "Data", BindingName, "descriptor.json")] = new("""
			{
			  "Descriptor": {
			    "UId": "c653d44c-9c7c-125d-e269-b9257b353ff9",
			    "Name": "SysSettings",
			    "InstallType": 0,
			    "Schema": {
			      "UId": "27aeadd6-d508-4572-8061-5b55b667c902",
			      "Name": "SysSettings"
			    },
			    "Columns": [
			      {
			        "ColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			        "IsForceUpdate": false,
			        "IsKey": true,
			        "ColumnName": "Id",
			        "DataTypeValueUId": "23018567-a13c-4320-8687-fd6f9e3699bd"
			      },
			      {
			        "ColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			        "IsForceUpdate": false,
			        "IsKey": false,
			        "ColumnName": "Name",
			        "DataTypeValueUId": "ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd"
			      }
			    ]
			  }
			}
			"""),
			[WorkspacePath("packages", PackageName, "Data", BindingName, "data.json")] = new("""
			{
			  "PackageData": [
			    {
			      "Row": [
			        {
			          "SchemaColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			          "Value": "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
			        },
			        {
			          "SchemaColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			          "Value": "Old name"
			        }
			      ]
			    }
			  ]
			}
			"""),
			[WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.en-US.json")] = new("""
			{
			  "PackageData": [
			    {
			      "Row": [
			        {
			          "SchemaColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
			          "ColumnName": "Id",
			          "Value": "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
			        },
			        {
			          "SchemaColumnUId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
			          "ColumnName": "Name",
			          "Value": "Old name"
			        }
			      ]
			    }
			  ]
			}
			""")
		}, WorkspaceRoot);
	}

	private static string WorkspacePath(params string[] segments) {
		string path = WorkspaceRoot;
		foreach (string segment in segments) {
			path = Path.Combine(path, segment);
		}
		return path;
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_logger = Substitute.For<ILogger>();
		_workspacePathBuilder = Substitute.For<IWorkspacePathBuilder>();
		_workspacePathBuilder.RootPath.Returns(WorkspaceRoot);

		containerBuilder.AddTransient(_ => _logger);
		containerBuilder.AddTransient(_ => _workspacePathBuilder);
	}

	[Test]
	[Description("Deletes the matching row from both the main data file and every localization file that carries the same primary key.")]
	public void Execute_Should_Remove_Row_And_Localizations() {
		// Arrange
		RemoveDataBindingRowOptions options = new() {
			PackageName = PackageName,
			BindingName = BindingName,
			KeyValue = "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "remove-data-binding-row should delete rows that match the supplied primary key");
		string dataJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "data.json"));
		string localizationJson = FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.en-US.json"));
		dataJson.Should().NotContain("4f41bcc2-7ed0-45e8-a1fd-474918966d15",
			because: "the main data file should no longer contain the removed primary-key row");
		localizationJson.Should().NotContain("Old name",
			because: "localized rows for the removed primary key should be deleted too");
	}

	private void AssertRefused(int result, string expectedMessagePart, string because) =>
		DataBindingRefusedInput.AssertRefused(_logger, result, expectedMessagePart, because);

	[TestCaseSource(typeof(DataBindingRefusedInput), nameof(DataBindingRefusedInput.NameCases), new object[] { false })]
	[Description("Refuses a package or binding name that is not a plain folder name before reading or writing any file.")]
	public void Execute_ShouldRefuseName_WhenItIsNotAPlainFolderName(string argument, string value) {
		// Arrange
		Dictionary<string, string> before = DataBindingRefusedInput.Snapshot(FileSystem);
		RemoveDataBindingRowOptions options = new() {
			PackageName = argument == "package" ? value : PackageName,
			BindingName = argument == "binding" ? value : BindingName,
			KeyValue = "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "is not a plain folder name", "the name becomes a folder under the workspace packages folder");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "a refused name must not change any file");
	}

	[Test]
	[Description("Refuses a culture file that is a symbolic link out of the workspace before data.json is written, so the row is not removed from the link's target.")]
	public void Execute_ShouldRefuseLocalizationFile_WhenItIsASymbolicLink() {
		// Arrange
		FileSystem.AddFile(DataBindingRefusedInput.OutsideVictimPath, new MockFileData(
			FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.en-US.json"))));
		FileSystem.File.CreateSymbolicLink(
			WorkspacePath("packages", PackageName, "Data", BindingName, "Localization", "data.de-DE.json"),
			DataBindingRefusedInput.OutsideVictimPath);
		Dictionary<string, string> before = DataBindingRefusedInput.Snapshot(FileSystem);
		RemoveDataBindingRowOptions options = new() {
			PackageName = PackageName, BindingName = BindingName, KeyValue = "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		AssertRefused(result, "symbolic link", "a write through the link would land outside the workspace");
		DataBindingRefusedInput.Snapshot(FileSystem).Should().BeEquivalentTo(before,
			because: "the refusal comes before data.json or any culture file is written");
	}
}
