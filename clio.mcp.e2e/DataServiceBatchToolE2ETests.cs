using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>Real-process discovery, validation and explicitly opted-in lab writes.</summary>
[TestFixture, AllureNUnit, NonParallelizable]
[AllureFeature(DataServiceBatchTool.ToolName)]
public sealed class DataServiceBatchToolE2ETests : McpContractFixtureBase {
	[Test, Category("McpE2E.NoEnvironment")]
	[Description("Native batching is discoverable as destructive and rejects malformed UUIDs before environment access.")]
	public async Task Discovery_ShouldExposeDestructiveTool_AndRejectMalformedUuid() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		// Act
		var index = await context.Session.GetToolContractIndexAsync(context.CancellationTokenSource.Token);
		var contractCall = await context.Session.CallToolAsync(ToolContractGetTool.ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> { ["tool-names"] = new[] { DataServiceBatchTool.ToolName } } }, context.CancellationTokenSource.Token);
		var contract = EntitySchemaStructuredResultParser.Extract<ToolContractGetResponse>(contractCall).Tools!.Single();
		var result = await context.Session.CallToolAsync(DataServiceBatchTool.ToolName,
			new Dictionary<string, object?> { ["args"] = new Dictionary<string, object?> { ["environment-name"] = "unused", ["operations"] = new[] {
				new Dictionary<string, object?> { ["operation"] = "delete", ["schema-name"] = "Contact", ["record-id"] = "invalid" }
			}} }, context.CancellationTokenSource.Token);
		// Assert
		contract.PreferredFlow.Tools.Should().Contain(ClioRunTool.ToolName, because: "live discovery must prefer the canonical executor");
		contract.InputSchema.Properties.Single(field => field.Name == "operations").Description.Should().Contain("data-value-type:",
			because: "live discovery must explain typed nested values");
		contract.InputSchema.Properties.Single(field => field.Name == "operations").Items!.Value.GetProperty("additionalProperties")
			.GetBoolean().Should().BeFalse(because: "a caller checks an operation's keys against the live contract");
		index.Should().ContainSingle(item => item.Name == DataServiceBatchTool.ToolName, because: "batch writes must be discoverable")
			.Which.Destructive.Should().BeTrue(because: "the native request can change records");
		result.IsError.Should().BeTrue(because: "malformed targeting must fail before a write");
		string.Join(" ", result.Content.OfType<TextContentBlock>().Select(block => block.Text)).Should().Contain("invalid-parameter-type: argument 'operations'",
			because: "UUID binding must reject the operation before environment resolution");
	}

	[Test, Category("McpE2E.NoEnvironment")]
	[Description("Columns put next to values in the fourth of five operations refuse the whole batch by name before environment access.")]
	public async Task Execute_ShouldRefuseTheWholeBatch_WhenColumnsStandNextToValues() {
		// Arrange
		await using var context = Arrange(TimeSpan.FromMinutes(3));
		Dictionary<string, object?> Column(int type, object value) => new() { ["data-value-type"] = type, ["value"] = value };
		object[] operations = Enumerable.Range(0, 5).Select(index => {
			Dictionary<string, object?> operation = new() {
				["operation"] = "insert", ["schema-name"] = "Product", ["record-id"] = Guid.NewGuid(),
				["values"] = new Dictionary<string, object?> { ["Name"] = Column(1, $"Sample {index}") }
			};
			if (index == 3) {
				operation["Currency"] = Column(10, Guid.NewGuid());
				operation["Price"] = Column(6, 4711);
				operation["Type"] = Column(10, Guid.NewGuid());
			}
			return (object)operation;
		}).ToArray();
		// Act
		CallToolResult result = await context.Session.CallToolAsync(DataServiceBatchTool.ToolName, new Dictionary<string, object?> {
			["args"] = new Dictionary<string, object?> { ["environment-name"] = "unused", ["operations"] = operations }
		}, context.CancellationTokenSource.Token);
		// Assert
		string text = string.Join(" ", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
		result.IsError.Should().BeTrue(because: "columns outside values would be lost");
		text.Should().ContainAll(["operations[3]", "'Currency'", "'Price'", "'Type'"], because: "the caller must learn what to move and where it stands");
		text.Should().NotContain("4711", because: "a message must not repeat the record data");
	}

	[Test, Category("McpE2E.Manual")]
	[Description("An explicit disposable Contact receives two updates around an intentional invalid-column failure in one native batch.")]
	public async Task Execute_ShouldPreserveMixedOutcomes_WhenLabContactIsExplicit() {
		// Arrange
		var settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		if (!Guid.TryParse(Environment.GetEnvironmentVariable("CLIO_BATCH_TEST_CONTACT_ID"), out Guid contactId)) {
			Assert.Ignore("Set CLIO_BATCH_TEST_CONTACT_ID to an owned disposable Contact. This test changes its Name.");
			return;
		}
		using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
		var operations = new[] { "Name", "UsrMissingBatchTestColumn", "Name" }.Select((column, index) =>
			new Dictionary<string, object?> {
				["operation"] = "update", ["schema-name"] = "Contact", ["record-id"] = contactId,
				["values"] = new Dictionary<string, object?> { [column] = new Dictionary<string, object?> {
					["data-value-type"] = 1, ["value"] = $"Batch MCP test {index}"
				}}
			}).ToArray();
		// Act
		var call = await Session.CallToolAsync(DataServiceBatchTool.ToolName, new Dictionary<string, object?> {
			["args"] = new Dictionary<string, object?> { ["environment-name"] = settings.Sandbox.EnvironmentName, ["operations"] = operations }
		}, timeout.Token);
		var result = EntitySchemaStructuredResultParser.Extract<DataServiceBatchResult>(call);
		// Assert
		call.IsError.Should().NotBeTrue(because: "partial native failures use structured outcomes");
		result.Items.Select(item => item.State).Should().Equal(new[] { "completed", "failed", "completed" },
			because: "native continuation must preserve both successful neighbors");
		result.UnknownCount.Should().Be(0, because: "the native service must correlate all three lab results");
		result.Items[1].Diagnostic.SideEffect.Should().Be("unknown", because: "failure must not claim that no side effects occurred");
		result.Items[1].Diagnostic.Entity.Should().Be("Contact", because: "the failed operation needs explicit entity context");
		result.Items[1].Error.Should().Contain("UsrMissingBatchTestColumn", because: "the actual platform validation message must identify the rejected column");
		result.Items.Where(item => item.State == "completed").Should().OnlyContain(item => item.RowsAffected == 1,
			because: "both updates must target the selected existing lab contact");
	}

	[Test, Category("McpE2E.Sandbox")]
	[Description("60 light inserts go as three parts of 20 and all complete in input order; a 60-row delete batch then removes them.")]
	public async Task Execute_ShouldWriteSixtyRowsInParts_OnTheSandbox() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run execute-dataservice-batch against the sandbox stand.");
		}
		string environmentName = await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(settings,
			$"The batch parts MCP E2E requires the configured sandbox environment '{settings.Sandbox.EnvironmentName}' to be set and reachable.");
		await using var arrange = Arrange(TimeSpan.FromMinutes(5));
		string marker = $"clio-e2e-batch-{Guid.NewGuid():N}";
		Guid[] ids = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid()).ToArray();
		object[] inserts = ids.Select((id, index) => (object)new Dictionary<string, object?> {
			["operation"] = "insert", ["schema-name"] = "City", ["record-id"] = id,
			["values"] = new Dictionary<string, object?> {
				["Name"] = new Dictionary<string, object?> { ["data-value-type"] = 1, ["value"] = $"{marker}-{index}" }
			}
		}).ToArray();
		CallToolResult? cleanup = null;
		try {
			// Act
			CallToolResult call = await arrange.Session.CallToolAsync(DataServiceBatchTool.ToolName, new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["environment-name"] = environmentName, ["operations"] = inserts }
			}, arrange.CancellationTokenSource.Token);
			DataServiceBatchResult result = EntitySchemaStructuredResultParser.Extract<DataServiceBatchResult>(call);

			// Assert
			call.IsError.Should().NotBeTrue(because: "a light 60-row insert fits the parts and the budget");
			result.CompletedCount.Should().Be(60, because: $"every light insert must be acknowledged: {result.Items.FirstOrDefault(item => item.State != "completed")?.Error}");
			result.Items.Select(item => item.RecordId).Should().Equal(ids, because: "outcomes stay correlated with the input across parts");
		} finally {
			object[] deletes = ids.Select(id => (object)new Dictionary<string, object?> {
				["operation"] = "delete", ["schema-name"] = "City", ["record-id"] = id
			}).ToArray();
			// No assertion here: one thrown in finally would hide the failure of the call under test.
			cleanup = await arrange.Session.CallToolAsync(DataServiceBatchTool.ToolName, new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> { ["environment-name"] = environmentName, ["operations"] = deletes }
			}, arrange.CancellationTokenSource.Token);
		}
		cleanup!.IsError.Should().NotBeTrue(because: "the cleanup call itself must succeed before its count is read");
		DataServiceBatchResult deleted = EntitySchemaStructuredResultParser.Extract<DataServiceBatchResult>(cleanup);
		deleted.CompletedCount.Should().Be(60,
			because: $"the cleanup must delete every test City it inserted: {deleted.Items.FirstOrDefault(item => item.State != "completed")?.Error}");
	}
}
