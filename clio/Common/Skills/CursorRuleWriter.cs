namespace Clio.Common.Skills;

/// <summary>
/// Default <see cref="ICursorRuleWriter"/> — a C# port of the toolkit installer's
/// <c>render_cursor_rule</c> / <c>render_load_order</c>, with the orchestrator skill's
/// <c>SKILL.md</c> read first.
/// </summary>
/// <remarks>
/// Toolkit 2.0.0 moved the app workflow out of <c>AGENTS.md</c>, <c>context/INDEX.md</c> and
/// <c>runbooks/</c> into the <c>creatio-app-orchestrator</c> skill and its <c>references/</c>
/// folder. A toolkit release that predates that move has no
/// <c>skills/creatio-app-orchestrator/references/orchestration-contract.md</c>; for it the rule
/// keeps the earlier load order, so a clio released before the toolkit still writes a rule whose
/// paths exist.
/// </remarks>
public sealed class CursorRuleWriter(IFileSystem fileSystem) : ICursorRuleWriter {
	private const string OrchestratorPath = "skills/creatio-app-orchestrator";
	private const string ReferencesPath = OrchestratorPath + "/references";
	private const string OrchestrationContractPath = ReferencesPath + "/orchestration-contract.md";
	private const string LegacyOrchestrationContractPath = "AGENTS.md";

	private const string PagesRule =
		"- Pages are separate for web and mobile: before any page edit, read " +
		"`get-guidance name=mobile-page-modification` and target web, mobile, or both as the requirement needs. " +
		"Required even in autonomous/pre-approved runs.\n";

	private readonly IFileSystem _fileSystem = fileSystem;

	/// <inheritdoc />
	public void WriteOrchestratorRule(string ruleFilePath, string installedPluginDir, string mcpConfigPath) {
		string directory = _fileSystem.GetDirectoryInfo(ruleFilePath).Parent?.FullName;
		if (!string.IsNullOrEmpty(directory)) {
			_fileSystem.CreateDirectoryIfNotExists(directory);
		}

		_fileSystem.WriteAllTextToFile(ruleFilePath, RenderRule(installedPluginDir, mcpConfigPath));
	}

	private string RenderRule(string pluginRoot, string mcpConfigPath) {
		bool skillLayout = _fileSystem.ExistsFile(RepoFile(pluginRoot, OrchestrationContractPath));
		string contractPath = skillLayout ? OrchestrationContractPath : LegacyOrchestrationContractPath;
		return "---\n" +
			"description: Use when creating Creatio app Business Plans, " +
			"technical implementation handoffs, or applying the approved plan through clio MCP.\n" +
			"alwaysApply: false\n" +
			"---\n" +
			"\n" +
			"# Creatio App Orchestrator\n" +
			"\n" +
			"Entrypoint for the Creatio AI App Development Toolkit (CAADT) workflow.\n" +
			"\n" +
			$"Toolkit repository is installed at: `{pluginRoot}`\n" +
			"\n" +
			"## Load Order\n" +
			"\n" +
			(skillLayout ? RenderLoadOrder(pluginRoot) : RenderLegacyLoadOrder(pluginRoot)) +
			"\n" +
			"## Core Rules\n" +
			"\n" +
			(skillLayout ? PagesRule : string.Empty) +
			"- Keep the visible planning artifact in the BA-style Business Plan format defined by " +
			$"`{RepoFile(pluginRoot, contractPath)}`.\n" +
			"- Resolve executable clio MCP tool contracts through `get-tool-contract`; do not invent payload shapes.\n" +
			$"- The `clio` MCP server is registered in `{mcpConfigPath}`.\n";
	}

	private string RenderLoadOrder(string pluginRoot) {
		string requirements = RepoFile(pluginRoot, $"{ReferencesPath}/requirements-gathering.md");
		return
			$"1. Read `{RepoFile(pluginRoot, $"{OrchestratorPath}/SKILL.md")}` for the orchestrator's flows, gates " +
			"and the \"Product telemetry\" section with the event checkpoints.\n" +
			$"2. Read `{RepoFile(pluginRoot, OrchestrationContractPath)}` for the active orchestration contract.\n" +
			"3. Read `get-guidance name=product-telemetry` for telemetry consent and payload shape.\n" +
			"4. Read `get-guidance name=core-rules` and `get-guidance name=routing`; routing names the clio articles " +
			"of the current task.\n" +
			$"5. For environment setup, read `{RepoFile(pluginRoot, $"{ReferencesPath}/environment-setup.md")}`.\n" +
			$"6. For requirements gathering, read `{requirements}` together with " +
			$"`{RepoFile(pluginRoot, $"{ReferencesPath}/business-checklist.md")}`.\n" +
			"7. For implementation and scaffolding (including the transient section-creation failure playbook), " +
			$"read `{RepoFile(pluginRoot, $"{ReferencesPath}/app-implementation.md")}`.\n" +
			"8. For executable helper behavior: resident tools (`get-tool-contract` index: `resident=true`) " +
			"are called natively; every other tool is invoked via `clio-run <command>`. " +
			$"Validate the Business Plan with the command in `{requirements}` using " +
			$"`{RepoFile(pluginRoot, $"{OrchestratorPath}/engine/plan-validator.mjs")}`.\n";
	}

	private string RenderLegacyLoadOrder(string pluginRoot) =>
		$"1. Read `{RepoFile(pluginRoot, LegacyOrchestrationContractPath)}` for the active orchestration contract.\n" +
		$"2. Read `{RepoFile(pluginRoot, "context/INDEX.md")}` to choose the smallest relevant reference set.\n" +
		$"3. For environment setup, read `{RepoFile(pluginRoot, "runbooks/01-environment-setup.md")}`.\n" +
		$"4. For requirements gathering, read `{RepoFile(pluginRoot, "runbooks/02-requirements-gathering.md")}`.\n" +
		$"5. For executable helper behavior, use `{RepoFile(pluginRoot, "runtime/scripts/mcp_client.py")}` " +
		$"and `{RepoFile(pluginRoot, "runtime/scripts/workflow_validators.py")}`.\n";

	private string RepoFile(string root, string relativePath) =>
		_fileSystem.Combine([root, .. relativePath.Split('/')]);
}
