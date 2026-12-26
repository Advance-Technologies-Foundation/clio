using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// A custom user task from its C# code to a run, over the real MCP server: created with a body, compiled with
/// <c>compile-creatio package-name</c> and <c>changed-only</c>, repaired after a compile error, used by a process,
/// changed and run again.
/// </summary>
/// <remarks>
/// <para>Developer-local on purpose, for the reason given on <see cref="ScriptTaskCompileLifecycleE2ETests"/>: every
/// compile reloads the runtime for every user of the stand. Run it by hand against an owned stand on core 10.2.261 or
/// later (a package compile of an older core does not see a saved user task), with
/// <c>McpE2E__Sandbox__EnvironmentName</c> and <c>McpE2E__AllowDestructiveMcpTests=true</c>. The artifacts go to
/// <c>McpE2E__Sandbox__PackageName</c>, or to <c>Custom</c> without it.</para>
/// <para>A task whose last compile succeeded stays on the stand with its process under a unique <c>UsrClio*E2e*</c>
/// name, because deleting it owes one more compile. A task whose code does not compile is deleted: it would break the
/// configuration build for everybody. When a compile outcome is unknown everything stays and the test names it.</para>
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[Category("McpE2E.Manual")]
[Category("LocalOnly")]
[Category(McpE2ECategories.ProcessDesigner)]
[Explicit("Compiles a package and reloads the runtime for every user; run it by hand against an owned stand.")]
// [AllureNUnit] is intentionally omitted, for the reason recorded on EntitySchemaToolE2ETests.
[AllureFeature(CreateUserTaskTool.CreateUserTaskToolName)]
[NonParallelizable]
public sealed class CustomUserTaskGoldenE2ETests {

	private const string MinimumPackageVersion = "1.6.6.290";
	private const string ExitCodeZero = "\"exit-code\":0";

	/// <summary>The same in the answer of the restart helper, which holds the tool's JSON as a string inside JSON.</summary>
	private const string EscapedExitCodeZero = "\\u0022exit-code\\u0022:0";
	private const string ValidIban = "DE89 3704 0044 0532 0130 00";
	private const string WrongDigitIban = "DE89 3704 0044 0532 0130 01";

	private static readonly TimeSpan NewCodeTimeout = TimeSpan.FromMinutes(10);

	/// <summary>The built-in Supervisor contact, the same on every environment.</summary>
	private const string SupervisorContactId = "410006e1-ca4e-4502-a9ec-e54d922d2c00";

	[Test]
	[Description("A bank account check written as a user task: a body with a compile error is reported with its file and line, update-schema repairs it, a process gives the right verdict and reason and takes the right branch for a valid, a wrong and an empty number, and after the code is changed and compiled the same process runs the new code.")]
	[AllureTag(CreateUserTaskTool.CreateUserTaskToolName)]
	[AllureName("A custom user task is created, repaired, used by a process and changed")]
	public async Task CustomUserTask_Should_BeRepairedCompiledRunAndChanged() {
		// Arrange
		string package = RequireOwnedStand();
		await using ProcessDesignerArrangeContext context = await ProcessDesignerE2EArrange.StartAsync(
			"custom user task", MinimumPackageVersion, sessionTimeout: TimeSpan.FromMinutes(90));
		string suffix = Guid.NewGuid().ToString("N")[..12];
		string taskName = $"UsrClioCheckIbanE2e{suffix}";
		string processName = $"UsrClioBpCheckIbanE2e{suffix}";
		CompileTracker compiles = new();
		try {
			// Act
			string created = await CallAsync(context, CreateUserTaskTool.CreateUserTaskToolName, new() {
				["code"] = taskName, ["package-name"] = package, ["title"] = "Check IBAN; e2e",
				["parameters"] = new object[] {
					Parameter("Iban", "Text"), Parameter("IsValid", "Boolean"), Parameter("Reason", "Text")
				},
				["body"] = IbanBody(taskName, "The control digits do not match.").Replace("IsValid = rest == 1;",
					"IsValid = remainder == 1;", StringComparison.Ordinal)
			});
			created.Should().Contain(ExitCodeZero, because: "the body has the right shape, and only the build checks C#: {0}", created);
			CompileOutcome broken = await compiles.RunAsync(() => CompileE2ESupport.CompileChangedPackageAndWaitAsync(context, package));
			string repaired = await CallAsync(context, SchemaUpdateTool.ToolName, new() {
				["schema-name"] = taskName, ["body"] = IbanBody(taskName, "The control digits do not match.")
			});
			CompileOutcome compiled = await compiles.RunAsync(() => CompileE2ESupport.CompileChangedPackageAndWaitAsync(context, package));
			compiled.Succeeded.Should().BeTrue(because: "the repaired body is valid C#: {0}", compiled.Text);
			await RestartOnNetCoreHostAsync(context);
			string readBack = await ReadWhenReadyAsync(context, taskName);
			string built = await CallAsync(context, CreateBusinessProcessTool.CreateBusinessProcessToolName, new() {
				["descriptor"] = BuildIbanDescriptor(processName, taskName, package)
			});
			built.Should().Contain("created (UId:", because: "the process is the subject of the runs below: {0}", built);
			compiles.ProcessExists = true;
			string described = await CallAsync(context, DescribeProcessTool.ToolName, new() { ["process-name"] = processName });
			JsonElement valid = await RunIbanAsync(context, processName, ValidIban, values => IsTrue(values, "IsValid"));
			JsonElement wrong = await RunIbanAsync(context, processName, WrongDigitIban);
			JsonElement empty = await RunIbanAsync(context, processName, string.Empty);
			string changed = await CallAsync(context, SchemaUpdateTool.ToolName, new() {
				["schema-name"] = taskName, ["body"] = IbanBody(taskName, "Changed reason.")
			});
			CompileOutcome recompiled = await compiles.RunAsync(() => CompileE2ESupport.CompileChangedPackageAndWaitAsync(context, package));
			await RestartOnNetCoreHostAsync(context);
			JsonElement afterChange = await RunIbanAsync(context, processName, WrongDigitIban,
				values => ValueOf(values, "Reason") == "Changed reason.");

			// Assert
			created.Should().Contain(CommandExecutionResult.CompileRequiredWarningMarker,
				because: "the tool does not compile, so its answer must say that the task cannot run yet");
			created.Should().Contain($"compile-creatio package-name={package} changed-only=true",
				because: "the answer names the next call with its argument");
			broken.Succeeded.Should().BeFalse(because: "the body uses an undeclared variable");
			broken.Text.Should().Contain("CS0103", because: "the agent repairs the code by the compiler's own error: {0}", broken.Text)
				.And.Contain(taskName, because: "the error names the file of the task");
			repaired.Should().Contain("\"success\":true", because: "update-schema stores the code of a user task: {0}", repaired)
				.And.Contain("compile-creatio", because: "a stored body still owes a compile");
			readBack.Should().Contain("rest == 1", because: "get-schema returns the code that is stored");
			built.Should().Contain("nothing is owed",
				because: "the process itself needs no compile, and the note is about the task it uses");
			described.Should().ContainAll([taskName, "Iban"],
				because: "the description names the custom task of the element and its mapped input");
			ValueOf(Values(valid), "IsValid").Should().BeEquivalentTo("true", because: "the number is a published valid example");
			ValueOf(Values(valid), "Reason").Should().BeEmpty(because: "a valid number has no reason");
			ValueOf(Values(valid), "BranchMark").Should().Be("An IBAN has 15 to 34 characters.",
				because: "a condition on an output of the task sends a valid number to the valid branch");
			ValueOf(Values(wrong), "BranchMark").Should().BeNullOrEmpty(because: "a wrong number does not take the valid branch");
			ValueOf(Values(wrong), "IsValid").Should().BeEquivalentTo("false", because: "one digit is wrong");
			ValueOf(Values(wrong), "Reason").Should().Be("The control digits do not match.", because: "the task explains the verdict");
			ValueOf(Values(empty), "IsValid").Should().BeEquivalentTo("false", because: "an empty text is not an account number");
			ValueOf(Values(empty), "Reason").Should().Be("An IBAN has 15 to 34 characters.", because: "the reason is another one than for a wrong digit");
			changed.Should().Contain("\"success\":true", because: "the code of a used task can be changed: {0}", changed);
			recompiled.Succeeded.Should().BeTrue(because: "the changed body is valid C#: {0}", recompiled.Text);
			ValueOf(Values(afterChange), "Reason").Should().Be("Changed reason.",
				because: "the process that was built before the change runs the new code without being saved again");
		} finally {
			await compiles.CleanUpAsync(context, taskName, processName);
		}
	}

	[Test]
	[Description("A user task takes a lookup, a unique identifier, money and a composite list, reads the record through the user connection, and returns a list and a total; every item is mapped one by one, and the values, not only the row count, are checked.")]
	[AllureTag(CreateUserTaskTool.CreateUserTaskToolName)]
	[AllureName("A custom user task takes typed values and a list, and returns a list and a total")]
	public async Task CustomUserTask_Should_TakeTypedValuesAndAList_AndReturnValues() {
		// Arrange
		string package = RequireOwnedStand();
		await using ProcessDesignerArrangeContext context = await ProcessDesignerE2EArrange.StartAsync(
			"custom user task", MinimumPackageVersion, sessionTimeout: TimeSpan.FromMinutes(50));
		string suffix = Guid.NewGuid().ToString("N")[..12];
		string taskName = $"UsrClioTypedTaskE2e{suffix}";
		string processName = $"UsrClioBpTypedTaskE2e{suffix}";
		CompileTracker compiles = new();
		try {
			// Act
			string created = await CallAsync(context, CreateUserTaskTool.CreateUserTaskToolName, new() {
				["code"] = taskName, ["package-name"] = package, ["title"] = "Typed values e2e",
				["parameters"] = new object[] {
					new Dictionary<string, object?> { ["code"] = "Person", ["title"] = "Person", ["type"] = "Lookup", ["lookup"] = "Contact" },
					Parameter("PersonId", "Guid"), Parameter("Limit", "Money"), Parameter("PersonName", "Text"),
					Parameter("Total", "Money"), Parameter("Echo", "Text"), List("Lines"), List("Doubled")
				},
				["body"] = TypedBody(taskName)
			});
			created.Should().Contain(ExitCodeZero, because: "all types are supported: {0}", created);
			CompileOutcome compiled = await compiles.RunAsync(() => CompileE2ESupport.CompileChangedPackageAndWaitAsync(context, package));
			compiled.Succeeded.Should().BeTrue(because: "the body is valid C#: {0}", compiled.Text);
			await RestartOnNetCoreHostAsync(context);
			await ReadWhenReadyAsync(context, taskName);
			string built = await CallAsync(context, CreateBusinessProcessTool.CreateBusinessProcessToolName, new() {
				["descriptor"] = BuildTypedDescriptor(processName, taskName, package)
			});
			built.Should().Contain("created (UId:", because: "the process is the subject of the run below: {0}", built);
			compiles.ProcessExists = true;
			JsonElement run = await RunAsync(context, processName,
				new Dictionary<string, object?> {
					["Person"] = SupervisorContactId, ["PersonId"] = SupervisorContactId, ["Limit"] = 12.5
				}, ["PersonName", "Total", "Echo", "EchoOfDoubled"],
				values => ValueOf(values, "PersonName").Length > 0);

			// Assert
			JsonElement values = Values(run);
			ValueOf(values, "PersonName").Should().Be("Supervisor",
				because: "the task reads the name of the mapped contact through the user connection: {0}", run.GetRawText());
			ValueOf(values, "Echo").Should().MatchRegex("^1;[1-9][0-9]*(\\.[0-9]+)?$",
				because: "the list arrives with its one row and with the value of its item, which must not be empty");
			decimal echoed = decimal.Parse(ValueOf(values, "Echo").Split(';')[1], System.Globalization.CultureInfo.InvariantCulture);
			decimal.Parse(ValueOf(values, "Total"), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture)
				.Should().Be(12.5m + (echoed * 2), because: "the total adds the money input to the doubled list value");
			ValueOf(values, "EchoOfDoubled").Should().Be(
				string.Create(System.Globalization.CultureInfo.InvariantCulture, $"1;{echoed * 2:0.##}"),
				because: "a second element reads the list that the first one returned, with the value of its item: {0}", run.GetRawText());
		} finally {
			await compiles.CleanUpAsync(context, taskName, processName);
		}
	}

	private static string RequireOwnedStand() {
		TeamCityRunGuard.IgnoreIfRunningUnderTeamCityOrGitHubActions(
			"This fixture compiles a package, reloading the runtime for every user of the stand. "
			+ "Run it by hand against an owned stand.");
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Opt in with McpE2E__AllowDestructiveMcpTests for this local compile test.");
		}
		return string.IsNullOrWhiteSpace(settings.Sandbox.PackageName) ? "Custom" : settings.Sandbox.PackageName;
	}

	private static async Task<string> CallAsync(ProcessDesignerArrangeContext context, string toolName,
			Dictionary<string, object?> args) {
		args["environment-name"] = context.EnvironmentName;
		CallToolResult result = await ProcessDesignerE2EArrange.CallToolAsync(context, toolName, args);
		return string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));
	}

	// A host that did not restart runs the old code, and then only this answer names the cause.
	private static async Task RestartOnNetCoreHostAsync(ProcessDesignerArrangeContext context) {
		string? restart = await CompileE2ESupport.RestartOnNetCoreHostAsync(context);
		if (restart is not null) {
			restart.Should().Contain(EscapedExitCodeZero, because: "a .NET host loads the compiled code only after a restart: {0}", restart);
		}
	}

	// After a compile the application reloads, and the first requests can time out. A read may be repeated, a write may
	// not, so the test reads until it gets an answer before it writes again.
	private static async Task<string> ReadWhenReadyAsync(ProcessDesignerArrangeContext context, string taskName) {
		string answer = string.Empty;
		for (int attempt = 0; attempt < 6; attempt++) {
			answer = await CallAsync(context, GetSchemaTool.ToolName, new() { ["schema-name"] = taskName });
			if (answer.Contains("\"success\":true", StringComparison.Ordinal)) {
				return answer;
			}
			await Task.Delay(TimeSpan.FromSeconds(10), context.CancellationTokenSource.Token);
		}
		answer.Should().Contain("\"success\":true", because: "the application has to answer again after a compile: {0}", answer);
		return answer;
	}

	private static Task<JsonElement> RunIbanAsync(ProcessDesignerArrangeContext context, string processName, string iban,
			Func<JsonElement, bool>? answered = null) =>
		RunAsync(context, processName, new Dictionary<string, object?> { ["Iban"] = iban }, ["IsValid", "Reason", "BranchMark"], answered);

	// A .NET Framework site reloads some time after the build has ended, and until then a run answers from the old code
	// or does not start: a caller that waits for the new code says how
	// to recognise it.
	private static async Task<JsonElement> RunAsync(ProcessDesignerArrangeContext context, string processName,
			Dictionary<string, object?> parameters, string[] results, Func<JsonElement, bool>? answered = null) {
		DateTime giveUpAt = DateTime.UtcNow + NewCodeTimeout;
		while (true) {
			string text = await CallAsync(context, RunProcessTool.ToolName, new() {
				["process-name"] = processName, ["parameters"] = parameters, ["result-parameters"] = results
			});
			using JsonDocument document = JsonDocument.Parse(text);
			JsonElement run = document.RootElement.Clone();
			// An answer without a status is an error of the call: the site can be unavailable while it reloads.
			bool completed = run.TryGetProperty("status", out JsonElement status) && status.GetString() == "completed";
			if ((completed && answered?.Invoke(Values(run)) != false) || answered is null || DateTime.UtcNow > giveUpAt) {
				completed.Should().BeTrue(because: "the task is compiled, so the run must finish: {0}", text);
				return run;
			}
			await Task.Delay(TimeSpan.FromSeconds(30), context.CancellationTokenSource.Token);
		}
	}

	private static JsonElement Values(JsonElement run) => run.GetProperty("resultParameterValues");

	private static string ValueOf(JsonElement values, string name) =>
		values.TryGetProperty(name, out JsonElement value) ? value.ToString() : string.Empty;

	private static bool IsTrue(JsonElement values, string name) =>
		string.Equals(ValueOf(values, name), "true", StringComparison.OrdinalIgnoreCase);

	private static Dictionary<string, object?> Parameter(string code, string type) =>
		new() { ["code"] = code, ["title"] = code, ["type"] = type };

	private static Dictionary<string, object?> List(string code) =>
		new() {
			["code"] = code, ["title"] = code, ["type"] = "Serializable list of composite values",
			["items"] = new[] { Parameter("Amount", "Integer") }
		};

	private static string IbanBody(string taskName, string wrongDigitsReason) =>
		$$"""
		namespace Terrasoft.Core.Process.Configuration
		{
			using System;
			using System.Linq;
			using Terrasoft.Core.Process;

			public partial class {{taskName}}
			{
				protected override bool InternalExecute(ProcessExecutingContext context) {
					IsValid = false;
					string value = new string((Iban ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
					if (value.Length < 15 || value.Length > 34) {
						Reason = "An IBAN has 15 to 34 characters.";
						return true;
					}
					if (value.Any(c => !(c >= '0' && c <= '9') && !(c >= 'A' && c <= 'Z'))) {
						Reason = "An IBAN has only Latin letters and digits.";
						return true;
					}
					int rest = 0;
					foreach (char c in value.Substring(4) + value.Substring(0, 4)) {
						int number = c <= '9' ? c - '0' : c - 'A' + 10;
						rest = (rest * (number > 9 ? 100 : 10) + number) % 97;
					}
					IsValid = rest == 1;
					Reason = IsValid ? string.Empty : "{{wrongDigitsReason}}";
					return true;
				}
			}
		}
		""";

	private static string TypedBody(string taskName) =>
		$$"""
		namespace Terrasoft.Core.Process.Configuration
		{
			using System;
			using System.Globalization;
			using System.Linq;
			using Terrasoft.Common;
			using Terrasoft.Core.DB;
			using Terrasoft.Core.Process;

			public partial class {{taskName}}
			{
				protected override bool InternalExecute(ProcessExecutingContext context) {
					if (Person != PersonId) {
						PersonName = "The two identifiers differ.";
						return true;
					}
					PersonName = (new Select(UserConnection).Column("Name").From("Contact")
						.Where("Id").IsEqual(Column.Parameter(Person)) as Select).ExecuteScalar<string>();
					var doubled = new CompositeObjectList<CompositeObject>();
					decimal sum = 0;
					foreach (ICompositeObject line in Lines) {
						line.TryGetValue("Amount", out int amount);
						sum += amount;
						doubled.Add(new CompositeObject { ["Amount"] = amount * 2 });
					}
					Doubled = doubled;
					Echo = Lines.Count() + ";" + sum.ToString(CultureInfo.InvariantCulture);
					Total = Limit + sum * 2;
					return true;
				}
			}
		}
		""";

	// ValidBranch gets no number on purpose: its reason, "An IBAN has 15 to 34 characters.", shows that this branch ran.
	private static string BuildIbanDescriptor(string processName, string taskName, string package) =>
		$$"""
		{
		  "name": "{{processName}}", "caption": "Clio BP Check IBAN E2E", "packageName": "{{package}}",
		  "parameters": [
		    { "name": "Iban", "type": "Text", "direction": "In" },
		    { "name": "IsValid", "type": "Boolean", "direction": "Out" },
		    { "name": "Reason", "type": "Text", "direction": "Out" },
		    { "name": "BranchMark", "type": "Text", "direction": "Out" }
		  ],
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Check", "type": "userTask", "userTaskName": "{{taskName}}" },
		    { "name": "ValidBranch", "type": "userTask", "userTaskName": "{{taskName}}" },
		    { "name": "ValidEnd", "type": "endEvent" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [
		    { "source": "Start1", "target": "Check" },
		    { "source": "Check", "target": "ValidBranch", "kind": "conditional", "condition": "[#Check.IsValid#]", "label": "Valid" },
		    { "source": "ValidBranch", "target": "ValidEnd" },
		    { "source": "Check", "target": "End1", "kind": "default", "label": "Not valid" }
		  ],
		  "mappings": [
		    { "elementName": "Check", "elementParameter": "Iban", "processParameter": "Iban" },
		    { "targetProcessParameter": "IsValid", "sourceElement": "Check", "sourceElementParameter": "IsValid" },
		    { "targetProcessParameter": "Reason", "sourceElement": "Check", "sourceElementParameter": "Reason" },
		    { "targetProcessParameter": "BranchMark", "sourceElement": "ValidBranch", "sourceElementParameter": "Reason" }
		  ]
		}
		""";

	// The list comes from a Read data collection: one currency row, whose Division is a whole number on every environment.
	private static string BuildTypedDescriptor(string processName, string taskName, string package) =>
		$$"""
		{
		  "name": "{{processName}}", "caption": "Clio BP Typed Task E2E", "packageName": "{{package}}",
		  "parameters": [
		    { "name": "Person", "typeFromElement": "Work", "typeFromElementParameter": "Person", "direction": "In" },
		    { "name": "PersonId", "type": "Guid", "direction": "In" },
		    { "name": "Limit", "type": "Money", "direction": "In" },
		    { "name": "PersonName", "type": "Text", "direction": "Out" },
		    { "name": "Total", "type": "Money", "direction": "Out" },
		    { "name": "Echo", "type": "Text", "direction": "Out" },
		    { "name": "EchoOfDoubled", "type": "Text", "direction": "Out" }
		  ],
		  "elements": [
		    { "name": "Start1", "type": "startEvent" },
		    { "name": "Read", "type": "readData",
		      "readData": { "source": "Currency", "mode": "collection", "columns": ["Division"], "numberOfRecords": 1 } },
		    { "name": "Work", "type": "userTask", "userTaskName": "{{taskName}}" },
		    { "name": "Work2", "type": "userTask", "userTaskName": "{{taskName}}" },
		    { "name": "End1", "type": "endEvent" }
		  ],
		  "flows": [ { "source": "Start1", "target": "Read" }, { "source": "Read", "target": "Work" },
		    { "source": "Work", "target": "Work2" }, { "source": "Work2", "target": "End1" } ],
		  "mappings": [
		    { "elementName": "Work", "elementParameter": "Person", "processParameter": "Person" },
		    { "elementName": "Work", "elementParameter": "PersonId", "processParameter": "PersonId" },
		    { "elementName": "Work", "elementParameter": "Limit", "processParameter": "Limit" },
		    { "elementName": "Work", "elementParameter": "Lines", "sourceElement": "Read", "sourceElementParameter": "ResultCompositeObjectList" },
		    { "elementName": "Work", "elementParameter": "Lines.Amount", "sourceElement": "Read", "sourceElementParameter": "ResultCompositeObjectList.Division" },
		    { "elementName": "Work2", "elementParameter": "Person", "processParameter": "Person" },
		    { "elementName": "Work2", "elementParameter": "PersonId", "processParameter": "PersonId" },
		    { "elementName": "Work2", "elementParameter": "Limit", "processParameter": "Limit" },
		    { "elementName": "Work2", "elementParameter": "Lines", "sourceElement": "Work", "sourceElementParameter": "Doubled" },
		    { "elementName": "Work2", "elementParameter": "Lines.Amount", "sourceElement": "Work", "sourceElementParameter": "Doubled.Amount" },
		    { "targetProcessParameter": "EchoOfDoubled", "sourceElement": "Work2", "sourceElementParameter": "Echo" },
		    { "targetProcessParameter": "PersonName", "sourceElement": "Work", "sourceElementParameter": "PersonName" },
		    { "targetProcessParameter": "Total", "sourceElement": "Work", "sourceElementParameter": "Total" },
		    { "targetProcessParameter": "Echo", "sourceElement": "Work", "sourceElementParameter": "Echo" }
		  ]
		}
		""";

	/// <summary>What the compiles of one test left behind, and so what may be deleted.</summary>
	private sealed class CompileTracker {

		/// <summary>Whether the process that uses the task was created.</summary>
		public bool ProcessExists { get; set; }

		private bool OutcomeUnknown { get; set; }

		private bool LastSucceeded { get; set; }

		/// <summary>Runs a compile and remembers how it ended.</summary>
		public async Task<CompileOutcome> RunAsync(Func<Task<CompileOutcome>> compile) {
			OutcomeUnknown = true;
			CompileOutcome outcome = await compile();
			OutcomeUnknown = false;
			LastSucceeded = outcome.Succeeded;
			return outcome;
		}

		/// <summary>Deletes a task that does not compile and the process that uses it; keeps and names everything else.</summary>
		/// <remarks>It never skips the task: a create call can save the task and still fail, and deleting a task that
		/// does not exist only writes a line to the error output.</remarks>
		public async Task CleanUpAsync(ProcessDesignerArrangeContext context, string taskName, string processName) {
			if (!OutcomeUnknown && !LastSucceeded) {
				if (ProcessExists) {
					await ProcessDesignerE2ESupport.DeleteProcessAsync(context.EnvironmentName, processName);
				}
				await ProcessDesignerE2ESupport.DeleteProcessAsync(context.EnvironmentName, taskName);
				return;
			}
			await TestContext.Out.WriteLineAsync($"Retained user task '{taskName}' and process '{processName}'"
				+ (OutcomeUnknown ? "; the outcome of the last compile is unknown." : "."));
		}
	}
}
