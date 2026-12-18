namespace Clio.Tests.Command;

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
internal class GetClientUnitSchemaCommandTests : BaseCommandTests<GetClientUnitSchemaOptions> {
	private const string TestBase = "http://test";
	private const string SelectQueryUrl = TestBase + "/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = TestBase + "/ServiceModel/ClientUnitSchemaDesignerService.svc/GetSchema";
	private const string SchemaUId = "aa000000-0000-0000-0000-000000000001";

	private static string SchemaFoundJson =>
		$$$"""{"success": true, "rows": [{"UId": "{{{SchemaUId}}}"}]}""";

	private static string GetSchemaSuccessJson =>
		$$$"""
		{
		  "success": true,
		  "schema": {
		    "uId": "{{{SchemaUId}}}",
		    "name": "UsrHelper",
		    "body": "define('UsrHelper', []);",
		    "caption": [{"cultureName": "en-US", "value": "Usr Helper"}],
		    "package": {"name": "Custom"}
		  }
		}
		""";

	private static string GetSchemaFullHierarchyJson =>
		$$$"""
		{
		  "success": true,
		  "schema": {
		    "uId": "{{{SchemaUId}}}",
		    "name": "UsrHelper",
		    "body": "define('UsrHelper', []);",
		    "caption": [{"cultureName": "en-US", "value": "Usr Helper"}],
		    "package": {"name": "Custom"},
		    "localizableStrings": [
		      {"name": "Cap1", "parentSchemaUId": "p1", "uId": "ls1",
		       "values": [{"cultureName": "en-US", "value": "Caption One"}]}
		    ]
		  }
		}
		""";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private System.IO.Abstractions.TestingHelpers.MockFileSystem _ioFileSystem;
	private ILogger _logger;
	private ICaptionCultureResolver _captionCultureResolver;
	private GetClientUnitSchemaCommand _command;

	// An output-file under the OS temp root — one of the two locations OutputPathConfinement allows.
	private string AllowedOutput(string fileName) =>
		_ioFileSystem.Path.Combine(_ioFileSystem.Path.GetTempPath(), "gcus-out", fileName);

	public override void Setup() {
		base.Setup();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetClientUnitDesignerSchema).Returns(GetSchemaUrl);
		_command = Container.GetRequiredService<GetClientUnitSchemaCommand>();
	}

	public override void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_serviceUrlBuilder.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		_captionCultureResolver.ClearReceivedCalls();
		base.TearDown();
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_ioFileSystem = new System.IO.Abstractions.TestingHelpers.MockFileSystem();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(_applicationClient);
		containerBuilder.AddSingleton(_serviceUrlBuilder);
		containerBuilder.AddSingleton<System.IO.Abstractions.IFileSystem>(_ioFileSystem);
		_captionCultureResolver = Substitute.For<ICaptionCultureResolver>();
		containerBuilder.AddSingleton(_logger);
		containerBuilder.AddSingleton(_captionCultureResolver);
	}

	[Test]
	public void TryGetSchema_Rejects_Missing_Schema_Name() {
		var options = new GetClientUnitSchemaOptions();

		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("schema-name");
	}

	[Test]
	public void TryGetSchema_Fails_When_Schema_Not_Found() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": true, "rows": []}""");
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrMissing" };

		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("UsrMissing").And.Contain("not found");
	}

	[Test]
	public void TryGetSchema_Returns_Body_And_Metadata_On_Success() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper" };

		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		result.Should().BeTrue();
		response.Success.Should().BeTrue();
		response.SchemaName.Should().Be("UsrHelper");
		response.SchemaUId.Should().Be(SchemaUId);
		response.PackageName.Should().Be("Custom");
		response.Caption.Should().Be("Usr Helper");
		response.Body.Should().Be("define('UsrHelper', []);");
		response.BodyLength.Should().Be("define('UsrHelper', []);".Length);
	}

	[Test]
	[Description("TryGetSchema returns the caption in the connected user's profile culture, not the culture GetSchema lists first (ENG-103380).")]
	public void TryGetSchema_Returns_Caption_In_Profile_Culture() {
		// Arrange
		string multiCultureJson = $$$"""
			{
			  "success": true,
			  "schema": {
			    "uId": "{{{SchemaUId}}}",
			    "name": "UsrHelper",
			    "body": "define('UsrHelper', []);",
			    "caption": [
			      {"cultureName": "ru-RU", "value": "Страница записи"},
			      {"cultureName": "id-ID", "value": "Halaman tab dengan area kiri"},
			      {"cultureName": "en-US", "value": "Form page"},
			      {"cultureName": "de-DE", "value": "Formularseite"}
			    ],
			    "package": {"name": "Custom"}
			  }
			}
			""";
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(multiCultureJson);
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper" };
		_captionCultureResolver.Resolve(Arg.Is<EnvironmentSettings>(s => ReferenceEquals(s, EnvironmentSettings)), null)
			.Returns("de-DE");

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "the schema loads successfully");
		response.Caption.Should().Be("Formularseite",
			because: "the caption must be in the user's profile culture (de-DE), not the first listed ru-RU entry");
		_captionCultureResolver.Received(1).Resolve(
			Arg.Is<EnvironmentSettings>(s => ReferenceEquals(s, EnvironmentSettings)), default(string)!);
	}

	[Test]
	[Description("TryGetSchema falls back to the en-US caption without a profile lookup when the command has no environment settings.")]
	public void TryGetSchema_Returns_EnUs_Caption_When_EnvironmentSettings_Null() {
		// Arrange
		string multiCultureJson = $$$"""
			{
			  "success": true,
			  "schema": {
			    "uId": "{{{SchemaUId}}}",
			    "name": "UsrHelper",
			    "body": "define('UsrHelper', []);",
			    "caption": [
			      {"cultureName": "ru-RU", "value": "Страница записи"},
			      {"cultureName": "en-US", "value": "Form page"},
			      {"cultureName": "de-DE", "value": "Formularseite"}
			    ],
			    "package": {"name": "Custom"}
			  }
			}
			""";
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(multiCultureJson);
		var command = new GetClientUnitSchemaCommand(
			_applicationClient, _serviceUrlBuilder, _ioFileSystem, _logger, _captionCultureResolver, null);
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper" };

		// Act
		bool result = command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "the schema loads successfully");
		response.Caption.Should().Be("Form page",
			because: "without environment settings there is no profile culture, so the en-US caption is returned");
		_captionCultureResolver.DidNotReceiveWithAnyArgs().Resolve(default(EnvironmentSettings)!, default(string)!);
	}

	[Test]
	[Description("TryGetSchema writes only the body to the output file and omits it from the response when --output-file is set.")]
	public void TryGetSchema_Writes_Body_To_File_When_OutputFile_Provided() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		string outputFile = AllowedOutput("UsrHelper.js");
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper", OutputFile = outputFile };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "an existing schema is fetched and written");
		response.Body.Should().BeNull(because: "with an output file the body goes to disk, not the response");
		response.BodyLength.Should().Be("define('UsrHelper', []);".Length, because: "the length is still reported");
		string writtenPath = _ioFileSystem.Path.GetFullPath(outputFile);
		_ioFileSystem.File.Exists(writtenPath).Should().BeTrue(
			because: "the body is atomically written to the confined, resolved output path");
		_ioFileSystem.File.ReadAllText(writtenPath).Should().Be("define('UsrHelper', []);",
			because: "the raw body is written verbatim");
	}

	[Test]
	[Description("TryGetSchema rejects an output-file that escapes the workspace and OS temp dir, failing before any write instead of overwriting an arbitrary file.")]
	public void TryGetSchema_Rejects_OutputFile_Outside_AllowedZones() {
		// Arrange — cwd under temp so the anchor is known; output-file traverses out of temp to a sibling
		string tempRoot = _ioFileSystem.Path.GetFullPath(_ioFileSystem.Path.GetTempPath());
		string workspace = _ioFileSystem.Path.Combine(tempRoot, "gcus-ws");
		_ioFileSystem.Directory.CreateDirectory(workspace);
		_ioFileSystem.Directory.SetCurrentDirectory(workspace);
		string escape = _ioFileSystem.Path.Combine(tempRoot, "..", "gcus-escape", "UsrHelper.js");
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper", OutputFile = escape };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeFalse(because: "an output-file escaping both allowed zones must not be written");
		response.Error.Should().Contain("output-file",
			because: "the failure names the offending option so the caller can correct it");
		_ioFileSystem.File.Exists(_ioFileSystem.Path.GetFullPath(escape)).Should().BeFalse(
			because: "no file may be written when the path is rejected");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	[Test]
	[Description("TryGetSchema refuses to overwrite an existing output-file, failing before any write so the additive Destructive=false contract stays honest.")]
	public void TryGetSchema_Refuses_To_Overwrite_Existing_OutputFile() {
		// Arrange — an allowed (temp) output-file that already exists on disk
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		string outputFile = AllowedOutput("UsrHelper.existing.js");
		_ioFileSystem.Directory.CreateDirectory(_ioFileSystem.Path.GetDirectoryName(outputFile));
		_ioFileSystem.File.WriteAllText(outputFile, "old content");
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper", OutputFile = outputFile };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeFalse(because: "an existing output-file must not be silently overwritten");
		response.Error.Should().Contain("already exists",
			because: "the caller is told why the write was refused");
		_ioFileSystem.File.ReadAllText(outputFile).Should().Be("old content",
			because: "the existing file is left untouched when the write is refused");
		_ioFileSystem.AllFiles.Should().HaveCount(1,
			because: "no additional file is written when the target already exists");
	}

	[Test]
	[Description("TryGetSchema with --full-hierarchy returns the merged localizable strings and their count in the response.")]
	public void TryGetSchema_ReturnsMergedLocalizableStrings_WhenFullHierarchy() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaFullHierarchyJson);
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper", FullHierarchy = true };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "a full-hierarchy read of an existing schema succeeds");
		response.FullHierarchy.Should().BeTrue(because: "the response echoes the full-hierarchy mode");
		response.LocalizableStringCount.Should().Be(1, because: "the merged schema carries one localizable string");
		response.LocalizableStrings.Should().ContainSingle(
				because: "the merged strings are surfaced in the response when no output file is set")
			.Which.Name.Should().Be("Cap1", because: "the string key is read from the merged schema");
	}

	[Test]
	[Description("TryGetSchema with --full-hierarchy and --output-file writes the documented localizable-strings contract, not a raw DTO dump.")]
	public void TryGetSchema_WritesLocalizableStringsContract_WhenFullHierarchyAndOutputFile() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaFullHierarchyJson);
		string outputFile = AllowedOutput("UsrHelper.fh.json");
		var options = new GetClientUnitSchemaOptions {
			SchemaName = "UsrHelper", FullHierarchy = true, OutputFile = outputFile
		};

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "the schema resolves and the contract is written");
		response.LocalizableStrings.Should().BeNull(
			because: "with an output file the strings go to disk, not the response");
		string writtenPath = _ioFileSystem.Path.GetFullPath(outputFile);
		_ioFileSystem.File.Exists(writtenPath).Should().BeTrue(
			because: "the contract is atomically written to the confined, resolved output path");
		JObject written = JObject.Parse(_ioFileSystem.File.ReadAllText(writtenPath));
		written["schemaName"]!.ToString().Should().Be("UsrHelper", because: "the contract documents the schema name");
		written["fullHierarchy"]!.Value<bool>().Should().BeTrue(because: "the contract records the full-hierarchy mode");
		written["body"]!.ToString().Should().Be("define('UsrHelper', []);",
			because: "the single top-layer body is preserved (the view is not folded)");
		JArray strings = (JArray)written["localizableStrings"]!;
		strings.Should().ContainSingle(because: "the merged localizable strings are the contract's payload");
		strings[0]!["name"]!.ToString().Should().Be("Cap1", because: "each entry carries its key");
		strings[0]!["parentSchemaUId"]!.ToString().Should().Be("p1",
			because: "parentSchemaUId provenance is preserved in the contract");
	}

	[Test]
	[Description("TryGetSchema with --schema-uid loads that exact UId directly and issues no name-resolution SelectQuery (only the best-effort by-UId checksum read).")]
	public void TryGetSchema_BypassesNameResolution_WhenSchemaUidProvided() {
		// Arrange — only the GetSchema call is stubbed; a SelectQuery, if issued, would return null and fail
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		var options = new GetClientUnitSchemaOptions { SchemaUId = SchemaUId };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "an explicit schema-uid resolves directly to a body");
		response.SchemaUId.Should().Be(SchemaUId, because: "the provided UId is used verbatim");
		_applicationClient.DidNotReceive().ExecutePostRequest(SelectQueryUrl,
			Arg.Is<string>(body => !body.Contains("\"byUId\"")));
	}

	[Test]
	public void TryGetSchema_Fails_When_GetSchema_Returns_No_Schema_Object() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": false}""");
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper" };

		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("UsrHelper").And.Contain("ClientUnitSchemaDesignerService");
	}

	[Test]
	[Description("TryGetSchema fails when a --schema-uid load bypasses name resolution but GetSchema returns no schema object; the error names the requested UId and the designer service.")]
	public void TryGetSchema_Fails_When_SchemaUid_Load_Returns_No_Schema_Object() {
		// Arrange — schema-uid drives a direct load; no SelectQuery is stubbed because name resolution is bypassed,
		// and the designer service answers with no "schema" node so the load fails
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": false}""");
		var options = new GetClientUnitSchemaOptions { SchemaUId = SchemaUId };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeFalse(because: "a schema-uid load that returns no schema object cannot produce a body");
		response.Success.Should().BeFalse(because: "the command must report failure when the load fails");
		response.Error.Should().Contain(SchemaUId).And.Contain("ClientUnitSchemaDesignerService",
			because: "with no schema name the error labels the load by the requested UId and names the designer service");
		_applicationClient.DidNotReceive().ExecutePostRequest(SelectQueryUrl,
			Arg.Is<string>(body => !body.Contains("\"byUId\"")));
	}

	[Test]
	[Description("AC3: the read returns the layer's schemaUId, packageUId and checksum, read before the body so a concurrent save can only cost a spurious conflict.")]
	public void TryGetSchema_Returns_Layer_Identity_And_Checksum() {
		// Arrange
		System.Collections.Generic.List<string> order = [];
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(ci => {
			string body = ci.ArgAt<string>(1);
			if (body.Contains("\"byUId\"")) {
				order.Add("checksum");
				return """{"success": true, "rows": [{"Checksum": "c42", "PackageUId": "bb000000-0000-0000-0000-000000000001"}]}""";
			}
			return SchemaFoundJson;
		});
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(_ => {
			order.Add("body");
			return GetSchemaSuccessJson;
		});
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper" };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "the schema exists");
		response.SchemaUId.Should().Be(SchemaUId, because: "the read names the layer it returned");
		response.Checksum.Should().Be("c42", because: "the checksum is what update-client-unit-schema accepts as checksum");
		response.PackageUId.Should().Be("bb000000-0000-0000-0000-000000000001",
			because: "the owning package UId is what update-client-unit-schema accepts as target-package-uid");
		order.Should().Equal(["checksum", "body"],
			because: "a checksum read after the body could be newer than the body and hide a concurrent save");
	}

	[Test]
	[Description("A failed checksum lookup leaves checksum out but never fails the read.")]
	public void TryGetSchema_Succeeds_Without_Checksum_When_Lookup_Fails() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(ci =>
			ci.ArgAt<string>(1).Contains("\"byUId\"") ? """{"success": false}""" : SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper" };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "the checksum is best-effort; the body was read");
		response.Checksum.Should().BeNull(because: "no checksum could be read");
		System.Text.Json.JsonSerializer.Serialize(response).Should().NotContain("\"checksum\"",
			because: "an unavailable checksum is omitted, not sent as null");
	}
	[TestCase("bb000000-0000-0000-0000-0000000000c0", "custom-1")]
	[TestCase("bb000000-0000-0000-0000-0000000000ba", "base-1")]
	[TestCase("bb000000-0000-0000-0000-0000000000ff", null)]
	[TestCase(null, null)]
	[Description("AC3: one schema UId stored in two packages — the read returns the checksum of the row whose package matches the loaded body, and omits it when no row matches or the loaded package is unknown.")]
	public void TryGetSchema_Returns_The_Checksum_Of_The_Loaded_Package_When_The_UId_Is_Shared(
		string loadedPackageUId, string expectedChecksum) {
		// Arrange
		string package = loadedPackageUId is null ? "{\"name\": \"Custom\"}" : "{\"uId\": \"" + loadedPackageUId + "\", \"name\": \"Custom\"}";
		string getSchemaJson = GetSchemaSuccessJson.Replace("{\"name\": \"Custom\"}", package);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(ci =>
			ci.ArgAt<string>(1).Contains("\"byUId\"")
				? """{"success": true, "rows": [{"Checksum": "base-1", "PackageUId": "bb000000-0000-0000-0000-0000000000ba"}, {"Checksum": "custom-1", "PackageUId": "BB000000-0000-0000-0000-0000000000C0"}]}"""
				: SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(getSchemaJson);
		var options = new GetClientUnitSchemaOptions { SchemaName = "UsrHelper" };

		// Act
		bool result = _command.TryGetSchema(options, out GetClientUnitSchemaResponse response);

		// Assert
		result.Should().BeTrue(because: "the body was read; the checksum is best-effort");
		response.Checksum.Should().Be(expectedChecksum,
			because: "only the row of the loaded body's package carries that body's checksum");
		if (loadedPackageUId is not null) {
			response.PackageUId.Should().BeEquivalentTo(loadedPackageUId,
				because: "the read names the package of the layer it returned");
		}
	}
}
