using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.Administration;
using Clio.Command.ObjectRights;
using Clio.Common;
using Clio.Tests.Command.ObjectRights;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.Administration;

/// <summary>
/// Behaviour of <see cref="RolePackageBinder"/>: every reason a new role could not be bound is found before the role
/// is created, and the binding holds the role's row by its id with the columns it needs.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class RolePackageBinderTests {

	private const string Package = "UsrBkHrDocument";
	private static readonly Guid PackageUId = Guid.NewGuid();
	private static readonly Guid RoleId = Guid.Parse("d5f9938c-182b-4b36-8756-7d66d875418c");
	private static readonly Guid CustomParent = Guid.NewGuid();

	private IPackageTargetResolver _targets;
	private IPackageDataBindingWriter _writer;
	private IUnboundRoleFinder _finder;
	private RolePackageBinder _sut;

	[SetUp]
	public void SetUp() {
		_targets = Substitute.For<IPackageTargetResolver>();
		_targets.Resolve(Arg.Any<string>(), true).Returns(PackageTargetResolution.Resolved(Package, PackageUId));
		_writer = Substitute.For<IPackageDataBindingWriter>();
		_finder = ObjectRightsBinderStub.UnboundRoles();
		_sut = new RolePackageBinder(_targets, _writer, _finder);
	}

	private RolePackageTarget Prepare(string name = "HR User", int type = 6, Guid? parent = null) =>
		_sut.Prepare(Package, name, RoleId, type, parent ?? SysAdminUnitIds.AllEmployees);

	[Test]
	[Description("A functional role under a parent that a package carries gets its own binding, named after the role, in the named package.")]
	public void Prepare_ShouldNameTheBindingAfterTheRole_WhenEveryCheckPasses() {
		// Act
		RolePackageTarget target = Prepare();

		// Assert
		target.Should().Be(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser"),
			because: "the role's row goes to a binding of its own in the app's package");
		_targets.Received(1).Resolve(Package, true);
		_writer.Received(1).ProjectSchema("SysAdminUnit",
			Arg.Is<IReadOnlyCollection<string>>(columns => columns.SequenceEqual(UnboundRoleText.BoundColumns)));
		((IEnumerable<Guid>)ReceivedCallLog.CallsTo(_finder, nameof(IUnboundRoleFinder.Find)).Single()[0]).Should()
			.Equal([SysAdminUnitIds.AllEmployees], because: "the role's own row names its parent");
		_writer.DidNotReceiveWithAnyArgs().SaveBinding(default, default, default, default, default, default, default);
	}

	[TestCase(0)]
	[TestCase(1)]
	[TestCase(3)]
	[Description("An organizational role is refused before any read: it does not travel in a package.")]
	public void Prepare_ShouldRefuse_WhenTheRoleIsNotFunctional(int type) {
		// Act
		Action act = () => Prepare(type: type);

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("--package binds only a functional role (type 6)*Nothing was changed.",
				because: "the caller is told to create a functional role");
		_targets.ReceivedCalls().Should().BeEmpty(because: "the type alone decides it");
	}

	[Test]
	[Description("A package that does not exist or is locked is refused with the resolver's reason.")]
	public void Prepare_ShouldRefuse_WhenThePackageCannotReceiveTheRole() {
		// Arrange
		_targets.Resolve(Arg.Any<string>(), true).Returns(PackageTargetResolution.Locked(Package,
			$"Package '{Package}' is locked."));

		// Act
		Action act = () => Prepare();

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage($"Package '{Package}' is locked. Nothing was changed.",
			because: "the resolver names the reason");
		_writer.ReceivedCalls().Should().BeEmpty(because: "nothing else is read for a package that is refused");
	}

	[Test]
	[Description("A binding name another role's binding has taken is never overwritten: the role's id names the binding instead.")]
	public void Prepare_ShouldNameTheBindingAfterTheId_WhenTheNameIsTaken() {
		// Arrange
		_writer.FindBinding(PackageUId, "SysAdminUnit_HRUser").Returns(new PackageDataBindingRef(Guid.NewGuid(), "SysAdminUnit"));

		// Act
		RolePackageTarget target = Prepare();

		// Assert
		target.BindingName.Should().Be("SysAdminUnit_d5f9938c182b4b3687567d66d875418c",
			because: "two role names can share their letters, and the id is unique");
	}

	[Test]
	[Description("When the binding named after the role's id is taken too, the call is refused: no binding is overwritten.")]
	public void Prepare_ShouldRefuse_WhenBothBindingNamesAreTaken() {
		// Arrange
		_writer.FindBinding(default, default).ReturnsForAnyArgs(new PackageDataBindingRef(Guid.NewGuid(), "SysAdminUnit"));

		// Act
		Action act = () => Prepare();

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("*already has a binding named 'SysAdminUnit_d5f9938c182b4b3687567d66d875418c'*Nothing was changed.",
				because: "a binding of another role must not be replaced");
	}

	[Test]
	[Description("A read of the site that fails while checking is refused with clio's own words: nothing was written yet.")]
	public void Prepare_ShouldSayNothingChanged_WhenTheSiteCannotBeRead() {
		// Arrange
		_writer.FindBinding(default, default).ThrowsForAnyArgs(new TimeoutException("native-site-text"));

		// Act
		Action act = () => Prepare();

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*could not be read*Nothing was changed.",
				because: "the role was not created")
			.Which.Message.Should().NotContain("native-site-text", because: "a native error may echo request values");
	}

	[TestCase(1, "Do not rely on a package for the role(s) 'Sales'")]
	[TestCase(4, "Never bind the user(s) 'Sales'")]
	[Description("A parent that no package carries and that cannot be bound (organizational, or a user) is refused before the role is created: its binding could never succeed.")]
	public void Prepare_ShouldRefuse_WhenTheParentCannotBeBound(int type, string expected) {
		// Arrange
		_finder.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([
			new UnboundRole(CustomParent, "Sales", type, SysAdminUnitIds.AllEmployees, 0, true)
		]));

		// Act
		Action act = () => Prepare(parent: CustomParent);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage($"*{expected}*", because: "the parent is named")
			.WithMessage("*Until then the role is not created. Nothing was changed.",
				because: "the role is not created");
	}

	[Test]
	[Description("A functional parent under an organizational role that no package carries is refused: the new role could never be bound.")]
	public void Prepare_ShouldRefuse_WhenTheParentIsUnderAnUnboundOrganizationalRole() {
		// Arrange
		Guid division = Guid.NewGuid();
		_finder.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([
			new UnboundRole(division, "Sales division", 1, SysAdminUnitIds.AllEmployees, 0, true, ParentOnly: true),
			new UnboundRole(CustomParent, "HR", 6, division, 0, true)
		]));

		// Act
		Action act = () => Prepare(parent: CustomParent);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("*Do not rely on a package for the role(s) 'HR'*",
			because: "a role under an organizational one does not travel")
			.Which.Message.Should().NotContain("create-data-binding-db", because: "binding it would not help");
	}

	[Test]
	[Description("The reason a parent check stopped is not shown: manage-role puts no text of the site into a message.")]
	public void Refusal_ShouldLeaveTheReasonOut_ForARoleParent() {
		// Act
		string text = UnboundRoleText.Refusal(new UnboundRolesResult(
			[new UnboundRole(CustomParent, "HR", 6, SysAdminUnitIds.AllEmployees, 0, true)], "native-site-text"),
			Package, UnboundRoleSubject.RoleParent);

		// Assert
		text.Should().Contain("The check did not finish, so another role may be missing too.",
			because: "an incomplete check is said")
			.And.NotContain("native-site-text", because: "a native error may echo request values");
	}

	[Test]
	[Description("A grant that adds a role the caller can bind and one that cannot be bound is refused for both, and told to bind the first and leave out the second.")]
	public void Refusal_ShouldSayWhatHappensNext_WhenAGrantMixesRoles() {
		// Act
		string text = UnboundRoleText.Refusal(new UnboundRolesResult([
			new UnboundRole(CustomParent, "HR", 6, SysAdminUnitIds.AllEmployees, 0, true),
			new UnboundRole(Guid.NewGuid(), "Sales", 1, SysAdminUnitIds.AllEmployees, 0, true)
		]), Package, UnboundRoleSubject.ObjectRightsGrant);

		// Assert
		text.Should().Contain("create-data-binding-db", because: "the functional role is bound first")
			.And.Contain("give them instead to a functional role under All employees, All external users or another such functional role",
				because: "the organizational role is not bound")
			.And.EndWith("Until no such role is passed, the call is refused. Nothing was changed.",
				because: "binding the functional role alone does not let the call through");
	}

	[TestCase(1, "Do not rely on a package for the role(s) 'Sales'")]
	[TestCase(4, "Never bind the user(s) 'Sales'")]
	[Description("A grant of object rights to an organizational role or a user alone is refused too, with the advice to give the rights to a functional role.")]
	public void Refusal_ShouldRefuseAGrant_WhenNoRoleCanBeBound(int type, string expected) {
		// Act
		string text = UnboundRoleText.Refusal(new UnboundRolesResult([
			new UnboundRole(CustomParent, "Sales", type, SysAdminUnitIds.AllEmployees, 0, true)
		]), Package, UnboundRoleSubject.ObjectRightsGrant);

		// Assert
		text.Should().Contain(expected, because: "the next step depends on what the unit is")
			.And.Contain("instead to a functional role under All employees, All external users or another such functional role",
				because: "the grant goes to a functional role that travels")
			.And.Contain("by hand on each site, this one included", because: "the call is refused on this site too")
			.And.NotContain("create-data-binding-db", because: "this unit is not bound");
	}

	[Test]
	[Description("A functional role under an organizational role that no package carries is told to use a functional role under All employees, All external users or another such functional role, not just 'a functional role', which it already is.")]
	public void Refusal_ShouldNameARoleThatTravels_WhenAFunctionalRoleIsUnderAnUnboundOrganizationalRole() {
		// Arrange
		Guid organizational = Guid.NewGuid();

		// Act
		string text = UnboundRoleText.Refusal(new UnboundRolesResult([
			new UnboundRole(organizational, "Sales", 1, SysAdminUnitIds.AllEmployees, 0, true),
			new UnboundRole(CustomParent, "HR", 6, organizational, 0, true)
		]), Package, UnboundRoleSubject.ObjectRightsGrant);

		// Assert
		text.Should().Contain("Do not rely on a package for the role(s) 'Sales', 'HR'",
			because: "the functional role is under the organizational one")
			.And.Contain("a functional role under All employees, All external users or another such functional role",
				because: "'a functional role' alone would name the kind it already is")
			.And.Contain("this one included", because: "the call is refused on this site too")
			.And.NotContain("create-data-binding-db", because: "neither role can rely on a package");
	}

	[Test]
	[Description("The rows the binding advice gives name exactly the columns the role's binding ships.")]
	public void Rows_ShouldNameTheBoundColumns() {
		// Act
		string rows = UnboundRoleText.Rows([new UnboundRole(RoleId, "HR User", 6, SysAdminUnitIds.AllEmployees, 0, true)]);

		// Assert
		using System.Text.Json.JsonDocument parsed = System.Text.Json.JsonDocument.Parse(rows);
		parsed.RootElement[0].GetProperty("values").EnumerateObject().Select(column => column.Name).Should()
			.Equal(UnboundRoleText.BoundColumns, because: "the advice and the binding must ship the same columns");
	}

	[Test]
	[Description("A parent that no package carries is refused, named, with the step that binds it: the new role's row could not be bound either.")]
	public void Prepare_ShouldRefuse_WhenNoPackageCarriesTheParent() {
		// Arrange
		_finder.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([
			new UnboundRole(CustomParent, "HR", 6, SysAdminUnitIds.AllEmployees, 0, true)
		]));

		// Act
		Action act = () => Prepare(parent: CustomParent);

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage($"*'HR' ({CustomParent}, functional role, type 6)*", because: "the parent is named")
			.WithMessage($"*create-data-binding-db with package-name={Package}*", because: "the parent is bound first")
			.WithMessage("*Nothing was changed.", because: "the role is not created");
	}

	[Test]
	[Description("A parent check that cannot be read does not refuse: the answer warns that it was not made, without the site's text.")]
	public void Prepare_ShouldWarn_WhenTheParentCheckCannotBeRead() {
		// Arrange
		_finder.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([], "native-site-text"));

		// Act
		RolePackageTarget target = Prepare(parent: CustomParent);

		// Assert
		target.Warning.Should().Contain("could not be read", because: "an unread check is not a passed one")
			.And.NotContain("native-site-text", because: "a native error may echo request values");
	}

	[Test]
	[Description("A site whose SysAdminUnit cannot be read with the row's columns is refused before the role is created, without the site's text.")]
	public void Prepare_ShouldRefuse_WhenAColumnIsMissing() {
		// Arrange
		_writer.ProjectSchema(default, default).ThrowsForAnyArgs(new InvalidOperationException("native-site-text"));

		// Act
		Action act = () => Prepare();

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("SysAdminUnit could not be read with the columns*Nothing was changed.",
				because: "a role that ships without a column arrives wrong")
			.Which.Message.Should().NotContain("native-site-text", because: "a native error may echo request values");
	}

	[Test]
	[Description("A package that cannot be read from the site is refused with fixed words, not the site's error.")]
	public void Prepare_ShouldRefuseWithoutSiteText_WhenThePackageCannotBeRead() {
		// Arrange
		_targets.Resolve(Arg.Any<string>(), true).Returns(PackageTargetResolution.Unavailable("native-site-text"));

		// Act
		Action act = () => Prepare();

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage($"Package '{Package}' could not be read from the site. Nothing was changed.",
				because: "only clio's own words are shown")
			.Which.Message.Should().NotContain("native-site-text", because: "a native error may echo request values");
	}

	[TestCase("", "d5f9938c182b4b3687567d66d875418c")]
	[TestCase("Відділ кадрів", "d5f9938c182b4b3687567d66d875418c")]
	[TestCase("Records Manager", "RecordsManager")]
	[Description("The binding is named after the role's letters and digits, or after its id when the name has none or too many.")]
	public void Prepare_ShouldNameTheBinding_FromTheRoleNameOrId(string name, string expected) {
		// Act
		RolePackageTarget target = Prepare(name: name);

		// Assert
		target.BindingName.Should().Be($"SysAdminUnit_{expected}", because: "a binding name is a folder name");
	}

	[Test]
	[Description("A name longer than a binding name should carry falls back to the role's id.")]
	public void Prepare_ShouldNameTheBindingAfterTheId_WhenTheNameIsLong() {
		// Act
		RolePackageTarget target = Prepare(name: new string('A', 51));

		// Assert
		target.BindingName.Should().Be("SysAdminUnit_d5f9938c182b4b3687567d66d875418c",
			because: "the id is unique and short");
	}

	[Test]
	[Description("The binding is new, holds only the role's row by its id with the role's columns, and leaves every other binding alone, so a second role keeps the first one's binding.")]
	public void Bind_ShouldSaveANewBindingOfTheRoleRow() {
		// Arrange
		RolePackageTarget first = new(Package, PackageUId, "SysAdminUnit_HRUser");
		RolePackageTarget second = new(Package, PackageUId, "SysAdminUnit_RecordsManager");
		Guid secondId = Guid.NewGuid();

		// Act
		RolePackageBindingStatus[] bound = [_sut.Bind(first, RoleId), _sut.Bind(second, secondId)];

		// Assert
		bound.Should().AllBeEquivalentTo(RolePackageBindingStatus.Bound, because: "both saves succeeded");
		_writer.Received(1).SaveBinding(Arg.Is<PackageRef>(p => p.UId == PackageUId && p.Name == Package),
			"SysAdminUnit_HRUser", "SysAdminUnit", Arg.Any<DataBindingDbSchema>(),
			Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { RoleId.ToString() })), null, null);
		_writer.Received(1).SaveBinding(Arg.Any<PackageRef>(), "SysAdminUnit_RecordsManager", "SysAdminUnit",
			Arg.Any<DataBindingDbSchema>(),
			Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { secondId.ToString() })), null, null);
		_writer.DidNotReceiveWithAnyArgs().ResaveBinding(default, default, default, default, default, default);
		_writer.DidNotReceiveWithAnyArgs().DeleteBinding(default, default);
	}

	[Test]
	[Description("An HTTP timeout surfaces as a cancellation: it is answered as unconfirmed, not thrown past the command's own message.")]
	public void Bind_ShouldAnswerUnconfirmed_WhenTheWriteIsCancelledByATimeout() {
		// Arrange
		_writer.WhenForAnyArgs(writer => writer.SaveBinding(default, default, default, default, default, default, default))
			.Do(_ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout."));

		// Act
		RolePackageBindingStatus status = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser"), RoleId);

		// Assert
		status.Should().Be(RolePackageBindingStatus.Unconfirmed, because: "no answer says what the site did");
	}

	[Test]
	[Description("A refusal the writer records during the binding does not reach the capture of the call that runs the command.")]
	public void Bind_ShouldKeepTheSiteResponseOutOfTheCallersCapture() {
		// Arrange
		using SiteResponseCapture.Scope call = SiteResponseCapture.Begin();
		_writer.WhenForAnyArgs(writer => writer.SaveBinding(default, default, default, default, default, default, default))
			.Do(_ => {
				SiteResponseCapture.RecordRefusal(new SiteHttpResponse(500,
					"{\"success\":false,\"errorInfo\":{\"message\":\"native-site-text\"}}"));
				throw new InvalidOperationException("SaveSchema failed");
			});

		// Act
		RolePackageBindingStatus status = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser"), RoleId);

		// Assert
		status.Should().Be(RolePackageBindingStatus.Failed, because: "the site refused the binding");
		call.Last.Should().BeNull(because: "manage-role shows no text of the site");
	}

	[Test]
	[Description("A binding the site refuses is answered as failed, and a write without a verdict as unconfirmed, without throwing.")]
	public void Bind_ShouldTellARefusalFromAWriteWithoutVerdict() {
		// Arrange
		RolePackageTarget target = new(Package, PackageUId, "SysAdminUnit_HRUser");
		Queue<Exception> failures = new([
			new InvalidOperationException("SaveSchema failed"), new TimeoutException("The request timed out.")
		]);
		_writer.WhenForAnyArgs(writer => writer.SaveBinding(default, default, default, default, default, default, default))
			.Do(_ => throw failures.Dequeue());

		// Act
		RolePackageBindingStatus refused = _sut.Bind(target, RoleId);
		RolePackageBindingStatus timedOut = _sut.Bind(target, RoleId);

		// Assert
		refused.Should().Be(RolePackageBindingStatus.Failed, because: "the site answered with a refusal");
		timedOut.Should().Be(RolePackageBindingStatus.Unconfirmed, because: "no answer says what the site did");
	}
}
