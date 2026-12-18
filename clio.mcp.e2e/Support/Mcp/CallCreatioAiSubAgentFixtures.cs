using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Clio.Common;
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
/// does not restart, unlike installing a fixture package. The designer is called directly with the registered
/// environment's credentials, not through <c>clio call-service</c>, because <c>call-service</c> deliberately never
/// prints a body the service reported as failed: a fixture that cannot be created or re-saved fails the case with the
/// designer method and its whole answer (HTTP status and body).</para>
/// <para>Idempotent and self-healing: a fixture is looked up by its code; a missing one is created, and a present one
/// is read back through the designer (<c>GetSchema</c>) and compared with its intended type, Where to use, status,
/// en-US caption and parameters, each by name and data value type. One that differs - an older run's shape, or an edit on a shared stand - is re-saved with the
/// intended values. A create or a re-save that fails is checked again before the case fails, because another run (the
/// other framework lane, another developer) may have created or re-saved the same fixture at the same moment. Fixtures
/// are never deleted. Only fixture codes are ever written: a product Sub-agent is never touched.</para>
/// <para>Only the two Workflows-mode fixtures the cases must call successfully are Active. The Prompt-agents (Chat)
/// fixture is Deactivated, so Creatio.ai chat never routes a user's prompt to it; the inactive fixture and the twin of
/// the records fixture are deactivated Workflows-mode ones; none of the three can be called by anybody. The
/// In-development fixture can be selected and run only by a user who holds the CanDevelopAISkills operation, which no
/// package ships, so on most stands by nobody.</para>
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

	/// <summary>
	/// A Prompt-agents (Chat) skill, which a process may not call. Deactivated, so the chat never offers it either.
	/// </summary>
	internal const string ChatSkill = "UsrClioE2eSubAgentChat";

	/// <summary>A Workflows-mode Sub-agent that is Deactivated, which a process may not call.</summary>
	internal const string InactiveAgent = "UsrClioE2eSubAgentOff";

	/// <summary>The caption of <see cref="RecordsAgent"/>, which <see cref="RecordsTwinAgent"/> shares.</summary>
	internal const string RecordsCaption = "Clio E2E records Sub-agent";

	/// <summary>
	/// A Deactivated Workflows-mode Sub-agent with the caption of <see cref="RecordsAgent"/>: the caption then names one
	/// callable Sub-agent among two, which a build selects.
	/// </summary>
	internal const string RecordsTwinAgent = "UsrClioE2eSubAgentRecordsTwin";

	/// <summary>
	/// A Workflows-mode Sub-agent that is In development: selectable only by a user who holds the CanDevelopAISkills
	/// operation, which no package ships.
	/// </summary>
	internal const string DevelopmentAgent = "UsrClioE2eSubAgentDev";

	#endregion

	#region Constants: Private

	private const string DesignerService = "CopilotIntentSchemaDesignerService";

	private static readonly Dictionary<string, ServiceUrlBuilder.KnownRoute> DesignerRoutes = new() {
		["CreateNewSchema"] = ServiceUrlBuilder.KnownRoute.CopilotIntentCreateNewSchema,
		["GetSchema"] = ServiceUrlBuilder.KnownRoute.CopilotIntentGetSchema,
		["SaveSchema"] = ServiceUrlBuilder.KnownRoute.CopilotIntentSaveSchema
	};
	private const string IntentSchemaManagerName = "CopilotIntentSchemaManager";
	private const string Culture = "en-US";
	private const string MaxSizeText = "c0f04627-4620-4bc0-84e5-9419dc8516b1";
	private const string CompositeObjectList = "651ec16f-d140-46db-b9e2-825c985a8ac2";
	private const string SkillType = "Skill";
	private const int DesignerTimeoutMilliseconds = 120_000;
	private const int ReadAttempts = 3;
	private const int ReadRetryDelayMilliseconds = 3_000;

	// The designer's Where to use: "API" is Workflows (Behavior.SkipForChat), "Chat" is Prompt agents.
	private const string WorkflowsMode = "API";
	private const string ChatMode = "Chat";

	private const string ActiveStatus = "Active";
	private const string DeactivatedStatus = "Deactivated";
	private const string InDevelopmentStatus = "InDevelopment";

	#endregion

	#region Fields: Private

	private static readonly SubAgentFixture[] Fixtures = [
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a11", RecordsAgent, RecordsCaption, WorkflowsMode,
			ActiveStatus,
			[
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a12", CollectionInput, CompositeObjectList),
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a13", TextInput, MaxSizeText)
			],
			[]),
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a21", AddressAgent, "Clio E2E address Sub-agent", WorkflowsMode,
			ActiveStatus,
			[new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a22", AddressInput, MaxSizeText)],
			[
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a23", AddressOutput, MaxSizeText),
				new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a24", "City", MaxSizeText)
			]),
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a31", ChatSkill, "Clio E2E chat skill", ChatMode, DeactivatedStatus,
			[new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a32", TextInput, MaxSizeText)],
			[]),
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a41", InactiveAgent, "Clio E2E inactive Sub-agent", WorkflowsMode,
			DeactivatedStatus,
			[new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a42", TextInput, MaxSizeText)],
			[]),
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a51", RecordsTwinAgent, RecordsCaption, WorkflowsMode,
			DeactivatedStatus,
			[new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a52", TextInput, MaxSizeText)],
			[]),
		new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a61", DevelopmentAgent, "Clio E2E in-development Sub-agent", WorkflowsMode,
			InDevelopmentStatus,
			[new("0c1d5e2a-6b7f-4c3e-9a01-5e2b7d4f8a62", TextInput, MaxSizeText)],
			[])
	];

	// The environments whose fixtures this test run has already ensured; the cases run strictly in sequence.
	private static readonly HashSet<string> EnsuredEnvironments = new(StringComparer.OrdinalIgnoreCase);

	#endregion

	#region Methods: Internal

	/// <summary>
	/// Creates every fixture Sub-agent the stand does not carry yet, in the <c>Custom</c> package, and re-saves every
	/// one whose type, Where to use, status, en-US caption or parameters (name or data value type) differ from the
	/// fixture's. Fails the test with the designer method and its answer when a fixture can be neither created nor
	/// re-saved.
	/// </summary>
	internal static async Task EnsureAsync(ProcessDesignerArrangeContext context) {
		if (EnsuredEnvironments.Contains(context.EnvironmentName)) {
			return;
		}
		EnvironmentSettings environment = RegisteredClioEnvironmentSettingsResolver.Resolve(context.EnvironmentName);
		using IOwnedApplicationClient client = new ApplicationClientFactory(new NoReauthExecutor(),
			Clio.Common.ExternalAccess.ExternalAccessSessionProvider.CreateDefault()).CreateOwnedEnvironmentClient(environment);
		DesignerCaller designer = new(client, new ServiceUrlBuilder(environment));
		string? packageUId = null;
		foreach (SubAgentFixture fixture in Fixtures) {
			string? schemaUId = await FindSchemaUIdAsync(context, fixture.Code);
			if (schemaUId is null) {
				packageUId ??= await CustomPackageUIdAsync(context);
				DesignerAnswer createdAnswer = await TryCreateAsync(designer, packageUId, fixture);
				schemaUId = await FindSchemaUIdAsync(context, fixture.Code);
				// A failed create is accepted when the fixture exists now: a concurrent run created it first.
				schemaUId.Should().NotBeNull(because: $"the Sub-agent {fixture.Code} must exist after it was created; "
					+ createdAnswer.Describe());
			}
			await AlignAsync(designer, schemaUId!, fixture);
		}
		EnsuredEnvironments.Add(context.EnvironmentName);
	}

	#endregion

	#region Methods: Private

	private static async Task<string?> FindSchemaUIdAsync(ProcessDesignerArrangeContext context, string code) {
		JsonElement rows = await ProcessDesignerStoredReads.SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery(
			"SysSchema", [new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId")], [
				new SelectQueryHelper.SelectQueryFilterDefinition("Name", code, SelectQueryHelper.TextDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", IntentSchemaManagerName,
					SelectQueryHelper.TextDataValueType)
			], rowCount: 1), $"the {code} Sub-agent row");
		return rows.GetArrayLength() > 0 ? rows[0].GetProperty("UId").GetString() : null;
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

	/// <summary>
	/// Creates the fixture: a new design schema with the fixed UId, saved with the fixture's values. Returns the
	/// answer of the step that failed, or of the save; the caller decides by whether the fixture exists afterwards.
	/// </summary>
	private static async Task<DesignerAnswer> TryCreateAsync(DesignerCaller designer, string packageUId,
			SubAgentFixture fixture) {
		DesignerAnswer created = await designer.CallAsync("CreateNewSchema", new JsonObject {
			["packageUId"] = packageUId,
			["schemaUId"] = fixture.UId,
			["extendParent"] = false,
			["cultures"] = new JsonArray(Culture)
		}, $"creating the design schema of {fixture.Code}");
		if (!created.Succeeded || created.Body?["schema"] is not JsonObject schema) {
			return created;
		}
		Apply(schema, fixture);
		return await designer.CallAsync("SaveSchema", schema, $"saving the new Sub-agent {fixture.Code}");
	}

	/// <summary>
	/// Reads the stored fixture through the designer and re-saves it with the fixture's values when its type, Where to
	/// use, status, en-US caption or parameters (name or data value type) differ; fails naming what is stored when it
	/// still differs afterwards.
	/// </summary>
	private static async Task AlignAsync(DesignerCaller designer, string schemaUId, SubAgentFixture fixture) {
		JsonObject stored = await ReadSchemaAsync(designer, schemaUId, fixture);
		if (Mismatch(stored, fixture) is null) {
			return;
		}
		Apply(stored, fixture);
		DesignerAnswer saved = await designer.CallAsync("SaveSchema", stored,
			$"re-saving the Sub-agent {fixture.Code} with its intended values");
		// A failed re-save is accepted when the fixture is aligned now: a concurrent run re-saved it first.
		string? mismatch = Mismatch(await ReadSchemaAsync(designer, schemaUId, fixture), fixture);
		mismatch.Should().BeNull(because: $"the fixture {fixture.Code} on the stand must be a {SkillType} with Where to "
			+ $"use {fixture.Mode}, status {fixture.Status}, its en-US caption and its own parameters, and re-saving it did "
			+ "not make it so; "
			+ saved.Describe());
	}

	/// <summary>
	/// Reads the stored fixture through the designer. A failed read is retried: when two runs reach a fresh stand at
	/// once (dotnet test runs every target framework in parallel), one can read a Sub-agent the other is still saving,
	/// and GetSchema then answers a NullReferenceException. The read changes nothing, so replaying it is safe. Only an
	/// answer from the designer is retried: a call that got none (a failed login or the client timeout) fails at once.
	/// </summary>
	private static async Task<JsonObject> ReadSchemaAsync(DesignerCaller designer, string schemaUId,
			SubAgentFixture fixture) {
		DesignerAnswer answer = null!;
		for (int attempt = 1; attempt <= ReadAttempts; attempt++) {
			answer = await designer.CallAsync("GetSchema", new JsonObject {
				["schemaUId"] = schemaUId,
				["useFullHierarchy"] = false,
				["cultures"] = new JsonArray(Culture)
			}, $"reading the Sub-agent {fixture.Code} (attempt {attempt} of {ReadAttempts})");
			if ((answer.Succeeded && answer.Body?["schema"] is JsonObject) || answer.StatusCode is null) {
				break;
			}
			if (attempt < ReadAttempts) {
				await Task.Delay(ReadRetryDelayMilliseconds);
			}
		}
		(answer.Succeeded && answer.Body?["schema"] is JsonObject).Should().BeTrue(
			because: $"the stored fixture {fixture.Code} must be readable through the designer; {answer.Describe()}");
		return answer.Body!["schema"]!.AsObject();
	}

	/// <summary>What of the stored fixture differs from its intended values, or <c>null</c> when nothing does.</summary>
	private static string? Mismatch(JsonObject stored, SubAgentFixture fixture) {
		List<string> differences = [];
		Compare("type", SkillType);
		Compare("mode", fixture.Mode);
		Compare("status", fixture.Status);
		// The caption too: the shared-caption case passes vacuously when a hand edit on a shared stand renames one of
		// the two Sub-agents that share it.
		string? caption = CaptionOf(stored["caption"]);
		if (!string.Equals(caption, fixture.Caption, StringComparison.Ordinal)) {
			differences.Add($"caption is '{caption}', expected '{fixture.Caption}'");
		}
		CompareParameters("inputParameters", fixture.Inputs);
		CompareParameters("outputParameters", fixture.Outputs);
		return differences.Count == 0 ? null : string.Join("; ", differences);

		void Compare(string member, string expected) {
			string? actual = stored[member]?.GetValue<string>();
			if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) {
				differences.Add($"{member} is '{actual}', expected '{expected}'");
			}
		}

		// Each parameter as "name:type": a stand copy whose parameter was retyped by hand keeps its name, and a case
		// that needs the collection input would otherwise fail on an assertion about the collection, not the fixture.
		void CompareParameters(string member, SubAgentParameter[] expected) {
			string[] actual = [.. (stored[member] as JsonArray ?? []).OfType<JsonObject>()
				.Select(parameter => Signature(parameter["name"]?.GetValue<string>(),
					parameter["dataValueTypeUId"]?.GetValue<string>()))
				.Order(StringComparer.Ordinal)];
			string[] wanted = [.. expected.Select(parameter => Signature(parameter.Name, parameter.DataValueTypeUId))
				.Order(StringComparer.Ordinal)];
			if (!actual.SequenceEqual(wanted, StringComparer.Ordinal)) {
				differences.Add($"{member} are [{string.Join(", ", actual)}], expected [{string.Join(", ", wanted)}]");
			}
		}
	}

	/// <summary>
	/// The <see cref="Culture"/> value of a localizable caption as the designer answers it (a list of
	/// <c>cultureName</c> / <c>value</c> pairs), or a plain string; <c>null</c> when it has neither.
	/// </summary>
	private static string? CaptionOf(JsonNode? caption) {
		if (caption is JsonValue plain) {
			return plain.TryGetValue(out string? text) ? text : null;
		}
		return (caption as JsonArray ?? []).OfType<JsonObject>()
			.Where(entry => string.Equals(entry["cultureName"]?.GetValue<string>(), Culture,
				StringComparison.OrdinalIgnoreCase))
			.Select(entry => entry["value"]?.GetValue<string>())
			.FirstOrDefault();
	}

	/// <summary>
	/// A parameter as <c>name:type</c>, the type its data value type UId in the <c>D</c> format whatever case or
	/// format the designer answers in, so only a different name or type compares unequal.
	/// </summary>
	private static string Signature(string? name, string? dataValueTypeUId) =>
		$"{name ?? string.Empty}:{(Guid.TryParse(dataValueTypeUId, out Guid uId) ? uId.ToString("D") : dataValueTypeUId ?? string.Empty)}";

	/// <summary>Writes the fixture's values onto a design schema, new or read back.</summary>
	private static void Apply(JsonObject schema, SubAgentFixture fixture) {
		schema["name"] = fixture.Code;
		schema["caption"] = Localizable(fixture.Caption);
		schema["description"] = Localizable(fixture.Caption);
		schema["prompt"] = $"Clio MCP end-to-end fixture {fixture.Code}. Answer briefly from the inputs given.";
		schema["intentDescription"] = $"A fixture the clio MCP end-to-end tests call from a process ({fixture.Code}).";
		schema["type"] = SkillType;
		schema["status"] = fixture.Status;
		schema["mode"] = fixture.Mode;
		schema["usePageContext"] = false;
		schema["useChatHistory"] = false;
		schema["workflowOnly"] = false;
		schema["useDefaultSystemPrompt"] = false;
		schema["inputParameters"] = Parameters(fixture.Inputs);
		schema["outputParameters"] = Parameters(fixture.Outputs);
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

	#endregion

	#region Class: DesignerCaller

	/// <summary>Posts to the Creatio.ai skill designer service and keeps its whole answer, failed or not.</summary>
	private sealed class DesignerCaller(IOwnedApplicationClient client, ServiceUrlBuilder urlBuilder) {

		/// <summary>
		/// Posts <paramref name="body"/> to <paramref name="method"/> once (no replay: a save is a write) and returns
		/// the HTTP status and the body, whether or not the designer reports success.
		/// </summary>
		internal async Task<DesignerAnswer> CallAsync(string method, JsonObject body, string what) {
			try {
				using HttpResponseMessage response = await client.ExecutePostRequestAsync(
					urlBuilder.Build(DesignerRoutes[method]), body.ToJsonString(), DesignerTimeoutMilliseconds);
				string text = await response.Content.ReadAsStringAsync();
				JsonObject? parsed = TryParse(text);
				bool succeeded = response.IsSuccessStatusCode && (parsed?["success"]?.GetValue<bool>() ?? false);
				return new DesignerAnswer(what, method, (int)response.StatusCode, text, parsed, succeeded);
			} catch (Exception exception) {
				// A transport or sign-in failure carries no designer answer; its message is the whole diagnosis.
				Exception cause = (exception as AggregateException)?.InnerException ?? exception;
				return new DesignerAnswer(what, method, null, $"{cause.GetType().Name}: {cause.Message}", null, false);
			}
		}

		private static JsonObject? TryParse(string text) {
			try {
				return JsonNode.Parse(text) as JsonObject;
			} catch (JsonException) {
				return null;
			}
		}
	}

	#endregion

	#region Records

	/// <summary>One fixture Sub-agent: a fixed UId and code, the designer's Where to use and status, its parameters.</summary>
	private sealed record SubAgentFixture(string UId, string Code, string Caption, string Mode, string Status,
		SubAgentParameter[] Inputs, SubAgentParameter[] Outputs);

	/// <summary>One parameter of a fixture Sub-agent, with a fixed UId.</summary>
	private sealed record SubAgentParameter(string UId, string Name, string DataValueTypeUId);

	/// <summary>One designer call: what it was for, the method, the HTTP status, the raw body and its parsed form.</summary>
	private sealed record DesignerAnswer(string What, string Method, int? StatusCode, string Text, JsonObject? Body,
			bool Succeeded) {

		/// <summary>The call and the designer's whole answer, for an assertion message.</summary>
		internal string Describe() {
			string reported = Body?["errorInfo"] is JsonNode errorInfo ? $" errorInfo: {errorInfo.ToJsonString()};" : "";
			string body = Text.Length > 4000 ? Text[..4000] + " ..." : Text;
			return $"{What} through {DesignerService}/{Method} answered HTTP {StatusCode?.ToString() ?? "(none)"}"
				+ $"{(Succeeded ? " with success" : " without success")};{reported} body: {body}";
		}
	}

	#endregion

}
