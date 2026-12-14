using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using ATF.Repository.Mock;
using ATF.Repository.Providers;
using Clio.Common;
using Clio.Package;
using Clio.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;
using mockFs = System.IO.Abstractions;

namespace Clio.Tests.Common;

/// <summary>
/// ENG-108502: the manager half of update-sys-setting-definition - the definition read, the full-body
/// <c>UpdateSysSettingRequest</c> write, the duplicate-name lookup and the package-binding scan.
/// </summary>
[TestFixture]
[Property("Module", "Common")]
[Category("Unit")]
public sealed class SysSettingsManagerDefinitionTests {

	private const string WriteUrlSuffix = "0/DataService/json/SyncReply/UpdateSysSettingRequest";
	private const string SelectUrlSuffix = "DataService/json/SyncReply/SelectQuery";
	private const string IdColumnUId = "ae0e45ca-c495-4fe7-a39d-3ab7278e1617";
	private const string StandCodeColumnUId = "13aad544-ec30-4e76-a373-f0cff3202e24";
	private const string CoreCodeColumnUId = "1D97DA59-626D-4908-94B3-473B3EA1E3C6";
	private static readonly Guid AllEmployees = new("a29a3ba5-4b0d-de11-9a51-005056c00008");
	private static readonly Guid ContactSchemaUId = new("16be3651-8fe2-4159-8dd0-a803d4683dd3");

	private static readonly mockFs.IFileSystem FileSystem = TestFileSystem.MockExamplesFolder("deployments-manifest");

	[Test]
	[Description("The write posts every definition field of a Lookup setting, including referenceSchemaUId, to the UpdateSysSettingRequest route with the .NET Framework prefix.")]
	public void UpdateSysSettingDefinition_ShouldPostAllNineFields_WhenSettingIsLookup() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		string url = null;
		string body = null;
		client.ExecutePostRequest(Arg.Do<string>(value => url = value), Arg.Do<string>(value => body = value))
			.Returns("{\"rowsAffected\":1,\"success\":true}");
		ISysSettingsManager sut = BuildSut(new DataProviderMock(), client);
		Guid id = Guid.NewGuid();

		// Act
		sut.UpdateSysSettingDefinition(new SysSettingDefinitionWrite(id, "UsrDeliveryMode", "Default delivery mode",
			"Used by orders", "Lookup", ContactSchemaUId, IsCacheable: false, IsPersonal: true, IsSSPAvailable: true));

		// Assert
		url.Should().EndWith(WriteUrlSuffix,
			because: "the write goes through the registered KnownRoute, prefixed with 0/ on .NET Framework");
		using JsonDocument document = JsonDocument.Parse(body);
		JsonElement root = document.RootElement;
		root.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(
			["id", "name", "code", "description", "valueTypeName", "referenceSchemaUId", "isPersonal", "isCacheable",
				"isSSPAvailable"],
			because: "the platform writes every definition column from the body, so every one must be sent");
		root.GetProperty("id").GetGuid().Should().Be(id, because: "the platform finds the row by Id");
		root.GetProperty("code").GetString().Should().Be("UsrDeliveryMode", because: "the stored code is sent back");
		root.GetProperty("name").GetString().Should().Be("Default delivery mode", because: "the new name is sent");
		root.GetProperty("valueTypeName").GetString().Should().Be("Lookup", because: "the stored type is sent back");
		root.GetProperty("referenceSchemaUId").GetGuid().Should().Be(ContactSchemaUId,
			because: "an omitted Lookup schema would be cleared by the platform");
		root.GetProperty("isCacheable").GetBoolean().Should().BeFalse(because: "the merged flag is sent");
		root.GetProperty("isPersonal").GetBoolean().Should().BeTrue(because: "the merged flag is sent");
		root.GetProperty("isSSPAvailable").GetBoolean().Should().BeTrue(because: "the stored portal flag is sent back");
	}

	[Test]
	[Description("A setting with no Lookup schema is written without referenceSchemaUId, and a null description is sent as an empty string.")]
	public void UpdateSysSettingDefinition_ShouldOmitReferenceSchemaUId_WhenStoredValueIsEmpty() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		string body = null;
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Do<string>(value => body = value))
			.Returns("{\"rowsAffected\":1,\"success\":true}");
		ISysSettingsManager sut = BuildSut(new DataProviderMock(), client);

		// Act
		sut.UpdateSysSettingDefinition(new SysSettingDefinitionWrite(Guid.NewGuid(), "UsrText", "Text setting", null,
			"Text", Guid.Empty, true, false, false));

		// Assert
		using JsonDocument document = JsonDocument.Parse(body);
		document.RootElement.TryGetProperty("referenceSchemaUId", out _).Should().BeFalse(
			because: "a non-Lookup setting has no schema to send, and the platform treats a missing one as none");
		document.RootElement.GetProperty("description").GetString().Should().BeEmpty(
			because: "the platform needs a string, and no description means an empty one");
	}

	[TestCase(1)]
	[TestCase(0)]
	[Description("The write returns the platform's rowsAffected unchanged, so the caller can tell a save from success:true with nothing saved.")]
	public void UpdateSysSettingDefinition_ShouldReturnRowsAffected_WhenPlatformAnswers(int rowsAffected) {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>())
			.Returns($"{{\"rowsAffected\":{rowsAffected},\"success\":true}}");
		ISysSettingsManager sut = BuildSut(new DataProviderMock(), client);

		// Act
		SysSettingsManager.UpdateSysSettingDefinitionResponse response = sut.UpdateSysSettingDefinition(
			new SysSettingDefinitionWrite(Guid.NewGuid(), "UsrText", "Text setting", "", "Text", Guid.Empty, true,
				false, false));

		// Assert
		response.Success.Should().BeTrue(because: "the platform answers success:true whether or not a row was saved");
		response.RowsAffected.Should().Be(rowsAffected, because: "only rowsAffected says whether the row was saved");
	}

	[Test]
	[Description("A login page in answer to the write is reported as a rejected session, not as a malformed answer.")]
	public void UpdateSysSettingDefinition_ShouldThrowSessionRejected_WhenBodyIsLoginPage() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>()).Returns(
			"<!DOCTYPE html><html><head><title>Creatio</title></head>"
			+ "<body><form action=\"/Login/NuiLogin.aspx\"></form></body></html>");
		ISysSettingsManager sut = BuildSut(new DataProviderMock(), client);

		// Act
		Action act = () => sut.UpdateSysSettingDefinition(new SysSettingDefinitionWrite(Guid.NewGuid(), "UsrText",
			"Text setting", "", "Text", Guid.Empty, true, false, false));

		// Assert
		act.Should().Throw<SessionRejectedException>(
			because: "the credential diagnosis is the only one that leads the operator to the fix");
	}

	[Test]
	[Description("An HTML page that is not a login page is reported as a non-JSON write response.")]
	public void UpdateSysSettingDefinition_ShouldThrowNonJsonWriteResponse_WhenBodyIsHtml() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>())
			.Returns("<html><body>502 Bad Gateway</body></html>");
		ISysSettingsManager sut = BuildSut(new DataProviderMock(), client);

		// Act
		Action act = () => sut.UpdateSysSettingDefinition(new SysSettingDefinitionWrite(Guid.NewGuid(), "UsrText",
			"Text setting", "", "Text", Guid.Empty, true, false, false));

		// Assert
		act.Should().Throw<NonJsonWriteResponseException>(
			because: "a gateway page is not a DataService answer and must not be read as one");
	}

	[Test]
	[Description("Reading the definition of a code no setting has returns null.")]
	public void GetSysSettingDefinition_ShouldReturnNull_WhenCodeIsUnknown() {
		// Arrange
		DataProviderMock provider = new();
		provider.MockItems("SysSettings").Returns(new List<Dictionary<string, object>>());
		ISysSettingsManager sut = BuildSut(provider);

		// Act
		SysSettingDefinitionSnapshot actual = sut.GetSysSettingDefinition("UsrNoSuchSetting");

		// Assert
		actual.Should().BeNull(because: "a missing setting is reported as not-found, never as an empty definition");
	}

	[Test]
	[Description("The definition snapshot maps every definition column, resolves the Lookup schema name and keeps every value row with its ModifiedOn.")]
	public void GetSysSettingDefinition_ShouldMapEveryColumnAndValueRow_WhenSettingExists() {
		// Arrange
		Guid id = Guid.NewGuid();
		Guid rowId = Guid.NewGuid();
		Guid roleId = Guid.NewGuid();
		DateTime modifiedOn = new(2026, 12, 4, 10, 30, 0);
		Guid contactId = Guid.NewGuid();
		DataProviderMock provider = new();
		provider.MockItems("SysSettings").Returns(new List<Dictionary<string, object>> {
			new() {
				{ "Id", id }, { "Code", "UsrDeliveryMode" }, { "Name", "Delivery mode" },
				{ "Description", "Used by orders" }, { "ValueTypeName", "Lookup" },
				{ "ReferenceSchemaUId", ContactSchemaUId }, { "IsCacheable", false }, { "IsPersonal", true },
				{ "IsSSPAvailable", true }
			}
		});
		provider.MockItems("SysSettingsValue").Returns(new List<Dictionary<string, object>> {
			ValueRow(rowId, id, AllEmployees, contactId, modifiedOn),
			ValueRow(Guid.NewGuid(), id, roleId, Guid.NewGuid(), modifiedOn)
		});
		provider.MockItems("SysSchema").Returns(new List<Dictionary<string, object>> {
			new() { { "Id", Guid.NewGuid() }, { "UId", ContactSchemaUId }, { "Name", "Contact" } }
		});
		ISysSettingsManager sut = BuildSut(provider);

		// Act
		SysSettingDefinitionSnapshot actual = sut.GetSysSettingDefinition("UsrDeliveryMode");

		// Assert
		actual.Should().NotBeNull(because: "the setting exists");
		actual.Id.Should().Be(id, because: "the write finds the row by Id");
		actual.Code.Should().Be("UsrDeliveryMode", because: "the stored code is what the write sends back");
		actual.Name.Should().Be("Delivery mode", because: "the name is part of the definition");
		actual.Description.Should().Be("Used by orders", because: "the description is part of the definition");
		actual.ValueTypeName.Should().Be("Lookup", because: "the type is part of the definition");
		actual.ReferenceSchemaUId.Should().Be(ContactSchemaUId, because: "the write must send the Lookup schema back");
		actual.ReferenceSchemaName.Should().Be("Contact", because: "the caller reads the schema by name");
		actual.IsCacheable.Should().BeFalse(because: "the flag is read as stored");
		actual.IsPersonal.Should().BeTrue(because: "the flag is read as stored");
		actual.IsSSPAvailable.Should().BeTrue(because: "the portal flag is sent back unchanged, so it must be read");
		actual.ValueRows.Should().HaveCount(2, because: "every value row is kept to prove none was written");
		actual.ValueRows.Single(row => row.Id == rowId).Should().Be(
			new SysSettingValueRowSnapshot(rowId, AllEmployees, true, "", 0, 0m, false, new DateTime(1900, 1, 1),
				contactId, modifiedOn),
			because: "each row keeps its unit, typed columns and ModifiedOn");
	}

	[Test]
	[Description("The definition read for a report maps the definition columns and does not query the value rows.")]
	public void GetSysSettingDefinitionWithoutValueRows_ShouldNotQueryValueRows_WhenSettingExists() {
		// Arrange
		Guid id = Guid.NewGuid();
		DataProviderMock provider = new();
		provider.MockItems("SysSettings").Returns(new List<Dictionary<string, object>> {
			new() {
				{ "Id", id }, { "Code", "UsrDeliveryMode" }, { "Name", "Delivery mode" },
				{ "Description", "Used by orders" }, { "ValueTypeName", "Lookup" },
				{ "ReferenceSchemaUId", ContactSchemaUId }, { "IsCacheable", false }, { "IsPersonal", true },
				{ "IsSSPAvailable", true }
			}
		});
		IItemsMock valueRows = provider.MockItems("SysSettingsValue");
		valueRows.Returns(new List<Dictionary<string, object>> {
			ValueRow(Guid.NewGuid(), id, AllEmployees, Guid.NewGuid(), new DateTime(2026, 12, 4, 10, 30, 0))
		});
		provider.MockItems("SysSchema").Returns(new List<Dictionary<string, object>> {
			new() { { "Id", Guid.NewGuid() }, { "UId", ContactSchemaUId }, { "Name", "Contact" } }
		});
		ISysSettingsManager sut = BuildSut(provider);

		// Act
		SysSettingDefinitionSnapshot actual = sut.GetSysSettingDefinitionWithoutValueRows("UsrDeliveryMode");

		// Assert
		actual.Should().NotBeNull(because: "the setting exists");
		actual.Id.Should().Be(id, because: "the Id identifies the setting");
		actual.Name.Should().Be("Delivery mode", because: "the name is part of the definition");
		actual.ReferenceSchemaName.Should().Be("Contact", because: "the caller reads the schema by name");
		actual.IsPersonal.Should().BeTrue(because: "the flag is read as stored");
		actual.ValueRows.Should().BeEmpty(because: "the value rows are not read for a report");
		valueRows.ReceivedCount.Should().Be(0, because: "a personal setting can hold a value row per user");
	}

	[Test]
	[Description("Other settings with the same name are found ignoring case, and the setting itself is not reported.")]
	public void FindOtherCodesWithName_ShouldMatchIgnoringCaseAndExcludeTheSetting_WhenNamesCollide() {
		// Arrange
		Guid selfId = Guid.NewGuid();
		DataProviderMock provider = new();
		provider.MockItems("SysSettings").Returns(new List<Dictionary<string, object>> {
			SettingRow(selfId, "UsrPublisher", "Publisher"),
			SettingRow(Guid.NewGuid(), "Maintainer", "PUBLISHER"),
			SettingRow(Guid.NewGuid(), "AnotherPublisher", "publisher"),
			SettingRow(Guid.NewGuid(), "Unrelated", "Publisher name")
		});
		ISysSettingsManager sut = BuildSut(provider);

		// Act
		IReadOnlyList<string> actual = sut.FindOtherCodesWithName("publisher", selfId);

		// Assert
		actual.Should().Equal(["AnotherPublisher", "Maintainer"],
			because: "names compare ignoring case, the setting's own name does not count, and codes come back ordered");
	}

	[Test]
	[Description("The binding scan lists bindings that ship the setting by Id or by either Code column, lists unparsable bindings as unverified, and drops bindings of other settings.")]
	public void FindDefinitionBindings_ShouldMatchByIdOrCodeAndMarkUnparsableAsUnverified_WhenBindingsExist() {
		// Arrange
		Guid id = Guid.NewGuid();
		string byId = BindingData((IdColumnUId, id.ToString()), (StandCodeColumnUId, "SomethingElse"));
		string byStandCode = BindingData((IdColumnUId, Guid.NewGuid().ToString()), (StandCodeColumnUId, "UsrDeliveryMode"));
		string byCoreCode = Convert.ToBase64String(Encoding.UTF8.GetBytes(
			BindingData((CoreCodeColumnUId.ToLowerInvariant(), "usrdeliverymode"))));
		string other = BindingData((IdColumnUId, Guid.NewGuid().ToString()), (StandCodeColumnUId, "Maintainer"));
		var rows = new[] {
			BindingRow("PkgById", "SysSettings_ById", "Customer", 0, byId),
			BindingRow("PkgByStandCode", "SysSettings_ByCode", "Creatio", 1, byStandCode),
			BindingRow("PkgByCoreCode", "SysSettings_ByCore", "Customer", 0, byCoreCode),
			BindingRow("PkgOther", "SysSettings_Maintainer", "Customer", 0, other),
			BindingRow("PkgBroken", "SysSettings_Broken", "Customer", 0, "not json and not base64!")
		};
		IApplicationClient client = Substitute.For<IApplicationClient>();
		string selectBody = null;
		client.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(SelectUrlSuffix)),
				Arg.Do<string>(value => selectBody = value), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { rows, success = true }));
		ISysSettingsManager sut = BuildSut(new DataProviderMock(), client);

		// Act
		IReadOnlyList<SysSettingDefinitionBinding> actual = sut.FindDefinitionBindings(id, "UsrDeliveryMode");

		// Assert
		actual.Should().BeEquivalentTo([
				new SysSettingDefinitionBinding("PkgBroken", "SysSettings_Broken", "Customer", 0, true),
				new SysSettingDefinitionBinding("PkgByCoreCode", "SysSettings_ByCore", "Customer", 0, false),
				new SysSettingDefinitionBinding("PkgById", "SysSettings_ById", "Customer", 0, false),
				new SysSettingDefinitionBinding("PkgByStandCode", "SysSettings_ByCode", "Creatio", 1, false)
			], options => options.WithStrictOrdering(),
			because: "a binding made elsewhere carries another Id but the same code, unparsable data cannot be ruled out, and the list is ordered by package name, ignoring case");
		selectBody.Should().Contain("SysPackageSchemaData", because: "the scan reads the bound data of the bindings")
			.And.Contain("SysSettings", because: "only bindings of the SysSettings schema are scanned");
	}

	[Test]
	[Description("A binding scan the platform answers with success:false - a denied read of the package tables - throws SelectQuery's own failure, exactly the shape the command reports as bindings not checked.")]
	public void FindDefinitionBindings_ShouldThrowTheSelectQueryFailure_WhenPlatformRefusesTheRead() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new {
				success = false, errorInfo = new { message = "Current user does not have permissions for SysPackage" }
			}));
		ISysSettingsManager sut = BuildSut(new DataProviderMock(), client);

		// Act
		Action act = () => sut.FindDefinitionBindings(Guid.NewGuid(), "UsrDeliveryMode");

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a refused read is reported, not swallowed")
			.Which.Should().Match<InvalidOperationException>(
				exception => exception.GetType() == typeof(InvalidOperationException)
					&& exception.Message.StartsWith(SelectQueryHelper.FailureMessagePrefix)
					&& exception.Message.Contains("does not have permissions"),
				because: "the command tells a refused read from a clio defect by this exact type and prefix");
	}

	private static ISysSettingsManager BuildSut(IDataProvider dataProvider, IApplicationClient client = null) {
		BindingsModule module = new(FileSystem);
		IServiceProvider container = module.Register(new EnvironmentSettings {
			Uri = "https://localhost", Login = "Supervisor", Password = "Supervisor", IsNetCore = false
		});
		return new SysSettingsManager(client ?? Substitute.For<IApplicationClient>(),
			container.GetRequiredService<IServiceUrlBuilder>(), dataProvider,
			container.GetRequiredService<IWorkingDirectoriesProvider>(), container.GetRequiredService<IFileSystem>(),
			FileSystem, Substitute.For<ILogger>());
	}

	private static Dictionary<string, object> SettingRow(Guid id, string code, string name) =>
		new() {
			{ "Id", id }, { "Code", code }, { "Name", name }, { "Description", "" }, { "ValueTypeName", "Text" },
			{ "ReferenceSchemaUId", Guid.Empty }, { "IsCacheable", true }, { "IsPersonal", false },
			{ "IsSSPAvailable", false }
		};

	private static Dictionary<string, object> ValueRow(Guid id, Guid settingId, Guid unitId, Guid guidValue,
		DateTime modifiedOn) =>
		new() {
			{ "Id", id }, { "SysSettings", settingId }, { "SysAdminUnit", unitId }, { "IsDef", true },
			{ "TextValue", "" }, { "IntegerValue", 0 }, { "FloatValue", 0m }, { "BooleanValue", false },
			{ "DateTimeValue", new DateTime(1900, 1, 1) }, { "GuidValue", guidValue }, { "ModifiedOn", modifiedOn }
		};

	private static string BindingData(params (string ColumnUId, string Value)[] cells) =>
		JsonSerializer.Serialize(new {
			PackageData = new[] {
				new { Row = cells.Select(cell => new { SchemaColumnUId = cell.ColumnUId, cell.Value }).ToArray() }
			}
		});

	private static Dictionary<string, object> BindingRow(string package, string name, string maintainer,
		int installType, string data) =>
		new() {
			["PackageName"] = package,
			["PackageMaintainer"] = maintainer,
			["PackageInstallType"] = installType,
			["Name"] = name,
			["Data"] = data
		};
}
