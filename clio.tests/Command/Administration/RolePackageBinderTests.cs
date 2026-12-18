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
	private static readonly Guid BindingUId = Guid.NewGuid();
	private static readonly DataBindingDbSchema RoleSchema = new(Guid.NewGuid(), "SysAdminUnit", UnboundRoleText.BoundColumns,
		UnboundRoleText.BoundColumns.Select(name => new DataBindingSchemaColumn(Guid.NewGuid(), name, 1, null)).ToList());

	private IPackageTargetResolver _targets;
	private IPackageDataBindingWriter _writer;
	private IUnboundRoleFinder _finder;
	private RolePackageBinder _sut;

	[SetUp]
	public void SetUp() {
		_targets = Substitute.For<IPackageTargetResolver>();
		_targets.Resolve(Arg.Any<string>(), true).Returns(PackageTargetResolution.Resolved(Package, PackageUId));
		_writer = Substitute.For<IPackageDataBindingWriter>();
		_writer.ProjectSchema(default, default).ReturnsForAnyArgs(RoleSchema);
		_writer.SaveBindingWithInstallType(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(BindingUId);
		_writer.ReadStoredShape(default, default).ReturnsForAnyArgs(Stored(UnboundRoleText.BoundColumns));
		_finder = ObjectRightsBinderStub.UnboundRoles();
		_sut = new RolePackageBinder(_targets, _writer, _finder);
	}

	private RolePackageTarget Prepare(string name = "HR User", int type = 6, Guid? parent = null) =>
		_sut.Prepare(Package, name, RoleId, type, parent ?? SysAdminUnitIds.AllEmployees);

	private static StoredBindingShape Stored(IEnumerable<string> columns) =>
		new(PackageDataBindingWriter.DefaultInstallType,
			columns.Select(name => new StoredBindingColumn(Guid.Empty, name, name == "Id", false)).ToList());

	private void FailTheSave(Exception failure) =>
		_writer.WhenForAnyArgs(writer => writer.SaveBindingWithInstallType(default, default, default, default, default,
			default, default)).Do(_ => throw failure);

	[Test]
	[Description("A functional role under a parent that a package carries gets its own binding, named after the role, in the named package.")]
	public void Prepare_ShouldNameTheBindingAfterTheRole_WhenEveryCheckPasses() {
		// Act
		RolePackageTarget target = Prepare();

		// Assert
		target.Should().Be(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser") {
			ParentId = SysAdminUnitIds.AllEmployees
		}, because: "the role's row goes to a binding of its own in the app's package");
		_targets.Received(1).Resolve(Package, true);
		_writer.Received(1).ProjectSchema("SysAdminUnit",
			Arg.Is<IReadOnlyCollection<string>>(columns => columns.SequenceEqual(UnboundRoleText.BoundColumns)));
		((IEnumerable<Guid>)ReceivedCallLog.CallsTo(_finder, nameof(IUnboundRoleFinder.Find)).Single()[0]).Should()
			.Equal([SysAdminUnitIds.AllEmployees], because: "the role's own row names its parent");
		_writer.DidNotReceiveWithAnyArgs().SaveBindingWithInstallType(default, default, default, default, default, default,
			default);
	}

	[Test]
	[Description("The parent check before the role is created is held to one attempt and 20 s: a scan past an MCP client's wait would be retried by it.")]
	public void Prepare_ShouldCheckTheParentWithinTheBeforeWriteLimit() {
		// Act
		Prepare(parent: CustomParent);

		// Assert
		CreatioRequestOptions options = (CreatioRequestOptions)ReceivedCallLog.CallsTo(_finder,
			nameof(IUnboundRoleFinder.Find)).Single()[1];
		options.MaxAttempts.Should().Be(1, because: "a read that times out is not repeated");
		options.Deadline.Should().NotBeNull(because: "the check has a limit");
		options.Deadline.Budget.Should().Be(TimeSpan.FromSeconds(20), because: "the check fits the call's wait");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A network failure, or an answer that is no verdict, while the row's columns are read is a site that could not be read, not a missing column.")]
	public void Prepare_ShouldSayTheSiteCouldNotBeRead_WhenTheColumnReadFailsOnTheNetwork(bool network) {
		// Arrange
		_writer.ProjectSchema(default, default).ThrowsForAnyArgs(network
			? new System.Net.WebException("native-site-text")
			: new NoServiceVerdictException("native-site-text"));

		// Act
		Action act = () => Prepare();

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage("The site could not be read*Nothing was changed.",
				because: "the columns were not read, so none is known to be missing")
			.Which.Message.Should().NotContain("native-site-text", because: "a native error may echo request values");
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
			.WithMessage("package (--package on the command line) binds only a functional role (type 6)*Nothing was changed.",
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
	[Description("The binding is new, holds only the role's row by its id with the role's columns keyed on Id, and leaves every other binding alone, so a second role keeps the first one's binding.")]
	public void Bind_ShouldSaveANewBindingOfTheRoleRow() {
		// Arrange
		RolePackageTarget first = new(Package, PackageUId, "SysAdminUnit_HRUser");
		RolePackageTarget second = new(Package, PackageUId, "SysAdminUnit_RecordsManager");
		Guid secondId = Guid.NewGuid();

		// Act
		RolePackageBinding[] bound = [_sut.Bind(first, RoleId), _sut.Bind(second, secondId)];

		// Assert
		bound.Select(binding => binding.Status).Should().AllBeEquivalentTo(RolePackageBindingStatus.Bound,
			because: "both saves succeeded and read back every column");
		_writer.Received(1).SaveBindingWithInstallType(Arg.Is<PackageRef>(p => p.UId == PackageUId && p.Name == Package),
			"SysAdminUnit_HRUser",
			Arg.Is<DataBindingContent>(content => content.EntitySchemaName == "SysAdminUnit"
				&& content.BoundRecordIds.SequenceEqual(new[] { RoleId.ToString() })),
			null,
			Arg.Is<DataBindingColumnPolicy>(policy => policy.KeyColumns.SequenceEqual(new[] { "Id" })
				&& policy.ForceUpdateColumns.Count == 0),
			PackageDataBindingWriter.DefaultInstallType, Arg.Any<ICollection<string>>());
		_writer.Received(1).SaveBindingWithInstallType(Arg.Any<PackageRef>(), "SysAdminUnit_RecordsManager",
			Arg.Is<DataBindingContent>(content => content.BoundRecordIds.SequenceEqual(new[] { secondId.ToString() })),
			null, Arg.Any<DataBindingColumnPolicy>(), PackageDataBindingWriter.DefaultInstallType,
			Arg.Any<ICollection<string>>());
		_writer.Received(2).ReadStoredShape(Arg.Is<PackageRef>(p => p.UId == PackageUId), BindingUId);
		_writer.DidNotReceiveWithAnyArgs().SaveBinding(default, default, default, default, default, default, default);
		_writer.DidNotReceiveWithAnyArgs().ResaveBinding(default, default, default, default, default, default);
		_writer.DidNotReceiveWithAnyArgs().DeleteBinding(default, default);
	}

	[Test]
	[Description("A binding the site stored without some of the role's columns answers incomplete and names them: the role would arrive without them.")]
	public void Bind_ShouldAnswerIncomplete_WhenTheSiteDidNotStoreAColumn() {
		// Arrange
		_writer.ReadStoredShape(default, default).ReturnsForAnyArgs(Stored(["Id", "Name", "ConnectionType", "Active"]));

		// Act
		RolePackageBinding binding = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser"), RoleId);

		// Assert
		binding.Status.Should().Be(RolePackageBindingStatus.Incomplete, because: "the read-back lacks columns");
		binding.MissingColumns.Should().Equal(["SysAdminUnitTypeValue", "ParentRole"],
			because: "the caller learns which columns the site did not store");
	}

	[Test]
	[Description("A save whose binding is not found, or cannot be read, when it is read back answers unconfirmed: the save went through, but what it stored is not known.")]
	public void Bind_ShouldAnswerUnconfirmed_WhenTheBindingCannotBeReadBack() {
		// Arrange
		Queue<Func<StoredBindingShape>> reads = new([
			() => null, () => throw new InvalidOperationException("native-site-text")
		]);
		_writer.ReadStoredShape(default, default).ReturnsForAnyArgs(_ => reads.Dequeue()());
		RolePackageTarget target = new(Package, PackageUId, "SysAdminUnit_HRUser") { ParentId = CustomParent };

		// Act
		RolePackageBinding notFound = _sut.Bind(target, RoleId);
		RolePackageBinding unread = _sut.Bind(target with { Warning = "parent not read" }, RoleId);

		// Assert
		notFound.Status.Should().Be(RolePackageBindingStatus.Unconfirmed, because: "the registration was not found");
		unread.Status.Should().Be(RolePackageBindingStatus.Unconfirmed,
			because: "a failed read after the save is no refusal of the save");
		unread.ParentCheck.Should().BeNull(because: "the binding was not refused, so its parent is not the cause");
	}

	[Test]
	[Description("The environment's own save warning is named in clio's words, without its text, and clio's own warnings pass as they are.")]
	public void Bind_ShouldNameTheSiteWarningInItsOwnWords() {
		// Arrange
		const string folderWarning = "Package folder of 'UsrBkHrDocument' was not updated: run pkg-to-file-system.";
		_writer.WhenForAnyArgs(writer => writer.SaveBindingWithInstallType(default, default, default, default, default,
			default, default)).Do(call => {
				ICollection<string> warnings = (ICollection<string>)call[6];
				warnings.Add($"Data binding 'SysAdminUnit_HRUser' of package '{Package}' "
					+ $"{PackageDataBindingWriter.EnvironmentSaveWarning}: native-site-text");
				warnings.Add(folderWarning);
			});

		// Act
		RolePackageBinding binding = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser"), RoleId);

		// Assert
		binding.Status.Should().Be(RolePackageBindingStatus.Bound, because: "a warning does not fail the save");
		binding.Warnings.Should().HaveCount(2, because: "each warning is reported");
		binding.Warnings[0].Should().Contain("with a warning of its own", because: "the site's warning is named")
			.And.Contain("read-data-binding-db", because: "the caller can read what was stored")
			.And.NotContain("native-site-text", because: "manage-role shows no text of the site");
		binding.Warnings[1].Should().Be(folderWarning, because: "clio's own warning is safe to show");
	}

	[Test]
	[Description("A binding the site refuses after a parent check that was not read checks the parent again, held to the same limit, so the answer can name it.")]
	public void Bind_ShouldCheckTheParentAgain_WhenTheBindingIsRefusedAfterAnUnreadParentCheck() {
		// Arrange
		FailTheSave(new InvalidOperationException("SaveSchema failed"));
		UnboundRolesResult unboundParent = new([new UnboundRole(CustomParent, "HR", 6, SysAdminUnitIds.AllEmployees, 0, true)]);
		_finder.Find(default, default).ReturnsForAnyArgs(unboundParent);
		RolePackageTarget target = new(Package, PackageUId, "SysAdminUnit_HRUser", "parent not read") {
			ParentId = CustomParent
		};

		// Act
		RolePackageBinding binding = _sut.Bind(target, RoleId);

		// Assert
		binding.Status.Should().Be(RolePackageBindingStatus.Failed, because: "the site refused the binding");
		binding.ParentCheck.Should().BeSameAs(unboundParent, because: "the caller names the parent to bind first");
		object[] call = ReceivedCallLog.CallsTo(_finder, nameof(IUnboundRoleFinder.Find)).Single();
		((IEnumerable<Guid>)call[0]).Should().Equal([CustomParent], because: "only the parent is checked");
		CreatioRequestOptions options = (CreatioRequestOptions)call[1];
		options.MaxAttempts.Should().Be(1, because: "the check after the refusal has the same limit");
		options.Deadline.Budget.Should().Be(TimeSpan.FromSeconds(20), because: "the check after the refusal has 20 s too");
	}

	[Test]
	[Description("A binding that fails before its write, its columns unread, does not check the parent again even when the parent check was not read: the site refused nothing.")]
	public void Bind_ShouldNotCheckTheParentAgain_WhenTheBindingFailsBeforeItsWrite() {
		// Arrange
		_writer.ProjectSchema(default, default).ThrowsForAnyArgs(new InvalidOperationException("native-site-text"));

		// Act
		RolePackageBinding binding = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser",
			"parent not read") { ParentId = CustomParent }, RoleId);

		// Assert
		binding.Status.Should().Be(RolePackageBindingStatus.Failed, because: "nothing was written");
		binding.ParentCheck.Should().BeNull(because: "the parent is not what stopped the binding");
		_finder.ReceivedCalls().Should().BeEmpty(because: "nothing is checked again");
	}

	[Test]
	[Description("A binding the site refuses after a parent check that was read does not check the parent again.")]
	public void Bind_ShouldNotCheckTheParentAgain_WhenTheParentCheckWasRead() {
		// Arrange
		FailTheSave(new InvalidOperationException("SaveSchema failed"));

		// Act
		RolePackageBinding binding = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser") {
			ParentId = CustomParent
		}, RoleId);

		// Assert
		binding.Status.Should().Be(RolePackageBindingStatus.Failed, because: "the site refused the binding");
		binding.ParentCheck.Should().BeNull(because: "the parent was found in a package before the role was created");
		_finder.ReceivedCalls().Should().BeEmpty(because: "nothing is checked again");
	}

	[Test]
	[Description("An HTTP timeout surfaces as a cancellation: it is answered as unconfirmed, not thrown past the command's own message.")]
	public void Bind_ShouldAnswerUnconfirmed_WhenTheWriteIsCancelledByATimeout() {
		// Arrange
		FailTheSave(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout."));

		// Act
		RolePackageBinding binding = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser"), RoleId);

		// Assert
		binding.Status.Should().Be(RolePackageBindingStatus.Unconfirmed, because: "no answer says what the site did");
	}

	[Test]
	[Description("A refusal the writer records during the binding does not reach the capture of the call that runs the command.")]
	public void Bind_ShouldKeepTheSiteResponseOutOfTheCallersCapture() {
		// Arrange
		using SiteResponseCapture.Scope call = SiteResponseCapture.Begin();
		_writer.WhenForAnyArgs(writer => writer.SaveBindingWithInstallType(default, default, default, default, default,
			default, default)).Do(_ => {
				SiteResponseCapture.RecordRefusal(new SiteHttpResponse(500,
					"{\"success\":false,\"errorInfo\":{\"message\":\"native-site-text\"}}"));
				throw new InvalidOperationException("SaveSchema failed");
			});

		// Act
		RolePackageBinding binding = _sut.Bind(new RolePackageTarget(Package, PackageUId, "SysAdminUnit_HRUser"), RoleId);

		// Assert
		binding.Status.Should().Be(RolePackageBindingStatus.Failed, because: "the site refused the binding");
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
		_writer.WhenForAnyArgs(writer => writer.SaveBindingWithInstallType(default, default, default, default, default,
			default, default)).Do(_ => throw failures.Dequeue());

		// Act
		RolePackageBinding refused = _sut.Bind(target, RoleId);
		RolePackageBinding timedOut = _sut.Bind(target, RoleId);

		// Assert
		refused.Status.Should().Be(RolePackageBindingStatus.Failed, because: "the site answered with a refusal");
		timedOut.Status.Should().Be(RolePackageBindingStatus.Unconfirmed, because: "no answer says what the site did");
	}
}
