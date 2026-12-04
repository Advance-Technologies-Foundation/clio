namespace Clio.Tests.Command;

using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Property("Module", "Command")]
internal class ClientUnitSchemaCreateCommandTests : BaseCommandTests<ClientUnitSchemaCreateOptions> {
	private const string PackageUId = "bb000000-0000-0000-0000-000000000001";

	private IApplicationClient _applicationClient;
	private ICaptionCultureResolver _captionCultureResolver;
	private ILogger _logger;
	private ClientUnitSchemaCreateCommand _command;
	private List<string> _postedUrls;
	private Func<string> _byUIdResponse;

	public override void Setup() {
		base.Setup();
		_postedUrls = [];
		_byUIdResponse = () => """{"success": true, "rows": []}""";
		_captionCultureResolver.Resolve(Arg.Any<EnvironmentOptions>(), Arg.Any<string>()).Returns("en-US");
		_applicationClient.ExecutePostRequest(default, default).ReturnsForAnyArgs(ci => {
			string url = ci.ArgAt<string>(0);
			string body = ci.ArgAt<string>(1);
			_postedUrls.Add(url);
			if (url.EndsWith("/SaveSchema", StringComparison.Ordinal)) {
				return """{"success": true}""";
			}
			if (body.Contains("\"byUId\"", StringComparison.Ordinal)) {
				return _byUIdResponse();
			}
			return body.Contains("SysPackage", StringComparison.Ordinal)
				? $$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}"""
				: """{"success": true, "rows": []}""";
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
	[Description("ENG-108458: the CLI prints the create response with Json.NET's PascalCase keys - Checksum next to SchemaUId and PackageUId - as create-client-unit-schema.md documents; the camelCase keys belong to the MCP tool.")]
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
	[Description("ENG-108458 S3: a successful create returns the SysSchema.Checksum the by-UId read reports for the new schema.")]
	public void TryCreate_ShouldReturnChecksum_WhenByUIdReadReturnsIt() {
		// Arrange
		_byUIdResponse = () => """{"success": true, "rows": [{"Checksum": "3f1c0a9e"}]}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the create itself succeeded; error: {0}", response.Error);
		response.Checksum.Should().Be("3f1c0a9e",
			because: "create reports the server checksum read after the save; it is informational, a guarded write takes its checksum from get-client-unit-schema");
	}

	[Test]
	[Description("ENG-108458 S3: a by-UId checksum read that reports success=false leaves the checksum out and keeps the create successful.")]
	public void TryCreate_ShouldOmitChecksum_WhenByUIdReadFails() {
		// Arrange
		_byUIdResponse = () => """{"success": false, "rows": []}""";
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the schema is already saved, so a failed checksum read must not fail the create");
		response.Success.Should().BeTrue(because: "the checksum read is best-effort");
		response.Checksum.Should().BeNull(because: "no checksum could be read");
	}

	[Test]
	[Description("ENG-108458 S3: a by-UId checksum read that throws leaves the checksum out and keeps the create successful.")]
	public void TryCreate_ShouldOmitChecksum_WhenByUIdReadThrows() {
		// Arrange
		_byUIdResponse = () => throw new InvalidOperationException("transport failure");
		ClientUnitSchemaCreateOptions options = new() { SchemaName = "UsrHelperModule", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out ClientUnitSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the schema is already saved, so a throwing checksum read must not fail the create; error: {0}",
			response.Error);
		response.Success.Should().BeTrue(because: "the checksum read is best-effort");
		response.Checksum.Should().BeNull(because: "the read threw before returning a checksum");
	}

	[Test]
	[Description("ENG-108458 S3: a blank server checksum is returned as no checksum, not as an empty string.")]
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
