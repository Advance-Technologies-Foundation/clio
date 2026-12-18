using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// Developer-local end-to-end proof of the object-rights read-modify-write against a REAL Creatio: the platform
/// facts the tools' safety rests on — the save envelope, that the untouched record/column collections stay
/// untouched, that the save keeps the All employees row an unadministered object is read with, that a revoke keeps
/// its row, the refusals of unnamed transitions, and that the switch turned off and on alone keeps every row — are
/// otherwise tested only against mocks.
/// </summary>
/// <remarks>
/// It publishes two schemas into a fixture-owned package, so it belongs to the destructive LocalOnly sub-tier
/// for the reason recorded on <see cref="DataBindingDbColorSchemaE2ETests"/>: create-entity-schema starts the
/// asynchronous global OData rebuild, which breaks concurrent tests on the same stand. The package — and with it
/// both schemas and their rights — is deleted by the fixture teardown on every outcome.
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[Category("McpE2E.Manual")]
[Category("LocalOnly")]
[Explicit("Publishes schemas and changes their object permissions on the stand; run it by hand against a leased sandbox.")]
// [AllureNUnit] is intentionally omitted, for the reason recorded on EntitySchemaToolE2ETests: the adapter's
// lifecycle hooks deadlock a fixture with many sequential awaited MCP calls, and a hang would stop the
// `await using` teardown that deletes the fixture package. The [Allure*] metadata attributes are unaffected.
[AllureFeature(SetObjectRightsTool.ToolName)]
[NonParallelizable]
public sealed class ObjectRightsSandboxE2ETests : DataBindingDbFixtureBase {

	private const string ExternalUsers = "720b771c-e7a7-4f31-9cfb-52cd21c3739f";
	private const string AllEmployees = "a29a3ba5-4b0d-de11-9a51-005056c00008";

	[Test]
	[Description("On a real stand, one object per call: an unnamed enable is refused and writes nothing; a named enable grants read on a disposable object and, in its own call, on its lookup, keeping All employees; record and column administration stay untouched; a revoke keeps the row; a revoke of the last granting row is refused; a disable alone turns the switch off keeping every row with its operations, and an enable alone turns it back on with the same rows; each repeated switch call changes nothing.")]
	[AllureTag(SetObjectRightsTool.ToolName)]
	[AllureTag(GetObjectRightsTool.ToolName)]
	[AllureName("object-rights read-modify-write round-trips on a real Creatio stand")]
	[AllureDescription("Creates a disposable lookup and an object referencing it, shows an unnamed enable is refused, grants All external users read on each object in its own call with enable-operation-permissions, reads them back, checks record/column administration is untouched, revokes the grantee (its row stays), proves the no-granting-row refusal, then turns the switch off and on with the flags alone and checks the rows survive both. The fixture package is deleted in teardown.")]
	public async Task ObjectRights_Should_RoundTrip_On_A_Real_Stand() {
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions(
			"create-entity-schema publishes configuration and starts the global OData rebuild, which makes every "
			+ "concurrent test on the shared stand fail. Run this scenario by hand against a leased sandbox.");
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string suffix = Guid.NewGuid().ToString("N").Substring(0, 10);
		string lookupName = $"UsrOrLkp{suffix}";
		string rootName = $"UsrOrRoot{suffix}";
		// Each object has a title of its own, so the output names it by title and code (ADR D10).
		const string lookupTitle = "Object rights e2e lookup";
		const string rootTitle = "Object rights e2e root";

		CommandExecutionActResult lookupResult = await ActCommandAsync(arrangeContext, "create-lookup",
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = lookupName,
				["title-localizations"] = new Dictionary<string, string> { ["en-US"] = lookupTitle }
			});
		AssertCommandExitCode(lookupResult, 0, "the disposable lookup must exist before the object references it");
		CommandExecutionActResult rootResult = await ActCommandAsync(arrangeContext, CreateEntitySchemaToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = rootName,
				["title-localizations"] = new Dictionary<string, string> { ["en-US"] = rootTitle },
				["columns"] = new[] {
					new Dictionary<string, object?> { ["column-name"] = "UsrName", ["type"] = "Text" },
					new Dictionary<string, object?> {
						["column-name"] = "UsrLookup", ["type"] = "Lookup", ["reference-schema-name"] = lookupName
					}
				}
			});
		AssertCommandExitCode(rootResult, 0, "the disposable root object must exist before its rights are changed");

		Dictionary<string, object?> Args(string schema, string grantee, string operations, bool revoke = false,
			bool enable = false) => new() {
			["environment-name"] = arrangeContext.EnvironmentName,
			["entity-schema-name"] = schema,
			["grantee"] = grantee,
			["operations"] = operations,
			["revoke"] = revoke,
			["enable-operation-permissions"] = enable
		};
		// A call that only turns the switch: no grantee, no operations.
		Dictionary<string, object?> Switch(string schema, bool on) => new() {
			["environment-name"] = arrangeContext.EnvironmentName,
			["entity-schema-name"] = schema,
			[on ? "enable-operation-permissions" : "disable-operation-permissions"] = true
		};
		Dictionary<string, object?> Read(string schema, string? grantee = null, bool includeConnected = false) {
			Dictionary<string, object?> args = new() {
				["environment-name"] = arrangeContext.EnvironmentName,
				["entity-schema-name"] = schema,
				["include-connected"] = includeConnected
			};
			if (grantee is not null) {
				args["grantee"] = grantee;
			}
			return args;
		}

		// Act — a grant that would turn operation permissions on, without naming that transition
		ObjectRightsToolResponse unnamed = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Args(rootName, ExternalUsers, "read"));
		ObjectRightsToolResponse untouched = await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName,
			Read(rootName));

		// Assert — refused, and nothing was written
		unnamed.Success.Should().BeFalse(because: "turning operation permissions on must be named in the arguments");
		unnamed.Error.Should().Contain("enable-operation-permissions", because: "the refusal names the flag to pass");
		untouched.Output.Should().Contain("not administered", because: "a refused call writes nothing");

		// Act — the same grant with the transition named, then the lookup in its own call
		ObjectRightsToolResponse grantRoot = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Args(rootName, ExternalUsers, "read", enable: true));
		ObjectRightsToolResponse grantLookup = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Args(lookupName, ExternalUsers, "read", enable: true));

		// Assert — each object was turned on and read back
		grantRoot.Success.Should().BeTrue(because: $"the grant must apply on a real stand. Error: {grantRoot.Error}");
		grantRoot.Output.Should().Contain($"'{rootTitle}' ({rootName}): granted [read]",
			because: "the result line names the object by its title and its code");
		grantRoot.Output.Should().Contain("turned ON", because: "the root was not administered before the grant");
		grantLookup.Success.Should().BeTrue(because: $"the lookup is granted in its own call. Error: {grantLookup.Error}");

		// Act — read both objects back
		ObjectRightsToolResponse read = await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName,
			Read(rootName, includeConnected: true));

		// Assert — the read-back lists the rows in priority order on both objects
		read.Success.Should().BeTrue(because: $"the read-back must succeed. Error: {read.Error}");
		read.Output.Should().Contain("priority order", because: "every listing states the priority rule");
		read.Output.Should().Contain($"[0] All employees ({AllEmployees}): read/create/edit/delete",
			because: "the enabling save stored the All employees row the read synthesized, at position 0");
		read.Output.Should().Contain($"[1] All external users ({ExternalUsers}): read",
			because: "the grantee's row was saved below it, at the lowest priority");
		read.Output.Should().Contain($"'{lookupTitle}' ({lookupName}): administered by operation permissions",
			because: "the lookup's own call turned operation permissions on for it");

		// Assert — the save left record and column administration untouched (they were sent as null)
		JsonElement rootProperties = await ReadSchemaPropertiesAsync(arrangeContext, rootName);
		rootProperties.GetProperty("administrated-by-records").GetBoolean().Should().BeFalse(
			because: "the object-rights save must not touch record administration");
		rootProperties.GetProperty("administrated-by-columns").GetBoolean().Should().BeFalse(
			because: "the object-rights save must not touch column administration");

		// Act — revoke the grantee: its row must stay, as an explicit deny
		ObjectRightsToolResponse revoke = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Args(rootName, ExternalUsers, "read", revoke: true));
		ObjectRightsToolResponse revokedRow = await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName,
			Read(rootName, grantee: ExternalUsers));

		// Assert
		revoke.Success.Should().BeTrue(because: $"All employees still grants something. Error: {revoke.Error}");
		revokedRow.Output.Should().Contain("All external users",
			because: "a revoke keeps the row; removing it would let a lower row decide");
		revokedRow.Output.Should().Contain($"[1] All external users ({ExternalUsers}): no operations",
			because: "the row is kept at its position with read cleared");

		// Act — take away the last granting row: a revoke never turns the switch off, so it is refused
		ObjectRightsToolResponse lastRow = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Args(rootName, AllEmployees, "read,create,edit,delete", revoke: true));

		// Assert
		lastRow.Success.Should().BeFalse(because: "an administered object is never left with no granting row");
		lastRow.Error.Should().Contain("A revoke never turns operation permissions off",
			because: "the switch is not a side effect of a revoke");
		lastRow.Error.Should().Contain("disable-operation-permissions only",
			because: "the refusal names the separate call that turns the switch off");

		// Act — turn the switch off in a call of its own, read the object back, then run the same disable again
		ObjectRightsToolResponse disabled = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Switch(rootName, on: false));
		ObjectRightsToolResponse afterDisable = await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName,
			Read(rootName));
		ObjectRightsToolResponse disabledAgain = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Switch(rootName, on: false));

		// Assert — off, with every row kept as it was, operations included; the re-run changes nothing
		disabled.Success.Should().BeTrue(because: $"the call names the transition. Error: {disabled.Error}");
		disabled.Output.Should().Contain("operation permissions turned OFF; every row is kept as it is",
			because: "the result names the switch and that no row changed");
		disabled.Output.Should().NotContain("Differs from the plan",
			because: "the read-back matches the plan: the disable wrote the switch and nothing else");
		afterDisable.Output.Should().Contain($"'{rootTitle}' ({rootName}): not administered", because: "the switch is off");
		afterDisable.Output.Should().Contain($"[0] All employees ({AllEmployees}): read/create/edit/delete",
			because: "a disable keeps the rows with their operations, as the designer's switch does");
		afterDisable.Output.Should().Contain($"[1] All external users ({ExternalUsers}): no operations",
			because: "the revoked grantee's row is kept at its position too");
		disabledAgain.Success.Should().BeTrue(because: $"a re-run of a call that landed is safe. Error: {disabledAgain.Error}");
		disabledAgain.Output.Should().Contain("(no change)", because: "the switch is already off");

		// Act — turn the switch back on in a call of its own, read the object back, then run the same enable again
		ObjectRightsToolResponse enabled = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Switch(rootName, on: true));
		ObjectRightsToolResponse afterEnable = await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName,
			Read(rootName));
		ObjectRightsToolResponse enabledAgain = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Switch(rootName, on: true));

		// Assert — the same rows decide again, and the re-run changes nothing
		enabled.Success.Should().BeTrue(because: $"the call names the transition. Error: {enabled.Error}");
		enabled.Output.Should().Contain("operation permissions turned ON", because: "the result names the switch");
		afterEnable.Output.Should().Contain($"'{rootTitle}' ({rootName}): administered by operation permissions",
			because: "the switch is on again");
		afterEnable.Output.Should().Contain($"[0] All employees ({AllEmployees}): read/create/edit/delete",
			because: "the rows the disable kept decide again, unchanged");
		afterEnable.Output.Should().Contain($"[1] All external users ({ExternalUsers}): no operations",
			because: "the enable adds or changes no row when an All employees row is stored");
		enabledAgain.Success.Should().BeTrue(because: $"a re-run of a call that landed is safe. Error: {enabledAgain.Error}");
		enabledAgain.Output.Should().Contain("(no change)", because: "the switch is already on");
	}

	[Test]
	[Description("On a real stand: a preview of a move writes nothing and names the narrowing; a move above All employees lands and reads back first; a position past the last row is refused; a removal of the All external users row is previewed as a revoke of external access and then deletes the row; removing the last granting row is refused.")]
	[AllureTag(SetObjectRightsTool.ToolName)]
	[AllureTag(GetObjectRightsTool.ToolName)]
	[AllureName("object-rights rows move and are removed on a real Creatio stand")]
	[AllureDescription("Creates a disposable object, gives it rows for All employees, System administrators and All external users, previews and applies a move of the administrators' row above All employees, proves the out-of-range refusal, previews and applies the removal of the external row, and proves a removal that would leave no granting row is refused. The fixture package is deleted in teardown.")]
	public async Task SetObjectRights_ShouldMoveAndRemoveRows_WhenRunOnARealStand() {
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions(
			"create-entity-schema publishes configuration and starts the global OData rebuild, which makes every "
			+ "concurrent test on the shared stand fail. Run this scenario by hand against a leased sandbox.");
		// Arrange
		const string administrators = "83a43ebc-f36b-1410-298d-001e8c82bcad";
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string schemaName = $"UsrOrLayout{Guid.NewGuid().ToString("N").Substring(0, 10)}";
		Dictionary<string, object?> Call(string grantee, params (string Key, object Value)[] arguments) {
			Dictionary<string, object?> args = new() {
				["environment-name"] = arrangeContext.EnvironmentName,
				["entity-schema-name"] = schemaName,
				["grantee"] = grantee
			};
			foreach ((string key, object value) in arguments) {
				args[key] = value;
			}
			return args;
		}
		Dictionary<string, object?> Read() => new() {
			["environment-name"] = arrangeContext.EnvironmentName,
			["entity-schema-name"] = schemaName
		};
		await AllureApi.Step("Arrange a disposable object with rows for All employees, administrators and All external users",
			async () => {
				CommandExecutionActResult created = await ActCommandAsync(arrangeContext, CreateEntitySchemaToolName,
					new Dictionary<string, object?> {
						["environment-name"] = arrangeContext.EnvironmentName,
						["package-name"] = arrangeContext.PackageName,
						["schema-name"] = schemaName,
						["title-localizations"] = new Dictionary<string, string> { ["en-US"] = "Object rights layout e2e" },
						["columns"] = new[] { new Dictionary<string, object?> { ["column-name"] = "UsrName", ["type"] = "Text" } }
					});
				AssertCommandExitCode(created, 0, "the disposable object must exist before its rows are changed");
				foreach (Dictionary<string, object?> grant in new[] {
					Call(AllEmployees, ("operations", "read,create,edit,delete"), ("enable-operation-permissions", true)),
					Call(administrators, ("operations", "read,create,edit")),
					Call(ExternalUsers, ("operations", "read"))
				}) {
					ObjectRightsToolResponse granted = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName, grant);
					granted.Success.Should().BeTrue(
						because: $"the rows the scenario starts from must exist. Error: {granted.Error}");
				}
			});

		// Act — preview, then apply, a move of the administrators' row above All employees
		(ObjectRightsToolResponse preview, ObjectRightsToolResponse unchanged, ObjectRightsToolResponse moved,
			ObjectRightsToolResponse afterMove, ObjectRightsToolResponse outOfRange) = await AllureApi.Step(
			"Act: preview and apply a move above All employees, then ask for a position past the last row", async () => (
				await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
					Call(administrators, ("above", AllEmployees), ("preview", true))),
				await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName, Read()),
				await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName, Call(administrators, ("above", AllEmployees))),
				await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName, Read()),
				await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName, Call(administrators, ("position", 3)))));

		// Assert — the preview wrote nothing, the move landed, the out-of-range position was refused
		AllureApi.Step("Assert the preview names the narrowing", () =>
			preview.Output.Should().Contain("access NARROWS",
				because: "administrators lose delete once their row decides first"));
		AllureApi.Step("Assert the preview wrote nothing", () =>
			unchanged.Output.Should().Contain($"[1] System administrators ({administrators})",
				because: "a preview writes nothing"));
		AllureApi.Step("Assert the move succeeded", () =>
			moved.Success.Should().BeTrue(because: $"the move is valid and its read-back matches. Error: {moved.Error}"));
		AllureApi.Step("Assert the moved row is at position 0", () =>
			afterMove.Output.Should().Contain($"[0] System administrators ({administrators}): read/create/edit",
				because: "the administrators' row now has the highest priority"));
		AllureApi.Step("Assert the other rows kept their relative order", () =>
			afterMove.Output.Should().Contain($"[1] All employees ({AllEmployees}): read/create/edit/delete",
				because: "the other rows keep their relative order"));
		AllureApi.Step("Assert a position past the last row is refused", () =>
			outOfRange.Success.Should().BeFalse(because: "three rows have positions 0..2"));
		AllureApi.Step("Assert the out-of-range refusal names the valid range", () =>
			outOfRange.Error.Should().Contain("0..2", because: "the refusal names the valid range"));

		// Act — preview, then apply, the removal of the external row; then try to remove the last granting row
		(ObjectRightsToolResponse removalPreview, ObjectRightsToolResponse removed, ObjectRightsToolResponse afterRemoval)
			= await AllureApi.Step("Act: preview and apply the removal of the All external users row", async () => (
				await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
					Call(ExternalUsers, ("remove-row", true), ("preview", true))),
				await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName, Call(ExternalUsers, ("remove-row", true))),
				await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName, Read())));
		ObjectRightsToolResponse lastRow = await AllureApi.Step(
			"Act: remove the administrators' row, then try to remove the last granting row", async () => {
				ObjectRightsToolResponse administratorsRemoved = await CallRightsAsync(arrangeContext,
					SetObjectRightsTool.ToolName, Call(administrators, ("remove-row", true)));
				administratorsRemoved.Success.Should().BeTrue(because:
					$"the last-row refusal needs All employees as the only granting row. Error: {administratorsRemoved.Error}");
				return await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName, Call(AllEmployees, ("remove-row", true)));
			});

		// Assert — portal users lose read, the row is gone, and the last granting row cannot be removed
		AllureApi.Step("Assert the removal preview names the revoke of external access", () =>
			removalPreview.Output.Should().Contain("a revoke of external access",
				because: "removing the All external users row takes read away from portal users"));
		AllureApi.Step("Assert the external row removal succeeded", () =>
			removed.Success.Should().BeTrue(because: $"the removal is valid. Error: {removed.Error}"));
		AllureApi.Step("Assert the external row is gone", () =>
			afterRemoval.Output.Should().NotContain($"({ExternalUsers})", because: "the service deleted the row left out"));
		AllureApi.Step("Assert removing the last granting row is refused", () =>
			lastRow.Success.Should().BeFalse(because: "no row would grant any operation on an administered object"));
		AllureApi.Step("Assert the last-row refusal says why", () =>
			lastRow.Error.Should().Contain("would leave no row", because: "the refusal says why"));
	}

	[Test]
	[Description("On a real stand (ENG-105290): a grant binds the object's stored rows to the package of its schema, a removed row leaves the binding, a re-run that changes no row keeps one binding, and a locked package is refused before any write.")]
	[AllureTag(SetObjectRightsTool.ToolName)]
	[AllureTag(ReadDbToolName)]
	[AllureName("object-rights rows are bound to the object's package on a real Creatio stand")]
	[AllureDescription("Creates a disposable object in the fixture package, grants All employees and All external users, reads the SysEntitySchemaOperationRight_<code> binding back, removes the external row and reads the binding again, re-runs a grant that changes nothing, and proves a locked package (CrtBase) is refused with nothing written. The fixture package is deleted in teardown.")]
	public async Task SetObjectRights_ShouldBindRowsToPackage_WhenRunOnARealStand() {
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions(
			"create-entity-schema publishes configuration and starts the global OData rebuild, which makes every "
			+ "concurrent test on the shared stand fail. Run this scenario by hand against a leased sandbox.");
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string schemaName = $"UsrOrBind{Guid.NewGuid().ToString("N").Substring(0, 10)}";
		string bindingName = $"SysEntitySchemaOperationRight_{schemaName}";
		Dictionary<string, object?> Call(string grantee, params (string Key, object Value)[] arguments) {
			Dictionary<string, object?> args = new() {
				["environment-name"] = arrangeContext.EnvironmentName,
				["entity-schema-name"] = schemaName,
				["grantee"] = grantee
			};
			foreach ((string key, object value) in arguments) {
				args[key] = value;
			}
			return args;
		}
		async Task<string> ReadBindingAsync() {
			CommandExecutionActResult read = await ActCommandAsync(arrangeContext, ReadDbToolName,
				new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["package-name"] = arrangeContext.PackageName,
					["binding-name"] = bindingName
				});
			AssertCommandExitCode(read, 0, "the rights binding must exist in the object's package");
			return string.Join("\n", read.Execution.Output?.Select(message => message.Value) ?? []);
		}
		CommandExecutionActResult created = await ActCommandAsync(arrangeContext, CreateEntitySchemaToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = schemaName,
				["title-localizations"] = new Dictionary<string, string> { ["en-US"] = "Object rights binding e2e" },
				["columns"] = new[] { new Dictionary<string, object?> { ["column-name"] = "UsrName", ["type"] = "Text" } }
			});
		AssertCommandExitCode(created, 0, "the disposable object must exist before its rows are bound");

		// Act — two grants, each followed by a re-save of the one binding
		ObjectRightsToolResponse first = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Call(AllEmployees, ("operations", "read,create,edit,delete"), ("enable-operation-permissions", true)));
		ObjectRightsToolResponse second = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Call(ExternalUsers, ("operations", "read")));
		string bound = await ReadBindingAsync();

		// Assert — the binding is in the object's package and holds both rows
		first.Success.Should().BeTrue(because: $"the first grant binds the rows. Error: {first.Error}");
		second.Output.Should().Contain($"Bound to package '{arrangeContext.PackageName}'",
			because: "without a package argument the rows go to the package of the object's schema");
		second.Output.Should().Contain("holds the 2 stored row(s)", because: "the binding holds every stored row");
		second.SiteChange.Should().Be("applied", because: "the external row was added");
		second.PackageBinding.Should().Be("bound", because: "the rows were bound");
		second.Output.Should().Contain("travels with the binding",
			because: "the object's schema is in the same package, so the switch travels with it");
		bound.Should().Contain(ExternalUsers, because: "the external row is bound");

		// Act — remove the external row, re-run a grant that changes nothing, then name a locked package
		ObjectRightsToolResponse removed = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Call(ExternalUsers, ("remove-row", true)));
		string afterRemoval = await ReadBindingAsync();
		ObjectRightsToolResponse rerun = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Call(AllEmployees, ("operations", "read")));
		ObjectRightsToolResponse locked = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
			Call(ExternalUsers, ("operations", "read"), ("package", "CrtBase")));
		ObjectRightsToolResponse readBack = await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName, ["entity-schema-name"] = schemaName
			});

		// Assert — the removed row left the binding, the re-run kept one binding, the locked package wrote nothing
		removed.Success.Should().BeTrue(because: $"the removal is valid. Error: {removed.Error}");
		removed.Output.Should().Contain("holds the 1 stored row(s)", because: "the removed row leaves the binding");
		afterRemoval.Should().NotContain(ExternalUsers, because: "the binding holds exactly the stored rows");
		rerun.Success.Should().BeTrue(because: $"a re-run that changes no row still binds. Error: {rerun.Error}");
		rerun.Output.Should().Contain(bindingName, because: "the re-run updates the same binding, not a second one");
		locked.Success.Should().BeFalse(because: "a locked package cannot receive the binding");
		locked.Error.Should().Contain("Nothing was changed", because: "the refusal comes before any write");
		readBack.Output.Should().NotContain($"({ExternalUsers})", because: "the refused grant wrote no row");
	}

	[Test]
	[Description("On a real stand (APD-20114): a grant to a role that no package carries is refused before any write and names the role; a functional role created with package is bound into its own SysAdminUnit binding, and a grant to it binds; an organizational role with package is refused and not created.")]
	[AllureTag(SetObjectRightsTool.ToolName)]
	[AllureTag(ManageRoleTool.ToolName)]
	[AllureName("a role is bound with manage-role package, and a role in no package is refused before any write")]
	[AllureDescription("Creates a disposable object in the fixture package and two functional roles, one without and one with package. The grant to the unbound role is refused with nothing written; the bound role's binding holds its row with type and parent, and a grant to it binds. An organizational role with package is refused and not created. The roles' rows are removed and the roles deleted in the finally block; the fixture package is deleted in teardown.")]
	public async Task ManageRolePackage_ShouldBindTheRole_AndSetObjectRightsShouldRefuseAnUnboundOne() {
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions(
			"create-entity-schema publishes configuration and starts the global OData rebuild, which makes every "
			+ "concurrent test on the shared stand fail. Run this scenario by hand against a leased sandbox.");
		// Arrange
		await using DataBindingDbArrangeContext arrangeContext = await ArrangeAsync(requireEnvironment: true);
		string suffix = Guid.NewGuid().ToString("N").Substring(0, 10);
		string schemaName = $"UsrOrRole{suffix}";
		Guid unbound = Guid.NewGuid(), bound = Guid.NewGuid(), organizational = Guid.NewGuid();
		string boundName = $"Clio e2e role {suffix}";
		string roleBinding = $"SysAdminUnit_Clioe2erole{suffix}";
		List<Guid> created = [];
		Dictionary<string, object?> Role(Guid id, string name, int type, bool package) {
			Dictionary<string, object?> args = new() {
				["environment-name"] = arrangeContext.EnvironmentName, ["action"] = "create", ["id"] = id,
				["name"] = name, ["type"] = type, ["parent-id"] = AllEmployees
			};
			if (package) {
				args["package"] = arrangeContext.PackageName;
			}
			return args;
		}
		Dictionary<string, object?> Grant(Guid grantee, params (string Key, object Value)[] arguments) {
			Dictionary<string, object?> args = new() {
				["environment-name"] = arrangeContext.EnvironmentName, ["entity-schema-name"] = schemaName,
				["grantee"] = grantee.ToString()
			};
			foreach ((string key, object value) in arguments) {
				args[key] = value;
			}
			return args;
		}
		CommandExecutionActResult schema = await ActCommandAsync(arrangeContext, CreateEntitySchemaToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName,
				["package-name"] = arrangeContext.PackageName,
				["schema-name"] = schemaName,
				["title-localizations"] = new Dictionary<string, string> { ["en-US"] = "Role binding e2e" },
				["columns"] = new[] { new Dictionary<string, object?> { ["column-name"] = "UsrName", ["type"] = "Text" } }
			});
		AssertCommandExitCode(schema, 0, "the disposable object must exist before rights are granted on it");
		try {
			// Act — a role without package, then a grant to it
			created.Add(unbound);
			CommandExecutionActResult plain = await ActCommandAsync(arrangeContext, ManageRoleTool.ToolName,
				Role(unbound, $"Clio e2e unbound {suffix}", 6, package: false));
			ObjectRightsToolResponse refused = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
				Grant(unbound, ("operations", "read"), ("enable-operation-permissions", true)));
			ObjectRightsToolResponse afterRefusal = await CallRightsAsync(arrangeContext, GetObjectRightsTool.ToolName,
				new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName, ["entity-schema-name"] = schemaName
				});

			// Assert — the grant was refused before any write and names the role
			AssertCommandExitCode(plain, 0, "a role without package is created as before");
			refused.Success.Should().BeFalse(because: "a role in no package keeps the rows out of the package");
			refused.SiteChange.Should().Be("none", because: "the call is refused before its first write");
			refused.PackageBinding.Should().Be("not-attempted", because: "the call ended before the package part");
			refused.UnboundRoles.Should().ContainSingle(role => role.Id == unbound,
				because: "the role that keeps the rows out is named");
			refused.Error.Should().Contain("Nothing was changed", because: "the refusal comes before any write");
			afterRefusal.Output.Should().NotContain(unbound.ToString(), because: "the refused grant wrote no row");

			// Act — a role with package, then a grant to it
			created.Add(bound);
			CommandExecutionActResult withPackage = await ActCommandAsync(arrangeContext, ManageRoleTool.ToolName,
				Role(bound, boundName, 6, package: true));
			CommandExecutionActResult binding = await ActCommandAsync(arrangeContext, ReadDbToolName,
				new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["package-name"] = arrangeContext.PackageName,
					["binding-name"] = roleBinding
				});
			ObjectRightsToolResponse granted = await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName,
				Grant(bound, ("operations", "read"), ("enable-operation-permissions", true)));

			// Assert — the role is in the package, and its grant binds
			AssertCommandExitCode(withPackage, 0, "a functional role under All employees can be bound");
			AssertOutputContains(withPackage, roleBinding, "the answer names the binding the role went to");
			AssertCommandExitCode(binding, 0, "the role's binding exists in the package");
			AssertOutputContains(binding, bound.ToString(), "the binding holds the role's row");
			// The stored row is what an install writes on the target, so its values are checked, not only its columns.
			AssertOutputContains(binding, "columns (6): Active, ConnectionType, Id, Name, ParentRole, SysAdminUnitTypeValue",
				"the stored binding keeps every column the role ships with");
			AssertOutputContains(binding, $"ParentRole=All employees ({AllEmployees})", "the role arrives under its parent");
			AssertOutputContains(binding, "SysAdminUnitTypeValue=6", "the role arrives as a functional role");
			AssertOutputContains(binding, $"Name={boundName}", "the role arrives with its name");
			granted.Success.Should().BeTrue(because: $"a role in the package does not block the binding. Error: {granted.Error}");
			granted.PackageBinding.Should().Be("bound", because: "the rows were bound");

			// Act — an organizational role with package
			CommandExecutionActResult division = await ActCommandAsync(arrangeContext, ManageRoleTool.ToolName,
				Role(organizational, $"Clio e2e division {suffix}", 1, package: true));
			CommandExecutionActResult divisionRead = await ActCommandAsync(arrangeContext, ManageRoleTool.InspectToolName,
				new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName, ["action"] = "list", ["id"] = organizational
				});

			// Assert — refused, not created
			AssertCommandExitCode(division, 1, "an organizational role does not travel in a package");
			AssertOutputContains(division, "only a functional role", "the caller is told to create a functional role");
			AssertCommandExitCode(divisionRead, 0, "the list read works");
			AssertOutputDoesNotContain(divisionRead, organizational.ToString(), "the refused role was not created");
		} finally {
			// The rows name the roles, so they go before the roles do.
			foreach (Guid role in created) {
				await CallRightsAsync(arrangeContext, SetObjectRightsTool.ToolName, Grant(role, ("remove-row", true)));
				await ActCommandAsync(arrangeContext, ManageRoleTool.ToolName, new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName, ["action"] = "delete", ["id"] = role
				});
			}
		}
	}

	private static async Task<ObjectRightsToolResponse> CallRightsAsync(DataBindingDbArrangeContext arrangeContext,
		string toolName, Dictionary<string, object?> args) {
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			toolName,
			new Dictionary<string, object?> { ["args"] = args },
			arrangeContext.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(because: $"{toolName} must return a structured result, not a protocol error");
		return EntitySchemaStructuredResultParser.Extract<ObjectRightsToolResponse>(callResult);
	}

	private static async Task<JsonElement> ReadSchemaPropertiesAsync(DataBindingDbArrangeContext arrangeContext,
		string schemaName) {
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			"get-entity-schema-properties",
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["schema-name"] = schemaName,
					["package-name"] = arrangeContext.PackageName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(because: "the schema properties must be readable after the grant");
		return EntitySchemaStructuredResultParser.Extract<JsonElement>(callResult);
	}
}
