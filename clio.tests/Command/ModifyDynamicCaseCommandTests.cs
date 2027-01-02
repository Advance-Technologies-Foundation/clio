using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Pins the outcome mapping of <see cref="ModifyDynamicCaseCommand"/>: for every outcome the exit code, whether the
/// verdict is an error, the verdict's wording and what is printed besides it.
/// </summary>
/// <remarks>
/// On <see cref="BaseClioModuleTests"/> rather than <c>BaseCommandTests</c>: the options type is MCP-only and has no
/// verb, so the README check that base class adds cannot apply to it.
/// </remarks>
[TestFixture]
[Property("Module", "Command")]
public sealed class ModifyDynamicCaseCommandTests : BaseClioModuleTests {

	private IDynamicCaseService _service;
	private ILogger _logger;
	private ModifyDynamicCaseCommand _command;
	// The verdict of a refusal points at the document, which carries the message once.
	private const string ErrorMessagePointer = "; the result's errorMessage says why and what to do next.";

	private readonly List<(string Kind, string Text)> _printed = [];

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_service = Substitute.For<IDynamicCaseService>();
		_logger = Substitute.For<ILogger>();
		_logger.When(logger => logger.WriteInfo(Arg.Any<string>())).Do(call => _printed.Add(("info", call.Arg<string>())));
		_logger.When(logger => logger.WriteWarning(Arg.Any<string>()))
			.Do(call => _printed.Add(("warning", call.Arg<string>())));
		_logger.When(logger => logger.WriteError(Arg.Any<string>())).Do(call => _printed.Add(("error", call.Arg<string>())));
		containerBuilder.AddTransient(_ => _service);
		containerBuilder.AddTransient(_ => _logger);
	}

	public override void Setup() {
		_printed.Clear();
		base.Setup();
		_command = Container.GetRequiredService<ModifyDynamicCaseCommand>();
	}

	public override void TearDown() {
		_service.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	private static ModifyDynamicCaseOptions Options() => new() { Environment = "sandbox", CaseName = "UsrOrderCase" };

	private static ModifyDynamicCaseResult Result(string outcome, string errorCode = null, string errorMessage = null,
		List<string> leftovers = null) =>
		new() {
			Success = DynamicCaseModifyOutcomes.IsSuccess(outcome),
			Outcome = outcome,
			ErrorCode = errorCode,
			ErrorMessage = errorMessage,
			Case = new DynamicCaseInfo { SchemaName = "UsrOrderCase", SchemaUId = "uid", Status = outcome },
			Leftovers = leftovers ?? [],
			Notes = ["Reload (F5) any open page."],
			Warnings = []
		};

	private string Verdict() => _printed.First().Text;

	private string VerdictKind() => _printed.First().Kind;

	private int Run(ModifyDynamicCaseResult result) {
		_service.Modify(Arg.Any<ModifyDynamicCaseOptions>()).Returns(result);
		return _command.Execute(Options());
	}

	[TestCase(DynamicCaseModifyOutcomes.Planned, "Dry run", "Nothing was written")]
	[TestCase(DynamicCaseModifyOutcomes.Modified, "'UsrOrderCase' changed", "UId: uid")]
	[TestCase(DynamicCaseModifyOutcomes.Unchanged, "already matches the request", "nothing was written")]
	[Description("planned, modified and unchanged: exit 0, an info verdict naming what happened, then the result document.")]
	public void Execute_ShouldReportASuccess_WhenTheOutcomeIsASuccess(string outcome, string first, string second) {
		// Arrange
		ModifyDynamicCaseResult result = Result(outcome);

		// Act
		int exitCode = Run(result);

		// Assert
		exitCode.Should().Be(0, because: $"{outcome} is a success");
		VerdictKind().Should().Be("info", because: "a success is not printed as an error");
		Verdict().Should().Contain(first).And.Contain(second, because: "the verdict says what happened");
		JsonNode.Parse(_printed[1].Text)!["outcome"]!.GetValue<string>().Should().Be(outcome,
			because: "the result document follows the verdict");
	}

	[Test]
	[Description("refused: exit 1, an error verdict naming the code, pointing at errorMessage and saying that nothing was written; the message itself is printed once, in the result document.")]
	public void Execute_ShouldReportTheRefusal_WhenTheOutcomeIsRefused() {
		// Arrange
		ModifyDynamicCaseResult result = Result(DynamicCaseModifyOutcomes.Refused,
			"running-instances-confirmation-required", "The case has 3 running cases.");

		// Act
		int exitCode = Run(result);

		// Assert
		exitCode.Should().Be(1, because: "a refusal is not a success");
		VerdictKind().Should().Be("error", because: "a refusal is printed as an error");
		Verdict().Should().Be("Refused [running-instances-confirmation-required]" + ErrorMessagePointer
			+ " Nothing was written.", because: "the verdict names the code and the state and points at the reason");
		_printed.Should().HaveCount(2, because: "the log holds the verdict and the result document only");
		_printed.Count(entry => entry.Text.Contains("The case has 3 running cases.")).Should().Be(1,
			because: "the refusal's message is printed once, in the result document, not again in the verdict");
		JsonNode.Parse(_printed[1].Text)!["errorMessage"]!.GetValue<string>().Should().Be("The case has 3 running cases.",
			because: "the document carries the reason and the remedy");
	}

	[Test]
	[Description("A refusal without a message gets a verdict that does not point at a missing errorMessage.")]
	public void Execute_ShouldNotPointAtTheMessage_WhenTheRefusalHasNone() {
		// Arrange
		ModifyDynamicCaseResult result = Result(DynamicCaseModifyOutcomes.Refused, "request-failed", null);

		// Act
		Run(result);

		// Assert
		Verdict().Should().Be("Refused [request-failed]. Nothing was written.",
			because: "the code and the state are all there is to say");
	}

	[Test]
	[Description("failed-restored: exit 1 and a verdict saying the case was restored as it was.")]
	public void Execute_ShouldReportTheRestore_WhenTheOutcomeIsFailedRestored() {
		// Arrange
		ModifyDynamicCaseResult result = Result(DynamicCaseModifyOutcomes.FailedRestored, "write-failed",
			"The read-back did not match.");

		// Act
		int exitCode = Run(result);

		// Assert
		exitCode.Should().Be(1, because: "the change did not land");
		VerdictKind().Should().Be("error", because: "a failure is printed as an error");
		Verdict().Should().Contain("[write-failed]").And.Contain("restored as it was",
			because: "the user must know the case is back to what it was");
	}

	[Test]
	[Description("failed-leftover: exit 1 and a verdict listing what the failed restore left behind.")]
	public void Execute_ShouldListTheLeftovers_WhenTheOutcomeIsFailedLeftover() {
		// Arrange
		ModifyDynamicCaseResult result = Result(DynamicCaseModifyOutcomes.FailedLeftover, "write-failed",
			"The restore failed.", ["stage Stage3 metadata"]);

		// Act
		int exitCode = Run(result);

		// Assert
		exitCode.Should().Be(1, because: "the change did not land cleanly");
		Verdict().Should().Contain("could not be fully restored").And.Contain("stage Stage3 metadata",
			because: "what remains has to be named");
	}

	[Test]
	[Description("unknown: exit 1 and the service's message as the verdict, which sends the agent to a dry run.")]
	public void Execute_ShouldReportTheUnknownOutcome_AsTheServiceMessage() {
		// Arrange
		ModifyDynamicCaseResult result = Result(DynamicCaseModifyOutcomes.Unknown, "request-failed",
			"Whether the case was changed is UNKNOWN. Re-run with dry-run=true.");

		// Act
		int exitCode = Run(result);

		// Assert
		exitCode.Should().Be(1, because: "an unknown outcome is not a success");
		VerdictKind().Should().Be("error", because: "the caller must not read it as a success");
		Verdict().Should().Be(result.ErrorMessage, because: "the message already says what to do next");
	}

	[Test]
	[Description("Notes and warnings travel once, inside the result document; no separate line repeats them.")]
	public void Execute_ShouldCarryNotesAndWarningsOnlyInTheDocument() {
		// Arrange
		ModifyDynamicCaseResult result = Result(DynamicCaseModifyOutcomes.Modified);
		result.Warnings.Add("3 running cases continue.");

		// Act
		Run(result);

		// Assert
		_printed.Should().HaveCount(2,
			because: "the verdict and the document only; a second copy of each note costs the agent tokens");
		JsonNode document = JsonNode.Parse(_printed[1].Text)!;
		document["notes"]!.AsArray().Select(node => node!.GetValue<string>()).Should().Contain(
			"Reload (F5) any open page.", because: "the document is the one copy the agent relays");
		document["warnings"]!.AsArray().Select(node => node!.GetValue<string>()).Should().Contain(
			"3 running cases continue.", because: "warnings must not be missed");
		_printed.Should().NotContain(entry => entry.Kind == "warning",
			because: "a warning is not repeated as its own log line");
	}

	[TestCase(0, "")]
	[TestCase(1, " 1 warning in the result: show it to the user before any write.")]
	[TestCase(2, " 2 warnings in the result: show them to the user before any write.")]
	[Description("The verdict line counts the result's non-blank warnings and asks to show them before any write, since the warnings travel only inside the document; with none it adds nothing.")]
	public void Execute_ShouldCountTheWarningsInTheVerdict(int count, string suffix) {
		// Arrange
		ModifyDynamicCaseResult result = Result(DynamicCaseModifyOutcomes.Modified);
		result.Warnings.Add(" ");
		for (int index = 1; index <= count; index++) {
			result.Warnings.Add($"Warning {index}.");
		}

		// Act
		Run(result);

		// Assert
		Verdict().Should().Be(ModifyDynamicCaseCommand.Verdict(result) + suffix,
			because: "the verdict is the one top-level line, so it must say that warnings wait in the document");
	}

	[Test]
	[Description("No verdict of any outcome contains the compile-required marker, so the compile-not-required note is never suppressed by clio's own text.")]
	public void Verdict_ShouldNeverContainTheCompileMarker() {
		// Arrange
		string[] outcomes = [
			DynamicCaseModifyOutcomes.Planned, DynamicCaseModifyOutcomes.Modified, DynamicCaseModifyOutcomes.Unchanged,
			DynamicCaseModifyOutcomes.Refused, DynamicCaseModifyOutcomes.FailedRestored,
			DynamicCaseModifyOutcomes.FailedLeftover
		];

		// Act
		string[] verdicts = outcomes.Select(outcome => ModifyDynamicCaseCommand.Verdict(Result(outcome, "code", "text")))
			.ToArray();

		// Assert
		verdicts.Should().OnlyContain(verdict => !verdict.Contains(CommandExecutionResult.CompileRequiredWarningMarker,
				StringComparison.OrdinalIgnoreCase),
			because: "a case needs no compile, and the marker would make the tool drop the note that says so");
	}

	[Test]
	[Description("Reports the refusal of a call that names no environment and brings no credentials of its own.")]
	public void Execute_ShouldRefuse_WhenTheEnvironmentIsMissing() {
		// Arrange
		_service.Modify(default!).ThrowsForAnyArgs(new ArgumentException("Environment name is required."));
		ModifyDynamicCaseOptions options = Options();
		options.Environment = " ";

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "there is no environment to change the case on");
		Verdict().Should().Contain("Environment name is required", because: "the reason reaches the caller");
	}

	[Test]
	[Description("An unexpected exception from the service is printed as an error with exit 1 rather than escaping.")]
	public void Execute_ShouldReportAnException_AsAnError() {
		// Arrange
		_service.Modify(Arg.Any<ModifyDynamicCaseOptions>()).Throws(new InvalidOperationException("boom"));

		// Act
		int exitCode = _command.Execute(Options());

		// Assert
		exitCode.Should().Be(1, because: "the call failed");
		_printed.Should().ContainSingle(entry => entry.Kind == "error" && entry.Text == "boom",
			because: "the exception text is the error");
	}

	private int RunColumnChange(ModifyDynamicCaseResult result) {
		_service.Modify(Arg.Any<ModifyDynamicCaseOptions>()).Returns(result);
		return _command.Execute(new ModifyDynamicCaseOptions {
			Environment = "sandbox", EntitySchemaName = "UsrOrder", StageColumnName = "UsrStage"
		});
	}

	private static ModifyDynamicCaseResult ColumnResult(string outcome, string errorCode = null) =>
		new() {
			Success = DynamicCaseModifyOutcomes.IsSuccess(outcome),
			Outcome = outcome,
			ErrorCode = errorCode,
			ErrorMessage = errorCode is null ? null : "Ask the user.",
			Settings = new DynamicCaseSettings { PreviousStageColumnName = "UsrStatus", StageColumnName = "UsrStage" },
			DeactivatedCases = [new DynamicCaseDeactivatedCase { CaseName = "UsrOrderCase", RunningInstances = 2 }],
			Leftovers = [],
			Notes = [],
			Warnings = []
		};

	[TestCase(DynamicCaseModifyOutcomes.Planned, "Dry run: the case column change of 'UsrOrder'", "would deactivate 1 case(s)")]
	[TestCase(DynamicCaseModifyOutcomes.Modified, "The case columns of 'UsrOrder' changed", "1 case(s) deactivated")]
	[TestCase(DynamicCaseModifyOutcomes.Unchanged, "The case columns of 'UsrOrder' already match", "nothing was written")]
	[Description("A column change has no case block, so its success verdict names the object and the number of cases it deactivates; exit 0 and the document follows.")]
	public void Execute_ShouldNameTheObject_WhenAColumnChangeSucceeds(string outcome, string first, string second) {
		// Arrange
		ModifyDynamicCaseResult result = ColumnResult(outcome);

		// Act
		int exitCode = RunColumnChange(result);

		// Assert
		exitCode.Should().Be(0, because: $"{outcome} is a success");
		VerdictKind().Should().Be("info", because: "a success is not printed as an error");
		Verdict().Should().Contain(first, because: "the verdict names the object")
			.And.Contain(second, because: "the verdict names how many cases were deactivated");
		JsonNode.Parse(_printed[1].Text)!["settings"]!["stageColumnName"]!.GetValue<string>().Should().Be("UsrStage",
			because: "the result document carries the new column");
	}

	[TestCase(DynamicCaseModifyOutcomes.FailedRestored, "The column change failed [write-failed]", "restored as they were")]
	[TestCase(DynamicCaseModifyOutcomes.FailedLeftover, "The column change failed [write-failed]", "Left behind: row r1.")]
	[Description("A failed column change: exit 1 and an error verdict that says the column change failed and whether it was undone, with what was left behind.")]
	public void Execute_ShouldReportAFailedColumnChange(string outcome, string first, string second) {
		// Arrange
		ModifyDynamicCaseResult failed = ColumnResult(outcome, "write-failed");
		ModifyDynamicCaseResult result = new() {
			Success = false, Outcome = failed.Outcome, ErrorCode = failed.ErrorCode, ErrorMessage = failed.ErrorMessage,
			Settings = failed.Settings, DeactivatedCases = failed.DeactivatedCases, Leftovers = ["row r1"],
			Notes = [], Warnings = []
		};

		// Act
		int exitCode = RunColumnChange(result);

		// Assert
		exitCode.Should().Be(1, because: "a failure is not a success");
		VerdictKind().Should().Be("error", because: "a failure is printed as an error");
		Verdict().Should().Contain(first, because: "the verdict says the column change failed and why")
			.And.Contain(second, because: "the verdict says whether it was undone and what is left");
	}

	[Test]
	[Description("deactivation-confirmation-required: exit 1 and the usual refusal verdict; the cases to show the user travel in the document's deactivatedCases.")]
	public void Execute_ShouldReportTheDeactivationRefusal_WithTheCasesInTheDocument() {
		// Arrange
		ModifyDynamicCaseResult result = ColumnResult(DynamicCaseModifyOutcomes.Refused,
			DynamicCaseColumnChangeCodes.DeactivationConfirmationRequired);

		// Act
		int exitCode = RunColumnChange(result);

		// Assert
		exitCode.Should().Be(1, because: "a refusal is not a success");
		Verdict().Should().Be("Refused [deactivation-confirmation-required]" + ErrorMessagePointer
			+ " Nothing was written.", because: "the verdict names the code and points at the reason");
		JsonNode.Parse(_printed[1].Text)!["deactivatedCases"]![0]!["runningInstances"]!.GetValue<int>().Should().Be(2,
			because: "the cases and their running cases are what the agent shows the user");
	}
}
