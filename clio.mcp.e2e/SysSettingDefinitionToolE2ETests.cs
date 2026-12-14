using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// ENG-108502: update-sys-setting-definition through the real clio MCP server (routed via clio-run, the tool is
/// long-tail) and its CLI verb, and the definition fields get-sys-setting now returns. Every test that could write
/// works on a scratch setting it creates and deletes; the shared Maintainer setting is only read.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("sys-setting")]
[NonParallelizable]
public sealed class SysSettingDefinitionToolE2ETests : McpContractFixtureBase {

	private const string DefinitionToolName = SysSettingDefinitionUpdateTool.UpdateSysSettingDefinitionToolName;
	private const string GetToolName = SysSettingGetTool.GetSysSettingToolName;
	private const string CreateToolName = SysSettingCreateTool.CreateSysSettingToolName;
	private const string KnownPlatformSetting = "Maintainer";

	#region Non-writing tests

	[Test]
	[AllureTag(GetToolName)]
	[AllureName("get-sys-setting returns the definition fields with the value")]
	[AllureDescription("Reads the OOTB Maintainer setting and verifies the id, name, value type and the three flags come back with the value.")]
	[Description("Reads the OOTB Maintainer setting and verifies the id, name, value type and the three flags come back with the value.")]
	public async Task GetSysSetting_Should_Return_Definition_Fields() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);

		// Act
		SysSettingGetResult response = await AllureApi.Step("Read Maintainer with get-sys-setting",
			() => GetAsync(arrangeContext, KnownPlatformSetting));

		// Assert
		AllureApi.Step("Assert the read succeeded and carries the Id and name", () => {
			response.Success.Should().BeTrue(because: "Maintainer exists on every product");
			response.Id.Should().NotBeNull(because: "the definition carries the setting's Id");
			response.Name.Should().NotBeNullOrWhiteSpace(because: "every OOTB setting has a display name");
		});
		AllureApi.Step("Assert the value type and the three flags are returned", () => {
			response.ValueTypeName.Should().EndWith("Text", because: "Maintainer is stored as one of the text types");
			response.IsCacheable.Should().NotBeNull(because: "the caching flag is part of the definition");
			response.IsPersonal.Should().NotBeNull(because: "the personal flag is part of the definition");
			response.IsSSPAvailable.Should().NotBeNull(because: "the portal flag is part of the definition");
		});
	}

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("update-sys-setting-definition is discoverable and its bare name asks for confirmation")]
	[AllureDescription("Checks the tool is in the lazy discovery surface, then calls it by its bare name and verifies the durable gate answers confirmation-required instead of executing.")]
	[Description("Checks the tool is in the lazy discovery surface, then calls it by its bare name and verifies the durable gate answers confirmation-required instead of executing.")]
	public async Task UpdateSysSettingDefinition_Should_Be_Discoverable_And_Require_Confirmation_By_Bare_Name() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);
		// An unknown code: should the gate ever let the call through, nothing exists to rename.
		string code = $"UsrMcpE2ENone{Guid.NewGuid():N}"[..32];

		// Act
		IReadOnlyCollection<string> toolNames = await AllureApi.Step("List the reachable tools",
			() => arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token));
		CallToolResult result = await AllureApi.Step("Call the tool by its bare name",
			() => arrangeContext.Session.CallToolRawAsync(DefinitionToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = arrangeContext.EnvironmentName, ["code"] = code,
						["name"] = "must not be written"
					}
				}, arrangeContext.CancellationTokenSource.Token));
		string serialized = JsonSerializer.Serialize(result);

		// Assert
		AllureApi.Step("Assert the tool is discoverable", () =>
			toolNames.Should().Contain(DefinitionToolName,
				because: "the long-tail tool is listed in the get-tool-contract index"));
		AllureApi.Step("Assert the durable gate answered before the tool ran", () => {
			serialized.Should().Contain("confirmation-required",
				because: "a write-capable long-tail tool called by bare name must go through the approval gate");
			serialized.Should().NotContain("\"status\":\"not-found\"", because: "the gate must answer before the tool runs");
		});
	}

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("update-sys-setting-definition refuses an empty request, an unknown key and a value before any write")]
	[AllureDescription("Sends three malformed requests, none of them carrying a property to change, and verifies each is refused with its own status and the shared failure envelope.")]
	[Description("Sends three malformed requests, none of them carrying a property to change, and verifies each is refused with its own status and the shared failure envelope.")]
	public async Task UpdateSysSettingDefinition_Should_Refuse_Malformed_Requests() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);

		// Act
		SysSettingDefinitionUpdateResult empty = await AllureApi.Step("Send a request with no property",
			() => UpdateDefinitionAsync(arrangeContext, new Dictionary<string, object?> { ["code"] = KnownPlatformSetting }));
		SysSettingDefinitionUpdateResult unknown = await AllureApi.Step("Send a request with an unknown key",
			() => UpdateDefinitionAsync(arrangeContext,
				new Dictionary<string, object?> { ["code"] = KnownPlatformSetting, ["caption"] = "x" }));
		SysSettingDefinitionUpdateResult value = await AllureApi.Step("Send a request with a value",
			() => UpdateDefinitionAsync(arrangeContext,
				new Dictionary<string, object?> { ["code"] = KnownPlatformSetting, ["value"] = "y" }));

		// Assert
		AllureApi.Step("Assert an empty request is nothing-to-change", () =>
			empty.Status.Should().Be(SysSettingDefinitionStatuses.NothingToChange, because: "no property was given"));
		AllureApi.Step("Assert an unknown key is refused with the valid arguments", () => {
			unknown.Status.Should().Be(SysSettingDefinitionStatuses.UnknownArgument, because: "caption is not an argument");
			unknown.Cause.Should().Contain("Valid arguments", because: "the refusal lists what the tool accepts");
		});
		AllureApi.Step("Assert a value is refused", () =>
			value.Status.Should().Be(SysSettingDefinitionStatuses.ValueNotAccepted, because: "this tool never writes a value"));
		AllureApi.Step("Assert every refusal carries a correlation ID", () =>
			new[] { empty, unknown, value }.Should().OnlyContain(result => !string.IsNullOrWhiteSpace(result.CorrelationId),
				because: "every refusal carries the ID of its log line"));
	}

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("update-sys-setting-definition answers not-found for an unknown code")]
	[AllureDescription("Asks to rename a code no setting has and verifies the not-found status naming the environment.")]
	[Description("Asks to rename a code no setting has and verifies the not-found status naming the environment.")]
	public async Task UpdateSysSettingDefinition_Should_Report_NotFound_For_Unknown_Code() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: false);
		string code = $"UsrMcpE2ENone{Guid.NewGuid():N}"[..32];

		// Act
		SysSettingDefinitionUpdateResult response = await AllureApi.Step("Rename a code no setting has",
			() => UpdateDefinitionAsync(arrangeContext, new Dictionary<string, object?> { ["code"] = code, ["name"] = "x" }));

		// Assert
		AllureApi.Step("Assert not-found naming the environment", () => {
			response.Status.Should().Be(SysSettingDefinitionStatuses.NotFound, because: "no setting has the code");
			response.Error.Should().Contain(arrangeContext.EnvironmentName!, because: "the error names where it looked");
		});
	}

	#endregion

	#region Writing tests (opt-in)

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("update-sys-setting-definition renames a Text setting, keeps its value, and is idempotent")]
	[AllureDescription("Creates a Text setting, previews a change with dry-run, applies name, description and personal flag, verifies the read-back and the untouched value, repeats the call for no-change, refuses a new code, and deletes the setting.")]
	[Description("Creates a Text setting, previews a change with dry-run, applies name, description and personal flag, verifies the read-back and the untouched value, repeats the call for no-change, refuses a new code, and deletes the setting.")]
	public async Task UpdateSysSettingDefinition_Should_Change_Properties_And_Keep_Value() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = $"UsrMcpE2EDef{Guid.NewGuid():N}"[..32];
		Dictionary<string, object?> request = new() {
			["code"] = code, ["name"] = "Renamed by clio E2E", ["description"] = "Set by clio E2E", ["is-personal"] = true
		};

		bool scenarioCompleted = false;
		try {
			await AllureApi.Step("Create a scratch Text setting with a value",
				() => CreateSettingAsync(arrangeContext, code, "Text", "kept-value"));

			// Act
			SysSettingDefinitionUpdateResult preview = await AllureApi.Step("Preview the change with dry-run",
				() => UpdateDefinitionAsync(arrangeContext, new Dictionary<string, object?>(request) { ["dry-run"] = true }));
			SysSettingGetResult afterPreview = await AllureApi.Step("Read the setting after the preview",
				() => GetAsync(arrangeContext, code));
			SysSettingDefinitionUpdateResult updated = await AllureApi.Step("Apply name, description and personal flag",
				() => UpdateDefinitionAsync(arrangeContext, request));
			SysSettingGetResult readBack = await AllureApi.Step("Read the setting back", () => GetAsync(arrangeContext, code));
			SysSettingDefinitionUpdateResult repeated = await AllureApi.Step("Send the same change again",
				() => UpdateDefinitionAsync(arrangeContext, request));
			SysSettingDefinitionUpdateResult newCode = await AllureApi.Step("Ask for a new code",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["new-code"] = code + "X" }));

			// Assert
			AllureApi.Step("Assert the preview shows the merge and writes nothing", () => {
				preview.Status.Should().Be(SysSettingDefinitionStatuses.Preview, because: "dry-run writes nothing");
				preview.After!.Name.Should().Be("Renamed by clio E2E", because: "the preview shows the merged definition");
				afterPreview.Name.Should().Be(code, because: "a dry run must not change the stored name");
			});
			AllureApi.Step("Assert the update changed three properties and no value row", () => {
				updated.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: $"the change is valid: {updated.Error}");
				updated.Changed.Should().BeEquivalentTo(["name", "description", "is-personal"], because: "three properties differ");
				updated.ValueUnchanged.Should().BeTrue(because: "no value row is written by a definition change");
				updated.PackageBindings.Should().BeEmpty(because: "a setting created through MCP ships in no package");
			});
			AllureApi.Step("Assert the read-back holds the new properties and the old value", () => {
				readBack.Name.Should().Be("Renamed by clio E2E", because: "the new name is stored");
				readBack.Description.Should().Be("Set by clio E2E", because: "the new description is stored");
				readBack.IsPersonal.Should().BeTrue(because: "the new flag is stored");
				readBack.ValueTypeName.Should().Be("Text", because: "the type is sent back unchanged");
				readBack.Value.Should().Be("kept-value", because: "the value is never changed");
			});
			AllureApi.Step("Assert the repeated change is no-change", () =>
				repeated.Status.Should().Be(SysSettingDefinitionStatuses.NoChange,
					because: "the same request again changes nothing"));
			AllureApi.Step("Assert a new code is refused", () =>
				newCode.Status.Should().Be(SysSettingDefinitionStatuses.CodeChangeNotSupported,
					because: "rights and readers refer to the code, so it is never changed"));
			scenarioCompleted = true;
		} finally {
			await DeleteScratchSettingAsync(arrangeContext, code, scenarioCompleted);
		}
	}

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("update-sys-setting-definition renames a Lookup setting and keeps its target schema")]
	[AllureDescription("Creates a Lookup setting bound to Contact, renames it, and verifies the value type and the Lookup target are still the stored ones; deletes the setting.")]
	[Description("Creates a Lookup setting bound to Contact, renames it, and verifies the value type and the Lookup target are still the stored ones; deletes the setting.")]
	public async Task UpdateSysSettingDefinition_Should_Keep_Lookup_Target_On_Rename() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = $"UsrMcpE2ELkDef{Guid.NewGuid():N}"[..32];

		bool scenarioCompleted = false;
		try {
			await AllureApi.Step("Create a scratch Lookup setting on Contact",
				() => CreateSettingAsync(arrangeContext, code, "Lookup", null, referenceSchemaName: "Contact"));

			// Act
			SysSettingDefinitionUpdateResult renamed = await AllureApi.Step("Rename the setting",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["name"] = "Lookup renamed by clio E2E" }));
			SysSettingGetResult readBack = await AllureApi.Step("Read the setting back", () => GetAsync(arrangeContext, code));

			// Assert
			AllureApi.Step("Assert the rename is stored", () => {
				renamed.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: $"a rename is valid: {renamed.Error}");
				readBack.Name.Should().Be("Lookup renamed by clio E2E", because: "the new name is stored");
			});
			AllureApi.Step("Assert the type and the Lookup target are kept", () => {
				readBack.ValueTypeName.Should().Be("Lookup", because: "the type is sent back unchanged");
				readBack.ReferenceSchemaName.Should().Be("Contact",
					because: "an omitted Lookup target would be cleared by the platform, so the stored one must be sent back");
			});
			scenarioCompleted = true;
		} finally {
			await DeleteScratchSettingAsync(arrangeContext, code, scenarioCompleted);
		}
	}

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("update-sys-setting-definition turns caching off and the personal flag on for an Integer setting")]
	[AllureDescription("Creates an Integer setting, turns caching off and then the personal flag on, and verifies both flags read back; deletes the setting.")]
	[Description("Creates an Integer setting, turns caching off and then the personal flag on, and verifies both flags read back; deletes the setting.")]
	public async Task UpdateSysSettingDefinition_Should_Change_Flags_Of_An_Integer_Setting() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = $"UsrMcpE2EIntDef{Guid.NewGuid():N}"[..32];

		bool scenarioCompleted = false;
		try {
			await AllureApi.Step("Create a scratch Integer setting with a value",
				() => CreateSettingAsync(arrangeContext, code, "Integer", "7"));

			// Act
			SysSettingDefinitionUpdateResult uncached = await AllureApi.Step("Turn caching off",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["is-cacheable"] = false }));
			SysSettingDefinitionUpdateResult personal = await AllureApi.Step("Turn the personal flag on",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["is-personal"] = true }));
			SysSettingGetResult readBack = await AllureApi.Step("Read the setting back", () => GetAsync(arrangeContext, code));

			// Assert
			AllureApi.Step("Assert caching off is stored with the cache-reload warning", () => {
				uncached.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: $"caching off is valid: {uncached.Error}");
				uncached.Warnings!.Select(warning => warning.Kind).Should().Contain(SysSettingDefinitionWarningKinds.CacheReload,
					because: "a caching change reloads the server value cache");
			});
			AllureApi.Step("Assert both flags read back and the value is kept", () => {
				personal.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: $"the flag change is valid: {personal.Error}");
				readBack.IsCacheable.Should().BeFalse(because: "the first change is stored");
				readBack.IsPersonal.Should().BeTrue(because: "the second change is stored");
				readBack.Value.Should().Be("7", because: "the value is never changed");
			});
			scenarioCompleted = true;
		} finally {
			await DeleteScratchSettingAsync(arrangeContext, code, scenarioCompleted);
		}
	}

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("update-sys-setting-definition handles caching and a type change on a Date setting")]
	[AllureDescription("Creates a Date setting (cached, as clio creates it): a repeated is-cacheable true is no-change with the cacheable-type warning, caching off is allowed, caching on is then refused and a type change is refused; deletes the setting.")]
	[Description("Creates a Date setting (cached, as clio creates it): a repeated is-cacheable true is no-change with the cacheable-type warning, caching off is allowed, caching on is then refused and a type change is refused; deletes the setting.")]
	public async Task UpdateSysSettingDefinition_Should_Apply_The_Caching_Rule_To_A_Date_Setting() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = $"UsrMcpE2EDate{Guid.NewGuid():N}"[..32];

		bool scenarioCompleted = false;
		try {
			await AllureApi.Step("Create a scratch Date setting", () => CreateSettingAsync(arrangeContext, code, "Date", null));

			// Act
			SysSettingDefinitionUpdateResult repeatedTrue = await AllureApi.Step("Send is-cacheable true again",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["is-cacheable"] = true }));
			SysSettingDefinitionUpdateResult uncache = await AllureApi.Step("Turn caching off",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["is-cacheable"] = false }));
			SysSettingDefinitionUpdateResult typeChange = await AllureApi.Step("Ask for another value type",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["value-type-name"] = "Text" }));
			SysSettingDefinitionUpdateResult cacheable = await AllureApi.Step("Turn caching on",
				() => UpdateDefinitionAsync(arrangeContext,
					new Dictionary<string, object?> { ["code"] = code, ["is-cacheable"] = true }));
			SysSettingGetResult readBack = await AllureApi.Step("Read the setting back", () => GetAsync(arrangeContext, code));

			// Assert
			AllureApi.Step("Assert a repeated true is no-change with the cacheable-type warning", () => {
				repeatedTrue.Status.Should().Be(SysSettingDefinitionStatuses.NoChange,
					because: "the flag already has the requested value");
				repeatedTrue.Warnings!.Select(warning => warning.Kind).Should().Contain(
					SysSettingDefinitionWarningKinds.CacheableType, because: "caching has no effect for this type");
			});
			AllureApi.Step("Assert caching off is allowed", () =>
				uncache.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: $"caching off is valid: {uncache.Error}"));
			AllureApi.Step("Assert the type change and caching on are refused", () => {
				typeChange.Status.Should().Be(SysSettingDefinitionStatuses.ValueTypeChangeNotSupported,
					because: "a type change would lose the stored values");
				cacheable.Status.Should().Be(SysSettingDefinitionStatuses.CacheableNotAllowedForType,
					because: "the system settings card does not allow caching a Date setting");
			});
			AllureApi.Step("Assert the refusals wrote nothing", () => {
				readBack.ValueTypeName.Should().Be("Date", because: "the refused type change wrote nothing");
				readBack.IsCacheable.Should().BeFalse(because: "the refused caching change wrote nothing");
			});
			scenarioCompleted = true;
		} finally {
			await DeleteScratchSettingAsync(arrangeContext, code, scenarioCompleted);
		}
	}

	[Test]
	[AllureTag(DefinitionToolName)]
	[AllureName("The update-sys-setting-definition CLI verb gives the same results as the MCP tool")]
	[AllureDescription("Creates a Text setting, previews and applies a rename through the CLI, verifies the JSON status and exit codes, verifies a refused type change exits 1, and deletes the setting.")]
	[Description("Creates a Text setting, previews and applies a rename through the CLI, verifies the JSON status and exit codes, verifies a refused type change exits 1, and deletes the setting.")]
	public async Task UpdateSysSettingDefinition_Cli_Should_Match_The_Mcp_Tool() {
		// Arrange
		await using ArrangeContext arrangeContext = await ArrangeAsync(requireDestructiveOptIn: true);
		string code = $"UsrMcpE2ECliDef{Guid.NewGuid():N}"[..32];

		bool scenarioCompleted = false;
		try {
			await AllureApi.Step("Create a scratch Text setting with a value",
				() => CreateSettingAsync(arrangeContext, code, "Text", "cli-value"));

			// Act
			ClioCliCommandResult preview = await AllureApi.Step("Preview a rename through the CLI",
				() => RunCliAsync(arrangeContext, "--code", code, "--name", "CLI renamed", "--dry-run"));
			ClioCliCommandResult updated = await AllureApi.Step("Apply the rename through the CLI",
				() => RunCliAsync(arrangeContext, "--code", code, "--name", "CLI renamed"));
			ClioCliCommandResult refused = await AllureApi.Step("Ask for another value type through the CLI",
				() => RunCliAsync(arrangeContext, "--code", code, "--value-type-name", "Integer"));
			SysSettingGetResult readBack = await AllureApi.Step("Read the setting back", () => GetAsync(arrangeContext, code));

			// Assert
			AllureApi.Step("Assert the preview exits 0 with status preview", () => {
				preview.ExitCode.Should().Be(0, because: "a preview is a successful answer");
				CliStatus(preview).Should().Be(SysSettingDefinitionStatuses.Preview, because: "--dry-run writes nothing");
			});
			AllureApi.Step("Assert the rename exits 0 with status updated", () => {
				updated.ExitCode.Should().Be(0, because: $"the rename is valid: {updated.StandardOutput}{updated.StandardError}");
				CliStatus(updated).Should().Be(SysSettingDefinitionStatuses.Updated, because: "the CLI prints the MCP result");
			});
			AllureApi.Step("Assert the type change exits 1 with its refusal status", () => {
				refused.ExitCode.Should().Be(1, because: "a refusal exits 1");
				CliStatus(refused).Should().Be(SysSettingDefinitionStatuses.ValueTypeChangeNotSupported,
					because: "the hidden option is refused by the same rule as on MCP");
			});
			AllureApi.Step("Assert the CLI wrote the rename and kept the value", () => {
				readBack.Name.Should().Be("CLI renamed", because: "the CLI wrote the same change the tool would");
				readBack.Value.Should().Be("cli-value", because: "the value is never changed");
			});
			scenarioCompleted = true;
		} finally {
			await DeleteScratchSettingAsync(arrangeContext, code, scenarioCompleted);
		}
	}

	#endregion

	#region Helpers

	private static async Task<SysSettingDefinitionUpdateResult> UpdateDefinitionAsync(ArrangeContext arrangeContext,
		Dictionary<string, object?> args) {
		args["environment-name"] = arrangeContext.EnvironmentName;
		CallToolResult result = await CallToolAsync(arrangeContext, DefinitionToolName, args);
		result.IsError.Should().NotBeTrue(because: "a refusal is a structured result, not a transport error");
		return EntitySchemaStructuredResultParser.Extract<SysSettingDefinitionUpdateResult>(result);
	}

	private static async Task<SysSettingGetResult> GetAsync(ArrangeContext arrangeContext, string code) {
		CallToolResult result = await CallToolAsync(arrangeContext, GetToolName, new Dictionary<string, object?> {
			["environment-name"] = arrangeContext.EnvironmentName, ["code"] = code
		});
		return EntitySchemaStructuredResultParser.Extract<SysSettingGetResult>(result);
	}

	private static async Task CreateSettingAsync(ArrangeContext arrangeContext, string code, string type,
		string? value, string? referenceSchemaName = null) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = arrangeContext.EnvironmentName, ["code"] = code, ["name"] = code,
			["value-type-name"] = type
		};
		if (value is not null) {
			args["value"] = value;
		}
		if (referenceSchemaName is not null) {
			args["reference-schema-name"] = referenceSchemaName;
		}
		SysSettingCreateResult created = EntitySchemaStructuredResultParser.Extract<SysSettingCreateResult>(
			await CallToolAsync(arrangeContext, CreateToolName, args));
		created.Success.Should().BeTrue(because: $"the scenario needs its own setting: {created.Error}");
	}

	private static Task<ClioCliCommandResult> RunCliAsync(ArrangeContext arrangeContext, params string[] options) =>
		ClioCliCommandRunner.RunAsync(arrangeContext.Settings,
			["update-sys-setting-definition", "-e", arrangeContext.EnvironmentName!, .. options],
			cancellationToken: arrangeContext.CancellationTokenSource.Token);

	// The error line of a refusal goes to stderr; stdout carries only the JSON document.
	private static string? CliStatus(ClioCliCommandResult result) {
		using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
		return document.RootElement.GetProperty("status").GetString();
	}

	// After a failed scenario a failed cleanup is written to the test output instead of thrown: thrown from the
	// finally block, it would replace the scenario's own failure in the report.
	private static async Task DeleteScratchSettingAsync(ArrangeContext arrangeContext, string code,
		bool scenarioCompleted) {
		if (scenarioCompleted) {
			await AllureApi.Step("Delete the scratch setting", () => DeleteSettingByCodeAsync(arrangeContext, code));
			return;
		}
		try {
			await DeleteSettingByCodeAsync(arrangeContext, code);
		} catch (Exception cleanupFailure) {
			await TestContext.Progress.WriteLineAsync(
				$"Scratch sys-setting '{code}' may be left on the stand: {cleanupFailure.Message}");
		}
	}

	// clio has no delete-sys-setting; the platform's own delete request removes the definition and its value rows.
	// The Id comes from a query of its own, not from get-sys-setting: get keeps the value when its definition read
	// fails and then reports no Id, which would pass for a setting that is already gone. The budget is the
	// teardown's own, so a test that ran out of time still removes its setting.
	private static async Task DeleteSettingByCodeAsync(ArrangeContext arrangeContext, string code) {
		using CancellationTokenSource teardownBudget = new(TimeSpan.FromMinutes(2));
		Guid? id = await FindSettingIdAsync(arrangeContext, code, teardownBudget.Token);
		if (id is null) {
			return;
		}
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(arrangeContext.Settings,
			["call-service", "-e", arrangeContext.EnvironmentName!, "--service-path",
				"DataService/json/SyncReply/DeleteSysSettingRequest", "--body",
				JsonSerializer.Serialize(new { primaryColumnValues = new[] { id.Value } })],
			cancellationToken: teardownBudget.Token);
		result.ExitCode.Should().Be(0,
			because: $"the teardown must remove the scratch setting: {result.StandardOutput}{result.StandardError}");
		(await FindSettingIdAsync(arrangeContext, code, teardownBudget.Token)).Should().BeNull(
			because: "the scratch setting must be gone after the teardown");
	}

	private static async Task<Guid?> FindSettingIdAsync(ArrangeContext arrangeContext, string code,
		CancellationToken cancellationToken) {
		string query = JsonSerializer.Serialize(new {
			rootSchemaName = "SysSettings", operationType = 0,
			columns = new { items = new { Id = new { expression = new { expressionType = 0, columnPath = "Id" } } } },
			filters = new {
				filterType = 6,
				items = new {
					code = new {
						filterType = 1, comparisonType = 3,
						leftExpression = new { expressionType = 0, columnPath = "Code" },
						rightExpression = new { expressionType = 2, parameter = new { dataValueType = 1, value = code } }
					}
				}
			}
		});
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(arrangeContext.Settings,
			["call-service", "-e", arrangeContext.EnvironmentName!, "--service-path",
				"DataService/json/SyncReply/SelectQuery", "--body", query],
			cancellationToken: cancellationToken);
		result.ExitCode.Should().Be(0,
			because: $"the teardown must be able to look the setting up: {result.StandardOutput}{result.StandardError}");
		using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
		document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(
			because: $"an unread lookup cannot tell a deleted setting from a failed read: {result.StandardOutput}");
		JsonElement[] rows = document.RootElement.GetProperty("rows").EnumerateArray().ToArray();
		return rows.Length == 0 ? null : rows[0].GetProperty("Id").GetGuid();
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

	private async Task<ArrangeContext> ArrangeAsync(bool requireDestructiveOptIn) {
		McpE2ESettings settings = TestConfiguration.Load();
		if (requireDestructiveOptIn && !settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run the writing sys-setting definition MCP end-to-end tests.");
		}
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMinutes(4));
		// Configured stand only: a fallback environment that merely answers was never authorized for writes.
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"Configure McpE2E:Sandbox:EnvironmentName to run sys-setting definition MCP E2E tests.");
		return new ArrangeContext(Session, cancellationTokenSource, environmentName, settings);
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
