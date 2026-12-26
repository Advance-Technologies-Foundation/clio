using System;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ClearExtensions;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class SetBusinessProcessEnabledCommandTests : BaseCommandTests<SetBusinessProcessEnabledOptions> {

	private static readonly Guid UId = Guid.Parse("22222222-2222-4222-8222-222222222222");
	private readonly IProcessEnabledService _service = Substitute.For<IProcessEnabledService>();
	private readonly ILogger _logger = Substitute.For<ILogger>();
	private SetBusinessProcessEnabledCommand _sut;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		containerBuilder.AddSingleton(_service);
		containerBuilder.AddSingleton(_logger);
	}

	public override void Setup() {
		base.Setup();
		_sut = Container.GetRequiredService<SetBusinessProcessEnabledCommand>();
	}

	public override void TearDown() {
		_service.ClearSubstitute();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	[TestCase(false, true, "is now disabled, with all its versions*as a sub-process still runs it, and running instances continue")]
	[TestCase(true, true, "is now enabled, with all its versions*start timers of its active version are scheduled")]
	[TestCase(false, false, "is already disabled. Nothing was changed")]
	[Description("The output names the state and what it means, or says that nothing was changed.")]
	public void Execute_ShouldReportTheState_WhenTheServiceConfirmsIt(bool enabled, bool changed, string expected) {
		// Arrange
		_service.SetEnabled(new ProcessIdentity("UsrOrder", null, null), enabled)
			.Returns(new ProcessEnabledResult("UsrOrder", UId, changed));
		string output = null;
		_logger.WriteInfo(Arg.Do<string>(text => output = text));

		// Act
		int exitCode = _sut.Execute(new SetBusinessProcessEnabledOptions { ProcessName = "UsrOrder", Enabled = enabled });

		// Assert
		exitCode.Should().Be(0, because: "the process is in the requested state");
		output.Should().Match($"*'UsrOrder'*{expected}*", because: "the caller learns what the switch did");
	}

	[Test]
	[Description("A process named by its schema UId reaches the service as that UId.")]
	public void Execute_ShouldPassTheUId_WhenTheProcessIsNamedByIt() {
		// Arrange
		_service.SetEnabled(new ProcessIdentity(null, UId.ToString(), null), true)
			.Returns(new ProcessEnabledResult("UsrOrder", UId, true));

		// Act
		int exitCode = _sut.Execute(new SetBusinessProcessEnabledOptions { ProcessUid = UId.ToString(), Enabled = true });

		// Assert
		exitCode.Should().Be(0, because: "the service answers only for this exact UId");
	}

	[TestCase(null, null, true, "Give process-name or process-uid")]
	[TestCase("UsrOrder", "22222222-2222-4222-8222-222222222222", true, "only one of")]
	[TestCase("UsrOrder", null, null, "enabled is required")]
	[Description("An incomplete or ambiguous request is refused before the environment is touched.")]
	public void Execute_ShouldRefuse_WhenTheRequestIsNotUsable(string name, string uid, bool? enabled, string expected) {
		// Act
		int exitCode = _sut.Execute(new SetBusinessProcessEnabledOptions {
			ProcessName = name, ProcessUid = uid, Enabled = enabled
		});

		// Assert
		exitCode.Should().Be(1, because: "clio must not guess the process or the state");
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains(expected)));
		_service.ReceivedCalls().Should().BeEmpty(because: "nothing is sent for an unusable request");
	}

	[Test]
	[Description("A failure of the operation and a failed first read both end with exit code 1 and their reason.")]
	public void Execute_ShouldFail_WhenTheServiceThrows() {
		// Arrange
		_service.SetEnabled(default, default).ThrowsForAnyArgs(
			_ => new ProcessEnabledException("not confirmed"));
		SetBusinessProcessEnabledOptions options = new() { ProcessUid = UId.ToString(), Enabled = false };

		// Act
		int refused = _sut.Execute(options);
		_service.ClearSubstitute();
		_service.SetEnabled(default, default).ThrowsForAnyArgs(_ => new InvalidOperationException("offline"));
		int unreadable = _sut.Execute(options);

		// Assert
		(refused, unreadable).Should().Be((1, 1), because: "the requested state was not reached");
		_logger.Received(1).WriteError("not confirmed");
		_logger.Received(1).WriteError(Arg.Is<string>(text =>
			text.Contains("nothing was changed") && text.Contains("offline")));
	}

	[TestCase("true", true)]
	[TestCase("false", false)]
	[Description("--enabled takes an explicit value, so false on the command line is not read as a set switch.")]
	public void Parse_ShouldReadTheValue_WhenEnabledIsGiven(string value, bool expected) {
		// Act
		SetBusinessProcessEnabledOptions options = Parser.Default.ParseArguments<SetBusinessProcessEnabledOptions>(
			["--process-name", "UsrOrder", "--enabled", value]).MapResult(parsed => parsed, _ => null);

		// Assert
		options!.Enabled.Should().Be(expected, because: "the two directions must not be confused");
	}
}
