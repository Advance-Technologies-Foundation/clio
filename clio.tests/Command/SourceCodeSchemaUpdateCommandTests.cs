namespace Clio.Tests.Command;

using System.IO;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SourceCodeSchemaUpdateCommandTests {
	private const string TestBase = "http://test";
	private const string SelectQueryUrl = TestBase + "/DataService/json/SyncReply/SelectQuery";
	private const string GetSchemaUrl = TestBase + "/ServiceModel/SourceCodeSchemaDesignerService.svc/GetSchema";
	private const string SaveSchemaUrl = TestBase + "/ServiceModel/SourceCodeSchemaDesignerService.svc/SaveSchema";
	private const string UserTaskGetSchemaUrl = TestBase + "/ServiceModel/ProcessUserTaskSchemaDesignerService.svc/GetSchema";
	private const string UserTaskSaveSchemaUrl = TestBase + "/ServiceModel/ProcessUserTaskSchemaDesignerService.svc/SaveSchema";
	private const string SchemaUId = "aa000000-0000-0000-0000-000000000001";

	private const string UserTaskBody = """
		namespace Terrasoft.Core.Process.Configuration
		{
			using Terrasoft.Core.Process;

			public partial class UsrCheckTask
			{
				protected override bool InternalExecute(ProcessExecutingContext context) {
					return true;
				}
			}
		}
		""";

	// Everything the designer service may send next to the body, with values a careless round trip would change.
	private const string UserTaskSchemaJson = """
		{
			"uId": "aa000000-0000-0000-0000-000000000001",
			"name": "UsrCheckTask",
			"parentSchemaUId": "cc000000-0000-0000-0000-000000000003",
			"body": "// old",
			"caption": [{"cultureName": "en-US", "value": "Check"}, {"cultureName": "uk-UA", "value": "Перевірка"}],
			"package": {"uId": "dd000000-0000-0000-0000-000000000004", "name": "UsrPkg"},
			"parameters": [
				{"name": "Since", "type": 7, "direction": 0, "resulting": false, "defValue": "2026-01-02T03:04:05.000Z", "futureField": {"a": [1, null]}},
				{"name": "Items", "type": 40, "itemProperties": [{"name": "Total", "type": 6, "direction": 1}]}
			],
			"unknownSchemaField": "kept"
		}
		""";

	private static string SchemaFoundJson =>
		$$$"""{"success": true, "rows": [{"UId": "{{{SchemaUId}}}"}]}""";

	private static string GetSchemaSuccessJson =>
		$$$"""{"success": true, "schema": {"uId": "{{{SchemaUId}}}", "name": "UsrHelper", "body": "// old"}}""";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private ILogger _logger;
	private EnvironmentSettings _environmentSettings;
	private SourceCodeSchemaUpdateCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_logger = Substitute.For<ILogger>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build("ServiceModel/SourceCodeSchemaDesignerService.svc/GetSchema").Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build("ServiceModel/SourceCodeSchemaDesignerService.svc/SaveSchema").Returns(SaveSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetUserTaskSchema).Returns(UserTaskGetSchemaUrl);
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveUserTaskSchema).Returns(UserTaskSaveSchemaUrl);
		_environmentSettings = new EnvironmentSettings();
		_command = new SourceCodeSchemaUpdateCommand(_applicationClient, _serviceUrlBuilder, _logger, TestCSharpSchemaSaveLint.WithPrefix(TestBase),
			_environmentSettings);
	}

	[Test]
	public void TryUpdateSchema_Rejects_Missing_Schema_Name() {
		var options = new SourceCodeSchemaUpdateOptions { Body = "// code" };

		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("schema-name");
	}

	[Test]
	public void TryUpdateSchema_Rejects_Missing_Body_And_BodyFile() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		var options = new SourceCodeSchemaUpdateOptions { SchemaName = "UsrHelper" };

		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("body");
	}

	[Test]
	public void TryUpdateSchema_Fails_When_Schema_Not_Found() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": true, "rows": []}""");
		var options = new SourceCodeSchemaUpdateOptions { SchemaName = "UsrMissing", Body = "// code" };

		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("UsrMissing").And.Contain("not found");
	}

	[Test]
	public void TryUpdateSchema_Reads_Body_From_File() {
		// A fresh path under the OS temp root; WriteAllText below creates the file, so the insecure,
		// small-pool GetTempFileName() (S5445) is not needed to materialize it.
		string tempFile = Path.Combine(Path.GetTempPath(), "srcupdate-" + System.Guid.NewGuid().ToString("N") + ".cs");
		try {
			File.WriteAllText(tempFile, "// from file");
			_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
			_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
			_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
			var options = new SourceCodeSchemaUpdateOptions { SchemaName = "UsrHelper", BodyFile = tempFile };

			bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

			result.Should().BeTrue();
			response.Success.Should().BeTrue();
			_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
				Arg.Is<string>(s => s.Contains("from file")));
		}
		finally {
			File.Delete(tempFile);
		}
	}

	[Test]
	public void TryUpdateSchema_DryRun_Does_Not_Call_GetSchema_Or_SaveSchema() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		var options = new SourceCodeSchemaUpdateOptions {
			SchemaName = "UsrHelper",
			Body = "// dry",
			DryRun = true
		};

		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		result.Should().BeTrue();
		response.Success.Should().BeTrue();
		response.DryRun.Should().BeTrue();
		_applicationClient.DidNotReceive().ExecutePostRequest(GetSchemaUrl, Arg.Any<string>());
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
	}

	[Test]
	public void TryUpdateSchema_Happy_Path_Calls_GetSchema_Then_SaveSchema() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
		var options = new SourceCodeSchemaUpdateOptions {
			SchemaName = "UsrHelper",
			Body = "// new code"
		};

		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		result.Should().BeTrue();
		response.Success.Should().BeTrue();
		response.SchemaName.Should().Be("UsrHelper");
		response.BodyLength.Should().Be("// new code".Length);
		response.DryRun.Should().BeFalse();
		_applicationClient.Received(1).ExecutePostRequest(GetSchemaUrl,
			Arg.Is<string>(s => s.Contains(SchemaUId)));
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains("new code")));
	}

	[Test]
	public void TryUpdateSchema_Surfaces_SaveSchema_Error() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": false, "errorInfo": {"message": "compile error"}}""");
		var options = new SourceCodeSchemaUpdateOptions { SchemaName = "UsrHelper", Body = "// bad" };

		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Be("compile error");
	}

	[Test]
	[Description("Saving a body that uses System.Web succeeds and returns a csharp-netframework-api warning (ENG-108584 AC-1)")]
	public void TryUpdateSchema_ShouldSaveAndWarn_WhenBodyUsesSystemWeb() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
		var options = new SourceCodeSchemaUpdateOptions {
			SchemaName = "UsrHelper",
			Body = "using System.Web;\nnamespace Terrasoft.Configuration { public class UsrHelper { } }"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "a lint finding is a warning and never blocks the save");
		response.Warnings.Should().ContainSingle(because: "only the using is framework-only")
			.Which.Should().Contain("csharp-netframework-api", because: "the warning carries the toolkit's rule id");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
		Newtonsoft.Json.JsonConvert.SerializeObject(response).Should().Contain("\"warnings\":[",
			because: "the CLI prints the response JSON, warnings included");
	}

	[Test]
	[Description("A clean body saves with no warnings field: the lint's empty list becomes no field (ENG-108584)")]
	public void TryUpdateSchema_ShouldOmitWarnings_WhenBodyIsClean() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
		var options = new SourceCodeSchemaUpdateOptions {
			SchemaName = "UsrHelper",
			Body = "namespace Terrasoft.Configuration { public class UsrHelper { } }"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: "the save succeeded");
		response.Warnings.Should().BeNull(because: "no finding means no warnings field");
		Newtonsoft.Json.JsonConvert.SerializeObject(response).Should().NotContain("warnings",
			because: "the CLI prints the response JSON as it did before the lint existed");
	}

	[Test]
	[Description("A failed save still returns the lint warnings of the body it tried to save (ENG-108584)")]
	public void TryUpdateSchema_ShouldReturnWarnings_WhenSaveFails() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": false, "errorInfo": {"message": "compile error"}}""");
		var options = new SourceCodeSchemaUpdateOptions {
			SchemaName = "UsrHelper",
			Body = "using System.Web;\nnamespace Terrasoft.Configuration { public class UsrHelper { } }"
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the server rejected the save");
		response.Warnings.Should().ContainSingle(because: "the findings help explain or fix the rejected body")
			.Which.Should().Contain("csharp-netframework-api", because: "the System.Web using is reported");
	}

	[Test]
	[Description("A dry run returns the warnings the save would give, and a clean body gives no warnings field (ENG-108584)")]
	public void TryUpdateSchema_DryRun_ShouldReturnWarnings() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		var dirty = new SourceCodeSchemaUpdateOptions {
			SchemaName = "UsrHelper", Body = "public class Helper { object C => HttpContext.Current; }", DryRun = true
		};
		var clean = new SourceCodeSchemaUpdateOptions {SchemaName = "UsrHelper", Body = "// dry", DryRun = true};

		// Act
		_command.TryUpdateSchema(dirty, out SourceCodeSchemaUpdateResponse dirtyResponse);
		_command.TryUpdateSchema(clean, out SourceCodeSchemaUpdateResponse cleanResponse);

		// Assert
		dirtyResponse.Warnings.Should().HaveCount(2, because: "the unprefixed class and HttpContext.Current are both reported");
		cleanResponse.Warnings.Should().BeNull(because: "no finding means no warnings field");
		Newtonsoft.Json.JsonConvert.SerializeObject(cleanResponse).Should().NotContain("warnings",
			because: "the field is omitted when empty, so existing callers see the response they saw before");
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
	}

	[Test]
	[Description("Updating a user task sends the loaded schema back once with only the body changed: parameters, parent schema and fields clio does not know return as they came.")]
	public void TryUpdateSchema_ShouldChangeOnlyTheBody_WhenSchemaIsUserTask() {
		// Arrange
		ArrangeUserTask();
		string sent = null;
		_applicationClient.ExecuteNonReplayablePostRequest(UserTaskSaveSchemaUrl, Arg.Do<string>(json => sent = json))
			.Returns("""{"success": true}""");
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "UsrCheckTask", Body = UserTaskBody };

		// Act
		bool result = _command.TryUpdateSchema(options, out _);

		// Assert
		result.Should().BeTrue(because: "the body has the shape of a user task and the service saved it");
		JObject expected = ParseKeepingText(UserTaskSchemaJson);
		expected["body"] = UserTaskBody;
		JToken.DeepEquals(ParseKeepingText(sent), expected).Should().BeTrue(
			because: $"a field that is lost or rewritten changes the task's parameters without a word; sent: {sent}");
		_applicationClient.ReceivedWithAnyArgs(1).ExecuteNonReplayablePostRequest(default, default);
		_applicationClient.DidNotReceive().ExecutePostRequest(UserTaskSaveSchemaUrl, Arg.Any<string>());
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("The answer for a user task names the compile call with the task's package and the full compile for older cores; it asks for a restart only on .NET.")]
	public void TryUpdateSchema_ShouldNameTheOwedCompile_WhenSchemaIsUserTask(bool isNetCore) {
		// Arrange
		_environmentSettings.IsNetCore = isNetCore;
		ArrangeUserTask();
		_applicationClient.ExecuteNonReplayablePostRequest(UserTaskSaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "UsrCheckTask", Body = UserTaskBody };

		// Act
		_command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		response.Note.Should().Contain("until the configuration is compiled", because: "the saved code does not run yet")
			.And.Contain("`compile-creatio package-name=UsrPkg changed-only=true`", because: "the caller has to compile the task's own package")
			.And.Contain("on a core older than 10.2.261 call `compile-creatio` without `package-name`",
				because: "clio does not read the core version, so the exception is always named");
		response.Note.Contains("restart-by-environment-name").Should().Be(isNetCore,
			because: "only a .NET application keeps the old code until it restarts");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("The code of a user task is linted like any other schema code, in a dry run too.")]
	public void TryUpdateSchema_ShouldReportLintFindings_WhenSchemaIsUserTask(bool dryRun) {
		// Arrange
		ArrangeUserTask();
		_applicationClient.ExecuteNonReplayablePostRequest(UserTaskSaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		SourceCodeSchemaUpdateOptions options = new() {
			SchemaName = "UsrCheckTask", Body = "using System.Web;\n" + UserTaskBody, DryRun = dryRun
		};

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"a finding never blocks the save; error: {response.Error}");
		response.Warnings.Should().Contain(warning => warning.Contains("csharp-netframework-api"),
			because: "code that cannot run on .NET has to be named before the compile");
	}

	[Test]
	[Description("The answer for a source-code schema has no note, neither in the CLI JSON nor in the MCP JSON.")]
	public void TryUpdateSchema_ShouldHaveNoNote_WhenSchemaIsSourceCode() {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "UsrHelper", Body = "// new code" };

		// Act
		_command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		response.Success.Should().BeTrue(because: "a source-code body needs no user task class");
		Newtonsoft.Json.JsonConvert.SerializeObject(response).Should().NotContain("note",
			because: "only a user task owes a compile, and the CLI JSON omits the empty field");
		System.Text.Json.JsonSerializer.Serialize(response).Should().NotContain("note",
			because: "only a user task owes a compile, and the MCP JSON omits the empty field");
	}

	[Test]
	[Description("A name that both a source-code schema and a user task have updates the source-code schema after one lookup.")]
	public void TryUpdateSchema_ShouldPreferSourceCode_WhenBothManagersHaveTheName() {
		// Arrange
		ArrangeUserTask();
		ArrangeLookup("SourceCodeSchemaManager", SchemaFoundJson);
		_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "UsrCheckTask", Body = "// new code" };

		// Act
		bool result = _command.TryUpdateSchema(options, out _);

		// Assert
		result.Should().BeTrue(because: "the source-code schema wins, and its body has no required shape");
		_applicationClient.Received(1).ExecutePostRequest(SelectQueryUrl, Arg.Any<string>());
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A user task body without the class is refused with the expected shape, in a dry run too, and nothing is saved.")]
	public void TryUpdateSchema_ShouldRefuseBodyWithoutClass_WhenSchemaIsUserTask(bool dryRun) {
		// Arrange
		ArrangeUserTask();
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "UsrCheckTask", Body = "return true;", DryRun = dryRun };

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "statements without a class break the build of the whole configuration");
		response.Error.Should().Contain("partial class UsrCheckTask", because: "the caller needs the shape that is accepted")
			.And.Contain("InternalExecute", because: "the entry point of a task is part of that shape");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(default, default);
	}

	[TestCase("true", "// no method", true, "found", "'UsrCheckTaskPartial'", TestName = "TryUpdateSchema_ShouldRefuseSecondExecute_WhenTheOtherHalfExists")]
	[TestCase("true", "// no method", false, "found", null, TestName = "TryUpdateSchema_ShouldAcceptNoExecute_WhenTheOtherHalfExists")]
	[TestCase("true", "// no method", true, "unanswered", "Could not check", TestName = "TryUpdateSchema_ShouldFail_WhenTheLookupOfTheOtherHalfIsNotAnswered")]
	[TestCase("true", "protected override bool InternalExecute(", true, "found", null, TestName = "TryUpdateSchema_ShouldAcceptExecute_WhenPartialTaskHasItInItsOwnCode")]
	[TestCase("true", "protected override bool InternalExecute(", false, "found", "no override of InternalExecute", TestName = "TryUpdateSchema_ShouldRequireExecute_WhenPartialTaskHasItInItsOwnCode")]
	[TestCase("false", "// no method", true, "found", null, TestName = "TryUpdateSchema_ShouldAcceptExecute_WhenTaskIsNotPartial")]
	[TestCase("false", "// no method", false, "found", "no override of InternalExecute", TestName = "TryUpdateSchema_ShouldRequireExecute_WhenTaskIsNotPartial")]
	[Description("InternalExecute is declared once: a body with it is refused only when a partial task keeps the method in the source-code schema with the other half of the class.")]
	public void TryUpdateSchema_ShouldRespectTheOtherHalf(string partial, string storedBody, bool declaresExecute,
		string otherHalf, string expectedError) {
		// Arrange
		ArrangeUserTask(PartialTaskJson(partial, storedBody));
		ArrangeOtherHalf(otherHalf == "found" ? SchemaFoundJson : string.Empty);

		// Act
		bool result = _command.TryUpdateSchema(PartialTaskUpdate(declaresExecute), out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().Be(expectedError is null, because: $"the class must declare the method once; error: {response.Error}");
		if (expectedError is not null) {
			response.Error.Should().Contain(expectedError, because: "the caller has to know what to change");
		}
	}

	[TestCase("\"// old\"", true, "declared twice")]
	[TestCase("null", true, "declared twice")]
	[TestCase("null", false, "does nothing")]
	[Description("A partial user task without InternalExecute and without a schema for the other half takes a body with or without the method, with a warning, so that a task that lost its code can be repaired.")]
	public void TryUpdateSchema_ShouldAcceptWithWarning_WhenThereIsNoOtherHalf(string storedBody, bool declaresExecute,
		string expectedWarning) {
		// Arrange
		ArrangeUserTask(PartialTaskJson("true", "// old").Replace("\"// old\"", storedBody));
		ArrangeOtherHalf("""{"success": true, "rows": []}""");

		// Act
		bool result = _command.TryUpdateSchema(PartialTaskUpdate(declaresExecute), out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"nothing shows a second declaration; error: {response.Error}");
		response.Warnings.Should().Contain(warning => warning.Contains("'UsrCheckTaskPartial'") && warning.Contains(expectedWarning),
			because: "clio cannot know whether another schema has the method");
	}

	[Test]
	[Description("The refusal for a partial user task without a schema for the other half shows the class with InternalExecute, because a class without it does nothing.")]
	public void TryUpdateSchema_ShouldShowTheFullClass_WhenThereIsNoOtherHalf() {
		// Arrange
		ArrangeUserTask(PartialTaskJson("true", "// no method"));
		ArrangeOtherHalf("""{"success": true, "rows": []}""");
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "UsrCheckTask", Body = "return true;", DryRun = true };

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "the body has no class");
		response.Error.Should().Contain("protected override bool InternalExecute(",
			because: "a caller that copies the class must get a task that does something")
			.And.NotContain("other half", because: "clio has just found no such schema");
	}

	private static string PartialTaskJson(string partial, string storedBody) =>
		UserTaskSchemaJson.Replace("// old", storedBody).Replace("\"unknownSchemaField\"",
			$"\"partial\": {partial}, \"unknownSchemaField\"");

	private static SourceCodeSchemaUpdateOptions PartialTaskUpdate(bool declaresExecute) => new() {
		SchemaName = "UsrCheckTask",
		Body = declaresExecute ? UserTaskBody : UserTaskBody.Replace("override bool InternalExecute", "bool Check"),
		DryRun = true
	};

	private void ArrangeOtherHalf(string response) =>
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Is<string>(query => query.Contains("\"UsrCheckTaskPartial\"")))
			.Returns(response);

	[TestCase(true, "user-task")]
	[TestCase(false, "source-code")]
	[Description("The answer names the kind of the schema that was found, in a dry run too, because a user task and a source-code schema can share a name.")]
	public void TryUpdateSchema_ShouldNameTheKind_WhenTheSchemaIsResolved(bool isUserTask, string expected) {
		// Arrange
		if (isUserTask) {
			ArrangeUserTask();
		} else {
			ArrangeLookup("SourceCodeSchemaManager", SchemaFoundJson);
			_applicationClient.ExecutePostRequest(GetSchemaUrl, Arg.Any<string>()).Returns(GetSchemaSuccessJson);
			_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
		}
		_applicationClient.ExecuteNonReplayablePostRequest(UserTaskSaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		SourceCodeSchemaUpdateOptions Request(bool dryRun) =>
			new() { SchemaName = "UsrCheckTask", Body = UserTaskBody, DryRun = dryRun };

		// Act
		_command.TryUpdateSchema(Request(dryRun: true), out SourceCodeSchemaUpdateResponse dryRun);
		_command.TryUpdateSchema(Request(dryRun: false), out SourceCodeSchemaUpdateResponse saved);

		// Assert
		new[] { dryRun.SchemaKind, saved.SchemaKind }.Should().AllBe(expected,
			because: $"the caller must see which schema it changes; error: {saved.Error}");
	}

	[Test]
	[Description("A dry run with a valid user task body succeeds without a save. The class is compared with the stored name, not with the case the caller typed.")]
	public void TryUpdateSchema_ShouldAcceptStoredClassName_WhenNameIsTypedInAnotherCase() {
		// Arrange
		ArrangeUserTask();
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "usrchecktask", Body = UserTaskBody, DryRun = true };

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeTrue(because: $"the generated half of the class has the stored name; error: {response.Error}");
		response.DryRun.Should().BeTrue(because: "the answer says that nothing was written");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(default, default);
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A lost or unusable answer to a user task save is reported as an unknown outcome, once, and the save is not repeated.")]
	public void TryUpdateSchema_ShouldReportUnknownOutcome_WhenUserTaskSaveAnswerIsLost(bool connectionDropped) {
		// Arrange
		ArrangeUserTask();
		_applicationClient.ExecuteNonReplayablePostRequest(UserTaskSaveSchemaUrl, Arg.Any<string>())
			.Returns(_ => connectionDropped
				? throw new System.AggregateException(new System.Net.Http.HttpRequestException("reset")) : string.Empty);
		SourceCodeSchemaUpdateOptions options = new() { SchemaName = "UsrCheckTask", Body = UserTaskBody };

		// Act
		bool result = _command.TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);

		// Assert
		result.Should().BeFalse(because: "a save nobody confirmed is not a success");
		response.Error.Split("The save outcome is unknown").Should().HaveCount(2,
			because: $"the caller is told once to read the task before a repeat; error: {response.Error}");
		response.Note.Should().BeNull(because: "a compile is owed only for a save that happened");
		_applicationClient.ReceivedWithAnyArgs(1).ExecuteNonReplayablePostRequest(default, default);
	}

	private void ArrangeUserTask(string schemaJson = UserTaskSchemaJson) {
		ArrangeLookup("SourceCodeSchemaManager", """{"success": true, "rows": []}""");
		ArrangeLookup("ProcessUserTaskSchemaManager", SchemaFoundJson);
		_applicationClient.ExecutePostRequest(UserTaskGetSchemaUrl, Arg.Any<string>())
			.Returns($$"""{"success": true, "schema": {{schemaJson}}}""");
	}

	private void ArrangeLookup(string managerName, string response) =>
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Is<string>(query => query.Contains($"\"{managerName}\"")))
			.Returns(response);

	// Without date parsing, so that a date-like text rewritten on the way is a difference.
	private static JObject ParseKeepingText(string json) {
		using Newtonsoft.Json.JsonTextReader reader = new(new StringReader(json)) {
			DateParseHandling = Newtonsoft.Json.DateParseHandling.None
		};
		return JObject.Load(reader);
	}
}
