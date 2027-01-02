using System;
using System.Collections.Generic;
using Clio.Command.RecordRights;
using Clio.Common;
using Clio.Common.RecordRights;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.RecordRights;

[TestFixture]
[Property("Module", "Command")]
public class SetRecordRightsCommandTests : BaseCommandTests<SetRecordRightsOptions> {

	private const string GranteeGuid = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
	private static readonly string EmptyGuid = Guid.Empty.ToString();

	private SetRecordRightsCommand _command;
	private ICreatioRightsClient _rightsClient;
	private ILogger _logger;
	private bool _isInputRedirected;
	private string _answer;

	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<SetRecordRightsCommand>();
	}

	public override void TearDown() {
		_rightsClient.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_isInputRedirected = true;
		_answer = null;
		_rightsClient = Substitute.For<ICreatioRightsClient>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddTransient(_ => _rightsClient);
		containerBuilder.AddTransient(_ => _logger);
		// The real console over a fake terminal, so the tests pin the exact dialog and not only the decision.
		containerBuilder.AddTransient<ILineInteractiveConsole>(_ =>
			new LineInteractiveConsole(_logger, () => _isInputRedirected, () => _answer));
	}

	[Test]
	[Description("Sends a single isNew grant row (never reads current rights) with the grantee GUID and Guid.Empty Id/type when --confirm is set.")]
	public void Execute_ShouldSendSingleGrantRow_WhenConfirmSet() {
		// Arrange
		SetRecordRightsOptions options = new() {
			Entity = "Contact", RecordId = "rec-1", Grantee = GranteeGuid,
			Operation = "edit", Level = "delegated", Confirm = true
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "a successful apply returns exit code 0");
		_rightsClient.DidNotReceive().GetRecordRights(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CreatioRequestOptions>());
		_rightsClient.Received(1).ApplyChanges(
			Arg.Is<ApplyChangesRecordRef>(r => r.EntitySchemaName == "Contact" && r.PrimaryColumnValue == "rec-1"),
			Arg.Is<IReadOnlyList<RecordRightRow>>(rows =>
				rows.Count == 1
				&& rows[0].Operation == 1
				&& rows[0].RightLevel == 2
				&& rows[0].IsNew
				&& !rows[0].IsDeleted
				&& rows[0].SysAdminUnit.Value == GranteeGuid
				&& rows[0].SysAdminUnitType == EmptyGuid
				&& !string.IsNullOrEmpty(rows[0].Id) && rows[0].Id != EmptyGuid),
			Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("Sends a single isDeleted revoke row (never reads current rights) with the grantee GUID when --confirm is set.")]
	public void Execute_ShouldSendSingleRevokeRow_WhenRevokeAndConfirmSet() {
		// Arrange
		SetRecordRightsOptions options = new() {
			Entity = "Contact", RecordId = "rec-1", Grantee = GranteeGuid,
			Operation = "read", Revoke = true, Confirm = true
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "a successful revoke returns exit code 0");
		_rightsClient.DidNotReceive().GetRecordRights(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CreatioRequestOptions>());
		_rightsClient.Received(1).ApplyChanges(
			Arg.Any<ApplyChangesRecordRef>(),
			Arg.Is<IReadOnlyList<RecordRightRow>>(rows =>
				rows.Count == 1
				&& rows[0].Operation == 0
				&& !rows[0].IsNew
				&& rows[0].IsDeleted
				&& rows[0].SysAdminUnit.Value == GranteeGuid
				&& rows[0].SysAdminUnitType == EmptyGuid),
			Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("Returns a friendly error and applies nothing when --grantee is not a GUID.")]
	public void Execute_ShouldReturnError_WhenGranteeIsNotGuid() {
		// Arrange
		SetRecordRightsOptions options = new() {
			Entity = "Contact", RecordId = "rec-1", Grantee = "All employees",
			Operation = "read", Level = "granted", Confirm = true
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "a non-GUID grantee is an input error");
		_logger.Received().WriteError(Arg.Is<string>(m => m.Contains("GUID")));
		_rightsClient.DidNotReceive().ApplyChanges(Arg.Any<ApplyChangesRecordRef>(),
			Arg.Any<IReadOnlyList<RecordRightRow>>(), Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("Returns a friendly error and applies nothing when the operation name is unknown.")]
	public void Execute_ShouldReturnError_WhenOperationUnknown() {
		// Arrange
		SetRecordRightsOptions options = new() {
			Entity = "Contact", RecordId = "rec-1", Grantee = GranteeGuid,
			Operation = "share", Level = "granted", Confirm = true
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "an unknown operation name is an input error");
		_logger.Received().WriteError(Arg.Is<string>(m => m.Contains("share")));
		_rightsClient.DidNotReceive().ApplyChanges(Arg.Any<ApplyChangesRecordRef>(),
			Arg.Any<IReadOnlyList<RecordRightRow>>(), Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("Refuses to apply the destructive change in a non-interactive run when --confirm is absent.")]
	public void Execute_ShouldRefuse_WhenNonInteractiveAndConfirmAbsent() {
		// Arrange
		_isInputRedirected = true;
		SetRecordRightsOptions options = new() {
			Entity = "Contact", RecordId = "rec-1", Grantee = GranteeGuid,
			Operation = "read", Level = "granted", Confirm = false
		};

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "a destructive apply without --confirm is refused in a non-interactive run");
		_logger.Received(1).WriteError(
			"Error: set-record-rights is destructive and needs confirmation. Re-run with --confirm to apply the change: "
			+ $"Grant 'read' at 'granted' for {GranteeGuid} on Contact 'rec-1'.");
		_rightsClient.DidNotReceive().ApplyChanges(Arg.Any<ApplyChangesRecordRef>(),
			Arg.Any<IReadOnlyList<RecordRightRow>>(), Arg.Any<CreatioRequestOptions>());
	}

	[TestCase("y", true)]
	[TestCase("Yes", true)]
	[TestCase("n", false)]
	[TestCase("", false)]
	[TestCase(" y", false)]
	[TestCase(null, false)]
	[Description("An interactive run without --confirm asks y/n: an answer that starts with y applies, any other cancels with exit 0.")]
	public void Execute_ShouldFollowAnswer_WhenInteractiveAndConfirmAbsent(string answer, bool applies) {
		// Arrange
		_isInputRedirected = false;
		_answer = answer;
		List<string> output = [];
		_logger.When(l => l.WriteWarning(Arg.Any<string>())).Do(call => output.Add("W " + call.Arg<string>()));
		_logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => output.Add("I " + call.Arg<string>()));
		SetRecordRightsOptions options = new() {
			Entity = "Contact", RecordId = "rec-1", Grantee = GranteeGuid,
			Operation = "read", Level = "granted", Confirm = false
		};
		string change = $"'read' at 'granted' for {GranteeGuid} on Contact 'rec-1'.";

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "a cancelled change is not a failure");
		output.Should().Equal([
			$"W About to apply a record-rights change: Grant {change}",
			"I Apply this change? (y/n)",
			applies ? $"I Granted {change}" : "I Record-rights change cancelled."
		], because: "the dialog of set-record-rights is a contract");
		_rightsClient.Received(applies ? 1 : 0).ApplyChanges(Arg.Any<ApplyChangesRecordRef>(),
			Arg.Any<IReadOnlyList<RecordRightRow>>(), Arg.Any<CreatioRequestOptions>());
	}
}
