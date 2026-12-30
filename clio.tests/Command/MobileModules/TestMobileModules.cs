using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using Clio.Command.McpServer;
using Clio.Command.MobileModules;

namespace Clio.Tests.Command;

/// <summary>A clio workspace with module manifests, for the tests of custom mobile components.</summary>
internal static class TestMobileModules {

	internal const string DealSummaryManifest = """
		{"manifestVersion":1,"module":"UsrPackage.UsrDealModule","viewElements":[
			{"type":"usr.DealSummary","inputs":["title","progress"],"outputs":["openRecord"]}]}
		""";

	internal static readonly string WorkspaceRoot = MockUnixSupport.Path(@"C:\work\app");

	/// <summary>A file system with one workspace; each manifest is the only one of its package.</summary>
	internal static MockFileSystem Workspace(params string[] manifests) {
		MockFileSystem fileSystem = new();
		fileSystem.AddFile(fileSystem.Path.Combine(WorkspaceRoot, ".clio", "workspaceSettings.json"), new MockFileData("{}"));
		for (int i = 0; i < manifests.Length; i++) {
			fileSystem.AddFile(ManifestPath(fileSystem, $"UsrPackage{i}", "UsrModule"), new MockFileData(manifests[i]));
		}
		return fileSystem;
	}

	internal static string ManifestPath(MockFileSystem fileSystem, string package, string module) =>
		fileSystem.Path.Combine(WorkspaceRoot, "packages", package, "Files", "src", "mobile", module, "module-manifest.json");

	/// <summary>A reader over the file system; without one it finds no workspace.</summary>
	internal static IMobileModuleManifestReader Reader(MockFileSystem fileSystem = null,
			McpHostTransportKind transport = McpHostTransportKind.Stdio) =>
		new MobileModuleManifestReader(fileSystem ?? new MockFileSystem(), () => transport);

	internal static IMobileCustomComponentChecker Checker(MockFileSystem fileSystem = null) =>
		new MobileCustomComponentChecker(Reader(fileSystem));

	/// <summary>A mobile page body that inserts one element per type.</summary>
	internal static string Body(params string[] types) {
		List<string> operations = [];
		for (int i = 0; i < types.Length; i++) {
			operations.Add($$"""{"operation":"insert","name":"Element{{i}}","parentName":"Main","propertyName":"items","index":{{i}},"values":{"type":"{{types[i]}}" } }""");
		}
		return $$"""{"viewConfigDiff":[{{string.Join(",", operations)}}],"viewModelConfigDiff":[],"modelConfigDiff":[]}""";
	}
}
