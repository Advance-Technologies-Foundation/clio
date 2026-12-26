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
	/// <param name="executeElsewhere">
	/// Whether InternalExecute of this task is in a source-code schema with the other half of the class: the body must then
	/// not declare it, because a second declaration breaks the build.
	/// </param>
	/// <returns>What is wrong together with the expected skeleton, or <see langword="null"/> when the shape is right.</returns>
	internal static string FindProblem(string body, string taskName, bool executeElsewhere = false) {
		// Comments and literals are blanked first, so a commented-out class does not count.
		string code = CSharpSchemaLinter.CSharpTokens.Of(body).Code;
		List<string> missing = [];
		if (!NamespaceDeclaration.IsMatch(code)) {
			missing.Add($"'namespace {RequiredNamespace} {{ ... }}'");
		}
		if (!Rule($@"\bpartial\s+class\s+{Regex.Escape(taskName)}\b").IsMatch(code)) {
			missing.Add($"'partial class {taskName}' (the task's final name)");
		}
		bool declaresExecute = ExecuteOverride.IsMatch(code);
		if (executeElsewhere && declaresExecute) {
			return $"The body of user task '{taskName}' is not saved: it declares InternalExecute, and this task keeps that method in "
				+ $"a C# source-code schema with the other half of the class, '{OtherHalfName(taskName)}'. Leave the method out "
				+ "here and change it in that schema.";
		}
		if (!executeElsewhere && !declaresExecute) {
			missing.Add("override of InternalExecute");
		}
		return missing.Count == 0
			? null
			: $"The body of user task '{taskName}' is not saved: it has {string.Join(", ", missing.Select(part => $"no {part}"))}. "
				+ $"A user task body is one half of a class, not a list of statements. Expected shape:\n{Skeleton(taskName, executeElsewhere)}";
	}

	/// <summary>The source-code schema that by convention has the other half of a partial task's class.</summary>
	/// <param name="taskName">The task's schema name.</param>
	internal static string OtherHalfName(string taskName) => taskName + "Partial";

	/// <summary>Whether a body has its own override of InternalExecute.</summary>
	/// <param name="body">The C# body.</param>
	internal static bool DeclaresExecute(string body) =>
		ExecuteOverride.IsMatch(CSharpSchemaLinter.CSharpTokens.Of(body).Code);

	private static Regex Rule(string pattern) => new(pattern, RegexOptions.CultureInvariant, RegexTimeout);

	private static string Skeleton(string taskName, bool executeElsewhere) => executeElsewhere
		? $$"""
		namespace {{RequiredNamespace}}
		{
			public partial class {{taskName}}
			{
				// InternalExecute of this task is in a source-code schema with the other half of this class.
			}
		}
		"""
		: $$"""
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
