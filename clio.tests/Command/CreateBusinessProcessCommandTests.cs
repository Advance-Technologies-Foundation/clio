using System;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using ErrorOr;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class CreateBusinessProcessCommandTests {
	private const string SampleDescriptor =
		"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[],\"flows\":[]}";

	private ICreateBusinessProcessService _createBusinessProcessService;
	private IProcessDescriber _processDescriber;
	private ILogger _logger;
	private CreateBusinessProcessCommand _command;

	[SetUp]
	public void Setup() {
		_createBusinessProcessService = Substitute.For<ICreateBusinessProcessService>();
		// The command reads the saved process back - for the configuration guards, and since ENG-103023 on every
		// success for the post-write summary. A readable empty process is the default; a test that exercises a
		// guard configures its own read-back.
		_processDescriber = Substitute.For<IProcessDescriber>();
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(new DescribeProcessResult {
				Name = "UsrSampleProcess", SchemaUId = "uid", Elements = [], Flows = [], Parameters = []
			});
		_logger = Substitute.For<ILogger>();
		_command = new CreateBusinessProcessCommand(_createBusinessProcessService, _processDescriber, _logger);
	}

	[TearDown]
	public void TearDown() {
		_createBusinessProcessService.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
	}

	private static CreateBusinessProcessResult BuildResult() =>
		new("UsrSampleProcess", "5c58c4c4-134b-4744-9c67-96d9c69c9d55");

	[Test]
	[Category("Unit")]
	[Description("Warns when the saved element has no record filter: it applies the permission change to EVERY record of its object - silently, on an element with no output parameters, and nothing on the platform refuses that state.")]
	public void Execute_ShouldWarn_WhenTheElementHasNoRecordFilter() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"Grant\","
			+ "\"type\":\"changeAccessRights\",\"accessRights\":{\"object\":\"Order\"}}],\"flows\":[]}"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		DescribedElement element = new() {
			Name = "Grant",
			AdditionalData = new Dictionary<string, JsonElement> {
				["accessRights"] = JsonDocument.Parse("{\"object\":\"Order\"}").RootElement.Clone()
			}
		};
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(new DescribeProcessResult { Elements = [element] });
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		_command.Execute(options);

		// Assert
		warnings.Should().ContainSingle(message => message.Contains("NO record filter"),
			because: "the block landed but the element is now unbounded - it will act on EVERY record of the "
				+ "object - and on an element with no output "
				+ "parameters that is indistinguishable from success");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes every server warning out as a WARNING. A warning here is a caveat on a SUCCESSFUL build: an outcome that applied and is not what the caller would assume, so one deserialized and then dropped is the same defect as one never sent. NOTE ON THE ORIGINAL DESCRIPTION, kept because the correction is the useful part: it claimed 'deleting the loop that writes them left the whole suite green - measured, 8 273 passed against the mutation'. That measurement was real and its conclusion was wrong. This test and its negative twin below were written with [Description] but WITHOUT [Test], so neither had ever run - the mutation survived because nothing was executing, not because the coverage was weak. Attributes added; the pair now actually guards the channel.")]
	public void Execute_ShouldWriteWarnings_WhenTheServerReportsThem() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = SampleDescriptor,
			PackageName = "MyApp"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(new CreateBusinessProcessResult("UsrSampleProcess", "5c58c4c4-134b-4744-9c67-96d9c69c9d55",
				new[] { "Connection 'OmniChat' is not registered", "Connection 'Account' was CLEARED" }));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a warning is a caveat on a SUCCESSFUL build, not a failure");
		_logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("OmniChat")));
		_logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("CLEARED")));
	}

	[Test]
	[Category("Unit")]
	[Description("Says so when the read-back does not contain the element at all: the check did not happen, which is not the same as the configuration having landed.")]
	public void Execute_ShouldWarn_WhenTheElementIsAbsentFromTheReadBack() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"Grant\","
			+ "\"type\":\"changeAccessRights\",\"accessRights\":{\"object\":\"Order\"}}],\"flows\":[]}"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>()).Returns(
			new DescribeProcessResult { Elements = [new DescribedElement { Name = "SomethingElse" }] });
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		_command.Execute(options);

		// Assert
		warnings.Should().ContainSingle(message => message.Contains("Could not verify"),
			because: "an element the read-back never returned cannot prove a drop, but it cannot prove a "
				+ "success either, and this guard must never let the second read as the first");
	}

	[Test]
	[Category("Unit")]
	[Description("Warns when the saved process carries no accessRights block: a CrtProcessBuilder that predates the Change access rights element discards the block and still answers success, and the element has no output parameters, so this read-back is the only signal that a grant or revoke did not land.")]
	public void Execute_ShouldWarn_WhenTheAccessRightsBlockWasDiscarded() {
		// Arrange
		const string descriptor =
			"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"Grant\","
			+ "\"type\":\"changeAccessRights\",\"accessRights\":{\"object\":\"Order\"}}],\"flows\":[]}";
		CreateBusinessProcessOptions options = new() { Environment = "sandbox", DescriptorJson = descriptor };
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>()).Returns(
			new DescribeProcessResult { Elements = [new DescribedElement { Name = "Grant" }] });
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0,
			because: "the build itself succeeded; a discarded block is reported as a warning, not a failure");
		warnings.Should().ContainSingle(message =>
			message.Contains("'Grant'") && message.Contains("accessRights"),
			because: "the caller must be told the element is unconfigured, or an unapplied revoke passes as applied");
	}

	[Test]
	[Category("Unit")]
	[Description("Warns that the verification could not be performed when the read-back fails, instead of reporting the same silence as a verified success.")]
	public void Execute_ShouldWarn_WhenTheAccessRightsReadBackCannotBeObtained() {
		// Arrange
		const string descriptor =
			"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"Grant\","
			+ "\"type\":\"changeAccessRights\",\"accessRights\":{\"object\":\"Order\"}}],\"flows\":[]}";
		CreateBusinessProcessOptions options = new() { Environment = "sandbox", DescriptorJson = descriptor };
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(Error.Failure("Describe.Failed", "the environment did not answer"));
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0,
			because: "an unreadable description is not evidence of a drop, so it must not fail the command");
		warnings.Should().ContainSingle(message => message.Contains("Could not verify"),
			because: "reporting 'verified' and 'could not check' identically would let an unapplied revoke pass "
				+ "as applied on an element that reports nothing at run time");
	}

	[Test]
	[Category("Unit")]
	[Description("Reads the saved process back at most once even when the payload carries both an email and an accessRights block, so the success path does not pay two identical round trips.")]
	public void Execute_ShouldDescribeOnce_WhenThePayloadCarriesBothBlocks() {
		// Arrange
		const string descriptor =
			"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":["
			+ "{\"name\":\"Grant\",\"type\":\"changeAccessRights\",\"accessRights\":{\"object\":\"Order\"}},"
			+ "{\"name\":\"Mail\",\"type\":\"sendEmail\",\"email\":{\"mode\":\"auto\"}}],\"flows\":[]}";
		CreateBusinessProcessOptions options = new() { Environment = "sandbox", DescriptorJson = descriptor };
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>()).Returns(
			new DescribeProcessResult { Elements = [] });

		// Act
		_command.Execute(options);

		// Assert
		_processDescriber.Received(1).Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, true, true);
	}

	[Test]
	[Category("Unit")]
	[Description("A build whose mappings[] binds one process parameter twice succeeds and says so with a WARNING (ENG-103081): the server keeps only the last binding and answers success, so before this the shared parameter of a multi-start process read empty with nothing having warned.")]
	public void Execute_ShouldWarn_WhenTheDescriptorBindsAProcessParameterTwice() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = """
				{"name":"UsrSampleProcess","packageName":"Custom","elements":[],"flows":[],"mappings":[
					{"targetProcessParameter":"PName","sourceElement":"ReadA","sourceElementParameter":"ResultEntity"},
					{"targetProcessParameter":"PName","sourceElement":"ReadB","sourceElementParameter":"ResultEntity"}]}
				"""
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "the binding warning is a caveat on a build that succeeded");
		string warning = warnings
			.Should().ContainSingle(text => text.Contains("binds process parameter 'PName' 2 times"),
				because: "the build path runs the duplicate-binding analysis on the descriptor it sent").Subject;
		warning.Should().Contain("formula.resultProcessParameter is 'PName'",
			because: "the remedy names the parameter the per-branch Formula sets");
		warning.Should().NotContain("mergeFrom",
			because: "a descriptor without two signal starts on one object has nothing mergeFrom could merge");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes no warning when the server reported none, so an empty channel cannot train a reader to ignore it. Pairs with the test above: without this one, a loop that warned unconditionally would also pass. This is also the only create-side guard against a warning channel that fires SPURIOUSLY, which is the failure mode every read-back guard on this command can introduce - so it running matters more than its own subject suggests. It had no [Test] attribute until the flow-label review found it.")]
	public void Execute_ShouldNotWriteAnyWarning_WhenTheServerReportsNone() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = SampleDescriptor,
			PackageName = "MyApp"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a build with no caveats is an ordinary success");
		_logger.DidNotReceiveWithAnyArgs().WriteWarning(default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Forwards the inline descriptor JSON and package override to the build service and logs the created schema on success.")]
	public void Execute_ShouldMapInlineDescriptorToService_WhenDescriptorJsonProvided() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = SampleDescriptor,
			PackageName = "MyApp"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "a successful build should return the standard success exit code");
		_createBusinessProcessService.Received(1).BuildProcess(
			"sandbox",
			Arg.Is<CreateBusinessProcessRequest>(request =>
				request.DescriptorJson == SampleDescriptor &&
				request.PackageNameOverride == "MyApp"));
		_logger.Received(1).WriteInfo(Arg.Is<string>(message => message.Contains("Process 'UsrSampleProcess' created")));
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a failure exit code and logs guidance when no inline descriptor JSON is provided.")]
	public void Execute_ShouldFail_WhenNoDescriptorProvided() {
		// Act
		int result = _command.Execute(new CreateBusinessProcessOptions { Environment = "sandbox" });

		// Assert
		result.Should().Be(1,
			because: "the command requires an inline descriptor to build a process");
		_createBusinessProcessService.DidNotReceiveWithAnyArgs().BuildProcess(default!, default!);
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("A process descriptor is required.")));
	}

	[Test]
	[Category("Unit")]
	[Description("Reports the refusal of a call that names no environment and brings no credentials of its own.")]
	public void Execute_ShouldFail_WhenEnvironmentIsMissing() {
		// Arrange
		_createBusinessProcessService.BuildProcess(default!, default!).ThrowsForAnyArgs(new ArgumentException("Environment name is required."));

		// Act
		int result = _command.Execute(new CreateBusinessProcessOptions { DescriptorJson = SampleDescriptor });

		// Assert
		result.Should().Be(1,
			because: "a call that reaches no site must not look like a success");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("Environment name is required")));
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a failure exit code and logs the service exception message when the build service throws.")]
	public void Execute_ShouldFail_WhenServiceThrows() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = SampleDescriptor
		};
		_createBusinessProcessService.BuildProcess(Arg.Any<string>(), Arg.Any<CreateBusinessProcessRequest>())
			.Returns<CreateBusinessProcessResult>(_ =>
				throw new InvalidOperationException("Package 'Custom' was not found."));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "the command should propagate service-level failures as a non-zero exit code");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("Package 'Custom' was not found.")));
	}
	[Test]
	[Category("Unit")]
	[Description("A descriptor carrying ONLY an approval block still triggers the read-back check. The two expectation checks share one describe, and the short-circuit that skips it must require BOTH to be empty — flipping its && to || would silently stop verifying approval for every payload without an email block, which is most of them.")]
	public void Execute_ShouldStillVerifyApproval_WhenTheDescriptorCarriesNoEmailBlock() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":["
				+ "{\"name\":\"Approve1\",\"type\":\"approval\",\"approval\":{\"object\":\"Order\","
				+ "\"approver\":{\"type\":\"user\",\"employee\":\"Anna\"}}}],\"flows\":[]}"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());

		// Act
		_command.Execute(options);

		// Assert
		_processDescriber.Received(1).Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), true, true);
	}

	[Test]
	[Category("Unit")]
	[Description("A descriptor whose ONLY special content is a flow label still triggers the read-back, and the warning still reaches the caller. Both halves are pinned here because both mutations are invisible otherwise: dropping the `expectedLabels.Count == 0` clause from the short-circuit makes the label guard dead code for exactly the payload it was written for — a two-branch decision with labels and nothing else — and deleting the WriteWarning block loses the only signal a caller gets. This fixture already records that the create side once shipped a channel with service-level tests only and a deleted emission left 8 273 tests green.")]
	public void Execute_ShouldWarn_WhenAFlowLabelWasDiscarded() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":["
				+ "{\"name\":\"Decide\",\"type\":\"userTask\"},{\"name\":\"Yes\",\"type\":\"endEvent\"}],"
				+ "\"flows\":[{\"source\":\"Decide\",\"target\":\"Yes\",\"label\":\"Approved\"}]}"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		// The saved flow comes back with NO label - what a package below the capability version leaves behind
		// after answering success.
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(new DescribeProcessResult {
				Elements = [],
				Flows = [new DescribedFlow { Source = "Decide", Target = "Yes" }]
			});
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "a dropped label is a caveat about a build that SUCCEEDED, never a failure");
		_processDescriber.Received(1).Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, true, true);
		warnings.Should().ContainSingle(warning => warning.Contains("Decide -> Yes ('Approved')"),
			because: "the caller has to be told which label is not drawn, by the only handle they have on the "
				+ "flow");
		warnings.Should().ContainSingle(warning => warning.Contains("install-process-builder"),
			because: "the remedy has to arrive with the finding, or the caller audits their own payload");
	}

	[Test]
	[Category("Unit")]
	[Description("A label that LANDED emits no warning at all. This is the one mutation the rest of the label coverage cannot see: replacing BuildWarning(MissingLabels(described, expected)) with BuildWarning(expected) - dropping the filter - leaves every MissingLabels unit test green and every dropped-label assertion green, because both still hold. What changes is that EVERY successful labelled build then tells the caller their labels were discarded and points them at a destructive package install. A guard that fires on success is worse than no guard: it trains a reader to ignore the channel that carries the true findings.")]
	public void Execute_ShouldNotWarn_WhenTheFlowLabelLanded() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"Decide\",\"type\":\"userTask\"},{\"name\":\"Yes\",\"type\":\"endEvent\"}],\"flows\":[{\"source\":\"Decide\",\"target\":\"Yes\",\"label\":\"Approved\"}]}"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		// The saved flow comes back carrying exactly the label that was sent: the ordinary, healthy outcome.
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(new DescribeProcessResult {
				Elements = [],
				Flows = [new DescribedFlow { Source = "Decide", Target = "Yes", Label = "Approved" }]
			});
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a verified label is an ordinary success");
		warnings.Should().BeEmpty(
			because: "the label is drawn exactly as asked, so there is nothing to caveat - and a warning here "
				+ "would name a real flow and a real label, which is what makes a spurious one credible");
	}

	[Test]
	[Category("Unit")]
	[Description("When the read-back itself fails, a labels-only payload is told the check did not happen rather than nothing at all. The intent-based unverified warning is silent for such a payload — it configures no block — so without this the command would print a plain success on a build whose labels were all discarded. That matters more than for the sibling guards: the decision not to raise the package floor for this field rests entirely on the read-back being able to report a drop.")]
	public void Execute_ShouldReportLabelsUnverified_WhenTheReadBackFails() {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			DescriptorJson = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":["
				+ "{\"name\":\"Decide\",\"type\":\"userTask\"},{\"name\":\"Yes\",\"type\":\"endEvent\"}],"
				+ "\"flows\":[{\"source\":\"Decide\",\"target\":\"Yes\",\"label\":\"Approved\"}]}"
		};
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(Error.Failure(description: "the request timed out"));
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "an unreadable description is not evidence of a drop");
		warnings.Should().ContainSingle(warning => warning.Contains("Could not verify")
				&& warning.Contains("Decide -> Yes ('Approved')")
				&& warning.Contains("the request timed out"),
			because: "'could not check' and 'verified' must not look the same, and the reason is what makes "
				+ "the caveat actionable");
	}


	[Test]
	[Category("Unit")]
	[Description("ENG-103023: a successful build reports the summary of the created process from the same read-back the guards use - one read, no change list (there is nothing before a create).")]
	public void Execute_ShouldReportTheCreatedProcessSummary_OnSuccess() {
		// Arrange
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(DigestProcess("Start", "End"));

		// Act
		int result = _command.Execute(new CreateBusinessProcessOptions {
			Environment = "sandbox", DescriptorJson = SampleDescriptor, PackageName = "MyApp"
		});

		// Assert
		result.Should().Be(0, because: "the build succeeded");
		_processDescriber.Received(1).Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, true, true);
		JsonNode digest = JsonNode.Parse(DigestLine())!;
		digest["summary"]!["flows"]!.AsArray().Select(node => node!.GetValue<string>())
			.Should().Equal(["Start -> End"], because: "the summary lists the saved flows");
		digest["summary"]!["checksum"].Should().NotBeNull(because: "the checksum lets a later read be compared");
		digest["changes"].Should().BeNull(because: "a create has nothing to compare with");
	}

	private const string CallerDescriptor = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":["
		+ "{\"name\":\"Start\",\"type\":\"startEvent\"},{\"name\":\"CallOrder\",\"type\":\"subProcess\","
		+ "\"subProcess\":{\"processName\":\"UsrOrderProcess\"}}],"
		+ "\"flows\":[{\"source\":\"Start\",\"target\":\"CallOrder\"}]}";

	[Test]
	[Category("Unit")]
	[Description("ENG-103165: a created process that CALLS another one is not read back when no guard needs the read. The read would build the caller's cached schema instance with its callees' current parameters, and the server drops that instance only when the caller is saved again, so a parameter a callee gained afterwards would be missing from every later describe of the caller. The reply says why there is no summary instead of warning.")]
	public void Execute_ShouldNotReadACallerBack_WhenNoGuardNeedsTheRead() {
		// Arrange
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());

		// Act
		int result = _command.Execute(new CreateBusinessProcessOptions {
			Environment = "sandbox", DescriptorJson = CallerDescriptor, PackageName = "Custom"
		});

		// Assert
		result.Should().Be(0, because: "the build succeeded");
		_processDescriber.DidNotReceiveWithAnyArgs().Describe(default!, default, default, default);
		DigestLine().Should().BeNull(because: "a summary needs the read that would pin the caller");
		_logger.Received(1).WriteInfo(ProcessWriteDigest.CallerNotReadBack);
		_logger.DidNotReceiveWithAnyArgs().WriteWarning(default!);
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-103165: a created caller IS read back when a guard needs the read - a labelled flow is verified on the same read, as before ENG-103023 - and the digest rides it.")]
	public void Execute_ShouldReadACallerBack_WhenAGuardNeedsTheRead() {
		// Arrange
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(DigestProcess("Start", "CallOrder"));

		// Act
		int result = _command.Execute(new CreateBusinessProcessOptions {
			Environment = "sandbox", PackageName = "Custom",
			DescriptorJson = CallerDescriptor.Replace("\"target\":\"CallOrder\"}",
				"\"target\":\"CallOrder\",\"label\":\"Go\"}", StringComparison.Ordinal)
		});

		// Assert
		result.Should().Be(0, because: "the build succeeded");
		_processDescriber.Received(1).Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, true, true);
		DigestLine().Should().NotBeNull(because: "the guard's read-back carries the digest, as for any other process");
		_logger.DidNotReceive().WriteInfo(ProcessWriteDigest.CallerNotReadBack);
	}

	private const string LabelledDescriptor = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":["
		+ "{\"name\":\"Decide\",\"type\":\"userTask\"},{\"name\":\"Yes\",\"type\":\"endEvent\"}],"
		+ "\"flows\":[{\"source\":\"Decide\",\"target\":\"Yes\",\"label\":\"Approved\"}]}";

	[Test]
	[Category("Unit")]
	[Description("Review ENG-103023 #10: a guard that throws AFTER the read-back succeeded does not lose the digest - the read is handed out before the guards run, so the caller still gets the summary next to the verification warning.")]
	public void Execute_ShouldKeepTheDigest_WhenAGuardThrowsAfterASuccessfulRead() {
		// Arrange
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		// The saved flow lost its label, so the label guard writes a warning - and that write throws.
		DescribeProcessResult saved = DigestProcess("Decide", "Yes");
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(saved);
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>())).Do(call => {
			string warning = call.Arg<string>();
			if (warning.Contains("Decide -> Yes ('Approved')")) {
				throw new InvalidOperationException("guard broke");
			}
			warnings.Add(warning);
		});

		// Act
		int result = _command.Execute(new CreateBusinessProcessOptions {
			Environment = "sandbox", DescriptorJson = LabelledDescriptor
		});

		// Assert
		result.Should().Be(0, because: "a verification failure after the write never fails the command");
		warnings.Should().ContainSingle(warning => warning.Contains("verifying its configuration failed"),
			because: "the caller is told the verification did not complete");
		DigestLine().Should().NotBeNull(because: "the read-back had already succeeded, so the digest is still reported");
	}

	[Test]
	[Category("Unit")]
	[Description("Review ENG-103023 #12: a failed read-back that a guard already reported produces exactly ONE warning - the digest does not add a second one about the same failure.")]
	public void Execute_ShouldWarnExactlyOnce_WhenTheReadBackFails() {
		// Arrange
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), ProcessWriteDigest.DigestCulture, Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(Error.Failure(description: "the request timed out"));
		List<string> warnings = [];
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => warnings.Add(call.Arg<string>()));

		// Act
		int result = _command.Execute(new CreateBusinessProcessOptions {
			Environment = "sandbox", DescriptorJson = LabelledDescriptor
		});

		// Assert
		result.Should().Be(0, because: "an unreadable description is not evidence of a drop");
		warnings.Should().ContainSingle(because: "one failed read is one warning, and the guard's names the reason")
			.Which.Should().Contain("the request timed out", because: "the single warning carries the cause");
		DigestLine().Should().BeNull(because: "there is nothing to summarize");
	}

	[Test]
	[Category("Unit")]
	[Description("Re-review ENG-103023 N3: when the best-effort version read misses its budget, the digest's versionReadWarning says the summary still confirms the write, so it does not invite a re-describe.")]
	public void Execute_ShouldMarkAMissedVersionReadAsHarmless_InTheDigest() {
		// Arrange
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		DescribeProcessResult saved = DigestProcess("Start", "End");
		saved.VersionReadWarning = "the process library read did not complete within 3s";
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(saved);

		// Act
		_command.Execute(new CreateBusinessProcessOptions { Environment = "sandbox", DescriptorJson = SampleDescriptor });

		// Assert
		string warning = JsonNode.Parse(DigestLine())!["summary"]!["versionReadWarning"]!.GetValue<string>();
		warning.Should().StartWith(ProcessWriteDigest.VersionStandingNotRead,
			because: "the agent must read the timeout as a missing fact, not as a reason to describe again");
		warning.Should().Contain("within 3s", because: "the cause is kept");
	}

	[Test]
	[Category("Unit")]
	[Description("When the version standing was read and only the package names were not, the digest's versionReadWarning does not say that the standing was not read.")]
	public void Execute_ShouldNotCallTheVersionStandingUnread_WhenOnlyPackageNamesAreMissing() {
		// Arrange
		_createBusinessProcessService.BuildProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(BuildResult());
		DescribeProcessResult saved = DigestProcess("Start", "End");
		saved.IsActiveVersion = true;
		saved.Versions = [];
		saved.VersionReadWarning = "the package names could not be read, so those facts were not established";
		_processDescriber.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>())
			.Returns(saved);

		// Act
		_command.Execute(new CreateBusinessProcessOptions { Environment = "sandbox", DescriptorJson = SampleDescriptor });

		// Assert
		string warning = JsonNode.Parse(DigestLine())!["summary"]!["versionReadWarning"]!.GetValue<string>();
		warning.Should().StartWith("the package names could not be read",
			because: "the standing stands beside the warning, so calling it unread would contradict the same reply");
		warning.Should().EndWith("the summary and changes still confirm the write",
			because: "a missing package name is no reason to describe the process again");
	}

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

	[TestCase(false, true, TestName = "Execute_ResolveOnly_ShouldSayTheWriteWillAskForTheThrow_WhenTheThrowIsNotConfirmed")]
	[TestCase(true, false, TestName = "Execute_ResolveOnly_ShouldSayTheCreateCanStillBeRefused_WhenTheThrowIsConfirmed")]
	[Category("Unit")]
	[Description("Resolve-only never reaches the package, so with an unconfirmed signal throw it says the write will ask for the user's confirmation; confirmed or not, it says that the package checks only the real call and can still refuse the create")]
	public void Execute_ResolveOnly_ShouldNameTheThrowQuestion_OnlyWhenItIsStillOpen(bool confirmed, bool asks) {
		// Arrange
		CreateBusinessProcessOptions options = new() {
			Environment = "sandbox",
			ResolveOnly = true,
			ConfirmSignalThrow = confirmed,
			DescriptorJson = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[{\"name\":\"Throw1\","
				+ "\"type\":\"signalThrow\",\"signalThrow\":{\"name\":\"UsrX\"}}],\"flows\":[]}"
		};
		_createBusinessProcessService.ResolveProcess("sandbox", Arg.Any<CreateBusinessProcessRequest>())
			.Returns(new CreateBusinessProcessResolution("UsrSampleProcess", "Custom"));
		List<string> infos = [];
		_logger.When(logger => logger.WriteInfo(Arg.Any<string>())).Do(call => infos.Add(call.Arg<string>()));

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "resolve-only reports a resolvable request as a success");
		string info = string.Join("\n", infos);
		info.Contains("signal-throw-confirmation-required", StringComparison.Ordinal).Should().Be(asks,
			because: "only an unconfirmed throw leaves the package's question open");
		info.Should().NotContain("passed every check",
			because: "the package's own checks have not run, so the words would read as a green light");
		info.Should().Contain("the create can still be refused",
			because: "a yes to the throw settles only the throw: the package checks only the real call");
		_createBusinessProcessService.DidNotReceive().BuildProcess(Arg.Any<string>(), Arg.Any<CreateBusinessProcessRequest>());
	}
}
