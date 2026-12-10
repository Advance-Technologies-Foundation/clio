using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Common;
using Clio.Workspaces;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// <c>create-data-binding --from-environment</c>: writes one stored DB binding to disk as the platform package export
/// does. The stored values below are shaped like the ones read from a Creatio 10.2.959 stand (ENG-106290).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
internal sealed class CreateDataBindingFromEnvironmentTests : BaseClioModuleTests {
	private const string PackageName = "TestPkg";
	private const string BindingName = "SysDetail_TestPkg";
	private const string SelectUrl = "http://localhost/0/DataService/json/SyncReply/SelectQuery";
	private const string ApplicationInfoUrl = "http://localhost/0/ServiceModel/ApplicationInfoService.svc/GetApplicationInfo";
	private const string RegistrationId = "0292fcc5-22f0-44c0-9677-f602c7f09d7e";
	private const string BindingUId = "dba513e4-9693-4900-9008-a9d76f938c6e";
	private const char ByteOrderMark = '﻿';
	private const string StoredData =
		"{\r\n\t\"PackageData\": [\r\n\t\t{\r\n\t\t\t\"Row\": [\r\n\t\t\t\t{\r\n\t\t\t\t\t\"SchemaColumnUId\": \"ae0e45ca-c495-4fe7-a39d-3ab7278e1617\",\r\n\t\t\t\t\t\"Value\": \"68b50750-f294-4211-aee8-c5288b29ecb5\"\r\n\t\t\t\t},\r\n\t\t\t\t{\r\n\t\t\t\t\t\"SchemaColumnUId\": \"8585929c-62ae-4673-ae8d-bb37f87e5144\",\r\n\t\t\t\t\t\"Value\": \"null\",\r\n\t\t\t\t\t\"DisplayValue\": \"null\"\r\n\t\t\t\t}\r\n\t\t\t]\r\n\t\t}\r\n\t]\r\n}\r\n";
	private const string StoredEnglish =
		"{\r\n  \"PackageData\": [\r\n    {\r\n      \"Row\": [\r\n        {\r\n          \"SchemaColumnUId\": \"ae0e45ca-c495-4fe7-a39d-3ab7278e1617\",\r\n          \"ColumnName\": \"Id\",\r\n          \"Value\": \"68b50750-f294-4211-aee8-c5288b29ecb5\"\r\n        },\r\n        {\r\n          \"SchemaColumnUId\": \"49ad8ee2-65a6-4cdd-b8f6-85c2f10a54dc\",\r\n          \"ColumnName\": \"Caption\",\r\n          \"Value\": \"Test detail\"\r\n        }\r\n      ]\r\n    }\r\n  ]\r\n}";
	private const string StoredUkrainian =
		"{\r\n  \"PackageData\": [\r\n    {\r\n      \"Row\": [\r\n        {\r\n          \"SchemaColumnUId\": \"ae0e45ca-c495-4fe7-a39d-3ab7278e1617\",\r\n          \"ColumnName\": \"Id\",\r\n          \"Value\": \"68b50750-f294-4211-aee8-c5288b29ecb5\"\r\n        },\r\n        {\r\n          \"SchemaColumnUId\": \"49ad8ee2-65a6-4cdd-b8f6-85c2f10a54dc\",\r\n          \"ColumnName\": \"Caption\",\r\n          \"Value\": \"Тестова деталь\"\r\n        }\r\n      ]\r\n    }\r\n  ]\r\n}";

	private static readonly string WorkspaceRoot =
		Path.Combine(Path.GetTempPath(), $"clio-create-data-binding-from-env-{Guid.NewGuid():N}");

	private CreateDataBindingCommand _command = null!;
	private IApplicationClient _applicationClient = null!;
	private ILogger _logger = null!;
	private string _registrationRowsJson = string.Empty;
	private string _localizationRowsJson = string.Empty;
	private string _columnRowsJson = string.Empty;
	private string _applicationInfoJson = string.Empty;
	private readonly List<string> _registrationRequestBodies = [];

	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<CreateDataBindingCommand>();
		_registrationRowsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object> {
				["Id"] = RegistrationId,
				["UId"] = BindingUId,
				["Name"] = BindingName,
				["InstallType"] = 1,
				["ModifiedOn"] = "2026-11-10T12:50:57.000",
				["SchemaUId"] = "363c2008-c733-407d-9b01-9e6a7cd9a77a",
				["SchemaName"] = "SysDetail",
				["Data"] = StoredData
			}
		});
		_localizationRowsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object> { ["CultureName"] = "en-US", ["Data"] = StoredEnglish },
			new Dictionary<string, object> { ["CultureName"] = "uk-UA", ["Data"] = StoredUkrainian },
			new Dictionary<string, object> { ["CultureName"] = "de-DE", ["Data"] = "{\"PackageData\":[]}" }
		});
		_columnRowsJson = JsonSerializer.Serialize(new[] {
			ColumnRow("ae0e45ca-c495-4fe7-a39d-3ab7278e1617", "Id", isKey: true, isForceUpdate: false,
				"23018567-a13c-4320-8687-fd6f9e3699bd"),
			ColumnRow("8585929c-62ae-4673-ae8d-bb37f87e5144", "DetailSchemaUId", isKey: false, isForceUpdate: true,
				"b295071f-7ea9-4e62-8d1a-919bf3732ff2"),
			ColumnRow("49ad8ee2-65a6-4cdd-b8f6-85c2f10a54dc", "Caption", isKey: false, isForceUpdate: false,
				"ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd")
		});
		_applicationInfoJson = ApplicationInfo(0);
	}

	public override void TearDown() {
		base.TearDown();
		_registrationRequestBodies.Clear();
		_applicationClient.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
	}

	protected override MockFileSystem CreateFs() {
		return new MockFileSystem(new Dictionary<string, MockFileData> {
			[WorkspacePath(".clio", "workspaceSettings.json")] = new("{}"),
			[WorkspacePath("packages", PackageName, "descriptor.json")] = new("{}"),
			[WorkspacePath("packages", PackageName, "Data", "SysModule_TestPkg", "data.json")] = new("{\"keep\":true}")
		}, WorkspaceRoot);
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(callInfo => callInfo.ArgAt<string>(0) == ApplicationInfoUrl
				? _applicationInfoJson
				: BuildSelectResponse(callInfo.ArgAt<string>(1)));
		_logger = Substitute.For<ILogger>();
		IWorkspacePathBuilder workspacePathBuilder = Substitute.For<IWorkspacePathBuilder>();
		workspacePathBuilder.RootPath.Returns(WorkspaceRoot);
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetApplicationInfo).Returns(ApplicationInfoUrl);
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => $"http://localhost/0/{callInfo.ArgAt<string>(0)}");

		containerBuilder.AddTransient(_ => _applicationClient);
		containerBuilder.AddTransient(_ => _logger);
		containerBuilder.AddTransient(_ => workspacePathBuilder);
		containerBuilder.AddTransient(_ => serviceUrlBuilder);
	}

	[Test]
	[Description("Writes ModifiedOnUtc cut to whole seconds, as the platform's descriptor does, when the stored ModifiedOn carries milliseconds (seen on PostgreSQL) (ENG-106290).")]
	public void Execute_ShouldWriteModifiedOnInWholeSeconds_WhenStoredModifiedOnHasMilliseconds() {
		// Arrange
		SetStoredModifiedOn("2026-11-17T14:51:42.522");

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "the binding exists on the environment");
		JsonNode.Parse(ReadBindingFile("descriptor.json"))!["Descriptor"]!["ModifiedOnUtc"]!.GetValue<string>()
			.Should().Be("/Date(1794927102000)/",
				because: "the export writes the registration's ModifiedOn without its milliseconds");
	}

	[TestCase(0, "2026-11-10T12:50:57.000")]
	[TestCase(120, "2026-11-10T14:50:57.000")]
	[TestCase(-300, "2026-11-10T07:50:57.000")]
	[Description("Converts the registration's ModifiedOn, which DataService returns in the session's time zone without an offset, to UTC with the session's userTimezoneOffset, so ModifiedOnUtc names the same instant whatever zone the session is in.")]
	public void Execute_ShouldWriteModifiedOnInUtc_WhenSessionIsInAnotherZone(int offsetMinutes, string sessionLocal) {
		// Arrange
		_applicationInfoJson = ApplicationInfo(offsetMinutes);
		SetStoredModifiedOn(sessionLocal);

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "the stored binding is readable");
		JsonNode.Parse(ReadBindingFile("descriptor.json"))!["Descriptor"]!["ModifiedOnUtc"]!.GetValue<string>()
			.Should().Be("/Date(1794315057000)/",
				because: "12:50:57 UTC is the same instant in every session zone, and the descriptor stores UTC");
	}

	[Test]
	[Description("Reads ModifiedOn through DataService in the same session as the offset, never over OData: once a session has applied its zone, OData returns session-local times labelled Z.")]
	public void Execute_ShouldNotReadModifiedOnOverOData_WhenFromEnvironment() {
		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "the stored binding is readable");
		_applicationClient.DidNotReceive().ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.Received(1).ExecutePostRequest(ApplicationInfoUrl, Arg.Any<string>(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>());
		_registrationRequestBodies.Should().ContainSingle(because: "the registration is read in one select")
			.Which.Should().Contain("\"ModifiedOn\"", because: "ModifiedOn is read with the registration, through DataService");
	}

	[TestCase("2026-11-10T12:50:57Z")]
	[TestCase("2026-11-10T14:50:57+02:00")]
	[Description("Takes a ModifiedOn that carries its own zone as that zone says, and does not apply the session offset to it again.")]
	public void ToDescriptorModifiedOn_ShouldIgnoreSessionOffset_WhenValueCarriesAZone(string modifiedOn) {
		// Act
		string result = DataBindingSnapshotReader.ToDescriptorModifiedOn(modifiedOn, TimeSpan.FromMinutes(120), Guid.Empty);

		// Assert
		result.Should().Be("/Date(1794315057000)/", because: "a value with a zone already names its instant");
	}

	[Test]
	[Description("Refuses, and writes nothing, when the environment does not report the session's time-zone offset, because ModifiedOn could not be converted to UTC.")]
	public void Execute_ShouldFailAndWriteNothing_WhenSessionOffsetIsMissing() {
		// Arrange
		_applicationInfoJson = """{"applicationInfo":{"sysValues":{}}}""";

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(1, because: "a ModifiedOn in an unknown zone cannot be written as UTC");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("time-zone offset")));
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Writes the stored registration as descriptor.json: the DB UId, name, ModifiedOn in UTC, install type, schema and columns with their IsForceUpdate and IsKey flags.")]
	public void Execute_ShouldWriteDescriptorFromStoredRegistration_WhenFromEnvironment() {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "the binding exists on the environment");
		JsonNode descriptor = JsonNode.Parse(ReadBindingFile("descriptor.json"))!["Descriptor"]!;
		descriptor["UId"]!.GetValue<string>().Should().Be(BindingUId,
			because: "the folder must describe the DB binding, not a new one");
		descriptor["Name"]!.GetValue<string>().Should().Be(BindingName, because: "the descriptor keeps the stored binding name");
		descriptor["ModifiedOnUtc"]!.GetValue<string>().Should().Be("/Date(1794315057000)/",
			because: "the export writes the registration's ModifiedOn in UTC milliseconds");
		descriptor["InstallType"]!.GetValue<int>().Should().Be(1, because: "the stored install type wins");
		descriptor["Schema"]!["Name"]!.GetValue<string>().Should().Be("SysDetail", because: "the schema comes from the registration");
		descriptor["Schema"]!["UId"]!.GetValue<string>().Should().Be("363c2008-c733-407d-9b01-9e6a7cd9a77a",
			because: "the schema UId comes from the registration");
		JsonArray columns = descriptor["Columns"]!.AsArray();
		columns.Select(column => column!["ColumnName"]!.GetValue<string>()).Should().Equal(
			["Caption", "DetailSchemaUId", "Id"], because: "the stored columns are written, ordered by name");
		columns.Single(column => column!["ColumnName"]!.GetValue<string>() == "Id")!["IsKey"]!.GetValue<bool>()
			.Should().BeTrue(because: "the stored key flag must survive");
		columns.Single(column => column!["ColumnName"]!.GetValue<string>() == "DetailSchemaUId")!["IsForceUpdate"]!
			.GetValue<bool>().Should().BeTrue(because: "the stored IsForceUpdate flag must survive");
	}

	[Test]
	[Description("Copies a stored File column and its base64 value as they are, so the template file of a printable reaches the package folder.")]
	public void Execute_ShouldCopyStoredFileColumnAndValue_WhenFromEnvironment() {
		// Arrange
		const string fileTypeUId = "ba40cfc5-f554-4c26-8f57-1bb29cf43c4e";
		const string fileColumnUId = "52d2c1a2-6b0e-4b8a-9d0b-6c2a7d0e1f11";
		string templateBase64 = Convert.ToBase64String([0x50, 0x4B, 0x03, 0x04]);
		string storedData = "{\"PackageData\":[{\"Row\":[{\"SchemaColumnUId\":\"ae0e45ca-c495-4fe7-a39d-3ab7278e1617\","
			+ "\"Value\":\"68b50750-f294-4211-aee8-c5288b29ecb5\"},{\"SchemaColumnUId\":\"" + fileColumnUId
			+ "\",\"Value\":\"" + templateBase64 + "\"}]}]}";
		_registrationRowsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object> {
				["Id"] = RegistrationId,
				["UId"] = BindingUId,
				["Name"] = BindingName,
				["InstallType"] = 0,
				["ModifiedOn"] = "2026-11-10T12:50:57.000",
				["SchemaUId"] = "363c2008-c733-407d-9b01-9e6a7cd9a77a",
				["SchemaName"] = "SysDetail",
				["Data"] = storedData
			}
		});
		_localizationRowsJson = "[]";
		_columnRowsJson = JsonSerializer.Serialize(new[] {
			ColumnRow("ae0e45ca-c495-4fe7-a39d-3ab7278e1617", "Id", isKey: true, isForceUpdate: false,
				"23018567-a13c-4320-8687-fd6f9e3699bd"),
			ColumnRow(fileColumnUId, "File", isKey: false, isForceUpdate: false, fileTypeUId)
		});

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "the binding exists on the environment");
		ReadBindingFile("data.json").Should().Contain(templateBase64,
			because: "the stored template bytes are copied as they are");
		JsonNode.Parse(ReadBindingFile("descriptor.json"))!["Descriptor"]!["Columns"]!.AsArray()
			.Single(column => column!["ColumnName"]!.GetValue<string>() == "File")!["DataTypeValueUId"]!
			.GetValue<string>().Should().Be(fileTypeUId, because: "the stored File type is kept, not re-derived");
	}

	[Test]
	[Description("Writes data.json and each culture's Localization file verbatim from the stored snapshots, skips a culture whose snapshot has no rows, and writes an empty filter.json.")]
	public void Execute_ShouldWriteStoredSnapshotsVerbatim_WhenFromEnvironment() {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "the binding exists on the environment");
		ReadBindingFile("data.json").Should().Be(StoredData,
			because: "the stored snapshot keeps the export's shapes, such as an empty lookup as \"null\"");
		ReadBindingFile("Localization", "data.en-US.json").Should().Be(StoredEnglish,
			because: "each culture snapshot is written verbatim");
		ReadBindingFile("Localization", "data.uk-UA.json").Should().Be(StoredUkrainian,
			because: "each culture snapshot is written verbatim");
		FileSystem.File.Exists(BindingPath("Localization", "data.de-DE.json")).Should().BeFalse(
			because: "a culture without stored rows gets no file");
		ReadBindingFile("filter.json").Should().BeEmpty(because: "the export writes an empty filter.json");
	}

	[Test]
	[Description("Replaces an existing binding folder of the same schema, drops a stale Localization folder when the binding has no culture snapshot, and leaves every other binding folder untouched.")]
	public void Execute_ShouldReplaceOnlyTheBindingFolder_WhenFolderAlreadyExists() {
		// Arrange
		_localizationRowsJson = "[]";
		FileSystem.AddFile(BindingPath("descriptor.json"),
			new MockFileData("""{"Descriptor":{"UId":"11111111-1111-1111-1111-111111111111","Schema":{"Name":"SysDetail"},"Columns":[]}}"""));
		FileSystem.AddFile(BindingPath("data.json"), new MockFileData("""{"PackageData":[]}"""));
		FileSystem.AddFile(BindingPath("Localization", "data.en-US.json"), new MockFileData("stale"));

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "an existing folder of the same schema is replaced");
		JsonNode.Parse(ReadBindingFile("descriptor.json"))!["Descriptor"]!["UId"]!.GetValue<string>()
			.Should().Be(BindingUId, because: "the descriptor is rewritten with the DB UId");
		ReadBindingFile("data.json").Should().Be(StoredData, because: "data.json is rewritten from the stored snapshot");
		FileSystem.Directory.Exists(BindingPath("Localization")).Should().BeFalse(
			because: "the export has no Localization folder for a binding without culture snapshots");
		FileSystem.File.ReadAllText(WorkspacePath("packages", PackageName, "Data", "SysModule_TestPkg", "data.json"))
			.Should().Be("{\"keep\":true}", because: "only the requested binding folder is written");
	}

	[Test]
	[Description("Fails naming the binding and package, and writes nothing, when the package has no binding by that name.")]
	public void Execute_ShouldFailAndWriteNothing_WhenBindingIsNotFound() {
		// Arrange
		_registrationRowsJson = "[]";

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(1, because: "there is no binding to write");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains($"'{BindingName}'") && message.Contains($"'{PackageName}'") && message.Contains("not found")));
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a failed read writes nothing");
	}

	[TestCase("--values")]
	[TestCase("--localizations")]
	[Description("Refuses --values or --localizations together with --from-environment before any request is sent.")]
	public void Execute_ShouldFailBeforeAnyRequest_WhenValuesAreCombinedWithFromEnvironment(string optionName) {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();
		if (optionName == "--values") {
			options.ValuesJson = """{"Caption":"x"}""";
		} else {
			options.LocalizationsJson = """{"en-US":{"Caption":"x"}}""";
		}

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "the stored rows and explicit values cannot both be written");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains(optionName) && message.Contains("--from-environment")));
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Refuses --from-environment without an environment, since the binding can only be read from one.")]
	public void Execute_ShouldFail_WhenFromEnvironmentHasNoEnvironment() {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();
		options.Environment = null;

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "there is no environment to read the binding from");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("--environment")));
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("Refuses a --schema that differs from the stored binding's schema and writes nothing.")]
	public void Execute_ShouldFailAndWriteNothing_WhenSchemaDiffersFromStoredBinding() {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();
		options.SchemaName = "SysModule";

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "the requested schema does not match the binding");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("'SysDetail'") && message.Contains("'SysModule'")));
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Refuses to overwrite a folder on disk that holds a binding of another schema.")]
	public void Execute_ShouldFailAndKeepFolder_WhenFolderOnDiskHasAnotherSchema() {
		// Arrange
		const string otherDescriptor = """{"Descriptor":{"Schema":{"Name":"SysModule"},"Columns":[]}}""";
		FileSystem.AddFile(BindingPath("descriptor.json"), new MockFileData(otherDescriptor));

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(1, because: "the folder on disk belongs to a binding of another schema");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("already exists for schema 'SysModule'")));
		ReadBindingFile("descriptor.json").Should().Be(otherDescriptor, because: "the other binding's folder is kept");
	}

	[Test]
	[Description("Refuses a stored data snapshot that is not package data JSON instead of writing it to disk.")]
	public void Execute_ShouldFailAndWriteNothing_WhenStoredDataIsNotPackageData() {
		// Arrange
		JsonArray rows = JsonNode.Parse(_registrationRowsJson)!.AsArray();
		rows[0]!["Data"] = "<html>not json</html>";
		_registrationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(1, because: "a corrupt snapshot must not reach the package folder");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("data.json") && message.Contains("not package data JSON")));
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Accepts --uri in place of --environment and reads the binding.")]
	public void Execute_ShouldReadBinding_WhenUriIsGivenInsteadOfEnvironment() {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();
		options.Environment = null;
		options.Uri = "http://localhost";

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "--uri names the environment as well as --environment does");
		FileSystem.File.Exists(BindingPath("descriptor.json")).Should().BeTrue(because: "the binding is written");
	}

	[Test]
	[Description("Names the folder after the stored registration, not after the casing of --binding-name, so it replaces the export's folder on a case-sensitive file system.")]
	public void Execute_ShouldNameFolderAfterStoredBinding_WhenBindingNameCasingDiffers() {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();
		options.BindingName = BindingName.ToLowerInvariant();

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "the name lookup is not case sensitive");
		FileSystem.Directory.GetDirectories(WorkspacePath("packages", PackageName, "Data"))
			.Select(Path.GetFileName).Should().Contain(BindingName,
				because: "the folder carries the stored binding name, as the export writes it");
	}

	[Test]
	[Description("Writes an empty package data file when the binding stores no data snapshot.")]
	public void Execute_ShouldWriteEmptyPackageData_WhenStoredDataIsEmpty() {
		// Arrange
		JsonArray rows = JsonNode.Parse(_registrationRowsJson)!.AsArray();
		rows[0]!["Data"] = null;
		_registrationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "a binding without stored rows is still a binding");
		JsonNode.Parse(ReadBindingFile("data.json"))!["PackageData"]!.AsArray().Should().BeEmpty(
			because: "no stored snapshot means no rows");
	}

	[TestCase("several registrations", "registrations")]
	[TestCase("no columns", "no columns")]
	[TestCase("unreadable ModifiedOn", "ModifiedOn")]
	[Description("Refuses a binding name with several registrations in the package, a binding without columns and an unreadable ModifiedOn, and writes nothing.")]
	public void Execute_ShouldFailAndWriteNothing_WhenStoredRegistrationIsUnusable(string condition, string expectedMessage) {
		// Arrange
		switch (condition) {
			case "several registrations":
				JsonArray rows = JsonNode.Parse(_registrationRowsJson)!.AsArray();
				rows.Add(rows[0]!.DeepClone());
				_registrationRowsJson = rows.ToJsonString();
				break;
			case "no columns":
				_columnRowsJson = "[]";
				break;
			default:
				SetStoredModifiedOn(null);
				break;
		}

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(1, because: $"a binding with {condition} cannot be written as the export would");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains(expectedMessage)));
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Refuses a stored culture snapshot that is not package data JSON before any file is written, naming the Localization file it would have become.")]
	public void Execute_ShouldFailAndWriteNothing_WhenStoredLocalizationIsCorrupt() {
		// Arrange
		JsonArray rows = JsonNode.Parse(_localizationRowsJson)!.AsArray();
		rows[1]!["Data"] = "<html>not json</html>";
		_localizationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(1, because: "a corrupt culture snapshot must not reach the package folder");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("Localization/data.uk-UA.json") && message.Contains("not package data JSON")));
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Writes no Localization file for a culture whose stored snapshot is blank.")]
	public void Execute_ShouldSkipCulture_WhenStoredLocalizationIsBlank() {
		// Arrange
		JsonArray rows = JsonNode.Parse(_localizationRowsJson)!.AsArray();
		rows[1]!["Data"] = null;
		_localizationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "a blank snapshot is no culture to write, not an error");
		FileSystem.File.Exists(BindingPath("Localization", "data.uk-UA.json")).Should().BeFalse(
			because: "a culture without a stored snapshot gets no file");
		FileSystem.File.Exists(BindingPath("Localization", "data.en-US.json")).Should().BeTrue(
			because: "the other cultures are still written");
	}

	[TestCase("..\\..\\evil")]
	[TestCase("en-US/../../evil")]
	[TestCase("..")]
	[Description("Refuses a culture name from the environment that is not a plain culture name, so no file lands outside Data/<binding>/Localization/, and writes nothing.")]
	public void Execute_ShouldFailAndWriteNothing_WhenStoredCultureNameIsNotACultureName(string cultureName) {
		// Arrange
		JsonArray rows = JsonNode.Parse(_localizationRowsJson)!.AsArray();
		rows[0]!["CultureName"] = cultureName;
		_localizationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(1, because: "the culture name becomes a file name and must stay a plain culture name");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("is not a culture name")));
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Refuses --from-environment with neither --binding-name nor --schema before any request is sent.")]
	public void Execute_ShouldFailBeforeAnyRequest_WhenNeitherBindingNameNorSchemaIsGiven() {
		// Arrange
		CreateDataBindingOptions options = FromEnvironmentOptions();
		options.BindingName = null;

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "there is no binding to read");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("--binding-name") && message.Contains("--schema")));
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("Reads the binding named after --schema when --binding-name is omitted, the same rule as without --from-environment.")]
	public void Execute_ShouldReadBindingNamedAfterSchema_WhenOnlySchemaIsGiven() {
		// Arrange
		JsonArray rows = JsonNode.Parse(_registrationRowsJson)!.AsArray();
		rows[0]!["Name"] = "SysDetail";
		_registrationRowsJson = rows.ToJsonString();
		CreateDataBindingOptions options = FromEnvironmentOptions();
		options.BindingName = null;
		options.SchemaName = "SysDetail";

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "the schema name names the binding when --binding-name is omitted");
		_registrationRequestBodies.Should().ContainSingle(because: "the registration is read once")
			.Which.Should().Contain("\"SysDetail\"", because: "the registration is filtered on the schema name");
		FileSystem.File.Exists(WorkspacePath("packages", PackageName, "Data", "SysDetail", "descriptor.json")).Should()
			.BeTrue(because: "the binding is written under its stored name");
	}

	[Test]
	[Description("Refuses create-data-binding without --schema and without --from-environment before any request or write, now that the parser no longer requires --schema.")]
	public void Execute_ShouldFailBeforeAnyRequest_WhenSchemaIsMissingWithoutFromEnvironment() {
		// Arrange
		CreateDataBindingOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = BindingName
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "without --from-environment the descriptor is built from the schema");
		_logger.Received(1).WriteError("--schema is required unless --from-environment is set.");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
		FileSystem.Directory.Exists(BindingPath()).Should().BeFalse(because: "a refused call writes nothing");
	}

	[Test]
	[Description("Writes a stored data.json snapshot that starts with a UTF-8 byte-order mark (seen on PostgreSQL) instead of refusing it, and keeps the mark: the package export copies the stored bytes unchanged (ENG-106290).")]
	public void Execute_ShouldWriteDataWithByteOrderMark_WhenStoredDataStartsWithByteOrderMark() {
		// Arrange
		JsonArray rows = JsonNode.Parse(_registrationRowsJson)!.AsArray();
		rows[0]!["Data"] = ByteOrderMark + StoredData;
		_registrationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "a byte-order mark before the JSON is still package data JSON");
		FileSystem.File.ReadAllBytes(BindingPath("data.json")).Should().Equal(Utf8WithByteOrderMark(StoredData),
			because: "the export writes the stored bytes, mark included, so the file matches it byte for byte");
	}

	[Test]
	[Description("Writes a stored Localization snapshot that starts with a UTF-8 byte-order mark, counts its rows without the mark, and keeps the mark in the file (ENG-106290).")]
	public void Execute_ShouldWriteLocalizationWithByteOrderMark_WhenStoredLocalizationStartsWithByteOrderMark() {
		// Arrange
		JsonArray rows = JsonNode.Parse(_localizationRowsJson)!.AsArray();
		rows[1]!["Data"] = ByteOrderMark + StoredUkrainian;
		_localizationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "a byte-order mark before the JSON is still package data JSON");
		FileSystem.File.ReadAllBytes(BindingPath("Localization", "data.uk-UA.json")).Should().Equal(
			Utf8WithByteOrderMark(StoredUkrainian),
			because: "the export writes the stored bytes, mark included, so the file matches it byte for byte");
		ReadBindingFile("Localization", "data.en-US.json").Should().Be(StoredEnglish,
			because: "a culture without a mark is still written as stored");
	}

	[TestCase("﻿{\"PackageData\":[]}", TestName = "Mark before a snapshot without rows")]
	[TestCase("﻿", TestName = "Only a mark")]
	[Description("Writes no Localization file for a culture whose stored snapshot, read without its byte-order mark, has no rows or is blank (ENG-106290).")]
	public void Execute_ShouldSkipCulture_WhenStoredLocalizationWithByteOrderMarkHasNoRows(string storedLocalization) {
		// Arrange
		JsonArray rows = JsonNode.Parse(_localizationRowsJson)!.AsArray();
		rows[1]!["Data"] = storedLocalization;
		_localizationRowsJson = rows.ToJsonString();

		// Act
		int result = _command.Execute(FromEnvironmentOptions());

		// Assert
		result.Should().Be(0, because: "a snapshot without rows is no culture to write, not an error");
		FileSystem.File.Exists(BindingPath("Localization", "data.uk-UA.json")).Should().BeFalse(
			because: "the row count is taken from the snapshot without its mark");
	}

	private static byte[] Utf8WithByteOrderMark(string text) =>
		[0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(text)];

	private static CreateDataBindingOptions FromEnvironmentOptions() => new() {
		Environment = "dev",
		PackageName = PackageName,
		BindingName = BindingName,
		FromEnvironment = true
	};

	private static string ApplicationInfo(int offsetMinutes) =>
		"{\"applicationInfo\":{\"sysValues\":{\"userTimezoneOffset\":" + offsetMinutes + "}}}";

	private void SetStoredModifiedOn(string? modifiedOn) {
		JsonArray rows = JsonNode.Parse(_registrationRowsJson)!.AsArray();
		rows[0]!["ModifiedOn"] = modifiedOn;
		_registrationRowsJson = rows.ToJsonString();
	}

	private string BuildSelectResponse(string body) {
		string? rootSchemaName = JsonNode.Parse(body)?["rootSchemaName"]?.GetValue<string>();
		string rows = rootSchemaName switch {
			"SysPackageSchemaData" => RecordRegistrationRequest(body),
			"SysPackageSchemaDataColumn" => _columnRowsJson,
			"SysPackageDataLcz" => _localizationRowsJson,
			_ => "[]"
		};
		return $$"""{"rows":{{rows}},"success":true}""";
	}

	private string RecordRegistrationRequest(string body) {
		_registrationRequestBodies.Add(body);
		return _registrationRowsJson;
	}

	private static Dictionary<string, object> ColumnRow(
		string columnUId, string columnName, bool isKey, bool isForceUpdate, string dataTypeValueUId) => new() {
		["ColumnUId"] = columnUId,
		["ColumnName"] = columnName,
		["IsForceUpdate"] = isForceUpdate,
		["IsKey"] = isKey,
		["DataTypeValueUId"] = dataTypeValueUId
	};

	private string ReadBindingFile(params string[] segments) => FileSystem.File.ReadAllText(BindingPath(segments));

	private static string BindingPath(params string[] segments) =>
		WorkspacePath(["packages", PackageName, "Data", BindingName, .. segments]);

	private static string WorkspacePath(params string[] segments) => Path.Combine([WorkspaceRoot, .. segments]);
}
