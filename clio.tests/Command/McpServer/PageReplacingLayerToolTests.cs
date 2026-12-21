using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// ENG-109662: the MCP surface of the guarded create of a replacing page schema (<c>update-page</c>
/// <c>parent-*</c>) and of the exact layer read (<c>get-page</c> <c>schema-uid</c> / <c>package-name</c>).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageReplacingLayerToolTests {
	private const string LayerUId = "11111111-2222-3333-4444-555555555555";

	[Test]
	[Description("parent-schema-uid / parent-package-name / parent-checksum reach PageUpdateOptions verbatim, so a blank value is refused by the command instead of silently disabling the guard.")]
	public void BuildOptions_ShouldMapTheParentGuardVerbatim_WhenTheCallerSuppliesIt() {
		// Arrange
		PageUpdateArgs args = new(SchemaName: "Usr_FormPage", Body: "body") {
			EnvironmentName = "dev",
			TargetPackageUId = "pkg",
			ParentSchemaUId = LayerUId,
			ParentPackageName = "CrtBase",
			ParentChecksum = " "
		};

		// Act
		PageUpdateOptions options = PageUpdateTool.BuildOptions(args);

		// Assert
		options.ParentSchemaUId.Should().Be(LayerUId, because: "the parent UId guards the create");
		options.ParentPackageName.Should().Be("CrtBase", because: "the parent package guards the create");
		options.ParentChecksum.Should().Be(" ", because: "a blank value must reach the command and be refused there");
		options.HasParentGuard.Should().BeTrue(because: "any parent argument turns the write into a guarded create");
	}

	[Test]
	[Description("Without parent arguments update-page is unchanged: the guard is off.")]
	public void BuildOptions_ShouldLeaveTheGuardOff_WhenTheCallerOmitsIt() {
		// Act
		PageUpdateOptions options = PageUpdateTool.BuildOptions(new PageUpdateArgs(SchemaName: "Usr_FormPage", Body: "body"));

		// Assert
		options.HasParentGuard.Should().BeFalse(because: "an ordinary save must not be turned into a guarded create");
	}

	[TestCase(typeof(PageUpdateArgs), nameof(PageUpdateArgs.ParentSchemaUId), "parent-schema-uid")]
	[TestCase(typeof(PageUpdateArgs), nameof(PageUpdateArgs.ParentPackageName), "parent-package-name")]
	[TestCase(typeof(PageUpdateArgs), nameof(PageUpdateArgs.ParentChecksum), "parent-checksum")]
	[TestCase(typeof(PageGetArgs), nameof(PageGetArgs.SchemaUId), "schema-uid")]
	[TestCase(typeof(PageGetArgs), nameof(PageGetArgs.PackageName), "package-name")]
	[Description("The new arguments bind on the wire by their kebab-case names and are optional.")]
	public void Args_ShouldExposeTheNewArgumentsAsOptionalKebabCase(System.Type argsType, string propertyName, string wireName) {
		// Arrange
		PropertyInfo property = argsType.GetProperty(propertyName)!;
		ParameterInfo parameter = argsType.GetConstructors().Single().GetParameters().Single(p => p.Name == propertyName);

		// Act
		string jsonName = property.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)
			.Cast<JsonPropertyNameAttribute>().Single().Name;

		// Assert
		jsonName.Should().Be(wireName, because: "the MCP contract binds the argument by its wire name");
		parameter.HasDefaultValue.Should().BeTrue(because: "a parameter without a default is marked required and breaks existing callers");
	}

	[Test]
	[Description("AC3/AC4: an exact layer read through the MCP tool returns the layer's body inline and writes no .clio-pages files.")]
	public void GetPage_ShouldReturnTheBodyInlineAndWriteNoFiles_ForAnExactRead() {
		// Arrange
		const string body = "define(\"UsrMcp_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/ }; });";
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		ILogger logger = Substitute.For<ILogger>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns("http://test/select");
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": [{"Name": "UsrMcp_FormPage", "PackageUId": "pkg-1", "Checksum": "layer-sum"}]}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetParentSchemas(LayerUId, "pkg-1").Returns([
			new PageDesignerHierarchySchema { UId = LayerUId, Name = "UsrMcp_FormPage", PackageUId = "pkg-1", PackageName = "UsrMcp", Body = body }
		]);
		PageGetCommand command = new(applicationClient, serviceUrlBuilder, logger, hierarchyClient, new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			Substitute.For<IPageFileWriter>(), Substitute.For<IPageLayerInspector>());
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(command);
		MockFileSystem mockFs = new();
		PageGetTool tool = new(command, logger, commandResolver, new PageFileWriter(mockFs, new MockConfinedFolderCleaner(mockFs)));

		// Act
		PageGetResponse response = tool.GetPage(new PageGetArgs("UsrMcp_FormPage", SchemaUId: LayerUId, PackageName: "UsrMcp") {
			EnvironmentName = "dev"
		});

		// Assert
		response.Success.Should().BeTrue(because: $"the layer exists. Error: {response.Error}");
		response.Raw.Body.Should().Be(body, because: "the exact read returns the layer's own body inline");
		response.Editable.Checksum.Should().Be("layer-sum", because: "the caller pins this checksum in its next guarded write");
		response.Files.Should().BeNull(because: "an exact read writes no files");
		mockFs.AllFiles.Should().BeEmpty(because: "the name-keyed .clio-pages baseline must stay untouched");
	}
}
