using System.Linq;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>ENG-108501: the CLI adapter of delete-sys-setting and its console confirmation.</summary>
[TestFixture]
[Property("Module", "Command")]
internal sealed class DeleteSysSettingCommandTests : BaseCommandTests<DeleteSysSettingOptions> {

	private const string Code = "UsrDeliveryMode";
	private const string Checksum = "sha256:abc";

	private ISysSettingDeletion _deletion;
	private IInteractiveConsole _console;
	private ILogger _logger;
	private DeleteSysSettingCommand _command;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_deletion = Substitute.For<ISysSettingDeletion>();
		_console = Substitute.For<IInteractiveConsole>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(_deletion);
		containerBuilder.AddSingleton(_console);
		containerBuilder.AddSingleton(_logger);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<DeleteSysSettingCommand>();
		_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm != true)).Returns(Preview());
		_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == true))
			.Returns(new SysSettingDeleteResult(true, SysSettingDeleteStatuses.Deleted, Code, Deleted: true));
	}

	[TearDown]
	public override void TearDown() {
		_deletion.ClearReceivedCalls();
		_console.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	[TestCase(true, null)]
	[TestCase(false, Checksum)]
	[TestCase(true, Checksum)]
	[Description("--preview with --confirm or --plan-checksum is refused with exit 1 before any request, so a script never reads a preview as a delete.")]
	public void Execute_ShouldRefuse_WhenPreviewIsCombinedWithConfirmOrChecksum(bool confirm, string checksum) {
		// Arrange
		DeleteSysSettingOptions options = new() {
			Environment = "dev", Code = Code, Preview = true, Confirm = confirm, PlanChecksum = checksum
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the run asked for a delete that a preview never performs");
		_deletion.DidNotReceiveWithAnyArgs().Delete(default);
		_logger.Received(1).WriteLine(Arg.Is<string>(json => json.Contains(SysSettingDeleteStatuses.InvalidRequest)));
	}

	[Test]
	[Description("--preview asks for the plan only and exits 0 when the plan may proceed.")]
	public void Execute_ShouldOnlyPreview_WhenPreviewIsGiven() {
		// Arrange
		DeleteSysSettingOptions options = new() { Environment = "dev", Code = Code, Preview = true };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "a plan that may proceed is not an error");
		_deletion.Received(1).Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == null));
		_deletion.DidNotReceive().Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == true));
	}

	[Test]
	[Description("--preview of a refused or unknown setting exits 1 and never sends a confirmed call.")]
	public void Execute_ShouldExitOne_WhenThePreviewIsRefused() {
		// Arrange
		_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm != true)).Returns(
			new SysSettingDeleteResult(false, SysSettingDeleteStatuses.NotFound, Code, Deleted: false));
		DeleteSysSettingOptions options = new() { Environment = "dev", Code = Code, Preview = true };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "a preview that cannot proceed is an error for a script");
		_deletion.DidNotReceive().Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == true));
	}

	[Test]
	[Description("--confirm with a checksum that no longer matches prints plan-changed and exits 1.")]
	public void Execute_ShouldExitOne_WhenTheConfirmedPlanChanged() {
		// Arrange
		_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == true)).Returns(
			Preview() with { Status = SysSettingDeleteStatuses.PlanChanged, PlanChecksum = "sha256:new" });
		DeleteSysSettingOptions options = new() {
			Environment = "dev", Code = Code, Confirm = true, PlanChecksum = "sha256:saved"
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "nothing was deleted, so a script must not read it as a success");
		_deletion.Received(1).Delete(Arg.Any<DeleteSysSettingArgs>());
	}

	[Test]
	[Description("A non-interactive run without --confirm is refused before any request, with the re-run hint.")]
	public void Execute_ShouldRefuse_WhenNonInteractiveWithoutConfirm() {
		// Arrange
		_console.IsInteractive.Returns(false);
		DeleteSysSettingOptions options = new() { Environment = "dev", Code = Code };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "a destructive command never runs unattended without --confirm");
		_deletion.DidNotReceiveWithAnyArgs().Delete(default);
		_logger.Received(1).WriteError(Arg.Is<string>(text =>
			text.Contains("delete-sys-setting is destructive") && text.Contains("--confirm")));
	}

	[Test]
	[Description("--confirm without a checksum previews, then deletes with the preview's checksum.")]
	public void Execute_ShouldPreviewThenDelete_WhenConfirmIsGivenWithoutChecksum() {
		// Arrange
		DeleteSysSettingOptions options = new() { Environment = "dev", Code = Code, Confirm = true };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the setting was deleted");
		Received.InOrder(() => {
			_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == null));
			_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == true && args.PlanChecksum == Checksum));
		});
		_console.DidNotReceiveWithAnyArgs().Prompt(default);
	}

	[Test]
	[Description("--confirm with --plan-checksum deletes in one call, so a script can bind the delete to a preview it saved.")]
	public void Execute_ShouldDeleteInOneCall_WhenConfirmAndChecksumAreGiven() {
		// Arrange
		DeleteSysSettingOptions options = new() {
			Environment = "dev", Code = Code, Confirm = true, PlanChecksum = "sha256:saved"
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the setting was deleted");
		_deletion.Received(1).Delete(Arg.Any<DeleteSysSettingArgs>());
		_deletion.Received(1).Delete(Arg.Is<DeleteSysSettingArgs>(args => args.PlanChecksum == "sha256:saved"));
	}

	[Test]
	[Description("An interactive run that the user declines writes nothing and exits 0.")]
	public void Execute_ShouldNotDelete_WhenTheUserDeclines() {
		// Arrange
		_console.IsInteractive.Returns(true);
		_console.Prompt(default).ReturnsForAnyArgs(false);
		DeleteSysSettingOptions options = new() { Environment = "dev", Code = Code };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "a declined prompt is the user's choice, not a failure");
		_logger.Received(1).WriteWarning(Arg.Is<string>(m => m.StartsWith("About to change system settings: ")));
		_logger.Received(1).WriteInfo("Sys-setting delete cancelled.");
		_deletion.DidNotReceive().Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == true));
	}

	[Test]
	[Description("A refused plan is printed and exits 1 without a prompt or a confirmed call.")]
	public void Execute_ShouldStop_WhenThePlanIsRefused() {
		// Arrange
		_console.IsInteractive.Returns(true);
		_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm != true)).Returns(
			new SysSettingDeleteResult(false, SysSettingDeleteStatuses.BoundInPackage, Code, Deleted: false));
		DeleteSysSettingOptions options = new() { Environment = "dev", Code = Code };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the delete was refused");
		_console.DidNotReceiveWithAnyArgs().Prompt(default);
		_deletion.DidNotReceive().Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm == true));
	}

	[Test]
	[Description("With --keep-package-bindings an interactive run asks about the kept bindings apart from the delete itself.")]
	public void Execute_ShouldAskTwice_WhenBindingsAreKept() {
		// Arrange
		_console.IsInteractive.Returns(true);
		_console.Prompt(default).ReturnsForAnyArgs(true);
		_deletion.Delete(Arg.Is<DeleteSysSettingArgs>(args => args.Confirm != true)).Returns(Preview() with {
			Bindings = [
				new SysSettingDeleteBindingView("UsrPkg", true, "Customer", 0, false, "SysSettings_" + Code,
					"SysSettings", SysSettingDeleteMatchKinds.Code, 1, [])
			]
		});
		DeleteSysSettingOptions options = new() { Environment = "dev", Code = Code, KeepPackageBindings = true };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the user agreed to both");
		_console.ReceivedWithAnyArgs(2).Prompt(default);
		_deletion.Received(1).Delete(Arg.Is<DeleteSysSettingArgs>(args =>
			args.Confirm == true && args.KeepPackageBindings == true));
	}

	private static SysSettingDeleteResult Preview() =>
		new(false, SysSettingDeleteStatuses.NeedsUserConfirmation, Code, Deleted: false, PlanChecksum: Checksum,
			Setting: new SysSettingDeleteSettingView(System.Guid.NewGuid(), "Delivery mode", "Text", true, false, false,
				"Courier"),
			Values: new SysSettingDeleteValuesView(true, 0, 0, [], false), Bindings: [], Warnings: []);
}
