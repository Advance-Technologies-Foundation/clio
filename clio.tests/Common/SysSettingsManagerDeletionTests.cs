using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ATF.Repository.Mock;
using ATF.Repository.Providers;
using Clio.Common;
using Clio.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;
using mockFs = System.IO.Abstractions;

namespace Clio.Tests.Common;

/// <summary>
/// ENG-108501: the manager half of delete-sys-setting - the delete call and how its answer is classified, the cache
/// clear, and the reads the pre-flight and the read-back stand on.
/// </summary>
[TestFixture]
[Property("Module", "Common")]
[Category("Unit")]
public sealed class SysSettingsManagerDeletionTests {

	private const string DeleteUrlSuffix = "0/DataService/json/SyncReply/DeleteSysSettingRequest";
	private const string ClearCacheUrlSuffix = "0/DataService/json/SyncReply/ClearSysSettingsCacheRequest";
	private const string SelectUrlSuffix = "DataService/json/SyncReply/SelectQuery";
	private static readonly Guid AllEmployees = new("a29a3ba5-4b0d-de11-9a51-005056c00008");
	private static readonly Guid AllPortalUsers = new("720b771c-e7a7-4f31-9cfb-52cd21c3739f");

	private static readonly mockFs.IFileSystem FileSystem = TestFileSystem.MockExamplesFolder("deployments-manifest");

	[Test]
	[Description("The delete posts the setting's Id as primaryColumnValues to DeleteSysSettingRequest, once and never replayed.")]
	public void DeleteSysSettingById_ShouldPostTheIdOnce_WhenCalled() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		string url = null;
		string body = null;
		client.ExecuteNonReplayablePostRequest(Arg.Do<string>(value => url = value), Arg.Do<string>(value => body = value),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"rowsAffected\":1,\"success\":true}");
		ISysSettingsManager sut = BuildSut(client);
		Guid id = Guid.NewGuid();

		// Act
		SysSettingDeleteCall call = sut.DeleteSysSettingById(id);

		// Assert
		url.Should().EndWith(DeleteUrlSuffix, because: "the delete goes through its registered KnownRoute");
		using JsonDocument document = JsonDocument.Parse(body);
		document.RootElement.GetProperty("primaryColumnValues").EnumerateArray().Select(item => item.GetGuid())
			.Should().Equal([id], because: "the platform deletes the settings whose Ids it is given");
		client.Received(1).ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(),
			1, Arg.Any<int>());
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
		call.Kind.Should().Be(SysSettingDeleteCallKind.Completed, because: "the platform answered success");
		call.RowsAffected.Should().Be(1, because: "rowsAffected is reported as the platform gave it");
	}

	[TestCase(200, "{\"rowsAffected\":1,\"success\":true}", SysSettingDeleteCallKind.Completed, 1)]
	[TestCase(200, "{\"rowsAffected\":0,\"success\":true}", SysSettingDeleteCallKind.Completed, 0)]
	[TestCase(null, "{\"rowsAffected\":1,\"success\":true}", SysSettingDeleteCallKind.Completed, 1)]
	[TestCase(403, "", SysSettingDeleteCallKind.Forbidden, null)]
	[TestCase(500, "{\"responseStatus\":{\"ErrorCode\":\"SecurityException\",\"Message\":\"no rights\"},\"rowsAffected\":-1,\"success\":false}",
		SysSettingDeleteCallKind.Forbidden, null)]
	[TestCase(null, "{\"ErrorCode\":\"SecurityException\",\"Message\":\"no rights\",\"success\":false}",
		SysSettingDeleteCallKind.Forbidden, null)]
	[TestCase(500, "{\"responseStatus\":{\"ErrorCode\":\"SqlException\",\"Message\":\"deadlock\"},\"rowsAffected\":-1,\"success\":false}",
		SysSettingDeleteCallKind.Failed, null)]
	[TestCase(200, "{\"rowsAffected\":-1,\"success\":true}", SysSettingDeleteCallKind.Failed, null)]
	[TestCase(200, "{\"rowsAffected\":1,\"success\":false}", SysSettingDeleteCallKind.Failed, null)]
	[Description("The delete answer is classified by status first and error code second; a negative rowsAffected or success:false is a failed call, never a count.")]
	public void ClassifyDeleteAnswer_ShouldClassifyTheAnswer_WhenItArrives(int? status, string body,
		SysSettingDeleteCallKind expectedKind, int? expectedRows) {
		// Arrange
		SiteHttpResponse answer = new(status, body);

		// Act
		SysSettingDeleteCall call = SysSettingsManager.ClassifyDeleteAnswer(answer);

		// Assert
		call.Kind.Should().Be(expectedKind, because: "the outcome decides which status the read-back may report");
		call.RowsAffected.Should().Be(expectedRows, because: "only a completed call carries a count");
	}

	[Test]
	[Description("The server's message of a failed delete is kept, so the result can name the cause.")]
	public void ClassifyDeleteAnswer_ShouldKeepTheServerMessage_WhenTheCallFailed() {
		// Arrange
		SiteHttpResponse answer = new(500,
			"{\"responseStatus\":{\"ErrorCode\":\"SqlException\",\"Message\":\"deadlock victim\"},\"success\":false}");

		// Act
		SysSettingDeleteCall call = SysSettingsManager.ClassifyDeleteAnswer(answer);

		// Assert
		call.ServerMessage.Should().Be("deadlock victim", because: "the nested responseStatus message is the cause");
		call.StatusCode.Should().Be(500, because: "the status travels with the classification");
	}

	[TestCase("")]
	[TestCase("{\"success\":true}")]
	[TestCase("<html><body>Server error</body></html>")]
	[Description("A 2xx answer that is empty, not JSON, or JSON without rowsAffected is reported as a non-JSON write response rather than read as a count.")]
	public void ClassifyDeleteAnswer_ShouldThrowNonJsonWriteResponse_WhenTheBodyIsNotADeleteAnswer(string body) {
		// Arrange
		SiteHttpResponse answer = new(200, body);

		// Act
		Action act = () => SysSettingsManager.ClassifyDeleteAnswer(answer);

		// Assert
		act.Should().Throw<NonJsonWriteResponseException>(
			because: "an answer clio cannot read must not pass as a delete; the read-back decides what happened");
	}

	[Test]
	[Description("A login page in answer to the delete is reported as a rejected session.")]
	public void ClassifyDeleteAnswer_ShouldThrowSessionRejected_WhenTheBodyIsALoginPage() {
		// Arrange
		SiteHttpResponse answer = new(null, "<!DOCTYPE html><html><head><title>Creatio</title></head>"
			+ "<body><form action=\"/Login/NuiLogin.aspx\"></form></body></html>");

		// Act
		Action act = () => SysSettingsManager.ClassifyDeleteAnswer(answer);

		// Assert
		act.Should().Throw<SessionRejectedException>(
			because: "the credential diagnosis is the only one that leads the operator to the fix");
	}

	[TestCase("{\"success\":true}", true)]
	[TestCase("{\"success\":false}", false)]
	[TestCase("", false)]
	[TestCase("not json", false)]
	[Description("The cache clear is true only for success:true; any other answer is false, never an error.")]
	public void ClearSysSettingsCache_ShouldReportSuccessOnlyForSuccessTrue_WhenTheServiceAnswers(string body,
		bool expected) {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		string url = null;
		client.ExecuteNonReplayablePostRequest(Arg.Do<string>(value => url = value), Arg.Any<string>(), Arg.Any<int>(),
				Arg.Any<int>(), Arg.Any<int>())
			.Returns(body);
		ISysSettingsManager sut = BuildSut(client);

		// Act
		bool cleared = sut.ClearSysSettingsCache();

		// Assert
		cleared.Should().Be(expected, because: "the result names a remedy by whether the clear worked");
		url.Should().EndWith(ClearCacheUrlSuffix, because: "the clear goes through its registered KnownRoute");
	}

	[Test]
	[Description("A cache clear that throws is false, so a failed clear never turns a deleted setting into an error.")]
	public void ClearSysSettingsCache_ShouldReturnFalse_WhenTheCallThrows() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(default, default, default, default, default).ReturnsForAnyArgs(
			_ => throw new InvalidOperationException("boom"));
		ISysSettingsManager sut = BuildSut(client);

		// Act
		bool cleared = sut.ClearSysSettingsCache();

		// Assert
		cleared.Should().BeFalse(because: "the clear is best effort and only picks the remedy");
	}

	[Test]
	[Description("The value rows are read with their administration unit, and each unit gets its kind: All employees, user, portal user, role.")]
	public void ReadSysSettingValueUnits_ShouldReadEveryRowWithItsKind_WhenRowsExist() {
		// Arrange
		Guid settingId = Guid.NewGuid();
		Guid allRow = Guid.NewGuid();
		Guid userRow = Guid.NewGuid();
		Guid portalRow = Guid.NewGuid();
		Guid roleRow = Guid.NewGuid();
		Guid externalRow = Guid.NewGuid();
		Guid user = Guid.NewGuid();
		Guid portal = Guid.NewGuid();
		Guid role = Guid.NewGuid();
		var rows = new[] {
			UnitRow(allRow, AllEmployees, "All employees", 0),
			UnitRow(userRow, user, "Supervisor", 4),
			UnitRow(portalRow, portal, "Portal user", 5),
			UnitRow(roleRow, role, "Sales", 2),
			UnitRow(externalRow, AllPortalUsers, "All external users", 6)
		};
		IApplicationClient client = Substitute.For<IApplicationClient>();
		string selectBody = null;
		client.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(SelectUrlSuffix)),
				Arg.Do<string>(value => selectBody = value), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { rows, success = true }));
		ISysSettingsManager sut = BuildSut(client);

		// Act
		SysSettingValueRows result = sut.ReadSysSettingValueUnits(settingId);

		// Assert
		result.Units.Should().BeEquivalentTo([
				new SysSettingValueUnit(allRow, AllEmployees, "All employees", SysSettingAdminUnitKind.AllEmployees),
				new SysSettingValueUnit(userRow, user, "Supervisor", SysSettingAdminUnitKind.User),
				new SysSettingValueUnit(portalRow, portal, "Portal user", SysSettingAdminUnitKind.PortalUser),
				new SysSettingValueUnit(roleRow, role, "Sales", SysSettingAdminUnitKind.Role),
				new SysSettingValueUnit(externalRow, AllPortalUsers, "All external users",
					SysSettingAdminUnitKind.AllExternalUsers)
			],
			because: "the preview tells users from roles, and the read-back counts every row");
		result.Truncated.Should().BeFalse(because: "five rows are far below the cap");
		using JsonDocument document = JsonDocument.Parse(selectBody);
		document.RootElement.GetProperty("rowCount").GetInt32().Should().Be(SysSettingsManager.ValueRowCap,
			because: "the read is capped, and a capped read is reported as incomplete");
		selectBody.Should().Contain("\"SysSettingsValue\"", because: "the value rows live in SysSettingsValue");
		selectBody.Should().Contain(settingId.ToString(), because: "only this setting's rows are read");
	}

	[TestCase(SysSettingsManager.ValueRowCap - 1, false)]
	[TestCase(SysSettingsManager.ValueRowCap, true)]
	[Description("A value read that returns as many rows as the cap is reported as truncated, so the pre-flight refuses instead of showing too low counts.")]
	public void ReadSysSettingValueUnits_ShouldReportTruncated_WhenTheCapIsReached(int rowCount, bool expected) {
		// Arrange
		var rows = Enumerable.Range(0, rowCount)
			.Select(_ => new Dictionary<string, object> { ["Id"] = Guid.NewGuid() })
			.ToArray();
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(SelectUrlSuffix)), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { rows, success = true }));
		ISysSettingsManager sut = BuildSut(client);

		// Act
		SysSettingValueRows result = sut.ReadSysSettingValueUnits(Guid.NewGuid());

		// Assert
		result.Truncated.Should().Be(expected, because: "only a full page may hide more values");
		result.Units.Should().HaveCount(rowCount, because: "every row that was read is kept");
	}

	[Test]
	[Description("The definition read-back is true while a row with the Id exists and false once it is gone.")]
	public void SysSettingExists_ShouldReflectTheRows_WhenTheReadAnswers() {
		// Arrange
		Guid id = Guid.NewGuid();
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(SelectUrlSuffix)), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { rows = new[] { new Dictionary<string, object> { ["Id"] = id } },
				success = true }), JsonSerializer.Serialize(new { rows = Array.Empty<object>(), success = true }));
		ISysSettingsManager sut = BuildSut(client);

		// Act
		bool before = sut.SysSettingExists(id);
		bool after = sut.SysSettingExists(id);

		// Assert
		before.Should().BeTrue(because: "a row with the Id is there");
		after.Should().BeFalse(because: "no row with the Id is left");
	}

	[Test]
	[Description("The case lookup returns a code that differs only in case, never the exact one or an unrelated one.")]
	public void FindCodeDifferingInCase_ShouldReturnTheCaseVariant_WhenOneExists() {
		// Arrange
		var rows = new[] {
			new Dictionary<string, object> { ["Code"] = "Maintainer" },
			new Dictionary<string, object> { ["Code"] = "MaintainerName" },
			new Dictionary<string, object> { ["Code"] = "SchemaNamePrefix" }
		};
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(SelectUrlSuffix)), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { rows, success = true }));
		ISysSettingsManager sut = BuildSut(client);

		// Act
		string variant = sut.FindCodeDifferingInCase("maintainer");
		string exact = sut.FindCodeDifferingInCase("Maintainer");

		// Assert
		variant.Should().Be("Maintainer", because: "it is the same code in another case");
		exact.Should().BeNull(because: "an exact match is not a suggestion");
	}

	[Test]
	[Description("The binding read filters by schema name, asks for the row cap, and reads package name, maintainer, install type and lock state.")]
	public void ReadPackageBindingRows_ShouldReadThePackageFacts_WhenBindingsExist() {
		// Arrange
		Guid uId = Guid.NewGuid();
		var rows = new[] {
			new Dictionary<string, object> {
				["UId"] = uId, ["Name"] = "SysSettings_UsrA", ["Data"] = "{}", ["PackageName"] = "UsrPkg",
				["PackageMaintainer"] = "Customer", ["PackageInstallType"] = 0, ["PackageIsLocked"] = true
			}
		};
		IApplicationClient client = Substitute.For<IApplicationClient>();
		string selectBody = null;
		client.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(SelectUrlSuffix)),
				Arg.Do<string>(value => selectBody = value), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { rows, success = true }));
		ISysSettingsManager sut = BuildSut(client);

		// Act
		PackageBindingRows result = sut.ReadPackageBindingRows("SysSettings");

		// Assert
		result.Rows.Should().BeEquivalentTo([
				new PackageBindingRow(uId, "SysSettings_UsrA", "{}", "UsrPkg", "Customer", 0, true)
			],
			because: "the pre-flight decides editability from these facts");
		result.Truncated.Should().BeFalse(because: "one row is far below the cap");
		using JsonDocument document = JsonDocument.Parse(selectBody);
		document.RootElement.GetProperty("rowCount").GetInt32().Should().Be(SysSettingsManager.PackageBindingRowCap,
			because: "the read is capped, and a capped read is reported as incomplete");
		selectBody.Should().Contain("SysSchema.Name", because: "only bindings of the schema are read");
	}

	[Test]
	[Description("A binding read that returns as many rows as the cap is reported as truncated, so the pre-flight refuses instead of missing a binding.")]
	public void ReadPackageBindingRows_ShouldReportTruncated_WhenTheCapIsReached() {
		// Arrange
		var rows = Enumerable.Range(0, SysSettingsManager.PackageBindingRowCap)
			.Select(index => new Dictionary<string, object> { ["Name"] = $"B{index}" })
			.ToArray();
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(SelectUrlSuffix)), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { rows, success = true }));
		ISysSettingsManager sut = BuildSut(client);

		// Act
		PackageBindingRows result = sut.ReadPackageBindingRows("SysSettings");

		// Assert
		result.Truncated.Should().BeTrue(because: "a full page may hide more bindings");
	}

	[TestCase("a29a3ba5-4b0d-de11-9a51-005056c00008", null, SysSettingAdminUnitKind.AllEmployees)]
	[TestCase("720b771c-e7a7-4f31-9cfb-52cd21c3739f", 6, SysSettingAdminUnitKind.AllExternalUsers)]
	[TestCase("11111111-1111-1111-1111-111111111111", 4, SysSettingAdminUnitKind.User)]
	[TestCase("11111111-1111-1111-1111-111111111111", 7, SysSettingAdminUnitKind.User)]
	[TestCase("11111111-1111-1111-1111-111111111111", 5, SysSettingAdminUnitKind.PortalUser)]
	[TestCase("11111111-1111-1111-1111-111111111111", 0, SysSettingAdminUnitKind.Role)]
	[TestCase("11111111-1111-1111-1111-111111111111", null, SysSettingAdminUnitKind.Role)]
	[Description("The well-known groups are recognised by Id before the type, users by types 4, 7 and 5, and everything else is a role.")]
	public void KindOf_ShouldClassifyTheUnit_WhenGivenItsIdAndType(string unitId, int? type, string expected) {
		// Arrange
		Guid id = new(unitId);

		// Act
		string kind = SysSettingValueUnit.KindOf(id, type);

		// Assert
		kind.Should().Be(expected, because: "the preview counts user values apart from role values");
	}

	private static Dictionary<string, object> UnitRow(Guid rowId, Guid unitId, string name, int type) =>
		new() { ["Id"] = rowId, ["AdminUnit"] = unitId, ["AdminUnitName"] = name, ["AdminUnitType"] = type };

	private static ISysSettingsManager BuildSut(IApplicationClient client) {
		BindingsModule module = new(FileSystem);
		IServiceProvider container = module.Register(new EnvironmentSettings {
			Uri = "https://localhost", Login = "Supervisor", Password = "Supervisor", IsNetCore = false
		});
		return new SysSettingsManager(client, container.GetRequiredService<IServiceUrlBuilder>(),
			new DataProviderMock(), container.GetRequiredService<IWorkingDirectoriesProvider>(),
			container.GetRequiredService<IFileSystem>(), FileSystem, Substitute.For<ILogger>());
	}
}
