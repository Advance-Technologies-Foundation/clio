using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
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
/// End-to-end coverage of <c>bind-printable</c> over the real MCP path, on a sandbox stand with WordReporting.
/// </summary>
/// <remarks>
/// <para>Destructive: every case creates its own probe package and probe printables on <c>Contact</c>, named with the
/// <see cref="ProbePrefix"/>, and removes them in <c>finally</c>. Product printables are never read for their content
/// and never changed. Runs only with <c>McpE2E__AllowDestructiveMcpTests=true</c> and an explicitly configured
/// <c>McpE2E__Sandbox__EnvironmentName</c>; otherwise it is Ignored.</para>
/// <para>Strictly sequential: a template upload clears the platform's temporary upload rows globally.</para>
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature(BindPrintableTool.ToolName)]
[NonParallelizable]
public sealed class BindPrintableToolE2ETests : McpContractFixtureBase {

	private const string BindToolName = BindPrintableTool.ToolName;
	private const string CreatePackageToolName = CreatePackageTool.CreatePackageToolName;
	private const string DeleteBindingToolName = DeleteDataBindingDbTool.DeleteDataBindingDbToolName;
	private const string UploadToolName = UploadPrintableTemplateTool.ToolName;
	private const string ODataCreateToolName = ODataCreateTool.ToolName;
	private const string ODataReadToolName = ODataReadTool.ToolName;
	private const string ODataDeleteToolName = ODataDeleteTool.ToolName;

	/// <summary>The prefix of every package and printable this fixture creates, so a leftover is recognizable.</summary>
	private const string ProbePrefix = "UsrE2EPrintable";

	private const string MsWordTypeId = "8bc259ef-4276-4906-b7a6-23dc59be7fe2";
	private const string ReportBinding = "SysModuleReport_Contact";
	private const string TableBinding = "SysModuleReportTable_Contact";
	private static readonly TimeSpan CaseTimeout = TimeSpan.FromMinutes(10);
	private static readonly TimeSpan CleanupTimeout = TimeSpan.FromMinutes(3);

	[Test]
	[Description("The removal route: bind-printable binds two probe printables of Contact, delete-data-binding-db removes SysModuleReport_Contact and SysModuleReportTable_Contact, and bind-printable with the id to keep binds only that printable and its table part, while the removed printable still exists live.")]
	[AllureTag(BindToolName)]
	[AllureTag(DeleteBindingToolName)]
	[AllureName("bind-printable drops a printable through delete-data-binding-db and a re-run with the ids to keep")]
	public async Task BindPrintable_Should_Drop_A_Printable_Through_Delete_And_Rebind() {
		// Arrange
		string environmentName = await ResolveSandboxAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		string suffix = Guid.NewGuid().ToString("N")[..8];
		string requestedPackage = $"{ProbePrefix}{suffix}";
		string? packageName = null;
		Guid keepId = Guid.NewGuid();
		Guid dropId = Guid.NewGuid();
		Guid tablePartId = Guid.NewGuid();
		List<Guid> createdPrintables = [];
		List<Guid> createdTableParts = [];
		string templatePath = WriteMinimalDocx(suffix);
		try {
			string? contactEntityId = await ReadFirstIdAsync(environmentName, "VwEntityObjects", "Name", "Contact", token);
			if (contactEntityId is null) {
				Assert.Ignore("The sandbox has no VwEntityObjects row for Contact, so a probe printable cannot be created.");
			}
			packageName = await CreateProbePackageAsync(environmentName, requestedPackage, token);
			await CreateRowAsync(environmentName, "SysModuleReport", new Dictionary<string, object?> {
				["Id"] = keepId, ["Caption"] = $"{ProbePrefix}{suffix}Keep", ["TypeId"] = MsWordTypeId,
				["SysEntitySchemaId"] = contactEntityId, ["ShowInCard"] = true
			}, token);
			createdPrintables.Add(keepId);
			await CreateRowAsync(environmentName, "SysModuleReport", new Dictionary<string, object?> {
				["Id"] = dropId, ["Caption"] = $"{ProbePrefix}{suffix}Drop", ["TypeId"] = MsWordTypeId,
				["SysEntitySchemaId"] = contactEntityId, ["ShowInCard"] = true
			}, token);
			createdPrintables.Add(dropId);
			await CreateRowAsync(environmentName, "SysModuleReportTable", new Dictionary<string, object?> {
				["Id"] = tablePartId, ["SysModuleReportId"] = keepId, ["Name"] = $"{ProbePrefix}Table",
				["Caption"] = $"{ProbePrefix}Table"
			}, token);
			createdTableParts.Add(tablePartId);
			await UploadTemplateAsync(environmentName, keepId, templatePath, token);
			await UploadTemplateAsync(environmentName, dropId, templatePath, token);
			(CommandExecutionEnvelope firstRun, _) = await BindAsync(environmentName, packageName, [keepId, dropId], token);
			AssertExitCode(firstRun, 0, "the first run binds both probe printables");
			await DeleteBindingAsync(environmentName, packageName, ReportBinding, token, assertSuccess: true);
			await DeleteBindingAsync(environmentName, packageName, TableBinding, token, assertSuccess: true);

			// Act
			(CommandExecutionEnvelope secondRun, JsonElement? receipt) = await BindAsync(environmentName, packageName, [keepId], token);

			// Assert
			AssertExitCode(secondRun, 0, "the re-run with the id to keep binds it into new bindings");
			receipt.Should().NotBeNull(because: "a successful run returns the receipt");
			JsonElement binding = receipt!.Value.GetProperty("bindings").EnumerateArray().Single();
			binding.GetProperty("report-binding").GetString().Should().Be(ReportBinding,
				because: "the report binding is recreated under the product naming convention");
			binding.GetProperty("table-binding").GetString().Should().Be(TableBinding,
				because: "the kept printable's table part is bound again");
			binding.GetProperty("bound-printable-count").GetInt32().Should().Be(1,
				because: "the deleted binding no longer contributes the removed printable");
			JsonElement printable = binding.GetProperty("printables").EnumerateArray().Single();
			printable.GetProperty("id").GetGuid().Should().Be(keepId, because: "only the kept printable is bound");
			printable.GetProperty("table-part-count").GetInt32().Should().Be(1, because: "its table part is bound");
			string? stillLive = await ReadFirstIdAsync(environmentName, "SysModuleReport", "Id", dropId.ToString(), token);
			stillLive.Should().NotBeNull(because: "deleting a binding removes the registration only, never the live printable");
		} finally {
			await CleanupAsync(environmentName, packageName, createdPrintables, createdTableParts);
			TryDeleteFile(templatePath);
		}
	}

	#region Helpers

	private static async Task<string> ResolveSandboxAsync() {
		McpE2ESettings settings = TestConfiguration.Load();
		if (!DestructiveStandAuthorization.IsAuthorized(touchesStand: true, settings.AllowDestructiveMcpTests)) {
			Assert.Ignore(DestructiveStandAuthorization.MissingOptInMessage);
		}
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (string.IsNullOrWhiteSpace(environmentName)) {
			Assert.Ignore("bind-printable E2E writes packages and printables, so it needs an explicitly configured sandbox: "
				+ "set McpE2E__Sandbox__EnvironmentName.");
		}
		if (!await ClioCliCommandRunner.IsEnvironmentReachableAsync(settings, environmentName!)) {
			Assert.Ignore($"bind-printable E2E requires a reachable sandbox, and '{environmentName}' did not answer ping-app.");
		}
		return environmentName!;
	}

	private async Task<CallToolResult> CallAsync(string toolName, Dictionary<string, object?> args, CancellationToken token) =>
		await Session.CallToolAsync(toolName, new Dictionary<string, object?> { ["args"] = args }, token);

	private async Task<string> CreateProbePackageAsync(string environmentName, string packageName, CancellationToken token) {
		CallToolResult result = await CallAsync(CreatePackageToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["package-name"] = packageName,
			["dependencies"] = new[] { "CrtBase" }
		}, token);
		JsonElement envelope = Structured(result);
		envelope.TryGetProperty("success", out JsonElement success).Should().BeTrue(
			because: $"create-package returns a success flag. Content: {envelope}");
		success.GetBoolean().Should().BeTrue(because: $"the probe package must be created. Content: {envelope}");
		return envelope.TryGetProperty("package-name", out JsonElement name) && name.ValueKind == JsonValueKind.String
			? name.GetString()!
			: packageName;
	}

	private async Task CreateRowAsync(string environmentName, string entity, Dictionary<string, object?> row,
		CancellationToken token) {
		CallToolResult result = await CallAsync(ODataCreateToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["entity"] = entity,
			["rows"] = new[] { row }
		}, token);
		result.IsError.Should().NotBeTrue(because: $"odata-create of the probe {entity} row must succeed. Content: {Structured(result)}");
		JsonElement envelope = Structured(result);
		if (envelope.TryGetProperty("success", out JsonElement success)) {
			success.GetBoolean().Should().BeTrue(because: $"the probe {entity} row must be created. Content: {envelope}");
		}
	}

	private async Task<string?> ReadFirstIdAsync(string environmentName, string entity, string field, string value,
		CancellationToken token) {
		CallToolResult result = await CallAsync(ODataReadToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["entity"] = entity,
			["select"] = new[] { "Id" },
			["filters"] = new { all = new[] { new { field, op = "eq", value } } },
			["top"] = 1
		}, token);
		ODataReadResponse response = EntitySchemaStructuredResultParser.Extract<ODataReadResponse>(result);
		response.Success.Should().BeTrue(because: $"odata-read of {entity} by {field} must succeed. Error: {response.Error}");
		JsonElement rows = response.Value!.Value;
		return rows.GetArrayLength() == 0 ? null : rows[0].GetProperty("Id").GetString();
	}

	private async Task UploadTemplateAsync(string environmentName, Guid printableId, string path, CancellationToken token) {
		CallToolResult result = await CallAsync(UploadToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["printable-id"] = printableId.ToString(),
			["file-name"] = path
		}, token);
		AssertExitCode(McpCommandExecutionParser.Extract(result), 0, "the probe template must be uploaded");
	}

	private async Task<(CommandExecutionEnvelope Execution, JsonElement? Receipt)> BindAsync(string environmentName,
		string packageName, IReadOnlyList<Guid> printableIds, CancellationToken token) {
		CallToolResult result = await CallAsync(BindToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["package-name"] = packageName,
			["printable-id"] = printableIds.Select(id => id.ToString()).ToArray()
		}, token);
		JsonElement envelope = Structured(result);
		JsonElement? receipt = envelope.ValueKind == JsonValueKind.Object
			&& envelope.TryGetProperty("result", out JsonElement value) && value.ValueKind == JsonValueKind.Object
				? value.Clone()
				: null;
		return (McpCommandExecutionParser.Extract(result), receipt);
	}

	private async Task DeleteBindingAsync(string environmentName, string packageName, string bindingName,
		CancellationToken token, bool assertSuccess) {
		CallToolResult result = await CallAsync(DeleteBindingToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["package-name"] = packageName,
			["binding-name"] = bindingName
		}, token);
		if (assertSuccess) {
			AssertExitCode(McpCommandExecutionParser.Extract(result), 0, $"delete-data-binding-db must remove '{bindingName}'");
		}
	}

	/// <summary>Removes what the case created; never fails the case, so the real failure stays visible.</summary>
	private async Task CleanupAsync(string environmentName, string? packageName, IReadOnlyList<Guid> printables,
		IReadOnlyList<Guid> tableParts) {
		using CancellationTokenSource cancellation = new(CleanupTimeout);
		CancellationToken token = cancellation.Token;
		List<string> failures = [];
		async Task Attempt(string what, Func<Task> action) {
			try {
				await action();
			} catch (Exception exception) when (exception is not OutOfMemoryException) {
				failures.Add($"{what}: {exception.Message}");
			}
		}
		if (packageName is not null) {
			await Attempt(ReportBinding, () => DeleteBindingAsync(environmentName, packageName, ReportBinding, token, assertSuccess: false));
			await Attempt(TableBinding, () => DeleteBindingAsync(environmentName, packageName, TableBinding, token, assertSuccess: false));
		}
		if (tableParts.Count > 0) {
			await Attempt("table parts", () => DeleteRowsAsync(environmentName, "SysModuleReportTable", tableParts, token));
		}
		foreach (Guid printable in printables) {
			await Attempt($"templates of {printable}", async () => {
				string? templateId;
				while ((templateId = await ReadFirstIdAsync(environmentName, "SysReportTemplate", "ReportId", printable.ToString(), token)) is not null) {
					await DeleteRowsAsync(environmentName, "SysReportTemplate", [Guid.Parse(templateId)], token);
				}
			});
		}
		if (printables.Count > 0) {
			await Attempt("printables", () => DeleteRowsAsync(environmentName, "SysModuleReport", printables, token));
		}
		if (packageName is not null) {
			await Attempt($"package {packageName}", async () => {
				ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(TestConfiguration.Load(),
					["delete-pkg-remote", packageName, "-e", environmentName], cancellationToken: token);
				if (result.ExitCode != 0) {
					throw new InvalidOperationException($"delete-pkg-remote exited {result.ExitCode}");
				}
			});
		}
		if (failures.Count > 0) {
			TestContext.Out.WriteLine($"Cleanup left probe objects behind (prefix {ProbePrefix}): {string.Join("; ", failures)}");
		}
	}

	private async Task DeleteRowsAsync(string environmentName, string entity, IReadOnlyList<Guid> ids, CancellationToken token) {
		CallToolResult result = await CallAsync(ODataDeleteToolName, new Dictionary<string, object?> {
			["environment-name"] = environmentName,
			["entity"] = entity,
			["ids"] = ids.Select(id => id.ToString()).ToArray(),
			["confirm"] = true
		}, token);
		if (result.IsError == true) {
			throw new InvalidOperationException($"odata-delete of {entity} failed: {Structured(result)}");
		}
	}

	private static JsonElement Structured(CallToolResult result) {
		if (result.StructuredContent is not null) {
			return JsonSerializer.SerializeToElement(result.StructuredContent);
		}
		string? text = result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text;
		if (string.IsNullOrWhiteSpace(text)) {
			return default;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(text);
			return document.RootElement.Clone();
		} catch (JsonException) {
			return default;
		}
	}

	private static void AssertExitCode(CommandExecutionEnvelope execution, int expected, string because) =>
		execution.ExitCode.Should().Be(expected, because: $"{because}. Output: "
			+ string.Join(" | ", (execution.Output ?? []).Select(message => $"[{message.MessageType}] {message.Value}")));

	/// <summary>Writes the smallest valid WordprocessingML package, so the case needs no committed binary.</summary>
	private static string WriteMinimalDocx(string suffix) {
		string path = Path.Combine(Path.GetTempPath(), $"{ProbePrefix}{suffix}.docx");
		using FileStream stream = File.Create(path);
		using ZipArchive archive = new(stream, ZipArchiveMode.Create);
		AddEntry(archive, "[Content_Types].xml",
			"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
			+ "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
			+ "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
			+ "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
			+ "<Override PartName=\"/word/document.xml\" "
			+ "ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
		AddEntry(archive, "_rels/.rels",
			"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
			+ "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
			+ "<Relationship Id=\"rId1\" "
			+ "Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" "
			+ "Target=\"word/document.xml\"/></Relationships>");
		AddEntry(archive, "word/document.xml",
			"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
			+ "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">"
			+ $"<w:body><w:p><w:r><w:t>{ProbePrefix}</w:t></w:r></w:p></w:body></w:document>");
		return path;
	}

	private static void AddEntry(ZipArchive archive, string name, string content) {
		using Stream entry = archive.CreateEntry(name).Open();
		byte[] bytes = Encoding.UTF8.GetBytes(content);
		entry.Write(bytes, 0, bytes.Length);
	}

	private static void TryDeleteFile(string path) {
		try {
			File.Delete(path);
		} catch (IOException) {
			// A leftover temp file is harmless.
		} catch (UnauthorizedAccessException) {
			// A leftover temp file is harmless.
		}
	}

	#endregion
}
