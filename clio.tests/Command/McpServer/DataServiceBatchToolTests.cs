using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Tests.Package;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The tool hands the batch service what the budget needs: the time already spent before the batch starts (the
/// tenant-lock wait included), the caller's cancellation token and a progress reporter.
/// </summary>
// NonParallelizable: the test swaps substitutes into McpToolExecutionLock's process-global facade.
[NonParallelizable]
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class DataServiceBatchToolTests {
	private const string TenantKey = "https://tenant-under-test.creatio.com|batch-author";
	private static readonly TimeSpan LockWait = TimeSpan.FromMilliseconds(300);

	[TearDown]
	public void TearDown() {
		McpToolExecutionLock.Configure(
			TenantExecutionLockProvider.Shared,
			new SessionContainerCache(SessionContainerCacheDefaults.IdleTtl, SessionContainerCacheDefaults.MaxSessions));
	}

	[Test]
	[Description("A key an operation does not take is refused before the environment is resolved, so a malformed batch takes no lock and reaches no site.")]
	public async Task Execute_ShouldRefuseAnUnknownOperationKey_BeforeResolvingTheEnvironment() {
		// Arrange
		IDataServiceBatchService service = Substitute.For<IDataServiceBatchService>();
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		DataServiceBatchTool tool = new(new DataServiceBatchCommand(service, Substitute.For<IFileSystem>(), Substitute.For<ILogger>()),
			Substitute.For<ILogger>(), resolver, new ManualTimeProvider());
		DataServiceBatchArgs args = JsonSerializer.Deserialize<DataServiceBatchArgs>("""
			{ "environment-name": "dev", "operations": [
				{ "operation": "delete", "schema-name": "Contact", "record-id": "11111111-1111-1111-1111-111111111111" },
				{ "operation": "update", "schema-name": "Contact", "record-id": "22222222-2222-2222-2222-222222222222",
				  "values": { "Name": { "data-value-type": 1, "value": "Sample" } }, "Age": { "data-value-type": 4, "value": 4711 } }
			] }
			""", BindingsModule.CreateMcpSerializerOptions());
		// Act
		Func<Task> act = () => tool.Execute(args);
		// Assert
		(await act.Should().ThrowAsync<ArgumentException>(because: "the column next to values would be dropped"))
			.Which.Message.Should().Contain("operations[1] has 'Age'", because: "the caller must find the key to move")
			.And.NotContain("4711", because: "a message must not repeat the record data");
		resolver.ReceivedCalls().Should().BeEmpty(because: "a malformed batch needs no environment");
		service.ReceivedCalls().Should().BeEmpty(because: "nothing of a malformed batch is written");
	}

	[Test]
	[Description("The tenant-lock wait counts against the batch budget, and the caller's token and a progress reporter reach the service.")]
	public async Task Execute_ShouldPassTheLockWaitTokenAndProgress_ToTheBatchService() {
		// Arrange
		IDataServiceBatchService service = Substitute.For<IDataServiceBatchService>();
		Action<string> reporter = null;
		TimeSpan spent = TimeSpan.Zero;
		CancellationToken received = default;
		service.Execute(Arg.Any<IReadOnlyList<DataServiceBatchOperation>>(), Arg.Any<Action<string>>(),
				Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
			.Returns(call => {
				reporter = call.ArgAt<Action<string>>(1);
				spent = call.ArgAt<TimeSpan>(2);
				received = call.ArgAt<CancellationToken>(3);
				return new DataServiceBatchResult(true, 1, 0, 0, [], "advice");
			});
		DataServiceBatchCommand command = new(service, Substitute.For<IFileSystem>(), Substitute.For<ILogger>());
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.GetTenantKey(Arg.Any<EnvironmentOptions>()).Returns(TenantKey);
		resolver.Resolve<DataServiceBatchCommand>(Arg.Any<EnvironmentOptions>()).Returns(command);
		object tenantLock = new();
		ITenantExecutionLockProvider locks = Substitute.For<ITenantExecutionLockProvider>();
		// Another call held the environment: handing out its lock takes 300 ms on the tool's clock.
		ManualTimeProvider clock = new();
		locks.GetLock(Arg.Any<string>()).Returns(_ => { clock.Advance(LockWait); return tenantLock; });
		McpToolExecutionLock.Configure(locks, Substitute.For<ISessionContainerCache>());
		DataServiceBatchTool tool = new(command, Substitute.For<ILogger>(), resolver, clock);
		DataServiceBatchOperation[] operations = [
			new("update", "Lead", Guid.NewGuid(), new() { ["Notes"] = new(1, JsonSerializer.SerializeToElement("x")) })
		];
		using CancellationTokenSource cancel = new();

		// Act
		await tool.Execute(new DataServiceBatchArgs("dev", operations), cancellationToken: cancel.Token);

		// Assert
		spent.Should().Be(LockWait, because: "the wait for the tenant lock comes off the call's budget");
		received.Should().Be(cancel.Token, because: "a cancelled call must stop sending parts");
		reporter.Should().NotBeNull(because: "each part reports its progress");
	}
}
