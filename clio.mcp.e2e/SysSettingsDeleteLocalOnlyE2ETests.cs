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
/// ENG-108501, developer-local: delete-sys-setting against a setting bound in a package locked with cliogate, and a
/// sweeper for scratch settings earlier runs left behind.
/// </summary>
/// <remarks>
/// Developer-local because <c>lock-package</c> and <c>unlock-package</c> rewrite <c>SysPackage.InstallType</c> on the
/// shared stand, and a clio process that saw the package locked keeps seeing it so until a new session starts: a
/// failure between the lock and the unlock leaves a package every other run treats as foreign. Both need cliogate
/// (lock 2.0.0.42, unlock 2.0.0.48); the test is ignored on a stand with an older one or none. The sweeper deletes only
/// codes that start with <see cref="SysSettingScratchCleanup.ScratchCodePrefix"/>, through the same two-call delete.
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[Category("McpE2E.Manual")]
[Category("LocalOnly")]
[Explicit("Locks and unlocks a package on the stand with cliogate; run it by hand against a leased sandbox.")]
[AllureNUnit]
[AllureFeature("sys-setting")]
[NonParallelizable]
public sealed class SysSettingsDeleteLocalOnlyE2ETests : McpContractFixtureBase {

	private const string DeleteToolName = SysSettingDeleteTool.DeleteSysSettingToolName;
	private const string ListToolName = SysSettingsListTool.ListSysSettingsToolName;
	private static readonly Version MinimumCliogate = new(2, 0, 0, 48);

	private string _environmentName = null!;
	private McpE2ESettings _settings = null!;

	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		if (!settings.AllowDestructiveMcpTests || string.IsNullOrWhiteSpace(settings.Sandbox.EnvironmentName)) {
			Assert.Ignore("Configure an explicitly disposable sandbox and AllowDestructiveMcpTests=true.");
		}
		_environmentName = settings.Sandbox.EnvironmentName!;
		_settings = settings;
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("delete-sys-setting refuses a setting bound in a locked package, with and without keep-package-bindings")]
	[Description("Binds a scratch setting in a scratch package, locks the package, and verifies the preview, the keep-package-bindings preview and confirmed calls with and without the flag all answer foreign-package and change nothing.")]
	public async Task DeleteSysSetting_Should_Refuse_Setting_Bound_In_Locked_Package() {
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions(
			"lock-package changes the package's install type on the shared stand.");
		// Arrange
		await IgnoreUnlessCliogateIsAtLeastAsync();
		using CancellationTokenSource budget = new(TimeSpan.FromMinutes(8));
		string code = $"{SysSettingScratchCleanup.ScratchCodePrefix}Lock{Guid.NewGuid():N}"[..32];
		string package = $"UsrMcpE2ELockPkg{Guid.NewGuid():N}"[..24];
		string binding = $"SysSettings_{code}";
		bool packageCreated = false;
		bool locked = false;
		try {
			await AllureApi.Step("Create the scratch setting, package and binding, then lock the package", async () => {
				await RunCliOrFailAsync(budget.Token, "set-syssetting", code, "locked", "Text", "-e", _environmentName);
				SysSettingDeleteResult created = await DeleteAsync(code, budget.Token);
				created.Setting.Should().NotBeNull(because: $"the new setting's Id is needed for its binding: {created.Error}");
				await RunCliOrFailAsync(budget.Token, "create-package", "--package-name", package, "--dependencies",
					"CrtBase", "-e", _environmentName);
				packageCreated = true;
				await RunCliOrFailAsync(budget.Token, "create-data-binding-db", "-e", _environmentName, "--package",
					package, "--schema", "SysSettings", "--binding-name", binding, "--rows",
					JsonSerializer.Serialize(new[] {
						new { values = new { Id = created.Setting!.Id, Code = code, Name = code } }
					}));
				locked = true;
				await RunCliOrFailAsync(budget.Token, "lock-package", package, "-e", _environmentName);
			});

			// Act
			SysSettingDeleteResult preview = await AllureApi.Step("Preview the delete",
				() => DeleteAsync(code, budget.Token));
			SysSettingDeleteResult keptPreview = await AllureApi.Step("Preview with keep-package-bindings",
				() => DeleteAsync(code, budget.Token, keep: true));
			SysSettingDeleteResult confirmed = await AllureApi.Step("Confirm with a checksum",
				() => DeleteAsync(code, budget.Token, confirm: true, checksum: "sha256:0"));
			SysSettingDeleteResult confirmedKept = await AllureApi.Step("Confirm with a checksum and the flag",
				() => DeleteAsync(code, budget.Token, confirm: true, checksum: "sha256:0", keep: true));
			SysSettingDeleteResult afterwards = await AllureApi.Step("Preview again",
				() => DeleteAsync(code, budget.Token));

			// Assert
			AllureApi.Step("Assert every call is refused as foreign-package", () =>
				new[] { preview, keptPreview, confirmed, confirmedKept }.Select(result => result.Status).Should()
					.OnlyContain(status => status == SysSettingDeleteStatuses.ForeignPackage,
						because: "a locked package cannot be edited here, and keep-package-bindings does not override that"));
			AllureApi.Step("Assert the setting is still there", () =>
				afterwards.Setting.Should().NotBeNull(because: "no refused call writes anything"));
		} finally {
			// Unlock in a fresh clio process before anything else: until then every clio session sees the package as
			// foreign and refuses to remove its binding.
			List<string?> leftovers = [];
			if (locked) {
				leftovers.Add(await CleanupCliAsync($"Unlocking scratch package '{package}'", "unlock-package", package,
					"-e", _environmentName));
			}
			if (packageCreated) {
				leftovers.Add(await CleanupCliAsync($"Deleting binding '{binding}'", "delete-data-binding-db", "-e",
					_environmentName, "--package", package, "--binding-name", binding));
				leftovers.Add(await CleanupCliAsync($"Deleting scratch package '{package}'", "delete-pkg-remote", package,
					"-e", _environmentName));
			}
			leftovers.Add(await SysSettingScratchCleanup.DeleteAsync(_settings, _environmentName, code));
			foreach (string leftover in leftovers.OfType<string>()) {
				await TestContext.Progress.WriteLineAsync(leftover);
			}
		}
	}

	[Test]
	[AllureTag(DeleteToolName)]
	[AllureName("Sweeps the scratch sys-settings earlier E2E runs left behind")]
	[Description("Lists the settings whose code starts with UsrMcpE2E, deletes each through the two-call delete-sys-setting, and verifies none is left; a setting a package still ships is reported, not forced.")]
	public async Task Sweep_Should_Delete_Leftover_Scratch_Settings() {
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions("the sweeper deletes settings on the shared stand.");
		// Arrange
		using CancellationTokenSource budget = new(TimeSpan.FromMinutes(15));
		string[] leftovers = await ListScratchCodesAsync(budget.Token);

		// Act
		List<string> failures = [];
		foreach (string code in leftovers) {
			string? failure = await SysSettingScratchCleanup.DeleteAsync(_settings, _environmentName, code);
			if (failure is not null) {
				failures.Add(failure);
			}
		}
		string[] remaining = await ListScratchCodesAsync(budget.Token);

		// Assert
		failures.Should().BeEmpty(because: "every scratch setting is unbound and can be deleted");
		remaining.Should().BeEmpty(because: $"the sweep removed the {leftovers.Length} leftover scratch settings");
	}

	private async Task<string[]> ListScratchCodesAsync(CancellationToken cancellationToken) {
		CallToolResult result = await Session.CallToolAsync(ListToolName, new Dictionary<string, object?> {
			["args"] = new Dictionary<string, object?> { ["environment-name"] = _environmentName }
		}, cancellationToken);
		SysSettingsListResult listed = EntitySchemaStructuredResultParser.Extract<SysSettingsListResult>(result);
		listed.Success.Should().BeTrue(because: $"the sweep starts from the list: {listed.Error}");
		return listed.Settings.Select(setting => setting.Code)
			.Where(code => code.StartsWith(SysSettingScratchCleanup.ScratchCodePrefix, StringComparison.Ordinal))
			.ToArray();
	}

	private async Task<SysSettingDeleteResult> DeleteAsync(string code, CancellationToken cancellationToken,
		bool? confirm = null, string? checksum = null, bool? keep = null) {
		Dictionary<string, object?> args = new() { ["environment-name"] = _environmentName, ["code"] = code };
		if (confirm is not null) {
			args["confirm"] = confirm;
		}
		if (checksum is not null) {
			args["plan-checksum"] = checksum;
		}
		if (keep is not null) {
			args["keep-package-bindings"] = keep;
		}
		CallToolResult result = await Session.CallToolAsync(DeleteToolName,
			new Dictionary<string, object?> { ["args"] = args }, cancellationToken);
		return EntitySchemaStructuredResultParser.Extract<SysSettingDeleteResult>(result);
	}

	private async Task IgnoreUnlessCliogateIsAtLeastAsync() {
		string query = JsonSerializer.Serialize(new {
			rootSchemaName = "SysPackage", operationType = 0,
			columns = new { items = new { Version = new { expression = new { expressionType = 0, columnPath = "Version" } } } },
			filters = new {
				filterType = 6,
				items = new {
					name = new {
						filterType = 1, comparisonType = 3,
						leftExpression = new { expressionType = 0, columnPath = "Name" },
						rightExpression = new { expressionType = 2, parameter = new { dataValueType = 1, value = "cliogate" } }
					}
				}
			}
		});
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(_settings,
			["call-service", "-e", _environmentName, "--service-path", "DataService/json/SyncReply/SelectQuery", "--body",
				query]);
		using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
		string? version = document.RootElement.GetProperty("rows").EnumerateArray()
			.Select(row => row.GetProperty("Version").GetString()).FirstOrDefault();
		if (!Version.TryParse(version, out Version? installed) || installed < MinimumCliogate) {
			Assert.Ignore($"lock-package and unlock-package need cliogate {MinimumCliogate} or later on "
				+ $"'{_environmentName}'; it has {version ?? "none"}.");
		}
	}

	private async Task RunCliOrFailAsync(CancellationToken cancellationToken, params string[] arguments) {
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(_settings, arguments,
			cancellationToken: cancellationToken);
		result.ExitCode.Should().Be(0, because: $"the arrange step '{arguments[0]}' must succeed: "
			+ $"{result.StandardOutput}{result.StandardError}");
	}

	private Task<string?> CleanupCliAsync(string description, params string[] arguments) =>
		BoundedCleanup.RunAsync(async token => (await ClioCliCommandRunner.RunAsync(_settings, arguments,
			cancellationToken: token)).ExitCode, TimeSpan.FromMinutes(2), description);
}
