namespace Clio.Tests.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Property("Module", "Command")]
internal class ClientUnitSchemaCreateCommandTests : BaseCommandTests<ClientUnitSchemaCreateOptions> {
	private const string PackageUId = "bb000000-0000-0000-0000-000000000001";
	private const string OtherUId = "dd000000-0000-0000-0000-000000000004";
	private const string UnpackagedUId = "ee000000-0000-0000-0000-000000000005";
	private const string ServerChecksum = "7a1e0c42";

	private IApplicationClient _applicationClient;
	private ICaptionCultureResolver _captionCultureResolver;
	private ILogger _logger;
	private ClientUnitSchemaCreateCommand _command;
	private List<string> _postedUrls;
	private List<string> _postedBodies;
	private List<string> _calls;
	private Func<string> _byUIdResponse;
	private Func<string> _nameResponse;
	private string _savedUId;

	public override void Setup() {
		base.Setup();
		_postedUrls = [];
		_postedBodies = [];
		_calls = [];
		_savedUId = null;
		_byUIdResponse = () => $$"""{"success": true, "rows": [{"Checksum": "{{ServerChecksum}}"}]}""";
		_nameResponse = () => """{"success": true, "rows": []}""";
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string>()).Returns("en-US");
		_applicationClient.ExecutePostRequest(default, default).ReturnsForAnyArgs(ci => {
			string url = ci.ArgAt<string>(0);
			string body = ci.ArgAt<string>(1);
			_postedUrls.Add(url);
			_postedBodies.Add(body);
			if (url.EndsWith("/SaveSchema", StringComparison.Ordinal)) {
				_calls.Add("save");
				_savedUId = JObject.Parse(body)["uId"]?.ToString();
				return """{"success": true}""";
			}
			if (body.Contains("\"byUId\"", StringComparison.Ordinal)) {
				_calls.Add("byUId");
				return _byUIdResponse();
			}
			if (JObject.Parse(body)["rootSchemaName"]?.ToString() == "SysPackage") {
				_calls.Add("package");
				return $$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""";
			}
			_calls.Add("name");
			return _nameResponse();
		});
		_command = Container.GetRequiredService<ClientUnitSchemaCreateCommand>();
	}

	public override void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_captionCultureResolver.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_applicationClient = Substitute.For<IApplicationClient>();
		_captionCultureResolver = Substitute.For<ICaptionCultureResolver>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(_applicationClient);
		// A real builder in .NET Framework mode, so the posted URL proves the KnownRoute and the 0/ prefix rule.
		containerBuilder.AddSingleton<IServiceUrlBuilder>(new ServiceUrlBuilder(new EnvironmentSettings {
			Uri = "http://test",
			IsNetCore = false
		}));
		containerBuilder.AddSingleton(_captionCultureResolver);
		containerBuilder.AddSingleton(_logger);
	}

	[Test]
	[Description("On .NET Framework, TryCreate saves the new client unit schema through the SaveSchema designer URL built from KnownRoute.SaveClientUnitDesignerSchema, with exactly one 0/ prefix.")]
	public void TryCreate_ShouldPostSaveSchemaToKnownRouteUrl() {
		// Arrange
		ClientUnitSchemaCreateOptions options = new() {
			SchemaName = "UsrHelperModule",
			PackageName = "Custom"
		};

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the package resolved, the name is unused and the designer save succeeded; error: {0}",
			response.Error);
		_postedUrls.Should().ContainSingle(
			url => url == "http://test/0/ServiceModel/ClientUnitSchemaDesignerService.svc/SaveSchema",
			because: "the save must go to the client unit designer SaveSchema route with a single 0/ prefix on .NET Framework");
		_postedUrls.Should().NotContain(url => url.Contains("/0/0/"),
			because: "the framework prefix must be applied exactly once");
	}

	[Test]
	[Description("A name that any package, layer or manager type already has is refused, the error names its type, package and UId, and no save request is sent.")]
	public void TryCreate_ShouldRefuseBeforeSave_WhenNameIsTakenByAnySchema() {
		// Arrange
		_nameResponse = () => $$"""{"success": true, "rows": [{"UId": "{{OtherUId}}", "Name": "UsrHelperModule", "ManagerName": "EntitySchemaManager", "ExtendParent": false, "PackageName": "UsrOther"}]}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "usrhelpermodule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "a schema with this name already exists in the environment");
		response.Error.Should().Contain($"EntitySchemaManager schema 'UsrHelperModule' in package 'UsrOther' (schemaUId={OtherUId})",
			because: "the error must say which schema blocks the create: its type, stored name, package and UId");
		_postedUrls.Should().NotContain(url => url.EndsWith("/SaveSchema", StringComparison.Ordinal),
			because: "a refused name must not reach the save request");
		_postedBodies.Should().NotContain(body => JObject.Parse(body)["filters"] != null && JObject.Parse(body)["filters"].ToString().Contains("ManagerName", StringComparison.Ordinal),
			because: "the name check covers every manager type, so it must not filter by ManagerName");
	}

	[Test]
	[Description("When many layers hold the name, the refusal names the original schema first, lists at most three and counts the rest.")]
	public void TryCreate_ShouldNameTheOriginalSchemaFirst_WhenManyLayersHoldTheName() {
		// Arrange
		string layers = string.Join(", ", new[] { "Alpha", "Beta", "Gamma", "Delta" }.Select(package =>
			$$"""{"UId": "{{Guid.NewGuid()}}", "Name": "Contact", "ManagerName": "EntitySchemaManager", "ExtendParent": true, "PackageName": "{{package}}"}"""));
		_nameResponse = () => $$"""{"success": true, "rows": [{{layers}}, {"UId": "{{OtherUId}}", "Name": "Contact", "ManagerName": "EntitySchemaManager", "ExtendParent": false, "PackageName": "CrtBase"}]}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "Contact", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the name is taken");
		response.Error.Should().StartWith($"Schema 'Contact' already exists in this environment: EntitySchemaManager schema 'Contact' in package 'CrtBase' (schemaUId={OtherUId}); ",
			because: "the original schema is the one to look for, whatever order the server returns the layers in");
		response.Error.Should().Contain("'Alpha'").And.Contain("'Beta'", because: "the next layers follow in package order");
		response.Error.Should().EndWith("; and 2 more.", because: "a long list of layers is counted, not printed");
	}

	[Test]
	[Description("Rows without ExtendParent or PackageName still produce the refusal: a row without ExtendParent counts as an original and comes first, and a missing package name does not break the message.")]
	public void TryCreate_ShouldStillNameTheSchemas_WhenRowsLackExtendParentOrPackageName() {
		// Arrange
		_nameResponse = () => $$"""{"success": true, "rows": [{"UId": "{{PackageUId}}", "Name": "Contact", "ManagerName": "EntitySchemaManager", "ExtendParent": true, "PackageName": "Alpha"}, {"UId": "{{UnpackagedUId}}", "Name": "Contact", "ManagerName": "EntitySchemaManager", "ExtendParent": true}, {"UId": "{{OtherUId}}", "Name": "Contact", "ManagerName": "EntitySchemaManager", "PackageName": "Zeta"}]}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "Contact", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the name is taken even when the rows are incomplete");
		response.Error.Should().Be(
			$"Schema 'Contact' already exists in this environment: EntitySchemaManager schema 'Contact' in package 'Zeta' (schemaUId={OtherUId}); "
			+ $"EntitySchemaManager schema 'Contact' in package '' (schemaUId={UnpackagedUId}); "
			+ $"EntitySchemaManager schema 'Contact' in package 'Alpha' (schemaUId={PackageUId}).",
			because: "a row without ExtendParent sorts as an original, and a row without a package name is still listed");
	}

	[Test]
	[Description("A name check that cannot run stops the create before the save, so an unknown answer never saves.")]
	public void TryCreate_ShouldNotSave_WhenTheNameCheckFails() {
		// Arrange
		_nameResponse = () => """{"success": false, "rows": []}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the create must not save while the name check has no answer");
		response.Error.Should().NotBeNullOrWhiteSpace(because: "the failed check must be reported");
		_postedUrls.Should().NotContain(url => url.EndsWith("/SaveSchema", StringComparison.Ordinal),
			because: "an unanswered name check must not reach the save request");
	}

	[Test]
	[Description("A name reply that reports success without a rows array is an unanswered check, so the create stops before the save.")]
	public void TryCreate_ShouldNotSave_WhenTheNameReplyHasNoRowsArray() {
		// Arrange
		_nameResponse = () => """{"success": true}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "a reply without a rows array does not prove that the name is free");
		response.Error.Should().NotBeNullOrWhiteSpace(because: "the unanswered check must be reported");
		_postedUrls.Should().NotContain(url => url.EndsWith("/SaveSchema", StringComparison.Ordinal),
			because: "an unanswered name check must not reach the save request");
	}

	[Test]
	[Description("A create checks the name, saves, reads the new module back by its UId, checks the name again, and returns the UId, the package UId and the read-back checksum.")]
	public void TryCreate_ShouldSaveThenReadBackByUId_AndReturnUIdAndChecksum() {
		// Arrange
		_nameResponse = () => _calls.Contains("save")
			? $$"""{"success": true, "rows": [{"UId": "{{_savedUId}}"}]}"""
			: """{"success": true, "rows": []}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the name is free, the save succeeded and the read-back found the module; error: {0}",
			response.Error);
		_savedUId.Should().NotBeNullOrWhiteSpace(because: "the save request must carry the new module's UId");
		response.SchemaUId.Should().Be(_savedUId, because: "the response must name the module that was saved");
		response.PackageUId.Should().Be(PackageUId, because: "the response must name the owning package");
		response.Checksum.Should().Be(ServerChecksum, because: "the checksum comes from the read-back by UId");
		_calls.Should().Equal(new[] { "package", "name", "save", "byUId", "name" },
			because: "the create runs the name check, the save, the read-back by UId and the post-save name check, in this order");
		_postedBodies.Should().Contain(body => body.Contains("\"byUId\"", StringComparison.Ordinal) && body.Contains(_savedUId, StringComparison.Ordinal),
			because: "the read-back must filter by the UId that was just saved");
	}

	[Test]
	[Description("A second module with the same name that appears between the check and the save is reported with both UIds, and nothing is deleted.")]
	public void TryCreate_ShouldReportBothUIdsWithoutDeleting_WhenAnotherSchemaAppearsBeforeTheSave() {
		// Arrange
		_nameResponse = () => _calls.Contains("save")
			? $$"""{"success": true, "rows": [{"UId": "{{_savedUId}}"}, {"UId": "{{OtherUId}}"}]}"""
			: """{"success": true, "rows": []}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "two modules now share the name");
		response.SchemaUId.Should().Be(_savedUId, because: "the created module's UId must be reported so it can be found");
		response.Error.Should().Contain($"also exists with schemaUId {OtherUId} in another package", because: "the error must name only the other module as the duplicate");
		response.Error.Should().Contain($"The new module was created with schemaUId={_savedUId}", because: "the error must keep the created module apart from the duplicate");
		_postedUrls.Count(url => url.EndsWith("/SaveSchema", StringComparison.Ordinal)).Should().Be(1,
			because: "the create saves once and never retries the save");
		_postedUrls.Should().NotContain(url => url.Contains("Delete", StringComparison.OrdinalIgnoreCase),
			because: "a duplicate is reported for a person to decide, never deleted automatically");
	}

	[Test]
	[Description("A post-save name check that cannot run reports the created UId as a failure, not as a clean create.")]
	public void TryCreate_ShouldReportTheCreatedUId_WhenThePostSaveNameCheckFails() {
		// Arrange
		_nameResponse = () => _calls.Contains("save")
			? """{"success": false, "rows": []}"""
			: """{"success": true, "rows": []}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the create cannot prove the name is unique after the save");
		response.SchemaUId.Should().Be(_savedUId, because: "the created module must stay identifiable");
		response.Error.Should().Contain("was created", because: "the caller must learn that a module exists");
	}

	[Test]
	[Description("A read-back by UId that reports success=false fails the create and returns the created UId without a checksum.")]
	public void TryCreate_ShouldFailWithCreatedUId_WhenByUIdReadFails() {
		// Arrange
		_byUIdResponse = () => """{"success": false, "rows": []}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the module was saved but could not be read back, so the create is not verified");
		response.Success.Should().BeFalse(because: "a failed read-back must not look like a clean create");
		response.SchemaUId.Should().Be(_savedUId, because: "the created module's UId must be returned so it can be found");
		response.Error.Should().Contain("was created", because: "the caller must learn that the module exists");
		response.Checksum.Should().BeNull(because: "no checksum was read");
	}

	[Test]
	[Description("A read-back by UId that throws fails the create and returns the created UId with the reason.")]
	public void TryCreate_ShouldFailWithCreatedUId_WhenByUIdReadThrows() {
		// Arrange
		_byUIdResponse = () => throw new InvalidOperationException("transport failure");
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "a read-back that throws does not verify the saved module");
		response.SchemaUId.Should().Be(_savedUId, because: "the created module's UId must be returned so it can be found");
		response.Error.Should().Contain("transport failure", because: "the reason must reach the caller");
	}

	[Test]
	[Description("A read-back by UId that finds no row fails the create and returns the created UId.")]
	public void TryCreate_ShouldFailWithCreatedUId_WhenByUIdReadFindsNoRow() {
		// Arrange
		_byUIdResponse = () => """{"success": true, "rows": []}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "a saved module that the UId read cannot find is not verified");
		response.SchemaUId.Should().Be(_savedUId, because: "the created module's UId must be returned so it can be found");
		response.Checksum.Should().BeNull(because: "no checksum was read");
	}

	[Test]
	[Description("Execute prints the create response with Json.NET's PascalCase keys, Checksum next to SchemaUId and PackageUId, as create-client-unit-schema.md documents; the camelCase keys belong to the MCP tool.")]
	public void Execute_ShouldPrintChecksumWithPascalCaseKey_LikeTheOtherCliKeys() {
		// Arrange
		_byUIdResponse = () => """{"success": true, "rows": [{"Checksum": "3f1c0a9e"}]}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the create succeeded");
		_logger.Received(1).WriteInfo(Arg.Is<string>(line =>
			line.Contains("\"Checksum\":\"3f1c0a9e\"", StringComparison.Ordinal)
			&& line.Contains("\"SchemaUId\":", StringComparison.Ordinal)
			&& line.Contains("\"PackageUId\":", StringComparison.Ordinal)
			&& !line.Contains("\"checksum\"", StringComparison.Ordinal)));
	}

	[Test]
	[Description("A successful create returns the SysSchema.Checksum that the read-back by UId reports for the new schema.")]
	public void TryCreate_ShouldReturnChecksum_WhenByUIdReadReturnsIt() {
		// Arrange
		_byUIdResponse = () => """{"success": true, "rows": [{"Checksum": "3f1c0a9e"}]}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the create itself succeeded; error: {0}", response.Error);
		response.Checksum.Should().Be("3f1c0a9e",
			because: "create returns the checksum read back by UId, which a guarded write needs");
	}

	[Test]
	[Description("A blank server checksum is returned as no checksum, not as an empty string, and does not fail the create.")]
	public void TryCreate_ShouldOmitChecksum_WhenServerChecksumIsBlank() {
		// Arrange
		_byUIdResponse = () => """{"success": true, "rows": [{"Checksum": "  "}]}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the create itself succeeded; error: {0}", response.Error);
		response.Checksum.Should().BeNull(because: "a blank server checksum cannot guard a write");
	}
}
