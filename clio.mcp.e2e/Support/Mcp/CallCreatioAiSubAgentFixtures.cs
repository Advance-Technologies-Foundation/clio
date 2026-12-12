using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Package;
using FluentAssertions;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>
/// The Sub-agents (Creatio.ai skills) the Call Creatio.ai element cases call. The cases create them on the stand
/// themselves, so a stand needs CrtCopilot and nothing else: no product Sub-agent package
/// (CrtCaseKnowledgeCopilot, CrtCustomer360AI) and no hand-made item.
/// <para>They are created through the Creatio.ai skill designer's own service,
/// <c>CopilotIntentSchemaDesignerService</c>: <c>CreateNewSchema</c> with a fixed schema UId, then <c>SaveSchema</c>
/// of the returned design schema with the fixture's code, mode, status and parameters. That service is core (shipped
/// on .NET Framework and .NET Core alike) and runs the designer's own validation, default rights and package
/// dependencies, so a fixture is stored exactly as one built by hand in the designer. Nothing is compiled and the site
/// does not restart, unlike installing a fixture package.</para>
/// <para>Idempotent: a fixture is looked up by its code and reused when present, never re-saved and never deleted, so
/// repeated and concurrent-in-sequence runs share one copy. Because a present fixture is reused as it is, changing a
/// fixture's shape means giving it a new code (and UId). Only fixture codes are ever written: a product Sub-agent is
/// never touched.</para>
/// </summary>
internal static class CallCreatioAiSubAgentFixtures {

	#region Constants: Internal

	/// <summary>A Workflows-mode, Active Sub-agent with a collection and a text input and no outputs of its own.</summary>
	internal const string RecordsAgent = "UsrClioE2eSubAgentRecords";

	/// <summary>The CompositeObjectList input of <see cref="RecordsAgent"/>.</summary>
	internal const string CollectionInput = "Records";

	/// <summary>The text input of <see cref="RecordsAgent"/>.</summary>
	internal const string TextInput = "Question";

	/// <summary>A Workflows-mode, Active Sub-agent with a text input and text outputs.</summary>
	internal const string AddressAgent = "UsrClioE2eSubAgentAddress";

	/// <summary>The text input of <see cref="AddressAgent"/>.</summary>
	internal const string AddressInput = "FullAddress";

	/// <summary>An output of <see cref="AddressAgent"/>.</summary>
	internal const string AddressOutput = "Zip";

	/// <summary>A Prompt-agents (Chat) Active skill, which a process may not call.</summary>
	internal const string ChatSkill = "UsrClioE2eSubAgentChat";

	#endregion

	#region Constants: Private

	private const string DesignerService = "ServiceModel/CopilotIntentSchemaDesignerService.svc";
	private const string IntentSchemaManagerName = "CopilotIntentSchemaManager";
	private const string Culture = "en-US";
	private const string MaxSizeText = "c0f04627-4620-4bc0-84e5-9419dc8516b1";
	private const string CompositeObjectList = "651ec16f-d140-46db-b9e2-825c985a8ac2";

	// The designer's Where to use: "API" is Workflows (Behavior.SkipForChat), "Chat" is Prompt agents.
	private const string WorkflowsMode = "API";
	private const string ChatMode = "Chat";

	#endregion

	#region Fields: Private

	private static readonly SubAgentFixture[] Fixtures = [
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a11", RecordsAgent, "Clio E2E records Sub-agent", WorkflowsMode,
			[
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a12", CollectionInput, CompositeObjectList),
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a13", TextInput, MaxSizeText)
			],
			[]),
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a21", AddressAgent, "Clio E2E address Sub-agent", WorkflowsMode,
			[new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a22", AddressInput, MaxSizeText)],
			[
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a23", AddressOutput, MaxSizeText),
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a24", "City", MaxSizeText)
			]),
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a31", ChatSkill, "Clio E2E chat skill", ChatMode,
			[new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a32", TextInput, MaxSizeText)],
			[])
	];

	// The environments whose fixtures this test run has already ensured; the cases run strictly in sequence.
	private static readonly HashSet<string> EnsuredEnvironments = new(StringComparer.OrdinalIgnoreCase);

	#endregion

	#region Methods: Internal

	/// <summary>
	/// Creates every fixture Sub-agent the stand does not carry yet, in the <c>Custom</c> package, and fails the test
	/// with the designer's own answer when one cannot be created.
	/// </summary>
	internal static async Task EnsureAsync(ProcessDesignerArrangeContext context) {
		if (EnsuredEnvironments.Contains(context.EnvironmentName)) {
			return;
		}
		List<SubAgentFixture> missing = [];
		foreach (SubAgentFixture fixture in Fixtures) {
			if (!await ExistsAsync(context, fixture.Code)) {
				missing.Add(fixture);
			}
		}
		if (missing.Count > 0) {
			string packageUId = await CustomPackageUIdAsync(context);
			McpE2ESettings settings = TestConfiguration.Load();
			settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			foreach (SubAgentFixture fixture in missing) {
				await CreateAsync(settings, context.EnvironmentName, packageUId, fixture);
				(await ExistsAsync(context, fixture.Code)).Should().BeTrue(
					because: $"the designer reported the Sub-agent {fixture.Code} saved, so its SysSchema row must exist");
			}
		}
		EnsuredEnvironments.Add(context.EnvironmentName);
	}

	#endregion

	#region Methods: Private

	private static async Task<bool> ExistsAsync(ProcessDesignerArrangeContext context, string code) {
		JsonElement rows = await ProcessDesignerStoredReads.SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery(
			"SysSchema", [new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")], [
				new SelectQueryHelper.SelectQueryFilterDefinition("Name", code, SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", IntentSchemaManagerName,
					SelectQueryHelper.TextDataValueType)
			], rowCount: 1), $"the {code} Sub-agent row");
		return rows.GetArrayLength() > 0;
	}

	private static async Task<string> CustomPackageUIdAsync(ProcessDesignerArrangeContext context) {
		JsonElement rows = await ProcessDesignerStoredReads.SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery(
			"SysPackage", [new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId")], [
				new SelectQueryHelper.SelectQueryFilterDefinition("Name", "Custom", SelectQueryHelper.TextDataValueType)
			], rowCount: 1), "the Custom package row");
		rows.GetArrayLength().Should().Be(1, because: "the fixture Sub-agents are saved into the Custom package");
		string? packageUId = rows[0].GetProperty("UId").GetString();
		packageUId.Should().NotBeNullOrWhiteSpace(because: "the Custom package row carries its UId");
		return packageUId!;
	}

	private static async Task CreateAsync(McpE2ESettings settings, string environmentName, string packageUId,
			SubAgentFixture fixture) {
		JsonObject created = await CallDesignerAsync(settings, environmentName, "CreateNewSchema", new JsonObject {
			["packageUId"] = packageUId,
			["schemaUId"] = fixture.UId,
			["extendParent"] = false,
			["cultures"] = new JsonArray(Culture)
		}, $"creating the design schema of {fixture.Code}");
		JsonObject schema = created["schema"] as JsonObject
			?? throw new InvalidOperationException(
				$"CreateNewSchema answered without a schema for {fixture.Code}: {created.ToJsonString()}");
		schema["name"] = fixture.Code;
		schema["caption"] = Localizable(fixture.Caption);
		schema["description"] = Localizable(fixture.Caption);
		schema["prompt"] = $"Clio MCP end-to-end fixture {fixture.Code}. Answer briefly from the inputs given.";
		schema["intentDescription"] = $"A fixture the clio MCP end-to-end tests call from a process ({fixture.Code}).";
		schema["type"] = "Skill";
		schema["status"] = "Active";
		schema["mode"] = fixture.Mode;
		schema["usePageContext"] = false;
		schema["useChatHistory"] = false;
		schema["workflowOnly"] = false;
		schema["useDefaultSystemPrompt"] = false;
		schema["inputParameters"] = Parameters(fixture.Inputs);
		schema["outputParameters"] = Parameters(fixture.Outputs);
		await CallDesignerAsync(settings, environmentName, "SaveSchema", schema, $"saving the Sub-agent {fixture.Code}");
	}

	private static JsonArray Parameters(IEnumerable<SubAgentParameter> parameters) =>
		new([.. parameters.Select(parameter => (JsonNode?)new JsonObject {
			["uId"] = parameter.UId,
			["name"] = parameter.Name,
			["dataValueTypeUId"] = parameter.DataValueTypeUId,
			["caption"] = Localizable(parameter.Name),
			["description"] = $"The {parameter.Name} of a clio MCP end-to-end fixture."
		})]);

	private static JsonArray Localizable(string value) =>
		[new JsonObject { ["cultureName"] = Culture, ["value"] = value }];

	/// <summary>
	/// Posts <paramref name="body"/> to a designer method through <c>call-service</c> (from a file: a design schema
	/// can outgrow a command line) and returns the answer, failing the test unless the designer reports success.
	/// </summary>
	private static async Task<JsonObject> CallDesignerAsync(McpE2ESettings settings, string environmentName,
			string method, JsonObject body, string what) {
		string directory = ScratchDirectory.CreateUnderPhysicalTemp("clio-call-creatio-ai-fixture");
		try {
			string bodyFile = Path.Combine(directory, "body.json");
			await File.WriteAllTextAsync(bodyFile, body.ToJsonString());
			ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(settings, [
				"call-service", "-e", environmentName, "--service-path", $"{DesignerService}/{method}",
				"-f", bodyFile, "--timeout", "120000"
			]);
			result.ExitCode.Should().Be(0,
				because: $"{what} must reach the Creatio.ai designer service; stdout: {result.StandardOutput} stderr: {result.StandardError}");
			string output = result.StandardOutput;
			int start = output.IndexOf('{');
			int end = output.LastIndexOf('}');
			start.Should().BeGreaterThanOrEqualTo(0, because: $"{what} answers JSON; output: {output}");
			JsonObject answer = JsonNode.Parse(output[start..(end + 1)])!.AsObject();
			(answer["success"]?.GetValue<bool>() ?? false).Should().BeTrue(
				because: $"{what} must succeed; the designer answered: {answer["errorInfo"]?.ToJsonString() ?? output}");
			return answer;
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	#endregion

	#region Records

	/// <summary>One fixture Sub-agent: a fixed UId and code, the designer's Where to use, and its parameters.</summary>
	private sealed record SubAgentFixture(string UId, string Code, string Caption, string Mode,
		SubAgentParameter[] Inputs, SubAgentParameter[] Outputs);

	/// <summary>One parameter of a fixture Sub-agent, with a fixed UId.</summary>
	private sealed record SubAgentParameter(string UId, string Name, string DataValueTypeUId);

	#endregion

}
