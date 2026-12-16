using System;
using System.IO;
using Clio.Command.ProcessModel;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

[TestFixture]
[Property("Module", "ProcessModel")]
[Category("Unit")]
public sealed class ProcessModelWriterTests {

	[Test]
	[Description("Treats destination paths without a file name as folders and writes the generated process model into <Code>.cs inside that folder.")]
	public void WriteFileFromModel_Should_Write_Process_File_Into_Destination_Folder() {
		// Arrange
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		ProcessModelWriter writer = new(fileSystem);
		Clio.Command.ProcessModel.ProcessModel processModel = CreateProcessModel("UsrFolderProcess");
		string destinationFolder = "generated";
		string expectedFilePath = Path.Combine(destinationFolder, "UsrFolderProcess.cs");
		fileSystem.Combine(destinationFolder, "UsrFolderProcess.cs").Returns(expectedFilePath);
		fileSystem.ExistsFile(expectedFilePath).Returns(false);

		// Act
		writer.WriteFileFromModel(processModel, "Contoso.ProcessModels", destinationFolder, "en-US");

		// Assert
		fileSystem.Received(1).CreateDirectoryIfNotExists(destinationFolder);
		fileSystem.Received(1).WriteAllTextToFile(
			expectedFilePath,
			Arg.Is<string>(content => content.Contains("namespace Contoso.ProcessModels")));
		fileSystem.DidNotReceive().DeleteFile(Arg.Any<string>());
	}

	[Test]
	[Description("Treats destination paths with a file name as explicit file targets and preserves that file name instead of appending <Code>.cs.")]
	public void WriteFileFromModel_Should_Respect_Explicit_File_Path() {
		// Arrange
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		ProcessModelWriter writer = new(fileSystem);
		Clio.Command.ProcessModel.ProcessModel processModel = CreateProcessModel("UsrExplicitFileProcess");
		string explicitFilePath = Path.Combine("generated", "custom-process-model.cs");
		fileSystem.ExistsFile(explicitFilePath).Returns(true);

		// Act
		writer.WriteFileFromModel(processModel, "Contoso.ProcessModels", explicitFilePath, "en-US");

		// Assert
		fileSystem.Received(1).CreateDirectoryIfNotExists("generated");
		fileSystem.DidNotReceive().Combine(explicitFilePath, Arg.Any<string>());
		fileSystem.Received(1).DeleteFile(explicitFilePath);
		fileSystem.Received(1).WriteAllTextToFile(
			explicitFilePath,
			Arg.Is<string>(content => content.Contains("public class UsrExplicitFileProcess")));
	}

	[Test]
	[Description("Keeps paths that already exist as directories in folder mode even when the directory name contains a dot.")]
	public void WriteFileFromModel_Should_Treat_Existing_Dotted_Directory_As_Folder() {
		// Arrange
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		ProcessModelWriter writer = new(fileSystem);
		Clio.Command.ProcessModel.ProcessModel processModel = CreateProcessModel("UsrDottedFolderProcess");
		string destinationFolder = "generated.v1";
		string expectedFilePath = Path.Combine(destinationFolder, "UsrDottedFolderProcess.cs");
		fileSystem.ExistsDirectory(destinationFolder).Returns(true);
		fileSystem.Combine(destinationFolder, "UsrDottedFolderProcess.cs").Returns(expectedFilePath);
		fileSystem.ExistsFile(expectedFilePath).Returns(false);

		// Act
		writer.WriteFileFromModel(processModel, "Contoso.ProcessModels", destinationFolder, "en-US");

		// Assert
		fileSystem.Received(1).CreateDirectoryIfNotExists(destinationFolder);
		fileSystem.Received(1).WriteAllTextToFile(
			expectedFilePath,
			Arg.Is<string>(content => content.Contains("UsrDottedFolderProcess")));
	}

	[Test]
	[Description("Emits nested collection item types fully qualified so a Color property inside a composite-object-list parameter compiles without a System.Drawing import.")]
	public void WriteFileFromModel_Should_Emit_Nested_Color_Item_Fully_Qualified() {
		// Arrange
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		ProcessModelWriter writer = new(fileSystem);
		Clio.Command.ProcessModel.ProcessModel processModel = CreateProcessModel("UsrNestedColorProcess");
		processModel.Parameters = [
			new ProcessParameter {
				Name = "Palette",
				Direction = ProcessParameterDirection.Input,
				DataValueType = CompositeObjectListDataValueTypeUId,
				ItemProperties = [
					new ProcessParameter {
						Name = "Shade",
						DataValueType = ColorDataValueTypeUId
					}
				]
			}
		];
		string explicitFilePath = Path.Combine("generated", "nested-color-model.cs");
		fileSystem.ExistsFile(explicitFilePath).Returns(true);

		// Act
		writer.WriteFileFromModel(processModel, "Contoso.ProcessModels", explicitFilePath, "en-US");

		// Assert
		fileSystem.Received(1).WriteAllTextToFile(
			explicitFilePath,
			Arg.Is<string>(content =>
				content.Contains("public System.Drawing.Color Shade {get; set;}") &&
				!content.Contains("public Color Shade")));
	}

	[Test]
	[Description("Emits Float0, Money0, Money1 and Money3 parameters as decimal and keeps a Binary parameter as object, so only the precision variants change in a generated process model.")]
	public void WriteFileFromModel_Should_Emit_Precision_Variants_As_Decimal_And_Keep_Binary_As_Object() {
		// Arrange
		IFileSystem fileSystem = Substitute.For<IFileSystem>();
		ProcessModelWriter writer = new(fileSystem);
		Clio.Command.ProcessModel.ProcessModel processModel = CreateProcessModel("UsrPrecisionProcess");
		processModel.Parameters = [
			new ProcessParameter { Name = "Rate", Direction = ProcessParameterDirection.Input, DataValueType = Float0DataValueTypeUId },
			new ProcessParameter { Name = "Fee", Direction = ProcessParameterDirection.Input, DataValueType = Money0DataValueTypeUId },
			new ProcessParameter { Name = "Tax", Direction = ProcessParameterDirection.Input, DataValueType = Money1DataValueTypeUId },
			new ProcessParameter { Name = "Price", Direction = ProcessParameterDirection.Input, DataValueType = Money3DataValueTypeUId },
			new ProcessParameter { Name = "Payload", Direction = ProcessParameterDirection.Input, DataValueType = BinaryDataValueTypeUId }
		];
		string explicitFilePath = Path.Combine("generated", "precision-model.cs");
		fileSystem.ExistsFile(explicitFilePath).Returns(true);
		string? content = null;
		fileSystem.When(fs => fs.WriteAllTextToFile(explicitFilePath, Arg.Any<string>()))
			.Do(call => content = call.ArgAt<string>(1));

		// Act
		writer.WriteFileFromModel(processModel, "Contoso.ProcessModels", explicitFilePath, "en-US");

		// Assert
		content.Should().NotBeNull(because: "the model is written");
		foreach (string name in new[] { "Rate", "Fee", "Tax", "Price" }) {
			content.Should().Contain($"public System.Decimal {name}",
				because: "a precision variant of Float or Money is a decimal parameter, not an object");
		}
		content.Should().Contain("public System.Object Payload",
			because: "the binding work does not change how a binary process parameter is typed");
	}

	private static readonly Guid Float0DataValueTypeUId = new("60532CFD-8645-4A54-BE81-BEF507AA2339");
	private static readonly Guid Money0DataValueTypeUId = new("6CC9CBE3-A486-4ED3-BEA6-5C96F36D77FF");
	private static readonly Guid Money1DataValueTypeUId = new("8842ED44-069A-4FAE-B1A2-EE17384689EB");
	private static readonly Guid Money3DataValueTypeUId = new("85FF33CE-D57D-4197-9E9B-C2DCB1CFC35E");
	private static readonly Guid BinaryDataValueTypeUId = DataValueTypeMap.BinaryDataValueTypeUIdValue;

	private static readonly Guid CompositeObjectListDataValueTypeUId =
		DataValueTypeMap.CompositeObjectListDataValueTypeUId;

	//ColorDataValueTypeUId is private on DataValueTypeMap, so the fixture repeats the literal.
	private static readonly Guid ColorDataValueTypeUId =
		new("DAFB71F9-EE9F-4e0b-A4D7-37AA15987155");

	private static Clio.Command.ProcessModel.ProcessModel CreateProcessModel(string code) =>
		new(Guid.NewGuid(), code) {
			Name = code,
			Description = $"{code} description",
			Parameters = []
		};
}
