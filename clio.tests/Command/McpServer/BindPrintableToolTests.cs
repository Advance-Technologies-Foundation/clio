using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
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
public sealed class BindPrintableToolTests : BaseClioModuleTests {
	private const string PrintableId = "0a1b2c3d-0000-4000-8000-000000000001";
	private const string SecondPrintableId = "0a1b2c3d-0000-4000-8000-000000000002";

	private IPrintableBinder _binder;
	private IToolCommandResolver _resolver;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		_binder = Substitute.For<IPrintableBinder>();
		_resolver = Substitute.For<IToolCommandResolver>();
		services.AddSingleton(_binder);
		services.AddSingleton(_resolver);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_resolver.Resolve<BindPrintableCommand>(Arg.Any<EnvironmentOptions>())
			.Returns(Container.GetRequiredService<BindPrintableCommand>());
		_resolver.Resolve<IRequiredPackageChecker>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<IRequiredPackageChecker>());
		_binder.Bind(Arg.Any<BindPrintableRequest>(), Arg.Any<CancellationToken>()).Returns(Receipt());
	}

	[TearDown]
	public override void TearDown() {
		_binder.ClearReceivedCalls();
		_resolver.ClearReceivedCalls();
		base.TearDown();
	}

	private static PrintableBindingReceipt Receipt() => new("UsrTarget",
		[new EntityPrintableBinding("Contact", "SysModuleReport_Contact", null,
			[new BoundPrintable(Guid.Parse(PrintableId), "Contact card", 0, "ab12")], 1, "2025-12-09T10:00:00Z", null)],
		[], [], []);

	private BindPrintableTool Tool() => new(Container.GetRequiredService<ILogger>(), _resolver);

	private IEnumerable<EnvironmentOptions> ResolvedOptions() =>
		_resolver.ReceivedCalls().Where(call => call.GetMethodInfo().Name == "Resolve")
			.SelectMany(call => call.GetArguments()).OfType<EnvironmentOptions>();

	private void AssertNothingResolved() {
		_resolver.ReceivedCalls().Should().BeEmpty(because: "a refused call resolves nothing");
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default);
	}

	[Test]
	[Description("bind-printable advertises ReadOnly=false, Destructive=true, Idempotent=true and OpenWorld=false, runs in process with no worker budget and is long-tail.")]
	public void BindPrintableTool_Should_Advertise_The_Adr_Flags() {
		// Arrange
		MethodInfo method = typeof(BindPrintableTool).GetMethod(nameof(BindPrintableTool.Bind))!;

		// Act
		McpServerToolAttribute attribute = method.GetCustomAttribute<McpServerToolAttribute>()!;

		// Assert
		attribute.Name.Should().Be(BindPrintableTool.ToolName, because: "the shared constant names the tool");
		BindPrintableTool.ToolName.Should().Be("bind-printable", because: "the tool name matches the CLI verb");
		attribute.ReadOnly.Should().BeFalse(because: "the tool writes bindings into a package");
		attribute.Destructive.Should().BeTrue(because: "a reused binding is reset and re-snapshotted");
		attribute.Idempotent.Should().BeTrue(because: "a re-run with the same ids leaves the same bindings");
		attribute.OpenWorld.Should().BeFalse(because: "the tool talks only to the registered environment");
		McpToolExecutionAttribute execution = method.GetCustomAttribute<McpToolExecutionAttribute>();
		execution.Should().NotBeNull(because: "every tool declares its execution placement");
		execution!.Location.Should().Be(McpToolExecutionLocation.InProcess,
			because: "a call runs for minutes, longer than a worker budget, and a killed worker leaves a half-bound package");
		execution.BudgetPolicy.Should().Be(McpToolBudgetPolicy.None, because: "an in-process tool has no worker budget");
		McpCoreToolProfile.CoreToolTypes.Should().NotContain(typeof(BindPrintableTool), because: "the tool is long-tail, reached through clio-run");
	}

	[Test]
	[Description("A successful call resolves the command for the requested environment and maps the printable-id array to PrintableIds.")]
	public void Bind_Should_Map_The_Arguments_Through_The_Resolver() {
		// Arrange
		BindPrintableArgs args = new("requested-env", "UsrTarget", [PrintableId, SecondPrintableId]);

		// Act
		BindPrintableResult result = Tool().Bind(args);

		// Assert
		result.ExitCode.Should().Be(0, because: "the binder completed");
		result.Receipt.Should().BeEquivalentTo(Receipt(), because: "the receipt is returned as the result");
		ResolvedOptions().Should().OnlyContain(options => options.Environment == "requested-env",
			because: "the command is resolved for this call's environment");
		ResolvedOptions().OfType<BindPrintableOptions>().Should().ContainSingle(because: "the command is resolved once")
			.Which.PrintableIds.Should().Equal([PrintableId, SecondPrintableId], because: "the array maps to the option list");
		_binder.Received(1).Bind(Arg.Is<BindPrintableRequest>(request => request.PackageName == "UsrTarget"
				&& request.PrintableIds.SequenceEqual(new[] { PrintableId, SecondPrintableId }) && request.EntityName == null),
			Arg.Any<CancellationToken>());
	}

	[Test]
	[Description("Entity mode maps entity-name to EntityName with no ids.")]
	public void Bind_Should_Map_The_Entity_Name() {
		// Arrange
		BindPrintableArgs args = new("env", "UsrTarget", EntityName: "Contact");

		// Act
		BindPrintableResult result = Tool().Bind(args);

		// Assert
		result.ExitCode.Should().Be(0, because: "the binder completed");
		_binder.Received(1).Bind(Arg.Is<BindPrintableRequest>(request => request.EntityName == "Contact"
			&& request.PrintableIds.Count == 0), Arg.Any<CancellationToken>());
	}

	[TestCase("environmentName", "'environmentName' -> 'environment-name'")]
	[TestCase("package", "Valid: environment-name, package-name, printable-id, entity-name")]
	[TestCase("printableIds", "Valid: environment-name, package-name, printable-id, entity-name")]
	[Description("A legacy argument is refused with its rename, and an unknown one with the valid names, before any resolution.")]
	public void Bind_Should_Refuse_An_Unknown_Argument(string key, string expected) {
		// Arrange
		Dictionary<string, JsonElement> extra = new() { [key] = JsonDocument.Parse("\"x\"").RootElement };
		BindPrintableArgs args = new("env", "UsrTarget", [PrintableId]) { ExtensionData = extra };

		// Act
		BindPrintableResult result = Tool().Bind(args);

		// Assert
		result.ExitCode.Should().Be(1, because: "an unknown argument is refused");
		result.Output.Single().Value.ToString().Should().Contain(expected,
			because: "the refusal names the rename or lists the valid names");
		AssertNothingResolved();
	}

	[TestCase(null, "UsrTarget")]
	[TestCase(" ", "UsrTarget")]
	[TestCase("env", null)]
	[TestCase("env", "")]
	[Description("A missing environment or package is refused before any resolution.")]
	public void Bind_Should_Refuse_A_Missing_Environment_Or_Package(string environment, string package) {
		// Arrange
		BindPrintableArgs args = new(environment, package, [PrintableId]);

		// Act
		BindPrintableResult result = Tool().Bind(args);

		// Assert
		result.ExitCode.Should().Be(1, because: "both are required");
		result.Output.Single().Value.ToString().Should().Contain("environment-name and package-name are required",
			because: "the refusal names the required arguments");
		AssertNothingResolved();
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("Both or neither of printable-id and entity-name is refused before any resolution.")]
	public void Bind_Should_Require_Exactly_One_Selection(bool both) {
		// Arrange
		BindPrintableArgs args = both
			? new BindPrintableArgs("env", "UsrTarget", [PrintableId], "Contact")
			: new BindPrintableArgs("env", "UsrTarget", [], " ");

		// Act
		BindPrintableResult result = Tool().Bind(args);

		// Assert
		result.ExitCode.Should().Be(1, because: "the two selections are exclusive and one is required");
		result.Output.Single().Value.ToString().Should().Contain("exactly one of them", because: "the refusal names the rule");
		AssertNothingResolved();
	}

	[Test]
	[Description("A refusal from the binder is returned as a redacted failure result, never as an exception.")]
	public void Bind_Should_Return_A_Binder_Refusal_As_A_Redacted_Failure() {
		// Arrange
		_binder.Bind(Arg.Any<BindPrintableRequest>(), Arg.Any<CancellationToken>())
			.Returns(_ => throw new PrintableBindingException("Package 'UsrTarget' is not editable: password=hunter2. Nothing was changed."));

		// Act
		BindPrintableResult result = Tool().Bind(new BindPrintableArgs("env", "UsrTarget", [PrintableId]));

		// Assert
		result.ExitCode.Should().Be(1, because: "the refusal is reported in the result");
		result.Receipt.Should().BeNull(because: "nothing was saved");
		string text = result.Output.Single().Value.ToString();
		text.Should().Contain("is not editable", because: "the refusal message is returned");
		text.Should().NotContain("hunter2", because: "secrets are redacted at the MCP boundary");
	}
}
