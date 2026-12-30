using System.Text.RegularExpressions;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Common;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// Stand-free end-to-end contract tests for <c>install-process-builder</c> and the go-live reachability
/// of the process-designer tools it unblocks.
/// </summary>
/// <remarks>
/// The fixture runs against an isolated <c>CLIO_HOME</c> whose <c>Features</c> map is EMPTY — the shipping
/// default of every fresh install. That is not incidental setup: it is the whole point of this fixture.
/// Since go-live (ENG-96132) the six process-designer tools ship gate-free, so on exactly this server
/// they must all be reachable through the long-tail surface, alongside <c>install-process-builder</c>,
/// the remediation their package refusals point at. Asserting that with the feature state pinned by
/// construction (rather than read from whatever the developer's own appsettings happens to say) is what
/// makes the invariant a test instead of a coincidence.
/// <para>
/// The unit twins (<c>InstallProcessBuilderToolTests.InstallProcessBuilderTool_Should_Not_Be_FeatureGated</c>,
/// <c>ProcessDesignerGoLiveTests</c>) assert the ABSENCE of the attribute; this asserts the CONSEQUENCE —
/// that the real server, having filtered its primitives, exposes the whole surface by default.
/// </para>
/// </remarks>
[TestFixture]
[AllureNUnit]
[AllureFeature(InstallProcessBuilderTool.InstallProcessBuilderToolName)]
[Category("McpE2E.NoEnvironment")]
[Parallelizable(ParallelScope.Self)]
public sealed class InstallProcessBuilderContractToolE2ETests : McpContractFixtureBase {

	private const string ToolName = InstallProcessBuilderTool.InstallProcessBuilderToolName;
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

	/// <summary>
	/// The six process-designer MCP tools whose refusals name <c>install-process-builder</c> as the fix.
	/// Gate-free since go-live (ENG-96132): reachable by default, non-resident by design.
	/// </summary>
	private static readonly string[] ProcessDesignerToolNames = [
		CreateBusinessProcessTool.CreateBusinessProcessToolName,
		ModifyBusinessProcessTool.ModifyBusinessProcessToolName,
		DescribeProcessTool.ToolName,
		ListUserTasksTool.ListUserTasksToolName,
		GetUserTaskSignatureTool.ToolName,
		ValidateProcessGraphTool.ToolName
	];

	/// <inheritdoc />
	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		// An EMPTY Features map is the shipping default of every fresh install. Since go-live (ENG-96132)
		// the whole process-designer surface, remediation included, must be reachable on exactly this server.
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = CreateIsolatedClioHome(
			"""
			{
			  "ActiveEnvironmentKey": "dev",
			  "Autoupdate": false,
			  "Features": {},
			  "Environments": {
			    "dev": {
			      "Uri": "http://localhost",
			      "Login": "Supervisor",
			      "Password": "Supervisor",
			      "IsNetCore": true
			    }
			  }
			}
			""",
			GetType().Name);
	}

	[Test]
	[Description("With the shipping-default empty Features map, the real MCP server reaches install-process-builder AND all six process-designer tools through the long-tail surface, none of them resident.")]
	[AllureTag(ToolName)]
	[AllureName("the process-designer surface is reachable by default alongside its remediation")]
	[AllureDescription("Starts the real clio MCP server with an isolated CLIO_HOME whose Features map is empty — the shipping default — and verifies that install-process-builder and the six process-designer tools are all reachable (go-live, ENG-96132) while none of them is resident in tools/list.")]
	public async Task ProcessDesignerSurface_Should_BeReachable_OnShippingDefaultSettings() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);

		// Assert
		bool advertised = await context.Session.IsToolAdvertisedAsync(
			ToolName, context.CancellationTokenSource.Token);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: "install-process-builder is the remediation the process-designer tools' package refusals "
				+ "point at, so a default-settings server must be able to reach it");
		advertised.Should().BeFalse(
			because: "this pins WHICH of the two reachability paths applies, and the assertion above is nearly "
				+ "vacuous without it. ListReachableToolNamesAsync unions tools/list with the get-tool-contract "
				+ "index, and this tool is deliberately absent from McpCoreToolProfile.CoreToolTypes — so it is "
				+ "never in tools/list and is reached through the curated index plus clio-run. Pinning "
				+ "non-residency here means a residency change has to come past a red test");
		toolNames.Should().Contain(ProcessDesignerToolNames,
			because: "the process-designer feature toggle was removed at go-live (ENG-96132), so on this "
				+ "fixture's empty Features map — the shipping default — all six tools must be reachable "
				+ "without any flag; a tool missing here is the pre-go-live behavior regressing");
		foreach (string processDesignerToolName in ProcessDesignerToolNames) {
			bool residentInToolsList = await context.Session.IsToolAdvertisedAsync(
				processDesignerToolName, context.CancellationTokenSource.Token);
			residentInToolsList.Should().BeFalse(
				because: $"go-live removed the gate, not the residency model: {processDesignerToolName} stays "
					+ "long-tail (reached through the get-tool-contract index plus clio-run), so tools/list — "
					+ "the surface resident-tool consumers read — must not grow at go-live");
		}
		toolNames.Should().Contain(GetProcessSignatureTool.ToolName,
			because: "get-process-signature is the CLI-paired member of the process-designer namespace (it "
				+ "reads the built-in DataService) and stays reachable alongside the rest of the surface");
	}

	[Test]
	[Description("get-tool-contract returns the curated install-process-builder contract: environment-name required, and a description that states the outcome check without claiming the install needs no restart, and installs names the bundled package with the version read from the archive.")]
	[AllureTag(ToolName)]
	[AllureName("install-process-builder advertises a curated contract with the corrected restart wording")]
	[AllureDescription("Reads the curated install-process-builder contract over the real MCP path and verifies the required argument, that the preferred flow stops at this tool rather than naming a hardcoded follow-up, that the flow note claims no version comparison while still stating the liveness-only limit, and that the description does not reassert the retracted \"no application restart\" claim.")]
	public async Task InstallProcessBuilder_Contract_Should_Describe_Arguments_And_Outcome_Verification() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		ToolContractGetResponse response = await GetContractAsync(context, ToolName);

		// Assert
		response.Success.Should().BeTrue(
			because: "install-process-builder carries a curated contract, so a named lookup must succeed");
		response.Tools.Should().NotBeNull(
			because: "a successful named contract lookup must carry the tool definition");
		ToolContractDefinition contract = response.Tools!.Single(tool => tool.Name == ToolName);
		ToolContractInstall install = contract.Installs.Should().ContainSingle(
			because: "a host names what the approval covers from this field, so a default named lookup must carry it")
			.Subject;
		install.Package.Should().Be(BundledPackages.ProcessBuilderPackageName);
		install.Source.Should().Be("bundled", because: "the package ships inside clio");
		// Three parts for the dashboards migrator, whose app-descriptor names its version; four for a plain package.
		install.Version.Should().MatchRegex(@"^\d+(\.\d+){2,3}$",
			because: "the archive is tracked in the repository and copied next to clio.dll, so the server reads its "
				+ "descriptor version at lookup time");
		install.VersionUnreadable.Should().BeNull(because: "the version was read");
		install.ClioVersion.Should().MatchRegex(@"^\d+\.\d+\.\d+\.\d+$",
			because: "the host names the clio build that carries the archive");
		contract.InputSchema.Required.Should().Equal(["environment-name"],
			because: "the environment is the tool's only argument and it is mandatory — the package ships inside "
				+ "clio, so there is nothing else for the caller to supply");
		contract.PreferredFlow.Tools.Should().Equal([ToolName],
			because: "the flow must stop at this tool: any of the gated process tools may have sent "
				+ "the caller here, so the contract cannot know which call to retry and must not invent one");
		contract.PreferredFlow.Tools.Should().NotContain(ListUserTasksTool.ListUserTasksToolName,
			because: "list-user-tasks was once hardcoded as a confirmation step, but the real confirmation is "
				+ "retrying whichever tool refused — naming one arbitrary tool steers agents into a read that "
				+ "confirms nothing about the call they actually came from");
		// A CLAIM-shaped guard, not a phrase ban — and note what CANNOT work here. The previous form banned
		// the literal "which build is serving", and a reworded copy walked past it: the shipped note went
		// back to "the NEW build is serving: it compares the version the serving build reports against the
		// one it installed", so this test and its E2E mirror both passed green over the one claim they exist
		// to block. Widening the ban to "which build" is WRONG too: a correct note has to be able to say
		// "does not prove WHICH build is serving", and a regex cannot tell an assertion from its negation.
		// So ban only the verb no correct phrasing needs — both false versions claimed a COMPARISON — and
		// separately require the limit to be stated, which catches the other failure mode: silence.
		contract.PreferredFlow.Notes.Should().NotMatchRegex(@"(?i)compar",
			because: "the tool compares nothing: the probe is the package's ungated Ping, which proves an "
				+ "assembly exists and answers, not which sources it was built from. A version-reporting "
				+ "operation was built for that and DROPPED — for a source-only package the reported version "
				+ "could only come from a hand-maintained duplicate in the shipped sources, since the assembly "
				+ "version belongs to the platform and descriptor.json never reaches the target's build "
				+ "directory (both measured on a stand)");
		contract.PreferredFlow.Notes.Should().MatchRegex(@"(?i)does not prove|stale|only once the functionality",
			because: "banning the false claim is not sufficient — the note must positively carry the LIMIT, or "
				+ "the next rewrite satisfies the ban by saying nothing at all and an agent is left assuming "
				+ "the strong reading again");
		contract.Description.Should().MatchRegex(@"(?i)liveness,\s+not\s+identity",
			because: "the LIMIT is part of the contract, not a footnote: on an upgrade a stale assembly that "
				+ "still answers passes the check, so an agent must not read a successful install of a new "
				+ "version as proof the new code is running. Stating only the capability and omitting its "
				+ "boundary is how an agent comes to trust a verdict the tool never gave");
		contract.Description.Should().Contain(BundledPackages.ProcessBuilderPackageName,
			because: "the contract must name the package it installs so an agent can match it against the refusal "
				+ "text of the tool that sent it here");
		// Whitespace-normalised, because `.` does not match a newline and the contract text is re-wrapped
		// freely; a purely cosmetic re-wrap must not turn this red.
		string normalizedDescription = Regex.Replace(contract.Description, @"\s+", " ", RegexOptions.None, RegexTimeout);
		normalizedDescription.Should().MatchRegex(@"(?i)\brefuses\b[^.]*\bnewer\b",
			because: "a case where this tool does NOT install must be in the contract, or an agent meets "
				+ "the refusal as a surprise. Within one sentence, so 'it never refuses ... a newer version' "
				+ "cannot satisfy it across two");
		normalizedDescription.Should().MatchRegex(@"(?i)update clio",
			because: "an agent that meets the refusal must be told the ONE thing that resolves it; stating the "
				+ "refusal without the remedy just produces a retry loop, and retrying cannot succeed");
		normalizedDescription.Should().MatchRegex(@"(?i)command[- ]line|\bCLI\b",
			because: "--force is deliberately not an argument of this tool, so the contract must say the "
				+ "override lives elsewhere rather than leaving an agent hunting for a parameter that has been "
				+ "withheld on purpose");
		normalizedDescription.Should().NotMatchRegex(@"(?i)--force",
			because: "the contract must NOT hand over the literal bypass invocation. Naming the flag right "
				+ "after 'do not work around this' is what makes the workaround easy to reach for: concrete "
				+ "syntax outweighs an abstract prohibition, and any host that also grants a shell can run it");
		normalizedDescription.Should().NotMatchRegex(@"(?i)no skip|always installs|never refuses",
			because: "this is the regression that actually shipped: the curated contract kept saying 'It "
				+ "ALWAYS installs - there is no skip' after the refusal existed. A positive-match-only guard "
				+ "stays green while the same description asserts both halves");
		normalizedDescription.Should().NotMatchRegex(@"(?i)\b(one|1) (case|exception)\b|but one\b",
			because: "the same drift recurred for the SECOND refusal: 'installs in every case but one' outlived "
				+ "the malformed-bundled-version refusal, which is reachable from MCP");
		normalizedDescription.Should().MatchRegex(@"(?i)pre-release suffix",
			because: "an agent meeting the second refusal must find it in the only description it receives");
		normalizedDescription.Should().MatchRegex(@"(?i)ask the user before every call",
			because: "ENG-102116: clio-run collapses the tool's Destructive annotation, so a host that auto-allows "
				+ "clio-run runs it unprompted and this contract is the only thing that can make an agent ask "
				+ "before a configuration build and a "
				+ "restart that reach every user of the environment. Mirrors ToolContractGetToolTests");
		normalizedDescription.Should().MatchRegex(
			@"(?i)builds the environment's configuration and restarts the site for every connected user",
			because: "the cost the user is asked to accept must be named, not implied");
		normalizedDescription.Should().NotMatchRegex(@"(?i)signal to call this",
			because: "a refusal means the install is needed, never that the user approved it");
		contract.Preconditions.Should().Contain(precondition => precondition.Contains("approved this install"),
			because: "an agent checking preconditions before the call must meet the user's approval among them. "
				+ "Mirrors ToolContractGetToolTests");
		contract.Description.Should().NotMatchRegex(@"(?i)no\s+(application\s+)?restart",
			because: "the live runs disproved that claim on both runtimes — .NET Framework recycles itself and the "
				+ "installer restarts .NET hosts — so the contract must not tell an agent a restart does not happen");
		// Duration ban, mirrored from ToolContractGetToolTests. The patterns are restated rather than shared
		// because this is a separate assembly; keep the two in step. They deliberately also catch the short
		// spellings ("~30 s", "45 sec", "2 min") — the earlier form only looked for the full words, and the
		// abbreviations are exactly what a rewrite reaches for once the words are banned.
		foreach (string durationPattern in new[] {
			@"(?i)\d+\s*(-|–|to)\s*\d+\s*(s|sec|secs|second|seconds|min|mins|minute|minutes|hr|hrs|hour|hours)\b",
			@"(?i)\d+\s*(s|sec|secs|second|seconds|min|mins|minute|minutes|hr|hrs|hour|hours)\b"
		}) {
			normalizedDescription.Should().NotMatchRegex(durationPattern,
				because: "elapsed time is a property of the TARGET — configuration size, host, load — not of "
					+ "clio, and this contract is the ONLY description a non-resident tool's caller receives. An "
					+ "agent read '~15-75 s' out of a description once and repeated it to a user as a promise");
			contract.PreferredFlow.Notes.Should().NotMatchRegex(durationPattern,
				because: "the notes are read alongside the description, so a figure banned from one must not be "
					+ "reachable through the other");
		}
		contract.Preconditions.Should().NotBeNullOrEmpty(
			because: "the tool needs package-install permission plus SysPackage read access on a registered "
				+ "environment, and an agent that reads the contract before calling should learn that from it. "
				+ "CanManageProcessDesign is NOT this tool's requirement — it gates the process-designer tools "
				+ "the caller retries afterwards");
	}

	[Test]
	[Description("ENG-102116: every gated process tool's advertised full contract ties each install-process-builder remedy to the user's approval, so no description reached through get-tool-contract tells an agent to install unconditionally.")]
	[AllureTag(ToolName)]
	[AllureName("process-tool contracts name the approval next to every install remedy")]
	[AllureDescription("Reads the full get-tool-contract description of the eight process tools gated on CrtProcessBuilder over the real MCP path and verifies that every mention of install-process-builder is followed by the approval clause.")]
	public async Task ProcessToolContracts_Should_TieEveryInstallRemedyToTheUsersApproval() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));
		string[] gatedTools = [
			ListUserTasksTool.ListUserTasksToolName,
			GetUserTaskSignatureTool.ToolName,
			CreateBusinessProcessTool.CreateBusinessProcessToolName,
			ModifyBusinessProcessTool.ModifyBusinessProcessToolName,
			DescribeProcessTool.ToolName,
			ValidateProcessGraphTool.ToolName,
			ModifyProcessAsNewVersionTool.ModifyProcessAsNewVersionToolName,
			SetActiveProcessVersionTool.SetActiveProcessVersionToolName
		];

		// Act
		List<string> unconditional = [];
		foreach (string toolName in gatedTools) {
			CallToolResult callResult = await context.Session.CallToolAsync(
				ToolContractGetTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["tool-names"] = new[] { toolName },
						["detail"] = ToolContractShortForm.FullDetail
					}
				},
				context.CancellationTokenSource.Token);
			ToolContractDefinition contract = EntitySchemaStructuredResultParser
				.Extract<ToolContractGetResponse>(callResult).Tools!.Single(tool => tool.Name == toolName);
			string description = Regex.Replace(contract.Description, @"\s+", " ", RegexOptions.None, RegexTimeout);
			unconditional.AddRange(Regex.Matches(description, @"install-process-builder(?<after>.{0,40})",
					RegexOptions.None, RegexTimeout)
				.Where(match => !match.Groups["after"].Value.Contains("after user approval", StringComparison.Ordinal))
				.Select(match => $"{toolName}: ...{match.Value}..."));
		}

		// Assert
		unconditional.Should().BeEmpty(
			because: "these contracts are what an agent reads before it calls a process tool, and clio-run "
				+ "collapses the install tool's Destructive flag - an install remedy without the approval reads "
				+ "as permission to rebuild the configuration and restart the site for every user");
	}

	[Test]
	[Description("Starts the real clio MCP server, invokes install-process-builder with an unknown environment name, and verifies a readable structured failure rather than a transport error.")]
	[AllureTag(ToolName)]
	[AllureName("install-process-builder reports invalid environment failures")]
	[AllureDescription("Calls install-process-builder with an unregistered environment name over the real MCP path and verifies the result stays a structured command-execution envelope with exit code 1 and a human-readable diagnostic.")]
	public async Task InstallProcessBuilder_Should_Report_Invalid_Environment_Failure() {
		// Arrange
		string invalidEnvironmentName = $"missing-install-process-builder-env-{Guid.NewGuid():N}";
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(5));

		// Act
		CallToolResult callResult = await CallToolAsync(context, invalidEnvironmentName);
		CommandExecutionEnvelope execution = McpCommandExecutionParser.Extract(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "an unresolvable environment is an expected command outcome, so it must come back as a normal "
				+ "command-execution envelope rather than an MCP transport error");
		execution.ExitCode.Should().Be(1,
			because: $"install-process-builder routes through the shared BaseTool resolver catch, which returns "
				+ $"FromResolverError (ExitCode=1) for an expected environment-resolution failure, not the "
				+ $"unexpected-exception code -1. Actual execution: {DescribeExecution(execution)}");
		execution.Output.Should().Contain(message => message.MessageType == LogDecoratorType.Error,
			because: "a failed execution should emit error diagnostics");
		string combinedOutput = string.Join(
			Environment.NewLine,
			(execution.Output ?? []).Select(message => $"{message.MessageType}: {message.Value}"));
		combinedOutput.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidEnvironmentName)}|environment.*not.*found|not found|not registered)",
			because: "the failure should help a human understand that the requested environment is not registered");
	}

	private static async Task<ToolContractGetResponse> GetContractAsync(ArrangeContext context, string toolName) {
		CallToolResult callResult = await context.Session.CallToolAsync(
			ToolContractGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["tool-names"] = new[] { toolName } }
			},
			context.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(
			because: "a named contract lookup for an advertised tool is a valid request shape");
		return EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(callResult);
	}

	private static async Task<CallToolResult> CallToolAsync(ArrangeContext context, string environmentName) {
		IReadOnlyCollection<string> toolNames =
			await context.Session.ListReachableToolNamesAsync(context.CancellationTokenSource.Token);
		toolNames.Should().Contain(ToolName,
			because: "the install-process-builder tool must be discoverable before the end-to-end call");
		return await context.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["environment-name"] = environmentName }
			},
			context.CancellationTokenSource.Token);
	}

	private static string DescribeExecution(CommandExecutionEnvelope execution) {
		string messages = execution.Output is null
			? "<no messages>"
			: string.Join(" | ", execution.Output.Select(message => $"{message.MessageType}: {message.Value}"));
		return $"ExitCode={execution.ExitCode}; Messages={messages}";
	}
}
