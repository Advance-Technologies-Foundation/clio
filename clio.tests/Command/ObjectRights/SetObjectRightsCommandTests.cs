using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.ObjectRights;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Common.ObjectRights;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ObjectRights;

/// <summary>
/// <c>set-object-rights</c> end to end with the real planner: input validation, the read → plan → confirm → save →
/// read-back flow, the refusals, the dry run, and the report built from the plan and the read-back. The service
/// client is mocked, so these tests pin what the command asks it to save and what it tells the operator.
/// </summary>
[TestFixture]
[Property("Module", "Command")]
public class SetObjectRightsCommandTests : BaseCommandTests<SetObjectRightsOptions> {

	private const string GranteeText = "6a4c2f1e-8b3d-4e5a-9c7f-0d1e2b3a4c5d";
	private static readonly Guid Grantee = Guid.Parse(GranteeText);
	private static readonly Guid AllEmployees = Guid.Parse("a29a3ba5-4b0d-de11-9a51-005056c00008");

	private SetObjectRightsCommand _command;
	private IObjectRightsReader _reader;
	private RunningAsListedReader _rights;
	private IRuntimeEntitySchemaReader _runtimeReader;
	private IObjectRightsWriter _writer;
	private IGranteeLookup _granteeLookup;
	private IObjectRightsPackageBinder _binder;
	private IUnboundRoleFinder _unboundRoles;
	private IAdministratedObjectWriteLease _lease;
	private IOperationPermissionsSwitchStore _switchStore;
	private IInteractiveConsole _console;
	private ILogger _logger;
	private ObjectRightsState _saved;
	private List<string> _errors;
	private List<string> _infos;
	private List<string> _warnings;

	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<SetObjectRightsCommand>();
	}

	public override void TearDown() {
		_reader.ClearReceivedCalls();
		_runtimeReader.ClearReceivedCalls();
		_writer.ClearReceivedCalls();
		_granteeLookup.ClearReceivedCalls();
		_binder.ClearReceivedCalls();
		_unboundRoles.ClearReceivedCalls();
		_console.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_reader = Substitute.For<IObjectRightsReader>();
		_rights = new RunningAsListedReader(_reader);
		_runtimeReader = _rights.RuntimeReader;
		_writer = Substitute.For<IObjectRightsWriter>();
		_saved = null;
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(call => { _saved = (ObjectRightsState)call[2]; return ObjectRightsSaveResult.Saved; });
		_granteeLookup = Substitute.For<IGranteeLookup>();
		_granteeLookup.ResolveGranteeName(Arg.Any<Guid>(), Arg.Any<CreatioRequestOptions>()).Returns("Grantee");
		_console = Substitute.For<IInteractiveConsole>();
		_logger = Substitute.For<ILogger>();
		_errors = new List<string>();
		_infos = new List<string>();
		_warnings = new List<string>();
		_logger.When(l => l.WriteError(Arg.Any<string>())).Do(call => _errors.Add((string)call[0]));
		_logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => _infos.Add((string)call[0]));
		_logger.When(l => l.WriteWarning(Arg.Any<string>())).Do(call => _warnings.Add((string)call[0]));
		containerBuilder.AddTransient<IObjectRightsReader>(_ => _rights);
		containerBuilder.AddTransient(_ => _runtimeReader);
		containerBuilder.AddTransient(_ => _writer);
		containerBuilder.AddTransient(_ => _granteeLookup);
		_binder = ObjectRightsBinderStub.Binding();
		containerBuilder.AddTransient(_ => _binder);
		_unboundRoles = ObjectRightsBinderStub.UnboundRoles();
		containerBuilder.AddTransient(_ => _unboundRoles);
		_lease = ObjectRightsBinderStub.Lease();
		containerBuilder.AddTransient(_ => _lease);
		_switchStore = ObjectRightsBinderStub.SwitchStore();
		containerBuilder.AddTransient(_ => _switchStore);
		containerBuilder.AddTransient(_ => _console);
		containerBuilder.AddTransient(_ => _logger);
	}

	private static RoleOperationRights Row(Guid grantee, int position, string ops) =>
		new(grantee, grantee == AllEmployees ? "All employees" : "Grantee", position,
			ops.Contains('R'), ops.Contains('C'), ops.Contains('E'), ops.Contains('D'));

	private static ObjectRightsInfo Info(bool administered, params RoleOperationRights[] rows) =>
		new(true, "UsrFoo", "Foo", administered, rows);

	// The plan's read and the read right before the save return `before`; the read-back returns what the command saved
	// (or `readBack` when given).
	private void ObjectIs(ObjectRightsInfo before, ObjectRightsInfo readBack = null) =>
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => before, _ => before,
				_ => readBack ?? (_saved is null ? before : Info(_saved.AdministratedByOperations, _saved.Roles.ToArray())));

	// The running object: read for the plan and right before the save, then after it.
	private void RunsWith(RuntimeEntitySchemaResult beforeSave, params RuntimeEntitySchemaResult[] afterSave) =>
		_runtimeReader.GetByName("UsrFoo", Arg.Any<int>()).Returns(beforeSave, [beforeSave, .. afterSave]);

	private ObjectPermissionSwitches SentSwitches(string method) =>
		(ObjectPermissionSwitches)ReceivedCallLog.CallsTo(_writer, method).Should().ContainSingle(
			because: "the change is saved once").Which[1];

	private static SetObjectRightsOptions Options(string operations, Action<SetObjectRightsOptions> tweak = null) {
		SetObjectRightsOptions options = new() {
			EntitySchemaName = "UsrFoo", Grantee = GranteeText, Operations = operations, Confirm = true
		};
		tweak?.Invoke(options);
		return options;
	}

	// A call that only turns the switch: no grantee, no operations.
	private static SetObjectRightsOptions SwitchOptions(bool on, Action<SetObjectRightsOptions> tweak = null) {
		SetObjectRightsOptions options = new() {
			EntitySchemaName = "UsrFoo", EnableOperationPermissions = on, DisableOperationPermissions = !on, Confirm = true
		};
		tweak?.Invoke(options);
		return options;
	}

	private void ErrorContains(string text, string because) =>
		_errors.Should().Contain(message => message.Contains(text), because: because);

	private void NothingSaved() =>
		_writer.DidNotReceiveWithAnyArgs().Save(default, default, default, default);

	// ---- the flow ----

	[Test]
	[Description("A confirmed grant saves the planned state — the grantee's row at the lowest priority with exactly the requested operations — reads it back, and returns 0.")]
	public void Execute_ShouldSavePlannedState_WhenConfirmed() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(0, because: "the save succeeded and the read-back matches the plan");
		_saved.Should().NotBeNull(because: "a confirmed change is saved");
		_saved.Roles.Should().Equal(new[] { Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "RE") },
			because: "the grantee's row goes below the existing row with read and edit only");
		_reader.Received(3).GetObjectRights("UsrFoo", Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("A confirmed write takes the object's write lease, keyed by its code, shared with set-default-record-rights and set-column-rights; a preview takes none.")]
	public void Execute_ShouldTakeTheObjectsWriteLease_WhenWriting() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		_command.Execute(Options("read", o => { o.Confirm = false; o.Preview = true; }));
		int previewLeases = ReceivedCallLog.CallsTo(_lease, nameof(IAdministratedObjectWriteLease.Acquire)).Count;
		_command.Execute(Options("read,edit"));

		// Assert
		previewLeases.Should().Be(0, because: "a preview writes nothing");
		ReceivedCallLog.CallsTo(_lease, nameof(IAdministratedObjectWriteLease.Acquire)).Should().ContainSingle(
			because: "a write runs alone on its object").Which[0].Should().Be("UsrFoo", because: "it is keyed by the code");
	}

	[Test]
	[Description("The save goes out from the object read again under the lease, right before it, not from the plan's read.")]
	public void Execute_ShouldSaveFromTheFreshRead_WhenTheObjectIsUnchanged() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED"))
			with { Snapshot = new ObjectRightsSnapshot(new System.Text.Json.Nodes.JsonObject()) };
		ObjectRightsInfo fresh = before with { Snapshot = new ObjectRightsSnapshot(new System.Text.Json.Nodes.JsonObject()) };
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>()).Returns(_ => before, _ => fresh,
			_ => Info(_saved.AdministratedByOperations, _saved.Roles.ToArray()));

		// Act
		_command.Execute(Options("read,edit"));

		// Assert
		ReceivedCallLog.CallsTo(_writer, nameof(IObjectRightsWriter.Save)).Should().ContainSingle(because: "the change is saved")
			.Which[0].Should().BeSameAs(fresh.Snapshot, because: "the rows go out as they are right before the save");
	}

	[TestCase("row", TestName = "Execute_ShouldRefuse_WhenAnOperationRowChangedBeforeTheSave")]
	[TestCase("schema", TestName = "Execute_ShouldRefuse_WhenTheSchemaUIdChangedBeforeTheSave")]
	[TestCase("unread", TestName = "Execute_ShouldRefuse_WhenTheFreshReadFails")]
	[Description("The read under the lease right before the save refuses the call — nothing saved — when an operation row or the schema UId changed since the plan, or when it cannot read the object.")]
	public void Execute_ShouldRefuseBeforeTheSave_WhenTheFreshReadDoesNotMatch(string change) {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED"));
		ObjectRightsInfo fresh = change switch {
			"row" => Info(true, Row(AllEmployees, 0, "R")),
			"schema" => before with { SchemaUId = Guid.NewGuid() },
			_ => ObjectRightsInfo.ReadFailed("UsrFoo", "Access denied")
		};
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>()).Returns(before, fresh);
		string expected = change switch {
			"row" => "the operation rows changed",
			"schema" => "the schema UId is",
			_ => "could not be read again before the save"
		};

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(1, because: "the plan no longer matches the object, or the object cannot be checked");
		_errors.Should().Contain(m => m.Contains(expected), because: "the refusal says what changed");
		NothingSaved();
	}

	[Test]
	[Description("A switch another client changed while the prompt was open — here the column switch, which set-object-rights does not change — refuses the save: the fresh read under the lease differs from the plan's, and nothing is sent back.")]
	public void Execute_ShouldRefuse_WhenASwitchMovedBeforeTheSave() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED")) with { AdministratedByColumns = false };
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(before, before with { AdministratedByColumns = true });

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(1, because: "saving would send the column switch back as first read");
		_errors.Should().Contain(m => m.Contains("changed after the call read it") && m.Contains("column permissions are ON (were OFF)"),
			because: "the refusal names the switch that moved");
		NothingSaved();
	}

	[Test]
	[Description("A switch the call does not change that the object runs with another value for after the save: the call reports its own result and binds first, then warns.")]
	public void Execute_ShouldWarnAfterTheResult_WhenASwitchMovedAfterTheSave() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(true, false, false), ObjectRightsBinderStub.Running(true, true, false));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(0, because: "the call's own change landed as planned");
		ReceivedCallLog.CallsTo(_binder, nameof(IObjectRightsPackageBinder.Bind)).Should().ContainSingle(
			because: "the binding is written before the warning");
		_warnings.Should().Contain(m => m.Contains("after the save, column permissions are ON (were OFF)")
			&& m.Contains("This call did not change them: it sent them as they were right before the save.")
			&& m.Contains("Another client or a publish of the object may have changed them since."),
			because: "the moved switch is a separate warning");
	}

	[Test]
	[Description("A grant, a move and an exclusive grant on an object that runs with operation permissions ON send every switch as the object runs with it, also when the rights service lists the opposite values before and after the save, and report no change after the save.")]
	public void Execute_ShouldSendTheRunningSwitches_WhenTheServiceListsOtherValues(
		[Values("grant", "move", "exclusive")] string shape, [Values] bool columns, [Values] bool records) {
		// Arrange
		ObjectRightsInfo before = Info(false, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R"))
			with { AdministratedByColumns = !columns, AdministratedByRecords = !records };
		string method = shape switch {
			"grant" => nameof(IObjectRightsWriter.Save),
			"move" => nameof(IObjectRightsWriter.SaveRowLayout),
			_ => nameof(IObjectRightsWriter.SaveRows)
		};
		_writer.SaveRowLayout(default, default, default, default).ReturnsForAnyArgs(call => {
			_saved = (ObjectRightsState)call[2];
			return ObjectRightsSaveResult.Saved;
		});
		_writer.SaveRows(default, default, default, default, default).ReturnsForAnyArgs(call => {
			_saved = (ObjectRightsState)call[2];
			return ObjectRightsSaveResult.Saved;
		});
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>()).Returns(_ => before, _ => before,
			_ => before with { Roles = _saved.Roles });
		RunsWith(ObjectRightsBinderStub.Running(true, columns, records));
		SetObjectRightsOptions options = shape == "move"
			? Options(null, o => o.Position = 0)
			: Options("read,edit", o => o.Exclusive = shape == "exclusive");

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the rows landed as planned");
		SentSwitches(method).Should().Be(new ObjectPermissionSwitches(true, columns, records),
			because: "the platform applies what it is sent, so a value the object does not run with would change it");
		_infos.Should().Contain(m => m.Contains("operation permissions are ON, listed OFF")
			&& m.Contains($"column permissions are {(columns ? "ON, listed OFF" : "OFF, listed ON")}")
			&& m.Contains($"record permissions are {(records ? "ON, listed OFF" : "OFF, listed ON")}"),
			because: "get-object-rights shows other values than the call goes by");
		_warnings.Should().NotContain(m => m.Contains("after the save"), because: "the running switches did not move");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("A grant on an object the rights service lists ON but that runs OFF is refused without --enable-operation-permissions, naming both values and the flag: its rows would restrict nobody.")]
	public void Execute_ShouldRefuseTheGrant_WhenTheObjectIsListedOnButRunsOff(bool exclusive) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(false, false, false));

		// Act
		int exitCode = _command.Execute(Options("read,edit", o => o.Exclusive = exclusive));

		// Assert
		exitCode.Should().Be(1, because: "the call would describe rows as deciding access that decide nothing");
		_errors.Should().ContainSingle(because: "the refusal is one message").Which.Should()
			.Contain("Re-run with --enable-operation-permissions", because: "the flag that makes the rows decide is named")
			.And.Contain("operation permissions are OFF, listed ON", because: "both values are named");
		NothingSaved();
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("With --enable-operation-permissions the same grant plans the enable: the preview and the result say the switch is turned ON and name both values, and the save sends it ON.")]
	public void Execute_ShouldPlanTheEnable_WhenTheObjectIsListedOnButRunsOff(bool preview) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(false, false, false), ObjectRightsBinderStub.Running(true, false, false));

		// Act
		int exitCode = _command.Execute(Options("read,edit", o => {
			o.EnableOperationPermissions = true;
			o.Preview = preview;
			o.Confirm = !preview;
		}));

		// Assert
		exitCode.Should().Be(0, because: "the enable is named");
		_infos.Should().Contain(m => m.Contains("are turned ON: from then on its rows decide"),
			because: "for the running object the switch changes");
		_infos.Should().Contain(m => m.Contains("operation permissions are OFF, listed ON"), because: "both values are named");
		if (preview) {
			NothingSaved();
			return;
		}
		SentSwitches(nameof(IObjectRightsWriter.Save)).Operations.Should().BeTrue(because: "the call turns the switch on");
		StoreReceived(value: true, publishWhenStored: true);
	}

	[Test]
	[Description("A move on an object that runs OFF is planned as on an object whose rows decide nothing, and the save leaves the switch OFF, whatever the rights service lists.")]
	public void Execute_ShouldLeaveTheSwitchOff_WhenMovingARowOfAnObjectListedOnThatRunsOff() {
		// Arrange
		_writer.SaveRowLayout(default, default, default, default).ReturnsForAnyArgs(call => {
			_saved = (ObjectRightsState)call[2];
			return ObjectRightsSaveResult.Saved;
		});
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R"));
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>()).Returns(_ => before, _ => before,
			_ => before with { Roles = _saved.Roles });
		RunsWith(ObjectRightsBinderStub.Running(false, false, false));

		// Act
		int exitCode = _command.Execute(Options(null, o => o.Position = 0));

		// Assert
		exitCode.Should().Be(0, because: "a row can be moved while the rows decide nothing");
		SentSwitches(nameof(IObjectRightsWriter.SaveRowLayout)).Operations.Should().BeFalse(
			because: "a call that does not name the switch must not turn it on");
		_infos.Should().Contain(m => m.Contains("operation permissions are OFF, listed ON"), because: "both values are named");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A switch call that finds the object running with the value it asks for still saves and publishes when the rights service lists the other one, so get-object-rights reads it back.")]
	public void Execute_ShouldSaveTheSwitch_WhenOnlyTheListedValueDiffers(bool on) {
		// Arrange
		ObjectIs(Info(!on, Row(AllEmployees, 0, "RCED")), Info(on, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(on, false, false));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on));

		// Assert
		exitCode.Should().Be(0, because: "both values are as asked after the call");
		SentSwitches(nameof(IObjectRightsWriter.Save)).Operations.Should().Be(on, because: "the call names the switch");
		StoreReceived(value: on, publishWhenStored: true);
	}

	[Test]
	[Description("A virtual object the rights service lists without record permissions is sent with them OFF: the service refuses a save that sends them ON, whatever the running schema holds.")]
	public void Execute_ShouldSendRecordPermissionsOff_WhenTheObjectAllowsNone() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")) with { RecordPermissionsUnavailable = true });
		RunsWith(ObjectRightsBinderStub.Running(true, false, true));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(0, because: "the grant landed");
		SentSwitches(nameof(IObjectRightsWriter.Save)).Records.Should().BeFalse(because: "the service refuses ON for it");
		_infos.Should().NotContain(m => m.Contains("listed"), because: "OFF is what applies to such an object");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A call that turns operation permissions sends the value it was asked for and the other two switches as the object runs with them; its own switch is never reported as one it does not change.")]
	public void Execute_ShouldSendTheRequestedOperationSwitch_WhenTheCallTurnsIt(bool on) {
		// Arrange
		ObjectIs(Info(!on, Row(AllEmployees, 0, "RCED")) with { AdministratedByColumns = false },
			Info(on, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(!on, true, true), ObjectRightsBinderStub.Running(on, true, true));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on));

		// Assert
		exitCode.Should().Be(0, because: "the switch was turned as asked");
		SentSwitches(nameof(IObjectRightsWriter.Save)).Should().Be(new ObjectPermissionSwitches(on, Columns: true, Records: true),
			because: "only the named switch changes");
		_warnings.Should().NotContain(m => m.Contains("after the save"), because: "the call checks the switch it turns on its own");
	}

	[Test]
	[Description("On a call that changes rows only, an operation switch that moved in the running object after the save fails the call: the rows it reports would decide nothing.")]
	public void Execute_ShouldFail_WhenTheOperationSwitchMovedAfterARowSave() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(true, false, false), ObjectRightsBinderStub.Running(false, false, false));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(1, because: "the rows apply only while that switch is on");
		ErrorContains("operation permissions are OFF, the plan left them ON", because: "the error names the difference");
		_warnings.Should().NotContain(m => m.Contains("after the save"), because: "the error already says it");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A call that turns the switch fails when get-object-rights reads it as asked but the object does not run with it.")]
	public void Execute_ShouldFail_WhenTheObjectDoesNotRunWithTheTurnedSwitch(bool on) {
		// Arrange
		ObjectIs(Info(!on, Row(AllEmployees, 0, "RCED")), Info(on, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(!on, false, false));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on));

		// Assert
		exitCode.Should().Be(1, because: "the switch the object runs with is the one that decides access");
		ErrorContains($"operation permissions are {(on ? "OFF" : "ON")}, the plan turned them {(on ? "ON" : "OFF")}",
			because: "the error names the difference");
	}

	[TestCase("operation")]
	[TestCase("column")]
	[TestCase("record")]
	[Description("A switch the object runs with that changed between the plan and the save refuses the call: the plan was made on the other value.")]
	public void Execute_ShouldNotSave_WhenARunningSwitchChangedSinceThePlan(string moved) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_runtimeReader.GetByName("UsrFoo", Arg.Any<int>()).Returns(ObjectRightsBinderStub.Running(true, true, true),
			ObjectRightsBinderStub.Running(moved != "operation", moved != "column", moved != "record"));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(1, because: "the plan no longer describes the object");
		_errors.Should().ContainSingle(line => line.Contains($"{moved} permissions") && line.Contains("changed after the call read it"),
			because: "the refusal names what changed");
		NothingSaved();
	}

	[Test]
	[Description("When the switches the object runs with cannot be read for the plan, or again right before the save, nothing is sent and the error says why.")]
	public void Execute_ShouldNotSave_WhenTheRunningSwitchesCannotBeRead(
		[Values("failed", "operations", "columns", "records")] string missing, [Values] bool forThePlan) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RuntimeEntitySchemaResult Unread() => missing == "failed"
			? throw new System.Net.WebException("The connection was closed")
			: ObjectRightsBinderStub.Running(missing == "operations" ? null : true, missing == "columns" ? null : true,
				missing == "records" ? null : true);
		_runtimeReader.GetByName("UsrFoo", Arg.Any<int>()).Returns(
			_ => forThePlan ? Unread() : ObjectRightsBinderStub.Running(true, false, false), _ => Unread());
		string reason = missing == "failed" ? "The connection was closed" : "does not contain all three";

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(1, because: "a save with a guessed switch could turn permissions on or off");
		_errors.Should().ContainSingle(m => m.Contains("the permission switches 'Foo' (UsrFoo) runs with could not be read")
			&& m.Contains(reason) && m.Contains("nothing was changed"), because: "the refusal names what was not read");
		NothingSaved();
	}

	[Test]
	[Description("When the running switches cannot be read after the save, the call keeps its own result and warns that the check did not run.")]
	public void Execute_ShouldKeepItsResultAndWarn_WhenTheRunningSwitchesCannotBeReadBack() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_runtimeReader.GetByName("UsrFoo", Arg.Any<int>()).Returns(_ => ObjectRightsBinderStub.Running(true, false, true),
			_ => ObjectRightsBinderStub.Running(true, false, true),
			_ => throw new System.Net.WebException("The connection was closed"));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(0, because: "the call's own change was read back as planned");
		_warnings.Should().ContainSingle(m => m.Contains("could not be read back (The connection was closed)")
			&& m.Contains("was not checked"), because: "a check that did not run is said, not taken for a pass");
	}

	[Test]
	[Description("When the read-back of the object uses up the call's time limit, the running switches are not requested any more: the call keeps its own result and warns that the check did not run.")]
	public void Execute_ShouldKeepItsResultAndWarn_WhenNoTimeIsLeftToReadTheRunningSwitchesBack() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED"));
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>()).Returns(_ => before, _ => before,
			call => {
				RequestDeadline deadline = ((CreatioRequestOptions)call[1]).Deadline;
				System.Threading.SpinWait.SpinUntil(() => deadline.IsSpent);
				return before with { Roles = _saved.Roles };
			});

		// Act
		int exitCode = _command.Execute(Options("read,edit", o => {
			o.TimeOut = 100;
			o.CallBudget = TimeSpan.FromSeconds(2);
		}));

		// Assert
		exitCode.Should().Be(0, because: "the call's own change was read back as planned");
		ReceivedCallLog.CallsTo(_runtimeReader, nameof(IRuntimeEntitySchemaReader.GetByName)).Should().HaveCount(2,
			because: "a request past the time limit is not sent");
		_warnings.Should().ContainSingle(m => m.Contains("time limit of 2 s is spent") && m.Contains("was not checked"),
			because: "a check that did not run is said, not taken for a pass");
	}

	[Test]
	[Description("When the object itself cannot be read back, the running switches still are: a switch the call does not change that moved is said after the failure.")]
	public void Execute_ShouldStillReadTheRunningSwitches_WhenTheObjectCannotBeReadBack() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")), ObjectRightsInfo.ReadFailed("UsrFoo", "HTTP 500", false));
		RunsWith(ObjectRightsBinderStub.Running(true, false, false), ObjectRightsBinderStub.Running(true, true, false));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(1, because: "the change was not verified");
		ErrorContains("saved, but NOT verified", because: "the failed read-back is the call's result");
		_warnings.Should().ContainSingle(m => m.Contains("after the save, column permissions are ON (were OFF)"),
			because: "a failed read of the rows does not hide what was read");
	}

	[Test]
	[Description("Every read of the running switches is bounded by the call's request timeout.")]
	public void Execute_ShouldBoundTheRunningSwitchReads_WhenSaving() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		_command.Execute(Options("read,edit", o => o.TimeOut = 20_000));

		// Assert
		ReceivedCallLog.CallsTo(_runtimeReader, nameof(IRuntimeEntitySchemaReader.GetByName)).Select(call => call[1])
			.Should().Equal(new object[] { 20_000, 20_000, 20_000 },
				because: "a hung read must not outlast the caller's limit");
	}

	[Test]
	[Description("The lease a write takes is disposed after the read-back and the binding.")]
	public void Execute_ShouldDisposeTheLease_WhenTheWriteEnds() {
		// Arrange
		IDisposable held = Substitute.For<IDisposable>();
		_lease.Acquire(default).ReturnsForAnyArgs(held);
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		_command.Execute(Options("read,edit"));

		// Assert
		ReceivedCallLog.CallsTo(held, nameof(IDisposable.Dispose)).Should().ContainSingle(
			because: "the next write of the object may run");
	}

	[Test]
	[Description("A write whose object's lease another call holds is refused after the prompt, before the fresh read and the save.")]
	public void Execute_ShouldRefuse_WhenAnotherWriteHoldsTheLease() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_lease.Acquire(default).ReturnsForAnyArgs(_ => throw new InvalidOperationException("another call is changing"));

		// Act
		int exitCode = _command.Execute(Options("read,edit"));

		// Assert
		exitCode.Should().Be(1, because: "two writes of one object would revert each other's switches");
		_errors.Should().Contain(m => m.Contains("another call is changing"), because: "the refusal says why");
		ReceivedCallLog.CallsTo(_reader, nameof(IObjectRightsReader.GetObjectRights)).Should().ContainSingle(
			because: "only the plan's read happens: the lease is taken after the prompt, before the fresh read");
		NothingSaved();
	}

	[Test]
	[Description("A preview writes nothing, prints what the call would change, and returns 0.")]
	public void Execute_ShouldNotSave_WhenPreview() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Confirm = false; o.Preview = true; }));

		// Assert
		exitCode.Should().Be(0, because: "a preview of an allowed change is not a failure");
		NothingSaved();
		_infos.Should().Contain(m => m.StartsWith("PREVIEW"), because: "a dry run says that nothing was changed");
		_infos.Should().Contain(m => m.Contains("Rows above the grantee's row"),
			because: "the preview names the rows that can shadow the new grant");
	}

	[Test]
	[Description("A change already in place is reported as no change, nothing is saved, and the exit code is 0.")]
	public void Execute_ShouldReportNoChange_WhenAlreadyInRequestedState() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "RCE")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(0, because: "an idempotent re-run is a success");
		NothingSaved();
		_infos.Should().Contain(m => m.Contains("at position 0 already has [read/create/edit] (no change)"),
			because: "a re-run says which row already holds the operations");
	}

	[Test]
	[Description("A revoke for a grantee with no row changes nothing and says so from the row, without a conclusion about what its members can reach through other rows.")]
	public void Execute_ShouldSayThereIsNothingToRevoke_WhenGranteeHasNoRow() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Revoke = true; }));

		// Assert
		exitCode.Should().Be(0, because: "nothing is to be changed");
		NothingSaved();
		_infos.Should().Contain(m => m.Contains("has no row, so there is nothing to revoke (no change)"),
			because: "the result states the row fact, not 'already in the requested state'");
	}

	[Test]
	[Description("A revoke keeps the grantee's row with the operations cleared — it never removes the row.")]
	public void Execute_ShouldKeepRevokedRow_WhenRevoking() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Revoke = true; }));

		// Assert
		exitCode.Should().Be(0, because: "the revoke is allowed: All employees still grants something");
		_saved.Roles.Should().Equal(new[] { Row(Grantee, 0, ""), Row(AllEmployees, 1, "RCED") },
			because: "removing the row would hand the role's members All employees' rights");
	}

	// ---- explicit transitions ----

	[Test]
	[Description("A grant on an object that does not use operation permissions is refused without --enable-operation-permissions; nothing is saved.")]
	public void Execute_ShouldRefuse_WhenGrantWouldEnableWithoutFlag() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "turning operation permissions on must be named");
		NothingSaved();
		ErrorContains("--enable-operation-permissions", because: "the refusal names the flag to pass");
	}

	[Test]
	[Description("With --enable-operation-permissions the grant turns operation permissions on and keeps the All employees row.")]
	public void Execute_ShouldEnable_WhenFlagGiven() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit", tweak: o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(0, because: "the caller named the transition");
		_saved.AdministratedByOperations.Should().BeTrue(because: "the switch goes on");
		_saved.Roles.Should().Contain(Row(AllEmployees, 0, "RCED"),
			because: "the All employees row the read synthesized is kept, so the save stores it");
	}

	private void StoreAnswers(OperationPermissionsSwitchStatus status, string error = null) =>
		_switchStore.Write(default, default, default, default, default, default).ReturnsForAnyArgs(
			new OperationPermissionsSwitchResult(status, error));

	private void StoreReceived(bool value, bool publishWhenStored) =>
		_switchStore.Received(1).Write("UsrFoo", ObjectRightsBinderStub.PackageName, Arg.Any<Guid>(), value,
			publishWhenStored, Arg.Any<CreatioRequestOptions>());

	[Test]
	[Category("Unit")]
	[Description("QA-045: turning operation permissions on stores the switch in the object's schema layer of the package that receives the rows, after the rows are saved and before the read-back, and asks for a publish because get-object-rights read OFF before the call.")]
	public void Execute_ShouldStoreTheSwitchInTheSchemaAfterTheRows_WhenEnabling() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		StoreAnswers(OperationPermissionsSwitchStatus.Stored);

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(0, because: "the rows were saved, the switch was stored and the read-back matches");
		StoreReceived(value: true, publishWhenStored: true);
		Received.InOrder(() => {
			_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>());
			_switchStore.Write("UsrFoo", ObjectRightsBinderStub.PackageName, Arg.Any<Guid>(), true, true,
				Arg.Any<CreatioRequestOptions>());
			_binder.Bind(Arg.Any<ObjectRightsBindingTarget>(), "UsrFoo", Arg.Any<Guid>());
		});
		_infos.Should().Contain(m => m.Contains("stored ON in the object's schema layer in package 'UsrApp'"),
			because: "the result says where the switch was stored");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 M1: the switch store gets the call's own request timeout, attempts and retry delay, not fresh defaults.")]
	public void Execute_ShouldPassTheCallsLimitsToTheStore_WhenEnabling() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		StoreAnswers(OperationPermissionsSwitchStatus.Stored);

		// Act
		_command.Execute(Options("read", o => {
			o.EnableOperationPermissions = true; o.TimeOut = 25_000; o.MaxAttempts = 1; o.RetryDelay = 2;
		}));

		// Assert
		_switchStore.Received(1).Write("UsrFoo", ObjectRightsBinderStub.PackageName, Arg.Any<Guid>(), true, true,
			Arg.Is<CreatioRequestOptions>(r => r.TimeOut == 25_000 && r.MaxAttempts == 1 && r.RetryDelay == 2));
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 M1: a call that turns the switch is refused before any write when its time limit cannot cover the row save, the schema save, the publish and the read-backs; the same limit would let a plain grant through.")]
	public void Execute_ShouldSendNothing_WhenTheTimeLimitCannotCoverTheSwitchWrite() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => {
			o.EnableOperationPermissions = true; o.TimeOut = 25_000; o.CallBudget = TimeSpan.FromSeconds(100);
		}));

		// Assert
		exitCode.Should().Be(1, because: "a write that cannot finish within the call is not started");
		ErrorContains("the schema save of the switch, its publish and the read-backs need",
			because: "the refusal names what needs the time");
		ErrorContains("nothing was changed", because: "nothing was sent");
		NothingSaved();
		_switchStore.DidNotReceiveWithAnyArgs().Write(default, default, default, default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Round 5 item 1: re-running the same enable on an object whose layer and get-object-rights already read ON and whose rows are in place (a server that died before the binding) saves no row, saves and publishes no schema, and binds the rows.")]
	public void Execute_ShouldOnlyBindTheRows_WhenReRunOnAStoredAndOnObject() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));
		Clio.Command.EntitySchemaDesigner.IRemoteEntitySchemaDesignerClient designer =
			Substitute.For<Clio.Command.EntitySchemaDesigner.IRemoteEntitySchemaDesignerClient>();
		designer.GetSchemaDesignItem(Arg.Any<Clio.Command.EntitySchemaDesigner.GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<Clio.Command.EntitySchemaDesigner.EntityDesignSchemaDto> {
				Success = true,
				Schema = new Clio.Command.EntitySchemaDesigner.EntityDesignSchemaDto { Name = "UsrFoo", AdministratedByOperations = true }
			});
		Clio.Command.EntitySchemaDesigner.IEntitySchemaPublisher publisher =
			Substitute.For<Clio.Command.EntitySchemaDesigner.IEntitySchemaPublisher>();
		SetObjectRightsCommand command = new(_rights, _runtimeReader, _writer, new ObjectRightsPlanner(), _granteeLookup,
			new ObjectRightsReadBackVerifier(), _binder, _unboundRoles, _lease, new OperationPermissionsSwitchStore(designer, publisher),
			_console, _logger);

		// Act
		int exitCode = command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(0, because: "everything was already in place but the binding");
		NothingSaved();
		designer.DidNotReceiveWithAnyArgs().SaveSchema(default, default);
		publisher.DidNotReceiveWithAnyArgs().PublishSavedChanges(default, default, default, default, default, default);
		_binder.Received(1).Bind(Arg.Any<ObjectRightsBindingTarget>(), "UsrFoo", Arg.Any<Guid>());
	}

	[TestCase(true, TestName = "Execute_ShouldChangeNothing_WhenCancelledBeforeTheFirstWrite_RowsChange")]
	[TestCase(false, TestName = "Execute_ShouldChangeNothing_WhenCancelledBeforeTheFirstWrite_RowsInPlace")]
	[Category("Unit")]
	[Description("Round 5 item 4: a call whose caller cancelled before its first write sends no row save, no switch store and no binding, and says nothing was changed.")]
	public void Execute_ShouldChangeNothing_WhenCancelledBeforeTheFirstWrite(bool rowsChange) {
		// Arrange
		ObjectIs(rowsChange
			? Info(false, Row(AllEmployees, 0, "RCED"))
			: Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));
		using System.Threading.CancellationTokenSource cancel = new();
		cancel.Cancel();

		// Act
		int exitCode = _command.Execute(Options("read", o => {
			o.EnableOperationPermissions = true; o.WriteGate = new ObjectRightsWriteGate(cancel.Token);
		}));

		// Assert
		exitCode.Should().Be(1);
		ErrorContains("cancelled before its first write. Nothing was changed.", because: "the cancel came in time");
		NothingSaved();
		_switchStore.DidNotReceiveWithAnyArgs().Write(default, default, default, default, default, default);
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Round 5 nit: a publish that got no answer says the configuration may have been published and the build may still run, not that nothing was published, and tells the caller to wait and re-run.")]
	public void Execute_ShouldSayMayHaveBeenPublished_WhenThePublishGotNoAnswer() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		StoreAnswers(OperationPermissionsSwitchStatus.PublishOutcomeUnknown, "The operation has timed out.");

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1);
		ErrorContains("the publish was sent, but it got no usable answer", because: "the step is named");
		ErrorContains("may have been published", because: "the build may have run");
		ErrorContains("Wait a few minutes, then run the same call again", because: "the repair is named");
		_errors.Should().NotContain(m => m.Contains("Nothing was published"));
	}

	[Test]
	[Category("Unit")]
	[Description("Round 4 MJ1: the time gate counts the publish by its real cost (the OData gate's wait plus the build), not as one request: a limit that covered seven 25 s requests no longer lets the row save go out.")]
	public void Execute_ShouldSendNothing_WhenTheTimeLimitCoversRequestsButNotThePublish() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => {
			o.EnableOperationPermissions = true; o.TimeOut = 25_000; o.CallBudget = TimeSpan.FromSeconds(250);
		}));

		// Assert
		exitCode.Should().Be(1, because: "6 requests of 25 s plus a 135 s publish do not fit in 250 s");
		ErrorContains("nothing was changed", because: "nothing was sent");
		NothingSaved();
	}

	[Test]
	[Category("Unit")]
	[Description("Round 4 NIT: a failed database structure save is named as that step, not as the publish.")]
	public void Execute_ShouldNameTheFailedStep_WhenTheStructureSaveFails() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		_switchStore.Write(default, default, default, default, default, default).ReturnsForAnyArgs(
			new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.StoredNotPublished, "boom",
				OperationPermissionsSwitchStore.DbStructureStep));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1);
		ErrorContains("but saving the object's database structure failed: boom", because: "the step that failed is named");
		_errors.Should().NotContain(m => m.Contains("publishing the configuration failed"),
			because: "the publish was never sent");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 4 m2: when the published switch still reads the old value, the error does not promise that waiting fixes it: it names a dependent package's layer as a cause and compile-creatio as the manual fallback.")]
	public void Execute_ShouldNameTheManualFallback_WhenThePublishedSwitchStillReadsTheOldValue() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, ""));
		ObjectIs(before);
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => before, _ => Info(false, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));
		StoreAnswers(OperationPermissionsSwitchStatus.Published);

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1);
		ErrorContains("Publishing again does not change that when a layer of the object's schema in a package that depends on",
			because: "a re-run would only publish again");
		ErrorContains("compile-creatio", because: "the manual fallback is named");
		_errors.Should().NotContain(m => m.Contains("until the rights service applies it"),
			because: "waiting does not fix an overriding layer");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 M2: turning operation permissions off stores OFF in the schema too, asking for a publish because get-object-rights read ON before the call.")]
	public void Execute_ShouldStoreTheSwitchOff_WhenDisabling() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "RCED")));
		StoreAnswers(OperationPermissionsSwitchStatus.Stored);

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false));

		// Assert
		exitCode.Should().Be(0, because: "the switch was stored OFF and read back OFF");
		StoreReceived(value: false, publishWhenStored: true);
	}

	[TestCase(true, true, "The object runs with operation permissions ON now, so it is restricted by its rows.")]
	[TestCase(true, false, "The object still runs with operation permissions OFF now, so it is open to all internal users.")]
	[TestCase(false, false, "The object runs with operation permissions OFF now, so it is open to all internal users.")]
	[TestCase(false, true, "The object still runs with operation permissions ON now, so it is restricted by its rows.")]
	[Category("Unit")]
	[Description("A refused schema save fails the call and binds nothing. The error says the package layer was not written, the rows were saved, what the object runs with now as read after the save, and that nobody knows whether a reload keeps it.")]
	public void Execute_ShouldSayWhatTheObjectRunsWith_WhenTheSchemaSaveIsRefused(bool enable, bool running, string now) {
		// Arrange
		ObjectIs(Info(!enable, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(!enable, false, false), ObjectRightsBinderStub.Running(running, false, false));
		StoreAnswers(OperationPermissionsSwitchStatus.NotStored, "SaveSchema answered success: false");
		string requested = enable ? "ON" : "OFF";

		// Act
		int exitCode = _command.Execute(SwitchOptions(enable));

		// Assert
		exitCode.Should().Be(1, because: "a switch that is not in the package layer is not stored");
		_errors.Should().ContainSingle(because: "the failure is one message").Which.Should()
			.Contain($"switch was NOT stored {requested} in the object's schema layer in package 'UsrApp': "
				+ "SaveSchema answered success: false. Nothing was published and the rows are not bound.",
				because: "the reader learns what did not happen and why")
			.And.Contain($"The rows were saved, and with them the request to turn operation permissions {requested}. {now} "
				+ "Whether that lasts after the application reloads is not known.",
				because: "access follows the switch the object runs with, and what a reload does depends on the version")
			.And.NotContain("undoes", because: "a reload does not restore the old value on every version");
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
	}

	[TestCase(true)]
	[TestCase(false)]
	[Category("Unit")]
	[Description("When the schema save is refused and the object's running switch cannot be read either, the error says so, names both possible states and the read that tells.")]
	public void Execute_ShouldSayTheRunningSwitchIsUnread_WhenTheSchemaSaveIsRefusedAndTheReadFails(bool enable) {
		// Arrange
		ObjectIs(Info(!enable, Row(AllEmployees, 0, "RCED")));
		_runtimeReader.GetByName("UsrFoo", Arg.Any<int>()).Returns(_ => ObjectRightsBinderStub.Running(!enable, false, false),
			_ => ObjectRightsBinderStub.Running(!enable, false, false),
			_ => throw new System.Net.WebException("The connection was closed"));
		StoreAnswers(OperationPermissionsSwitchStatus.NotStored, "SaveSchema answered success: false");

		// Act
		int exitCode = _command.Execute(SwitchOptions(enable));

		// Assert
		exitCode.Should().Be(1, because: "the switch is not stored");
		ErrorContains("clio could not read whether the object runs with them ON or OFF now (The connection was closed): it "
			+ "may be restricted by its rows or open to all internal users. Read it with get-entity-schema-properties "
			+ "without package-name.", because: "an unread state is not guessed, and the open one is named");
	}

	[Test]
	[Category("Unit")]
	[Description("When the row save used up the time the schema save and the publish need, the refusal says the rows were saved and what the object runs with now.")]
	public void Execute_ShouldSayWhatTheObjectRunsWith_WhenNoTimeIsLeftForTheSchemaSave() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(true, false, false), ObjectRightsBinderStub.Running(false, false, false));
		TimeSpan requestTimeout = TimeSpan.FromMilliseconds(100);
		TimeSpan storeNeeds = requestTimeout * (OperationPermissionsSwitchStore.DesignerRequests + 1)
			+ OperationPermissionsSwitchStore.PublishCost;
		_writer.Save(default, default, default, default).ReturnsForAnyArgs(call => {
			RequestDeadline deadline = ((CreatioRequestOptions)call[3]).Deadline;
			System.Threading.SpinWait.SpinUntil(() => deadline.Remaining < storeNeeds);
			return ObjectRightsSaveResult.Saved;
		});

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false, o => {
			o.TimeOut = (int)requestTimeout.TotalMilliseconds;
			o.CallBudget = storeNeeds + requestTimeout + TimeSpan.FromSeconds(2);
		}));

		// Assert
		exitCode.Should().Be(1, because: "the switch was not stored");
		ErrorContains("The schema save of the switch was not sent — the switch was not stored. The rows were saved, and with "
			+ "them the request to turn operation permissions OFF. The object runs with operation permissions OFF now, so it "
			+ "is open to all internal users. Whether that lasts after the application reloads is not known. The rows are "
			+ "not bound. Re-run the call.", because: "the reader must see that the object is open");
		_switchStore.DidNotReceiveWithAnyArgs().Write(default, default, default, default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("A call whose switch is stored reads the running switches three times, for the plan, right before the save and after it: the read for the failure text is not made.")]
	public void Execute_ShouldReadTheRunningSwitchesThreeTimes_WhenTheSwitchIsStored() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "RCED")));
		StoreAnswers(OperationPermissionsSwitchStatus.Stored);

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false));

		// Assert
		exitCode.Should().Be(0, because: "the switch was stored and read back");
		ReceivedCallLog.CallsTo(_runtimeReader, nameof(IRuntimeEntitySchemaReader.GetByName)).Should().HaveCount(3,
			because: "a request nobody needs costs the call's time");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 M2: a disable whose layer was stored OFF but whose publish failed says the layer holds OFF, the publish failed, the running application may already treat the object as open to all internal users, and that re-running repairs it.")]
	public void Execute_ShouldSayStoredButNotPublished_WhenThePublishFailsOnADisable() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "RCED")));
		StoreAnswers(OperationPermissionsSwitchStatus.StoredNotPublished, "BuildWorkspace failed");

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false));

		// Assert
		exitCode.Should().Be(1, because: "an unpublished switch is not in effect");
		ErrorContains("was stored OFF in the object's schema layer in package 'UsrApp', but publishing the configuration failed: BuildWorkspace failed",
			because: "the failure says what was stored and what failed");
		ErrorContains("may already treat the object as open to all internal users",
			because: "the disable already reached the running application");
		ErrorContains("The layer holds OFF as well, so a reload keeps the object open to all internal users.",
			because: "the layer holds the new value, so a reload keeps it rather than changing the state");
		ErrorContains("compile-creatio", because: "a manual fallback is named for a re-run that finds nothing to change");
		ErrorContains("Run the same call again", because: "a re-run publishes what is missing");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 M2: a schema save that got no answer says the switch may or may not be stored and names the reads that tell.")]
	public void Execute_ShouldSayOutcomeUnknown_WhenTheSchemaSaveTimesOut() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		RunsWith(ObjectRightsBinderStub.Running(false, false, false), ObjectRightsBinderStub.Running(true, false, false));
		StoreAnswers(OperationPermissionsSwitchStatus.OutcomeUnknown, "The operation has timed out.");

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1, because: "the outcome is unknown");
		ErrorContains("got no usable answer", because: "the failure says no answer came");
		ErrorContains("may or may not be stored", because: "the caller must not assume either way");
		ErrorContains("get-entity-schema-properties package-name='UsrApp'", because: "the read that tells is named");
		ErrorContains("The object runs with operation permissions ON now, so it is restricted by its rows. Whether that lasts "
			+ "after the application reloads is not known.", because: "the state now is read, and what a reload does is not known");
	}

	[Test]
	[Category("Unit")]
	[Description("QA-045: a confirmed enable whose rows are already in place and that the rights service already reads ON still checks the stored switch, without asking for a publish.")]
	public void Execute_ShouldStoreTheSwitch_WhenRowsAreUnchangedAndEnableIsRequested() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(0, because: "nothing about the rows has to change");
		NothingSaved();
		StoreReceived(value: true, publishWhenStored: false);
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 MINOR 3: when the unchanged-rows path stores or publishes the switch, it reads get-object-rights back and fails when the rights service still reads the old value.")]
	public void Execute_ShouldFail_WhenUnchangedRowsPathPublishesButTheRightsServiceStillReadsOff() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, ""));
		ObjectIs(before, readBack: Info(false, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => before, _ => Info(false, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));
		StoreAnswers(OperationPermissionsSwitchStatus.Published);

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1, because: "a switch the rights service does not read is not in effect");
		ErrorContains("get-object-rights reads operation permissions OFF", because: "the read-back decides");
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("When the unchanged-rows path publishes and get-object-rights reads the switch as asked, the call still fails when the object runs with the other value after the publish.")]
	public void Execute_ShouldFail_WhenUnchangedRowsPathPublishesButTheObjectRunsOff() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));
		_runtimeReader.GetByName("UsrFoo", Arg.Any<int>()).Returns(ObjectRightsBinderStub.Running(true, false, false),
			ObjectRightsBinderStub.Running(false, false, false));
		StoreAnswers(OperationPermissionsSwitchStatus.Stored);

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1, because: "the rows decide nothing while the object runs with the switch OFF");
		ErrorContains("but the object runs with operation permissions OFF", because: "the read-back decides");
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("When the unchanged-rows path publishes and the running switch cannot be read afterwards, the call keeps its result and warns that the check did not run.")]
	public void Execute_ShouldWarn_WhenUnchangedRowsPathPublishesAndTheRunningSwitchIsNotRead() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "")));
		_runtimeReader.GetByName("UsrFoo", Arg.Any<int>()).Returns(_ => ObjectRightsBinderStub.Running(true, false, false),
			_ => throw new System.Net.WebException("The connection was closed"));
		StoreAnswers(OperationPermissionsSwitchStatus.Stored);

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(0, because: "get-object-rights reads the switch as asked");
		_warnings.Should().ContainSingle(m => m.Contains("after the publish was not checked: The connection was closed"),
			because: "a check that did not run is said, not taken for a pass");
	}

	[Test]
	[Category("Unit")]
	[Description("QA-045: when the package that receives the rows holds no layer of the object's schema, a call that turns the switch is refused before any write, naming the schema's package.")]
	public void Execute_ShouldRefuseBeforeAnyWrite_WhenThePackageHoldsNoLayerOfTheSchema() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingTarget(
			"UsrRights", Guid.NewGuid(), ObjectRightsPackageBinder.BindingNameOf("UsrFoo"), ["UsrHrApp"]));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; o.Package = "UsrRights"; }));

		// Assert
		exitCode.Should().Be(1, because: "the switch cannot be stored in a package without a layer of the schema");
		ErrorContains("'UsrHrApp'", because: "the refusal names the schema's own package");
		ErrorContains("Nothing was changed", because: "the refusal comes before any write");
		NothingSaved();
		_switchStore.DidNotReceiveWithAnyArgs().Write(default, default, default, default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 MINOR 2: for a product object whose own package is locked the refusal names the real path, a replacing schema in an editable package.")]
	public void Execute_ShouldNameTheReplacingSchemaPath_WhenTheBasePackageIsLocked() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingTarget(
			"Custom", Guid.NewGuid(), ObjectRightsPackageBinder.BindingNameOf("UsrFoo"), ["CrtBase"],
			BasePackageLocked: true));

		// Act
		int exitCode = _command.Execute(Options("read", o => o.EnableOperationPermissions = true));

		// Assert
		exitCode.Should().Be(1, because: "the switch cannot be stored in 'Custom'");
		ErrorContains("Its own package is locked (a product object)", because: "the cause is named");
		ErrorContains("create a replacing object of it in such a package", because: "the usual remedy is named");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 MINOR 2: when the rows are already bound in a package without a layer of the schema, the refusal names that binding as the reason another package cannot be named.")]
	public void Execute_ShouldNameTheExistingBinding_WhenTheRowsAreBoundInAPackageWithoutALayer() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingTarget(
			"UsrRights", Guid.NewGuid(), ObjectRightsPackageBinder.BindingNameOf("UsrFoo"), ["UsrHrApp"],
			OwnBindingHere: true));

		// Act
		int exitCode = _command.Execute(Options("read", o => o.EnableOperationPermissions = true));

		// Assert
		exitCode.Should().Be(1, because: "the switch cannot be stored in 'UsrRights'");
		ErrorContains("already bound in 'UsrRights' (binding 'SysEntitySchemaOperationRight_UsrFoo')",
			because: "the binding that pins the package is named");
		ErrorContains("naming another package is refused while that binding exists", because: "the cause is named");
	}

	[Test]
	[Category("Unit")]
	[Description("QA-045 and round 3 MINOR 4: a preview of an enable stores nothing, and its facts — the same list the interactive confirmation shows — say the switch is also stored in the schema layer, when a publish runs, and that it can take minutes.")]
	public void Execute_ShouldStoreNothing_WhenPreviewingAnEnable() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => {
			o.EnableOperationPermissions = true; o.Confirm = false; o.Preview = true;
		}));

		// Assert
		exitCode.Should().Be(0, because: "a preview succeeds without writing");
		_switchStore.DidNotReceiveWithAnyArgs().Write(default, default, default, default, default, default);
		_infos.Should().Contain(m => m.Contains("The switch is also stored ON in the object's schema layer in package 'UsrApp'")
				&& m.Contains("if that layer holds the other value it is saved and the configuration published, which can take minutes"),
			because: "the plan names what the confirmed call stores, where, and when it publishes");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 MINOR 4: the interactive confirmation of an enable lists the schema save and publish among its facts.")]
	public void Execute_ShouldMentionTheSchemaSaveInTheConfirmation_WhenEnablingInteractively() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));
		_console.IsInteractive.Returns(true);
		_console.Prompt(Arg.Any<string>()).Returns(false);

		// Act
		_command.Execute(Options("read", o => { o.EnableOperationPermissions = true; o.Confirm = false; }));

		// Assert
		_infos.Concat(_warnings).Should().Contain(m => m.Contains("The switch is also stored ON in the object's schema layer"),
			because: "the person confirming sees that the call saves the schema and publishes");
		_warnings.Should().Contain(m => m.StartsWith("About to change object permissions: "),
			because: "the prompt names what the call changes");
		_infos.Should().Contain("Object-permissions change cancelled.", because: "the cancellation is said");
		NothingSaved();
	}

	[Test]
	[Description("A revoke on an object that does not use operation permissions is refused, and the refusal names the flag that turns them on first and points to the guidance for what that means.")]
	public void Execute_ShouldRefuse_WhenRevokingOnAnObjectThatIsNotAdministered() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Revoke = true; }));

		// Assert
		exitCode.Should().Be(1, because: "a revoke cannot restrict an object that is not administered");
		ErrorContains("is not administered by operation permissions", because: "the refusal says why");
		ErrorContains("turn operation permissions on first with a grant and --enable-operation-permissions",
			because: "the refusal names the transition to take first");
		ErrorContains("get-guidance object-rights", because: "what the transition means is the guidance's to explain");
		NothingSaved();
	}

	// ---- the switch alone ----

	[Test]
	[Description("--disable-operation-permissions alone turns the switch off and saves every row exactly as read — operations included — without looking up a grantee, and the result says the rows are kept.")]
	public void Execute_ShouldTurnTheSwitchOffAndKeepEveryRow_WhenDisableIsCalledAlone() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "RCED")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false));

		// Assert
		exitCode.Should().Be(0, because: "the call names the transition, and the read-back matches the plan");
		_saved.AdministratedByOperations.Should().BeFalse(because: "the switch goes off");
		_saved.Roles.Should().Equal(new[] { Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "RCED") },
			because: "only the switch changes: no row is emptied or moved");
		_infos.Should().Contain(m => m.Contains("operation permissions turned OFF; every row is kept as it is"),
			because: "the result names the switch and that the rows are kept");
		_granteeLookup.DidNotReceiveWithAnyArgs().ResolveGranteeName(default, default);
	}

	[Test]
	[Description("A disable that finds operation permissions already off — typically a retry — changes nothing, exits 0, and says what OFF means, so '(no change)' never reads as 'nobody has access'.")]
	public void Execute_ShouldReportNoChange_WhenDisableFindsTheSwitchAlreadyOff() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false));

		// Assert
		exitCode.Should().Be(0, because: "the state the call asks for is in place, so a retry is not a failure");
		_infos.Should().Contain(m => m.Contains("operation permissions are already OFF") && m.Contains("(no change)")
				&& m.Contains("available to all internal users"),
			because: "the result says why nothing changes and what OFF means");
		NothingSaved();
	}

	[Test]
	[Description("A disable of an administered object with no stored rows succeeds without a warning, although the object read back — now off — shows the All employees row the service synthesizes for an object with no stored rows.")]
	public void Execute_ShouldNotWarn_WhenADisableOfAnObjectWithNoStoredRowsReadsBackTheSynthesizedRow() {
		// Arrange
		ObjectIs(Info(true), readBack: Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false));

		// Assert
		exitCode.Should().Be(0, because: "the switch is off as planned");
		_saved.AdministratedByOperations.Should().BeFalse(because: "the switch goes off");
		_saved.Roles.Should().BeEmpty(because: "a disable writes no row");
		_warnings.Should().NotContain(m => m.Contains("Differs from the plan"),
			because: "the synthesized row is how the service renders an object with no stored rows, not a difference");
	}

	[Test]
	[Description("A preview of a disable writes nothing and states the facts the operator approves: the switch goes off, the object becomes available to all internal users, and every row is kept, listed.")]
	public void Execute_ShouldDescribeTheDisable_WhenPreviewed() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "RCED")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false, o => { o.Confirm = false; o.Preview = true; }));

		// Assert
		exitCode.Should().Be(0, because: "a preview of an allowed call is not a failure");
		NothingSaved();
		_infos.Should().Contain(m => m.Contains("PREVIEW") && m.Contains("Turn operation permissions OFF on 'Foo' (UsrFoo)"),
			because: "the summary names the call");
		_infos.Should().Contain(m => m.Contains("available to ALL internal users")
				&& m.Contains("[0] Grantee: read") && m.Contains("[1] All employees: read/create/edit/delete"),
			because: "the preview lists the rows the switch keeps, so the rows that stop applying can be named");
	}

	[Test]
	[Description("--enable-operation-permissions alone turns the switch on with the stored rows as they are and adds no row when an All employees row is stored.")]
	public void Execute_ShouldTurnTheSwitchOnWithTheStoredRows_WhenEnableIsCalledAlone() {
		// Arrange
		ObjectIs(Info(false, Row(Grantee, 0, "R"), Row(AllEmployees, 1, "RCED")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: true));

		// Assert
		exitCode.Should().Be(0, because: "the call names the transition");
		_saved.AdministratedByOperations.Should().BeTrue(because: "the switch goes on");
		_saved.Roles.Should().Equal(new[] { Row(Grantee, 0, "R"), Row(AllEmployees, 1, "RCED") },
			because: "only the switch changes");
		_infos.Should().Contain(m => m.Contains("operation permissions turned ON"), because: "the result names the switch");
		_granteeLookup.DidNotReceiveWithAnyArgs().ResolveGranteeName(default, default);
	}

	[Test]
	[Description("--enable-operation-permissions alone over stored rows without an All employees row adds one with every operation below them, as an enabling grant does, and the preview names it.")]
	public void Execute_ShouldAddTheAllEmployeesRow_WhenEnableIsCalledAloneOverRowsWithoutOne() {
		// Arrange
		ObjectIs(Info(false, Row(Grantee, 0, "R")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: true));

		// Assert
		exitCode.Should().Be(0, because: "the call names the transition, and the read-back shows the added row");
		_saved.AdministratedByOperations.Should().BeTrue(because: "the switch goes on");
		_saved.Roles.Should().Equal(new[] { Row(Grantee, 0, "R"), Row(AllEmployees, 1, "RCED") },
			because: "internal users keep their access through the added row, below the stored one");
		_infos.Should().Contain(m => m.Contains("An 'All employees' row with read/create/edit/delete is added at position 1"),
			because: "the facts name the row the enable adds");
	}

	[Test]
	[Description("--enable-operation-permissions alone on an object that already uses operation permissions changes nothing and exits 0, so a retry is safe.")]
	public void Execute_ShouldReportNoChange_WhenEnableFindsTheSwitchAlreadyOn() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: true));

		// Assert
		exitCode.Should().Be(0, because: "the state the call asks for is in place");
		_infos.Should().Contain(m => m.Contains("operation permissions are already ON") && m.Contains("(no change)"),
			because: "the result says why nothing changes");
		NothingSaved();
	}

	[Test]
	[Description("--enable-operation-permissions alone over stored rows that grant nothing is refused and writes nothing: every internal user would be cut off. The refusal names the rows and the way on — a grant in the same call.")]
	public void Execute_ShouldRefuseTheEnable_WhenNoRowWouldGrantAnything() {
		// Arrange
		ObjectIs(Info(false, Row(Grantee, 0, ""), Row(AllEmployees, 1, "")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: true));

		// Assert
		exitCode.Should().Be(1, because: "an administered object with no granting row is never an end state");
		ErrorContains("would leave no row on 'Foo' (UsrFoo) that grants any operation", because: "the refusal says why");
		ErrorContains("[1] All employees: no operations", because: "the refusal shows the rows it read");
		ErrorContains("--grantee, --operations and --enable-operation-permissions", because: "the refusal says how to go on");
		NothingSaved();
	}

	[Test]
	[Description("A revoke names the rows above the grantee's row — they decide first for a user who is also in those roles — and the row it keeps, without a conclusion about what the role's members can reach.")]
	public void Execute_ShouldNameTheRowsAbove_WhenPreviewingARevoke() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "R"), Row(Grantee, 1, "RCE")));

		// Act
		int exitCode = _command.Execute(Options("create", o => { o.Revoke = true; o.Confirm = false; o.Preview = true; }));

		// Assert
		exitCode.Should().Be(0, because: "a preview of an allowed revoke is not a failure");
		_infos.Should().Contain(m => m.Contains("stays at position 1 with [create] cleared; it now has read/edit"),
			because: "the preview states what the kept row holds afterwards");
		_infos.Should().Contain(m => m.Contains("Rows above the grantee's row") && m.Contains("[0] All employees: read"),
			because: "the rows above decide first for users who are also in those roles");
		_infos.Should().NotContain(m => m.Contains("denied to"), because: "the tool states row facts, not effective access");
	}

	[Test]
	[Description("A revoke that would leave no granting row is refused — a revoke never turns the switch off — and points at the disable as a call of its own.")]
	public void Execute_ShouldRefuse_WhenRevokeLeavesNoGrantingRow() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Revoke = true; }));

		// Assert
		exitCode.Should().Be(1, because: "nobody could reach the object after it");
		NothingSaved();
		ErrorContains("A revoke never turns operation permissions off", because: "the switch is not a side effect of a revoke");
		ErrorContains("--disable-operation-permissions only", because: "the refusal names the separate call that turns it off");
	}

	[Test]
	[Description("A padded object name is trimmed before it is read, and a security or system object named in the call is changed like any other: the name is in the arguments the host shows.")]
	public void Execute_ShouldChangeTheNamedSystemObject_WhenItsNameIsPadded() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "R")));

		// Act
		int exitCode = _command.Execute(Options("read,edit", o => { o.EntitySchemaName = "SysAdminUnit "; }));

		// Assert
		exitCode.Should().Be(0, because: "a named system object needs no separate opt-in");
		_reader.Received().GetObjectRights("SysAdminUnit", Arg.Any<CreatioRequestOptions>());
		_saved.Roles.Should().Contain(Row(Grantee, 1, "RE"), because: "the named change is saved");
	}

	[Test]
	[Description("Duplicate rows for the grantee are refused with their positions; nothing is saved.")]
	public void Execute_ShouldRefuse_WhenGranteeHasDuplicateRows() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, "R"), Row(Grantee, 2, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "which duplicate decides depends on the other rows");
		ErrorContains("positions 0, 2", because: "the refusal names where the duplicates are");
		NothingSaved();
	}

	// ---- confirmation ----

	[Test]
	[Description("Without --confirm a non-interactive run refuses and saves nothing.")]
	public void Execute_ShouldRefuse_WhenNotConfirmedAndNonInteractive() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_console.IsInteractive.Returns(false);

		// Act
		int exitCode = _command.Execute(Options("read,create,edit", tweak: o => { o.Confirm = false; }));

		// Assert
		exitCode.Should().Be(1, because: "a destructive change is never applied silently");
		NothingSaved();
	}

	[TestCase(true, 0, true, TestName = "Execute_ShouldApply_WhenInteractivePromptApproved")]
	[TestCase(false, 0, false, TestName = "Execute_ShouldCancel_WhenInteractivePromptDeclined")]
	[Description("An interactive run without --confirm asks y/n: yes applies, no cancels without saving.")]
	public void Execute_ShouldFollowPrompt_WhenInteractive(bool approved, int expectedExit, bool saves) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_console.IsInteractive.Returns(true);
		_console.Prompt(Arg.Any<string>()).Returns(approved);

		// Act
		int exitCode = _command.Execute(Options("read,create,edit", tweak: o => { o.Confirm = false; }));

		// Assert
		exitCode.Should().Be(expectedExit, because: "a cancelled change is not a failure");
		(_saved is not null).Should().Be(saves, because: "only an approved change is saved");
	}

	// ---- failures ----

	[Test]
	[Description("A schema name that resolves to no object fails with exit 1 and saves nothing.")]
	public void Execute_ShouldFail_WhenSchemaNotFound() {
		// Arrange
		ObjectIs(new ObjectRightsInfo(false, "UsrFoo", null, false, Array.Empty<RoleOperationRights>()));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "a typo in the object name must not report success");
		ErrorContains("the schema was not found", because: "the error says what is wrong");
		NothingSaved();
	}

	[Test]
	[Description("An object whose rights cannot be read fails with exit 1 and saves nothing.")]
	public void Execute_ShouldFail_WhenReadFails() {
		// Arrange
		ObjectIs(new ObjectRightsInfo(true, "UsrFoo", null, false, Array.Empty<RoleOperationRights>(), ReadError: "boom"));
		_reader.FindObjectsByTitle("UsrFoo", Arg.Any<CreatioRequestOptions>())
			.Returns(new[] { new ObjectTitleMatch("UsrOther", "UsrFoo") });

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "a failed read is never taken for 'available'");
		ErrorContains("boom", because: "the read error is surfaced");
		_reader.DidNotReceiveWithAnyArgs().FindObjectsByTitle(default, default);
		NothingSaved();
	}

	[Test]
	[Description("A code no object has, whose title lookup then fails, is reported with both facts, and nothing is saved.")]
	public void Execute_ShouldSayTheCodeNamesNoObject_WhenItsTitleLookupFails() {
		// Arrange
		ObjectIs(new ObjectRightsInfo(false, "UsrFoo", null, false, Array.Empty<RoleOperationRights>()));
		_reader.FindObjectsByTitle("UsrFoo", Arg.Any<CreatioRequestOptions>())
			.Returns(_ => throw new System.Net.Http.HttpRequestException("connection reset"));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(1, because: "the name names no object, and the title lookup did not answer");
		ErrorContains("no object has the code 'UsrFoo', and the lookup of the objects titled 'UsrFoo' failed: connection reset",
			because: "a typo is not taken for a passing fault");
		NothingSaved();
	}

	[Test]
	[Description("A grantee id that does not exist in SysAdminUnit fails before the object is read.")]
	public void Execute_ShouldFail_WhenGranteeNotFound() {
		// Arrange
		_granteeLookup.ResolveGranteeName(Arg.Any<Guid>(), Arg.Any<CreatioRequestOptions>()).Returns((string)null);

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "a grant to nobody must not report success");
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
	}

	[Test]
	[Description("A service failure while checking the grantee fails with exit 1 before the object is read.")]
	public void Execute_ShouldFail_WhenGranteeLookupThrows() {
		// Arrange
		_granteeLookup.ResolveGranteeName(Arg.Any<Guid>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => throw new InvalidOperationException("select failed"));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "the grantee could not be checked");
		ErrorContains("select failed", because: "the failure is surfaced");
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
	}

	[Test]
	[Description("A failed save whose read-back does not show the plan fails with exit 1, names the object and shows its state.")]
	public void Execute_ShouldFail_WhenSaveFails() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsSaveResult("no rights to save"));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "a failed save is never reported as done");
		ErrorContains("'Foo' (UsrFoo): the save failed (no rights to save)", because: "the error names the object and the cause");
		ErrorContains("rows [0] All employees: read/create/edit/delete", because: "the error shows the object as read back");
	}

	[Test]
	[Description("A save that reports an error — a timeout, for example — but whose read-back shows the planned state succeeds with a warning: the change landed.")]
	public void Execute_ShouldSucceed_WhenSaveReportsAnErrorButTheReadBackMatchesThePlan() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(call => {
				_saved = (ObjectRightsState)call[2];
				return new ObjectRightsSaveResult("the request timed out", OutcomeUnknown: true);
			});

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the object read back holds the planned change");
		_warnings.Should().Contain(m => m.Contains("the save reported an error (the request timed out), but the object "
			+ "read back matches the plan"), because: "the operator is told what happened");
		_infos.Should().Contain(m => m.Contains("granted [read]"), because: "the change is reported as done");
	}

	[Test]
	[Description("A failed save whose read-back fails too is an error that asks to read the object before retrying.")]
	public void Execute_ShouldFail_WhenSaveAndReadBackBothFail() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")),
			new ObjectRightsInfo(true, "UsrFoo", null, false, Array.Empty<RoleOperationRights>(), ReadError: "timeout"));
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsSaveResult("the request timed out", OutcomeUnknown: true));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(1, because: "nothing shows that the change landed");
		ErrorContains("on the read-back its operation permissions could not be read: timeout",
			because: "both failures are named");
		ErrorContains("may still be applied", because: "a save that got no answer can still land");
	}

	[Test]
	[Description("A save that got no answer and whose read-back does not show the plan fails, but says the change may still be applied and asks to re-read before retrying or reporting a failure: the save can land after the read-back.")]
	public void Execute_ShouldSayTheChangeMayStillLand_WhenTheSaveTimedOutAndTheReadBackShowsTheOldState() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED"));
		ObjectIs(before, readBack: before);
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsSaveResult("A task was canceled.", OutcomeUnknown: true));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(1, because: "nothing shows that the change landed yet");
		ErrorContains("the save got no usable answer (A task was canceled.) and may still be applied",
			because: "a hang is not reported as a change that did not happen");
		ErrorContains("Re-read the object with get-object-rights before retrying or reporting a failure",
			because: "the operator must look again before telling anyone the grant failed");
	}

	[Test]
	[Description("A save the service refused, rather than one that hung, fails without the may-still-land wording.")]
	public void Execute_ShouldNotSayTheChangeMayStillLand_WhenTheSaveWasRefused() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED"));
		ObjectIs(before, readBack: before);
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsSaveResult("no rights to save"));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(1, because: "a refused save is never reported as done");
		_errors.Should().NotContain(m => m.Contains("may still be applied"),
			because: "a save the service answered will not land later");
	}

	[Test]
	[Description("When the read-back after a successful save does not show the grantee's planned row, the call fails: a change that did not land is never reported as done.")]
	public void Execute_ShouldFail_WhenReadBackDoesNotMatchPlan() {
		// Arrange
		ObjectRightsInfo before = Info(true, Row(AllEmployees, 0, "RCED"));
		ObjectIs(before, readBack: before);

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "the grantee's row is missing from the object read back");
		ErrorContains("does not match the plan", because: "the error says the saved state differs");
	}

	[Test]
	[Description("The read-back is compared row by row, with positions: the grantee's row at another position fails the call even when its operations match.")]
	public void Execute_ShouldFail_WhenTheReadBackShowsTheGranteeRowAtAnotherPosition() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")),
			readBack: Info(true, Row(Grantee, 0, "RCE"), Row(AllEmployees, 1, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "the plan put the grantee's row at the lowest priority");
		ErrorContains("[1] Grantee: read/create/edit is missing", because: "the planned row is not where it was saved");
	}

	[Test]
	[Description("A read-back whose operation-permissions switch is not as planned fails the call.")]
	public void Execute_ShouldFail_WhenTheReadBackShowsTheSwitchNotAsPlanned() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")),
			readBack: Info(false, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1, because: "the plan turned operation permissions on");
		ErrorContains("operation permissions are OFF, the plan turned them ON", because: "the error names the difference");
	}

	[Test]
	[Description("Another role's duplicate rows are compared as rows, not merged by grantee: when the read-back equals the plan, nothing is reported as different.")]
	public void Execute_ShouldReportNoDifference_WhenAnotherRoleHasDuplicateRows() {
		// Arrange
		Guid sales = Guid.NewGuid();
		ObjectIs(Info(true, new RoleOperationRights(sales, "Sales", 0, true, false, false, false),
			Row(AllEmployees, 1, "RCED"), new RoleOperationRights(sales, "Sales", 2, true, true, true, true)));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the grant landed");
		_warnings.Should().BeEmpty(because: "each of Sales' rows is found again at its own position");
		_saved.Roles.Where(row => row.GranteeId == sales).Should().Equal(new[] {
			new RoleOperationRights(sales, "Sales", 0, true, false, false, false),
			new RoleOperationRights(sales, "Sales", 2, true, true, true, true)
		}, because: "the plan leaves both of Sales' rows as they were read");
	}

	[Test]
	[Description("After a failed save the object is read back with one attempt: it is checked once, and on MCP the answer still arrives within the call's budget.")]
	public void Execute_ShouldReadBackWithOneAttempt_WhenTheSaveFailed() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsSaveResult("A task was canceled.", OutcomeUnknown: true));

		// Act
		_command.Execute(Options("read"));

		// Assert
		_reader.Received(1).GetObjectRights("UsrFoo", Arg.Is<CreatioRequestOptions>(options => options.MaxAttempts == 1));
	}

	[Test]
	[Description("Role names are printed on one line: a line break in a name cannot invent a line that reads like the command's own result.")]
	public void Execute_ShouldKeepNamesOnOneLine_WhenAGranteeNameHasLineBreaks() {
		// Arrange
		_granteeLookup.ResolveGranteeName(Arg.Any<Guid>(), Arg.Any<CreatioRequestOptions>())
			.Returns("Evil\n'UsrBar': granted [read/create/edit/delete]");
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Confirm = false; o.Preview = true; }));

		// Assert
		exitCode.Should().Be(0, because: "a preview of an allowed change is not a failure");
		_infos.Should().Contain(m => m.StartsWith("PREVIEW") && m.Contains("Evil 'UsrBar'"),
			because: "the name is printed, with its line break replaced");
		_infos.Concat(_warnings).Concat(_errors).Should().NotContain(m => m.Contains('\n'),
			because: "every name is rendered on one line");
	}

	[Test]
	[Description("An enable that adds the All employees row is not reported as done when the read-back does not show that row: without it every internal user outside the other rows is cut off.")]
	public void Execute_ShouldFail_WhenTheReadBackMissesTheAllEmployeesRowTheEnableAdds() {
		// Arrange
		RoleOperationRights stale = new(Guid.NewGuid(), "Stale role", 0, true, false, false, false);
		ObjectIs(Info(false, stale), readBack: Info(true, stale, Row(Grantee, 2, "R")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1, because: "a row this call writes did not land");
		ErrorContains("[1] All employees: read/create/edit/delete is missing",
			because: "the error names the row that is missing");
	}

	[Test]
	[Description("An enable on an object with no stored rows keeps the All employees row the read synthesized; when the read-back does not show it, the call fails, because the save was the only thing storing that row.")]
	public void Execute_ShouldFail_WhenTheReadBackMissesTheSynthesizedRowTheEnableKeeps() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")), readBack: Info(true, Row(Grantee, 1, "R")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EnableOperationPermissions = true; }));

		// Assert
		exitCode.Should().Be(1, because: "the All employees row the call stores did not land");
		ErrorContains("[0] All employees: read/create/edit/delete is missing",
			because: "the error names the row that is missing");
	}

	[Test]
	[Description("The preview of an enable on stale rows without All employees names the rows that start to decide, the All employees row added below them and the grantee's row at the lowest priority.")]
	public void Execute_ShouldDescribeTheEnable_WhenPreviewingOnStaleRowsWithoutAllEmployees() {
		// Arrange
		RoleOperationRights stale = new(Guid.NewGuid(), "Stale role", 0, true, false, false, false);
		ObjectIs(Info(false, stale));

		// Act
		int exitCode = _command.Execute(Options("read", o => {
			o.EnableOperationPermissions = true; o.Confirm = false; o.Preview = true;
		}));

		// Assert
		exitCode.Should().Be(0, because: "a preview of an allowed change is not a failure");
		_infos.Should().Contain(m => m.Contains("Rows that start to decide: [0] Stale role: read."),
			because: "the stale row starts to decide once operation permissions are on");
		_infos.Should().Contain(m => m.Contains("added at position 1, below the existing rows"),
			because: "the All employees row goes below the stale row");
		_infos.Should().Contain(m => m.Contains("A row for the grantee is added at position 2, the lowest priority"),
			because: "only the grantee's row is at the lowest priority");
		NothingSaved();
	}

	[Test]
	[Description("The refusal of an unnamed enable names the rows that would start to decide and the All employees row that would be added below them.")]
	public void Execute_ShouldNameTheAllEmployeesRowInTheRefusal_WhenAnEnableIsNotNamed() {
		// Arrange
		ObjectIs(Info(false, new RoleOperationRights(Guid.NewGuid(), "Stale role", 0, true, false, false, false)));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(1, because: "turning operation permissions on must be named");
		ErrorContains("([0] Stale role: read); an 'All employees' row with read/create/edit/delete would be added below them",
			because: "the refusal shows everything the enable would change");
		NothingSaved();
	}

	[Test]
	[Description("A save that reports an error but lands, while another client changed another row, says the switch and the rows this call writes are as planned — not that the object matches the plan — and reports the other row.")]
	public void Execute_ShouldNotClaimAFullMatch_WhenAFailedSaveReadsBackWithOtherDifferences() {
		// Arrange
		RoleOperationRights someone = new(Guid.NewGuid(), "Someone", 2, true, false, false, false);
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")),
			readBack: Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R"), someone));
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsSaveResult("the request timed out", OutcomeUnknown: true));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the planned change landed");
		_warnings.Should().Contain(m => m.Contains("shows the switch and the rows this call writes as planned"),
			because: "the object as a whole differs from the plan");
		_warnings.Should().Contain(m => m.Contains("[2] Someone: read is not in the plan"),
			because: "the other client's row is reported");
	}

	[Test]
	[Description("A row that is in the read-back but not in the plan is reported as a fact, and the call still succeeds.")]
	public void Execute_ShouldReportUnplannedRow_WhenReadBackHasOne() {
		// Arrange
		ObjectRightsInfo readBack = Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "RCE"),
			new RoleOperationRights(Guid.NewGuid(), "Someone", 2, true, false, false, false));
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")), readBack);

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(0, because: "the planned change landed");
		_warnings.Should().Contain(m => m.Contains("[2] Someone: read is not in the plan"),
			because: "a row the plan did not write is reported as a fact");
	}

	[Test]
	[Description("When the read-back itself fails after a successful save, the call fails: nothing shows that the rows it writes landed, so the change is reported as saved but NOT verified.")]
	public void Execute_ShouldFail_WhenTheReadBackFailsAfterASuccessfulSave() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")),
			new ObjectRightsInfo(true, "UsrFoo", null, false, Array.Empty<RoleOperationRights>(), ReadError: "timeout"));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit"));

		// Assert
		exitCode.Should().Be(1, because: "an unverified change is never reported as a success");
		ErrorContains("saved, but NOT verified — on the read-back its operation permissions could not be read: timeout",
			because: "the operator is told the change was saved but could not be checked");
		_infos.Should().NotContain(m => m.Contains("granted [read"), because: "an unverified save is not reported as done");
	}

	// ---- naming the object: by its code, with its title shown ----

	[Test]
	[Description("The result names the object by its title next to its code when it has a title of its own, so the developer sees which object the code names.")]
	public void Execute_ShouldNameTheObjectByTitleAndCode_WhenItHasATitleOfItsOwn() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the grant is applied");
		_infos.Should().Contain(m => m.StartsWith("'Foo' (UsrFoo): granted [read]"),
			because: "the result names the object by its title and its code");
	}

	[Test]
	[Description("An object whose title is its code is named by the code alone.")]
	public void Execute_ShouldNameTheObjectByItsCode_WhenItsTitleIsTheCode() {
		// Arrange
		ObjectIs(new ObjectRightsInfo(true, "UsrFoo", "UsrFoo", true, new[] { Row(AllEmployees, 0, "RCED") }));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the grant is applied");
		_infos.Should().Contain(m => m.StartsWith("'UsrFoo': granted [read]"),
			because: "a title that is the code adds nothing to show");
	}

	[Test]
	[Description("An object found by its code is changed without a title lookup: the code always wins.")]
	public void Execute_ShouldNotLookUpATitle_WhenAnObjectHasTheCode() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		_command.Execute(Options("read"));

		// Assert
		_reader.DidNotReceiveWithAnyArgs().FindObjectsByTitle(default, default);
	}

	[Test]
	[Description("A name that is no object's code but is an object's title is refused with the code it belongs to, as run-process refuses a caption; that object is not read and nothing is saved.")]
	public void Execute_ShouldRefuseATitle_NamingItsCode_WhenNoObjectHasTheCode() {
		// Arrange
		_reader.GetObjectRights("Order", Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsInfo(false, "Order", null, false, Array.Empty<RoleOperationRights>()));
		_reader.FindObjectsByTitle("Order", Arg.Any<CreatioRequestOptions>())
			.Returns(new[] { new ObjectTitleMatch("UsrOrder", "Order") });

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EntitySchemaName = "Order"; }));

		// Assert
		exitCode.Should().Be(1, because: "a write names its object by its code");
		ErrorContains("'Order' is not an object code: it is the title of UsrOrder. Pass the code",
			because: "the refusal names the code to pass");
		_reader.DidNotReceive().GetObjectRights("UsrOrder", Arg.Any<CreatioRequestOptions>());
		NothingSaved();
	}

	[Test]
	[Description("A title that is not a schema identifier is refused with every object that has it, by title and code, and is never read as a code.")]
	public void Execute_ShouldRefuseATitle_ListingEveryObjectWithIt_WhenSeveralHaveIt() {
		// Arrange
		_reader.FindObjectsByTitle("Creatio functionality", Arg.Any<CreatioRequestOptions>())
			.Returns(new[] {
				new ObjectTitleMatch("Feature", "Creatio functionality"),
				new ObjectTitleMatch("UsrFeature", "Creatio functionality")
			});

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EntitySchemaName = "Creatio functionality"; }));

		// Assert
		exitCode.Should().Be(1, because: "a write names its object by its code");
		ErrorContains("it is the title of 2 objects: 'Creatio functionality' (code: Feature); "
			+ "'Creatio functionality' (code: UsrFeature)", because: "the refusal lists every object with the title");
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
		NothingSaved();
	}

	[Test]
	[Description("A name that is neither a schema identifier nor any object's title is refused; no object is read and nothing is saved.")]
	public void Execute_ShouldRefuseAName_WhenItIsNeitherACodeNorATitle() {
		// Arrange
		_reader.FindObjectsByTitle("Usr Foo", Arg.Any<CreatioRequestOptions>()).Returns(Array.Empty<ObjectTitleMatch>());

		// Act
		int exitCode = _command.Execute(Options("read,create,edit", o => { o.EntitySchemaName = "Usr Foo"; }));

		// Assert
		exitCode.Should().Be(1, because: "the name names no object");
		ErrorContains("is not an object code (letters, digits and '_' only), and no object has it as its title",
			because: "the refusal says the name is neither a code nor a title");
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
		NothingSaved();
	}

	[Test]
	[Description("A title lookup the service fails is reported as a failure, and nothing is saved.")]
	public void Execute_ShouldFail_WhenTheTitleLookupFails() {
		// Arrange
		_reader.FindObjectsByTitle("Usr Foo", Arg.Any<CreatioRequestOptions>())
			.Returns(_ => throw new System.Net.Http.HttpRequestException("connection reset"));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.EntitySchemaName = "Usr Foo"; }));

		// Assert
		exitCode.Should().Be(1, because: "the lookup did not answer");
		ErrorContains("the lookup of the objects titled 'Usr Foo' failed: connection reset",
			because: "a failed lookup is reported, not taken for 'no object has this title'");
		NothingSaved();
	}

	// ---- input validation ----

	private static IEnumerable<TestCaseData> InvalidInputs() {
		yield return new TestCaseData(Options("read,create,edit", tweak: o => { o.Grantee = "role-name"; }), "--grantee must be a SysAdminUnit id")
			.SetName("Execute_ShouldReject_WhenGranteeIsNotAGuid");
		yield return new TestCaseData(Options("read,own"), "unknown operation 'own'")
			.SetName("Execute_ShouldReject_WhenOperationIsUnknown");
		yield return new TestCaseData(Options(","), "no operation given")
			.SetName("Execute_ShouldReject_WhenOperationsAreOnlySeparators");
		yield return new TestCaseData(Options(""), "no operation given")
			.SetName("Execute_ShouldReject_WhenOperationsAreGivenEmpty");
		yield return new TestCaseData(Options(" "), "no operation given")
			.SetName("Execute_ShouldReject_WhenOperationsAreBlank");
		yield return new TestCaseData(Options("read,create,edit", tweak: o => { o.Operations = null; }),
				"--operations is required")
			.SetName("Execute_ShouldReject_WhenAGrantNamesNoOperations");
		yield return new TestCaseData(Options("read,create,edit", tweak: o => { o.Revoke = true; o.Operations = null; }),
				"--operations is required")
			.SetName("Execute_ShouldReject_WhenRevokeNamesNoOperations");
		yield return new TestCaseData(Options("read,write"), "unknown operation 'write'")
			.SetName("Execute_ShouldReject_WhenAnOperationIsTheRetiredWriteAlias");
		yield return new TestCaseData(Options("read,append"), "unknown operation 'append'")
			.SetName("Execute_ShouldReject_WhenAnOperationIsTheRetiredAppendAlias");
		yield return new TestCaseData(Options("read,own\nUsrFoo"), "unknown operation 'own UsrFoo'")
			.SetName("Execute_ShouldEchoTheUnknownOperationOnOneLine_WhenItHasALineBreak");
		yield return new TestCaseData(Options("read,create,edit", tweak: o => { o.Preview = true; }), "--preview writes nothing")
			.SetName("Execute_ShouldReject_WhenPreviewAndConfirmAreCombined");
		yield return new TestCaseData(Options("read,create,edit", tweak: o => { o.Revoke = true; o.EnableOperationPermissions = true; }),
			"--enable-operation-permissions applies to a grant").SetName("Execute_ShouldReject_WhenEnableIsCombinedWithRevoke");
		yield return new TestCaseData(Options("read,create,edit", tweak: o => { o.DisableOperationPermissions = true; }),
			"--disable-operation-permissions is a call of its own").SetName("Execute_ShouldReject_WhenDisableIsGivenWithAGrant");
		yield return new TestCaseData(
				Options("read", tweak: o => { o.Revoke = true; o.DisableOperationPermissions = true; }),
				"--disable-operation-permissions is a call of its own")
			.SetName("Execute_ShouldReject_WhenDisableIsGivenWithARevoke");
		yield return new TestCaseData(SwitchOptions(on: false, o => { o.Grantee = GranteeText; }),
				"--disable-operation-permissions is a call of its own")
			.SetName("Execute_ShouldReject_WhenDisableIsGivenWithAGrantee");
		yield return new TestCaseData(SwitchOptions(on: false, o => { o.Revoke = true; }),
				"--disable-operation-permissions is a call of its own")
			.SetName("Execute_ShouldReject_WhenDisableIsGivenWithRevokeAlone");
		yield return new TestCaseData(SwitchOptions(on: false, o => { o.EnableOperationPermissions = true; }),
				"turn the switch opposite ways")
			.SetName("Execute_ShouldReject_WhenEnableAndDisableAreCombined");
		yield return new TestCaseData(SwitchOptions(on: true, o => { o.EnableOperationPermissions = false; }),
				"name the change")
			.SetName("Execute_ShouldReject_WhenTheCallNamesNoChange");
		yield return new TestCaseData(SwitchOptions(on: true, o => { o.Grantee = GranteeText; }), "--operations is required")
			.SetName("Execute_ShouldReject_WhenAnEnablingGrantNamesNoOperations");
		yield return new TestCaseData(SwitchOptions(on: true, o => { o.Operations = "read"; }),
				"--grantee must be a SysAdminUnit id")
			.SetName("Execute_ShouldReject_WhenAnEnablingGrantNamesNoGrantee");
		yield return new TestCaseData(new SetObjectRightsOptions { EntitySchemaName = "UsrFoo", Revoke = true, Confirm = true },
				"--grantee must be a SysAdminUnit id")
			.SetName("Execute_ShouldReject_WhenRevokeIsGivenAlone");
	}

	[TestCase(new[] { "--grantee", GranteeText, "--operations", "read", "--allow-security-object" },
		ParserResultType.NotParsed, TestName = "Parse_ShouldRejectTheRetiredSecurityObjectOption_WhenItIsPassed")]
	[TestCase(new[] { "--grantee", GranteeText, "--operations", "read" }, ParserResultType.Parsed,
		TestName = "Parse_ShouldAcceptTheCall_WhenOperationsAreNamed")]
	[TestCase(new[] { "--disable-operation-permissions" }, ParserResultType.Parsed,
		TestName = "Parse_ShouldAcceptADisableAlone_WhenNoGranteeOrOperationsAreGiven")]
	[TestCase(new[] { "--enable-operation-permissions" }, ParserResultType.Parsed,
		TestName = "Parse_ShouldAcceptAnEnableAlone_WhenNoGranteeOrOperationsAreGiven")]
	[TestCase(new[] { "--grantee", GranteeText }, ParserResultType.Parsed,
		TestName = "Parse_ShouldLeaveTheOperationsCheckToTheCommand_WhenAGrantNamesNone")]
	[Description("The CLI parser refuses the retired --allow-security-object option, so a silently ignored option never reaches the command. --grantee and --operations are optional to the parser, because a call that only turns the switch has neither; the command requires both for a grant or revoke before anything is read (Execute_ShouldReject_WhenAGrantNamesNoOperations).")]
	public void Parse_ShouldEnforceTheOptionContract_WhenParsingTheCommandLine(string[] extra, ParserResultType expected) {
		// Arrange
		string[] args = new[] { "--entity-schema-name", "UsrFoo" }.Concat(extra).ToArray();

		// Act
		ParserResult<SetObjectRightsOptions> result = new Parser(settings => settings.HelpWriter = null)
			.ParseArguments<SetObjectRightsOptions>(args);

		// Assert
		result.Tag.Should().Be(expected, because: "the option contract is enforced before the command runs");
	}

	[TestCaseSource(nameof(InvalidInputs))]
	[Description("Invalid input is rejected with exit 1 before anything is read or written.")]
	public void Execute_ShouldReject_WhenInputIsInvalid(SetObjectRightsOptions options, string error) {
		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "invalid input never reaches the service");
		ErrorContains(error, because: "the error names what is wrong");
		_granteeLookup.DidNotReceiveWithAnyArgs().ResolveGranteeName(default, default);
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
		NothingSaved();
	}

	[Test]
	[Description("--operations is read case-insensitively, trimmed and de-duplicated: ' READ , edit,edit ' grants exactly read and edit.")]
	public void Execute_ShouldNormalizeOperations_WhenTheyAreCasedPaddedAndRepeated() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options(" READ , edit,edit "));

		// Assert
		exitCode.Should().Be(0, because: "every token names a known operation");
		_saved.Roles.Should().Equal(new[] { Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "RE") },
			because: "the grantee gets read and edit once each, nothing else");
		_infos.Should().Contain(message => message.Contains("granted [read/edit]"),
			because: "the result names the normalized operations");
	}

	// ---- the call's deadline (MCP) ----

	[Test]
	[Description("With a call budget, every read gets the shared deadline, and a save that has time for itself and its read-back is sent.")]
	public void Execute_ShouldPassTheDeadlineAndSave_WhenTheBudgetLeavesTimeForTheSave() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => {
			o.TimeOut = 25_000;
			o.CallBudget = TimeSpan.FromSeconds(100);
		}));

		// Assert
		exitCode.Should().Be(0, because: "100 s leave time for the save and the read-back");
		_saved.Should().NotBeNull(because: "the save was sent");
		_reader.Received(3).GetObjectRights("UsrFoo", Arg.Is<CreatioRequestOptions>(o =>
			o.Deadline != null && o.Deadline.Budget == TimeSpan.FromSeconds(100)));
		_granteeLookup.Received(1).ResolveGranteeName(Grantee, Arg.Is<CreatioRequestOptions>(o => o.Deadline != null));
	}

	[Test]
	[Description("When the reads leave less time than the save and the read-back may need (twice the request timeout), the save is not sent: the call fails before writing, so nothing changed and it can simply be re-run.")]
	public void Execute_ShouldNotSave_WhenTooLittleTimeIsLeftForTheSaveAndTheReadBack() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => {
			o.TimeOut = 25_000;
			o.CallBudget = TimeSpan.FromSeconds(40);
		}));

		// Assert
		exitCode.Should().Be(1, because: "a save that started now could outlast the call");
		ErrorContains("The save was not sent — nothing was changed", because: "the operator learns that nothing landed");
		NothingSaved();
	}

	// ---- the package binding (ENG-105290) ----

	[Test]
	[Description("After a confirmed grant the stored rows are bound to the package the binder resolved, and the result names the package and the binding.")]
	public void Execute_ShouldBindRows_AfterSuccessfulSave() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => o.Package = "UsrApp"));

		// Assert
		exitCode.Should().Be(0, because: "the rows were saved, verified and bound");
		_binder.Received(1).ResolveTarget("UsrFoo", Arg.Any<Guid>(), "UsrApp", Arg.Any<CreatioRequestOptions>());
		_binder.Received(1).Bind(Arg.Is<ObjectRightsBindingTarget>(t => t.PackageName == "UsrApp"), "UsrFoo",
			Arg.Any<Guid>());
		_infos.Should().Contain(line => line.Contains("Bound to package 'UsrApp'")
			&& line.Contains("SysEntitySchemaOperationRight_UsrFoo"), because: "the result names the binding it wrote");
		_infos.Should().Contain(line => line.Contains("travels with the binding"),
			because: "the result says whether the switch is in the binding's package");
	}

	[Test]
	[Description("A refused binding target (locked package) fails the call before any write.")]
	public void Execute_ShouldWriteNothing_WhenBindingTargetRefused() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(
			ObjectRightsBindingTarget.Refuse("Package 'CrtBase' is locked. Pass package='Custom'. Nothing was changed."));

		// Act
		int exitCode = _command.Execute(Options("read", o => o.Package = "CrtBase"));

		// Assert
		exitCode.Should().Be(1, because: "the rows could not be bound");
		NothingSaved();
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
		ErrorContains("package='Custom'", because: "the error names a package the caller can use");
	}

	[Test]
	[Description("A preview names the package and the binding it would write, and writes neither rows nor binding.")]
	public void Execute_ShouldNameBinding_WhenPreview() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Confirm = false; o.Preview = true; }));

		// Assert
		exitCode.Should().Be(0, because: "a preview succeeds without writing");
		NothingSaved();
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
		_infos.Should().Contain(line => line.Contains("would be bound to package 'UsrApp'")
			&& line.Contains("SysEntitySchemaOperationRight_UsrFoo"), because: "the preview names the binding target");
	}

	[Test]
	[Description("A call that changes no row still brings the binding in step, so re-running repairs a missed binding.")]
	public void Execute_ShouldBind_WhenNoRowChanges() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "nothing to change and the binding was written");
		NothingSaved();
		_binder.ReceivedWithAnyArgs(1).Bind(default, default, default);
	}

	[Test]
	[Description("A failed binding after a saved change fails the call, says the rights are in place and names the re-run.")]
	public void Execute_ShouldFail_WhenBindingFails() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_binder.Bind(default, default, default).ReturnsForAnyArgs(
			new ObjectRightsBindingResult(ObjectRightsBindingStatus.Failed, Error: "SaveSchema failed"));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(1, because: "the rows are not bound to the package");
		_saved.Should().NotBeNull(because: "the rows themselves were saved first");
		ErrorContains("NOT bound to package 'UsrApp'", because: "the error says which part did not land");
		ErrorContains("Run the same call again", because: "the error names how to complete the binding");
	}

	[Test]
	[Description("Rows already bound elsewhere are reported as a warning, with no second binding and exit 0.")]
	public void Execute_ShouldWarn_WhenRowsBoundElsewhere() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		ObjectRightsBindingTarget target = ObjectRightsBinderStub.Target() with {
			Existing = new ExistingObjectRightsBinding("ManualRights", "Custom")
		};
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(target);
		_binder.Bind(default, default, default).ReturnsForAnyArgs(
			new ObjectRightsBindingResult(ObjectRightsBindingStatus.LeftToExisting));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the rows are saved and already shipped by the existing binding");
		_warnings.Should().Contain(line => line.Contains("'ManualRights' of package 'Custom'")
			&& line.Contains("no second binding"), because: "the existing binding is named");
	}

	[Test]
	[Description("A role other than All employees is named as one that must exist with the same id on another site.")]
	public void Execute_ShouldNameLocalRoles_AfterBinding() {
		// Arrange
		Guid technicians = Guid.NewGuid();
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_granteeLookup.ResolveGranteeName(technicians, Arg.Any<CreatioRequestOptions>()).Returns("Technicians");

		// Act
		int exitCode = _command.Execute(Options("read", o => o.Grantee = technicians.ToString()));

		// Assert
		exitCode.Should().Be(0, because: "the grant was saved and bound");
		_infos.Should().Contain(line => line.Contains("exist with the same id") && line.Contains(technicians.ToString()),
			because: "a role created on this site does not exist on another one unless it is shipped");
		_infos.Should().NotContain(line => line.Contains("exist with the same id") && line.Contains(AllEmployees.ToString()),
			because: "All employees has the same id on every site");
	}

	[Test]
	[Description("Operation permissions OFF: the rows are bound, and the result says they decide nothing until turned on.")]
	public void Execute_ShouldSayRowsDecideNothing_WhenSwitchOff() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));

		// Act
		int exitCode = _command.Execute(SwitchOptions(on: false));

		// Assert
		exitCode.Should().Be(0, because: "the switch was turned off and the rows were bound");
		_binder.ReceivedWithAnyArgs(1).Bind(default, default, default);
		_infos.Should().Contain(line => line.Contains("decide nothing until they are turned on"),
			because: "bound rows of an object with the switch off decide nothing");
	}

	[Test]
	[Description("A preview on an object whose package cannot receive the binding shows the plan and the refusal, and succeeds: a dry run writes nothing, so it has nothing to refuse.")]
	public void Execute_ShouldShowRefusalAndSucceed_WhenPreviewTargetRefused() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(
			ObjectRightsBindingTarget.Refuse("'UsrFoo' is in package 'CrtBase', which is locked. Nothing was changed."));

		// Act
		int exitCode = _command.Execute(Options("read", o => { o.Confirm = false; o.Preview = true; }));

		// Assert
		exitCode.Should().Be(0, because: "a preview writes nothing and still shows the plan");
		NothingSaved();
		_infos.Should().Contain(line => line.Contains("could not be bound") && line.Contains("CrtBase"),
			because: "the preview says the real call would be refused and why");
	}

	[Test]
	[Description("A call that changes no row and is not confirmed writes no binding; it names the binding a confirmed run would write.")]
	public void Execute_ShouldNotBind_WhenNoChangeAndNotConfirmed() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));

		// Act
		int exitCode = _command.Execute(Options("read", o => o.Confirm = false));

		// Assert
		exitCode.Should().Be(0, because: "nothing changes and nothing is written");
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
		_infos.Should().Contain(line => line.Contains("--confirm") && line.Contains("SysEntitySchemaOperationRight_UsrFoo"),
			because: "the result names the binding and how to write it");
	}

	// ---- roles that no package carries ----

	private static UnboundRole Unbound(int type, string name = "HR advisers") =>
		new(Grantee, name, type, AllEmployees, 0, true);

	private void BindingFails() =>
		_binder.Bind(default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingResult(
			ObjectRightsBindingStatus.Failed,
			Error: "SaveSchema failed: Data is not bound for connected object \"SysAdminUnit\""));

	private void RolesAreUnbound(params UnboundRole[] roles) =>
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult(roles));

	// The check before the write finds every role carried; the one after the failed binding does not: a role whose
	// binding was removed in between, or a cause the check cannot see.
	private void RolesAreUnboundOnlyAtTheBinding(UnboundRolesResult atTheBinding) =>
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([]), atTheBinding);

	[Test]
	[Description("A binding refused because a functional role is in no package names that role and how to bind it — every column it needs — and only then the repeat; the report says the site changed and the package part failed.")]
	public void Execute_ShouldNameTheRoleToBindFirst_WhenAFunctionalRoleIsInNoPackage() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		BindingFails();
		RolesAreUnboundOnlyAtTheBinding(new UnboundRolesResult([Unbound(6)]));
		SetObjectRightsOptions options = Options("read");

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the rights do not travel yet");
		string error = _errors.Should().ContainSingle(because: "one failure is reported once").Which;
		error.Should().Contain($"'HR advisers' ({Grantee}, functional role, type 6)", because: "the role is named");
		error.Should().Contain("create-data-binding-db with package-name=UsrApp, schema-name=SysAdminUnit",
			because: "the next step is to bind the role")
			.And.Contain("--package, --schema and --rows", because: "the command line names these arguments differently");
		error.Should().Contain("[{\"values\":{\"Id\":\"" + Grantee + "\",\"Name\":\"HR advisers\",\"SysAdminUnitTypeValue\":6,"
			+ "\"ParentRole\":\"" + AllEmployees + "\",\"ConnectionType\":0,\"Active\":true}}]",
			because: "only named columns ship, so the rows carry the type and the parent");
		error.IndexOf("Run the same call again", StringComparison.Ordinal).Should().BeGreaterThan(
			error.IndexOf("create-data-binding-db", StringComparison.Ordinal), because: "the repeat helps only after the role is bound");
		options.Report.SiteChange.Should().Be(ObjectRightsSiteChange.Applied, because: "the rights were saved and read back");
		options.Report.PackageBinding.Should().Be(ObjectRightsPackageOutcome.Failed, because: "the binding was refused");
		options.Report.UnboundRoles.Should().Equal(new[] { Unbound(6) }, because: "the caller gets the cause as data");
	}

	[TestCase(0, "Do not rely on a package for the role(s) 'HR advisers'")]
	[TestCase(3, "Do not rely on a package for the role(s) 'HR advisers'")]
	[TestCase(4, "Never bind the user(s) 'HR advisers'")]
	[Description("An organizational role or a user is never offered for binding, and the same call is not offered as the way out.")]
	public void Execute_ShouldNotOfferTheBinding_WhenTheUnitIsNoFunctionalRole(int type, string expected) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		BindingFails();
		RolesAreUnboundOnlyAtTheBinding(new UnboundRolesResult([Unbound(type)]));

		// Act
		_command.Execute(Options("read"));

		// Assert
		ErrorContains(expected, because: "the next step depends on what the unit is");
		_errors.Should().NotContain(m => m.Contains("create-data-binding-db") || m.Contains("Run the same call again"),
			because: "neither helps for this unit");
	}

	[Test]
	[Description("A binding that fails for another reason keeps the general advice, and the report says that no role is missing.")]
	public void Execute_ShouldReportNoMissingRole_WhenTheBindingFailsForAnotherReason() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		BindingFails();
		SetObjectRightsOptions options = Options("read");

		// Act
		_command.Execute(options);

		// Assert
		options.Report.UnboundRoles.Should().NotBeNull(because: "the check was made").And.BeEmpty(because: "it found none");
		ErrorContains("Run the same call again", because: "the cause may have passed");
		_errors.Should().NotContain(m => m.Contains("could not be read"), because: "the check worked");
	}

	[Test]
	[Description("When the unbound roles cannot be read, the failed binding keeps the general advice, names no role and reports that it is not known.")]
	public void Execute_ShouldKeepTheGeneralAdvice_WhenNoUnboundRoleIsKnown() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		BindingFails();
		RolesAreUnboundOnlyAtTheBinding(new UnboundRolesResult([], "The request timed out."));

		SetObjectRightsOptions options = Options("read");

		// Act
		_command.Execute(options);

		// Assert
		options.Report.UnboundRoles.Should().BeNull(because: "an empty list would say that none is missing");
		ErrorContains("Run the same call again", because: "the cause may have passed");
		ErrorContains("could not be read (The request timed out.)", because: "an unread check is not a passed one");
		_errors.Should().NotContain(m => m.Contains("no package carries"), because: "nothing shows that a role is missing");
	}

	[TestCase(true, "enable-operation-permissions")]
	[TestCase(false, "disable-operation-permissions")]
	[Description("A removal cannot be repeated, so its failed binding names the switch call that changes nothing and binds the rows.")]
	public void Execute_ShouldNameTheSwitchCall_WhenTheBindingOfARemovalFails(bool switchOn, string expected) {
		// Arrange
		ObjectIs(Info(switchOn, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));
		_writer.SaveRowLayout(default, default, default, default).ReturnsForAnyArgs(call => {
			_saved = (ObjectRightsState)call[2];
			return ObjectRightsSaveResult.Saved;
		});
		BindingFails();

		// Act
		_command.Execute(Options(null, o => { o.RemoveRow = true; }));

		// Assert
		ErrorContains($"package=UsrApp and only {expected}", because: "that call binds the rows as they are now, there");
		_errors.Should().NotContain(m => m.Contains("Run the same call again"), because: "the role has no row to remove any more");
	}

	[TestCase(true, "package=Custom and grantee=a29a3ba5-4b0d-de11-9a51-005056c00008 operations=read,create,edit,delete")]
	[TestCase(false, "No repeat binds them now")]
	[Description("When the package holds no layer of the object's schema, a switch call would be refused, so the failed binding of a removal names a grant that a remaining row already holds, or says that no repeat binds the rows.")]
	public void Execute_ShouldNotNameTheSwitchCall_WhenThePackageHoldsNoLayer(bool switchOn, string expected) {
		// Arrange
		ObjectIs(Info(switchOn, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingTarget(
			"Custom", Guid.NewGuid(), ObjectRightsPackageBinder.BindingNameOf("UsrFoo"), ["CrtBase"]));
		_writer.SaveRowLayout(default, default, default, default).ReturnsForAnyArgs(call => {
			_saved = (ObjectRightsState)call[2];
			return ObjectRightsSaveResult.Saved;
		});
		BindingFails();

		// Act
		_command.Execute(Options(null, o => { o.RemoveRow = true; }));

		// Assert
		ErrorContains(expected, because: "the advice must be a call that clio accepts");
		_errors.Should().NotContain(m => m.Contains("only enable-") || m.Contains("only disable-"),
			because: "the switch cannot be stored in this package");
	}

	[Test]
	[Description("A functional role under an organizational one that no package carries is not offered for binding, and the parent, which no row names, is not told to lose its row.")]
	public void Execute_ShouldNotOfferTheBinding_WhenTheParentIsOrganizational() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		BindingFails();
		Guid division = Guid.NewGuid();
		RolesAreUnboundOnlyAtTheBinding(new UnboundRolesResult([new UnboundRole(division, "Sales division", 1, AllEmployees, 0, true, ParentOnly: true),
			Unbound(6) with { ParentId = division }]));

		// Act
		_command.Execute(Options("read"));

		// Assert
		ErrorContains("Do not rely on a package for the role(s) 'HR advisers':", because: "its parent cannot be shipped");
		_errors.Should().NotContain(m => m.Contains("create-data-binding-db"), because: "the binding would fail on the parent");
	}

	[TestCase(ObjectRightsBindingStatus.Removed, ObjectRightsPackageOutcome.Removed)]
	[TestCase(ObjectRightsBindingStatus.NothingToBind, ObjectRightsPackageOutcome.NothingToBind)]
	[TestCase(ObjectRightsBindingStatus.LeftToExisting, ObjectRightsPackageOutcome.LeftToExisting)]
	[TestCase(ObjectRightsBindingStatus.Unconfirmed, ObjectRightsPackageOutcome.Unknown)]
	[Description("The report names what became of the package part for every outcome of the binder.")]
	public void Execute_ShouldReportThePackagePart_AsTheBinderAnswered(ObjectRightsBindingStatus status,
		ObjectRightsPackageOutcome expected) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingTarget(
			"UsrApp", Guid.NewGuid(), ObjectRightsPackageBinder.BindingNameOf("UsrFoo"), ["UsrApp"],
			Existing: new ExistingObjectRightsBinding("Manual", "Custom")));
		_binder.Bind(default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingResult(status));
		SetObjectRightsOptions options = Options("read");

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		options.Report.PackageBinding.Should().Be(expected, because: "a caller decides by this value");
		exitCode.Should().Be(status == ObjectRightsBindingStatus.Unconfirmed ? 1 : 0,
			because: "only a binding that is not confirmed fails the call");
	}

	[Test]
	[Description("An exception that is no service failure leaves the package part unknown, not 'not attempted'.")]
	public void Execute_ShouldLeaveThePackagePartUnknown_WhenTheBinderThrows() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_binder.Bind(default, default, default).ReturnsForAnyArgs(_ => throw new ArgumentException("unexpected"));
		SetObjectRightsOptions options = Options("read");

		// Act
		Action act = () => _command.Execute(options);

		// Assert
		act.Should().Throw<ArgumentException>(because: "a programming error is not swallowed");
		options.Report.PackageBinding.Should().Be(ObjectRightsPackageOutcome.Unknown, because: "the write may have gone out");
		options.Report.SiteChange.Should().Be(ObjectRightsSiteChange.Applied, because: "the rights were read back");
	}

	[Test]
	[Description("Under a call budget the role check gets 20 seconds of its own, so it cannot use up the time the answer has.")]
	public void Execute_ShouldBoundTheRoleCheck_WhenTheCallHasABudget() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		_command.Execute(Options("read", o => {
			o.Confirm = false; o.Preview = true; o.CallBudget = TimeSpan.FromSeconds(100);
		}));

		// Assert
		((CreatioRequestOptions)ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Single()[1])
			.Deadline.Budget.Should().Be(TimeSpan.FromSeconds(20), because: "a site can have many role bindings");
	}

	[TestCase(OperationPermissionsSwitchStatus.Stored, ObjectRightsSiteChange.Applied)]
	[TestCase(OperationPermissionsSwitchStatus.Published, ObjectRightsSiteChange.Applied)]
	[TestCase(OperationPermissionsSwitchStatus.AlreadyStored, ObjectRightsSiteChange.None)]
	[TestCase(OperationPermissionsSwitchStatus.OutcomeUnknown, ObjectRightsSiteChange.Unknown)]
	[Description("With the rows already in place, the report says whether the switch part of the call changed the site.")]
	public void Execute_ShouldReportTheSwitchAsTheChange_WhenNoRowChanges(OperationPermissionsSwitchStatus stored,
		ObjectRightsSiteChange expected) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));
		StoreAnswers(stored, stored == OperationPermissionsSwitchStatus.OutcomeUnknown ? "timed out" : null);
		SetObjectRightsOptions options = Options("read", o => { o.EnableOperationPermissions = true; });

		// Act
		_command.Execute(options);

		// Assert
		options.Report.SiteChange.Should().Be(expected, because: "only the switch was left to write");
	}

	[Test]
	[Description("A preview names the unbound role before anything is written, and reports no change on the site and no package part.")]
	public void Execute_ShouldNameTheUnboundRole_WhenPreviewing() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RolesAreUnbound(Unbound(6));
		SetObjectRightsOptions options = Options("read", o => { o.Confirm = false; o.Preview = true; });

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "a preview only shows");
		_warnings.Should().ContainSingle(m => m.Contains("would be refused before any write") && m.Contains("'HR advisers'")
			&& m.Contains("create-data-binding-db"), because: "the real call refuses a functional role it adds");
		((IEnumerable<Guid>)ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Single()[0]).Should()
			.Contain(Grantee, because: "the roles of the planned rows are checked, the new one included");
		options.Report.UnboundRoles.Should().HaveCount(1, because: "the caller gets the blocker as data");
		options.Report.SiteChange.Should().Be(ObjectRightsSiteChange.None, because: "a preview writes nothing");
		options.Report.PackageBinding.Should().Be(ObjectRightsPackageOutcome.NotAttempted, because: "a preview binds nothing");
		NothingSaved();
	}

	[Test]
	[Description("A preview of a call that is already in place names the unbound role too: that is the state a failed binding leaves.")]
	public void Execute_ShouldNameTheUnboundRole_WhenPreviewingACallThatIsInPlace() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));
		RolesAreUnbound(Unbound(6));
		SetObjectRightsOptions options = Options("read", o => { o.Confirm = false; o.Preview = true; });

		// Act
		_command.Execute(options);

		// Assert
		options.Report.UnboundRoles.Should().HaveCount(1, because: "the error sends the caller to this preview");
	}

	[TestCase("refused")]
	[TestCase("existing")]
	[TestCase("switch")]
	[Description("A preview of a call that would bind nothing — its package is refused, a binding made by hand holds the rows, or the switch cannot be stored — does not read the roles.")]
	public void Execute_ShouldNotCheckTheRoles_WhenThePreviewedCallBindsNothing(string why) {
		// Arrange
		ObjectIs(Info(why != "switch", Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingTarget(
			"UsrApp", Guid.NewGuid(), "SysEntitySchemaOperationRight_UsrFoo", [why == "switch" ? "CrtBase" : "UsrApp"],
			Existing: why == "existing" ? new ExistingObjectRightsBinding("Manual", "Custom") : null,
			Refusal: why == "refused" ? "Package 'UsrApp' is locked." : null));

		// Act
		_command.Execute(Options("read", o => {
			o.Confirm = false; o.Preview = true; o.EnableOperationPermissions = why == "switch";
		}));

		// Assert
		ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Should().BeEmpty(
			because: "there is no binding to predict");
	}

	[Test]
	[Description("A preview that cannot read the bindings says so instead of promising that the binding works.")]
	public void Execute_ShouldSayTheRolesWereNotChecked_WhenThePreviewCannotReadThem() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([], "The request timed out."));

		SetObjectRightsOptions options = Options("read", o => { o.Confirm = false; o.Preview = true; });

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "a preview only shows");
		options.Report.UnboundRoles.Should().BeNull(because: "an empty list would say that none is missing");
		_warnings.Should().ContainSingle(m => m.Contains("could not be read (The request timed out.)"),
			because: "an unread check is not a passed one")
			.Which.Should().Contain("may refuse the call before any write",
				because: "the real call's own check can go unanswered too, and then the call goes on");
	}

	[Test]
	[Description("A successful call costs no read of the role bindings and reports both parts as done; a call that changes no row reports only the package part.")]
	public void Execute_ShouldReportBothParts_WhenTheBindingIsWritten() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		SetObjectRightsOptions change = Options("read");
		SetObjectRightsOptions repeat = Options("read");

		// Act
		_command.Execute(change);
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));
		_command.Execute(repeat);

		// Assert
		change.Report.SiteChange.Should().Be(ObjectRightsSiteChange.Applied, because: "the row was added");
		change.Report.PackageBinding.Should().Be(ObjectRightsPackageOutcome.Bound, because: "the rows were bound");
		change.Report.UnboundRoles.Should().NotBeNull(because: "a saved binding is the proof").And.BeEmpty();
		repeat.Report.SiteChange.Should().Be(ObjectRightsSiteChange.None, because: "the row was already in place");
		repeat.Report.PackageBinding.Should().Be(ObjectRightsPackageOutcome.Bound, because: "the repeat binds");
		ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Should().HaveCount(1,
			because: "only the call that adds the grantee's row checks it, and a written binding needs no second check");
	}

	[Test]
	[Description("A grant to a role that no package carries is refused before the first write: the rights are not saved, nothing is bound, the error names the role and how to bind it, and the report says that nothing changed.")]
	public void Execute_ShouldRefuseBeforeWriting_WhenAGranteeIsInNoPackage() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RolesAreUnbound(Unbound(6));
		SetObjectRightsOptions options = Options("read");

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the rows could not be bound");
		string error = _errors.Should().ContainSingle(because: "one refusal is reported once").Which;
		error.Should().Contain($"'HR advisers' ({Grantee}, functional role, type 6)", because: "the role is named")
			.And.Contain("create-data-binding-db with package-name=UsrApp, schema-name=SysAdminUnit",
				because: "the next step is to bind the role")
			.And.Contain("Then make this call.", because: "the call goes through once the role is bound")
			.And.EndWith("Nothing was changed.", because: "the call stops before its first write");
		error.Should().NotContain("Run the same call again", because: "a repeat does not bind the role");
		NothingSaved();
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default, default);
		_console.DidNotReceiveWithAnyArgs().Prompt(default);
		options.Report.SiteChange.Should().Be(ObjectRightsSiteChange.None, because: "nothing was written");
		options.Report.PackageBinding.Should().Be(ObjectRightsPackageOutcome.NotAttempted,
			because: "the call ended before the package part");
		options.Report.UnboundRoles.Should().Equal(new[] { Unbound(6) }, because: "the caller gets the cause as data");
	}

	[TestCase(0, "Do not rely on a package for the role(s) 'HR advisers'")]
	[TestCase(4, "Never bind the user(s) 'HR advisers'")]
	[Description("A grant to an organizational role or a user that no package carries is refused before the write too: the call refuses rather than half-applies, and the advice sends the grant to a functional role.")]
	public void Execute_ShouldRefuseBeforeWriting_WhenTheUnboundGranteeIsNoFunctionalRole(int type, string expected) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RolesAreUnbound(Unbound(type));
		SetObjectRightsOptions options = Options("read");

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the rows could not be bound");
		string error = _errors.Should().ContainSingle(because: "one refusal is reported once").Which;
		error.Should().Contain(expected, because: "the next step depends on what the unit is")
			.And.Contain("instead to a functional role under All employees, All external users or another such functional role",
				because: "the grant goes to a functional role that travels")
			.And.EndWith("Nothing was changed.", because: "the call stops before its first write");
		error.Should().NotContain("create-data-binding-db", because: "this unit is not bound");
		NothingSaved();
		options.Report.SiteChange.Should().Be(ObjectRightsSiteChange.None, because: "nothing was written");
	}

	[TestCase(0)]
	[TestCase(4)]
	[Description("The preview of a grant to an organizational role or a user in no package predicts the refusal, as the real call does.")]
	public void Execute_ShouldPredictTheRefusal_WhenPreviewingAGrantToANonFunctionalRole(int type) {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		RolesAreUnbound(Unbound(type));

		// Act
		_command.Execute(Options("read", o => { o.Confirm = false; o.Preview = true; }));

		// Assert
		_warnings.Should().ContainSingle(m => m.Contains("would be refused before any write"),
			because: "the real call refuses a role it adds that no package carries");
	}

	[Test]
	[Description("The preview of a call that adds no row predicts a failed binding for a stored row in no package, not a refusal.")]
	public void Execute_ShouldPredictAFailedBinding_WhenPreviewingAStoredRowInNoPackage() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));
		RolesAreUnbound(Unbound(6));

		// Act
		_command.Execute(Options("read", o => { o.Confirm = false; o.Preview = true; }));

		// Assert
		_warnings.Should().ContainSingle(m => m.Contains("the binding would FAIL"),
			because: "the stored row is left to the binding, which fails");
	}

	[Test]
	[Description("Before the write only the roles the call adds are checked: a role the object already has a row for is left to the binding.")]
	public void Execute_ShouldCheckOnlyTheRolesTheCallAdds_BeforeWriting() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		_command.Execute(Options("read"));

		// Assert
		((IEnumerable<Guid>)ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).First()[0]).Should()
			.Equal([Grantee], because: "All employees already has its row, and the new row is the grantee's");
	}

	[Test]
	[Description("Of two rows whose roles no package carries, either can be removed: a removal adds no role, so it is not checked before the write and another unbound row cannot block it.")]
	public void Execute_ShouldRemoveARow_WhenAnotherRowIsInNoPackageToo() {
		// Arrange
		Guid other = Guid.NewGuid();
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R"), Row(other, 2, "R")));
		_writer.SaveRowLayout(default, default, default, default).ReturnsForAnyArgs(call => {
			_saved = (ObjectRightsState)call[2];
			return ObjectRightsSaveResult.Saved;
		});
		RolesAreUnbound(Unbound(6), new UnboundRole(other, "Records", 6, AllEmployees, 0, true));

		// Act
		int exitCode = _command.Execute(Options(null, o => { o.RemoveRow = true; }));

		// Assert
		exitCode.Should().Be(0, because: "the row was removed and the binding stub accepts the rest");
		_writer.ReceivedWithAnyArgs(1).SaveRowLayout(default, default, default, default);
		_errors.Should().BeEmpty(because: "the removal is the way out, so it is not refused");
	}

	[Test]
	[Description("A confirmed call that changes no row adds no role, so it is not checked before it binds the rows.")]
	public void Execute_ShouldNotCheckBeforeTheBindingRepair() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));
		RolesAreUnbound(Unbound(6));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the binding stub accepts the rows");
		_binder.ReceivedWithAnyArgs(1).Bind(default, default, default);
		ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Should().BeEmpty(
			because: "the repair adds no role, and a written binding needs no check");
	}

	[Test]
	[Description("A role check that cannot be read does not block the grant: the rights are saved, and a warning says the check was not made.")]
	public void Execute_ShouldSaveWithAWarning_WhenTheRoleCheckCannotBeRead() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([], "The request timed out."));
		SetObjectRightsOptions options = Options("read");

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the role may well be in a package, and the binding then proves it");
		_warnings.Should().ContainSingle(m => m.Contains("could not be read (The request timed out.)"),
			because: "an unread check is not a passed one");
		_saved.Should().NotBeNull(because: "the grant is saved");
	}

	[Test]
	[Description("When a binding made by hand holds the rows, no binding is written, so the roles are not checked before the write.")]
	public void Execute_ShouldNotCheckTheRolesBeforeWriting_WhenAnotherBindingHoldsTheRows() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));
		_binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingTarget(
			"UsrApp", Guid.NewGuid(), "SysEntitySchemaOperationRight_UsrFoo", ["UsrApp"],
			Existing: new ExistingObjectRightsBinding("Manual", "Custom")));
		_binder.Bind(default, default, default).ReturnsForAnyArgs(
			new ObjectRightsBindingResult(ObjectRightsBindingStatus.LeftToExisting));
		RolesAreUnbound(Unbound(6));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "the rows are saved and the hand-made binding is reported");
		ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Should().BeEmpty(
			because: "no binding is written, so no role can block it");
	}

	[Test]
	[Description("A save that fails and cannot be read back as planned leaves the site change unknown and the package part not attempted.")]
	public void Execute_ShouldReportAnUnknownChange_WhenTheSaveIsNotEstablished() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")), readBack: ObjectRightsInfo.ReadFailed("UsrFoo", "Request Error"));
		SetObjectRightsOptions options = Options("read");

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the change was not verified");
		options.Report.SiteChange.Should().Be(ObjectRightsSiteChange.Unknown, because: "the save went out and was not read back");
		options.Report.PackageBinding.Should().Be(ObjectRightsPackageOutcome.NotAttempted, because: "nothing was bound");
	}
}
