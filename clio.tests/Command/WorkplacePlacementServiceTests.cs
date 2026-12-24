using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.ObjectRights;
using Clio.Common;
using Clio.Package;
using Clio.Tests.Command.ObjectRights;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Behaviour of <see cref="WorkplacePlacementService"/> over an in-memory environment: the workplace is created or
/// reused, the section's My applications placement is moved, roles are granted, every row is bound into the
/// package, a re-run changes nothing, and a bad input changes nothing.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class WorkplacePlacementServiceTests {

	private const string Environment = "dev";
	private const string Package = "UsrOrdersApp";
	private const string SectionCode = "UsrOrders";
	private const string WorkplaceName = "Orders";

	private FakeEnvironment _env;
	private IPackageTargetResolver _packageResolver;
	private INavigationCacheResetter _resetter;
	private IUnboundRoleFinder _unboundRoles;
	private WorkplacePlacementService _sut;

	[SetUp]
	public void SetUp() {
		_env = new FakeEnvironment();
		_packageResolver = Substitute.For<IPackageTargetResolver>();
		_packageResolver.Resolve(Arg.Any<string>(), true)
			.Returns(PackageTargetResolution.Resolved(Package, FakeEnvironment.PackageUId));
		_resetter = Substitute.For<INavigationCacheResetter>();
		_resetter.BuildBrowserSessionNote(Arg.Any<EnvironmentSettings>()).Returns("browser note");
		_unboundRoles = Substitute.For<IUnboundRoleFinder>();
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([]));
		_sut = new WorkplacePlacementService(_env, _env, _packageResolver, _resetter,
			Substitute.For<IApplicationClient>(), new EnvironmentSettings(), _unboundRoles);
	}

	/// <summary>
	/// The guard the fake's throwing DeleteBinding used to be: a test that does not expect a binding drop fails when
	/// any path drops one.
	/// </summary>
	[TearDown]
	public void TearDown() {
		if (!_env.ExpectBindingDrops) {
			_env.DeletedBindings.Should().BeEmpty(
				because: "the placement tool drops a binding only after a move out of My applications that leaves the package nothing there");
		}
	}

	private static WorkplacePlacementRequest Request(IReadOnlyList<string> roles = null, bool remove = true,
		string workplace = WorkplaceName, int? position = null) =>
		new(Environment, null, SectionCode, workplace, "web", roles ?? ["Sales managers"], remove, position);

	[Test]
	[Description("Creates the workplace, moves the My applications placement into it, grants the role and binds every row into the package with the workplace's full column set.")]
	public void Place_ShouldCreateWorkplaceMoveSectionAndGrantRole_WhenWorkplaceDoesNotExist() {
		// Arrange
		Guid myAppsRow = _env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Workplace.Created.Should().BeTrue(because: "no workplace with that name existed");
		result.Workplace.BindingName.Should().Be("SysWorkplace_Orders", because: "a new binding is named <Schema>_<Workplace>");
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved, because: "the app should leave My applications");
		result.Section.PlacementId.Should().Be(myAppsRow, because: "a move changes the existing row's parent instead of adding one");
		result.Section.BindingName.Should().Be("SysModuleInWorkplace_UsrOrders",
			because: "the binding create-app already ships for the row is updated, not a parallel one");
		_env.Placements.Single().WorkplaceId.Should().Be(result.Workplace.Id,
			because: "the only placement of the section is now in the target workplace");
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted, because: "the role had no grant yet");
		_env.Grants.Should().ContainSingle(grant => grant.WorkplaceId == result.Workplace.Id
			&& grant.TargetId == FakeEnvironment.SalesManagersId, because: "the role now sees the workplace");
		IReadOnlyDictionary<string, string> boundWorkplace = _env.BoundRow("SysWorkplace_Orders", result.Workplace.Id);
		boundWorkplace.Keys.Should().Contain(["Id", "Name", "Position", "SysApplicationClientType", "Type", "LoaderId"],
			because: "an install supplies no defaults, so the binding must carry the whole column set");
		boundWorkplace["Type"].Should().Be(FakeEnvironment.DefaultTypeId.ToString(),
			because: "Type is read back from the live row the platform filled in");
		_env.BoundRow("SysAdminUnitInWorkplace_Orders", result.Roles.Single().GrantId).Should().NotBeNull(
			because: "the grant ships with the package");
		result.Warnings.Should().BeEmpty(because: "nothing unusual happened");
	}

	[Test]
	[Description("A second identical call creates nothing and reports every part as already present.")]
	public void Place_ShouldChangeNothing_WhenRunTwice() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		WorkplacePlacementResult first = _sut.Place(Request());
		int bindingsBefore = _env.CreatedBindings.Count;

		// Act
		WorkplacePlacementResult second = _sut.Place(Request());

		// Assert
		second.Workplace.Created.Should().BeFalse(because: "the workplace from the first run is reused");
		second.Workplace.Id.Should().Be(first.Workplace.Id, because: "it is the same workplace");
		second.Section.Action.Should().Be(WorkplacePlacementService.ActionAlreadyPresent, because: "the section is already there");
		second.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionAlreadyGranted, because: "the grant exists");
		_env.Workplaces.Should().HaveCount(2, because: "My applications plus the one target workplace, no duplicate");
		_env.Placements.Should().HaveCount(1, because: "a re-run must not duplicate the placement");
		_env.Grants.Should().HaveCount(1, because: "a re-run must not duplicate the grant");
		_env.CreatedBindings.Count.Should().Be(bindingsBefore, because: "every binding already exists");
		second.Workplace.BindingName.Should().Be(first.Workplace.BindingName, because: "the existing binding is found by its row");
	}

	[Test]
	[Description("Adds a new placement and leaves the My applications one when remove-from-my-applications is false.")]
	public void Place_ShouldAddPlacement_WhenRemoveFromMyApplicationsIsFalse() {
		// Arrange
		Guid myAppsRow = _env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(remove: false));

		// Assert
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionCreated, because: "the caller asked for a second placement");
		_env.Placements.Should().HaveCount(2, because: "the My applications placement stays");
		_env.Placements.Single(row => row.Id == myAppsRow).WorkplaceId.Should().Be(FakeEnvironment.MyApplicationsId,
			because: "the original row is untouched");
	}

	[Test]
	[Description("Reuses the oldest of several same-named workplaces and warns about the others.")]
	public void Place_ShouldReuseOldestAndWarn_WhenSeveralWorkplacesShareTheName() {
		// Arrange
		Guid oldest = _env.SeedWorkplace(WorkplaceName);
		_env.SeedWorkplace(WorkplaceName);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Workplace.Id.Should().Be(oldest, because: "the oldest match is the stable choice across runs");
		result.Workplace.Created.Should().BeFalse(because: "an existing workplace was reused");
		result.Warnings.Should().Contain(warning => warning.Contains("2 workplaces are named"),
			because: "the agent must tell the user the name is ambiguous");
		result.Warnings.Should().Contain(warning => warning.Contains("now bound there"),
			because: "adopting a workplace the package did not ship changes what the package installs");
	}

	[Test]
	[Description("Refuses an ambiguous role name before any write.")]
	public void Place_ShouldThrowBeforeWriting_WhenRoleNameIsAmbiguous() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.AdminUnits.Add(new AdminUnitRecord(Guid.NewGuid(), "Sales managers"));

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*matches 2*",
			because: "a role name must identify exactly one SysAdminUnit");
		_env.Upserts.Should().BeEmpty(because: "every input is resolved before the first write");
		_env.CreatedBindings.Should().BeEmpty(because: "nothing is written on an input error");
	}

	[Test]
	[Description("A role that no package carries is refused before the first write, naming the role and the binding that fixes it, instead of failing after the workplace was written.")]
	public void Place_ShouldRefuseBeforeWriting_WhenARoleIsInNoPackage() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([
			new UnboundRole(FakeEnvironment.SalesManagersId, "Sales managers", 6, SysAdminUnitIds.AllEmployees, 0, true)
		]));

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage($"*'Sales managers' ({FakeEnvironment.SalesManagersId}, functional role, type 6)*",
				because: "the error names the role that keeps the grant out of the package")
			.WithMessage($"*create-data-binding-db with package-name={Package}*",
				because: "the error names the step that binds the role")
			.WithMessage("*Nothing was changed.", because: "the call stops before its first write");
		object[] check = ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Single();
		((IEnumerable<Guid>)check[0]).Should().Equal([FakeEnvironment.SalesManagersId],
			because: "the roles the grants name are checked");
		CreatioRequestOptions options = (CreatioRequestOptions)check[1];
		options.MaxAttempts.Should().Be(1, because: "a check before a write is not repeated after a timeout");
		options.Deadline.Should().NotBeNull(because: "an unlimited scan could outlast an MCP client's wait");
		options.Deadline.Budget.Should().Be(TimeSpan.FromSeconds(20), because: "the check before a write has 20 s");
		_env.Upserts.Should().BeEmpty(because: "nothing is written for a role that cannot be bound");
		_env.CreatedBindings.Should().BeEmpty(because: "no binding is created for a role that cannot be bound");
		_resetter.DidNotReceiveWithAnyArgs().TryReset(default, default);
	}

	[TestCase(1, "Do not rely on a package for the role(s) 'Sales managers'")]
	[TestCase(4, "Never bind the user(s) 'Sales managers'")]
	[Description("An organizational role or a user that no package carries is refused too: its grant could never be bound, so the call would fail after its first write, before the section is placed, on every repeat. The refusal sends the caller to a functional role.")]
	public void Place_ShouldSendToAFunctionalRole_WhenTheUnboundUnitIsNoFunctionalRole(int type, string expected) {
		// Arrange
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([
			new UnboundRole(FakeEnvironment.SalesManagersId, "Sales managers", type, SysAdminUnitIds.AllEmployees, 0, true)
		]));

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage($"*{expected}*", because: "the next step depends on what the unit is")
			.WithMessage("*grant the workplace instead to a functional role under All employees, All external users or another such functional role*",
				because: "the advice is about the workplace, not an object's rights")
			.WithMessage("*granted by hand in Creatio on each site, this one included*",
				because: "the call is refused on this site too")
			.Which.Message.Should().NotContain("create-data-binding-db", because: "this unit is not bound");
		_env.Upserts.Should().BeEmpty(because: "nothing is written for a unit that cannot be bound");
	}

	[Test]
	[Description("A role check that cannot be read does not block the placement: it goes on and warns that the check was not made.")]
	public void Place_ShouldWarn_WhenTheRoleCheckCannotBeRead() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([], "The request timed out."));

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "the placement itself succeeded");
		result.Warnings.Should().Contain(w => w.Contains("could not be read (The request timed out.)"),
			because: "an unread check is not a passed one");
		_env.Upserts.Should().NotBeEmpty(because: "the call went on");
	}

	[Test]
	[Description("A write that fails after the first one, when the role check got no answer, does not send the caller to re-run alone: a role in no package would fail every repeat the same way, so the error names the unread check and how to grant a role that travels.")]
	public void Place_ShouldNotPromiseAConvergingRerun_WhenTheRoleCheckWasNotRead() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.FailUpsertOfSchema = WorkplacePlacementService.RoleGrantSchema;
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([], "The request timed out."));

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().Contain("already on the environment", because: "rows were written before the failure")
			.And.Contain("was not read (see warnings)", because: "the role check had no answer")
			.And.Contain("a re-run fails the same way", because: "a role in no package fails every repeat")
			.And.NotContain("Re-run the same call to converge.", because: "a re-run alone may never converge");
	}

	[Test]
	[Description("A write that fails after the first one, when every role was checked, still says that a re-run converges.")]
	public void Place_ShouldPromiseAConvergingRerun_WhenTheRoleCheckWasRead() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.FailUpsertOfSchema = WorkplacePlacementService.RoleGrantSchema;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().EndWith("Re-run the same call to converge.",
			because: "every role is carried by a package, so the failure was not the role's");
	}

	[Test]
	[Description("A call that grants no role does not read the role bindings.")]
	public void Place_ShouldNotCheckRoles_WhenNoRoleIsGranted() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		_sut.Place(Request(roles: [], remove: false));

		// Assert
		ReceivedCallLog.CallsTo(_unboundRoles, nameof(IUnboundRoleFinder.Find)).Should().BeEmpty(
			because: "there is no grant row to bind");
	}

	[Test]
	[Description("Refuses an unknown section code before any write.")]
	public void Place_ShouldThrowBeforeWriting_WhenSectionIsUnknown() {
		// Arrange
		WorkplacePlacementRequest request = Request() with { SectionCode = "UsrMissing" };

		// Act
		Action act = () => _sut.Place(request);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*UsrMissing*",
			because: "the error names the code that was not found");
		_env.Upserts.Should().BeEmpty(because: "nothing is written on an input error");
	}

	[Test]
	[Description("Refuses a client type other than web or mobile.")]
	public void Place_ShouldThrow_WhenClientTypeIsUnknown() {
		// Arrange
		WorkplacePlacementRequest request = Request() with { ClientType = "desktop" };

		// Act
		Action act = () => _sut.Place(request);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*web*mobile*",
			because: "the error lists the accepted values");
	}

	[Test]
	[Description("Relays the package resolver's error when the target package cannot receive writes.")]
	public void Place_ShouldThrow_WhenPackageCannotBeResolved() {
		// Arrange
		_packageResolver.Resolve(Arg.Any<string>(), true)
			.Returns(PackageTargetResolution.Unresolvable("Package 'X' is locked."));

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*locked*",
			because: "a locked package cannot ship the bindings");
	}

	[Test]
	[Description("Warns that nobody sees the workplace when no role is granted and the section is added, not moved.")]
	public void Place_ShouldWarn_WhenNoRoleIsGranted() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(roles: [], remove: false));

		// Assert
		result.Roles.Should().BeEmpty(because: "no role was asked for");
		result.Warnings.Should().Contain(warning => warning.Contains("nobody sees it"),
			because: "a workplace without a grant is invisible");
	}

	[Test]
	[Description("Resolves a role passed by id and updates the workplace position when one is given.")]
	public void Place_ShouldAcceptRoleIdAndPosition() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(roles: [FakeEnvironment.SalesManagersId.ToString()],
			position: 7));

		// Assert
		result.Roles.Single().RoleId.Should().Be(FakeEnvironment.SalesManagersId, because: "a GUID is taken as an id");
		result.Workplace.Position.Should().Be(7, because: "the requested position is written by update and read back");
	}

	[Test]
	[Description("Refuses, before any write, to move the section out of My applications into a workplace no role sees, because that hides the app from everyone.")]
	public void Place_ShouldThrowBeforeWriting_WhenMoveWouldHideSection() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		Action act = () => _sut.Place(Request(roles: []));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*hide the app*",
			because: "a section moved into a workplace without a grant disappears from navigation");
		_env.Upserts.Should().BeEmpty(because: "the refusal comes before the first write");
		_env.Placements.Single().WorkplaceId.Should().Be(FakeEnvironment.MyApplicationsId,
			because: "the section stays in My applications");
	}

	[Test]
	[Description("Grants the roles before moving the section, so a failed grant leaves the section in My applications instead of in a workplace nobody sees.")]
	public void Place_ShouldLeaveSectionInMyApplications_WhenGrantFails() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.FailUpsertOfSchema = WorkplacePlacementService.RoleGrantSchema;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().Contain("failed", because: "the grant write failed");
		_env.Placements.Single().WorkplaceId.Should().Be(FakeEnvironment.MyApplicationsId,
			because: "the placement is moved only after every grant is written");
	}

	[Test]
	[Description("A failure after the first write returns what was already written and still resets the navigation cache, instead of an error that reads as 'nothing changed'.")]
	public void Place_ShouldReportWrittenRowsAndResetCache_WhenAWriteFailsAfterTheFirst() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.FailUpsertOfSchema = WorkplacePlacementService.SectionPlacementSchema;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().Contain("already on the environment",
			because: "the caller must not conclude that nothing changed");
		Guid workplaceId = _env.FindWorkplaces(WorkplaceName, FakeEnvironment.WebClientTypeId).Single().Id;
		result.Written.Should().Contain(write => write.Schema == WorkplacePlacementService.WorkplaceSchema
			&& write.Id == workplaceId, because: "the new workplace row exists");
		result.Written.Should().Contain(write => write.Schema == WorkplacePlacementService.RoleGrantSchema
			&& write.Id != null, because: "the grant row exists");
		result.Written.Should().Contain(write => write.Id == null && write.BindingName == "SysWorkplace_Orders",
			because: "a created binding is a write too");
		result.NextStep.Should().Contain("log out", because: "the written rows are seen only after a re-login");
		_resetter.Received(1).TryReset(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>());
	}

	[Test]
	[Description("Still throws, without resetting the navigation cache, when a step fails before the first write.")]
	public void Place_ShouldThrow_WhenFailureComesBeforeTheFirstWrite() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		Action act = () => _sut.Place(Request(roles: ["Nobody"]));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "nothing was written, so there is nothing to report");
		_env.CreatedBindings.Should().BeEmpty(because: "the input is resolved before the first write");
		_resetter.DidNotReceiveWithAnyArgs().TryReset(default, default);
	}

	[Test]
	[Description("Reports a binding creation that failed as attempted, because it may have changed the environment.")]
	public void Place_ShouldReportFailedBindingCreation() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.FailCreateBinding = true;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Written.Should().ContainSingle(write => write.Id == null && write.BindingName == "SysWorkplace_Orders",
			because: "a write is recorded before it is made");
		result.Error.Should().Contain("failed", because: "the caller learns what failed");
	}

	[Test]
	[Description("Binds a moved placement into the target package when no package ships it yet.")]
	public void Place_ShouldBindMovedPlacementInPackage_WhenNoPackageShipsIt() {
		// Arrange
		Guid row = _env.SeedMyApplicationsPlacement(bindInPackage: false);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved, because: "the row is moved");
		_env.BoundRow("SysModuleInWorkplace_UsrOrders", row).Should().NotBeNull(
			because: "the moved row must ship with the package");
	}

	[Test]
	[Description("Refuses, before any write, to move a placement another package ships, because installing that package would undo the move; the error names the package.")]
	public void Place_ShouldThrowBeforeWriting_WhenAnotherPackageShipsThePlacement() {
		// Arrange
		Guid row = _env.SeedMyApplicationsPlacement(bindInPackage: false);
		_env.OtherPackageBindings["SysModuleInWorkplace_UsrOrders"] = ("SysModuleInWorkplace", new() {
			[row] = new() { ["Id"] = row.ToString(), ["SysWorkplace"] = FakeEnvironment.MyApplicationsId.ToString() }
		});

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage($"*'{FakeEnvironment.OtherPackage}'*",
			because: "two packages shipping one row with different workplaces is decided by install order");
		_env.Upserts.Should().BeEmpty(because: "the refusal comes before the first write");
	}

	[Test]
	[Description("Refuses the move when another package ships the placement even though the target package ships it too, because install order would decide where the section ends up.")]
	public void Place_ShouldThrowBeforeWriting_WhenTargetAndAnotherPackageBothShipThePlacement() {
		// Arrange
		Guid row = _env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.OtherPackageBindings["SysModuleInWorkplace_Custom"] = ("SysModuleInWorkplace", new() {
			[row] = new() { ["Id"] = row.ToString(), ["SysWorkplace"] = FakeEnvironment.MyApplicationsId.ToString() }
		});

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage($"*'{FakeEnvironment.OtherPackage}'*",
			because: "installing the other package would put the section back in My applications");
		_env.Upserts.Should().BeEmpty(because: "the refusal comes before the first write");
	}

	[Test]
	[Description("Finds another package's binding with one lookup, without reading every other package's bindings one by one.")]
	public void Place_ShouldNotReadOtherPackagesBindings_WhenCheckingTheMove() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		for (int index = 0; index < 50; index++) {
			Guid unrelated = Guid.NewGuid();
			_env.OtherPackageBindings[$"SysModuleInWorkplace_Other{index}"] = ("SysModuleInWorkplace", new() {
				[unrelated] = new() { ["Id"] = unrelated.ToString() }
			});
		}

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved, because: "no other package ships the row");
		_env.ReadBindingPackages.Should().NotContain(FakeEnvironment.OtherPackage,
			because: "a per-binding read of every other package costs one round-trip per binding");
		_env.ShippingRowLookups.Should().Be(1,
			because: "one lookup answers which packages ship the moved placement");
	}

	[Test]
	[Description("Reads a binding whose bound data could not be parsed instead of treating it as not shipping the row.")]
	public void Place_ShouldReadUnverifiedBinding_WhenItsBoundDataCouldNotBeParsed() {
		// Arrange
		Guid row = _env.SeedMyApplicationsPlacement(bindInPackage: false);
		_env.OtherPackageBindings["SysModuleInWorkplace_Custom"] = ("SysModuleInWorkplace", new() {
			[row] = new() { ["Id"] = row.ToString() }
		});
		_env.UnparseableBindings.Add("SysModuleInWorkplace_Custom");

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage($"*'{FakeEnvironment.OtherPackage}'*",
			because: "the per-binding read still finds the row the other package ships");
		_env.ReadBindingPackages.Should().Contain(FakeEnvironment.OtherPackage,
			because: "only the unparseable binding is read on its own");
	}

	[Test]
	[Description("Records a write before making it, so an upsert that fails half-way is still reported as written.")]
	public void Place_ShouldReportTheFailingWrite_WhenTheFirstUpsertFails() {
		// Arrange: the workplace and its binding exist, so the failing upsert is the call's first write.
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid orders = _env.SeedWorkplace(WorkplaceName);
		_env.Bindings["SysWorkplace_Orders"] = ("SysWorkplace", new() { [orders] = new() { ["Id"] = orders.ToString() } });
		_env.FailUpsertOfSchema = WorkplacePlacementService.WorkplaceSchema;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().NotBeNull(because: "the workplace upsert failed");
		result.Written.Should().ContainSingle(write => write.Id == orders,
			because: "the live update may have happened before the binding save failed");
		_env.CreatedBindings.Should().BeEmpty(because: "the upsert was the first and only write");
	}

	[Test]
	[Description("Leaves an existing grant another package ships unbound, so two packages never ship one grant.")]
	public void Place_ShouldNotRebindGrant_WhenAnotherPackageShipsIt() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid sales = _env.SeedWorkplace(WorkplaceName);
		Guid grant = Guid.NewGuid();
		_env.Grants.Add(new WorkplaceJunctionRecord(grant, sales, FakeEnvironment.SalesManagersId));
		_env.OtherPackageBindings["SysWorkplace_Sales"] = ("SysWorkplace", new() {
			[sales] = new() { ["Id"] = sales.ToString() }
		});
		_env.OtherPackageBindings["SysAdminUnitInWorkplace_Sales"] = ("SysAdminUnitInWorkplace", new() {
			[grant] = new() { ["Id"] = grant.ToString() }
		});

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		WorkplacePlacementRole role = result.Roles.Single();
		role.Action.Should().Be(WorkplacePlacementService.ActionAlreadyGranted, because: "the grant exists");
		role.BindingName.Should().BeNull(because: "the grant belongs to the other package");
		_env.Bindings.Values.Should().NotContain(binding => binding.Rows.ContainsKey(grant),
			because: "binding it here too would let install order decide the grant");
	}

	[Test]
	[Description("Accepts an unchanged position for a workplace another package ships, so a re-run converges.")]
	public void Place_ShouldAcceptUnchangedPosition_ForAnotherPackagesWorkplace() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid sales = _env.SeedWorkplace(WorkplaceName);
		_env.OtherPackageBindings["SysWorkplace_Sales"] = ("SysWorkplace", new() {
			[sales] = new() { ["Id"] = sales.ToString() }
		});

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(position: 5));

		// Assert
		result.Error.Should().BeNull(because: "position 5 is the workplace's current position, so nothing changes");
		result.Workplace.Position.Should().Be(5, because: "the workplace is untouched");
	}

	[Test]
	[Description("Uses an existing workplace another package ships without binding it into the target package, and warns.")]
	public void Place_ShouldUseButNotBindWorkplace_WhenAnotherPackageShipsIt() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid sales = _env.SeedWorkplace(WorkplaceName);
		_env.OtherPackageBindings["SysWorkplace_Sales"] = ("SysWorkplace", new() {
			[sales] = new() { ["Id"] = sales.ToString() }
		});

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Workplace.Id.Should().Be(sales, because: "the existing workplace is used");
		result.Workplace.BindingName.Should().BeNull(because: "the workplace row belongs to the other package");
		_env.Bindings.Values.Where(binding => binding.Schema == WorkplacePlacementService.WorkplaceSchema)
			.Should().NotContain(binding => binding.Rows.ContainsKey(sales),
				because: "binding a shared workplace lets either install overwrite or remove it");
		result.Warnings.Should().Contain(warning => warning.Contains(FakeEnvironment.OtherPackage),
			because: "the caller learns the dependency on the owning package");
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved, because: "the section is still placed");
	}

	[Test]
	[Description("Refuses, before any write, a position change for a workplace another package ships.")]
	public void Place_ShouldThrowBeforeWriting_WhenPositionTargetsAnotherPackagesWorkplace() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid sales = _env.SeedWorkplace(WorkplaceName);
		_env.OtherPackageBindings["SysWorkplace_Sales"] = ("SysWorkplace", new() {
			[sales] = new() { ["Id"] = sales.ToString() }
		});

		// Act
		Action act = () => _sut.Place(Request(position: 2));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*position*",
			because: "the position of another package's workplace is not this package's to change");
		_env.Upserts.Should().BeEmpty(because: "the refusal comes before the first write");
	}

	[Test]
	[Description("Reads the target workplaces once per call and names the section's workplaces from the placement read, not one read per workplace.")]
	public void Place_ShouldNotRepeatReads() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		_env.FindWorkplacesCalls[WorkplaceName].Should().Be(1, because: "the loaded list is passed to every step");
		_env.SectionPlacementReads.Should().Be(2, because: "one read before the writes and one read-back after them");
		result.SectionWorkplaces.Should().ContainSingle(location => location.Name == WorkplaceName,
			because: "the name comes with the placement read");
	}

	[Test]
	[Description("Adds the section and warns when My applications cannot be identified, instead of silently leaving a second placement.")]
	public void Place_ShouldWarn_WhenMyApplicationsCannotBeIdentified() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.RenameMyApplications("Мої застосунки", withBinding: false);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionCreated,
			because: "nothing identifies the placement to move");
		result.Warnings.Should().Contain(warning => warning.Contains("could not be identified"),
			because: "the caller asked for a move and must learn it did not happen");
	}

	[Test]
	[Description("Never names a workplace binding SysWorkplace_MyApps, which identifies My applications.")]
	public void WorkplaceBindingName_ShouldAvoidMyApplicationsBinding() {
		// Act
		string name = WorkplacePlacementService.WorkplaceBindingName("MyApps");

		// Assert
		name.Should().NotBe(WorkplacePlacementService.MyApplicationsBindingName,
			because: "a user workplace in that binding would be taken for My applications");
		WorkplacePlacementService.WorkplaceBindingName("Orders").Should().Be("SysWorkplace_Orders",
			because: "other names keep the plain form");
	}

	[Test]
	[Description("Warns when the platform left Type or LoaderId empty, because the binding cannot carry them.")]
	public void Place_ShouldWarn_WhenTypeOrLoaderIsEmpty() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.FillDefaultsOnInsert = false;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Warnings.Should().Contain(warning => warning.Contains("empty Type or LoaderId"),
			because: "an incomplete binding installs a broken workplace elsewhere");
	}

	[Test]
	[Description("mode=existing refuses a workplace that does not exist, before any write.")]
	public void Place_ShouldThrowBeforeWriting_WhenModeIsExistingAndWorkplaceIsMissing() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		Action act = () => _sut.Place(Request() with { Mode = "existing" });

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*mode=new*",
			because: "the error tells the caller how to create the workplace instead");
		_env.Upserts.Should().BeEmpty(because: "nothing is written when the mode cannot be satisfied");
	}

	[Test]
	[Description("mode=existing reuses the named workplace.")]
	public void Place_ShouldReuseWorkplace_WhenModeIsExisting() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid existing = _env.SeedWorkplace(WorkplaceName);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { Mode = "existing" });

		// Assert
		result.Workplace.Id.Should().Be(existing, because: "the caller asked for the existing workplace");
		result.SectionWorkplaces.Select(location => location.Id).Should().Equal([existing],
			because: "the section was moved, so it is only in the target now");
	}

	[Test]
	[Description("workplace-type=portal creates the workplace with the Portal type on the live insert, and its binding carries Type, LoaderId and the client type.")]
	public void Place_ShouldCreatePortalWorkplace_WhenWorkplaceTypeIsPortal() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { WorkplaceType = "portal" });

		// Assert
		_env.WorkplaceInserts.Single()["Type"].Should().Be(FakeEnvironment.PortalTypeId.ToString(),
			because: "the type is set on the insert, not left to the platform default");
		result.Workplace.Type.Should().Be("portal", because: "the result reports the type read back");
		IReadOnlyDictionary<string, string> bound = _env.BoundRow("SysWorkplace_Orders", result.Workplace.Id);
		bound["Type"].Should().Be(FakeEnvironment.PortalTypeId.ToString(),
			because: "an install creates the workplace from the binding, so it must carry the Portal type");
		bound["LoaderId"].Should().Be(FakeEnvironment.DefaultLoaderId.ToString(),
			because: "LoaderId is still read back from the platform when Type is passed explicitly");
		bound.Keys.Should().Contain("SysApplicationClientType", because: "a workplace without a client type does not render");
	}

	[Test]
	[Description("Without workplace-type the insert sends no Type and the result reports the platform default as general.")]
	public void Place_ShouldLeaveTypeToPlatform_WhenWorkplaceTypeIsOmitted() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		_env.WorkplaceInserts.Single().Keys.Should().NotContain("Type", because: "the behaviour without the argument is unchanged");
		result.Workplace.Type.Should().Be("general", because: "the default type is named by its code, not its translated name");
	}

	[TestCase("existing")]
	[TestCase(null)]
	[Description("A same-named workplace of another type is refused before any write and is never retyped.")]
	public void Place_ShouldRefuseBeforeWriting_WhenExistingWorkplaceHasAnotherType(string mode) {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid existing = _env.SeedWorkplace(WorkplaceName);

		// Act
		Action act = () => _sut.Place(Request() with { Mode = mode, WorkplaceType = "portal" });

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*type general, not portal*never changes*",
			because: "the error names the current type and says it was not changed");
		_env.Workplaces.Single(workplace => workplace.Id == existing).TypeId.Should().Be(FakeEnvironment.DefaultTypeId,
			because: "the existing workplace keeps its type");
		_env.Upserts.Should().BeEmpty(because: "the type is checked before the first write");
		_env.CreatedBindings.Should().BeEmpty(because: "nothing is written when the type does not match");
	}

	[Test]
	[Description("Among same-named workplaces, the one of the requested type is reused.")]
	public void Place_ShouldReuseWorkplaceOfRequestedType_WhenSeveralShareTheName() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedWorkplace(WorkplaceName);
		Guid portal = _env.SeedWorkplace(WorkplaceName, FakeEnvironment.PortalTypeId);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { WorkplaceType = "portal" });

		// Assert
		result.Workplace.Id.Should().Be(portal, because: "the name and the type both have to match");
		result.Workplace.Type.Should().Be("portal", because: "the reused workplace's type is reported");
	}

	[Test]
	[Description("Without workplace-type, the same-named workplace that already holds the section is reused and the move out of My applications is skipped, so no role is needed.")]
	public void Place_ShouldReuseHolderAndSkipMove_WhenSeveralShareTheNameWithoutWorkplaceType() {
		// Arrange
		Guid myAppsRow = _env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedWorkplace(WorkplaceName);
		Guid holder = _env.SeedWorkplace(WorkplaceName);
		_env.Placements.Add(new WorkplaceJunctionRecord(Guid.NewGuid(), holder, FakeEnvironment.SectionId));

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(roles: []));

		// Assert
		result.Workplace.Id.Should().Be(holder, because: "the workplace that already holds the section wins over the oldest");
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionAlreadyPresent,
			because: "the section is already in the reused workplace");
		_env.Placements.Single(row => row.Id == myAppsRow).WorkplaceId.Should().Be(FakeEnvironment.MyApplicationsId,
			because: "the move check is skipped, so the My applications row is neither refused nor moved");
	}

	[Test]
	[Description("With workplace-type, a same-named workplace of the requested type is reused even when another one holds the section, and the move check runs for it: no role sees it, so the move is refused before any write.")]
	public void Place_ShouldRefuseMoveIntoRequestedTypeWorkplace_WhenAnotherSameNamedOneHoldsTheSectionAndNoRoleSeesIt() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid general = _env.SeedWorkplace(WorkplaceName);
		_env.Placements.Add(new WorkplaceJunctionRecord(Guid.NewGuid(), general, FakeEnvironment.SectionId));
		_env.SeedWorkplace(WorkplaceName, FakeEnvironment.PortalTypeId);

		// Act
		Action act = () => _sut.Place(Request(roles: []) with { WorkplaceType = "portal" });

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*hide the app*",
			because: "the Portal workplace is the target, and no role sees it");
		_env.Upserts.Should().BeEmpty(because: "the refusal comes before the first write");
	}

	[Test]
	[Description("With workplace-type, the My applications row is moved into the same-named workplace of the requested type, not left because another same-named workplace holds the section.")]
	public void Place_ShouldMoveIntoRequestedTypeWorkplace_WhenAnotherSameNamedOneHoldsTheSection() {
		// Arrange
		Guid myAppsRow = _env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid general = _env.SeedWorkplace(WorkplaceName);
		_env.Placements.Add(new WorkplaceJunctionRecord(Guid.NewGuid(), general, FakeEnvironment.SectionId));
		Guid portal = _env.SeedWorkplace(WorkplaceName, FakeEnvironment.PortalTypeId);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { WorkplaceType = "portal" });

		// Assert
		result.Workplace.Id.Should().Be(portal, because: "the name and the type both have to match");
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved,
			because: "the section is not in the Portal workplace yet");
		result.Section.PlacementId.Should().Be(myAppsRow, because: "the My applications row is moved, not a new one added");
		_env.Placements.Single(row => row.Id == myAppsRow).WorkplaceId.Should().Be(portal,
			because: "the moved row now points at the Portal workplace");
		_env.Upserts.Should().Contain("SysModuleInWorkplace_UsrOrders",
			because: "the moved row is written through its existing binding");
	}

	[Test]
	[Description("The platform-seeded type id wins over another row that shares its code, so a custom type is never taken for General.")]
	public void Place_ShouldPreferSeededTypeId_WhenAnotherRowSharesTheCode() {
		// Arrange
		Guid seededGeneral = new("000a9225-728b-4778-a951-c42439ffe024");
		_env.WorkplaceTypes.Clear();
		_env.WorkplaceTypes.AddRange([new(Guid.NewGuid(), "Partner", 0), new(seededGeneral, "General", 0)]);
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { WorkplaceType = "general" });

		// Assert
		_env.WorkplaceInserts.Single()["Type"].Should().Be(seededGeneral.ToString(),
			because: "a code shared by two rows does not identify a type; the seeded id does");
		result.Workplace.Type.Should().Be("general", because: "the seeded General row is reported by its argument value");
	}

	[Test]
	[Description("Refuses an unknown workplace-type value and a type the environment does not have, before any write.")]
	public void Place_ShouldThrowBeforeWriting_WhenWorkplaceTypeIsUnknownOrMissing() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		Action unknown = () => _sut.Place(Request() with { WorkplaceType = "external" });
		Action missing = () => _sut.Place(Request() with { WorkplaceType = "self-service" });

		// Assert
		unknown.Should().Throw<InvalidOperationException>().WithMessage("*general*portal*self-service*",
			because: "the error lists the accepted values");
		missing.Should().Throw<InvalidOperationException>().WithMessage("*self-service*not found*",
			because: "a type the environment lacks cannot be set");
		_env.Upserts.Should().BeEmpty(because: "the type is resolved before the first write");
	}

	[Test]
	[Description("A custom SysWorkplaceType row with an empty Code is not taken for General, so the code fallback still finds the only General row.")]
	public void Place_ShouldIgnoreTypeRowWithoutCode_WhenResolvingByCode() {
		// Arrange
		_env.WorkplaceTypes.Add(new(Guid.NewGuid(), "Custom", null));
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { WorkplaceType = "general" });

		// Assert
		_env.WorkplaceInserts.Single()["Type"].Should().Be(FakeEnvironment.DefaultTypeId.ToString(),
			because: "a row with no code must not make code 0 ambiguous");
		result.Workplace.Type.Should().Be("general", because: "the General row is reported by its argument value");
	}

	[Test]
	[Description("Moving the section out of My applications into a portal workplace warns that internal users no longer reach it there; adding a placement does not.")]
	public void Place_ShouldWarn_WhenSectionIsMovedIntoNonGeneralWorkplace() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult moved = _sut.Place(Request() with { WorkplaceType = "portal" });
		WorkplacePlacementResult general = _sut.Place(Request(workplace: "Back office"));

		// Assert
		moved.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved, because: "the default moves the row");
		moved.Warnings.Should().Contain(warning => warning.Contains("portal workplace")
			&& warning.Contains("remove-from-my-applications=false"),
			because: "the caller learns that internal users lost the app from My applications and how to keep it");
		general.Warnings.Should().NotContain(warning => warning.Contains("internal users"),
			because: "a placement into a General workplace needs no such warning");
	}

	[Test]
	[Description("No warning about internal users when the portal placement is added and the section stays in My applications.")]
	public void Place_ShouldNotWarnAboutInternalUsers_WhenPlacementIsAddedToPortalWorkplace() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(remove: false) with { WorkplaceType = "portal" });

		// Assert
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionCreated, because: "a second placement is added");
		result.Warnings.Should().NotContain(warning => warning.Contains("internal users"),
			because: "the section is still in My applications");
	}

	[Test]
	[Description("When the platform does not apply the requested Type on the insert, the call fails after its first write instead of shipping a workplace of the wrong type.")]
	public void Place_ShouldFailAfterFirstWrite_WhenPlatformIgnoresRequestedType() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.IgnoreTypeOnInsert = true;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { WorkplaceType = "portal" });

		// Assert
		result.Error.Should().Contain("did not apply the requested type",
			because: "a success reporting type general would ship a General binding for a portal request");
		result.Written.Should().NotBeEmpty(because: "the workplace row was inserted before the type was read back");
		Guid workplaceId = _env.FindWorkplaces(WorkplaceName, FakeEnvironment.WebClientTypeId).Single().Id;
		_env.BoundRow("SysWorkplace_Orders", workplaceId).Keys.Should().NotContain("LoaderId",
			because: "the binding was not completed for a workplace of the wrong type");
	}

	[Test]
	[Description("mode=new with workplace-type refuses a same-named workplace of the requested type that the package does not ship, even when the package ships another same-named one.")]
	public void Place_ShouldRefuseForeignWorkplaceOfRequestedType_WhenModeIsNew() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid own = _env.SeedWorkplace(WorkplaceName);
		_env.Bindings["SysWorkplace_Orders"] = ("SysWorkplace", new() {
			[own] = new() { ["Id"] = own.ToString() }
		});
		_env.SeedWorkplace(WorkplaceName, FakeEnvironment.PortalTypeId);

		// Act
		Action act = () => _sut.Place(Request() with { Mode = "new", WorkplaceType = "portal" });

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*already exists*",
			because: "the Portal workplace was not made by this package, so mode=new must not use it");
		_env.Upserts.Should().BeEmpty(because: "the mode is checked before the first write");
	}

	[Test]
	[Description("mode=none refuses workplace-type, because no type is set or checked when nothing is written.")]
	public void Place_ShouldThrow_WhenModeIsNoneAndWorkplaceTypeIsGiven() {
		// Act
		Action act = () => _sut.Place(Request(roles: [], workplace: null) with { Mode = "none", WorkplaceType = "bogus" });

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*omit workplace-type*",
			because: "the caller must not believe the type was checked");
	}

	[Test]
	[Description("mode=new refuses a name another workplace already uses, but converges on its own re-run.")]
	public void Place_ShouldRefuseTakenNameButConverge_WhenModeIsNew() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedWorkplace("Taken");

		// Act
		Action taken = () => _sut.Place(Request(workplace: "Taken") with { Mode = "new" });
		WorkplacePlacementResult first = _sut.Place(Request() with { Mode = "new" });
		WorkplacePlacementResult second = _sut.Place(Request() with { Mode = "new" });

		// Assert
		taken.Should().Throw<InvalidOperationException>().WithMessage("*already exists*",
			because: "a second same-named workplace would compete for every binding");
		first.Workplace.Created.Should().BeTrue(because: "the name was free");
		second.Workplace.Id.Should().Be(first.Workplace.Id,
			because: "a re-run finds its own workplace holding the section instead of refusing");
	}

	[Test]
	[Description("mode=new finishes an earlier call that created and bound the workplace but failed before placing the section.")]
	public void Place_ShouldConverge_WhenModeIsNewAndEarlierRunStoppedBeforePlacing() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid own = _env.SeedWorkplace(WorkplaceName);
		_env.Bindings["SysWorkplace_Orders"] = ("SysWorkplace", new() {
			[own] = new() { ["Id"] = own.ToString() }
		});

		// Act
		WorkplacePlacementResult result = _sut.Place(Request() with { Mode = "new" });

		// Assert
		result.Workplace.Id.Should().Be(own, because: "the package already ships this workplace, so it is its own");
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved, because: "the re-run finishes the move");
	}

	[Test]
	[Description("mode=none writes nothing and reports where the section is.")]
	public void Place_ShouldOnlyReport_WhenModeIsNone() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(roles: [], workplace: null) with { Mode = "none" });

		// Assert
		result.Workplace.Should().BeNull(because: "no workplace is targeted");
		result.SectionWorkplaces.Single().Name.Should().Be(WorkplacePlacementService.MyApplicationsWorkplaceName,
			because: "the section stays where create-app put it");
		_env.Upserts.Should().BeEmpty(because: "mode=none never writes");
		_packageResolver.DidNotReceiveWithAnyArgs().Resolve(default, default);
	}

	[Test]
	[Description("mode=none refuses roles, because a grant would be a write.")]
	public void Place_ShouldThrow_WhenModeIsNoneAndRolesAreGiven() {
		// Act
		Action act = () => _sut.Place(Request() with { Mode = "none" });

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*omit roles*",
			because: "the caller must not believe a role was granted");
	}

	[Test]
	[Description("Finds My applications through create-app's SysWorkplace_MyApps binding when the profile culture renames it, so the section is still moved, not duplicated.")]
	public void Place_ShouldMoveSection_WhenMyApplicationsNameIsLocalized() {
		// Arrange
		Guid myAppsRow = _env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.RenameMyApplications("Мої застосунки");

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Section.Action.Should().Be(WorkplacePlacementService.ActionMoved,
			because: "the shared workplace is identified by its binding, not by its localizable name");
		result.Section.PlacementId.Should().Be(myAppsRow, because: "the existing row changes parent");
	}

	[Test]
	[Description("Resets clio's navigation cache after a write, relays a failed reset as a warning, and returns the re-login and browser notes.")]
	public void Place_ShouldResetNavigationCacheAndReturnNextStep() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_resetter.TryReset(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>()).Returns("reset failed");

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Warnings.Should().Contain("reset failed", because: "a failed reset is reported, not hidden");
		result.NextStep.Should().Contain("log out").And.Contain("browser note",
			because: "the user needs both the re-login rule and the in-tab refresh call");
	}

	[TestCase("Orders app", "UsrX", "Ordersapp")]
	[TestCase("Замовлення", "UsrOrders", "UsrOrders")]
	[TestCase("Sales 2", "UsrX", "Sales2")]
	[Description("Builds a binding suffix from the ASCII letters and digits of the name, or of the fallback.")]
	public void BuildBindingSuffix_ShouldKeepAsciiLettersAndDigits(string name, string fallback, string expected) {
		// Act
		string suffix = WorkplacePlacementService.BuildBindingSuffix(name, fallback);

		// Assert
		suffix.Should().Be(expected, because: "a binding name is a folder name and must stay ASCII");
	}

	/// <summary>
	/// In-memory stand-in for the three workplace tables and the package bindings. Its binding service writes the
	/// live row the way the real one does (insert by new Id, update by existing Id) and records the bound rows.
	/// </summary>
	[Test]
	[Description("A move that leaves nothing of the package in My applications drops the package's bindings to that workplace and to its role grant; the workplace and the grant stay on the site.")]
	public void Place_ShouldDropMyApplicationsBindings_WhenThePackagePlacesNothingThereAfterTheMove() {
		// Arrange
		_env.ExpectBindingDrops = true;
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		Guid grantId = _env.SeedMyApplicationsBindings();

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "the move and the release both succeed");
		result.SourceBindings.Should().BeEquivalentTo([
			new { BindingName = WorkplacePlacementService.MyApplicationsBindingName, Schema = "SysWorkplace",
				Action = WorkplacePlacementService.SourceBindingDropped },
			new { BindingName = FakeEnvironment.MyApplicationsGrantBindingName, Schema = "SysAdminUnitInWorkplace",
				Action = WorkplacePlacementService.SourceBindingDropped }
		], because: "installing the package must no longer bring the shared My applications workplace and its grant");
		result.SourceBindings.Should().OnlyContain(binding => !string.IsNullOrWhiteSpace(binding.Reason),
			because: "every dropped or kept binding says why");
		_env.DeletedBindings.Should().BeEquivalentTo(
			[WorkplacePlacementService.MyApplicationsBindingName, FakeEnvironment.MyApplicationsGrantBindingName],
			because: "only the two bindings to My applications leave the package");
		_env.GetWorkplace(FakeEnvironment.MyApplicationsId).Should().NotBeNull(
			because: "the shared workplace itself is never deleted");
		_env.Grants.Should().Contain(grant => grant.Id == grantId && grant.WorkplaceId == FakeEnvironment.MyApplicationsId
			&& grant.TargetId == FakeEnvironment.SystemAdministratorsId, because: "the site's grant is never touched");
		_env.BoundRow("SysModuleInWorkplace_UsrOrders", result.Section.PlacementId).Should().NotBeNull(
			because: "the moved placement still ships with the package");
	}

	[Test]
	[Description("When another section of the package stays in My applications, the bindings to that workplace are kept and named with the reason.")]
	public void Place_ShouldKeepMyApplicationsBindings_WhenAnotherSectionOfThePackageStaysThere() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		Guid otherRow = _env.SeedOtherSectionInMyApplications();

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.SourceBindings.Should().HaveCount(2, because: "both bindings to My applications are reported");
		result.SourceBindings.Should().OnlyContain(binding => binding.Action == WorkplacePlacementService.SourceBindingKept,
			because: "the package still places a section in My applications, so it still needs the workplace");
		result.SourceBindings.Should().OnlyContain(binding => binding.Reason.Contains(otherRow.ToString()),
			because: "the reason names the placement that keeps them");
		_env.DeletedBindings.Should().BeEmpty(because: "nothing is dropped while the package still uses the workplace");
	}

	[Test]
	[Description("Without remove-from-my-applications the call keeps today's behaviour: no binding is looked at or dropped.")]
	public void Place_ShouldLeaveMyApplicationsBindings_WhenRemoveFromMyApplicationsIsFalse() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(remove: false));

		// Assert
		result.SourceBindings.Should().BeEmpty(because: "the section stays in My applications too");
		_env.DeletedBindings.Should().BeEmpty(because: "the flag is off");
	}

	[Test]
	[Description("A binding that ships rows other than My applications or its grants is kept and named: dropping it would drop those rows from the package too.")]
	public void Place_ShouldKeepABindingThatAlsoShipsOtherRows() {
		// Arrange
		_env.ExpectBindingDrops = true;
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		Guid otherWorkplace = _env.SeedWorkplace("Invoices");
		_env.Bindings[WorkplacePlacementService.MyApplicationsBindingName].Rows[otherWorkplace] =
			new() { ["Id"] = otherWorkplace.ToString() };

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		WorkplacePlacementSourceBinding workplaceBinding = result.SourceBindings
			.Single(binding => binding.Schema == "SysWorkplace");
		workplaceBinding.Action.Should().Be(WorkplacePlacementService.SourceBindingKept,
			because: "the binding also ships another workplace");
		workplaceBinding.Reason.Should().Contain(otherWorkplace.ToString(), because: "the reason names the other row");
		_env.DeletedBindings.Should().Equal([FakeEnvironment.MyApplicationsGrantBindingName],
			because: "the grant binding ships only the My applications grant, so it still goes");
	}

	[Test]
	[Description("A re-run after the release finds nothing left to drop and changes nothing.")]
	public void Place_ShouldDropNothing_WhenRunAgainAfterTheRelease() {
		// Arrange
		_env.ExpectBindingDrops = true;
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_sut.Place(Request());
		_env.DeletedBindings.Clear();

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.SourceBindings.Should().BeEmpty(because: "the package no longer ships any binding to My applications");
		_env.DeletedBindings.Should().BeEmpty(because: "a re-run changes nothing");
	}

	[Test]
	[Description("A failed binding drop is reported like any failed write: the drop is in 'written', and a re-run converges.")]
	public void Place_ShouldReportTheFailedDrop_WhenDeletingABindingFails() {
		// Arrange
		_env.ExpectBindingDrops = true;
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.FailDeleteBinding = true;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().Contain("Deleting SysWorkplace_MyApps failed", because: "the failing step is named");
		result.Written.Should().ContainSingle(write => write.Action == WorkplacePlacementService.WriteBindingDropped
			&& write.BindingName == WorkplacePlacementService.MyApplicationsBindingName,
			because: "the started drop is listed with what is already on the environment");
		_env.FailDeleteBinding = false;
		WorkplacePlacementResult rerun = _sut.Place(Request());
		rerun.Error.Should().BeNull(because: "the re-run converges");
		_env.DeletedBindings.Should().BeEquivalentTo(
			[WorkplacePlacementService.MyApplicationsBindingName, FakeEnvironment.MyApplicationsGrantBindingName],
			because: "the re-run finishes the release");
	}

	[Test]
	[Description("When one placement binding of the package cannot be read after others were, nothing is dropped: an unknown read never counts as 'nothing left in My applications' (APD-20804).")]
	public void Place_ShouldDropNothing_WhenAPlacementBindingCannotBeRead() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.SeedOtherSectionInMyApplications();
		_env.FailReadOfBinding = "SysModuleInWorkplace_UsrInvoices";
		_env.OddReadsFrom = 2;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "the move landed; only the release is held back");
		result.SourceBindings.Should().HaveCount(2).And.OnlyContain(binding =>
			binding.Action == WorkplacePlacementService.SourceBindingKept
			&& binding.Reason.Contains("SysModuleInWorkplace_UsrInvoices could not be read"),
			because: "both bindings are kept and the unreadable binding is named");
		_env.DeletedBindings.Should().BeEmpty(because: "an unknown read must keep both bindings");
		_env.Bindings.Should().ContainKeys([WorkplacePlacementService.MyApplicationsBindingName,
			FakeEnvironment.MyApplicationsGrantBindingName], because: "both bindings stay in the package");
	}

	// The moved placement's binding answered by the real reader: odd shapes fail the read; a confirmed empty read
	// parses but cannot show the moved row.
	[TestCase("""{"success":true,"items":{"Id":"5f0c2a43-9c55-4c0e-9d0e-3d3c9a1d6b11"}}""")]
	[TestCase("""{"success":true,"items":"{\"Id\":\"5f0c2a43-9c55-4c0e-9d0e-3d3c9a1d6b11\"}"}""")]
	[TestCase("""{"success":true,"items":7}""")]
	[TestCase("""{"success":true,"items":null}""")]
	[TestCase("""{"success":true,"items":["x"]}""")]
	[TestCase("""{"success":true,"items":"not json"}""")]
	[TestCase("""{"success":true,"items":[]}""")]
	[TestCase("""{"success":true}""")]
	[Description("When only the release's read of the moved placement's binding cannot be confirmed, the move lands and both bindings are kept, with zero drops (APD-20804).")]
	public void Place_ShouldKeepBothBindings_WhenOnlyTheReleaseReadCannotConfirmThePlacement(string siteAnswer) {
		// Arrange
		_env.ExpectBindingDrops = false;
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.SiteAnswers["SysModuleInWorkplace_UsrOrders"] = siteAnswer;
		_env.OddReadsFrom = 2;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "the move landed; only the release is held back");
		result.SourceBindings.Should().HaveCount(2).And.OnlyContain(
			binding => binding.Action == WorkplacePlacementService.SourceBindingKept,
			because: "nothing may be dropped on a read that is not confirmed");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[TestCase("""{"success":true,"items":{"Id":"5f0c2a43-9c55-4c0e-9d0e-3d3c9a1d6b11"}}""")]
	[TestCase("""{"success":true,"items":"{\"Id\":\"5f0c2a43-9c55-4c0e-9d0e-3d3c9a1d6b11\"}"}""")]
	[TestCase("""{"success":true,"items":7}""")]
	[TestCase("""{"success":true,"items":null}""")]
	[TestCase("""{"success":true,"items":["x"]}""")]
	[TestCase("""{"success":true,"items":"not json"}""")]
	[Description("When every read of the moved placement's binding gets an odd shape, the move's own read fails and names the read; nothing is dropped (APD-20804).")]
	public void Place_ShouldStopAndDropNothing_WhenEveryPlacementReadHasAnOddShape(string siteAnswer) {
		// Arrange
		_env.ExpectBindingDrops = false;
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.SiteAnswers["SysModuleInWorkplace_UsrOrders"] = siteAnswer;
		_env.OddReadsFrom = 1;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().Contain("GetBoundSchemaData", because: "the unreadable binding read is named");
		result.SourceBindings.Should().BeNullOrEmpty(because: "the call stopped before the release");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[TestCase("""{"success":true,"items":[]}""")]
	[TestCase("""{"success":true}""")]
	[Description("When every read of the moved placement's binding is a confirmed empty one, the move rebinds its row but the release cannot confirm it, so both bindings are kept (APD-20804).")]
	public void Place_ShouldKeepBothBindings_WhenEveryPlacementReadIsConfirmedEmpty(string siteAnswer) {
		// Arrange
		_env.ExpectBindingDrops = false;
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.SiteAnswers["SysModuleInWorkplace_UsrOrders"] = siteAnswer;
		_env.OddReadsFrom = 1;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "an empty read is a valid read; the move lands");
		result.SourceBindings.Should().HaveCount(2).And.OnlyContain(
			binding => binding.Action == WorkplacePlacementService.SourceBindingKept,
			because: "the read does not show the moved row, so nothing may be dropped");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[TestCase("""{"items":"   "}""")]
	[TestCase("""{"items":""}""")]
	[Description("Another placement binding of the package that the real reader cannot confirm keeps both bindings (APD-20804): read as empty, it would hide a section still placed in My applications while the moved row is confirmed.")]
	public void Place_ShouldDropNothing_WhenAnotherPlacementBindingIsBlankWithoutSuccess(string siteAnswer) {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.SeedOtherSectionInMyApplications();
		_env.SiteAnswers["SysModuleInWorkplace_UsrInvoices"] = siteAnswer;
		_env.OddReadsFrom = 2;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "the move landed; only the release is held back");
		result.SourceBindings.Should().HaveCount(2).And.OnlyContain(binding =>
			binding.Action == WorkplacePlacementService.SourceBindingKept
			&& binding.Reason.Contains("SysModuleInWorkplace_UsrInvoices could not be read"),
			because: "the unconfirmed binding is named and both are kept");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[TestCase("SysModuleInWorkplace")]
	[TestCase("SysWorkplace")]
	[TestCase("SysAdminUnitInWorkplace")]
	[Description("A binding list that may be incomplete (a nameless row, or the row limit reached) keeps both bindings and names why (APD-20804).")]
	public void Place_ShouldDropNothing_WhenABindingListIsIncomplete(string schema) {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.IncompleteLists[schema] = $"1 of the package's {schema} bindings came back without a name";

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.SourceBindings.Should().HaveCount(2).And.OnlyContain(binding =>
			binding.Action == WorkplacePlacementService.SourceBindingKept && binding.Reason.Contains("without a name"),
			because: "an incomplete list is an unknown read, and the reason says so");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[TestCase("SysModuleInWorkplace", 2)]
	[TestCase("SysWorkplace", 1)]
	[TestCase("SysAdminUnitInWorkplace", 1)]
	[Description("A binding list that cannot be read after the move landed keeps every binding found, names why, and does not fail the move (APD-20804).")]
	public void Place_ShouldKeepBindingsAndNotFail_WhenABindingListCannotBeRead(string schema, int found) {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.FailListOfSchemas.Add(schema);

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "the move landed; an unreadable list only holds the release back");
		result.Workplace.Should().NotBeNull(because: "the answer reports the workplace the section moved to");
		result.SourceBindings.Should().HaveCount(found).And.OnlyContain(binding =>
			binding.Action == WorkplacePlacementService.SourceBindingKept
			&& binding.Reason.Contains($"{schema} bindings could not be listed"),
			because: "every binding found is kept and the unreadable list is named");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[Test]
	[Description("A re-run that writes nothing still answers, without an error, when a binding list cannot be read: the failure never escapes the call (APD-20804).")]
	public void Place_ShouldAnswerWithoutError_WhenABindingListCannotBeReadOnANoWriteRerun() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.FailListOfSchemas.Add("SysModuleInWorkplace");
		_sut.Place(Request()).Error.Should().BeNull(because: "the first call moves the section");

		// Act
		WorkplacePlacementResult rerun = _sut.Place(Request());

		// Assert
		rerun.Error.Should().BeNull(because: "the re-run converges without an error");
		rerun.Workplace.Should().NotBeNull(because: "the answer reports the workplace");
		rerun.SourceBindings.Should().HaveCount(2).And.OnlyContain(
			binding => binding.Action == WorkplacePlacementService.SourceBindingKept,
			because: "both bindings stay while the list cannot be read");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[Test]
	[Description("When no binding to My applications can be found because the reads failed, the answer warns and names the unreadable reads; nothing is dropped (APD-20804).")]
	public void Place_ShouldWarn_WhenNoCandidateBindingIsFoundBecauseTheReadsFailed() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.FailReadOfBinding = WorkplacePlacementService.MyApplicationsBindingName;
		_env.OddReadsFrom = 2;
		_env.FailListOfSchemas.Add("SysAdminUnitInWorkplace");

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "the move landed");
		result.SourceBindings.Should().BeEmpty(because: "no binding to My applications could be read");
		result.Warnings.Should().Contain(warning => warning.Contains("could not be read")
			&& warning.Contains($"binding {WorkplacePlacementService.MyApplicationsBindingName} could not be read")
			&& warning.Contains("SysAdminUnitInWorkplace bindings could not be listed"),
			because: "the warning names every read that failed");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	[Test]
	[Description("A grant row whose workplace cannot be read makes the read unknown, so both bindings are kept (APD-20804).")]
	public void Place_ShouldDropNothing_WhenAGrantRowHasNoReadableWorkplace() {
		// Arrange
		_env.SeedMyApplicationsPlacement(bindInPackage: true);
		_env.SeedMyApplicationsBindings();
		_env.Bindings[FakeEnvironment.MyApplicationsGrantBindingName].Rows[Guid.NewGuid()] =
			new() { ["Id"] = Guid.NewGuid().ToString(), ["SysWorkplace"] = "" };

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.SourceBindings.Should().OnlyContain(binding => binding.Action == WorkplacePlacementService.SourceBindingKept,
			because: "a grant whose workplace is unknown may be one on My applications");
		_env.DeletedBindings.Should().BeEmpty(because: "zero DeleteBinding calls");
	}

	private Guid SeedRole(string name, params PackageBindingRecord[] boundIn) {
		Guid id = Guid.NewGuid();
		_env.AdminUnits.Add(new AdminUnitRecord(id, name));
		_env.RoleBindings[id] = [.. boundIn];
		return id;
	}

	private void MarkSalesManagersBindingUnparseable() =>
		_env.RoleBindings[FakeEnvironment.SalesManagersId] =
			[new PackageBindingRecord(FakeEnvironment.BasePackage, "SysAdminUnit_Roles", Unverified: true)];

	private void AssertNothingWritten() {
		_env.Workplaces.Should().ContainSingle(because: "only My applications exists, no workplace was created");
		_env.Grants.Should().BeEmpty(because: "no grant may be written before every role is known to be bindable");
		_env.CreatedBindings.Should().BeEmpty(because: "no binding may be created, not even an empty one");
		_env.Upserts.Should().BeEmpty(because: "the refusal comes before the first write");
	}

	[Test]
	[Description("Refuses before any write a role bound only in a package the target does not depend on, naming that package and the dependency fix.")]
	public void Place_ShouldRefuseBeforeAnyWrite_WhenRoleIsBoundOnlyOutsideTheDependencies() {
		// Arrange
		Guid roleId = SeedRole("Sales enterprise managers", new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org"));

		// Act
		Action act = () => _sut.Place(Request(["Sales enterprise managers"]));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage($"Nothing was written*'Sales enterprise managers' ({roleId})*'SalesEnterprise'*add-package-dependency*",
				because: "the caller needs the role, the package that binds it and the fix");
		AssertNothingWritten();
	}

	[Test]
	[Description("Refuses before any write a live-only role that no package binds, telling the caller to bind it first or grant it by hand.")]
	public void Place_ShouldRefuseBeforeAnyWrite_WhenRoleIsBoundInNoPackage() {
		// Arrange
		SeedRole("Field sales");

		// Act
		Action act = () => _sut.Place(Request(["Field sales"]));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("Nothing was written*'Field sales'*bound in no package*live-only by hand (workplaces-details)*",
				because: "a live-only role cannot ship as a grant until the role itself is bound");
		AssertNothingWritten();
	}

	[Test]
	[Description("Refuses a role bound only in a package that depends on the target package: the reach follows dependencies, not dependents.")]
	public void Place_ShouldRefuseRole_WhenOnlyAPackageThatDependsOnTheTargetBindsIt() {
		// Arrange
		_env.Dependencies.Add(("UsrConsumerApp", Package));
		Guid roleId = SeedRole("Consumer users", new PackageBindingRecord("UsrConsumerApp", "SysAdminUnit_Consumer"));

		// Act
		Action act = () => _sut.Place(Request(["Consumer users"]));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage($"Nothing was written*'Consumer users' ({roleId})*'UsrConsumerApp'*add-package-dependency*",
				because: "a dependent package installs after the target, so its role is not there for the grant");
		AssertNothingWritten();
	}

	[Test]
	[Description("Grants a role whose binding names its package in another case than the dependency rows do.")]
	public void Place_ShouldGrantRole_WhenTheBindingNamesItsPackageInAnotherCase() {
		// Arrange
		SeedRole("Base users", new PackageBindingRecord("CRTBASE", "SysAdminUnit_BaseUsers"));

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(["Base users"]));

		// Assert
		result.Error.Should().BeNull(because: "Creatio compares package names without case");
		result.Warnings.Should().BeEmpty(because: "bindability was verified");
	}

	[Test]
	[Description("Names an unbindable role once when the caller passes it by name and by id.")]
	public void Place_ShouldNameARoleOnce_WhenItIsPassedByNameAndById() {
		// Arrange
		Guid roleId = SeedRole("Sales enterprise managers", new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org"));

		// Act
		Action act = () => _sut.Place(Request(["Sales enterprise managers", roleId.ToString()]));

		// Assert
		string message = act.Should().Throw<InvalidOperationException>().Which.Message;
		message.Split($"({roleId})").Length.Should().Be(2, because: "one role gets one line in the refusal");
		AssertNothingWritten();
	}

	[Test]
	[Description("Reads neither dependencies nor role bindings when the call grants no role.")]
	public void Place_ShouldSkipTheRoleCheck_WhenNoRoleIsPassed() {
		// Act
		WorkplacePlacementResult result = _sut.Place(Request([], remove: false));

		// Assert
		result.Error.Should().BeNull(because: "a placement without roles needs no bindable role");
		_env.RoleBindingLookups.Should().Be(0, because: "there is no grant to check");
	}

	[Test]
	[Description("Names every unbindable role in one refusal and leaves out the bindable one.")]
	public void Place_ShouldListEveryUnbindableRole_WhenSeveralCannotBeBound() {
		// Arrange
		SeedRole("Field sales");
		SeedRole("Sales enterprise managers", new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org"));

		// Act
		Action act = () => _sut.Place(Request(["Field sales", "Sales managers", "Sales enterprise managers"]));

		// Assert
		InvalidOperationException error = act.Should().Throw<InvalidOperationException>().Which;
		error.Message.Should().Contain("'Field sales'").And.Contain("'Sales enterprise managers'",
			because: "one call reports every role to fix, not the first one only");
		error.Message.Should().NotContain("'Sales managers'", because: "a role bound in a dependency is fine");
		AssertNothingWritten();
	}

	[Test]
	[Description("Grants and binds a role bound in a package the target reaches only through another dependency.")]
	public void Place_ShouldGrantRole_WhenRoleIsBoundInATransitiveDependency() {
		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Error.Should().BeNull(because: "CrtBase is reached through CrtOrder");
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted, because: "the role is bindable");
		_env.BoundRow("SysAdminUnitInWorkplace_Orders", result.Roles.Single().GrantId).Should().NotBeNull(
			because: "the grant ships with the package");
		_env.RoleBindingLookups.Should().Be(1, because: "one lookup answers which packages bind every role");
		result.Warnings.Should().BeEmpty(because: "bindability was verified");
	}

	[Test]
	[Description("Grants a role the target package binds itself, with no dependency involved.")]
	public void Place_ShouldGrantRole_WhenTheTargetPackageBindsTheRole() {
		// Arrange
		_env.Dependencies.Clear();
		SeedRole("App users", new PackageBindingRecord(Package, "SysAdminUnit_AppUsers"));

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(["App users"]));

		// Assert
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted,
			because: "a role bound in the target package itself is bindable");
	}

	[Test]
	[Description("Does not check a role whose grant another package already ships, since the call does not bind it.")]
	public void Place_ShouldNotCheckRole_WhenAnotherPackageShipsItsGrant() {
		// Arrange
		Guid workplace = _env.SeedWorkplace(WorkplaceName);
		Guid roleId = SeedRole("Field sales");
		Guid grantId = Guid.NewGuid();
		_env.Grants.Add(new WorkplaceJunctionRecord(grantId, workplace, roleId));
		_env.OtherPackageBindings["SysAdminUnitInWorkplace_Orders"] = ("SysAdminUnitInWorkplace", new() {
			[grantId] = new() { ["Id"] = grantId.ToString() }
		});

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(["Field sales"], remove: false));

		// Assert
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionAlreadyGranted,
			because: "the grant exists and stays with the package that ships it");
		result.Roles.Single().BindingName.Should().BeNull(because: "it is not bound into the target package");
		_env.RoleBindingLookups.Should().Be(0, because: "a grant that is not bound needs no bindable role");
	}

	[Test]
	[Description("Does not check a role whose grant the target package already binds, so a re-run never refuses it.")]
	public void Place_ShouldNotCheckRole_WhenTheTargetPackageAlreadyBindsItsGrant() {
		// Arrange
		_sut.Place(Request());
		_env.RoleBindings.Clear();
		int lookupsBefore = _env.RoleBindingLookups;

		// Act
		WorkplacePlacementResult second = _sut.Place(Request());

		// Assert
		second.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionAlreadyGranted,
			because: "the grant from the first run is already bound");
		_env.RoleBindingLookups.Should().Be(lookupsBefore, because: "an already bound grant is not checked again");
	}

	[Test]
	[Description("Goes on with a warning when the package dependencies cannot be read.")]
	public void Place_ShouldGrantWithWarning_WhenTheDependenciesCannotBeRead() {
		// Arrange
		_env.FailDependencyRead = true;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted,
			because: "a failed read must not block a placement");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("could not be verified")
				&& warning.Contains("'Sales managers'") && warning.Contains("Reading SysPackageDependency failed."),
			because: "the caller learns that bindability was not checked and why");
	}

	[Test]
	[Description("Goes on with a warning when the only binding of the role in the reach cannot be parsed or read.")]
	public void Place_ShouldGrantWithWarning_WhenTheRoleBindingCannotBeRead() {
		// Arrange
		MarkSalesManagersBindingUnparseable();
		_env.FailReadOfBinding = "SysAdminUnit_Roles";

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted,
			because: "an unknown answer is no reason to refuse");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("could not be verified")
				&& warning.Contains("SysAdminUnit_Roles"),
			because: "the caller learns which binding could not be read");
	}

	[Test]
	[Description("Reads an unparseable role binding on its own and grants the role when the binding holds it.")]
	public void Place_ShouldGrantRole_WhenAnUnparseableBindingHoldsTheRole() {
		// Arrange
		MarkSalesManagersBindingUnparseable();
		_env.RoleBindingRows["SysAdminUnit_Roles"] = [FakeEnvironment.SalesManagersId];

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted, because: "the read confirms the role");
		result.Warnings.Should().BeEmpty(because: "the per-binding read settled it");
		_env.ReadBindingPackages.Should().Contain(FakeEnvironment.BasePackage, because: "the binding was read on its own");
	}

	[Test]
	[Description("Refuses a role whose only binding in the reach is unparseable and, read on its own, does not hold it.")]
	public void Place_ShouldRefuseRole_WhenAnUnparseableBindingDoesNotHoldIt() {
		// Arrange
		MarkSalesManagersBindingUnparseable();
		_env.RoleBindingRows["SysAdminUnit_Roles"] = [Guid.NewGuid()];

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*'Sales managers'*bound in no package*",
			because: "the read proves the reach does not bind the role");
		AssertNothingWritten();
	}

	[Test]
	[Description("Goes on with one warning naming every role when the role bindings cannot be read completely.")]
	public void Place_ShouldGrantWithWarning_WhenTheRoleBindingsCannotBeRead() {
		// Arrange
		SeedRole("Field sales", new PackageBindingRecord(FakeEnvironment.BasePackage, "SysAdminUnit_Roles"));
		_env.FailRoleBindingRead = true;

		// Act
		WorkplacePlacementResult result = _sut.Place(Request(["Sales managers", "Field sales"]));

		// Assert
		result.Roles.Should().OnlyContain(role => role.Action == WorkplacePlacementService.ActionGranted,
			because: "an incomplete read is no reason to refuse");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("could not be verified")
				&& warning.Contains("'Sales managers'") && warning.Contains("'Field sales'") && warning.Contains("its limit"),
			because: "every role the read could not settle is named, with the reason");
	}

	[Test]
	[Description("Names a role it could not verify in the same refusal as a role it refuses, so neither is lost.")]
	public void Place_ShouldNameUnverifiedRoles_WhenAnotherRoleIsRefused() {
		// Arrange
		SeedRole("Field sales");
		MarkSalesManagersBindingUnparseable();
		_env.FailReadOfBinding = "SysAdminUnit_Roles";

		// Act
		Action act = () => _sut.Place(Request(["Field sales", "Sales managers"]));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("*'Field sales'*bound in no package*Not verified*'Sales managers'*SysAdminUnit_Roles*",
				because: "the caller fixing the refused role must also learn the role that was not checked");
		AssertNothingWritten();
	}

	[Test]
	[Description("Leaves a role in no package to the package-carries-role check, so the caller gets one refusal with its advice, not a second text for the same role.")]
	public void Place_ShouldGiveOneRefusal_WhenTheRoleCheckFindsARoleInNoPackage() {
		// Arrange
		Guid roleId = SeedRole("Field sales");
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([
			new UnboundRole(roleId, "Field sales", 6, SysAdminUnitIds.AllEmployees, 0, true)
		]));

		// Act
		Action act = () => _sut.Place(Request(["Field sales"]));

		// Assert
		InvalidOperationException error = act.Should().Throw<InvalidOperationException>().Which;
		error.Message.Should().Contain("create-data-binding-db", because: "the role check names the step that binds the role");
		error.Message.Should().NotContain("a live-only role", because: "the dependency check is not reached for that role");
		AssertNothingWritten();
	}

	[Test]
	[Description("Still refuses a role in no package before any write when the package-carries-role check could not be read.")]
	public void Place_ShouldRefuseARoleInNoPackage_WhenTheRoleCheckCouldNotBeRead() {
		// Arrange
		SeedRole("Field sales");
		_unboundRoles.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([], "The request timed out."));

		// Act
		Action act = () => _sut.Place(Request(["Field sales"]));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("*'Field sales'*bound in no package (a live-only role)*",
				because: "the bindings read by the dependency check still prove the role is in no package");
		AssertNothingWritten();
	}

	[Test]
	[Description("Reads an unparseable binding outside the reach on its own and names its package when it holds the role.")]
	public void Place_ShouldNameTheOutsidePackage_WhenItsUnparseableBindingHoldsTheRole() {
		// Arrange
		Guid roleId = SeedRole("Sales enterprise managers",
			new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org", Unverified: true));
		_env.RoleBindingRows["SysAdminUnit_Org"] = [roleId];

		// Act
		Action act = () => _sut.Place(Request(["Sales enterprise managers"]));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("*bound in package(s) 'SalesEnterprise'*add-package-dependency*",
				because: "the binding read on its own proves the dependency is the fix");
		AssertNothingWritten();
	}

	[Test]
	[Description("Keeps the live-only fix when an unparseable binding outside the reach, read on its own, does not hold the role.")]
	public void Place_ShouldKeepTheLiveOnlyFix_WhenAnOutsideUnparseableBindingDoesNotHoldTheRole() {
		// Arrange
		SeedRole("Field sales", new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org", Unverified: true));
		_env.RoleBindingRows["SysAdminUnit_Org"] = [Guid.NewGuid()];

		// Act
		Action act = () => _sut.Place(Request(["Field sales"]));

		// Assert
		InvalidOperationException error = act.Should().Throw<InvalidOperationException>().Which;
		error.Message.Should().Contain("bound in no package (a live-only role)",
			because: "a binding that does not hold the role owns nothing");
		error.Message.Should().NotContain("SalesEnterprise", because: "naming it would send the caller after a useless dependency");
		AssertNothingWritten();
	}

	[Test]
	[Description("Offers both fixes when a binding outside the reach that may hold the role cannot be read.")]
	public void Place_ShouldOfferBothFixes_WhenAnOutsideBindingCannotBeRead() {
		// Arrange
		SeedRole("Field sales", new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org", Unverified: true));
		_env.FailReadOfBinding = "SysAdminUnit_Org";

		// Act
		Action act = () => _sut.Place(Request(["Field sales"]));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("*'SalesEnterprise' may bind it*add-package-dependency*otherwise bind the role*live-only by hand*",
				because: "the caller cannot tell which case holds, so both fixes are named");
		AssertNothingWritten();
	}

	[Test]
	[Description("Names an unreadable outside binding beside the package that binds the role, so the refusal never claims that package is the only one.")]
	public void Place_ShouldNameTheUnreadableOutsideBinding_WhenAnotherOutsidePackageBindsTheRole() {
		// Arrange
		SeedRole("Sales enterprise managers",
			new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org"),
			new PackageBindingRecord("Marketing", "SysAdminUnit_Mkt", Unverified: true));
		_env.FailReadOfBinding = "SysAdminUnit_Mkt";

		// Act
		Action act = () => _sut.Place(Request(["Sales enterprise managers"]));

		// Assert
		InvalidOperationException error = act.Should().Throw<InvalidOperationException>().Which;
		error.Message.Should().Match("*bound in package(s) 'SalesEnterprise'*add-package-dependency*'Marketing' may bind it too*",
			because: "the caller must see every package that may hold the role, not only the readable one");
		error.Message.Should().NotContain("bound only in", because: "another package may bind the role too");
		AssertNothingWritten();
	}

	[Test]
	[Description("Grants with a warning, not a refusal, when a binding in the reach cannot be read even though a package outside binds the role.")]
	public void Place_ShouldGrantWithWarning_WhenAReachBindingIsUnreadableAndAnOutsidePackageBindsTheRole() {
		// Arrange
		_env.RoleBindings[FakeEnvironment.SalesManagersId] = [
			new PackageBindingRecord(FakeEnvironment.BasePackage, "SysAdminUnit_Roles", Unverified: true),
			new PackageBindingRecord("SalesEnterprise", "SysAdminUnit_Org")
		];
		_env.FailReadOfBinding = "SysAdminUnit_Roles";

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted,
			because: "the unreadable binding of the reach may hold the role, so the call cannot refuse it");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("could not be verified")
				&& warning.Contains("'Sales managers'"),
			because: "the role was neither confirmed nor refused");
	}

	[Test]
	[Description("Fails before any write on a reused workplace when its existing role grants cannot be read.")]
	public void Place_ShouldFailBeforeAnyWrite_WhenTheGrantsOfAReusedWorkplaceCannotBeRead() {
		// Arrange
		_sut.Place(Request([]));
		int grants = _env.Grants.Count;
		int upserts = _env.Upserts.Count;
		_env.FailRoleGrantsRead = true;

		// Act
		Action act = () => _sut.Place(Request());

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*SysAdminUnitInWorkplace*",
			because: "the grants are read again by the write itself, so going on would fail after the first writes");
		_env.Grants.Should().HaveCount(grants, because: "nothing may be written when the existing grants are unknown");
		_env.Upserts.Should().HaveCount(upserts, because: "the failure comes before the first write");
	}

	[Test]
	[Description("Checks a role whose grant exists live but is bound nowhere, since the call would bind it, and checks only that role in a mix.")]
	public void Place_ShouldCheckOnlyTheRoleWhoseUnboundGrantItWouldBind() {
		// Arrange
		_sut.Place(Request());
		Guid workplace = _env.Workplaces.Single(w => w.Name == WorkplaceName).Id;
		Guid roleId = SeedRole("Field sales");
		_env.Grants.Add(new WorkplaceJunctionRecord(Guid.NewGuid(), workplace, roleId));
		_env.RoleBindings.Remove(FakeEnvironment.SalesManagersId);

		// Act
		Action act = () => _sut.Place(Request(["Sales managers", "Field sales"]));

		// Assert
		InvalidOperationException error = act.Should().Throw<InvalidOperationException>().Which;
		error.Message.Should().Contain("'Field sales'", because: "a live grant nobody binds would be bound by this call");
		error.Message.Should().NotContain("'Sales managers'",
			because: "its grant is already bound in the target package, so it is not checked again");
	}

	[Test]
	[Description("Settles a role on a later binding in the reach when an earlier one cannot be read, with no warning.")]
	public void Place_ShouldGrantWithoutWarning_WhenALaterBindingHoldsTheRole() {
		// Arrange
		_env.RoleBindings[FakeEnvironment.SalesManagersId] = [
			new PackageBindingRecord(FakeEnvironment.BasePackage, "SysAdminUnit_Broken", Unverified: true),
			new PackageBindingRecord(FakeEnvironment.BasePackage, "SysAdminUnit_Roles")
		];
		_env.FailReadOfBinding = "SysAdminUnit_Broken";

		// Act
		WorkplacePlacementResult result = _sut.Place(Request());

		// Assert
		result.Roles.Single().Action.Should().Be(WorkplacePlacementService.ActionGranted, because: "the second binding binds the role");
		result.Warnings.Should().BeEmpty(because: "one confirmed binding settles the role");
	}

	private sealed class FakeEnvironment : IWorkplaceRepository, IDataBindingDbService {

		internal const string OtherPackage = "UsrOtherApp";
		internal static readonly Guid PackageUId = Guid.NewGuid();
		internal static readonly Guid WebClientTypeId = Guid.NewGuid();
		internal static readonly Guid SectionId = Guid.NewGuid();
		internal static readonly Guid MyApplicationsId = Guid.NewGuid();
		internal static readonly Guid SalesManagersId = Guid.NewGuid();
		internal static readonly Guid DefaultTypeId = Guid.NewGuid();
		internal static readonly Guid DefaultLoaderId = Guid.NewGuid();
		internal static readonly Guid PortalTypeId = Guid.NewGuid();

		internal List<WorkplaceRecord> Workplaces { get; } = [];
		internal List<WorkplaceJunctionRecord> Placements { get; } = [];
		internal List<WorkplaceJunctionRecord> Grants { get; } = [];
		internal List<AdminUnitRecord> AdminUnits { get; } = [new(SalesManagersId, "Sales managers")];

		internal const string BasePackage = "CrtBase";

		/// <summary>
		/// Role id -> the packages that bind its <c>SysAdminUnit</c> row; the default roles are bound in the base
		/// package, which the target package reaches only through <see cref="Dependencies"/>' middle package.
		/// </summary>
		internal Dictionary<Guid, List<PackageBindingRecord>> RoleBindings { get; } = new() {
			[SalesManagersId] = [new PackageBindingRecord(BasePackage, "SysAdminUnit_Roles")],
			[SystemAdministratorsId] = [new PackageBindingRecord(BasePackage, "SysAdminUnit_Roles")]
		};

		internal List<(string packageName, string dependsOnPackageName)> Dependencies { get; } = [
			(Package, "CrtOrder"),
			("CrtOrder", BasePackage)
		];

		internal bool FailDependencyRead { get; set; }
		internal bool FailRoleBindingRead { get; set; }

		internal bool FailRoleGrantsRead { get; set; }
		internal int RoleBindingLookups { get; private set; }

		/// <summary>Binding name -> the rows the per-binding read returns for an unparseable role binding.</summary>
		internal Dictionary<string, List<Guid>> RoleBindingRows { get; } = new(StringComparer.OrdinalIgnoreCase);
		internal Dictionary<string, (string Schema, Dictionary<Guid, Dictionary<string, string>> Rows)> Bindings { get; }
			= new(StringComparer.OrdinalIgnoreCase);
		internal Dictionary<string, (string Schema, Dictionary<Guid, Dictionary<string, string>> Rows)> OtherPackageBindings { get; }
			= new(StringComparer.OrdinalIgnoreCase);
		internal string FailUpsertOfSchema { get; set; }
		internal bool FailCreateBinding { get; set; }
		internal bool FailDeleteBinding { get; set; }
		internal List<string> DeletedBindings { get; } = [];
		internal bool ExpectBindingDrops { get; set; }
		internal string FailReadOfBinding { get; set; }

		/// <summary>
		/// The read of a binding from which <see cref="FailReadOfBinding"/> and <see cref="SiteAnswers"/> apply: 1 for
		/// every read, 2 to let the move's own read pass and hit only the release's read after it.
		/// </summary>
		internal int OddReadsFrom { get; set; } = 1;
		private readonly Dictionary<string, int> _readCounts = new(StringComparer.OrdinalIgnoreCase);
		internal Dictionary<string, string> IncompleteLists { get; } = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The schemas whose binding list (<see cref="ListBindingNames"/>) throws, as a site error would.</summary>
		internal HashSet<string> FailListOfSchemas { get; } = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// Binding name -> the raw GetBoundSchemaData answer the site gives for it, parsed by the real
		/// <see cref="PackageDataBindingWriter"/> instead of the fake's own rows.
		/// </summary>
		internal Dictionary<string, string> SiteAnswers { get; } = new(StringComparer.OrdinalIgnoreCase);
		internal static readonly Guid SystemAdministratorsId = Guid.NewGuid();
		internal List<string> ReadBindingPackages { get; } = [];
		internal Dictionary<string, int> FindWorkplacesCalls { get; } = [];
		internal int SectionPlacementReads { get; private set; }
		internal int ShippingRowLookups { get; private set; }
		internal HashSet<string> UnparseableBindings { get; } = new(StringComparer.OrdinalIgnoreCase);
		internal List<string> CreatedBindings { get; } = [];
		internal List<string> Upserts { get; } = [];
		internal bool FillDefaultsOnInsert { get; set; } = true;
		internal bool IgnoreTypeOnInsert { get; set; }
		internal List<Dictionary<string, string>> WorkplaceInserts { get; } = [];

		// Ids are not the seeded ones on purpose: a type is found by its culture-independent code.
		internal List<WorkplaceTypeRecord> WorkplaceTypes { get; } = [
			new(DefaultTypeId, "Allgemein", 0),
			new(PortalTypeId, "Portal", 1)
		];

		internal FakeEnvironment() {
			Workplaces.Add(new WorkplaceRecord(MyApplicationsId, WorkplacePlacementService.MyApplicationsWorkplaceName, 1,
				WebClientTypeId, DefaultTypeId, DefaultLoaderId));
		}

		internal Guid SeedMyApplicationsPlacement(bool bindInPackage) {
			Guid rowId = Guid.NewGuid();
			Placements.Add(new WorkplaceJunctionRecord(rowId, MyApplicationsId, SectionId));
			if (bindInPackage) {
				Bindings["SysModuleInWorkplace_UsrOrders"] = ("SysModuleInWorkplace", new() {
					[rowId] = new() { ["Id"] = rowId.ToString(), ["SysWorkplace"] = MyApplicationsId.ToString() }
				});
			}
			return rowId;
		}

		/// <summary>
		/// Seeds what the server's app creation ships for <c>My applications</c> in the target package: the workplace
		/// binding and the System administrators grant on it, the grant's workplace read back as the display read
		/// renders a lookup.
		/// </summary>
		internal Guid SeedMyApplicationsBindings() {
			Guid grantId = Guid.NewGuid();
			Grants.Add(new WorkplaceJunctionRecord(grantId, MyApplicationsId, SystemAdministratorsId));
			Bindings[WorkplacePlacementService.MyApplicationsBindingName] = ("SysWorkplace", new() {
				[MyApplicationsId] = new() { ["Id"] = MyApplicationsId.ToString(), ["Name"] = "My applications" }
			});
			Bindings[MyApplicationsGrantBindingName] = ("SysAdminUnitInWorkplace", new() {
				[grantId] = new() {
					["Id"] = grantId.ToString(),
					["SysWorkplace"] = $"My applications ({MyApplicationsId})",
					["SysAdminUnit"] = $"System administrators ({SystemAdministratorsId})"
				}
			});
			return grantId;
		}

		internal const string MyApplicationsGrantBindingName = "SysAdminUnitInWorkplace_MyApps";

		/// <summary>Seeds another section of the package placed in <c>My applications</c> and bound there.</summary>
		internal Guid SeedOtherSectionInMyApplications() {
			Guid rowId = Guid.NewGuid();
			Placements.Add(new WorkplaceJunctionRecord(rowId, MyApplicationsId, Guid.NewGuid()));
			Bindings["SysModuleInWorkplace_UsrInvoices"] = ("SysModuleInWorkplace", new() {
				[rowId] = new() { ["Id"] = rowId.ToString(), ["SysWorkplace"] = $"My applications ({MyApplicationsId})" }
			});
			return rowId;
		}

		internal void RenameMyApplications(string name, bool withBinding = true) {
			WorkplaceRecord myApps = GetWorkplace(MyApplicationsId);
			Workplaces[Workplaces.IndexOf(myApps)] = myApps with { Name = name };
			if (!withBinding) {
				return;
			}
			// Shipped by another app's package, the way every create-app package ships it.
			OtherPackageBindings[WorkplacePlacementService.MyApplicationsBindingName] = ("SysWorkplace", new() {
				[MyApplicationsId] = new() { ["Id"] = MyApplicationsId.ToString() }
			});
		}

		internal Guid SeedWorkplace(string name, Guid? typeId = null) {
			Guid id = Guid.NewGuid();
			Workplaces.Add(new WorkplaceRecord(id, name, 5, WebClientTypeId, typeId ?? DefaultTypeId, DefaultLoaderId));
			return id;
		}

		internal IReadOnlyDictionary<string, string> BoundRow(string bindingName, Guid id) =>
			Bindings.TryGetValue(bindingName, out var binding) && binding.Rows.TryGetValue(id, out var row) ? row : null;

		public Guid? FindClientTypeId(string name) => name == "Web" ? WebClientTypeId : null;

		public IReadOnlyList<WorkplaceTypeRecord> FindWorkplaceTypes() => WorkplaceTypes;

		public IReadOnlyList<SectionModuleRecord> FindSectionsByCode(string code) =>
			code == SectionCode ? [new SectionModuleRecord(SectionId, SectionCode)] : [];

		public IReadOnlyList<WorkplaceRecord> FindWorkplaces(string name, Guid clientTypeId) {
			FindWorkplacesCalls[name] = FindWorkplacesCalls.GetValueOrDefault(name) + 1;
			return Workplaces.Where(w => w.Name == name && w.ClientTypeId == clientTypeId).ToList();
		}

		public WorkplaceRecord GetWorkplace(Guid id) => Workplaces.FirstOrDefault(w => w.Id == id);

		public IReadOnlyList<WorkplaceJunctionRecord> FindSectionPlacements(Guid sectionId) {
			SectionPlacementReads++;
			return Placements.Where(p => p.TargetId == sectionId)
				.Select(p => p with { WorkplaceName = GetWorkplace(p.WorkplaceId)?.Name }).ToList();
		}

		public IReadOnlyList<WorkplaceJunctionRecord> FindRoleGrants(Guid workplaceId) =>
			FailRoleGrantsRead
				? throw new InvalidOperationException("Reading SysAdminUnitInWorkplace failed.")
				: Grants.Where(g => g.WorkplaceId == workplaceId).ToList();

		public IReadOnlyList<AdminUnitRecord> FindAdminUnitsByName(string name) =>
			AdminUnits.Where(a => a.Name == name).ToList();

		public AdminUnitRecord GetAdminUnit(Guid id) => AdminUnits.FirstOrDefault(a => a.Id == id);

		public IReadOnlyList<string> FindPackagesShippingBinding(string bindingName) =>
			OtherPackageBindings.ContainsKey(bindingName) ? [OtherPackage] : [];

		public IReadOnlyList<(string packageName, string dependsOnPackageName)> FindPackageDependencies() =>
			FailDependencyRead
				? throw new InvalidOperationException("Reading SysPackageDependency failed.")
				: Dependencies;

		public IReadOnlyDictionary<Guid, IReadOnlyList<PackageBindingRecord>> FindBindingsShippingRows(
			string entitySchemaName, IReadOnlyCollection<Guid> rowIds) {
			entitySchemaName.Should().Be(WorkplacePlacementService.AdminUnitSchema,
				because: "only the role check reads several rows at once");
			RoleBindingLookups++;
			if (FailRoleBindingRead) {
				throw new InvalidOperationException("The read of the SysAdminUnit bindings returned 10000 rows, its limit.");
			}
			return rowIds.Where(RoleBindings.ContainsKey)
				.ToDictionary(id => id, id => (IReadOnlyList<PackageBindingRecord>)RoleBindings[id]);
		}

		public IReadOnlyList<PackageBindingRecord> FindBindingsShippingRow(string entitySchemaName, Guid rowId) {
			ShippingRowLookups++;
			return Bindings.Where(b => b.Value.Schema == entitySchemaName && b.Value.Rows.ContainsKey(rowId))
				.Select(b => new PackageBindingRecord(Package, b.Key))
				.Concat(OtherPackageBindings.Where(b => b.Value.Schema == entitySchemaName
						&& (UnparseableBindings.Contains(b.Key) || b.Value.Rows.ContainsKey(rowId)))
					.Select(b => new PackageBindingRecord(OtherPackage, b.Key, UnparseableBindings.Contains(b.Key))))
				.ToList();
		}

		public IReadOnlyList<string> FindBindingNames(Guid packageUId, string entitySchemaName) =>
			Bindings.Where(b => b.Value.Schema == entitySchemaName).Select(b => b.Key).ToList();

		public BindingNameList ListBindingNames(Guid packageUId, string entitySchemaName) =>
			FailListOfSchemas.Contains(entitySchemaName)
				? throw new InvalidOperationException(
					$"The read of the package's {entitySchemaName} bindings answered success without 'rows'.")
				: new(FindBindingNames(packageUId, entitySchemaName), IncompleteLists.GetValueOrDefault(entitySchemaName));

		public DataBindingResolution ResolveBinding(CreateDataBindingDbOptions options) =>
			throw new NotSupportedException();

		public DataBindingResult CreateBinding(CreateDataBindingDbOptions options) {
			options.Environment.Should().Be(Environment, because: "every binding call targets the caller's environment");
			options.RowsJson.Should().BeNull(because: "rows go in through the Id-matched upsert, never the Name-matched create");
			if (FailCreateBinding) {
				throw new InvalidOperationException($"Creating {options.BindingName} failed.");
			}
			Bindings[options.BindingName] = (options.SchemaName, new());
			CreatedBindings.Add(options.BindingName);
			return new DataBindingResult(options.BindingName, [], [], []);
		}

		public void UpsertRow(UpsertDataBindingRowDbOptions options) {
			var binding = Bindings[options.BindingName];
			if (binding.Schema == FailUpsertOfSchema) {
				throw new InvalidOperationException($"Upsert into {options.BindingName} failed.");
			}
			Upserts.Add(options.BindingName);
			Dictionary<string, string> values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(options.ValuesJson)
				.ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
			Guid id = Guid.Parse(values["Id"]);
			switch (binding.Schema) {
				case "SysWorkplace":
					WriteWorkplace(id, values);
					break;
				case "SysModuleInWorkplace":
					Write(Placements, id, Guid.Parse(values["SysWorkplace"]), Guid.Parse(values["SysModule"]));
					break;
				case "SysAdminUnitInWorkplace":
					Write(Grants, id, Guid.Parse(values["SysWorkplace"]), Guid.Parse(values["SysAdminUnit"]));
					break;
			}
			// Like the real binding, the projection keeps every column it ever carried.
			Dictionary<string, string> merged = binding.Rows.TryGetValue(id, out var bound) ? new(bound) : [];
			foreach (KeyValuePair<string, string> value in values) {
				merged[value.Key] = value.Value;
			}
			binding.Rows[id] = merged;
		}

		private void WriteWorkplace(Guid id, Dictionary<string, string> values) {
			WorkplaceRecord existing = GetWorkplace(id);
			if (existing is null) {
				WorkplaceInserts.Add(values);
				Guid typeId = values.TryGetValue("Type", out string type) && !IgnoreTypeOnInsert ? Guid.Parse(type)
					: FillDefaultsOnInsert ? DefaultTypeId : Guid.Empty;
				Workplaces.Add(new WorkplaceRecord(id, values["Name"], 9, Guid.Parse(values["SysApplicationClientType"]),
					typeId, FillDefaultsOnInsert ? DefaultLoaderId : Guid.Empty));
				return;
			}
			Workplaces[Workplaces.IndexOf(existing)] = existing with {
				Position = values.TryGetValue("Position", out string position) ? int.Parse(position) : existing.Position
			};
		}

		private static void Write(List<WorkplaceJunctionRecord> table, Guid id, Guid workplaceId, Guid targetId) {
			table.RemoveAll(row => row.Id == id);
			table.Add(new WorkplaceJunctionRecord(id, workplaceId, targetId));
		}

		public void RemoveRow(RemoveDataBindingRowDbOptions options) =>
			throw new AssertionException("The placement tool must never delete a row.");

		public int? DeleteBinding(DeleteDataBindingDbOptions options) {
			options.Environment.Should().Be(Environment, because: "every binding call targets the caller's environment");
			options.PackageName.Should().Be(Package, because: "only the target package's own bindings may be dropped");
			if (FailDeleteBinding) {
				throw new InvalidOperationException($"Deleting {options.BindingName} failed.");
			}
			// Like the real call: the binding goes, the rows it bound stay in their tables.
			int rows = Bindings[options.BindingName].Rows.Count;
			Bindings.Remove(options.BindingName);
			DeletedBindings.Add(options.BindingName);
			return rows;
		}

		private static BoundBindingProjection ReadThroughTheRealReader(string bindingName, string answer) {
			IApplicationClient client = Substitute.For<IApplicationClient>();
			client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
				.Returns(answer);
			IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
			urls.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns("http://host/GetBoundSchemaData");
			PackageDataBindingWriter reader = new(client, urls, Substitute.For<IPackageTargetResolver>(),
				Substitute.For<IDataBindingSchemaClient>(), Substitute.For<IFileDesignModeStateReader>(),
				Substitute.For<ILogger>());
			List<IReadOnlyDictionary<string, string>> rows = reader.FetchBoundRows(Guid.NewGuid())
				.Select(row => (IReadOnlyDictionary<string, string>)row.ToDictionary(pair => pair.Key,
					pair => pair.Value?.ToString() ?? string.Empty))
				.ToList();
			return new BoundBindingProjection(bindingName, "SysModuleInWorkplace", Guid.NewGuid(), rows);
		}

		public BoundBindingProjection ReadBinding(ReadDataBindingDbOptions options) {
			ReadBindingPackages.Add(options.PackageName);
			if (RoleBindingRows.TryGetValue(options.BindingName, out List<Guid> roleRows)) {
				return new BoundBindingProjection(options.BindingName, WorkplacePlacementService.AdminUnitSchema,
					Guid.NewGuid(), roleRows.Select(id => (IReadOnlyDictionary<string, string>)
						new Dictionary<string, string> { ["Id"] = id.ToString() }).ToList());
			}
			int read = _readCounts[options.BindingName] = _readCounts.GetValueOrDefault(options.BindingName) + 1;
			bool odd = read >= OddReadsFrom;
			if (odd && SiteAnswers.TryGetValue(options.BindingName, out string answer)) {
				return ReadThroughTheRealReader(options.BindingName, answer);
			}
			if (odd && string.Equals(options.BindingName, FailReadOfBinding, StringComparison.OrdinalIgnoreCase)) {
				throw new InvalidOperationException(
					$"Reading the rows of data binding {options.BindingName} (GetBoundSchemaData) failed: 'items' is an object.");
			}
			var binding = options.PackageName == OtherPackage && OtherPackageBindings.ContainsKey(options.BindingName)
				? OtherPackageBindings[options.BindingName]
				: Bindings[options.BindingName];
			return new BoundBindingProjection(options.BindingName, binding.Schema, Guid.NewGuid(),
				binding.Rows.Values.Select(row => (IReadOnlyDictionary<string, string>)row).ToList());
		}
	}
}
