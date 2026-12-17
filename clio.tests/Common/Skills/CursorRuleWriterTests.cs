using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using Clio.Common.Skills;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Common.Skills;

[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public sealed class CursorRuleWriterTests {
	private static string Root => OperatingSystem.IsWindows() ? @"C:\" : "/";

	private MockFileSystem _mockFileSystem = null!;
	private CursorRuleWriter _sut = null!;
	private string _pluginDir = null!;
	private string _rulePath = null!;
	private string _mcpPath = null!;

	[SetUp]
	public void SetUp() {
		_mockFileSystem = new MockFileSystem(new Dictionary<string, MockFileData>(), Root);
		_sut = new CursorRuleWriter(new Clio.Common.FileSystem(_mockFileSystem));
		_pluginDir = P("home", ".cursor", "plugins", "local", "creatio-ai-app-development-toolkit");
		_rulePath = P("home", ".cursor", "rules", "creatio-app-orchestrator.mdc");
		_mcpPath = P("home", ".cursor", "mcp.json");
	}

	private static string P(params string[] parts) {
		string path = Root;
		foreach (string part in parts) {
			path = Path.Combine(path, part);
		}

		return path;
	}

	private string PluginFile(params string[] segments) {
		string path = _pluginDir;
		foreach (string segment in segments) {
			path = Path.Combine(path, segment);
		}

		return path;
	}

	private void AddSkillLayout() {
		_mockFileSystem.AddFile(PluginFile("skills", "creatio-app-orchestrator", "SKILL.md"), new MockFileData("skill"));
		_mockFileSystem.AddFile(
			PluginFile("skills", "creatio-app-orchestrator", "references", "orchestration-contract.md"),
			new MockFileData("contract"));
	}

	private string WriteAndRead() {
		_sut.WriteOrchestratorRule(_rulePath, _pluginDir, _mcpPath);
		return _mockFileSystem.File.ReadAllText(_rulePath);
	}

	[Test]
	[Description("With the toolkit's skill layout, the rule reads the orchestrator skill first and its references next.")]
	public void WriteOrchestratorRule_ShouldReadSkillThenReferences_WhenSkillLayoutIsInstalled() {
		// Arrange
		AddSkillLayout();
		string skill = PluginFile("skills", "creatio-app-orchestrator", "SKILL.md");
		string contract = PluginFile("skills", "creatio-app-orchestrator", "references", "orchestration-contract.md");
		string environment = PluginFile("skills", "creatio-app-orchestrator", "references", "environment-setup.md");
		string requirements = PluginFile("skills", "creatio-app-orchestrator", "references", "requirements-gathering.md");

		// Act
		string rule = WriteAndRead();

		// Assert
		rule.Should().Contain($"1. Read `{skill}`", because: "the orchestrator skill is the entrypoint and is read first");
		rule.Should().Contain($"2. Read `{contract}` for the active orchestration contract",
			because: "the orchestration contract moved into the skill's references");
		rule.Should().Contain($"read `{environment}`", because: "environment setup moved into the skill's references");
		rule.Should().Contain($"read `{requirements}`", because: "requirements gathering moved into the skill's references");
		rule.Should().Contain(PluginFile("skills", "creatio-app-orchestrator", "references", "business-checklist.md"),
			because: "requirements gathering is read together with the business checklist, as in the toolkit's rule");
		rule.Should().Contain(PluginFile("skills", "creatio-app-orchestrator", "references", "app-implementation.md"),
			because: "implementation guidance is part of the toolkit's load order");
		rule.Should().Contain(PluginFile("skills", "creatio-app-orchestrator", "engine", "plan-validator.mjs"),
			because: "the Business Plan is validated with the skill's plan validator");
		rule.Should().Contain("3. Read `get-guidance name=product-telemetry`",
			because: "telemetry consent and payload shape come from clio's product-telemetry guidance");
		rule.Should().Contain("4. Read `get-guidance name=core-rules` and `get-guidance name=routing`",
			because: "the platform rules and the routing map come from clio's guidance");
		rule.Should().Contain("invoked via `clio-run <command>`",
			because: "tools that are not resident are called through clio-run");
		rule.IndexOf(skill, StringComparison.Ordinal).Should().BeLessThan(rule.IndexOf(contract, StringComparison.Ordinal),
			because: "SKILL.md comes before the contract in the load order");
	}

	[Test]
	[Description("With the toolkit's skill layout, the rule names no path the toolkit moved into the skill.")]
	public void WriteOrchestratorRule_ShouldNotReferenceMovedPaths_WhenSkillLayoutIsInstalled() {
		// Arrange
		AddSkillLayout();

		// Act
		string rule = WriteAndRead();

		// Assert
		rule.Should().NotContain(PluginFile("AGENTS.md"), because: "AGENTS.md no longer holds the orchestration contract");
		rule.Should().NotContain(PluginFile("context", "INDEX.md"), because: "context/INDEX.md was removed from the workflow");
		rule.Should().NotContain(PluginFile("runbooks"), because: "the runbooks moved into the skill's references");
		rule.Should().NotContain("mcp_client.py", because: "the runtime scripts are no longer shipped");
		rule.Should().NotContain("workflow_validators.py", because: "the runtime scripts are no longer shipped");
	}

	[Test]
	[Description("With the toolkit's skill layout, the Business Plan format rule points at the skill's orchestration contract.")]
	public void WriteOrchestratorRule_ShouldPointCoreRuleAtContract_WhenSkillLayoutIsInstalled() {
		// Arrange
		AddSkillLayout();
		string contract = PluginFile("skills", "creatio-app-orchestrator", "references", "orchestration-contract.md");

		// Act
		string rule = WriteAndRead();

		// Assert
		rule.Should().Contain($"Business Plan format defined by `{contract}`",
			because: "the Business Plan format is defined by the orchestration contract");
		rule.Should().Contain("`get-guidance name=mobile-page-modification`",
			because: "the toolkit's rule requires reading the mobile page guidance before any page edit");
		rule.Should().Contain($"registered in `{_mcpPath}`", because: "the rule names the Cursor mcp.json");
		rule.Should().StartWith("---\n", because: "the rule keeps its Cursor front matter");
	}

	[Test]
	[Description("A toolkit release without the skill's references keeps the earlier load order, whose paths it still ships.")]
	public void WriteOrchestratorRule_ShouldKeepLegacyLoadOrder_WhenSkillReferencesAreMissing() {
		// Arrange
		_mockFileSystem.AddFile(PluginFile("skills", "creatio-app-orchestrator", "SKILL.md"), new MockFileData("skill"));

		// Act
		string rule = WriteAndRead();

		// Assert
		rule.Should().Contain($"1. Read `{PluginFile("AGENTS.md")}` for the active orchestration contract",
			because: "a release before the skill layout keeps the contract in AGENTS.md");
		rule.Should().Contain(PluginFile("context", "INDEX.md"), because: "that release still ships context/INDEX.md");
		rule.Should().Contain(PluginFile("runbooks", "01-environment-setup.md"), because: "that release still ships the runbooks");
		rule.Should().Contain($"Business Plan format defined by `{PluginFile("AGENTS.md")}`",
			because: "that release defines the Business Plan format in AGENTS.md");
		rule.Should().NotContain("orchestration-contract.md", because: "that release has no orchestration contract reference");
		rule.Should().Contain(PluginFile("runtime", "scripts", "mcp_client.py"),
			because: "that release still ships the runtime helper scripts");
		rule.Should().NotContain("mobile-page-modification",
			because: "the pages rule belongs to the skill layout's rule, not to the earlier one");
	}

	[Test]
	[Description("Writing the rule creates the rules directory when it does not exist yet.")]
	public void WriteOrchestratorRule_ShouldCreateRulesDirectory_WhenMissing() {
		// Arrange
		AddSkillLayout();

		// Act
		_sut.WriteOrchestratorRule(_rulePath, _pluginDir, _mcpPath);

		// Assert
		_mockFileSystem.File.Exists(_rulePath).Should().BeTrue(because: "the rule is written even into a new rules directory");
	}
}
