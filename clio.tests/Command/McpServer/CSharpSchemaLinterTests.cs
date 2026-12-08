using System.Collections.Generic;
using System.Linq;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The C# source-schema rules ported from the migration toolkit's <c>engine/csharp.mjs</c> (ENG-108584): each rule with
/// cases that report and cases that stay silent, the toolkit's rule ids, and the <see cref="PageBodyLintFinding.Data"/>
/// the toolkit decides severity from.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
internal class CSharpSchemaLinterTests {

	private static List<PageBodyLintFinding> Findings(string source, string rule, string schemaName = "UsrHelper",
		string prefix = "Usr") =>
		CSharpSchemaLinter.Lint(schemaName, source, prefix).Where(f => f.Rule == rule).ToList();

	private static string Schema(string members, string usings = "using System;") =>
		usings + "\nnamespace Terrasoft.Configuration\n{\n\tpublic class UsrHelper\n\t{\n" + members + "\n\t}\n}\n";

	[Test]
	[Description("The rule ids are the toolkit's, so a finding maps one-to-one onto the toolkit gate's rows")]
	public void RuleIds_ShouldEqualTheToolkitIds() {
		// Arrange
		string[] toolkitIds = ["csharp-netframework-api", "csharp-schema-prefix", "csharp-in-process-counter"];

		// Act
		string[] ids = [CSharpSchemaLinter.RuleNetFrameworkApi, CSharpSchemaLinter.RuleSchemaPrefix,
			CSharpSchemaLinter.RuleInProcessCounter];

		// Assert
		ids.Should().Equal(toolkitIds, because: "clio detects and the toolkit decides severity by these ids");
	}

	#region csharp-netframework-api

	[TestCase("using System.Web;", "System.Web", 1, 1)]
	[TestCase("using System.Web.Mvc;", "System.Web", 1, 1)]
	[TestCase("using Ctx = System.Web.HttpContext;", "System.Web", 1, 1)]
	[Description("A using of System.Web, alias form included, is one finding on its line")]
	public void NetFrameworkApi_ShouldReport_SystemWebUsing(string usings, string api, int line, int column) {
		// Arrange
		string source = Schema("\t\tpublic void Run() { }", usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleNetFrameworkApi);

		// Assert
		findings.Should().ContainSingle(because: "one line holds one framework-only reference, however many patterns match it");
		findings[0].Line.Should().Be(line, because: "the using is on the first line");
		findings[0].Column.Should().Be(column, because: "the finding points at the start of the using");
		findings[0].Severity.Should().Be(LintSeverity.Warning, because: "clio detects, the caller decides severity");
		findings[0].Data["api"].Should().Be(api, because: "the toolkit reads which API was found from data");
	}

	[TestCase("var user = HttpContext.Current.User;", "HttpContext.Current")]
	[TestCase("var path = HttpRuntime.AppDomainAppPath;", "HttpRuntime")]
	[TestCase("var t = typeof(System.Runtime.Remoting.ObjectHandle);", "System.Runtime.Remoting")]
	[TestCase("var t = typeof(System.EnterpriseServices.ServicedComponent);", "System.EnterpriseServices")]
	[TestCase("var d = AppDomain.CreateDomain(\"x\");", "AppDomain.CreateDomain")]
	[TestCase("var c = System.Web.HttpContext.Current;", "System.Web")]
	[Description("Each .NET Framework-only API in code is reported with its name")]
	public void NetFrameworkApi_ShouldReport_FrameworkOnlyApi(string statement, string api) {
		// Arrange
		string source = Schema("\t\tpublic void Run() {\n\t\t\t" + statement + "\n\t\t}");

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleNetFrameworkApi);

		// Assert
		findings.Should().ContainSingle(because: $"`{statement}` does not compile on .NET 8");
		findings[0].Data["api"].Should().Be(api, because: "the first pattern that matches on the line names the API");
		findings[0].Line.Should().Be(7, because: "the statement is on line 7 of the schema");
	}

	[TestCase("using System.Web.Http.Abstractions;")]
	[TestCase("using Terrasoft.Web.Http.Abstractions;")]
	[Description("The cross-runtime HTTP abstractions are not framework-only")]
	public void NetFrameworkApi_ShouldNotReport_HttpAbstractions(string usings) {
		// Arrange
		string source = Schema("\t\tpublic void Run() { var c = HttpContextAccessor.GetInstance(); }", usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleNetFrameworkApi);

		// Assert
		findings.Should().BeEmpty(because: "the abstractions compile on .NET Framework and .NET 8 alike");
	}

	[Test]
	[Description("A framework-only name in a comment or a string literal is no reference")]
	public void NetFrameworkApi_ShouldNotReport_CommentsAndStrings() {
		// Arrange
		string source = Schema(
			"\t\t// HttpContext.Current is gone on .NET 8\n"
			+ "\t\t/* using System.Web; */\n"
			+ "\t\tprivate const string Note = \"System.Web.HttpContext\";\n"
			+ "\t\tprivate const string Verbatim = @\"HttpRuntime.Cache \"\" and more\";\n"
			+ "\t\tprivate const string Raw = \"\"\"\n AppDomain.CreateDomain \n\"\"\";\n"
			+ "\t\tprivate const char Quote = '\"';\n"
			+ "\t\tprivate string Interpolated(int n) => $\"System.EnterpriseServices {n}\";");

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleNetFrameworkApi);

		// Assert
		findings.Should().BeEmpty(because: "comments and string literals are blanked out of the code the rules read");
	}

	[Test]
	[Description("A finding after a multi-line string still carries the line of the source")]
	public void NetFrameworkApi_ShouldKeepLineNumbers_AfterMultiLineLiterals() {
		// Arrange
		string source = "namespace Terrasoft.Configuration {\n"
			+ "\tpublic class UsrHelper {\n"
			+ "\t\tprivate const string Text = @\"one\n two\n three\";\n"
			+ "\t\t/* a\n b */ public object Run() => HttpContext.Current;\n"
			+ "\t}\n}\n";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleNetFrameworkApi);

		// Assert
		findings.Should().ContainSingle(because: "HttpContext.Current is used once");
		findings[0].Line.Should().Be(7, because: "the blanked literal and comment keep their line breaks");
		findings[0].Column.Should().Be(30, because: "the blanked text keeps every column too");
	}

	#endregion

	#region csharp-schema-prefix

	[Test]
	[Description("A schema whose name lacks the prefix is reported at line 0 with the name and the prefix")]
	public void SchemaPrefix_ShouldReport_UnprefixedSchemaName() {
		// Arrange
		string source = "namespace Terrasoft.Configuration { public class UsrOrderHelper { } }";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix, schemaName: "OrderHelper");

		// Assert
		findings.Should().ContainSingle(because: "only the schema name lacks the prefix");
		findings[0].Line.Should().Be(0, because: "the finding is about the name, not a place in the body");
		findings[0].Data.Should().Contain("kind", "schema").And.Contain("name", "OrderHelper").And.Contain("prefix", "Usr");
	}

	[Test]
	[Description("Every unprefixed type at namespace level is reported; nested and non-public types are not")]
	public void SchemaPrefix_ShouldReport_UnprefixedNamespaceLevelTypes() {
		// Arrange
		string source = "namespace Terrasoft.Configuration\n{\n"
			+ "\tpublic class OrderService { private class Inner { } protected class Other { } }\n"
			+ "\tpublic interface IOrderReader { }\n"
			+ "\tpublic enum OrderState { New }\n"
			+ "\tpublic record struct OrderKey(int Id);\n"
			+ "\tpublic class UsrGood<T> where T : class { }\n"
			+ "\tpublic interface IUsrReader { }\n"
			+ "\tpublic interface UsrIWriter { }\n"
			+ "}\n";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix);

		// Assert
		findings.Select(f => (string)f.Data["name"]).Should().Equal(["OrderService", "IOrderReader", "OrderState", "OrderKey"],
			because: "nested, private, generic-constraint and prefixed declarations (an interface after its I too) are not reported");
		findings.Select(f => (string)f.Data["kind"]).Should().Equal(["class", "interface", "enum", "record struct"],
			because: "the kind is the declaration keyword, whitespace collapsed");
		findings[0].Line.Should().Be(3, because: "OrderService is declared on line 3");
		findings[0].Column.Should().Be(9, because: "the finding points at the declaration keyword");
	}

	[Test]
	[Description("Brace depth is tracked across nested namespaces and closed type blocks: only namespace-level types count")]
	public void SchemaPrefix_ShouldReport_TypesAtNamespaceLevel_AcrossNestedNamespacesAndClosedBlocks() {
		// Arrange
		string source = "namespace A {\n"
			+ " namespace B {\n  public class Inner1 { }\n }\n"
			+ " public class Outer1 { public class NestedX { } }\n"
			+ " public class After1 { }\n"
			+ "}\n";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix);

		// Assert
		findings.Select(f => (string)f.Data["name"]).Should().Equal(["Inner1", "Outer1", "After1"],
			because: "a type in a nested namespace is at namespace level, one inside a class is not, and a closed class "
			+ "brings the depth back");
	}

	[Test]
	[Description("Braces inside string and char literals do not move the brace depth")]
	public void SchemaPrefix_ShouldIgnoreBracesInLiterals_WhenTrackingDepth() {
		// Arrange
		string source = "namespace N {\n"
			+ " public class UsrHelper { private string s = \"{ } }}} {{\"; private char c = '{'; }\n"
			+ " public class AfterBraces { }\n"
			+ "}\n";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix);

		// Assert
		findings.Should().ContainSingle(because: "the literals are blanked before the walk, so AfterBraces stays at namespace level")
			.Which.Data.Should().Contain("name", "AfterBraces");
	}

	[Test]
	[Description("A private member earlier on a one-line body does not hide an unprefixed public type after it")]
	public void SchemaPrefix_ShouldReport_PublicTypeAfterPrivateMemberOnSameLine() {
		// Arrange
		string source = "namespace N { public class UsrA { private int _x; } public class Helper { } }";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix);

		// Assert
		findings.Should().ContainSingle(because: "only the modifiers right before a declaration decide whether it is public")
			.Which.Data.Should().Contain("name", "Helper");
	}

	[Test]
	[Description("A file-scoped namespace puts its types at namespace level too, and the prefix matches case-insensitively")]
	public void SchemaPrefix_ShouldReadFileScopedNamespace_AndMatchCaseInsensitively() {
		// Arrange
		string source = "namespace Terrasoft.Configuration;\npublic class DwOrder { }\npublic class Dwelling { }\n";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix, "DwHelper", "dw");

		// Assert
		findings.Select(f => (string)f.Data["name"]).Should().Equal(["Dwelling"],
			because: "DwOrder carries `dw` (a capital follows), Dwelling does not (a lower-case letter follows)");
	}

	[TestCase(null)]
	[TestCase("")]
	[TestCase("  ")]
	[Description("No prefix skips the rule: nothing can be called unprefixed")]
	public void SchemaPrefix_ShouldBeSkipped_WhenNoPrefix(string prefix) {
		// Arrange
		string source = "namespace Terrasoft.Configuration { public class Helper { } }";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix, "Helper", prefix);

		// Assert
		findings.Should().BeEmpty(because: "the caller reports the rule as skipped instead");
	}

	[Test]
	[Description("A prefixed schema with prefixed types reports nothing, and an empty body lints the name only")]
	public void SchemaPrefix_ShouldNotReport_PrefixedSchema() {
		// Arrange
		string source = "namespace Terrasoft.Configuration { public class UsrHelper { } internal enum UsrState { A } }";

		// Act
		List<PageBodyLintFinding> prefixed = Findings(source, CSharpSchemaLinter.RuleSchemaPrefix);
		List<PageBodyLintFinding> emptyBody = Findings(null, CSharpSchemaLinter.RuleSchemaPrefix, "Helper");

		// Assert
		prefixed.Should().BeEmpty(because: "the schema and its types carry the prefix");
		emptyBody.Should().ContainSingle(because: "an empty body still has a name to check")
			.Which.Data["kind"].Should().Be("schema", because: "the name is the only thing to lint");
	}

	#endregion

	#region csharp-in-process-counter

	private const string Usings = "using System; using System.Threading; using Terrasoft.Core;";

	[Test]
	[Description("A system-setting counter stepped inside a lock is a blocking (non-advisory) finding at the lock")]
	public void InProcessCounter_ShouldReport_LockedSettingCounter() {
		// Arrange
		string source = Schema(
			"\t\tprivate static readonly object Sync = new object();\n"
			+ "\t\tpublic int Next(UserConnection uc) {\n"
			+ "\t\t\tlock (Sync) {\n"
			+ "\t\t\t\tint value = Terrasoft.Core.Configuration.SysSettings.GetValue(uc, \"UsrNumber\", 0) + 1;\n"
			+ "\t\t\t\tTerrasoft.Core.Configuration.SysSettings.SetValue(uc, \"UsrNumber\", value);\n"
			+ "\t\t\t\treturn value;\n"
			+ "\t\t\t}\n\t\t}", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "the lock keeps a setting counter unique on one server only");
		findings[0].Line.Should().Be(8, because: "the finding points at the lock");
		findings[0].Data.Should().Contain("advisory", false).And.Contain("guard", "lock");
	}

	[Test]
	[Description("A lock around a call into the schema's own method that steps and writes the setting is followed")]
	public void InProcessCounter_ShouldFollowCalls_IntoOwnMethods() {
		// Arrange
		string source = Schema(
			"\t\t[MethodImpl(MethodImplOptions.Synchronized)]\n"
			+ "\t\tpublic int Next(UserConnection uc) { return TakeNext(uc); }\n"
			+ "\t\tprivate int TakeNext(UserConnection uc) {\n"
			+ "\t\t\tint value = (int)CoreSysSettings.GetValue(uc, \"UsrNumber\");\n"
			+ "\t\t\tvalue++;\n"
			+ "\t\t\tCoreSysSettings.SetValue(uc, \"UsrNumber\", value);\n"
			+ "\t\t\treturn value;\n\t\t}", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "the synchronized method guards what TakeNext writes")
			.Which.Data.Should().Contain("advisory", false).And.Contain("guard", "MethodImplOptions.Synchronized");
	}

	[Test]
	[Description("A static numeric field incremented is a counter on its own, through Interlocked too")]
	public void InProcessCounter_ShouldReport_IncrementedStaticField() {
		// Arrange
		string source = Schema(
			"\t\tprivate static long _last;\n"
			+ "\t\tpublic long Next() => Interlocked.Increment(ref _last);", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "Interlocked is atomic on one server only")
			.Which.Data.Should().Contain("advisory", false).And.Contain("guard", "static field").And.Contain("field", "_last");
		findings[0].Line.Should().Be(6, because: "the finding points at the field");
	}

	[Test]
	[Description("A guarded setting write that steps no number is advisory")]
	public void InProcessCounter_ShouldBeAdvisory_WhenGuardedWriteStepsNoNumber() {
		// Arrange
		string source = Schema(
			"\t\tprivate static readonly object Sync = new object();\n"
			+ "\t\tpublic void Enable(UserConnection uc) {\n"
			+ "\t\t\tlock (Sync) { SysSettings.SetValue(uc, \"UsrFeatureOn\", true); }\n"
			+ "\t\t\tfor (int i = 0; i < 3; i++) { }\n\t\t}", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "a guarded write may still be a counter kept unique by the lock")
			.Which.Data.Should().Contain("advisory", true).And.Contain("guard", "lock");
	}

	[Test]
	[Description("A lock and a setting write that never meet are advisory")]
	public void InProcessCounter_ShouldBeAdvisory_WhenLockAndWriteNeverMeet() {
		// Arrange
		string source = Schema(
			"\t\tprivate static readonly object Sync = new object();\n"
			+ "\t\tpublic void Touch() { Monitor.Enter(Sync); try { } finally { Monitor.Exit(Sync); } }\n"
			+ "\t\tpublic void Save(UserConnection uc) { SysSettings.SetValue(uc, \"UsrLast\", 1); }", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "the lock may guard something else, so it is only noted")
			.Which.Data.Should().Contain("advisory", true).And.Contain("guard", "Monitor.Enter");
	}

	[TestCase("_n++;")]
	[TestCase("++_n;")]
	[TestCase("++ _n;")]
	[TestCase("_n += 2;")]
	[TestCase("_n+=2;")]
	[TestCase("Interlocked.Increment(ref _n);")]
	[TestCase("Interlocked.Decrement(ref _n);")]
	[TestCase("Interlocked.Add( ref _n, 3);")]
	[Description("Every increment form names its field: x++ and x += (first alternative), ++x (second), Interlocked (third)")]
	public void InProcessCounter_ShouldReport_StaticField_ForEveryIncrementForm(string step) {
		// Arrange
		string source = Schema("\t\tprivate static int _n;\n\t\tpublic void Step() { " + step + " }", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "each form steps the static field in place")
			.Which.Data.Should().Contain("guard", "static field").And.Contain("field", "_n");
	}

	[Test]
	[Description("The lock block ends at its own closing brace, past the nested blocks inside it")]
	public void InProcessCounter_ShouldReport_WhenStepFollowsNestedBlockInsideLock() {
		// Arrange
		string source = Schema(
			"\t\tprivate static readonly object Sync = new object();\n"
			+ "\t\tpublic void Next(UserConnection uc, int value, bool ok) {\n"
			+ "\t\t\tlock (Sync) {\n"
			+ "\t\t\t\tif (ok) { value = 0; }\n"
			+ "\t\t\t\tvalue++;\n"
			+ "\t\t\t\tSysSettings.SetValue(uc, \"UsrNumber\", value);\n"
			+ "\t\t\t}\n\t\t}", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "the step and the write are still inside the lock after the if block closes")
			.Which.Data.Should().Contain("advisory", false).And.Contain("guard", "lock");
	}

	[Test]
	[Description("A write after the lock has closed is outside it: the lock and the write never meet")]
	public void InProcessCounter_ShouldBeAdvisory_WhenWriteFollowsTheClosedLock() {
		// Arrange
		string source = Schema(
			"\t\tprivate static readonly object Sync = new object();\n"
			+ "\t\tpublic void Next(UserConnection uc, int value) {\n"
			+ "\t\t\tlock (Sync) { if (value > 0) { value = 0; } }\n"
			+ "\t\t\tvalue++;\n"
			+ "\t\t\tSysSettings.SetValue(uc, \"UsrNumber\", value);\n"
			+ "\t\t}", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "a lock and a setting write in one schema are still worth a look")
			.Which.Data.Should().Contain("advisory", true);
	}

	[Test]
	[Description("A lock block that is never closed runs to the end of the code")]
	public void InProcessCounter_ShouldReport_WhenLockBlockIsNeverClosed() {
		// Arrange
		string source = "namespace Terrasoft.Configuration {\n public class UsrHelper {\n"
			+ "  private static readonly object Sync = new object();\n"
			+ "  public void Next(UserConnection uc, int value) {\n"
			+ "   lock (Sync) {\n    value++;\n    SysSettings.SetValue(uc, \"UsrNumber\", value);\n";

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().ContainSingle(because: "an unclosed block covers the rest of the code, the write included")
			.Which.Data.Should().Contain("advisory", false).And.Contain("guard", "lock");
	}

	[TestCase("public void Done() { Interlocked.Exchange(ref _done, 1); }")]
	[TestCase("public bool Once() => Interlocked.CompareExchange(ref _done, 1, 0) == 0;")]
	[TestCase("public bool IsDone() => Volatile.Read(ref _done) == 1;")]
	[Description("A static flag handed by ref to a call that does not increment it is no counter")]
	public void InProcessCounter_ShouldNotReport_StaticFlagPassedByRef(string member) {
		// Arrange
		string source = Schema("\t\tprivate static int _done;\n\t\t" + member, Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().BeEmpty(because: "only Interlocked.Increment, Decrement and Add step a number through ref");
	}

	[Test]
	[Description("A lock with no setting write and a static field never incremented report nothing")]
	public void InProcessCounter_ShouldNotReport_WithoutCounter() {
		// Arrange
		string source = Schema(
			"\t\tprivate static int _limit = 10;\n"
			+ "\t\tprivate static readonly object Sync = new object();\n"
			+ "\t\tpublic int Read() { lock (Sync) { return _limit; } }\n"
			+ "\t\t// SysSettings.SetValue(uc, \"UsrNumber\", _limit++);", Usings);

		// Act
		List<PageBodyLintFinding> findings = Findings(source, CSharpSchemaLinter.RuleInProcessCounter);

		// Assert
		findings.Should().BeEmpty(because: "nothing is kept unique in-process: the only write and increment are in a comment");
	}

	#endregion
}
