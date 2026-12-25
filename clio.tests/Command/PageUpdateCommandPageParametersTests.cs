namespace Clio.Tests.Command;

using System.Linq;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

/// <summary>The <c>page-parameters</c> argument of <c>update-page</c>, from the options to the saved schema.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageUpdateCommandPageParametersTests {
	private const string SelectQueryUrl = "http://test/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = "http://test/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema";
	private const string SchemaUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string ParentUId = "11111111-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string SchemaName = "Test_FormPage";
	private const string Checksum = "page-checksum";
	private const string AddRemind = "[{\"name\":\"UsrRemind\",\"type\":\"Boolean\"}]";

	private const string BodyTemplate =
		"define(\"Test_FormPage\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[%VM%]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private PageUpdateCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema").Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build("/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema").Returns(SaveSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl, Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{SchemaUId}}"}]}""");
		StubServerChecksum(Checksum);
		_applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$$"""
				{"success": true, "schema": {"body": "old body", "name": "{{{SchemaName}}}", "uId": "{{{SchemaUId}}}",
				  "localizableStrings": [], "parameters": [
				  {"uId": "11111111-0000-0000-0000-000000000001", "name": "UsrStored", "type": 1,
				   "parentSchemaUId": "{{{SchemaUId}}}", "caption": [{"cultureName": "en-US", "value": "Stored"}]}
				]}}
				""");
		_applicationClient.ExecutePostRequest(
				SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("test-pkg-uid");
		hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid").Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" },
			new PageDesignerHierarchySchema {
				UId = ParentUId, Name = "BaseTemplate", PackageUId = "base-pkg-uid",
				Parameters = new JArray(new JObject {
					["name"] = "Inherited", ["type"] = 1, ["parentSchemaUId"] = ParentUId
				})
			}
		]);
		_command = new PageUpdateCommand(_applicationClient, _serviceUrlBuilder, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), hierarchyClient,
			viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
	}

	private void StubServerChecksum(string checksum) {
		string row = checksum is null
			? """{"ModifiedOn": "2026-12-01T09:00:00"}"""
			: $$"""{"Checksum": "{{checksum}}", "ModifiedOn": "2026-12-01T09:00:00"}""";
		_applicationClient.ExecutePostRequest(
				SelectQueryUrl, Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{{row}}]}""");
	}

	private static string Body(string boundParameter = null) =>
		BodyTemplate.Replace("%VM%", boundParameter is null ? "" :
			"{\"operation\":\"merge\",\"path\":[\"attributes\"],\"values\":{\"UsrAttribute\":{\"modelConfig\":{\"path\":\"PageParameters."
			+ boundParameter + "\"}}}}");

	private static PageUpdateOptions CreateOptions(string pageParameters, string boundParameter = null, bool dryRun = false) =>
		new() { SchemaName = SchemaName, Body = Body(boundParameter), PageParameters = pageParameters, DryRun = dryRun };

	private JArray SavedParameters() {
		string payload = _applicationClient.ReceivedCalls()
			.Where(call => call.GetArguments().FirstOrDefault() as string == SaveSchemaUrl)
			.Select(call => (string)call.GetArguments()[1]).Single();
		return (JArray)JObject.Parse(payload)["parameters"];
	}

	private void AssertNothingSaved() =>
		_applicationClient.DidNotReceive().ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());

	[Test]
	[Description("The save carries the new parameter next to the stored one, and the response names it.")]
	public void TryUpdatePage_ShouldSaveNewParameter_WhenRequested() {
		// Arrange
		PageUpdateOptions options = CreateOptions(AddRemind, boundParameter: "UsrRemind");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the parameter is new. Error: {response.Error}");
		response.AddedPageParameters.Should().Equal(["UsrRemind"], because: "the response names what was added");
		response.UpdatedPageParameters.Should().BeNull(because: "no stored parameter changed");
		SavedParameters().Select(parameter => parameter["name"]?.ToString()).Should().Equal(["UsrStored", "UsrRemind"],
			because: "the platform deletes a parameter that is missing from the saved list");
		response.Warnings.Should().Contain(PageUpdateCommand.ResourceWorkspaceCaptureWarning,
			because: "the parameter is on the server only until the workspace is synchronized");
		response.Warnings.Should().NotContain(warning => warning.Contains("page parameters the page does not have"),
			because: "the bound parameter is added by the same save");
	}

	[Test]
	[Description("The object of a Lookup parameter is looked up by its base schema: an object that packages replace has a SysSchema row per layer, and the server cannot generate a page that references a replacing one.")]
	public void TryUpdatePage_ShouldResolveBaseSchema_WhenParameterIsLookup() {
		// Arrange
		PageUpdateOptions options = CreateOptions("[{\"name\":\"UsrOwner\",\"type\":\"Lookup\",\"entitySchemaName\":\"Contact\"}]");

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the object exists. Error: {response.Error}");
		JObject query = _applicationClient.ReceivedCalls()
			.Where(call => call.GetArguments().FirstOrDefault() as string == SelectQueryUrl)
			.Select(call => JObject.Parse((string)call.GetArguments()[1]))
			.Single(body => body.ToString().Contains("\"Contact\""));
		JToken filter = query["filters"]["items"].Children<JProperty>().Select(property => property.Value)
			.SingleOrDefault(item => item["leftExpression"]?["columnPath"]?.ToString() == "ExtendParent");
		filter.Should().NotBeNull(because: "without it the first layer the server returns wins");
		filter["rightExpression"]?["parameter"]?["value"]?.Value<bool>().Should().BeFalse(
			because: "only the base row has ExtendParent = false");
	}

	[Test]
	[Description("A replace-mode dry run reports the parameter the save would add and writes nothing.")]
	public void TryUpdatePage_ShouldReportParameterWithoutSaving_WhenDryRun() {
		// Arrange
		PageUpdateOptions options = CreateOptions(AddRemind, dryRun: true);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the parameter can be added. Error: {response.Error}");
		response.AddedPageParameters.Should().Equal(["UsrRemind"], because: "a dry run gives the save's answer");
		AssertNothingSaved();
	}

	[TestCase("[{\"name\":\"UsrStored\",\"type\":\"Boolean\"}]", "another type or object")]
	[TestCase("[{\"name\":\"Inherited\",\"type\":\"Text\",\"required\":true}]", "inherited from a parent page")]
	[TestCase("not json", "page-parameters must be a JSON array")]
	[Description("A refused parameter stops the save.")]
	public void TryUpdatePage_ShouldSaveNothing_WhenParameterIsRefused(string pageParameters, string expected) {
		// Arrange
		PageUpdateOptions options = CreateOptions(pageParameters);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the page must not be saved without the parameter the caller asked for");
		response.Error.Should().Contain(expected, because: "the error must say why");
		AssertNothingSaved();
	}

	[TestCase("UsrStored", false)]
	[TestCase("Inherited", false)]
	[TestCase("UsrTypo", true)]
	[Description("An ordinary save warns about a binding to a parameter that neither the page nor its parents have.")]
	public void TryUpdatePage_ShouldWarn_OnlyWhenBoundParameterIsMissing(string boundParameter, bool warns) {
		// Arrange
		PageUpdateOptions options = CreateOptions(pageParameters: null, boundParameter);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the check is advisory. Error: {response.Error}");
		(response.Warnings ?? []).Any(warning => warning.Contains("the page does not have: " + boundParameter)).Should()
			.Be(warns, because: "only a parameter that exists nowhere leaves the control empty");
		SavedParameters().Should().ContainSingle(because: "a save without the argument leaves the parameters as they are");
	}

	[Test]
	[Description("The MCP argument reaches the command, is optional, and is refused up front when malformed.")]
	public void PageUpdateTool_ShouldPassPageParameters_ToTheCommand() {
		// Arrange
		PageUpdateArgs args = new(SchemaName: SchemaName, Body: "body") { PageParameters = AddRemind };

		// Act
		PageUpdateOptions options = PageUpdateTool.BuildOptions(args);
		string error = PageUpdateCommand.ValidateArgumentPayloads(null, null, "[1]");

		// Assert
		options.PageParameters.Should().Be(AddRemind, because: "the command parses and applies the argument");
		PageUpdateTool.BuildOptions(new PageUpdateArgs(SchemaName: SchemaName, Body: "body")).PageParameters.Should()
			.BeNull(because: "a save without the argument must not touch the parameters");
		error.Should().Be(PageParameterMerger.InvalidPayloadError, because: "the offline check covers every payload");
	}
}
