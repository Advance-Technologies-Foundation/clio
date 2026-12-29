using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Clio.Mcp.E2E;
using FluentAssertions;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using YamlDotNet.Serialization;

namespace Clio.Tests;

/// <summary>
/// Guards the pull-request fixture selection for the TeamCity MCP e2e build
/// (<c>.github/scripts/Select-McpE2eTestFilter.ps1</c> driven by
/// <c>clio.mcp.e2e/TestSelection/mcp-e2e-selection.json</c>).
/// </summary>
/// <remarks>
/// The script owns the textual rules. This fixture runs it in-process (<c>-Inventory</c> and real
/// selections) and compares its view of <c>clio.mcp.e2e</c> with reflection over the compiled e2e
/// assembly: every runnable fixture the compiler knows must be one the text-based detector can see
/// and select, otherwise a code change silently stops running that fixture on pull requests. The
/// guard lives in <c>clio.tests</c> because nothing in <c>clio.mcp.e2e</c> runs before merge.
/// </remarks>
[TestFixture]
[Category("Unit")]
// Without a Module trait the repository's own smart-regression filter (TestCategory=Unit&Module=X)
// never runs this fixture, so an author who adds an unreachable product file sees their targeted
// tests pass and learns about the pin only from full CI - at which point the path of least
// resistance is to regenerate the list rather than to review it.
[Property("Module", "Core")]
internal sealed class McpE2eSelectionCoverageTests {

	private static readonly string RepositoryRoot =
		FindRepositoryRoot(GetSourceDirectory(), Directory.GetCurrentDirectory(), AppContext.BaseDirectory);

	private static readonly string ManifestPath =
		Path.Combine(RepositoryRoot, "clio.mcp.e2e", "TestSelection", "mcp-e2e-selection.json");

	private static readonly string ScriptPath =
		Path.Combine(RepositoryRoot, ".github", "scripts", "Select-McpE2eTestFilter.ps1");

	private static readonly string TriggerWorkflowPath =
		Path.Combine(RepositoryRoot, ".github", "workflows", "teamcity-mcp-e2e.yml");

	private static readonly string BuildWorkflowPath =
		Path.Combine(RepositoryRoot, ".github", "workflows", "build.yml");

	private static readonly string SupportDirectory = Path.Combine(RepositoryRoot, "clio.mcp.e2e", "Support");

	private static readonly string UnreachablePinPath =
		Path.Combine(RepositoryRoot, "clio.mcp.e2e", "TestSelection", "unreachable-product-files.txt");

	/// <summary>The script's inventory of the live tree, computed once per run.</summary>
	private static readonly Lazy<JsonElement> Inventory = new(() => RunScript(ps => ps.AddParameter("Inventory")));

	[Test]
	[Description("Every fixture the compiler knows in the Clio.Mcp.E2E namespace is one the script sees in a top-level clio.mcp.e2e/*.cs file, or is a harness self-test under Support/** (a full run by manifest), so no fixture is invisible to the text-based selection.")]
	public void Fixtures_ShouldBeVisibleToTheScript_OrLiveUnderSupport() {
		// Arrange
		HashSet<string> seenByScript = GetInventoryFixtureNames();
		IReadOnlyList<Type> compiled = GetFixtureTypes();

		// Act
		string[] invisible = compiled
			.Where(fixture => !seenByScript.Contains(fixture.Name) && !IsDeclaredUnderSupport(fixture.Name))
			.Select(fixture => fixture.Name)
			.ToArray();

		// Assert
		compiled.Should().NotBeEmpty(because: "the guard is meaningless if no fixture is discovered");
		invisible.Should().BeEmpty(
			because: "the script resolves a changed top-level clio.mcp.e2e/*.cs to the fixtures declared in it and treats Support/** as a full run; a fixture it cannot see is never selected by its own change");
	}

	[Test]
	[Description("Every name the script emits as a fixture is a real, runnable fixture type, so the filter never carries an abstract base or helper class that matches nothing and masks a missing selection.")]
	public void Script_ShouldEmitOnlyCompiledFixtures() {
		// Arrange
		HashSet<string> compiled = GetFixtureTypes().Select(fixture => fixture.Name).ToHashSet(StringComparer.Ordinal);

		// Act
		string[] phantom = GetInventoryFixtureNames().Where(name => !compiled.Contains(name)).OrderBy(n => n, StringComparer.Ordinal).ToArray();

		// Assert
		phantom.Should().BeEmpty(
			because: "a name in the filter that is not a fixture selects nothing and the run looks green for a change that ran no test");
	}

	[Test]
	[Description("No fixture name is a prefix of another fixture name, because FullyQualifiedName~ is a substring match and a shorter name would select the longer fixture too or mask that it was not selected on its own.")]
	public void FixtureNames_ShouldNotBePrefixesOfEachOther() {
		// Arrange
		string[] names = GetFixtureTypes().Select(fixture => fixture.Name)
			.Concat(GetInventoryFixtureNames())
			.Distinct()
			.OrderBy(n => n, StringComparer.Ordinal)
			.ToArray();

		// Act
		string[] collisions = names
			.SelectMany(shorter => names
				.Where(longer => longer != shorter && longer.StartsWith(shorter, StringComparison.Ordinal))
				.Select(longer => $"{shorter} is a prefix of {longer}"))
			.ToArray();

		// Assert
		collisions.Should().BeEmpty(
			because: "the subset filter matches FullyQualifiedName~Clio.Mcp.E2E.<Fixture> without a terminator, so a prefix collision selects the wrong fixture");
	}

	[Test]
	[Description("Every automatically run fixture is selected by at least one tool source file according to the script's own reachability, or is declared in the manifest as explicitly mapped or full-run-only, so a change to the code it exercises cannot leave it out of a pull-request run.")]
	public void EveryAutomaticFixture_ShouldBeReachableFromAToolFileOrDeclaredInTheManifest() {
		// Arrange
		JsonElement manifest = ReadManifest();
		HashSet<string> declared = GetManifestFixtureNames(manifest);
		JsonElement reachability = Inventory.Value.GetProperty("reachability");
		HashSet<string> seenByScript = GetInventoryFixtureNames();
		IReadOnlyList<Type> automaticFixtures = GetFixtureTypes()
			.Where(fixture => seenByScript.Contains(fixture.Name))
			// Manual and LocalOnly never run automatically; Category("Unit") fixtures are self-tests of
			// Support/** harness code, a full run by manifest, and exercise no MCP tool.
			.Where(fixture => !HasClassCategory(fixture, "McpE2E.Manual") && !HasClassCategory(fixture, "LocalOnly") && !HasClassCategory(fixture, "Unit"))
			.ToArray();

		// Act
		string[] unreachable = automaticFixtures
			.Where(fixture => !declared.Contains(fixture.Name))
			.Where(fixture => !reachability.TryGetProperty(fixture.Name, out JsonElement tools) || tools.GetArrayLength() == 0)
			.Select(fixture => fixture.Name)
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();

		// Assert
		unreachable.Should().BeEmpty(
			because: "a fixture no tool file selects only runs when the whole suite runs; reference the tool class (e.g. `PageSyncTool.ToolName`) or its tool-name literal from the fixture, name it <Tool>*E2ETests, or add it to explicitMappings or fullRunOnlyFixtures in mcp-e2e-selection.json");
	}

	[Test]
	[Description("Every fixture the manifest lists as full-run-only or explicitly mapped still exists, so the manifest does not keep exempting a fixture that was renamed or deleted.")]
	public void ManifestFixtureNames_ShouldAllExist() {
		// Arrange
		HashSet<string> compiled = GetFixtureTypes().Select(fixture => fixture.Name).ToHashSet(StringComparer.Ordinal);

		// Act
		string[] stale = GetManifestFixtureNames(ReadManifest()).Where(name => !compiled.Contains(name)).OrderBy(n => n, StringComparer.Ordinal).ToArray();

		// Assert
		stale.Should().BeEmpty(
			because: "a stale name in the manifest is dead configuration that hides the fact that the fixture it once covered is gone or renamed");
	}

	[Test]
	[Description("The manifest's NoEnvironment exclusion plus its base filter equals the default of the TeamCity parameter McpE2eTestFilter, and the NoEnvironment category is the one build.yml runs, so the three copies of the tier boundary agree.")]
	public void Manifest_ShouldKeepTheTeamCityBaseFilter_AndBuildWorkflowShouldRunTheNoEnvironmentTier() {
		// Arrange
		JsonElement manifest = ReadManifest();
		string baseFilter = manifest.GetProperty("baseFilter").GetString()!;
		string noEnvironment = manifest.GetProperty("noEnvironmentCategory").GetString()!;
		Dictionary<object, object> jobs = ReadWorkflowJobs(BuildWorkflowPath);
		Dictionary<object, object> noEnvironmentJob = GetMap(jobs, "mcp-e2e-noenvironment");
		Dictionary<object, object> unitShardJob = GetMap(jobs, "unit-test-shards");

		// Act
		string run = string.Join("\n", GetSteps(noEnvironmentJob).Where(step => step.ContainsKey("run")).Select(step => step["run"].ToString()));

		// Assert
		$"TestCategory!={noEnvironment}&{baseFilter}".Should().Be("TestCategory!=McpE2E.NoEnvironment&TestCategory!=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "this is the default of the TeamCity parameter McpE2eTestFilter; changing one side without the other changes what master builds run");
		noEnvironment.Should().Be("McpE2E.NoEnvironment",
			because: "the TeamCity filter excludes this category by name and build.yml must run exactly it");
		noEnvironmentJob["if"].Should().Be(unitShardJob["if"],
			because: "the NoEnvironment tier is a code gate and must run under the same change conditions as the unit shards");
		run.Should().Contain($"TestCategory={noEnvironment}",
			because: "the hosted job must run the tier the TeamCity runs skip");
		foreach (string exclusion in baseFilter.Split('&')) {
			run.Should().Contain(exclusion,
				because: "the hosted job must keep every exclusion of the TeamCity base filter, or manual/process-designer fixtures start running without a stand");
		}
	}

	[Test]
	[Description("Every path the TeamCity trigger workflow listens to is classified by the manifest: a path that starts a run is a relevant path, and a path the trigger excludes is one the manifest ignores, so the two filters cannot drift apart.")]
	public void WorkflowTriggerPaths_ShouldAllBeClassifiedByTheManifest() {
		// Arrange
		JsonElement manifest = ReadManifest();
		HashSet<string> relevant = manifest.GetProperty("relevantPaths").EnumerateArray().Select(p => p.GetString()!).ToHashSet(StringComparer.Ordinal);
		HashSet<string> ignored = manifest.GetProperty("ignoredPaths").EnumerateArray().Select(p => p.GetString()!).ToHashSet(StringComparer.Ordinal);
		string[] triggerPaths = ReadTriggerPaths();

		// Act
		string[] unclassified = triggerPaths
			.Where(path => path.StartsWith('!')
				? !ignored.Contains(path[1..])
				: !relevant.Contains(path) && !ignored.Contains("!" + path))
			.ToArray();

		// Assert
		triggerPaths.Should().NotBeEmpty(because: "the workflow must declare the paths that queue the TeamCity build");
		unclassified.Should().BeEmpty(
			because: "a path that triggers the workflow but is not in relevantPaths is never classified, and a path the trigger excludes but the manifest does not ignore would be classified on a run started by some other file; both readings of the same filter have to agree");
	}

	[Test]
	[Description("The process-designer lane runs exactly the category the existing lane excludes, both lanes spell it the way the compiled McpE2ECategories constant does, the lane keeps the existing lane's other exclusions, so every ProcessDesigner test runs on exactly one lane, and every path the lane's two lists name still exists in the tree.")]
	public void Manifest_ShouldSplitTheProcessDesignerCategoryBetweenTheTwoLanes() {
		// Arrange
		JsonElement manifest = ReadManifest();
		JsonElement lane = manifest.GetProperty("processDesignerLane");
		string category = lane.GetProperty("category").GetString()!;
		string[] existingClauses = manifest.GetProperty("baseFilter").GetString()!.Split('&');

		// Act
		string[] laneClauses = lane.GetProperty("baseFilter").GetString()!.Split('&');

		// Assert
		category.Should().Be(Clio.Mcp.E2E.Support.Configuration.McpE2ECategories.ProcessDesigner,
			because: "the fixtures carry the compiled constant, and a manifest that spells the category differently selects none of them");
		string.Join('&', laneClauses).Should().Be("TestCategory=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "this is the default of the McpE2eTestFilter parameter of TestLab_LoadTesting_ClioMcpTest_ClioMcpE2eProcessDesigner; changing one side without the other changes what that lane's master builds run");
		existingClauses.Should().Contain($"TestCategory!={category}",
			because: "the existing lane's stand has no CrtProcessBuilder, so it must exclude the category the process-designer lane runs");
		laneClauses.Should().Contain(existingClauses.Where(clause => clause != $"TestCategory!={category}"),
			because: "every other exclusion of the existing lane - manual and developer-local tests - holds on the process-designer lane too");
		// The anchor is the text before the first '*', so a glob has to start at a segment boundary (clio/CrtProcessBuilder/**).
		foreach (string entry in lane.GetProperty("exclusivePaths").EnumerateArray().Concat(lane.GetProperty("installCommandPaths").EnumerateArray()).Select(path => path.GetString()!)) {
			string anchor = Path.Combine(RepositoryRoot, entry.Split('*')[0].TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
			(File.Exists(anchor) || Directory.Exists(anchor)).Should().BeTrue(
				because: $"'{entry}' must still point into the tree: a moved or renamed file silently drops rule 2a or 2b, and the lane stops running for changes to it");
		}
	}

	[Test]
	[Description("Each queue chain of the trigger workflow sends its own lane's selection to its own configuration - attempt-* queue Team_Atf_ClioMcpE2eTests with filter and mode, pd-attempt-* queue TestLab_LoadTesting_ClioMcpTest_ClioMcpE2eProcessDesigner with pd_filter and pd_mode - the gate waits for all six jobs, the three attempts of a chain send one and the same TC_EXTRA_PROPERTIES, and the process-designer chain sends the existing lane's switches plus InstallProcessBuilder and env.McpE2E__RequireProcessBuilder set to true.")]
	public void TriggerWorkflow_ShouldQueueEachLaneWithItsOwnSelection() {
		// Arrange
		Dictionary<object, object> jobs = ReadWorkflowJobs(TriggerWorkflowPath);
		(string Prefix, string BuildType, string Filter, string Mode, string[] Switches)[] lanes = [
			("attempt-", "Team_Atf_ClioMcpE2eTests", "${{ needs.select.outputs.filter }}", "${{ needs.select.outputs.mode }}", Array.Empty<string>()),
			("pd-attempt-", "TestLab_LoadTesting_ClioMcpTest_ClioMcpE2eProcessDesigner", "${{ needs.select.outputs.pd_filter }}", "${{ needs.select.outputs.pd_mode }}", new[] { "InstallProcessBuilder", "env.McpE2E__RequireProcessBuilder" })
		];
		Dictionary<string, Dictionary<string, string>> switchesByLane = new();

		// Act
		string[] gateNeeds = ((List<object>)GetMap(jobs, "gate")["needs"]).Select(need => need.ToString()!).ToArray();
		var chains = lanes.Select(lane => (Lane: lane, Jobs: jobs.Keys.Select(key => key.ToString()!)
			.Where(name => name.StartsWith(lane.Prefix, StringComparison.Ordinal))
			.Select(name => (Name: name, Environment: GetQueueStepEnvironment(GetMap(jobs, name))))
			.ToArray())).ToArray();

		// Assert
		foreach (var chain in chains) {
			chain.Jobs.Should().HaveCount(3,
				because: $"each lane is queued by a chain of three attempts ({chain.Lane.Prefix}1..3) that stops at its first success");
			foreach ((string name, Dictionary<object, object> environment) in chain.Jobs) {
				environment["BUILD_TYPE"].Should().Be(chain.Lane.BuildType,
					because: $"{name} must queue the configuration of its own lane");
				environment["TEST_FILTER"].Should().Be(chain.Lane.Filter,
					because: $"{name} must send its own lane's filter; the other lane's would run the wrong category");
				environment["TEST_SELECTION_MODE"].Should().Be(chain.Lane.Mode,
					because: $"{name} must record its own lane's selection mode in the build comment");
				gateNeeds.Should().Contain(name,
					because: "the gate can only report a lane whose queue jobs it waits for");
			}
			string[] extraProperties = chain.Jobs.Select(job => job.Environment["TC_EXTRA_PROPERTIES"].ToString()!).Distinct().ToArray();
			extraProperties.Should().ContainSingle(
				because: $"the three attempts of {chain.Lane.Prefix}* are retries of one queue request; a switch that differs between them gives the build different parameters depending on which attempt reached TeamCity, and only the runs that fall through to that attempt would notice");
			Dictionary<string, string> switches = JsonSerializer.Deserialize<Dictionary<string, string>>(extraProperties[0])!;
			foreach (string key in chain.Lane.Switches) {
				switches.Should().ContainKey(key, because: $"{chain.Lane.Prefix}* must send {key} at all; the configuration default would otherwise decide").WhoseValue.Should().Be("true",
					because: $"{chain.Lane.Prefix}* must send {key}=true: it makes the lane install the bundled package and fail, not ignore, a test that finds it missing");
			}
			switchesByLane[chain.Lane.Prefix] = switches;
		}
		switchesByLane["pd-attempt-"].Should().Contain(switchesByLane["attempt-"],
			because: "the process-designer lane deploys the same full Creatio and allows the same destructive tests as the existing lane; its own switches come on top");
	}

	[Test]
	[Description("Each queue chain keeps the fork guard and the order of the existing one: its first attempt runs only for a same-repo pull request or a manual dispatch and only when its lane's mode is not none, and every later attempt needs and checks only the earlier attempts of its own lane.")]
	public void TriggerWorkflow_ShouldChainEachLaneBehindTheForkGuard() {
		// Arrange
		Dictionary<object, object> jobs = ReadWorkflowJobs(TriggerWorkflowPath);
		(string Prefix, string ModeOutput)[] lanes = [
			("attempt-", "needs.select.outputs.mode"),
			("pd-attempt-", "needs.select.outputs.pd_mode")
		];
		const string forkGuard = "github.event.pull_request.head.repo.full_name == github.repository";

		// Act
		var chains = lanes.Select(lane => (Lane: lane, Jobs: Enumerable.Range(1, 3)
			.Select(attempt => (Attempt: attempt, Job: GetMap(jobs, $"{lane.Prefix}{attempt}")))
			.ToArray())).ToArray();

		// Assert
		foreach (var chain in chains) {
			foreach ((int attempt, Dictionary<object, object> job) in chain.Jobs) {
				string name = $"{chain.Lane.Prefix}{attempt}";
				string condition = job["if"].ToString()!;
				string[] needs = ((List<object>)job["needs"]).Select(need => need.ToString()!).ToArray();
				string[] earlier = Enumerable.Range(1, attempt - 1).Select(previous => $"{chain.Lane.Prefix}{previous}").ToArray();
				needs.Should().Equal(new[] { "select" }.Concat(earlier),
					because: $"{name} must run after the earlier attempts of its own lane and nothing else");
				if (attempt == 1) {
					condition.Should().Contain(forkGuard,
						because: $"{name} runs on a self-hosted runner inside the corporate network, which a fork pull request must never reach");
					condition.Should().Contain($"{chain.Lane.ModeOutput} != 'none'",
						because: $"{name} must not deploy a Creatio for a lane with nothing selected");
				}
				foreach (string previous in earlier) {
					condition.Should().Contain($"needs.{previous}.outputs.queued != 'true'",
						because: $"{name} may run only when no earlier attempt of the same lane queued a build, or the lane is queued twice");
				}
			}
		}
	}

	[Test]
	[Description("Each 'Require that one attempt queued' step of the gate reads the queued output, the runner and the result of the three attempts of its own lane and skips on its own lane's mode only, so a step re-pointed at the other lane's attempts or mode fails here instead of reporting the wrong lane while the two workflow tests above stay green.")]
	public void TriggerWorkflow_ShouldGateEachLaneOnItsOwnAttempts() {
		// Arrange
		List<Dictionary<object, object>> gateSteps = GetSteps(GetMap(ReadWorkflowJobs(TriggerWorkflowPath), "gate"));
		(string StepName, string Prefix, string ModeOutput)[] lanes = [
			("Require that one attempt queued the build", "attempt-", "needs.select.outputs.mode"),
			("Require that one attempt queued the process-designer build", "pd-attempt-", "needs.select.outputs.pd_mode")
		];

		// Act
		var steps = lanes.Select(lane => (Lane: lane, Step: gateSteps.Single(step => step.TryGetValue("name", out object? name) && name?.ToString() == lane.StepName))).ToArray();

		// Assert
		foreach (var (lane, step) in steps) {
			string condition = step["if"].ToString()!;
			Dictionary<object, object> environment = (Dictionary<object, object>)step["env"];
			condition.Should().Contain($"{lane.ModeOutput} != 'none'",
				because: $"the step for {lane.Prefix}* is skipped exactly when its own lane had nothing to queue");
			foreach (string otherMode in lanes.Where(other => other.Prefix != lane.Prefix).Select(other => other.ModeOutput)) {
				condition.Should().NotContain(otherMode,
					because: $"the other lane's mode would skip or fail the step for {lane.Prefix}* for that lane's reasons");
			}
			foreach (int attempt in Enumerable.Range(1, 3)) {
				environment[$"QUEUED_{attempt}"].Should().Be($"${{{{ needs.{lane.Prefix}{attempt}.outputs.queued }}}}",
					because: $"the step for {lane.Prefix}* passes or fails on the queued output of its own attempts");
				environment[$"RUNNER_{attempt}"].Should().Be($"${{{{ needs.{lane.Prefix}{attempt}.outputs.runner }}}}",
					because: $"the step for {lane.Prefix}* names the runners its own attempts ran on");
				environment[$"RESULT_{attempt}"].Should().Be($"${{{{ needs.{lane.Prefix}{attempt}.result }}}}",
					because: $"the step for {lane.Prefix}* reports the result of its own attempts");
			}
		}
	}

	[Test]
	[NonParallelizable] // sets BASE_SHA, HEAD_SHA, KEEP_NOENVIRONMENT and GITHUB_OUTPUT on the process while the step runs
	[Description("A manual run (workflow_dispatch) has no diff to classify, and the select step then sends the manifest's base filter for the process-designer lane instead of leaving the configuration's McpE2eTestFilter default to decide, while the existing lane keeps the TeamCity default (the full suite without the NoEnvironment tier); the step's own code is run here with no base commit and its outputs are read back.")]
	public void TriggerWorkflow_ShouldPinTheProcessDesignerFilter_OnAManualRun() {
		// Arrange
		Dictionary<object, object> selectJob = GetMap(ReadWorkflowJobs(TriggerWorkflowPath), "select");
		string run = GetSteps(selectJob)
			.Single(step => step.TryGetValue("id", out object? id) && id?.ToString() == "select")["run"].ToString()!;
		string expectedPdFilter = ReadManifest().GetProperty("processDesignerLane").GetProperty("baseFilter").GetString()!;
		string outputPath = Path.Combine(Path.GetTempPath(), $"mcp-e2e-dispatch-{Guid.NewGuid():N}.txt");
		string[] stepVariables = ["BASE_SHA", "HEAD_SHA", "KEEP_NOENVIRONMENT", "GITHUB_OUTPUT"];
		Dictionary<string, string?> savedVariables = stepVariables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
		// The step reads the manifest relative to the checkout and appends its outputs to the file GITHUB_OUTPUT
		// names; BASE_SHA is empty on a workflow_dispatch event, which is the branch under test here. The $env:
		// writes are process-wide, hence [NonParallelizable] and the restore below; no other fixture reads these
		// four names and the selection script reads no environment variable, so nothing else observes them.
		using PowerShell powerShell = PowerShell.Create();
		powerShell.AddScript($"Set-Location -LiteralPath '{RepositoryRoot.Replace("'", "''")}'")
			.AddStatement().AddScript($"$env:BASE_SHA = ''; $env:HEAD_SHA = ''; $env:KEEP_NOENVIRONMENT = ''; $env:GITHUB_OUTPUT = '{outputPath.Replace("'", "''")}'")
			.AddStatement().AddScript(run);

		try {
			// Act
			powerShell.Invoke();

			// Assert
			powerShell.HadErrors.Should().BeFalse(because: "the step must run as written: {0}",
				string.Join(Environment.NewLine, powerShell.Streams.Error.Select(error => error.ToString())));
			Dictionary<string, string> outputs = File.ReadAllLines(outputPath)
				.Select(line => line.Split('=', 2))
				.ToDictionary(parts => parts[0], parts => parts.Length > 1 ? parts[1] : "", StringComparer.Ordinal);
			outputs.Should().ContainKey("pd_filter", because: "the process-designer attempts read their filter from this output").WhoseValue
				.Should().Be(expectedPdFilter, because: "a manual run must send the manifest's base filter for the lane; an empty value hands the choice to the TeamCity default, whose drift this repository cannot see");
			outputs.Should().ContainKey("pd_mode", because: "the attempts and the gate branch on this output").WhoseValue
				.Should().Be("full", because: "there is no diff to narrow the category on a manual run");
			outputs.Should().ContainKey("mode", because: "the existing lane's attempts branch on this output").WhoseValue
				.Should().Be("full", because: "the existing lane runs in full on a manual run");
			outputs.Should().ContainKey("filter", because: "the existing lane's attempts read their filter from this output").WhoseValue
				.Should().BeEmpty(because: "the existing lane keeps the TeamCity default on a manual run - the full suite without the NoEnvironment tier - as the workflow header documents");
		} finally {
			File.Delete(outputPath);
			foreach (KeyValuePair<string, string?> variable in savedVariables) {
				Environment.SetEnvironmentVariable(variable.Key, variable.Value);
			}
		}
	}

	[Test]
	[Description("Changing one tool source file selects a subset that contains the fixture named after it, excludes the NoEnvironment tier and keeps the base exclusions; a page tool queues nothing on the process-designer lane.")]
	public void Script_ShouldSelectSubset_WhenOnlyOneToolFileChanged() {
		// Arrange
		string[] changed = ["clio/Command/McpServer/Tools/PageSyncTool.cs", "clio/docs/commands/sync-pages.md"];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: false);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("subset",
			because: "a single tool file resolves to the fixtures that exercise it");
		selection.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().Contain("PageSyncToolE2ETests",
			because: "the fixture named after the tool must always be part of the tool's subset");
		string filter = selection.GetProperty("filter").GetString()!;
		filter.Should().Contain("FullyQualifiedName~Clio.Mcp.E2E.PageSyncToolE2ETests",
			because: "the filter has to name the fixture with its namespace to stay exact");
		filter.Should().Contain("TestCategory!=McpE2E.NoEnvironment",
			because: "the NoEnvironment tier runs on GitHub and must not be repeated on TeamCity");
		filter.Should().EndWith("TestCategory!=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "a subset must keep the exclusions the full run has");
		selection.GetProperty("pdMode").GetString().Should().Be("none",
			because: "no fixture of a page tool carries a McpE2E.ProcessDesigner test, so the process-designer lane would install the package for nothing");
		selection.GetProperty("pdFilter").GetString().Should().BeEmpty(
			because: "mode none must not hand the process-designer lane any filter");
	}

	[Test]
	[Description("Changing shared infrastructure forces a full run on both lanes even when a tool file changed alongside it.")]
	public void Script_ShouldSelectFullRun_WhenSharedInfrastructureChanged() {
		// Arrange
		string[] changed = ["clio/BindingsModule.cs", "clio/Command/McpServer/Tools/PageSyncTool.cs"];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: false);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("full",
			because: "with no BaseRef there is no diff available to narrow a registration file by, so the composition root is read whole and no subset is safe; the narrowing rule itself is covered by the Registration_* cases, which do supply a diff");
		selection.GetProperty("filter").GetString().Should().Be(
			"TestCategory!=McpE2E.NoEnvironment&TestCategory!=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "a full pull-request run still hands the NoEnvironment tier to GitHub");
		selection.GetProperty("pdMode").GetString().Should().Be("full",
			because: "a rule that runs the whole suite on the existing lane cannot leave the process-designer fixtures out either");
		selection.GetProperty("pdFilter").GetString().Should().Be("TestCategory=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "a full process-designer run sends the lane's base filter, so what it runs is decided here and not by the TeamCity default");
	}

	[Test]
	[Description("A change to the bundled CrtProcessBuilder archive alone runs the whole ProcessDesigner category on the lane that installs it and queues nothing on the existing lane, whose stand never carries the package.")]
	public void Script_ShouldRunOnlyTheProcessDesignerLane_WhenOnlyTheBundledArchiveChanged() {
		// Arrange
		string[] changed = ["clio/CrtProcessBuilder/CrtProcessBuilder.gz", "clio.tests/Common/BundledProcessBuilderPackageTests.cs"];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: false);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("none",
			because: "no fixture of the existing lane can observe an archive its stand never installs, so a full run there would deploy a Creatio to prove nothing");
		selection.GetProperty("pdMode").GetString().Should().Be("full",
			because: "every process-designer test exercises the bundled archive, so a rebundle has to run all of them");
		selection.GetProperty("pdFilter").GetString().Should().Be("TestCategory=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "a full process-designer run sends the lane's base filter");
		selection.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("process-designer lane only"),
			because: "the decision log must name the rule that sent the archive to the process-designer lane alone");
	}

	[Test]
	[Description("A change to one process-designer tool queues the process-designer lane with the selected fixtures that carry a ProcessDesigner test, the fixture named after the tool among them, under the lane's base filter.")]
	public void Script_ShouldSelectAProcessDesignerSubset_WhenAProcessDesignerToolChanged() {
		// Arrange
		string[] changed = ["clio/Command/McpServer/Tools/ProcessDesigner/ValidateProcessGraphTool.cs"];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: false);

		// Assert
		selection.GetProperty("pdMode").GetString().Should().Be("subset",
			because: "a single process-designer tool resolves to the fixtures that exercise it");
		string[] pdFixtures = selection.GetProperty("pdFixtures").EnumerateArray().Select(f => f.GetString()!).ToArray();
		pdFixtures.Should().Contain("ValidateProcessGraphToolE2ETests",
			because: "the fixture named after the tool carries the ProcessDesigner category and must run on that lane");
		pdFixtures.Should().NotContain("InstallProcessBuilderContractToolE2ETests",
			because: "that fixture is selected by the tool too but is NoEnvironment-only, and the process-designer lane runs only its own category");
		string pdFilter = selection.GetProperty("pdFilter").GetString()!;
		pdFilter.Should().Contain("FullyQualifiedName~Clio.Mcp.E2E.ValidateProcessGraphToolE2ETests",
			because: "the filter has to name the fixture with its namespace to stay exact");
		pdFilter.Should().EndWith("TestCategory=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "a subset keeps the lane's base filter, so a selected fixture's other tests stay on the existing lane");
	}

	[TestCase("clio/Command/InstallBundledPackageCommand.cs", "InstallBundledPackageCommand")]
	[TestCase("clio/Common/ServerReadinessWaiter.cs", "ServerReadinessWaiter")]
	[Description("A change to the install-process-builder command, or to a clio/Common service the install runs through, runs the whole ProcessDesigner category by rule 2b: no stand test names the install, the reference graph reaches those services only through other commands (the readiness wait through restart, on the existing lane), and the process-designer lane's Prepare step is the only place such a change meets the install. The synthetic tree proves the rule, not the real graph.")]
	public void Script_ShouldRunTheWholeProcessDesignerCategory_WhenTheInstallCommandChanged(string path, string typeName) {
		// Arrange
		// The synthetic tree: rule 2b does not stop the classification, so the file goes on into the reference graph,
		// and over the real product that graph is the most expensive thing this fixture can build.
		using SyntheticRepository repo = SyntheticRepository.Create();
		repo.WriteFile(path, $"public sealed class {typeName} {{ }}");
		string[] changed = [path];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: false, repo.Root);

		// Assert
		selection.GetProperty("pdMode").GetString().Should().Be("full",
			because: "the install runs before every test of that lane, so any of them can show a broken install");
		selection.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("processDesignerLane.installCommandPaths"),
			because: "the decision log must name the rule that ran the process-designer lane in full");
	}

	[Test]
	[Description("A tool file whose fixture file declares a NoEnvironment fixture next to a Creatio fixture still runs on TeamCity, because the tier is classified per fixture rather than per file (issue #1572).")]
	public void Script_ShouldKeepTeamCityRun_WhenFixtureFileMixesTiers() {
		// Arrange
		string[] changed = ["clio/Command/McpServer/Tools/EmailTemplateTool.cs"];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: false);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("subset",
			because: "EmailTemplateToolLiveE2ETests carries McpE2E.Creatio, not McpE2E.NoEnvironment, so the GitHub NoEnvironment tier does not run it and TeamCity must");
		selection.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().Contain("EmailTemplateToolLiveE2ETests",
			because: "the Creatio fixture declared in the same file as the NoEnvironment one has to stay in the TeamCity subset");
		selection.GetProperty("filter").GetString().Should().Contain("FullyQualifiedName~Clio.Mcp.E2E.EmailTemplateToolLiveE2ETests",
			because: "the filter TeamCity receives must name the Creatio fixture");
	}

	[Test]
	[Description("In a synthetic repository, the NoEnvironment verdict is read per fixture from Category attributes only: a method-level Creatio test keeps its fixture on TeamCity, a comment that mentions a tier changes nothing, a baseFilter-excluded category counts as covered, and a partial class is NoEnvironment-only only if every part is.")]
	public void Inventory_ShouldClassifyNoEnvironmentPerFixture_FromCategoryAttributesOnly() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();
		repo.WriteFile("clio.mcp.e2e/OmegaMixedE2ETests.cs",
			"/// <summary>Mentions McpE2E.Sandbox only in a comment.</summary>\n" +
			"[TestFixture]\n[Category(\"McpE2E.NoEnvironment\")]\npublic sealed class OmegaContractE2ETests {\n" +
			"\t[Test] public void Advertises() => Call(\"alpha-run\");\n}\n\n" +
			"[TestFixture]\npublic sealed class OmegaMethodTierE2ETests {\n" +
			"\t[Test, Category(\"McpE2E.NoEnvironment\")] public void Contract() => Call(\"alpha-run\");\n" +
			"\t[Test, Category(\"McpE2E.Creatio\")] public void Live() => Call(\"alpha-run\");\n}\n\n" +
			"[TestFixture]\npublic sealed class OmegaExcludedE2ETests {\n" +
			"\t[Test, Category(\"McpE2E.NoEnvironment\")] public void Contract() => Call(\"alpha-run\");\n" +
			"\t[Test]\n\t[Category(\"McpE2E.Manual\")]\n\tpublic void ManualOnly() => Call(\"alpha-run\");\n}\n\n" +
			"/// Carries no <c>[Category(\"McpE2E.NoEnvironment\")]</c> tag.\n" +
			"[TestFixture]\npublic sealed class OmegaCommentE2ETests {\n" +
			"\t// [Category(\"McpE2E.NoEnvironment\")]\n\t[Test, Category(OmegaCommentE2ETests.Live)] public void Works() => Call(\"alpha-run\");\n}\n\n" +
			"public partial class OmegaPartialE2ETests {\n" +
			"\t[Test, Category(\"McpE2E.NoEnvironment\")] public void Contract() => Call(\"alpha-run\");\n}\n\n" +
			"public partial class OmegaPartialE2ETests {\n" +
			"\t[Test] public void Bare() => Call(\"alpha-run\");\n}\n");

		// Act
		JsonElement verdicts = RunScript(ps => ps.AddParameter("Inventory"), repo.Root).GetProperty("noEnvironmentOnly");

		// Assert
		verdicts.GetProperty("OmegaContractE2ETests").GetBoolean().Should().BeTrue(
			because: "a class-level McpE2E.NoEnvironment covers every test, and a tier named only in a doc comment must not flip that");
		verdicts.GetProperty("OmegaMethodTierE2ETests").GetBoolean().Should().BeFalse(
			because: "the McpE2E.Creatio method survives the TeamCity subset filter, so skipping TeamCity would run it nowhere (review finding on PR #1679)");
		verdicts.GetProperty("OmegaExcludedE2ETests").GetBoolean().Should().BeTrue(
			because: "a McpE2E.Manual method is excluded by baseFilter, so nothing of this fixture runs on TeamCity either way");
		verdicts.GetProperty("OmegaCommentE2ETests").GetBoolean().Should().BeFalse(
			because: "a commented-out Category attribute is not a tier, and an unresolved constant reads as not NoEnvironment");
		verdicts.GetProperty("OmegaPartialE2ETests").GetBoolean().Should().BeFalse(
			because: "one part of the partial class has an untiered test, and a neighbour part must not make it look covered");
	}

	[Test]
	[Description("Every fixture the script classifies as NoEnvironment-only has, by reflection over the compiled e2e assembly, no test that survives the TeamCity subset filter, so skipping TeamCity for it never leaves a test running nowhere.")]
	public void NoEnvironmentVerdicts_ShouldAgreeWithCompiledCategories() {
		// Arrange
		JsonElement manifest = ReadManifest();
		string noEnvironment = manifest.GetProperty("noEnvironmentCategory").GetString()!;
		string[] excluded = manifest.GetProperty("baseFilter").GetString()!.Split('&')
			.Select(clause => clause.Replace("TestCategory!=", string.Empty, StringComparison.Ordinal))
			.ToArray();
		Dictionary<string, Type> compiled = GetFixtureTypes().ToDictionary(fixture => fixture.Name, StringComparer.Ordinal);
		string[] claimed = Inventory.Value.GetProperty("noEnvironmentOnly").EnumerateObject()
			.Where(verdict => verdict.Value.GetBoolean())
			.Select(verdict => verdict.Name)
			.ToArray();

		// Act
		string[] wrong = claimed
			.Where(name => !compiled.TryGetValue(name, out Type? fixture) || GetTeamCityRunnableTests(fixture, noEnvironment, excluded).Any())
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();

		// Assert
		claimed.Should().NotBeEmpty(because: "the guard is meaningless if the script classifies no fixture as NoEnvironment-only");
		wrong.Should().BeEmpty(
			because: "a fixture classified NoEnvironment-only skips TeamCity, so every one of its tests has to carry McpE2E.NoEnvironment or a category the base filter excludes");
	}

	[Test]
	[Description("Every fixture the script says has no test surviving the pull-request TeamCity filter has, by reflection over the compiled e2e assembly, no such test, so a subset of them can become mode none without skipping a test TeamCity would have run.")]
	public void TeamCitySurvivalVerdicts_ShouldAgreeWithCompiledCategories() {
		// Arrange
		JsonElement manifest = ReadManifest();
		string noEnvironment = manifest.GetProperty("noEnvironmentCategory").GetString()!;
		string[] excluded = manifest.GetProperty("baseFilter").GetString()!.Split('&')
			.Select(clause => clause.Replace("TestCategory!=", string.Empty, StringComparison.Ordinal))
			.ToArray();
		Dictionary<string, Type> compiled = GetFixtureTypes().ToDictionary(fixture => fixture.Name, StringComparer.Ordinal);
		string[] claimed = Inventory.Value.GetProperty("survivesTeamCity").EnumerateObject()
			.Where(verdict => !verdict.Value.GetBoolean())
			.Select(verdict => verdict.Name)
			.ToArray();

		// Act
		string[] wrong = claimed
			.Where(name => !compiled.TryGetValue(name, out Type? fixture) || GetTeamCityRunnableTests(fixture, noEnvironment, excluded).Any())
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();

		// Assert
		claimed.Should().NotBeEmpty(because: "the guard is meaningless if the script finds no fixture that TeamCity would run nothing of");
		wrong.Should().BeEmpty(
			because: "a subset made only of these fixtures queues no TeamCity build, so none of them may hold a test the pull-request filter keeps");
	}

	[Test]
	[Description("In a synthetic repository, the process-designer lane verdict is read per fixture from Category attributes only: a class-level or method-level ProcessDesigner test runs there, a fixture whose only ProcessDesigner test is also Manual does not, a commented-out category changes nothing, and a class-level category with no visible test counts because the inherited tests carry it.")]
	public void Inventory_ShouldClassifyTheProcessDesignerLanePerFixture_FromCategoryAttributesOnly() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();
		repo.WriteFile("clio.mcp.e2e/SigmaProcessE2ETests.cs",
			"[TestFixture]\n[Category(\"McpE2E.ProcessDesigner\")]\npublic sealed class SigmaClassE2ETests {\n" +
			"\t[Test] public void Builds() => Call(\"alpha-run\");\n}\n\n" +
			"[TestFixture]\npublic sealed class SigmaMethodE2ETests {\n" +
			"\t[Test, Category(\"McpE2E.ProcessDesigner\")] public void Builds() => Call(\"alpha-run\");\n" +
			"\t[Test] public void Plain() => Call(\"alpha-run\");\n}\n\n" +
			"[TestFixture]\npublic sealed class SigmaManualE2ETests {\n" +
			"\t[Test]\n\t[Category(\"McpE2E.ProcessDesigner\")]\n\t[Category(\"McpE2E.Manual\")]\n\tpublic void CompilesTheStand() => Call(\"alpha-run\");\n}\n\n" +
			"[TestFixture]\npublic sealed class SigmaCommentE2ETests {\n" +
			"\t// [Category(\"McpE2E.ProcessDesigner\")]\n\t[Test] public void Plain() => Call(\"alpha-run\");\n}\n\n" +
			"[TestFixture]\n[Category(\"McpE2E.ProcessDesigner\")]\npublic sealed class SigmaInheritedE2ETests : SigmaBase {\n}\n");

		// Act
		JsonElement verdicts = RunScript(ps => ps.AddParameter("Inventory"), repo.Root).GetProperty("survivesProcessDesignerLane");

		// Assert
		verdicts.GetProperty("SigmaClassE2ETests").GetBoolean().Should().BeTrue(
			because: "a class-level McpE2E.ProcessDesigner covers every test of the fixture");
		verdicts.GetProperty("SigmaMethodE2ETests").GetBoolean().Should().BeTrue(
			because: "one method-level McpE2E.ProcessDesigner test is enough for the lane to run the fixture");
		verdicts.GetProperty("SigmaManualE2ETests").GetBoolean().Should().BeFalse(
			because: "the lane's base filter excludes McpE2E.Manual, so a manual process-designer test runs on no lane automatically");
		verdicts.GetProperty("SigmaCommentE2ETests").GetBoolean().Should().BeFalse(
			because: "a commented-out Category attribute is not a category");
		verdicts.GetProperty("SigmaInheritedE2ETests").GetBoolean().Should().BeTrue(
			because: "the inherited tests carry the class-level category, so the lane runs them although this file shows none");
	}

	[Test]
	[Description("Every fixture's process-designer lane verdict agrees with reflection over the compiled e2e assembly in both directions, so a pull request never queues that lane for a fixture with nothing to run there and never leaves out a fixture that has a ProcessDesigner test.")]
	public void ProcessDesignerLaneVerdicts_ShouldAgreeWithCompiledCategories() {
		// Arrange
		JsonElement lane = ReadManifest().GetProperty("processDesignerLane");
		string category = lane.GetProperty("category").GetString()!;
		string[] excluded = lane.GetProperty("baseFilter").GetString()!.Split('&')
			.Where(clause => clause.StartsWith("TestCategory!=", StringComparison.Ordinal))
			.Select(clause => clause["TestCategory!=".Length..])
			.ToArray();
		Dictionary<string, Type> compiled = GetFixtureTypes().ToDictionary(fixture => fixture.Name, StringComparer.Ordinal);
		Dictionary<string, bool> claimed = Inventory.Value.GetProperty("survivesProcessDesignerLane").EnumerateObject()
			.ToDictionary(verdict => verdict.Name, verdict => verdict.Value.GetBoolean(), StringComparer.Ordinal);

		// Act
		string[] wrong = claimed
			.Where(verdict => compiled.TryGetValue(verdict.Key, out Type? fixture)
				&& GetProcessDesignerLaneTests(fixture, category, excluded).Any() != verdict.Value)
			.Select(verdict => $"{verdict.Key} (the script says {verdict.Value})")
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();

		// Assert
		claimed.Values.Should().Contain(true,
			because: "the guard is meaningless if the script finds no fixture for the process-designer lane");
		wrong.Should().BeEmpty(
			because: "a misjudged fixture either queues the lane to deploy a stand for nothing or, worse, never runs its ProcessDesigner tests on a pull request");
	}

	/// <summary>
	/// Test methods of the fixture whose effective categories (class and method, inherited included) contain the
	/// process-designer lane's category and none of its exclusions, i.e. the tests that lane executes.
	/// </summary>
	private static IEnumerable<string> GetProcessDesignerLaneTests(Type fixture, string category, string[] excluded) {
		HashSet<string> classCategories = fixture.GetCustomAttributes<CategoryAttribute>(inherit: true)
			.Select(attribute => attribute.Name).ToHashSet(StringComparer.Ordinal);
		return fixture.GetMethods(BindingFlags.Public | BindingFlags.Instance)
			.Where(method => method.GetCustomAttributes(inherit: true).Any(attribute => attribute is ITestBuilder or ISimpleTestBuilder))
			.Where(method => {
				HashSet<string> categories = new(classCategories, StringComparer.Ordinal);
				categories.UnionWith(method.GetCustomAttributes<CategoryAttribute>(inherit: true).Select(attribute => attribute.Name));
				return categories.Contains(category) && !categories.Overlaps(excluded);
			})
			.Select(method => method.Name);
	}

	/// <summary>
	/// Test methods of the fixture whose effective categories (class and method, inherited included) pass
	/// <c>TestCategory!=McpE2E.NoEnvironment&amp;&lt;baseFilter&gt;</c>, i.e. the tests a TeamCity subset run executes.
	/// </summary>
	private static IEnumerable<string> GetTeamCityRunnableTests(Type fixture, string noEnvironment, string[] excluded) {
		HashSet<string> classCategories = fixture.GetCustomAttributes<CategoryAttribute>(inherit: true)
			.Select(attribute => attribute.Name).ToHashSet(StringComparer.Ordinal);
		return fixture.GetMethods(BindingFlags.Public | BindingFlags.Instance)
			.Where(method => method.GetCustomAttributes(inherit: true).Any(attribute => attribute is ITestBuilder or ISimpleTestBuilder))
			.Where(method => {
				HashSet<string> categories = new(classCategories, StringComparer.Ordinal);
				categories.UnionWith(method.GetCustomAttributes<CategoryAttribute>(inherit: true).Select(attribute => attribute.Name));
				return !categories.Contains(noEnvironment) && !categories.Overlaps(excluded);
			})
			.Select(method => method.Name);
	}

	[Test]
	[Description("A full run that keeps the NoEnvironment tier sends the base filter explicitly, because the TeamCity parameter default excludes that tier.")]
	public void Script_ShouldSendTheBaseFilter_WhenFullRunKeepsNoEnvironmentTier() {
		// Arrange
		string[] changed = ["Directory.Packages.props"];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: true);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("full",
			because: "a package-version change can affect every fixture");
		selection.GetProperty("filter").GetString().Should().Be("TestCategory!=McpE2E.ProcessDesigner&TestCategory!=McpE2E.Manual",
			because: "an empty filter would hand the choice to the TeamCity default, which excludes the NoEnvironment tier this switch keeps");
	}

	[Test]
	[Description("A diff of nothing but documentation and generated help runs no e2e build at all, on either lane, because none of it is compiled into clio or read by the harness.")]
	public void Script_ShouldRunNothing_WhenOnlyDocumentationChanged() {
		// Arrange
		string[] changed = ["README.md", "clio/docs/commands/ping.md", "clio/Commands.md", "clio/help/en/ping.txt", "clio/Wiki/WikiAnchors.txt", "clio.mcp.e2e/AGENTS.md"];

		// Act
		JsonElement selection = RunSelection(changed, includeNoEnvironment: false);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("none",
			because: "no fixture can observe a change to text that is never compiled or loaded, so deploying a Creatio for it is pure waste");
		selection.GetProperty("pdMode").GetString().Should().Be("none",
			because: "the same holds for the process-designer lane, which would also deploy a Creatio and install the package for it");
		selection.GetProperty("filter").GetString().Should().BeEmpty(
			because: "mode none must not hand TeamCity any filter");
		selection.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("ignored (documentation"),
			because: "the decision log must name the rule that discarded each file");
	}

	[Test]
	[Description("A changed product file that no MCP tool, MCP resource/prompt or covered CLI verb consumes runs nothing, because no fixture in this suite executes that code.")]
	public void Script_ShouldRunNothing_WhenTheChangedCodeIsUnreachableFromTheMcpSurface() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement selection = RunSelection(["clio/Command/OrphanService.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("none",
			because: "OrphanService is named by no tool, reaches no verb a fixture spells out, and is registered nowhere, so no e2e test can show a regression in it");
		selection.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("no MCP tool, MCP resource/prompt or covered CLI verb"),
			because: "skipping the build is only defensible when the log says which reachability check came back empty");
	}

	[Test]
	[Description("In a synthetic repository, a product file is selected through the transitive consumer graph: a direct tool consumer, a consumer one hop away, a DI-registered implementation reached only through its interface, a CLI verb a fixture spells out, and an asset a tool loads by file name.")]
	public void Script_ShouldFollowTheReferenceGraph_ForProductFilesOutsideTools() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();
		string[] alphaFixtures = ["AlphaToolE2ETests", "AlphaLiteralE2ETests", "AlphaContractE2ETests", "AlphaLegacyE2ETests"];

		// Act
		JsonElement directToolConsumer = RunSelection(["clio/Command/AlphaService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement indirectConsumer = RunSelection(["clio/Command/SharedHelper.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement registeredImplementation = RunSelection(["clio/Common/BetaService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement factoryImplementation = RunSelection(["clio/Common/DeltaBackend.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement cliVerb = RunSelection(["clio/Command/GammaCommand.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement asset = RunSelection(["clio/Command/McpServer/Data/BetaRules.json"], includeNoEnvironment: false, repo.Root);
		JsonElement toolFile = RunSelection(["clio/Command/McpServer/Tools/AlphaTool.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		directToolConsumer.GetProperty("mode").GetString().Should().Be("subset",
			because: "AlphaService is named by AlphaTool.cs, so its blast radius is AlphaTool's fixtures");
		directToolConsumer.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(alphaFixtures,
			because: "AlphaTool is selected by the fixture named after it, by the ones that use its tool-name literal and by the NoEnvironment contract fixture that names its class");
		indirectConsumer.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(alphaFixtures,
			because: "SharedHelper is named by OtherCommand.cs as well, but following that consumer further reaches no other tool, so the old rule's full run was pure over-approximation");
		registeredImplementation.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["BetaToolE2ETests"],
			because: "BetaTool names only IBetaService, so the AddSingleton<IBetaService, BetaService> pair is the only edge that links the implementation to its coverage");
		factoryImplementation.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["DeltaToolE2ETests"],
			because: "DeltaBackend declares no interface, so the factory line in the composition root is the only thing that ties it to DeltaTool; without reading that line a change to it looks unreachable and skips the build entirely");
		cliVerb.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["GammaCliE2ETests"],
			because: "a command is reached by its verb string, so the fixture that spells the verb out is its only textual coverage link");
		asset.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["BetaToolE2ETests"],
			because: "an asset loaded by file name belongs to the fixtures of the tools that load it");
		toolFile.GetProperty("mode").GetString().Should().Be("subset",
			because: "a tool file resolves directly to the fixtures that reference it");
		toolFile.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(alphaFixtures,
			because: "the class identifier, the tool-name literal and the naming convention all point at the same fixtures");
	}

	[Test]
	[Description("The graph follows the references a plain identifier scan cannot see: a fully qualified type name, an extension method reached only through the type it extends, and a declaration that only looks like one because it sits inside a raw string.")]
	public void Script_ShouldFollowReferencesThatAPlainIdentifierScanMisses() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement qualified = RunSelection(["clio/Common/EpsilonService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement extensionMethod = RunSelection(["clio/Common/ZetaExtensions.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement pastARawString = RunSelection(["clio/Common/ThetaDependency.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		qualified.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["EpsilonToolE2ETests"],
			because: "EpsilonTool writes Clio.Common.EpsilonService, and a dot in front of the type name must not hide the reference or the change looks unobservable");
		extensionMethod.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["ZetaToolE2ETests"],
			because: "the call site writes value.Normalize() and never names ZetaExtensions, so the extended type is the only route from the tool to the extension");
		pastARawString.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["ThetaToolE2ETests"],
			because: "the declaration inside ThetaService's raw string must not end ThetaService's body early, or the dependency it uses after the literal loses its consumer");
	}

	[Test]
	[Description("A registration spread over several lines still links the implementation, a namespace alias still resolves the type behind it, and an extension on a type the repository does not declare runs the whole suite because its callers cannot be enumerated.")]
	public void Script_ShouldHandleMultilineRegistrations_AliasedNamespaces_AndUnboundedExtensions() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement multilineFactory = RunSelection(["clio/Common/IotaBackend.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement aliasedNamespace = RunSelection(["clio/Common/KappaService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement unboundedExtension = RunSelection(["clio/Common/LambdaExtensions.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		multilineFactory.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["IotaToolE2ETests"],
			because: "the implementation sits on a continuation line, and a rule that reads only the line with the generic argument would call the change unobservable");
		aliasedNamespace.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["KappaToolE2ETests"],
			because: "Contracts.KappaService is a reference to Clio.Common.KappaService, and an alias must resolve to the namespace behind it");
		unboundedExtension.GetProperty("mode").GetString().Should().Be("full",
			because: "an extension on string is called as value.Shorten() from anywhere, including code outside this repository, so no consumer set bounds it and skipping the build would be a guess");
	}

	[Test]
	[Description("The parser survives the C# shapes that break a line-oriented reading: a base list on the line after the declaration, a raw string delimited by four quotes whose content contains three, and a factory registration whose lambda holds a semicolon and a closing parenthesis in a literal and in a comment, and a class written inside a block comment.")]
	public void Script_ShouldParseBaseListsRawStringsAndLiteralsThatSpanOrContainDelimiters() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement baseListOnNextLine = RunSelection(["clio/Common/MuService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement longRawStringDelimiter = RunSelection(["clio/Common/NuDependency.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement semicolonInLiteral = RunSelection(["clio/Common/XiBackend.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement declarationInBlockComment = RunSelection(["clio/Common/OmicronDependency.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		baseListOnNextLine.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["MuToolE2ETests"],
			because: "clio/Common/System.cs declares its interface on the following line, so a base list read only to the end of the declaration line loses a real implementation edge");
		longRawStringDelimiter.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["NuToolE2ETests"],
			because: "a four-quote raw string ends at four quotes, and stopping at the three inside it would leave a fake declaration visible and cut NuService's body short");
		semicolonInLiteral.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["XiToolE2ETests"],
			because: "neither the semicolon nor the closing parenthesis inside the lambda's string or its comment may end the registration statement before the implementation is named");
		declarationInBlockComment.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["OmicronToolE2ETests"],
			because: "a class written inside a block comment is not a declaration, and reading it as one would end OmicronService's body before the dependency it uses");
	}

	[Test]
	[Description("The consumer closure stops at a concrete MCP tool: a registry that names every tool does not carry one tool's dependency to the others, while a tool that uses another tool, a non-tool type that calls a tool's member, and the non-tool consumers of an abstract [McpServerToolType] base still do.")]
	public void Script_ShouldStopTheClosureAtConcreteToolTypes() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement behindOneTool = RunSelection(["clio/Common/PiService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement behindAbstractBase = RunSelection(["clio/Common/UpsilonHelper.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		behindOneTool.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["PiToolE2ETests", "TauToolE2ETests", "QoppaToolE2ETests"],
			because: "PiService is used by PiTool only; ToolCatalog names PiTool and RhoTool by typeof, and walking through it made every change behind one tool reach every tool, while TauTool uses PiTool and QoppaCommand calls PiTool.Format, so both really execute the changed code");
		behindAbstractBase.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["UpsilonToolE2ETests", "KoppaToolE2ETests"],
			because: "UpsilonToolBase carries [McpServerToolType] but is abstract, so it is walked through like any base class: KoppaRunner names it without calling a member, and treating the base as a tool would have stopped the walk before KoppaTool");
	}

	[Test]
	[Description("A type name is matched case-sensitively and only in code: a local variable spelled like a type, an extension-method signature written in a comment, and a type named only in a comment add no edge, while a type named in a string literal still does.")]
	public void Script_ShouldMatchTypeNamesCaseSensitivelyAndOutsideComments() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement lowerCaseLocal = RunSelection(["clio/Common/Phi.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement extensionInComment = RunSelection(["clio/Common/PsiHelpers.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement namedInComment = RunSelection(["clio/Common/PsiDocumented.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement namedInLiteral = RunSelection(["clio/Common/PsiByName.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		lowerCaseLocal.GetProperty("mode").GetString().Should().Be("none",
			because: "ChiTool declares a local named phi, and C# does not fold case, so it does not reference the type Phi; a case-insensitive map made 2651 locals named command look like consumers of Command");
		extensionInComment.GetProperty("mode").GetString().Should().Be("none",
			because: "a comment that reads (this PsiValue ...) is not an extension method, so PsiHelpers must not inherit PsiValue's consumers");
		namedInComment.GetProperty("mode").GetString().Should().Be("none",
			because: "PsiTool names PsiDocumented only in its XML summary, which no code path follows");
		namedInLiteral.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["PsiToolE2ETests"],
			because: "a type name in a string literal can be a runtime lookup, so literals stay part of the reference scan and the selection is not narrowed by removing comments");
	}

	[Test]
	[Description("The graph links an implementation whose base list follows a multi-line primary constructor or continues on the next line, a type named through a namespace-relative qualified name, an AddHttpClient registration pair, and an implementation registered under an external service type to the types naming that service; it runs the whole suite when no type names the external service.")]
	public void Script_ShouldLinkPrimaryConstructorBaseListsRelativeNamesAndExternalServices() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement primaryConstructor = RunSelection(["clio/Common/SampiStore.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement relativeName = RunSelection(["clio/Common/Worker/HetaService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement continuedBaseList = RunSelection(["clio/Common/StigmaStore.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement httpClientPair = RunSelection(["clio/Common/DigammaClient.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement namedExternalService = RunSelection(["clio/Common/KsiProvider.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement externalService = RunSelection(["clio/Common/SanProvider.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement behindExternalService = RunSelection(["clio/Common/SanHelper.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		primaryConstructor.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["SampiToolE2ETests"],
			because: "SampiStore implements ISampiStore after a primary constructor spread over two lines, and SampiTool reaches it only through that interface");
		relativeName.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["HetaToolE2ETests"],
			because: "inside namespace Clio.Command.McpServer.Tools the name Common.Worker.HetaService resolves against the enclosing Clio, so the chain starts at a namespace segment that is not a root");
		continuedBaseList.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["StigmaToolE2ETests"],
			because: "StigmaStore names IStigmaStore on the line after the colon, and a base list read only to the end of the declaration line loses that implementation edge");
		httpClientPair.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["DigammaToolE2ETests"],
			because: "DigammaClient declares no base list, so AddHttpClient<IDigammaClient, DigammaClient>() is the only thing tying it to DigammaTool");
		namedExternalService.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["KsiToolE2ETests"],
			because: "KsiProvider is registered as IKsiExternal, which the repository does not declare, and KsiTool injects IKsiExternal - the implementation is consumed by whoever names the service, exactly as for an interface declared here");
		externalService.GetProperty("mode").GetString().Should().Be("full",
			because: "SanProvider is registered as IExternalProvider, which this repository does not declare and no type names, so nothing bounds the code that reaches it");
		externalService.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("a service this repository does not declare"),
			because: "the decision log must say why the run became full");
		behindExternalService.GetProperty("mode").GetString().Should().Be("full",
			because: "SanHelper is used only by SanProvider, so a change to it flows into every consumer of IExternalProvider; checking only the changed file's own types would call it unobservable");
	}

	[Test]
	[Description("A subset whose fixtures hold no test the TeamCity filter keeps - every test is McpE2E.ProcessDesigner, McpE2E.Manual or NoEnvironment - becomes mode none, while one surviving test anywhere in the subset keeps the build.")]
	public void Script_ShouldQueueNothing_WhenNoSelectedTestSurvivesTheTeamCityFilter() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement excludedOnly = RunSelection(["clio/Command/McpServer/Tools/OmegaTool.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement oneSurvivor = RunSelection(["clio/Command/McpServer/Tools/OmegaTool.cs", "clio/Command/McpServer/Tools/BetaTool.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		excludedOnly.GetProperty("mode").GetString().Should().Be("none",
			because: "OmegaDesignerE2ETests is McpE2E.ProcessDesigner at class level and OmegaManualE2ETests marks its only test McpE2E.Manual, so TeamCity would deploy a Creatio and execute nothing");
		excludedOnly.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("survives the TeamCity filter"),
			because: "the decision log must say why no build is queued");
		oneSurvivor.GetProperty("mode").GetString().Should().Be("subset",
			because: "BetaToolE2ETests is a Sandbox fixture, so the build has something to run");
	}

	[Test]
	[Description("A data asset runs the whole suite when any file naming it has an unknown blast radius, even when another file naming it resolved to fixtures first.")]
	public void Script_ShouldSelectFullRun_WhenOneHolderOfADataAssetIsUnclassifiable() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement selection = RunSelection(["clio/Command/McpServer/Data/AlphaRules.json"], includeNoEnvironment: false, repo.Root);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("full",
			because: "EtaLoader also reads the asset and is resolved dynamically, so its blast radius is unknown; AlphaTool resolving first must not hide that");
		selection.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("asset holder"),
			because: "the decision log must name the holder that forced the full run");
	}

	[Test]
	[Description("In a synthetic repository, a tool file that no fixture references forces a full run instead of an empty subset, a registration file does not count as a consumer, an abstract base class in a fixture file is not emitted as a fixture, and a subset becomes mode none only when every fixture is positively NoEnvironment-only and that tier is not kept on TeamCity.")]
	public void Script_ShouldForceFullRun_WhenToolFileSelectsNoFixture_AndSkipAbstractBases() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement unreferencedTool = RunSelection(["clio/Command/McpServer/Tools/LonelyTool.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement registeredOnly = RunSelection(["clio/Command/RegisteredOnlyService.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement fixtureFile = RunSelection(["clio.mcp.e2e/AlphaToolE2ETests.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement noEnvironmentOnly = RunSelection(["clio.mcp.e2e/AlphaContractE2ETests.cs"], includeNoEnvironment: false, repo.Root);
		JsonElement noEnvironmentKept = RunSelection(["clio.mcp.e2e/AlphaContractE2ETests.cs"], includeNoEnvironment: true, repo.Root);
		JsonElement untieredOnly = RunSelection(["clio.mcp.e2e/AlphaLegacyE2ETests.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		unreferencedTool.GetProperty("mode").GetString().Should().Be("full",
			because: "a tool without fixtures must not shrink the run to nothing");
		unreferencedTool.GetProperty("decisions").EnumerateArray().Select(d => d.GetString()).Should().Contain(d => d!.Contains("selects no fixture"),
			because: "the decision log must say why the run became full");
		registeredOnly.GetProperty("mode").GetString().Should().Be("none",
			because: "a type only the composition root mentions, with no interface registration pointing at it, is consumed by nothing this suite executes");
		fixtureFile.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().BeEquivalentTo(["AlphaToolE2ETests"],
			because: "the abstract AlphaFixtureBase declared in the same file is not a runnable fixture and must not enter the filter");
		noEnvironmentOnly.GetProperty("mode").GetString().Should().Be("none",
			because: "a subset made only of NoEnvironment fixtures has nothing left to run once that tier is excluded, and queuing a Creatio deploy for zero tests is waste");
		noEnvironmentOnly.GetProperty("filter").GetString().Should().BeEmpty(
			because: "mode none must not hand TeamCity any filter");
		noEnvironmentKept.GetProperty("mode").GetString().Should().Be("subset",
			because: "when the NoEnvironment tier stays on TeamCity the same fixture is a normal subset");
		untieredOnly.GetProperty("mode").GetString().Should().Be("subset",
			because: "a fixture with no McpE2E.* tier runs on TeamCity under the base filter and nowhere on GitHub, so the absence of a Sandbox marker must never be read as NoEnvironment coverage (review finding on PR #1571)");
	}

	[Test]
	[Description("After the script blanks comments and literals, no quote or comment marker is left anywhere under clio/, so a literal form the lexer does not know cannot silently corrupt the structural parse.")]
	public void Lexer_ShouldLeaveNoLiteralOrCommentResidue() {
		// Arrange
		string[] residue = Inventory.Value.GetProperty("lexerResidue").EnumerateArray().Select(f => f.GetString()!).ToArray();

		// Act
		string[] offenders = residue.OrderBy(f => f, StringComparer.Ordinal).Take(10).ToArray();

		// Assert
		offenders.Should().BeEmpty(
			because: "structure - declarations, base lists, the parentheses of a registration call - is parsed on the blanked text, so a string or comment form the lexer misses leaves a bracket or a quote behind and can end a type body or a registration statement early; that narrows the selection, which is the direction that loses a test. Interpolated raw strings ($\"\"\") and interpolated verbatim strings with a quote inside a hole are the forms that already did it");
	}

	[Test]
	[Description("The set of product files no fixture can observe matches the list pinned in the repository, so a file drifting into or out of that set is a reviewable diff rather than a silent change to what runs.")]
	public void UnreachableProductFiles_ShouldMatchThePinnedList() {
		// Arrange
		string[] pinned = File.ReadAllLines(UnreachablePinPath)
			.Where(line => !line.StartsWith('#') && !string.IsNullOrWhiteSpace(line))
			.ToArray();
		string[] computed = Inventory.Value.GetProperty("unreachableProductFiles").EnumerateArray().Select(p => p.GetString()!).ToArray();

		// Act
		string[] newlyUnreachable = computed.Except(pinned, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
		string[] noLongerUnreachable = pinned.Except(computed, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();

		// Assert
		pinned.Should().NotBeEmpty(because: "the pinned list is the record of what the detector is allowed to skip a build for");
		newlyUnreachable.Should().BeEmpty(
			because: "a pull request touching only these files queues no e2e build, so adding a file here is a claim that no fixture covers it and has to be reviewed, not discovered later; refresh the list with Select-McpE2eTestFilter.ps1 -Inventory once you agree");
		noLongerUnreachable.Should().BeEmpty(
			because: "a file that became reachable must leave the list, or the pin keeps asserting something that stopped being true");
	}

	[Test]
	[Description("Every MCP tool that declares a tool name has at least one fixture, or is listed as a known gap, so the detector never selects an empty subset for a tool and no tool quietly ships without e2e coverage.")]
	public void ToolsWithoutFixtures_ShouldMatchTheDeclaredGaps() {
		// Arrange
		HashSet<string> declaredGaps = ReadManifest().GetProperty("toolsWithoutFixtures").EnumerateArray()
			.Select(t => t.GetString()!).ToHashSet(StringComparer.Ordinal);
		string[] uncovered = Inventory.Value.GetProperty("uncoveredTools").EnumerateArray().Select(t => t.GetString()!).ToArray();

		// Act
		string[] undeclared = uncovered.Except(declaredGaps, StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();
		string[] stale = declaredGaps.Except(uncovered, StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();

		// Assert
		undeclared.Should().BeEmpty(
			because: "a tool no fixture references forces the whole suite to run for every change to it; add the fixture, or record the gap in toolsWithoutFixtures so it is visible");
		stale.Should().BeEmpty(
			because: "a declared gap that has fixtures now is dead configuration and hides the next real gap");
	}

	[Test]
	[Description("Every MCP resource and prompt file either selects a fixture or is listed as a known gap, so the full run each uncovered one forces is a recorded coverage gap rather than an unexplained cost.")]
	public void EntryPointsWithoutFixtures_ShouldMatchTheDeclaredGaps() {
		// Arrange
		HashSet<string> declaredGaps = ReadManifest().GetProperty("entryPointsWithoutFixtures").EnumerateArray()
			.Select(t => t.GetString()!).ToHashSet(StringComparer.Ordinal);
		string[] uncovered = Inventory.Value.GetProperty("uncoveredEntryPoints").EnumerateArray().Select(t => t.GetString()!).ToArray();

		// Act
		string[] undeclared = uncovered.Except(declaredGaps, StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();
		string[] stale = declaredGaps.Except(uncovered, StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();

		// Assert
		undeclared.Should().BeEmpty(
			because: "an MCP resource or prompt no fixture names forces the whole suite to run for every change to it, exactly as an uncovered tool does; add the fixture, or record the gap in entryPointsWithoutFixtures so it is as visible as a tool gap");
		stale.Should().BeEmpty(
			because: "a declared gap that has fixtures now is dead configuration and hides the next real gap");
	}

	[Test]
	[Description("A service reached only THROUGH an MCP resource selects that resource's fixtures instead of resolving to none: the resource is an entry point wherever it appears in the closure, not only when it is the changed file.")]
	public void Script_ShouldSelectResourceFixtures_WhenAServiceIsReachedOnlyThroughAnMcpResource() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();

		// Act
		JsonElement selection = RunSelection(["clio/Command/SigmaService.cs"], includeNoEnvironment: false, repo.Root);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("subset",
			because: "SigmaService has a fixture that observes it through SigmaResource, so the change is not unobservable; reading the closure as 'no tool consumes it' would skip the build for a covered file");
		selection.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().Contain("SigmaResourceE2ETests",
			because: "the fixture spells the resource's URI template, which is how a fixture names a resource the way it names a tool");
	}

	[Test]
	[Description("A composition-root diff made only of registration statements narrows to the fixtures of the registered types.")]
	public void Registration_ShouldSelectSubset_WhenTheDiffIsOnlyRegistrationStatements() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();
		string baseRef = repo.InitializeGit();
		string module = repo.ReadFile("clio/BindingsModule.cs")
			.Replace("\t_ = typeof(RegisteredOnlyService);", "\t_ = typeof(RegisteredOnlyService);\n\tservices.AddSingleton<AlphaService>();");

		// Act
		repo.CommitChange("clio/BindingsModule.cs", module, "register AlphaService");
		JsonElement selection = RunSelectionWithDiff(["clio/BindingsModule.cs"], baseRef, repo.Root);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("subset",
			because: "a diff of nothing but registration statements changes what the registered type's consumers resolve and nothing else, which is the entire premise of narrowing a composition root");
		selection.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()).Should().Contain("AlphaToolE2ETests",
			because: "AlphaService is consumed by AlphaTool, so the fixtures of that tool are exactly the blast radius of registering it");
	}

	[Test]
	[Description("One non-registration line anywhere in the composition-root diff forces the whole suite.")]
	public void Registration_ShouldSelectFullRun_WhenOneChangedLineIsNotARegistration() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();
		string baseRef = repo.InitializeGit();
		string module = repo.ReadFile("clio/BindingsModule.cs")
			.Replace("\t_ = typeof(RegisteredOnlyService);",
				"\t_ = typeof(RegisteredOnlyService);\n\tservices.AddSingleton<AlphaService>();\n\tConfigureEverything();");

		// Act
		repo.CommitChange("clio/BindingsModule.cs", module, "register AlphaService and reconfigure");
		JsonElement selection = RunSelectionWithDiff(["clio/BindingsModule.cs"], baseRef, repo.Root);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("full",
			because: "any line that is not a registration statement can change resolution globally, and the rule has no way to bound it - a subset here would be a guess");
	}

	[Test]
	[Description("A composition-root diff that names no type the graph knows forces the whole suite rather than selecting nothing.")]
	public void Registration_ShouldSelectFullRun_WhenNoKnownTypeIsOnTheChangedLines() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();
		string baseRef = repo.InitializeGit();
		string module = repo.ReadFile("clio/BindingsModule.cs")
			.Replace("\t_ = typeof(RegisteredOnlyService);", "\t_ = typeof(RegisteredOnlyService);\n\t// re-ordered\n\t{\n\t}");

		// Act
		repo.CommitChange("clio/BindingsModule.cs", module, "braces and a comment only");
		JsonElement selection = RunSelectionWithDiff(["clio/BindingsModule.cs"], baseRef, repo.Root);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("full",
			because: "punctuation and comments pass the registration-statement test but name nothing, so the rule has no registered type to bound the change by and must not read that as an empty blast radius");
	}

	[Test]
	[Description("Registering a type whose own classification is a full run escalates the registration file to a full run too.")]
	public void Registration_ShouldSelectFullRun_WhenTheRegisteredTypeItselfForcesOne() {
		// Arrange
		using SyntheticRepository repo = SyntheticRepository.Create();
		string baseRef = repo.InitializeGit();
		string module = repo.ReadFile("clio/BindingsModule.cs")
			.Replace("\t_ = typeof(RegisteredOnlyService);", "\t_ = typeof(RegisteredOnlyService);\n\tservices.AddSingleton<LonelyTool>();");

		// Act
		repo.CommitChange("clio/BindingsModule.cs", module, "register LonelyTool");
		JsonElement selection = RunSelectionWithDiff(["clio/BindingsModule.cs"], baseRef, repo.Root);

		// Assert
		selection.GetProperty("mode").GetString().Should().Be("full",
			because: "LonelyTool is a tool no fixture names, so changing what it resolves cannot be covered by any subset; the escalation has to travel from the registered type back to the registration file");
	}

	private static JsonElement RunSelectionWithDiff(string[] changedFiles, string baseRef, string repositoryRoot) =>
		RunScript(powerShell => {
			powerShell.AddParameter("ChangedFiles", changedFiles);
			powerShell.AddParameter("BaseRef", baseRef);
			powerShell.AddParameter("HeadRef", "HEAD");
		}, repositoryRoot);

	private static JsonElement RunSelection(string[] changedFiles, bool includeNoEnvironment, string? repositoryRoot = null) =>
		RunScript(powerShell => {
			powerShell.AddParameter("ChangedFiles", changedFiles);
			if (includeNoEnvironment) {
				powerShell.AddParameter("IncludeNoEnvironment");
			}
		}, repositoryRoot);

	private static JsonElement RunScript(Action<PowerShell> configure, string? repositoryRoot = null) {
		using PowerShell powerShell = PowerShell.Create();
		powerShell.AddScript(File.ReadAllText(ScriptPath)).AddParameter("RepositoryRoot", repositoryRoot ?? RepositoryRoot);
		configure(powerShell);
		string output = string.Join(Environment.NewLine, powerShell.Invoke().Select(value => value.ToString()));
		if (powerShell.HadErrors) {
			string errors = string.Join(Environment.NewLine, powerShell.Streams.Error.Select(error => error.ToString()));
			throw new InvalidOperationException($"Select-McpE2eTestFilter.ps1 failed: {errors}");
		}
		return JsonDocument.Parse(output).RootElement.Clone();
	}

	private static JsonElement ReadManifest() => JsonDocument.Parse(File.ReadAllText(ManifestPath)).RootElement.Clone();

	private static HashSet<string> GetManifestFixtureNames(JsonElement manifest) =>
		manifest.GetProperty("fullRunOnlyFixtures").EnumerateArray().Select(f => f.GetString()!)
			.Concat(manifest.GetProperty("explicitMappings").EnumerateArray()
				.SelectMany(mapping => mapping.GetProperty("fixtures").EnumerateArray().Select(f => f.GetString()!)))
			.ToHashSet(StringComparer.Ordinal);

	private static HashSet<string> GetInventoryFixtureNames() =>
		Inventory.Value.GetProperty("fixtures").EnumerateObject()
			.SelectMany(file => file.Value.EnumerateArray().Select(name => name.GetString()!))
			.ToHashSet(StringComparer.Ordinal);

	private static IReadOnlyList<Type> GetFixtureTypes() =>
		typeof(ExperimentalToolE2ETests).Assembly.GetTypes()
			.Where(type => type.IsClass && !type.IsAbstract && !type.IsNested)
			.Where(type => type.Namespace == "Clio.Mcp.E2E")
			.Where(type => type.GetCustomAttributes<TestFixtureAttribute>(inherit: true).Any()
				|| type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
					.Any(method => method.GetCustomAttributes<TestAttribute>().Any() || method.GetCustomAttributes<TestCaseAttribute>().Any()))
			.OrderBy(type => type.FullName, StringComparer.Ordinal)
			.ToArray();

	/// <summary>
	/// Class-level categories only: Manual, LocalOnly and Unit are always declared on the class in this
	/// suite (see <see cref="McpFixturePolicyTests"/>), and a method-level exemption would let one tagged
	/// method exempt a whole fixture from the reachability requirement.
	/// </summary>
	private static bool HasClassCategory(Type fixture, string category) =>
		fixture.GetCustomAttributes<CategoryAttribute>(inherit: true).Any(attribute => attribute.Name == category);

	private static bool IsDeclaredUnderSupport(string fixtureName) =>
		Directory.Exists(SupportDirectory) && Directory.EnumerateFiles(SupportDirectory, "*.cs", SearchOption.AllDirectories)
			.Any(path => Regex.IsMatch(File.ReadAllText(path), $@"\bclass\s+{Regex.Escape(fixtureName)}\b"));

	private static string[] ReadTriggerPaths() {
		Dictionary<object, object> workflow = ReadWorkflow(TriggerWorkflowPath);
		Dictionary<object, object> on = GetMap(workflow, "on");
		Dictionary<object, object> pullRequest = GetMap(on, "pull_request");
		return ((List<object>)pullRequest["paths"]).Select(path => path.ToString()!).ToArray();
	}

	private static Dictionary<object, object> ReadWorkflowJobs(string path) => GetMap(ReadWorkflow(path), "jobs");

	private static Dictionary<object, object> ReadWorkflow(string path) {
		IDeserializer deserializer = new DeserializerBuilder().Build();
		return deserializer.Deserialize<Dictionary<object, object>>(File.ReadAllText(path));
	}

	private static Dictionary<object, object> GetMap(Dictionary<object, object> parent, string key) =>
		(Dictionary<object, object>)parent[key];

	private static List<Dictionary<object, object>> GetSteps(Dictionary<object, object> job) =>
		((List<object>)job["steps"]).Cast<Dictionary<object, object>>().ToList();

	/// <summary>The environment of a queue job's step <c>id: queue</c>, where the lane-specific values live.</summary>
	private static Dictionary<object, object> GetQueueStepEnvironment(Dictionary<object, object> job) =>
		(Dictionary<object, object>)GetSteps(job)
			.Single(step => step.TryGetValue("id", out object? id) && id?.ToString() == "queue")["env"];

	private static string GetSourceDirectory([CallerFilePath] string sourcePath = "") =>
		Path.GetDirectoryName(sourcePath)!;

	private static string FindRepositoryRoot(params string[] startPaths) {
		foreach (string startPath in startPaths) {
			DirectoryInfo? candidate = new(Path.GetFullPath(startPath));
			while (candidate is not null) {
				bool hasScript = File.Exists(Path.Combine(candidate.FullName, ".github", "scripts", "Select-McpE2eTestFilter.ps1"));
				bool hasTestProject = File.Exists(Path.Combine(candidate.FullName, "clio.tests", "clio.tests.csproj"));
				if (hasScript && hasTestProject) {
					return candidate.FullName;
				}
				candidate = candidate.Parent;
			}
		}
		throw new DirectoryNotFoundException("Could not locate the Clio repository root from the current or test-output directory.");
	}

	/// <summary>
	/// A minimal repository layout the selection script can run against, with the real manifest copied in,
	/// so each rule is tested on known inputs rather than on whatever the live tree happens to contain.
	/// </summary>
	private sealed class SyntheticRepository : IDisposable {

		public string Root { get; }

		private SyntheticRepository(string root) => Root = root;

		/// <summary>
		/// Turns the layout into a one-commit git repository and returns that commit's sha, so a test
		/// can hand the selection script a REAL <c>BaseRef</c>. Everything the registration rule does
		/// beyond the degenerate "no diff available" branch runs `git diff` against it, so without a
		/// repository here those branches cannot be exercised at all.
		/// </summary>
		public string InitializeGit() {
			Git("init", "--quiet", "--initial-branch=main");
			Git("config", "user.email", "selection-guard@example.invalid");
			Git("config", "user.name", "Selection Guard");
			Git("config", "commit.gpgsign", "false");
			// Git for Windows installs core.autocrlf=true in its SYSTEM config, so without this
			// every one of these LF-written files makes `git add -A` print a "LF will be replaced
			// by CRLF" warning. That is thousands of bytes of stderr for a repository this size,
			// which is what used to fill the pipe. The environment is neutralised in Git() as
			// well; this line keeps the repository itself correct for anyone reading it.
			Git("config", "core.autocrlf", "false");
			return CommitAll("base");
		}

		/// <summary>Replaces one file and commits, returning the new commit's sha.</summary>
		public string CommitChange(string relative, string content, string message) {
			string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
			return CommitAll(message);
		}

		/// <summary>Adds or replaces one file in the layout without committing.</summary>
		public void WriteFile(string relative, string content) {
			string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
		}

		public string ReadFile(string relative) =>
			File.ReadAllText(Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)));

		private string CommitAll(string message) {
			Git("add", "-A");
			Git("commit", "--quiet", "--no-verify", "-m", message);
			return Git("rev-parse", "HEAD").Trim();
		}

		/// <summary>
		/// Resolved from PATH rather than left as the bare name "git": a bare-name launch searches the test
		/// host's own directory first, and a git-named file there (clio.process.fixture's apphost used to be
		/// copied in without its git.dll) wins over the real Git. TestOutputDirectoryTests keeps that directory
		/// clear; this stays as defence in depth.
		/// </summary>
		private static readonly string GitExecutable = FindGit();

		private static string FindGit() {
			string fileName = OperatingSystem.IsWindows() ? "git.exe" : "git";
			foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
				.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				string candidate = Path.Combine(directory, fileName);
				if (File.Exists(candidate)) {
					return candidate;
				}
			}
			throw new InvalidOperationException("git was not found on PATH; the registration-diff cases need it.");
		}

		private string Git(params string[] arguments) {
			ProcessStartInfo startInfo = new(GitExecutable) {
				WorkingDirectory = Root,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false
			};
			// The system and global git configuration belong to whoever runs the suite, and this
			// repository must behave identically everywhere. core.autocrlf is the setting that
			// broke it on Windows; core.hooksPath, init.defaultBranch and commit.gpgsign are the
			// same class of hazard. GIT_CONFIG_GLOBAL points at a path that is never created.
			startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
			startInfo.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(Root, ".gitconfig-absent");
			foreach (string argument in arguments) {
				startInfo.ArgumentList.Add(argument);
			}
			using Process process = Process.Start(startInfo)!;
			// Both pipes are drained concurrently. Reading them one after the other deadlocks: git
			// blocks writing once the pipe it is NOT being read from fills (~4 KB) while the parent
			// sits in ReadToEnd on the other one, so neither side moves and WaitForExit is never
			// reached. `git add -A` reaches that volume on Windows unaided - Git for Windows ships
			// core.autocrlf=true in its system config and this tree is written with LF, so every
			// file adds a "LF will be replaced by CRLF" line to stderr.
			Task<string> standardErrorTask = process.StandardError.ReadToEndAsync();
			string standardOutput = process.StandardOutput.ReadToEnd();
			string standardError = standardErrorTask.GetAwaiter().GetResult();
			process.WaitForExit();
			if (process.ExitCode != 0) {
				throw new InvalidOperationException(
					$"git {string.Join(' ', arguments)} failed ({process.ExitCode}): {standardError}{standardOutput}");
			}
			return standardOutput;
		}

		public static SyntheticRepository Create() {
			string root = Path.Combine(Path.GetTempPath(), "clio-selection-" + Guid.NewGuid().ToString("N"));
			void Write(string relative, string content) {
				string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				File.WriteAllText(path, content);
			}
			Write("clio.mcp.e2e/TestSelection/mcp-e2e-selection.json", File.ReadAllText(ManifestPath));
			Write("clio/Command/McpServer/Tools/BaseTool.cs", "public abstract class BaseTool { }");
			Write("clio/Command/McpServer/Tools/AlphaTool.cs",
				"public sealed class AlphaTool : BaseTool {\n\tinternal const string ToolName = \"alpha-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(AlphaService service, SharedHelper helper) { Load(\"AlphaRules.json\"); }\n}");
			Write("clio/Command/McpServer/Tools/LonelyTool.cs",
				"public sealed class LonelyTool : BaseTool {\n\t[McpServerTool(Name = \"lonely-run\")]\n\tpublic void Run() { }\n}");
			Write("clio/Command/AlphaService.cs", "public sealed class AlphaService { }");
			Write("clio/Command/SharedHelper.cs", "public sealed class SharedHelper { }");
			Write("clio/Command/OtherCommand.cs", "public sealed class OtherCommand { private readonly SharedHelper _helper; }");
			Write("clio/Command/OrphanService.cs", "public sealed class OrphanService { }");
			Write("clio/Command/RegisteredOnlyService.cs", "public sealed class RegisteredOnlyService { }");
			// BetaTool depends on the interface and never spells the implementation out; only the
			// registration pair links them, which is the edge plain name matching cannot see.
			Write("clio/Command/McpServer/Tools/BetaTool.cs",
				"public sealed class BetaTool : BaseTool {\n\tinternal const string ToolName = \"beta-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IBetaService service) { Load(\"BetaRules.json\"); }\n}");
			Write("clio/Common/IBetaService.cs", "public interface IBetaService { }");
			Write("clio/Common/BetaService.cs", "public sealed class BetaService : IBetaService { }");
			// Registered through a factory. DeltaBackend declares no base list, so the
			// implementation-to-interface edge cannot reach it and the factory line is the only
			// thing tying it to the tool - the form 31 registrations in the real BindingsModule use.
			Write("clio/Command/McpServer/Tools/DeltaTool.cs",
				"public sealed class DeltaTool : BaseTool {\n\tinternal const string ToolName = \"delta-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IDeltaService service) { }\n}");
			Write("clio/Common/IDeltaService.cs", "public interface IDeltaService { }");
			Write("clio/Common/DeltaAdapter.cs", "public sealed class DeltaAdapter : IDeltaService { }");
			Write("clio/Common/DeltaBackend.cs", "public sealed class DeltaBackend { }");
			// A CLI command reached by its verb string, the way the harness runs the executable.
			Write("clio/Command/GammaCommand.cs",
				"[Verb(\"gamma-run\")]\npublic sealed class GammaOptions { }\npublic sealed class GammaCommand { }");
			// An asset the tool loads by file name rather than by type reference.
			Write("clio/Command/McpServer/Data/AlphaRules.json", "{ }");
			Write("clio/Command/McpServer/Data/BetaRules.json", "{ }");
			// EpsilonTool names its dependency fully qualified, so the dot in front of the type hides
			// it from the plain identifier scan; 1247 references in the real tree are written this way.
			Write("clio/Command/McpServer/Tools/EpsilonTool.cs",
				"namespace Clio.Command.McpServer.Tools;\npublic sealed class EpsilonTool : BaseTool {\n" +
				"\tinternal const string ToolName = \"epsilon-run\";\n\t[McpServerTool(Name = ToolName)]\n" +
				"\tpublic void Run() { var x = new Clio.Common.EpsilonService(); }\n}");
			Write("clio/Common/EpsilonService.cs", "namespace Clio.Common;\npublic sealed class EpsilonService { }");
			// ZetaExtensions is named by nobody: the call site writes value.Normalize() and reaches it
			// only through the type it extends.
			Write("clio/Command/McpServer/Tools/ZetaTool.cs",
				"public sealed class ZetaTool : BaseTool {\n\tinternal const string ToolName = \"zeta-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(ZetaValue value) { value.Normalize(); }\n}");
			Write("clio/Common/ZetaValue.cs", "public sealed class ZetaValue { }");
			Write("clio/Common/ZetaExtensions.cs",
				"public static class ZetaExtensions {\n\tpublic static int Normalize(this ZetaValue value) => 1;\n}");
			// A second holder of AlphaRules.json whose own blast radius is unknown.
			Write("clio/Command/McpServer/Tools/EtaLoader.cs",
				"[ResolvedDynamically]\npublic sealed class EtaLoader {\n\tpublic void Load() { Read(\"AlphaRules.json\"); }\n}");
			// A raw string whose contents look like a top-level declaration.
			Write("clio/Common/ThetaService.cs",
				"public sealed class ThetaService {\n\tconst string Sample = \"\"\"\npublic class FakeDeclaration { }\n\"\"\";\n" +
				"\tpublic void Use(ThetaDependency dependency) { }\n}");
			Write("clio/Command/McpServer/Tools/ThetaTool.cs",
				"public sealed class ThetaTool : BaseTool {\n\tinternal const string ToolName = \"theta-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(ThetaService service) { }\n}");
			Write("clio/Common/ThetaDependency.cs", "public sealed class ThetaDependency { }");
			// The implementation sits on a continuation line of the registration statement.
			Write("clio/Command/McpServer/Tools/IotaTool.cs",
				"public sealed class IotaTool : BaseTool {\n\tinternal const string ToolName = \"iota-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IIotaService service) { }\n}");
			Write("clio/Common/IIotaService.cs", "public interface IIotaService { }");
			Write("clio/Common/IotaBackend.cs", "public sealed class IotaBackend { }");
			// Reached only through a namespace alias.
			Write("clio/Command/McpServer/Tools/KappaTool.cs",
				"namespace Clio.Command.McpServer.Tools;\nusing Contracts = Clio.Common;\n" +
				"public sealed class KappaTool : BaseTool {\n\tinternal const string ToolName = \"kappa-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run() { var x = new Contracts.KappaService(); }\n}");
			Write("clio/Common/KappaService.cs", "namespace Clio.Common;\npublic sealed class KappaService { }");
			// An extension on a type this repository does not declare: its callers cannot be listed.
			Write("clio/Common/LambdaExtensions.cs",
				"public static class LambdaExtensions {\n\tpublic static int Shorten(this string value) => 1;\n}");
			// The base list starts on the line after the declaration, as clio/Common/System.cs does.
			Write("clio/Command/McpServer/Tools/MuTool.cs",
				"public sealed class MuTool : BaseTool {\n\tinternal const string ToolName = \"mu-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IMuService service) { }\n}");
			Write("clio/Common/IMuService.cs", "public interface IMuService { }");
			Write("clio/Common/MuService.cs", "public sealed class MuService\n\t: IMuService\n{\n}");
			// A raw string with four quotes wrapping content that itself contains three.
			Write("clio/Common/NuService.cs",
				"public sealed class NuService {\n\tconst string Sample = \"\"\"\"\ncontains \"\"\" inside\n" +
				"public class NuFakeDeclaration { }\n\"\"\"\";\n\tpublic void Use(NuDependency dependency) { }\n}");
			Write("clio/Common/NuDependency.cs", "public sealed class NuDependency { }");
			Write("clio/Common/OmicronService.cs",
				"public sealed class OmicronService {\n\t/*\npublic class OmicronFakeDeclaration { }\n\t*/\n" +
				"\tpublic void Use(OmicronDependency dependency) { }\n}");
			Write("clio/Common/OmicronDependency.cs", "public sealed class OmicronDependency { }");
			Write("clio/Command/McpServer/Tools/OmicronTool.cs",
				"public sealed class OmicronTool : BaseTool {\n\tinternal const string ToolName = \"omicron-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(OmicronService service) { }\n}");
			Write("clio/Command/McpServer/Tools/NuTool.cs",
				"public sealed class NuTool : BaseTool {\n\tinternal const string ToolName = \"nu-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(NuService service) { }\n}");
			// A factory whose lambda body contains a string literal with a semicolon in it.
			Write("clio/Command/McpServer/Tools/XiTool.cs",
				"public sealed class XiTool : BaseTool {\n\tinternal const string ToolName = \"xi-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IXiService service) { }\n}");
			Write("clio/Common/IXiService.cs", "public interface IXiService { }");
			Write("clio/Common/XiBackend.cs", "public sealed class XiBackend { }");
			// A registry that names tools by typeof, the shape of ToolContractCatalog and McpCoreToolProfile.
			// RhoTool consumes it, so walking through it would carry PiTool's dependency to RhoTool.
			Write("clio/Common/PiService.cs", "public sealed class PiService { }");
			Write("clio/Command/McpServer/Tools/PiTool.cs",
				"public sealed class PiTool : BaseTool {\n\tinternal const string ToolName = \"pi-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(PiService service) { }\n}");
			Write("clio/Command/McpServer/ToolCatalog.cs",
				"public static class ToolCatalog {\n\tpublic static readonly object[] All = { typeof(PiTool), typeof(RhoTool) };\n}");
			Write("clio/Command/McpServer/Tools/RhoTool.cs",
				"public sealed class RhoTool : BaseTool {\n\tinternal const string ToolName = \"rho-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic object Run() => ToolCatalog.All;\n}");
			Write("clio/Command/McpServer/Tools/TauTool.cs",
				"public sealed class TauTool : BaseTool {\n\tinternal const string ToolName = \"tau-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(PiTool inner) { }\n}");
			// An abstract base carrying [McpServerToolType], the shape of BaseTool<T>.
			Write("clio/Common/UpsilonHelper.cs", "public sealed class UpsilonHelper { }");
			Write("clio/Command/McpServer/Tools/UpsilonToolBase.cs",
				"[McpServerToolType]\npublic abstract class UpsilonToolBase {\n\tprotected void Use(UpsilonHelper helper) { }\n}");
			Write("clio/Command/McpServer/Tools/UpsilonTool.cs",
				"public sealed class UpsilonTool : UpsilonToolBase {\n\tinternal const string ToolName = \"upsilon-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run() { }\n}");
			// Names that only look like references: a lower-case local, and types spelled in comments.
			Write("clio/Common/Phi.cs", "public sealed class Phi { }");
			Write("clio/Command/McpServer/Tools/ChiTool.cs",
				"public sealed class ChiTool : BaseTool {\n\tinternal const string ToolName = \"chi-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run() { var phi = 1; }\n}");
			Write("clio/Common/PsiValue.cs", "public sealed class PsiValue { }");
			Write("clio/Common/PsiHelpers.cs",
				"public static class PsiHelpers {\n\t// Not an extension: (this PsiValue value) is only prose.\n\tpublic static int Count() => 1;\n}");
			Write("clio/Common/PsiDocumented.cs", "public sealed class PsiDocumented { }");
			Write("clio/Common/PsiByName.cs", "public sealed class PsiByName { }");
			Write("clio/Command/McpServer/Tools/PsiTool.cs",
				"/// <summary>Formats like <c>PsiDocumented</c> does.</summary>\npublic sealed class PsiTool : BaseTool {\n" +
				"\tinternal const string ToolName = \"psi-run\";\n\t[McpServerTool(Name = ToolName)]\n" +
				"\tpublic void Run(PsiValue value) { Resolve(\"PsiByName\"); }\n}");
			// A primary constructor spread over two lines before the base list.
			Write("clio/Common/ISampiStore.cs", "public interface ISampiStore { }");
			Write("clio/Common/SampiStore.cs", "public sealed class SampiStore(\n\tPsiValue value)\n\t: ISampiStore {\n}");
			Write("clio/Command/McpServer/Tools/SampiTool.cs",
				"public sealed class SampiTool : BaseTool {\n\tinternal const string ToolName = \"sampi-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(ISampiStore store) { }\n}");
			// A qualified name that starts at a non-root segment of the enclosing namespace.
			Write("clio/Common/Worker/HetaService.cs", "namespace Clio.Common.Worker;\npublic sealed class HetaService { }");
			Write("clio/Command/McpServer/Tools/HetaTool.cs",
				"namespace Clio.Command.McpServer.Tools;\npublic sealed class HetaTool : BaseTool {\n" +
				"\tinternal const string ToolName = \"heta-run\";\n\t[McpServerTool(Name = ToolName)]\n" +
				"\tpublic void Run() { var x = new Common.Worker.HetaService(); }\n}");
			// Registered under a service type declared outside the repository, like IDataProvider:
			// SanProvider's service is named by nobody, KsiProvider's by KsiTool.
			Write("clio/Common/SanProvider.cs", "public sealed class SanProvider : IExternalProvider {\n\tpublic void Use(SanHelper helper) { }\n}");
			Write("clio/Common/SanHelper.cs", "public sealed class SanHelper { }");
			Write("clio/Common/KsiProvider.cs", "public sealed class KsiProvider : IKsiExternal { }");
			Write("clio/Command/McpServer/Tools/KsiTool.cs",
				"public sealed class KsiTool : BaseTool {\n\tinternal const string ToolName = \"ksi-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IKsiExternal provider) { }\n}");
			// A base list continued on the line after the colon.
			Write("clio/Common/IStigmaStore.cs", "public interface IStigmaStore { }");
			Write("clio/Common/StigmaStore.cs", "public sealed class StigmaStore : IDisposable,\n\tIStigmaStore {\n}");
			Write("clio/Command/McpServer/Tools/StigmaTool.cs",
				"public sealed class StigmaTool : BaseTool {\n\tinternal const string ToolName = \"stigma-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IStigmaStore store) { }\n}");
			// Linked only by an AddHttpClient<TService, TImplementation>() pair.
			Write("clio/Common/IDigammaClient.cs", "public interface IDigammaClient { }");
			Write("clio/Common/DigammaClient.cs", "public sealed class DigammaClient { }");
			Write("clio/Command/McpServer/Tools/DigammaTool.cs",
				"public sealed class DigammaTool : BaseTool {\n\tinternal const string ToolName = \"digamma-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(IDigammaClient client) { }\n}");
			// A non-tool type that calls a member of a tool, the shape of ComponentInfoCommand.
			Write("clio/Command/QoppaCommand.cs", "public sealed class QoppaCommand {\n\tpublic string Run() => PiTool.Format(1);\n}");
			Write("clio/Command/McpServer/Tools/QoppaTool.cs",
				"public sealed class QoppaTool : BaseTool {\n\tinternal const string ToolName = \"qoppa-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(QoppaCommand command) { }\n}");
			// A non-tool type that names the abstract tool base without calling a member.
			Write("clio/Command/KoppaRunner.cs", "public sealed class KoppaRunner {\n\tpublic void Accept(UpsilonToolBase tool) { }\n}");
			Write("clio/Command/McpServer/Tools/KoppaTool.cs",
				"public sealed class KoppaTool : BaseTool {\n\tinternal const string ToolName = \"koppa-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run(KoppaRunner runner) { }\n}");
			// A tool whose fixtures hold only tests the pull-request TeamCity filter excludes.
			Write("clio/Command/McpServer/Tools/OmegaTool.cs",
				"public sealed class OmegaTool : BaseTool {\n\tinternal const string ToolName = \"omega-run\";\n" +
				"\t[McpServerTool(Name = ToolName)]\n\tpublic void Run() { }\n}");
			Write("clio.mcp.e2e/OmegaDesignerE2ETests.cs",
				"[TestFixture]\n[Category(McpE2ECategories.ProcessDesigner)]\npublic sealed class OmegaDesignerE2ETests {\n\t[Test] public void Works() => Call(OmegaTool.ToolName);\n}");
			Write("clio.mcp.e2e/OmegaManualE2ETests.cs",
				"[TestFixture]\npublic sealed class OmegaManualE2ETests {\n\t[Test]\n\t[Category(\"McpE2E.Sandbox\")]\n\t[Category(\"McpE2E.Manual\")]\n\tpublic void Works() => Call(\"omega-run\");\n}");
			Write("clio.mcp.e2e/Support/Configuration/McpE2ECategories.cs",
				"public static class McpE2ECategories {\n\tpublic const string ProcessDesigner = \"McpE2E.ProcessDesigner\";\n}");
			foreach (string fixture in new[] { "Pi", "Rho", "Tau", "Upsilon", "Chi", "Psi", "Sampi", "Heta", "Ksi", "Stigma", "Digamma", "Qoppa", "Koppa" }) {
				Write($"clio.mcp.e2e/{fixture}ToolE2ETests.cs",
					$"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class {fixture}ToolE2ETests {{\n\t[Test] public void Works() => Call({fixture}Tool.ToolName);\n}}");
			}
			Write("clio/BindingsModule.cs",
				"public static class BindingsModule { static void Register() {\n" +
				"\t_ = typeof(RegisteredOnlyService);\n\tservices.AddSingleton<IBetaService, BetaService>();\n" +
				"\tservices.AddSingleton<IDeltaService>(sp => new DeltaAdapter(new DeltaBackend()));\n" +
				"\tservices.AddSingleton<IIotaService>(\n\t\tsp => new IotaAdapter(new IotaBackend()));\n" +
				"\tservices.AddSingleton<IXiService>(sp => {\n\t\tvar marker = \"a;b)\";\n\t\t// this comment contains )\n\t\treturn new XiBackend();\n\t});\n" +
				"\tservices.AddTransient<IExternalProvider>(sp => new SanProvider());\n" +
				"\tservices.AddTransient<IKsiExternal>(sp => new KsiProvider());\n" +
				"\tservices.AddHttpClient<IDigammaClient, DigammaClient>();\n} }");
			Write("clio.mcp.e2e/AlphaToolE2ETests.cs",
				"public abstract class AlphaFixtureBase { }\n[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class AlphaToolE2ETests : AlphaFixtureBase {\n\t[Test] public void Works() => Call(AlphaTool.ToolName);\n}");
			Write("clio.mcp.e2e/AlphaLiteralE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class AlphaLiteralE2ETests {\n\t[Test] public void Works() => Call(\"alpha-run\");\n}");
			Write("clio.mcp.e2e/AlphaContractE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.NoEnvironment\")]\npublic sealed class AlphaContractE2ETests {\n\t[Test] public void Advertises() => Call(AlphaTool.ToolName);\n}");
			// An MCP resource is an entry point just as a tool is, and SigmaService is reachable only
			// THROUGH it - the shape KnowledgeGuidanceResourceAdapter has in the live tree.
			Write("clio/Command/McpServer/Resources/SigmaResource.cs",
				"[McpServerResourceType]\npublic sealed class SigmaResource {\n" +
				"\t[McpServerResource(UriTemplate = \"sigma://guide/{name}\")]\n\tpublic string Read(SigmaService service) => null;\n}");
			Write("clio/Command/SigmaService.cs", "public sealed class SigmaService { }");
			Write("clio.mcp.e2e/SigmaResourceE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class SigmaResourceE2ETests {\n\t[Test] public void Works() => Read(\"sigma://guide/alpha\");\n}");
			Write("clio.mcp.e2e/UnrelatedE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class UnrelatedE2ETests {\n\t[Test] public void Works() { }\n}");
			Write("clio.mcp.e2e/BetaToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class BetaToolE2ETests {\n\t[Test] public void Works() => Call(BetaTool.ToolName);\n}");
			Write("clio.mcp.e2e/OmicronToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class OmicronToolE2ETests {\n\t[Test] public void Works() => Call(OmicronTool.ToolName);\n}");
			Write("clio.mcp.e2e/MuToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class MuToolE2ETests {\n\t[Test] public void Works() => Call(MuTool.ToolName);\n}");
			Write("clio.mcp.e2e/NuToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class NuToolE2ETests {\n\t[Test] public void Works() => Call(NuTool.ToolName);\n}");
			Write("clio.mcp.e2e/XiToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class XiToolE2ETests {\n\t[Test] public void Works() => Call(XiTool.ToolName);\n}");
			Write("clio.mcp.e2e/IotaToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class IotaToolE2ETests {\n\t[Test] public void Works() => Call(IotaTool.ToolName);\n}");
			Write("clio.mcp.e2e/KappaToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class KappaToolE2ETests {\n\t[Test] public void Works() => Call(KappaTool.ToolName);\n}");
			Write("clio.mcp.e2e/EpsilonToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class EpsilonToolE2ETests {\n\t[Test] public void Works() => Call(EpsilonTool.ToolName);\n}");
			Write("clio.mcp.e2e/ZetaToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class ZetaToolE2ETests {\n\t[Test] public void Works() => Call(ZetaTool.ToolName);\n}");
			Write("clio.mcp.e2e/ThetaToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class ThetaToolE2ETests {\n\t[Test] public void Works() => Call(ThetaTool.ToolName);\n}");
			Write("clio.mcp.e2e/DeltaToolE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class DeltaToolE2ETests {\n\t[Test] public void Works() => Call(DeltaTool.ToolName);\n}");
			Write("clio.mcp.e2e/GammaCliE2ETests.cs",
				"[TestFixture]\n[Category(\"McpE2E.Sandbox\")]\npublic sealed class GammaCliE2ETests {\n\t[Test] public void Works() => RunCli(\"gamma-run\");\n}");
			// Carries no McpE2E.* tier at all, like DownloadSysSettingFileE2ETests in the live tree.
			Write("clio.mcp.e2e/AlphaLegacyE2ETests.cs",
				"[TestFixture]\n[Category(\"E2E\")]\npublic sealed class AlphaLegacyE2ETests {\n\t[Test] public void Works() => Call(\"alpha-run\");\n}");
			return new SyntheticRepository(root);
		}

		/// <summary>
		/// Deleting the tree needs the read-only bit cleared first: git writes its loose objects and
		/// pack files read-only, and on Windows <c>Directory.Delete</c> then throws
		/// <see cref="UnauthorizedAccessException"/>, which is not an <see cref="IOException"/>. Left
		/// narrower, that exception escapes from inside a <c>using</c> and REPLACES whatever the test
		/// itself threw, so the real failure never reaches the report.
		/// </summary>
		public void Dispose() {
			try {
				if (Directory.Exists(Root)) {
					foreach (string file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) {
						FileInfo info = new(file);
						if ((info.Attributes & FileAttributes.ReadOnly) != 0) {
							info.Attributes &= ~FileAttributes.ReadOnly;
						}
					}
				}
				Directory.Delete(Root, recursive: true);
			}
			catch (Exception exception) {
				// A leftover temp directory is not worth failing the test run for, and it must never
				// mask the exception the test was already reporting - so it is reported, not thrown.
				TestContext.Out.WriteLine($"Leftover synthetic repository {Root} was not removed: {exception.Message}");
			}
		}

	}

}
