using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Runtime.CompilerServices;
using FluentAssertions;
using NUnit.Framework;
using YamlDotNet.Serialization;

namespace Clio.Tests.ReleaseWorkflow;

/// <summary>
/// Guards which TeamCity builds the pull request trigger may cancel
/// (<c>.github/scripts/Select-SupersededTeamCityBuild.ps1</c>, called by <c>queue-teamcity-build.ps1</c>).
/// </summary>
/// <remarks>
/// The build configurations are shared by every pull request, the master baseline and manual runs, so a selector
/// that matches too much silently stops other people's builds. The script runs in-process on hand-made builds.
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "Core")]
// See ReleaseBuildRunSelectorTests: creating PowerShell runspaces in parallel crashes the test host on macOS.
[NonParallelizable]
internal sealed class SupersededTeamCityBuildSelectorTests {

	private const string PullRequest = "2185";
	private const string Branch = "claude/apd-1.x+y";
	private static readonly string Head = new('b', 40);
	private static readonly string Older = new('a', 40);

	private static readonly string RepositoryRoot = Path.GetFullPath(Path.Combine(GetSourceDirectory(), "..", ".."));

	private static readonly string ScriptPath =
		Path.Combine(RepositoryRoot, ".github", "scripts", "Select-SupersededTeamCityBuild.ps1");

	[Test]
	[Description("Builds of older commits of the same pull request are selected, on both lanes and for both selection modes.")]
	public void Select_ShouldReturnOlderBuilds_WhenTheyBelongToTheSamePullRequest() {
		// Arrange
		PSObject[] builds = [
			CreateBuild(1, Comment(PullRequest, Branch, Older)),
			CreateBuild(2, Comment(PullRequest, Branch, new string('c', 40), "MCP e2e process designer", "subset")),
			CreateBuild(3, Comment(PullRequest, Branch, Head))
		];

		// Act
		long[] selected = Select(builds);

		// Assert
		selected.Should().Equal([1L, 2L],
			because: "both older commits are superseded, and the build of the current head must keep running");
	}

	[Test]
	[Description("A build that is not provably an older commit of this pull request is never selected.")]
	[TestCaseSource(nameof(ForeignComments))]
	public void Select_ShouldReturnNothing_WhenBuildIsNotAnOlderCommitOfThisPullRequest(string? comment) {
		// Arrange
		PSObject build = CreateBuild(1, comment);

		// Act
		long[] selected = Select([build]);

		// Assert
		selected.Should().BeEmpty(because: $"cancelling a build commented '{comment}' would stop somebody else's run");
	}

	[Test]
	[Description("A build that is already being cancelled is not selected again, so its cleanup steps are not interrupted.")]
	public void Select_ShouldReturnNothing_WhenBuildIsAlreadyBeingCancelled() {
		// Arrange
		PSObject build = CreateBuild(1, Comment(PullRequest, Branch, Older));
		build.Properties.Add(new PSNoteProperty("canceledInfo", new PSObject()));

		// Act
		long[] selected = Select([build]);

		// Assert
		selected.Should().BeEmpty(because: "a second stop command could interrupt the removal of the deployed Creatio");
	}

	[Test]
	[Description("Without a pull request number, a branch and a full commit nothing is selected, so a manual dispatch cancels nothing.")]
	[TestCase("(manual)", Branch, "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
	[TestCase(PullRequest, "", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
	[TestCase(PullRequest, Branch, "")]
	[TestCase(PullRequest, Branch, "bbbbbbb")]
	public void Select_ShouldReturnNothing_WhenRunIdentityIsIncomplete(string pullRequest, string branch, string sha) {
		// Arrange
		PSObject build = CreateBuild(1, Comment(PullRequest, Branch, Older));

		// Act
		long[] selected = Select([build], pullRequest, branch, sha, "1");

		// Assert
		selected.Should().BeEmpty(because: "without the exact current head there is no proof that the other build is older");
	}

	[Test]
	[Description("A re-run of a workflow run selects nothing, because it replays the commit of its original event, which may no longer be the newest one.")]
	[TestCase("2")]
	[TestCase("")]
	public void Select_ShouldReturnNothing_WhenRunIsNotTheFirstAttempt(string runAttempt) {
		// Arrange
		PSObject build = CreateBuild(1, Comment(PullRequest, Branch, Older));

		// Act
		long[] selected = Select([build], PullRequest, Branch, Head, runAttempt);

		// Assert
		selected.Should().BeEmpty(because: "the other build may belong to a newer commit than the one being re-run");
	}

	[Test]
	[Description("A build that appears both in the queue and in the running lookup is selected once.")]
	public void Select_ShouldReturnBuildOnce_WhenItIsListedTwice() {
		// Arrange
		string comment = Comment(PullRequest, Branch, Older);

		// Act
		long[] selected = Select([CreateBuild(1, comment), CreateBuild(1, comment)]);

		// Assert
		selected.Should().Equal([1L], because: "a second stop command could interrupt the cleanup the first one started");
	}

	[Test]
	[Description("The queue script still writes the build comment in the format the selector parses.")]
	public void QueueScript_ShouldWriteTheCommentTheSelectorParses() {
		// Arrange
		string path = Path.Combine(RepositoryRoot, ".github", "scripts", "queue-teamcity-build.ps1");

		// Act
		string script = File.ReadAllText(path);

		// Assert
		script.Should().Contain("\"clio PR #$env:PR_NUMBER ($env:HEAD_REF$shaSuffix) - $buildLabel via",
			because: "a changed comment would silently end the cancellation of superseded builds");
		script.Should().Contain("\" @ $env:HEAD_SHA\"", because: "the selector reads the commit from this suffix");
	}

	[Test]
	[Description("An empty queue selects nothing.")]
	public void Select_ShouldReturnNothing_WhenThereAreNoBuilds() {
		// Arrange
		PSObject[] builds = [];

		// Act
		long[] selected = Select(builds);

		// Assert
		selected.Should().BeEmpty(because: "there is nothing to cancel");
	}

	[Test]
	[Description("The workflow that opts in to cancellation keeps the per pull request concurrency group the queue script relies on.")]
	public void E2eWorkflow_ShouldCancelStaleRuns_WhenItOptsInToCancellation() {
		// Arrange
		Dictionary<object, object> workflow = new DeserializerBuilder().Build().Deserialize<Dictionary<object, object>>(
			File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "teamcity-mcp-e2e.yml")));

		// Act
		Dictionary<object, object> environment = (Dictionary<object, object>)workflow["env"];
		Dictionary<object, object> concurrency = (Dictionary<object, object>)workflow["concurrency"];

		// Assert
		environment["CANCEL_SUPERSEDED_BUILDS"].Should().Be("true", because: "both e2e lanes opt in at the workflow level");
		concurrency["group"].Should().Be("teamcity-mcp-e2e-${{ github.event.pull_request.number || github.run_id }}",
			because: "runs of one pull request must share a group, whatever their commit is");
		concurrency["cancel-in-progress"].Should().Be("true",
			because: "a run of an older commit that survives could cancel the build of the newest one");
	}

	private static IEnumerable<TestCaseData> ForeignComments() {
		yield return new TestCaseData(null).SetArgDisplayNames("no comment (VCS trigger)");
		yield return new TestCaseData("").SetArgDisplayNames("empty comment");
		yield return new TestCaseData(Comment("2186", Branch, Older)).SetArgDisplayNames("another pull request");
		yield return new TestCaseData(Comment("21850", Branch, Older)).SetArgDisplayNames("number with the same prefix");
		yield return new TestCaseData(Comment(PullRequest, "claude/apd-1zx+y", Older)).SetArgDisplayNames("another branch");
		yield return new TestCaseData(Comment(PullRequest, Branch + "-2", Older)).SetArgDisplayNames("longer branch");
		yield return new TestCaseData($"clio PR #(manual) ({Branch}) - MCP e2e via GitHub Actions")
			.SetArgDisplayNames("manual dispatch");
		yield return new TestCaseData($"rerun of {Comment(PullRequest, Branch, Older)}").SetArgDisplayNames("quoted comment");
	}

	private static string Comment(string pullRequest, string branch, string sha, string label = "MCP e2e",
		string selection = "full") =>
		$"clio PR #{pullRequest} ({branch} @ {sha}) - {label} via GitHub Actions - selection: {selection}";

	private static long[] Select(PSObject[] builds) => Select(builds, PullRequest, Branch, Head, "1");

	private static long[] Select(PSObject[] builds, string pullRequest, string branch, string sha, string runAttempt) {
		using PowerShell powerShell = PowerShell.Create();
		powerShell.AddScript(File.ReadAllText(ScriptPath))
			.AddParameter("Builds", builds)
			.AddParameter("PullRequestNumber", pullRequest)
			.AddParameter("HeadRef", branch)
			.AddParameter("HeadSha", sha)
			.AddParameter("RunAttempt", runAttempt);
		long[] ids = powerShell.Invoke().Where(value => value is not null)
			.Select(value => (long)value.Properties["id"].Value).ToArray();
		if (powerShell.HadErrors) {
			string errors = string.Join(Environment.NewLine, powerShell.Streams.Error.Select(error => error.ToString()));
			throw new InvalidOperationException($"Select-SupersededTeamCityBuild.ps1 failed: {errors}");
		}
		return ids;
	}

	/// <summary>A build shaped like an item of the TeamCity REST <c>build</c> array.</summary>
	private static PSObject CreateBuild(long id, string? comment) {
		PSObject build = new();
		build.Properties.Add(new PSNoteProperty("id", id));
		build.Properties.Add(new PSNoteProperty("state", "running"));
		if (comment is not null) {
			PSObject commentObject = new();
			commentObject.Properties.Add(new PSNoteProperty("text", comment));
			build.Properties.Add(new PSNoteProperty("comment", commentObject));
		}
		return build;
	}

	private static string GetSourceDirectory([CallerFilePath] string sourcePath = "") =>
		Path.GetDirectoryName(sourcePath)!;
}
