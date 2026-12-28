using System;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text;
using System.Text.Json;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class ODataReadToFileToolTests {

	[Test]
	[Category("Unit")]
	[Description("Writes a successful OData response to output-file, omits the inline value, and returns row and per-column byte summaries.")]
	public void ReadToFile_Should_Write_Response_To_Output_File_When_Requested() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-read-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes("{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"value\":[{\"Id\":\"1\",\"Name\":\"John\"},{\"Id\":\"2\",\"Name\":\"Jane\"}]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeTrue(because: "a successful OData response should be persisted when output-file is requested");
		response.Value.Should().BeNull(because: "large response values must not be duplicated into the MCP result");
		response.OutputFile.Should().Be(fileSystem.Path.GetFullPath(outputFile), because: "the caller needs the resolved file path");
		response.RowCount.Should().Be(2, because: "the summary should count returned object rows");
		response.ColumnSizes.Should().ContainKey("Name", because: "the summary should expose sizes for returned columns");
		fileSystem.File.ReadAllText(outputFile).Should().Contain("John", because: "the raw OData response must be written unchanged");
	}

	[Test]
	[Category("Unit")]
	[Description("Answers an IIS 404 page with the same actionable diagnostic the inline read gives, so the two paths do not disagree about the same server response.")]
	public void ReadToFile_Should_Describe_AMissingEntitySet_WhenTheServerReturnsAnIisPage() {
		// Arrange - the body a real stand returns for an entity set with no OData controller. It is not JSON,
		// so the parse fails; what matters is WHICH message the caller gets. Answering with the parser's own
		// "'<' is an invalid start of a value" named the symptom, not the cause, and left the file mode
		// disagreeing with the inline read about an identical response.
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-iis-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/UsrNoSuchEntity?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(
				"<html><head><title>404 - File or directory not found.</title></head>"
				+ "<body><h2>404 - File or directory not found.</h2></body></html>")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "UsrNoSuchEntity", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeFalse(
			because: "an IIS page is not an OData response, so the call must fail");
		response.ErrorCode.Should().Be("entity-not-found", because: "the page title names HTTP 404");
		response.StatusCode.Should().Be(404, because: "the title is where file mode learns the status");
		response.Error.Should().Contain("UsrNoSuchEntity",
			because: "the diagnostic has to name the entity set the caller asked for");
		response.Error.Should().Contain("execute-esq",
			because: "the actionable answer for a schema without an OData entity set is to read it with execute-esq, which is exactly what the inline read says");
		response.Error.Should().NotContain("invalid start of a value",
			because: "the parser message names the symptom rather than the cause and must not be what the caller is handed");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "a rejected body must never be published to the output file");
	}

	[TestCase("", "transport", null, "run odata-read with the same entity",
		TestName = "ReadToFile_ShouldNotGuessTheCause_WhenTheBodyDoesNotNameIt(no body)")]
	[TestCase("<html><head><title>Creatio</title></head></html>", "transport", null, "did not return a JSON OData response",
		TestName = "ReadToFile_ShouldNotGuessTheCause_WhenTheBodyDoesNotNameIt(page without a status)")]
	[TestCase("<html><head><title>401 - Unauthorized</title></head></html>", "access-denied", 401, "access problem",
		TestName = "ReadToFile_ShouldNotGuessTheCause_WhenTheBodyDoesNotNameIt(page titled 401)")]
	[Category("Unit")]
	[Description("APD-21747: file mode does not see the HTTP status, so it names a cause only when the body does and otherwise points to odata-read.")]
	public void ReadToFile_ShouldNotGuessTheCause_WhenTheBodyDoesNotNameIt(string body, string expectedCode,
		int? expectedStatus, string expectedText) {
		// Arrange
		ODataReadToFileTool tool = BuildToolAnswering(Task.FromResult(Encoding.UTF8.GetBytes(body)), out string outputFile,
			out MockFileSystem fileSystem);

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "UsrGenre", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeFalse(because: "the body is not the requested entity set");
		response.ErrorCode.Should().Be(expectedCode, because: "the code must claim only what the body proves");
		response.StatusCode.Should().Be(expectedStatus, because: "only a page title gives file mode a status");
		response.Error.Should().Contain(expectedText, because: "the agent has to learn the next step");
		fileSystem.File.Exists(outputFile).Should().BeFalse(because: "a rejected body is never published");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21747: a rejected sign-in is an access problem in file mode too, without the user name or the URL.")]
	public void ReadToFile_ShouldReportAccessDenied_WhenTheSignInIsRejected() {
		// Arrange
		ODataReadToFileTool tool = BuildToolAnswering(
			Task.FromException<byte[]>(new UnauthorizedAccessException("Unauthorized private-user for http://private-host")),
			out string outputFile, out MockFileSystem _);

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "UsrGenre", OutputFile = outputFile
		});

		// Assert
		response.ErrorCode.Should().Be("access-denied", because: "both read tools must name a rejected sign-in the same way");
		response.Error.Should().NotContain("private-", because: "the message is clio's own");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21747: a local file clio may not write is not reported as a sign-in Creatio refused.")]
	public void ReadToFile_ShouldNotReportAccessDenied_WhenALocalFileIsProtected() {
		// Arrange
		IODataFileContract fileContract = Substitute.For<IODataFileContract>();
		fileContract.TryResolveOutputPath(default, out _, out _).ReturnsForAnyArgs(true);
		fileContract.TryWriteReadResponse(default, default, default, default, out _, out _)
			.ReturnsForAnyArgs(_ => throw new UnauthorizedAccessException("Access to the path is denied."));
		ODataReadToFileTool tool = BuildToolAnswering(Task.FromResult(Encoding.UTF8.GetBytes("{\"value\":[]}")),
			out string outputFile, out MockFileSystem _, fileContract);

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "UsrGenre", OutputFile = outputFile
		});

		// Assert
		response.ErrorCode.Should().Be("transport", because: "Creatio answered the read, so no access was refused by it");
		response.Error.Should().Be("Access to the path is denied.", because: "the caller has to fix the local path");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21747: an environment that cannot be resolved keeps its own message, although its name holds a standalone 401.")]
	public void ReadToFile_ShouldNotReportAccessDenied_WhenTheEnvironmentIsUnknown() {
		// Arrange
		const string notFound = "Environment with key 'test-401' not found.";
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>())
			.Returns(_ => throw new InvalidOperationException(notFound));
		MockFileSystem fileSystem = new();
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "test-401", Entity = "UsrGenre",
			OutputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "unknown-environment.json")
		});

		// Assert
		response.ErrorCode.Should().Be("transport", because: "no request was sent, so Creatio refused nothing");
		response.Error.Should().Be(notFound, because: "the caller has to fix the environment name, not the credentials");
		response.Entity.Should().Be("UsrGenre", because: "every failure after validation names the entity");
	}

	private static ODataReadToFileTool BuildToolAnswering(Task<byte[]> answer, out string outputFile,
		out MockFileSystem fileSystem, IODataFileContract fileContract = null) {
		fileSystem = new MockFileSystem();
		outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-status-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/UsrGenre?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(answer);
		return new ODataReadToFileTool(resolver, new OperationCorrelationIdProvider(),
			fileContract ?? new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));
	}

	[Test]
	[Category("Unit")]
	[Description("Leaves OData control annotations out of the column summary, so the file-mode summary describes the same columns the inline read surfaces.")]
	public void ReadToFile_Should_Not_Count_ODataAnnotations_As_Columns() {
		// Arrange - a single-entity response, which is where Creatio attaches @odata.context beside the real
		// fields. The inline read never surfaces it as data, so the file summary must not either.
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-entity-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact(1)");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(
				"{\"@odata.context\":\"http://creatio/odata/$metadata#Contact/$entity\",\"Id\":\"1\",\"Name\":\"John\"}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeTrue(because: "a single-entity response is valid OData content");
		response.ColumnSizes.Should().ContainKey("Id",
			because: "the real fields of the entity are the columns the summary is about");
		response.ColumnSizes.Should().ContainKey("Name",
			because: "the real fields of the entity are the columns the summary is about");
		response.ColumnSizes.Keys.Where(key => key.StartsWith("@odata.", StringComparison.Ordinal))
			.Should().BeEmpty(
				because: "an envelope annotation is not a data column, and reporting one made the two read paths describe the same body differently");
		fileSystem.File.ReadAllText(outputFile).Should().Contain("@odata.context",
			because: "the raw response is still written unchanged - only the summary excludes the annotation");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses an output-file that already exists, and refuses it BEFORE the OData request so a rejected path never costs a full fetch first.")]
	public void ReadToFile_Should_Reject_Existing_Output_File_Before_Fetching() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-read-existing-{Guid.NewGuid():N}.json");
		fileSystem.AddFile(outputFile, new MockFileData("{}", Encoding.UTF8));
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeFalse(
			because: "an explicit output-file is additive and must never overwrite an existing file");
		response.Error.Should().Contain("already exists",
			because: "the caller has to know to choose a different path");
		client.DidNotReceiveWithAnyArgs().ExecuteGetRequestBoundedAsync(default, default, default, default);
		// because: a path that was already refused must not cost a full fetch first
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses an output-file outside the workspace and the OS temp directory, so an agent-supplied path cannot land a write on an arbitrary file.")]
	public void ReadToFile_Should_Reject_Output_File_Outside_The_Allowed_Locations() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(new MockFileSystem(), new MockConfinedFileAccess(new MockFileSystem())));
		string outsidePath = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
			$"clio-odata-output-probe-{Guid.NewGuid():N}.json");

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outsidePath
		});

		// Assert
		response.Success.Should().BeFalse(
			because: "a path outside the allowed locations must never be written");
		response.Error.Should().Contain("allowed locations",
			because: "the caller has to be told the path was refused by confinement");
		File.Exists(outsidePath).Should().BeFalse(
			because: "the refusal must happen before anything is created on disk");
	}


	[Test]
	[Category("Unit")]
	[Description("Advertises a stable MCP tool name for odata-read-to-file, and the write-capable safety annotations its local file write requires.")]
	public void ReadToFile_Should_Advertise_Stable_Tool_Name() {
		// Arrange

		// Act
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ODataReadToFileTool)
			.GetMethod(nameof(ODataReadToFileTool.ReadToFile))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Assert
		attribute.Name.Should().Be(ODataReadToFileTool.ToolName,
			because: "the MCP tool name must stay stable for callers and tests");
		attribute.ReadOnly.Should().BeFalse(
			because: "this tool writes a local file, and a ReadOnly annotation would make the MCP read-deadline "
				+ "pipeline treat the call as retry-safe - a deadline firing after the file landed would leave the "
				+ "agent with a retry the already-exists guard refuses");
		attribute.Idempotent.Should().BeFalse(
			because: "a second call to the same output-file is refused, not a no-op");
		attribute.Destructive.Should().BeFalse(
			because: "the tool reads remote data and only adds a local file");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a missing output-file and names the read-only tool to use instead, before any Creatio request.")]
	public void ReadToFile_Should_Require_Output_File() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(new MockFileSystem(), new MockConfinedFileAccess(new MockFileSystem())));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = "   "
		});

		// Assert
		response.Success.Should().BeFalse(because: "the file destination is the whole point of this tool");
		response.Error.Should().Contain("odata-read",
			because: "a caller with no file destination should be sent to the read-only tool");
		client.ReceivedCalls().Should().BeEmpty(
			because: "the argument is rejected before any Creatio request");
	}

	// The entity-member rule is shared with the inline read, and the file path is the half that was
	// unprotected: an earlier revision folded the argument rejection and the target rejection into one
	// `??` chain and stamped entity on both, which the inline path does not do. Nothing failed.
	[TestCase("", null, TestName = "ReadToFile_Should_Not_Name_An_Entity_When_It_Is_Missing")]
	[TestCase("Con tact", null, TestName = "ReadToFile_Should_Not_Name_An_Entity_When_The_Name_Is_Malformed")]
	[Category("Unit")]
	[Description("A rejected or missing entity name is not echoed back in the file tool's entity member, matching the inline read.")]
	public void ReadToFile_Should_Not_Name_An_Unaccepted_Entity(string entity, string expected) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		MockFileSystem fileSystem = new();
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = entity, OutputFile = "out.json"
		});

		// Assert
		response.Success.Should().BeFalse(because: "a missing or malformed entity name cannot be queried");
		response.ErrorCode.Should().Be(ODataReadErrorCodes.Argument,
			because: "this is refused locally on the arguments, not by Creatio");
		response.Entity.Should().Be(expected,
			because: "echoing a name that was just rejected as invalid reports that such a set was addressed, when none was - and the two read paths must answer a bad target with the same SHAPE, not only the same words");
	}

	[Test]
	[Category("Unit")]
	[Description("An unsupported argument is refused with no entity, exactly as the inline read refuses it, even though the entity name itself was well formed.")]
	public void ReadToFile_Should_Not_Name_An_Entity_When_An_Argument_Is_Unsupported() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		MockFileSystem fileSystem = new();
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));
		ODataReadToFileArgs args = JsonSerializer.Deserialize<ODataReadToFileArgs>(
			"""{"environment-name":"dev","entity":"Contact","output-file":"out.json","filter":"Name eq 'A'"}""")!;

		// Act
		ODataReadResponse response = tool.ReadToFile(args);

		// Assert
		response.Success.Should().BeFalse(because: "a raw filter string is not an accepted argument");
		response.Entity.Should().BeNull(
			because: "the member's contract says an unsupported argument is refused before the requested entity is known, and folding this rejection together with the target one made the file path echo an entity the inline path withholds");
	}

	[Test]
	[Category("Unit")]
	[Description("An out-of-range top names the entity, because the name was accepted and the failure refers to a real requested set.")]
	public void ReadToFile_Should_Name_The_Entity_When_Only_Top_Is_Out_Of_Range() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		MockFileSystem fileSystem = new();
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = " Contact ", OutputFile = "out.json", Top = ODataReadTool.MaxTop + 1
		});

		// Assert
		response.Success.Should().BeFalse(because: "an out-of-range top is refused, never silently widened");
		response.Entity.Should().Be("Contact",
			because: "the name was accepted, so the failure refers to a known set - trimmed, like every other path reports it");
	}

	[Test]
	[Category("Unit")]
	[Description("Every response carries a correlation-id, on the failure paths as well as on success, which core-rules requires and the shared response record documents.")]
	public void ReadToFile_Should_Carry_A_CorrelationId_On_Success_And_On_Failure() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-corr-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(
				"{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"value\":[{\"Id\":\"1\"}]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse success = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});
		ODataReadResponse failure = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "", OutputFile = "out.json"
		});

		// Assert
		success.Success.Should().BeTrue(because: "the stub answered a valid OData collection");
		success.CorrelationId.Should().NotBeNullOrWhiteSpace(
			because: "core-rules requires a correlation-id on every response, and the record documents it as present on success");
		failure.CorrelationId.Should().NotBeNullOrWhiteSpace(
			because: "a failure is exactly when the caller needs the id to match this call to clio's own log lines; the earliest rejection must carry it too");
		failure.CorrelationId.Should().NotBe(success.CorrelationId,
			because: "the id identifies one call, so two calls must not share one");
	}

	// PR #1229 review (kirillkrylov, [P2] "Validate OData identity before publishing file results"):
	// file mode accepted any JSON object that was not a recognized error, while the inline reader demands
	// the requested entity's own @odata.context. Both bodies below were measured against the built head:
	// each produced a successful one-row export in file mode and a rejection inline. These two cases are
	// the parity oracle for that - an ABSENT context and a MISMATCHED one.
	[TestCase(
		"{\"detail\":\"authentication required\"}",
		TestName = "ReadToFile_Should_Reject_A_Body_With_No_ODataContext")]
	[TestCase(
		"{\"@odata.context\":\"http://creatio/odata/$metadata#Account\",\"value\":[{\"Id\":\"1\"}]}",
		TestName = "ReadToFile_Should_Reject_A_Collection_Of_Another_Entity")]
	[TestCase(
		"{\"@odata.context\":\"http://creatio/odata/$metadata#Account/$entity\",\"Id\":\"1\"}",
		TestName = "ReadToFile_Should_Reject_A_Single_Entity_Of_Another_Entity")]
	// The PRESENCE of `value` commits the body to the collection shape in the inline reader. The file
	// path used to fall through to the single-entity test when `value` was not an array, so this body -
	// whose /$entity context is genuinely Contact's - was ACCEPTED and the marker published, while the
	// inline read refused it. Found by review of the identity fix, not by a stand.
	[TestCase(
		"{\"@odata.context\":\"http://creatio/odata/$metadata#Contact/$entity\",\"value\":\"private response marker\"}",
		TestName = "ReadToFile_Should_Reject_A_Non_Array_Value_Even_With_A_Matching_Context")]
	[Category("Unit")]
	[Description("Rejects a body that does not identify itself as the REQUESTED entity set - an absent @odata.context, or one naming a different entity - with the inline reader's own diagnostic, and writes nothing.")]
	public void ReadToFile_Should_Reject_A_Body_Without_The_Requested_ODataIdentity(string body) {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-identity-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(body)));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeFalse(
			because: "an authentication page and another entity's collection are both ordinary JSON objects; without the identity test each was exported as a successful read of Contact");
		response.Error.Should().Be(CreatioResponseError.DescribeNonJsonReadResponse(),
			because: "the two read paths must answer the same body with the same locally authored sentence");
		response.ErrorCode.Should().Be(ODataReadErrorCodes.NonJsonResponse,
			because: "a caller branching on the code must get the same classification whichever read path it used");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "nothing may be published for a body the read paths refuse");
	}

	// MatchesTopLevelContext compares OrdinalIgnoreCase. Nothing pinned that on either read path, and
	// tightening it to Ordinal would turn every read whose requested spelling differs from the metadata
	// spelling into "not an OData response" - a false refusal of a correct read, and one that only shows
	// up against a real stand. The file path now depends on that comparison, so it is pinned here.
	[Test]
	[Category("Unit")]
	[Description("Accepts a collection whose @odata.context names the requested entity in a different case, because the shared identity matcher compares case-insensitively and a stricter comparison would refuse correct reads.")]
	public void ReadToFile_Should_Accept_A_Context_Whose_Entity_Case_Differs() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-case-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(
				"{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"value\":[{\"Id\":\"1\"}]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeTrue(
			because: "the entity set is the same one whatever the caller capitalised; refusing it would reject a correct read as a non-OData body");
		fileSystem.File.Exists(outputFile).Should().BeTrue(because: "an accepted body is published");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts a collection whose @odata.context names the requested entity with a $select projection, so the identity test does not refuse a legitimate projected read.")]
	public void ReadToFile_Should_Accept_A_Projected_Collection_Of_The_Requested_Entity() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-projected-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$select=Id,Name");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(
				"{\"@odata.context\":\"http://creatio/odata/$metadata#Contact(Id,Name)\",\"value\":[{\"Id\":\"1\",\"Name\":\"John\"}]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeTrue(
			because: "a $select projection is the ordinary shape of a narrowed read, and refusing it would make the identity test unusable with the select argument the tool recommends");
		response.RowCount.Should().Be(1, because: "the projected row is a real row and must be summarized");
		fileSystem.File.Exists(outputFile).Should().BeTrue(because: "an accepted body is published");
	}

	[TestCase("null")]
	[TestCase("true")]
	[TestCase("42")]
	[TestCase("\"Unauthorized\"")]
	[Category("Unit")]
	[Description("Rejects a scalar JSON body instead of persisting it as a successful single-entity response, and leaves no output file behind.")]
	public void ReadToFile_Should_Reject_Scalar_Response_And_Write_Nothing(string scalarBody) {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-scalar-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(scalarBody)));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeFalse(
			because: "a scalar body is not OData content and must never be reported as one record");
		response.Error.Should().Be(CreatioResponseError.DescribeNonJsonReadResponse(),
			because: "the file path must reject a non-OData body with the very sentence the inline read uses");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "nothing may be persisted for a body that was rejected");
	}

	[Test]
	[Category("Unit")]
	[Description("Reports the record count and the paging annotations from the same single pass that builds the file summary, without returning the inline value.")]
	public void ReadToFile_Should_Report_Paging_Annotations_Without_Inline_Value() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-paged-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes("{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"@odata.count\":7,\"@odata.nextLink\":\"http://creatio/next\",\"value\":[{\"Id\":\"1\"}]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile, Count = true
		});

		// Assert
		response.Success.Should().BeTrue(because: "the response is a valid OData envelope");
		response.Count.Should().Be(1, because: "the page carried one record");
		response.TotalCount.Should().Be(7, because: "count=true must return the verified server total");
		response.NextLink.Should().Be("http://creatio/next", because: "the caller needs the paging continuation");
		response.Value.Should().BeNull(because: "the file destination exists to keep the value out of the MCP result");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails a count=true call whose response carries no @odata.count, and writes nothing, so an unverifiable total never reaches disk as a successful read.")]
	public void ReadToFile_Should_Fail_When_Count_Requested_But_Server_Omits_It() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-nocount-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes("{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"value\":[{\"Id\":\"1\"}]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile, Count = true
		});

		// Assert
		response.Success.Should().BeFalse(because: "an unverified total count must not be reported as verified");
		response.ErrorCode.Should().Be(ODataReadErrorCodes.IncompleteResponse,
			because: "the body IS the requested entity set and the server IS healthy - only the count annotation is missing, and success:false alone cannot tell that apart from a body that was refused as non-OData");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "a call reported as failed must leave nothing on disk");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a server error body without writing a file, so a file named after a successful read never holds an error payload.")]
	public void ReadToFile_Should_Not_Write_A_Server_Error_Body() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-error-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes("{\"error\":{\"code\":\"500\",\"message\":\"boom\"}}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeFalse(because: "an OData error body is a failed read");
		// Without this the test passes on the generic non-OData rejection too, so the whole server-error
		// classification could be deleted and it would stay green - the error body carries no
		// @odata.context, so it fails the identity test as well.
		response.ErrorCode.Should().Be(ODataReadErrorCodes.ServerReportedError,
			because: "an error the SERVER reported must be classified as such, not lumped in with a body that simply is not OData - a caller branching on the code treats the two differently");
		response.Error.Should().Be(
			CreatioResponseError.DescribeServerReportedReadError(ODataErrorKind.ServerError,
				structuredDetail: "From the error payload (validated identifiers only): code '500'"),
			because: "the file path must answer a server error with the same locally authored sentence the inline read uses, including the validated error.code (issue #1550)");
		response.Error.Should().NotContain("boom",
			because: "the free-form error.message is server prose and must stay out of the transcript");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "an error payload must not be persisted under a name that suggests a successful read");
	}

	[Test]
	[Category("Unit")]
	[Description("Bounds the diagnostic for a large server error body instead of redacting and returning the whole server message into the MCP transcript.")]
	public void ReadToFile_Should_Bound_The_Diagnostic_For_A_Large_Server_Error() {
		// Arrange — an OData error body is allowed the whole response ceiling, so its message can be megabytes.
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-bigerror-{Guid.NewGuid():N}.json");
		string hugeMessage = new('x', 512 * 1024);
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes(
				$"{{\"error\":{{\"code\":\"500\",\"message\":\"{hugeMessage}\"}}}}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		response.Success.Should().BeFalse(because: "an OData error body is a failed read");
		response.ErrorCode.Should().Be(ODataReadErrorCodes.ServerReportedError,
			because: "bounding the diagnostic must not cost the classification: without this the generic non-OData rejection satisfies every other assertion here");
		response.Error.Should().NotContain("xxxxxxxxxx",
			because: "the server's own message is classified, not quoted - copying it back is the context pressure file mode exists to avoid");
		response.Error.Length.Should().BeLessThan(1024,
			because: "the diagnostic has to be bounded by construction, not by however long the server made its message");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "an error payload must not be persisted under a name that suggests a successful read");
	}

	[Test]
	[Category("Unit")]
	[Description("Stops reading and writes nothing when the response passes the byte ceiling, so one call cannot exhaust the server's memory behind a small top.")]
	public void ReadToFile_Should_Reject_A_Response_Past_The_Byte_Ceiling() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-huge-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		//The transport abandons the transfer at the ceiling and reports it as ResponseTooLargeException; the
		//tool has to turn that into an actionable caller-facing message rather than a transport error.
		client.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns<Task<byte[]>>(_ => throw new ResponseTooLargeException(
				ODataFileContract.MaxResponseBytes + 1, ODataFileContract.MaxResponseBytes));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse result = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		result.Success.Should().BeFalse(
			because: "a response past the ceiling must be refused, not summarized and written");
		result.Error.Should().Contain("exceeds",
			because: "the caller has to be told the response was too large and how to narrow it");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "nothing may be published for a body that was refused");
	}

	[Test]
	[Category("Unit")]
	[Description("Redacts the environment URL out of a transport timeout, so a stalled read does not publish the host, port and encoded filter into the MCP transcript.")]
	public void ReadToFile_Should_Redact_The_Environment_Url_From_A_Timeout() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-timeout-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("https://prod.creatio.com:8443/0/odata/Contact?$top=25");
		//The adapter's timeout message carries the full absolute request URI. It is the tool's job to scrub it:
		//an MCP result is copied verbatim into the model transcript and is routinely logged and forwarded.
		client.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns<Task<byte[]>>(_ => throw new TimeoutException(
				"The bounded GET of https://prod.creatio.com:8443/0/odata/Contact?$top=25 did not complete within 500 ms."));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse result = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		result.Success.Should().BeFalse(because: "a transport timeout is a failed read");
		result.Error.Should().NotContain("prod.creatio.com",
			because: "the environment host must not reach the transcript through a timeout message");
		result.Error.Should().NotContain("$top=25",
			because: "the encoded filter is part of the same leak and is redacted with the URI");
		result.Error.Should().Contain("did not complete within 500 ms",
			because: "redaction is surgical - the caller still has to learn that the request timed out");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "nothing may be published for a read that never returned a body");
	}

	[Test]
	[Category("Unit")]
	[Description("Redacts the environment URL out of a streamed-GET decline, the parallel leak to the timeout branch.")]
	public void ReadToFile_Should_Redact_The_Environment_Url_From_A_Decline() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-decline-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("https://prod.creatio.com:8443/0/odata/Contact?$filter=Secret eq 1");
		//A client that cannot stream declines with the absolute request URI in the message, exactly like the
		//timeout above. Returning it verbatim published host, port and the encoded filter.
		client.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns<Task<byte[]>>(_ => throw new NotSupportedException(
				"streaming https://prod.creatio.com:8443/0/odata/Contact?$filter=Secret eq 1 is not supported"));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse result = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		});

		// Assert
		result.Success.Should().BeFalse(because: "a client that cannot bound the read is a failed read, not a hand-off");
		result.Error.Should().NotContain("prod.creatio.com",
			because: "the environment host must not reach the transcript through a decline message either");
		result.Error.Should().NotContain("Secret eq 1",
			because: "the encoded filter is part of the same leak and is redacted with the URI");
		result.Error.Should().Contain("is not supported",
			because: "redaction is surgical - the caller still has to learn the read could not be bounded");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "nothing may be published for a read that never returned a body");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes nothing and reports the cancellation when the caller abandons the call before the response arrives.")]
	public void ReadToFile_Should_Write_Nothing_When_The_Caller_Cancels() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-cancelled-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Contact?$top=25");
		using CancellationTokenSource cancellation = new();
		client.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(_ => {
				cancellation.Cancel();
				return Task.FromResult(Encoding.UTF8.GetBytes("{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"value\":[]}"));
			});
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse result = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev", Entity = "Contact", OutputFile = outputFile
		}, cancellation.Token);

		// Assert
		result.Success.Should().BeFalse(because: "an abandoned call is not a successful read");
		result.Error.Should().Contain("cancelled",
			because: "the caller has to be able to tell cancellation apart from a server failure");
		fileSystem.File.Exists(outputFile).Should().BeFalse(
			because: "a cancelled call must leave nothing behind for the caller to trip over on a retry");
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts the same query arguments as odata-read, so the split did not fork the query surface.")]
	public void ReadToFile_Should_Build_The_Same_Query_As_ODataRead() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-query-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes("{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"value\":[]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));
		JsonElement nameValue = JsonDocument.Parse("\"John\"").RootElement.Clone();

		// Act
		tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev",
			Entity = "Contact",
			OutputFile = outputFile,
			Select = JsonDocument.Parse("[\"Id\",\"Name\"]").RootElement.Clone(),
			Top = 10,
			Filters = new ODataFilters {
				All = [new ODataFilterCondition { Field = "Name", Op = "eq", Value = nameValue }]
			}
		});

		// Assert
		string builtPath = urlBuilder.ReceivedCalls()
			.Single(call => call.GetMethodInfo().Name == nameof(IServiceUrlBuilder.Build))
			.GetArguments()[0] as string;
		builtPath.Should().Contain("odata/Contact", because: "the entity set drives the request path")
			.And.Contain("$select=Id%2CName", because: "select must be escaped into the query string")
			.And.Contain("$top=10", because: "the file tool must build its query through the same shared builder as odata-read");
	}

	[Test]
	[Category("Unit")]
	[Description("A nested $select in expand reaches the file tool's request URL exactly as it reaches odata-read's (ENG-107610).")]
	public void ReadToFile_Should_Send_A_Nested_Select_In_Expand() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-expand-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		client.ExecuteGetRequestBoundedAsync(
				Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(Encoding.UTF8.GetBytes("{\"@odata.context\":\"http://creatio/odata/$metadata#Contact\",\"value\":[]}")));
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev",
			Entity = "Contact",
			OutputFile = outputFile,
			Expand = JsonDocument.Parse("\"Account($select=Id,Name),Owner\"").RootElement.Clone()
		});

		// Assert
		response.Success.Should().BeTrue(because: "the file tool shares odata-read's expand validation");
		urlBuilder.Received(1).Build("odata/Contact?$expand=Account%28%24select%3DId%2CName%29%2COwner&$top=25");
	}

	[Test]
	[Category("Unit")]
	[Description("An unsupported nested expand option is refused by the file tool before any request, exactly as odata-read refuses it.")]
	public void ReadToFile_Should_Refuse_A_Nested_Filter_In_Expand() {
		// Arrange
		MockFileSystem fileSystem = new();
		string outputFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-expand-{Guid.NewGuid():N}.json");
		ICreatioApplicationClient client = Substitute.For<ICreatioApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		ODataReadToFileTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)));

		// Act
		ODataReadResponse response = tool.ReadToFile(new ODataReadToFileArgs {
			EnvironmentName = "dev",
			Entity = "Contact",
			OutputFile = outputFile,
			Expand = JsonDocument.Parse("[\"Account($filter=Name eq 'x')\"]").RootElement.Clone()
		});

		// Assert
		response.ErrorCode.Should().Be("argument", because: "the shared validator refuses every nested option but $select");
		response.Error.Should().Contain("Nav($select=A,B)", because: "the caller needs the accepted form");
		client.ReceivedCalls().Should().BeEmpty(because: "nothing may reach Creatio for a refused expand");
		fileSystem.File.Exists(outputFile).Should().BeFalse(because: "a refused call writes no file");
	}
}
