using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the DB-first data-binding MCP tools.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("data-binding-db")]
[NonParallelizable]
public sealed class DataBindingDbToolE2ETests : DataBindingDbFixtureBase {

	[Test]
	[Description("Exposes every DB-first data-binding MCP tool via the get-tool-contract compact index so callers can discover and invoke them on the lazy surface.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("DB-first data-binding tools are discoverable on the lazy surface")]
	[AllureDescription("Verifies that create-data-binding-db, upsert-data-binding-row-db, remove-data-binding-row-db, read-data-binding-db, and delete-data-binding-db are discoverable via the get-tool-contract compact index.")]
	public async Task DataBindingDbTools_Should_Be_Listed_By_MCP_Server() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		IReadOnlyCollection<string> toolNames =
			await arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(CreateDbToolName,
			because: "create-data-binding-db must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list");
		toolNames.Should().Contain(UpsertRowDbToolName,
			because: "upsert-data-binding-row-db must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list");
		toolNames.Should().Contain(RemoveRowDbToolName,
			because: "remove-data-binding-row-db must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list");
	toolNames.Should().Contain(ReadDbToolName,
			because: "read-data-binding-db must be discoverable on the lazy surface, otherwise agents keep exporting the whole package to prove a projection");
		toolNames.Should().Contain(DeleteDbToolName,
			because: "delete-data-binding-db must be discoverable on the lazy surface (get-tool-contract compact index) even though it is not resident in tools/list");
	}

	[Test]
	[Description("Creates a DB-first data binding through MCP on a real Creatio environment, verifying the command exits with code 0 and emits a completion message.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("Create DB-first data binding succeeds on real environment")]
	[AllureDescription("Uses the real clio MCP server to invoke create-data-binding-db against a reachable Creatio sandbox environment and verifies the tool completes without error.")]
	public async Task CreateDataBindingDb_Should_Succeed_On_Real_Environment() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = $"UsrDbE2E{arrangeContext.PackageName}",
				["rows"] = """[{"values":{"Name":"E2E DB binding row"}}]"""
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 0,
			"create-data-binding-db should succeed when a reachable environment and valid schema are provided");
		AssertIncludesInfoMessage(result,
			"successful create-data-binding-db execution should emit a completion message");
	}

	[Test]
	[Description("resolve-only answers through MCP what the call would do with each row and writes nothing: the same binding does not exist afterwards.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("create-data-binding-db resolve-only answers the row decisions and creates no binding")]
	[AllureDescription("Calls create-data-binding-db with resolve-only for a new Lookup row through the real clio MCP server, verifies the create decision with a null id, and verifies with read-data-binding-db that no binding was saved.")]
	public async Task CreateDataBindingDb_Should_Write_Nothing_When_Resolve_Only() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string bindingName = $"UsrResolveE2E{arrangeContext.PackageName}";

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = bindingName,
				["rows"] = $"[{{\"values\":{{\"Name\":\"{bindingName}\"}}}}]",
				["resolve-only"] = true
			});
		CommandExecutionActResult readResult = await ActCommandAsync(
			arrangeContext,
			ReadDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = bindingName
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 0, "a valid call resolves");
		AssertOutputContains(result, "nothing was written", "the answer must say it is not the real call");
		AssertCommandExitCode(readResult, 1, "resolve-only must not save the binding");
	}

	[Test]
	[Description("Reports through MCP that a DB-first binding exists only in the database exactly when the environment is in file system development mode, naming pkg-to-file-system as the step that writes it into the package folder (GitHub #1747).")]
	[AllureTag(CreateDbToolName)]
	[AllureName("Create DB-first data binding reports the package folder gap only in file system mode")]
	[AllureDescription("Creates a binding through the real clio MCP server, reads the sandbox's file system development mode with get-fsm-mode, and verifies the result carries the database-only warning naming pkg-to-file-system when the mode is on, and no such warning when it is off.")]
	public async Task CreateDataBindingDb_Should_Report_Package_Folder_Gap_Only_In_File_System_Mode() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string bindingName = $"UsrDbFsmE2E{arrangeContext.PackageName}";

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = bindingName,
				["rows"] = """[{"values":{"Name":"E2E FSM gap row"}}]"""
			});
		// get-fsm-mode derives the mode from GetApplicationInfo (useStaticFileContent), while the writer reads
		// WorkspaceExplorerService.GetIsFileDesignMode. Both follow the same fileDesignMode switch on a stand
		// configured by turn-fsm; a stand where the two disagree fails here, and that disagreement is worth seeing.
		FsmModeStatusEnvelope fsmStatus = FsmModeStatusResultParser.Extract(
			await arrangeContext.Session.CallToolAsync(
				FsmModeTool.GetFsmModeToolName,
				new Dictionary<string, object?> { ["environmentName"] = arrangeContext.EnvironmentName },
				arrangeContext.CancellationTokenSource.Token));
		bool fileDesignModeOn = string.Equals(fsmStatus.Mode, "on", System.StringComparison.OrdinalIgnoreCase);
		TestContext.Out.WriteLine($"Sandbox file system development mode: {fsmStatus.Mode}; asserting the "
			+ (fileDesignModeOn ? "warning" : "absence of any warning") + ".");

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 0,
			"the warning must never turn a saved binding into a failure that a caller would retry");
		AssertIncludesInfoMessage(result,
			"a saved binding still reports its completion message next to any warning");
		AssertOutputDoesNotContain(result, "could not read whether file system development mode is enabled",
			"the real GetIsFileDesignMode request must be readable, or every binding write carries a conditional warning");
		if (fileDesignModeOn) {
			AssertOutputContains(result, $"Data/{bindingName}",
				"in file system development mode the result must name the package folder that lacks the binding");
			AssertOutputContains(result, LoadPackagesTool.LoadPackagesToFileSystemToolName,
				"in file system development mode the result must name the command that writes the binding to disk");
		} else {
			AssertOutputDoesNotContain(result, LoadPackagesTool.LoadPackagesToFileSystemToolName,
				"with file system development mode off the package folder on disk is not the source of the package, so there is nothing to warn about");
			AssertOutputDoesNotContain(result, $"Data/{bindingName}",
				"with file system development mode off no package folder is named");
		}
	}

	[Test]
	[Description("Writes an existing DB-first binding to the workspace through create-data-binding with from-environment, reproducing the database binding UId and row instead of generating a new descriptor (ENG-106290).")]
	[AllureTag(CreateDbToolName)]
	[AllureTag(CreateDataBindingTool.CreateDataBindingToolName)]
	[AllureName("create-data-binding from-environment writes one DB binding to disk with the database UId")]
	[AllureDescription("Creates a DB-first Lookup binding with a known row Id through create-data-binding-db, reads its uId with read-data-binding-db, then calls create-data-binding with from-environment=true and no schema-name over the real MCP transport, and asserts that Data/<binding>/descriptor.json carries the database uId and data.json the row Id.")]
	public async Task CreateDataBinding_Should_Write_Db_Binding_With_Database_UId_When_From_Environment() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string bindingName = $"UsrFromEnvE2E{arrangeContext.PackageName}";
		string rowId = System.Guid.NewGuid().ToString();
		CommandExecutionActResult createDbResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = bindingName,
				["rows"] = $"[{{\"values\":{{\"Id\":\"{rowId}\",\"Name\":\"E2E from-environment row\"}}}}]"
			});
		AssertCommandExitCode(createDbResult, 0, "the DB binding must exist before it can be written to disk");
		CommandExecutionActResult readResult = await ActCommandAsync(
			arrangeContext,
			ReadDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = bindingName
			});
		AssertCommandExitCode(readResult, 0, "read-data-binding-db reports the uId the descriptor must carry");
		string databaseUId = System.Text.RegularExpressions.Regex.Match(
				string.Join("\n", readResult.Execution.Output!.Select(message => message.Value?.ToString() ?? string.Empty)),
				@"uId:\s+([0-9a-fA-F-]{36})")
			.Groups[1].Value;
		databaseUId.Should().NotBeEmpty(because: "read-data-binding-db prints the binding uId");

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			CreateDataBindingTool.CreateDataBindingToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = bindingName,
				["workspace-path"] = arrangeContext.WorkspacePath,
				["from-environment"] = true
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 0,
			"from-environment needs no schema-name and writes the stored binding when it exists");
		string bindingDirectoryPath = Path.Combine(
			arrangeContext.WorkspacePath, "packages", arrangeContext.PackageName, "Data", bindingName);
		string descriptorJson = await File.ReadAllTextAsync(Path.Combine(bindingDirectoryPath, "descriptor.json"));
		descriptorJson.Should().ContainEquivalentOf(databaseUId,
			because: "the folder must describe the database binding, not a newly generated one");
		string dataJson = await File.ReadAllTextAsync(Path.Combine(bindingDirectoryPath, "data.json"));
		dataJson.Should().ContainEquivalentOf(rowId, because: "data.json carries the stored row of the binding");
	}

	[Test]
	[Description("Keeps the stored 'update on install' mark on a binding column when upsert-data-binding-row-db re-saves the binding, so a row upsert into a binding written by the case designer or the case tools does not stop an install from renaming the value on the target environment.")]
	[AllureTag(CreateDbToolName)]
	[AllureTag(UpsertRowDbToolName)]
	[AllureName("upsert-data-binding-row-db keeps the stored update-on-install mark")]
	[AllureDescription("Creates a Lookup binding with one row through create-data-binding-db, marks its Name column 'update on install' in SysPackageSchemaDataColumn with odata-update (as the case tools do for a renamed stage value), upserts a second row with upsert-data-binding-row-db, and verifies with odata-read that the re-saved binding still marks Name and still keys on Id.")]
	public async Task UpsertDataBindingRowDb_Should_Keep_Stored_Force_Update_Mark() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string bindingName = $"UsrForceKeepE2E{arrangeContext.PackageName}";
		CommandExecutionActResult createResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = bindingName,
				["rows"] = $"[{{\"values\":{{\"Name\":\"E2E force keep {arrangeContext.PackageName}\"}}}}]"
			});
		AssertCommandExitCode(createResult, 0, "the binding must exist before its column is marked");
		string registrationId = await ReadSingleIdAsync(arrangeContext, "SysPackageSchemaData", "Name", bindingName);
		string nameColumnId = (await ReadBindingColumnAsync(arrangeContext, registrationId, "Name"))
			.GetProperty("Id").GetString()!;
		CommandExecutionActResult markResult = await ActCommandAsync(
			arrangeContext,
			ODataUpdateToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["entity"] = "SysPackageSchemaDataColumn",
				["id"] = nameColumnId,
				["data"] = new Dictionary<string, object?> { ["IsForceUpdate"] = true },
				["confirm"] = true
			});
		ODataWriteResponse markResponse = EntitySchemaStructuredResultParser.Extract<ODataWriteResponse>(markResult.CallResult);
		markResponse.Success.Should().BeTrue(
			because: $"the Name column must be marked 'update on install' before the upsert. Error: {markResponse.Error}");

		// Act
		CommandExecutionActResult upsertResult = await ActCommandAsync(
			arrangeContext,
			UpsertRowDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = bindingName,
				["values"] = $"{{\"Id\":\"{System.Guid.NewGuid()}\",\"Name\":\"E2E force keep second {arrangeContext.PackageName}\"}}"
			});
		CommandExecutionActResult readResult = await ActCommandAsync(
			arrangeContext,
			ReadDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = bindingName
			});
		System.Text.Json.JsonElement nameColumn = await ReadBindingColumnAsync(arrangeContext, registrationId, "Name");
		System.Text.Json.JsonElement idColumn = await ReadBindingColumnAsync(arrangeContext, registrationId, "Id");

		// Assert
		AssertToolCallSucceeded(upsertResult);
		AssertCommandExitCode(upsertResult, 0, "upsert-data-binding-row-db should add the row and re-save the binding");
		AssertCommandExitCode(readResult, 0, "read-data-binding-db must read the re-saved binding");
		AssertOutputContains(readResult, "rows:    2",
			"the upsert must have re-saved the binding with both rows, so the marks below come from that re-save");
		nameColumn.GetProperty("Id").GetString().Should().NotBe(nameColumnId,
			because: "SaveSchema rewrites the column rows, so the mark below was written by the re-save, not left over");
		nameColumn.GetProperty("IsForceUpdate").GetBoolean().Should().BeTrue(
			because: "the re-save must keep the stored 'update on install' mark on Name");
		idColumn.GetProperty("IsKey").GetBoolean().Should().BeTrue(
			because: "the binding must still key on Id");
	}

	[Test]
	[Description("Fails create-data-binding-db through MCP with exit code 1 when environment-name is empty, matching the command-layer validation guard.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("Create DB-first binding without environment fails with exit code 1")]
	[AllureDescription("Uses the real clio MCP server to invoke create-data-binding-db without an environment-name and verifies that the tool returns exit code 1 with an error message.")]
	public async Task CreateDataBindingDb_Should_Fail_Without_Environment() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = string.Empty,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "SysSettings"
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 1,
			"create-data-binding-db must reject empty environment-name with exit code 1");
		AssertIncludesErrorMessage(result,
			"create-data-binding-db should emit a human-readable validation error when environment-name is empty");
	}

	[Test]
	[Description("Fails upsert-data-binding-row-db through MCP with exit code 1 when environment-name is empty, matching the command-layer validation guard.")]
	[AllureTag(UpsertRowDbToolName)]
	[AllureName("Upsert DB-first row without environment fails with exit code 1")]
	[AllureDescription("Uses the real clio MCP server to invoke upsert-data-binding-row-db without an environment-name and verifies that the tool returns exit code 1 with an error message.")]
	public async Task UpsertDataBindingRowDb_Should_Fail_Without_Environment() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			UpsertRowDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = string.Empty,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = "UsrMissingBinding",
				["values"] = """{"Name":"Updated row"}"""
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 1,
			"upsert-data-binding-row-db must reject empty environment-name with exit code 1");
		AssertIncludesErrorMessage(result,
			"upsert-data-binding-row-db should emit a human-readable validation error when environment-name is empty");
	}

	[Test]
	[Description("Fails remove-data-binding-row-db through MCP with exit code 1 when environment-name is empty, matching the command-layer validation guard.")]
	[AllureTag(RemoveRowDbToolName)]
	[AllureName("Remove DB-first row without environment fails with exit code 1")]
	[AllureDescription("Uses the real clio MCP server to invoke remove-data-binding-row-db without an environment-name and verifies that the tool returns exit code 1 with an error message.")]
	public async Task RemoveDataBindingRowDb_Should_Fail_Without_Environment() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			RemoveRowDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = string.Empty,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = "UsrMissingBinding",
				["key-value"] = "4f41bcc2-7ed0-45e8-a1fd-474918966d15"
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 1,
			"remove-data-binding-row-db must reject empty environment-name with exit code 1");
		AssertIncludesErrorMessage(result,
			"remove-data-binding-row-db should emit a human-readable validation error when environment-name is empty");
	}

	[Test]
	[Description("Fails delete-data-binding-db through MCP with exit code 1 when environment-name is empty, matching the command-layer validation guard.")]
	[AllureTag(DeleteDbToolName)]
	[AllureName("Delete DB-first binding without environment fails with exit code 1")]
	[AllureDescription("Uses the real clio MCP server to invoke delete-data-binding-db without an environment-name and verifies that the tool returns exit code 1 with an error message.")]
	public async Task DeleteDataBindingDb_Should_Fail_Without_Environment() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			DeleteDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = string.Empty,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = "UsrMissingBinding"
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 1,
			"delete-data-binding-db must reject empty environment-name with exit code 1");
		AssertIncludesErrorMessage(result,
			"delete-data-binding-db should emit a human-readable validation error when environment-name is empty");
	}

	[Test]
	[Description("Deletes a DB-first binding that holds one row through MCP on a real Creatio environment and verifies the binding is gone from the package while the bound record is still in the table.")]
	[AllureTag(DeleteDbToolName)]
	[AllureTag(ReadDbToolName)]
	[AllureName("delete-data-binding-db drops the binding and keeps its record")]
	[AllureDescription("Creates a Lookup binding with one uniquely named row with create-data-binding-db, deletes the binding with delete-data-binding-db, then verifies that read-data-binding-db no longer finds the binding and that odata-read still returns the same Lookup record.")]
	public async Task DeleteDataBindingDb_Should_Delete_Binding_And_Keep_Record() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string bindingName = $"UsrDbDelE2E{arrangeContext.PackageName}";
		string rowName = $"E2E Delete Binding {arrangeContext.PackageName}";
		Dictionary<string, object?> bindingArgs = new() {
			["environment-name"] = arrangeContext.EnvironmentName,
			["package-name"] = arrangeContext.PackageName,
			["binding-name"] = bindingName
		};
		CommandExecutionActResult createResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = bindingName,
				["rows"] = $"[{{\"values\":{{\"Name\":\"{rowName}\"}}}}]"
			});
		AssertToolCallSucceeded(createResult);
		AssertCommandExitCode(createResult, 0, "the binding to delete must exist with one row first");
		string recordIdBeforeDelete = await ReadSingleIdAsync(arrangeContext, "Lookup", "Name", rowName);

		// Act
		CommandExecutionActResult deleteResult = await ActCommandAsync(arrangeContext, DeleteDbToolName, bindingArgs);
		CommandExecutionActResult readResult = await ActCommandAsync(arrangeContext, ReadDbToolName, bindingArgs);
		string recordIdAfterDelete = await ReadSingleIdAsync(arrangeContext, "Lookup", "Name", rowName);

		// Assert
		AssertToolCallSucceeded(deleteResult);
		AssertCommandExitCode(deleteResult, 0,
			"delete-data-binding-db should delete a binding that holds a row");
		AssertOutputContains(deleteResult, "(1 bound row). The records stay in the table.",
			"the result must say how many rows the binding held and that the records were left in the table");
		AssertToolCallSucceeded(readResult);
		AssertCommandExitCode(readResult, 1,
			"read-data-binding-db must no longer find the deleted binding in the package");
		recordIdAfterDelete.Should().Be(recordIdBeforeDelete,
			because: "deleting the binding must leave the bound Lookup record in the table");
	}

	[Test]
	[Description("Deletes a DB-first binding that holds no rows through MCP on a real Creatio environment, the case delete-data-binding-db exists for and remove-data-binding-row-db cannot reach, and verifies the binding is gone from the package.")]
	[AllureTag(DeleteDbToolName)]
	[AllureTag(ReadDbToolName)]
	[AllureName("delete-data-binding-db drops a binding that has no rows")]
	[AllureDescription("Creates a Lookup binding without rows with create-data-binding-db (no rows argument), deletes the binding with delete-data-binding-db, then verifies that the delete reports zero bound rows and that read-data-binding-db no longer finds the binding.")]
	public async Task DeleteDataBindingDb_Should_Delete_Binding_Without_Rows() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string bindingName = $"UsrDbDelEmptyE2E{arrangeContext.PackageName}";
		Dictionary<string, object?> bindingArgs = new() {
			["environment-name"] = arrangeContext.EnvironmentName,
			["package-name"] = arrangeContext.PackageName,
			["binding-name"] = bindingName
		};
		CommandExecutionActResult createResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = bindingName
			});
		AssertToolCallSucceeded(createResult);
		AssertCommandExitCode(createResult, 0, "the empty binding to delete must exist first");
		CommandExecutionActResult readBeforeDeleteResult =
			await ActCommandAsync(arrangeContext, ReadDbToolName, bindingArgs);
		AssertToolCallSucceeded(readBeforeDeleteResult);
		AssertCommandExitCode(readBeforeDeleteResult, 0,
			"the empty binding must be registered in the package before the delete, or the test proves nothing");

		// Act
		CommandExecutionActResult deleteResult = await ActCommandAsync(arrangeContext, DeleteDbToolName, bindingArgs);
		CommandExecutionActResult readResult = await ActCommandAsync(arrangeContext, ReadDbToolName, bindingArgs);

		// Assert
		AssertToolCallSucceeded(deleteResult);
		AssertCommandExitCode(deleteResult, 0,
			"delete-data-binding-db should delete a binding that holds no rows");
		AssertOutputContains(deleteResult, "(0 bound rows). The records stay in the table.",
			"the result must say that the deleted binding held no rows");
		AssertToolCallSucceeded(readResult);
		AssertCommandExitCode(readResult, 1,
			"read-data-binding-db must no longer find the deleted binding in the package");
	}

	[Test]
	[Description("read-data-binding-db reaches its binding-resolution layer over the real MCP server and reports a human-readable failure for an unresolvable environment, so an agent never mistakes an unreachable read for a proven projection.")]
	[AllureTag(ReadDbToolName)]
	[AllureName("Read DB-first binding reports failure without an environment")]
	[AllureDescription("Invokes read-data-binding-db through the real clio MCP server with an empty environment-name and verifies the read fails with a readable message instead of returning an empty projection that would read as 'no columns shipped'.")]
	public async Task ReadDataBindingDb_Should_Fail_Without_Environment(){
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			ReadDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = string.Empty,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = "UsrMissingBinding"
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 1,
			"read-data-binding-db must reject empty environment-name with exit code 1");
		AssertIncludesErrorMessage(result,
			"an unresolvable read must say why, because an empty result would read as 'the binding ships no columns'");
	}

	[Test]
	[Description("Returns a binding-layer error when create-data-binding-db is called without the MCP args wrapper. On the lazy surface the call is dispatched through clio-run, so the same binding failure surfaces as an executor-wrapped error that still names the target tool.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("Create DB-first binding rejects malformed MCP envelope")]
	[AllureDescription("Uses the real clio MCP server to invoke create-data-binding-db without the args wrapper and verifies the binding layer rejects the malformed envelope before tool execution starts — either natively or via the clio-run dispatch on the lazy surface.")]
	public async Task CreateDataBindingDb_Should_Return_Invocation_Error_When_Args_Wrapper_Is_Missing() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		ModelContextProtocol.Protocol.CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			CreateDbToolName,
			new Dictionary<string, object?>(),
			arrangeContext.CancellationTokenSource.Token);

		// Assert
		AssertInvocationFailure(callResult, CreateDbToolName);
	}

	[Test]
	[Description("Returns a binding-layer error when upsert-data-binding-row-db receives a non-object args payload. On the lazy surface the hidden tool is dispatched through clio-run, so the malformed args payload fails binding clio-run's own args parameter and the diagnostic names clio-run instead of the target tool.")]
	[AllureTag(UpsertRowDbToolName)]
	[AllureName("Upsert DB-first row rejects malformed MCP envelope")]
	[AllureDescription("Uses the real clio MCP server to invoke upsert-data-binding-row-db with args set to a string and verifies the binding layer rejects the malformed envelope before tool execution starts; on the lazy surface the failure is reported against the clio-run executor.")]
	public async Task UpsertDataBindingRowDb_Should_Return_Invocation_Error_When_Args_Have_Invalid_Type() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		ModelContextProtocol.Protocol.CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			UpsertRowDbToolName,
			new Dictionary<string, object?> { ["args"] = "invalid" },
			arrangeContext.CancellationTokenSource.Token);

		// Assert
		// Lazy-surface routing: upsert-data-binding-row-db is not resident, so the session dispatches the
		// call through clio-run. The string "invalid" fails to deserialize into clio-run's own `args`
		// parameter, therefore the SDK binding diagnostic names 'clio-run' — not the target tool. The
		// intent is unchanged: a binding-layer failure with no structured payload.
		AssertInvocationFailure(callResult, ClioRunTool.ToolName);
	}

	[Test]
	[Description("Returns a binding-layer error when remove-data-binding-row-db is called without the MCP args wrapper. On the lazy surface the call is dispatched through clio-run, so the same binding failure surfaces as an executor-wrapped error that still names the target tool.")]
	[AllureTag(RemoveRowDbToolName)]
	[AllureName("Remove DB-first row rejects malformed MCP envelope")]
	[AllureDescription("Uses the real clio MCP server to invoke remove-data-binding-row-db without the args wrapper and verifies the binding layer rejects the malformed envelope before tool execution starts — either natively or via the clio-run dispatch on the lazy surface.")]
	public async Task RemoveDataBindingRowDb_Should_Return_Invocation_Error_When_Args_Wrapper_Is_Missing() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: false);

		// Act
		ModelContextProtocol.Protocol.CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			RemoveRowDbToolName,
			new Dictionary<string, object?>(),
			arrangeContext.CancellationTokenSource.Token);

		// Assert
		AssertInvocationFailure(callResult, RemoveRowDbToolName);
	}

	[Test]
	[Description("Re-running create-data-binding-db with the same row Name skips the insert and does not emit 'Created row' for the duplicate, but still succeeds and includes the existing row Id in the binding.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("create-data-binding-db skips insert for existing Name on re-run")]
	[AllureDescription("Uses the real clio MCP server to invoke create-data-binding-db twice with the same row Name against a reachable Creatio sandbox. Verifies the second call exits with code 0, does not emit a 'Created row' message for the duplicate, and succeeds without creating a phantom binding reference.")]
	public async Task CreateDataBindingDb_Should_Skip_Duplicate_Name_On_Rerun() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		const string rowName = "E2E Dedup Row";
		const string rowsJson = """[{"values":{"Name":"E2E Dedup Row"}}]""";
		var firstCallArgs = new Dictionary<string, object?> {
			["environment-name"] = arrangeContext.EnvironmentName,
			["package-name"] = arrangeContext.PackageName,
			["schema-name"] = "Lookup",
			["binding-name"] = $"UsrDedupE2E{arrangeContext.PackageName}",
			["rows"] = rowsJson
		};

		// Act - first call inserts the row
		CommandExecutionActResult firstResult = await ActCommandAsync(arrangeContext, CreateDbToolName, firstCallArgs);

		// Act - second call with the same Name must skip the insert
		CommandExecutionActResult secondResult = await ActCommandAsync(arrangeContext, CreateDbToolName, firstCallArgs);

		// Assert
		AssertToolCallSucceeded(firstResult);
		AssertCommandExitCode(firstResult, 0, "first create-data-binding-db should succeed and insert the row");
		AssertIncludesInfoMessage(firstResult, "first call should emit at least one info message");

		AssertToolCallSucceeded(secondResult);
		AssertCommandExitCode(secondResult, 0, "second create-data-binding-db should succeed even when the row Name already exists");
		secondResult.Execution.Output.Should().NotBeNull();
		secondResult.Execution.Output!
			.Where(m => m.MessageType == LogDecoratorType.Info)
			.Select(m => m.Value?.ToString() ?? string.Empty)
			.Should().NotContain(
				msg => msg.Contains("Created row") && msg.Contains(rowName),
				because: "duplicate Name must not produce a second INSERT and must not appear in the 'Created row' output");
	}

	[Test]
	[Description("Creates a DB-first binding for Account when the requested row references only supported columns, even if the runtime schema contains other unsupported columns.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("Create DB-first Account binding succeeds when unsupported runtime columns are unused")]
	[AllureDescription("Uses the real clio MCP server to invoke create-data-binding-db against Account on a reachable Creatio sandbox. Verifies the tool succeeds when only supported columns are referenced by the requested row payload.")]
	public async Task CreateDataBindingDb_Should_Succeed_For_Account_When_Unused_Unsupported_Runtime_Columns_Exist() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string bindingName = $"UsrAcctE2E{arrangeContext.PackageName}";
		string rowName = $"E2E Account {arrangeContext.PackageName}";

		// Act
		CommandExecutionActResult result = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Account",
				["binding-name"] = bindingName,
				["rows"] = $"[{{\"values\":{{\"Name\":\"{rowName}\"}}}}]"
			});

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 0,
			"create-data-binding-db should succeed for Account when the requested row only references supported columns");
		AssertIncludesInfoMessage(result,
			"successful Account DB-first binding creation should emit a completion message");
	}

	[Test]
	[Description("clio#1785/#1901: binds the SysSettingsValue row of a new Float system setting with a row that omits TextValue and reads the binding back with TextValue among its columns, because the platform reads both while it saves a SysSettingsValue binding and refused it with 'Value \"TextValue\" was not found.' when the row omitted them.")]
	[AllureTag(CreateDbToolName)]
	[AllureTag(ReadDbToolName)]
	[AllureName("create-data-binding-db binds a SysSettingsValue row whose payload omits TextValue")]
	[AllureDescription("Creates a uniquely-coded Float system setting with create-sys-setting, looks up its SysSettings and SysSettingsValue rows through odata-read, binds the definition, then binds the value row with create-data-binding-db naming its value columns but not TextValue, and reads the binding back with read-data-binding-db. Proves the binding is saved and carries TextValue although the row never named it.")]
	public async Task CreateDataBindingDb_Should_Bind_SysSettingsValue_Row_Without_TextValue_In_Payload() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string code = $"UsrE2EBind{System.Guid.NewGuid():N}"[..32];
		string bindingName = $"SysSettingsValue_{code}";
		CommandExecutionActResult createSettingResult = await ActCommandAsync(
			arrangeContext,
			SysSettingCreateTool.CreateSysSettingToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["code"] = code,
				["name"] = code,
				["value-type-name"] = "Float",
				["value"] = "100000"
			});
		AssertToolCallSucceeded(createSettingResult);
		string settingId = await ReadSingleIdAsync(arrangeContext, "SysSettings", "Code", code);
		string valueRowId = await ReadSingleIdAsync(arrangeContext, "SysSettingsValue", "SysSettings/Id", settingId);
		//SaveSchema refuses a value row whose SysSettings record no binding of the package ships ("Data is not
		//bound for connected object"), so the definition is bound first, as a shipped setting needs anyway.
		CommandExecutionActResult definitionBindingResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "SysSettings",
				["binding-name"] = $"SysSettings_{code}",
				["rows"] = $"[{{\"values\":{{\"Id\":\"{settingId}\",\"Code\":\"{code}\"}}}}]"
			});
		AssertToolCallSucceeded(definitionBindingResult);
		AssertCommandExitCode(definitionBindingResult, 0,
			"the SysSettings definition must be bound before the value row that references it");

		// Act
		CommandExecutionActResult createBindingResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "SysSettingsValue",
				["binding-name"] = bindingName,
				["rows"] =
					$"[{{\"values\":{{\"Id\":\"{valueRowId}\",\"SysSettings\":\"{settingId}\","
					+ $"\"SysAdminUnit\":\"{SysAdminUnitIds.AllEmployees}\",\"IsDef\":false,\"FloatValue\":100000}}}}]"
			});
		CommandExecutionActResult readResult = await ActCommandAsync(
			arrangeContext,
			ReadDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = bindingName
			});

		// Assert
		AssertToolCallSucceeded(createBindingResult);
		AssertCommandExitCode(createBindingResult, 0,
			"a SysSettingsValue binding whose row omits TextValue must be saved, not refused by the platform's SecureText check");
		AssertToolCallSucceeded(readResult);
		AssertCommandExitCode(readResult, 0, "the saved SysSettingsValue binding must read back");
		AssertOutputContains(readResult, "TextValue=",
			"the binding must carry TextValue, the column the platform reads while it saves a SysSettingsValue binding");
		AssertOutputContains(readResult, "FloatValue=",
			"the binding must carry the value column the row named");
	}

	[Test]
	[Description("Refuses create-data-binding-db on the SysSettingsValue row of a SecureText setting and leaves no binding behind, because the projected TextValue would otherwise ship the secret in the package.")]
	[AllureTag(CreateDbToolName)]
	[AllureTag(ReadDbToolName)]
	[AllureName("create-data-binding-db refuses a SecureText setting value")]
	[AllureDescription("Creates a uniquely-coded SecureText system setting with create-sys-setting, looks up its SysSettingsValue row through odata-read, asks create-data-binding-db to bind it, and verifies the call fails naming SecureText and that read-data-binding-db finds no such binding in the package.")]
	public async Task CreateDataBindingDb_Should_Refuse_SecureText_SysSettingsValue_Row() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string code = $"UsrE2ESecret{System.Guid.NewGuid():N}"[..32];
		string bindingName = $"SysSettingsValue_{code}";
		CommandExecutionActResult createSettingResult = await ActCommandAsync(
			arrangeContext,
			SysSettingCreateTool.CreateSysSettingToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["code"] = code,
				["name"] = code,
				["value-type-name"] = "SecureText",
				["value"] = "e2e-not-a-real-secret"
			});
		AssertToolCallSucceeded(createSettingResult);
		string settingId = await ReadSingleIdAsync(arrangeContext, "SysSettings", "Code", code);
		string valueRowId = await ReadSingleIdAsync(arrangeContext, "SysSettingsValue", "SysSettings/Id", settingId);

		// Act
		CommandExecutionActResult createBindingResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "SysSettingsValue",
				["binding-name"] = bindingName,
				["rows"] = $"[{{\"values\":{{\"Id\":\"{valueRowId}\",\"SysSettings\":\"{settingId}\"}}}}]"
			});
		CommandExecutionActResult readResult = await ActCommandAsync(
			arrangeContext,
			ReadDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = bindingName
			});

		// Assert
		AssertCommandExitCode(createBindingResult, 1,
			"a SecureText setting's value must be refused rather than bound into the package");
		AssertOutputContains(createBindingResult, "SecureText",
			"the refusal must say the setting is SecureText so the caller ships only its definition");
		AssertCommandExitCode(readResult, 1,
			"the refused call must not leave a SysSettingsValue binding behind in the package");
	}

	/// <summary>Reads one stored column of a binding registration, with its key and "update on install" marks.</summary>
	private static async Task<System.Text.Json.JsonElement> ReadBindingColumnAsync(
		DataBindingDbArrangeContext arrangeContext, string registrationId, string columnName) {
		CommandExecutionActResult readResult = await ActCommandAsync(
			arrangeContext,
			ODataReadToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["entity"] = "SysPackageSchemaDataColumn",
				["select"] = new[] { "Id", "ColumnName", "IsKey", "IsForceUpdate" },
				["filters"] = new {
					all = new object[] {
						new { field = "SysPackageSchemaData/Id", op = "eq", value = registrationId },
						new { field = "ColumnName", op = "eq", value = columnName }
					}
				},
				["top"] = 2
			});
		ODataReadResponse response = EntitySchemaStructuredResultParser.Extract<ODataReadResponse>(readResult.CallResult);
		response.Success.Should().BeTrue(
			because: $"odata-read of the binding's {columnName} column must succeed. Error: {response.Error}");
		System.Text.Json.JsonElement rows = response.Value!.Value;
		rows.GetArrayLength().Should().Be(1,
			because: $"the binding stores exactly one {columnName} column");
		return rows[0];
	}

	private static async Task<string> ReadSingleIdAsync(
		DataBindingDbArrangeContext arrangeContext, string entity, string field, string value) {
		CommandExecutionActResult readResult = await ActCommandAsync(
			arrangeContext,
			ODataReadToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["entity"] = entity,
				["select"] = new[] { "Id" },
				["filters"] = new { all = new[] { new { field, op = "eq", value } } },
				["top"] = 2
			});
		ODataReadResponse response = EntitySchemaStructuredResultParser.Extract<ODataReadResponse>(readResult.CallResult);
		response.Success.Should().BeTrue(
			because: $"odata-read of {entity} by {field} must succeed. Error: {response.Error}");
		System.Text.Json.JsonElement rows = response.Value!.Value;
		rows.GetArrayLength().Should().Be(1,
			because: $"exactly one {entity} record must match {field} = {value}");
		return rows[0].GetProperty("Id").GetString()!;
	}

	[Test]
	[Description("Upserts a row whose Id exists in the table but is not yet bound to the target binding, and verifies the row is UPDATED (exit 0) instead of failing with the insert-required-field error, proving the live-but-unbound adoption path over the real MCP wire.")]
	[AllureTag(UpsertRowDbToolName)]
	[AllureName("upsert-data-binding-row-db adopts and updates a live-but-unbound row")]
	[AllureDescription("Seeds a Lookup row in one binding, establishes a second empty binding, then upserts that row's Id into the second binding. Verifies the upsert exits 0 by updating the existing row rather than attempting an insert that would fail because required columns are absent.")]
	public async Task UpsertDataBindingRowDb_Should_Update_Live_Row_When_Unbound_In_Target_Binding() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string targetBindingName = $"UsrAdoptTarget{arrangeContext.PackageName}";
		string rowName = $"E2E Adopt {arrangeContext.PackageName}";
		// Caller-supplied Id so the seeded row is known up front (odata-create echoes it back).
		string createdRowId = System.Guid.NewGuid().ToString();

		// Act - seed the Lookup row UNBOUND via odata-create: it inserts the row into the table WITHOUT
		// binding it, so the row is genuinely live-but-unbound in the target binding. Seeding via
		// create-data-binding-db would BIND the record, and the platform forbids binding the same record in a
		// second binding of the same schema+package - which is not the scenario this test exercises.
		CommandExecutionActResult seedResult = await ActCommandAsync(
			arrangeContext,
			ODataCreateToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["entity"] = "Lookup",
				["rows"] = new[] {
					new Dictionary<string, object?> { ["Id"] = createdRowId, ["Name"] = rowName }
				}
			});
		AssertToolCallSucceeded(seedResult);

		// Act - establish a SEPARATE empty binding so the seeded row exists in the table but is NOT bound here
		CommandExecutionActResult targetBindingResult = await ActCommandAsync(
			arrangeContext,
			CreateDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = "Lookup",
				["binding-name"] = targetBindingName
			});
		AssertToolCallSucceeded(targetBindingResult);
		AssertCommandExitCode(targetBindingResult, 0, "establishing the empty target binding should succeed");

		// Act - upsert the seeded row's Id into the empty target binding
		CommandExecutionActResult upsertResult = await ActCommandAsync(
			arrangeContext,
			UpsertRowDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["binding-name"] = targetBindingName,
				["values"] = $"{{\"Id\":\"{createdRowId}\",\"Name\":\"{rowName} Updated\"}}"
			});

		// Assert
		AssertToolCallSucceeded(upsertResult);
		AssertCommandExitCode(upsertResult, 0,
			"upsert must UPDATE a row that exists in the table but is unbound in the target binding, not attempt an insert that fails on required columns");
	}

	[Test]
	[Description("ENG-105291: refuses create-data-binding-db through MCP when a row's localizations name a culture that is not active on the site, names the culture and the active cultures, and creates no row.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("create-data-binding-db refuses an inactive localization culture before any write")]
	[AllureDescription("Invokes create-data-binding-db with localizations in a culture the site does not have and verifies exit code 1, an error naming that culture and the active cultures, and no 'Created row' output.")]
	public async Task CreateDataBindingDb_Should_Refuse_Inactive_Localization_Culture_Before_Any_Write() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(arrangeContext, CreateDbToolName,
			BuildLocalizedRowArgs(arrangeContext, $"UsrLczRefuseE2E{arrangeContext.PackageName}", "xx-XX", "E2E refused row"));

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 1, "a culture the site does not have must refuse the whole call");
		AssertOutputContains(result, "Culture 'xx-XX' is not active on the site",
			"the refusal must name the culture the agent has to fix");
		AssertOutputContains(result, "nothing was written", "the refusal must say no write happened");
		AssertOutputDoesNotContain(result, "Created row", "the check runs before any row is inserted");
	}

	[Test]
	[Description("ENG-105291: stores a lookup value in an active culture other than the connected user's through create-data-binding-db over MCP, reads it back, and reports the record and culture written.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("create-data-binding-db stores and verifies a lookup value translation")]
	[AllureDescription("Discovers an active non-en-US culture from the refusal message, then creates a Lookup row with a translation in that culture and verifies exit code 0 and the 'Localized row' line; the tool itself fails when the value read back differs.")]
	public async Task CreateDataBindingDb_Should_Store_Lookup_Value_Translation() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string culture = await DiscoverActiveCultureOtherThanEnUsAsync(arrangeContext);

		// Act
		CommandExecutionActResult result = await ActCommandAsync(arrangeContext, CreateDbToolName,
			BuildLocalizedRowArgs(arrangeContext, $"UsrLczE2E{arrangeContext.PackageName}", culture!,
				$"E2E translated row {arrangeContext.PackageName}"));

		// Assert
		AssertToolCallSucceeded(result);
		AssertCommandExitCode(result, 0,
			"the translation is written and the value read back matches, otherwise the tool fails as not verified");
		AssertOutputContains(result, $"[{culture}]: Name", "the result lists the culture and column written per record");
	}

	[Test]
	[Description("ENG-105291: forwards seed-rows localizations of a sync-schemas seed-data operation to create-data-binding-db over MCP, so translations sent on the canonical batched path are written instead of dropped.")]
	[AllureTag(SchemaSyncTool.ToolName)]
	[AllureName("sync-schemas seed-rows carry lookup value translations")]
	[AllureDescription("Runs a sync-schemas seed-data operation on Lookup whose seed row carries localizations in an active non-en-US culture and verifies the seed-data result reports the 'Localized row' line for that culture.")]
	public async Task SyncSchemas_SeedRows_Should_Store_Lookup_Value_Translation() {
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string culture = await DiscoverActiveCultureOtherThanEnUsAsync(arrangeContext);
		string rowName = $"E2E seed translated {arrangeContext.PackageName}";

		// Act
		ModelContextProtocol.Protocol.CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			SchemaSyncTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["package-name"] = arrangeContext.PackageName,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "seed-data",
							["schema-name"] = "Lookup",
							["seed-rows"] = new object?[] {
								new Dictionary<string, object?> {
									["values"] = new Dictionary<string, object?> { ["Name"] = rowName },
									["localizations"] = new Dictionary<string, object?> {
										[culture] = new Dictionary<string, object?> { ["Name"] = $"{rowName} ({culture})" }
									}
								}
							}
						}
					}
				}
			},
			arrangeContext.CancellationTokenSource.Token);

		// Assert
		string diagnostics = DescribeCallResult(callResult);
		callResult.IsError.Should().NotBeTrue(because: $"the seed-data operation is valid. Result: {diagnostics}");
		diagnostics.Should().Contain($"[{culture}]: Name",
			because: "the seed-data result must report the translation written per record and culture, proving the localizations reached create-data-binding-db");
	}

	/// <summary>
	///     Reads the active cultures from the refusal of an impossible culture and returns one other than en-US,
	///     or ignores the test when the sandbox has none.
	/// </summary>
	private static async Task<string> DiscoverActiveCultureOtherThanEnUsAsync(DataBindingDbArrangeContext arrangeContext) {
		CommandExecutionActResult probe = await ActCommandAsync(arrangeContext, CreateDbToolName,
			BuildLocalizedRowArgs(arrangeContext, $"UsrLczProbeE2E{arrangeContext.PackageName}", "xx-XX", "E2E probe row"));
		string probeOutput = DescribeExecution(probe.Execution);
		System.Text.RegularExpressions.Match activeList = System.Text.RegularExpressions.Regex.Match(
			probeOutput, @"active cultures: (?<list>[^)]*)\)");
		string? culture = activeList.Groups["list"].Value
			.Split(',', System.StringSplitOptions.TrimEntries | System.StringSplitOptions.RemoveEmptyEntries)
			.FirstOrDefault(name => !string.Equals(name, "en-US", System.StringComparison.OrdinalIgnoreCase));
		if (culture is null) {
			Assert.Ignore($"The sandbox has no active culture besides en-US ({probeOutput}); activate one to run this test.");
		}

		return culture!;
	}

	private static Dictionary<string, object?> BuildLocalizedRowArgs(
		DataBindingDbArrangeContext arrangeContext, string bindingName, string culture, string rowName) =>
		new() {
			["environment-name"] = arrangeContext.EnvironmentName,
			["package-name"] = arrangeContext.PackageName,
			["schema-name"] = "Lookup",
			["binding-name"] = bindingName,
			["rows"] = System.Text.Json.JsonSerializer.Serialize(new[] {
				new Dictionary<string, object> {
					["values"] = new Dictionary<string, string> { ["Name"] = rowName },
					["localizations"] = new Dictionary<string, Dictionary<string, string>> {
						[culture] = new() { ["Name"] = $"{rowName} ({culture})" }
					}
				}
			})
		};

	private static void AssertIncludesInfoMessage(CommandExecutionActResult actResult, string because) {
		actResult.Execution.Output.Should().NotBeNullOrEmpty(
			because: "command execution should emit human-readable diagnostics");
		actResult.Execution.Output!.Should().Contain(message => message.MessageType == LogDecoratorType.Info,
			because: because);
	}

	private static void AssertIncludesErrorMessage(CommandExecutionActResult actResult, string because) {
		actResult.Execution.Output.Should().NotBeNullOrEmpty(
			because: "command execution should emit human-readable diagnostics");
		actResult.Execution.Output!.Should().Contain(message => message.MessageType == LogDecoratorType.Error,
			because: because);
	}

	private static void AssertInvocationFailure(ModelContextProtocol.Protocol.CallToolResult callResult, string toolName) {
		callResult.IsError.Should().BeTrue(
			because: $"malformed MCP envelopes for {toolName} should be rejected before tool execution starts");
		callResult.StructuredContent.Should().BeNull(
			because: "invocation-level MCP failures should not return structured command output");
		string diagnostics = DescribeCallResult(callResult);
		diagnostics.Should().Contain(toolName,
			because: "the invocation failure should identify the affected MCP tool");
		// Accept every binding-layer surface, all of which report the same contract the asserts above
		// pin — the call failed before the tool ran, with no structured payload:
		//   * the contracted pre-method binder diagnostic ("invalid-parameter-type: argument '<name>' for
		//     MCP tool '<tool>' must be …");
		//   * the native SDK message ("An error occurred invoking '<tool>'." / "Failed to deserialize
		//     argument 'args' for MCP tool '<tool>'");
		//   * the clio-run executor wrapper ("Error: tool '<tool>' failed: …");
		//   * ENG-95885's shape-naming variant, which PRE-EMPTS the raw serializer text whenever an
		//     argument the tool expects as a JSON OBJECT arrives as a JSON string ("… must be a JSON
		//     object, not a JSON string."). That replacement is the point of the change — "…
		//     BytePositionInLine: 31" told an agent nothing about the shape it should have sent.
		diagnostics.Should().MatchRegex(
			"(?is)(invalid-parameter-type|an error occurred invoking|failed to deserialize argument|failed|must be a JSON object)",
			because: "the diagnostic should describe a binding-layer failure whether it is raised natively, wrapped by the clio-run executor, or named as the required argument shape");
	}

	#region Printable File column (ENG-109311)

	private const string PrintableSchema = "SysModuleReport";
	private static readonly System.TimeSpan PrintableCaseTimeout = System.TimeSpan.FromMinutes(10);
	private bool _printablesSwept;

	[Test]
	[Description("Binds a probe printable's File with create-data-binding-db, the row naming File with null, then re-saves the binding with no rows: read-data-binding-db still lists File with the template's size.")]
	[AllureTag(CreateDbToolName)]
	[AllureTag(ReadDbToolName)]
	[AllureName("create-data-binding-db keeps a stored File column on a re-save")]
	public async Task CreateDataBindingDb_Should_Keep_File_On_A_Resave_Without_Rows() {
		// Arrange
		PrintableProbeClient client = await StartPrintableCaseAsync();
		using CancellationTokenSource cancellation = new(PrintableCaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = System.Guid.NewGuid().ToString("N")[..8];
		System.Guid printableId = System.Guid.NewGuid();
		string bindingName = $"{PrintableProbeClient.Prefix}{suffix}";
		try {
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			string template = await CreateProbePrintableAsync(client, ledger, printableId, suffix, token);
			CommandExecutionEnvelope created = await client.CallCommandAsync(CreateDbToolName,
				PrintableBindingArgs(client, packageName, bindingName, [printableId]), token);

			// Act
			CommandExecutionEnvelope resaved = await client.CallCommandAsync(CreateDbToolName,
				PrintableBindingArgs(client, packageName, bindingName, null), token);
			CommandExecutionEnvelope read = await client.ReadBindingAsync(packageName, bindingName, token);

			// Assert
			PrintableProbeClient.AssertExitCode(created, 0, "File is bound with null and adopted from the live row");
			PrintableProbeClient.AssertExitCode(resaved, 0, "a re-save with no rows keeps the binding's rows");
			PrintableProbeClient.AssertExitCode(read, 0, "the binding must be readable");
			PrintableProbeClient.BinarySize(read, printableId).Should().Be(new FileInfo(template).Length,
				because: "the re-save keeps the stored File column, so the snapshot still holds the template");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("Marks File with force-update-columns, uploads another template and refreshes the binding: the snapshot's File value becomes the new template, its hash included, ModifiedOn advances at full precision, and a refresh of an unknown binding is refused.")]
	[AllureTag(CreateDbToolName)]
	[AllureName("create-data-binding-db --refresh re-snapshots a new template")]
	public async Task CreateDataBindingDb_Should_Refresh_The_Snapshot_With_A_New_Template() {
		// Arrange
		PrintableProbeClient client = await StartPrintableCaseAsync();
		using CancellationTokenSource cancellation = new(PrintableCaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = System.Guid.NewGuid().ToString("N")[..8];
		System.Guid printableId = System.Guid.NewGuid();
		string bindingName = $"{PrintableProbeClient.Prefix}{suffix}";
		try {
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			await CreateProbePrintableAsync(client, ledger, printableId, suffix, token);
			Dictionary<string, object?> createArgs = PrintableBindingArgs(client, packageName, bindingName, [printableId]);
			createArgs["force-update-columns"] = new[] { "File" };
			PrintableProbeClient.AssertExitCode(await client.CallCommandAsync(CreateDbToolName, createArgs, token), 0,
				"the binding with a force-updated File must be created");
			string? modifiedBefore = await client.ReadBindingModifiedOnAsync(packageName, bindingName, token);
			string newTemplate = PrintableProbeClient.WriteTemplateVariant(ledger, suffix, $"{bindingName} refreshed");
			await client.UploadTemplateAsync(printableId, newTemplate, token);
			Dictionary<string, object?> refreshArgs = PrintableBindingArgs(client, packageName, bindingName, null);
			refreshArgs["refresh"] = true;
			Dictionary<string, object?> unknownArgs = PrintableBindingArgs(client, packageName, $"{bindingName}Missing", null);
			unknownArgs["refresh"] = true;

			// Act
			CommandExecutionEnvelope refreshed = await client.CallCommandAsync(CreateDbToolName, refreshArgs, token);
			CommandExecutionEnvelope unknown = await client.CallCommandAsync(CreateDbToolName, unknownArgs, token);
			string? modifiedAfter = await client.ReadBindingModifiedOnAsync(packageName, bindingName, token);
			ExportedBinding exported = await client.ExportBindingAsync(ledger, packageName, bindingName, token);

			// Assert
			PrintableProbeClient.AssertExitCode(refreshed, 0, "a refresh re-saves the binding as stored");
			JsonElement file = PrintableProbeClient.DescriptorColumn(exported.Descriptor, "File");
			file.GetProperty("IsForceUpdate").GetBoolean().Should().BeTrue(because: "the refresh keeps the stored mark");
			string? value = PrintableProbeClient.ExportedValue(exported.Data, printableId,
				file.GetProperty("ColumnUId").GetGuid());
			value.Should().NotBeNull(because: "the snapshot holds the printable's File value");
			System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Convert.FromBase64String(value!)))
				.ToLowerInvariant().Should().Be(PrintableProbeClient.Sha256(newTemplate),
					because: "the refresh snapshots the template uploaded after the binding was created");
			modifiedBefore.Should().NotBeNull(because: "the binding exists before the refresh");
			modifiedAfter.Should().NotBeNull(because: "the binding exists after the refresh");
			System.DateTimeOffset.Parse(modifiedAfter!, CultureInfo.InvariantCulture).Should().BeAfter(
				System.DateTimeOffset.Parse(modifiedBefore!, CultureInfo.InvariantCulture),
				because: "the refresh saves the binding again, so ModifiedOn advances");
			PrintableProbeClient.AssertExitCode(unknown, 1, "there is nothing to refresh in a binding that does not exist");
			PrintableProbeClient.Text(unknown).Should().Contain("does not exist",
				because: "the refusal says the binding is unknown");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("A binding holds two probe printables with File. upsert-data-binding-row-db changes the first one's Caption: the binding still lists File for both, and the live template is unchanged. remove-data-binding-row-db on the second keeps File for the first and deletes the second printable's live row, as the tool does.")]
	[AllureTag(UpsertRowDbToolName)]
	[AllureTag(RemoveRowDbToolName)]
	[AllureName("upsert and remove row keep a stored File column")]
	public async Task UpsertAndRemoveRowDb_Should_Keep_File_Of_The_Other_Rows() {
		// Arrange
		PrintableProbeClient client = await StartPrintableCaseAsync();
		using CancellationTokenSource cancellation = new(PrintableCaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = System.Guid.NewGuid().ToString("N")[..8];
		System.Guid firstId = System.Guid.NewGuid();
		System.Guid secondId = System.Guid.NewGuid();
		string bindingName = $"{PrintableProbeClient.Prefix}{suffix}";
		try {
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			string template = await CreateProbePrintableAsync(client, ledger, firstId, $"{suffix}A", token);
			await CreateProbePrintableAsync(client, ledger, secondId, $"{suffix}B", token);
			PrintableProbeClient.AssertExitCode(await client.CallCommandAsync(CreateDbToolName,
				PrintableBindingArgs(client, packageName, bindingName, [firstId, secondId]), token), 0,
				"the binding of two printables with File must be created");
			long templateSize = new FileInfo(template).Length;
			string downloaded = PrintableProbeClient.NewTempPath(ledger, suffix, ".docx");

			// Act
			CommandExecutionEnvelope upserted = await client.CallCommandAsync(UpsertRowDbToolName,
				new Dictionary<string, object?> {
					["environment-name"] = client.EnvironmentName,
					["package-name"] = packageName,
					["binding-name"] = bindingName,
					["values"] = JsonSerializer.Serialize(new Dictionary<string, object?> {
						["Id"] = firstId, ["Caption"] = $"{bindingName}Renamed"
					})
				}, token);
			CommandExecutionEnvelope afterUpsert = await client.ReadBindingAsync(packageName, bindingName, token);
			CommandExecutionEnvelope download = await client.CallCommandAsync(DownloadPrintableTemplateTool.ToolName,
				new Dictionary<string, object?> {
					["environment-name"] = client.EnvironmentName,
					["printable-id"] = firstId.ToString(),
					["file-name"] = downloaded
				}, token);
			CommandExecutionEnvelope removed = await client.CallCommandAsync(RemoveRowDbToolName,
				new Dictionary<string, object?> {
					["environment-name"] = client.EnvironmentName,
					["package-name"] = packageName,
					["binding-name"] = bindingName,
					["key-value"] = secondId.ToString()
				}, token);
			CommandExecutionEnvelope afterRemove = await client.ReadBindingAsync(packageName, bindingName, token);
			string? secondLive = await client.ReadFirstIdAsync(PrintableSchema, "Id", secondId.ToString(), token);
			if (secondLive is null) {
				ledger.Printables.Remove(secondId);
			}

			// Assert
			PrintableProbeClient.AssertExitCode(upserted, 0, "the Caption of the first printable must be updated");
			PrintableProbeClient.AssertExitCode(afterUpsert, 0, "the binding must be readable after the upsert");
			PrintableProbeClient.BinarySize(afterUpsert, firstId).Should().Be(templateSize,
				because: "an upsert of a non-binary column keeps the stored File of the row it changes");
			PrintableProbeClient.BinarySize(afterUpsert, secondId).Should().Be(templateSize,
				because: "an upsert keeps the stored File of the other rows");
			PrintableProbeClient.AssertExitCode(download, 0, "the live template must be downloadable");
			PrintableProbeClient.Sha256(downloaded).Should().Be(PrintableProbeClient.Sha256(template),
				because: "the DB path never writes a binary value, so the live template is unchanged");
			PrintableProbeClient.AssertExitCode(removed, 0, "the second row must be removed from the binding");
			PrintableProbeClient.AssertExitCode(afterRemove, 0, "the binding must be readable after the removal");
			PrintableProbeClient.BinarySize(afterRemove, firstId).Should().Be(templateSize,
				because: "removing another row keeps the stored File of the first");
			PrintableProbeClient.Text(afterRemove).Should().NotContain($"Id={secondId}",
				because: "the removed row is no longer bound");
			secondLive.Should().BeNull(because: "remove-data-binding-row-db also deletes the live record");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	private async Task<PrintableProbeClient> StartPrintableCaseAsync() {
		PrintableProbeClient client = await PrintableProbeClient.StartAsync(Session, "DB-first printable binding E2E",
			sweep: !_printablesSwept);
		_printablesSwept = true;
		return client;
	}

	/// <summary>Creates a probe printable of Contact with the committed template and returns the template's path.</summary>
	private static async Task<string> CreateProbePrintableAsync(PrintableProbeClient client, ProbeLedger ledger,
		System.Guid printableId, string suffix, CancellationToken token) {
		string contactEntityId = await client.ReadContactEntityIdAsync(token);
		await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token);
		ledger.Printables.Add(printableId);
		string template = PrintableProbeClient.CopyTemplate(ledger, suffix);
		await client.UploadTemplateAsync(printableId, template, token);
		return template;
	}

	/// <summary>The create-data-binding-db arguments of a SysModuleReport binding; each row binds File with null.</summary>
	private static Dictionary<string, object?> PrintableBindingArgs(PrintableProbeClient client, string packageName,
		string bindingName, IReadOnlyList<System.Guid>? printableIds) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = client.EnvironmentName,
			["package-name"] = packageName,
			["schema-name"] = PrintableSchema,
			["binding-name"] = bindingName
		};
		if (printableIds is not null) {
			args["rows"] = JsonSerializer.Serialize(printableIds.Select(id => new Dictionary<string, object?> {
				["values"] = new Dictionary<string, object?> { ["Id"] = id, ["File"] = null }
			}));
		}
		return args;
	}

	#endregion

}
