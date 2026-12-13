using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.ObjectRights;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ObjectRights;

/// <summary>
/// <see cref="UnboundRoleFinder"/>: which of the roles that rights rows name no package carries. DataService is mocked
/// per queried schema, the bound rows per binding.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public class UnboundRoleFinderTests {

	private const string SelectUrl = "http://host/0/DataService/json/SyncReply/SelectQuery";
	private static readonly Guid AppBinding = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
	private static readonly Guid ProductBinding = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
	private static readonly Guid Role = Guid.Parse("11111111-0000-4000-8000-000000000001");
	private static readonly Guid Parent = Guid.Parse("22222222-0000-4000-8000-000000000002");

	private IApplicationClient _client;
	private IPackageDataBindingWriter _writer;
	private UnboundRoleFinder _finder;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		_writer = Substitute.For<IPackageDataBindingWriter>();
		Select("SysPackageSchemaData", "", $"{{\"UId\":\"{AppBinding}\"}},{{\"UId\":\"{ProductBinding}\"}}");
		Holds(AppBinding);
		Holds(ProductBinding);
		_finder = new UnboundRoleFinder(_client, urlBuilder, _writer);
	}

	// The rows a query of the schema that names the id answers.
	private void Select(string schema, string id, string rows) =>
		_client.ExecutePostRequest(SelectUrl,
				Arg.Is<string>(body => body.Contains($"\"rootSchemaName\":\"{schema}\"") && body.Contains(id)),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"success\":true,\"rows\":[{rows}]}}");

	private void Unit(Guid id, string name, int type, Guid? parent) =>
		Select("SysAdminUnit", id.ToString(), $"{{\"Id\":\"{id}\",\"Name\":\"{name}\",\"Type\":{type},\"ParentId\":"
			+ (parent is null ? "null" : $"\"{parent}\"") + ",\"ConnectionType\":0,\"Active\":true}");

	private void Holds(Guid binding, params Guid[] ids) =>
		_writer.FetchBoundRows(binding, Arg.Any<CreatioRequestOptions>()).Returns(ids
			.Select(id => new Dictionary<string, JsonNode> { ["Id"] = JsonValue.Create(id.ToString()) }).ToList());

	[Test]
	[Description("The roles every site has are never asked about: no request is sent for rows that name only them.")]
	public void Find_ShouldSendNothing_WhenOnlySeededRolesAreNamed() {
		// Arrange
		Guid[] seeded =
			[SysAdminUnitIds.AllEmployees, SysAdminUnitIds.AllPortalUsers, SysAdminUnitIds.SystemAdministrators];

		// Act
		UnboundRolesResult result = _finder.Find(seeded, null);

		// Assert
		result.Roles.Should().BeEmpty(because: "the base package carries these roles");
		_client.ReceivedCalls().Should().BeEmpty(because: "there is nothing to read");
	}

	[Test]
	[Description("A role that any package carries is not reported, whichever package it is, and the reading stops at the binding that holds it.")]
	public void Find_ShouldReportNothing_WhenAPackageCarriesTheRole() {
		// Arrange
		Holds(AppBinding, Role);

		// Act
		UnboundRolesResult result = _finder.Find([Role], null);

		// Assert
		result.Should().BeEquivalentTo(new UnboundRolesResult([]), because: "Creatio accepts a role of any package");
		_writer.DidNotReceive().FetchBoundRows(ProductBinding, Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("A role in no package is reported with what its binding needs, and its functional parent in the same position comes before it.")]
	public void Find_ShouldReportTheParentFirst_WhenBothAreInNoPackage() {
		// Arrange
		Unit(Role, "HR advisers", 6, Parent);
		Unit(Parent, "HR", 6, SysAdminUnitIds.AllEmployees);

		// Act
		UnboundRolesResult result = _finder.Find([Role], null);

		// Assert
		result.Error.Should().BeNull(because: "everything was read");
		result.Roles.Should().Equal(new[] {
			new UnboundRole(Parent, "HR", 6, SysAdminUnitIds.AllEmployees, 0, true, ParentOnly: true),
			new UnboundRole(Role, "HR advisers", 6, Parent, 0, true)
		}, because: "a role is bound only when its parent is in a package too");
	}

	[Test]
	[Description("When the rows name both a role and its parent, the parent still comes first, whatever order the site answers in.")]
	public void Find_ShouldReportTheParentFirst_WhenTheRowsNameBoth() {
		// Arrange
		Select("SysAdminUnit", Role.ToString(),
			$"{{\"Id\":\"{Role}\",\"Name\":\"HR advisers\",\"Type\":6,\"ParentId\":\"{Parent}\"}},"
			+ $"{{\"Id\":\"{Parent}\",\"Name\":\"HR\",\"Type\":6,\"ParentId\":\"{SysAdminUnitIds.AllEmployees}\"}}");

		// Act
		UnboundRolesResult result = _finder.Find([Role, Parent], null);

		// Assert
		result.Roles.Select(role => role.Id).Should().Equal(new[] { Parent, Role }, because: "the parent is bound first");
		result.Roles.Should().OnlyContain(role => !role.ParentOnly && role.Active && role.ConnectionType == 0,
			because: "rows name both, and a missing value is an active internal role");
	}

	[Test]
	[Description("Roles that are each other's parent end the search and are both reported.")]
	public void Find_ShouldEnd_WhenTheParentsFormACycle() {
		// Arrange
		Unit(Role, "A", 6, Parent);
		Unit(Parent, "B", 6, Role);

		// Act
		UnboundRolesResult result = _finder.Find([Role], null);

		// Assert
		result.Roles.Should().HaveCount(2, because: "each is read once");
	}

	[Test]
	[Description("A role established as unbound stays in the answer when the read of its parent fails.")]
	public void Find_ShouldKeepTheRolesFound_WhenALaterReadFails() {
		// Arrange
		Unit(Role, "HR advisers", 6, Parent);
		Select("SysAdminUnit", Parent.ToString(), "");

		// Act
		UnboundRolesResult result = _finder.Find([Role], null);

		// Assert
		result.Error.Should().NotBeNull(because: "the parent is not known");
		result.Roles.Select(role => role.Id).Should().Equal(new[] { Role }, because: "this one is established");
	}

	[Test]
	[Description("When the site returns some of the roles asked for, those stay in the answer, with their parents, next to the error that names the missing one.")]
	public void Find_ShouldKeepTheRolesReturned_WhenAnotherIsMissing() {
		// Arrange
		Guid deleted = Guid.Parse("33333333-0000-4000-8000-000000000003");
		Unit(Role, "HR advisers", 6, Parent);
		Unit(Parent, "HR", 6, SysAdminUnitIds.AllEmployees);

		// Act
		UnboundRolesResult result = _finder.Find([deleted, Role], null);

		// Assert
		result.Error.Should().Contain(deleted.ToString(), because: "this one was not read");
		result.Roles.Select(role => role.Id).Should().Equal(new[] { Parent, Role },
			because: "these are read and no package carries them");
	}

	[Test]
	[Description("The error names every role the site did not return, also when a later read fails.")]
	public void Find_ShouldNameEveryMissingRole_WhenALaterReadFails() {
		// Arrange
		Guid[] deleted = [Guid.Parse("33333333-0000-4000-8000-000000000003"), Guid.Parse("44444444-0000-4000-8000-000000000004")];
		Unit(Role, "HR advisers", 6, Parent);
		_client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains(Parent.ToString())),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(_ => throw new TimeoutException("late"));

		// Act
		UnboundRolesResult result = _finder.Find([deleted[0], Role, deleted[1]], null);

		// Assert
		result.Error.Should().Contain(deleted[0].ToString(), because: "it was not returned")
			.And.Contain(deleted[1].ToString(), because: "it was not returned either")
			.And.Contain("late", because: "the later fault is reported too");
		result.Roles.Select(role => role.Id).Should().Equal(new[] { Role }, because: "this one is established");
	}

	[Test]
	[Description("A binding that cannot be read is named with its package: that is what a user needs to repair or delete it.")]
	public void Find_ShouldNameTheBinding_WhenItsRowsCannotBeRead() {
		// Arrange
		Select("SysPackageSchemaData", "", $"{{\"UId\":\"{AppBinding}\",\"Name\":\"UsrRoles\",\"PackageName\":\"UsrApp\"}}");
		_writer.FetchBoundRows(AppBinding, Arg.Any<CreatioRequestOptions>())
			.Returns(_ => throw new InvalidOperationException("GetBoundSchemaData failed"));

		// Act
		UnboundRolesResult result = _finder.Find([Role], null);

		// Assert
		result.Error.Should().Contain("'UsrRoles'", because: "the binding is named")
			.And.Contain("'UsrApp'", because: "its package is named")
			.And.Contain("GetBoundSchemaData failed", because: "the reason reaches the caller");
	}

	[Test]
	[Description("A parent that a package carries is not reported with its unbound child.")]
	public void Find_ShouldReportOnlyTheChild_WhenAPackageCarriesTheParent() {
		// Arrange
		Holds(ProductBinding, Parent);
		Unit(Role, "HR advisers", 6, Parent);

		// Act
		UnboundRolesResult result = _finder.Find([Role], null);

		// Assert
		result.Roles.Should().ContainSingle(because: "the parent is already in a package").Which.Id.Should().Be(Role,
			because: "only the child is missing");
	}

	[TestCase(0, AdminUnitKind.Organizational)]
	[TestCase(2, AdminUnitKind.Organizational)]
	[TestCase(4, AdminUnitKind.User)]
	[TestCase(7, AdminUnitKind.User)]
	[Description("Organizational roles and users are reported as what they are, and their parents are not followed: they are not offered for binding.")]
	public void Find_ShouldNotFollowTheParent_WhenTheUnitIsNoFunctionalRole(int type, AdminUnitKind kind) {
		// Arrange
		Unit(Role, "Sales", type, Parent);

		// Act
		UnboundRolesResult result = _finder.Find([Role], null);

		// Assert
		result.Roles.Should().ContainSingle(because: "the parent is not looked up").Which.Kind.Should().Be(kind,
			because: "the next step depends on it");
	}

	[Test]
	[Description("A read that fails, and a unit the site does not return, answer an error and name no role.")]
	public void Find_ShouldAnswerAnError_WhenTheRolesCannotBeRead() {
		// Arrange
		Select("SysAdminUnit", Role.ToString(), "");

		// Act
		UnboundRolesResult notReturned = _finder.Find([Role], null);
		_writer.FetchBoundRows(Arg.Any<Guid>(), Arg.Any<CreatioRequestOptions>()).Returns(_ => throw new TimeoutException("late"));
		UnboundRolesResult failed = _finder.Find([Role], null);

		// Assert
		notReturned.Error.Should().Contain(Role.ToString(), because: "the unit is named");
		failed.Error.Should().Contain("late", because: "the fault is passed on");
		failed.Roles.Should().BeEmpty(because: "nothing is known about the role");
	}
}
