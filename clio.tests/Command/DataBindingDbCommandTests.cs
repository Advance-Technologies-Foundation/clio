using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
internal sealed class DataBindingDbCommandTests : BaseClioModuleTests {
	private const string PackageName = "TestPkg";
	private static readonly string WorkspaceRoot = Path.Combine(Path.GetTempPath(), $"clio-data-binding-db-command-{Guid.NewGuid():N}");
	private static readonly Guid PackageUId = Guid.Parse("1d07fd0e-2ca4-4d20-93b4-eb5a795ea03f");
	private static readonly Guid ExistingRowId = Guid.Parse("4f41bcc2-7ed0-45e8-a1fd-474918966d15");
	private static readonly Guid ExistingBindingUId = Guid.Parse("c653d44c-9c7c-125d-e269-b9257b353ff9");

	private CreateDataBindingDbCommand _createCommand = null!;
	private UpsertDataBindingRowDbCommand _upsertCommand = null!;
	private RemoveDataBindingRowDbCommand _removeCommand = null!;
	private ReadDataBindingDbCommand _readCommand = null!;
	private DeleteDataBindingDbCommand _deleteCommand = null!;
	private IApplicationClient _applicationClient = null!;
	private ILogger _logger = null!;
	private IApplicationPackageListProvider _packageListProvider = null!;
	private IFileDesignModeStateReader _fileDesignModeStateReader = null!;
	private IDataBindingDbLocalizer _localizer = null!;
	private IBindingBinaryColumnTypeResolver _binaryColumnTypeResolver = null!;
	private IDataBindingSnapshotReader _snapshotReader = null!;
	private static readonly Guid FileTypeUId = Guid.Parse("ba40cfc5-f554-4c26-8f57-1bb29cf43c4e");
	private static readonly Guid BinaryTypeUId = Guid.Parse("b7342b7a-5dde-40de-aa7c-24d2a57b3202");
	private static readonly Guid HashTextTypeUId = Guid.Parse("ecbcce18-2a17-4ead-829a-9d02fa9578a4");
	private static readonly Guid PrintableIdColumnUId = Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617");
	private static readonly Guid PrintableNameColumnUId = Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633");
	private static readonly Guid PrintableFileColumnUId = Guid.Parse("5a1f4c0e-0b8e-4b7c-9d3b-2f8a1c6e7d01");
	private static readonly Guid PrintableHashColumnUId = Guid.Parse("5a1f4c0e-0b8e-4b7c-9d3b-2f8a1c6e7d02");
	private const string PrintableSchemaName = "UsrPrintableTemplate";
	private const string PrintableBindingName = "UsrPrintableTemplate_Binding";
	private string _bindingLookupResponseJson = string.Empty;
	private string _boundSchemaDataItemsJson = "[]";
	private string? _boundSchemaDataRefusedJson;
	private string _existingEntityNamesJson = """{"rows":[],"success":true}""";
	private string? _entityIdProbeResponseJson;
	private string _schemaResponseJson = string.Empty;
	private string _saveSchemaResponseJson = """{"success":true}""";
	private string _deletePackageSchemaDataResponseJson = """{"success":true}""";
	private string _settingValueTypesJson = NoSettingRowsJson;
	private string _storedColumnsJson = NoSettingRowsJson;
	// What the last SaveSchema stored, echoed by the column and registration reads that follow it, the way the
	// environment answers the post-save check. Null until a save.
	private string? _savedColumnsJson;
	// When false, the post-save column read answers with no columns, as if the platform dropped them.
	private bool _echoSavedColumns = true;
	private const string NoSettingRowsJson = """{"rows":[],"success":true}""";
	private const string SecureTextSettingRowsJson = """{"rows":[{"Code":"UsrApiKey","ValueTypeName":"SecureText"}],"success":true}""";
	private static readonly Guid SettingId = Guid.Parse("6a3b2c1d-0e9f-4a8b-9c7d-112233445566");

	public override void Setup() {
		base.Setup();
		_createCommand = Container.GetRequiredService<CreateDataBindingDbCommand>();
		_readCommand = Container.GetRequiredService<ReadDataBindingDbCommand>();
		_upsertCommand = Container.GetRequiredService<UpsertDataBindingRowDbCommand>();
		_removeCommand = Container.GetRequiredService<RemoveDataBindingRowDbCommand>();
		_deleteCommand = Container.GetRequiredService<DeleteDataBindingDbCommand>();
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettings");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Name"] = "Existing row"
			}
		});
		_schemaResponseJson = SchemaResponseJson;
		_entityIdProbeResponseJson = null;
		_boundSchemaDataRefusedJson = null;
		_saveSchemaResponseJson = """{"success":true}""";
		_deletePackageSchemaDataResponseJson = """{"success":true}""";
		_settingValueTypesJson = NoSettingRowsJson;
		_storedColumnsJson = NoSettingRowsJson;
		_savedColumnsJson = null;
		_echoSavedColumns = true;
		_fileDesignModeStateReader.GetIsFileDesignModeEnabled().Returns(false);
		_binaryColumnTypeResolver.Resolve(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>())
			.Returns((BinaryTypeUId, true));
	}

	public override void TearDown() {
		base.TearDown();
		_binaryColumnTypeResolver.ClearReceivedCalls();
		_snapshotReader.ClearReceivedCalls();
		_applicationClient.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		_packageListProvider.ClearReceivedCalls();
		_fileDesignModeStateReader.ClearReceivedCalls();
		_localizer.ClearReceivedCalls();
	}

	protected override MockFileSystem CreateFs() {
		return new MockFileSystem(new Dictionary<string, MockFileData>(), currentDirectory: WorkspaceRoot);
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(callInfo => BuildApplicationClientResponse(
				callInfo.ArgAt<string>(0),
				callInfo.ArgAt<string>(1)));
		_logger = Substitute.For<ILogger>();
		_packageListProvider = Substitute.For<IApplicationPackageListProvider>();
		_packageListProvider.GetPackages().Returns([
			new PackageInfo(new PackageDescriptor {
				Name = PackageName,
				UId = PackageUId
			}, string.Empty, Enumerable.Empty<string>())
		]);

		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("http://localhost/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select)
			.Returns("http://localhost/0/DataService/json/SyncReply/SelectQuery");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Update)
			.Returns("http://localhost/0/DataService/json/SyncReply/UpdateQuery");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Delete)
			.Returns("http://localhost/0/DataService/json/SyncReply/DeleteQuery");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Insert)
			.Returns("http://localhost/0/DataService/json/SyncReply/InsertQuery");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveSchemaData)
			.Returns("http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.DeletePackageSchemaData)
			.Returns("http://localhost/0/DataService/json/SyncReply/DeletePackageSchemaDataRequest");
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetBoundSchemaData)
			.Returns("http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/GetBoundSchemaData");

		_fileDesignModeStateReader = Substitute.For<IFileDesignModeStateReader>();

		containerBuilder.AddTransient(_ => _applicationClient);
		containerBuilder.AddTransient(_ => _logger);
		containerBuilder.AddTransient(_ => _packageListProvider);
		containerBuilder.AddTransient(_ => serviceUrlBuilder);
		containerBuilder.AddTransient(_ => _fileDesignModeStateReader);
		_localizer = Substitute.For<IDataBindingDbLocalizer>();
		containerBuilder.AddTransient(_ => _localizer);
		_binaryColumnTypeResolver = Substitute.For<IBindingBinaryColumnTypeResolver>();
		containerBuilder.AddTransient(_ => _binaryColumnTypeResolver);
		_snapshotReader = Substitute.For<IDataBindingSnapshotReader>();
		containerBuilder.AddTransient(_ => _snapshotReader);
	}

	/// <summary>Arranges an existing printable-template binding whose stored columns are Id, Name and a File column;
	/// the display read hides the File column, as the platform's does.</summary>
	private void ArrangeStoredPrintableBinding(bool includeHashColumn = false, bool includeLostColumn = false,
		int hashColumnRuntimeType = 23) {
		List<(Guid UId, string Name, int DataValueType)> columns = [
			(PrintableIdColumnUId, "Id", 0),
			(PrintableNameColumnUId, "Name", 28),
			(PrintableFileColumnUId, "File", 13)
		];
		if (includeHashColumn) {
			columns.Add((PrintableHashColumnUId, "UsrHash", hashColumnRuntimeType));
		}
		_schemaResponseJson = BuildSchemaResponseJson(PrintableSchemaName, columns.ToArray());
		_bindingLookupResponseJson = BuildBindingLookupResponse(PrintableSchemaName, PrintableBindingName);
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["Name"] = "Contract" }
		});
		List<Dictionary<string, object?>> stored = [
			StoredColumn(PrintableIdColumnUId, "Id", isKey: true, Guid.Parse("23018567-a13c-4320-8687-fd6f9e3699bd")),
			StoredColumn(PrintableNameColumnUId, "Name", isKey: false, Guid.Parse("ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd")),
			StoredColumn(PrintableFileColumnUId, "File", isKey: false, FileTypeUId)
		];
		if (includeHashColumn) {
			stored.Add(StoredColumn(PrintableHashColumnUId, "UsrHash", isKey: false, HashTextTypeUId));
		}
		if (includeLostColumn) {
			stored.Add(StoredColumn(Guid.Parse("5a1f4c0e-0b8e-4b7c-9d3b-2f8a1c6e7d09"), "UsrRemoved", isKey: false,
				Guid.Parse("ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd")));
		}
		_storedColumnsJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["rows"] = stored, ["success"] = true });
	}

	private static Dictionary<string, object?> StoredColumn(Guid uId, string name, bool isKey, Guid typeUId,
		bool isForceUpdate = false) => new() {
		["ColumnUId"] = uId.ToString(),
		["ColumnName"] = name,
		["IsKey"] = isKey,
		["IsForceUpdate"] = isForceUpdate,
		["DataValueTypeUId"] = typeUId.ToString()
	};

	/// <summary>Arranges the stored printable binding with the given key and "update on install" marks.</summary>
	private void ArrangeStoredMarks(string[] keyColumns, string[] forceUpdateColumns) {
		ArrangeStoredPrintableBinding();
		(Guid UId, string Name, Guid TypeUId)[] columns = [
			(PrintableIdColumnUId, "Id", Guid.Parse("23018567-a13c-4320-8687-fd6f9e3699bd")),
			(PrintableNameColumnUId, "Name", Guid.Parse("ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd")),
			(PrintableFileColumnUId, "File", FileTypeUId)
		];
		List<Dictionary<string, object?>> stored = columns
			.Select(column => StoredColumn(column.UId, column.Name, keyColumns.Contains(column.Name), column.TypeUId,
				forceUpdateColumns.Contains(column.Name)))
			.ToList();
		_storedColumnsJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["rows"] = stored, ["success"] = true });
	}

	private Dictionary<string, (bool IsKey, bool IsForceUpdate)> SavedColumnMarks() {
		string saveBody = ReceivedPosts().Single(post => post.Url.Contains("SaveSchema")).Body;
		using JsonDocument document = JsonDocument.Parse(saveBody);
		return document.RootElement.GetProperty("columns").EnumerateArray().ToDictionary(
			column => column.GetProperty("name").GetString()!,
			column => (column.GetProperty("isKey").GetBoolean(), column.GetProperty("isForceUpdate").GetBoolean()));
	}

	private List<string> SavedBoundIds() {
		string saveBody = ReceivedPosts().Single(post => post.Url.Contains("SaveSchema")).Body;
		using JsonDocument document = JsonDocument.Parse(saveBody);
		return document.RootElement.GetProperty("boundRecordIds").EnumerateArray()
			.Select(id => id.GetString()!)
			.ToList();
	}

	private CreateDataBindingDbOptions PrintableBindingOptions(string[]? forceUpdateColumns = null, bool refresh = false,
		string? rowsJson = null, string schemaName = PrintableSchemaName) => new() {
		Environment = "dev", PackageName = PackageName, SchemaName = schemaName, BindingName = PrintableBindingName,
		ForceUpdateColumns = forceUpdateColumns, Refresh = refresh, RowsJson = rowsJson
	};

	[Test]
	[Description("Sets the requested 'update on install' marks on a new create-data-binding-db binding and keeps Id as its key.")]
	public void CreateDataBindingDb_Should_Set_The_Requested_Marks_On_A_New_Binding() {
		// Arrange
		ArrangeStoredPrintableBinding();
		_bindingLookupResponseJson = NoSettingRowsJson;
		CreateDataBindingDbOptions options = PrintableBindingOptions(["Name"],
			rowsJson: """[{"values":{"Name":"Contract"}}]""");

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "marking a bound column is a supported call");
		Dictionary<string, (bool IsKey, bool IsForceUpdate)> marks = SavedColumnMarks();
		marks["Name"].IsForceUpdate.Should().BeTrue(because: "the listed column is updated on install");
		marks["Id"].Should().Be((true, false), because: "a new binding keys on Id, and a key column carries no mark");
	}

	[Test]
	[Description("Replaces the stored marks with the requested ones on a re-save and warns about the stored mark it cleared.")]
	public void CreateDataBindingDb_Should_Replace_The_Stored_Marks_And_Warn_About_A_Cleared_One() {
		// Arrange
		ArrangeStoredMarks(["Id"], ["File"]);

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions(["Name"]));

		// Assert
		result.Should().Be(0, because: "replacing the marks of an existing binding is a supported call");
		Dictionary<string, (bool IsKey, bool IsForceUpdate)> marks = SavedColumnMarks();
		marks["Name"].IsForceUpdate.Should().BeTrue(because: "the list is the complete set of marks");
		marks["File"].IsForceUpdate.Should().BeFalse(because: "a stored mark the list omits is cleared");
		LoggedWarnings().Should().Contain(warning => warning.Contains("'File'") && warning.Contains("on install"),
			because: "each cleared mark is named, so a caller notices an install that no longer updates it");
	}

	[Test]
	[Description("Clears every stored mark when force-update-columns is given as an empty value and names each cleared mark.")]
	public void CreateDataBindingDb_Should_Clear_Every_Mark_When_The_List_Is_Empty() {
		// Arrange
		ArrangeStoredMarks(["Id"], ["Name", "File"]);

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions([""]));

		// Assert
		result.Should().Be(0, because: "clearing the marks is a supported call");
		SavedColumnMarks().Values.Should().OnlyContain(mark => !mark.IsForceUpdate,
			because: "an empty list clears every mark");
		LoggedWarnings().Should().Contain(warning => warning.Contains("'Name'") && warning.Contains("'File'"),
			because: "every cleared mark is named");
	}

	[Test]
	[Description("Keeps the stored natural key of a binding when every mark is cleared, so an install still matches the target row on it.")]
	public void CreateDataBindingDb_Should_Keep_A_Natural_Key_When_Every_Mark_Is_Cleared() {
		// Arrange
		ArrangeStoredMarks(["Name"], ["File"]);

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions([""]));

		// Assert
		result.Should().Be(0, because: "clearing the marks of a natural-key binding is a supported call");
		Dictionary<string, (bool IsKey, bool IsForceUpdate)> marks = SavedColumnMarks();
		marks["Name"].IsKey.Should().BeTrue(because: "the option replaces only the marks; the stored key is kept");
		marks["Id"].IsKey.Should().BeFalse(because: "the binding does not fall back to an Id key");
	}

	[Test]
	[Description("Keeps the stored marks on a create-data-binding-db re-save when force-update-columns is omitted.")]
	public void CreateDataBindingDb_Should_Keep_The_Stored_Marks_When_The_Option_Is_Omitted() {
		// Arrange
		ArrangeStoredMarks(["Id"], ["Name"]);

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions());

		// Assert
		result.Should().Be(0, because: "a re-save without marks is a supported call");
		SavedColumnMarks()["Name"].IsForceUpdate.Should().BeTrue(because: "an omitted option keeps the stored marks");
		LoggedWarnings().Should().NotContain(warning => warning.Contains("on install"),
			because: "no mark was cleared");
	}

	[TestCase("Id", "key columns")]
	[TestCase("UsrMissing", "not bound")]
	[Description("Refuses force-update-columns that names a key column or a column the binding does not deliver, before any row or binding is written.")]
	public void CreateDataBindingDb_Should_Refuse_A_Key_Or_Unbound_Column_In_The_Marks(string column, string reason) {
		// Arrange
		ArrangeStoredMarks(["Id"], []);

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions([column],
			rowsJson: """[{"values":{"Name":"New contract"}}]"""));

		// Assert
		result.Should().Be(1, because: "a mark on a key or an unbound column cannot be saved");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains($"'{column}'") && message.Contains(reason)));
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("SaveSchema") || post.Url.Contains("InsertQuery"),
			because: "the marks are checked before any row or binding is written");
	}

	[Test]
	[Description("Accepts a mark on a platform-required column of a SysSettingsValue binding the rows do not name, because that column is bound.")]
	public void CreateDataBindingDb_Should_Accept_A_Mark_On_A_Platform_Required_Column() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"SysSettingsValue",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e01"), "SysSettings", 10),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e02"), "TextValue", 28),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e03"), "FloatValue", 5));
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettingsValue", "SysSettingsValue_UsrLimit");
		_boundSchemaDataItemsJson = "[]";
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = "SysSettingsValue",
			BindingName = "SysSettingsValue_UsrLimit", ForceUpdateColumns = ["TextValue"],
			RowsJson = $$$"""[{"values":{"Id":"{{{ExistingRowId}}}","FloatValue":100000}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a platform-required column is bound, so it can carry a mark");
		SavedColumnMarks()["TextValue"].IsForceUpdate.Should().BeTrue(because: "the listed column is updated on install");
	}

	[Test]
	[Description("Refreshes an existing binding with its stored shape and its live bound ids, writes no row, and applies the requested marks.")]
	public void CreateDataBindingDb_Should_Refresh_A_Binding_With_Its_Stored_Shape_And_Live_Ids() {
		// Arrange
		ArrangeStoredMarks(["Id"], []);
		_entityIdProbeResponseJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}"}],"success":true}""";

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions(["Name"], refresh: true));

		// Assert
		result.Should().Be(0, because: "refreshing an existing binding with live rows is a supported call");
		SavedColumnTypes()["File"].Should().Be(FileTypeUId, because: "a refresh saves the stored columns with their types");
		SavedBoundIds().Should().Equal([ExistingRowId.ToString()], because: "the bound ids come from the environment");
		SavedColumnMarks()["Name"].IsForceUpdate.Should().BeTrue(because: "a refresh accepts force-update-columns");
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("InsertQuery") || post.Url.Contains("UpdateQuery"),
			because: "a refresh changes no row");
	}

	[Test]
	[Description("Drops each bound row that no longer exists from a refreshed binding and names it in a warning.")]
	public void CreateDataBindingDb_Should_Warn_About_Each_Dropped_Row_On_Refresh() {
		// Arrange
		ArrangeStoredMarks(["Id"], []);
		Guid goneRowId = Guid.Parse("9a8b7c6d-5e4f-4a3b-8c2d-1e0f9a8b7c6d");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["Name"] = "Contract" },
			new Dictionary<string, object?> { ["Id"] = goneRowId, ["Name"] = "Old contract" }
		});
		_entityIdProbeResponseJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}"}],"success":true}""";

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions(refresh: true));

		// Assert
		result.Should().Be(0, because: "a refresh with at least one live row is saved");
		SavedBoundIds().Should().Equal([ExistingRowId.ToString()], because: "a row that no longer exists is not shipped");
		LoggedWarnings().Should().Contain(warning => warning.Contains(goneRowId.ToString()),
			because: "each dropped row is named");
	}

	[TestCase("unknown-binding", "does not exist")]
	[TestCase("rows", "--rows")]
	[TestCase("other-schema", "delivers schema")]
	[TestCase("no-rows", "stores no rows")]
	[TestCase("no-live-row", "any more")]
	[Description("Refuses a refresh, with nothing saved, for an unknown binding, with rows, with another schema, for a binding with no rows, and when none of its rows exists.")]
	public void CreateDataBindingDb_Should_Refuse_A_Refresh_That_Cannot_Re_Save_The_Binding(string scenario, string reason) {
		// Arrange
		ArrangeStoredMarks(["Id"], []);
		_entityIdProbeResponseJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}"}],"success":true}""";
		string? rowsJson = null;
		string schemaName = PrintableSchemaName;
		switch (scenario) {
			case "unknown-binding":
				_bindingLookupResponseJson = NoSettingRowsJson;
				break;
			case "rows":
				rowsJson = """[{"values":{"Name":"New contract"}}]""";
				break;
			case "other-schema":
				schemaName = "SysSettings";
				break;
			case "no-rows":
				_boundSchemaDataItemsJson = "[]";
				break;
			default:
				_entityIdProbeResponseJson = NoSettingRowsJson;
				break;
		}

		// Act
		int result = _createCommand.Execute(PrintableBindingOptions(refresh: true, rowsJson: rowsJson,
			schemaName: schemaName));

		// Assert
		result.Should().Be(1, because: "this refresh cannot re-save the binding as stored");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains(reason)));
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("SaveSchema") || post.Url.Contains("InsertQuery"),
			because: "a refused refresh sends nothing");
	}

	private List<(string Url, string Body)> ReceivedPosts() =>
		_applicationClient.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IApplicationClient.ExecutePostRequest))
			.Select(call => ((string)call.GetArguments()[0], (string)call.GetArguments()[1]))
			.ToList();

	private Dictionary<string, Guid> SavedColumnTypes() {
		string saveBody = ReceivedPosts().Single(post => post.Url.Contains("SaveSchema")).Body;
		using JsonDocument document = JsonDocument.Parse(saveBody);
		return document.RootElement.GetProperty("columns").EnumerateArray().ToDictionary(
			column => column.GetProperty("name").GetString()!,
			column => column.GetProperty("dataValueTypeUId").GetGuid());
	}

	private IEnumerable<string> LoggedWarnings() =>
		_logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteWarning))
			.Select(call => call.GetArguments()[0]?.ToString() ?? string.Empty);

	/// <summary>Arranges a new binding of the platform's printable schema, SysModuleReport, with its File column.</summary>
	private CreateDataBindingDbOptions ArrangeNewSysModuleReportBinding(string rowsJson) {
		ArrangeStoredPrintableBinding();
		_schemaResponseJson = BuildSchemaResponseJson("SysModuleReport",
			(PrintableIdColumnUId, "Id", 0), (PrintableNameColumnUId, "Name", 28), (PrintableFileColumnUId, "File", 13));
		_bindingLookupResponseJson = NoSettingRowsJson;
		return PrintableBindingOptions(rowsJson: rowsJson, schemaName: "SysModuleReport");
	}

	[Test]
	[Description("A new create-data-binding-db binding of SysModuleReport that does not carry File warns that the package ships the printables without their template, and points to bind-printable.")]
	public void CreateDataBindingDb_Should_Warn_When_A_Printable_Binding_Does_Not_Carry_File() {
		// Arrange
		CreateDataBindingDbOptions options = ArrangeNewSysModuleReportBinding("""[{"values":{"Name":"Contract"}}]""");

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a binding without File is still saved");
		LoggedWarnings().Should().ContainSingle(warning => warning.Contains("does not carry binary column 'File'"),
				because: "the caller learns before export that the package ships no template")
			.Which.Should().Contain("bind-printable", because: "the warning points to the route that binds the template");
	}

	[Test]
	[Description("A create-data-binding-db binding of SysModuleReport that names File with null carries it, so no warning is written.")]
	public void CreateDataBindingDb_Should_Not_Warn_When_A_Printable_Binding_Names_File() {
		// Arrange
		CreateDataBindingDbOptions options = ArrangeNewSysModuleReportBinding(
			"""[{"values":{"Name":"Contract","File":null}}]""");

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "naming File with null is supported");
		LoggedWarnings().Should().NotContain(warning => warning.Contains("does not carry binary column"),
			because: "the binding carries File");
	}

	/// <summary>Arranges an existing SysModuleReport binding whose stored columns include File or not, for a refresh.</summary>
	private CreateDataBindingDbOptions ArrangeStoredSysModuleReportBinding(bool storedFile) {
		ArrangeStoredPrintableBinding();
		_schemaResponseJson = BuildSchemaResponseJson("SysModuleReport",
			(PrintableIdColumnUId, "Id", 0), (PrintableNameColumnUId, "Name", 28), (PrintableFileColumnUId, "File", 13));
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysModuleReport", PrintableBindingName);
		List<Dictionary<string, object?>> stored = [
			StoredColumn(PrintableIdColumnUId, "Id", isKey: true, Guid.Parse("23018567-a13c-4320-8687-fd6f9e3699bd")),
			StoredColumn(PrintableNameColumnUId, "Name", isKey: false, Guid.Parse("ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd"))
		];
		if (storedFile) {
			stored.Add(StoredColumn(PrintableFileColumnUId, "File", isKey: false, FileTypeUId));
		}
		_storedColumnsJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["rows"] = stored, ["success"] = true });
		_entityIdProbeResponseJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}"}],"success":true}""";
		return PrintableBindingOptions(refresh: true, schemaName: "SysModuleReport");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A refresh of a SysModuleReport binding warns that the package ships no template exactly when the stored binding does not carry File.")]
	public void CreateDataBindingDb_Should_Warn_On_Refresh_Only_When_The_Printable_Binding_Does_Not_Carry_File(
		bool storedFile) {
		// Arrange
		CreateDataBindingDbOptions options = ArrangeStoredSysModuleReportBinding(storedFile);

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a refresh with a live row is saved");
		LoggedWarnings().Count(warning => warning.Contains("does not carry binary column 'File'")).Should().Be(
			storedFile ? 0 : 1, because: "a refresh keeps the stored columns, so only a stored binding without File ships no template");
	}

	[Test]
	[Description("A binding of another schema that leaves out its binary column writes no warning: such columns (a setting's BinaryValue, a hidden legacy photo) are usually left out on purpose.")]
	public void CreateDataBindingDb_Should_Not_Warn_About_A_Binary_Column_Of_Another_Schema() {
		// Arrange
		ArrangeStoredPrintableBinding();
		_bindingLookupResponseJson = NoSettingRowsJson;
		CreateDataBindingDbOptions options = PrintableBindingOptions(rowsJson: """[{"values":{"Name":"Contract"}}]""");

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a binding without the binary column is saved");
		LoggedWarnings().Should().NotContain(warning => warning.Contains("does not carry binary column"),
			because: "only SysModuleReport.File is named");
	}

	[Test]
	[Description("Keeps a stored File column on a create-data-binding-db re-save with no rows, though the display read hides it, with its stored type and no designer read.")]
	public void CreateDataBindingDb_Should_Keep_A_Stored_File_Column_The_Display_Read_Hides() {
		// Arrange
		ArrangeStoredPrintableBinding();
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
			BindingName = PrintableBindingName
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "re-saving an existing binding as stored is a supported call");
		Dictionary<string, Guid> saved = SavedColumnTypes();
		saved.Should().ContainKey("File", because: "a column the binding stores is kept on every re-save");
		saved["File"].Should().Be(FileTypeUId, because: "a stored column keeps its stored type identifier");
		_binaryColumnTypeResolver.DidNotReceiveWithAnyArgs().Resolve(default!, default!, default);
	}

	[Test]
	[Description("Passes a stored column of a type clio cannot write through a re-save without a type check, so an existing binding keeps working.")]
	public void CreateDataBindingDb_Should_Pass_A_Stored_Column_Of_An_Unsupported_Type_Through() {
		// Arrange
		ArrangeStoredPrintableBinding(includeHashColumn: true, hashColumnRuntimeType: 99);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
			BindingName = PrintableBindingName
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a column the binding already stores is not re-validated");
		SavedColumnTypes().Should().Contain("UsrHash", HashTextTypeUId,
			because: "the stored column is sent with its stored type");
	}

	[TestCase(23, "HashText")]
	[TestCase(24, "SecureText")]
	[Description("Refuses to re-save a binding that stores a HashText or SecureText column, before any write, because the save would snapshot the live hash or secret into the package.")]
	public void CreateDataBindingDb_Should_Refuse_A_Stored_Secret_Column(int runtimeType, string typeName) {
		// Arrange
		ArrangeStoredPrintableBinding(includeHashColumn: true, hashColumnRuntimeType: runtimeType);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
			BindingName = PrintableBindingName
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a stored hash or secret column is never re-saved");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("UsrHash") && message.Contains(typeName)));
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("SaveSchema"),
			because: "the refusal comes before the save");
	}

	[Test]
	[Description("Refuses remove-data-binding-row-db on a binding that stores a HashText column before the live row is deleted, so a refusal leaves the record and the binding as they were.")]
	public void RemoveDataBindingRowDb_Should_Refuse_A_Stored_Secret_Column_Before_Deleting_The_Row() {
		// Arrange
		ArrangeStoredPrintableBinding(includeHashColumn: true);
		Guid otherRowId = Guid.Parse("0b3c5d7e-9f11-4a2b-8c3d-4e5f60718293");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["Name"] = "Contract" },
			new Dictionary<string, object?> { ["Id"] = otherRowId, ["Name"] = "Invoice" }
		});
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName,
			KeyValue = otherRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a binding that stores a hash column is never re-saved");
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("DeleteQuery"),
			because: "the refusal comes before the live row is deleted");
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("SaveSchema"),
			because: "nothing is saved after a refusal");
	}

	[Test]
	[Description("Refuses upsert-data-binding-row-db on a binding that stores a HashText column before the live row is written.")]
	public void UpsertDataBindingRowDb_Should_Refuse_A_Stored_Secret_Column_Before_Writing_The_Row() {
		// Arrange
		ArrangeStoredPrintableBinding(includeHashColumn: true);
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName,
			ValuesJson = $$"""{"Id":"{{ExistingRowId}}","Name":"Contract 2"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a binding that stores a hash column is never re-saved");
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("UpdateQuery") || post.Url.Contains("InsertQuery"),
			because: "the refusal comes before the live row is written");
	}

	[Test]
	[Description("Refuses --refresh on a SysSettingsValue binding whose kept row belongs to a SecureText setting, before any write.")]
	public void CreateDataBindingDb_Should_Refuse_A_Refresh_Of_A_SecureText_Setting_Row() {
		// Arrange
		_schemaResponseJson = SysSettingsValueSchemaJson();
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettingsValue", "SysSettingsValue_UsrApiKey");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["SysSettings"] = SettingId }
		});
		_entityIdProbeResponseJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}"}],"success":true}""";
		_settingValueTypesJson = SecureTextSettingRowsJson;
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = "SysSettingsValue",
			BindingName = "SysSettingsValue_UsrApiKey", Refresh = true
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a refresh would re-snapshot the secret value");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("UsrApiKey") && message.Contains("SecureText")));
		AssertNoRemoteWrite();
	}

	[Test]
	[Description("Drops a stored column the schema no longer has, with a warning that names it, instead of failing every later save.")]
	public void CreateDataBindingDb_Should_Drop_A_Stored_Column_The_Schema_Lost_With_A_Warning() {
		// Arrange
		ArrangeStoredPrintableBinding(includeLostColumn: true);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
			BindingName = PrintableBindingName
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a lost column is dropped, not fatal");
		SavedColumnTypes().Should().NotContainKey("UsrRemoved", because: "the schema no longer has the column");
		LoggedWarnings().Should().Contain(message => message.Contains("UsrRemoved"),
			because: "the caller must see which stored column was dropped");
	}

	[Test]
	[Description("Keeps a stored File column when upsert-data-binding-row-db re-saves the binding, and sends no File item in the UpdateQuery for a File value of null.")]
	public void UpsertDataBindingRowDb_Should_Keep_A_Stored_File_Column_And_Never_Write_It() {
		// Arrange
		ArrangeStoredPrintableBinding();
		_existingEntityNamesJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}","Name":"Contract"}],"success":true}""";
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName,
			ValuesJson = $$"""{"Id":"{{ExistingRowId}}","Name":"Contract v2","File":null}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "null names an existing binary value without writing it");
		SavedColumnTypes()["File"].Should().Be(FileTypeUId, because: "the upsert re-save keeps the stored File column");
		string update = ReceivedPosts().Single(post => post.Url.Contains("UpdateQuery")).Body;
		update.Should().Contain("\"Name\"", because: "the other values are still written");
		update.Should().NotContain("\"File\"", because: "the DB path never writes a binary value");
	}

	[Test]
	[Description("Deletes a binding whose rows can't be read and says that their number is not known: the rows are only counted for the message, and a binding that can't be read is one the user must be able to remove.")]
	public void DeleteDataBindingDb_Should_Delete_And_Report_No_Count_When_The_Bound_Rows_Cannot_Be_Read() {
		// Arrange
		_boundSchemaDataRefusedJson = """{"success":false,"errorInfo":{"message":"Access denied"}}""";
		DeleteDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = "SysSettings"
		};

		// Act
		int result = _deleteCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the delete doesn't depend on the rows");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("DeletePackageSchemaDataRequest")), Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_deleteCommand.Outcome!.BoundRowCount.Should().BeNull(because: "0 would claim that the binding was empty");
		_logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("Access denied")));
		_logger.Received(1).WriteInfo(Arg.Is<string>(text =>
			text.Contains("Deleted binding 'SysSettings'") && !text.Contains("bound row")));
	}

	[Test]
	[Description("Fails before any write when the site refuses to read the rows a binding holds: re-saving it from an empty list would drop every other row from the package.")]
	public void UpsertDataBindingRowDb_Should_Write_Nothing_When_The_Bound_Rows_Cannot_Be_Read() {
		// Arrange
		ArrangeStoredPrintableBinding();
		_existingEntityNamesJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}","Name":"Contract"}],"success":true}""";
		_boundSchemaDataRefusedJson = """{"success":false,"errorInfo":{"message":"Access denied"}}""";
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName,
			ValuesJson = $$"""{"Id":"{{ExistingRowId}}","Name":"Contract v2"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "what the binding holds is not known");
		ReceivedPosts().Should().NotContain(post => post.Url.Contains("SaveSchema") || post.Url.Contains("UpdateQuery"),
			because: "nothing is written on an unread binding");
	}

	[Test]
	[Description("Keeps a stored File column when remove-data-binding-row-db re-saves the binding from the remaining rows.")]
	public void RemoveDataBindingRowDb_Should_Keep_A_Stored_File_Column() {
		// Arrange
		ArrangeStoredPrintableBinding();
		Guid otherRowId = Guid.Parse("0b3c5d7e-9f11-4a2b-8c3d-4e5f60718293");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["Name"] = "Contract" },
			new Dictionary<string, object?> { ["Id"] = otherRowId, ["Name"] = "Invoice" }
		});
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName,
			KeyValue = otherRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a row remains, so the binding is re-saved");
		SavedColumnTypes()["File"].Should().Be(FileTypeUId, because: "the remove re-save keeps the stored File column");
	}

	[Test]
	[Description("Binds a new binary column named with null on create-data-binding-db: the type comes from the designer for the target package, and the InsertQuery carries no binary item.")]
	public void CreateDataBindingDb_Should_Bind_A_New_Binary_Column_From_The_Designer_Type_Without_Writing_It() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(PrintableSchemaName,
			(PrintableIdColumnUId, "Id", 0), (PrintableNameColumnUId, "Name", 28), (PrintableFileColumnUId, "File", 13));
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_binaryColumnTypeResolver.Resolve(PrintableSchemaName, "File", PackageUId).Returns((FileTypeUId, true));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
			BindingName = PrintableBindingName,
			RowsJson = """[{"values":{"Name":"Contract","File":null}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a binary column named with null is bound, not written");
		SavedColumnTypes()["File"].Should().Be(FileTypeUId,
			because: "a new binary column takes File when the designer type is File");
		string insert = ReceivedPosts().Single(post => post.Url.Contains("InsertQuery")).Body;
		insert.Should().NotContain("\"File\"", because: "the DB path never writes a binary value");
	}

	[TestCase("create")]
	[TestCase("upsert")]
	[Description("Refuses a non-null binary value in --rows or --values before any write, and points to upload-printable-template.")]
	public void DbPath_Should_Refuse_A_Non_Null_Binary_Value(string verb) {
		// Arrange
		ArrangeStoredPrintableBinding();

		// Act
		int result = verb == "create"
			? _createCommand.Execute(new CreateDataBindingDbOptions {
				Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
				BindingName = PrintableBindingName, RowsJson = """[{"values":{"Name":"Contract","File":"UEsDBA=="}}]"""
			})
			: _upsertCommand.Execute(new UpsertDataBindingRowDbOptions {
				Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName,
				ValuesJson = $$"""{"Id":"{{ExistingRowId}}","File":"UEsDBA=="}"""
			});

		// Assert
		result.Should().Be(1, because: "the DB path never writes a binary value");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("File") && message.Contains("upload-printable-template")));
		AssertNoRemoteWrite();
	}

	[Test]
	[Description("Fails create-data-binding-db with 'saved, but column X is not stored' when the post-save read does not find a projected column, and does not replay the committed save.")]
	public void CreateDataBindingDb_Should_Fail_When_A_Column_Is_Not_Stored_After_The_Save() {
		// Arrange
		ArrangeStoredPrintableBinding();
		_echoSavedColumns = false;
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
			BindingName = PrintableBindingName
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a column the save did not store is a failure the caller must see");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("was saved, but column(s)") && message.Contains("'File'") && message.Contains("not stored")));
		ReceivedPosts().Count(post => post.Url.Contains("SaveSchema")).Should().Be(1,
			because: "the save is committed, so the check reports it instead of saving again");
	}

	[Test]
	[Description("Lists the stored columns in read-data-binding-db, including a binary column the display read hides, and prints its value as <binary, N bytes> from the stored snapshot, never the content.")]
	public void ReadDataBindingDb_Should_List_Stored_Columns_And_Print_Binary_Size_Only(
		[Values("", "\uFEFF")] string leadingMark) {
		// Arrange
		ArrangeStoredPrintableBinding();
		string storedData = leadingMark + "{\"PackageData\":[{\"Row\":[{\"SchemaColumnUId\":\"" + PrintableIdColumnUId
			+ "\",\"Value\":\"" + ExistingRowId + "\"},{\"SchemaColumnUId\":\"" + PrintableFileColumnUId
			+ "\",\"Value\":\"AQIDBA==\"}]}]}";
		_snapshotReader.Read(PackageName, PrintableBindingName)
			.Returns(new DataBindingSnapshot(new DataBindingDescriptorFile(), storedData,
				new Dictionary<string, string>()));
		ReadDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName
		};

		// Act
		int result = _readCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the binding exists");
		_logger.Received(1).WriteInfo(Arg.Is<string>(message =>
			message.StartsWith("columns (3)") && message.Contains("File")));
		_logger.Received(1).WriteInfo(Arg.Is<string>(message =>
			message.StartsWith("row[0]") && message.Contains("File=<binary, 4 bytes>")));
		_logger.DidNotReceive().WriteInfo(Arg.Is<string>(message => message.Contains("AQIDBA==")));
	}

	[Test]
	[Description("Prints the rows of read-data-binding-db with a warning, not a failure, when the stored snapshot that gives the binary sizes cannot be read.")]
	public void ReadDataBindingDb_Should_Warn_When_The_Binary_Sizes_Cannot_Be_Read() {
		// Arrange
		ArrangeStoredPrintableBinding();
		_snapshotReader.Read(PackageName, PrintableBindingName)
			.Returns(new DataBindingSnapshot(new DataBindingDescriptorFile(), "not json", new Dictionary<string, string>()));
		ReadDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, BindingName = PrintableBindingName
		};

		// Act
		int result = _readCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the sizes are extra information, so the read still succeeds");
		LoggedWarnings().Should().Contain(message => message.Contains("could not be read"),
			because: "the caller learns why the sizes are missing");
		_logger.Received(1).WriteInfo(Arg.Is<string>(message => message.StartsWith("row[0]")));
	}

	[Test]
	[Description("Surfaces a warning the platform returns with a successful binding save.")]
	public void CreateDataBindingDb_Should_Surface_A_Platform_Warning_From_A_Successful_Save() {
		// Arrange
		ArrangeStoredPrintableBinding();
		_saveSchemaResponseJson = """{"success":true,"errorInfo":{"message":"The record is already bound in package Other."}}""";
		CreateDataBindingDbOptions options = new() {
			Environment = "dev", PackageName = PackageName, SchemaName = PrintableSchemaName,
			BindingName = PrintableBindingName
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a warning does not fail a successful save");
		LoggedWarnings().Should().Contain(message => message.Contains("already bound in package Other"),
			because: "the platform's warning text reaches the caller");
	}

	[Test]
	[Description("Warns after create-data-binding-db in file system development mode that the binding exists only in the database, names the package folder that lacks it and the pkg-to-file-system command, and still exits 0 (GitHub #1747).")]
	public void CreateDataBindingDb_Should_Warn_That_Package_Folder_Lacks_Binding_When_File_Design_Mode_Is_Enabled() {
		// Arrange
		_fileDesignModeStateReader.GetIsFileDesignModeEnabled().Returns(true);
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"Row from db tool"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "the binding was saved; the warning reports where it is missing and must not turn the write into a failure that callers would retry");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("File system development mode is enabled")
			&& message.Contains("'UsrRemoteBinding'")
			&& message.Contains($"'{PackageName}'")
			&& message.Contains("created in the database only")
			&& message.Contains($"Pkg/{PackageName}/Data/UsrRemoteBinding")
			&& message.Contains("ships it without this binding")
			&& message.Contains("clio pkg-to-file-system -e <environment>")
			&& message.Contains("clio-run with command pkg-to-file-system")));
		_fileDesignModeStateReader.Received(1).GetIsFileDesignModeEnabled();
	}

	[Test]
	[Description("Does not warn after create-data-binding-db when the environment reports file system development mode as disabled, because the package folder on disk is not the source of the package there.")]
	public void CreateDataBindingDb_Should_Not_Warn_When_File_Design_Mode_Is_Disabled() {
		// Arrange
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"Row from db tool"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the binding is saved normally");
		_logger.DidNotReceive().WriteWarning(Arg.Any<string>());
	}

	[Test]
	[Description("Warns conditionally after create-data-binding-db when the file system development mode state cannot be read, instead of staying silent, and still exits 0.")]
	public void CreateDataBindingDb_Should_Warn_Conditionally_When_File_Design_Mode_State_Is_Unknown() {
		// Arrange
		_fileDesignModeStateReader.GetIsFileDesignModeEnabled().Returns((bool?)null);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"Row from db tool"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "an unreadable mode must not fail a binding that was saved");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("could not read whether file system development mode is enabled")
			&& message.Contains($"Pkg/{PackageName}/Data/UsrRemoteBinding")
			&& message.Contains("pkg-to-file-system")));
	}

	[Test]
	[Description("Warns after upsert-data-binding-row-db in file system development mode, because the re-saved binding reaches the database only.")]
	public void UpsertDataBindingRowDb_Should_Warn_That_Package_Folder_Lacks_Change_When_File_Design_Mode_Is_Enabled() {
		// Arrange
		_fileDesignModeStateReader.GetIsFileDesignModeEnabled().Returns(true);
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			ValuesJson = $$"""{"Id":"{{ExistingRowId}}","Name":"Renamed row"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the row and the binding were saved");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("re-saved in the database only")
			&& message.Contains($"Pkg/{PackageName}/Data/SysSettings")
			&& message.Contains("carries the binding as the last export wrote it")
			&& message.Contains("pkg-to-file-system")));
	}

	[Test]
	[Description("Warns after remove-data-binding-row-db deletes the last bound row in file system development mode that the package folder on disk still carries the binding.")]
	public void RemoveDataBindingRowDb_Should_Warn_That_Package_Folder_Still_Has_Binding_When_File_Design_Mode_Is_Enabled() {
		// Arrange
		_fileDesignModeStateReader.GetIsFileDesignModeEnabled().Returns(true);
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			KeyValue = ExistingRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the row and the binding registration were removed");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("removed from the database only")
			&& message.Contains($"(Pkg/{PackageName}/Data/SysSettings) was not updated")
			&& message.Contains("pkg-to-file-system")));
	}

	[Test]
	[Description("Fails create-data-binding-db when neither --environment nor --uri is supplied because DB-first binding creation always requires a remote target environment.")]
	public void CreateDataBindingDb_Should_Fail_Without_Environment() {
		// Arrange
		CreateDataBindingDbOptions options = new() {
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"Row from db tool"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "DB-first create-data-binding-db cannot execute without a remote environment or uri");
		_logger.Received(1).WriteError("--environment or --uri is required.");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest(default!, default!, default, default, default);
	}

	[Test]
	[Description("Creates a DB-first binding by inserting rows via InsertQuery, then posting SchemaDataDto with boundRecordIds to SaveSchema.")]
	public void CreateDataBindingDb_Should_Save_Remotely() {
		// Arrange
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"Row from db tool"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "DB-first create-data-binding-db should insert rows and save the binding remotely");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body =>
				body.Contains("\"rootSchemaName\":\"SysSettings\"") &&
				body.Contains("\"Name\"")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body =>
				body.Contains("\"name\":\"UsrRemoteBinding\"") &&
				body.Contains("\"entitySchemaName\":\"SysSettings\"") &&
				body.Contains("\"boundRecordIds\":[") &&
				body.Contains("\"isKey\":true")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Projects SaveSchema metadata to the primary key plus referenced columns so unrelated unsupported runtime columns do not block DB-first create-data-binding-db.")]
	public void CreateDataBindingDb_Should_Project_SaveSchema_To_Referenced_Columns_When_Runtime_Schema_Has_Unsupported_Columns() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrUnsupportedObject", 15));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Name"] = "Existing account"
			}
		});
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = """[{"values":{"Name":"Projected account row"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "DB-first binding creation should ignore unrelated unsupported runtime columns that are not referenced by the rows");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body =>
				body.Contains("\"name\":\"UsrAccountBinding\"") &&
				body.Contains("\"entitySchemaName\":\"Account\"") &&
				body.Contains("\"Name\"") &&
				body.Contains("\"Id\"") &&
				!body.Contains("UsrUnsupportedObject")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("clio#1785/#1901: projects SysSettings and TextValue into a SysSettingsValue binding even when the row omits them, because the platform's SecureText check reads both while it saves the binding and fails with 'Value \"TextValue\" was not found.' otherwise.")]
	public void CreateDataBindingDb_Should_Project_Platform_Required_Columns_When_Schema_Is_SysSettingsValue() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"SysSettingsValue",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e01"), "SysSettings", 10),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e02"), "TextValue", 28),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e03"), "FloatValue", 5),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e04"), "IntegerValue", 4));
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettingsValue", "SysSettingsValue_UsrLimit");
		_boundSchemaDataItemsJson = "[]";
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettingsValue",
			BindingName = "SysSettingsValue_UsrLimit",
			RowsJson = $$$"""[{"values":{"Id":"{{{ExistingRowId}}}","FloatValue":100000}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "a SysSettingsValue binding whose row omits TextValue must still be saved");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body =>
				body.Contains("\"SysSettings\"") &&
				body.Contains("\"TextValue\"") &&
				body.Contains("\"FloatValue\"") &&
				!body.Contains("IntegerValue")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Refuses create-data-binding-db on SysSettingsValue before any remote write when a row belongs to a SecureText setting, because the projected TextValue would ship the secret in the package.")]
	public void CreateDataBindingDb_Should_Refuse_SecureText_Setting_Row_Before_Any_Write() {
		// Arrange
		_schemaResponseJson = SysSettingsValueSchemaJson();
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_settingValueTypesJson = SecureTextSettingRowsJson;
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettingsValue",
			BindingName = "SysSettingsValue_UsrApiKey",
			RowsJson = $$$"""[{"values":{"Id":"{{{ExistingRowId}}}","SysSettings":"{{{SettingId}}}"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a SecureText setting's value must never be bound into a package");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("UsrApiKey") && message.Contains("SecureText") && message.Contains("SysSettings_<Code>")));
		AssertNoRemoteWrite();
	}

	[Test]
	[Description("Keeps the 'update on install' mark the case tools stored on Name when upsert-data-binding-row-db re-saves the binding, and reads that mark before it updates the row, so a failed read cannot leave an updated row behind a stale binding.")]
	public void UpsertDataBindingRowDb_Should_Keep_Stored_Force_Update_Mark_Read_Before_The_Row_Write() {
		// Arrange
		_existingEntityNamesJson = $$"""{"rows":[{"Id":"{{ExistingRowId}}","Name":"Existing row"}],"success":true}""";
		_storedColumnsJson = """
			{"success":true,"rows":[
				{"ColumnName":"Id","IsKey":true,"IsForceUpdate":false},
				{"ColumnName":"Name","IsKey":false,"IsForceUpdate":true}
			]}
			""";
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			ValuesJson = $$"""{"Id":"{{ExistingRowId}}","Name":"Renamed row"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the upsert of an existing row must succeed");
		List<(string Url, string Body)> posts = _applicationClient.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IApplicationClient.ExecutePostRequest))
			.Select(call => ((string)call.GetArguments()[0], (string)call.GetArguments()[1]))
			.ToList();
		int columnRead = posts.FindIndex(post => post.Body.Contains("\"rootSchemaName\":\"SysPackageSchemaDataColumn\""));
		int rowWrite = posts.FindIndex(post => post.Url.Contains("UpdateQuery") || post.Url.Contains("InsertQuery"));
		columnRead.Should().BeGreaterThan(-1, because: "the stored marks must be read");
		columnRead.Should().BeLessThan(rowWrite, because: "the stored marks are read before the row changes");
		string saveBody = posts.Single(post => post.Url.Contains("SaveSchema")).Body;
		using JsonDocument document = JsonDocument.Parse(saveBody);
		document.RootElement.GetProperty("columns").EnumerateArray()
			.Single(column => column.GetProperty("name").GetString() == "Name")
			.GetProperty("isForceUpdate").GetBoolean()
			.Should().BeTrue(because: "the re-save must keep the stored mark on Name");
	}

	[Test]
	[Description("Projects SysSettings and TextValue when upsert-data-binding-row-db re-saves a SysSettingsValue binding, because upsert goes through the same projection and the same platform save-time check as create.")]
	public void UpsertDataBindingRowDb_Should_Project_Platform_Required_Columns_When_Schema_Is_SysSettingsValue() {
		// Arrange
		_schemaResponseJson = SysSettingsValueSchemaJson();
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettingsValue", "SysSettingsValue_UsrLimit");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["FloatValue"] = 1 }
		});
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettingsValue_UsrLimit",
			ValuesJson = $$"""{"Id":"{{ExistingRowId}}","FloatValue":2}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "an upsert of a non-secret setting value must re-save the binding");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body => body.Contains("\"SysSettings\"") && body.Contains("\"TextValue\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Refuses upsert-data-binding-row-db on a SysSettingsValue binding before any remote write when the row belongs to a SecureText setting.")]
	public void UpsertDataBindingRowDb_Should_Refuse_SecureText_Setting_Row_Before_Any_Write() {
		// Arrange
		_schemaResponseJson = SysSettingsValueSchemaJson();
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettingsValue", "SysSettingsValue_UsrApiKey");
		_boundSchemaDataItemsJson = "[]";
		_settingValueTypesJson = SecureTextSettingRowsJson;
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettingsValue_UsrApiKey",
			ValuesJson = $$"""{"Id":"{{ExistingRowId}}"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a SecureText setting's value must never be bound into a package");
		AssertNoRemoteWrite();
	}

	[Test]
	[Description("Projects SysSettings and TextValue when remove-data-binding-row-db re-saves a SysSettingsValue binding from its remaining rows.")]
	public void RemoveDataBindingRowDb_Should_Project_Platform_Required_Columns_When_Schema_Is_SysSettingsValue() {
		// Arrange
		Guid remainingRowId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
		_schemaResponseJson = SysSettingsValueSchemaJson();
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettingsValue", "SysSettingsValue_UsrLimit");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId, ["FloatValue"] = 1 },
			new Dictionary<string, object?> { ["Id"] = remainingRowId, ["FloatValue"] = 2 }
		});
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettingsValue_UsrLimit",
			KeyValue = ExistingRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "removing one non-secret value row must re-save the binding from the rest");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body => body.Contains("\"SysSettings\"") && body.Contains("\"TextValue\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Refuses remove-data-binding-row-db before deleting anything when a row that would remain in the SysSettingsValue binding belongs to a SecureText setting, because re-saving would ship its secret.")]
	public void RemoveDataBindingRowDb_Should_Refuse_When_A_Remaining_Row_Is_A_SecureText_Setting() {
		// Arrange
		Guid remainingRowId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
		_schemaResponseJson = SysSettingsValueSchemaJson();
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysSettingsValue", "SysSettingsValue_UsrApiKey");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> { ["Id"] = ExistingRowId },
			new Dictionary<string, object?> { ["Id"] = remainingRowId }
		});
		_settingValueTypesJson = SecureTextSettingRowsJson;
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettingsValue_UsrApiKey",
			KeyValue = ExistingRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "re-saving a binding that still holds a SecureText value would ship the secret");
		AssertNoRemoteWrite();
	}

	private void AssertNoRemoteWrite() {
		foreach (string route in new[] { "InsertQuery", "UpdateQuery", "DeleteQuery", "SchemaDataDesignerService.svc/SaveSchema" }) {
			_applicationClient.DidNotReceive().ExecutePostRequest(
				Arg.Is<string>(url => url.EndsWith(route, StringComparison.Ordinal)),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		}
	}

	private static string SysSettingsValueSchemaJson() =>
		BuildSchemaResponseJson(
			"SysSettingsValue",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e01"), "SysSettings", 10),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e02"), "TextValue", 28),
			(Guid.Parse("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e03"), "FloatValue", 5));

	[Test]
	[Description("Fails create-data-binding-db before remote writes when the requested row values explicitly reference a runtime column with an unsupported dataValueType.")]
	public void CreateDataBindingDb_Should_Fail_When_Rows_Reference_Unsupported_Runtime_Column() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrUnsupportedObject", 15));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			RowsJson = """[{"values":{"UsrUnsupportedObject":"payload"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "DB-first binding creation must fail fast when the requested row explicitly uses an unsupported runtime column");
		_logger.Received(1).WriteError(
			Arg.Is<string>(message =>
				message.Contains("UsrUnsupportedObject") &&
				message.Contains("dataValueType '15'")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Creates a DB-first binding when a requested row references a native Color column, preserving dataValueType 18 in the row write and the Color data-type UId in SaveSchema metadata.")]
	public void CreateDataBindingDb_Should_Support_Color_Runtime_Column() {
		// Arrange
		const string colorDataTypeUId = "dafb71f9-ee9f-4e0b-a4d7-37aa15987155";
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrColor", 18));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = "[{\"values\":{\"Name\":\"Colored account\",\"UsrColor\":\"#009DE3\"}}]"
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "a native Color column is a supported string-valued Creatio column");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body =>
				body.Contains("UsrColor") &&
				body.Contains("#009DE3") &&
				body.Contains("\"dataValueType\":18")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body => body.Contains($"\"dataValueTypeUId\":\"{colorDataTypeUId}\"")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Rejects a numeric value for a Color column before create-data-binding-db issues any remote write, instead of POSTing \"123\" under dataValueType 18.")]
	public void CreateDataBindingDb_Should_Reject_A_Numeric_Color_Value_Before_Any_Remote_Write() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrColor", 18));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = """[{"values":{"Name":"First row","UsrColor":"#009DE3"}},{"values":{"Name":"Second row","UsrColor":123}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "a numeric Color input is not a \"#RRGGBB\" literal and must fail type validation");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("UsrColor")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Rejects an object value for a Color column before upsert-data-binding-row-db issues any remote write, instead of POSTing its JSON text under dataValueType 18.")]
	public void UpsertDataBindingRowDb_Should_Reject_An_Object_Color_Value_Before_Any_Remote_Write() {
		// Arrange
		Guid rowId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrColor", 18));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrAccountBinding",
			ValuesJson = $$$"""{"Id":"{{{rowId}}}","UsrColor":{"r":0,"g":157,"b":227}}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "serializing the object would write {\"r\":0,\"g\":157,\"b\":227} into a Color column");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("UsrColor")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/UpdateQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Writes an explicit null Color as null rather than an empty string, so clearing a Color column does not store an invalid literal.")]
	public void UpsertDataBindingRowDb_Should_Preserve_Null_For_A_Color_Column() {
		// Arrange
		Guid rowId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrColor", 18));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = rowId,
				["Name"] = "Existing account"
			}
		});
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrAccountBinding",
			ValuesJson = $$"""{"Id":"{{rowId}}","UsrColor":null}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "clearing a Color column is a legitimate update");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/UpdateQuery",
			Arg.Is<string>(body =>
				body.Contains("\"dataValueType\":18") &&
				body.Contains("\"value\":null")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[TestCase(7, "2026-01-01T00:00:00.000")]
	[TestCase(8, "2026-01-01")]
	[TestCase(9, "09:00:00")]
	[Description("Sends a DateTime, Date or Time row value as a quoted JSON string when create-data-binding-db inserts the row, because DataService reads the parameter as JSON and refuses bare date text.")]
	public void CreateDataBindingDb_Should_Send_A_Date_Or_Time_Value_As_A_Quoted_Json_String(int dataValueType, string text) {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrLicensedFrom", dataValueType));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = $$$"""[{"values":{"Name":"Dated account","UsrLicensedFrom":"{{{text}}}"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "a date or time given as text is a supported row value");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => ReadParameterValue(body, "UsrLicensedFrom", dataValueType) == $"\"{text}\""),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Sends a DateTime value as a quoted JSON string when upsert-data-binding-row-db updates an existing row, because the update goes through the same DataService parameter rule as the insert.")]
	public void UpsertDataBindingRowDb_Should_Send_A_DateTime_Value_As_A_Quoted_Json_String_On_Update() {
		// Arrange
		Guid rowId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrLicensedFrom", 7));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = rowId,
				["Name"] = "Existing account"
			}
		});
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrAccountBinding",
			ValuesJson = $$"""{"Id":"{{rowId}}","UsrLicensedFrom":"2026-11-12T09:00:00.000"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "setting a date on a bound row is a legitimate update");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/UpdateQuery",
			Arg.Is<string>(body => ReadParameterValue(body, "UsrLicensedFrom", 7) == "\"2026-11-12T09:00:00.000\""),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Writes an explicit null date as null rather than an empty string, so clearing a date column does not send text DataService cannot read as a date.")]
	public void UpsertDataBindingRowDb_Should_Preserve_Null_For_A_Date_Column() {
		// Arrange
		Guid rowId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrLicensedFrom", 8));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = rowId,
				["Name"] = "Existing account"
			}
		});
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrAccountBinding",
			ValuesJson = $$"""{"Id":"{{rowId}}","UsrLicensedFrom":null}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "clearing a date column is a legitimate update");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/UpdateQuery",
			Arg.Is<string>(body =>
				body.Contains("\"dataValueType\":8") &&
				body.Contains("\"value\":null")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Rejects a numeric value for a Date column before create-data-binding-db issues any remote write, so an earlier row of the same call is not left inserted when a later one cannot be written.")]
	public void CreateDataBindingDb_Should_Reject_A_Numeric_Date_Value_Before_Any_Remote_Write() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrLicensedFrom", 8));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = """[{"values":{"Name":"First row","UsrLicensedFrom":"2026-01-01"}},{"values":{"Name":"Second row","UsrLicensedFrom":20260101}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a number is not a date DataService can read, and guessing its meaning would write a wrong day");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("UsrLicensedFrom") && message.Contains("'Date'")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	// The value a DataService Insert/Update body carries for one column, or null when the column is absent or its
	// parameter has another data value type.
	private static string? ReadParameterValue(string body, string columnName, int dataValueType) {
		JsonNode? parameter = JsonNode.Parse(body)?["columnValues"]?["items"]?[columnName]?["parameter"];
		return parameter?["dataValueType"]?.GetValue<int>() == dataValueType
			? parameter["value"]?.GetValue<string>()
			: null;
	}

	[TestCase("""[{"Name":"Flat row","Code":"UsrFlat"}]""", "#1")]
	[TestCase("""[{"values":{"Name":"First row"}},{"Name":"Flat row"}]""", "#2")]
	[TestCase("""[{"values":"Name"}]""", "#1")]
	[TestCase("""["Flat row"]""", "#1")]
	[Description("Refuses a rows item that does not carry its columns under 'values' before create-data-binding-db issues any remote write, instead of skipping it and saving a binding without that row.")]
	public void CreateDataBindingDb_Should_Refuse_A_Row_Without_A_Values_Object_Before_Any_Remote_Write(string rowsJson, string item) {
		// Arrange
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrSysSettingsBinding",
			RowsJson = rowsJson
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a row clio cannot read must fail the call, not vanish from a binding reported as saved");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains($"item {item}") && message.Contains("'values'")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Inserts a null lookup as a JSON null instead of an empty string, which DataService reads as the empty Guid and rejects with a foreign key error (ENG-106290).")]
	public void CreateDataBindingDb_ShouldSendNullLookupAsNull_WhenRowValueIsNull() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("22222222-3333-4444-5555-666666666666"), "Owner", 10));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = """[{"values":{"Name":"Account without owner","Owner":null}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "an empty lookup is a valid row value");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => OwnerParameterValueIsNull(body)),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Updates a null lookup as a JSON null instead of an empty string, so clearing a lookup does not hit a foreign key error (ENG-106290).")]
	public void UpsertDataBindingRowDb_ShouldSendNullLookupAsNull_WhenRowValueIsNull() {
		// Arrange
		Guid rowId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("22222222-3333-4444-5555-666666666666"), "Owner", 10));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = rowId,
				["Name"] = "Existing account"
			}
		});
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrAccountBinding",
			ValuesJson = $$"""{"Id":"{{rowId}}","Owner":null}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "clearing a lookup is a legitimate update");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/UpdateQuery",
			Arg.Is<string>(body => OwnerParameterValueIsNull(body)),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[TestCase(1, TestName = "Text")]
	[TestCase(27, TestName = "ShortText")]
	[TestCase(28, TestName = "MediumText")]
	[TestCase(29, TestName = "MaxSizeText")]
	[TestCase(30, TestName = "LongText")]
	[TestCase(42, TestName = "PhoneText")]
	[TestCase(43, TestName = "RichText")]
	[TestCase(44, TestName = "WebText")]
	[TestCase(45, TestName = "EmailText")]
	[Category("Unit")]
	[Description("Keeps writing a null text value as an empty string for every text runtime type of the platform enum: text columns store \"\" for no value, so only non-text types change (ENG-106290).")]
	public void CreateDataBindingDb_ShouldSendNullTextAsEmptyString_WhenRowValueIsNull(int textDataValueType) {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("33333333-4444-5555-6666-777777777777"), "Notes", textDataValueType));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = """[{"values":{"Name":"Account","Notes":null}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "an empty text value is a valid row value");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => ParameterValue(body, "Notes") == ""),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[TestCase(4, TestName = "Integer")]
	[TestCase(31, TestName = "Float1")]
	[TestCase(32, TestName = "Float2, the default decimal")]
	[TestCase(33, TestName = "Float3")]
	[TestCase(12, TestName = "Boolean")]
	[TestCase(0, TestName = "Guid")]
	[TestCase(7, TestName = "DateTime")]
	[TestCase(8, TestName = "Date")]
	[TestCase(9, TestName = "Time")]
	[TestCase(18, TestName = "Color")]
	[Category("Unit")]
	[Description("Sends a null of every non-text type as a JSON null: like a lookup, a number, boolean, Guid, date or time and Color has no empty-string value; 31-33 are Float1-3, not text (ENG-106290).")]
	public void CreateDataBindingDb_ShouldSendNullNonTextAsNull_WhenRowValueIsNull(int dataValueType) {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("44444444-5555-6666-7777-888888888888"), "Owner", dataValueType));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "Account",
			BindingName = "UsrAccountBinding",
			RowsJson = """[{"values":{"Name":"Account","Owner":null}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "an empty value of a non-text type is a valid row value");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => OwnerParameterValueIsNull(body)),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[TestCase(1)]
	[TestCase(23)]
	[TestCase(24)]
	[TestCase(27)]
	[TestCase(28)]
	[TestCase(29)]
	[TestCase(30)]
	[TestCase(42)]
	[TestCase(43)]
	[TestCase(44)]
	[TestCase(45)]
	[Category("Unit")]
	[Description("A null of every text runtime type of the platform DataValueType enum goes out as an empty string. HashText and SecureText cannot be bound, so the command-level tests cannot reach them; this pins the rule itself (ENG-106290).")]
	public void BuildRowParameterValue_ShouldReturnEmptyString_WhenTextValueIsNull(int textDataValueType) {
		// Arrange
		const string columnName = "Notes";

		// Act
		string? value = DataBindingDbService.BuildRowParameterValue(columnName, null, textDataValueType);

		// Assert
		value.Should().Be("", because: $"runtime type {textDataValueType} is text, which stores \"\" for no value");
	}

	[TestCase(0)]
	[TestCase(4)]
	[TestCase(10)]
	[TestCase(12)]
	[TestCase(31)]
	[TestCase(32)]
	[TestCase(33)]
	[TestCase(34)]
	[TestCase(40)]
	[Category("Unit")]
	[Description("A null of a non-text runtime type (Guid, Integer, Lookup, Boolean, Float1-4, Float8) goes out as null; 31-33 are Float1-3 in the platform enum, not text (ENG-106290).")]
	public void BuildRowParameterValue_ShouldReturnNull_WhenNonTextValueIsNull(int dataValueType) {
		// Arrange
		const string columnName = "Amount";

		// Act
		string? value = DataBindingDbService.BuildRowParameterValue(columnName, null, dataValueType);

		// Assert
		value.Should().BeNull(because: $"runtime type {dataValueType} has no empty-string value");
	}

	private static bool OwnerParameterValueIsNull(string body) {
		JsonNode? parameter = JsonNode.Parse(body)?["columnValues"]?["items"]?["Owner"]?["parameter"];
		return parameter is JsonObject parameterObject
			&& parameterObject.TryGetPropertyValue("value", out JsonNode? value)
			&& value is null;
	}

	private static string? ParameterValue(string body, string columnName) =>
		JsonNode.Parse(body)?["columnValues"]?["items"]?[columnName]?["parameter"]?["value"]?.GetValue<string>();

	[Test]
	[Description("Removes the last bound row through remove-data-binding-row-db, deletes the runtime row, and removes the package schema data record when no bound rows remain.")]
	public void RemoveDataBindingRowDb_Should_Delete_Remote_Row_And_Package_Schema_Data_When_Last_Row_Is_Removed() {
		// Arrange
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Name"] = "Existing row"
			}
		});
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			KeyValue = ExistingRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "remove-data-binding-row-db should delete the remote row and remove the package schema data record when no rows remain bound");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/DeleteQuery",
			Arg.Is<string>(body =>
				body.Contains("\"rootSchemaName\":\"SysSettings\"") &&
				body.Contains("\"Terrasoft.Nui.ServiceModel.DataContract.DeleteQuery\"") &&
				body.Contains(ExistingRowId.ToString())),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/DeletePackageSchemaDataRequest",
			Arg.Is<string>(body =>
				body.Contains("\"packageSchemaDataName\":\"SysSettings\"") &&
				body.Contains(PackageUId.ToString())),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Removes one bound row when other rows still remain, updates SaveSchema with remaining bound record IDs instead of deleting the binding.")]
	public void RemoveDataBindingRowDb_Should_Call_SaveSchema_With_Remaining_Ids_When_Other_Rows_Exist() {
		// Arrange
		Guid remainingRowId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Name"] = "Row to remove"
			},
			new Dictionary<string, object?> {
				["Id"] = remainingRowId,
				["Name"] = "Remaining row"
			}
		});
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			KeyValue = ExistingRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "remove-data-binding-row-db should succeed when other rows remain");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/DeleteQuery",
			Arg.Is<string>(body =>
				body.Contains(ExistingRowId.ToString())),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.Received().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Is<string>(body =>
				body.Contains($"\"{remainingRowId}\"") &&
				!body.Contains($"\"{ExistingRowId}\"")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/DeletePackageSchemaDataRequest",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Projects SaveSchema metadata to the columns actually present in the existing bound rows and upsert payload, so unsupported runtime columns outside that subset do not block upsert-data-binding-row-db.")]
	public void UpsertDataBindingRowDb_Should_Project_SaveSchema_To_Bound_And_Requested_Columns() {
		// Arrange
		Guid rowId = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrUnsupportedObject", 15));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = rowId,
				["Name"] = "Existing account"
			}
		});
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrAccountBinding",
			ValuesJson = $$"""{"Id":"{{rowId}}","Name":"Updated account"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "upsert-data-binding-row-db should continue to work when unsupported runtime columns are not part of the bound/requested subset");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body =>
				body.Contains("\"entitySchemaName\":\"Account\"") &&
				body.Contains("\"Name\"") &&
				body.Contains("\"Id\"") &&
				!body.Contains("UsrUnsupportedObject")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Updates the live row through upsert-data-binding-row-db when the Id is not yet bound to the package but the row already exists in the table, binding it instead of attempting an insert that would fail on required columns.")]
	public void UpsertDataBindingRowDb_Should_Update_Live_Row_When_Unbound_But_Exists_In_Table() {
		// Arrange
		Guid unboundLiveRowId = Guid.Parse("dddddddd-eeee-ffff-aaaa-bbbbbbbbbbbb");
		_existingEntityNamesJson = $$"""{"rows":[{"Id":"{{unboundLiveRowId}}"}],"success":true}""";
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			ValuesJson = $$"""{"Id":"{{unboundLiveRowId}}","Name":"Updated existing"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "upsert should adopt and update a row that exists in the table even when it is not yet bound to the package");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/UpdateQuery",
			Arg.Is<string>(body =>
				body.Contains("\"rootSchemaName\":\"SysSettings\"") &&
				body.Contains(unboundLiveRowId.ToString())),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body => body.Contains(unboundLiveRowId.ToString())),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Inserts a genuinely new row through upsert-data-binding-row-db when the Id is neither bound to the package nor present in the table, preserving the insert path for brand-new records.")]
	public void UpsertDataBindingRowDb_Should_Insert_When_Unbound_And_Not_In_Table() {
		// Arrange
		Guid brandNewRowId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
		_existingEntityNamesJson = """{"rows":[],"success":true}""";
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			ValuesJson = $$"""{"Id":"{{brandNewRowId}}","Name":"Brand new"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "upsert should still insert a row that exists in neither the binding nor the table");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body =>
				body.Contains("\"rootSchemaName\":\"SysSettings\"") &&
				body.Contains("\"Brand new\"")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/UpdateQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Propagates a failed row-existence probe through upsert-data-binding-row-db instead of silently inserting, so the caller sees the real read/permission error rather than a misleading insert failure.")]
	public void UpsertDataBindingRowDb_Should_Propagate_Probe_Failure_Instead_Of_Inserting() {
		// Arrange
		Guid unboundRowId = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444");
		_entityIdProbeResponseJson = """{"success":false,"errorInfo":{"message":"Access denied"}}""";
		UpsertDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings",
			ValuesJson = $$"""{"Id":"{{unboundRowId}}","Name":"Probe fails"}"""
		};

		// Act
		int result = _upsertCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "a failed existence probe must surface the real error, not be swallowed into a silent insert");
		_logger.Received(1).WriteError(
			Arg.Is<string>(message => message.Contains("Access denied")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Projects SaveSchema metadata from the remaining bound rows after remove-data-binding-row-db so unrelated unsupported runtime columns do not block removal.")]
	public void RemoveDataBindingRowDb_Should_Project_SaveSchema_From_Remaining_Bound_Rows() {
		// Arrange
		Guid remainingRowId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
		_schemaResponseJson = BuildSchemaResponseJson(
			"Account",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("11111111-2222-3333-4444-555555555555"), "UsrUnsupportedObject", 15));
		_bindingLookupResponseJson = BuildBindingLookupResponse("Account", "UsrAccountBinding");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Name"] = "Row to remove"
			},
			new Dictionary<string, object?> {
				["Id"] = remainingRowId,
				["Name"] = "Remaining row"
			}
		});
		RemoveDataBindingRowDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrAccountBinding",
			KeyValue = ExistingRowId.ToString()
		};

		// Act
		int result = _removeCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "remove-data-binding-row-db should rebuild SaveSchema from the remaining bound rows only");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body =>
				body.Contains("\"entitySchemaName\":\"Account\"") &&
				body.Contains($"\"{remainingRowId}\"") &&
				!body.Contains("UsrUnsupportedObject")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Skips InsertQuery when a row with the same Name already exists, reuses the existing row Id in the binding, and does not report a created row for the duplicate.")]
	public void CreateDataBindingDb_Should_Skip_Insert_And_Reuse_Existing_Id_When_Name_Already_Exists() {
		// Arrange - "New" already in entity table with a known Id
		const string existingNewId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
		_existingEntityNamesJson = $$"""{"rows":[{"Name":"New","Id":"{{existingNewId}}"}],"success":true}""";
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"New"}},{"values":{"Name":"Done"}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "create-data-binding-db should succeed even when some rows already exist");
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => body.Contains("\"Done\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => body.Contains("\"New\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body => body.Contains(existingNewId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_logger.DidNotReceive().WriteInfo(
			Arg.Is<string>(msg => msg.Contains("Created row") && msg.Contains("New")));
	}

	[Test]
	[Description("TC-U-22/26: Replaying seed-data rows that carry a Name already present on a schema that HAS a Name column reports them in SkippedRows with the existing Id, leaves CreatedRows empty, and issues no duplicate InsertQuery - the seed path's Name-keyed replay contract.")]
	public void CreateBinding_Should_Report_SkippedRows_And_No_Duplicate_Insert_When_Replayed_With_NameBearing_Rows() {
		// Arrange - the target schema HAS a Name column and the row's Name already exists in the entity table
		const string existingNewId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
		_existingEntityNamesJson = $$"""{"rows":[{"Name":"New","Id":"{{existingNewId}}"}],"success":true}""";
		IDataBindingDbService service = Container.GetRequiredService<IDataBindingDbService>();
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"New"}}]"""
		};

		// Act
		DataBindingResult result = service.CreateBinding(options);

		// Assert
		result.SkippedRows.Should().ContainSingle(row => row.Id == existingNewId,
			because: "a Name-bearing row already present by Name must be reported as skipped and reuse the existing Id, not create a duplicate")
			.Which.MatchedBy.Should().Be(DataBindingCreatedRow.MatchedByName,
				because: "a caller must be able to tell a Name match, whose id is the existing record's, from an Id match");
		result.CreatedRows.Should().BeEmpty(
			because: "the seed path dedups by Name, so replaying an already-present Name creates no new row");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => body.Contains("\"New\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("TC-U-23: A no-Name row whose explicit Id is ABSENT from the table is inserted with that Id (reported in CreatedRows), because Name-keyed dedup cannot apply to a row that carries no Name. A no-Name row whose Id already EXISTS is instead adopted by the Id-fallback - see CreateDataBindingDb_Should_Skip_Insert_And_Bind_By_Id_When_Row_Exists_In_Table.")]
	public void CreateBinding_Should_Insert_With_Explicit_Id_And_Not_Skip_When_Row_Has_Stable_Id_But_No_Name() {
		// Arrange - the row carries an explicit Id but no Name, so Name-keyed dedup cannot apply
		const string stableRowId = "cccccccc-dddd-eeee-ffff-000000000000";
		_existingEntityNamesJson = """{"rows":[],"success":true}""";
		IDataBindingDbService service = Container.GetRequiredService<IDataBindingDbService>();
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = "[{\"values\":{\"Id\":\"" + stableRowId + "\"}}]"
		};

		// Act
		DataBindingResult result = service.CreateBinding(options);

		// Assert
		result.CreatedRows.Should().ContainSingle(row => row.Id == stableRowId,
			because: "a no-Name row cannot be deduped by Name, so it is inserted with its explicit Id and reported as created");
		result.SkippedRows.Should().BeEmpty(
			because: "a no-Name row whose Id is absent from the table is inserted, not skipped - Name-keyed dedup cannot match it and its Id is not yet present in the table");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => body.Contains(stableRowId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Skips InsertQuery and binds an already-existing row by Id when the row has no Name to match on, so a keyed row (e.g. SysSchemaAdminUnitRight) is adopted instead of inserting a duplicate.")]
	public void CreateDataBindingDb_Should_Skip_Insert_And_Bind_By_Id_When_Row_Exists_In_Table() {
		// Arrange - the row carries an explicit Id that already exists in the entity table (matched by Id, not Name)
		const string existingRowId = "bbbbbbbb-cccc-dddd-eeee-ffffffffffff";
		_existingEntityNamesJson = $$"""{"rows":[{"Id":"{{existingRowId}}"}],"success":true}""";
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrByIdBinding",
			RowsJson = "[{\"values\":{\"Id\":\"" + existingRowId + "\"}}]"
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "create-data-binding-db should register a row that already exists in the table by Id without inserting a duplicate");
		_createCommand.Outcome!.RowsSkipped.Should().ContainSingle(row => row.Id == existingRowId,
			because: "the outcome carries the skipped row as data, beside its log line")
			.Which.MatchedBy.Should().Be(DataBindingCreatedRow.MatchedById,
				because: "this row matched an existing record by its Id");
		_createCommand.Outcome.RowsCreated.Should().BeEmpty(because: "nothing was inserted");
		_createCommand.Outcome.ErrorCode.Should().BeNull(because: "the call succeeded");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body => body.Contains(existingRowId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Inserts through create-data-binding-db when the row carries an explicit Id that is NOT present in the table, preserving the insert path for brand-new keyed records.")]
	public void CreateDataBindingDb_Should_Insert_When_Explicit_Id_Not_In_Table() {
		// Arrange - explicit Id that is not present in the table
		const string newRowId = "cccccccc-1111-2222-3333-444444444444";
		_existingEntityNamesJson = """{"rows":[],"success":true}""";
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrNewIdBinding",
			RowsJson = "[{\"values\":{\"Id\":\"" + newRowId + "\"}}]"
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "create-data-binding-db should still insert a keyed row when its Id is not present in the table");
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/InsertQuery",
			Arg.Is<string>(body => body.Contains(newRowId)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-105291: writes each row's localizations after the rows are inserted or adopted and before the binding is saved, so the saved binding snapshots every culture; an adopted row is written under its existing Id.")]
	public void CreateDataBindingDb_Should_Write_Localizations_Before_Saving_Binding() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"UsrRepairStatus",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28),
			(Guid.Parse("8b3f0e55-7a83-4b9e-9a77-5a8a0c3a2b11"), "Description", 28));
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_existingEntityNamesJson = $$"""{"rows":[{"Name":"Done","Id":"{{ExistingRowId}}"}],"success":true}""";
		DataBindingLocalizationPlan plan = new("en-US");
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(plan);
		_localizer.Write(default!, default!, default!).ReturnsForAnyArgs([
			new DataBindingLocalizationWrite("new-id", "New", "uk-UA", ["Name", "Description"])
		]);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "UsrRepairStatus",
			RowsJson = """
				[
				  {"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове","Description":"Новий"}}},
				  {"values":{"Name":"Done"},"localizations":{"uk-UA":{"Name":"Готово"}}}
				]
				"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the rows, their translations and the binding were all saved");
		_localizer.Received(1).Validate("UsrRepairStatus", PackageUId, Arg.Any<IReadOnlyList<DataBindingSchemaColumn>>(),
			Arg.Is<IReadOnlyList<DataBindingRowLocalization>>(rows =>
				rows.Count == 2
				&& rows[0].RowLabel == "New" && rows[0].Cultures["uk-UA"]["Description"] == "Новий"
				&& rows[1].RowLabel == "Done" && rows[1].Cultures["uk-UA"]["Name"] == "Готово"));
		_localizer.Received(1).Write(plan, "UsrRepairStatus",
			Arg.Is<IReadOnlyList<(string RowId, DataBindingRowLocalization Localization)>>(rows =>
				rows.Count == 2
				&& rows[1].RowId == ExistingRowId.ToString()
				&& rows[0].RowId != ExistingRowId.ToString()));
		Received.InOrder(() => {
			_applicationClient.ExecutePostRequest(
				"http://localhost/0/DataService/json/SyncReply/InsertQuery", Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
			_localizer.Write(plan, "UsrRepairStatus",
				Arg.Any<IReadOnlyList<(string RowId, DataBindingRowLocalization Localization)>>());
			_applicationClient.ExecutePostRequest(
				"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema", Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		});
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema",
			Arg.Is<string>(body => body.Contains("\"Description\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_logger.Received(1).WriteInfo(Arg.Is<string>(message =>
			message.Contains("Localized row: new-id (New) [uk-UA]: Name, Description")));
	}

	[Test]
	[Description("APD-20579: when a translation write fails after the rows were handled, the failure still reports the inserted row and the row bound to an existing record, each with its index, and the binding is saved.")]
	public void CreateDataBindingDb_Should_Report_Processed_Rows_When_Translations_Fail() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"UsrRepairStatus",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28));
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_existingEntityNamesJson = $$"""{"rows":[{"Name":"Done","Id":"{{ExistingRowId}}"}],"success":true}""";
		DataBindingLocalizationPlan plan = new("en-US");
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(plan);
		_localizer.Write(default!, default!, default!).ThrowsForAnyArgs(new InvalidOperationException("Translation write failed."));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "UsrRepairStatus",
			RowsJson = """
				[
				  {"values":{"Name":"Done"},"localizations":{"uk-UA":{"Name":"Готово"}}},
				  {"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове"}}}
				]
				"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "the translation write failed");
		_createCommand.Outcome!.ErrorCode.Should().Be(DataBindingDbException.TranslationsFailedBindingSaved,
			because: "the rows and the binding were saved before the failure was reported");
		_createCommand.Outcome.RowsSkipped!.Select(row => (row.Id, row.Index)).Should().Equal(
			[(ExistingRowId.ToString(), (int?)0)],
			because: "the first row was bound to the existing record named Done");
		_createCommand.Outcome.RowsCreated.Should().ContainSingle(because: "the second row was inserted")
			.Which.Index.Should().Be(1, because: "the inserted row keeps its position in the request");
		_createCommand.Outcome.CreatedRowIds.Should().Equal([_createCommand.Outcome.RowsCreated![0].Id],
			because: "the created ids and the created rows name the same record");
	}

	[Test]
	[Description("ENG-105291: warns about a translation that was written but could not be read back, and names why the site's default culture could not be read.")]
	public void CreateDataBindingDb_Should_Warn_With_Reason_When_Localization_Is_Not_Verified() {
		// Arrange
		_schemaResponseJson = BuildSchemaResponseJson(
			"UsrRepairStatus",
			(Guid.Parse("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0),
			(Guid.Parse("736c30a7-c0ec-4fa9-b034-2552b319b633"), "Name", 28));
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		_localizer.Write(default!, default!, default!).ReturnsForAnyArgs([
			new DataBindingLocalizationWrite("new-id", "New", "uk-UA", ["Name"], Verified: false,
				UnverifiedReason: "Access denied")
		]);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "UsrRepairStatus",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "an unverified translation is a warning, not a failure");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("[uk-UA] was written, but not verified")
			&& message.Contains("default culture could not be read (Access denied)")));
	}

	[Test]
	[Description("ENG-105291: writes nothing - no row, no translation, no binding - when the localizations are refused (ENG-105291 TC-04, TC-05, TC-07).")]
	public void CreateDataBindingDb_Should_Write_Nothing_When_Localizations_Are_Refused() {
		// Arrange
		_localizer.Validate(default!, default, default!, default!).ThrowsForAnyArgs(
			new InvalidOperationException("Localizations were refused and nothing was written: Culture 'de-DE' is not active."));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"de-DE":{"Name":"Neu"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a refused request is a failed call");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery") || url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_localizer.DidNotReceiveWithAnyArgs().Write(default!, default!, default!);
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("de-DE")));
	}

	[Test]
	[Description("ENG-105291: still saves the binding when writing or verifying the translations fails after the rows were inserted, so no inserted row is left outside the package, and then fails the call naming the saved binding.")]
	public void CreateDataBindingDb_Should_Save_Binding_Then_Fail_When_Localization_Write_Fails() {
		// Arrange
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		_localizer.Write(default!, default!, default!).ThrowsForAnyArgs(
			new InvalidOperationException("Localizations were saved, but NOT verified: 'New' Name [uk-UA]."));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a translation that did not land is a failed call");
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema", Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("NOT verified")
			&& message.Contains("binding 'UsrRemoteBinding'")
			&& message.Contains("were saved")
			&& message.Contains("Rows created by this call: ")));
	}

	[Test]
	[Description("ENG-105291: still saves the binding when the translation write fails in transport, not only on a server refusal.")]
	public void CreateDataBindingDb_Should_Save_Binding_When_Localization_Write_Fails_In_Transport() {
		// Arrange
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		_localizer.Write(default!, default!, default!).ThrowsForAnyArgs(
			new System.Net.Http.HttpRequestException("connection reset"));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "the translations did not land");
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema", Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("connection reset")));
	}

	[TestCase("""{"values":{"Name":"New"},"localizations":[]}""",
		"Row 'New': 'localizations' must be a JSON object keyed by culture, then column name.")]
	[TestCase("""{"values":{"Name":"New"},"localizations":{"uk-UA":"text"}}""",
		"Row 'New': 'localizations' entry 'uk-UA' must be a JSON object keyed by column name.")]
	[TestCase("""{"values":{"Name":"New"},"localizations":{" ":{"Name":"x"}}}""",
		"Row 'New': 'localizations' entry ' ' must be a JSON object keyed by column name.")]
	[Description("ENG-105291: rejects a malformed localizations shape - not an object, a culture entry that is not an object, a blank culture key - before anything is written.")]
	public void CreateDataBindingDb_Should_Reject_Malformed_Localizations(string row, string expectedMessage) {
		// Arrange
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = $"[{row}]"
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "the localizations shape is culture -> column -> text");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains(expectedMessage)));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery") || url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-105291: trims padding around a culture key, so ' uk-UA ' is validated and written as uk-UA.")]
	public void CreateDataBindingDb_Should_Trim_Localization_Culture_Key() {
		// Arrange
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{" uk-UA ":{"Name":"Нове"}}}]"""
		};

		// Act
		_createCommand.Execute(options);

		// Assert
		_localizer.Received(1).Validate(Arg.Any<string>(), Arg.Any<Guid>(),
			Arg.Any<IReadOnlyList<DataBindingSchemaColumn>>(),
			Arg.Is<IReadOnlyList<DataBindingRowLocalization>>(rows =>
				rows.Single().Cultures.Keys.Single() == "uk-UA"));
	}

	[Test]
	[Description("ENG-105291: rejects a localizations value that is not a string before anything is written.")]
	public void CreateDataBindingDb_Should_Reject_Non_String_Localization_Value() {
		// Arrange
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":5}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a translation is text");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("Row 'New'") && message.Contains("'uk-UA' value of column 'Name' must be a string")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-105291: refuses a profile-culture translation of a column missing from 'values' before anything is written, because on a row matched by Id it would rewrite the stored value instead of adding a culture.")]
	public void CreateDataBindingDb_Should_Refuse_Profile_Culture_Translation_Of_Column_Missing_From_Values() {
		// Arrange
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Id":"7c1c2f5a-6a4f-4c1e-9d1b-2b3c4d5e6f70"},"localizations":{"en-US":{"Name":"Renamed"},"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "the profile culture takes its value from 'values', which has no Name");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("nothing was written") && message.Contains("[en-US] column 'Name'")
			&& message.Contains("'values' has no 'Name'")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery") || url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_localizer.DidNotReceiveWithAnyArgs().Write(default!, default!, default!);
	}

	[Test]
	[Description("ENG-105291: refuses a profile-culture translation that differs from the row's own value before anything is written, because it would rename the record and a re-run matching by Name would insert a duplicate (AC-5).")]
	public void CreateDataBindingDb_Should_Refuse_Profile_Culture_Translation_That_Differs_From_Value() {
		// Arrange
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"en-US":{"Name":"Fresh"},"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "the two values of the profile culture contradict each other");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("nothing was written") && message.Contains("Row 'New' [en-US] column 'Name'")));
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery") || url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_localizer.DidNotReceiveWithAnyArgs().Write(default!, default!, default!);
	}

	[Test]
	[Description("ENG-105291: accepts a profile-culture translation equal to the row's own value.")]
	public void CreateDataBindingDb_Should_Accept_Profile_Culture_Translation_Equal_To_Value() {
		// Arrange
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		_localizer.Write(default!, default!, default!).ReturnsForAnyArgs([]);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"en-us":{"Name":"New"},"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the profile-culture translation repeats the row value and renames nothing");
		_localizer.ReceivedWithAnyArgs(1).Write(default!, default!, default!);
	}

	[Test]
	[Description("ENG-105291: translates an existing record adopted by Id without inserting or updating it, so its Id and other column values stay unchanged (AC-5).")]
	public void CreateDataBindingDb_Should_Translate_Record_Adopted_By_Id_Without_Rewriting_It() {
		// Arrange
		const string existingRowId = "bbbbbbbb-cccc-dddd-eeee-ffffffffffff";
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_existingEntityNamesJson = $$"""{"rows":[{"Id":"{{existingRowId}}"}],"success":true}""";
		DataBindingLocalizationPlan plan = new("en-US");
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(plan);
		_localizer.Write(default!, default!, default!).ReturnsForAnyArgs([
			new DataBindingLocalizationWrite(existingRowId, existingRowId, "uk-UA", ["Name"])
		]);
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			RowsJson = "[{\"values\":{\"Id\":\"" + existingRowId + "\"},\"localizations\":{\"uk-UA\":{\"Name\":\"Нове\"}}}]"
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(0, because: "the existing record is bound and translated");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery") || url.Contains("UpdateQuery")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_localizer.Received(1).Write(plan, "SysSettings",
			Arg.Is<IReadOnlyList<(string RowId, DataBindingRowLocalization Localization)>>(rows =>
				rows.Count == 1 && rows[0].RowId == existingRowId));
	}

	[Test]
	[Description("ENG-105291: names the records and cultures already translated when the localization write fails partway (AC-6).")]
	public void CreateDataBindingDb_Should_Report_Written_Translations_When_Write_Fails_Partway() {
		// Arrange
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		_localizer.Write(default!, default!, default!).ThrowsForAnyArgs(new DataBindingLocalizationException(
			"Localizing row 'Done' (row-2) failed: Update refused",
			[new DataBindingLocalizationWrite("row-1", "New", "uk-UA", ["Name", "Description"])]));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "a translation did not land");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("Update refused")
			&& message.Contains("Translations already written: row-1 (New) [uk-UA]: Name, Description")
			&& message.Contains("were saved")));
	}

	[Test]
	[Description("ENG-105291: reports both failures and says the binding was NOT saved when saving it fails after a localization failure.")]
	public void CreateDataBindingDb_Should_Report_Both_Failures_When_Save_Fails_After_Localization_Failure() {
		// Arrange
		_bindingLookupResponseJson = """{"rows":[],"success":true}""";
		_saveSchemaResponseJson = """{"success":false,"errorInfo":{"message":"Save refused"}}""";
		_localizer.Validate(default!, default, default!, default!).ReturnsForAnyArgs(new DataBindingLocalizationPlan("en-US"));
		_localizer.Write(default!, default!, default!).ThrowsForAnyArgs(
			new InvalidOperationException("Localizations were saved, but NOT verified: 'New' Name [uk-UA]."));
		CreateDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			SchemaName = "SysSettings",
			BindingName = "UsrRemoteBinding",
			RowsJson = """[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Нове"}}}]"""
		};

		// Act
		int result = _createCommand.Execute(options);

		// Assert
		result.Should().Be(1, because: "neither the translations nor the binding landed as requested");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("NOT verified")
			&& message.Contains("binding was NOT saved")));
	}

	private string BuildApplicationClientResponse(string url, string requestBody) {
		if (url.Contains("RuntimeEntitySchemaRequest", StringComparison.Ordinal)) {
			return _schemaResponseJson;
		}

		if (_savedColumnsJson is not null && url.Contains("SelectQuery", StringComparison.Ordinal) &&
			requestBody.Contains("\"rootSchemaName\":\"SysPackageSchemaData\"", StringComparison.Ordinal) &&
			requestBody.Contains("InstallType", StringComparison.Ordinal)) {
			return $$"""{"rows":[{"Id":"{{ExistingBindingUId}}","InstallType":0}],"success":true}""";
		}

		if (url.Contains("SelectQuery", StringComparison.Ordinal) &&
			requestBody.Contains("\"rootSchemaName\":\"SysPackageSchemaData\"", StringComparison.Ordinal)) {
			return _bindingLookupResponseJson;
		}

		if (url.Contains("SelectQuery", StringComparison.Ordinal) &&
			requestBody.Contains("\"rootSchemaName\":\"SysPackage\",", StringComparison.Ordinal)) {
			return $$"""{"success":true,"rows":[{"Name":"{{PackageName}}","UId":"{{PackageUId}}","InstallType":0}]}""";
		}

		if (url.Contains("SelectQuery", StringComparison.Ordinal) &&
			requestBody.Contains("\"rootSchemaName\":\"SysPackageSchemaDataColumn\"", StringComparison.Ordinal)) {
			return _savedColumnsJson ?? _storedColumnsJson;
		}

		if (url.Contains("SelectQuery", StringComparison.Ordinal) &&
			requestBody.Contains("ValueTypeName", StringComparison.Ordinal)) {
			return _settingValueTypesJson;
		}

		if (url.Contains("SelectQuery", StringComparison.Ordinal) &&
			!requestBody.Contains("\"rootSchemaName\":\"SysPackageSchemaData\"", StringComparison.Ordinal)) {
			// FetchExistingEntityNameToId selects the Name column; RowExistsInTable selects only Id and filters
			// by Id. Route the name-map fetch to the full response, and answer an Id-existence probe positively
			// only when the probed Id is among the known existing rows.
			if (requestBody.Contains("\"columnPath\":\"Name\"", StringComparison.Ordinal)) {
				return _existingEntityNamesJson;
			}
			if (_entityIdProbeResponseJson is not null) {
				return _entityIdProbeResponseJson;
			}
			string? existingId = ExtractExistingIds(_existingEntityNamesJson)
				.FirstOrDefault(id => requestBody.Contains(id, StringComparison.OrdinalIgnoreCase));
			return existingId is null
				? """{"rows":[],"success":true}"""
				: "{\"rows\":[{\"Id\":\"" + existingId + "\"}],\"success\":true}";
		}

		if (url.Contains("GetBoundSchemaData", StringComparison.Ordinal)) {
			if (_boundSchemaDataRefusedJson is not null) {
				return _boundSchemaDataRefusedJson;
			}
			return $$"""{"success":true,"items":{{JsonSerializer.Serialize(_boundSchemaDataItemsJson)}}}""";
		}

		if (url.Contains("SaveSchema", StringComparison.Ordinal)) {
			_savedColumnsJson = _echoSavedColumns ? EchoSavedColumns(requestBody) : NoSettingRowsJson;
			return _saveSchemaResponseJson;
		}

		if (url.Contains("DeletePackageSchemaDataRequest", StringComparison.Ordinal)) {
			return _deletePackageSchemaDataResponseJson;
		}

		if (url.Contains("InsertQuery", StringComparison.Ordinal)) {
			return """{"id":"00000000-0000-0000-0000-000000000000","rowsAffected":1,"nextPrcElReady":false,"success":true}""";
		}

		if (url.Contains("UpdateQuery", StringComparison.Ordinal) ||
			url.Contains("DeleteQuery", StringComparison.Ordinal)) {
			return """{"rowsAffected":1}""";
		}

		return """{"success":true}""";
	}

	/// <summary>Turns the columns of a SaveSchema body into the rows a later SysPackageSchemaDataColumn read returns.</summary>
	private static string EchoSavedColumns(string saveSchemaBody) {
		using JsonDocument document = JsonDocument.Parse(saveSchemaBody);
		List<Dictionary<string, object?>> rows = [];
		if (document.RootElement.TryGetProperty("columns", out JsonElement columns)) {
			foreach (JsonElement column in columns.EnumerateArray()) {
				rows.Add(new Dictionary<string, object?> {
					["ColumnUId"] = column.GetProperty("uId").GetString(),
					["ColumnName"] = column.GetProperty("name").GetString(),
					["IsKey"] = column.GetProperty("isKey").GetBoolean(),
					["IsForceUpdate"] = column.GetProperty("isForceUpdate").GetBoolean(),
					["DataValueTypeUId"] = column.GetProperty("dataValueTypeUId").GetString()
				});
			}
		}

		return JsonSerializer.Serialize(new Dictionary<string, object> { ["rows"] = rows, ["success"] = true });
	}

	private static IEnumerable<string> ExtractExistingIds(string json) {
		using JsonDocument document = JsonDocument.Parse(json);
		if (!document.RootElement.TryGetProperty("rows", out JsonElement rows) ||
			rows.ValueKind != JsonValueKind.Array) {
			yield break;
		}
		foreach (JsonElement row in rows.EnumerateArray()) {
			if (row.TryGetProperty("Id", out JsonElement idElement) &&
				idElement.ValueKind == JsonValueKind.String) {
				string? id = idElement.GetString();
				if (!string.IsNullOrWhiteSpace(id)) {
					yield return id;
				}
			}
		}
	}

	[Test]
	[Description("Reports the union of every bound row's columns in ordinal order and collapses lookup envelopes to caption plus id, because that projection is the transfer contract the guides are built on.")]
	public void ReadDataBindingDb_Should_ReportTheUnionOfBoundColumns_InOrdinalOrder() {
		// Arrange
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysWorkplace", "SysWorkplace_Todo");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Name"] = "Todo",
				["SysApplicationClientType"] = new Dictionary<string, object?> {
					["value"] = "195785b4-f55a-4e72-ace3-6480b54c8fa5",
					["displayValue"] = "Web"
				}
			},
			new Dictionary<string, object?> {
				["Id"] = Guid.Parse("11111111-1111-1111-1111-111111111111"),
				["Position"] = 23
			}
		});
		ReadDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysWorkplace_Todo"
		};

		// Act
		int result = _readCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "a resolvable binding must be reported rather than treated as an error");
		_logger.Received(1).WriteInfo("columns (4): Id, Name, Position, SysApplicationClientType");
		_logger.Received(1).WriteInfo("rows:    2");
		_logger.Received(1).WriteInfo(
			$"row[0]: Id={ExistingRowId}, Name=Todo, SysApplicationClientType=Web (195785b4-f55a-4e72-ace3-6480b54c8fa5)");
	}

	[Test]
	[Description("Renders a lookup with a caption but no id as the caption alone, so a cleared reference does not read as corrupted data.")]
	public void ReadDataBindingDb_Should_RenderACaptionWithoutAnId_AsTheCaptionAlone() {
		// Arrange
		_bindingLookupResponseJson = BuildBindingLookupResponse("SysWorkplace", "SysWorkplace_Todo");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Type"] = new Dictionary<string, object?> {["displayValue"] = "General"},
				["HomePageUId"] = null
			}
		});
		ReadDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysWorkplace_Todo"
		};

		// Act
		int result = _readCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "a lookup missing its id is still a readable projection, not a failure");
		_logger.Received(1).WriteInfo($"row[0]: HomePageUId=, Id={ExistingRowId}, Type=General");
	}

	[Test]
	[Description("Fails instead of reporting an empty projection when the binding record has an unusable UId, because \"ships nothing\" is the worst possible wrong answer for this command.")]
	public void ReadDataBindingDb_Should_Fail_WhenTheBindingHasNoReadableUId() {
		// Arrange
		_bindingLookupResponseJson = """
		{
		  "rows": [
		    {
		      "Id": "4f41bcc2-7ed0-45e8-a1fd-474918966d15",
		      "UId": "not-a-guid",
		      "Name": "SysWorkplace_Todo",
		      "EntitySchemaName": "SysWorkplace"
		    }
		  ],
		  "success": true
		}
		""";
		ReadDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysWorkplace_Todo"
		};

		// Act
		int result = _readCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "an unidentifiable binding must not be reported as one that ships no columns");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("unusable UId")));
		_logger.DidNotReceive().WriteInfo(Arg.Is<string>(message => message.StartsWith("columns (0)")));
	}

	[Test]
	[Description("Fails with the binding name when the binding does not exist in the target package, so a typo is not reported as an empty projection.")]
	public void ReadDataBindingDb_Should_Fail_WhenTheBindingDoesNotExist() {
		// Arrange
		_bindingLookupResponseJson = """{"rows": [], "success": true}""";
		ReadDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysWorkplace_Missing"
		};

		// Act
		int result = _readCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "a binding that is absent is a different outcome from a binding that ships nothing");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("SysWorkplace_Missing")));
	}

	[Test]
	[Description("Deletes a binding that holds rows through delete-data-binding-db: posts DeletePackageSchemaDataRequest with the package UId and binding name, sends no DeleteQuery, InsertQuery, UpdateQuery or SaveSchema request, and reports the row count and that the records stay in the table.")]
	public void DeleteDataBindingDb_Should_Delete_Only_The_Package_Schema_Data_When_Binding_Has_Rows() {
		// Arrange
		Guid secondRowId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
		_boundSchemaDataItemsJson = JsonSerializer.Serialize(new[] {
			new Dictionary<string, object?> {
				["Id"] = ExistingRowId,
				["Name"] = "First row"
			},
			new Dictionary<string, object?> {
				["Id"] = secondRowId,
				["Name"] = "Second row"
			}
		});
		DeleteDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings"
		};

		// Act
		int result = _deleteCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "delete-data-binding-db should delete a binding that still holds rows");
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/DeletePackageSchemaDataRequest",
			Arg.Is<string>(body =>
				body.Contains("\"packageSchemaDataName\":\"SysSettings\"") &&
				body.Contains("\"packageUId\":\"" + PackageUId + "\"")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("DeleteQuery")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("UpdateQuery")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_logger.Received(1).WriteInfo(
			"Deleted binding 'SysSettings' from package 'TestPkg' (2 bound rows). The records stay in the table.");
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
	}

	[Test]
	[Description("Deletes a binding that holds no rows through delete-data-binding-db, the case remove-data-binding-row-db cannot reach: exits 0 and posts the same DeletePackageSchemaDataRequest.")]
	public void DeleteDataBindingDb_Should_Delete_The_Package_Schema_Data_When_Binding_Has_No_Rows() {
		// Arrange
		_boundSchemaDataItemsJson = "[]";
		DeleteDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings"
		};

		// Act
		int result = _deleteCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "an empty binding is exactly what delete-data-binding-db exists to remove");
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/DeletePackageSchemaDataRequest",
			Arg.Is<string>(body =>
				body.Contains("\"packageSchemaDataName\":\"SysSettings\"") &&
				body.Contains("\"packageUId\":\"" + PackageUId + "\"")),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("DeleteQuery")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("InsertQuery")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("UpdateQuery")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_logger.Received(1).WriteInfo(
			"Deleted binding 'SysSettings' from package 'TestPkg' (0 bound rows). The records stay in the table.");
	}

	[Test]
	[Description("Fails delete-data-binding-db with exit code 1 when the package has no binding of that name: the error names the binding and the package and says nothing was deleted, and no DeletePackageSchemaDataRequest is sent.")]
	public void DeleteDataBindingDb_Should_Fail_And_Delete_Nothing_When_Binding_Is_Not_In_The_Package() {
		// Arrange
		_bindingLookupResponseJson = """{"rows": [], "success": true}""";
		DeleteDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "UsrMissingBinding"
		};

		// Act
		int result = _deleteCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "a binding that is absent from the package cannot be deleted and must not be reported as deleted");
		_logger.Received(1).WriteError(
			"Binding 'UsrMissingBinding' was not found in package 'TestPkg'. Nothing was deleted.");
		_deleteCommand.Outcome!.ErrorCode.Should().Be(DataBindingDbException.BindingNotFound,
			because: "a missing binding has a stable code a caller can branch on instead of the sentence");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("DeletePackageSchemaDataRequest")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("DeleteQuery")),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Fails delete-data-binding-db when neither an environment nor a URI is provided, before any request is sent.")]
	public void DeleteDataBindingDb_Should_Fail_Without_Environment() {
		// Arrange
		DeleteDataBindingDbOptions options = new() {
			PackageName = PackageName,
			BindingName = "SysSettings"
		};

		// Act
		int result = _deleteCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "delete-data-binding-db always works against a remote environment");
		_logger.Received(1).WriteError("--environment or --uri is required.");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Fails delete-data-binding-db with exit code 1 when the server rejects DeletePackageSchemaDataRequest with success:false: the server's message is surfaced as the error and the binding is not reported as deleted.")]
	public void DeleteDataBindingDb_Should_Fail_And_Surface_The_Error_When_Server_Rejects_The_Delete() {
		// Arrange
		_deletePackageSchemaDataResponseJson =
			"""{"success":false,"errorInfo":{"message":"Package is locked"}}""";
		DeleteDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings"
		};

		// Act
		int result = _deleteCommand.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "a delete the server refused must not be reported as a success");
		_applicationClient.Received(1).ExecutePostRequest(
			"http://localhost/0/DataService/json/SyncReply/DeletePackageSchemaDataRequest",
			Arg.Any<string>(),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("DeletePackageSchemaDataRequest failed") &&
			message.Contains("Package is locked")));
		_logger.DidNotReceive().WriteInfo(Arg.Is<string>(message => message.Contains("Deleted binding")));
	}

	[Test]
	[Description("delete-data-binding-db looks the binding up with a select on SysPackageSchemaData that filters by BOTH the binding name and the package UId, combined with AND, so a same-named binding in another package cannot be found and deleted.")]
	public void DeleteDataBindingDb_Should_Filter_The_Binding_Lookup_By_Name_And_Package_UId() {
		// Arrange
		DeleteDataBindingDbOptions options = new() {
			Environment = "dev",
			PackageName = PackageName,
			BindingName = "SysSettings"
		};

		// Act
		int result = _deleteCommand.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "the lookup must find the binding registered in the requested package");
		List<JsonNode> lookupBodies = _applicationClient.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IApplicationClient.ExecutePostRequest))
			.Select(call => call.GetArguments())
			.Where(arguments => ((string)arguments[0]!).Contains("SelectQuery", StringComparison.Ordinal))
			.Select(arguments => JsonNode.Parse((string)arguments[1]!)!)
			.Where(body => body["rootSchemaName"]?.GetValue<string>() == "SysPackageSchemaData")
			.ToList();
		lookupBodies.Should().ContainSingle(
			because: "the delete looks the binding up exactly once before it deletes anything");
		JsonNode filters = lookupBodies[0]["filters"]!;
		filters["logicalOperation"]!.GetValue<int>().Should().Be(0,
			because: "the name and package filters must be combined with AND, not OR");
		Dictionary<string, string?> filterValueByColumn = filters["items"]!.AsObject()
			.ToDictionary(
				item => item.Value!["leftExpression"]!["columnPath"]!.GetValue<string>(),
				item => item.Value!["rightExpression"]!["parameter"]!["value"]?.GetValue<string>());
		filterValueByColumn.Should().HaveCount(2,
			because: "the lookup is keyed by exactly the binding name and the package");
		filterValueByColumn.Should().Contain("Name", "SysSettings",
			because: "the lookup must be restricted to the requested binding name");
		filterValueByColumn.Should().Contain("SysPackage.UId", PackageUId.ToString(),
			because: "the lookup must be restricted to the requested package, so a same-named binding in another package is not found");
		foreach (KeyValuePair<string, JsonNode?> item in filters["items"]!.AsObject()) {
			item.Value!["isEnabled"]!.GetValue<bool>().Should().BeTrue(
				because: $"the '{item.Key}' filter must be active");
			item.Value!["comparisonType"]!.GetValue<int>().Should().Be(3,
				because: $"the '{item.Key}' filter must be an equality comparison");
		}
	}

	private static string BuildBindingLookupResponse(string schemaName, string? bindingName = null) {
		return $$"""
		{
		  "rows": [
		    {
		      "Id": "{{ExistingBindingUId}}",
		      "UId": "{{ExistingBindingUId}}",
		      "Name": "{{bindingName ?? schemaName}}",
		      "EntitySchemaName": "{{schemaName}}"
		    }
		  ],
		  "success": true
		}
		""";
	}

	private static string BuildSchemaResponseJson(
		string schemaName,
		params (Guid UId, string Name, int DataValueType)[] columns) {
		(string UId, string Name, int DataValueType) primaryColumn = columns
			.Select(column => (column.UId.ToString(), column.Name, column.DataValueType))
			.First(column => string.Equals(column.Name, "Id", StringComparison.OrdinalIgnoreCase));
		var payload = new {
			schema = new {
				columns = new {
					Items = columns.ToDictionary(
						column => column.UId.ToString(),
						column => new {
							uId = column.UId.ToString(),
							name = column.Name,
							dataValueType = column.DataValueType
						})
				},
				primaryColumnUId = primaryColumn.UId,
				uId = Guid.NewGuid().ToString(),
				name = schemaName
			},
			success = true
		};
		return JsonSerializer.Serialize(payload);
	}

	[Test]
	[Category("Unit")]
	[Description("Explains an object-permission refusal from the DB-first binding path — the DataService enforces object permissions, so a protected security schema is refused even for Supervisor — and points at the supported mechanisms instead of leaving the bare platform message (issue #954).")]
	public void ThrowIfUnsuccessful_Should_ExplainObjectPermissionRefusal_ForProtectedSecuritySchema() {
		// Arrange — the exact response shape reported for SysEntitySchemaOperationRight.
		const string response = """
		{"success":false,"errorInfo":{"message":"Current user does not have permissions for the \"SysEntitySchemaOperationRight\" object"}}
		""";

		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(response, "InsertQuery");

		// Assert
		string message = act.Should().Throw<InvalidOperationException>().Which.Message;
		message.Should().Contain("SysEntitySchemaOperationRight",
			because: "the platform's own message must be preserved so the refused object stays identifiable");
		message.Should().Contain("object-permission refusal",
			because: "the caller must be able to tell an authorization refusal from a malformed request");
		message.Should().Contain("set-record-rights",
			because: "record-level rights DO have a supported path and the caller must be steered to it");
		message.Should().Contain("Object permissions",
			because: "the caller must be pointed at the mechanism that DOES work for object-operation rights");
		message.Should().NotContain("#954",
			because: "a tracker number in a runtime message outlives the issue and would keep pointing callers " +
				"at a closed ticket — the reference belongs in the doc comment, not the caller-facing text " +
				"(PR #984 review)");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails on a non-empty body that is not a service envelope (an authentication redirect page), because accepting it would report a write that may not have happened as done.")]
	public void ThrowIfUnsuccessful_Should_Fail_ForANonEnvelopeBody() {
		// Arrange
		const string response = "<html><body>Sign in to Creatio</body></html>";

		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(response, "SaveSchema");

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a binding reported as saved when nothing was registered is worse than a loud failure")
			.WithMessage("*whether the request reached the service is unknown*");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails on a valid JSON body that is not an envelope object, so a bare scalar answer is reported in the same terms as any other non-response instead of an opaque element-type error.")]
	public void ThrowIfUnsuccessful_Should_Fail_ForABareJsonValue() {
		// Arrange
		const string response = "true";

		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(response, "SaveSchema");

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "an answer that carries no envelope cannot confirm the write, and the framework's own " +
					"element-type message tells the caller nothing")
			.WithMessage("*whether the request reached the service is unknown*");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts an empty body, because an endpoint that answers nothing carries no failure signal to act on.")]
	public void ThrowIfUnsuccessful_Should_Accept_AnEmptyBody() {
		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(string.Empty, "SaveSchema");

		// Assert
		act.Should().NotThrow(
			because: "an absent body is the documented no-content answer, not evidence of a failed write");
	}

	[Test]
	[Category("Unit")]
	[Description("Falls back to the responseStatus message when errorInfo is JSON null, instead of failing on an opaque element-indexing error and losing the server's reason.")]
	public void ThrowIfUnsuccessful_Should_FallBackToResponseStatus_WhenErrorInfoIsNull() {
		// Arrange
		const string response =
			"""{"success":false,"errorInfo":null,"responseStatus":{"Message":"Package is locked"}}""";

		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(response, "SaveSchema");

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a permission or lock refusal is the actionable message this method exists to surface")
			.WithMessage("*Package is locked*");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails on an envelope whose success flag is present but not a true/false value, because an unreadable outcome must not be reported as a completed write.")]
	public void ThrowIfUnsuccessful_Should_Fail_ForAnUnreadableSuccessFlag() {
		// Arrange
		const string response = """{"success":"false","errorInfo":{"message":"Access denied"}}""";

		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(response, "SaveSchema");

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "the same method rejects a body that is not an envelope for this exact reason — an " +
					"undetermined outcome on a write check must fail loudly, not default to success")
			.WithMessage("*cannot be determined*");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts an envelope whose success flag is absent, so an endpoint that answers a payload rather than a status envelope is not read as a failure.")]
	public void ThrowIfUnsuccessful_Should_Accept_AnEnvelopeWithoutASuccessFlag() {
		// Arrange
		const string response = """{"rows":[]}""";

		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(response, "SaveSchema");

		// Assert
		act.Should().NotThrow(
			because: "only an explicit success:false is a failure signal");
	}

	[Test]
	[Category("Unit")]
	[Description("Leaves an ordinary binding failure message untouched, so the permission guidance does not become noise on unrelated errors.")]
	public void ThrowIfUnsuccessful_Should_NotAppendGuidance_ForUnrelatedFailure() {
		// Arrange
		const string response = """{"success":false,"errorInfo":{"message":"Column 'Name' is required"}}""";

		// Act
		Action act = () => DataServiceResponse.ThrowIfUnsuccessful(response, "InsertQuery");

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("InsertQuery failed: Column 'Name' is required",
				because: "guidance is scoped to permission refusals; any other failure keeps its exact message");
	}

	private const string SchemaResponseJson = """
	{
	  "schema": {
	    "columns": {
	      "Items": {
	        "ae0e45ca-c495-4fe7-a39d-3ab7278e1617": {
	          "uId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	          "name": "Id",
	          "dataValueType": 0
	        },
	        "736c30a7-c0ec-4fa9-b034-2552b319b633": {
	          "uId": "736c30a7-c0ec-4fa9-b034-2552b319b633",
	          "name": "Name",
	          "dataValueType": 28
	        }
	      }
	    },
	    "primaryColumnUId": "ae0e45ca-c495-4fe7-a39d-3ab7278e1617",
	    "uId": "27aeadd6-d508-4572-8061-5b55b667c902",
	    "name": "SysSettings"
	  },
	  "success": true
	}
	""";
}
