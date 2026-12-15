using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// ENG-108501: delete-sys-setting through the real clio MCP server (routed via clio-run, the tool is long-tail) and
/// its CLI verb. Every confirmed delete targets a scratch setting the test created; a product setting is only
/// previewed, which reaches no write path.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("sys-setting")]
[NonParallelizable]
public sealed class SysSettingDeleteToolE2ETests : McpContractFixtureBase {

	private const string DeleteToolName = SysSettingDeleteTool.DeleteSysSettingToolName;
	private const string GetToolName = SysSettingGetTool.GetSysSettingToolName;
	private const string ListToolName = SysSettingsListTool.ListSysSettingsToolName;
	private const string CreateToolName = SysSettingCreateTool.CreateSysSettingToolName;
	private const string CreateBindingToolName = CreateDataBindingDbTool.CreateDataBindingDbToolName;
	private const string DeleteBindingToolName = DeleteDataBindingDbTool.DeleteDataBindingDbToolName;
	private const string ReadBindingToolName = ReadDataBindingDbTool.ReadDataBindingDbToolName;
	private const string KnownPlatformSetting = "Maintainer";

	private readonly List<string> _trackedCodes = [];
	private readonly List<string> _trackedPackages = [];
	private readonly List<(string Package, string Binding)> _trackedBindings = [];
	private string? _environmentName;

	#region Non-writing tests

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("delete-sys-setting is discoverable and its bare name asks for confirmation")]
	[AllureDescription("Checks the tool is in the lazy discovery surface, then calls it by its bare name with confirm and verifies the durable gate answers confirmation-required instead of executing.")]
	[Description("Checks the tool is in the lazy discovery surface, then calls it by its bare name with confirm and verifies the durable gate answers confirmation-required instead of executing.")]
	public async Task DeleteSysSetting_Should_Be_Discoverable_And_Require_Confirmation_By_Bare_Name() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);
		// An unknown code: should the gate ever let the call through, nothing exists to delete.
		string code = NewCode("None");

		// Act
		IReadOnlyCollection<string> toolNames = await AllureApi.Step("List the reachable tools",
			() => arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token));
		CallToolResult result = await AllureApi.Step("Call the tool by its bare name",
			() => arrangeContext.Session.CallToolRawAsync(DeleteToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = arrangeContext.EnvironmentName, ["code"] = code, ["confirm"] = true,
						["plan-checksum"] = "sha256:0"
					}
				}, arrangeContext.CancellationTokenSource.Token));
		string serialized = JsonSerializer.Serialize(result);

		// Assert
		AllureApi.Step("Assert the tool is discoverable", () =>
			toolNames.Should().Contain(DeleteToolName,
				because: "the long-tail tool is listed in the get-tool-contract index"));
		AllureApi.Step("Assert the durable gate answered before the tool ran", () => {
			serialized.Should().Contain("confirmation-required",
				because: "a destructive long-tail tool called by bare name must go through the approval gate");
			serialized.Should().NotContain("\"status\":\"not-found\"", because: "the gate must answer before the tool runs");
		});
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("delete-sys-setting answers not-found for an unknown code")]
	[AllureDescription("Previews the delete of a code no setting has and verifies the not-found status in the NotFound category, with no plan checksum.")]
	[Description("Previews the delete of a code no setting has and verifies the not-found status in the NotFound category, with no plan checksum.")]
	public async Task DeleteSysSetting_Should_Report_NotFound_For_Unknown_Code() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);
		string code = NewCode("None");

		// Act
		SysSettingDeleteResult result = await AllureApi.Step("Preview the delete of an unknown code",
			() => DeleteAsync(arrangeContext, code));

		// Assert
		AllureApi.Step("Assert the code is reported as not found", () => {
			result.Success.Should().BeFalse(because: "nothing can be deleted");
			result.Status.Should().Be(SysSettingDeleteStatuses.NotFound, because: "no setting has this code");
			result.ErrorCategory.Should().Be(SysSettingErrorCategories.NotFound, because: "the category tells the agent not to retry");
			result.PlanChecksum.Should().BeNull(because: "a refused plan cannot be confirmed");
			result.CorrelationId.Should().NotBeNullOrWhiteSpace(because: "every refusal carries the ID of its log line");
		});
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("delete-sys-setting refuses a product setting that ships in a package this environment cannot edit")]
	[AllureDescription("Previews (never confirms) the delete of the OOTB Maintainer setting and verifies the foreign-package refusal with a non-editable binding listed, and that the setting is still readable.")]
	[Description("Previews (never confirms) the delete of the OOTB Maintainer setting and verifies the foreign-package refusal with a non-editable binding listed, and that the setting is still readable.")]
	public async Task DeleteSysSetting_Should_Refuse_Product_Setting_Shipped_By_Foreign_Package() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);

		// Act
		SysSettingDeleteResult result = await AllureApi.Step("Preview the delete of Maintainer",
			() => DeleteAsync(arrangeContext, KnownPlatformSetting));
		SysSettingGetResult readBack = await AllureApi.Step("Read Maintainer back",
			() => GetAsync(arrangeContext, KnownPlatformSetting));

		// Assert
		AllureApi.Step("Assert the delete is refused as foreign-package", () => {
			result.Success.Should().BeFalse(because: "a product setting cannot be deleted here");
			result.Status.Should().Be(SysSettingDeleteStatuses.ForeignPackage,
				because: "Maintainer ships in product packages this environment does not maintain");
			result.Bindings.Should().Contain(binding => !binding.PackageEditable,
				because: "the refusal lists the binding of the package that cannot be edited");
			result.PlanChecksum.Should().BeNull(because: "a foreign-package plan can never be confirmed");
		});
		AllureApi.Step("Assert Maintainer is still there", () =>
			readBack.Success.Should().BeTrue(because: "a preview changes nothing"));
	}

	#endregion

	#region Writing tests (opt-in)

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("delete-sys-setting previews, then deletes a setting with its value after the confirmed call")]
	[AllureDescription("Creates a scratch Text setting with a value, previews the delete, confirms it with the preview's plan checksum, and verifies get-sys-setting answers NotFound and list-sys-settings no longer lists the code.")]
	[Description("Creates a scratch Text setting with a value, previews the delete, confirms it with the preview's plan checksum, and verifies get-sys-setting answers NotFound and list-sys-settings no longer lists the code.")]
	public async Task DeleteSysSetting_Should_Delete_After_Preview_And_Confirmation() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = NewCode("Del");
		await AllureApi.Step("Create the scratch setting", () => CreateSettingAsync(arrangeContext, code, "e2e-delete"));

		// Act
		SysSettingDeleteResult preview = await AllureApi.Step("Preview the delete", () => DeleteAsync(arrangeContext, code));
		SysSettingGetResult afterPreview = await AllureApi.Step("Read the setting after the preview",
			() => GetAsync(arrangeContext, code));
		SysSettingDeleteResult deleted = await AllureApi.Step("Confirm the delete with the preview's checksum",
			() => DeleteAsync(arrangeContext, code, confirm: true, checksum: preview.PlanChecksum));
		SysSettingGetResult afterDelete = await AllureApi.Step("Read the setting after the delete",
			() => GetAsync(arrangeContext, code));
		SysSettingsListResult listed = await AllureApi.Step("List the settings", () => ListAsync(arrangeContext));

		// Assert
		AllureApi.Step("Assert the preview asks for the user's yes and changes nothing", () => {
			preview.Status.Should().Be(SysSettingDeleteStatuses.NeedsUserConfirmation,
				because: $"the first call only previews: {preview.Error}");
			preview.Bindings.Should().BeEmpty(because: "the scratch setting ships in no package");
			preview.PlanChecksum.Should().StartWith("sha256:", because: "the confirmed call needs the preview's checksum");
			preview.Setting!.ValueTypeName.Should().Be("Text", because: "the preview shows what will be deleted");
			preview.Values!.AllEmployees.Should().BeTrue(because: "the setting was created with a value for all employees");
			afterPreview.Success.Should().BeTrue(because: "a preview writes nothing");
		});
		AllureApi.Step("Assert the confirmed call deleted the setting and its value", () => {
			deleted.Success.Should().BeTrue(because: $"the plan did not change: {deleted.Error}");
			deleted.Status.Should().Be(SysSettingDeleteStatuses.Deleted, because: "the read-back found the setting gone");
			deleted.Deleted.Should().BeTrue(because: "the setting is gone");
			deleted.ValuesRemoved.Should().Be(1, because: "the setting had one value row");
		});
		AllureApi.Step("Assert the setting can no longer be read or listed", () => {
			afterDelete.Success.Should().BeFalse(because: "the setting was deleted");
			afterDelete.ErrorCategory.Should().Be(SysSettingErrorCategories.NotFound,
				because: "get-sys-setting reports a missing code as NotFound");
			listed.Settings.Select(setting => setting.Code).Should().NotContain(code,
				because: "list-sys-settings reads the same table");
		});
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("delete-sys-setting refuses a confirmed call whose plan changed after the preview")]
	[AllureDescription("Previews the delete of a scratch setting, re-creates the setting under the same code (a new Id and value row), and verifies the old checksum answers plan-changed and keeps the new setting, while the checksum of the new plan deletes it.")]
	[Description("Previews the delete of a scratch setting, re-creates the setting under the same code (a new Id and value row), and verifies the old checksum answers plan-changed and keeps the new setting, while the checksum of the new plan deletes it.")]
	public async Task DeleteSysSetting_Should_Refuse_Changed_Plan() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = NewCode("Chg");
		await AllureApi.Step("Create the scratch setting", () => CreateSettingAsync(arrangeContext, code, "first"));
		SysSettingDeleteResult firstPreview = await AllureApi.Step("Preview the delete",
			() => DeleteAsync(arrangeContext, code));
		// Setting a value does not change the plan: create-sys-setting already leaves an All employees value row, and
		// an update rewrites that row. A setting re-created under the same code has another Id and value row.
		await AllureApi.Step("Re-create the setting under the same code after the preview", async () => {
			SysSettingDeleteResult interim = await DeleteAsync(arrangeContext, code);
			(await DeleteAsync(arrangeContext, code, confirm: true, checksum: interim.PlanChecksum)).Status.Should()
				.Be(SysSettingDeleteStatuses.Deleted, because: "the scenario replaces the setting the user saw");
			await CreateSettingAsync(arrangeContext, code, "second");
		});

		// Act
		SysSettingDeleteResult stale = await AllureApi.Step("Confirm with the old checksum",
			() => DeleteAsync(arrangeContext, code, confirm: true, checksum: firstPreview.PlanChecksum));
		SysSettingGetResult afterStale = await AllureApi.Step("Read the setting after the refusal",
			() => GetAsync(arrangeContext, code));
		SysSettingDeleteResult deleted = await AllureApi.Step("Confirm with the checksum the refusal returned",
			() => DeleteAsync(arrangeContext, code, confirm: true, checksum: stale.PlanChecksum));

		// Assert
		AllureApi.Step("Assert the old checksum is refused and the new setting stays", () => {
			stale.Status.Should().Be(SysSettingDeleteStatuses.PlanChanged,
				because: "the setting the user agreed to delete is not the one that exists now");
			stale.Setting!.Id.Should().NotBe(firstPreview.Setting!.Id, because: "the refusal shows the new plan");
			stale.PlanChecksum.Should().NotBe(firstPreview.PlanChecksum,
				because: "the refusal carries the checksum of the new plan, to show the user again");
			afterStale.Success.Should().BeTrue(because: "a refused call writes nothing");
			afterStale.Value.Should().Be("second", because: "the re-created setting is untouched");
		});
		AllureApi.Step("Assert the new plan's checksum deletes the setting", () =>
			deleted.Status.Should().Be(SysSettingDeleteStatuses.Deleted, because: $"the plan matches: {deleted.Error}"));
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("delete-sys-setting refuses confirm without the plan checksum")]
	[AllureDescription("Creates a scratch setting and sends confirm without plan-checksum; verifies invalid-request and that the setting is still there.")]
	[Description("Creates a scratch setting and sends confirm without plan-checksum; verifies invalid-request and that the setting is still there.")]
	public async Task DeleteSysSetting_Should_Refuse_Confirm_Without_Checksum() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = NewCode("Ck");
		await AllureApi.Step("Create the scratch setting", () => CreateSettingAsync(arrangeContext, code, "kept"));

		// Act
		SysSettingDeleteResult refused = await AllureApi.Step("Confirm without a checksum",
			() => DeleteAsync(arrangeContext, code, confirm: true));
		SysSettingGetResult readBack = await AllureApi.Step("Read the setting back", () => GetAsync(arrangeContext, code));

		// Assert
		AllureApi.Step("Assert the call is refused and changes nothing", () => {
			refused.Status.Should().Be(SysSettingDeleteStatuses.InvalidRequest,
				because: "confirm needs the checksum of the preview the user agreed to");
			readBack.Success.Should().BeTrue(because: "a refused call writes nothing");
		});
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureTag(CreateBindingToolName)]
	[AllureTag(DeleteBindingToolName)]
	[AllureName("delete-sys-setting refuses a setting bound in a package until the bindings are removed")]
	[AllureDescription("Creates a scratch setting, a scratch package and two DB-first bindings of the setting and its value, verifies bound-in-package lists both bindings value-first, removes the bindings, and verifies the delete then goes through.")]
	[Description("Creates a scratch setting, a scratch package and two DB-first bindings of the setting and its value, verifies bound-in-package lists both bindings value-first, removes the bindings, and verifies the delete then goes through.")]
	public async Task DeleteSysSetting_Should_Refuse_Bound_Setting_Until_Bindings_Are_Removed() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true, minutes: 8);
		string code = NewCode("Bnd");
		(string package, string definitionBinding, string valueBinding) =
			await AllureApi.Step("Create the setting, a package and both bindings",
				() => ArrangeBoundSettingAsync(arrangeContext, code));

		// Act
		SysSettingDeleteResult refused = await AllureApi.Step("Preview the delete of the bound setting",
			() => DeleteAsync(arrangeContext, code));
		SysSettingGetResult afterRefusal = await AllureApi.Step("Read the setting after the refusal",
			() => GetAsync(arrangeContext, code));
		await AllureApi.Step("Remove both bindings, the user's own step", async () => {
			await UnbindAsync(arrangeContext, package, valueBinding);
			await UnbindAsync(arrangeContext, package, definitionBinding);
		});
		SysSettingDeleteResult preview = await AllureApi.Step("Preview the delete again",
			() => DeleteAsync(arrangeContext, code));
		SysSettingDeleteResult deleted = await AllureApi.Step("Confirm the delete",
			() => DeleteAsync(arrangeContext, code, confirm: true, checksum: preview.PlanChecksum));

		// Assert
		AllureApi.Step("Assert the bound setting is refused with both bindings listed", () => {
			refused.Status.Should().Be(SysSettingDeleteStatuses.BoundInPackage,
				because: "the package would create the setting again on its next install");
			refused.Bindings!.Select(binding => binding.Binding).Should().Equal([valueBinding, definitionBinding],
				because: "value bindings come first: they have to be removed before the definition binding");
			refused.Bindings.Should().OnlyContain(binding => binding.Package == package && binding.PackageEditable,
				because: "both bindings are in the editable scratch package");
			refused.PlanChecksum.Should().BeNull(because: "a refused plan cannot be confirmed");
			afterRefusal.Success.Should().BeTrue(because: "a refusal writes nothing");
		});
		AllureApi.Step("Assert the delete goes through once the bindings are gone", () => {
			preview.Status.Should().Be(SysSettingDeleteStatuses.NeedsUserConfirmation,
				because: $"no package ships the setting any more: {preview.Error}");
			preview.Bindings.Should().BeEmpty(because: "both bindings were removed");
			deleted.Status.Should().Be(SysSettingDeleteStatuses.Deleted, because: $"the plan matches: {deleted.Error}");
		});
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureTag(ReadBindingToolName)]
	[AllureName("delete-sys-setting deletes a bound setting with keep-package-bindings and leaves the bindings")]
	[AllureDescription("Binds a scratch setting in a scratch package, previews with keep-package-bindings, verifies that confirming without the flag is refused as bound-in-package, confirms with it, and verifies the setting is gone while both bindings stay in the package.")]
	[Description("Binds a scratch setting in a scratch package, previews with keep-package-bindings, verifies that confirming without the flag is refused as bound-in-package, confirms with it, and verifies the setting is gone while both bindings stay in the package.")]
	public async Task DeleteSysSetting_Should_Keep_Bindings_Only_When_Asked() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true, minutes: 8);
		string code = NewCode("Keep");
		(string package, string definitionBinding, string valueBinding) =
			await AllureApi.Step("Create the setting, a package and both bindings",
				() => ArrangeBoundSettingAsync(arrangeContext, code));

		// Act
		SysSettingDeleteResult kept = await AllureApi.Step("Preview with keep-package-bindings",
			() => DeleteAsync(arrangeContext, code, keep: true));
		SysSettingDeleteResult withoutFlag = await AllureApi.Step("Confirm that checksum without the flag",
			() => DeleteAsync(arrangeContext, code, confirm: true, checksum: kept.PlanChecksum));
		SysSettingGetResult afterRefusal = await AllureApi.Step("Read the setting after the refusal",
			() => GetAsync(arrangeContext, code));
		SysSettingDeleteResult deleted = await AllureApi.Step("Confirm with the flag",
			() => DeleteAsync(arrangeContext, code, confirm: true, checksum: kept.PlanChecksum, keep: true));
		SysSettingGetResult afterDelete = await AllureApi.Step("Read the setting after the delete",
			() => GetAsync(arrangeContext, code));
		CommandExecutionEnvelope definitionRead = await AllureApi.Step("Read the definition binding",
			() => ReadBindingAsync(arrangeContext, package, definitionBinding));
		CommandExecutionEnvelope valueRead = await AllureApi.Step("Read the value binding",
			() => ReadBindingAsync(arrangeContext, package, valueBinding));

		// Assert
		AllureApi.Step("Assert the flagged preview can be confirmed and warns", () => {
			kept.Status.Should().Be(SysSettingDeleteStatuses.NeedsUserConfirmation,
				because: $"the user agreed to keep the bindings: {kept.Error}");
			kept.Bindings.Should().HaveCount(2, because: "the preview still lists what ships the setting");
			kept.Warnings!.Select(warning => warning.Kind).Should().Contain(SysSettingDeleteWarningKinds.PackageBindingsKept,
				because: "the user must hear that the package keeps shipping the setting");
		});
		AllureApi.Step("Assert dropping the flag brings the refusal back", () => {
			withoutFlag.Status.Should().Be(SysSettingDeleteStatuses.BoundInPackage,
				because: "without the flag the plan is a refusal, and a refusal answers before any checksum is compared");
			withoutFlag.PlanChecksum.Should().BeNull(because: "a refused plan cannot be confirmed");
			afterRefusal.Success.Should().BeTrue(because: "a refused call writes nothing");
		});
		AllureApi.Step("Assert the setting is gone and the bindings stay", () => {
			deleted.Status.Should().Be(SysSettingDeleteStatuses.Deleted, because: $"the plan matches: {deleted.Error}");
			deleted.Warnings!.Select(warning => warning.Kind).Should().Contain(
				SysSettingDeleteWarningKinds.PackageBindingsKept, because: "the result repeats what stays behind");
			afterDelete.ErrorCategory.Should().Be(SysSettingErrorCategories.NotFound, because: "the setting was deleted");
			definitionRead.ExitCode.Should().Be(0, because: "the definition binding stays in the package");
			valueRead.ExitCode.Should().Be(0, because: "the value binding stays in the package");
		});
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("clio delete-sys-setting previews, then deletes with --confirm and the plan checksum")]
	[AllureDescription("Creates a scratch setting through MCP, runs the CLI verb with --preview and parses the plan checksum, runs it with --confirm and that checksum, and verifies the exit codes and that get-sys-setting answers NotFound.")]
	[Description("Creates a scratch setting through MCP, runs the CLI verb with --preview and parses the plan checksum, runs it with --confirm and that checksum, and verifies the exit codes and that get-sys-setting answers NotFound.")]
	public async Task DeleteSysSetting_Cli_Should_Preview_Then_Delete_With_Checksum() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = NewCode("Cli");
		await AllureApi.Step("Create the scratch setting", () => CreateSettingAsync(arrangeContext, code, "cli"));

		// Act
		ClioCliCommandResult preview = await AllureApi.Step("Run delete-sys-setting --preview",
			() => RunCliAsync(arrangeContext, "--code", code, "--preview"));
		string? checksum = CliField(preview, "plan-checksum");
		ClioCliCommandResult deleted = await AllureApi.Step("Run delete-sys-setting --confirm --plan-checksum",
			() => RunCliAsync(arrangeContext, "--code", code, "--confirm", "--plan-checksum", checksum ?? string.Empty));
		SysSettingGetResult afterDelete = await AllureApi.Step("Read the setting after the delete",
			() => GetAsync(arrangeContext, code));

		// Assert
		AllureApi.Step("Assert the preview exits 0 with a checksum on stdout", () => {
			preview.ExitCode.Should().Be(0, because: $"a preview is not a failure: {preview.StandardOutput}{preview.StandardError}");
			CliField(preview, "status").Should().Be(SysSettingDeleteStatuses.NeedsUserConfirmation,
				because: "stdout carries only the JSON result");
			checksum.Should().StartWith("sha256:", because: "the confirmed run needs it");
		});
		AllureApi.Step("Assert the confirmed run deleted the setting", () => {
			deleted.ExitCode.Should().Be(0, because: $"the delete succeeded: {deleted.StandardOutput}{deleted.StandardError}");
			CliField(deleted, "status").Should().Be(SysSettingDeleteStatuses.Deleted, because: "the CLI prints the same result");
			afterDelete.ErrorCategory.Should().Be(SysSettingErrorCategories.NotFound, because: "the setting was deleted");
		});
	}

	#endregion

	#region Teardown

	// Bindings first, then packages, then settings: a setting is refused while a package ships it. A failed cleanup is
	// written to the test output, not thrown: thrown from teardown, it would replace the test's own verdict.
	[TearDown]
	public async Task RemoveScratchArtifactsAsync() {
		if (_environmentName is null
			|| (_trackedCodes.Count == 0 && _trackedPackages.Count == 0 && _trackedBindings.Count == 0)) {
			return;
		}
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		List<string?> leftovers = [];
		foreach ((string package, string binding) in _trackedBindings) {
			leftovers.Add(await BoundedCleanup.RunAsync(async token => (await ClioCliCommandRunner.RunAsync(settings,
					["delete-data-binding-db", "-e", _environmentName, "--package", package, "--binding-name", binding],
					cancellationToken: token)).ExitCode, TimeSpan.FromMinutes(2),
				$"Deleting binding '{binding}' of scratch package '{package}'"));
		}
		foreach (string package in _trackedPackages) {
			leftovers.Add(await BoundedCleanup.RunAsync(async token => (await ClioCliCommandRunner.RunAsync(settings,
					["delete-pkg-remote", package, "-e", _environmentName], cancellationToken: token)).ExitCode,
				TimeSpan.FromMinutes(3), $"Deleting scratch package '{package}'"));
		}
		foreach (string code in _trackedCodes) {
			leftovers.Add(await SysSettingScratchCleanup.DeleteAsync(settings, _environmentName, code));
		}
		_trackedBindings.Clear();
		_trackedPackages.Clear();
		_trackedCodes.Clear();
		foreach (string leftover in leftovers.OfType<string>()) {
			await TestContext.Progress.WriteLineAsync(leftover);
		}
	}

	#endregion

	#region Helpers

	private static string NewCode(string purpose) =>
		$"{SysSettingScratchCleanup.ScratchCodePrefix}{purpose}{Guid.NewGuid():N}"[..32];

	private async Task<(string Package, string DefinitionBinding, string ValueBinding)> ArrangeBoundSettingAsync(
		ArrangeContext arrangeContext, string code) {
		await CreateSettingAsync(arrangeContext, code, "bound");
		SysSettingDeleteResult preview = await DeleteAsync(arrangeContext, code);
		preview.Setting.Should().NotBeNull(because: $"the preview of the new setting shows its Id: {preview.Error}");
		Guid settingId = preview.Setting!.Id;
		Guid valueRowId = await FindValueRowIdAsync(arrangeContext, settingId);
		string package = await CreatePackageAsync(arrangeContext);
		string definitionBinding = $"SysSettings_{code}";
		string valueBinding = $"SysSettingsValue_{code}";
		await BindAsync(arrangeContext, package, "SysSettings", definitionBinding,
			JsonSerializer.Serialize(new[] { new { values = new { Id = settingId, Code = code, Name = code } } }));
		await BindAsync(arrangeContext, package, "SysSettingsValue", valueBinding,
			JsonSerializer.Serialize(new[] {
				new { values = new { Id = valueRowId, SysSettings = settingId, TextValue = "bound" } }
			}));
		return (package, definitionBinding, valueBinding);
	}

	private static async Task<SysSettingDeleteResult> DeleteAsync(ArrangeContext arrangeContext, string code,
		bool? confirm = null, string? checksum = null, bool? keep = null) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = arrangeContext.EnvironmentName, ["code"] = code
		};
		if (confirm is not null) {
			args["confirm"] = confirm;
		}
		if (checksum is not null) {
			args["plan-checksum"] = checksum;
		}
		if (keep is not null) {
			args["keep-package-bindings"] = keep;
		}
		CallToolResult result = await CallToolAsync(arrangeContext, DeleteToolName, args);
		result.IsError.Should().NotBeTrue(because: "a refusal is a structured result, not a transport error");
		return EntitySchemaStructuredResultParser.Extract<SysSettingDeleteResult>(result);
	}

	private static async Task<SysSettingGetResult> GetAsync(ArrangeContext arrangeContext, string code) =>
		EntitySchemaStructuredResultParser.Extract<SysSettingGetResult>(await CallToolAsync(arrangeContext, GetToolName,
			new Dictionary<string, object?> { ["environment-name"] = arrangeContext.EnvironmentName, ["code"] = code }));

	private static async Task<SysSettingsListResult> ListAsync(ArrangeContext arrangeContext) {
		SysSettingsListResult listed = EntitySchemaStructuredResultParser.Extract<SysSettingsListResult>(
			await CallToolAsync(arrangeContext, ListToolName,
				new Dictionary<string, object?> { ["environment-name"] = arrangeContext.EnvironmentName }));
		listed.Success.Should().BeTrue(because: $"the list is the second read-back of the delete: {listed.Error}");
		return listed;
	}

	private async Task CreateSettingAsync(ArrangeContext arrangeContext, string code, string value) {
		if (!_trackedCodes.Contains(code)) {
			_trackedCodes.Add(code);
		}
		Dictionary<string, object?> args = new() {
			["environment-name"] = arrangeContext.EnvironmentName, ["code"] = code, ["name"] = code,
			["value-type-name"] = "Text", ["value"] = value
		};
		SysSettingCreateResult created = EntitySchemaStructuredResultParser.Extract<SysSettingCreateResult>(
			await CallToolAsync(arrangeContext, CreateToolName, args));
		created.Success.Should().BeTrue(because: $"the scenario needs its own setting: {created.Error}");
	}

	// Created on the environment, so InstallType 0 and editable; a package pushed from a workspace is foreign here.
	private async Task<string> CreatePackageAsync(ArrangeContext arrangeContext) {
		string requested = $"UsrMcpE2EDelPkg{Guid.NewGuid():N}"[..24];
		CallToolResult result = await arrangeContext.Session.CallDestructiveAsync("create-package",
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName, ["package-name"] = requested,
				["description"] = "clio MCP e2e: delete-sys-setting", ["dependencies"] = new[] { "CrtBase" }
			}, arrangeContext.CancellationTokenSource.Token);
		CreatePackageResponse created = EntitySchemaStructuredResultParser.Extract<CreatePackageResponse>(result);
		if (created.PackageName is not null) {
			_trackedPackages.Add(created.PackageName);
		}
		created.Success.Should().BeTrue(because: $"the scenario needs its own editable package: {created.Error}");
		created.InstallType.Should().Be(0, because: "only a package created here is editable on this environment");
		return created.PackageName!;
	}

	private async Task BindAsync(ArrangeContext arrangeContext, string package, string schema, string binding,
		string rows) {
		_trackedBindings.Add((package, binding));
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(await CallToolAsync(arrangeContext,
			CreateBindingToolName, new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName, ["package-name"] = package,
				["schema-name"] = schema, ["binding-name"] = binding, ["rows"] = rows
			}));
		execution.ExitCode.Should().Be(0, because: $"the scenario needs the binding {binding}: {Describe(execution)}");
	}

	private async Task UnbindAsync(ArrangeContext arrangeContext, string package, string binding) {
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(await CallToolAsync(arrangeContext,
			DeleteBindingToolName, new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName, ["package-name"] = package,
				["binding-name"] = binding
			}));
		execution.ExitCode.Should().Be(0, because: $"the binding {binding} must be removable: {Describe(execution)}");
		_trackedBindings.Remove((package, binding));
	}

	private static async Task<CommandExecutionEnvelope> ReadBindingAsync(ArrangeContext arrangeContext, string package,
		string binding) =>
		McpCommandExecutionParser.Extract(await CallToolAsync(arrangeContext, ReadBindingToolName,
			new Dictionary<string, object?> {
				["environment-name"] = arrangeContext.EnvironmentName, ["package-name"] = package,
				["binding-name"] = binding
			}));

	private static string Describe(CommandExecutionEnvelope execution) =>
		execution.Output is null ? "<no log>" : string.Join(" | ", execution.Output.Select(message => message.Value));

	private static async Task<Guid> FindValueRowIdAsync(ArrangeContext arrangeContext, Guid settingId) {
		string query = JsonSerializer.Serialize(new {
			rootSchemaName = "SysSettingsValue", operationType = 0,
			columns = new { items = new { Id = new { expression = new { expressionType = 0, columnPath = "Id" } } } },
			filters = new {
				filterType = 6,
				items = new {
					setting = new {
						filterType = 1, comparisonType = 3,
						leftExpression = new { expressionType = 0, columnPath = "SysSettings" },
						rightExpression = new { expressionType = 2, parameter = new { dataValueType = 0, value = settingId } }
					}
				}
			}
		});
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(arrangeContext.Settings,
			["call-service", "-e", arrangeContext.EnvironmentName!, "--service-path",
				"DataService/json/SyncReply/SelectQuery", "--body", query],
			cancellationToken: arrangeContext.CancellationTokenSource.Token);
		result.ExitCode.Should().Be(0, because: $"the value row Id is read for its binding: {result.StandardError}");
		using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
		JsonElement[] rows = document.RootElement.GetProperty("rows").EnumerateArray().ToArray();
		rows.Should().ContainSingle(because: "the setting was created with one value for all employees");
		return rows[0].GetProperty("Id").GetGuid();
	}

	private static Task<ClioCliCommandResult> RunCliAsync(ArrangeContext arrangeContext, params string[] options) =>
		ClioCliCommandRunner.RunAsync(arrangeContext.Settings,
			["delete-sys-setting", "-e", arrangeContext.EnvironmentName!, .. options],
			cancellationToken: arrangeContext.CancellationTokenSource.Token);

	// The preview's info line and an error line go to stderr; stdout carries only the JSON document.
	private static string? CliField(ClioCliCommandResult result, string name) {
		using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
		return document.RootElement.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
	}

	private static async Task<CallToolResult> CallToolAsync(ArrangeContext arrangeContext, string toolName,
		Dictionary<string, object?> args) {
		IReadOnlyCollection<string> toolNames =
			await arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token);
		toolNames.Should().Contain(toolName,
			because: $"the {toolName} tool must be discoverable on the lazy surface before the call can be executed");
		return await arrangeContext.Session.CallToolAsync(toolName, new Dictionary<string, object?> { ["args"] = args },
			arrangeContext.CancellationTokenSource.Token);
	}

	private async Task<ArrangeContext> ArrangeAsync(bool requireDestructiveOptIn, int minutes = 4) {
		McpE2ESettings settings = TestConfiguration.Load();
		if (requireDestructiveOptIn && !settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run the writing delete-sys-setting MCP end-to-end tests.");
		}
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(minutes));
		// Configured stand only: a fallback environment that merely answers was never authorized for writes.
		_environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"Configure McpE2E:Sandbox:EnvironmentName to run delete-sys-setting MCP E2E tests.");
		return new ArrangeContext(Session, cancellationTokenSource, _environmentName, settings);
	}

	private new sealed record ArrangeContext(
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource,
		string? EnvironmentName,
		McpE2ESettings Settings) : IAsyncDisposable {
		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	#endregion
}
