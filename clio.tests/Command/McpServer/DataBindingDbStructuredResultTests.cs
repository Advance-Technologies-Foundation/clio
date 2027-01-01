using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The data-binding tools answer with what the command did as data (error-code, rows, schema) beside the unchanged log
/// messages, so a caller does not parse clio's sentences (row 93).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class DataBindingDbStructuredResultTests {

	private IDataBindingDbService _service = null!;
	private IToolCommandResolver _resolver = null!;

	[SetUp]
	public void SetUp() {
		ConsoleLogger.Instance.ClearMessages();
		_service = Substitute.For<IDataBindingDbService>();
		_resolver = Substitute.For<IToolCommandResolver>();
		_resolver.Resolve<CreateDataBindingDbCommand>(Arg.Any<CreateDataBindingDbOptions>())
			.Returns(_ => new CreateDataBindingDbCommand(_service, ConsoleLogger.Instance));
		_resolver.Resolve<ReadDataBindingDbCommand>(Arg.Any<ReadDataBindingDbOptions>())
			.Returns(_ => new ReadDataBindingDbCommand(_service, ConsoleLogger.Instance));
		_resolver.Resolve<DeleteDataBindingDbCommand>(Arg.Any<DeleteDataBindingDbOptions>())
			.Returns(_ => new DeleteDataBindingDbCommand(_service, ConsoleLogger.Instance));
		_resolver.Resolve<UpsertDataBindingRowDbCommand>(Arg.Any<UpsertDataBindingRowDbOptions>())
			.Returns(_ => new UpsertDataBindingRowDbCommand(_service, ConsoleLogger.Instance));
		_resolver.Resolve<RemoveDataBindingRowDbCommand>(Arg.Any<RemoveDataBindingRowDbOptions>())
			.Returns(_ => new RemoveDataBindingRowDbCommand(_service, ConsoleLogger.Instance));
	}

	[TearDown]
	public void TearDown() => ConsoleLogger.Instance.ClearMessages();

	[Test]
	[Description("create-data-binding-db answers the created and skipped rows as data, each skipped row with how it matched, and keeps its 'Created row' / 'Skipped existing row' messages.")]
	public void CreateDataBindingDb_Should_Answer_Created_And_Skipped_Rows_As_Data() {
		// Arrange
		_service.CreateBinding(Arg.Any<CreateDataBindingDbOptions>()).Returns(new DataBindingResult(
			"UsrStatusBinding",
			[new DataBindingCreatedRow("id-new", new Dictionary<string, string?> { ["Id"] = "id-new", ["Name"] = "Open" })],
			[
				new DataBindingCreatedRow("id-old", new Dictionary<string, string?> { ["Id"] = "id-old", ["Name"] = "Done" },
					DataBindingCreatedRow.MatchedByName),
				new DataBindingCreatedRow("id-kept", new Dictionary<string, string?> { ["Id"] = "id-kept" },
					DataBindingCreatedRow.MatchedById)
			],
			[]));
		CreateDataBindingDbTool tool = new(
			new CreateDataBindingDbCommand(_service, ConsoleLogger.Instance), ConsoleLogger.Instance, _resolver);

		// Act
		DataBindingDbExecutionResult result = tool.CreateDataBindingDb(
			new CreateDataBindingDbArgs("dev", "UsrPkg", "UsrStatus", RowsJson: "[]"));
		using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(result));

		// Assert
		result.ExitCode.Should().Be(0, because: "the service succeeded");
		result.ErrorCode.Should().BeNull(because: "a success carries no error code");
		result.BindingName.Should().Be("UsrStatusBinding", because: "the answer names the binding it saved");
		result.RowsCreated.Should().ContainSingle(row => row.Id == "id-new" && row.MatchedBy == null,
			because: "the inserted row is listed with its id");
		result.RowsSkipped!.Select(row => (row.Id, row.MatchedBy)).Should().Equal(
			[("id-old", "name"), ("id-kept", "id")],
			because: "each skipped row says whether its Name or its Id matched, in request order");
		json.RootElement.GetProperty("rows-skipped")[0].GetProperty("matched-by").GetString().Should().Be("name",
			because: "the wire names are the kebab-case ones the contract states");
		result.Output.Select(message => message.Value?.ToString()).Should().Contain(
			["Created row: id-new (Name=Open)", "Skipped existing row: id-old (Name=Done)"],
			because: "the log messages stay as they were");
	}

	[TestCase(DataBindingDbException.TranslationsFailedBindingSaved)]
	[TestCase(DataBindingDbException.TranslationsFailedBindingNotSaved)]
	[Description("A failed translation write answers its stable code and the ids of the rows the call inserted, and keeps its message.")]
	public void CreateDataBindingDb_Should_Answer_A_Translation_Failure_With_Its_Code_And_Created_Rows(string code) {
		// Arrange
		_service.CreateBinding(Arg.Any<CreateDataBindingDbOptions>())
			.Throws(new DataBindingDbException(code, "Translation write failed. Rows created by this call: a, b.",
				createdRowIds: ["a", "b"]));
		CreateDataBindingDbTool tool = new(
			new CreateDataBindingDbCommand(_service, ConsoleLogger.Instance), ConsoleLogger.Instance, _resolver);

		// Act
		DataBindingDbExecutionResult result = tool.CreateDataBindingDb(
			new CreateDataBindingDbArgs("dev", "UsrPkg", "UsrStatus", RowsJson: "[]"));

		// Assert
		result.ExitCode.Should().Be(1, because: "the call failed");
		result.ErrorCode.Should().Be(code, because: "the failure has a stable code");
		result.CreatedRowIds.Should().Equal(["a", "b"], because: "the caller must know which records are new");
		result.Output.Select(message => message.Value?.ToString()).Should().Contain(
			"Translation write failed. Rows created by this call: a, b.", because: "the message stays as it was");
	}

	[Test]
	[Description("APD-20579: a failed translation write also answers the rows it created and bound, each with its index, because every row was handled before the translation failed.")]
	public void CreateDataBindingDb_Should_Answer_Processed_Rows_With_Index_On_A_Translation_Failure() {
		// Arrange
		_service.CreateBinding(Arg.Any<CreateDataBindingDbOptions>())
			.Throws(new DataBindingDbException(DataBindingDbException.TranslationsFailedBindingSaved,
				"Translation write failed.", createdRowIds: ["a"], processedRows: [
					new DataBindingCreatedRow("a", new Dictionary<string, string?> { ["Name"] = "New" }, Index: 1),
					new DataBindingCreatedRow("b", new Dictionary<string, string?> { ["Name"] = "Open" },
						DataBindingCreatedRow.MatchedByName, Index: 0)
				]));
		CreateDataBindingDbTool tool = new(
			new CreateDataBindingDbCommand(_service, ConsoleLogger.Instance), ConsoleLogger.Instance, _resolver);

		// Act
		DataBindingDbExecutionResult result = tool.CreateDataBindingDb(
			new CreateDataBindingDbArgs("dev", "UsrPkg", "UsrStatus", RowsJson: "[]"));

		// Assert
		result.RowsCreated!.Select(row => (row.Id, row.MatchedBy, row.Index)).Should().Equal(
			[("a", (string?)null, (int?)1)],
			because: "the inserted row keeps its id and its position in the request");
		result.RowsSkipped!.Select(row => (row.Id, row.MatchedBy, row.Index)).Should().Equal(
			[("b", DataBindingCreatedRow.MatchedByName, (int?)0)],
			because: "the row bound to an existing record is answered as skipped");
	}

	[Test]
	[Description("read-data-binding-db answers the binding's schema, columns and rows as data, so no caller has to read the 'schema:' log line.")]
	public void ReadDataBindingDb_Should_Answer_Schema_Columns_And_Rows_As_Data() {
		// Arrange
		Guid uid = Guid.Parse("11111111-2222-3333-4444-555555555555");
		_service.ReadBinding(Arg.Any<ReadDataBindingDbOptions>()).Returns(new BoundBindingProjection(
			"UsrStatusBinding", "UsrStatus", uid,
			[new Dictionary<string, string> { ["Id"] = "id-1", ["Name"] = "Open" }]));
		ReadDataBindingDbTool tool = new(
			new ReadDataBindingDbCommand(_service, ConsoleLogger.Instance), ConsoleLogger.Instance, _resolver);

		// Act
		DataBindingDbExecutionResult result = tool.ReadDataBindingDb(
			new ReadDataBindingDbArgs("dev", "UsrPkg", "UsrStatusBinding"));
		using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(result));

		// Assert
		result.ErrorCode.Should().BeNull(because: "the read succeeded");
		json.RootElement.GetProperty("schema-name").GetString().Should().Be("UsrStatus",
			because: "the schema is a field, not only a log line");
		result.BindingUId.Should().Be(uid, because: "the binding's identifier is part of the answer");
		result.Columns.Should().Equal(["Id", "Name"], because: "the shipped column set is listed");
		result.Rows.Should().ContainSingle().Which["Name"].Should().Be("Open", because: "rows are column to value");
		result.Output.Select(message => message.Value?.ToString()).Should().Contain("schema:  UsrStatus",
			because: "the log line stays as it was");
	}

	[Test]
	[Description("A missing binding answers binding-not-found on the read and delete tools, with the message kept.")]
	public void Binding_Tools_Should_Answer_BindingNotFound_For_A_Missing_Binding() {
		// Arrange
		DataBindingDbException missing = new(DataBindingDbException.BindingNotFound,
			"Binding 'UsrGone' was not found in the remote environment.");
		_service.ReadBinding(Arg.Any<ReadDataBindingDbOptions>()).Throws(missing);
		_service.DeleteBinding(Arg.Any<DeleteDataBindingDbOptions>()).Throws(missing);
		ReadDataBindingDbTool read = new(
			new ReadDataBindingDbCommand(_service, ConsoleLogger.Instance), ConsoleLogger.Instance, _resolver);
		DeleteDataBindingDbTool delete = new(
			new DeleteDataBindingDbCommand(_service, ConsoleLogger.Instance), ConsoleLogger.Instance, _resolver);

		// Act
		DataBindingDbExecutionResult readResult = read.ReadDataBindingDb(new ReadDataBindingDbArgs("dev", "UsrPkg", "UsrGone"));
		DataBindingDbExecutionResult deleteResult = delete.DeleteDataBindingDb(new DeleteDataBindingDbArgs("dev", "UsrPkg", "UsrGone"));

		// Assert
		readResult.ErrorCode.Should().Be(DataBindingDbException.BindingNotFound, because: "the read names the missing binding by code");
		deleteResult.ErrorCode.Should().Be(DataBindingDbException.BindingNotFound, because: "so does the delete");
		readResult.Output.Select(message => message.Value?.ToString()).Should().Contain(
			"Binding 'UsrGone' was not found in the remote environment.", because: "the message stays as it was");
	}

	[Test]
	[Description("An unclassified failure answers error-code failed, so a caller never has to tell success from failure by text.")]
	public void ReadDataBindingDb_Should_Answer_Failed_For_An_Unclassified_Failure() {
		// Arrange
		_service.ReadBinding(Arg.Any<ReadDataBindingDbOptions>()).Throws(new InvalidOperationException("boom"));
		ReadDataBindingDbTool tool = new(
			new ReadDataBindingDbCommand(_service, ConsoleLogger.Instance), ConsoleLogger.Instance, _resolver);

		// Act
		DataBindingDbExecutionResult result = tool.ReadDataBindingDb(new ReadDataBindingDbArgs("dev", "UsrPkg", "UsrX"));

		// Assert
		result.ErrorCode.Should().Be(DataBindingDbOutcome.Failed, because: "every failure carries a code");
		result.Rows.Should().BeNull(because: "a failed read has no rows");
	}

	private DataBindingDbExecutionResult Upsert() =>
		new UpsertDataBindingRowDbTool(new UpsertDataBindingRowDbCommand(_service, ConsoleLogger.Instance),
				ConsoleLogger.Instance, _resolver)
			.UpsertDataBindingRowDb(new UpsertDataBindingRowDbArgs("dev", "UsrPkg", "UsrStatusBinding", "{\"Name\":\"Open\"}"));

	private DataBindingDbExecutionResult Remove() =>
		new RemoveDataBindingRowDbTool(new RemoveDataBindingRowDbCommand(_service, ConsoleLogger.Instance),
				ConsoleLogger.Instance, _resolver)
			.RemoveDataBindingRowDb(new RemoveDataBindingRowDbArgs("dev", "UsrPkg", "UsrStatusBinding", "id-1"));

	[Test]
	[Description("upsert-data-binding-row-db and remove-data-binding-row-db answer the binding and package on success, with no error code (PR #2084 review).")]
	public void Upsert_And_Remove_Should_Answer_The_Binding_On_Success() {
		// Act
		DataBindingDbExecutionResult upsert = Upsert();
		DataBindingDbExecutionResult remove = Remove();

		// Assert
		foreach (DataBindingDbExecutionResult result in new[] { upsert, remove }) {
			result.ExitCode.Should().Be(0, because: "the service succeeded");
			result.ErrorCode.Should().BeNull(because: "a success carries no error code");
			result.BindingName.Should().Be("UsrStatusBinding", because: "the answer names the binding it changed");
			result.PackageName.Should().Be("UsrPkg", because: "and its package");
		}
	}

	[TestCase(true, DataBindingDbException.BindingNotFound)]
	[TestCase(false, DataBindingDbOutcome.Failed)]
	[Description("upsert-data-binding-row-db and remove-data-binding-row-db answer binding-not-found for a missing binding and failed for anything else, and a failure still names the binding and package (PR #2084 review).")]
	public void Upsert_And_Remove_Should_Answer_Their_Failure_Code(bool classified, string expectedCode) {
		// Arrange
		Exception failure = classified
			? new DataBindingDbException(DataBindingDbException.BindingNotFound, "Binding 'UsrStatusBinding' was not found.")
			: new InvalidOperationException("boom");
		_service.When(service => service.UpsertRow(Arg.Any<UpsertDataBindingRowDbOptions>())).Throw(failure);
		_service.When(service => service.RemoveRow(Arg.Any<RemoveDataBindingRowDbOptions>())).Throw(failure);

		// Act
		DataBindingDbExecutionResult upsert = Upsert();
		DataBindingDbExecutionResult remove = Remove();

		// Assert
		foreach (DataBindingDbExecutionResult result in new[] { upsert, remove }) {
			result.ExitCode.Should().Be(1, because: "the call failed");
			result.ErrorCode.Should().Be(expectedCode, because: "every failure carries its code");
			result.BindingName.Should().Be("UsrStatusBinding", because: "a failure carries the same context as a success");
			result.PackageName.Should().Be("UsrPkg", because: "a failure carries the same context as a success");
		}
	}

	[Test]
	[Description("A refused legacy argument name answers error-code argument before anything runs (PR #2084 review).")]
	public void Upsert_Should_Answer_Argument_For_A_Legacy_Argument_Name() {
		// Arrange
		UpsertDataBindingRowDbTool tool = new(new UpsertDataBindingRowDbCommand(_service, ConsoleLogger.Instance),
			ConsoleLogger.Instance, _resolver);
		UpsertDataBindingRowDbArgs args = new("dev", "UsrPkg", "UsrStatusBinding", "{}") {
			ExtensionData = new Dictionary<string, JsonElement> { ["environmentName"] = JsonSerializer.SerializeToElement("dev") }
		};

		// Act
		DataBindingDbExecutionResult result = tool.UpsertDataBindingRowDb(args);

		// Assert
		result.ErrorCode.Should().Be(DataBindingDbExecutionResult.ArgumentErrorCode, because: "the argument was refused");
		_service.DidNotReceiveWithAnyArgs().UpsertRow(default!);
	}
}
