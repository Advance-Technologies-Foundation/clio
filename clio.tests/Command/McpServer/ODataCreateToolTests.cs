using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Net.Http;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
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
public sealed class ODataCreateToolTests {
	[Test]
	[Category("Unit")]
	[Description("Reads a large create payload from rows-file and posts its rows without requiring an inline rows array.")]
	public void Create_Should_Read_Rows_From_File() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-create-{System.Guid.NewGuid():N}.json");
		fileSystem.AddFile(rowsFile, new MockFileData("[{\"Name\":\"Acme\"}]", Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"11111111-1111-1111-1111-111111111111\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(1, because: "the row loaded from disk should be posted and reported as created");
		client.Received(1).ExecuteNonReplayablePostRequest("http://creatio/odata/Account", "{\"Name\":\"Acme\"}", 30_000, 1, 1);
	}
	[TestCase(400, "{\"error\":{\"code\":\"\",\"message\":\"The property 'UsrNope' does not exist.\"}}",
		"The property 'UsrNope' does not exist.", "json", TestName = "Create_ShouldCarryTheSiteResponse_WhenTheSiteRefusesTheRow")]
	[TestCase(502, "<html><title>502 - Bad Gateway</title></html>", null, "html",
		TestName = "Create_ShouldCarryTheSiteResponse_WhenTheRowIsAnsweredWithAnHtmlPage")]
	[TestCase(500, "", null, "empty", TestName = "Create_ShouldCarryTheSiteResponse_WhenTheRowIsAnsweredWithAnEmptyBody")]
	[Category("Unit")]
	[Description("A row the site refuses carries the site's answer on its own result")]
	public void Create_ShouldCarryTheSiteResponse_OnTheFailedRow(int status, string body, string message, string kind) {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(status, body));
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		MockFileSystem fileSystem = new();
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account",
			Rows = System.Text.Json.JsonDocument.Parse("[{\"Name\":\"Acme\"}]").RootElement
		});

		// Assert
		response.Failed.Should().Be(1);
		response.Results.Should().ContainSingle()
			.Which.SiteResponse.Should().BeEquivalentTo(new SiteResponse(status, message, null, kind));
		((IStatusPreservingApplicationClient)client).Received(1).SendKeepingStatus(SiteRequestVerb.Post,
			"http://creatio/odata/Account", "{\"Name\":\"Acme\"}", 30_000, 1, 1, false);
	}

	[TestCase(415, "", false, "none", TestName = "Create_ShouldReportTheRowNotCreated_WhenAnEmpty415Refuses")]
	[TestCase(401, "", null, "unknown", TestName = "Create_ShouldKeepTheRowUnknown_WhenAnEmpty401Answers")]
	[TestCase(401, "{\"Message\":\"Authentication failed.\",\"StackTrace\":null,\"ExceptionType\":\"System.Security.Authentication.AuthenticationException\"}", null, "unknown",
		TestName = "Create_ShouldKeepTheRowUnknown_WhenTheAuthenticationEnvelopeAnswers")]
	[TestCase(403, "", null, "unknown", TestName = "Create_ShouldKeepTheRowUnknown_WhenAnEmpty403Answers")]
	[TestCase(405, "<html>Method Not Allowed</html>", false, "none", TestName = "Create_ShouldReportTheRowNotCreated_WhenA405PageRefuses")]
	[TestCase(413, "", false, "none", TestName = "Create_ShouldReportTheRowNotCreated_WhenTheRowIsTooLarge")]
	[TestCase(404, "", null, "unknown", TestName = "Create_ShouldKeepTheRowUnknown_WhenAnEmpty404Answers")]
	[TestCase(403, "{\"error\":{\"code\":\"\",\"message\":\"No rights to insert\"}}", null, "unknown",
		TestName = "Create_ShouldKeepTheRowUnknown_WhenA403CarriesTheApplicationsODataError")]
	[TestCase(502, "", null, "unknown", TestName = "Create_ShouldKeepTheRowUnknown_WhenAGatewayAnswers")]
	[Category("Unit")]
	[Description("A row's POST is that row's one write, sent once and never replayed: a refusal without processing proves the row was not created")]
	public void Create_ShouldReportTheProvenRowOutcome(int status, string body, bool? recordCreated, string sideEffect) {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(status, body));
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		MockFileSystem fileSystem = new();
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account",
			Rows = System.Text.Json.JsonDocument.Parse("[{\"Name\":\"Acme\"}]").RootElement
		});

		// Assert
		ODataRowResult row = response.Results.Should().ContainSingle().Subject;
		row.Success.Should().BeFalse();
		row.RecordCreated.Should().Be(recordCreated);
		row.Diagnostic!.SideEffect.Should().Be(sideEffect);
		row.SiteResponse!.Status.Should().Be(status);
		if (sideEffect == "none") {
			row.Diagnostic.RetryAdvice.Should().Be(DataWriteDiagnostic.RefusedWithoutProcessingAdvice);
			row.Error.Should().Be($"Creatio refused the create with HTTP {status} without processing it, so this row "
				+ "was not created.");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a rows-file that passed the open-time ceiling check and then grew, instead of allocating and reading whatever it became.")]
	public void Create_Should_Reject_A_RowsFile_That_Grew_After_It_Was_Opened() {
		// Arrange
		//The open checks the descriptor length ONCE and hands back a live stream. On Unix another writer can
		//grow that same inode afterwards, so a read sized from a length taken after the open walks straight
		//past the ceiling. This double reproduces exactly that: the ceiling check passes on the size the file
		//had, and the stream then carries one byte more than the ceiling allows.
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-create-grown-{System.Guid.NewGuid():N}.json");
		fileSystem.AddFile(rowsFile, new MockFileData("[{\"Name\":\"Acme\"}]", Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(
			resolver,
			new OperationCorrelationIdProvider(),
			new ODataFileContract(fileSystem, new GrowingConfinedFileAccess(ODataFileContract.MaxPayloadBytes + 1)),
			new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0,
			because: "a file that grew past the ceiling after it was opened is over the ceiling, whatever its length said at open time");
		response.Error.Should().Contain(ODataFileContract.MaxPayloadBytes.ToString(),
			because: "the growth case has to report the same limit as the size case, not a different failure");
		resolver.DidNotReceive().Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>());
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a rows-file larger than the 10 MiB payload bound with the byte-count diagnostic, before the environment is resolved and before any POST.")]
	public void Create_Should_Reject_A_RowsFile_Over_The_Payload_Bound_Before_Any_Post() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-create-huge-{System.Guid.NewGuid():N}.json");
		//One byte past the bound: the check has to be the limit itself, not a round approximation of it.
		long overLimit = ODataFileContract.MaxPayloadBytes + 1;
		string padding = new('x', (int)(overLimit - "[{\"Name\":\"\"}]".Length));
		fileSystem.AddFile(rowsFile, new MockFileData($"[{{\"Name\":\"{padding}\"}}]", Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0,
			because: "reading, parsing and cloning an unbounded payload is the memory-exhaustion lever the bound exists to close");
		response.Error.Should().Contain(ODataFileContract.MaxPayloadBytes.ToString(),
			because: "the diagnostic has to name the limit so the caller knows what to split the payload against");
		resolver.DidNotReceive().Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>());
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a misspelled rows_file key instead of dropping it and posting the inline rows, which would execute an ambiguous request.")]
	public void Create_Should_Reject_An_Unbound_File_Source_Alias_Before_Any_Post() {
		// Arrange
		MockFileSystem fileSystem = new();
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());
		ODataCreateArgs args = JsonSerializer.Deserialize<ODataCreateArgs>(
			"""{"environment-name":"dev","entity":"Account","rows":[{"Name":"Inline"}],"rows_file":"C:/payload.json"}""")!;

		// Act
		ODataCreateBatchResponse response = tool.Create(args);

		// Assert
		response.Created.Should().Be(0,
			because: "a request naming two payload sources is ambiguous, even when one of them is misspelled");
		response.Error.Should().Contain("rows-file",
			because: "the caller has to be told the canonical spelling of the key that was dropped");
		resolver.DidNotReceive().Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>());
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects an entirely unknown argument before the environment is resolved, so a typo cannot execute a partially understood request.")]
	public void Create_Should_Reject_An_Unknown_Argument_Before_Any_Post() {
		// Arrange
		MockFileSystem fileSystem = new();
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());
		ODataCreateArgs args = JsonSerializer.Deserialize<ODataCreateArgs>(
			"""{"environment-name":"dev","entity":"Account","rows":[{"Name":"Inline"}],"stopOnErrors":true}""")!;

		// Act
		ODataCreateBatchResponse response = tool.Create(args);

		// Assert
		response.Created.Should().Be(0,
			because: "an unbound argument means the request was not understood as written");
		response.Error.Should().Contain("stopOnErrors",
			because: "the caller has to see which key was not accepted");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects rows and rows-file together instead of silently preferring one, so a caller never sends a payload it did not mean to.")]
	public void Create_Should_Reject_Rows_And_RowsFile_Together() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-create-{System.Guid.NewGuid():N}.json");
		fileSystem.AddFile(rowsFile, new MockFileData("[{\"Name\":\"FromFile\"}]", Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Inline\"}]"), RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0,
			because: "two payload sources are ambiguous and picking one silently would send data the caller did not choose");
		response.Error.Should().Contain("not both",
			because: "the caller has to be told which argument to drop");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Reports a missing rows-file as a structured request error rather than letting the file exception escape as a protocol failure.")]
	public void Create_Should_Report_Missing_RowsFile() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-create-absent-{System.Guid.NewGuid():N}.json");
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0,
			because: "an absent payload file is a request error, not a transport failure");
		response.Error.Should().Contain("was not found",
			because: "the caller has to know the path did not resolve to a file");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Reports malformed rows-file JSON as a structured request error instead of surfacing a raw parser exception.")]
	public void Create_Should_Report_Invalid_RowsFile_Json() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-create-bad-{System.Guid.NewGuid():N}.json");
		fileSystem.AddFile(rowsFile, new MockFileData("{ not json", Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0,
			because: "an unparseable payload must fail the request, not the MCP protocol frame");
		response.Error.Should().Contain("must contain valid JSON",
			because: "the caller has to know the file content is at fault, not the request shape");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a rows-file holding a JSON object: create takes an array of rows, and a lone object would otherwise fall through the array check with a confusing message.")]
	public void Create_Should_Reject_RowsFile_That_Is_Not_An_Array() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), $"odata-create-obj-{System.Guid.NewGuid():N}.json");
		fileSystem.AddFile(rowsFile, new MockFileData("{\"Name\":\"Acme\"}", Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0,
			because: "a single object is not a batch of rows and must not be posted as one");
		response.Error.Should().Contain("non-empty array",
			because: "the caller has to know the expected payload shape");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a rows-file outside the workspace and the OS temp directory: without confinement the argument is an arbitrary file reader that forwards whatever it reads to the OData endpoint.")]
	public void Create_Should_Reject_RowsFile_Outside_The_Allowed_Locations() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());
		string outsidePath = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "clio-odata-confinement-probe.json");

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = outsidePath
		});

		// Assert
		response.Created.Should().Be(0,
			because: "a path outside the allowed locations must never be opened, whether or not it exists");
		response.Error.Should().Contain("allowed locations",
			because: "the caller has to be told the path was refused by confinement, not simply missing");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts a rows-file holding exactly the 1000-row ceiling, so the limit is inclusive rather than off by one.")]
	public void Create_Should_Accept_A_RowsFile_At_The_Row_Ceiling() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(),
			$"odata-create-ceiling-{System.Guid.NewGuid():N}.json");
		string rows = "[" + string.Join(",", Enumerable.Range(0, ODataCreateTool.MaxRowCount)
			.Select(index => $"{{\"Name\":\"Row{index}\"}}")) + "]";
		fileSystem.AddFile(rowsFile, new MockFileData(rows, Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"11111111-1111-1111-1111-111111111111\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(ODataCreateTool.MaxRowCount,
			because: "the published ceiling is the largest accepted batch, not the first rejected one");
		client.Received(ODataCreateTool.MaxRowCount).ExecuteNonReplayablePostRequest(
			"http://creatio/odata/Account", Arg.Any<string>(), 30_000, 1, 1);
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects one row over the ceiling before the environment is resolved and before any POST, so a caller can batch without discovering the limit through a partial write.")]
	public void Create_Should_Reject_A_RowsFile_Over_The_Row_Ceiling_Before_Resolving_Or_Posting() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(),
			$"odata-create-over-{System.Guid.NewGuid():N}.json");
		string rows = "[" + string.Join(",", Enumerable.Range(0, ODataCreateTool.MaxRowCount + 1)
			.Select(index => $"{{\"Name\":\"Row{index}\"}}")) + "]";
		fileSystem.AddFile(rowsFile, new MockFileData(rows, Encoding.UTF8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0);
		response.Error.Should().Contain($"{ODataCreateTool.MaxRowCount + 1} entries",
			because: "the caller has to be told how far over the limit the payload was");
		response.Error.Should().Contain($"{ODataCreateTool.MaxRowCount}-row limit");
		resolver.DidNotReceiveWithAnyArgs().Resolve<IApplicationClient>(null);
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a rows-file that is not valid UTF-8 and issues no POST, instead of decoding the invalid bytes to U+FFFD and sending silently altered data.")]
	public void Create_Should_Reject_A_RowsFile_That_Is_Not_Valid_Utf8_Without_Posting() {
		// Arrange - 0xC3 opens a two-byte sequence that 0x28 cannot continue, so strict UTF-8 rejects it.
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(),
			$"odata-create-utf8-{System.Guid.NewGuid():N}.json");
		byte[] invalidUtf8 = [
			(byte)'[', (byte)'{', (byte)'"', (byte)'N', (byte)'"', (byte)':', (byte)'"',
			0xC3, 0x28,
			(byte)'"', (byte)'}', (byte)']'
		];
		fileSystem.AddFile(rowsFile, new MockFileData(invalidUtf8));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0);
		response.Error.Should().Contain("not valid UTF-8",
			because: "a corrupted payload is a caller-facing input error, not a transport failure");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a UTF-16LE rows-file and issues no POST: the BOM must not select an encoding, or the UTF-8-only contract is decided by the file rather than by the contract.")]
	public void Create_Should_Reject_A_Utf16_RowsFile_Without_Posting() {
		// Arrange - a real UTF-16LE payload WITH its BOM. ReadAllText's BOM detection would decode this fine.
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(),
			$"odata-create-utf16-{System.Guid.NewGuid():N}.json");
		byte[] utf16WithBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true)
			.GetPreamble()
			.Concat(Encoding.Unicode.GetBytes("[{\"Name\":\"A\"}]"))
			.ToArray();
		fileSystem.AddFile(rowsFile, new MockFileData(utf16WithBom));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Created.Should().Be(0);
		response.Error.Should().Contain("not valid UTF-8",
			because: "0xFF/0xFE cannot start a UTF-8 sequence, so a UTF-16 file must be reported as the input error it is rather than decoded by BOM detection");
		client.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Accepts a UTF-8 rows-file that carries a BOM: it is legal UTF-8, and the BOM must be stripped before JSON parsing rather than reaching the parser as U+FEFF.")]
	public void Create_Should_Accept_A_Utf8_RowsFile_With_A_Bom() {
		// Arrange
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(),
			$"odata-create-utf8bom-{System.Guid.NewGuid():N}.json");
		byte[] utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
			.GetPreamble()
			.Concat(Encoding.UTF8.GetBytes("[{\"Name\":\"A\"}]"))
			.ToArray();
		fileSystem.AddFile(rowsFile, new MockFileData(utf8WithBom));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"00000000-0000-0000-0000-000000000001\"}");
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", RowsFile = rowsFile
		});

		// Assert
		response.Error.Should().BeNull(
			because: "a UTF-8 BOM is legal UTF-8; rejecting it would make the strictness about the BOM rather than about the encoding");
		response.Created.Should().Be(1,
			because: "the row behind the BOM must still be posted");
	}

	[Test]
	[Category("Unit")]
	[Description("Counts the same bare array identically whether it arrives inline or through rows-file, so the summary does not depend on how the payload was supplied.")]
	public void Create_Should_Report_The_Same_Counts_For_Inline_And_File_Rows() {
		// Arrange
		const string bareArray = "[{\"Name\":\"A\"},{\"Name\":\"B\"},{\"Name\":\"C\"}]";
		MockFileSystem fileSystem = new();
		string rowsFile = fileSystem.Path.Combine(fileSystem.Path.GetTempPath(),
			$"odata-create-parity-{System.Guid.NewGuid():N}.json");
		fileSystem.AddFile(rowsFile, new MockFileData(bareArray, Encoding.UTF8));

		// Act
		ODataCreateBatchResponse inlineResponse = CreateWithRows(fileSystem,
			args => args with { Rows = Arr(bareArray) });
		ODataCreateBatchResponse fileResponse = CreateWithRows(fileSystem,
			args => args with { RowsFile = rowsFile });

		// Assert
		fileResponse.Created.Should().Be(inlineResponse.Created,
			because: "rows-file is a delivery mechanism for the same array, not a different contract");
		fileResponse.Failed.Should().Be(inlineResponse.Failed);
		fileResponse.Results.Should().HaveSameCount(inlineResponse.Results);
		inlineResponse.Created.Should().Be(3, because: "all three rows of the bare array are posted");
	}

	private static ODataCreateBatchResponse CreateWithRows(
		MockFileSystem fileSystem, Func<ODataCreateArgs, ODataCreateArgs> configure) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"11111111-1111-1111-1111-111111111111\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(fileSystem, new MockConfinedFileAccess(fileSystem)), new ODataWriteVerifier());
		return tool.Create(configure(new ODataCreateArgs { EnvironmentName = "dev", Entity = "Account" }));
	}

	private static JsonElement Arr(string json) => JsonDocument.Parse(json).RootElement.Clone();

	[TestCase("[]")]
	[TestCase("null")]
	[Category("Unit")]
	[Description("A received JSON scalar or array remains a received response even when creation parsing rejects it.")]
	public void Create_ShouldPreserveReceipt_WhenResponseShapeIsInvalid(string body) {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), 30000, 1, 1).Returns(body);
		ODataCreateTool tool = BuildTool(client);
		// Act
		var result = tool.Create(new() { EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Probe\"}]") });
		// Assert
		result.Results[0].Diagnostic.TransportOutcome.Should().Be("response-received", because: "parsing cannot erase the observed transport boundary");
		result.Results[0].Diagnostic.SideEffect.Should().Be("unknown", because: "malformed acknowledgement cannot establish the write outcome");
	}

	[Test]
	[Category("Unit")]
	[Description("Advertises a stable, non-read-only, non-destructive, non-idempotent MCP tool name for odata-create.")]
	public void Create_Should_Advertise_Stable_Tool_Name() {
		// Arrange
		// Act
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(ODataCreateTool)
			.GetMethod(nameof(ODataCreateTool.Create))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Assert
		attribute.Name.Should().Be(ODataCreateTool.ToolName, because: "the tool name is part of the stable MCP contract");
		attribute.ReadOnly.Should().BeFalse(because: "odata-create mutates state by inserting records");
		attribute.Destructive.Should().BeFalse(because: "creating a record does not destroy existing state");
		attribute.Idempotent.Should().BeFalse(because: "repeating a create inserts another record");
	}

	[Test]
	[Category("Unit")]
	[Description("Posts each row to the entity set URL and returns the created records with their Ids.")]
	public void Create_Should_Post_Rows_And_Return_Created_Records() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(
				"{\"Id\":\"11111111-1111-1111-1111-111111111111\",\"Name\":\"Acme\"}",
				"{\"Id\":\"22222222-2222-2222-2222-222222222222\",\"Name\":\"Globex\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"Acme\"},{\"Name\":\"Globex\"}]"),
			// The read-back builds the collection URL again; this test pins the POST path alone.
			Verify = false
		});

		// Assert
		response.Created.Should().Be(2, because: "both rows insert successfully");
		response.Failed.Should().Be(0, because: "no row failed");
		response.Results[0].Index.Should().Be(0, because: "per-row results preserve input order");
		response.Results[0].Id.Should().Be("11111111-1111-1111-1111-111111111111", because: "the first created record Id is reported");
		response.Results[1].Index.Should().Be(1, because: "per-row results preserve input order");
		response.Results[1].Id.Should().Be("22222222-2222-2222-2222-222222222222", because: "the second created record Id is reported");
		urlBuilder.Received(1).Build("odata/Account");
		client.Received(2).ExecuteNonReplayablePostRequest("http://creatio/odata/Account", Arg.Any<string>(), 30_000, 1, 1);
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves environment-scoped dependencies for the provided environment name.")]
	public void Create_Should_Resolve_Environment_Scoped_Client() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://env/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"11111111-1111-1111-1111-111111111111\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		tool.Create(new ODataCreateArgs { EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"A\"}]") });

		// Assert
		// because: one paired resolution is the point - two separate ones re-read the settings and could
		// pair one environment's authenticated session with another environment's url
		resolver.Received(1).ResolvePair<IApplicationClient, IServiceUrlBuilder>(
			Arg.Is<EnvironmentOptions>(o => o.Environment == "dev"));
		resolver.DidNotReceive().Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>());
		resolver.DidNotReceive().Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a request-level failure without any remote call when entity is missing.")]
	public void Create_Should_Fail_When_Entity_Missing() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = " ", Rows = Arr("[{\"Name\":\"A\"}]")
		});

		// Assert
		response.Error.Should().Be("entity is required.", because: "a blank entity is a request-level error");
		resolver.DidNotReceive().Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a request-level failure without any remote call when rows is empty.")]
	public void Create_Should_Fail_When_Rows_Empty() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[]")
		});

		// Assert
		response.Error.Should().Contain("rows is required", because: "an empty rows array is a request-level error");
		resolver.DidNotReceive().Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("An OData error body on a row is surfaced as a structured per-row failure.")]
	public void Create_Should_Surface_ODataError_As_Failure() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"error\":{\"code\":\"\",\"message\":\"Column Name is required\"}}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"X\":1}]")
		});

		// Assert
		response.Failed.Should().Be(1, because: "the single row failed with an OData error");
		response.Results.Single().Success.Should().BeFalse(because: "an OData error body is not a successful create");
		response.Results.Single().Error.Should().Be("Column Name is required", because: "the OData error message is surfaced verbatim");
	}

	[Test]
	[Category("Unit")]
	[Description("An ASP.NET server error body returned with a non-failing status is reported as a per-row failure, not a created record.")]
	public void Create_Should_Surface_AspNet_ServerError_As_Failure() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/AddressType");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Message\":\"An error has occurred.\",\"ExceptionMessage\":\"Object reference not set to an instance of an object.\",\"ExceptionType\":\"System.NullReferenceException\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "AddressType", Rows = Arr("[{\"Name\":\"Office\"}]")
		});

		// Assert
		response.Results.Single().Success.Should().BeFalse(because: "a server error body must never be reported as a successful create");
		response.Results.Single().Error.Should().Contain("Object reference", because: "the ASP.NET exception message is surfaced");
		response.Results.Single().Id.Should().BeNull(because: "no record was created");
	}

	[Test]
	[Category("Unit")]
	[Description("A Web API routing error body ({Message, MessageDetail}) for an unregistered controller is reported as a per-row failure, not a created record.")]
	public void Create_Should_Surface_Routing_Error_As_Failure() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/0/odata/UsrCustomerStatus");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Message\":\"No HTTP resource was found that matches the request URI '.../0/odata/UsrCustomerStatus'.\",\"MessageDetail\":\"No type was found that matches the controller named 'UsrCustomerStatus'.\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "UsrCustomerStatus", Rows = Arr("[{\"Name\":\"Active\"}]")
		});

		// Assert
		response.Failed.Should().Be(1, because: "the single row failed with a routing error");
		response.Created.Should().Be(0, because: "no record was created against an unregistered entity set");
		response.Results.Single().Success.Should().BeFalse(because: "a {Message, MessageDetail} routing body must never be reported as a successful create");
		response.Results.Single().Error.Should().Contain("controller named 'UsrCustomerStatus'", because: "the MessageDetail identifies the unregistered controller");
		response.Results.Single().Error.Should().Contain(CreatioResponseError.UnregisteredEntityHint, because: "the create path funnels through the same shared TryDetect and must surface the identical hint (asserted via the constant to avoid drift)");
		response.Results.Single().Id.Should().BeNull(because: "no record was created against an unregistered entity set");
	}

	[Test]
	[Category("Unit")]
	[Description("A bare {Message} body without MessageDetail is a per-row failure without the unregistered-entity hint, mirroring the read-side boundary on the shared detector.")]
	public void Create_Should_Surface_Bare_Message_Body_As_Failure_Without_Registration_Hint() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Message\":\"Authorization has been denied for this request.\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Office\"}]")
		});

		// Assert
		response.Failed.Should().Be(1, because: "a bare {Message} body is an error, not a created record");
		response.Results.Single().Success.Should().BeFalse(because: "a bare {Message} body with no entity members is not a successful create");
		response.Results.Single().Error.Should().Contain("Authorization has been denied", because: "the Message text is surfaced verbatim");
		response.Results.Single().Error.Should().NotContain(CreatioResponseError.UnregisteredEntityHint, because: "without MessageDetail the failure is not identifiable as a routing error, so the registration hint must not be appended");
	}

	[Test]
	[Category("Unit")]
	[Description("A created-record echo that legitimately carries a Message column is reported as a successful create, proving the routing-error heuristic does not misfire on genuine create responses.")]
	public void Create_Should_Not_Misclassify_Created_Entity_With_Message_Column() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/EmailMessageData");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"@odata.context\":\"http://creatio/odata/$metadata#EmailMessageData/$entity\",\"Id\":\"22222222-2222-2222-2222-222222222222\",\"Message\":\"Hello there\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "EmailMessageData", Rows = Arr("[{\"Message\":\"Hello there\"}]")
		});

		// Assert
		response.Created.Should().Be(1, because: "a create echo carrying @odata.context + Id is a real created record, even with a Message column");
		response.Results.Single().Success.Should().BeTrue(because: "the routing-error detection must not swallow a genuine created-record echo");
		response.Results.Single().Id.Should().Be("22222222-2222-2222-2222-222222222222", because: "the created record's Id must be surfaced");
	}

	[Test]
	[Category("Unit")]
	[Description("A created-record echo carrying a business Success=false column is still a successful create: the BaseResponse detector belongs to Creatio's service envelopes and must not run against an OData body, where Success is an ordinary entity column and the write has already happened.")]
	public void Create_Should_Not_Misclassify_Created_Entity_With_Success_Column() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/UsrIntegrationLog");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"@odata.context\":\"http://creatio/odata/$metadata#UsrIntegrationLog/$entity\","
				+ "\"Id\":\"33333333-3333-3333-3333-333333333333\",\"Success\":false,"
				+ "\"errorInfo\":null}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "UsrIntegrationLog", Rows = Arr("[{\"Success\":false}]")
		});

		// Assert
		response.Created.Should().Be(1, because: "the record was created; Success here is a column of the entity, not a service envelope flag");
		response.Failed.Should().Be(0, because: "reporting this write as failed invites a duplicate retry of a record that already exists");
		response.Results.Single().Success.Should().BeTrue(because: "the BaseResponse envelope detector must not run against an OData payload");
		response.Results.Single().Id.Should().Be("33333333-3333-3333-3333-333333333333", because: "the created record's Id must be surfaced");
	}

	[Test]
	[Category("Unit")]
	[Description("An explicit error envelope that also carries an Id is a failure: Id is not proof of a payload, so a non-zero Code with an Exception must win and the row must not be reported as created.")]
	public void Create_Should_Surface_Id_Bearing_Error_Envelope_As_Failure() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Code\":-1,\"Exception\":\"Access to the entity is denied.\","
				+ "\"Id\":\"44444444-4444-4444-4444-444444444444\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Office\"}]")
		});

		// Assert
		response.Failed.Should().Be(1, because: "an explicit non-zero Code with an Exception is an error even when the body carries an Id");
		response.Created.Should().Be(0, because: "no record was created, so nothing may be counted as created");
		response.Results.Single().Success.Should().BeFalse(because: "an Id member is carried by any envelope and is not structural proof of an OData payload");
		response.Results.Single().Error.Should().Contain("Access to the entity is denied", because: "the rejection reason must reach the caller");
	}

	[Test]
	[Category("Unit")]
	[Description("A created-record echo carrying a numeric Code plus a Message is still a successful create: the DataService/AuthService envelope detector must not claim a body that also holds OData payload members, because the write has already happened and a reported failure invites a duplicate retry.")]
	public void Create_Should_Not_Misclassify_Created_Entity_With_Code_And_Message_Columns() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/UsrThing");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"@odata.context\":\"http://creatio/odata/$metadata#UsrThing/$entity\",\"Id\":\"33333333-3333-3333-3333-333333333333\",\"Code\":200,\"Message\":\"Created\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "UsrThing", Rows = Arr("[{\"Code\":200}]")
		});

		// Assert
		response.Created.Should().Be(1, because: "a non-zero Code column on a body that also carries @odata.context and Id is data, not a DataService error envelope");
		response.Results.Single().Success.Should().BeTrue(because: "reporting a completed create as a failure invites a duplicate retry");
		response.Results.Single().Id.Should().Be("33333333-3333-3333-3333-333333333333", because: "the created record's Id must be surfaced");
	}

	[Test]
	[Category("Unit")]
	[Description("The absolute request URI carried by a bare-Message routing body is redacted on the create path too, mirroring the read-side guard so a silent removal of the Redact call would fail a test.")]
	public void Create_Should_Redact_Server_Uri_In_Routing_Error() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://secret-host:88/prod-app/0/odata/UsrCustomerStatus");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Message\":\"No HTTP resource was found that matches the request URI 'http://secret-host:88/prod-app/0/odata/UsrCustomerStatus'.\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "UsrCustomerStatus", Rows = Arr("[{\"Name\":\"Active\"}]")
		});

		// Assert
		response.Results.Single().Success.Should().BeFalse(because: "a bare-Message routing body is still a per-row failure on the create path");
		response.Results.Single().Error.Should().NotContain("secret-host", because: "the environment host embedded in the routing Message must be redacted on the create path exactly as on the read path");
	}

	[Test]
	[Category("Unit")]
	[Description("An empty {Message} (or empty {Message, MessageDetail}) body is surfaced as a per-row failure with an explicit contentless-response message and no registration hint, verifying the empty-body fallback branch.")]
	public void Create_Should_Surface_Empty_Message_Body_As_Failure_With_Explicit_Text() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Message\":\"\",\"MessageDetail\":\"\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Office\"}]")
		});

		// Assert
		response.Results.Single().Success.Should().BeFalse(because: "a body whose only members are empty Message/MessageDetail is an error, not a created record");
		response.Results.Single().Error.Should().Be("Creatio returned an empty error response.", because: "an empty error body must degrade to an explicit contentless message rather than an empty or leading-space string");
		response.Results.Single().Error.Should().NotContain(CreatioResponseError.UnregisteredEntityHint, because: "an empty body carries no MessageDetail, so it is not identifiable as a routing error and must not get the registration hint");
	}

	[Test]
	[Category("Unit")]
	[Description("An unrecognized error body (not one of TryDetect's shapes) that reaches the id-missing fallback is redacted, so response host detail cannot leak through the create path's catch-all failure branch.")]
	public void Create_Should_Redact_Unrecognized_Error_Body_In_Id_Missing_Fallback() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		// A ModelState validation body carries a member beyond Message/MessageDetail, so TryDetect does
		// not recognize it; with no Id it falls through to the id-missing fallback branch.
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Message\":\"The request is invalid.\",\"ModelState\":{\"row\":[\"failed calling http://secret-host:88/prod-app/0/odata/Account\"]}}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Office\"}]")
		});

		// Assert
		response.Results.Single().Success.Should().BeFalse(because: "a body with no created-record Id is a per-row failure");
		response.Results.Single().Error.Should().NotContain("secret-host", because: "the id-missing fallback embeds raw response text and must redact host detail to keep parity with the other error branches");
	}

	[Test]
	[Category("Unit")]
	[Description("A numeric primary key in the response body is accepted as a created record rather than reported as a missing Id.")]
	public void Create_Should_Accept_Numeric_Id() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/NumberKeyed");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":42,\"Name\":\"Office\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "NumberKeyed", Rows = Arr("[{\"Name\":\"Office\"}]")
		});

		// Assert
		response.Created.Should().Be(1, because: "a numeric Id still identifies a created record");
		response.Results.Single().Success.Should().BeTrue(because: "a non-string key must not be misreported as a failure");
		response.Results.Single().Id.Should().Be("42", because: "the numeric key is surfaced as its raw value");
	}

	[Test]
	[Category("Unit")]
	[Description("A success-status body without an Id is treated as a per-row failure, since a real OData create always echoes the record Id.")]
	public void Create_Should_Fail_When_Response_Has_No_Id() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/AddressType");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Name\":\"Office\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "AddressType", Rows = Arr("[{\"Name\":\"Office\"}]")
		});

		// Assert
		response.Results.Single().Success.Should().BeFalse(because: "a body without an Id is not a created record");
		response.Results.Single().Error.Should().Contain("did not return a record Id", because: "the missing-Id reason is reported");
	}

	[Test]
	[Category("Unit")]
	[Description("By default a failed row does not abort the batch: remaining rows are still inserted and reported.")]
	public void Create_Should_Continue_After_Row_Failure_By_Default() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(
				"{\"error\":{\"code\":\"\",\"message\":\"bad row\"}}",
				"{\"Id\":\"22222222-2222-2222-2222-222222222222\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Bad\"},{\"Name\":\"Good\"}]")
		});

		// Assert
		response.Created.Should().Be(1, because: "the second row inserts even though the first failed");
		response.Failed.Should().Be(1, because: "the first row failed");
		response.Results.Should().HaveCount(2, because: "continue-on-error attempts every row");
		client.Received(2).ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), 30_000, 1, 1);
	}

	[Test]
	[Category("Unit")]
	[Description("With stop-on-error the batch aborts after the first failed row and does not attempt later rows.")]
	public void Create_Should_Stop_After_Row_Failure_When_Requested() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"error\":{\"code\":\"\",\"message\":\"bad row\"}}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", StopOnError = true,
			Rows = Arr("[{\"Name\":\"Bad\"},{\"Name\":\"NeverTried\"}]")
		});

		// Assert
		response.Failed.Should().Be(1, because: "the first row failed and aborted the batch");
		response.Results.Should().HaveCount(1, because: "stop-on-error aborts before the second row");
		client.Received(1).ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), 30_000, 1, 1);
	}

	[Test]
	[Category("Unit")]
	[Description("Stops the batch when the caller cancels it: no further row is POSTed, and the first unattempted row is reported as definitely not created.")]
	public void Create_Should_Stop_Posting_When_The_Caller_Cancels() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		using CancellationTokenSource cancellation = new();
		//Cancel from inside the first POST, so the guard is exercised BETWEEN rows exactly as a caller
		//disconnecting mid-batch would trigger it.
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				cancellation.Cancel();
				return "{\"Id\":\"11111111-1111-1111-1111-111111111111\"}";
			});
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"First\"},{\"Name\":\"Second\"},{\"Name\":\"Third\"}]")
		}, cancellation.Token);

		// Assert
		client.Received(1).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		response.Created.Should().Be(1, because: "only the row already in flight completes");
		response.Results.Should().HaveCount(2,
			because: "the first row that was not attempted is reported, and nothing after it is sent");
		response.Results[1].RecordCreated.Should().BeFalse(
			because: "a row that was never sent definitely did not insert, so the caller can re-send it safely");
		response.Results[1].Error.Should().Contain("cancelled",
			because: "the caller has to know the batch stopped early and why");
	}

	[Test]
	[Category("Unit")]
	[Description("Caps each row's request timeout to what is left of the batch budget, so the last row cannot overshoot the aggregate deadline by a further full timeout.")]
	public void Create_Should_Cap_Row_Timeout_To_The_Batch_Budget() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns("http://creatio/odata/Account");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"11111111-1111-1111-1111-111111111111\"}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), new ODataFileContract(Substitute.For<System.IO.Abstractions.IFileSystem>(), new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>())), new ODataWriteVerifier());

		// Act
		tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Acme\"}]")
		});

		// Assert
		client.Received(1).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(),
			Arg.Any<string>(),
			Arg.Is<int>(timeout => timeout > 0 && timeout <= ODataCreateTool.RowRequestTimeoutMs),
			Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the row-ceiling wording and the enforced ceiling derived from one another, so an agent cannot read one limit off a description and be rejected by another.")]
	public void Create_Should_Publish_The_Enforced_Row_Ceiling() {
		// Arrange

		// Act
		string limitText = ODataCreateTool.RowCountLimitDescription;

		// Assert
		ODataCreateTool.MaxRowCountText.Should().Be(ODataCreateTool.MaxRowCount.ToString(CultureInfo.InvariantCulture),
			because: "the text form of the ceiling is what every description is built from, so it must equal the enforced value");
		limitText.Should().Contain(ODataCreateTool.MaxRowCountText,
			because: "the shared wording has to state the number it enforces");
	}

	#region record-created side-effect state

	/// <summary>
	/// The file contract this tool now takes as a required dependency, backed by substitutes: these tests
	/// exercise the inline create path, which never reaches it.
	/// </summary>
	private static ODataFileContract StubFileContract() =>
		new(Substitute.For<System.IO.Abstractions.IFileSystem>(),
			new MockConfinedFileAccess(Substitute.For<System.IO.Abstractions.IFileSystem>()));

	private static ODataCreateTool BuildTool(IApplicationClient client) {
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		return new ODataCreateTool(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier());
	}

	[Test]
	[Category("Unit")]
	[Description("The advertised odata-create description documents the record-created side-effect state and the no-blind-retry rule, so a consumer learns the contract from the tool surface rather than from clio source.")]
	public void Create_Should_Advertise_The_RecordCreated_Contract() {
		// Arrange
		// Act
		// Fully qualified: NUnit ships its own DescriptionAttribute, and this assertion is about the
		// System.ComponentModel one the MCP surface actually advertises.
		System.ComponentModel.DescriptionAttribute description =
			(System.ComponentModel.DescriptionAttribute)typeof(ODataCreateTool)
				.GetMethod(nameof(ODataCreateTool.Create))!
				.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
				.Single();

		// Assert
		// Asserts the FIELD NAME only. It is a contract identifier and cannot change without a consumer
		// noticing; the surrounding prose can be reworded freely, and pinning it here would fail CI for a
		// rewrite rather than for a defect.
		description.Description.Should().Contain("record-created",
			because: "the side-effect state is only actionable if the advertised contract names it");
	}

	[Test]
	[Category("Unit")]
	[Description("A row echoed back with its Id reports record-created true, so a caller can act on the side effect without inferring it from the success flag.")]
	public void Create_Should_Report_RecordCreated_True_On_Success() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"11111111-1111-1111-1111-111111111111\"}");
		ODataCreateTool tool = BuildTool(client);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Acme\"}]")
		});

		// Assert
		response.Results[0].RecordCreated.Should().BeTrue(because: "the server echoed the created record");
		response.Results[0].RetryGuidance.Should().BeNull(because: "a verified insert needs no retry advice");
		response.Unverified.Should().Be(0, because: "nothing is in an unknown state");
	}

	[Test]
	[Category("Unit")]
	[Description("A server error payload leaves record-created unknown rather than false, because Creatio can fail a POST after the row is already written - reporting not-inserted would invite a duplicating retry.")]
	public void Create_Should_Report_RecordCreated_Unknown_On_Server_Error() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"error\":{\"code\":\"\",\"message\":\"An error has occurred.\"}}");
		ODataCreateTool tool = BuildTool(client);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "MailboxSyncSettings", Rows = Arr("[{\"UserName\":\"probe\"}]")
		});

		// Assert
		response.Results[0].Success.Should().BeFalse(because: "the server reported the call as failed");
		response.Results[0].RecordCreated.Should().BeNull(
			because: "a post-insert handler can throw after the record persists, so not-inserted is NOT known");
		response.Results[0].RetryGuidance.Should().NotBeNullOrWhiteSpace(
			because: "an unknown side effect must tell the caller to verify instead of retrying");
		response.Unverified.Should().Be(1, because: "the batch must surface how many rows are unverified");
	}

	[Test]
	[Category("Unit")]
	[Description("GH-1699: an FK-violation body adds clio's validated-identifier hint to the row error while record-created stays unknown and the retry guidance is unchanged.")]
	public void Create_Should_Add_The_Foreign_Key_Hint_Without_Changing_The_Side_Effect_Fields() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(Clio.Tests.Common.CreatioResponseErrorStructuredDetailTests.PostgresInsertForeignKeyBody);
		ODataCreateTool tool = BuildTool(client);
		ODataCreateBatchResponse baseline = BuildTool(ServerErrorClient()).Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "DocListInFinApp", Rows = Arr("[{\"DocListGroupId\":\"11111111-1111-1111-1111-111111111111\"}]")
		});

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "DocListInFinApp", Rows = Arr("[{\"DocListGroupId\":\"11111111-1111-1111-1111-111111111111\"}]")
		});

		// Assert
		ODataRowResult row = response.Results.Single();
		row.Error.Should().StartWith("An error has occurred. From the error payload (validated identifiers only): ",
			because: "the hint is appended to today's message rather than replacing it");
		row.Error.Should().Contain("foreign key constraint 'FK6R22cV5NWM2CfAp2GAV4B2R2GfY' on table 'DocListInFinApp'",
			because: "the constraint and the table are what the caller needs to find the lookup at fault");
		row.RecordCreated.Should().BeNull(
			because: "an FK violation can come from a post-insert handler writing another row, so not-inserted is still not known");
		row.RetryGuidance.Should().Be(baseline.Results.Single().RetryGuidance,
			because: "the hint adds the cause only; the side-effect advice is the same as for any server-reported failure");
		response.Unverified.Should().Be(1, because: "the row stays in the unknown bucket");
	}

	private static IApplicationClient ServerErrorClient() {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"error\":{\"code\":\"\",\"message\":\"An error has occurred.\"}}");
		return client;
	}

	[Test]
	[Description("A row rejected locally for its shape reports record-created false, because no request ever left clio - the caller can fix and re-send safely.")]
	[Category("Unit")]
	public void Create_Should_Report_RecordCreated_False_When_Row_Rejected_Locally() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		ODataCreateTool tool = BuildTool(client);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{}]")
		});

		// Assert
		response.Results[0].RecordCreated.Should().BeFalse(
			because: "the row never reached the server, so not-inserted is verified");
		response.Unverified.Should().Be(0, because: "a locally rejected row is not an unknown outcome");
		client.DidNotReceive().ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A non-JSON response body (an IIS/proxy error page instead of Creatio's OData pipeline) leaves record-created unknown rather than reporting a successful create — the request never reached Creatio intact, so the row's side effect cannot be assumed.")]
	public void Create_Should_Report_RecordCreated_Unknown_On_Non_Json_Response() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("<html><head><title>404 - File or directory not found.</title></head></html>");
		ODataCreateTool tool = BuildTool(client);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Acme\"}]")
		});

		// Assert
		response.Results[0].Success.Should().BeFalse(because: "an HTML error page proves the request never reached Creatio's OData pipeline");
		response.Results[0].RecordCreated.Should().BeNull(
			because: "the request did not reach Creatio intact, so whether a post-insert handler already wrote the row is unknown");
		response.Results[0].RetryGuidance.Should().NotBeNullOrWhiteSpace(
			because: "an unknown side effect must tell the caller to verify instead of retrying");
		response.Results[0].Error.Should().Contain("was not JSON",
			because: "the diagnostic must point at the transport layer, not the request's OData/ESQ shape");
		response.Results[0].Error.Should().Contain("HTTP 404 error page",
			because: "the write transport neither throws nor exposes a status, so naming the status the page states "
				+ "is the only way the caller learns which hop answered");
		response.Unverified.Should().Be(1, because: "the batch must surface how many rows are unverified");
	}

	[Test]
	[Category("Unit")]
	[Description("A transport failure leaves record-created unknown, because the request may have been applied before the error surfaced on the client side.")]
	public void Create_Should_Report_RecordCreated_Unknown_On_Transport_Failure() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => throw new HttpRequestException("connection reset"));
		ODataCreateTool tool = BuildTool(client);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Acme\"}]")
		});

		// Assert
		response.Results[0].RecordCreated.Should().BeNull(
			because: "a client-side transport error cannot prove the server did not apply the insert");
		response.Results[0].RetryGuidance.Should().NotBeNullOrWhiteSpace(
			because: "the caller must verify before re-sending");
	}

	#endregion

	/// <summary>
	/// Minimal CSDL declaring Account with a text column and a date-time column, so the value guard can be
	/// shown to key on the declared Edm type rather than on the literal's shape alone.
	/// </summary>
	private const string AccountCsdl = """
		<?xml version="1.0" encoding="utf-8" standalone="no"?>
		<edmx:Edmx Version="4.0" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">
		  <edmx:DataServices>
		    <Schema Namespace="Terrasoft.Configuration.OData" xmlns="http://docs.oasis-open.org/odata/ns/edm">
		      <EntityType Name="Account">
		        <Key><PropertyRef Name="Id" /></Key>
		        <Property Name="Id" Type="Edm.Guid" Nullable="false" />
		        <Property Name="Name" Type="Edm.String" />
		        <Property Name="DueDate" Type="Edm.DateTimeOffset" />
		      </EntityType>
		    </Schema>
		  </edmx:DataServices>
		</edmx:Edmx>
		""";

	/// <summary>
	/// Builds an odata-create tool over a stubbed client whose <c>$metadata</c> answers
	/// <paramref name="metadataBody"/> and whose POST always succeeds.
	/// </summary>
	private static (ODataCreateTool tool, IApplicationClient client) CreateFixture(string metadataBody) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(metadataBody);
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"11111111-1111-1111-1111-111111111111\"}");
		return (new ODataCreateTool(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier()), client);
	}

	[Test]
	[Category("Unit")]
	[Description("A row whose date-time value has no UTC designator or offset fails locally before any POST, and is reported as definitely not created (GitHub issue #1369).")]
	public void Create_Should_Reject_A_Row_With_A_Zoneless_DateTime() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"Acme\",\"DueDate\":\"2024-01-01T04:00:00.000\"}]")
		});

		// Assert
		response.Created.Should().Be(0, because: "the row never left clio, so nothing was inserted");
		response.Results[0].RecordCreated.Should().BeFalse(
			because: "a row rejected locally has a KNOWN side effect - it is safe to fix and re-send");
		response.Results[0].Error.Should().Contain("DueDate",
			because: "the caller can only fix the row when the refusal names the offending field");
		client.DidNotReceiveWithAnyArgs()
			.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A date-shaped string bound to an Edm.String column is inserted: the guard keys on the declared Edm type.")]
	public void Create_Should_Insert_A_Date_Shaped_String_On_A_Text_Column() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"2024-01-01T04:00:00\"}]")
		});

		// Assert
		response.Created.Should().Be(1,
			because: "Name is Edm.String, so a date-shaped text value is a legitimate insert");
		client.Received(1).ExecuteNonReplayablePostRequest(
			"http://creatio/odata/Account", Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("An unreadable $metadata endpoint does not fail the insert: the batch proceeds and the guard falls back to the literal's shape.")]
	public void Create_Should_Insert_When_Metadata_Is_Unavailable() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(string.Empty);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"Acme\"},{\"DueDate\":\"2024-01-01T04:00:00\"}]")
		});

		// Assert
		response.Created.Should().Be(1,
			because: "odata-create does not validate field names, so an unresolved metadata endpoint must never "
				+ "turn a valid row into a failure");
		response.Results[1].Success.Should().BeFalse(
			because: "without a declared type the shape alone decides, and fail-closed is the honest answer");
		client.Received(1).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A batch whose rows bring their own Id and carry no date-time-shaped value does not download the service CSDL at all.")]
	public void Create_Should_Not_Read_Metadata_Without_A_Date_Shaped_Value() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);

		// Act
		tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"Name\":\"Acme\"},{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000002\",\"Name\":\"Globex\"},{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000003\",\"Name\":\"Initech\"}]")
		});

		// Assert
		client.DidNotReceive().ExecuteGetRequest(
			Arg.Is<string>(url => url.Contains("$metadata", StringComparison.Ordinal)), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		client.Received(3).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A batch containing a date-time-shaped value reads $metadata exactly once, however many rows it inserts.")]
	public void Create_Should_Read_Metadata_Once_Per_Batch() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);

		// Act
		tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"2024-01-01T04:00:00\"},{\"Name\":\"Globex\"},{\"Name\":\"Initech\"}]")
		});

		// Assert
		client.Received(1).ExecuteGetRequest(
			"http://creatio/odata/$metadata", Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A $metadata read that throws does not fail the batch: the type map degrades to null and the guard falls back to the literal's shape (GitHub issue #1369).")]
	public void Create_Should_Insert_When_The_Metadata_Read_Throws() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);
		client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => throw new System.InvalidOperationException("metadata endpoint is down"));

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"Acme\"},{\"DueDate\":\"2024-01-01T04:00:00\"}]")
		});

		// Assert
		response.Created.Should().Be(1,
			because: "the type map is an optimization for the value guard, never a precondition of the write, "
				+ "so a throwing metadata endpoint must not turn a valid row into a failure");
		response.Results[1].Success.Should().BeFalse(
			because: "with no declared type the literal's shape alone decides, and fail-closed is the honest answer");
		client.Received(1).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("The optional CSDL read of odata-create uses a short single-attempt budget: it only sharpens the guard, so a stalled $metadata must not hold the batch before its first POST.")]
	public void Create_Should_Read_Metadata_On_A_Short_Single_Attempt_Budget() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);

		// Act
		tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Name\":\"2024-01-01T04:00:00\"}]")
		});

		// Assert
		// because: Received(1) is what pins the single-attempt budget - OptionalMetadataAttempts lives in
		// the retry ABOVE the transport, while the argument the transport itself gets is TransportAttempts
		client.Received(1).ExecuteGetRequest(
			"http://creatio/odata/$metadata",
			ODataFieldValidation.OptionalMetadataTimeoutMs,
			ODataFieldValidation.TransportAttempts,
			Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A request-level odata-create refusal still carries the correlation-id core-rules promises on every response.")]
	public void Create_Should_Carry_A_Correlation_Id_On_A_Request_Level_Refusal() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier());

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = string.Empty, Rows = Arr("[{\"Name\":\"A\"}]")
		});

		// Assert
		response.Error.Should().NotBeNullOrWhiteSpace(
			because: "a missing entity name is refused before any row is attempted");
		response.CorrelationId.Should().NotBeNullOrWhiteSpace(
			because: "the id is minted before the work and stamped on the single exit, so a batch refused outright is traceable too");
	}

	#region model-binding rejection (ENG-104665)

	/// <summary>
	/// ASP.NET Core (.NET 8) model-binding rejection body, as measured on a 10.2.760 stand.
	/// </summary>
	private const string NetCoreModelBindingRejection =
		"{\"error\":{\"code\":\"\",\"message\":\"The input was not valid.\",\"details\":[{\"code\":\"\",\"message\":\"The input was not valid.\"}]}}";

	/// <summary>
	/// ASP.NET Web API (.NET Framework) model-binding rejection body, with a server-authored inner message.
	/// </summary>
	private const string NetFrameworkModelBindingRejection =
		"{\"error\":{\"code\":\"\",\"message\":\"The request is invalid.\",\"innererror\":{\"message\":\"item : The property 'labNope' does not exist on type 'Terrasoft.Configuration.OData.Contact'. Make sure to only use property names that are defined by the type.\",\"type\":\"\",\"stacktrace\":\"\"}}}";

	/// <summary>
	/// Minimal CSDL declaring SysImage with a text column, a date-time column and the binary Data column,
	/// declared as Edm.Stream the way Creatio publishes it.
	/// </summary>
	private const string SysImageCsdl = """
		<?xml version="1.0" encoding="utf-8" standalone="no"?>
		<edmx:Edmx Version="4.0" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">
		  <edmx:DataServices>
		    <Schema Namespace="Terrasoft.Configuration.OData" xmlns="http://docs.oasis-open.org/odata/ns/edm">
		      <EntityType Name="SysImage">
		        <Key><PropertyRef Name="Id" /></Key>
		        <Property Name="Id" Type="Edm.Guid" Nullable="false" />
		        <Property Name="Name" Type="Edm.String" />
		        <Property Name="UploadedOn" Type="Edm.DateTimeOffset" />
		        <Property Name="Data" Type="Edm.Stream" Nullable="false" />
		      </EntityType>
		    </Schema>
		  </edmx:DataServices>
		</edmx:Edmx>
		""";

	private const string MetadataUrl = "http://creatio/odata/$metadata";

	private static void AnswerEveryPostWith(IApplicationClient client, string body) =>
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(body);

	[TestCase(NetCoreModelBindingRejection)]
	[TestCase(NetFrameworkModelBindingRejection)]
	[Category("Unit")]
	[Description("A model-binding rejection (.NET Framework 'The request is invalid.' or ASP.NET Core 'The input was not valid.') reports the row as definitely not created, with re-send guidance and a 'none' side effect, after exactly one POST.")]
	public void Create_Should_Report_RecordCreated_False_When_Creatio_Rejects_The_Body_In_Model_Binding(string body) {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);
		AnswerEveryPostWith(client, body);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Acme\",\"labNope\":\"x\"}]")
		});

		// Assert
		ODataRowResult row = response.Results.Single();
		row.Success.Should().BeFalse(because: "Creatio refused the row");
		row.RecordCreated.Should().BeFalse(
			because: "model binding runs before the controller action, so nothing was written");
		row.RetryGuidance.Should().NotBeNullOrWhiteSpace(
			because: "a rejected row tells the caller it is safe to correct and re-send");
		row.RetryGuidance.Should().Contain("Not inserted",
			because: "the guidance must state the known side effect, not the unknown-state advice");
		row.Error.Should().Contain("wrote nothing",
			because: "the local error text states that nothing was written");
		row.Error.Should().NotContain("labNope",
			because: "server-authored inner text is never copied into the MCP transcript");
		row.Diagnostic.WriteAttempted.Should().BeTrue(because: "the POST left clio and was answered");
		row.Diagnostic.TransportOutcome.Should().Be("response-received",
			because: "a response body arrived for the request");
		row.Diagnostic.SideEffect.Should().Be("none",
			because: "the rejection is proof that the write was not applied");
		response.Unverified.Should().Be(0, because: "a row known not to be inserted is not in the unknown bucket");
		client.Received(1).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Regression: a server error that is not a model-binding rejection ('An error has occured.' with an inner message) keeps record-created unknown, because a post-insert handler can throw after the write. The row brings its own Id, so clio reads nothing back: that Id may have existed before the call.")]
	public void Create_Should_Keep_RecordCreated_Unknown_When_Server_Error_Is_Not_A_Model_Binding_Rejection() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(AccountCsdl);
		AnswerEveryPostWith(client,
			"{\"error\":{\"code\":\"\",\"message\":\"An error has occured.\",\"innererror\":{\"message\":\"Type field must be filled in\"}}}");

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"Name\":\"Acme\"}]")
		});

		// Assert
		ODataRowResult row = response.Results.Single();
		row.Success.Should().BeFalse(because: "the server reported the call as failed");
		row.RecordCreated.Should().BeNull(
			because: "only the model-binding messages prove no write; any other server error may follow a write");
		row.Diagnostic.SideEffect.Should().Be("unknown",
			because: "an unknown side effect must not be reported as 'none'");
		response.Unverified.Should().Be(1, because: "the row stays in the unknown bucket");
		client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(null, 0, 0, 0);
	}

	[Test]
	[Category("Unit")]
	[Description("After a model-binding rejection, a row column that $metadata declares Edm.Stream is named in the error, which points to upload-file.")]
	public void Create_Should_Name_The_Binary_Column_When_A_Rejected_Row_Sets_An_Edm_Stream_Column() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(SysImageCsdl);
		AnswerEveryPostWith(client, NetCoreModelBindingRejection);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "SysImage", Rows = Arr("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"Name\":\"logo.png\",\"Data\":\"iVBORw0KGgo=\"}]")
		});

		// Assert
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeFalse(because: "Creatio rejected the row in model binding");
		row.Error.Should().Contain("'Data'", because: "the error names the binary column the caller must remove");
		row.Error.Should().NotContain("'Name'", because: "only the binary column is named");
		row.Error.Should().Contain("upload-file", because: "the error points to the supported write path for a file");
		row.Diagnostic.SideEffect.Should().Be("none", because: "the server rejection proves nothing was written");
		client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Two rows that bring their own Id and are rejected by Creatio in model binding read the service-root $metadata at most once for the whole batch, after the first rejection.")]
	public void Create_Should_Read_Metadata_Once_When_Several_Rows_Are_Rejected() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(SysImageCsdl);
		AnswerEveryPostWith(client, NetFrameworkModelBindingRejection);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "SysImage",
			Rows = Arr("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"Name\":\"a\",\"labNope\":\"x\"},{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000002\",\"Name\":\"b\",\"labNope\":\"y\"}]")
		});

		// Assert
		response.Results.Should().OnlyContain(row => row.RecordCreated == false,
			because: "both rows were rejected in model binding");
		response.Results.Should().OnlyContain(row => row.Error.Contains("Typical causes"),
			because: "no row sets a binary column, so the generic explanation stays");
		client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		client.Received(2).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("Once a model-binding rejection loaded the type map, a later row that sets an Edm.Stream column is refused locally without a POST, and $metadata is not read again.")]
	public void Create_Should_Refuse_A_Later_Binary_Row_Locally_When_A_Rejection_Loaded_The_Type_Map() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(SysImageCsdl);
		AnswerEveryPostWith(client, NetCoreModelBindingRejection);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "SysImage",
			Rows = Arr("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"Name\":\"a\",\"Data\":\"AAA=\"},{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000002\",\"Name\":\"b\",\"Data\":\"BBB=\"}]")
		});

		// Assert
		response.Results.Should().OnlyContain(row => row.RecordCreated == false && row.Error.Contains("'Data'"),
			because: "both rows set the binary column and neither is inserted");
		response.Results[0].Diagnostic.SideEffect.Should().Be("none",
			because: "the first row was rejected by Creatio after the POST");
		response.Results[1].Diagnostic.SideEffect.Should().Be("not-attempted",
			because: "the second row was refused locally with the type map the first rejection loaded");
		client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		client.Received(1).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A batch where every row brings its own Id, inserts and carries no date-time literal never reads $metadata.")]
	public void Create_Should_Not_Read_Metadata_When_All_Rows_Insert_Without_Date_Literals() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(SysImageCsdl);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "SysImage", Rows = Arr("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"Name\":\"a\"},{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000002\",\"Name\":\"b\"}]")
		});

		// Assert
		response.Created.Should().Be(2, because: "both rows were accepted by the server");
		client.DidNotReceive().ExecuteGetRequest(
			Arg.Is<string>(url => url.Contains("$metadata", StringComparison.Ordinal)), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("When a zone-less date-time row forced the type map load, a later row that sets an Edm.Stream column is refused locally before any POST, reported as not created and not attempted.")]
	public void Create_Should_Refuse_A_Binary_Column_Locally_When_The_Type_Map_Is_Already_Loaded() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(SysImageCsdl);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "SysImage",
			Rows = Arr("[{\"Name\":\"2024-01-01T04:00:00\"},{\"Name\":\"logo.png\",\"Data\":\"iVBORw0KGgo=\"}]")
		});

		// Assert
		response.Results[0].RecordCreated.Should().BeTrue(
			because: "a date-shaped value on an Edm.String column is a legitimate insert");
		ODataRowResult binaryRow = response.Results[1];
		binaryRow.Success.Should().BeFalse(because: "a binary column cannot be written through OData");
		binaryRow.RecordCreated.Should().BeFalse(because: "the row was refused before any request");
		binaryRow.Error.Should().Contain("'Data'", because: "the refusal names the binary column");
		binaryRow.Error.Should().Contain("upload-file", because: "the refusal points to the supported write path");
		binaryRow.Diagnostic.WriteAttempted.Should().BeFalse(because: "no POST was sent for this row");
		binaryRow.Diagnostic.SideEffect.Should().Be("not-attempted", because: "the row never left clio");
		client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		client.Received(1).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		client.DidNotReceive().ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Is<string>(json => json.Contains("\"Data\"")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A row that sets an Edm.Stream column to null is not refused locally, even when the type map is already loaded: only a value is measured as a rejection.")]
	public void Create_Should_Send_A_Row_With_A_Null_Binary_Value_When_The_Type_Map_Is_Already_Loaded() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(SysImageCsdl);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "SysImage",
			Rows = Arr("[{\"Name\":\"2024-01-01T04:00:00\"},{\"Name\":\"logo.png\",\"Data\":null}]")
		});

		// Assert
		response.Results[1].Diagnostic.WriteAttempted.Should().BeTrue(
			because: "a null binary value is left to the server instead of a local refusal");
		client.Received(2).ExecuteNonReplayablePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("When $metadata is unavailable, a model-binding rejection keeps the generic explanation and still reports the row as not created.")]
	public void Create_Should_Keep_The_Generic_Rejection_Text_When_Metadata_Is_Unavailable() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = CreateFixture(string.Empty);
		AnswerEveryPostWith(client, NetCoreModelBindingRejection);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "SysImage", Rows = Arr("[{\"Name\":\"a\",\"Data\":\"AAA=\"}]")
		});

		// Assert
		ODataRowResult row = response.Results.Single();
		row.RecordCreated.Should().BeFalse(
			because: "the rejection itself proves no write, whatever the metadata read returns");
		row.Error.Should().Contain("Typical causes",
			because: "without a type map the generic explanation is the honest answer");
		row.Error.Should().NotContain("'Data'",
			because: "a column cannot be named binary without its declared type");
		row.Error.Should().Contain("upload-file",
			because: "the generic text still points to the supported write path for a binary column");
		row.Diagnostic.SideEffect.Should().Be("none", because: "the server rejection proves nothing was written");
		client.Received(1).ExecuteGetRequest(MetadataUrl, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	#endregion

	private const string FirstCreatedId = "11111111-1111-1111-1111-111111111111";
	private const string SecondCreatedId = "22222222-2222-2222-2222-222222222222";
	private const string ThirdRowId = "33333333-3333-3333-3333-333333333333";

	/// <summary>A tool whose two POSTs create two records and whose read-back GET answers <paramref name="readBack"/>.</summary>
	private static (ODataCreateTool tool, IApplicationClient client) ReadBackFixture(Func<string, string> readBack) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"" + FirstCreatedId + "\"}", "{\"Id\":\"" + SecondCreatedId + "\"}");
		client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => readBack(call.ArgAt<string>(0)));
		return (new ODataCreateTool(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier()), client);
	}

	[Test]
	[Category("Unit")]
	[Description("Created rows are read back by Id; a row an entity rule changed carries diverged, the summary counts it and warns, and the row stays created (clio#1995).")]
	public void Create_Should_Report_Rows_Stored_With_Another_Value() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = ReadBackFixture(_ =>
			"{\"value\":[{\"Id\":\"" + FirstCreatedId + "\",\"RefColumnPath\":\"Contact\"},"
			+ "{\"Id\":\"" + SecondCreatedId + "\",\"RefColumnPath\":\"Product\"}]}");

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "ForecastColumn",
			Rows = Arr("[{\"RefColumnPath\":\"Product\"},{\"RefColumnPath\":\"Product\"}]")
		});

		// Assert
		response.Created.Should().Be(2, because: "both rows were created; a replaced value does not undo the insert");
		response.Diverged.Should().Be(1, because: "one created row was stored differently");
		response.Unchecked.Should().Be(0, because: "both rows were read back and compared");
		response.Results[0].Diverged.Should().ContainSingle(because: "the first row's RefColumnPath was replaced")
			.Which.Stored.GetString().Should().Be("Contact", because: "the caller sees what was stored");
		response.Results[1].Verified.Should().BeTrue(because: "the second row was read back");
		response.Results[1].Diverged.Should().BeNull(because: "the second row was stored as sent");
		response.Warnings.Should().ContainSingle(warning => warning.Contains("1 created row", StringComparison.Ordinal),
			because: "the batch calls the divergence out");
		client.Received(1).ExecuteGetRequest(
			Arg.Is<string>(url => url.StartsWith("http://creatio/odata/ForecastColumn?$filter=", StringComparison.Ordinal)),
			Arg.Any<int>(), 1, Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A failed read-back leaves the created rows created and marks them unverified with a note.")]
	public void Create_Should_Keep_Rows_Created_When_The_Read_Back_Fails() {
		// Arrange
		(ODataCreateTool tool, _) = ReadBackFixture(_ => string.Empty);

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"a\"},{\"Name\":\"b\"}]")
		});

		// Assert
		response.Created.Should().Be(2, because: "the inserts happened whatever the read-back answered");
		response.Failed.Should().Be(0, because: "a read-back failure is not a row failure");
		response.Results.Should().OnlyContain(row => row.Verified == false && row.VerificationNote != null,
			because: "each row says it was not verified and why");
		response.Diverged.Should().Be(0, because: "no divergence was found");
		response.Unchecked.Should().Be(2, because: "the summary must not let diverged 0 read as a checked batch (ENG-107611)");
		response.Warnings.Should().ContainSingle(warning => warning.Contains("2 created row(s) were not checked", StringComparison.Ordinal),
			because: "the batch calls the unchecked rows out");
	}

	[Test]
	[Category("Unit")]
	[Description("A row that failed to create is never read back, so it is not counted as unchecked: the summary counts only the created row whose read-back failed (ENG-107611).")]
	public void Create_Should_Not_Count_A_Failed_Row_As_Unchecked() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = ReadBackFixture(_ => string.Empty);
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"error\":{\"code\":\"\",\"message\":\"bad row\"}}", "{\"Id\":\"" + SecondCreatedId + "\"}");

		// Act
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Name\":\"Bad\"},{\"Name\":\"Good\"}]")
		});

		// Assert
		response.Created.Should().Be(1, because: "only the second row was created");
		response.Failed.Should().Be(1, because: "the first row failed to create");
		response.Results[0].Verified.Should().BeNull(because: "a row that was not created has nothing to read back");
		response.Results[1].Verified.Should().BeFalse(because: "the created row's read-back failed");
		response.Unchecked.Should().Be(1, because: "only the created row that was not read back is unchecked");
		response.Warnings.Should().ContainSingle(warning => warning.Contains("1 created row(s) were not checked", StringComparison.Ordinal),
			because: "the warning counts only created rows");
	}

	[Test]
	[Category("Unit")]
	[Description("verify=false sends no read-back and adds no verification members.")]
	public void Create_Should_Not_Read_Back_When_Verify_Is_False() {
		// Arrange
		(ODataCreateTool tool, IApplicationClient client) = ReadBackFixture(_ => throw new InvalidOperationException("no read-back expected"));

		// Act
		// The row brings its Id: a row without one makes the batch read $metadata for the key type, a GET that is not a read-back.
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev", Entity = "Account", Rows = Arr("[{\"Id\":\"" + FirstCreatedId + "\",\"Name\":\"a\"}]"),
			Verify = false
		});

		// Assert
		response.Created.Should().Be(1, because: "the row was created");
		response.Diverged.Should().BeNull(because: "no read-back ran");
		response.Unchecked.Should().BeNull(because: "no read-back ran, so no row is counted as unchecked");
		response.Results[0].Verified.Should().BeNull(because: "no read-back ran");
		client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(null, 0, 0, 0);
	}

	[Test]
	[Category("Unit")]
	[Description("Only created rows are read back: a row refused by Creatio and a row rejected locally get no verification members and are not in the read-back filter or the diverged count (AC-6).")]
	public void Create_Should_Read_Back_Only_The_Rows_That_Were_Created() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>())
			.Returns((client, urlBuilder));
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		client.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Id\":\"" + FirstCreatedId + "\"}",
				"{\"error\":{\"code\":\"\",\"message\":\"Refused by an event handler\"}}");
		List<string> reads = [];
		client.ExecuteGetRequest(Arg.Do<string>(reads.Add), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => call.ArgAt<string>(0).Contains("$metadata", StringComparison.Ordinal)
				? AccountCsdl
				: "{\"value\":[{\"Id\":\"" + FirstCreatedId + "\",\"Name\":\"Created\"}]}");
		ODataCreateTool tool = new(resolver, new OperationCorrelationIdProvider(), StubFileContract(), new ODataWriteVerifier());

		// Act - created, refused by the server, rejected locally (zone-less date-time). The rows bring their Ids, as the
		// site echoes them: a row without one would be sent with clio's own Id, which this stub does not keep.
		ODataCreateBatchResponse response = tool.Create(new ODataCreateArgs {
			EnvironmentName = "dev",
			Entity = "Account",
			Rows = Arr("[{\"Id\":\"" + FirstCreatedId + "\",\"Name\":\"Created\"},{\"Id\":\"" + SecondCreatedId
				+ "\",\"Name\":\"Refused\"},{\"Id\":\"" + ThirdRowId + "\",\"DueDate\":\"2024-01-01T04:00:00\"}]")
		});

		// Assert
		response.Warnings.Should().BeNull(because: "clio sent no Id of its own, and the created row matched");
		response.Results[2].RecordCreated.Should().BeFalse(because: "the zone-less date-time is refused before any POST");
		client.Received(2).ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>());
		response.Created.Should().Be(1, because: "only the first row was inserted");
		List<string> readBacks = reads.Where(url => url.Contains("$filter=", StringComparison.Ordinal)).ToList();
		readBacks.Should().ContainSingle(because: "the one created row is read back once")
			.Which.Should().Contain(FirstCreatedId, because: "the created row's Id is in the filter");
		response.Results[0].Verified.Should().BeTrue(because: "the created row was read back");
		response.Results.Skip(1).Should().OnlyContain(
			row => !row.Success && row.Verified == null && row.Diverged == null && row.VerificationNote == null,
			because: "a row that was not created has nothing to verify");
		response.Diverged.Should().Be(0, because: "only created rows can diverge");
	}

}
