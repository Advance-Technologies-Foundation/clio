using System;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Extensions.Skills;

namespace Clio.Command.McpServer;

/// <summary>Registers only the reviewed, assembly-embedded files of the MCP Skills preview.</summary>
internal static class McpSkills {
	internal const string FeatureName = "mcp-skills";

#pragma warning disable MCPEXP005 // The 2.4.1 Skills extension is experimental.
	internal static void Register(IMcpServerBuilder builder) {
		builder.WithSkillPackages([McpServerSkillPackage.Create([
			ReadFile("SKILL.md"),
			ReadFile("references/decisions.md")
		])]);
	}

	private static McpServerSkillFile ReadFile(string path) {
		using Stream stream = typeof(McpSkills).Assembly.GetManifestResourceStream("clio-settings-triage/" + path)
			?? throw new InvalidOperationException($"Missing embedded skill file: {path}");
		using StreamReader reader = new(stream);
		return McpServerSkillFile.FromText(path, reader.ReadToEnd(), "text/markdown");
	}
#pragma warning restore MCPEXP005
}
