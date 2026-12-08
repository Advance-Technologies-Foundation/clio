namespace Clio.Tests.Command;

using System.IO;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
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
	private const string SchemaUId = "aa000000-0000-0000-0000-000000000001";

	private static string SchemaFoundJson =>
		$$$"""{"success": true, "rows": [{"UId": "{{{SchemaUId}}}"}]}""";

	private static string GetSchemaSuccessJson =>
		$$$"""{"success": true, "schema": {"uId": "{{{SchemaUId}}}", "name": "UsrHelper", "body": "// old"}}""";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private ILogger _logger;
	private SourceCodeSchemaUpdateCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_logger = Substitute.For<ILogger>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build("ServiceModel/SourceCodeSchemaDesignerService.svc/GetSchema").Returns(GetSchemaUrl);
		_serviceUrlBuilder.Build("ServiceModel/SourceCodeSchemaDesignerService.svc/SaveSchema").Returns(SaveSchemaUrl);
		_command = new SourceCodeSchemaUpdateCommand(_applicationClient, _serviceUrlBuilder, _logger, TestCSharpSchemaSaveLint.WithPrefix(TestBase));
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
}
