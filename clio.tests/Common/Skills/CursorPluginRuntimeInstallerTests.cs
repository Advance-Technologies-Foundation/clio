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
public sealed class CursorPluginRuntimeInstallerTests {
	private static string Root => OperatingSystem.IsWindows() ? @"C:\" : "/";

	private MockFileSystem _mockFileSystem = null!;
	private CursorPluginRuntimeInstaller _sut = null!;
	private string _source = null!;
	private string _target = null!;

	[SetUp]
	public void SetUp() {
		_mockFileSystem = new MockFileSystem(new Dictionary<string, MockFileData>(), Root);
		_sut = new CursorPluginRuntimeInstaller(new Clio.Common.FileSystem(_mockFileSystem));
		_source = Path.Combine(Root, "src", "toolkit");
		_target = Path.Combine(Root, "home", ".cursor", "plugins", "local", "toolkit");
	}

	private static string In(string root, string relativePath) => Path.Combine([root, .. relativePath.Split('/')]);

	private void AddSource(string relativePath, string content = "x") =>
		_mockFileSystem.AddFile(In(_source, relativePath), new MockFileData(content));

	private void AddManifest(string json) => AddSource(".release-manifest.json", json);

	private bool Installed(string relativePath) => _mockFileSystem.File.Exists(In(_target, relativePath));

	private const string PreviousInstallFile = "skills/previous/SKILL.md";

	private void AddPreviousInstall() =>
		_mockFileSystem.AddFile(In(_target, PreviousInstallFile), new MockFileData("previous"));

	[Test]
	[Description("A flat release tree is installed with the files of every listed directory, nested ones included.")]
	public void Install_ShouldCopyDirectoryContents_ForFlatTree() {
		// Arrange
		AddManifest("{\"plugin_runtime\":[\"AGENTS.md\",\"context\",\"skills\"]}");
		AddSource("AGENTS.md");
		AddSource("context/INDEX.md");
		AddSource("skills/README.md");
		AddSource("skills/creatio-app-orchestrator/references/orchestration-contract.md");

		// Act
		_sut.Install(_source, _target);

		// Assert
		Installed("AGENTS.md").Should().BeTrue(because: "a listed file is copied");
		Installed("context/INDEX.md").Should().BeTrue(because: "a listed directory is copied with its files");
		Installed("skills/README.md").Should().BeTrue(because: "files at the top of a listed directory are copied");
		Installed("skills/creatio-app-orchestrator/references/orchestration-contract.md").Should().BeTrue(
			because: "nested directories of a listed directory are copied");
	}

	[Test]
	[Description("Python caches and node_modules are left out at every depth.")]
	public void Install_ShouldSkipCachesAndNodeModules_AtEveryDepth() {
		// Arrange
		AddManifest("{\"plugin_runtime\":[\"runtime\"]}");
		AddSource("runtime/version_check.py");
		AddSource("runtime/version_check.pyc");
		AddSource("runtime/__pycache__/a.pyc");
		AddSource("runtime/scripts/__pycache__/b.pyc");
		AddSource("runtime/scripts/tool.py");
		AddSource("runtime/scripts/tool.pyc");
		AddSource("runtime/engine/node_modules/pkg/index.js");

		// Act
		_sut.Install(_source, _target);

		// Assert
		Installed("runtime/version_check.py").Should().BeTrue(because: "ordinary files are copied");
		Installed("runtime/scripts/tool.py").Should().BeTrue(because: "nested ordinary files are copied");
		Installed("runtime/version_check.pyc").Should().BeFalse(because: "compiled Python is not part of the plugin");
		Installed("runtime/scripts/tool.pyc").Should().BeFalse(because: "compiled Python is skipped at any depth");
		_mockFileSystem.Directory.Exists(In(_target, "runtime/__pycache__")).Should().BeFalse(
			because: "Python caches are not part of the plugin");
		_mockFileSystem.Directory.Exists(In(_target, "runtime/scripts/__pycache__")).Should().BeFalse(
			because: "Python caches are skipped at any depth");
		_mockFileSystem.Directory.Exists(In(_target, "runtime/engine/node_modules")).Should().BeFalse(
			because: "node_modules is not part of the plugin, as in the toolkit's build");
	}

	[Test]
	[Description("A layered source checkout is assembled through the manifest's sources into the flat plugin tree.")]
	public void Install_ShouldAssembleMappedSources_ForLayeredCheckout() {
		// Arrange
		AddManifest("""
			{
			  "plugin_runtime": ["AGENTS.md", "skills", "hooks"],
			  "sources": {
			    "skills/README.md": "toolkit/skills/README.md",
			    "skills/creatio-app-orchestrator": "toolkit/skills/creatio-app-orchestrator",
			    "skills/creatio-app-orchestrator/engine/plan-validator.mjs": "toolkit/engines/plan-validator/plan-validator.mjs",
			    "skills/creatio-ui-guidelines": "portable/wrappers/creatio-ui-guidelines",
			    "hooks/hooks.json": "toolkit/hooks/hooks.json",
			    "installer-only/x": "toolkit/x"
			  }
			}
			""");
		AddSource("AGENTS.md");
		AddSource("toolkit/skills/README.md");
		AddSource("toolkit/skills/creatio-app-orchestrator/SKILL.md");
		AddSource("toolkit/skills/creatio-app-orchestrator/engine/README.md");
		AddSource("toolkit/skills/creatio-app-orchestrator/references/orchestration-contract.md");
		AddSource("toolkit/engines/plan-validator/plan-validator.mjs");
		AddSource("portable/wrappers/creatio-ui-guidelines/SKILL.md");
		AddSource("toolkit/hooks/hooks.json");

		// Act
		_sut.Install(_source, _target);

		// Assert
		Installed("skills/README.md").Should().BeTrue(because: "a file key is built from its mapped source file");
		Installed("skills/creatio-app-orchestrator/references/orchestration-contract.md").Should().BeTrue(
			because: "a directory key is built from its mapped source directory");
		Installed("skills/creatio-app-orchestrator/engine/plan-validator.mjs").Should().BeTrue(
			because: "a deeper key is laid over the directory built for its parent");
		Installed("skills/creatio-app-orchestrator/engine/README.md").Should().BeTrue(
			because: "the overlay merges into the parent's files instead of replacing them");
		Installed("skills/creatio-ui-guidelines/SKILL.md").Should().BeTrue(because: "every layer is assembled");
		Installed("hooks/hooks.json").Should().BeTrue(because: "every listed path takes its mapped sources");
		_mockFileSystem.Directory.Exists(In(_target, "toolkit")).Should().BeFalse(
			because: "source layers are not installed under their own names");
		_mockFileSystem.Directory.Exists(In(_target, "installer-only")).Should().BeFalse(
			because: "a mapped path outside plugin_runtime is not installed");
	}

	[Test]
	[Description("A layered checkout that keeps a mapped path beside its source is refused, as in the toolkit's build.")]
	public void Install_ShouldThrow_WhenMappedPathIsKeptBesideItsSource() {
		// Arrange
		AddManifest("""
			{"plugin_runtime": ["skills"], "sources": {"skills/a": "toolkit/skills/a"}}
			""");
		AddSource("toolkit/skills/a/SKILL.md");
		AddSource("skills/a/SKILL.md");
		AddPreviousInstall();

		// Act
		Action act = () => _sut.Install(_source, _target);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "the installed tree would carry files that its source does not hold")
			.WithMessage("*skills/a*beside its source*");
		Installed(PreviousInstallFile).Should().BeTrue(because: "a refused manifest leaves the previous install as it was");
	}

	[Test]
	[Description("A manifest that maps an installed path to a missing source is refused instead of installing a tree with a hole.")]
	public void Install_ShouldThrow_WhenMappedSourceIsMissing() {
		// Arrange
		AddManifest("""
			{"plugin_runtime": ["AGENTS.md", "skills"], "sources": {"skills/a": "toolkit/skills/a"}}
			""");
		AddSource("AGENTS.md");
		AddSource("skills/b/SKILL.md");
		AddPreviousInstall();

		// Act
		Action act = () => _sut.Install(_source, _target);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a stale manifest must not install a partial plugin")
			.WithMessage("*maps 'skills/a' to missing source 'toolkit/skills/a'*");
		Installed(PreviousInstallFile).Should().BeTrue(because: "a refused manifest leaves the previous install as it was");
		Installed("AGENTS.md").Should().BeFalse(because: "nothing is copied before the whole manifest is checked");
	}

	[TestCase("../outside")]
	[TestCase("toolkit/../../outside")]
	[Description("A sources entry that leaves the checkout is refused before anything is copied.")]
	public void Install_ShouldThrow_WhenMappedSourceEscapesTheCheckout(string mappedSource) {
		// Arrange
		AddManifest("{\"plugin_runtime\": [\"skills\"], \"sources\": {\"skills/a\": \"" + mappedSource + "\"}}");
		AddPreviousInstall();

		// Act
		Action act = () => _sut.Install(_source, _target);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the manifest comes from an untrusted checkout")
			.WithMessage("*Unsafe*");
		Installed(PreviousInstallFile).Should().BeTrue(because: "a refused manifest leaves the previous install as it was");
	}

	[TestCase("../outside")]
	[TestCase("skills/../../outside")]
	[Description("A plugin_runtime entry that leaves its root is refused before the previous install is touched.")]
	public void Install_ShouldThrow_WhenRuntimeEntryEscapesItsRoot(string runtimeEntry) {
		// Arrange
		AddManifest("{\"plugin_runtime\": [\"AGENTS.md\", \"" + runtimeEntry + "\"]}");
		AddSource("AGENTS.md");
		AddPreviousInstall();

		// Act
		Action act = () => _sut.Install(_source, _target);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the manifest comes from an untrusted checkout")
			.WithMessage("*Unsafe*");
		Installed(PreviousInstallFile).Should().BeTrue(because: "a refused manifest leaves the previous install as it was");
		Installed("AGENTS.md").Should().BeFalse(because: "nothing is copied before the whole manifest is checked");
	}

	[TestCase("skills/../../outside")]
	[TestCase("../outside")]
	[Description("A sources key that leaves its root is refused before the previous install is touched.")]
	public void Install_ShouldThrow_WhenMappedKeyEscapesItsRoot(string mappedKey) {
		// Arrange
		AddManifest("{\"plugin_runtime\": [\"skills\"], \"sources\": {\"" + mappedKey + "\": \"toolkit/skills/a\"}}");
		AddSource("toolkit/skills/a/SKILL.md");
		AddPreviousInstall();

		// Act
		Action act = () => _sut.Install(_source, _target);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the manifest comes from an untrusted checkout")
			.WithMessage("*Unsafe*");
		Installed(PreviousInstallFile).Should().BeTrue(because: "a refused manifest leaves the previous install as it was");
	}

	[Test]
	[Description("A reinstall replaces the previous plugin, so files the source no longer holds are gone.")]
	public void Install_ShouldRemoveStaleFiles_FromPreviousInstall() {
		// Arrange
		AddManifest("{\"plugin_runtime\": [\"skills\"]}");
		AddSource("skills/current/SKILL.md");
		AddPreviousInstall();
		_mockFileSystem.AddFile(In(_target, "dropped-from-manifest.md"), new MockFileData("stale"));

		// Act
		_sut.Install(_source, _target);

		// Assert
		Installed("skills/current/SKILL.md").Should().BeTrue(because: "the current source is installed");
		Installed(PreviousInstallFile).Should().BeFalse(because: "a file the source no longer holds is removed");
		Installed("dropped-from-manifest.md").Should().BeFalse(
			because: "a path dropped from plugin_runtime is removed too");
	}

	[Test]
	[Description("A sources key equal to its installed path is laid over the source path of the same name, as in the toolkit's build.")]
	public void Install_ShouldLayMappedSourceOverOwnPath_WhenKeyIsTheInstalledPath() {
		// Arrange
		AddManifest("""
			{"plugin_runtime": ["skills"], "sources": {"skills": "toolkit/skills"}}
			""");
		AddSource("skills/own/SKILL.md", "own");
		AddSource("skills/both/SKILL.md", "own");
		AddSource("toolkit/skills/mapped/SKILL.md", "mapped");
		AddSource("toolkit/skills/both/SKILL.md", "mapped");

		// Act
		_sut.Install(_source, _target);

		// Assert
		Installed("skills/own/SKILL.md").Should().BeTrue(because: "the source path of the same name is the base");
		Installed("skills/mapped/SKILL.md").Should().BeTrue(because: "the mapped source is laid over it");
		_mockFileSystem.File.ReadAllText(In(_target, "skills/both/SKILL.md")).Should().Be("mapped",
			because: "the mapped source wins where both hold a file");
	}
}
