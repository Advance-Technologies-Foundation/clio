using System;
using System.Text.Json.Nodes;
using System.Linq;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Unit coverage for <see cref="SetActiveProcessVersionCommand.Execute"/>.
/// </summary>
/// <remarks>
/// The body had no fixture at all: the tool tests substitute the command and the service tests bypass it, so
/// nothing executed the identity gate, the load-bearing instance-pinning advisory, the warning relay or the
/// exit-code mapping. On the more dangerous of the two version operations — a rollback whose CLI output is
/// the operator's only feedback — that left the output itself unasserted. Modelled on
/// <c>ModifyBusinessProcessCommandTests</c>, the sibling of the same command family.
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SetActiveProcessVersionCommandTests {

	private const string VersionName = "UsrSampleProcessCustom2";
	private const string VersionUid = "5c58c4c4-134b-4744-9c67-96d9c69c9d55";

	private ISetActiveProcessVersionService _service;
	private IProcessDescriber _describer;
	private ILogger _logger;
	private SetActiveProcessVersionCommand _command;

	[SetUp]
	public void Setup() {
		_service = Substitute.For<ISetActiveProcessVersionService>();
		_logger = Substitute.For<ILogger>();
		// The post-write digest (ENG-103023) reads the process back; a readable process keeps the digest out of
		// the warning channel these tests count.
		_describer = Substitute.For<IProcessDescriber>();
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(new DescribeProcessResult {
				Name = "UsrSampleProcess", SchemaUId = "uid", Elements = [], Flows = [], Parameters = []
			});
		_command = new SetActiveProcessVersionCommand(_service, _describer, _logger);
	}

	[TearDown]
	public void TearDown() {
		_service.ClearReceivedCalls();
		_describer.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
	}

	private static SetActiveProcessVersionOptions ByName() =>
		new() { Environment = "sandbox", VersionName = VersionName };

	private int WarningCount() => _logger.ReceivedCalls()
		.Count(call => call.GetMethodInfo().Name == nameof(ILogger.WriteWarning));

	[Test]
	[Description("Forwards the version identity and reports the version the environment READ BACK, plus the advisory that activation reaches new instances only — the half of 'activated' an agent otherwise assumes wrongly and then reports as a completed rollback.")]
	public void Execute_ShouldReportTheReadBackVersionAndTheInstancePinning_OnSuccess() {
		// Arrange
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>())
			.Returns(new SetActiveProcessVersionResult(VersionName, VersionUid, 0));

		// Act
		int result = _command.Execute(ByName());

		// Assert
		result.Should().Be(0, because: "a clean activation is the ordinary success");
		_service.Received(1).SetActiveVersion("sandbox",
			Arg.Is<SetActiveProcessVersionRequest>(request => request.VersionName == VersionName));
		_logger.Received(1).WriteInfo(Arg.Is<string>(message =>
			message.Contains(VersionName) && message.Contains(VersionUid)));
		_logger.Received(1).WriteInfo(Arg.Is<string>(message =>
			message.Contains("Instances already running stay")));
		WarningCount().Should().Be(0,
			because: "nothing about this activation is partial, and a warning invented from a clean result "
				+ "would train an operator to ignore the channel that carries the ones that are not");
	}

	[Test]
	[Description("Warns when the platform left siblings flagged active. The platform logs and SWALLOWS a sibling deactivation failure, so an unqualified success over a two-members-active family is exactly the state where package order — not this call — decides what the environment runs.")]
	public void Execute_ShouldWarn_WhenSiblingsRemainFlaggedActive() {
		// Arrange
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>())
			.Returns(new SetActiveProcessVersionResult(VersionName, VersionUid, 1));

		// Act
		int result = _command.Execute(ByName());

		// Assert
		result.Should().Be(0,
			because: "the write DID take effect, so exit 1 would tell the operator to retry something that "
				+ "already happened");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("1 sibling(s)") && message.Contains("package order")));
	}

	[Test]
	[Description("Warns when the read-back names a DIFFERENT version than the request. The result is read from the environment rather than echoed precisely so this is visible, and printing 'Version X is now the actual one' for some other X with exit 0 hides it.")]
	public void Execute_ShouldWarn_WhenTheReadBackNamesAnotherVersion() {
		// Arrange
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>())
			.Returns(new SetActiveProcessVersionResult("UsrSampleProcessCustom1", VersionUid, 0));

		// Act
		int result = _command.Execute(ByName());

		// Assert
		result.Should().Be(0, because: "the environment answered about its own state, which is not a failure");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("UsrSampleProcessCustom1") && message.Contains("NOT the version this call asked")));
	}

	[Test]
	[Description("A read-back that establishes NOTHING is warned about rather than reported as a clean success. The read-back IS the operation here - the platform's write reports nothing usable - so a blank name on the identity the caller supplied means clio could not confirm the change took effect. Treating it as a match made silence indistinguishable from agreement, and there was no test for the blank case.")]
	public void Execute_ShouldWarn_WhenTheReadBackEstablishedNoVersion() {
		// Arrange — success, but the server named no version on the identity that was sent
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>())
			.Returns(new SetActiveProcessVersionResult(null, null, 0));

		// Act
		int result = _command.Execute(ByName());

		// Assert
		result.Should().Be(0,
			because: "the write was accepted, so exit 1 would tell an operator to retry something that may "
				+ "already have taken effect");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message =>
			message.Contains("did not report which version is actual")
			&& message.Contains("could NOT confirm")));
	}

	[Test]
	[Description("A blank read-back must not be reported as the MISMATCH warning either: those are different states and the mismatch message quotes a name, which would read as an empty version name. Pins that exactly one warning is written, so a future edit cannot make the two fire together.")]
	public void Execute_ShouldNotClaimAMismatch_WhenTheReadBackEstablishedNoVersion() {
		// Arrange
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>())
			.Returns(new SetActiveProcessVersionResult(null, null, 0));

		// Act
		_command.Execute(ByName());

		// Assert
		WarningCount().Should().Be(1,
			because: "an unestablished read-back is one state with one warning - adding the mismatch warning "
				+ "would tell the caller a different version runs, which is a claim nothing established");
		_logger.DidNotReceive().WriteWarning(Arg.Is<string>(message =>
			message.Contains("NOT the version this call asked")));
	}

	[Test]
	[Description("A read-back UId rendered in a different case is not a mismatch: the server is free to format a GUID however it likes, and a warning there would cry wolf on every uid-addressed activation.")]
	public void Execute_ShouldNotWarn_WhenTheReadBackUidDiffersOnlyInCase() {
		// Arrange
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>())
			.Returns(new SetActiveProcessVersionResult(VersionName, VersionUid.ToUpperInvariant(), 0));

		// Act
		int result = _command.Execute(new SetActiveProcessVersionOptions {
			Environment = "sandbox",
			VersionUid = VersionUid
		});

		// Assert
		result.Should().Be(0, because: "the requested version IS the one the environment reports");
		WarningCount().Should().Be(0,
			because: "GUID rendering is not identity, and a false mismatch warning would make the real one "
				+ "unreadable");
	}

	[Test]
	[Description("Writes every server warning out as a WARNING — notably that activation re-saved every member of the family, a write nobody asked for by name and one describe cannot show afterwards.")]
	public void Execute_ShouldWriteServerWarnings_WhenTheServerReportsThem() {
		// Arrange
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>())
			.Returns(new SetActiveProcessVersionResult(VersionName, VersionUid, 0,
				["Activation re-saved all 3 members of the family."]));

		// Act
		int result = _command.Execute(ByName());

		// Assert
		result.Should().Be(0, because: "a warning is a caveat on a successful activation, not a failure");
		_logger.Received(1).WriteWarning(Arg.Is<string>(message => message.Contains("re-saved")));
	}

	[Test]
	[Description("Returns a failure exit code and names the rule when neither --name nor --uid is given.")]
	public void Execute_ShouldFail_WhenNoIdentityProvided() {
		// Act
		int result = _command.Execute(new SetActiveProcessVersionOptions { Environment = "sandbox" });

		// Assert
		result.Should().Be(1, because: "there is no version to activate");
		_service.DidNotReceiveWithAnyArgs().SetActiveVersion(default!, default!);
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("--name") && message.Contains("--uid")));
	}

	[Test]
	[Description("Returns a failure exit code and says which rule was broken when BOTH --name and --uid are given, rather than silently resolving one way.")]
	public void Execute_ShouldFail_WhenBothNameAndUidProvided() {
		// Act
		int result = _command.Execute(new SetActiveProcessVersionOptions {
			Environment = "sandbox",
			VersionName = VersionName,
			VersionUid = VersionUid
		});

		// Assert
		result.Should().Be(1, because: "the version identity must be unambiguous");
		_service.DidNotReceiveWithAnyArgs().SetActiveVersion(default!, default!);
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("not both")));
	}

	[Test]
	[Description("Reports the refusal of a call that names no environment and brings no credentials of its own.")]
	public void Execute_ShouldFail_WhenEnvironmentIsMissing() {
		// Arrange
		_service.SetActiveVersion(default!, default!).ThrowsForAnyArgs(new ArgumentException("Environment name is required."));

		// Act
		int result = _command.Execute(new SetActiveProcessVersionOptions { VersionName = VersionName });

		// Assert
		result.Should().Be(1, because: "the command must fail fast rather than reach an unnamed environment");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("Environment name is required")));
	}

	[Test]
	[Description("Returns a failure exit code carrying the service's message when activation throws — the message is the only place a caller learns which version the environment reports as actual after a failed switch.")]
	public void Execute_ShouldFail_WhenServiceThrows() {
		// Arrange
		_service.SetActiveVersion(Arg.Any<string>(), Arg.Any<SetActiveProcessVersionRequest>())
			.Returns<SetActiveProcessVersionResult>(_ => throw new InvalidOperationException(
				"The version the environment reports as actual is 'UsrSampleProcessCustom1'."));

		// Act
		int result = _command.Execute(ByName());

		// Assert
		result.Should().Be(1, because: "a service-level failure is a non-zero exit code");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("UsrSampleProcessCustom1")));
	}


	[Test]
	[Description("ENG-103023: the success path reports the resulting version's summary and what it changes against the previously active version. Review #4: the read BEFORE the activation is version-facts-only (no graph), so it costs no describe POST.")]
	public void Execute_ShouldReportDigestAgainstThePreviouslyActiveVersion_OnSuccess() {
		// Arrange
		_service.SetActiveVersion("sandbox", Arg.Any<SetActiveProcessVersionRequest>()).Returns(new SetActiveProcessVersionResult(VersionName, VersionUid, 0));
		_describer.ReadVersionFacts(Arg.Any<ProcessIdentity>()).Returns(BeforeRead());
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(DigestProcess("Start", "New"), DigestProcess("Start", "Old"));

		// Act
		int result = _command.Execute(ByName());

		// Assert
		result.Should().Be(0, because: "the write succeeded");
		JsonNode digest = JsonNode.Parse(DigestLine())!;
		digest["summary"]!["elements"]!.AsArray().Should().HaveCount(2, because: "the summary is of the resulting version");
		digest["changesAgainst"]!.GetValue<string>().Should().Contain("UsrSampleProcess",
			because: "the change list says which version it is relative to");
		digest["changes"]!["elementsAdded"]!.AsArray().Select(node => node!.GetValue<string>())
			.Should().Equal(["New"], because: "the activated version differs from the one that ran by this element");
		_describer.Received(1).ReadVersionFacts(Arg.Is<ProcessIdentity>(identity => identity.Code == VersionName));
		_describer.Received(2).Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>());
	}

	// The read before activation: its version facts name the version that ran until now.
	private static DescribeProcessResult BeforeRead() => new() {
		Name = VersionName, SchemaUId = VersionUid, Elements = [], Flows = [], Parameters = [],
		ActiveVersionSchemaUId = "99999999-2222-3333-4444-555555555555", ActiveVersionName = "UsrSampleProcess"
	};

	private static DescribeProcessResult DigestProcess(params string[] elements) => new() {
		Name = "UsrSampleProcess", SchemaUId = "uid",
		Elements = [.. elements.Select(name => new DescribedElement { Name = name, BuildType = "formulatask" })],
		Flows = elements.Length > 1 ? [new DescribedFlow { Source = elements[0], Target = elements[1] }] : [],
		Parameters = []
	};

	private string DigestLine() => _logger.ReceivedCalls()
		.Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteInfo))
		.Select(call => call.GetArguments()[0] as string)
		.SingleOrDefault(text => text != null && text.StartsWith("{\"summary\""));
}
