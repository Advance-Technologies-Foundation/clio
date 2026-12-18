using System.Text.Json.Nodes;
using Allure.Net.Commons;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>Exercises SEP-2640 against the clio executable without a toolkit or Creatio stand.</summary>
[TestFixture(true)]
[TestFixture(false)]
[Category("E2E")]
[Category("McpE2E.NoEnvironment")]
// [AllureNUnit] is intentionally omitted: its async synchronization context deadlocks disposal of
// the real child HTTP process the HTTP test starts. The metadata and explicit Allure steps remain.
[AllureFeature("mcp-skills")]
public sealed class McpSkillsE2ETests(bool enabled) : McpContractFixtureBase {
	private const string Root = "skill://clio-settings-triage/";
	private const string SkillUri = Root + "SKILL.md";
	private static readonly string[] SkillFiles = ["SKILL.md", "references/decisions.md"];

	private string AppSettingsJson => enabled
		? """{"Features":{"mcp-skills":true},"Autoupdate":false}"""
		: """{"Autoupdate":false}""";

	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = CreateIsolatedClioHome(AppSettingsJson);
	}

#pragma warning disable MCPEXP005 // SDK Skills preview.
	[Test]
	[AllureTag("mcp-skills")]
	[AllureName("Stdio host publishes Skills only when opted in")]
	[AllureDescription("Starts the real clio mcp-server over stdio with the mcp-skills flag on or off, then checks the Skills capability, discovery against direct lookup, the manifest, both file reads, the health call exactly as SKILL.md publishes it, and the error for an unknown skill.")]
	[Description("Only an opted-in host publishes Skills and serves both files from its verified manifest.")]
	public async Task Discover_ShouldRespectOptIn_WhenStartingStdioServer() {
		// Arrange
		using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
		CancellationToken token = timeout.Token;
		McpClient client = Session.Client;

		// Act
		bool advertised = client.ServerCapabilities.SupportsSkills();

		// Assert
		AllureApi.Step("Assert the Skills capability follows the flag", () =>
			advertised.Should().Be(enabled, because: "Skills must be opt-in at startup"));
		if (!enabled) {
			await AssertDisabledReadRejectedAsync(() => Session.ReadResourceAsync(SkillUri, token));
			return;
		}
		AllureApi.Step("Assert resources are advertised", () =>
			client.ServerCapabilities.Resources.Should().NotBeNull(because: "skill files require resources/read"));
		Skill skill = await AllureApi.Step("Get the skill by URI", async () =>
			await client.GetSkillAsync(SkillUri, cancellationToken: token));
		IList<Skill> listed = await AllureApi.Step("List the published skills", async () =>
			await client.ListSkillsAsync(cancellationToken: token));
		Skill entry = AllureApi.Step("Assert discovery publishes exactly one skill", () =>
			listed.Should().ContainSingle(because: "only the reviewed workflow is published").Which);
		AllureApi.Step("Assert discovery and direct lookup return the same URI", () =>
			entry.Uri.Should().Be(skill.Uri, because: "direct lookup and discovery must agree"));
		AllureApi.Step("Assert discovery and direct lookup return the same metadata", () =>
			JsonNode.DeepEquals(entry.Frontmatter, skill.Frontmatter).Should().BeTrue(
				because: "both discovery paths must return the same metadata"));
		AllureApi.Step("Assert discovery and direct lookup return the same manifest", () =>
			entry.Resources.Entries.Should().BeEquivalentTo(skill.Resources.Entries,
				because: "the manifest must be independent of discovery order"));
		AssertManifest(skill);
		await AssertFilesReadableAsync(client, skill, token);
		CallToolResult health = await AllureApi.Step("Call clio-run with the payload SKILL.md publishes",
			async () => await Session.CallToolRawAsync(ClioRunTool.ToolName, new Dictionary<string, object?> {
				["command"] = "check-settings-health",
				["args"] = new Dictionary<string, object?>()
			}, token));
		AllureApi.Step("Assert the published health call succeeds", () =>
			health.IsError.Should().NotBeTrue(because: "the published workflow must be usable without an environment"));
		await AllureApi.Step("Assert an unknown skill is rejected with invalid params", async () => {
			Func<Task> unknown = async () =>
				await client.GetSkillAsync("skill://unknown/SKILL.md", cancellationToken: token);
			(await unknown.Should().ThrowAsync<McpProtocolException>(because: "unknown skills must be rejected"))
				.Which.ErrorCode.Should().Be(McpErrorCode.InvalidParams, because: "SEP-2640 requires invalid params");
		});
	}

	[Test]
	[AllureTag("mcp-http")]
	[AllureName("HTTP host publishes Skills only when opted in")]
	[AllureDescription("Starts the real clio mcp-http process, which validates its container on build and serves discovery-first clients statelessly, then checks the Skills capability, the skill lookup and both file reads with the mcp-skills flag on or off.")]
	[Description("The mcp-http host advertises Skills and serves both skill files to a discovery-first client only when the feature is enabled.")]
	public async Task Discover_ShouldRespectOptIn_WhenStartingHttpServer() {
		// Arrange
		using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
		CancellationToken token = timeout.Token;
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = CreateIsolatedClioHome(AppSettingsJson, "clio-home-http");
		await using McpHttpServerSession server = await AllureApi.Step("Arrange a real clio mcp-http process",
			async () => await McpHttpServerSession.StartAsync(settings, platformApiKey: null, token));
		await using McpClient client = await AllureApi.Step("Connect a discovery-first HTTP client",
			async () => await server.ConnectAsync(platformApiKey: null, integrationCredentialsBase64: null, token));

		// Act
		bool advertised = client.ServerCapabilities.SupportsSkills();

		// Assert
		AllureApi.Step("Assert the Skills capability follows the flag over HTTP", () =>
			advertised.Should().Be(enabled, because: "the HTTP host must apply the same opt-in as stdio"));
		if (!enabled) {
			await AssertDisabledReadRejectedAsync(async () =>
				await client.ReadResourceAsync(SkillUri, cancellationToken: token));
			return;
		}
		Skill skill = await AllureApi.Step("Get the skill by URI over HTTP", async () =>
			await client.GetSkillAsync(SkillUri, cancellationToken: token));
		AssertManifest(skill);
		await AssertFilesReadableAsync(client, skill, token);
	}

	private static async Task AssertDisabledReadRejectedAsync(Func<Task> read) {
		await AllureApi.Step("Assert a known skill URI is rejected while the flag is off", async () =>
			await read.Should().ThrowAsync<McpProtocolException>(
				because: "knowing the skill URI must not bypass the feature flag"));
	}

	private static void AssertManifest(Skill skill) {
		AllureApi.Step("Assert the skill name matches its directory", () =>
			skill.Name.Should().Be("clio-settings-triage", because: "the name must match the skill directory"));
		AllureApi.Step("Assert the manifest lists exactly the reviewed files", () =>
			skill.Resources.Entries.Should().HaveCount(SkillFiles.Length,
				because: "only instructions and the reference are shipped"));
	}

	private static async Task AssertFilesReadableAsync(McpClient client, Skill skill, CancellationToken token) {
		foreach (string path in SkillFiles) {
			ReadResourceResult read = await AllureApi.Step($"Read {path} through the skill manifest", async () =>
				await client.ReadSkillResourceAsync(skill, Root + path, cancellationToken: token));
			TextResourceContents text = AllureApi.Step($"Assert {path} is returned as text", () =>
				read.Contents.Single().Should().BeOfType<TextResourceContents>(because: "both files are Markdown")
					.Which);
			AllureApi.Step($"Assert {path} carries its expected link text", () =>
				text.Text.Should().Contain(path == "SKILL.md" ? "references/decisions.md" : "settings-shape-mismatch",
					because: "the instructions must link to the diagnosis guide"));
		}
	}
#pragma warning restore MCPEXP005
}
