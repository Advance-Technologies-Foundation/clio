using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Covers how <see cref="PackageDataBindingWriter.SaveBinding"/> re-saves an existing binding. SaveSchema replaces
/// the whole column description and install type, so the writer must carry over what the binding already stores:
/// otherwise a row upsert into a binding written by the case designer or the case tools drops the "update on
/// install" mark on Name, and installing the package elsewhere no longer renames the value there.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PackageDataBindingWriterReSaveTests {
	private const string SaveSchemaUrl = "http://localhost/0/ServiceModel/SchemaDataDesignerService.svc/SaveSchema";
	private const string SelectUrl = "http://localhost/0/DataService/json/SyncReply/SelectQuery";
	private const string RowId = "4f41bcc2-7ed0-45e8-a1fd-474918966d15";
	private const string RegistrationId = "7a1c7c39-35e4-4bd5-9b3f-4a0d7cb0e1f2";
	private static readonly Guid BindingUId = Guid.Parse("c653d44c-9c7c-125d-e269-b9257b353ff9");
	private static readonly PackageRef Package = new(Guid.Parse("1d07fd0e-2ca4-4d20-93b4-eb5a795ea03f"), "UsrPkg");

	private IApplicationClient _applicationClient = null!;
	private ILogger _logger = null!;
	private PackageDataBindingWriter _sut = null!;
	private string _registrationResponse = null!;
	private string _columnResponse = null!;

	[SetUp]
	public void SetUp() {
		_registrationResponse = """{"success":true,"rows":[]}""";
		_columnResponse = """{"success":true,"rows":[]}""";
		_applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true}""");
		_applicationClient
			.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => RouteSelect(call.ArgAt<string>(1)));
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveSchemaData).Returns(SaveSchemaUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		IFileDesignModeStateReader stateReader = Substitute.For<IFileDesignModeStateReader>();
		stateReader.GetIsFileDesignModeEnabled().Returns(false);
		_logger = Substitute.For<ILogger>();
		_sut = new PackageDataBindingWriter(
			_applicationClient,
			serviceUrlBuilder,
			Substitute.For<IPackageTargetResolver>(),
			Substitute.For<IDataBindingSchemaClient>(),
			stateReader,
			_logger);
	}

	[TearDown]
	public void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
	}

	[Test]
	[Description("Keeps the stored 'update on install' mark on Name when an existing binding is re-saved without a column policy, so a row upsert into a stage value binding does not stop the install from renaming the value on the target environment.")]
	public void SaveBinding_Should_Keep_Stored_Force_Update_Mark_When_Re_Saving_Without_Policy() {
		// Arrange
		StoreBinding(installType: 0, Column("Id", isKey: true), Column("Name", isForceUpdate: true));

		// Act
		_sut.SaveBinding(Package, "UsrStatus_Dcm_Data", "UsrStatus", BuildSchema("Id", "Name", "Description"),
			[RowId], BindingUId);

		// Assert
		string body = SavedBody();
		ColumnFlags(body, "Name").Should().Be((false, true),
			because: "the stored mark on Name must survive a re-save that names no column policy");
		ColumnFlags(body, "Id").Should().Be((true, false), because: "the stored key stays the key");
		ColumnFlags(body, "Description").Should().Be((false, false),
			because: "a column the binding did not store before gets no mark");
	}

	[Test]
	[Description("Reads the registration within the target package and its columns by the registration Id, so a binding UId that another package also registers never contributes that package's marks.")]
	public void SaveBinding_Should_Read_Stored_Marks_Within_The_Package() {
		// Arrange
		StoreBinding(installType: 0, Column("Id", isKey: true));

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Name"), [RowId], BindingUId);

		// Assert
		string[] selects = SelectBodies();
		selects.Should().Contain(body => body.Contains("\"SysPackageSchemaData\"") && body.Contains("SysPackage.UId")
				&& body.Contains(Package.UId.ToString()) && body.Contains(BindingUId.ToString()),
			because: "the registration must be matched by UId within the target package");
		selects.Should().Contain(body => body.Contains("\"SysPackageSchemaDataColumn\"")
				&& body.Contains("SysPackageSchemaData.Id") && body.Contains(RegistrationId)
				&& body.Contains("PackageSchemaColumnUId"),
			because: "the columns must be read by the registration Id, with the column UId the platform matches on");
	}

	[Test]
	[Description("Matches a stored mark to the delivered column by column UId, as the platform does, so a stale or empty stored ColumnName does not drop the mark.")]
	public void SaveBinding_Should_Match_Stored_Marks_By_Column_UId() {
		// Arrange
		DataBindingDbSchema schema = BuildSchema("Id", "Name");
		Guid nameUId = schema.SchemaColumns.Single(column => column.Name == "Name").UId;
		StoreBinding(installType: 0, Column("Id", isKey: true), Column(string.Empty, isForceUpdate: true, uId: nameUId));

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", schema, [RowId], BindingUId);

		// Assert
		ColumnFlags(SavedBody(), "Name").Should().Be((false, true),
			because: "the stored column carries Name's UId even though its stored name is empty");
	}

	[Test]
	[Description("Keeps a stored natural key when an existing binding is re-saved without a column policy, so a re-save does not degrade an environment-random row back to an Id match that inserts a duplicate on install.")]
	public void SaveBinding_Should_Keep_Stored_Natural_Key_When_Re_Saving_Without_Policy() {
		// Arrange
		StoreBinding(installType: 0, Column("Id"), Column("Code", isKey: true), Column("Name", isForceUpdate: true));

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Code", "Name"), [RowId], BindingUId);

		// Assert
		string body = SavedBody();
		ColumnFlags(body, "Code").Should().Be((true, false), because: "the stored natural key stays the key");
		ColumnFlags(body, "Id").Should().Be((false, false),
			because: "Id was not the stored key, so the re-save must not make it one");
		ColumnFlags(body, "Name").Should().Be((false, true), because: "the stored mark on Name is kept");
	}

	[Test]
	[Description("Keys on Id, keeps the 'update on install' marks and warns when one column of a stored composite key is no longer delivered, because the remaining key column alone would match and overwrite more target rows than the stored key.")]
	public void SaveBinding_Should_Key_On_Id_And_Warn_When_Part_Of_A_Stored_Key_Is_Not_Delivered() {
		// Arrange
		StoreBinding(installType: 0, Column("Id"), Column("Feature", isKey: true), Column("SysAdminUnit", isKey: true),
			Column("FeatureState", isForceUpdate: true));

		// Act
		_sut.SaveBinding(Package, "UsrState", "UsrState", BuildSchema("Id", "Feature", "FeatureState"), [RowId],
			BindingUId);

		// Assert
		string body = SavedBody();
		ColumnFlags(body, "Id").Should().Be((true, false), because: "Id keys the row exactly");
		ColumnFlags(body, "Feature").Should().Be((false, false),
			because: "a partial composite key must not become the key on its own");
		ColumnFlags(body, "FeatureState").Should().Be((false, true), because: "the stored mark is kept");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message => message.Contains("SysAdminUnit")
			&& message.Contains("keys on Id")));
	}

	[Test]
	[Description("Never sends a column as both key and force-updated when the stored rows disagree, so the derived policy passes validation instead of failing the upsert.")]
	public void SaveBinding_Should_Not_Force_Update_A_Key_Column() {
		// Arrange
		StoreBinding(installType: 0, Column("Id", isKey: true), Column("Id", isForceUpdate: true),
			Column("Name", isForceUpdate: true));

		// Act
		Action act = () => _sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Name"), [RowId],
			BindingUId);

		// Assert
		act.Should().NotThrow(because: "a key column is left out of the force-update list");
		ColumnFlags(SavedBody(), "Id").Should().Be((true, false), because: "the key is not force-updated");
	}

	[Test]
	[Description("Keeps the stored install type of an existing binding, so a re-save does not silently turn an 'install only once' binding into one that installs on every package installation.")]
	public void SaveBinding_Should_Keep_Stored_Install_Type_When_Re_Saving() {
		// Arrange
		StoreBinding(installType: 1, Column("Id", isKey: true));

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Name"), [RowId], BindingUId);

		// Assert
		InstallType(SavedBody()).Should().Be(1,
			because: "SaveSchema replaces the install type, so the stored one must be sent back");
	}

	[Test]
	[Description("Lets an explicit column policy win over the stored marks while still keeping the stored install type, and skips the column read it would discard, so a caller that owns the policy (sys-setting values, object rights) writes exactly its marks.")]
	public void SaveBinding_Should_Use_Explicit_Policy_And_Keep_Install_Type() {
		// Arrange
		StoreBinding(installType: 1, Column("Id", isKey: true), Column("Name", isForceUpdate: true));
		DataBindingColumnPolicy policy = new(["Code"], ["Description"]);

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Code", "Name", "Description"),
			[RowId], BindingUId, policy);

		// Assert
		string body = SavedBody();
		ColumnFlags(body, "Code").Should().Be((true, false), because: "the explicit key is used");
		ColumnFlags(body, "Description").Should().Be((false, true), because: "the explicit mark is used");
		ColumnFlags(body, "Name").Should().Be((false, false),
			because: "the explicit policy replaces the stored marks instead of merging with them");
		InstallType(body).Should().Be(1, because: "the stored install type is kept with an explicit policy too");
		SelectBodies().Should().NotContain(select => select.Contains("\"SysPackageSchemaDataColumn\""),
			because: "the stored marks are not needed when the caller supplies the policy");
	}

	[Test]
	[Description("Uses the shape the caller read before it changed any row instead of reading again, so a failed read happens before the row write and never leaves a changed row behind a stale binding.")]
	public void SaveBinding_Should_Use_The_Caller_Supplied_Stored_Shape() {
		// Arrange
		StoredBindingShape shape = new(1, [new StoredBindingColumn(Guid.Empty, "Id", true, false),
			new StoredBindingColumn(Guid.Empty, "Name", false, true)]);

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Name"), [RowId], BindingUId,
			storedShape: shape);

		// Assert
		SelectBodies().Should().BeEmpty(because: "the caller already read the stored shape");
		ColumnFlags(SavedBody(), "Name").Should().Be((false, true), because: "the supplied mark is kept");
		InstallType(SavedBody()).Should().Be(1, because: "the supplied install type is kept");
	}

	[Test]
	[Description("Falls back to the new-binding defaults when the package has no registration with the binding UId, so the save still carries an Id key the install target can match on.")]
	public void SaveBinding_Should_Use_Defaults_When_The_Registration_Is_Not_Found() {
		// Arrange
		_registrationResponse = """{"success":true,"rows":[]}""";

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Name"), [RowId], BindingUId);

		// Assert
		string body = SavedBody();
		ColumnFlags(body, "Id").Should().Be((true, false), because: "Id is the default key of a binding");
		ColumnFlags(body, "Name").Should().Be((false, false), because: "nothing stored means no mark");
		InstallType(body).Should().Be(0, because: "the default install type applies");
	}

	[Test]
	[Description("Refuses to guess when the package has two registrations with the binding UId, because merging their marks would ship marks neither registration had.")]
	public void SaveBinding_Should_Refuse_When_The_Package_Has_Two_Registrations_With_The_UId() {
		// Arrange
		_registrationResponse = $$"""
			{"success":true,"rows":[{"Id":"{{RegistrationId}}","InstallType":0},{"Id":"{{Guid.NewGuid()}}","InstallType":1}]}
			""";

		// Act
		Action act = () => _sut.SaveBinding(Package, "UsrStatus", "UsrStatus", BuildSchema("Id", "Name"), [RowId],
			BindingUId);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the stored marks to keep are ambiguous")
			.WithMessage("*multiple registrations*");
	}

	[Test]
	[Description("Reads nothing stored for a new binding and sends the defaults, so creating a binding costs no extra request.")]
	public void SaveBinding_Should_Not_Read_Stored_Shape_For_A_New_Binding() {
		// Arrange
		DataBindingDbSchema schema = BuildSchema("Id", "Name");

		// Act
		_sut.SaveBinding(Package, "UsrStatus", "UsrStatus", schema, [RowId]);

		// Assert
		SelectBodies().Should().BeEmpty(because: "a new binding has nothing stored to keep");
		InstallType(SavedBody()).Should().Be(0, because: "a new binding installs on every package installation");
		ColumnFlags(SavedBody(), "Name").Should().Be((false, false), because: "a new binding marks nothing");
	}

	private string RouteSelect(string body) =>
		body.Contains("\"SysPackageSchemaDataColumn\"") ? _columnResponse : _registrationResponse;

	private void StoreBinding(int installType, params string[] columns) {
		_registrationResponse = $$"""{"success":true,"rows":[{"Id":"{{RegistrationId}}","InstallType":{{installType}}}]}""";
		_columnResponse = $$"""{"success":true,"rows":[{{string.Join(",", columns)}}]}""";
	}

	private static string Column(string name, bool isKey = false, bool isForceUpdate = false, Guid uId = default) =>
		JsonSerializer.Serialize(new Dictionary<string, object> {
			["ColumnUId"] = uId,
			["ColumnName"] = name,
			["IsKey"] = isKey,
			["IsForceUpdate"] = isForceUpdate
		});

	private string[] SelectBodies() =>
		PostBodies(SelectUrl);

	private string SavedBody() =>
		PostBodies(SaveSchemaUrl)
			.Should().ContainSingle(because: "one SaveBinding call posts one SaveSchema request")
			.Subject;

	private string[] PostBodies(string url) =>
		_applicationClient.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IApplicationClient.ExecutePostRequest)
				&& (string)call.GetArguments()[0] == url)
			.Select(call => (string)call.GetArguments()[1])
			.ToArray();

	private static int InstallType(string requestBody) {
		using JsonDocument document = JsonDocument.Parse(requestBody);
		return document.RootElement.GetProperty("installType").GetInt32();
	}

	private static (bool IsKey, bool IsForceUpdate) ColumnFlags(string requestBody, string columnName) {
		using JsonDocument document = JsonDocument.Parse(requestBody);
		JsonElement column = document.RootElement.GetProperty("columns").EnumerateArray()
			.Single(c => c.GetProperty("name").GetString() == columnName);
		return (column.GetProperty("isKey").GetBoolean(), column.GetProperty("isForceUpdate").GetBoolean());
	}

	private static DataBindingDbSchema BuildSchema(params string[] names) {
		List<DataBindingSchemaColumn> columns = names
			.Select((name, index) => new DataBindingSchemaColumn(
				Guid.Parse($"00000000-0000-0000-0000-0000000000a{index}"), name, name == "Id" ? 0 : 1, null))
			.ToList();
		return new DataBindingDbSchema(
			Guid.Parse("2d07fd0e-2ca4-4d20-93b4-eb5a795ea03f"), "UsrStatus",
			columns.Select(column => column.Name).ToList(), columns);
	}
}
