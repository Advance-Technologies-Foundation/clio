using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.MobileModules;
using Clio.Common;
using Newtonsoft.Json;
using NSubstitute;

namespace Clio.Tests.Command;

/// <summary>A page save over a substituted Creatio, with the real custom component check.</summary>
internal sealed class CustomComponentPageHarness {

	internal const string SchemaName = "UsrDeal_MobileFormPage";
	internal const string DealSummary = "usr.DealSummary";

	private const string SelectQueryUrl = "http://test/SelectQuery";
	private const string GetSchemaUrl = "http://test/GetSchema";
	private const string SaveSchemaUrl = "http://test/SaveSchema";
	internal const string SchemaUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

	private readonly IApplicationClient _applicationClient = Substitute.For<IApplicationClient>();
	private readonly IPageDesignerHierarchyClient _hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();

	internal CustomComponentPageHarness() {
		_hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("test-pkg-uid");
		StubHierarchy();
		StubResponse(SelectQueryUrl, $$"""{"success": true, "rows": [{"UId": "{{SchemaUId}}"}]}""");
		StubResponse(SaveSchemaUrl, """{"success": true}""");
		StubStoredBody(TestMobileModules.Body());
	}

	/// <summary>The command over a workspace whose only manifest declares <see cref="DealSummary"/>.</summary>
	internal PageUpdateCommand CreateCommand() => CreateCommand(
		TestMobileModules.Checker(TestMobileModules.Workspace(TestMobileModules.DealSummaryManifest)));

	internal PageUpdateCommand CreateCommand(IMobileCustomComponentChecker checker) {
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		urls.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		urls.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema).Returns(SaveSchemaUrl);
		return new PageUpdateCommand(_applicationClient, urls, Substitute.For<ILogger>(),
			Substitute.For<IPageBaselineGuard>(), Substitute.For<IPersistedResourceKeyReader>(),
			_hierarchyClient, customComponentChecker: checker);
	}

	private void StubResponse(string url, string response) =>
		_applicationClient.ExecutePostRequest(url, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response);

	internal void StubStoredBody(string body) =>
		StubResponse(GetSchemaUrl, JsonConvert.SerializeObject(new { success = true, schema = new { body, name = SchemaName } }));

	internal void StubStoredBodyFailure(string message) =>
		StubResponse(GetSchemaUrl, JsonConvert.SerializeObject(new { success = false, errorInfo = new { message } }));

	internal void StubHierarchy(params string[] parentBodies) {
		List<PageDesignerHierarchySchema> layers = [
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		];
		foreach (string body in parentBodies) {
			layers.Add(new PageDesignerHierarchySchema { UId = "parent", Name = SchemaName, PackageUId = "parent-pkg", Body = body });
		}
		_hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid").Returns(layers);
	}

	internal void StubHierarchyFailure() =>
		_hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid")
			.Returns(_ => throw new InvalidOperationException("Failed to load page schema hierarchy"));

	internal void AssertSaved(bool saved) =>
		_applicationClient.Received(saved ? 1 : 0).ExecutePostRequest(
			SaveSchemaUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
}
