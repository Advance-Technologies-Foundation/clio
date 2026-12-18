using System;
using System.Net.Http;
using System.Text.Json;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.ProcessModel;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[Property("Module", "Command")]
public sealed class BindingBinaryColumnTypeResolverTests : BaseClioModuleTests {
	private const int DesignerFileType = 25;
	private const int DesignerBinaryType = 13;
	private const string SelectUrl = "http://stand/DataService/json/SyncReply/SelectQuery";
	private static readonly Guid PackageUId = Guid.Parse("0f4d2f6e-62a1-4b8f-9c43-3a7d1e2b5c60");
	private static readonly Guid LayerPackageUId = Guid.Parse("6a1c3e52-8d47-4f1b-a2c9-5e7b0d3f4a18");

	private IRemoteEntitySchemaDesignerClient _designerClient;
	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private IBindingBinaryColumnTypeResolver _resolver;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		_designerClient = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		containerBuilder.AddSingleton(_designerClient);
		containerBuilder.AddSingleton(_applicationClient);
		containerBuilder.AddSingleton(_serviceUrlBuilder);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_resolver = Container.GetRequiredService<IBindingBinaryColumnTypeResolver>();
	}

	[TearDown]
	public override void TearDown() {
		_designerClient.ClearReceivedCalls();
		_applicationClient.ClearReceivedCalls();
		_serviceUrlBuilder.ClearReceivedCalls();
		base.TearDown();
	}

	private void ArrangeDesignSchema(EntitySchemaColumnDto[] own, EntitySchemaColumnDto[]? inherited = null) {
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Schema = new EntityDesignSchemaDto { Name = "SysModuleReport", Columns = own, InheritedColumns = inherited ?? [] }
			});
	}

	private static EntitySchemaColumnDto Column(string name, int? type) => new() { Name = name, DataValueType = type };

	private void ArrangeSchemaLayerPackages(params Guid[] packageUIds) {
		string body = JsonSerializer.Serialize(new {
			success = true,
			rows = Array.ConvertAll(packageUIds, uId => new { PackageUId = uId })
		});
		_applicationClient.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(body);
	}

	[TestCase(DesignerFileType, true)]
	[TestCase(DesignerBinaryType, false)]
	[Description("Resolves a column the designer declares as File to the File type, and any other declared binary type to Binary, both reported as designer answers.")]
	public void Resolve_Should_Map_The_Designer_Type(int designerType, bool expectFile) {
		// Arrange
		ArrangeDesignSchema([Column("File", designerType)]);

		// Act
		(Guid typeUId, bool fromDesigner) = _resolver.Resolve("SysModuleReport", "File", PackageUId);

		// Assert
		typeUId.Should().Be(expectFile ? DataValueTypeMap.FileDataValueTypeUIdValue : DataValueTypeMap.BinaryDataValueTypeUIdValue,
			because: "only the designer type 25 is File");
		fromDesigner.Should().BeTrue(because: "the designer answered for the column");
	}

	[Test]
	[Description("Finds a column the schema inherits when the designer lists it among the inherited columns.")]
	public void Resolve_Should_Read_An_Inherited_Column() {
		// Arrange
		ArrangeDesignSchema([], [Column("File", DesignerFileType)]);

		// Act
		(Guid typeUId, bool fromDesigner) = _resolver.Resolve("SysModuleReport", "file", PackageUId);

		// Assert
		typeUId.Should().Be(DataValueTypeMap.FileDataValueTypeUIdValue, because: "an inherited File column is still File");
		fromDesigner.Should().BeTrue(because: "the designer answered for the inherited column");
	}

	[Test]
	[Description("Falls back to Binary, marked as not from the designer, when the designer schema lacks the column.")]
	public void Resolve_Should_Fall_Back_To_Binary_When_The_Column_Is_Missing() {
		// Arrange
		ArrangeDesignSchema([Column("Name", 1)]);

		// Act
		(Guid typeUId, bool fromDesigner) = _resolver.Resolve("SysModuleReport", "File", PackageUId);

		// Assert
		typeUId.Should().Be(DataValueTypeMap.BinaryDataValueTypeUIdValue, because: "Binary is the default");
		fromDesigner.Should().BeFalse(because: "the caller warns when the type is the default");
	}

	[Test]
	[Description("Falls back to Binary, marked as not from the designer, when the designer read fails.")]
	public void Resolve_Should_Fall_Back_To_Binary_When_The_Designer_Read_Fails() {
		// Arrange
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Throws(new HttpRequestException("designer unavailable"));

		// Act
		(Guid typeUId, bool fromDesigner) = _resolver.Resolve("SysModuleReport", "File", PackageUId);

		// Assert
		typeUId.Should().Be(DataValueTypeMap.BinaryDataValueTypeUIdValue, because: "a failed read falls back to Binary");
		fromDesigner.Should().BeFalse(because: "the caller warns when the type is the default");
	}

	[Test]
	[Description("Reads the designer schema once per schema and package, with the full package hierarchy, however many columns it resolves.")]
	public void Resolve_Should_Read_The_Designer_Schema_Once_Per_Schema_And_Package() {
		// Arrange
		ArrangeDesignSchema([Column("File", DesignerFileType), Column("Image", DesignerBinaryType)]);

		ArrangeSchemaLayerPackages(LayerPackageUId);

		// Act
		_resolver.Resolve("SysModuleReport", "File", PackageUId);
		_resolver.Resolve("sysmodulereport", "Image", PackageUId);
		_resolver.Resolve("SysModuleReport", "File", Guid.Empty);
		_resolver.Resolve("SysModuleReport", "Image", Guid.Empty);

		// Assert
		_designerClient.Received(1).TryGetSchemaDesignItem(
			Arg.Is<GetSchemaDesignItemRequestDto>(request => request.PackageUId == PackageUId && request.UseFullHierarchy),
			Arg.Any<RemoteCommandOptions>());
		_designerClient.Received(1).TryGetSchemaDesignItem(
			Arg.Is<GetSchemaDesignItemRequestDto>(request => request.PackageUId == LayerPackageUId),
			Arg.Any<RemoteCommandOptions>());
		_applicationClient.Received(1).ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Without a package, reads the designer schema in the package of one of the schema's layers, because the designer refuses an empty package identifier.")]
	public void Resolve_Should_Read_In_A_Layer_Package_When_No_Package_Is_Given() {
		// Arrange
		ArrangeSchemaLayerPackages(LayerPackageUId);
		ArrangeDesignSchema([Column("File", DesignerFileType)]);

		// Act
		(Guid typeUId, bool fromDesigner) = _resolver.Resolve("SysModuleReport", "File", Guid.Empty);

		// Assert
		typeUId.Should().Be(DataValueTypeMap.FileDataValueTypeUIdValue,
			because: "the designer read in the layer's package declares the column as File");
		fromDesigner.Should().BeTrue(because: "the designer answered for the column");
		_designerClient.DidNotReceive().TryGetSchemaDesignItem(
			Arg.Is<GetSchemaDesignItemRequestDto>(request => request.PackageUId == Guid.Empty),
			Arg.Any<RemoteCommandOptions>());
		_applicationClient.Received(1).ExecutePostRequest(SelectUrl,
			Arg.Is<string>(body => body.Contains("SysSchema") && body.Contains("EntitySchemaManager")
				&& body.Contains("SysModuleReport")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Without a package, falls back to Binary, marked as not from the designer, when the layer lookup fails, and makes no designer read.")]
	public void Resolve_Should_Fall_Back_To_Binary_When_The_Layer_Lookup_Fails() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Throws(new HttpRequestException("data service unavailable"));

		// Act
		(Guid typeUId, bool fromDesigner) = _resolver.Resolve("SysModuleReport", "File", Guid.Empty);

		// Assert
		typeUId.Should().Be(DataValueTypeMap.BinaryDataValueTypeUIdValue, because: "a failed lookup falls back to Binary");
		fromDesigner.Should().BeFalse(because: "the caller warns when the type is the default");
		_designerClient.DidNotReceive().TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
			Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("Without a package and with no layer of the schema on the environment, falls back to Binary, marked as not from the designer, and makes no designer read.")]
	public void Resolve_Should_Fall_Back_To_Binary_When_No_Layer_Package_Is_Found() {
		// Arrange
		ArrangeSchemaLayerPackages();

		// Act
		(Guid typeUId, bool fromDesigner) = _resolver.Resolve("SysModuleReport", "File", Guid.Empty);

		// Assert
		typeUId.Should().Be(DataValueTypeMap.BinaryDataValueTypeUIdValue, because: "Binary is the default");
		fromDesigner.Should().BeFalse(because: "the caller warns when the type is the default");
		_designerClient.DidNotReceive().TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
			Arg.Any<RemoteCommandOptions>());
	}
}
