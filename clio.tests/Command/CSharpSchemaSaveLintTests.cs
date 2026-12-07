using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// The save-time C# lint of <c>create-schema</c> / <c>update-schema</c> (ENG-108584): findings become warnings, and a
/// prefix that cannot be read skips the prefix rule with a warning instead of failing the save (AC-6).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class CSharpSchemaSaveLintTests {

	private const string SystemWebBody =
		"using System.Web;\nnamespace Terrasoft.Configuration { public class UsrHelper { } }";

	private static readonly EnvironmentSettings Environment = new() {Uri = "http://test"};

	private static CSharpSchemaSaveLint LintWith(Func<string> readPrefix, EnvironmentSettings environment = null,
		TimeSpan? budget = null) {
		ISysSettingsManager manager = Substitute.For<ISysSettingsManager>();
		manager.GetSysSettingValueByCode(SysSettingCodes.SchemaNamePrefix).Returns(_ => readPrefix());
		return new CSharpSchemaSaveLint(environment ?? Environment, _ => manager, budget ?? TimeSpan.FromSeconds(5));
	}

	[Test]
	[Description("A System.Web body gives one csharp-netframework-api warning in update-page's warning format")]
	public void Lint_ShouldWarn_OnFrameworkOnlyApi() {
		// Arrange
		CSharpSchemaSaveLint lint = LintWith(() => "Usr");

		// Act
		IReadOnlyList<string> warnings = lint.Lint("UsrHelper", SystemWebBody);

		// Assert
		warnings.Should().ContainSingle(because: "the schema and its class carry the prefix, only the using is reported")
			.Which.Should().StartWith("line 1, column 1: csharp-netframework-api — ",
				because: "save warnings share the page lint's rendering, so callers key on the same shape");
	}

	[Test]
	[Description("The environment's prefix, quoted and padded as legacy values arrive, is the one the names are checked against")]
	public void Lint_ShouldCheckNames_AgainstTheEnvironmentPrefix() {
		// Arrange
		CSharpSchemaSaveLint lint = LintWith(() => "\" Ab \"");

		// Act
		IReadOnlyList<string> warnings = lint.Lint("UsrHelper", "namespace Terrasoft.Configuration { public class AbHelper { } }");

		// Assert
		warnings.Should().ContainSingle(because: "only the schema name lacks the environment's prefix Ab")
			.Which.Should().Contain(CSharpSchemaLinter.RuleSchemaPrefix).And.Contain("`UsrHelper`").And.Contain("`Ab`");
	}

	[Test]
	[Description("A clean prefixed schema gives no warning at all")]
	public void Lint_ShouldReturnNothing_ForCleanSchema() {
		// Arrange
		CSharpSchemaSaveLint lint = LintWith(() => "Usr");

		// Act
		IReadOnlyList<string> warnings = lint.Lint("UsrHelper", "namespace Terrasoft.Configuration { public class UsrHelper { } }");

		// Assert
		warnings.Should().BeNull(because: "nothing is wrong, so the save omits its warnings field");
	}

	private static IEnumerable<TestCaseData> SkipCases() {
		yield return new TestCaseData((Func<string>)(() => ""), "is empty").SetName("empty SchemaNamePrefix");
		yield return new TestCaseData((Func<string>)(() => "1x"), "not a valid identifier prefix").SetName("invalid SchemaNamePrefix");
		yield return new TestCaseData((Func<string>)(() => throw new HttpRequestException("secret-token in body")),
			"Network error").SetName("network failure");
		yield return new TestCaseData((Func<string>)(() => throw new UnauthorizedAccessException("login page")),
			"Authentication error").SetName("authentication failure");
		yield return new TestCaseData((Func<string>)(() => throw new InvalidOperationException("odd")),
			"Failed to read").SetName("other failure");
	}

	[TestCaseSource(nameof(SkipCases))]
	[Description("No usable prefix skips the prefix rule with one warning naming why; the other rules still run (AC-6)")]
	public void Lint_ShouldSkipPrefixRule_WhenPrefixIsUnavailable(Func<string> readPrefix, string reason) {
		// Arrange
		CSharpSchemaSaveLint lint = LintWith(readPrefix);

		// Act
		IReadOnlyList<string> warnings = lint.Lint("Helper", SystemWebBody);

		// Assert
		warnings.Should().HaveCount(2, because: "the framework finding and the skip notice are both reported");
		warnings[0].Should().Contain(CSharpSchemaLinter.RuleNetFrameworkApi, because: "the other rules need no prefix");
		warnings[1].Should().StartWith($"{CSharpSchemaLinter.RuleSchemaPrefix} skipped:", because: "the caller learns the rule did not run")
			.And.Contain(reason, because: "the reason names the failure category")
			.And.NotContain("secret-token", because: "a failed read's raw text can carry a token and is never echoed");
	}

	[Test]
	[Description("A prefix read that does not answer within the budget skips the prefix rule instead of holding the save")]
	public void Lint_ShouldSkipPrefixRule_WhenReadTimesOut() {
		// Arrange
		using ManualResetEventSlim release = new(false);
		CSharpSchemaSaveLint lint = LintWith(() => { release.Wait(TimeSpan.FromSeconds(10)); return "Usr"; },
			budget: TimeSpan.FromMilliseconds(100));

		// Act
		IReadOnlyList<string> warnings = lint.Lint("Helper", null);
		release.Set();

		// Assert
		warnings.Should().ContainSingle(because: "with no prefix and no body there is only the skip notice")
			.Which.Should().Contain("timed out", because: "the notice says the read did not answer in time");
	}

	[Test]
	[Description("A cancelled prefix read is not degraded to a skip warning: the cancellation stops the save")]
	public void Lint_ShouldRethrow_WhenPrefixReadIsCancelled() {
		// Arrange
		CSharpSchemaSaveLint lint = LintWith(() => throw new OperationCanceledException());

		// Act
		Action act = () => lint.Lint("UsrHelper", SystemWebBody);

		// Assert
		act.Should().Throw<OperationCanceledException>(because: "only a failed or slow read degrades; a cancellation is the caller's");
	}

	[Test]
	[Description("A linter failure (a regex timeout, a heuristic bug) gives one skip warning instead of failing the save")]
	public void Lint_ShouldWarn_WhenLinterThrows() {
		// Arrange
		ISysSettingsManager manager = Substitute.For<ISysSettingsManager>();
		manager.GetSysSettingValueByCode(SysSettingCodes.SchemaNamePrefix).Returns("Usr");
		CSharpSchemaSaveLint lint = new(Environment, _ => manager, TimeSpan.FromSeconds(5),
			(_, _, _) => throw new System.Text.RegularExpressions.RegexMatchTimeoutException());

		// Act
		IReadOnlyList<string> warnings = lint.Lint("UsrHelper", SystemWebBody);

		// Assert
		warnings.Should().ContainSingle(because: "the save goes on with one notice that the body was not checked")
			.Which.Should().Contain("C# lint skipped", because: "the caller learns the lint did not run")
			.And.Contain(nameof(System.Text.RegularExpressions.RegexMatchTimeoutException), because: "the notice names the failure kind");
	}

	[Test]
	[Description("With no environment resolved, the prefix rule is skipped and no read is attempted")]
	public void Lint_ShouldSkipPrefixRule_WithoutEnvironment() {
		// Arrange
		bool read = false;
		CSharpSchemaSaveLint lint = LintWith(() => { read = true; return "Usr"; }, new EnvironmentSettings());

		// Act
		IReadOnlyList<string> warnings = lint.Lint("Helper", null);

		// Assert
		read.Should().BeFalse(because: "there is no environment to read from");
		warnings.Should().ContainSingle(because: "only the skip notice is left")
			.Which.Should().Contain("no environment", because: "the notice names the cause");
	}
}
