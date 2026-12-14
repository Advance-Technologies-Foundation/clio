namespace Clio.Tests.Command;

using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

/// <summary>
/// ENG-109662: <c>get-page</c> with <c>schema-uid</c> / <c>package-name</c> reads exactly one layer of the page.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageGetCommandExactLayerTests {
	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string SchemaName = "Test_FormPage";
	private const string LayerUId = "11111111-2222-3333-4444-555555555555";
	private const string RootUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string LayerPackage = "UsrApp";
	private const string LayerPackageUId = "pkg-app";

	private const string LayerBody =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[{request: \"usr.LayerRequest\"}]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private IApplicationClient _applicationClient;
	private IPageDesignerHierarchyClient _hierarchyClient;
	private IPageFileWriter _writer;
	private PageGetCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		_writer = Substitute.For<IPageFileWriter>();
		_command = new PageGetCommand(_applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), _hierarchyClient,
			new PageSchemaBodyParser(), new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			_writer, Substitute.For<IPageLayerInspector>());
	}

	private void StubLayerRow(string json) =>
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(json);

	private void StubHierarchy(string layerBody) =>
		_hierarchyClient.GetParentSchemas(LayerUId, LayerPackageUId).Returns([
			new PageDesignerHierarchySchema {
				UId = LayerUId, Name = SchemaName, PackageName = LayerPackage, PackageUId = LayerPackageUId, Body = layerBody
			},
			new PageDesignerHierarchySchema {
				UId = RootUId, Name = SchemaName, PackageName = "CrtBase", PackageUId = "pkg-base",
				Body = LayerBody.Replace("{request: \"usr.LayerRequest\"}", string.Empty)
			}
		]);

	private static PageGetOptions ExactRead() => new() {
		SchemaName = SchemaName, SchemaUId = LayerUId, PackageName = LayerPackage
	};

	[Test]
	[Description("AC3: an exact read returns that layer's own body, identity and checksum.")]
	public void TryGetPage_ShouldReturnTheLayersOwnBodyAndChecksum_WhenTheLayerExists() {
		// Arrange
		StubLayerRow($$"""{"success": true, "rows": [{"Name": "{{SchemaName}}", "PackageUId": "{{LayerPackageUId}}", "Checksum": "layer-sum", "ModifiedOn": "2026-12-11"}]}""");
		StubHierarchy(LayerBody);

		// Act
		bool result = _command.TryGetPage(ExactRead(), out PageGetResponse response);

		// Assert
		result.Should().BeTrue(because: $"the layer exists. Error: {response.Error}");
		response.Raw.Body.Should().Be(LayerBody, because: "the read returns exactly the stored body of that layer");
		response.Page.SchemaUId.Should().Be(LayerUId, because: "the response identifies the layer that was read");
		response.Page.PackageName.Should().Be(LayerPackage, because: "including its package");
		response.Editable.Checksum.Should().Be("layer-sum", because: "the layer's checksum is what a later guarded write pins");
		response.Bundle.Should().BeNull(because: "the exact read merges no bundle, so an inherited layer cannot fail it");
		response.Page.RootSchemaUId.Should().Be(RootUId, because: "the root variant is still named from the chain");
	}

	[Test]
	[Description("AC3: a layer that stores no body is returned as an empty string, never as the generated scaffold of a default read.")]
	public void TryGetPage_ShouldReturnAnEmptyBody_WhenTheLayerStoresNone() {
		// Arrange
		StubLayerRow($$"""{"success": true, "rows": [{"Name": "{{SchemaName}}", "PackageUId": "{{LayerPackageUId}}", "Checksum": "layer-sum"}]}""");
		StubHierarchy(null);

		// Act
		bool result = _command.TryGetPage(ExactRead(), out PageGetResponse response);

		// Assert
		result.Should().BeTrue(because: $"the layer exists. Error: {response.Error}");
		response.Raw.Body.Should().BeEmpty(because: "a stored empty body is reported as such, not replaced by a define(...) scaffold");
	}

	[Test]
	[Description("AC3: a layer that does not exist is an error, not a generated empty body, and no hierarchy is read.")]
	public void TryGetPage_ShouldFail_WhenTheLayerDoesNotExist() {
		// Arrange
		StubLayerRow("""{"success": true, "rows": []}""");

		// Act
		bool result = _command.TryGetPage(ExactRead(), out PageGetResponse response);

		// Assert
		result.Should().BeFalse(because: "there is no such layer");
		response.Raw.Should().BeNull(because: "no body is generated for a missing layer");
		response.Error.Should().Contain(LayerPackage, because: "the error names the layer that was asked for");
		_hierarchyClient.DidNotReceiveWithAnyArgs().GetParentSchemas(default, default);
	}

	[Test]
	[Description("A schema found under the UId and package that belongs to another page is refused.")]
	public void TryGetPage_ShouldFail_WhenTheLayerBelongsToAnotherPage() {
		// Arrange
		StubLayerRow($$"""{"success": true, "rows": [{"Name": "Other_Page", "PackageUId": "{{LayerPackageUId}}", "Checksum": "x"}]}""");

		// Act
		bool result = _command.TryGetPage(ExactRead(), out PageGetResponse response);

		// Assert
		result.Should().BeFalse(because: "the layer is not a layer of the requested page");
		response.Error.Should().Contain("Other_Page", because: "the error says what was found instead");
	}

	[TestCase(LayerUId, null)]
	[TestCase(null, LayerPackage)]
	[TestCase("not-a-guid", LayerPackage)]
	[Description("schema-uid and package-name are passed together, and schema-uid must be a GUID; nothing is read otherwise.")]
	public void TryGetPage_ShouldFailBeforeAnyRequest_WhenTheLayerAddressIsIncomplete(string schemaUId, string packageName) {
		// Act
		bool result = _command.TryGetPage(new PageGetOptions {
			SchemaName = SchemaName, SchemaUId = schemaUId, PackageName = packageName
		}, out PageGetResponse response);

		// Assert
		result.Should().BeFalse(because: "one layer needs both its UId and its package");
		response.Error.Should().NotBeNullOrWhiteSpace(because: "the caller is told what is missing");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
	}

	[Test]
	[Description("An exact read writes no .clio-pages files: the name-keyed baseline of the default read must stay intact (AC4).")]
	public void Execute_ShouldNotWritePageFiles_ForAnExactRead() {
		// Arrange
		StubLayerRow($$"""{"success": true, "rows": [{"Name": "{{SchemaName}}", "PackageUId": "{{LayerPackageUId}}", "Checksum": "layer-sum"}]}""");
		StubHierarchy(LayerBody);

		// Act
		int exitCode = _command.Execute(ExactRead());

		// Assert
		exitCode.Should().Be(0, because: "the layer was read");
		_writer.DidNotReceiveWithAnyArgs().WritePageFiles(default, default, default, default, default);
	}
}
