namespace Clio.Tests.Command;

using System.Collections.Generic;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SourceCodeSchemaCreateCommandTests {
	private const string TestBase = "http://test";
	private const string SelectQueryUrl = TestBase + "/DataService/json/SyncReply/SelectQuery";
	private const string CreateNewSchemaUrl = TestBase + "/ServiceModel/SourceCodeSchemaDesignerService.svc/CreateNewSchema";
	private const string SaveSchemaUrl = TestBase + "/ServiceModel/SourceCodeSchemaDesignerService.svc/SaveSchema";
	private const string PackageUId = "aa000000-0000-0000-0000-000000000001";
	private const string GeneratedSchemaUId = "bb000000-0000-0000-0000-000000000002";

	private static string SchemaPayloadJson =>
		"""{"success": true, "schema": {"uId": "SCHEMA_UID", "name": "UsrSourceCodeSchema1", "body": " ", "caption": [], "description": []}}"""
		.Replace("SCHEMA_UID", GeneratedSchemaUId);

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private ILogger _logger;
	private SourceCodeSchemaCreateCommand _command;

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_logger = Substitute.For<ILogger>();
		_serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_serviceUrlBuilder.Build("ServiceModel/SourceCodeSchemaDesignerService.svc/CreateNewSchema")
			.Returns(CreateNewSchemaUrl);
		_serviceUrlBuilder.Build("ServiceModel/SourceCodeSchemaDesignerService.svc/SaveSchema")
			.Returns(SaveSchemaUrl);
		_command = new SourceCodeSchemaCreateCommand(_applicationClient, _serviceUrlBuilder, _logger,
			Substitute.For<Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver>(), TestCSharpSchemaSaveLint.WithPrefix(TestBase));
	}

	[TestCase(null, null, "schema-name is required; package-name is required")]
	[TestCase(" ", "\t", "schema-name is required; package-name is required")]
	[TestCase("1BadName", null, "schema-name must start with a letter and contain only letters, digits, or underscores; package-name is required")]
	[TestCase(null, "Custom", "schema-name is required")]
	[TestCase("UsrValid", null, "package-name is required")]
	[Description("Collects independent create-schema name failures without making remote calls, preserving individual error wording.")]
	public void TryCreate_ShouldReportAllInputErrors_WhenNamesAreInvalid(string schemaName, string packageName, string expected) {
		// Arrange
		var options = new SourceCodeSchemaCreateOptions { SchemaName = schemaName, PackageName = packageName };
		_applicationClient.ClearReceivedCalls();

		// Act
		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "invalid inputs cannot create a schema");
		response.Success.Should().BeFalse(because: "the response must retain its failure envelope");
		response.Error.Should().Be(expected, because: "all independent input failures belong in the same response");
		_applicationClient.ReceivedCalls().Should().BeEmpty(because: "validation must finish before contacting Creatio");
	}

	[Test]
	public void TryCreate_Rejects_Missing_Schema_Name() {
		var options = new SourceCodeSchemaCreateOptions { PackageName = "Custom" };

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeFalse();
		response.Success.Should().BeFalse();
		response.Error.Should().Contain("schema-name");
	}

	[Test]
	public void TryCreate_Rejects_Malformed_Schema_Name() {
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "1Invalid", PackageName = "Custom" };

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("schema-name must start with a letter");
	}

	[Test]
	public void TryCreate_Rejects_Missing_Package_Name() {
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrMyHelper" };

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("package-name");
	}

	[Test]
	public void TryCreate_Rejects_Missing_Package() {
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns("""{"success": true, "rows": []}""");
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrMyHelper", PackageName = "DoesNotExist" };

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("DoesNotExist").And.Contain("not found");
	}

	[Test]
	public void TryCreate_Rejects_Duplicate_Schema_Name() {
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": [{"UId": "11111111-2222-3333-4444-555555555555"}]}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrExisting", PackageName = "Custom" };

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("already exists");
	}

	[Test]
	public void TryCreate_Happy_Path_Calls_CreateNewSchema_Then_SaveSchema() {
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>())
			.Returns(SchemaPayloadJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		var options = new SourceCodeSchemaCreateOptions {
			SchemaName = "UsrMyHelper",
			PackageName = "Custom",
			Caption = "My Helper"
		};

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeTrue();
		response.Success.Should().BeTrue();
		response.SchemaName.Should().Be("UsrMyHelper");
		response.SchemaUId.Should().Be(GeneratedSchemaUId);
		response.PackageUId.Should().Be(PackageUId);
		response.Caption.Should().Be("My Helper");
		_applicationClient.Received(1).ExecutePostRequest(CreateNewSchemaUrl,
			Arg.Is<string>(s => s.Contains(PackageUId)));
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains("UsrMyHelper") && s.Contains("My Helper")));
	}

	[Test]
	public void TryCreate_Uses_SchemaName_As_Caption_When_Caption_Omitted() {
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>())
			.Returns(SchemaPayloadJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrMyHelper", PackageName = "Custom" };

		_command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		response.Caption.Should().Be("UsrMyHelper");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains("UsrMyHelper")));
	}

	[Test]
	public void TryCreate_Surfaces_SaveSchema_Error() {
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>())
			.Returns(SchemaPayloadJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": false, "errorInfo": {"message": "schema name conflict"}}""");
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrMyHelper", PackageName = "Custom" };

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Be("schema name conflict");
	}

	[Test]
	public void TryCreate_Fails_When_CreateNewSchema_Returns_No_Schema() {
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrMyHelper", PackageName = "Custom" };

		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		result.Should().BeFalse();
		response.Error.Should().Contain("schema payload");
		_applicationClient.DidNotReceive().ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>());
	}

	[Test]
	public void TryCreate_Sets_Description_When_Provided() {
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>())
			.Returns(SchemaPayloadJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": true}""");
		var options = new SourceCodeSchemaCreateOptions {
			SchemaName = "UsrMyHelper",
			PackageName = "Custom",
			Description = "Helper utilities"
		};

		_command.TryCreate(options, out _);

		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl,
			Arg.Is<string>(s => s.Contains("Helper utilities")));
	}

	[Test]
	[Description("An unanswerable duplicate-name check aborts create-schema instead of proceeding, so an empty SelectQuery body is never read as 'the schema does not exist'.")]
	public void TryCreate_ShouldAbort_WhenDuplicateCheckCannotBeAnswered() {
		// Arrange
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			string.Empty
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns(_ => selectResponses.Dequeue());
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrMyHelper", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse("an unanswerable duplicate check is a failure, not a licence to create");
		response.Error.Should().Contain("Could not check whether schema",
				"the caller must be told the check failed rather than that the schema is absent")
			.And.Contain("SelectQuery", "the caller must learn which request could not be answered");
		_applicationClient.Received(0).ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>());
	}

	[TestCase("""{"success": true, "rows": [{"UId": "11111111-2222-3333-4444-555555555555"}]}""", "process user task named 'UsrMyHelper' already exists")]
	[TestCase("", "Could not check whether schema 'UsrMyHelper'")]
	[Description("Create-schema creates nothing when a process user task has the name or the environment does not tell, because get-schema and update-schema would then no longer reach the task.")]
	public void TryCreate_ShouldCreateNothing_WhenAUserTaskMayHaveTheName(string userTaskLookup, string expected) {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""");
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Is<string>(query => query.Contains("\"SourceCodeSchemaManager\"")))
			.Returns("""{"success": true, "rows": []}""");
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Is<string>(query => query.Contains("\"ProcessUserTaskSchemaManager\"")))
			.Returns(userTaskLookup);
		var options = new SourceCodeSchemaCreateOptions { SchemaName = "UsrMyHelper", PackageName = "Custom" };

		// Act
		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the new schema would hide the user task from clio");
		response.Error.Should().Contain(expected, because: "the caller has to know why the name cannot be used");
		_applicationClient.Received(0).ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>());
	}

	[Test]
	[Description("Creating a schema whose body uses System.Web succeeds and returns a csharp-netframework-api warning (ENG-108584 AC-1)")]
	public void TryCreate_ShouldCreateAndWarn_WhenBodyUsesSystemWeb() {
		// Arrange
		ArrangeSuccessfulCreate();
		var options = new SourceCodeSchemaCreateOptions {
			SchemaName = "UsrMyHelper",
			PackageName = "Custom",
			Body = "using System.Web;\nnamespace Terrasoft.Configuration { public class UsrMyHelper { } }"
		};

		// Act
		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "a lint finding is a warning and never blocks the create");
		response.Warnings.Should().ContainSingle(because: "only the using is framework-only")
			.Which.Should().Contain("csharp-netframework-api", because: "the warning carries the toolkit's rule id");
		_applicationClient.Received(1).ExecutePostRequest(SaveSchemaUrl, Arg.Is<string>(s => s.Contains("System.Web")));
	}

	[Test]
	[Description("A failed save still returns the lint warnings, and the lint runs before the server-side create (ENG-108584)")]
	public void TryCreate_ShouldReturnWarnings_WhenSaveFails() {
		// Arrange
		ArrangeSuccessfulCreate();
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>())
			.Returns("""{"success": false, "errorInfo": {"message": "compile error"}}""");
		var options = new SourceCodeSchemaCreateOptions {
			SchemaName = "UsrMyHelper",
			PackageName = "Custom",
			Body = "using System.Web;\nnamespace Terrasoft.Configuration { public class UsrMyHelper { } }"
		};

		// Act
		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		// Assert
		result.Should().BeFalse(because: "the server rejected the save");
		response.Warnings.Should().ContainSingle(because: "the findings help explain or fix the rejected body")
			.Which.Should().Contain("csharp-netframework-api", because: "the System.Web using is reported");
	}

	[Test]
	[Description("A clean prefixed body creates the schema with no warnings field (ENG-108584)")]
	public void TryCreate_ShouldOmitWarnings_WhenBodyIsClean() {
		// Arrange
		ArrangeSuccessfulCreate();
		var options = new SourceCodeSchemaCreateOptions {
			SchemaName = "UsrMyHelper",
			PackageName = "Custom",
			Body = "namespace Terrasoft.Configuration { public class UsrMyHelper { } }"
		};

		// Act
		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the create succeeded");
		response.Warnings.Should().BeNull(because: "no finding means no warnings field");
		Newtonsoft.Json.JsonConvert.SerializeObject(response).Should().NotContain("warnings",
			because: "the CLI prints the response JSON as it did before the lint existed");
	}

	[Test]
	[Description("A schema created from the platform template with a prefixed name gives no warnings (ENG-108584)")]
	public void TryCreate_ShouldNotWarn_ForTemplateSchemaWithPrefixedName() {
		// Arrange
		ArrangeSuccessfulCreate();
		var options = new SourceCodeSchemaCreateOptions {SchemaName = "UsrMyHelper", PackageName = "Custom"};

		// Act
		bool result = _command.TryCreate(options, out SourceCodeSchemaCreateResponse response);

		// Assert
		result.Should().BeTrue(because: "the create is unchanged");
		response.Warnings.Should().BeNull(because: "the name carries the prefix and there is no body to lint");
	}

	// The package is found, the name is free, and CreateNewSchema and SaveSchema succeed.
	private void ArrangeSuccessfulCreate() {
		var selectResponses = new Queue<string>([
			$$"""{"success": true, "rows": [{"UId": "{{PackageUId}}"}]}""",
			"""{"success": true, "rows": []}""",
			"""{"success": true, "rows": []}"""
		]);
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(_ => selectResponses.Dequeue());
		_applicationClient.ExecutePostRequest(CreateNewSchemaUrl, Arg.Any<string>()).Returns(SchemaPayloadJson);
		_applicationClient.ExecutePostRequest(SaveSchemaUrl, Arg.Any<string>()).Returns("""{"success": true}""");
	}
}
