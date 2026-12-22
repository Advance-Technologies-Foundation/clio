using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.ObjectRights;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Common.ObjectRights;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ObjectRights;

/// <summary>
/// QA-045: making an object "only role X can read/edit". The switch must go ON through the save and its read-back,
/// and the All employees row with every operation that an enabling grant keeps at position 0 must not be reported as
/// if the grant restricted anything: the result names that row, and <c>--exclusive</c> makes the named operations the
/// grantee's alone in one call.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public class SetObjectRightsCommandRestrictTests : BaseCommandTests<SetObjectRightsOptions> {

	private const string GranteeText = "6a4c2f1e-8b3d-4e5a-9c7f-0d1e2b3a4c5d";
	private static readonly Guid Grantee = Guid.Parse(GranteeText);
	private static readonly Guid AllEmployees = Guid.Parse("a29a3ba5-4b0d-de11-9a51-005056c00008");

	private SetObjectRightsCommand _command;
	private IObjectRightsReader _reader;
	private IRuntimeEntitySchemaReader _runtimeReader;
	private IObjectRightsWriter _writer;
	private IGranteeLookup _granteeLookup;
	private ILogger _logger;
	private ObjectRightsState _saved;
	private ObjectPermissionSwitches _sentSwitches;
	private IReadOnlyList<RoleOperationRights> _savedSources;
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
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_reader = Substitute.For<IObjectRightsReader>();
		RunningAsListedReader rights = new(_reader);
		_runtimeReader = rights.RuntimeReader;
		_writer = Substitute.For<IObjectRightsWriter>();
		_saved = null;
		_sentSwitches = null;
		_savedSources = null;
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(call => {
				_sentSwitches = (ObjectPermissionSwitches)call[1];
				_saved = (ObjectRightsState)call[2];
				return ObjectRightsSaveResult.Saved;
			});
		_writer.SaveRows(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(),
				Arg.Any<IReadOnlyList<RoleOperationRights>>(), Arg.Any<CreatioRequestOptions>())
			.Returns(call => {
				_sentSwitches = (ObjectPermissionSwitches)call[1];
				_saved = (ObjectRightsState)call[2];
				_savedSources = (IReadOnlyList<RoleOperationRights>)call[3];
				return ObjectRightsSaveResult.Saved;
			});
		_granteeLookup = Substitute.For<IGranteeLookup>();
		_granteeLookup.ResolveGranteeName(Arg.Any<Guid>(), Arg.Any<CreatioRequestOptions>()).Returns("HR advisers");
		_granteeLookup.FindExternalUnits(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new HashSet<Guid>());
		_logger = Substitute.For<ILogger>();
		_errors = new List<string>();
		_infos = new List<string>();
		_warnings = new List<string>();
		_logger.When(l => l.WriteWarning(Arg.Any<string>())).Do(call => _warnings.Add((string)call[0]));
		_logger.When(l => l.WriteError(Arg.Any<string>())).Do(call => _errors.Add((string)call[0]));
		_logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => _infos.Add((string)call[0]));
		containerBuilder.AddTransient<IObjectRightsReader>(_ => rights);
		containerBuilder.AddTransient(_ => _runtimeReader);
		containerBuilder.AddTransient(_ => _writer);
		containerBuilder.AddTransient(_ => _granteeLookup);
		containerBuilder.AddTransient(_ => ObjectRightsBinderStub.Binding());
		containerBuilder.AddTransient(_ => ObjectRightsBinderStub.UnboundRoles());
		containerBuilder.AddTransient(_ => ObjectRightsBinderStub.Lease());
		containerBuilder.AddTransient(_ => ObjectRightsBinderStub.SwitchStore());
		containerBuilder.AddTransient(_ => Substitute.For<IInteractiveConsole>());
		containerBuilder.AddTransient(_ => _logger);
	}

	private static RoleOperationRights Row(Guid grantee, int position, string ops) =>
		new(grantee, grantee == AllEmployees ? "All employees" : "HR advisers", position,
			ops.Contains('R'), ops.Contains('C'), ops.Contains('E'), ops.Contains('D'));

	private static ObjectRightsInfo Info(bool administered, params RoleOperationRights[] rows) =>
		new(true, "UsrHrDocument", "HR document", administered, rows);

	// The plan's read and the read right before the save return `before`; the read-back returns what was saved, or
	// `readBack` when given.
	private void ObjectIs(ObjectRightsInfo before, ObjectRightsInfo readBack = null) =>
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => before, _ => before,
				_ => readBack ?? (_saved is null ? before : Info(_saved.AdministratedByOperations, _saved.Roles.ToArray())));

	private static SetObjectRightsOptions Options(string operations, Action<SetObjectRightsOptions> tweak = null) {
		SetObjectRightsOptions options = new() {
			EntitySchemaName = "UsrHrDocument", Grantee = GranteeText, Operations = operations, Confirm = true
		};
		tweak?.Invoke(options);
		return options;
	}

	private void NothingSaved() {
		_writer.DidNotReceiveWithAnyArgs().Save(default, default, default, default);
		_writer.DidNotReceiveWithAnyArgs().SaveRows(default, default, default, default, default);
	}

	// ---- (b) the switch ----

	[Test]
	[Description("QA-045 state: rows stored by an earlier call, switch OFF, and a grant the row already holds with --enable-operation-permissions: the unchanged rows do not skip the save — it is sent with the switch ON and verified.")]
	public void Execute_ShouldSendTheSwitchOn_WhenRowsAreUnchangedAndEnableIsRequested() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit,delete", o => o.EnableOperationPermissions = true));

		// Assert
		exitCode.Should().Be(0, because: "the switch went on and the read-back shows it");
		_saved.Should().NotBeNull(because: "a switch change is a change even when no row changes");
		_saved.AdministratedByOperations.Should().BeTrue(because: "the enable is what the call asked for");
		_sentSwitches.Operations.Should().BeTrue(because: "the save applies the switch it is sent, not the plan's");
		_infos.Should().Contain(line => line.Contains("operation permissions turned ON"),
			because: "the result says what changed");
	}

	[Test]
	[Description("A save the service refuses (success:false) fails the call, and the read-back that still shows the switch OFF is reported; the call never claims the switch is on.")]
	public void Execute_ShouldFail_WhenTheEnablingSaveIsRefused() {
		// Arrange
		ObjectRightsInfo before = Info(false, Row(AllEmployees, 0, "RCED"));
		ObjectIs(before, readBack: before);
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsSaveResult("Access denied"));

		// Act
		int exitCode = _command.Execute(Options("read,edit", o => o.EnableOperationPermissions = true));

		// Assert
		exitCode.Should().Be(1, because: "the service refused the save");
		_errors.Should().Contain(line => line.Contains("Access denied") && line.Contains("operation permissions OFF"),
			because: "the failure and the switch as read back are both named");
	}

	[Test]
	[Description("A save that reports success while the read-back still shows the switch OFF fails the call and names the switch.")]
	public void Execute_ShouldFail_WhenTheReadBackShowsTheSwitchStillOff() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")),
			readBack: Info(false, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "RE")));

		// Act
		int exitCode = _command.Execute(Options("read,edit", o => o.EnableOperationPermissions = true));

		// Assert
		exitCode.Should().Be(1, because: "the call's own change did not land");
		_errors.Should().Contain(line => line.Contains("operation permissions are OFF, the plan turned them ON"),
			because: "the switch is the difference that matters");
	}

	// ---- (c) the All employees row above the grantee ----

	[Test]
	[Description("QA-045: an enabling grant on an object with no stored rows keeps the All employees row with every operation at position 0, above the grantee's new row; the result says that row decides first for every internal user, so the grant restricts nothing, and names --above and --exclusive.")]
	public void Execute_ShouldSayTheAllEmployeesRowDecidesFirst_WhenGrantIsShadowed() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit,delete", o => o.EnableOperationPermissions = true));

		// Assert
		exitCode.Should().Be(0, because: "the grant itself is allowed and lands");
		_infos.Should().Contain(line => line.Contains("All employees") && line.Contains("every internal user")
				&& line.Contains("--above") && line.Contains("--exclusive"),
			because: "an agent must not take this grant for a restriction to the grantee");
	}

	[Test]
	[Description("QA-045: --exclusive with --enable-operation-permissions on an object with no stored rows saves the switch ON with the grantee's row first and the All employees row denying the named operations, through the full-list save, and the read-back verifies it.")]
	public void Execute_ShouldPutTheGranteeFirstAndDenyAllEmployees_WhenExclusive() {
		// Arrange
		ObjectIs(Info(false, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,create,edit,delete", o => {
			o.EnableOperationPermissions = true;
			o.Exclusive = true;
		}));

		// Assert
		exitCode.Should().Be(0, because: "the save and the read-back match the plan");
		_writer.DidNotReceiveWithAnyArgs().Save(default, default, default, default);
		_saved.AdministratedByOperations.Should().BeTrue(because: "the enable is part of the call");
		_sentSwitches.Operations.Should().BeTrue(because: "the save applies the switch it is sent, not the plan's");
		_saved.Roles.Should().Equal(new[] { Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "") },
			because: "no row above the grantee grants the named operations to every employee");
		_savedSources.Should().Equal(new RoleOperationRights[] { null, Row(AllEmployees, 0, "RCED") },
			because: "the writer is told which read row each planned row rewrites");
		_infos.Should().Contain(line => line.Contains("alone"), because: "the result says the operations are the grantee's alone");
	}

	[Test]
	[Description("A preview of an exclusive grant writes nothing and lists the rows before and after.")]
	public void Execute_ShouldListRowsBeforeAndAfter_WhenExclusiveIsPreviewed() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		int exitCode = _command.Execute(Options("read,edit", o => {
			o.Exclusive = true;
			o.Confirm = false;
			o.Preview = true;
		}));

		// Assert
		exitCode.Should().Be(0, because: "a preview succeeds");
		NothingSaved();
		_infos.Should().Contain(line => line.Contains("Rows before:"), because: "the operator sees the rows as they are");
		_infos.Should().Contain(line => line.Contains("Rows after:") && line.Contains("[1] All employees"),
			because: "the operator sees the All employees row move below the grantee");
	}

	[TestCase(true, false, false)]
	[TestCase(false, true, false)]
	[TestCase(false, false, true)]
	[Description("--exclusive applies to a grant only: with --revoke, with a switch flag alone, or with a row move it is refused before any read, and nothing is saved.")]
	public void Execute_ShouldRefuseExclusive_WhenTheCallIsNotAGrant(bool revoke, bool switchOnly, bool move) {
		// Arrange
		SetObjectRightsOptions options = Options("read", o => {
			o.Exclusive = true;
			o.Revoke = revoke;
			if (switchOnly) {
				o.Grantee = null;
				o.Operations = null;
				o.EnableOperationPermissions = true;
			}
			if (move) {
				o.Operations = null;
				o.Position = 0;
			}
		});

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "exclusive names the grantee's operations in a grant");
		_errors.Should().Contain(line => line.Contains("--exclusive"), because: "the refusal names the flag");
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
		NothingSaved();
	}

	// ---- review of #2094 ----

	private IEnumerable<string> Output => _infos.Concat(_warnings).Concat(_errors);

	[Test]
	[Description("Review of #2094: a revoke under an All employees row says nothing about All employees deciding first.")]
	public void Execute_ShouldNotWarnAboutAllEmployees_WhenRevoking() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "RCED")));

		// Act
		_command.Execute(Options("read", o => o.Revoke = true));

		// Assert
		Output.Should().NotContain(line => line.Contains("every internal user"), because: "a revoke grants nothing to shadow");
	}

	[Test]
	[Description("Review of #2094: a grant to a grantee whose row is already above All employees says nothing about All employees deciding first.")]
	public void Execute_ShouldNotWarnAboutAllEmployees_WhenTheGranteeIsAlreadyAbove() {
		// Arrange
		ObjectIs(Info(true, Row(Grantee, 0, ""), Row(AllEmployees, 1, "RCED")));

		// Act
		_command.Execute(Options("read"));

		// Assert
		Output.Should().NotContain(line => line.Contains("every internal user"),
			because: "the grantee's own row decides first for its members");
	}

	[Test]
	[Description("Review of #2094: when All employees above the grantee grants only part of the named operations, the full 'restricts nothing' warning is not given; a short note says which operations all employees keep and points to --exclusive.")]
	public void Execute_ShouldGiveTheShortNote_WhenAllEmployeesGrantsPartOfTheOperations() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "R"), Row(Grantee, 1, "")));

		// Act
		_command.Execute(Options("read,edit"));

		// Assert
		Output.Should().NotContain(line => line.Contains("restricts nothing"),
			because: "the grant does give edit to the grantee alone");
		Output.Should().Contain(line => line.Contains("grants [read] to all employees") && line.Contains("--exclusive"),
			because: "the operator learns read stays open to everyone and how to change that");
	}

	[Test]
	[Description("Review of #2094: for an external grantee the All employees row decides nothing (external users are not in it), so no warning is given; the grantee is looked up only because the warning would otherwise fire.")]
	public void Execute_ShouldNotWarnAboutAllEmployees_WhenTheGranteeIsExternal() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "")));
		_granteeLookup.FindExternalUnits(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new HashSet<Guid> { Grantee });

		// Act
		_command.Execute(Options("read"));

		// Assert
		Output.Should().NotContain(line => line.Contains("every internal user"),
			because: "All employees does not decide for external users");
		_granteeLookup.Received(1).FindExternalUnits(
			Arg.Is<IReadOnlyCollection<Guid>>(units => units.SequenceEqual(new[] { Grantee })),
			Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("Review of #2094: a grant the rows already hold, under an All employees row that grants the same operations, changes nothing and still warns that All employees decides first.")]
	public void Execute_ShouldWarnAboutAllEmployees_WhenTheGrantChangesNothing() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R")));

		// Act
		int exitCode = _command.Execute(Options("read"));

		// Assert
		exitCode.Should().Be(0, because: "nothing has to change");
		NothingSaved();
		_warnings.Should().Contain(line => line.Contains("restricts nothing") && line.Contains("--exclusive"),
			because: "an unchanged grant under All employees must not be taken for a restriction");
	}

	[Test]
	[Description("Review of #2094: an exclusive grant to a grantee with no row on an administered object lists the grantee among the roles whose access changes, looks it up with the other roles, and states the full operations its row at [0] will hold.")]
	public void Execute_ShouldListTheGranteeAndItsFullRow_WhenExclusiveGrantNarrowsIt() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "RCED")));

		// Act
		_command.Execute(Options("read,edit", o => { o.Exclusive = true; o.Confirm = false; o.Preview = true; }));

		// Assert
		_infos.Should().Contain(line => line.Contains($"'HR advisers' ({Grantee}) at [0] will hold: read/edit")
			&& line.Contains("its members get exactly these"), because: "the preview states the grantee's whole row");
		_infos.Should().Contain(line => line.Contains("role 'HR advisers'") && line.Contains("NARROWS")
			&& line.Contains("to read/edit"), because: "the grantee's members lose create and delete");
		_infos.Should().NotContain(line => line.Contains("Other operations are kept"),
			because: "the grantee's row decides every operation for its members");
		_granteeLookup.Received(1).FindExternalUnits(
			Arg.Is<IReadOnlyCollection<Guid>>(units => units.Contains(Grantee)), Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("Review of #2094: an exclusive grant of read to a grantee whose row holds every operation under an All employees read row states the row's full operations and that the grantee's access widens.")]
	public void Execute_ShouldStateTheWideningRow_WhenExclusiveGrantMovesAFullRowFirst() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "R"), Row(Grantee, 1, "RCED")));

		// Act
		_command.Execute(Options("read", o => { o.Exclusive = true; o.Confirm = false; o.Preview = true; }));

		// Assert
		_infos.Should().Contain(line => line.Contains("at [0] will hold: read/create/edit/delete"),
			because: "the grantee's row keeps every operation and now decides them all");
		_infos.Should().Contain(line => line.Contains("role 'HR advisers'") && line.Contains("WIDENS"),
			because: "its members gain create, edit and delete");
	}

	[Test]
	[Description("Round 3 MINOR 1: when the All employees row above an internal grantee grants none of the named operations, the grant is not taken for access: a warning says its internal members do NOT get them.")]
	public void Execute_ShouldWarn_WhenAllEmployeesAboveGrantsNoneOfTheOperations() {
		// Arrange
		ObjectIs(Info(true, Row(AllEmployees, 0, "R"), Row(Grantee, 1, "")));

		// Act
		int exitCode = _command.Execute(Options("edit"));

		// Assert
		exitCode.Should().Be(0, because: "the row is saved as asked");
		Output.Should().Contain(line => line.Contains("it grants none of [edit], so the grantee's internal members do NOT get them")
			&& line.Contains("--above") && line.Contains("--exclusive"),
			because: "an internal member of the grantee is decided by the All employees row, which denies edit");
	}
}
