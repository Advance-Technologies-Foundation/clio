using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage of the path rule of <c>upload-printable-template</c>, <c>download-printable-template</c> and
/// <c>generate-printable</c>: a network share or a device path is refused over the real MCP path, before any
/// environment is resolved, so no stand is needed.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("printable-template")]
public sealed class PrintableToolPathRefusalE2ETests {

	private const string PrintableId = "ac39a15e-333b-9e8e-625a-8cae7dcb5304";
	private const string RecordId = "410006e1-ca4e-4502-a9ec-e54d922d2c00";

	[TestCase(@"\\host\share\Invoice.docx")]
	[TestCase(@"/\host\share\Invoice.docx")]
	[TestCase(@"\/host/share/Invoice.docx")]
	[TestCase(@"\??\UNC\host\share\Invoice.docx")]
	[TestCase(@"\\?\C:\Invoice.docx")]
	[Description("A network share or a device path, including the mixed-separator and \\??\\ forms Windows turns into a share, is refused by all three printable file tools over MCP before any environment is resolved.")]
	[AllureTag(UploadPrintableTemplateTool.ToolName)]
	[AllureTag(DownloadPrintableTemplateTool.ToolName)]
	[AllureTag(GeneratePrintableTool.ToolName)]
	[AllureName("Printable file tools refuse a network share or device path")]
	public async Task PrintableTools_Should_Refuse_A_Network_Or_Device_Path(string fileName) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
		await using McpServerSession session = await McpServerSession.StartAsync(settings, timeout.Token);
		Dictionary<string, object?> common = new() {
			["environment-name"] = "unregistered-printable-env",
			["printable-id"] = PrintableId,
			["file-name"] = fileName
		};
		Dictionary<string, object?> generate = new(common) { ["record-id"] = RecordId };

		// Act
		CommandExecutionEnvelope upload = await CallAsync(session, UploadPrintableTemplateTool.ToolName, common, timeout.Token);
		CommandExecutionEnvelope download = await CallAsync(session, DownloadPrintableTemplateTool.ToolName, common, timeout.Token);
		CommandExecutionEnvelope generated = await CallAsync(session, GeneratePrintableTool.ToolName, generate, timeout.Token);

		// Assert
		foreach ((string tool, CommandExecutionEnvelope execution) in new[] {
			(UploadPrintableTemplateTool.ToolName, upload),
			(DownloadPrintableTemplateTool.ToolName, download),
			(GeneratePrintableTool.ToolName, generated)
		}) {
			execution.ExitCode.Should().Be(1, because: $"{tool} accepts only a local absolute path");
			string text = PrintableProbeClient.Text(execution);
			text.Should().Contain("network share or device path is refused",
				because: $"{tool} refuses the path itself, before it looks for the environment");
			text.Should().NotContain("unregistered-printable-env",
				because: $"{tool} must refuse before any environment is resolved");
		}
	}

	private static async Task<CommandExecutionEnvelope> CallAsync(McpServerSession session, string toolName,
		Dictionary<string, object?> args, CancellationToken token) {
		CallToolResult result = await session.CallToolAsync(toolName,
			new Dictionary<string, object?> { ["args"] = args }, token);
		return McpCommandExecutionParser.Extract(result);
	}
}
