using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage of <c>upload-printable-template</c>, <c>download-printable-template</c> and
/// <c>generate-printable</c> over the real MCP path, on a sandbox stand with WordReporting.
/// </summary>
/// <remarks>
/// <para>Destructive: every case creates its own probe printable on <c>Contact</c>, named with
/// <see cref="PrintableProbeClient.Prefix"/>, and removes it in <c>finally</c>; the first case sweeps the leftovers of
/// an interrupted run. Runs only with <c>McpE2E__AllowDestructiveMcpTests=true</c> and an explicitly configured
/// <c>McpE2E__Sandbox__EnvironmentName</c>; otherwise it is Ignored.</para>
/// <para>Strictly sequential: a template upload clears the platform's temporary upload rows globally.</para>
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("printable-template")]
[NonParallelizable]
public sealed class PrintableTemplateToolE2ETests : McpContractFixtureBase {

	private const string UploadToolName = UploadPrintableTemplateTool.ToolName;
	private const string DownloadToolName = DownloadPrintableTemplateTool.ToolName;
	private const string GenerateToolName = GeneratePrintableTool.ToolName;
	private static readonly TimeSpan CaseTimeout = TimeSpan.FromMinutes(10);
	private bool _swept;

	[Test]
	[Description("Uploads the committed .docx fixture to a probe printable and downloads it back: the download holds exactly the stored bytes, so its length and SHA-256 equal the uploaded file's, and a second download to the same path is refused.")]
	[AllureTag(UploadToolName)]
	[AllureTag(DownloadToolName)]
	[AllureName("upload-printable-template then download-printable-template returns the same bytes")]
	public async Task UploadAndDownload_Should_Return_The_Stored_Bytes() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid printableId = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token);
			ledger.Printables.Add(printableId);
			string template = PrintableProbeClient.CopyTemplate(ledger, suffix);
			string destination = PrintableProbeClient.NewTempPath(ledger, suffix, ".docx");

			// Act
			CommandExecutionEnvelope upload = await client.CallCommandAsync(UploadToolName, new Dictionary<string, object?> {
				["environment-name"] = client.EnvironmentName,
				["printable-id"] = printableId.ToString(),
				["file-name"] = template
			}, token);
			CallToolResult download = await client.CallAsync(DownloadToolName, new Dictionary<string, object?> {
				["environment-name"] = client.EnvironmentName,
				["printable-id"] = printableId.ToString(),
				["file-name"] = destination
			}, token);
			CommandExecutionEnvelope downloadAgain = await client.CallCommandAsync(DownloadToolName,
				new Dictionary<string, object?> {
					["environment-name"] = client.EnvironmentName,
					["printable-id"] = printableId.ToString(),
					["file-name"] = destination
				}, token);

			// Assert
			PrintableProbeClient.AssertExitCode(upload, 0, "the fixture template must be uploaded");
			PrintableProbeClient.AssertExitCode(McpCommandExecutionParser.Extract(download), 0,
				"the stored template must be downloaded");
			File.Exists(destination).Should().BeTrue(because: "the download writes the template to the named path");
			new FileInfo(destination).Length.Should().Be(new FileInfo(template).Length,
				because: "the download returns exactly the stored bytes, so the length is the uploaded file's");
			PrintableProbeClient.Sha256(destination).Should().Be(PrintableProbeClient.Sha256(template),
				because: "the download returns exactly the stored bytes, so the hash is the uploaded file's");
			JsonElement result = PrintableProbeClient.Structured(download);
			result.GetProperty("sha256").GetString().Should().Be(PrintableProbeClient.Sha256(template),
				because: "the reported hash is the hash of the written file");
			PrintableProbeClient.AssertExitCode(downloadAgain, 1, "a download never overwrites an existing file");
			PrintableProbeClient.Text(downloadAgain).Should().Contain("already exists",
				because: "the refusal says the destination exists");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("Generates the report of a probe printable with ConvertInPDF=false for one Contact record: a non-empty file that starts with the PK header of a .docx is written.")]
	[AllureTag(GenerateToolName)]
	[AllureName("generate-printable writes a .docx report")]
	public async Task Generate_Should_Write_A_Docx_Report() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid printableId = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			JsonElement contacts = await client.ReadRowsAsync("Contact", ["Id"], null, token, top: 1);
			if (contacts.GetArrayLength() == 0) {
				Assert.Ignore("The sandbox has no Contact record to generate the report for.");
			}
			string recordId = contacts[0].GetProperty("Id").GetString()!;
			await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token);
			ledger.Printables.Add(printableId);
			await client.UploadTemplateAsync(printableId, PrintableProbeClient.CopyTemplate(ledger, suffix), token);
			string destination = PrintableProbeClient.NewTempPath(ledger, suffix, ".docx");

			// Act
			CallToolResult generate = await client.CallAsync(GenerateToolName, new Dictionary<string, object?> {
				["environment-name"] = client.EnvironmentName,
				["printable-id"] = printableId.ToString(),
				["record-id"] = recordId,
				["file-name"] = destination
			}, token);

			// Assert
			PrintableProbeClient.AssertExitCode(McpCommandExecutionParser.Extract(generate), 0,
				"the report of a printable with a template must be generated");
			File.Exists(destination).Should().BeTrue(because: "the report is written to the named path");
			byte[] report = await File.ReadAllBytesAsync(destination, token);
			report.Length.Should().BeGreaterThan(2, because: "a generated report is not empty");
			report.Take(2).Should().Equal([(byte)'P', (byte)'K'],
				because: "a printable with ConvertInPDF=false produces a .docx, which is a zip package");
			PrintableProbeClient.Structured(generate).GetProperty("format").GetString().Should().Be("docx",
				because: "the format is read from the document");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("generate-printable refuses a record that the printable's entity does not hold (an Account id for a Contact printable, and an id that exists nowhere): exit code 1, the refusal names the entity, and no file is written, instead of a report with every field blank.")]
	[AllureTag(GenerateToolName)]
	[AllureName("generate-printable refuses a record outside the printable's entity")]
	public async Task Generate_Should_Refuse_A_Record_Outside_The_Printable_Entity() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid printableId = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			JsonElement accounts = await client.ReadRowsAsync("Account", ["Id"], null, token, top: 1);
			if (accounts.GetArrayLength() == 0) {
				Assert.Ignore("The sandbox has no Account record to pass as a record of another entity.");
			}
			string accountId = accounts[0].GetProperty("Id").GetString()!;
			await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token);
			ledger.Printables.Add(printableId);
			await client.UploadTemplateAsync(printableId, PrintableProbeClient.CopyTemplate(ledger, suffix), token);
			string otherEntity = PrintableProbeClient.NewTempPath(ledger, suffix, ".docx");
			string missing = PrintableProbeClient.NewTempPath(ledger, suffix + "m", ".docx");

			// Act
			CommandExecutionEnvelope ofAnotherEntity = await client.CallCommandAsync(GenerateToolName,
				new Dictionary<string, object?> {
					["environment-name"] = client.EnvironmentName,
					["printable-id"] = printableId.ToString(),
					["record-id"] = accountId,
					["file-name"] = otherEntity
				}, token);
			CommandExecutionEnvelope ofNoEntity = await client.CallCommandAsync(GenerateToolName,
				new Dictionary<string, object?> {
					["environment-name"] = client.EnvironmentName,
					["printable-id"] = printableId.ToString(),
					["record-id"] = Guid.NewGuid().ToString(),
					["file-name"] = missing
				}, token);

			// Assert
			PrintableProbeClient.AssertExitCode(ofAnotherEntity, 1, "a record of another entity is refused");
			PrintableProbeClient.Text(ofAnotherEntity).Should().Contain("was not found in 'Contact'",
				because: "the refusal names the printable's entity");
			File.Exists(otherEntity).Should().BeFalse(because: "a refused call writes no file");
			PrintableProbeClient.AssertExitCode(ofNoEntity, 1, "a record that exists nowhere is refused");
			PrintableProbeClient.Text(ofNoEntity).Should().Contain("was not found in 'Contact'",
				because: "the refusal names the printable's entity");
			File.Exists(missing).Should().BeFalse(because: "a refused call writes no file");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	private async Task<PrintableProbeClient> StartAsync() {
		PrintableProbeClient client =
			await PrintableProbeClient.StartAsync(Session, "printable-template E2E", sweep: !_swept);
		_swept = true;
		return client;
	}
}
