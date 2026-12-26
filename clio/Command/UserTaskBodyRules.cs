using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Clio.Command.McpServer.Tools;

namespace Clio.Command;

/// <summary>
/// Checks the shape of a user task's C# body before it is saved: the generated half of the class is fixed, so a
/// body that does not complete it breaks the build of the whole configuration.
/// </summary>
/// <remarks>
/// Not a C# check, the build is. It catches the script-task shape - statements without a class - and a class that
/// does not carry the task's name. A file-scoped namespace is refused too: a configuration compiles as C# 7.3.
/// </remarks>
internal static class UserTaskBodyRules {

	/// <summary>Namespace the platform generates user task classes in.</summary>
	internal const string RequiredNamespace = "Terrasoft.Core.Process.Configuration";

	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(5);

	private static readonly Regex NamespaceDeclaration = Rule(@"\bnamespace\s+Terrasoft\.Core\.Process\.Configuration\s*\{");

	private static readonly Regex ExecuteOverride = Rule(@"\boverride\s+bool\s+InternalExecute\s*\(");

	/// <summary>Checks a body.</summary>
	/// <param name="body">The C# body.</param>
	/// <param name="taskName">The task's final schema name, prefix included.</param>
	/// <returns>What is wrong together with the expected skeleton, or <see langword="null"/> when the shape is right.</returns>
	internal static string FindProblem(string body, string taskName) {
		// Comments and literals are blanked first, so a commented-out class does not count.
		string code = CSharpSchemaLinter.CSharpTokens.Of(body).Code;
		List<string> missing = [];
		if (!NamespaceDeclaration.IsMatch(code)) {
			missing.Add($"'namespace {RequiredNamespace} {{ ... }}'");
		}
		if (!Rule($@"\bpartial\s+class\s+{Regex.Escape(taskName)}\b").IsMatch(code)) {
			missing.Add($"'partial class {taskName}' (the task's final name)");
		}
		if (!ExecuteOverride.IsMatch(code)) {
			missing.Add("override of InternalExecute");
		}
		return missing.Count == 0
			? null
			: $"The body of user task '{taskName}' is not saved: it has {string.Join(", ", missing.Select(part => $"no {part}"))}. "
				+ $"A user task body is one half of a class, not a list of statements. Expected shape:\n{Skeleton(taskName)}";
	}

	private static Regex Rule(string pattern) => new(pattern, RegexOptions.CultureInvariant, RegexTimeout);

	private static string Skeleton(string taskName) =>
		$$"""
		namespace {{RequiredNamespace}}
		{
			using Terrasoft.Core.Process;

			public partial class {{taskName}}
			{
				protected override bool InternalExecute(ProcessExecutingContext context) {
					// Read and set the task's parameters as properties of this class.
					return true;
				}
			}
		}
		""";
}
