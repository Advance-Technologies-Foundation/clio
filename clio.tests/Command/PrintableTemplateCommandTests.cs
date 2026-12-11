using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Common;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>Shared values of the printable template command tests.</summary>
internal static class PrintableTestData {
	internal const string PrintableId = "0a1b2c3d-0000-4000-8000-000000000001";
	internal const string RecordId = "410006e1-ca4e-4502-a9ec-e54d922d2c00";
	internal const string ReportKey = "ReportCacheKey_7c4e8a2b-1111-4222-8333-944455556666";

	internal static readonly byte[] Docx = [(byte)'P', (byte)'K', 3, 4, 20, 0, 6, 0, 8, 0, 0, 0, 33, 0];
	internal static readonly byte[] Pdf = [(byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-', (byte)'1', (byte)'.', (byte)'7'];

	internal static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

	internal static HttpResponseMessage Response(HttpStatusCode status, string body = "") =>
		new(status) { Content = new StringContent(body) };
}

[Property("Module", "Command")]
public sealed class UploadPrintableTemplateCommandTests : BaseCommandTests<UploadPrintableTemplateOptions> {
	private IApplicationClientFactory _clientFactory;
	private IOwnedApplicationClient _client;
	private ISysSettingsManager _settings;
	private UploadPrintableTemplateCommand _command;
	private string _file;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		_clientFactory = Substitute.For<IApplicationClientFactory>();
		_client = Substitute.For<IOwnedApplicationClient>();
		_settings = Substitute.For<ISysSettingsManager>();
		_clientFactory.CreateFormsEnvironmentClient(Arg.Any<EnvironmentSettings>()).Returns(_client);
		services.AddSingleton(_clientFactory);
		services.AddSingleton(_settings);
	}

	[SetUp]
	public override void Setup() {
		EnvironmentSettings.Login = "Supervisor";
		EnvironmentSettings.Password = "secret";
		base.Setup();
		_command = Container.GetRequiredService<UploadPrintableTemplateCommand>();
		_file = Path.Combine(Path.GetTempPath(), "printable-upload", "Contact card.docx");
		FileSystem.Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
		FileSystem.File.WriteAllBytes(_file, PrintableTestData.Docx);
		_settings.GetAllUsersDefaultByCode("FileImportMaxFileSize").Returns("0");
		_client.LoginAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(_ => Task.FromResult(PrintableTestData.Response(HttpStatusCode.OK, "{\"Code\":0}")));
		ArrangeUploadResponse(HttpStatusCode.Created);
	}

	[TearDown]
	public override void TearDown() {
		_clientFactory.ClearReceivedCalls();
		_client.ClearReceivedCalls();
		_settings.ClearReceivedCalls();
		_client.Dispose();
		base.TearDown();
	}

	private void ArrangeUploadResponse(HttpStatusCode status, string body = "") =>
		_client.UploadImageAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(_ => Task.FromResult(PrintableTestData.Response(status, body)));

	private PrintableFileReceipt Upload(string fileName = null) =>
		_command.Upload(new UploadPrintableTemplateOptions {
			PrintableId = PrintableTestData.PrintableId, FileName = fileName ?? _file
		});

	private void AssertNoRequest() {
		_clientFactory.DidNotReceiveWithAnyArgs().CreateFormsEnvironmentClient(default);
		_client.DidNotReceiveWithAnyArgs().UploadImageAsync(default, default, default, default, default, default);
	}

	[Test]
	[Description("The upload logs in with forms authentication and sends the whole file once with the designer's query shape.")]
	public void Upload_Should_Send_The_File_Once_With_The_Designer_Query() {
		// Arrange
		string expectedPrefix = "http://localhost/0/rest/WordReportingDesignService/UploadReportTemplate"
			+ $"?reportId={PrintableTestData.PrintableId}&fileId=";

		// Act
		PrintableFileReceipt receipt = Upload();

		// Assert
		_clientFactory.Received(1).CreateFormsEnvironmentClient(Arg.Any<EnvironmentSettings>());
		_client.Received(1).LoginAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
		_client.Received(1).UploadImageAsync(
			Arg.Is<string>(url => url.StartsWith(expectedPrefix)
				&& url.Contains("&entitySchemaName=SysReportTemplate&columnName=File&parentColumnName=Id")
				&& !url.Contains($"&parentColumnValue={PrintableTestData.PrintableId}")
				&& url.Contains("&fileName=Contact%20card.docx")
				&& url.EndsWith($"&totalFileLength={PrintableTestData.Docx.Length}")),
			Arg.Is<byte[]>(bytes => bytes.SequenceEqual(PrintableTestData.Docx)),
			"Contact card.docx",
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
		receipt.Should().Be(new PrintableFileReceipt(_file, PrintableTestData.Docx.Length, "docx",
			PrintableTestData.Sha256(PrintableTestData.Docx)), because: "the receipt names the file, its size, format and hash");
	}

	[TestCase("", "secret")]
	[TestCase("Supervisor", "")]
	[TestCase(null, null)]
	[Description("An environment without forms authentication is refused before any request.")]
	public void Upload_Should_Refuse_An_Environment_Without_Forms_Authentication(string login, string password) {
		// Arrange
		EnvironmentSettings.Login = login;
		EnvironmentSettings.Password = password;

		// Act
		Action act = () => Upload();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the upload service needs a forms session")
			.WithMessage("*forms authentication*");
		AssertNoRequest();
	}

	[TestCase("1", 1024 * 1024 + 1, true)]
	[TestCase("1", 1024 * 1024, false)]
	[TestCase("0", 5 * 1024 * 1024, false)]
	[TestCase("", 5 * 1024 * 1024, false)]
	[TestCase("20", 10 * 1024 * 1024 + 1, true)]
	[TestCase("0", 10 * 1024 * 1024 + 1, true)]
	[Description("The size limit is the smaller of 10 MB and FileImportMaxFileSize in MB, where 0 means no limit, checked before any request.")]
	public void Upload_Should_Apply_The_Smaller_Size_Limit(string settingMegabytes, int size, bool refused) {
		// Arrange
		byte[] bytes = new byte[size];
		bytes[0] = (byte)'P';
		bytes[1] = (byte)'K';
		FileSystem.File.WriteAllBytes(_file, bytes);
		_settings.GetAllUsersDefaultByCode("FileImportMaxFileSize").Returns(settingMegabytes);

		// Act
		Action act = () => Upload();

		// Assert
		if (refused) {
			act.Should().Throw<InvalidOperationException>(because: "a file above the limit is never sent")
				.WithMessage("*upload limit*");
			AssertNoRequest();
		}
		else {
			act.Should().NotThrow(because: "a file within the limit is uploaded");
		}
	}

	[TestCase("missing.docx", "*does not exist*")]
	[TestCase("Contact card.txt", "*not a .docx file*")]
	[TestCase("html.docx", "*ZIP signature*")]
	[Description("A missing file, a non-.docx extension or a file without the ZIP signature is refused before any request.")]
	public void Upload_Should_Refuse_A_File_That_Is_Not_A_Docx(string name, string message) {
		// Arrange
		string path = Path.Combine(Path.GetDirectoryName(_file)!, name);
		if (name != "missing.docx") {
			FileSystem.File.WriteAllText(path, "<html>login</html>");
		}

		// Act
		Action act = () => Upload(path);

		// Assert
		act.Should().Throw<Exception>(because: "only an existing .docx is uploaded").WithMessage(message);
		AssertNoRequest();
	}

	[TestCase(HttpStatusCode.InternalServerError, "{\"errorInfo\":{\"errorCode\":\"406\"}}", "*did not accept the file as a valid .docx template*run the upload again*")]
	[TestCase(HttpStatusCode.InternalServerError, "{\"errorInfo\":{\"errorCode\":404}}", "*does not exist or is not an MS Word printable*")]
	[TestCase(HttpStatusCode.InternalServerError, "{\"errorInfo\":{\"errorCode\":\"405\"}}", "*could not save the template*error code 405*no right to change printables*")]
	[TestCase(HttpStatusCode.LengthRequired, "{\"errorInfo\":{\"errorCode\":\"411\",\"message\":\"5\"}}", "*too large*the 5 MB limit*")]
	[TestCase(HttpStatusCode.InternalServerError, "<html>error</html>", "*HTTP 500*")]
	[TestCase(HttpStatusCode.OK, "{\"success\":false}", "*HTTP 200*")]
	[Description("The upload response is classified by errorInfo.errorCode and HTTP 411, as ADR D8 lists.")]
	public void Upload_Should_Classify_A_Refusal(HttpStatusCode status, string body, string message) {
		// Arrange
		ArrangeUploadResponse(status, body);

		// Act
		Action act = () => Upload();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a refused upload is an error with the clio message")
			.WithMessage(message);
	}

	[TestCase(HttpStatusCode.Created, "")]
	[TestCase(HttpStatusCode.OK, "{\"success\":true}")]
	[Description("HTTP 201, or HTTP 200 with success, completes the upload.")]
	public void Upload_Should_Accept_A_Confirmed_Upload(HttpStatusCode status, string body) {
		// Arrange
		ArrangeUploadResponse(status, body);

		// Act
		PrintableFileReceipt receipt = Upload();

		// Assert
		receipt.ByteCount.Should().Be(PrintableTestData.Docx.Length, because: "the confirmed upload returns its receipt");
	}

	[Test]
	[Description("A login that throws is reported as a failed login with nothing sent, not as an upload whose outcome is unknown.")]
	public void Upload_Should_Report_A_Failed_Login_As_Nothing_Sent() {
		// Arrange
		_client.LoginAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns<Task<HttpResponseMessage>>(_ => throw new HttpRequestException("connection refused"));

		// Act
		Action act = () => Upload();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the login failed before any upload request")
			.Where(exception => exception.Message.Contains("nothing was sent")
				&& !exception.Message.Contains("download it to check"),
				because: "the caller must not be sent to verify an upload that never happened");
		_client.DidNotReceiveWithAnyArgs().UploadImageAsync(default, default, default, default, default, default);
	}

	[Test]
	[Description("A login answered with an error status is reported as a failed login with nothing sent.")]
	public void Upload_Should_Report_A_Rejected_Login_As_Nothing_Sent() {
		// Arrange
		_client.LoginAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(_ => Task.FromResult(PrintableTestData.Response(HttpStatusCode.Unauthorized, "")));

		// Act
		Action act = () => Upload();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the environment refused the credentials")
			.WithMessage("Authentication failed before the upload; nothing was sent*");
		_client.DidNotReceiveWithAnyArgs().UploadImageAsync(default, default, default, default, default, default);
	}

	[Test]
	[Description("A transport failure during the upload itself is still reported as unconfirmed, because the file may have been stored.")]
	public void Upload_Should_Report_A_Transport_Failure_During_The_Upload_As_Unconfirmed() {
		// Arrange
		_client.UploadImageAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<string>(), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns<Task<HttpResponseMessage>>(_ => throw new HttpRequestException("reset"));

		// Act
		Action act = () => Upload();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the request was sent and its outcome is unknown")
			.WithMessage("The template upload was not confirmed*download it to check*");
	}

	[Test]
	[Description("A setting that cannot be read leaves the 10 MB limit; the environment still enforces its own.")]
	public void Upload_Should_Keep_The_Default_Limit_When_The_Setting_Is_Unreadable() {
		// Arrange
		_settings.GetAllUsersDefaultByCode("FileImportMaxFileSize").Throws(new InvalidOperationException("denied"));

		// Act
		Action act = () => Upload();

		// Assert
		act.Should().NotThrow(because: "an unreadable setting does not block a small upload");
	}
}

[Property("Module", "Command")]
public sealed class DownloadPrintableTemplateCommandTests : BaseCommandTests<DownloadPrintableTemplateOptions> {
	private IApplicationClient _client;
	private DownloadPrintableTemplateCommand _command;
	private string _directory;
	private string _destination;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		_client = Substitute.For<IApplicationClient, ICreatioApplicationClient>();
		services.AddSingleton(_client);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<DownloadPrintableTemplateCommand>();
		_directory = Path.Combine(Path.GetTempPath(), "printable-download");
		_destination = Path.Combine(_directory, "template.docx");
		FileSystem.Directory.CreateDirectory(_directory);
		ArrangeBody(PrintableTestData.Docx);
	}

	[TearDown]
	public override void TearDown() {
		_client.ClearReceivedCalls();
		base.TearDown();
	}

	private ICreatioApplicationClient Bounded => (ICreatioApplicationClient)_client;

	private void ArrangeBody(byte[] body) =>
		Bounded.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(body));

	private PrintableFileReceipt Download(string fileName = null) =>
		_command.Download(new DownloadPrintableTemplateOptions {
			PrintableId = PrintableTestData.PrintableId, FileName = fileName ?? _destination
		});

	[Test]
	[Description("The template is read with one bounded GET and written to the new destination file.")]
	public void Download_Should_Write_The_Template() {
		// Act
		PrintableFileReceipt receipt = Download();

		// Assert
		FileSystem.File.ReadAllBytes(_destination).Should().Equal(PrintableTestData.Docx,
			because: "the bytes are written unchanged");
		Bounded.Received(1).ExecuteGetRequestBoundedAsync(
			$"http://localhost/0/rest/WordReportingDesignService/DownloadReportTemplate/{PrintableTestData.PrintableId}",
			PrintableDocumentFormat.MaxDocumentBytes, Arg.Any<int>(), Arg.Any<CancellationToken>());
		receipt.Should().Be(new PrintableFileReceipt(_destination, PrintableTestData.Docx.Length, "docx",
			PrintableTestData.Sha256(PrintableTestData.Docx)), because: "the receipt carries path, size, format and hash");
		FileSystem.Directory.GetFiles(_directory).Should().Equal([_destination],
			because: "no temporary file is left behind");
	}

	[TestCase("existing")]
	[TestCase("missing-directory")]
	[TestCase("directory-only")]
	[Description("An existing destination, a missing directory or a path without a filename is refused before any request.")]
	public void Download_Should_Refuse_A_Bad_Destination(string kind) {
		// Arrange
		string destination = kind switch {
			"existing" => _destination,
			"missing-directory" => Path.Combine(_directory, "missing", "template.docx"),
			_ => _directory + Path.DirectorySeparatorChar
		};
		if (kind == "existing") {
			FileSystem.File.WriteAllText(_destination, "keep me");
		}

		// Act
		Action act = () => Download(destination);

		// Assert
		act.Should().Throw<Exception>(because: "a download never overwrites and needs an existing directory");
		Bounded.DidNotReceiveWithAnyArgs().ExecuteGetRequestBoundedAsync(default, default, default, default);
		if (kind == "existing") {
			FileSystem.File.ReadAllText(_destination).Should().Be("keep me", because: "the existing file is untouched");
		}
	}

	[Test]
	[Description("An answer without the PK signature is refused with a bounded prefix quoted and leaves no file.")]
	public void Download_Should_Refuse_A_Non_Docx_Answer() {
		// Arrange
		string html = "<!DOCTYPE html><html><head><title>Login</title></head><body>" + new string('x', 500) + "</body></html>";
		ArrangeBody(Encoding.UTF8.GetBytes(html));

		// Act
		Action act = () => Download();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a login page is not a template")
			.Where(exception => exception.Message.Contains("\"<!DOCTYPE html><html><head><title>Login</title></head><body>xx")
				&& exception.Message.Contains("...\"") && exception.Message.Length < 400,
				"the message quotes a bounded prefix of the answer");
		FileSystem.Directory.GetFiles(_directory).Should().BeEmpty(because: "a refused answer leaves no file");
	}

	[Test]
	[Description("An empty template is an error that names the printable.")]
	public void Download_Should_Refuse_An_Empty_Template() {
		// Arrange
		ArrangeBody([]);

		// Act
		Action act = () => Download();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a printable without a template has nothing to save")
			.WithMessage($"*{PrintableTestData.PrintableId}*empty template*");
		FileSystem.Directory.GetFiles(_directory).Should().BeEmpty(because: "nothing was written");
	}

	[Test]
	[Description("The serialized output holds the path, size, format and SHA-256, never the content.")]
	public void Download_Output_Should_Not_Carry_Content() {
		// Act
		PrintableFileReceipt receipt = Download();
		using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(receipt));

		// Assert
		json.RootElement.EnumerateObject().Select(property => property.Name).Should()
			.BeEquivalentTo(["file-name", "byte-count", "format", "sha256"], because: "the output describes the file, never its bytes");
	}

	[Test]
	[Description("A response larger than the ceiling is refused without writing a file.")]
	public void Download_Should_Refuse_An_Oversized_Response() {
		// Arrange
		Bounded.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromException<byte[]>(new ResponseTooLargeException(PrintableDocumentFormat.MaxDocumentBytes + 1,
				PrintableDocumentFormat.MaxDocumentBytes)));

		// Act
		Action act = () => Download();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the bounded read stops at the ceiling")
			.WithMessage("*larger than*");
		FileSystem.Directory.GetFiles(_directory).Should().BeEmpty(because: "nothing was written");
	}
}

[Property("Module", "Command")]
public sealed class GeneratePrintableCommandTests : BaseCommandTests<GeneratePrintableOptions> {
	private const string SelectUrl = "http://localhost/0/DataService/json/SyncReply/SelectQuery";
	private const string CreateReportUrl = "http://localhost/0/rest/ReportService/CreateReport";

	private IApplicationClient _client;
	private GeneratePrintableCommand _command;
	private string _directory;
	private string _destination;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		_client = Substitute.For<IApplicationClient, ICreatioApplicationClient>();
		services.AddSingleton(_client);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<GeneratePrintableCommand>();
		_directory = Path.Combine(Path.GetTempPath(), "printable-generate");
		_destination = Path.Combine(_directory, "output");
		FileSystem.Directory.CreateDirectory(_directory);
		ArrangePrintable(convertInPdf: false);
		ArrangeCreateReport($"{{\"CreateReportResult\":\"{PrintableTestData.ReportKey}\"}}");
		ArrangeBody(PrintableTestData.Docx);
	}

	[TearDown]
	public override void TearDown() {
		_client.ClearReceivedCalls();
		base.TearDown();
	}

	private ICreatioApplicationClient Bounded => (ICreatioApplicationClient)_client;

	private void ArrangePrintable(bool convertInPdf, string typeId = ListPrintablesCommand.MsWordPrintableTypeId,
		bool exists = true) {
		object rows = exists
			? new object[] { new { Id = PrintableTestData.PrintableId, ConvertInPDF = convertInPdf, TypeId = typeId } }
			: [];
		_client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { success = true, rows }));
	}

	private void ArrangePrintableEntity(string entity, string moduleEntity = null) {
		object rows = new object[] {
			new {
				Id = PrintableTestData.PrintableId, ConvertInPDF = false, TypeId = ListPrintablesCommand.MsWordPrintableTypeId,
				EntitySchemaName = entity, ModuleEntitySchemaName = moduleEntity
			}
		};
		_client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"SysModuleReport\"")), Arg.Any<int>(),
				Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { success = true, rows }));
	}

	private void ArrangeRecord(string entity, bool found) {
		object rows = found ? new object[] { new { Id = PrintableTestData.RecordId } } : [];
		_client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains($"\"{entity}\"")), Arg.Any<int>(),
				Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { success = true, rows }));
	}

	private void ArrangeCreateReport(string response) =>
		_client.ExecutePostRequest(CreateReportUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response);

	private void ArrangeBody(byte[] body) =>
		Bounded.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(body));

	private PrintableFileReceipt Generate(string printableId = PrintableTestData.PrintableId,
		string recordId = PrintableTestData.RecordId, string fileName = null) =>
		_command.Generate(new GeneratePrintableOptions {
			PrintableId = printableId, RecordId = recordId, FileName = fileName ?? _destination
		});

	private string CreateReportBody() =>
		_client.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IApplicationClient.ExecutePostRequest)
				&& (string)call.GetArguments()[0] == CreateReportUrl)
			.Select(call => (string)call.GetArguments()[1])
			.Single();

	private void AssertNoReport() {
		_client.DidNotReceive().ExecutePostRequest(CreateReportUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
			Arg.Any<int>());
		Bounded.DidNotReceiveWithAnyArgs().ExecuteGetRequestBoundedAsync(default, default, default, default);
	}

	[Test]
	[Description("CreateReport runs with the printable as templateId, then GetReportFile reads its key once on the same client.")]
	public void Generate_Should_Create_Then_Read_The_Report_Once() {
		// Act
		PrintableFileReceipt receipt = Generate();

		// Assert
		using JsonDocument body = JsonDocument.Parse(CreateReportBody());
		body.RootElement.GetProperty("templateId").GetString().Should().Be(PrintableTestData.PrintableId,
			because: "a non-empty templateId keeps the report service on the MS Word engine");
		body.RootElement.GetProperty("recordId").GetString().Should().Be(PrintableTestData.RecordId,
			because: "the report is generated for the requested record");
		Received.InOrder(() => {
			_client.ExecutePostRequest(CreateReportUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
			Bounded.ExecuteGetRequestBoundedAsync(
				$"http://localhost/0/rest/ReportService/GetReportFile/{PrintableTestData.ReportKey}",
				PrintableDocumentFormat.MaxDocumentBytes, Arg.Any<int>(), Arg.Any<CancellationToken>());
		});
		Bounded.Received(1).ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(),
			Arg.Any<CancellationToken>());
		receipt.Format.Should().Be("docx", because: "the PK signature decides .docx");
		FileSystem.File.ReadAllBytes(_destination).Should().Equal(PrintableTestData.Docx, because: "the document is saved unchanged");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("CreateReport receives the printable's ConvertInPDF.")]
	public void Generate_Should_Pass_ConvertInPdf(bool convertInPdf) {
		// Arrange
		ArrangePrintable(convertInPdf);

		// Act
		Generate();

		// Assert
		using JsonDocument body = JsonDocument.Parse(CreateReportBody());
		body.RootElement.GetProperty("convertInPDF").GetBoolean().Should().Be(convertInPdf,
			because: "the printable's own PDF setting is passed on");
	}

	[Test]
	[Description("A %PDF signature produces a pdf receipt.")]
	public void Generate_Should_Detect_A_Pdf() {
		// Arrange
		ArrangePrintable(convertInPdf: true);
		ArrangeBody(PrintableTestData.Pdf);

		// Act
		PrintableFileReceipt receipt = Generate();

		// Assert
		receipt.Should().Be(new PrintableFileReceipt(_destination, PrintableTestData.Pdf.Length, "pdf",
			PrintableTestData.Sha256(PrintableTestData.Pdf)), because: "the %PDF signature decides .pdf");
	}

	[Test]
	[Description("A document of neither format is an error that quotes a bounded prefix and leaves no file.")]
	public void Generate_Should_Refuse_An_Unknown_Format() {
		// Arrange
		ArrangeBody(Encoding.UTF8.GetBytes("{\"error\":\"" + new string('e', 300) + "\"}"));

		// Act
		Action act = () => Generate();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "only .docx and .pdf are documents")
			.Where(exception => exception.Message.Contains("\"{\"error\":\"eee") && exception.Message.Contains("...\""),
				"the message quotes a bounded prefix");
		FileSystem.Directory.GetFiles(_directory).Should().BeEmpty(because: "a refused answer leaves no file");
	}

	[TestCase("\"ReportCacheKey_not-a-guid\"")]
	[TestCase("{\"CreateReportResult\":\"../x\"}")]
	[TestCase("<html>login</html>")]
	[TestCase("{\"CreateReportResult\":null}")]
	[Description("A report key that is not ReportCacheKey_ plus a GUID is refused before GetReportFile.")]
	public void Generate_Should_Refuse_A_Malformed_Report_Key(string response) {
		// Arrange
		ArrangeCreateReport(response);

		// Act
		Action act = () => Generate();

		// Assert
		act.Should().Throw<Exception>(because: "only a well-formed key reaches the report URL");
		Bounded.DidNotReceiveWithAnyArgs().ExecuteGetRequestBoundedAsync(default, default, default, default);
	}

	[Test]
	[Description("A failed GetReportFile is not retried, because the read consumes the key.")]
	public void Generate_Should_Not_Retry_GetReportFile() {
		// Arrange
		Bounded.ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromException<byte[]>(new TimeoutException("stalled")));

		// Act
		Action act = () => Generate();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the timeout is reported").WithMessage("*did not deliver*");
		Bounded.Received(1).ExecuteGetRequestBoundedAsync(Arg.Any<string>(), Arg.Any<long>(), Arg.Any<int>(),
			Arg.Any<CancellationToken>());
		_client.Received(1).ExecutePostRequest(CreateReportUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase("", PrintableTestData.RecordId)]
	[TestCase("00000000-0000-0000-0000-000000000000", PrintableTestData.RecordId)]
	[TestCase(PrintableTestData.PrintableId, "not-a-guid")]
	[Description("An empty or non-GUID printable id or record id is refused before any request.")]
	public void Generate_Should_Refuse_A_Bad_Id(string printableId, string recordId) {
		// Act
		Action act = () => Generate(printableId, recordId);

		// Assert
		act.Should().Throw<ArgumentException>(because: "ids are validated before any request");
		_client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
		AssertNoReport();
	}

	[TestCase("8bc259ef-0000-0000-0000-000000000000", true, "*not an MS Word printable*")]
	[TestCase(ListPrintablesCommand.MsWordPrintableTypeId, false, "*does not exist*")]
	[Description("A printable of another type, or an unknown one, is refused before CreateReport.")]
	public void Generate_Should_Refuse_A_Printable_That_Is_Not_Ms_Word(string typeId, bool exists, string message) {
		// Arrange
		ArrangePrintable(convertInPdf: false, typeId, exists);

		// Act
		Action act = () => Generate();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "only an MS Word printable is generated").WithMessage(message);
		AssertNoReport();
	}

	[Test]
	[Description("A record that the printable's entity does not hold is refused before CreateReport: the report would come back with every field blank.")]
	public void Generate_Should_Refuse_A_Record_The_Printable_Entity_Does_Not_Hold() {
		// Arrange
		ArrangePrintableEntity("Contact");
		ArrangeRecord("Contact", found: false);

		// Act
		Action act = () => Generate();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a blank report is not a document of the record")
			.WithMessage($"Record '{PrintableTestData.RecordId}' was not found in 'Contact', the entity of printable "
				+ $"'{PrintableTestData.PrintableId}'*no file was written.");
		AssertNoReport();
		FileSystem.File.Exists(_destination).Should().BeFalse(because: "a refused call writes no file");
	}

	[Test]
	[Description("A printable with no SysEntitySchema is checked against its module's entity, as the report service resolves it, and a found record is generated.")]
	public void Generate_Should_Check_The_Record_In_The_Module_Entity() {
		// Arrange
		ArrangePrintableEntity(null, moduleEntity: "Account");
		ArrangeRecord("Account", found: true);

		// Act
		PrintableFileReceipt receipt = Generate();

		// Assert
		receipt.Format.Should().Be("docx", because: "a found record is generated");
		_client.Received(1).ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"Account\"")
			&& body.Contains(PrintableTestData.RecordId)), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("A printable with both a SysEntitySchema and a module entity is checked against its SysEntitySchema, as the report service resolves it.")]
	public void Generate_Should_Prefer_The_Printable_Entity_Over_The_Module_Entity() {
		// Arrange
		ArrangePrintableEntity("Contact", moduleEntity: "Account");
		ArrangeRecord("Contact", found: true);

		// Act
		PrintableFileReceipt receipt = Generate();

		// Assert
		receipt.Format.Should().Be("docx", because: "the record is found in the printable's own entity");
		_client.DidNotReceive().ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"Account\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("A failed read of the record is refused before CreateReport with the entity, the cause and a possible missing read right named.")]
	public void Generate_Should_Name_The_Entity_When_The_Record_Cannot_Be_Read() {
		// Arrange
		ArrangePrintableEntity("Contact");
		_client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"Contact\"")), Arg.Any<int>(),
				Arg.Any<int>(), Arg.Any<int>())
			.Returns(JsonSerializer.Serialize(new { success = false, errorInfo = new { message = "Access denied" } }));

		// Act
		Action act = () => Generate();

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a record clio cannot read is not generated")
			.WithMessage($"Record '{PrintableTestData.RecordId}' could not be read from 'Contact'*Access denied*"
				+ "no right to read it*no file was written.");
		AssertNoReport();
	}

	[Test]
	[Description("The download path rules apply: an existing destination is refused before any request.")]
	public void Generate_Should_Refuse_An_Existing_Destination() {
		// Arrange
		FileSystem.File.WriteAllText(_destination, "keep me");

		// Act
		Action act = () => Generate();

		// Assert
		act.Should().Throw<IOException>(because: "generate never overwrites");
		_client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
		FileSystem.File.ReadAllText(_destination).Should().Be("keep me", because: "the existing file is untouched");
	}

	[Test]
	[Description("The download path rules apply: a destination in a missing directory is refused before any request.")]
	public void Generate_Should_Refuse_A_Destination_In_A_Missing_Directory() {
		// Arrange
		string destination = Path.Combine(_directory, "missing", "output");

		// Act
		Action act = () => Generate(fileName: destination);

		// Assert
		act.Should().Throw<Exception>(because: "generate needs an existing directory, as download does");
		_client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
		FileSystem.Directory.Exists(Path.Combine(_directory, "missing")).Should().BeFalse(
			because: "generate never creates a directory");
	}
}

[Property("Module", "Command")]
public sealed class PrintableTemplateVerbTests : BaseCommandTests<ListPrintablesOptions> {

	private static object Parse(params string[] args) {
		using Parser parser = new(settings => settings.HelpWriter = null);
		ParserResult<object> result = parser.ParseArguments(args, Program.GetCommandOptionTypes().ToArray());
		result.Tag.Should().Be(ParserResultType.Parsed, because: $"'{string.Join(" ", args)}' must parse");
		return ((Parsed<object>)result).Value;
	}

	[Test]
	[Description("list-printables is a registered, visible verb and --entity-name parses.")]
	public void ListPrintables_Should_Be_A_Visible_Verb_With_Entity_Name() {
		// Act
		object options = Parse("list-printables", "--entity-name", "Contact", "-e", "dev");
		VerbAttribute verb = (VerbAttribute)Attribute.GetCustomAttribute(typeof(ListPrintablesOptions), typeof(VerbAttribute))!;

		// Assert
		options.Should().BeOfType<ListPrintablesOptions>(because: "the verb is registered in the CLI")
			.Which.EntityName.Should().Be("Contact", because: "--entity-name fills the entity filter");
		verb.Hidden.Should().BeFalse(because: "the verb is public");
	}

	[Test]
	[Description("An empty --force-update-columns value parses as one blank entry, which clears every mark rather than keeping them.")]
	public void Empty_Force_Update_Columns_Should_Parse_As_Clear_All() {
		// Act
		object options = Parse("create-data-binding-db", "-e", "dev", "--package", "Pkg", "--schema", "Contact",
			"--force-update-columns", "");

		// Assert
		IEnumerable<string>? marks = options.Should().BeOfType<CreateDataBindingDbOptions>(because: "the verb parses")
			.Which.ForceUpdateColumns;
		DataBindingForceUpdateMarks.Normalize(marks).Should().NotBeNull(because: "an empty value is not the omitted option")
			.And.BeEmpty(because: "an empty value clears every mark");
		DataBindingForceUpdateMarks.Normalize(
				((CreateDataBindingDbOptions)Parse("create-data-binding-db", "-e", "dev", "--package", "Pkg", "--schema", "Contact"))
				.ForceUpdateColumns)
			.Should().BeNull(because: "an omitted option keeps the stored marks");
	}

	[Test]
	[Description("The three template verbs parse with their documented options.")]
	public void Template_Verbs_Should_Parse() {
		// Act
		object upload = Parse("upload-printable-template", "--printable-id", PrintableTestData.PrintableId, "--file-name", "a.docx");
		object download = Parse("download-printable-template", "--printable-id", PrintableTestData.PrintableId, "--file-name", "b.docx");
		object generate = Parse("generate-printable", "--printable-id", PrintableTestData.PrintableId, "--record-id",
			PrintableTestData.RecordId, "--file-name", "c");

		// Assert
		upload.Should().BeOfType<UploadPrintableTemplateOptions>(because: "the upload verb is registered")
			.Which.FileName.Should().Be("a.docx", because: "--file-name is the file to upload");
		download.Should().BeOfType<DownloadPrintableTemplateOptions>(because: "the download verb is registered")
			.Which.PrintableId.Should().Be(PrintableTestData.PrintableId, because: "--printable-id is passed through");
		generate.Should().BeOfType<GeneratePrintableOptions>(because: "the generate verb is registered")
			.Which.RecordId.Should().Be(PrintableTestData.RecordId, because: "--record-id is passed through");
	}
}
