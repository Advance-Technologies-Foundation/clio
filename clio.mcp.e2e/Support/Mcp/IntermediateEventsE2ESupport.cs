using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Results;
using Clio.Package;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerE2ESupport;
using static Clio.Mcp.E2E.Support.Mcp.ProcessDesignerStoredReads;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>
/// Shared arrange and read steps of the intermediate event e2e cases (<c>timerWait</c>, <c>signalWait</c>,
/// <c>signalThrow</c>, <c>messageWait</c>, <c>messageThrow</c>) in <c>IntermediateEventsToolE2ETests</c>.
/// </summary>
/// <remarks>
/// <para>Every process a case builds is recorded BEFORE the call and removed in <c>finally</c>, newest first. The cases
/// run strictly in sequence: schema writes in a parallel burst take a .NET Framework stand's app pool down.</para>
/// <para>A signal name a case throws is unique to the run (<see cref="NewSignalName"/>): a thrown signal reaches every
/// process on the stand that waits for or starts on that name, so a fixed name could start someone else's
/// process.</para>
/// </remarks>
internal static class IntermediateEventsE2ESupport {

	/// <summary>
	/// The CrtProcessBuilder the cases run against: the create and modify floor this clio enforces. 1.6.6.274 built the
	/// five intermediate events, 1.6.6.275 added the in-place caption rename and the eventSubProcess read-back, and
	/// 1.6.6.276 refuses a duplicate message name, reports a dropped record-wait filter and gives each flow inside
	/// an event sub-process its kind, condition and label, 1.6.6.277 narrows that refusal to the elements the
	/// generator turns into a case and adds each inner flow's branchesOnActivityResult, and 1.6.6.278 reads a timer with
	/// no wait of its own back as an empty timerWait block that replays, and 1.6.6.279 refuses a signal throw or a wait
	/// removed under parked runs until the request carries the user's yes, and 1.6.6.280 also refuses a wait removal
	/// whose running instances cannot be counted and asks both questions in one refusal, 1.6.6.281 rewords those refusals, 1.6.6.282 narrows the unknown-type near matches, 1.6.6.283 makes the confirmation gates required and asks about several throws at once, 1.6.6.284 says when the runs could not be counted, 1.6.6.287 counts the processes a throw starts, reminds the agent to cancel stranded runs and warns about a throw inside its own inner join, 1.6.6.288 refuses a custom signal name as a custom-signal start only in a signal start that names no record, 1.6.6.289 gives that start count as a lower bound when a run check failed, 1.6.6.290 also when a name has more versions than it checks or a missing version could not be confirmed, and 1.6.6.296 builds the message start. Below it every case is Ignored, because clio
	/// refuses create and modify there.
	/// </summary>
	internal const string MinimumPackageVersion = "1.6.6.296";

	/// <summary>What the skip message calls these tests.</summary>
	internal const string Subject = "Intermediate events";

	/// <summary>The build tokens describe reports for the five kinds (lower case).</summary>
	internal const string TimerWaitBuildType = "timerwait";

	/// <inheritdoc cref="TimerWaitBuildType"/>
	internal const string SignalWaitBuildType = "signalwait";

	/// <inheritdoc cref="TimerWaitBuildType"/>
	internal const string SignalThrowBuildType = "signalthrow";

	/// <inheritdoc cref="TimerWaitBuildType"/>
	internal const string MessageWaitBuildType = "messagewait";

	/// <inheritdoc cref="TimerWaitBuildType"/>
	internal const string MessageThrowBuildType = "messagethrow";

	/// <summary>A Lookup process parameter on Contact named ContactId, for a record wait's <c>recordId</c>.</summary>
	internal const string ContactParameterJson =
		"""[ { "name": "ContactId", "type": "Lookup", "referenceSchema": "Contact", "direction": "In" } ]""";

	/// <summary>Opens a session, or ignores the test when the stand is missing, unreachable or behind the cut.</summary>
	internal static Task<ProcessDesignerArrangeContext> StartAsync() =>
		ProcessDesignerE2EArrange.StartAsync(Subject, MinimumPackageVersion, TimeSpan.FromMinutes(8));

	/// <summary>
	/// The <c>side-effect</c> of the result's <c>diagnostic</c> and the <c>status</c> of its <c>site-response</c>,
	/// read from the structured content or, failing that, from the first text block that parses as a JSON object;
	/// <see langword="null"/> for a member the result does not carry.
	/// </summary>
	internal static (string? SideEffect, int? SiteStatus, string? RetryAdvice) SiteRefusal(CallToolResult result) {
		JsonNode? root = result.StructuredContent is null
			? null
			: JsonNode.Parse(JsonSerializer.Serialize(result.StructuredContent));
		if (root?["diagnostic"] is null) {
			root = result.Content.OfType<TextContentBlock>()
				.Select(block => TryParseObject(block.Text))
				.FirstOrDefault(node => node?["diagnostic"] is not null) ?? root;
		}
		string? sideEffect = root?["diagnostic"]?["side-effect"]?.GetValue<string>();
		int? status = root?["site-response"]?["status"]?.GetValue<int>();
		string? retryAdvice = root?["diagnostic"]?["retry-advice"]?.GetValue<string>();
		return (sideEffect, status, retryAdvice);
	}

	private static JsonNode? TryParseObject(string? text) {
		if (string.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith('{')) {
			return null;
		}
		try {
			return JsonNode.Parse(text);
		} catch (JsonException) {
			return null;
		}
	}

	/// <summary>A process code unique to this run, in the <c>UsrClioBpIev&lt;Case&gt;E2e</c> family.</summary>
	internal static string NewProcessName(string caseName) => $"UsrClioBpIev{caseName}E2e{Guid.NewGuid():N}";

	/// <summary>A signal or message name unique to this run, so a throw reaches no process but this run's.</summary>
	internal static string NewSignalName(string caseName) => $"UsrIev{caseName}{Guid.NewGuid():N}";

	/// <summary>An element of the given type carrying the block named after it.</summary>
	internal static string EventElementJson(string name, string type, string blockJson) =>
		$$"""{ "name": "{{name}}", "type": "{{type}}", "caption": "{{name}}", "{{type}}": {{blockJson}} }""";

	/// <summary>
	/// A linear process <c>Start1 -&gt; elements... -&gt; End1</c> with the given parameters; each entry pairs an
	/// element's name with its JSON, in flow order.
	/// </summary>
	internal static string LinearDescriptor(string processName, string parametersJson,
			IReadOnlyList<(string Name, string Json)> elements) {
		List<string> chain = ["Start1", .. elements.Select(element => element.Name), "End1"];
		string flows = string.Join(", ", chain.Zip(chain.Skip(1),
			(source, target) => $$"""{ "source": "{{source}}", "target": "{{target}}" }"""));
		string elementJson = string.Join(", ", new[] { """{ "name": "Start1", "type": "startEvent" }""" }
			.Concat(elements.Select(element => element.Json))
			.Append("""{ "name": "End1", "type": "endEvent" }"""));
		return $$"""
			{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "{{ProcessPackageName}}",
			  "parameters": {{parametersJson}}, "elements": [ {{elementJson}} ], "flows": [ {{flows}} ] }
			""";
	}

	/// <summary>
	/// A process that splits into two parallel branches - one through <paramref name="throwJson"/>, one through
	/// <paramref name="waitJson"/> - and joins them before the end: the shape of a hand-over between branches. The two
	/// elements must be named <c>Throw1</c> and <c>Wait1</c>: the flows name them. The wait's branch is declared first, so
	/// that if the platform starts parallel branches in flow order the wait is parked before the throw runs (not yet
	/// confirmed on a stand; the run case would stay "running" if a throw passed before its wait was reached).
	/// </summary>
	internal static string ParallelPairDescriptor(string processName, string throwJson, string waitJson) =>
		$$"""
		{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "{{ProcessPackageName}}",
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Split1", "type": "parallelGateway" },
		    {{throwJson}},
		    {{waitJson}},
		    { "name": "Join1", "type": "parallelGateway" },
		    { "name": "End1", "type": "endEvent" } ],
		  "flows": [
		    { "source": "Start1", "target": "Split1" },
		    { "source": "Split1", "target": "Wait1" },
		    { "source": "Split1", "target": "Throw1" },
		    { "source": "Throw1", "target": "Join1" },
		    { "source": "Wait1", "target": "Join1" },
		    { "source": "Join1", "target": "End1" } ] }
		""";

	/// <summary>The caption of the step <see cref="MessageHandOverDescriptor"/> puts after the wait.</summary>
	internal const string FollowUpCaption = "Follow up with the lead";

	/// <summary>
	/// A process that splits into two parallel branches: one throws a message (<c>Throw1</c>), the other waits for it
	/// (<c>Wait1</c>) and then runs a visible step (<c>FollowUp1</c>, a formula that sets the <c>FollowedUp</c>
	/// parameter). With <paramref name="joined"/> false the throw's branch ends in its own end event, which the builder
	/// compiles to a terminate and which ends the whole run; with it true both branches meet in a parallel join
	/// before the one end. The wait's branch is declared first, as in <see cref="ParallelPairDescriptor"/>.
	/// </summary>
	internal static string MessageHandOverDescriptor(string processName, string messageName, bool joined) {
		string throwJson = EventElementJson("Throw1", "messageThrow", $$"""{ "name": "{{messageName}}" }""");
		string waitJson = EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{messageName}}" }""");
		string tail = joined
			? """
			    { "name": "Join1", "type": "parallelGateway" },
			    { "name": "End1", "type": "endEvent" } ],
			  "flows": [
			    { "source": "Start1", "target": "Split1" },
			    { "source": "Split1", "target": "Wait1" },
			    { "source": "Split1", "target": "Throw1" },
			    { "source": "Wait1", "target": "FollowUp1" },
			    { "source": "FollowUp1", "target": "Join1" },
			    { "source": "Throw1", "target": "Join1" },
			    { "source": "Join1", "target": "End1" } ] }
			"""
			: """
			    { "name": "End1", "type": "endEvent" },
			    { "name": "End2", "type": "endEvent" } ],
			  "flows": [
			    { "source": "Start1", "target": "Split1" },
			    { "source": "Split1", "target": "Wait1" },
			    { "source": "Split1", "target": "Throw1" },
			    { "source": "Wait1", "target": "FollowUp1" },
			    { "source": "FollowUp1", "target": "End2" },
			    { "source": "Throw1", "target": "End1" } ] }
			""";
		return $$"""
			{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "{{ProcessPackageName}}",
			  "parameters": [ { "name": "FollowedUp", "type": "Integer", "direction": "Variable", "value": "0" } ],
			  "elements": [
			    { "name": "Start1", "type": "startEvent" },
			    { "name": "Split1", "type": "parallelGateway" },
			    {{throwJson}},
			    {{waitJson}},
			    { "name": "FollowUp1", "type": "formulaTask", "caption": "{{FollowUpCaption}}",
			      "formula": { "body": "1", "resultProcessParameter": "FollowedUp" } },
			""" + tail;
	}

	/// <summary>
	/// The message hand-over with the throw inside its own inner parallel split and join: the outer split starts the
	/// waiting branch (<c>Wait1</c>, then <c>FollowUp1</c>, then its own end <c>End2</c>) and an inner split
	/// (<c>Split2</c>) whose two branches - <c>Throw1</c> and a formula step <c>Inner1</c> - meet in <c>Join2</c>, which
	/// leads to the end <c>End1</c>. The builder compiles both ends to terminates. <c>Join2</c> is a parallel join, but
	/// the waiting branch never reaches it, so it does not hold the run for that branch: the terminate after it CAN end
	/// the whole run before the waiting branch's step.
	/// </summary>
	/// <remarks>
	/// Whether it does is not stable: on sae-16456824 (1.6.6.287) the released <c>Wait1</c> branch ran
	/// <c>FollowUp1</c> with either order of <c>Split2</c>'s flows, so the case asserts only the build warning and the
	/// completed run. <c>Split2</c>'s flow to <c>Inner1</c> is kept first.
	/// </remarks>
	internal static string NestedSplitHandOverDescriptor(string processName, string messageName) {
		string throwJson = EventElementJson("Throw1", "messageThrow", $$"""{ "name": "{{messageName}}" }""");
		string waitJson = EventElementJson("Wait1", "messageWait", $$"""{ "name": "{{messageName}}" }""");
		return $$"""
			{ "name": "{{processName}}", "caption": "Clio BP Intermediate Events E2E", "packageName": "{{ProcessPackageName}}",
			  "parameters": [
			    { "name": "FollowedUp", "type": "Integer", "direction": "Variable", "value": "0" },
			    { "name": "InnerDone", "type": "Integer", "direction": "Variable", "value": "0" } ],
			  "elements": [
			    { "name": "Start1", "type": "startEvent" },
			    { "name": "Split1", "type": "parallelGateway" },
			    { "name": "Split2", "type": "parallelGateway" },
			    {{throwJson}},
			    { "name": "Inner1", "type": "formulaTask", "caption": "Inner step",
			      "formula": { "body": "1", "resultProcessParameter": "InnerDone" } },
			    { "name": "Join2", "type": "parallelGateway" },
			    {{waitJson}},
			    { "name": "FollowUp1", "type": "formulaTask", "caption": "{{FollowUpCaption}}",
			      "formula": { "body": "1", "resultProcessParameter": "FollowedUp" } },
			    { "name": "End1", "type": "endEvent" },
			    { "name": "End2", "type": "endEvent" } ],
			  "flows": [
			    { "source": "Start1", "target": "Split1" },
			    { "source": "Split1", "target": "Wait1" },
			    { "source": "Split1", "target": "Split2" },
			    { "source": "Wait1", "target": "FollowUp1" },
			    { "source": "FollowUp1", "target": "End2" },
			    { "source": "Split2", "target": "Inner1" },
			    { "source": "Split2", "target": "Throw1" },
			    { "source": "Throw1", "target": "Join2" },
			    { "source": "Inner1", "target": "Join2" },
			    { "source": "Join2", "target": "End1" } ] }
			""";
	}

	/// <summary>
	/// Builds a process, recording its name for cleanup BEFORE the call: a build the server saved but whose answer never
	/// arrived must still be removed. Ignores the test when clio refused the call because the stand's CrtProcessBuilder
	/// is behind.
	/// </summary>
	/// <param name="confirmSignalThrow">Sends <c>confirm-signal-throw: true</c>, as an agent does after the user's
	/// yes; omitted otherwise, as an agent that was not told to send it does.</param>
	internal static async Task<CallToolResult> CreateAsync(ProcessDesignerArrangeContext context, List<string> created,
			string processName, string descriptor, bool confirmSignalThrow = false) {
		if (!created.Contains(processName)) {
			created.Add(processName);
		}
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["descriptor"] = descriptor
		};
		if (confirmSignalThrow) {
			args["confirm-signal-throw"] = true;
		}
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context,
			CreateBusinessProcessTool.CreateBusinessProcessToolName, args);
		IgnoreWhenProcessBuilderIsBehind(ToolText(result), MinimumPackageVersion);
		return result;
	}

	/// <summary>Builds a process for an ARRANGE step and fails the test on the spot unless it was created.</summary>
	internal static async Task ArrangeProcessAsync(ProcessDesignerArrangeContext context, List<string> created,
			string processName, string descriptor, string what, bool confirmSignalThrow = false) {
		CallToolResult result = await CreateAsync(context, created, processName, descriptor, confirmSignalThrow);
		ShouldHaveBuilt(result, $"{what} is an arrange step, so every assertion below is about the wrong failure if "
			+ "it was not built");
	}

	/// <summary>Applies a modify-business-process operations array to a process.</summary>
	/// <param name="confirmSignalThrow">Sends <c>confirm-signal-throw: true</c>; omitted otherwise.</param>
	/// <param name="confirmRunningInstances">Sends <c>confirm-running-instances: true</c>; omitted otherwise.</param>
	internal static async Task<CallToolResult> ModifyAsync(ProcessDesignerArrangeContext context, string processName,
			string operations, bool confirmSignalThrow = false, bool confirmRunningInstances = false) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["operations"] = operations
		};
		if (confirmSignalThrow) {
			args["confirm-signal-throw"] = true;
		}
		if (confirmRunningInstances) {
			args["confirm-running-instances"] = true;
		}
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context,
			ModifyBusinessProcessTool.ModifyBusinessProcessToolName, args);
		IgnoreWhenProcessBuilderIsBehind(ToolText(result), MinimumPackageVersion);
		return result;
	}

	/// <summary>Reads a process back in full and returns its graph.</summary>
	internal static async Task<JsonObject> DescribeGraphAsync(ProcessDesignerArrangeContext context,
			string processName) =>
		DescribedProcessGraph.Read(await ProcessDesignerE2EArrange.DescribeAsync(context, processName));

	/// <summary>The one element of a described graph with the given name.</summary>
	internal static JsonObject Element(JsonObject graph, string name) =>
		(graph["elements"] as JsonArray ?? []).OfType<JsonObject>()
			.Should().ContainSingle(element => Text(element, "name") == name,
				because: $"the process carries one element named {name}").Which;

	/// <summary>The (source, target) pairs of a described graph's flows.</summary>
	internal static IReadOnlyList<(string? Source, string? Target)> Flows(JsonObject graph) =>
		[.. (graph["flows"] as JsonArray ?? []).OfType<JsonObject>()
			.Select(flow => (Text(flow, "source"), Text(flow, "target")))];

	/// <summary>The described block <paramref name="key"/> of an element; absent fails the test.</summary>
	internal static JsonObject Block(JsonObject element, string key) {
		element[key].Should().BeOfType<JsonObject>(
			because: $"'{key}' must be reported as an object; what was read: {{0}}", element.ToJsonString());
		return element[key]!.AsObject();
	}

	/// <summary>Removes every process a test built, newest first; a failed delete is reported, not thrown.</summary>
	internal static async Task DeleteProcessesAsync(ProcessDesignerArrangeContext context, List<string> created) {
		for (int index = created.Count - 1; index >= 0; index--) {
			await DeleteProcessAsync(context.EnvironmentName, created[index]);
		}
	}

	/// <summary>
	/// The SysProcessStatus value of a finished run or element: the lookup's code, not its caption, which is translated on
	/// a stand whose user culture is not English.
	/// </summary>
	internal const string CompletedStatusValue = "2";

	/// <summary>The SysProcessStatus value of a cancelled run; see <see cref="CompletedStatusValue"/>.</summary>
	internal const string CancelledStatusValue = "4";

	/// <summary>
	/// The package the process fixtures are built in: <c>McpE2E:Sandbox:PackageName</c>, or <c>Custom</c> when it is not
	/// set. Set it on a stand whose <c>Custom</c> package does not accept edits.
	/// </summary>
	internal static string ProcessPackageName =>
		TestConfiguration.Load().Sandbox.PackageName is { } name && !string.IsNullOrWhiteSpace(name) ? name : "Custom";

	/// <summary>Ignores a run-time case unless <c>McpE2E:AllowDestructiveMcpTests</c> is set.</summary>
	internal static void IgnoreUnlessDestructiveTestsAreAllowed(string what) {
		if (!TestConfiguration.Load().AllowDestructiveMcpTests) {
			Assert.Ignore($"Set McpE2E:AllowDestructiveMcpTests=true to run {what}.");
		}
	}

	/// <summary>Runs the process through clio-run; <paramref name="wait"/> false answers right after the launch.</summary>
	internal static async Task<RunProcessEnvelope> RunAsync(ProcessDesignerArrangeContext context, string processName,
			int waitTimeout, bool wait = true) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = context.EnvironmentName,
			["process-name"] = processName,
			["wait"] = wait,
			["wait-timeout"] = waitTimeout
		};
		CallToolResult result = await context.Session.CallToolAsync(ClioRunTool.ToolName,
			new Dictionary<string, object?> { ["command"] = RunProcessTool.ToolName, ["args"] = args },
			context.CancellationTokenSource.Token);
		return EntitySchemaStructuredResultParser.Extract<RunProcessEnvelope>(result);
	}

	/// <summary>
	/// Remembers a run the test leaves parked, so the test cancels it rather than leave it waiting forever; the run must
	/// name its process id.
	/// </summary>
	internal static void AddParkedRun(List<string> parked, RunProcessEnvelope run) {
		run.ProcessId.Should().NotBeNullOrEmpty(
			because: $"the run must name its process id, or the test could neither read its log nor cancel it "
				+ $"(status {run.Status}, error {run.Error})");
		parked.Add(run.ProcessId!);
	}

	/// <summary>
	/// Cancels the parked run <paramref name="processId"/> through ProcessEngineService CancelExecution and returns its
	/// SysProcessLog status once it is cancelled, the last status read after a minute, or why the cancel request
	/// failed. The run leaves <paramref name="parked"/> only once the request was accepted, so a failed request leaves
	/// it for <see cref="CancelLeftoverRunsAsync"/>. Deleting the process is not relied on to cancel its runs.
	/// </summary>
	internal static async Task<string> CancelParkedRunAsync(ProcessDesignerArrangeContext context, List<string> parked,
			string processId) {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		ClioCliCommandResult cancel = await ClioCliCommandRunner.RunAsync(settings,
			["call-service", "--service-path", "ServiceModel/ProcessEngineService.svc/CancelExecution", "-m", "POST",
				"-b", $$"""{ "processDataIds": "{{processId}}" }""", "-e", context.EnvironmentName],
			cancellationToken: context.CancellationTokenSource.Token);
		if (cancel.ExitCode != 0) {
			return $"cancel failed: {cancel.StandardOutput} {cancel.StandardError}";
		}
		parked.Remove(processId);
		return await WaitForStatusAsync(context, processId, CancelledStatusValue, TimeSpan.FromMinutes(1));
	}

	/// <summary>
	/// The finally block's cleanup: cancels, without asserting, every run still in <paramref name="parked"/> - one a
	/// failed assertion left before the test's own cancel - and reports any that did not turn cancelled, so a run left
	/// waiting on the stand is never silent.
	/// </summary>
	internal static async Task CancelLeftoverRunsAsync(ProcessDesignerArrangeContext context, List<string> parked) {
		foreach (string id in parked.ToList()) {
			try {
				string status = await CancelParkedRunAsync(context, parked, id);
				if (status != CancelledStatusValue) {
					await TestContext.Error.WriteLineAsync($"The parked run {id} was not cancelled: {status}");
				}
			} catch (Exception exception) {
				await TestContext.Error.WriteLineAsync($"Could not cancel the parked run {id}: {exception.Message}");
			}
		}
	}

	/// <summary>
	/// The <c>SysProcessElementLog</c> status codes of one schema element in one process instance, one per time it ran;
	/// empty when it never ran (or the element is not logged, which the caller rules out with a positive control).
	/// </summary>
	internal static async Task<IReadOnlyList<string>> ElementLogStatusesAsync(ProcessDesignerArrangeContext context,
			string processId, string elementUId) {
		JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysProcessElementLog",
			[new SelectQueryHelper.SelectQueryColumnDefinition("Status.Value", "StatusValue")],
			[
				new SelectQueryHelper.SelectQueryFilterDefinition("SysProcess", processId, SelectQueryHelper.GuidDataValueType),
				new SelectQueryHelper.SelectQueryFilterDefinition("SchemaElementUId", elementUId,
					SelectQueryHelper.GuidDataValueType)
			],
			rowCount: 50), "the run's element log rows");
		return [.. rows.EnumerateArray().Select(row => TextOf(row, "StatusValue"))];
	}

	/// <summary>
	/// Reads a process instance's <c>SysProcessLog</c> status code until it is <paramref name="expected"/> or
	/// <paramref name="timeout"/> passes, and returns the last status read.
	/// </summary>
	internal static async Task<string> WaitForStatusAsync(ProcessDesignerArrangeContext context, string processId,
			string expected, TimeSpan timeout) {
		Stopwatch elapsed = Stopwatch.StartNew();
		string status = string.Empty;
		while (true) {
			JsonElement rows = await SelectInlineAsync(context, SelectQueryHelper.BuildSelectQuery("SysProcessLog",
				[new SelectQueryHelper.SelectQueryColumnDefinition("Status.Value", "StatusValue")],
				[new SelectQueryHelper.SelectQueryFilterDefinition("Id", processId, SelectQueryHelper.GuidDataValueType)],
				rowCount: 1), "the waiting instance's SysProcessLog row");
			status = rows.GetArrayLength() == 0 ? string.Empty : TextOf(rows[0], "StatusValue");
			if (status == expected || elapsed.Elapsed >= timeout) {
				return status;
			}
			await Task.Delay(TimeSpan.FromSeconds(3), context.CancellationTokenSource.Token);
		}
	}

}
