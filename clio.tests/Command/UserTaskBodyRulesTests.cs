using Clio.Command;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class UserTaskBodyRulesTests {

	private const string TaskName = "UsrBankCheck";

	private const string ValidBody = """
		namespace Terrasoft.Core.Process.Configuration
		{
			using Terrasoft.Core.Process;

			public partial class UsrBankCheck
			{
				protected override bool InternalExecute(ProcessExecutingContext context) {
					return true;
				}
			}
		}
		""";

	[TestCase("public partial class UsrBankCheck", "[DesignModeProperty]\n\tpublic  partial\n\tclass UsrBankCheck : IBankCheck",
		TestName = "FindProblem_ShouldAccept_OtherLayoutAndBaseList")]
	[TestCase("protected override bool", "protected sealed override bool",
		TestName = "FindProblem_ShouldAccept_SealedOverride")]
	[TestCase("return true;", "return Check(\"class A { // }\");",
		TestName = "FindProblem_ShouldAccept_CodeInsideStringLiteral")]
	[TestCase("\n", "\n", TestName = "FindProblem_ShouldAccept_Skeleton")]
	[TestCase("\n", "\r\n", TestName = "FindProblem_ShouldAccept_WindowsLineEnds")]
	[Description("Accepts a body that completes the generated class, whatever its layout.")]
	public void FindProblem_ShouldReturnNull_WhenShapeIsRight(string original, string replacement) {
		// Arrange
		string body = Change(original, replacement);

		// Act
		string problem = UserTaskBodyRules.FindProblem(body, TaskName);

		// Assert
		problem.Should().BeNull(because: "the body is the missing half of the generated class");
	}

	[TestCase("namespace Terrasoft.Core.Process.Configuration", "namespace Terrasoft.Configuration", "no 'namespace",
		TestName = "FindProblem_ShouldRefuse_OtherNamespace")]
	[TestCase("namespace Terrasoft.Core.Process.Configuration", "namespace Terrasoft.Core.Process.Configuration.Bank",
		"no 'namespace", TestName = "FindProblem_ShouldRefuse_NestedNamespace")]
	[TestCase("namespace Terrasoft.Core.Process.Configuration\n{", "namespace Terrasoft.Core.Process.Configuration;\n",
		"no 'namespace", TestName = "FindProblem_ShouldRefuse_FileScopedNamespace")]
	[TestCase("partial class", "class", "partial class UsrBankCheck", TestName = "FindProblem_ShouldRefuse_ClassThatIsNotPartial")]
	[TestCase("class UsrBankCheck", "class BankCheck", "partial class UsrBankCheck",
		TestName = "FindProblem_ShouldRefuse_ClassWithoutPrefix")]
	[TestCase("class UsrBankCheck", "class UsrBankCheckHelper", "partial class UsrBankCheck",
		TestName = "FindProblem_ShouldRefuse_ClassWithLongerName")]
	[TestCase("class UsrBankCheck", "class usrbankcheck", "partial class UsrBankCheck",
		TestName = "FindProblem_ShouldRefuse_ClassInAnotherCase")]
	[TestCase("InternalExecute", "CompleteExecuting", "override of InternalExecute",
		TestName = "FindProblem_ShouldRefuse_MissingExecute")]
	[TestCase("override bool", "bool", "override of InternalExecute",
		TestName = "FindProblem_ShouldRefuse_ExecuteThatIsNotAnOverride")]
	[TestCase("protected override", "// protected override", "override of InternalExecute",
		TestName = "FindProblem_ShouldRefuse_CommentedOutExecute")]
	[Description("Names only the missing part and shows the expected class when one part of the shape is wrong.")]
	public void FindProblem_ShouldNameMissingPart_WhenOnePartIsWrong(string original, string replacement, string missing) {
		// Arrange
		string body = Change(original, replacement);

		// Act
		string problem = UserTaskBodyRules.FindProblem(body, TaskName);

		// Assert
		string diagnosis = problem?.Split('\n')[0];
		diagnosis.Should().Contain(missing, because: "the caller has to know which part to fix");
		diagnosis.Should().NotContain(", no ", because: "the parts that are right must not be reported");
		problem.Should().Contain("public partial class UsrBankCheck",
			because: "the expected shape carries the final name of the task");
	}

	[TestCase("Set(\"Result\", true);\nreturn true;")]
	[TestCase("")]
	[TestCase(null)]
	[TestCase("/* namespace Terrasoft.Core.Process.Configuration { partial class UsrBankCheck { override bool InternalExecute( */")]
	[Description("Names all three missing parts for script-task statements, an empty body and commented-out code.")]
	public void FindProblem_ShouldNameEveryPart_WhenBodyIsNotAClass(string body) {
		// Act
		string problem = UserTaskBodyRules.FindProblem(body, TaskName);

		// Assert
		problem.Should().ContainAll(["no 'namespace Terrasoft.Core.Process.Configuration { ... }'",
				"no 'partial class UsrBankCheck'", "no override of InternalExecute"],
			because: "agents confuse this body with the statements of a script task and need the whole difference");
	}

	[Test]
	[Description("Shows a skeleton that itself passes the rules.")]
	public void FindProblem_ShouldShowSkeletonThatPasses_WhenBodyIsRefused() {
		// Arrange
		string problem = UserTaskBodyRules.FindProblem("return true;", TaskName);
		string skeleton = problem[problem.IndexOf('\n')..];

		// Act
		string secondProblem = UserTaskBodyRules.FindProblem(skeleton, TaskName);

		// Assert
		secondProblem.Should().BeNull(because: "a caller that copies the skeleton must not be refused again");
	}

	[Test]
	[Description("Accepts the class without InternalExecute, and refuses the class with it, when that method is in the other half of the class.")]
	public void FindProblem_ShouldRefuseSecondExecute_WhenTheMethodIsElsewhere() {
		// Arrange
		string withoutExecute = ValidBody.Replace("override bool InternalExecute", "bool Check");

		// Act
		string accepted = UserTaskBodyRules.FindProblem(withoutExecute, TaskName, executeElsewhere: true);
		string refused = UserTaskBodyRules.FindProblem(ValidBody, TaskName, executeElsewhere: true);

		// Assert
		accepted.Should().BeNull(because: "the platform returns such a task without the method");
		refused.Should().Contain("declares InternalExecute").And.Contain("'UsrBankCheckPartial'",
			because: "a second declaration breaks the build, and the caller has to find the schema with the first one");
	}

	[Test]
	[Description("Shows a skeleton without InternalExecute that itself passes the rules when that method is in the other half of the class.")]
	public void FindProblem_ShouldShowSkeletonWithoutExecute_WhenTheMethodIsElsewhere() {
		// Arrange
		string problem = UserTaskBodyRules.FindProblem("return true;", TaskName, executeElsewhere: true);
		string skeleton = problem[problem.IndexOf('\n')..];

		// Act
		string secondProblem = UserTaskBodyRules.FindProblem(skeleton, TaskName, executeElsewhere: true);

		// Assert
		problem.Should().NotContain("no override of InternalExecute", because: "the method is not missing, it is in another schema");
		secondProblem.Should().BeNull(because: "a caller that copies the skeleton must not be refused again");
	}

	private static string Change(string original, string replacement) {
		// The source file may be checked out with any line ends.
		string body = ValidBody.ReplaceLineEndings("\n");
		body.Should().Contain(original, because: "the test case has to change the valid body");
		return body.Replace(original, replacement);
	}
}
