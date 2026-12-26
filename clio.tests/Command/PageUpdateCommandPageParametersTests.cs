namespace Clio.Tests.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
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

	private const string OtherPackageUId = "0f3c1d2e-aaaa-bbbb-cccc-1234567890ab";

	private IApplicationClient _applicationClient;
	private IPageDesignerHierarchyClient _hierarchyClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private ServiceProvider _provider;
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
		_hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		_hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("test-pkg-uid");
		_hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid").Returns([
			new PageDesignerHierarchySchema {
				UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid",
				Parameters = new JArray(new JObject { ["name"] = "UsrStored", ["type"] = 1, ["parentSchemaUId"] = SchemaUId })
			},
			new PageDesignerHierarchySchema {
				UId = ParentUId, Name = "BaseTemplate", PackageUId = "base-pkg-uid",
				Parameters = new JArray(new JObject {
					["name"] = "Inherited", ["type"] = 1, ["parentSchemaUId"] = ParentUId
				})
			}
		]);
		_provider = new ServiceCollection()
			.AddSingleton(_applicationClient)
			.AddSingleton(_serviceUrlBuilder)
			.AddSingleton(_hierarchyClient)
			.AddSingleton(Substitute.For<ILogger>())
			.AddSingleton(Substitute.For<IPageBaselineGuard>())
			.AddTransient<IPersistedResourceKeyReader>(_ => new PersistedResourceKeyReader())
			.AddTransient<Func<IJsonDiffApplier>>(_ => () => Substitute.For<IJsonDiffApplier>())
			.AddTransient<PageUpdateCommand>()
			.BuildServiceProvider();
		_command = _provider.GetRequiredService<PageUpdateCommand>();
	}

	[TearDown]
	public void TearDown() => _provider.Dispose();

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

	[Test]
	[Description("Append mode saves the new parameter together with the merged body.")]
	public void TryUpdatePage_ShouldSaveNewParameter_WhenAppending() {
		// Arrange
		_applicationClient.ExecutePostRequest(
				GetSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["schema"] = new JObject {
					["uId"] = SchemaUId, ["name"] = SchemaName, ["body"] = Body(), ["localizableStrings"] = new JArray(),
					["parameters"] = new JArray(new JObject {
						["uId"] = "11111111-0000-0000-0000-000000000001", ["name"] = "UsrStored", ["type"] = 1,
						["parentSchemaUId"] = SchemaUId
					})
				}
			}.ToString());
		PageUpdateOptions options = CreateOptions(AddRemind, boundParameter: "UsrRemind");
		options.Mode = "append";

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"append takes the argument too. Error: {response.Error}");
		response.AddedPageParameters.Should().Equal(["UsrRemind"], because: "the response names what was added");
		SavedParameters().Select(parameter => parameter["name"]?.ToString()).Should().Equal(["UsrStored", "UsrRemind"],
			because: "the stored parameter stays");
	}

	[Test]
	[Description("A save that creates the page's replacing schema in another package owns the new parameter there and leaves the one of the replaced layer inherited.")]
	public void TryUpdatePage_ShouldOwnNewParameterInCreatedSchema_WhenReplacingInAnotherPackage() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Is<string>(body => body.Contains("\"byPackage\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "rows": []}""");
		IReadOnlyList<PageDesignerHierarchySchema> chain = _hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid");
		_hierarchyClient.GetParentSchemas(SchemaUId, OtherPackageUId).Returns(chain);
		PageUpdateOptions options = CreateOptions(AddRemind);
		options.TargetPackageUId = OtherPackageUId;
		PageUpdateOptions refusedOptions = CreateOptions("[{\"name\":\"UsrStored\",\"type\":\"Text\",\"required\":true}]");
		refusedOptions.TargetPackageUId = OtherPackageUId;

		// Act
		bool refused = !_command.TryUpdatePage(refusedOptions, out PageUpdateResponse refusal);
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		refused.Should().BeTrue(because: "the created schema does not own the parameter of the layer it replaces");
		refusal.Error.Should().Contain("inherited from a parent page", because: "the refusal says where to change it");
		result.Should().BeTrue(because: $"a new parameter can be declared on the new layer. Error: {response.Error}");
		JArray saved = SavedParameters();
		saved.Single(parameter => parameter["name"]?.ToString() == "UsrRemind")["parentSchemaUId"]?.ToString().Should()
			.Be(ReplacingSchemaUId.For(OtherPackageUId, SchemaName), because: "the created schema owns the new parameter");
		saved.Where(parameter => parameter["name"]?.ToString() == "UsrStored")
			.Should().OnlyContain(parameter => parameter["parentSchemaUId"].ToString() == SchemaUId,
				because: "the parameter of the replaced layer stays inherited");
	}

	[Test]
	[Description("A mobile page refuses page parameters: the mobile designer does not show them.")]
	public void TryUpdatePage_ShouldRefuse_WhenPageIsMobile() {
		// Arrange
		PageUpdateOptions options = CreateOptions(AddRemind);
		options.Body = """{"viewConfigDiff":[],"viewModelConfigDiff":[],"modelConfigDiff":[]}""";
		_hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid").Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid", SchemaType = (int)PageSchemaType.Mobile }
		]);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the argument is for web pages");
		response.Error.Should().Contain("web pages only", because: "the error must say why");
		AssertNothingSaved();
	}

	[Test]
	[Description("When the page's parents cannot be read, the save still lands and the response says that the bindings were not checked.")]
	public void TryUpdatePage_ShouldSayBindingsWereNotChecked_WhenParentsCannotBeRead() {
		// Arrange
		_hierarchyClient.GetParentSchemas(SchemaUId, Arg.Any<string>()).Throws(new InvalidOperationException("no answer"));
		PageUpdateOptions options = CreateOptions(pageParameters: null, boundParameter: "UsrTypo");
		options.TargetSchemaUId = SchemaUId;

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the check is advisory. Error: {response.Error}");
		response.Warnings.Should().Contain(warning => warning.StartsWith("The bindings to page parameters were not checked"),
			because: "a check that did not run must not look like a clean one");
	}

	[TestCase("UsrStored", false)]
	[TestCase("Inherited", false)]
	[TestCase("UsrTypo", true)]
	[Description("A replace-mode dry run gives the same warning as the save about a binding to a missing parameter.")]
	public void TryUpdatePage_ShouldWarnLikeTheSave_WhenReplaceDryRun(string boundParameter, bool warns) {
		// Arrange
		PageUpdateOptions options = CreateOptions(pageParameters: null, boundParameter, dryRun: true);

		// Act
		bool result = _command.TryUpdatePage(options, out PageUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the check is advisory. Error: {response.Error}");
		(response.Warnings ?? []).Any(warning => warning.Contains("the page does not have: " + boundParameter)).Should()
			.Be(warns, because: "a dry run must not hide what the save reports");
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
