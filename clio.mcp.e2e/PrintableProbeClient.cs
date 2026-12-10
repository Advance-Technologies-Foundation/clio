using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// The MCP calls the printable e2e cases share: probe packages, probe printables on <c>Contact</c>, templates,
/// bindings, the prefix sweep and the cleanup.
/// </summary>
/// <remarks>
/// <para>Every object a case creates is named with <see cref="Prefix"/>, so a leftover of an interrupted run is found
/// by the sweep at the start of the next one. Product printables are never changed.</para>
/// <para>Each fixture still names the tools it covers through their <c>ToolName</c> constants, because the
/// pull-request test selection reads the fixture files, not this helper.</para>
/// </remarks>
internal sealed class PrintableProbeClient(McpServerSession session, string environmentName) {

	/// <summary>The prefix of every package and printable a printable case creates.</summary>
	internal const string Prefix = "UsrE2EPrintable";

	/// <summary>The <c>SysModuleReportType</c> of an MS Word printable.</summary>
	internal const string MsWordTypeId = "8bc259ef-4276-4906-b7a6-23dc59be7fe2";

	/// <summary>The committed template, relative to the test output directory.</summary>
	internal static readonly string TemplateAssetPath = Path.Combine("Assets", "PrintableProbeTemplate.docx");

	private const string CreatePackageToolName = CreatePackageTool.CreatePackageToolName;
	private const string DeleteBindingToolName = DeleteDataBindingDbTool.DeleteDataBindingDbToolName;
	private const string ReadBindingToolName = ReadDataBindingDbTool.ReadDataBindingDbToolName;
	private const string UploadToolName = UploadPrintableTemplateTool.ToolName;
	private const string BindToolName = BindPrintableTool.ToolName;
	private const string ODataCreateToolName = ODataCreateTool.ToolName;
	private const string ODataReadToolName = ODataReadTool.ToolName;
	private const string ODataDeleteToolName = ODataDeleteTool.ToolName;
	private static readonly TimeSpan CleanupTimeout = TimeSpan.FromMinutes(5);
	private static readonly string[] Prerequisites = ["WordReporting", "CrtNUI"];

	/// <summary>The package every probe package depends on.</summary>
	internal const string ProbeDependency = "CrtBase";

	/// <summary>The registered sandbox the calls go to.</summary>
	internal string EnvironmentName { get; } = environmentName;

	/// <summary>
	/// Returns the configured sandbox, or ignores the test when the destructive opt-in is off, no sandbox is configured
	/// or it does not answer.
	/// </summary>
	internal static async Task<string> ResolveSandboxAsync(string what) {
		McpE2ESettings settings = TestConfiguration.Load();
		if (!DestructiveStandAuthorization.IsAuthorized(touchesStand: true, settings.AllowDestructiveMcpTests)) {
			Assert.Ignore(DestructiveStandAuthorization.MissingOptInMessage);
		}
		string? environmentName = settings.Sandbox.EnvironmentName;
		if (string.IsNullOrWhiteSpace(environmentName)) {
			Assert.Ignore($"{what} writes packages and printables, so it needs an explicitly configured sandbox: "
				+ "set McpE2E__Sandbox__EnvironmentName.");
		}
		if (!await ClioCliCommandRunner.IsEnvironmentReachableAsync(settings, environmentName!)) {
			Assert.Ignore($"{what} requires a reachable sandbox, and '{environmentName}' did not answer ping-app.");
		}
		return environmentName!;
	}

	/// <summary>
	/// Resolves the sandbox (see <see cref="ResolveSandboxAsync"/>), ignores the case when the sandbox lacks a
	/// prerequisite package (WordReporting, CrtNUI), and runs the prefix sweep when <paramref name="sweep"/> is set.
	/// </summary>
	/// <param name="session">The fixture's MCP session.</param>
	/// <param name="what">What the caller tests, for the ignore messages.</param>
	/// <param name="sweep">Whether to run the prefix sweep; a fixture sweeps once, on its first case.</param>
	internal static async Task<PrintableProbeClient> StartAsync(McpServerSession session, string what, bool sweep) {
		string environmentName = await ResolveSandboxAsync(what);
		PrintableProbeClient client = new(session, environmentName);
		using CancellationTokenSource cancellation = new(TimeSpan.FromMinutes(2));
		foreach (string package in Prerequisites) {
			if (await client.ReadPackageIdAsync(package, cancellation.Token) is null) {
				Assert.Ignore($"{what} needs the {package} package, and '{environmentName}' does not have it.");
			}
		}
		if (sweep) {
			await client.SweepAsync();
		}
		return client;
	}

	/// <summary>
	/// Creates a probe package named <see cref="Prefix"/> plus <paramref name="suffix"/> that depends on
	/// <see cref="ProbeDependency"/>, records it in <paramref name="ledger"/> and returns its name. A package whose
	/// creation failed is left to the next prefix sweep.
	/// </summary>
	internal async Task<string> CreateProbePackageAsync(ProbeLedger ledger, string suffix, CancellationToken token) {
		string created = await CreatePackageAsync($"{Prefix}{suffix}", [ProbeDependency], token);
		ledger.Packages.Add(created);
		return created;
	}

	/// <summary>Calls a tool with its arguments in the <c>args</c> wrapper every clio tool takes.</summary>
	internal async Task<CallToolResult> CallAsync(string toolName, Dictionary<string, object?> args,
		CancellationToken token) =>
		await session.CallToolAsync(toolName, new Dictionary<string, object?> { ["args"] = args }, token);

	/// <summary>Calls a tool that returns the command envelope and parses it.</summary>
	internal async Task<CommandExecutionEnvelope> CallCommandAsync(string toolName, Dictionary<string, object?> args,
		CancellationToken token) =>
		McpCommandExecutionParser.Extract(await CallAsync(toolName, args, token));

	/// <summary>Returns the structured result of a call, or the parsed text content when it has none.</summary>
	internal static JsonElement Structured(CallToolResult result) {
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

	/// <summary>The command's messages on one line, for an assertion message.</summary>
	internal static string Describe(CommandExecutionEnvelope execution) =>
		string.Join(" | ", (execution.Output ?? []).Select(message => $"[{message.MessageType}] {message.Value}"));

	/// <summary>The command's messages joined, for a text assertion.</summary>
	internal static string Text(CommandExecutionEnvelope execution) =>
		string.Join("\n", (execution.Output ?? []).Select(message => message.Value?.ToString() ?? string.Empty));

	/// <summary>Asserts the exit code, with the command's messages in the failure.</summary>
	internal static void AssertExitCode(CommandExecutionEnvelope execution, int expected, string because) =>
		execution.ExitCode.Should().Be(expected, because: $"{because}. Output: {Describe(execution)}");

	/// <summary>Creates a probe package with the given dependencies and returns its name.</summary>
	internal async Task<string> CreatePackageAsync(string packageName, IReadOnlyList<string> dependencies,
		CancellationToken token) {
		CallToolResult result = await CallAsync(CreatePackageToolName, new Dictionary<string, object?> {
			["environment-name"] = EnvironmentName,
			["package-name"] = packageName,
			["dependencies"] = dependencies.ToArray()
		}, token);
		JsonElement envelope = Structured(result);
		envelope.ValueKind.Should().Be(JsonValueKind.Object, because: "create-package returns a structured result");
		envelope.TryGetProperty("success", out JsonElement success).Should().BeTrue(
			because: $"create-package returns a success flag. Content: {envelope}");
		success.GetBoolean().Should().BeTrue(because: $"the probe package must be created. Content: {envelope}");
		return envelope.TryGetProperty("package-name", out JsonElement name) && name.ValueKind == JsonValueKind.String
			? name.GetString()!
			: packageName;
	}

	/// <summary>Returns the <c>SysModuleReport.SysEntitySchema</c> value of <c>Contact</c>, or ignores the test.</summary>
	internal async Task<string> ReadContactEntityIdAsync(CancellationToken token) {
		string? id = await ReadFirstIdAsync("VwEntityObjects", "Name", "Contact", token);
		if (id is null) {
			Assert.Ignore("The sandbox has no VwEntityObjects row for Contact, so a probe printable cannot be created.");
		}
		return id!;
	}

	/// <summary>Creates a probe MS Word printable of <c>Contact</c>.</summary>
	internal async Task CreatePrintableAsync(Guid id, string caption, string contactEntityId, CancellationToken token,
		string? macrosSettings = null) {
		Dictionary<string, object?> row = new() {
			["Id"] = id, ["Caption"] = caption, ["TypeId"] = MsWordTypeId, ["SysEntitySchemaId"] = contactEntityId,
			["ShowInCard"] = true, ["ConvertInPDF"] = false
		};
		if (macrosSettings is not null) {
			row["MacrosSettings"] = macrosSettings;
		}
		await CreateRowAsync("SysModuleReport", row, token);
	}

	/// <summary>Creates a table part of a probe printable.</summary>
	internal async Task CreateTablePartAsync(Guid id, Guid printableId, string name, CancellationToken token) =>
		await CreateRowAsync("SysModuleReportTable", new Dictionary<string, object?> {
			["Id"] = id, ["SysModuleReportId"] = printableId, ["Name"] = name, ["Caption"] = name
		}, token);

	/// <summary>Creates one row through <c>odata-create</c> and asserts it was created.</summary>
	internal async Task CreateRowAsync(string entity, Dictionary<string, object?> row, CancellationToken token) {
		CallToolResult result = await CallAsync(ODataCreateToolName, new Dictionary<string, object?> {
			["environment-name"] = EnvironmentName,
			["entity"] = entity,
			["rows"] = new[] { row }
		}, token);
		JsonElement envelope = Structured(result);
		result.IsError.Should().NotBeTrue(because: $"odata-create of the probe {entity} row must succeed. Content: {envelope}");
		if (envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("success", out JsonElement success)) {
			success.GetBoolean().Should().BeTrue(because: $"the probe {entity} row must be created. Content: {envelope}");
		}
	}

	/// <summary>Reads rows through <c>odata-read</c>; the filter is the tool's structured filter object.</summary>
	internal async Task<JsonElement> ReadRowsAsync(string entity, IReadOnlyList<string> select, object? filters,
		CancellationToken token, int top = 100) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = EnvironmentName,
			["entity"] = entity,
			["select"] = select.ToArray(),
			["top"] = top
		};
		if (filters is not null) {
			args["filters"] = filters;
		}
		CallToolResult result = await CallAsync(ODataReadToolName, args, token);
		ODataReadResponse response = EntitySchemaStructuredResultParser.Extract<ODataReadResponse>(result);
		response.Success.Should().BeTrue(because: $"odata-read of {entity} must succeed. Error: {response.Error}");
		return response.Value!.Value.Clone();
	}

	/// <summary>A filter of one condition.</summary>
	internal static object Where(string field, string op, object value) =>
		new { all = new[] { new Dictionary<string, object?> { ["field"] = field, ["op"] = op, ["value"] = value } } };

	/// <summary>A filter whose conditions must all hold; each condition is (field, op, value).</summary>
	internal static object WhereAll(params (string Field, string Op, object Value)[] conditions) =>
		new {
			all = conditions.Select(condition => new Dictionary<string, object?> {
				["field"] = condition.Field, ["op"] = condition.Op, ["value"] = condition.Value
			}).ToArray()
		};

	/// <summary>
	/// The decoded size <c>read-data-binding-db</c> prints for a binary column of the row with the given id, or
	/// <see langword="null"/> when the row or the value is not listed.
	/// </summary>
	internal static long? BinarySize(CommandExecutionEnvelope read, Guid rowId, string column = "File") {
		Regex size = new($@"\b{Regex.Escape(column)}=<binary, (\d+) bytes>", RegexOptions.None, TimeSpan.FromSeconds(1));
		foreach (string line in (read.Output ?? []).Select(message => message.Value?.ToString() ?? string.Empty)) {
			if (!line.StartsWith("row[", StringComparison.Ordinal)
				|| line.IndexOf($"Id={rowId}", StringComparison.OrdinalIgnoreCase) < 0) {
				continue;
			}
			Match match = size.Match(line);
			return match.Success ? long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
		}
		return null;
	}

	/// <summary>
	/// Writes a binding to a temporary workspace exactly as the package export does (<c>create-data-binding</c> with
	/// <c>from-environment</c>) and returns its <c>descriptor.json</c> and <c>data.json</c>, so a case can read the
	/// stored marks and snapshot values.
	/// </summary>
	internal async Task<ExportedBinding> ExportBindingAsync(ProbeLedger ledger, string packageName, string bindingName,
		CancellationToken token) {
		McpE2ESettings settings = TestConfiguration.Load();
		string root = Path.Combine(Path.GetTempPath(), $"{Prefix}-export-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		ledger.Directories.Add(root);
		string workspaceName = "workspace";
		string workspacePath = Path.Combine(root, workspaceName);
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(settings,
			["create-workspace", workspaceName, "--empty", "--directory", root], cancellationToken: token);
		await ClioCliCommandRunner.RunAndAssertSuccessAsync(settings, ["add-package", packageName],
			workingDirectory: workspacePath, cancellationToken: token);
		CommandExecutionEnvelope execution = await CallCommandAsync(CreateDataBindingTool.CreateDataBindingToolName,
			new Dictionary<string, object?> {
				["environment-name"] = EnvironmentName,
				["package-name"] = packageName,
				["binding-name"] = bindingName,
				["workspace-path"] = workspacePath,
				["from-environment"] = true
			}, token);
		AssertExitCode(execution, 0, $"create-data-binding from-environment must write '{bindingName}' to disk");
		string folder = Path.Combine(workspacePath, "packages", packageName, "Data", bindingName);
		return new ExportedBinding(await ReadJsonAsync(Path.Combine(folder, "descriptor.json"), token),
			await ReadJsonAsync(Path.Combine(folder, "data.json"), token));
	}

	private static async Task<JsonElement> ReadJsonAsync(string path, CancellationToken token) {
		File.Exists(path).Should().BeTrue(because: $"the exported binding has this file: {path}");
		using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(path, token));
		return document.RootElement.Clone();
	}

	/// <summary>The descriptor column with the given name, from a <c>descriptor.json</c>.</summary>
	internal static JsonElement DescriptorColumn(JsonElement descriptor, string columnName) {
		JsonElement[] columns = descriptor.GetProperty("Descriptor").GetProperty("Columns").EnumerateArray()
			.Where(column => string.Equals(column.GetProperty("ColumnName").GetString(), columnName,
				StringComparison.OrdinalIgnoreCase))
			.ToArray();
		columns.Should().ContainSingle(because: $"the descriptor lists column '{columnName}' once");
		return columns[0];
	}

	/// <summary>
	/// The value of a column in an exported <c>data.json</c> row whose key column holds <paramref name="rowId"/>, or
	/// <see langword="null"/>. A row of the export is a list of <c>{SchemaColumnUId, Value}</c> pairs.
	/// </summary>
	internal static string? ExportedValue(JsonElement data, Guid rowId, Guid columnUId) {
		foreach (JsonElement row in data.GetProperty("PackageData").EnumerateArray()) {
			JsonElement[] cells = row.GetProperty("Row").EnumerateArray().ToArray();
			bool isRow = cells.Any(cell => cell.TryGetProperty("Value", out JsonElement value)
				&& value.ValueKind == JsonValueKind.String
				&& Guid.TryParse(value.GetString(), out Guid parsed) && parsed == rowId);
			if (!isRow) {
				continue;
			}
			return cells.Where(cell => Guid.TryParse(cell.GetProperty("SchemaColumnUId").GetString(), out Guid uId)
					&& uId == columnUId)
				.Select(cell => cell.GetProperty("Value").GetString())
				.FirstOrDefault();
		}
		return null;
	}

	/// <summary>Returns the <c>Id</c> of the first row whose field equals the value, or <see langword="null"/>.</summary>
	internal async Task<string?> ReadFirstIdAsync(string entity, string field, string value, CancellationToken token) {
		JsonElement rows = await ReadRowsAsync(entity, ["Id"], Where(field, "eq", value), token, top: 1);
		return rows.GetArrayLength() == 0 ? null : rows[0].GetProperty("Id").GetString();
	}

	/// <summary>Returns the <c>Id</c> of a package by name, or <see langword="null"/>.</summary>
	internal async Task<string?> ReadPackageIdAsync(string packageName, CancellationToken token) =>
		await ReadFirstIdAsync("SysPackage", "Name", packageName, token);

	/// <summary>Uploads a template to a printable and asserts it was stored.</summary>
	internal async Task UploadTemplateAsync(Guid printableId, string path, CancellationToken token) {
		CommandExecutionEnvelope execution = await CallCommandAsync(UploadToolName, new Dictionary<string, object?> {
			["environment-name"] = EnvironmentName,
			["printable-id"] = printableId.ToString(),
			["file-name"] = path
		}, token);
		AssertExitCode(execution, 0, "the probe template must be uploaded");
	}

	/// <summary>Runs <c>bind-printable</c> by ids and returns the envelope and the receipt.</summary>
	internal async Task<(CommandExecutionEnvelope Execution, JsonElement? Receipt)> BindAsync(string packageName,
		IReadOnlyList<Guid> printableIds, CancellationToken token) {
		CallToolResult result = await CallAsync(BindToolName, new Dictionary<string, object?> {
			["environment-name"] = EnvironmentName,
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

	/// <summary>Runs <c>read-data-binding-db</c>.</summary>
	internal async Task<CommandExecutionEnvelope> ReadBindingAsync(string packageName, string bindingName,
		CancellationToken token) =>
		await CallCommandAsync(ReadBindingToolName, new Dictionary<string, object?> {
			["environment-name"] = EnvironmentName,
			["package-name"] = packageName,
			["binding-name"] = bindingName
		}, token);

	/// <summary>Runs <c>delete-data-binding-db</c>.</summary>
	internal async Task<CommandExecutionEnvelope> DeleteBindingAsync(string packageName, string bindingName,
		CancellationToken token) =>
		await CallCommandAsync(DeleteBindingToolName, new Dictionary<string, object?> {
			["environment-name"] = EnvironmentName,
			["package-name"] = packageName,
			["binding-name"] = bindingName
		}, token);

	/// <summary>
	/// Returns the names of the bindings a package holds. A missing package fails the call, so an assertion of "no
	/// binding" cannot pass on a package that does not exist; the cleanup passes
	/// <paramref name="requirePackage"/> = <see langword="false"/>.
	/// </summary>
	internal async Task<IReadOnlyList<string>> ReadBindingNamesAsync(string packageName, CancellationToken token,
		bool requirePackage = true) {
		string? packageId = await ReadPackageIdAsync(packageName, token);
		if (packageId is null) {
			requirePackage.Should().BeFalse(because: $"package '{packageName}' must exist on '{EnvironmentName}'");
			return [];
		}
		JsonElement rows = await ReadRowsAsync("SysPackageSchemaData", ["Name"], Where("SysPackage/Id", "eq", packageId),
			token);
		return rows.EnumerateArray().Select(row => row.GetProperty("Name").GetString()!).ToList();
	}

	/// <summary>Returns <c>ModifiedOn</c> of a binding as the environment stores it, or <see langword="null"/>.</summary>
	internal async Task<string?> ReadBindingModifiedOnAsync(string packageName, string bindingName,
		CancellationToken token) {
		string? packageId = await ReadPackageIdAsync(packageName, token);
		if (packageId is null) {
			return null;
		}
		JsonElement rows = await ReadRowsAsync("SysPackageSchemaData", ["Name", "ModifiedOn"],
			Where("SysPackage/Id", "eq", packageId), token);
		return rows.EnumerateArray()
			.Where(row => string.Equals(row.GetProperty("Name").GetString(), bindingName, StringComparison.Ordinal))
			.Select(row => row.GetProperty("ModifiedOn").GetString())
			.FirstOrDefault();
	}

	/// <summary>Deletes rows through <c>odata-delete</c>, at most 50 per call.</summary>
	internal async Task DeleteRowsAsync(string entity, IReadOnlyList<Guid> ids, CancellationToken token) {
		foreach (Guid[] chunk in ids.Chunk(50)) {
			CallToolResult result = await CallAsync(ODataDeleteToolName, new Dictionary<string, object?> {
				["environment-name"] = EnvironmentName,
				["entity"] = entity,
				["ids"] = chunk.Select(id => id.ToString()).ToArray(),
				["confirm"] = true
			}, token);
			JsonElement envelope = Structured(result);
			bool failed = result.IsError == true
				|| (envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("success", out JsonElement success)
					&& success.ValueKind == JsonValueKind.False);
			if (failed) {
				throw new InvalidOperationException($"odata-delete of {entity} failed: {envelope}");
			}
		}
	}

	/// <summary>
	/// Deletes what an earlier run left behind, found by <see cref="Prefix"/>: the bindings of the probe packages and
	/// the bindings named with the prefix, then the template rows, table parts and printables of the probe
	/// printables, then the probe packages. Reports what it could not delete and never fails.
	/// </summary>
	internal async Task SweepAsync() {
		using CancellationTokenSource cancellation = new(CleanupTimeout);
		CancellationToken token = cancellation.Token;
		List<string> failures = [];
		List<(string Id, string Name)> packages = [];
		List<Guid> printables = [];
		await Attempt(failures, "reading the probe packages", async () => {
			JsonElement rows = await ReadRowsAsync("SysPackage", ["Id", "Name"], Where("Name", "startswith", Prefix), token);
			packages.AddRange(rows.EnumerateArray().Select(row =>
				(row.GetProperty("Id").GetString()!, row.GetProperty("Name").GetString()!)));
		});
		await Attempt(failures, "reading the probe printables", async () => {
			JsonElement rows = await ReadRowsAsync("SysModuleReport", ["Id"], Where("Caption", "startswith", Prefix), token);
			printables.AddRange(rows.EnumerateArray().Select(row => Guid.Parse(row.GetProperty("Id").GetString()!)));
		});
		Dictionary<string, string> packageNames = packages.ToDictionary(package => package.Id, package => package.Name,
			StringComparer.OrdinalIgnoreCase);
		List<(string Package, string Binding)> bindings = [];
		foreach ((string id, string name) in packages) {
			await Attempt(failures, $"reading the bindings of {name}", async () => {
				JsonElement rows = await ReadRowsAsync("SysPackageSchemaData", ["Name"], Where("SysPackage/Id", "eq", id), token);
				bindings.AddRange(rows.EnumerateArray().Select(row => (name, row.GetProperty("Name").GetString()!)));
			});
		}
		await Attempt(failures, "reading the bindings named with the prefix", async () => {
			JsonElement rows = await ReadRowsAsync("SysPackageSchemaData", ["Name", "SysPackageId"],
				Where("Name", "startswith", Prefix), token);
			foreach (JsonElement row in rows.EnumerateArray()) {
				string packageId = row.GetProperty("SysPackageId").GetString()!;
				string? packageName = packageNames.TryGetValue(packageId, out string? known)
					? known
					: (await ReadRowsAsync("SysPackage", ["Name"], Where("Id", "eq", packageId), token, top: 1))
						.EnumerateArray().Select(package => package.GetProperty("Name").GetString()).FirstOrDefault();
				if (packageName is not null) {
					bindings.Add((packageName, row.GetProperty("Name").GetString()!));
				}
			}
		});
		if (packages.Count == 0 && printables.Count == 0 && bindings.Count == 0) {
			return;
		}
		foreach ((string package, string binding) in bindings.Distinct()) {
			await Attempt(failures, $"binding {package}/{binding}", async () => {
				CommandExecutionEnvelope execution = await DeleteBindingAsync(package, binding, token);
				if (execution.ExitCode != 0) {
					throw new InvalidOperationException(Describe(execution));
				}
			});
		}
		await DeletePrintablesAsync(failures, printables, [], token);
		foreach ((_, string name) in packages) {
			await Attempt(failures, $"package {name}", () => DeletePackageAsync(name, token));
		}
		TestContext.Out.WriteLine($"Prefix sweep ({Prefix}): {packages.Count} package(s), {printables.Count} printable(s), "
			+ $"{bindings.Count} binding(s).");
		Report(failures, "The prefix sweep left objects behind");
	}

	/// <summary>Removes what one case created; reports what it could not delete and never fails the case.</summary>
	internal async Task CleanupAsync(ProbeLedger ledger) {
		using CancellationTokenSource cancellation = new(CleanupTimeout);
		CancellationToken token = cancellation.Token;
		List<string> failures = [];
		foreach (string package in ledger.Packages) {
			IReadOnlyList<string> bindings = [];
			await Attempt(failures, $"reading the bindings of {package}", async () =>
				bindings = await ReadBindingNamesAsync(package, token, requirePackage: false));
			foreach (string binding in bindings) {
				await Attempt(failures, $"binding {package}/{binding}", async () => {
					CommandExecutionEnvelope execution = await DeleteBindingAsync(package, binding, token);
					if (execution.ExitCode != 0) {
						throw new InvalidOperationException(Describe(execution));
					}
				});
			}
		}
		await DeletePrintablesAsync(failures, ledger.Printables, ledger.TableParts, token);
		foreach (string package in ledger.Packages) {
			await Attempt(failures, $"package {package}", () => DeletePackageAsync(package, token));
		}
		foreach (string file in ledger.Files) {
			TryDeleteFile(file);
		}
		foreach (string directory in ledger.Directories) {
			TryDeleteDirectory(directory);
		}
		Report(failures, "Cleanup left probe objects behind");
	}

	private async Task DeletePrintablesAsync(List<string> failures, IReadOnlyList<Guid> printables,
		IReadOnlyList<Guid> tableParts, CancellationToken token) {
		List<Guid> templates = [];
		List<Guid> parts = [.. tableParts];
		foreach (Guid printable in printables) {
			await Attempt(failures, $"reading the templates and table parts of {printable}", async () => {
				JsonElement templateRows = await ReadRowsAsync("SysReportTemplate", ["Id"],
					Where("ReportId", "eq", printable.ToString()), token);
				templates.AddRange(templateRows.EnumerateArray().Select(row => Guid.Parse(row.GetProperty("Id").GetString()!)));
				JsonElement partRows = await ReadRowsAsync("SysModuleReportTable", ["Id"],
					Where("SysModuleReport/Id", "eq", printable.ToString()), token);
				parts.AddRange(partRows.EnumerateArray().Select(row => Guid.Parse(row.GetProperty("Id").GetString()!)));
			});
		}
		if (templates.Count > 0) {
			await Attempt(failures, "template rows", () => DeleteRowsAsync("SysReportTemplate", templates, token));
		}
		List<Guid> distinctParts = parts.Distinct().ToList();
		if (distinctParts.Count > 0) {
			await Attempt(failures, "table parts", () => DeleteRowsAsync("SysModuleReportTable", distinctParts, token));
		}
		if (printables.Count > 0) {
			await Attempt(failures, "printables", () => DeleteRowsAsync("SysModuleReport", printables, token));
		}
	}

	private async Task DeletePackageAsync(string packageName, CancellationToken token) {
		ClioCliCommandResult result = await ClioCliCommandRunner.RunAsync(TestConfiguration.Load(),
			["delete-pkg-remote", packageName, "-e", EnvironmentName], cancellationToken: token);
		if (result.ExitCode != 0) {
			throw new InvalidOperationException($"delete-pkg-remote exited {result.ExitCode}");
		}
	}

	private static async Task Attempt(List<string> failures, string what, Func<Task> action) {
		try {
			await action();
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			failures.Add($"{what}: {exception.Message}");
		}
	}

	private static void Report(List<string> failures, string headline) {
		if (failures.Count > 0) {
			TestContext.Out.WriteLine($"{headline} (prefix {Prefix}): {string.Join("; ", failures)}");
		}
	}

	/// <summary>Copies the committed template to a new temporary file and returns its path.</summary>
	internal static string CopyTemplate(ProbeLedger ledger, string suffix) {
		string source = Path.Combine(TestContext.CurrentContext.TestDirectory, TemplateAssetPath);
		File.Exists(source).Should().BeTrue(because: $"the committed template must be copied to the output: {source}");
		string path = Path.Combine(Path.GetTempPath(), $"{Prefix}{suffix}-{Guid.NewGuid():N}.docx");
		File.Copy(source, path);
		ledger.Files.Add(path);
		return path;
	}

	/// <summary>
	/// Writes a copy of the committed template whose document text is <paramref name="text"/>, so it is a valid .docx
	/// with another SHA-256.
	/// </summary>
	internal static string WriteTemplateVariant(ProbeLedger ledger, string suffix, string text) {
		string path = CopyTemplate(ledger, suffix);
		using (ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Update)) {
			archive.GetEntry("word/document.xml")?.Delete();
			using Stream entry = archive.CreateEntry("word/document.xml").Open();
			byte[] bytes = Encoding.UTF8.GetBytes(
				"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
				+ "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">"
				+ $"<w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>");
			entry.Write(bytes, 0, bytes.Length);
		}
		return path;
	}

	/// <summary>The lowercase hex SHA-256 of a file.</summary>
	internal static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

	/// <summary>A temporary path that does not exist yet; deleted with the ledger.</summary>
	internal static string NewTempPath(ProbeLedger ledger, string suffix, string extension) {
		string path = Path.Combine(Path.GetTempPath(), $"{Prefix}{suffix}-{Guid.NewGuid():N}{extension}");
		ledger.Files.Add(path);
		return path;
	}

	private static void TryDeleteDirectory(string path) {
		try {
			if (Directory.Exists(path)) {
				Directory.Delete(path, recursive: true);
			}
		} catch (IOException) {
			// A leftover temp directory is harmless.
		} catch (UnauthorizedAccessException) {
			// A leftover temp directory is harmless.
		}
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
}

/// <summary>A binding as the package export writes it.</summary>
/// <param name="Descriptor">The parsed <c>descriptor.json</c>.</param>
/// <param name="Data">The parsed <c>data.json</c>.</param>
internal sealed record ExportedBinding(JsonElement Descriptor, JsonElement Data);

/// <summary>What one printable case created, for its cleanup.</summary>
internal sealed class ProbeLedger {

	/// <summary>Probe packages, deleted last, after their bindings.</summary>
	internal List<string> Packages { get; } = [];

	/// <summary>Probe printables, deleted after their template rows and table parts.</summary>
	internal List<Guid> Printables { get; } = [];

	/// <summary>Table parts created by the case.</summary>
	internal List<Guid> TableParts { get; } = [];

	/// <summary>Local temporary files.</summary>
	internal List<string> Files { get; } = [];

	/// <summary>Local temporary directories.</summary>
	internal List<string> Directories { get; } = [];
}
