using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common.ObjectRights;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Common.ObjectRights;

/// <summary>
/// An exclusive grant (<c>--exclusive</c>) makes the named operations the grantee's alone: its row decides first and
/// every other row denies them. Without it, an enabling grant keeps the All employees row with every operation ABOVE
/// the grantee's new row (QA-045), so the grant changes nothing for internal users.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public class ObjectRightsPlannerExclusiveTests {

	private static readonly Guid Grantee = Guid.Parse("6a4c2f1e-8b3d-4e5a-9c7f-0d1e2b3a4c5d");
	private static readonly Guid AllEmployees = Guid.Parse("a29a3ba5-4b0d-de11-9a51-005056c00008");
	private static readonly Guid Other = Guid.Parse("197c2267-236b-4dac-97ec-13e4f34aa38d");

	private static readonly ObjectOperation[] ReadEdit = { ObjectOperation.Read, ObjectOperation.Edit };

	private static readonly ObjectOperation[] All =
		{ ObjectOperation.Read, ObjectOperation.Create, ObjectOperation.Edit, ObjectOperation.Delete };

	private readonly ObjectRightsPlanner _planner = new();

	private static RoleOperationRights Row(Guid grantee, int position, string ops) =>
		new(grantee, grantee == AllEmployees ? "All employees" : grantee == Grantee ? "Grantee" : "Other", position,
			ops.Contains('R'), ops.Contains('C'), ops.Contains('E'), ops.Contains('D'));

	private static ObjectRightsState State(bool administered, params RoleOperationRights[] rows) => new(administered, rows);

	private static ObjectRightsChangeRequest Exclusive(bool enable, params ObjectOperation[] ops) =>
		new(Grantee, "Grantee", ops, Revoke: false, EnableOperationPermissions: enable,
			DisableOperationPermissions: false, Exclusive: true);

	// The row that decides an operation for a member of the grantee who is an internal user in no other listed role.
	private static RoleOperationRights DecidingForGranteeMember(ObjectRightsState state) =>
		state.Roles.Where(row => row.GranteeId == Grantee || row.GranteeId == AllEmployees)
			.OrderBy(row => row.Position).First();

	[Test]
	[Description("QA-045: an exclusive enabling grant on an object with no stored rows (the read synthesizes All employees with every operation) puts the grantee's row first and clears the named operations on the All employees row, so no earlier row grants them to every employee; the switch goes ON.")]
	public void Plan_ShouldLeaveNoEarlierGrantingAllEmployeesRow_WhenExclusiveGrantEnables() {
		// Arrange
		ObjectRightsState before = State(false, Row(AllEmployees, 0, "RCED"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(true, All));

		// Assert
		plan.Refused.Should().BeFalse(because: "the caller named both the enable and the exclusive grant");
		plan.After.AdministratedByOperations.Should().BeTrue(because: "the enable turns the switch on");
		plan.EnablesOperationPermissions.Should().BeTrue(because: "the switch was off");
		plan.After.Roles.Should().Equal(new[] { Row(Grantee, 0, "RCED"), Row(AllEmployees, 1, "") },
			because: "the grantee's row decides first and the All employees row denies every named operation");
		plan.RewritesAllRows.Should().BeTrue(because: "the save rewrites the order and other rows' operations");
		plan.RowSources.Should().Equal(new RoleOperationRights[] { null, Row(AllEmployees, 0, "RCED") },
			because: "the new row has no read row, and the All employees row is the read one");
	}

	[Test]
	[Description("An exclusive grant of read and edit keeps the operations it does not name on the All employees row: employees outside the grantee still create and delete, and only the grantee reads and edits.")]
	public void Plan_ShouldClearOnlyNamedOperations_WhenExclusiveGrantNamesSome() {
		// Arrange
		ObjectRightsState before = State(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "R"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(false, ReadEdit));

		// Assert
		plan.After.Roles.Should().Equal(new[] { Row(Grantee, 0, "RE"), Row(AllEmployees, 1, "CD") },
			because: "the grantee's row moves first with read/edit and All employees keeps only create/delete");
		DecidingForGranteeMember(plan.After).Should().Be(Row(Grantee, 0, "RE"),
			because: "no earlier row decides for the grantee's members");
		plan.AddsGranteeRow.Should().BeFalse(because: "the grantee's row existed and is reused");
		plan.RowSources.Should().Equal(new[] { Row(Grantee, 1, "R"), Row(AllEmployees, 0, "RCED") },
			because: "each planned row names the read row it rewrites");
	}

	[Test]
	[Description("An exclusive grant clears the named operations on every other role's row too, keeping their relative order, and names the roles whose access changes.")]
	public void Plan_ShouldClearNamedOperationsOnEveryOtherRow_WhenExclusive() {
		// Arrange
		ObjectRightsState before = State(true, Row(Other, 0, "RE"), Row(AllEmployees, 1, "RCED"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(false, ReadEdit), new HashSet<Guid>());

		// Assert
		plan.After.Roles.Should().Equal(new[] { Row(Grantee, 0, "RE"), Row(Other, 1, ""), Row(AllEmployees, 2, "CD") },
			because: "the grantee goes first, the others follow in their order with read/edit cleared, kept as denies");
		plan.AddsGranteeRow.Should().BeTrue(because: "the grantee had no row");
		plan.RoleAccessChanges.Select(change => change.GranteeId).Should().Contain(new[] { Other, AllEmployees },
			because: "the operator must see whose access narrows");
	}

	[Test]
	[Description("An exclusive enabling grant over stored rows without All employees adds the All employees row the enable needs, with the named operations cleared, after the other rows.")]
	public void Plan_ShouldAddAllEmployeesWithoutNamedOperations_WhenExclusiveEnablesOverRowsWithoutOne() {
		// Arrange
		ObjectRightsState before = State(false, Row(Other, 0, "R"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(true, ReadEdit));

		// Assert
		plan.After.Roles.Should().Equal(new[] { Row(Grantee, 0, "RE"), Row(Other, 1, ""), Row(AllEmployees, 2, "CD") },
			because: "internal users keep what the grant does not restrict, and nobody else reads or edits");
		plan.AddsAllEmployeesRow.Should().BeTrue(because: "the stored rows had no All employees row");
		plan.RowSources.Should().Equal(new[] { null, Row(Other, 0, "R"), null },
			because: "the grantee's and the All employees rows are new");
	}

	[Test]
	[Description("An exclusive grant on an object that does not use operation permissions still needs enable-operation-permissions.")]
	public void Plan_ShouldRefuse_WhenExclusiveGrantWouldEnableWithoutFlag() {
		// Arrange
		ObjectRightsState before = State(false, Row(AllEmployees, 0, "RCED"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(false, ReadEdit));

		// Assert
		plan.Refusal.Should().Be(ObjectRightsRefusal.EnableNotRequested, because: "turning the switch on must be named");
		plan.After.Should().Be(plan.Before, because: "a refused plan writes nothing");
	}

	[Test]
	[Description("An exclusive grant already in place — the grantee's row first with the operations, no other row granting them — changes nothing, so a retry is safe.")]
	public void Plan_ShouldChangeNothing_WhenExclusiveGrantIsInPlace() {
		// Arrange
		ObjectRightsState before = State(true, Row(Grantee, 0, "RE"), Row(AllEmployees, 1, "CD"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(false, ReadEdit));

		// Assert
		plan.Changes.Should().BeFalse(because: "the rows already are what the call asks for");
	}

	[Test]
	[Description("An exclusive request that is not a grant — a revoke, or a switch-only call — is a caller bug.")]
	public void Plan_ShouldThrow_WhenExclusiveIsNotAGrant() {
		// Arrange
		ObjectRightsState before = State(true, Row(AllEmployees, 0, "RCED"));
		ObjectRightsChangeRequest revoke = Exclusive(false, ReadEdit) with { Revoke = true };
		ObjectRightsChangeRequest switchOnly = ObjectRightsChangeRequest.TurnOn() with { Exclusive = true };

		// Act
		Action planRevoke = () => _planner.Plan(before, revoke);
		Action planSwitch = () => _planner.Plan(before, switchOnly);

		// Assert
		planRevoke.Should().ThrowExactly<ArgumentException>(because: "exclusive applies to a grant");
		planSwitch.Should().ThrowExactly<ArgumentException>(because: "exclusive names the grantee's operations");
	}

	[Test]
	[Description("Review of #2094: an exclusive grant to a grantee whose row already carries an operation the call does not name keeps that operation on its row, which now decides every operation for its members, and the access changes list the grantee with its full resulting operations.")]
	public void Plan_ShouldKeepTheGranteesUnnamedOperationsAndListIt_WhenItsRowCarriesThem() {
		// Arrange
		ObjectRightsState before = State(true, Row(AllEmployees, 0, "RCED"), Row(Grantee, 1, "C"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(false, ObjectOperation.Read));

		// Assert
		plan.After.Roles.Should().Equal(new[] { Row(Grantee, 0, "RC"), Row(AllEmployees, 1, "CED") },
			because: "the grantee keeps create, gains read, and only read is cleared elsewhere");
		RoleAccessChange grantee = plan.RoleAccessChanges.Single(change => change.GranteeId == Grantee);
		grantee.OperationsBefore.Should().Equal(Row(AllEmployees, 0, "RCED").OperationNames(),
			because: "All employees decided every operation for its members before");
		grantee.OperationsAfter.Should().Equal(Row(Grantee, 0, "RC").OperationNames(),
			because: "its own row decides now: edit and delete are narrowed away though the call named only read");
	}

	[Test]
	[Description("Review of #2094: a grantee that had no row is still listed in the access changes of an exclusive grant on an administered object, since its new row at position 0 narrows what All employees gave its members.")]
	public void Plan_ShouldListTheGranteeInAccessChanges_WhenItHadNoRow() {
		// Arrange
		ObjectRightsState before = State(true, Row(AllEmployees, 0, "RCED"));

		// Act
		ObjectRightsPlan plan = _planner.Plan(before, Exclusive(false, ReadEdit));

		// Assert
		RoleAccessChange grantee = plan.RoleAccessChanges.SingleOrDefault(change => change.GranteeId == Grantee);
		grantee.Should().NotBeNull(because: "the grantee's members are decided by a new row");
		grantee!.OperationsAfter.Should().Equal(Row(Grantee, 0, "RE").OperationNames(),
			because: "its members get exactly read and edit");
		grantee.OperationsBefore.Should().HaveCount(4, because: "All employees gave them every operation before");
	}
}
