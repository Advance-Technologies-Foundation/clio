using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[Property("Module", "McpServer")]
public sealed class PrintableTemplateToolTests : BaseClioModuleTests {
	private const string PrintableId = "0a1b2c3d-0000-4000-8000-000000000001";
	private const string RecordId = "410006e1-ca4e-4502-a9ec-e54d922d2c00";

	private IPrintableTemplateUploader _uploader;
	private IPrintableTemplateDownloader _downloader;
	private IPrintableReportGenerator _generator;
	private IToolCommandResolver _resolver;
	private string _path;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		_uploader = Substitute.For<IPrintableTemplateUploader>();
		_downloader = Substitute.For<IPrintableTemplateDownloader>();
		_generator = Substitute.For<IPrintableReportGenerator>();
		_resolver = Substitute.For<IToolCommandResolver>();
		services.AddSingleton(_uploader);
		services.AddSingleton(_downloader);
		services.AddSingleton(_generator);
		services.AddSingleton(_resolver);
		services.AddTransient<UploadPrintableTemplateTool>();
		services.AddTransient<DownloadPrintableTemplateTool>();
		services.AddTransient<GeneratePrintableTool>();
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_path = Path.Combine(Path.GetTempPath(), "printable.docx");
		_resolver.Resolve<UploadPrintableTemplateCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(Container.GetRequiredService<UploadPrintableTemplateCommand>());
		_resolver.Resolve<DownloadPrintableTemplateCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(Container.GetRequiredService<DownloadPrintableTemplateCommand>());
		_resolver.Resolve<GeneratePrintableCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(Container.GetRequiredService<GeneratePrintableCommand>());
		_resolver.Resolve<IRequiredPackageChecker>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<IRequiredPackageChecker>());
	}

	[TearDown]
	public override void TearDown() {
		_uploader.ClearReceivedCalls();
		_downloader.ClearReceivedCalls();
		_generator.ClearReceivedCalls();
		_resolver.ClearReceivedCalls();
		base.TearDown();
	}

	private PrintableFileReceipt Receipt(string format = "docx") => new(_path, 14, format, new string('a', 64));

	private IEnumerable<EnvironmentOptions> ResolvedOptions() =>
		_resolver.ReceivedCalls().Where(call => call.GetMethodInfo().Name == "Resolve")
			.SelectMany(call => call.GetArguments()).OfType<EnvironmentOptions>();

	[TestCase(typeof(UploadPrintableTemplateTool), nameof(UploadPrintableTemplateTool.Upload), UploadPrintableTemplateTool.ToolName, true, true)]
	[TestCase(typeof(DownloadPrintableTemplateTool), nameof(DownloadPrintableTemplateTool.Download), DownloadPrintableTemplateTool.ToolName, false, false)]
	[TestCase(typeof(GeneratePrintableTool), nameof(GeneratePrintableTool.Generate), GeneratePrintableTool.ToolName, false, false)]
	[Description("Each printable tool carries the ADR flags, the execution attribute and long-tail placement.")]
	public void PrintableTools_Should_Advertise_The_Adr_Flags(Type toolType, string methodName, string toolName,
		bool destructive, bool idempotent) {
		// Arrange
		MethodInfo method = toolType.GetMethod(methodName)!;

		// Act
		McpServerToolAttribute attribute = method.GetCustomAttribute<McpServerToolAttribute>()!;

		// Assert
		attribute.Name.Should().Be(toolName, because: "the shared constant names the tool");
		attribute.ReadOnly.Should().BeFalse(because: "every printable tool reads or writes a local file or the environment");
		attribute.Destructive.Should().Be(destructive, because: "only the upload replaces data on the environment");
		attribute.Idempotent.Should().Be(idempotent, because: "re-uploading the same file is idempotent; a second download refuses the existing file");
		attribute.OpenWorld.Should().BeFalse(because: "the tools talk only to the registered environment");
		method.GetCustomAttribute<McpToolExecutionAttribute>().Should().NotBeNull(because: "every tool declares its execution placement");
		McpCoreToolProfile.CoreToolTypes.Should().NotContain(toolType, because: "the printable tools are long-tail, reached through clio-run");
	}

	[Test]
	[Description("The upload tool resolves the requested environment and forwards the printable id and the file.")]
	public void Upload_Should_Resolve_The_Environment_And_Forward_The_Arguments() {
		// Arrange
		_uploader.Upload(PrintableId, _path).Returns(Receipt());

		// Act
		PrintableFileResult result = new UploadPrintableTemplateTool(Container.GetRequiredService<ILogger>(), _resolver)
			.Upload(new UploadPrintableTemplateArgs("requested-env", PrintableId, _path));

		// Assert
		result.ExitCode.Should().Be(0, because: "the resolved service completed the upload");
		result.Sha256.Should().Be(new string('a', 64), because: "the receipt's hash is returned");
		ResolvedOptions().Should().OnlyContain(options => options.Environment == "requested-env",
			because: "the command is resolved for this call's environment");
	}

	[Test]
	[Description("The download and generate tools forward their arguments and return the receipt.")]
	public void Download_And_Generate_Should_Forward_The_Arguments() {
		// Arrange
		_downloader.Download(PrintableId, _path).Returns(Receipt());
		_generator.Generate(PrintableId, RecordId, _path).Returns(Receipt("pdf"));
		ILogger logger = Container.GetRequiredService<ILogger>();

		// Act
		PrintableFileResult downloaded = new DownloadPrintableTemplateTool(logger, _resolver)
			.Download(new DownloadPrintableTemplateArgs("env", PrintableId, _path));
		PrintableFileResult generated = new GeneratePrintableTool(logger, _resolver)
			.Generate(new GeneratePrintableArgs("env", PrintableId, RecordId, _path));

		// Assert
		downloaded.FileName.Should().Be(_path, because: "the download receipt is returned");
		generated.Format.Should().Be("pdf", because: "the generate receipt's format is returned");
		_generator.Received(1).Generate(PrintableId, RecordId, _path);
	}

	[TestCase(null)]
	[TestCase("")]
	[TestCase("relative.docx")]
	[Description("A missing or relative file-name is refused without reaching a service.")]
	public void PrintableTools_Should_Refuse_A_Relative_File_Name(string fileName) {
		// Arrange
		ILogger logger = Container.GetRequiredService<ILogger>();

		// Act
		PrintableFileResult[] results = [
			new UploadPrintableTemplateTool(logger, _resolver).Upload(new UploadPrintableTemplateArgs("env", PrintableId, fileName)),
			new DownloadPrintableTemplateTool(logger, _resolver).Download(new DownloadPrintableTemplateArgs("env", PrintableId, fileName)),
			new GeneratePrintableTool(logger, _resolver).Generate(new GeneratePrintableArgs("env", PrintableId, RecordId, fileName))
		];

		// Assert
		results.Should().OnlyContain(result => result.ExitCode == 1, because: "MCP requires an absolute path");
		_resolver.ReceivedCalls().Should().BeEmpty(because: "a refused call resolves nothing");
	}

	[TestCase(@"\\host\share\Invoice.docx")]
	[TestCase("//host/share/Invoice.docx")]
	[TestCase(@"\\?\C:\Invoice.docx")]
	[TestCase(@"\\.\C:\Invoice.docx")]
	[TestCase(@"/\host\share\Invoice.docx")]
	[TestCase(@"\/host/share/Invoice.docx")]
	[TestCase(@"\??\UNC\host\share\Invoice.docx")]
	[Description("A network share or a device path is refused without reaching a service, so environment data never leaves the machine through these tools.")]
	public void PrintableTools_Should_Refuse_A_Network_Or_Device_Path(string fileName) {
		// Arrange
		ILogger logger = Container.GetRequiredService<ILogger>();

		// Act
		PrintableFileResult[] results = [
			new UploadPrintableTemplateTool(logger, _resolver).Upload(new UploadPrintableTemplateArgs("env", PrintableId, fileName)),
			new DownloadPrintableTemplateTool(logger, _resolver).Download(new DownloadPrintableTemplateArgs("env", PrintableId, fileName)),
			new GeneratePrintableTool(logger, _resolver).Generate(new GeneratePrintableArgs("env", PrintableId, RecordId, fileName))
		];

		// Assert
		results.Should().OnlyContain(result => result.ExitCode == 1, because: "only a local absolute path is accepted");
		_resolver.ReceivedCalls().Should().BeEmpty(because: "a refused call resolves nothing");
	}

	[TestCase("environmentName", "'environmentName' -> 'environment-name'")]
	[TestCase("printableId", "Valid: environment-name, printable-id, file-name")]
	[Description("A legacy argument is refused with its rename, and an unknown one with the valid names, before any resolution.")]
	public void PrintableTools_Should_Refuse_An_Unknown_Argument(string key, string expected) {
		// Arrange
		Dictionary<string, JsonElement> extra = new() { [key] = JsonDocument.Parse("\"x\"").RootElement };
		ILogger logger = Container.GetRequiredService<ILogger>();

		// Act
		PrintableFileResult upload = new UploadPrintableTemplateTool(logger, _resolver)
			.Upload(new UploadPrintableTemplateArgs("env", PrintableId, _path) { ExtensionData = extra });
		PrintableFileResult generate = new GeneratePrintableTool(logger, _resolver)
			.Generate(new GeneratePrintableArgs("env", PrintableId, RecordId, _path) { ExtensionData = extra });

		// Assert
		upload.ExitCode.Should().Be(1, because: "an unknown argument is refused");
		upload.Output.Single().Value.ToString().Should().Contain(expected,
			because: "the refusal names the rename or lists the valid names");
		generate.ExitCode.Should().Be(1, because: "generate refuses the same argument"); 
		_resolver.ReceivedCalls().Should().BeEmpty(because: "a refused call resolves nothing");
	}

	[Test]
	[Description("A service failure is returned as a redacted error, never as an exception.")]
	public void Upload_Should_Redact_A_Failure() {
		// Arrange
		_uploader.Upload(PrintableId, _path)
			.Returns(_ => throw new InvalidOperationException("failed for password=hunter2 at https://user:pw@host/x"));

		// Act
		PrintableFileResult result = new UploadPrintableTemplateTool(Container.GetRequiredService<ILogger>(), _resolver)
			.Upload(new UploadPrintableTemplateArgs("env", PrintableId, _path));

		// Assert
		result.ExitCode.Should().Be(1, because: "the failure is reported in the result");
		result.Output.Single().Value.ToString().Should().NotContain("hunter2", because: "secrets are redacted at the MCP boundary");
	}
}
