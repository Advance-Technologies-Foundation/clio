using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using NUnit.Framework;
using YamlDotNet.Serialization;

namespace Clio.Tests.TestSharding;

[TestFixture]
[Category("Unit")]
internal sealed class TestShardingWorkflowTests {

	private static readonly string RepositoryRoot =
		FindRepositoryRoot(GetSourceDirectory(), Directory.GetCurrentDirectory(), AppContext.BaseDirectory);
	private static readonly string WorkflowPath =
		Path.Combine(RepositoryRoot, ".github", "workflows", "build.yml");
	private static readonly string MatrixScriptPath =
		Path.Combine(RepositoryRoot, ".github", "scripts", "Get-TestShardMatrix.ps1");
	private static readonly string ManifestPath =
		Path.Combine(RepositoryRoot, "clio.tests", "TestSharding", "test-shards.json");

	[Test]
	[Description("The NET8 compatibility build has one standalone job with the same change conditions as the unit shards.")]
	public void BuildWorkflow_ShouldRunNet8CompatibilityOnce_WhenUnitGateIsRelevant() {
		// Arrange
		Dictionary<object, object> jobs = ReadJobs();
		Dictionary<object, object> compatibilityJob = GetMap(jobs, "net8-compatibility");
		Dictionary<object, object> unitShardJob = GetMap(jobs, "unit-test-shards");
		List<Dictionary<object, object>> compatibilitySteps = GetSteps(compatibilityJob);
		string compatibilityRun = string.Join("\n", compatibilitySteps
			.Where(step => step.ContainsKey("run"))
			.Select(step => step["run"].ToString()));

		// Act
		bool hasMatrix = compatibilityJob.ContainsKey("strategy");
		Dictionary<object, object> setupStep = compatibilitySteps.Single(step =>
			step.TryGetValue("uses", out object? value) && value.ToString() == "actions/setup-dotnet@v4");
		Dictionary<object, object> setupArguments = GetMap(setupStep, "with");

		// Assert
		compatibilityJob["name"].Should().Be(".NET 8 Product Compatibility",
			because: "the dedicated job should have one stable, descriptive check name");
		compatibilityJob["needs"].Should().Be("changes",
			because: "compatibility should start as soon as change detection completes");
		compatibilityJob["if"].Should().Be(unitShardJob["if"],
			because: "compatibility and unit tests should use the same relevance conditions");
		hasMatrix.Should().BeFalse(because: "NET8 compatibility must run exactly once rather than once per shard");
		setupArguments["dotnet-version"].Should().Be("8.0.x",
			because: "the compatibility lane must install the supported NET8 SDK");
		compatibilityRun.Should().Contain("dotnet build .\\clio\\clio.csproj",
			because: "the dedicated lane must build the product project");
		compatibilityRun.Should().Contain("--framework net8.0",
			because: "the dedicated lane must validate the NET8 target");
		compatibilityRun.Should().Contain("-p:RunAnalyzers=false",
			because: "compatibility should retain the existing analyzer behavior");
	}

	[Test]
	[Description("ConflictResolver tests run once in a standalone job with the same change conditions as the unit shards.")]
	public void BuildWorkflow_ShouldRunConflictResolverOnce_OutsideUnitShardMatrix() {
		// Arrange
		Dictionary<object, object> jobs = ReadJobs();
		Dictionary<object, object> compatibilityJob = GetMap(jobs, "conflict-resolver-tests");
		Dictionary<object, object> unitShardJob = GetMap(jobs, "unit-test-shards");
		List<Dictionary<object, object>> compatibilitySteps = GetSteps(compatibilityJob);
		string compatibilityRun = string.Join("\n", compatibilitySteps
			.Where(step => step.ContainsKey("run"))
			.Select(step => step["run"].ToString()));

		// Act
		bool hasMatrix = compatibilityJob.ContainsKey("strategy");

		// Assert
		compatibilityJob["name"].Should().Be("ConflictResolver Tests",
			because: "the dedicated job should have one stable, descriptive check name");
		compatibilityJob["needs"].Should().Be("changes",
			because: "ConflictResolver tests should start as soon as change detection completes");
		compatibilityJob["if"].Should().Be(unitShardJob["if"],
			because: "ConflictResolver and unit tests should use the same relevance conditions");
		hasMatrix.Should().BeFalse(
			because: "ConflictResolver tests must run exactly once rather than once per shard");
		compatibilityRun.Should().Contain("dotnet test .\\Creatio.ConflictResolver.Tests\\Creatio.ConflictResolver.Tests.csproj",
			because: "the dedicated lane must execute the compatibility test project");
		compatibilityRun.Should().Contain("--configuration Release",
			because: "the compatibility suite should retain its existing build configuration");
	}

	[Test]
	[Description("The required Unit Tests check aggregates all unit shards and both standalone compatibility jobs.")]
	public void BuildWorkflow_ShouldFailUnitAggregate_WhenShardOrCompatibilityFails() {
		// Arrange
		Dictionary<object, object> jobs = ReadJobs();
		Dictionary<object, object> aggregateJob = GetMap(jobs, "unit-tests");
		List<object> dependencies = (List<object>)aggregateJob["needs"];
		Dictionary<object, object> guardStep = GetSteps(aggregateJob).Single();

		// Act
		string aggregateCondition = aggregateJob["if"].ToString()!;
		string failureCondition = guardStep["if"].ToString()!;
		string normalizedFailureCondition = string.Concat(failureCondition.Where(character => !char.IsWhiteSpace(character)));

		// Assert
		aggregateJob["name"].Should().Be("Unit Tests",
			because: "repository rules depend on this stable required-check name");
		aggregateCondition.Should().Be("always()",
			because: "the aggregate must still run and report failure when one of its dependencies fails or is skipped");
		dependencies.Select(value => value.ToString()).Should().BeEquivalentTo(
			new[] {
				"changes", "unit-test-shards", "unix-file-mode-tests", "net8-compatibility",
				"conflict-resolver-tests"
			},
			because: "the aggregate must wait for planning, every shard, the Unix file-mode leg, and both " +
			"compatibility jobs");
		normalizedFailureCondition.Should().Be(
			"needs.changes.result!='success'||((needs.changes.outputs.clio-src=='true'||" +
			"needs.changes.outputs.tests=='true'||github.ref=='refs/heads/master')&&" +
			"(needs.unit-test-shards.result!='success'||needs.unix-file-mode-tests.result!='success'||" +
			"needs.net8-compatibility.result!='success'||" +
			"needs.conflict-resolver-tests.result!='success'))",
			because: "the stable gate must fail for change detection or any relevant prerequisite without failing irrelevant changes");
	}

	/// <summary>Checks that queued or cancelled macOS runners cannot hold up the required PR check.</summary>
	[Test]
	[Description("PRs run the same Unix tests independently on macOS while pushes gate both platforms.")]
	public void BuildWorkflow_ShouldKeepMacOsOutsideUnitGate_WhenPullRequestRuns() {
		// Arrange
		Dictionary<object, object> jobs = ReadJobs();
		Dictionary<object, object> required = GetMap(jobs, "unix-file-mode-tests");
		Dictionary<object, object> advisory = GetMap(jobs, "macos-file-mode-tests");

		// Act
		Dictionary<object, object> matrix = GetMap(GetMap(required, "strategy"), "matrix");
		List<object> dependencies = (List<object>)GetMap(jobs, "unit-tests")["needs"];

		// Assert
		matrix["os"].Should().Be(
			"""${{ fromJSON(github.event_name == 'pull_request' && '["ubuntu-latest"]' || '["ubuntu-latest","macos-latest"]') }}""",
			because: "only pushes should wait for both runners");
		dependencies.Should().Contain("unix-file-mode-tests", because: "Ubuntu failures must block merging")
			.And.NotContain("macos-file-mode-tests", because: "macOS runner shortages must not block merging");
		advisory["runs-on"].Should().Be("macos-latest", because: "Darwin needs its own file-mode coverage");
		advisory["if"].Should().Be("github.event_name == 'pull_request' && " +
			"(needs.changes.outputs.clio-src == 'true' || needs.changes.outputs.tests == 'true')",
			because: "the separate job should run only on relevant PRs");
		GetSteps(advisory).Should().Equal(GetSteps(required), because: "both platforms must share the same steps");
	}

	[Test]
	[Description("Unit shard matrices preserve their sharded and unsharded contracts without assigning compatibility jobs.")]
	public void MatrixScript_ShouldPreserveUnitModes_WithoutAssigningCompatibilityJobs() {
		// Arrange
		JsonElement shardedMatrix = RunUnitMatrix(disableSharding: false);
		JsonElement unshardedMatrix = RunUnitMatrix(disableSharding: true);

		// Act
		JsonElement[] shardedEntries = shardedMatrix.GetProperty("include").EnumerateArray().ToArray();
		JsonElement[] unshardedEntries = unshardedMatrix.GetProperty("include").EnumerateArray().ToArray();

		// Assert
		shardedEntries.Select(entry => entry.GetProperty("name").GetString()).Should().BeEquivalentTo(
			new[] { "unit-1", "unit-2", "unit-3", "unit-4" },
			because: "normal unit execution must retain all four named shards");
		shardedEntries.Should().OnlyContain(entry => !entry.GetProperty("shardingDisabled").GetBoolean(),
			because: "normal matrix entries must continue to apply fixture filters");
		shardedEntries.Should().OnlyContain(entry => !HasProperty(entry, "runConflictResolverTests"),
			because: "ConflictResolver tests belong exclusively to their standalone workflow job");
		shardedEntries.Should().OnlyContain(entry => !HasProperty(entry, "runNet8Compatibility"),
			because: "NET8 compatibility belongs exclusively to its standalone workflow job");
		unshardedEntries.Should().ContainSingle(
			because: "disabled sharding must collapse unit execution to exactly one worker");
		unshardedEntries[0].GetProperty("name").GetString().Should().Be("unit-unsharded",
			because: "the fallback worker has a stable diagnostic name");
		unshardedEntries[0].GetProperty("shardingDisabled").GetBoolean().Should().BeTrue(
			because: "the fallback worker must bypass fixture filtering");
		unshardedEntries[0].TryGetProperty("runConflictResolverTests", out _).Should().BeFalse(
			because: "disabled sharding must not move ConflictResolver tests back into the unit worker");
		unshardedEntries[0].TryGetProperty("runNet8Compatibility", out _).Should().BeFalse(
			because: "disabled sharding must not move NET8 compatibility back into the unit worker");
	}

	[Test]
	[Description("Shard predicates use the NUnit-recognized category property so large filters are not discarded.")]
	public void ShardManifest_ShouldUseTestCategory_WhenSeparatingUnitAndIntegrationTests() {
		// Arrange
		using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(ManifestPath));
		JsonElement suites = manifest.RootElement.GetProperty("suites");

		// Act
		string? unitFilter = suites.GetProperty("unit").GetProperty("baseFilter").GetString();
		string? integrationFilter = suites.GetProperty("integration").GetProperty("baseFilter").GetString();

		// Assert
		unitFilter.Should().Be("TestCategory!=Integration",
			because: "NUnit must recognize and preserve the category exclusion when a shard selects over 2,000 tests");
		integrationFilter.Should().Be("TestCategory=Integration",
			because: "both suites should use the same NUnit-recognized category property");
	}

	[Test]
	[Description("Repository workflow tests find the checkout even when the test output is outside the repository.")]
	public void FindRepositoryRoot_ShouldUseValidCandidate_WhenOutputDirectoryIsExternal() {
		// Arrange
		string externalDirectory = Path.GetTempPath();

		// Act
		string repositoryRoot = FindRepositoryRoot(externalDirectory, GetSourceDirectory());

		// Assert
		repositoryRoot.Should().Be(RepositoryRoot,
			because: "redirected build output must not make repository contract tests look under the output root");
	}

	private static Dictionary<object, object> ReadJobs() {
		string workflow = File.ReadAllText(WorkflowPath);
		Dictionary<object, object> root = new DeserializerBuilder()
			.Build()
			.Deserialize<Dictionary<object, object>>(workflow);
		return GetMap(root, "jobs");
	}

	private static Dictionary<object, object> GetMap(Dictionary<object, object> parent, string key) =>
		(Dictionary<object, object>)parent[key];

	private static List<Dictionary<object, object>> GetSteps(Dictionary<object, object> job) =>
		((List<object>)job["steps"]).Cast<Dictionary<object, object>>().ToList();

	private static bool HasProperty(JsonElement element, string propertyName) =>
		element.TryGetProperty(propertyName, out _);

	private static JsonElement RunUnitMatrix(bool disableSharding) {
		using PowerShell powerShell = PowerShell.Create();
		powerShell.AddScript(File.ReadAllText(MatrixScriptPath))
			.AddParameter("Suite", "unit")
			.AddParameter("ManifestPath", ManifestPath);
		if (disableSharding) {
			powerShell.AddParameter("DisableSharding");
		}
		string output = string.Join(Environment.NewLine, powerShell.Invoke().Select(value => value.ToString()));
		if (powerShell.HadErrors) {
			string errors = string.Join(Environment.NewLine, powerShell.Streams.Error.Select(error => error.ToString()));
			throw new InvalidOperationException($"The unit shard matrix script failed: {errors}");
		}
		return JsonDocument.Parse(output).RootElement.Clone();
	}

	private static string GetSourceDirectory([CallerFilePath] string sourcePath = "") =>
		Path.GetDirectoryName(sourcePath)!;

	private static string FindRepositoryRoot(params string[] startPaths) {
		foreach (string startPath in startPaths) {
			DirectoryInfo? candidate = new(Path.GetFullPath(startPath));
			while (candidate is not null) {
				bool hasWorkflow = File.Exists(Path.Combine(candidate.FullName, ".github", "workflows", "build.yml"));
				bool hasTestProject = File.Exists(Path.Combine(candidate.FullName, "clio.tests", "clio.tests.csproj"));
				if (hasWorkflow && hasTestProject) {
					return candidate.FullName;
				}
				candidate = candidate.Parent;
			}
		}
		throw new DirectoryNotFoundException("Could not locate the Clio repository root from the current or test-output directory.");
	}
}
