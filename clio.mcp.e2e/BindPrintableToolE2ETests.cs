using System;
using System.Collections.Generic;
using System.Globalization;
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
/// End-to-end coverage of <c>bind-printable</c> over the real MCP path, on a sandbox stand with WordReporting.
/// </summary>
/// <remarks>
/// <para>Destructive: every case creates its own probe packages and probe printables on <c>Contact</c>, named with
/// <see cref="PrintableProbeClient.Prefix"/>, and removes them in <c>finally</c>; the first case sweeps the leftovers
/// of an interrupted run. Product printables are never changed. Runs only with
/// <c>McpE2E__AllowDestructiveMcpTests=true</c> and an explicitly configured <c>McpE2E__Sandbox__EnvironmentName</c>;
/// otherwise it is Ignored.</para>
/// <para>Strictly sequential: a template upload clears the platform's temporary upload rows globally.</para>
/// </remarks>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature(BindPrintableTool.ToolName)]
[NonParallelizable]
public sealed class BindPrintableToolE2ETests : McpContractFixtureBase {

	// The selection script maps a changed tool to the fixtures that name its ToolName constant, so every tool the
	// cases reach is named here, also when only PrintableProbeClient calls it.
	private const string BindToolName = BindPrintableTool.ToolName;
	private const string CreatePackageToolName = CreatePackageTool.CreatePackageToolName;
	private const string DeleteBindingToolName = DeleteDataBindingDbTool.DeleteDataBindingDbToolName;
	private const string ReadBindingToolName = ReadDataBindingDbTool.ReadDataBindingDbToolName;
	private const string UploadToolName = UploadPrintableTemplateTool.ToolName;
	private const string SchemaPropertiesToolName = GetEntitySchemaPropertiesTool.GetEntitySchemaPropertiesToolName;
	private const string CreateBindingToolName = CreateDataBindingDbTool.CreateDataBindingDbToolName;
	private const string ReportBinding = "SysModuleReport_Contact";
	private const string TableBinding = "SysModuleReportTable_Contact";
	private const string ProbeDependency = PrintableProbeClient.ProbeDependency;
	private static readonly TimeSpan CaseTimeout = TimeSpan.FromMinutes(10);
	private bool _swept;

	[Test]
	[Description("bind-printable binds a probe printable with one table part into a probe package that depends on CrtBase: both bindings exist, File is stored with the template's size, the table part is bound and the post-check passes; a second run after adding a table part binds it too.")]
	[AllureTag(BindToolName)]
	[AllureTag(ReadBindingToolName)]
	[AllureName("bind-printable binds the printable, its template and its table parts, and a re-run adds a new table part")]
	public async Task BindPrintable_Should_Bind_Template_And_Table_Parts_And_Add_On_Rerun() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid printableId = Guid.NewGuid();
		Guid firstPart = Guid.NewGuid();
		Guid secondPart = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token);
			ledger.Printables.Add(printableId);
			await client.CreateTablePartAsync(firstPart, printableId, $"{PrintableProbeClient.Prefix}{suffix}T1", token);
			ledger.TableParts.Add(firstPart);
			string template = PrintableProbeClient.CopyTemplate(ledger, suffix);
			await client.UploadTemplateAsync(printableId, template, token);

			// Act
			(CommandExecutionEnvelope firstRun, JsonElement? firstReceipt) = await client.BindAsync(packageName, [printableId], token);
			CommandExecutionEnvelope reportRead = await client.ReadBindingAsync(packageName, ReportBinding, token);
			await client.CreateTablePartAsync(secondPart, printableId, $"{PrintableProbeClient.Prefix}{suffix}T2", token);
			ledger.TableParts.Add(secondPart);
			(CommandExecutionEnvelope secondRun, JsonElement? secondReceipt) = await client.BindAsync(packageName, [printableId], token);
			CommandExecutionEnvelope tableRead = await client.ReadBindingAsync(packageName, TableBinding, token);

			// Assert
			PrintableProbeClient.AssertExitCode(firstRun, 0, "the first run binds the printable, its template and its table part");
			JsonElement firstBinding = SingleBinding(firstReceipt);
			firstBinding.GetProperty("report-binding").GetString().Should().Be(ReportBinding,
				because: "a new report binding takes the product naming convention");
			firstBinding.GetProperty("table-binding").GetString().Should().Be(TableBinding,
				because: "a printable with a table part gets the table-part binding");
			SinglePrintable(firstBinding, printableId).GetProperty("table-part-count").GetInt32().Should().Be(1,
				because: "the first run binds the one table part");
			SinglePrintable(firstBinding, printableId).GetProperty("template-sha256").GetString().Should().Be(
				PrintableProbeClient.Sha256(template),
				because: "the receipt reports the hash of the template the binding stores, which is the uploaded file");
			DateTimeOffset.Parse(firstBinding.GetProperty("report-modified-on-utc").GetString()!, CultureInfo.InvariantCulture)
				.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(10),
					because: "the binding was saved moments ago and the receipt reports its ModifiedOn in UTC, not in the "
						+ "session's zone");
			PrintableProbeClient.AssertExitCode(reportRead, 0, "the report binding must be readable");
			PrintableProbeClient.BinarySize(reportRead, printableId).Should().Be(new FileInfo(template).Length,
				because: "File is stored in the binding with the template's bytes");
			PrintableProbeClient.AssertExitCode(secondRun, 0, "the re-run adds the new table part");
			SinglePrintable(SingleBinding(secondReceipt), printableId).GetProperty("table-part-count").GetInt32().Should().Be(2,
				because: "the re-run binds the table part added since the first run");
			PrintableProbeClient.AssertExitCode(tableRead, 0, "the table-part binding must be readable");
			string tableText = PrintableProbeClient.Text(tableRead);
			tableText.Should().Contain($"Id={firstPart}", because: "the first table part stays bound");
			tableText.Should().Contain($"Id={secondPart}", because: "the second table part is bound by the re-run");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("bind-printable refuses a printable that is already bound in another editable probe package, names that package, and changes neither package.")]
	[AllureTag(BindToolName)]
	[AllureName("bind-printable refuses a printable bound in another editable package")]
	public async Task BindPrintable_Should_Refuse_A_Printable_Bound_In_Another_Editable_Package() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid printableId = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			string owner = await client.CreateProbePackageAsync(ledger, $"{suffix}A", token);
			string other = await client.CreateProbePackageAsync(ledger, $"{suffix}B", token);
			await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token);
			ledger.Printables.Add(printableId);
			await client.UploadTemplateAsync(printableId, PrintableProbeClient.CopyTemplate(ledger, suffix), token);
			(CommandExecutionEnvelope ownerRun, _) = await client.BindAsync(owner, [printableId], token);
			PrintableProbeClient.AssertExitCode(ownerRun, 0, "the printable must first be bound in the owner package");
			string? ownerModifiedOn = await client.ReadBindingModifiedOnAsync(owner, ReportBinding, token);

			// Act
			(CommandExecutionEnvelope refused, JsonElement? receipt) = await client.BindAsync(other, [printableId], token);

			// Assert
			PrintableProbeClient.AssertExitCode(refused, 1, "clio never moves a row between editable packages");
			receipt.Should().BeNull(because: "a refused call returns no receipt");
			string text = PrintableProbeClient.Text(refused);
			text.Should().Contain($"is already bound in package '{owner}'", because: "the refusal names the package that holds the row");
			text.Should().Contain("Nothing was changed.", because: "the refusal comes before any save");
			(await client.ReadBindingNamesAsync(other, token)).Should().BeEmpty(
				because: "the refused package gets no binding");
			ownerModifiedOn.Should().NotBeNull(because: "the owner package holds the report binding");
			(await client.ReadBindingModifiedOnAsync(owner, ReportBinding, token)).Should().Be(ownerModifiedOn,
				because: "the owner package's binding is not saved again");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("bind-printable refuses a probe printable whose MacrosSettings references an own column of Contact that only a package outside the probe package's dependencies defines; the refusal names the column and that package, and no binding is created.")]
	[AllureTag(BindToolName)]
	[AllureTag(SchemaPropertiesToolName)]
	[AllureName("bind-printable refuses a field whose defining package is outside the dependencies")]
	public async Task BindPrintable_Should_Refuse_A_Column_Outside_The_Dependencies() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid printableId = Guid.NewGuid();
		try {
			OutsideColumn column = await FindOutsideColumnAsync(client, token);
			TestContext.Out.WriteLine($"TC-I-08 column on '{client.EnvironmentName}': Contact.{column.Name} ({column.UId}), "
				+ $"defined in '{column.Package}'.");
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			string macrosSettings = JsonSerializer.Serialize(new[] {
				new Dictionary<string, object?> { ["caption"] = column.Name, ["metaPath"] = column.UId.ToString() }
			});
			await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token,
				macrosSettings);
			ledger.Printables.Add(printableId);
			await client.UploadTemplateAsync(printableId, PrintableProbeClient.CopyTemplate(ledger, suffix), token);

			// Act
			(CommandExecutionEnvelope refused, _) = await client.BindAsync(packageName, [printableId], token);

			// Assert
			PrintableProbeClient.AssertExitCode(refused, 1, "a field outside the dependencies would not install on a target");
			string text = PrintableProbeClient.Text(refused);
			text.Should().Contain($"column 'Contact.{column.Name}'", because: "the refusal names the column");
			text.Should().Contain($"'{column.Package}'", because: "the refusal names the package that defines the column");
			(await client.ReadBindingNamesAsync(packageName, token)).Should().BeEmpty(
				because: "the column check runs before the first save");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("The removal route: bind-printable binds two probe printables of Contact, delete-data-binding-db removes SysModuleReport_Contact and SysModuleReportTable_Contact, and bind-printable with the id to keep binds only that printable and its table part, while the removed printable still exists live.")]
	[AllureTag(BindToolName)]
	[AllureTag(DeleteBindingToolName)]
	[AllureName("bind-printable drops a printable through delete-data-binding-db and a re-run with the ids to keep")]
	public async Task BindPrintable_Should_Drop_A_Printable_Through_Delete_And_Rebind() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid keepId = Guid.NewGuid();
		Guid dropId = Guid.NewGuid();
		Guid tablePartId = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			await client.CreatePrintableAsync(keepId, $"{PrintableProbeClient.Prefix}{suffix}Keep", contactEntityId, token);
			ledger.Printables.Add(keepId);
			await client.CreatePrintableAsync(dropId, $"{PrintableProbeClient.Prefix}{suffix}Drop", contactEntityId, token);
			ledger.Printables.Add(dropId);
			await client.CreateTablePartAsync(tablePartId, keepId, $"{PrintableProbeClient.Prefix}{suffix}T", token);
			ledger.TableParts.Add(tablePartId);
			string template = PrintableProbeClient.CopyTemplate(ledger, suffix);
			await client.UploadTemplateAsync(keepId, template, token);
			await client.UploadTemplateAsync(dropId, template, token);
			(CommandExecutionEnvelope firstRun, _) = await client.BindAsync(packageName, [keepId, dropId], token);
			PrintableProbeClient.AssertExitCode(firstRun, 0, "the first run binds both probe printables");
			PrintableProbeClient.AssertExitCode(await client.DeleteBindingAsync(packageName, ReportBinding, token), 0,
				$"delete-data-binding-db must remove '{ReportBinding}'");
			PrintableProbeClient.AssertExitCode(await client.DeleteBindingAsync(packageName, TableBinding, token), 0,
				$"delete-data-binding-db must remove '{TableBinding}'");

			// Act
			(CommandExecutionEnvelope secondRun, JsonElement? receipt) = await client.BindAsync(packageName, [keepId], token);

			// Assert
			PrintableProbeClient.AssertExitCode(secondRun, 0, "the re-run with the id to keep binds it into new bindings");
			JsonElement binding = SingleBinding(receipt);
			binding.GetProperty("report-binding").GetString().Should().Be(ReportBinding,
				because: "the report binding is recreated under the product naming convention");
			binding.GetProperty("table-binding").GetString().Should().Be(TableBinding,
				because: "the kept printable's table part is bound again");
			binding.GetProperty("bound-printable-count").GetInt32().Should().Be(1,
				because: "the deleted binding no longer contributes the removed printable");
			SinglePrintable(binding, keepId).GetProperty("table-part-count").GetInt32().Should().Be(1,
				because: "its table part is bound");
			(await client.ReadFirstIdAsync("SysModuleReport", "Id", dropId.ToString(), token)).Should().NotBeNull(
				because: "deleting a binding removes the registration only, never the live printable");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("A re-run of bind-printable for a second probe printable re-saves the binding that already holds the first: the receipt lists the first under carried-printables with the SHA-256 of its template, and printables lists only the second.")]
	[AllureTag(BindToolName)]
	[AllureName("bind-printable lists the printables a re-saved binding already held as carried")]
	public async Task BindPrintable_Should_List_The_Printables_The_Binding_Already_Held() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid firstId = Guid.NewGuid();
		Guid secondId = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			await client.CreatePrintableAsync(firstId, $"{PrintableProbeClient.Prefix}{suffix}A", contactEntityId, token);
			ledger.Printables.Add(firstId);
			await client.CreatePrintableAsync(secondId, $"{PrintableProbeClient.Prefix}{suffix}B", contactEntityId, token);
			ledger.Printables.Add(secondId);
			string firstTemplate = PrintableProbeClient.CopyTemplate(ledger, suffix);
			string secondTemplate = PrintableProbeClient.WriteTemplateVariant(ledger, suffix + "b", "second probe template");
			await client.UploadTemplateAsync(firstId, firstTemplate, token);
			await client.UploadTemplateAsync(secondId, secondTemplate, token);
			(CommandExecutionEnvelope firstRun, _) = await client.BindAsync(packageName, [firstId], token);
			PrintableProbeClient.AssertExitCode(firstRun, 0, "the first run binds the first probe printable");

			// Act
			(CommandExecutionEnvelope secondRun, JsonElement? receipt) = await client.BindAsync(packageName, [secondId], token);

			// Assert
			PrintableProbeClient.AssertExitCode(secondRun, 0, "the second run binds the second probe printable");
			JsonElement binding = SingleBinding(receipt);
			binding.GetProperty("printables").EnumerateArray().Select(printable => printable.GetProperty("id").GetGuid())
				.Should().Equal([secondId], because: "printables lists only the printable this call selected");
			JsonElement[] carried = binding.GetProperty("carried-printables").EnumerateArray().ToArray();
			carried.Should().ContainSingle(because: "the reused binding already held the first printable");
			carried[0].GetProperty("id").GetGuid().Should().Be(firstId, because: "the first printable is carried");
			carried[0].GetProperty("template-sha256").GetString().Should().Be(PrintableProbeClient.Sha256(firstTemplate),
				because: "the receipt reports the hash of the template the binding now stores for the carried printable");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	[Test]
	[Description("create-data-binding-db on SysModuleReport for a probe printable, with a row that names only Id, saves the binding and warns that it does not carry the binary column File, pointing to bind-printable.")]
	[AllureTag(CreateBindingToolName)]
	[AllureName("create-data-binding-db warns about a File column the binding does not carry")]
	public async Task CreateDataBindingDb_Should_Warn_About_The_File_Column_It_Does_Not_Carry() {
		// Arrange
		PrintableProbeClient client = await StartAsync();
		using CancellationTokenSource cancellation = new(CaseTimeout);
		CancellationToken token = cancellation.Token;
		ProbeLedger ledger = new();
		string suffix = Guid.NewGuid().ToString("N")[..8];
		Guid printableId = Guid.NewGuid();
		try {
			string contactEntityId = await client.ReadContactEntityIdAsync(token);
			string packageName = await client.CreateProbePackageAsync(ledger, suffix, token);
			await client.CreatePrintableAsync(printableId, $"{PrintableProbeClient.Prefix}{suffix}", contactEntityId, token);
			ledger.Printables.Add(printableId);

			// Act
			CommandExecutionEnvelope created = await client.CallCommandAsync(CreateBindingToolName,
				new Dictionary<string, object?> {
					["environment-name"] = client.EnvironmentName,
					["package-name"] = packageName,
					["schema-name"] = "SysModuleReport",
					["binding-name"] = ReportBinding,
					["rows"] = $"[{{\"values\":{{\"Id\":\"{printableId}\"}}}}]"
				}, token);

			// Assert
			PrintableProbeClient.AssertExitCode(created, 0, "a binding without the File column is still saved");
			PrintableProbeClient.Text(created).Should().Contain("does not carry binary column 'File'",
					because: "the caller learns before export that the package ships no template")
				.And.Contain("bind-printable", because: "on SysModuleReport the warning points to the printable route");
		} finally {
			await client.CleanupAsync(ledger);
		}
	}

	#region Helpers

	private async Task<PrintableProbeClient> StartAsync() {
		PrintableProbeClient client = await PrintableProbeClient.StartAsync(Session, "bind-printable E2E", sweep: !_swept);
		_swept = true;
		return client;
	}

	private static JsonElement SingleBinding(JsonElement? receipt) {
		receipt.Should().NotBeNull(because: "a successful run returns the receipt");
		JsonElement[] bindings = receipt!.Value.GetProperty("bindings").EnumerateArray().ToArray();
		bindings.Should().ContainSingle(because: "every probe printable is on Contact, so one entity is bound");
		return bindings[0];
	}

	private static JsonElement SinglePrintable(JsonElement binding, Guid printableId) {
		JsonElement[] printables = binding.GetProperty("printables").EnumerateArray()
			.Where(printable => printable.GetProperty("id").GetGuid() == printableId).ToArray();
		printables.Should().ContainSingle(because: "the receipt lists the bound printable once");
		return printables[0];
	}

	/// <summary>An own column of <c>Contact</c> that only a package outside the probe's dependencies defines.</summary>
	private sealed record OutsideColumn(string Name, Guid UId, string Package);

	/// <summary>
	/// Finds the column the TC-I-08 case references: an own column of a <c>Contact</c> layer whose package is outside
	/// the dependency closure of <see cref="ProbeDependency"/>, that no layer inside the closure also adds. Ignores the
	/// case when the stand has none.
	/// </summary>
	private async Task<OutsideColumn> FindOutsideColumnAsync(PrintableProbeClient client, CancellationToken token) {
		string? rootId = await client.ReadPackageIdAsync(ProbeDependency, token);
		rootId.Should().NotBeNull(because: $"the sandbox has the {ProbeDependency} package");
		HashSet<string> closure = new(StringComparer.OrdinalIgnoreCase) { rootId! };
		Queue<string> frontier = new([rootId!]);
		while (frontier.Count > 0) {
			string packageId = frontier.Dequeue();
			JsonElement dependencies = await client.ReadRowsAsync("SysPackageDependency", ["DependOnPackageId"],
				PrintableProbeClient.Where("SysPackage/Id", "eq", packageId), token);
			foreach (JsonElement dependency in dependencies.EnumerateArray()) {
				string? dependOn = dependency.GetProperty("DependOnPackageId").GetString();
				if (dependOn is not null && closure.Add(dependOn)) {
					frontier.Enqueue(dependOn);
				}
			}
		}
		JsonElement layers = await client.ReadRowsAsync("SysSchema", ["SysPackageId"],
			PrintableProbeClient.WhereAll(("Name", "eq", "Contact"), ("ManagerName", "eq", "EntitySchemaManager")), token);
		List<(string Package, bool Inside, List<JsonElement> Columns)> layerColumns = [];
		foreach (string packageId in layers.EnumerateArray().Select(layer => layer.GetProperty("SysPackageId").GetString()!)
					.Distinct(StringComparer.OrdinalIgnoreCase)) {
			JsonElement package = await client.ReadRowsAsync("SysPackage", ["Name"],
				PrintableProbeClient.Where("Id", "eq", packageId), token, top: 1);
			string packageName = package[0].GetProperty("Name").GetString()!;
			CallToolResult properties = await client.CallAsync(SchemaPropertiesToolName, new Dictionary<string, object?> {
				["environment-name"] = client.EnvironmentName,
				["schema-name"] = "Contact",
				["package-name"] = packageName
			}, token);
			JsonElement info = PrintableProbeClient.Structured(properties);
			properties.IsError.Should().NotBeTrue(
				because: $"the layer of Contact in '{packageName}' must be readable, or a column could be misattributed. Content: {info}");
			bool hasColumns = info.ValueKind == JsonValueKind.Object
				&& info.TryGetProperty("columns", out JsonElement columns) && columns.ValueKind == JsonValueKind.Array;
			hasColumns.Should().BeTrue(because: $"the layer read of '{packageName}' lists its columns. Content: {info}");
			List<JsonElement> own = info.GetProperty("columns").EnumerateArray()
				.Where(column => column.GetProperty("source").GetString() == "own")
				.Select(column => column.Clone())
				.ToList();
			layerColumns.Add((packageName, closure.Contains(packageId), own));
		}
		HashSet<string> insideNames = layerColumns.Where(layer => layer.Inside)
			.SelectMany(layer => layer.Columns.Select(column => column.GetProperty("name").GetString()!))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		OutsideColumn? found = layerColumns.Where(layer => !layer.Inside)
			.OrderBy(layer => layer.Package, StringComparer.Ordinal)
			.SelectMany(layer => layer.Columns
				.Where(column => !insideNames.Contains(column.GetProperty("name").GetString()!)
					&& (!column.TryGetProperty("reference-schema-name", out JsonElement reference)
						|| reference.ValueKind != JsonValueKind.String))
				.OrderBy(column => column.GetProperty("name").GetString(), StringComparer.Ordinal)
				.Select(column => new OutsideColumn(column.GetProperty("name").GetString()!,
					column.GetProperty("u-id").GetGuid(), layer.Package)))
			.FirstOrDefault();
		if (found is null) {
			Assert.Ignore($"Every column of Contact on '{client.EnvironmentName}' is defined inside the dependencies of "
				+ $"{ProbeDependency}, so the case has no column to reference.");
		}
		return found!;
	}

	#endregion
}
