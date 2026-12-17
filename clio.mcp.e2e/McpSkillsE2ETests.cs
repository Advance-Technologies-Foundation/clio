using System.Text.Json.Nodes;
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
public sealed class McpSkillsE2ETests(bool enabled) : McpContractFixtureBase {
	private const string Root = "skill://clio-settings-triage/";

	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = CreateIsolatedClioHome(
			enabled ? """{"Features":{"mcp-skills":true},"Autoupdate":false}""" : """{"Autoupdate":false}""");
	}

#pragma warning disable MCPEXP005 // SDK Skills preview.
	[Test]
	[Description("Only an opted-in host publishes Skills and serves both files from its verified manifest.")]
	public async Task Discover_ShouldRespectOptIn_WhenStartingStdioServer() {
		// Arrange
		using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
		CancellationToken token = timeout.Token;
		McpClient client = Session.Client;

		// Act
		bool advertised = client.ServerCapabilities.SupportsSkills();

		// Assert
		advertised.Should().Be(enabled, because: "Skills must be opt-in at startup");
		if (!enabled) {
			Func<Task> readDisabled = async () => await Session.ReadResourceAsync(Root + "SKILL.md", token);
			await readDisabled.Should().ThrowAsync<McpProtocolException>(
				because: "knowing the skill URI must not bypass the feature flag");
			return;
		}
		client.ServerCapabilities.Resources.Should().NotBeNull(because: "skill files require resources/read");
		Skill skill = await client.GetSkillAsync(Root + "SKILL.md", cancellationToken: token);
		IList<Skill> listed = await client.ListSkillsAsync(cancellationToken: token);
		Skill entry = listed.Should().ContainSingle(because: "only the reviewed workflow is published")
			.Which;
		entry.Uri.Should().Be(skill.Uri, because: "direct lookup and discovery must agree");
		JsonNode.DeepEquals(entry.Frontmatter, skill.Frontmatter).Should().BeTrue(
			because: "both discovery paths must return the same metadata");
		entry.Resources.Entries.Should().BeEquivalentTo(skill.Resources.Entries,
			because: "the manifest must be independent of discovery order");
		skill.Name.Should().Be("clio-settings-triage", because: "the name must match the skill directory");
		skill.Resources.Entries.Should().HaveCount(2, because: "only instructions and the reference are shipped");
		foreach (string path in new[] { "SKILL.md", "references/decisions.md" }) {
			ReadResourceResult read = await client.ReadSkillResourceAsync(skill, Root + path, cancellationToken: token);
			read.Contents.Single().Should().BeOfType<TextResourceContents>(because: "both files are Markdown")
				.Which.Text.Should().Contain(path == "SKILL.md" ? "references/decisions.md" : "settings-shape-mismatch",
					because: "the instructions must link to the diagnosis guide");
		}
		CallToolResult health = await Session.CallToolAsync("check-settings-health", new Dictionary<string, object?>(), token);
		health.IsError.Should().NotBeTrue(because: "the published workflow must be usable without an environment");
		Func<Task> unknown = async () => await client.GetSkillAsync("skill://unknown/SKILL.md", cancellationToken: token);
		(await unknown.Should().ThrowAsync<McpProtocolException>(because: "unknown skills must be rejected"))
			.Which.ErrorCode.Should().Be(McpErrorCode.InvalidParams, because: "SEP-2640 requires invalid params");
	}
#pragma warning restore MCPEXP005
}
