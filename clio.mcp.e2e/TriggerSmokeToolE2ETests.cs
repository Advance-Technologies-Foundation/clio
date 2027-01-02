using System.Text.Json;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// ENG-103024: trigger-smoke creates a record, reports the signal-started run and what it created, and cleans up -
/// against the configured sandbox stand.
/// </summary>
/// <remarks>
/// The stand tests build their processes with <c>create-business-process</c>, so they need CrtProcessBuilder
/// and carry <see cref="McpE2ECategories.ProcessDesigner"/>: they run on the process-designer lane, the one stand that
/// installs it.
/// </remarks>
[TestFixture]
[AllureNUnit]
[AllureFeature(TriggerSmokeTool.ToolName)]
[NonParallelizable]
public sealed class TriggerSmokeToolE2ETests : McpContractFixtureBase {

	private const string ToolName = TriggerSmokeTool.ToolName;

	// A process this fixture builds once per stand: on Contact added with a Name starting 'clio-smoke', add one
	// Activity. The filter keeps it from firing on any other contact of the shared sandbox.
	private const string SignalProcessCode = "UsrClioSmokeSignal";
	private const string ActivityTitle = "clio smoke activity";

	[Test]
	[Category("McpE2E.NoEnvironment")]
	[Description("trigger-smoke is discoverable through the get-tool-contract index and advertised as destructive.")]
	[AllureTag(ToolName)]
	[AllureName("trigger-smoke is discoverable and destructive")]
	public async Task TriggerSmoke_Should_Be_Discoverable_And_Destructive() {
		// Arrange
		await using ArrangeContext arrange = Arrange(TimeSpan.FromMinutes(5));

		// Act
		IReadOnlyList<ToolContractIndexEntry> index =
			await arrange.Session.GetToolContractIndexAsync(arrange.CancellationTokenSource.Token);
		ToolContractIndexEntry? entry = index.FirstOrDefault(item => item.Name == ToolName);

		// Assert
		entry.Should().NotBeNull(because: "a long-tail tool must be in the index to be found at all");
		entry!.Destructive.Should().BeTrue(because: "it creates and deletes records");
	}

	[Test]
	[Category("McpE2E.Sandbox")]
	[Category(McpE2ECategories.ProcessDesigner)]
	[Description("A Contact whose name the signal process matches starts one run; the answer names it as completed, lists the Activity it added, and cleanup deletes the Activity and the Contact.")]
	[AllureTag(ToolName)]
	[AllureName("trigger-smoke reports the signal-started run and cleans up")]
	public async Task TriggerSmoke_Should_Report_The_Signal_Run_And_Clean_Up() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run trigger-smoke against the sandbox stand.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"trigger-smoke MCP E2E requires the configured sandbox environment to be set and reachable.");
		await using ArrangeContext arrange = Arrange(TimeSpan.FromMinutes(5));
		await EnsureSignalProcessAsync(arrange, environmentName);

		// Act
		JsonElement response = await RunAsync(arrange, environmentName, $"clio-smoke-{Guid.NewGuid():N}",
			process: SignalProcessCode);
		// The activity is removed by the test whatever an assertion below says, so the shared stand is left clean.
		string? activityId = FindActivityId(response);
		try {
			// Assert
			response.GetProperty("success").GetBoolean().Should().BeTrue(because: response.ToString());
			JsonElement run = response.GetProperty("processes").EnumerateArray()
				.Should().ContainSingle(because: "only the run of the named process counts; any other run of the window "
					+ "goes to unrelated").Which;
			run.GetProperty("status").GetString().Should().Be("completed",
				because: "the signal process adds one activity and ends");
			response.GetProperty("created").EnumerateArray()
				.Should().Contain(item => item.GetProperty("title").GetString() == ActivityTitle,
					because: "the activity the signal run added must be reported");
			response.GetProperty("cleanup").GetProperty("failed").GetArrayLength().Should().Be(0,
				because: "the trigger contact is the caller's and deletable");
			response.GetProperty("cleanup").GetProperty("deleted").EnumerateArray()
				.Should().Contain(item => item.GetProperty("entity").GetString() == "Contact",
					because: "the trigger itself is cleaned up too");
			// This process's activity has no lookup to the contact, so nothing ties it to the trigger: time alone never
			// licenses a delete, and cleanup leaves it in cleanup.skipped (the tool description says so).
			response.GetProperty("cleanup").GetProperty("skipped").EnumerateArray()
				.Should().Contain(item => item.GetProperty("title").GetString() == ActivityTitle,
					because: "a record not tied to the trigger is reported in cleanup.skipped, not deleted");
		}
		finally {
			if (activityId is not null) {
				await DeleteAsync(arrange, environmentName, activityId);
			}
		}
	}

	// The activity the run added, from cleanup.skipped or, failing that, from created.
	private static string? FindActivityId(JsonElement response) {
		foreach (JsonElement list in new[] {
				response.TryGetProperty("cleanup", out JsonElement cleanup) && cleanup.TryGetProperty("skipped", out JsonElement skipped)
					? skipped : default,
				response.TryGetProperty("created", out JsonElement created) ? created : default
			}) {
			if (list.ValueKind != JsonValueKind.Array) {
				continue;
			}
			foreach (JsonElement item in list.EnumerateArray()) {
				if (item.GetProperty("title").GetString() == ActivityTitle) {
					return item.GetProperty("id").GetString();
				}
			}
		}
		return null;
	}

	private static async Task DeleteAsync(ArrangeContext arrange, string environmentName, string activityId) =>
		await arrange.Session.CallToolAsync(ODataDeleteTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName, ["entity"] = "Activity", ["id"] = activityId, ["confirm"] = true
				}
			},
			arrange.CancellationTokenSource.Token);

	[Test]
	[Category("McpE2E.Sandbox")]
	[Category(McpE2ECategories.ProcessDesigner)]
	[Description("A record the signal filter does not match starts no run of the named process: the check fails with an error that says so, processes is empty, and the trigger is still cleaned up.")]
	[AllureTag(ToolName)]
	[AllureName("trigger-smoke explains a record that starts nothing")]
	public async Task TriggerSmoke_Should_Explain_A_Record_That_Starts_Nothing() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run trigger-smoke against the sandbox stand.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"trigger-smoke MCP E2E requires the configured sandbox environment to be set and reachable.");
		await using ArrangeContext arrange = Arrange(TimeSpan.FromMinutes(5));
		// The process must exist, or a quiet answer would prove nothing.
		await EnsureSignalProcessAsync(arrange, environmentName);

		// Act
		JsonElement response = await RunAsync(arrange, environmentName, $"clio-e2e-quiet-{Guid.NewGuid():N}", timeout: 4,
			process: SignalProcessCode);

		// Assert
		response.GetProperty("success").GetBoolean().Should().BeFalse(because: "the process under test never ran");
		response.GetProperty("error").GetString().Should().Contain("No run of this call started",
			because: "an empty result is explained, not reported as a pass");
		response.TryGetProperty("processes", out JsonElement processes).Should().BeTrue(because: "processes is always answered");
		processes.GetArrayLength().Should().Be(0,
			because: "the signal filter does not match this name, and runs of other processes go to unrelated");
		response.GetProperty("cleanup").GetProperty("deleted").EnumerateArray()
			.Should().Contain(item => item.GetProperty("entity").GetString() == "Contact",
				because: "the trigger is cleaned up even when nothing ran");
	}

	[Test]
	[Category("McpE2E.Sandbox")]
	[Category(McpE2ECategories.ProcessDesigner)]
	[Description("Once a newer version of a signal process is active, `process` = the family root's code still binds the run: the signal starts the active version, whose own code is the root's plus a package suffix and a number, and that run is counted, not reported as unrelated (APD-21214).")]
	[AllureTag(ToolName)]
	[AllureName("trigger-smoke attributes a run of the active newer version to the family root's code")]
	public async Task TriggerSmoke_Should_Attribute_The_Active_Version_Run_To_The_Family_Root() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run trigger-smoke against the sandbox stand.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"trigger-smoke MCP E2E requires the configured sandbox environment to be set and reachable.");
		await using ArrangeContext arrange = Arrange(TimeSpan.FromMinutes(5));
		string suffix = Guid.NewGuid().ToString("N")[..12];
		string rootCode = $"UsrClioSmokeFamily{suffix}";
		string namePrefix = $"clio-family-{suffix}";
		// Deleted in finally, newest first: the version before its root.
		List<string> builtProcesses = [];
		string? activityId = null;
		try {
			await EnsureSignalProcessAsync(arrange, environmentName, rootCode, namePrefix);
			builtProcesses.Add(rootCode);
			CallToolResult saved = await ClioRunAsync(arrange, "modify-business-process-as-new-version",
				new Dictionary<string, object?> {
					["environment-name"] = environmentName, ["process-name"] = rootCode, ["package-name"] = "Custom",
					["operations"] = "[]"
				});
			// The platform composes the version's name (root + package + number, a prefix maybe prepended): read it back.
			string versionCode = ProcessDesignerE2EArrange.CreatedVersionName(saved);
			builtProcesses.Add(versionCode);
			string activated = TextOf(await ClioRunAsync(arrange, "set-active-business-process-version",
				new Dictionary<string, object?> { ["environment-name"] = environmentName, ["version-name"] = versionCode }));
			activated.Should().Contain("is now the actual one", because: "the arrange needs the new version active: " + activated);

			// Act
			JsonElement response = await RunAsync(arrange, environmentName, $"{namePrefix}-{Guid.NewGuid():N}",
				process: rootCode);
			activityId = FindActivityId(response);

			// Assert
			response.GetProperty("success").GetBoolean().Should().BeTrue(because: response.ToString());
			response.GetProperty("processes").EnumerateArray().Should().ContainSingle(
					because: "the run of the active version belongs to the family the root's code names")
				.Which.GetProperty("code").GetString().Should().Be(versionCode,
					because: "the versions share the caption, so the code is what says the new one ran (APD-21431)");
		}
		finally {
			try {
				if (activityId is not null) {
					await DeleteAsync(arrange, environmentName, activityId);
				}
			}
			finally {
				for (int index = builtProcesses.Count - 1; index >= 0; index--) {
					await ProcessDesignerE2ESupport.DeleteProcessAsync(environmentName, builtProcesses[index]);
				}
			}
		}
	}

	[Test]
	[Category("McpE2E.Sandbox")]
	[Category(McpE2ECategories.ProcessDesigner)]
	[Description("A sub-process of the named signal process fails: its run is listed in processes next to the root's, with its own code and error, and not in unrelated. The server names the root run in SysProcessLog.Root, so only a real stand proves the column clio reads (APD-21431).")]
	[AllureTag(ToolName)]
	[AllureName("trigger-smoke counts a failed sub-process of the named process")]
	public async Task TriggerSmoke_Should_Count_A_Failed_Sub_Process_Of_The_Named_Process() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run trigger-smoke against the sandbox stand.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"trigger-smoke MCP E2E requires the configured sandbox environment to be set and reachable.");
		await using ArrangeContext arrange = Arrange(TimeSpan.FromMinutes(5));
		string suffix = Guid.NewGuid().ToString("N")[..12];
		string calleeCode = $"UsrClioSmokeCallee{suffix}";
		string rootCode = $"UsrClioSmokeCaller{suffix}";
		string namePrefix = $"clio-sub-{suffix}";
		// Deleted in finally, newest first: the caller before the process it calls.
		List<string> builtProcesses = [];
		try {
			await CreateProcessAsync(arrange, environmentName, FailingCalleeDescriptor(calleeCode));
			builtProcesses.Add(calleeCode);
			await CreateProcessAsync(arrange, environmentName, SignalCallerDescriptor(rootCode, calleeCode, namePrefix));
			builtProcesses.Add(rootCode);

			// Act
			JsonElement response = await RunAsync(arrange, environmentName, $"{namePrefix}-{Guid.NewGuid():N}",
				process: rootCode);

			// Assert
			response.GetProperty("success").GetBoolean().Should().BeFalse(because: response.ToString());
			List<JsonElement> runs = [.. response.GetProperty("processes").EnumerateArray()];
			runs.Select(run => run.GetProperty("code").GetString()).Should().BeEquivalentTo([rootCode, calleeCode],
				because: "the sub-process run belongs to the root run of the named process: " + response);
			JsonElement subProcess = runs.Single(run => run.GetProperty("code").GetString() == calleeCode);
			subProcess.GetProperty("status").GetString().Should().Be("error", because: "its only element fails");
			subProcess.GetProperty("error").GetString().Should().Contain("Account",
				because: "the logged reason names the column with the missing record");
			if (response.TryGetProperty("unrelated", out JsonElement unrelated)) {
				unrelated.EnumerateArray().Should().NotContain(run => run.GetProperty("name").GetString() == calleeCode,
					because: "a sub-process of the named process is not an unrelated run");
			}
		}
		finally {
			for (int index = builtProcesses.Count - 1; index >= 0; index--) {
				await ProcessDesignerE2ESupport.DeleteProcessAsync(environmentName, builtProcesses[index]);
			}
		}
	}

	[Test]
	[Category("McpE2E.Sandbox")]
	[Category(McpE2ECategories.ProcessDesigner)]
	[Description("The named signal process calls a sub-process that parks on a Perform task about the trigger: cleanup cancels the ROOT run, which stops the sub-process too, and then deletes the task and the trigger. The platform ignores a cancel of the sub-process's own run, which only a real stand shows (APD-21431).")]
	[AllureTag(ToolName)]
	[AllureName("trigger-smoke cleanup cancels the root of a parked sub-process")]
	public async Task TriggerSmoke_Should_Cancel_The_Root_Of_A_Parked_Sub_Process_And_Clean_Up() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run trigger-smoke against the sandbox stand.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"trigger-smoke MCP E2E requires the configured sandbox environment to be set and reachable.");
		await using ArrangeContext arrange = Arrange(TimeSpan.FromMinutes(5));
		string suffix = Guid.NewGuid().ToString("N")[..12];
		string calleeCode = $"UsrClioSmokeParked{suffix}";
		string rootCode = $"UsrClioSmokeCaller{suffix}";
		string namePrefix = $"clio-park-{suffix}";
		List<string> builtProcesses = [];
		try {
			await CreateProcessAsync(arrange, environmentName, ParkingCalleeDescriptor(calleeCode));
			builtProcesses.Add(calleeCode);
			await CreateProcessAsync(arrange, environmentName, SignalCallerDescriptor(rootCode, calleeCode, namePrefix,
				recordIdParameter: "ContactId"));
			builtProcesses.Add(rootCode);

			// Act
			JsonElement response = await RunAsync(arrange, environmentName, $"{namePrefix}-{Guid.NewGuid():N}",
				process: rootCode);

			// Assert
			List<JsonElement> runs = [.. response.GetProperty("processes").EnumerateArray()];
			runs.Select(run => (Code: run.GetProperty("code").GetString(), Status: run.GetProperty("status").GetString()))
				.Should().BeEquivalentTo([(rootCode, "cancelled"), (calleeCode, "cancelled")],
					because: "cancelling the root run stops its parked sub-process: " + response);
			string? rootRunId = runs.Single(run => run.GetProperty("code").GetString() == rootCode)
				.GetProperty("processId").GetString();
			response.GetProperty("cancelled").EnumerateArray().Select(run => run.GetString()).Should().Equal([rootRunId],
				because: "the root is the only run the platform can cancel");
			JsonElement cleanup = response.GetProperty("cleanup");
			cleanup.GetProperty("deleted").EnumerateArray().Select(record => record.GetProperty("entity").GetString())
				.Should().BeEquivalentTo(["Activity", "Contact"],
					because: "nothing holds the task and the trigger once the root run is cancelled: " + response);
			cleanup.GetProperty("failed").EnumerateArray().Should().BeEmpty(because: response.ToString());
		}
		finally {
			for (int index = builtProcesses.Count - 1; index >= 0; index--) {
				await ProcessDesignerE2ESupport.DeleteProcessAsync(environmentName, builtProcesses[index]);
			}
		}
	}

	[Test]
	[Category("McpE2E.Sandbox")]
	[Category(McpE2ECategories.ProcessDesigner)]
	[Description("A run of the named process that is older than the trigger waits on a timer and calls its sub-process while the check waits. The sub-process is listed in unrelated with the reason and does not make the check successful. Only a real stand proves that the start of a run and CreatedOn of a record can be compared.")]
	[AllureTag(ToolName)]
	[AllureName("trigger-smoke does not count a sub-process of an older run")]
	public async Task TriggerSmoke_Should_Not_Count_A_Sub_Process_Of_An_Older_Run() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run trigger-smoke against the sandbox stand.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			"trigger-smoke MCP E2E requires the configured sandbox environment to be set and reachable.");
		await using ArrangeContext arrange = Arrange(TimeSpan.FromMinutes(5));
		string suffix = Guid.NewGuid().ToString("N")[..12];
		string calleeCode = $"UsrClioSmokeLate{suffix}";
		string rootCode = $"UsrClioSmokeCaller{suffix}";
		string namePrefix = $"clio-late-{suffix}";
		string? olderContactId = null;
		List<string> builtProcesses = [];
		try {
			await CreateProcessAsync(arrange, environmentName, FailingCalleeDescriptor(calleeCode));
			builtProcesses.Add(calleeCode);
			await CreateProcessAsync(arrange, environmentName, SignalCallerDescriptor(rootCode, calleeCode, namePrefix,
				waitSeconds: 25));
			builtProcesses.Add(rootCode);
			// A cleanup would cancel the waiting run.
			JsonElement older = await RunAsync(arrange, environmentName, $"{namePrefix}-{Guid.NewGuid():N}", timeout: 10,
				process: rootCode, cleanup: false);
			olderContactId = older.GetProperty("trigger").GetProperty("id").GetString();
			string? olderRunId = older.GetProperty("processes").EnumerateArray().Should()
				.ContainSingle(because: "the first call starts the run that waits on the timer: " + older).Which
				.GetProperty("processId").GetString();

			// Act: a name the signal's filter does not match, so this trigger starts nothing.
			JsonElement response = await RunAsync(arrange, environmentName, $"clio-none-{Guid.NewGuid():N}",
				timeout: 30, process: rootCode);

			// Assert
			response.GetProperty("success").GetBoolean().Should().BeFalse(because: "this trigger started nothing: " + response);
			response.GetProperty("processes").EnumerateArray().Should().BeEmpty(because: response.ToString());
			response.TryGetProperty("unrelated", out JsonElement unrelated).Should().BeTrue(because: response.ToString());
			unrelated.EnumerateArray().Should()
				.ContainSingle(run => run.GetProperty("name").GetString() == calleeCode,
					because: "the older run called its sub-process while the check waited: " + response)
				.Which.GetProperty("reason").GetString().Should().Contain(olderRunId)
				.And.Contain("before the trigger record was created", because: "the reason names the older run");
		}
		finally {
			if (olderContactId is not null) {
				CallToolResult deleted = await arrange.Session.CallToolAsync(ClioRunDestructiveTool.ToolName,
					new Dictionary<string, object?> {
						["command"] = "odata-delete",
						["args"] = new Dictionary<string, object?> {
							["environment-name"] = environmentName,
							["entity"] = "Contact",
							["id"] = olderContactId,
							["confirm"] = true
						}
					},
					arrange.CancellationTokenSource.Token);
				await TestContext.Out.WriteLineAsync($"Delete of Contact {olderContactId}: "
					+ deleted.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
			}
			for (int index = builtProcesses.Count - 1; index >= 0; index--) {
				await ProcessDesignerE2ESupport.DeleteProcessAsync(environmentName, builtProcesses[index]);
			}
		}
	}

	private static string ParkingCalleeDescriptor(string processCode) =>
		$$"""
		{
		  "name": "{{processCode}}",
		  "caption": "{{processCode}}",
		  "packageName": "Custom",
		  "parameters": [ { "name": "ContactId", "type": "Guid", "direction": "In" } ],
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Task1", "type": "performTask", "caption": "{{ActivityTitle}}" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Task1" },
		    { "source": "Task1", "target": "End1" }
		  ],
		  "mappings": [ { "elementName": "Task1", "elementParameter": "Contact", "processParameter": "ContactId" } ]
		}
		""";

	// Its only element adds an activity for an account that does not exist, which fails at run time on every platform
	// and needs no compile, unlike a script task that throws. The caption is the code, so `unrelated` can be checked.
	private static string FailingCalleeDescriptor(string processCode) =>
		$$"""
		{
		  "name": "{{processCode}}",
		  "caption": "{{processCode}}",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "AddActivity", "type": "addData", "caption": "Add activity",
		      "addData": { "source": "Activity", "values": [
		        { "column": "Title", "value": "{{ActivityTitle}}" },
		        { "column": "Account", "expression": "Guid.NewGuid()" } ] } },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "AddActivity" },
		    { "source": "AddActivity", "target": "End1" }
		  ]
		}
		""";

	// recordIdParameter: the callee's parameter that receives the id of the triggering contact. waitSeconds: how long a
	// timer holds the run before it calls the sub-process.
	private static string SignalCallerDescriptor(string processCode, string calleeCode, string namePrefix,
		string? recordIdParameter = null, int? waitSeconds = null) =>
		$$"""
		{
		  "name": "{{processCode}}",
		  "caption": "{{processCode}}",
		  "packageName": "Custom",
		  "elements": [
		    { "name": "Start1", "type": "signalStart", "caption": "Contact added",
		      "signal": { "entity": "Contact", "on": "added" },
		      "filter": { "logicalOperation": "and", "conditions": [
		        { "column": "Name", "comparison": "startWith", "value": "{{namePrefix}}" } ] } },
		    {{(waitSeconds is null ? string.Empty : $$"""{ "name": "Wait1", "type": "timerWait", "caption": "Wait1", "timerWait": { "value": {{waitSeconds}}, "unit": "seconds" } },""")}}
		    { "name": "SubProcess1", "type": "subProcess", "caption": "Call the process",
		      "subProcess": { "processName": "{{calleeCode}}" } },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    {{(waitSeconds is null ? string.Empty : """{ "source": "Start1", "target": "Wait1" },""")}}
		    { "source": "{{(waitSeconds is null ? "Start1" : "Wait1")}}", "target": "SubProcess1" },
		    { "source": "SubProcess1", "target": "End1" }
		  ],
		  "mappings": [ {{(recordIdParameter is null ? string.Empty : $$"""{ "elementName": "SubProcess1", "elementParameter": "{{recordIdParameter}}", "sourceElement": "Start1", "sourceElementParameter": "RecordId" }""")}} ]
		}
		""";

	private static async Task<CallToolResult> ClioRunAsync(ArrangeContext arrange, string command,
		Dictionary<string, object?> args) =>
		await arrange.Session.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> { ["command"] = command, ["args"] = args },
			arrange.CancellationTokenSource.Token);

	private static string TextOf(CallToolResult result) =>
		string.Join(" ", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

	private static async Task<JsonElement> RunAsync(ArrangeContext arrange, string environmentName, string name,
		int timeout = 15, string? process = null, bool cleanup = true) {
		CallToolResult result = await arrange.Session.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> {
				["command"] = ToolName,
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["entity"] = "Contact",
					["values"] = new Dictionary<string, object?> { ["Name"] = name },
					["watch"] = new[] { "Activity" },
					["timeout"] = timeout,
					["process"] = process,
					["cleanup"] = cleanup
				}
			},
			arrange.CancellationTokenSource.Token);
		string text = result.Content.OfType<TextContentBlock>().First().Text;
		return JsonDocument.Parse(text).RootElement.Clone();
	}

	private static async Task EnsureSignalProcessAsync(ArrangeContext arrange, string environmentName,
		string processCode = SignalProcessCode, string namePrefix = "clio-smoke") {
		string descriptor = JsonSerializer.Serialize(new Dictionary<string, object?> {
			["name"] = processCode,
			["caption"] = "clio smoke signal (ENG-103024)",
			["packageName"] = "Custom",
			["elements"] = new object[] {
				new Dictionary<string, object?> {
					["name"] = "Start1", ["type"] = "signalStart", ["caption"] = "Contact added",
					["signal"] = new Dictionary<string, object?> { ["entity"] = "Contact", ["on"] = "added" },
					["filter"] = new Dictionary<string, object?> {
						["logicalOperation"] = "and",
						["conditions"] = new object[] {
							new Dictionary<string, object?> { ["column"] = "Name", ["comparison"] = "startWith", ["value"] = namePrefix }
						}
					}
				},
				new Dictionary<string, object?> {
					["name"] = "AddActivity", ["type"] = "addData", ["caption"] = "Add activity",
					["addData"] = new Dictionary<string, object?> {
						["source"] = "Activity",
						["values"] = new object[] { new Dictionary<string, object?> { ["column"] = "Title", ["value"] = ActivityTitle } }
					}
				},
				new Dictionary<string, object?> { ["name"] = "End1", ["type"] = "endEvent", ["caption"] = "End" }
			},
			["flows"] = new object[] {
				new Dictionary<string, object?> { ["source"] = "Start1", ["target"] = "AddActivity" },
				new Dictionary<string, object?> { ["source"] = "AddActivity", ["target"] = "End1" }
			}
		});
		await CreateProcessAsync(arrange, environmentName, descriptor);
	}

	private static async Task CreateProcessAsync(ArrangeContext arrange, string environmentName, string descriptor) {
		CallToolResult result = await arrange.Session.CallToolAsync(ClioRunDestructiveTool.ToolName,
			new Dictionary<string, object?> {
				["command"] = "create-business-process",
				["args"] = new Dictionary<string, object?> { ["environment-name"] = environmentName, ["descriptor"] = descriptor }
			},
			arrange.CancellationTokenSource.Token);
		string text = string.Join(" ", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
		if (text.Contains("created (UId:") || text.Contains("already exists", StringComparison.OrdinalIgnoreCase)) {
			return;
		}
		ProcessDesignerE2ESupport.IgnoreUnlessProcessBuilderIsRequired(
			$"The process could not be prepared on '{environmentName}' (CrtProcessBuilder missing or "
			+ $"outdated?): {text}");
	}
}
