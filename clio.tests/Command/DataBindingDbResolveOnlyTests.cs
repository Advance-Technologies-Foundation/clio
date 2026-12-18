using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// create-data-binding-db with resolve-only: the checks, reads and per-row decisions of the real call, no write, and no
/// row value in the answer. The site is a fake that keeps the records an insert adds, so the real call and
/// resolve-only can be compared on the same inputs.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
internal sealed class DataBindingDbResolveOnlyTests : BaseClioModuleTests {
	private const string PackageName = "TestPkg";
	private const string SchemaName = "UsrStatus";
	private const string IdA = "aaaaaaaa-0000-0000-0000-000000000001";
	private const string IdB = "bbbbbbbb-0000-0000-0000-000000000002";
	private const string IdC = "cccccccc-0000-0000-0000-000000000003";
	private static readonly Guid PackageUId = Guid.Parse("1d07fd0e-2ca4-4d20-93b4-eb5a795ea03f");
	private static readonly Guid BindingUId = Guid.Parse("c653d44c-9c7c-125d-e269-b9257b353ff9");
	private static readonly (string UId, string Name, int Type)[] NamedColumns = [
		("ae0e45ca-c495-4fe7-a39d-3ab7278e1617", "Id", 0),
		("736c30a7-c0ec-4fa9-b034-2552b319b633", "Name", 28),
		("736c30a7-c0ec-4fa9-b034-2552b319b634", "Description", 28),
		("736c30a7-c0ec-4fa9-b034-2552b319b635", "Photo", 13)
	];
	private static readonly (string UId, string Name, int Type)[] SettingValueColumns = [
		("ae0e45ca-c495-4fe7-a39d-3ab7278e1617", "Id", 0),
		("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e01", "SysSettings", 10),
		("21f8d2a7-1c39-4f1b-9d43-0a6c1b4a7e02", "TextValue", 28)
	];
	private static readonly string[] ReadRoutes = ["SelectQuery", "RuntimeEntitySchemaRequest", "GetBoundSchemaData"];

	private readonly List<(string Id, string? Name)> _records = [];
	private IApplicationClient _client = null!;
	private IDataBindingDbLocalizer _localizer = null!;
	private (string UId, string Name, int Type)[] _schemaColumns = NamedColumns;
	private string _schemaName = SchemaName;
	private bool _bindingExists;
	private int _boundRows;
	private bool _settingIsSecret;
	private string? _savedColumns;
	private string? _savedBindingUId;
	private string? _storedSchemaName;
	private bool _designerKnowsBinaryType;

	public override void Setup() {
		base.Setup();
		ConsoleLogger.Instance.ClearMessages();
		_localizer.Write(Arg.Any<DataBindingLocalizationPlan>(), Arg.Any<string>(),
				Arg.Any<IReadOnlyList<(string RowId, DataBindingRowLocalization Localization)>>())
			.Returns([]);
		ResetSite();
	}

	public override void TearDown() {
		base.TearDown();
		_client.ClearReceivedCalls();
		_localizer.ClearReceivedCalls();
		ConsoleLogger.Instance.ClearMessages();
	}

	private void ResetSite() {
		_records.Clear();
		_schemaColumns = NamedColumns;
		_schemaName = SchemaName;
		_bindingExists = false;
		_boundRows = 0;
		_settingIsSecret = false;
		_savedColumns = null;
		_savedBindingUId = null;
		_storedSchemaName = SchemaName;
		_designerKnowsBinaryType = true;
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_client = Substitute.For<IApplicationClient>();
		_client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => Answer(call.ArgAt<string>(0), call.ArgAt<string>(1)));
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		foreach ((ServiceUrlBuilder.KnownRoute route, string path) in new[] {
			(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest, "RuntimeEntitySchemaRequest"),
			(ServiceUrlBuilder.KnownRoute.Select, "SelectQuery"),
			(ServiceUrlBuilder.KnownRoute.Update, "UpdateQuery"),
			(ServiceUrlBuilder.KnownRoute.Delete, "DeleteQuery"),
			(ServiceUrlBuilder.KnownRoute.Insert, "InsertQuery"),
			(ServiceUrlBuilder.KnownRoute.SaveSchemaData, "SaveSchema"),
			(ServiceUrlBuilder.KnownRoute.DeletePackageSchemaData, "DeletePackageSchemaDataRequest"),
			(ServiceUrlBuilder.KnownRoute.GetBoundSchemaData, "GetBoundSchemaData")
		}) {
			urls.Build(route).Returns($"http://localhost/{path}");
		}
		_localizer = Substitute.For<IDataBindingDbLocalizer>();
		IFileDesignModeStateReader fileMode = Substitute.For<IFileDesignModeStateReader>();
		fileMode.GetIsFileDesignModeEnabled().Returns(false);
		IBindingBinaryColumnTypeResolver binaryTypes = Substitute.For<IBindingBinaryColumnTypeResolver>();
		binaryTypes.Resolve(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>())
			.Returns(_ => (Guid.Parse("b7342b7a-5dde-40de-aa7c-24d2a57b3202"), _designerKnowsBinaryType));
		containerBuilder.AddTransient(_ => _client);
		containerBuilder.AddTransient(_ => urls);
		containerBuilder.AddTransient(_ => _localizer);
		containerBuilder.AddTransient(_ => fileMode);
		containerBuilder.AddTransient(_ => binaryTypes);
	}

	#region The fake site

	private string Answer(string url, string body) {
		if (url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal)) {
			return SchemaAnswer();
		}
		if (url.EndsWith("GetBoundSchemaData", StringComparison.Ordinal)) {
			string items = JsonSerializer.Serialize(Enumerable.Range(0, _boundRows)
				.Select(index => new { Id = $"dddddddd-0000-0000-0000-{index:D12}", Name = $"Bound {index}" }));
			return JsonSerializer.Serialize(new { success = true, items });
		}
		if (url.EndsWith("InsertQuery", StringComparison.Ordinal)) {
			return Insert(body);
		}
		if (url.EndsWith("SaveSchema", StringComparison.Ordinal)) {
			JsonNode saved = JsonNode.Parse(body)!;
			_savedBindingUId = saved["uId"]!.GetValue<string>();
			_savedColumns = StoredColumns(saved["columns"]!.AsArray()
				.Select(column => (column!["uId"]!.GetValue<string>(), column["name"]!.GetValue<string>())));
			return """{"success":true}""";
		}
		return url.EndsWith("SelectQuery", StringComparison.Ordinal) ? Select(body) : """{"success":true}""";
	}

	private string Insert(string body) {
		JsonNode items = JsonNode.Parse(body)!["columnValues"]!["items"]!;
		string id = items["Id"]!["parameter"]!["value"]!.GetValue<string>();
		if (_records.Any(record => SameGuid(record.Id, id))) {
			return """{"success":false,"errorInfo":{"message":"duplicate key"}}""";
		}
		_records.Add((Guid.Parse(id).ToString(), items["Name"]?["parameter"]?["value"]?.GetValue<string>()));
		return """{"success":true,"rowsAffected":1}""";
	}

	private string Select(string body) {
		JsonNode query = JsonNode.Parse(body)!;
		string root = query["rootSchemaName"]!.GetValue<string>();
		string emptyRows = Rows([]);
		return root switch {
			"SysPackage" => Rows([new { Name = PackageName, UId = PackageUId, InstallType = 0 }]),
			"SysPackageSchemaData" => _bindingExists || _savedColumns is not null
				? Rows([new { Id = BindingUId, UId = BindingUId, Name = "B", EntitySchemaName = _storedSchemaName, InstallType = 0 }])
				: emptyRows,
			"SysPackageSchemaDataColumn" => _savedColumns ?? StoredColumns(_schemaColumns.Take(2).Select(c => (c.UId, c.Name))),
			_ when body.Contains("ValueTypeName", StringComparison.Ordinal) => _settingIsSecret
				? Rows([new { Code = "UsrApiKey", ValueTypeName = "SecureText" }])
				: emptyRows,
			_ when body.Contains("\"columnPath\":\"Name\"", StringComparison.Ordinal) =>
				Rows(_records.Select(record => (object)new { record.Id, record.Name })),
			_ => Rows(_records.Where(record => body.Contains(record.Id, StringComparison.OrdinalIgnoreCase))
				.Select(record => (object)new { record.Id }))
		};
	}

	private static string Rows(IEnumerable<object> rows) => JsonSerializer.Serialize(new { rows, success = true });

	private static string StoredColumns(IEnumerable<(string UId, string Name)> columns) =>
		Rows(columns.Select(column => (object)new {
			ColumnUId = column.UId, ColumnName = column.Name, IsKey = column.Name == "Id", IsForceUpdate = false,
			DataValueTypeUId = "ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd"
		}));

	private string SchemaAnswer() => JsonSerializer.Serialize(new {
		schema = new {
			columns = new {
				Items = _schemaColumns.ToDictionary(column => column.UId,
					column => new { uId = column.UId, name = column.Name, dataValueType = column.Type })
			},
			primaryColumnUId = _schemaColumns[0].UId,
			uId = "27aeadd6-d508-4572-8061-5b55b667c902",
			name = _schemaName
		},
		success = true
	});

	#endregion

	#region Helpers

	private static bool SameGuid(string? left, string? right) =>
		Guid.TryParse(left, out Guid leftId) && Guid.TryParse(right, out Guid rightId) && leftId == rightId;

	private DataBindingDbExecutionResult Call(string? rows, bool? resolveOnly, string[]? forceUpdate = null,
		bool? refresh = null, string package = PackageName) {
		ConsoleLogger.Instance.ClearMessages();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(_ => new CreateDataBindingDbCommand(
				Container.GetRequiredService<IDataBindingDbService>(), ConsoleLogger.Instance));
		CreateDataBindingDbTool tool = new(
			Container.GetRequiredService<CreateDataBindingDbCommand>(), ConsoleLogger.Instance, resolver);
		return tool.CreateDataBindingDb(new CreateDataBindingDbArgs("dev", package, _schemaName, "B", rows,
			forceUpdate, refresh, resolveOnly));
	}

	private List<string> PostedUrls() =>
		_client.ReceivedCalls().Select(call => (string)call.GetArguments()[0]!).ToList();

	private void AssertNothingWritten() {
		PostedUrls().Should().OnlyContain(url => ReadRoutes.Any(route => url.EndsWith(route, StringComparison.Ordinal)),
			because: "resolve-only may only read the site");
		_localizer.DidNotReceiveWithAnyArgs().Write(default!, default!, default!);
	}

	/// <summary>Runs resolve-only through the MCP tool, checks that nothing was written, and returns the answer as a
	/// host receives it.</summary>
	private JsonElement Resolve(string? rows) {
		string[] filesBefore = [.. FileSystem.AllFiles];
		List<(string Id, string? Name)> recordsBefore = [.. _records];

		DataBindingDbExecutionResult result = Call(rows, resolveOnly: true);

		result.ExitCode.Should().Be(0, because: "the call has nothing to refuse: "
			+ string.Join(" | ", result.Output.Select(message => message.Value)));
		AssertNothingWritten();
		_records.Should().Equal(recordsBefore, because: "resolve-only adds no record");
		FileSystem.AllFiles.Should().Equal(filesBefore, because: "resolve-only writes no package folder");
		return ToWire(result);
	}

	private static JsonElement ToWire(DataBindingDbExecutionResult result) =>
		JsonDocument.Parse(JsonSerializer.Serialize(result with { CorrelationId = null },
			BindingsModule.CreateMcpSerializerOptions())).RootElement;

	private static JsonElement Row(JsonElement answer, int index) => answer.GetProperty("rows-resolved")[index];

	private static string[] Columns(JsonElement answer) =>
		[.. answer.GetProperty("columns").EnumerateArray().Select(column => column.GetString()!)];

	private static string[] Fields(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];

	private static string RowsJson(params (string? Id, string? Name)[] rows) =>
		JsonSerializer.Serialize(rows.Select(row => {
			Dictionary<string, string> values = [];
			if (row.Id is not null) {
				values["Id"] = row.Id;
			}
			if (row.Name is not null) {
				values["Name"] = row.Name;
			}
			return new { values };
		}));

	#endregion

	[Test]
	[Description("A new row without an Id is reported as create with id null - present on the wire although the MCP serializer drops nulls - because the real call would generate the id; one with an Id keeps it.")]
	public void ResolveOnly_Should_Answer_Create_With_The_Sent_Id_Or_Null() {
		// Arrange
		string rows = RowsJson((null, "New"), (IdA, "Other"));

		// Act
		JsonElement answer = Resolve(rows);

		// Assert
		Fields(Row(answer, 0)).Should().Equal(["index", "action", "id"],
			because: "a created row has no match to describe, and its null id is still written");
		Row(answer, 0).GetProperty("action").GetString().Should().Be("create", because: "no record matches");
		Row(answer, 0).GetProperty("id").ValueKind.Should().Be(JsonValueKind.Null,
			because: "an id clio made up here would not be the one the real call makes");
		Row(answer, 1).GetProperty("id").GetString().Should().Be(IdA, because: "the real call inserts the sent id");
		Row(answer, 1).GetProperty("index").GetInt32().Should().Be(1, because: "entries follow the request");
	}

	[Test]
	[Description("A row whose Name the site has, in any letter case, is reported as bound to that record by name.")]
	public void ResolveOnly_Should_Answer_A_Name_Match() {
		// Arrange
		_records.Add((IdA, "Open"));

		// Act
		JsonElement row = Row(Resolve(RowsJson((null, "OPEN"))), 0);

		// Assert
		Fields(row).Should().Equal(["index", "action", "id", "matched-by"],
			because: "one unambiguous match has nothing more to say");
		row.GetProperty("action").GetString().Should().Be("bind-existing", because: "the record exists");
		row.GetProperty("id").GetString().Should().Be(IdA, because: "the binding gets the record's id");
		row.GetProperty("matched-by").GetString().Should().Be("name", because: "the Name matched");
	}

	[Test]
	[Description("A row whose Name is new but whose Id the site has is reported as bound by id; the id text is the one sent, as the real call answers it.")]
	public void ResolveOnly_Should_Answer_An_Id_Match() {
		// Arrange
		_records.Add((IdA, "Open"));
		string sent = IdA.ToUpperInvariant();

		// Act
		JsonElement row = Row(Resolve(RowsJson((sent, "Renamed"))), 0);

		// Assert
		row.GetProperty("action").GetString().Should().Be("bind-existing", because: "the record exists");
		row.GetProperty("matched-by").GetString().Should().Be("id", because: "the Name matched nothing, the Id did");
		row.GetProperty("id").GetString().Should().Be(sent, because: "the real call answers the id as it was sent");
		row.TryGetProperty("matched-row", out _).Should().BeFalse(because: "it matched a record of the site");
	}

	[Test]
	[Description("A sent Id is reported as requested-id only when the Name matched a different record; the same GUID in another notation is the same record.")]
	public void ResolveOnly_Should_Answer_The_Requested_Id_Only_When_The_Name_Matched_Another_Record() {
		// Arrange
		_records.Add((IdA, "Open"));

		// Act
		JsonElement answer = Resolve(RowsJson((IdB, "Open"), ("{" + IdA.ToUpperInvariant() + "}", "Open")));

		// Assert
		Row(answer, 0).GetProperty("id").GetString().Should().Be(IdA, because: "the Name decides before the Id");
		Row(answer, 0).GetProperty("requested-id").GetString().Should().Be(IdB, because: "the sent id is not used");
		Row(answer, 1).TryGetProperty("requested-id", out _).Should().BeFalse(because: "it is the matched record's own id");
	}

	[Test]
	[Description("A row with the Name of an earlier created row matches that row: matched-row names it, and id is that row's Id, or null when it sent none.")]
	public void ResolveOnly_Should_Match_An_Earlier_Created_Row_By_Name() {
		// Arrange
		string rows = RowsJson((null, "New"), (IdB, "new"), (IdA, "Done"), (null, "Done"));

		// Act
		JsonElement answer = Resolve(rows);

		// Assert
		Row(answer, 1).GetProperty("action").GetString().Should().Be("bind-existing", because: "row 0 exists by then");
		Row(answer, 1).GetProperty("matched-by").GetString().Should().Be("name", because: "the Names are equal");
		Row(answer, 1).GetProperty("matched-row").GetInt32().Should().Be(0, because: "the match is a row, not a record");
		Row(answer, 1).GetProperty("id").ValueKind.Should().Be(JsonValueKind.Null, because: "row 0 sent no Id");
		Row(answer, 1).GetProperty("requested-id").GetString().Should().Be(IdB, because: "its own id is not used");
		Row(answer, 3).GetProperty("matched-row").GetInt32().Should().Be(2, because: "row 2 has that Name");
		Row(answer, 3).GetProperty("id").GetString().Should().Be(IdA, because: "row 2 sent that Id");
	}

	[Test]
	[Description("A row whose Id an earlier row creates matches that row by id, whatever the notation of the GUID, because the record exists by then in the real call.")]
	public void ResolveOnly_Should_Match_An_Earlier_Created_Row_By_Id() {
		// Act
		JsonElement row = Row(Resolve(RowsJson((IdA, "New"), ("{" + IdA.ToUpperInvariant() + "}", "Other"))), 1);

		// Assert
		row.GetProperty("action").GetString().Should().Be("bind-existing", because: "row 0 creates that record first");
		row.GetProperty("matched-by").GetString().Should().Be("id", because: "the Ids are equal");
		row.GetProperty("matched-row").GetInt32().Should().Be(0, because: "the record is the one row 0 creates");
		SameGuid(row.GetProperty("id").GetString(), IdA).Should().BeTrue(because: "it is row 0's id");
	}

	[Test]
	[Description("An earlier row bound by its Id lends its Name to later rows, as in the real call: the later row matches it by name and gets the record's id. A row repeating a Name the site has still matches the record.")]
	public void ResolveOnly_Should_Match_An_Earlier_Bound_Row_By_Name() {
		// Arrange
		_records.AddRange([(IdA, "Open"), (IdB, "Closed")]);

		// Act
		JsonElement answer = Resolve(RowsJson((IdA, "Renamed"), (null, "Renamed"), (null, "Closed"), (null, "Closed")));

		// Assert
		Row(answer, 1).GetProperty("matched-row").GetInt32().Should().Be(0, because: "no record has that Name, row 0 does");
		Row(answer, 1).GetProperty("id").GetString().Should().Be(IdA, because: "row 0 ends up with that record");
		Row(answer, 3).GetProperty("id").GetString().Should().Be(IdB, because: "the record matches both rows");
		Row(answer, 3).TryGetProperty("matched-row", out _).Should().BeFalse(because: "the match is a record of the site");
	}

	[TestCase(2, 2)]
	[TestCase(10, 10)]
	[TestCase(12, 10)]
	[Description("A Name several records carry is answered with the candidates in read order, at most ten, and their uncapped count; the id is the first one read.")]
	public void ResolveOnly_Should_Answer_The_Candidates_Of_An_Ambiguous_Name(int records, int listed) {
		// Arrange
		string[] ids = [.. Enumerable.Range(1, records).Select(index => $"eeeeeeee-0000-0000-0000-{index:D12}")];
		_records.AddRange(ids.Select((id, index) => (id, (string?)(index % 2 == 0 ? "Open" : "OPEN"))));

		// Act
		JsonElement row = Row(Resolve(RowsJson((null, "Open"))), 0);

		// Assert
		row.GetProperty("id").GetString().Should().Be(ids[0], because: "the first record read wins");
		row.GetProperty("name-candidates").EnumerateArray().Select(id => id.GetString()).Should().Equal(ids.Take(listed),
			because: "the names are compared as the real call compares them, and the list is capped");
		row.GetProperty("name-candidate-count").GetInt32().Should().Be(records, because: "the count is not capped");
	}

	[TestCase(9999, false)]
	[TestCase(10000, true)]
	[Description("names-incomplete is answered only when the name read returned as many rows as it asked for.")]
	public void ResolveOnly_Should_Say_When_The_Name_Read_Hit_Its_Limit(int records, bool incomplete) {
		// Arrange
		_records.AddRange(Enumerable.Range(1, records)
			.Select(index => ($"eeeeeeee-0000-0000-0000-{index:D12}", (string?)$"Name {index}")));

		// Act
		JsonElement answer = Resolve(RowsJson((null, "New")));

		// Assert
		answer.TryGetProperty("names-incomplete", out JsonElement flag).Should().Be(incomplete,
			because: "the field is there only when a match may be missing");
		if (incomplete) {
			flag.GetBoolean().Should().BeTrue(because: "the field is only ever true");
		}
	}

	[Test]
	[Description("localized-columns names the cultures, as the site spells them, and the columns the call would write, on a created and on a matched row, without the texts; a row without translations has none.")]
	public void ResolveOnly_Should_Answer_The_Localized_Columns_Without_Their_Texts() {
		// Arrange
		_records.Add((IdA, "Open"));
		_localizer.Validate(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<IReadOnlyList<DataBindingSchemaColumn>>(),
				Arg.Any<IReadOnlyList<DataBindingRowLocalization>>())
			.Returns(new DataBindingLocalizationPlan("en-US",
				new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["uk-ua"] = "uk-UA" }));
		const string rows = """
			[{"values":{"Name":"Open"},"localizations":{"uk-ua":{"Name":"Vidkryto","Description":"Opys"}}},
			 {"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"Nove"}}},
			 {"values":{"Name":"Plain"}}]
			""";

		// Act
		JsonElement answer = Resolve(rows);

		// Assert
		Row(answer, 0).GetProperty("localized-columns").GetRawText().Should().Be("""{"uk-UA":["Name","Description"]}""",
			because: "a matched record gets its translations written too");
		Row(answer, 1).GetProperty("localized-columns").GetRawText().Should().Be("""{"uk-UA":["Name"]}""",
			because: "a created record gets them as well");
		Row(answer, 2).TryGetProperty("localized-columns", out _).Should().BeFalse(because: "it asks for none");
		Columns(answer).Should().BeEquivalentTo(["Id", "Name", "Description"],
			because: "a localized column ships with the binding");
		answer.GetRawText().Should().NotContainAny(["Vidkryto", "Opys", "Nove"], because: "the texts are never answered");
	}

	[Test]
	[Description("For a binding that does not exist the answer says so and omits its uid and its row count.")]
	public void ResolveOnly_Should_Describe_A_New_Binding() {
		// Act
		JsonElement answer = Resolve("""[{"values":{"Name":"New","Description":"d"}}]""");

		// Assert
		answer.GetProperty("resolve-only").GetBoolean().Should().BeTrue(because: "a host must tell it from a real answer");
		answer.GetProperty("binding-exists").GetBoolean().Should().BeFalse(because: "the package has no such binding");
		answer.GetProperty("binding-name").GetString().Should().Be("B", because: "the answer names the binding");
		answer.GetProperty("package-name").GetString().Should().Be(PackageName, because: "and its package");
		answer.GetProperty("schema-name").GetString().Should().Be(SchemaName, because: "and its schema");
		Columns(answer).Should().BeEquivalentTo(["Id", "Name", "Description"],
			because: "a new binding ships the key and the columns the rows name");
		Fields(answer).Should().NotContain(
			["binding-uid", "rows-already-bound", "rows-created", "rows-skipped", "names-incomplete", "error-code"],
			because: "there is nothing to say about them, and nothing was created or skipped");
	}

	[Test]
	[Description("For an existing binding the answer carries its uid, how many rows it already holds and the columns a save would keep.")]
	public void ResolveOnly_Should_Describe_An_Existing_Binding() {
		// Arrange
		_bindingExists = true;
		_boundRows = 12;

		// Act
		JsonElement answer = Resolve("""[{"values":{"Description":"d"}}]""");

		// Assert
		answer.GetProperty("binding-exists").GetBoolean().Should().BeTrue(because: "the package has it");
		answer.GetProperty("binding-uid").GetGuid().Should().Be(BindingUId, because: "the save would update this one");
		answer.GetProperty("rows-already-bound").GetInt32().Should().Be(12, because: "the binding holds twelve rows");
		Columns(answer).Should().BeEquivalentTo(["Id", "Name", "Description"],
			because: "a save keeps the stored Name column and adds the one the row names");
	}

	[Test]
	[Description("A call without rows resolves the binding and answers an empty row list.")]
	public void ResolveOnly_Should_Answer_No_Rows_For_A_Call_Without_Rows() {
		// Act
		JsonElement answer = Resolve(rows: null);

		// Assert
		answer.GetProperty("rows-resolved").GetArrayLength().Should().Be(0, because: "one entry per requested row");
	}

	[Test]
	[Description("A SysSettingsValue row, whose schema has no Name column, is matched by its Id only.")]
	public void ResolveOnly_Should_Match_A_Setting_Value_Row_By_Id() {
		// Arrange
		_schemaName = "SysSettingsValue";
		_schemaColumns = SettingValueColumns;
		_records.Add((IdA, null));

		// Act
		JsonElement answer = Resolve(
			$$$"""[{"values":{"Id":"{{{IdA}}}","TextValue":"x"}},{"values":{"SysSettings":"{{{IdB}}}","TextValue":"y"}}]""");

		// Assert
		Row(answer, 0).GetProperty("matched-by").GetString().Should().Be("id", because: "the record exists");
		Row(answer, 1).GetProperty("action").GetString().Should().Be("create",
			because: "a row without an Id of a schema without a Name cannot match");
	}

	[Test]
	[Description("No value of a row reaches the answer or the log; the log says once that nothing was written and how to run the call.")]
	public void ResolveOnly_Should_Keep_Row_Values_Out_Of_The_Answer_And_The_Log() {
		// Arrange
		_records.Add((IdA, "Secret-Existing"));
		const string rows = """[{"values":{"Name":"Secret-Existing","Description":"Secret-D1"}},{"values":{"Name":"Secret-New","Description":"Secret-D2"}}]""";

		// Act
		JsonElement answer = Resolve(rows);

		// Assert
		answer.GetRawText().Should().NotContain("Secret-", because: "the approval card must not receive record values");
		string[] log = [.. answer.GetProperty("execution-log-messages").EnumerateArray().Select(message => message.GetRawText())];
		log.Should().ContainSingle(because: "one line says it all")
			.Which.Should().Contain("nothing was written").And.Contain("without resolve-only",
				because: "the caller must know how to run the real call");
	}

	[TestCase("""[{"values":{"Photo":"AAAA"}}]""", "is binary")]
	[Description("A refused row is refused by resolve-only with the real call's message and error code.")]
	public void ResolveOnly_Should_Refuse_Rows_As_The_Real_Call_Does(string rows, string reason) {
		// Act & Assert
		AssertSameRefusal(reason, resolveOnly => Call(rows, resolveOnly));
	}

	[TestCase("""[{"values":{"Name":"New"},"Description":"Outside"}]""", "item #1 has unknown key 'Description'")]
	[TestCase("""[{"values":{"Name":"New"}},{"values":{"Name":"Next"},"localisations":{"uk-UA":{"Name":"Нове"}},"Id":"x"}]""",
		"item #2 has unknown keys 'localisations', 'Id'")]
	[TestCase("""[{"Name":"New"}]""", "item #1 must be an object with a 'values' object")]
	[TestCase("""[{"values":{"Name":"New"}},{"values":{"Name":"A","Name":"B"}}]""", "item #2 repeats a key")]
	[TestCase("""[{"values":{"Name":"A"},"values":{"Name":"B"}}]""", "item #1 repeats a key")]
	[TestCase("""[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"A","Name":"B"}}}]""", "item #1 repeats a key")]
	[TestCase("not json", "--rows must contain valid JSON")]
	[TestCase("""{"values":{"Name":"New"}}""", "--rows must be a JSON array")]
	[TestCase("""[{"values":{"Name":"New"},"localizations":"uk-UA"}]""", "'localizations' must be a JSON object")]
	[TestCase("""[{"values":{"Name":"New"},"localizations":{"uk-UA":"x"}}]""", "'localizations' entry 'uk-UA' must be")]
	[TestCase("""[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":1}}}]""", "must be a string")]
	[Description("Rows that do not have the documented shape, an unknown key next to 'values' included, are refused with error-code argument before the site is asked anything, by the real call and by resolve-only.")]
	public void Create_Should_Refuse_A_Wrong_Rows_Shape_As_An_Argument_Before_Any_Request(string rows, string reason) {
		// Act
		DataBindingDbExecutionResult real = Call(rows, resolveOnly: null);
		DataBindingDbExecutionResult resolved = Call(rows, resolveOnly: true);

		// Assert
		real.ExitCode.Should().Be(1, because: "a part of a row clio cannot read must fail the call, not vanish from the binding");
		real.ErrorCode.Should().Be("argument", because: "the caller sent a wrong argument and can branch on the code");
		string.Join(" ", real.Output.Select(message => message.Value)).Should().Contain(reason,
			because: "the caller must learn which part of the argument to correct");
		ToWire(resolved).GetRawText().Should().Be(ToWire(real).GetRawText(),
			because: "a resolve-only refusal is the real call's own");
		_client.ReceivedCalls().Should().BeEmpty(because: "the refusal needs nothing from the site");
	}

	[TestCase("""[{"values":{"Name":"A","Name":"B"}}]""")]
	[TestCase("""[{"values":{"Name":"A"},"values":{"Name":"B"}}]""")]
	[TestCase("""[{"values":{"Name":"New"},"localizations":{"uk-UA":{"Name":"A","Name":"B"}}}]""")]
	[Description("A repeated key is refused in the words of the other row refusals: the expected shape and no runtime exception text.")]
	public void Create_Should_Refuse_A_Repeated_Key_With_The_Expected_Shape(string rows) {
		// Act
		DataBindingDbExecutionResult real = Call(rows, resolveOnly: null);
		DataBindingDbExecutionResult resolved = Call(rows, resolveOnly: true);

		// Assert
		real.ErrorCode.Should().Be("argument", because: "a repeated key is a wrong argument the caller can branch on");
		string message = string.Join(" ", real.Output.Select(output => output.Value));
		message.Should().Contain(
			"--rows item #1 repeats a key. Send each key once. An item takes only 'values', which holds every column value, "
			+ "and an optional 'localizations', for example [{\"values\":{\"Name\":\"Row\"}}]. Nothing was written.",
			because: "the caller needs the rule and the shape, as the other row refusals give them");
		message.Should().NotContain("An item with the same key", because: "runtime exception text means nothing to the caller")
			.And.NotContain("Parameter 'key'", because: "runtime exception text means nothing to the caller");
		ToWire(resolved).GetRawText().Should().Be(ToWire(real).GetRawText(),
			because: "a resolve-only refusal is the real call's own");
		_client.ReceivedCalls().Should().BeEmpty(because: "a refused row must not reach the site");
	}

	[Test]
	[Description("An unknown package, an unbound update mark, a secret setting value and a refused translation are refused by resolve-only exactly as the real call refuses them.")]
	public void ResolveOnly_Should_Refuse_What_The_Real_Call_Refuses() {
		// Arrange
		string rows = RowsJson((null, "New"));

		// Act & Assert
		AssertSameRefusal("NoSuchPkg", resolveOnly => Call(rows, resolveOnly, package: "NoSuchPkg"));
		AssertSameRefusal("Description", resolveOnly => Call(rows, resolveOnly, forceUpdate: ["Description"]));
		_schemaName = "SysSettingsValue";
		_schemaColumns = SettingValueColumns;
		_settingIsSecret = true;
		AssertSameRefusal("UsrApiKey", resolveOnly =>
			Call($$$"""[{"values":{"SysSettings":"{{{IdB}}}","TextValue":"x"}}]""", resolveOnly));
		ResetSite();
		_localizer.Validate(default!, default, default!, default!)
			.ThrowsForAnyArgs(new InvalidOperationException("Localizations were refused and nothing was written: de-DE"));
		AssertSameRefusal("de-DE", resolveOnly => Call(rows, resolveOnly));
	}

	private void AssertSameRefusal(string reason, Func<bool?, DataBindingDbExecutionResult> call) {
		DataBindingDbExecutionResult real = call(null);
		string realAnswer = ToWire(real).GetRawText();
		string resolvedAnswer = ToWire(call(true)).GetRawText();

		real.ExitCode.Should().Be(1, because: $"the real call refuses this request ({reason})");
		string.Join(" ", real.Output.Select(message => message.Value)).Should().Contain(reason,
			because: "the refusal under test must be the one that fired");
		resolvedAnswer.Should().Be(realAnswer, because: "a resolve-only refusal is the real call's own");
		AssertNothingWritten();
	}

	[Test]
	[Description("refresh with resolve-only is refused with error-code argument before the site is asked anything.")]
	public void ResolveOnly_Should_Refuse_Refresh_Before_Any_Request() {
		// Arrange
		_bindingExists = true;
		_boundRows = 1;

		// Act
		DataBindingDbExecutionResult result = Call(rows: null, resolveOnly: true, refresh: true);

		// Assert
		result.ExitCode.Should().Be(1, because: "a refresh has no rows to resolve");
		result.ErrorCode.Should().Be("argument", because: "the two arguments do not go together");
		_client.ReceivedCalls().Should().BeEmpty(because: "the refusal needs nothing from the site");
	}

	[TestCase(null)]
	[TestCase(false)]
	[Description("Without resolve-only, or with false, the call is the real one: it inserts, saves, keeps its messages and answers none of the resolve-only fields.")]
	public void Create_Should_Run_For_Real_Unless_ResolveOnly_Is_True(bool? resolveOnly) {
		// Arrange
		_records.Add((IdA, "Open"));

		// Act
		DataBindingDbExecutionResult result = Call(RowsJson((IdB, "New"), (null, "Open")), resolveOnly);

		// Assert
		result.ExitCode.Should().Be(0, because: "the call is valid");
		PostedUrls().Should().Contain(["http://localhost/InsertQuery", "http://localhost/SaveSchema"],
			because: "the real call writes");
		JsonElement answer = ToWire(result);
		Fields(answer).Should().BeEquivalentTo(
			["exit-code", "execution-log-messages", "binding-name", "package-name", "schema-name", "binding-uid", "columns",
				"rows-created", "rows-skipped"],
			because: "the resolve-only fields are not part of a real answer");
		answer.GetProperty("rows-created").GetRawText().Should().Be(
			$$$"""[{"id":"{{{IdB}}}","values":{"Id":"{{{IdB}}}","Name":"New"},"index":0}]""",
			because: "only index is new on a created row");
		answer.GetProperty("rows-skipped").GetRawText().Should().Be(
			$$$"""[{"id":"{{{IdA}}}","matched-by":"name","values":{"Name":"Open","Id":"{{{IdA}}}"},"index":1}]""",
			because: "only index is new on a skipped row");
		result.Output.Select(message => message.Value?.ToString()).Should().Equal(
			[$"Created row: {IdB} (Name=New)", $"Skipped existing row: {IdA} (Name=Open)", "Done"],
			because: "the messages stay as they were");
	}

	[Test]
	[Description("The real call answers each created and skipped row with its position in the request, also when they are mixed and when two rows share a Name.")]
	public void Create_Should_Answer_The_Request_Position_Of_Every_Row() {
		// Arrange
		_records.Add((IdA, "Open"));

		// Act
		DataBindingDbExecutionResult result =
			Call(RowsJson((null, "Open"), (null, "New"), (null, "new"), (IdB, "Done")), resolveOnly: null);

		// Assert
		result.RowsCreated!.Select(row => row.Index).Should().Equal([1, 3], because: "rows 1 and 3 were inserted");
		result.RowsSkipped!.Select(row => row.Index).Should().Equal([0, 2],
			because: "row 0 matched a record and row 2 the Name of row 1");
		result.RowsSkipped![1].Id.Should().Be(result.RowsCreated![0].Id, because: "row 2 is bound to what row 1 created");
	}

	[Test]
	[Description("A row that comes from a path without request rows omits index instead of answering 0.")]
	public void Row_Without_A_Request_Position_Should_Omit_Index() {
		// Arrange
		DataBindingDbRow row = new(IdA, null, new Dictionary<string, string?>());

		// Act
		string json = JsonSerializer.Serialize(row, BindingsModule.CreateMcpSerializerOptions());

		// Assert
		json.Should().NotContain("index", because: "0 would claim the first row of the request");
	}

	[TestCase("Contact", "delivers schema 'Contact', not 'UsrStatus'")]
	[TestCase("", "did not report which entity schema it delivers")]
	[TestCase(null, "did not report which entity schema it delivers")]
	[Description("A binding that holds records of another schema, or whose schema the site does not report, is refused before any write in both modes; saving it would bind ids of one table as records of another.")]
	public void Call_Should_Refuse_A_Binding_Of_Another_Schema(string? storedSchema, string reason) {
		// Arrange
		_bindingExists = true;
		_boundRows = 12;
		_storedSchemaName = storedSchema;

		// Act & Assert
		AssertSameRefusal(reason, resolveOnly => Call(RowsJson((null, "New")), resolveOnly));
	}

	[Test]
	[Description("The schema of an existing binding is compared ignoring case, so a call that spells it differently still goes through.")]
	public void Call_Should_Accept_The_Bindings_Own_Schema_In_Another_Case() {
		// Arrange
		_bindingExists = true;
		_storedSchemaName = SchemaName.ToUpperInvariant();

		// Act
		JsonElement answer = Resolve(RowsJson((null, "New")));

		// Assert
		answer.GetProperty("binding-exists").GetBoolean().Should().BeTrue(because: "it is the same schema");
	}

	[Test]
	[Description("When a row's Name matches record A and its Id matches record B, both modes bind A by name: the Name decides first.")]
	public void Name_Should_Win_Over_Id_When_Both_Match_A_Record() {
		// Arrange
		_records.AddRange([(IdA, "Open"), (IdB, "Closed")]);
		string rows = RowsJson((IdB, "Open"));

		// Act
		JsonElement resolved = Row(Resolve(rows), 0);
		DataBindingDbExecutionResult real = Call(rows, resolveOnly: null);

		// Assert
		resolved.GetProperty("id").GetString().Should().Be(IdA, because: "record A has the Name");
		resolved.GetProperty("matched-by").GetString().Should().Be("name", because: "the Name is compared before the Id");
		resolved.GetProperty("requested-id").GetString().Should().Be(IdB, because: "the sent Id names another record");
		DataBindingDbRow skipped = real.RowsSkipped.Should().ContainSingle(because: "the record exists").Which;
		skipped.Id.Should().Be(IdA, because: "the real call decides as resolve-only said");
		skipped.MatchedBy.Should().Be("name", because: "the Name is compared before the Id");
	}

	private const string DroppedWarning =
		"Schema 'UsrStatus' no longer has column(s) 'Gone' that the binding stores; they were dropped from the binding.";
	private const string KeysWarning =
		"Data binding 'B' of package 'TestPkg' stores key column(s) Gone that this save no longer delivers, so it now keys on Id. Its 'update on install' marks are kept.";
	private const string ClearedWarning =
		"Binding 'B' no longer updates column(s) 'Name' on install: force-update-columns cleared their 'update on install' mark, so an install keeps the target's value of them.";
	private const string BinaryWarning =
		"Could not read whether binary column 'Photo' of schema 'UsrStatus' is a File or a Binary column from the designer schema; it is bound as Binary.";

	private string[] WarningsOfACallThatChangesTheBinding(bool resolveOnly, bool setMarks = true) {
		_bindingExists = true;
		_designerKnowsBinaryType = false;
		_savedColumns = Rows([
			new { ColumnUId = NamedColumns[0].UId, ColumnName = "Id", IsKey = false, IsForceUpdate = false },
			new { ColumnUId = NamedColumns[1].UId, ColumnName = "Name", IsKey = false, IsForceUpdate = true },
			new { ColumnUId = IdC, ColumnName = "Gone", IsKey = true, IsForceUpdate = false }
		]);
		DataBindingDbExecutionResult result = Call("""[{"values":{"Name":"New","Photo":null}}]""", resolveOnly,
			forceUpdate: setMarks ? [""] : null);
		result.ExitCode.Should().Be(0, because: "the call is valid: "
			+ string.Join(" | ", result.Output.Select(message => message.Value)));
		return [.. result.Output.OfType<WarningMessage>().Select(message => $"{message.Value}")];
	}

	[Test]
	[Description("The warnings of a resolve-only answer say what the real call would do, because nothing was dropped, cleared or bound.")]
	public void ResolveOnly_Warnings_Should_Say_What_The_Call_Would_Do() {
		// Act
		string[] warnings = WarningsOfACallThatChangesTheBinding(resolveOnly: true);

		// Assert
		AssertNothingWritten();
		warnings.Should().HaveCount(4, because: "each change of the binding is still announced");
		warnings.Should().OnlyContain(warning => warning.Contains("the real call would"),
			because: "a warning must not claim a change that did not happen");
		string.Join(" ", warnings).Should().NotContainAny(
			["were dropped", "cleared their", "no longer updates", "now keys on", "it is bound"],
			because: "those words report a change that was made");
		string.Join(" ", warnings).Should().ContainAll(["'Gone'", "'Name'", "'Photo'"],
			because: "the reader must still learn which columns");
	}

	[Test]
	[Description("The warnings of the real call keep their text.")]
	public void Create_Warnings_Should_Keep_Their_Text() {
		// Act
		string[] warnings = WarningsOfACallThatChangesTheBinding(resolveOnly: false);

		// Assert
		warnings.Should().BeEquivalentTo([DroppedWarning, KeysWarning, ClearedWarning, BinaryWarning],
			because: "only the resolve-only answer is worded differently");
	}

	[Test]
	[Description("Without force-update-columns the save itself reads the stored keys, so resolve-only has to announce the lost key column on its own.")]
	public void ResolveOnly_Should_Announce_A_Lost_Key_When_No_Marks_Are_Sent() {
		// Act
		string[] resolved = WarningsOfACallThatChangesTheBinding(resolveOnly: true, setMarks: false);
		AssertNothingWritten();
		string[] real = WarningsOfACallThatChangesTheBinding(resolveOnly: false, setMarks: false);

		// Assert
		real.Should().BeEquivalentTo([DroppedWarning, KeysWarning, BinaryWarning],
			because: "the real call warns about the key column it can no longer deliver, once");
		resolved.Should().HaveCount(real.Length, because: "resolve-only announces every change of the real call");
		resolved.Should().ContainSingle(warning => warning.Contains("it would key on Id", StringComparison.Ordinal),
			because: "the person who approves the call must learn that its key changes");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A real create answers the uid, the schema and the columns of the binding it saved, for a new and for an existing binding.")]
	public void Create_Should_Answer_The_Saved_Binding(bool exists) {
		// Arrange
		_bindingExists = exists;

		// Act
		JsonElement answer = ToWire(Call("""[{"values":{"Description":"d"}}]""", resolveOnly: null));

		// Assert
		answer.GetProperty("binding-uid").GetString().Should().Be(_savedBindingUId, because: "it is the saved binding");
		answer.GetProperty("schema-name").GetString().Should().Be(SchemaName, because: "it is the binding's schema");
		string[] expected = exists ? ["Id", "Name", "Description"] : ["Id", "Description"];
		Columns(answer).Should().BeEquivalentTo(expected, because: "those columns were saved and read back");
	}

	[Test]
	[Description("A refresh answers the uid, the schema and the columns of the binding it saved again.")]
	public void Refresh_Should_Answer_The_Saved_Binding() {
		// Arrange
		_bindingExists = true;
		_boundRows = 1;
		_records.Add(("dddddddd-0000-0000-0000-000000000000", "Bound 0"));

		// Act
		DataBindingDbExecutionResult result = Call(rows: null, resolveOnly: null, refresh: true);

		// Assert
		result.ExitCode.Should().Be(0, because: "the bound row is alive: "
			+ string.Join(" | ", result.Output.Select(message => message.Value)));
		JsonElement answer = ToWire(result);
		answer.GetProperty("binding-uid").GetGuid().Should().Be(BindingUId, because: "the binding keeps its uid");
		answer.GetProperty("schema-name").GetString().Should().Be(SchemaName, because: "it is the binding's schema");
		Columns(answer).Should().BeEquivalentTo(["Id", "Name"], because: "a refresh keeps the stored columns");
	}

	[TestCase("""[{"values":{"Name":"New"},"Description":"Outside"}]""")]
	[TestCase("not json")]
	[Description("A refresh given rows of a wrong shape says that it takes no rows, not how to correct them, and saves nothing.")]
	public void Refresh_Should_Refuse_Rows_Without_Checking_Their_Shape(string rows) {
		// Arrange
		_bindingExists = true;
		_boundRows = 1;
		_records.Add(("dddddddd-0000-0000-0000-000000000000", "Bound 0"));

		// Act
		DataBindingDbExecutionResult result = Call(rows, resolveOnly: null, refresh: true);

		// Assert
		result.ExitCode.Should().Be(1, because: "a refresh saves the rows the binding already stores");
		string.Join(" ", result.Output.Select(message => message.Value)).Should().Contain("cannot be combined with --rows",
			because: "correcting the shape would only lead the caller to this refusal");
		AssertNothingWritten();
	}

	private static IEnumerable<TestCaseData> ParityInputs() {
		yield return new TestCaseData(RowsJson((null, "New"), (null, "Open"), (IdC, "Third"))).SetName("Parity_Mixed");
		yield return new TestCaseData(RowsJson((null, "New"), (null, "NEW"), (IdC, "new"))).SetName("Parity_SameName");
		yield return new TestCaseData(RowsJson((IdC, "New"), ("{" + IdC.ToUpperInvariant() + "}", "Other"), (null, "Other")))
			.SetName("Parity_SameIdInAnotherNotation");
		yield return new TestCaseData(RowsJson((IdA, "Renamed"), (null, "Renamed"), (IdB, "Open"))).SetName("Parity_BoundById");
		yield return new TestCaseData(RowsJson((IdA.ToUpperInvariant(), null), (IdC, null), (IdC, null))).SetName("Parity_NoName");
		yield return new TestCaseData(RowsJson(("", "Blank"), (null, ""), (IdC, ""), (null, " Open"))).SetName("Parity_BlankIdAndName");
		yield return new TestCaseData(RowsJson((null, "Twice"), (IdB, "Twice"))).SetName("Parity_AmbiguousName");
	}

	[TestCaseSource(nameof(ParityInputs))]
	[Description("resolve-only and the real call take the same decision for every row: same index, id and matched-by; the id of a row the real call generates one for is null.")]
	public void ResolveOnly_Should_Decide_As_The_Real_Call_Does(string rows) {
		// Arrange
		_records.AddRange([(IdA, "Open"), (IdB, "Twice"), ("ffffffff-0000-0000-0000-000000000001", "Twice"), (
			"ffffffff-0000-0000-0000-000000000002", " ")]);
		HashSet<string> knownIds = new([IdA, IdB, IdC, .. _records.Select(record => record.Id)], StringComparer.OrdinalIgnoreCase);

		// Act
		JsonElement resolved = Resolve(rows);
		DataBindingDbExecutionResult real = Call(rows, resolveOnly: false);

		// Assert
		real.ExitCode.Should().Be(0, because: "the fake site refuses a duplicate key, so a wrong decision fails here");
		var expected = real.RowsCreated!.Concat(real.RowsSkipped!).OrderBy(row => row.Index)
			.Select(row => (row.Index, (string?)(knownIds.Contains(Guid.Parse(row.Id).ToString()) ? row.Id : null), row.MatchedBy));
		resolved.GetProperty("rows-resolved").EnumerateArray()
			.Select(row => ((int?)row.GetProperty("index").GetInt32(), row.GetProperty("id").GetString(),
				row.TryGetProperty("matched-by", out JsonElement by) ? by.GetString() : null))
			.Should().Equal(expected, because: "both run one decision");
	}

	[Test]
	[Description("The contract documents resolve-only and its answer, comes back whole within the inline budget, and warns that the answer is a snapshot and an ambiguous name may resolve differently.")]
	public void Contract_Should_Document_ResolveOnly_Within_The_Inline_Budget() {
		// Act
		ToolContractGetResponse reply = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([CreateDataBindingDbTool.CreateDataBindingDbToolName]));
		int bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(reply));

		// Assert
		ToolContractDefinition contract = reply.Tools!.Single();
		contract.Detail.Should().BeNull(because: "a cut contract would drop the field texts");
		bytes.Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: $"the reply is {bytes} bytes and must arrive inline");
		TestContext.Out.WriteLine($"create-data-binding-db contract reply: {bytes} bytes");
		contract.Description.Should().Contain("resolve-only=true writes nothing").And.Contain("a snapshot")
			.And.Contain("ambiguous Name", because: "a host reads the description before the arguments");
		contract.InputSchema.Required.Should().NotContain("resolve-only", because: "it is optional");
		contract.InputSchema.Properties.Single(field => field.Name == "resolve-only").Description.Should()
			.Contain("writes nothing").And.Contain("snapshot").And.Contain("another record",
				because: "a host must know what the answer is worth");
		contract.OutputContract.Fields.Select(field => field.Name).Should().Contain(
			["resolve-only", "binding-exists", "names-incomplete", "rows-already-bound", "rows-resolved", "columns", "schema-name", "binding-uid"],
			because: "every field resolve-only answers is documented");
		contract.OutputContract.Fields.Where(field => field.Name is "rows-created" or "rows-skipped").Should()
			.OnlyContain(field => field.Description.Contains("index"), because: "each real row says its request position");
	}

	[Test]
	[Description("The tool facts say a resolve-only=true call only reads, so a host does not ask for a change approval.")]
	public void Facts_Should_Say_ResolveOnly_Reads() {
		// Act
		McpToolFactsReader.TryGet(CreateDataBindingDbTool.CreateDataBindingDbToolName, out McpToolFacts facts);

		// Assert
		facts.Effect.Should().Be(McpToolEffect.Change, because: "the real call writes");
		facts.ByArgument.Should().ContainSingle(entry => entry.Argument == "resolve-only" && entry.Value == "true",
			because: "only exactly true is resolve-only").Which.Effect.Should().Be(McpToolEffect.Read,
			because: "resolve-only writes nothing");
	}
}
