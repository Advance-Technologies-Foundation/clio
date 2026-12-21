using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.Administration;
using Clio.Command.McpServer.Tools;
using Clio.Command.ObjectRights;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.Administration;

/// <summary>
/// <c>manage-role create</c> with a package: the binding is checked before the role is created and saved right after
/// it, and a binding that fails after the role exists names the step that completes it.
/// </summary>
[TestFixture]
[Property("Module", "Command")]
public sealed class ManageRolePackageTests : BaseCommandTests<ManageRoleOptions> {

	private const string Package = "UsrBkHrDocument";
	private static readonly Guid RoleId = Guid.Parse("d5f9938c-182b-4b36-8756-7d66d875418c");
	private static readonly Guid AllEmployees = Guid.Parse("a29a3ba5-4b0d-de11-9a51-005056c00008");
	private static readonly RolePackageTarget Target = new(Package, Guid.NewGuid(), "SysAdminUnit_HRUser");

	private IAdministrationService _administration;
	private IRolePackageBinder _binder;
	private ILogger _logger;
	private ManageRoleCommand _command;
	private List<string> _infos;
	private List<string> _errors;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		base.AdditionalRegistrations(services);
		_administration = Substitute.For<IAdministrationService>();
		_binder = Substitute.For<IRolePackageBinder>();
		_logger = Substitute.For<ILogger>();
		services.AddSingleton(_administration);
		services.AddSingleton(_binder);
		services.AddSingleton(_logger);
	}

	[SetUp]
	public void ResolveCommand() {
		_command = Container.GetRequiredService<ManageRoleCommand>();
		_infos = [];
		_errors = [];
		_logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => _infos.Add((string)call[0]));
		_logger.When(l => l.WriteError(Arg.Any<string>())).Do(call => _errors.Add((string)call[0]));
		_binder.Prepare(default, default, default, default, default).ReturnsForAnyArgs(Target);
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Bound));
		_administration.CreateRole(default, default, default, default).ReturnsForAnyArgs(Role());
		_administration.ListUnits(default, default, default, default, default).ReturnsForAnyArgs(
			JsonDocument.Parse("[]").RootElement);
	}

	public override void TearDown() {
		_administration.ClearReceivedCalls();
		_binder.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	private static JsonElement Role() => JsonDocument.Parse(
		$$"""{"Id":"{{RoleId}}","Name":"HR User","SysAdminUnitTypeValue":6,"ConnectionType":0,"Active":true}""").RootElement;

	private static ManageRoleOptions Create(string package = Package) => new() {
		Action = "create", Id = RoleId, Name = "HR User", Type = 6, ParentId = AllEmployees, Package = package,
		Confirm = true
	};

	[Test]
	[Description("The binding is checked before the role is created and saved after it; the answer is the role with the binding it went to.")]
	public void Execute_ShouldCheckCreateAndBind_InThisOrder() {
		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(0, because: "the role exists and is bound");
		Received.InOrder(() => {
			_binder.Prepare(Package, "HR User", RoleId, 6, AllEmployees);
			_administration.CreateRole(RoleId, "HR User", 6, AllEmployees);
			_binder.Bind(Target, RoleId);
		});
		using JsonDocument answer = JsonDocument.Parse(_infos.Should().ContainSingle(because: "one answer").Which);
		answer.RootElement.GetProperty("Id").GetGuid().Should().Be(RoleId, because: "the role is answered as before");
		answer.RootElement.GetProperty("package-binding").GetProperty("binding-name").GetString().Should()
			.Be("SysAdminUnit_HRUser", because: "the caller learns where the role is bound");
		answer.RootElement.GetProperty("package-binding").GetProperty("package").GetString().Should().Be(Package,
			because: "the caller learns which package carries the role");
	}

	[Test]
	[Description("A role that could not be bound is not created: the refusal is reported and nothing is written.")]
	public void Execute_ShouldNotCreateTheRole_WhenTheBindingIsRefused() {
		// Arrange
		_binder.Prepare(default, default, default, default, default).ReturnsForAnyArgs(
			_ => throw new ArgumentException("package (--package on the command line) binds only a functional role (type 6). "
				+ "Nothing was changed."));

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role could not be bound");
		_errors.Should().ContainSingle(message => message.StartsWith("package (--package on the command line) binds only"),
			because: "the refusal is authored here and safe to show");
		_administration.DidNotReceiveWithAnyArgs().CreateRole(default, default, default, default);
		_binder.DidNotReceiveWithAnyArgs().Bind(default, default);
	}

	[Test]
	[Description("A binding that fails after the role was created says so, warns against creating it again, and names the exact binding call with the role's row, without any text of the site.")]
	public void Execute_ShouldNameTheBindingStep_WhenTheBindingFailsAfterTheRoleWasCreated() {
		// Arrange
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Failed));

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role is not in the package");
		_infos.Should().ContainSingle(because: "the created role is still reported").Which.Should().Contain(RoleId.ToString(),
			because: "the caller learns which role exists now");
		string error = _errors.Should().ContainSingle(because: "one failure is reported once").Which;
		error.Should().Contain($"NOT bound to package '{Package}'", because: "the package part failed")
			.And.Contain("Do not create it again", because: "a repeat of create is refused for an existing id")
			.And.Contain($"package-name={Package}, schema-name=SysAdminUnit, binding-name=SysAdminUnit_HRUser",
				because: "the binding call is exact")
			.And.Contain("\"Id\":\"" + RoleId + "\",\"Name\":\"HR User\",\"SysAdminUnitTypeValue\":6,\"ParentRole\":\""
				+ AllEmployees + "\",\"ConnectionType\":0,\"Active\":true", because: "the row names every column it needs");
	}

	[Test]
	[Description("A bound role whose answer is no object is still reported with its binding, not as a failure that may have left partial changes.")]
	public void Execute_ShouldReportTheBinding_WhenTheCreatedRoleIsNoObject() {
		// Arrange
		_administration.CreateRole(default, default, default, default).ReturnsForAnyArgs(
			JsonDocument.Parse("[]").RootElement);

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(0, because: "the role was created and bound");
		_errors.Should().BeEmpty(because: "nothing failed");
		_infos.Should().ContainSingle(because: "the answer is reported once").Which.Should()
			.Contain("\"package-binding\"", because: "the caller learns where the role was bound");
	}

	[Test]
	[Description("A binding write without a verdict says that the binding is not known, and to read it before binding again.")]
	public void Execute_ShouldSayTheBindingIsNotKnown_WhenTheWriteGotNoVerdict() {
		// Arrange
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Unconfirmed));

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role may not be in the package");
		string error = _errors.Should().ContainSingle(because: "one failure is reported once").Which;
		error.Should().Contain("is NOT known", because: "the site gave no verdict")
			.And.Contain("the binding write got no verdict from the site", because: "the site, not clio, left it open")
			.And.NotContain("unexpected error", because: "the binder answered")
			.And.Contain("read-data-binding-db", because: "the binding is read before it is written again");
	}

	[Test]
	[Description("A check that could not be made before the role was created is reported as a warning, and the call goes on.")]
	public void Execute_ShouldWarn_WhenACheckCouldNotBeMade() {
		// Arrange
		_binder.Prepare(default, default, default, default, default).ReturnsForAnyArgs(
			Target with { Warning = "Whether a package carries the parent role could not be read." });

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(0, because: "the role was created and bound");
		_logger.Received(1).WriteWarning("Whether a package carries the parent role could not be read.");
	}

	[Test]
	[Description("A repeat of a create that went through is refused as an existing role before the binding is checked, so it is never sent to choose another name.")]
	public void Execute_ShouldRefuseAnExistingId_BeforeTheBindingChecks() {
		// Arrange
		_administration.ListUnits(default, default, default, default, default).ReturnsForAnyArgs(
			JsonDocument.Parse($$"""[{"Id":"{{RoleId}}"}]""").RootElement);

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role exists already");
		_errors.Should().ContainSingle(message => message.StartsWith("The role ID already exists"),
			because: "the caller reads the role instead of making a second one");
		_binder.ReceivedCalls().Should().BeEmpty(because: "nothing is checked or bound for an existing role");
		_administration.DidNotReceiveWithAnyArgs().CreateRole(default, default, default, default);
	}

	[Test]
	[Description("An exception the binder does not classify still leaves the caller the step that completes the binding: the role exists by then.")]
	public void Execute_ShouldNameTheBindingStep_WhenTheBinderThrows() {
		// Arrange
		_binder.Bind(default, default).ReturnsForAnyArgs(_ => throw new ArgumentException("unexpected"));

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "whether the role is in the package is not known");
		string error = _errors.Should().ContainSingle(because: "one failure is reported once").Which;
		error.Should().Contain("is NOT known", because: "the binding may or may not have been written")
			.And.Contain("stopped on an unexpected error", because: "this is no verdict of the site")
			.And.NotContain("got no verdict from the site", because: "the site was not the one that failed")
			.And.Contain("Do not create it again", because: "the created role must not be created a second time")
			.And.Contain("create-data-binding-db", because: "the caller still gets the step that binds it");
		_logger.Received(1).WriteDebug($"Binding the new role stopped on {typeof(ArgumentException).FullName}.");
	}

	[TestCase("""{"Id":"x","ConnectionType":null}""")]
	[TestCase("[]")]
	[Description("A created role whose answer has no numeric ConnectionType, or is no object at all, still gets the step that binds it when the binding fails: the row says 0.")]
	public void Execute_ShouldNameTheBindingStep_WhenTheCreatedRoleHasNoConnectionType(string answer) {
		// Arrange
		_administration.CreateRole(default, default, default, default).ReturnsForAnyArgs(
			JsonDocument.Parse(answer).RootElement);
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Failed));

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role is not in the package");
		_errors.Should().ContainSingle(because: "one failure is reported once").Which.Should()
			.Contain("the site refused the binding", because: "the binder answered Failed")
			.And.Contain("\"ConnectionType\":0", because: "a missing connection type is sent as 0");
	}

	[Test]
	[Description("A failed read of the role id says that nothing was changed: no role was created.")]
	public void Execute_ShouldSayNothingChanged_WhenTheRoleIdCannotBeRead() {
		// Arrange
		_administration.ListUnits(default, default, default, default, default).ReturnsForAnyArgs(
			_ => throw new TimeoutException("native-site-text"));

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the call could not check the id");
		_errors.Should().ContainSingle(m => m.EndsWith("Nothing was changed.") && !m.Contains("native-site-text"),
			because: "only clio's own words are shown");
		_administration.DidNotReceiveWithAnyArgs().CreateRole(default, default, default, default);
	}

	[TestCase("update")]
	[TestCase("delete")]
	[TestCase("add-member")]
	[Description("package is refused on any action but create, before anything is read or written.")]
	public void Execute_ShouldRefusePackage_OnAnotherAction(string action) {
		// Act
		int exitCode = _command.Execute(new ManageRoleOptions {
			Action = action, Id = RoleId, Package = Package, Confirm = true
		});

		// Assert
		exitCode.Should().Be(1, because: "only a created role is bound");
		_errors.Should().ContainSingle(message => message == "package (--package on the command line) applies only to create.",
			because: "the caller is told which action takes it, in the words of either caller");
		_administration.ReceivedCalls().Should().BeEmpty(because: "nothing is read or written");
		_binder.ReceivedCalls().Should().BeEmpty(because: "nothing is bound");
	}

	[TestCase("   ")]
	[TestCase("\t")]
	[Description("A whitespace-only package is refused before anything is read or written: the caller asked for a bound role, and a plain create would make an unbound one.")]
	public void Execute_ShouldRefuseABlankPackage(string package) {
		// Act
		int exitCode = _command.Execute(Create(package: package));

		// Assert
		exitCode.Should().Be(1, because: "the role would not be bound");
		_errors.Should().ContainSingle(because: "one refusal is reported").Which.Should()
			.Contain("is blank", because: "the caller learns what is wrong")
			.And.EndWith("Nothing was changed.", because: "the role was not created");
		_administration.ReceivedCalls().Should().BeEmpty(because: "nothing is read or written");
		_binder.ReceivedCalls().Should().BeEmpty(because: "nothing is bound");
	}

	[Test]
	[Description("An empty package on create is absent, as an MCP client may send \"\" for an optional argument: the role is created unbound and nothing is refused.")]
	public void Execute_ShouldTreatAnEmptyPackageAsAbsent_OnCreate() {
		// Act
		int exitCode = _command.Execute(Create(package: ""));

		// Assert
		exitCode.Should().Be(0, because: "nothing was meant to be bound");
		_errors.Should().BeEmpty(because: "an empty package asks for nothing");
		_binder.ReceivedCalls().Should().BeEmpty(because: "nothing is bound");
	}

	[Test]
	[Description("A binding the site stored without some of the role's columns fails the call and names them, with the step that saves it again.")]
	public void Execute_ShouldNameTheMissingColumns_WhenTheBindingIsIncomplete() {
		// Arrange
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Incomplete) {
			MissingColumns = ["SysAdminUnitTypeValue", "ParentRole"]
		});

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role would arrive without its type and parent");
		_errors.Should().ContainSingle(because: "one failure is reported once").Which.Should()
			.Contain("did not store column(s) SysAdminUnitTypeValue, ParentRole", because: "the missing columns are named")
			.And.Contain("Do not create it again", because: "the role exists")
			.And.Contain("binding-name=SysAdminUnit_HRUser", because: "the same binding is saved again");
	}

	[Test]
	[Description("A refused binding whose parent the check after the refusal finds in no package names binding the parent first, then the new role.")]
	public void Execute_ShouldNameBindingTheParentFirst_WhenTheRecheckFindsItUnbound() {
		// Arrange
		Guid parent = Guid.NewGuid();
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Failed) {
			ParentCheck = new UnboundRolesResult([new UnboundRole(parent, "HR", 6, AllEmployees, 0, true)])
		});

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role is not in the package");
		string error = _errors.Should().ContainSingle(because: "one failure is reported once").Which;
		error.Should().Contain("Its parent is in no package", because: "the cause is named")
			.And.Contain($"'HR' ({parent}, functional role, type 6)", because: "the parent is named")
			.And.Contain("Then bind the new role with create-data-binding-db", because: "the new role comes after its parent");
		error.IndexOf(parent.ToString(), StringComparison.Ordinal).Should()
			.BeLessThan(error.IndexOf("binding-name=SysAdminUnit_HRUser", StringComparison.Ordinal),
				because: "the parent is bound before the new role");
	}

	[Test]
	[Description("A refused binding whose parent could not be read before or after says so and puts the parent first, instead of a step that fails the same way.")]
	public void Execute_ShouldSayTheParentWasNotRead_WhenTheRecheckIsUnread() {
		// Arrange
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Failed) {
			ParentCheck = new UnboundRolesResult([], "native-site-text")
		});

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role is not in the package");
		_errors.Should().ContainSingle(because: "one failure is reported once").Which.Should()
			.Contain($"Whether a package carries its parent ({AllEmployees}) could not be read", because: "an unread check is said")
			.And.Contain("bind the parent first", because: "binding the role alone would fail the same way")
			.And.NotContain("native-site-text", because: "no text of the site is shown");
	}

	[Test]
	[Description("A refused binding whose parent the check after the refusal finds to be an organizational role in no package tells the caller to move the new role, with the new parent in the row, and says when that check did not finish.")]
	public void Execute_ShouldSayToMoveTheRole_WhenTheRecheckFindsAnOrganizationalParent() {
		// Arrange
		Guid division = Guid.NewGuid();
		_binder.Prepare(default, default, default, default, default).ReturnsForAnyArgs(Target with { ParentId = division });
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Failed) {
			ParentCheck = new UnboundRolesResult([new UnboundRole(division, "Sales division", 1, AllEmployees, 0, true)],
				"native-site-text")
		});

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the role is not in the package");
		_errors.Should().ContainSingle(because: "one failure is reported once").Which.Should()
			.Contain("Do not rely on a package for the role(s) 'Sales division'", because: "the parent does not travel")
			.And.Contain("Move the new role under a functional role", because: "the role must move before it can travel")
			.And.Contain("put that parent's id in ParentRole of the row below", because: "the row names the old parent")
			.And.Contain("Then bind the new role with create-data-binding-db", because: "binding follows the move")
			.And.Contain("The check did not finish", because: "another role may be missing too")
			.And.NotContain("native-site-text", because: "no text of the site is shown");
	}

	[TestCase("")]
	[TestCase("   ")]
	[Description("A blank package on an action other than create is ignored, as before: an MCP client may send one for an optional argument.")]
	public void Execute_ShouldIgnoreABlankPackage_OnAnotherAction(string package) {
		// Act
		_command.Execute(new ManageRoleOptions { Action = "delete", Id = RoleId, Package = package, Confirm = true });

		// Assert
		_errors.Should().NotContain(message => message.Contains("package"), because: "a blank package asks for nothing");
		_administration.Received(1).DeleteRole(RoleId);
		_binder.ReceivedCalls().Should().BeEmpty(because: "nothing is bound");
	}

	[Test]
	[Description("The warnings the binder answers with reach the caller, and the call still succeeds.")]
	public void Execute_ShouldWriteTheBindersWarnings_WhenTheRoleIsBound() {
		// Arrange
		_binder.Bind(default, default).ReturnsForAnyArgs(new RolePackageBinding(RolePackageBindingStatus.Bound) {
			Warnings = ["The site saved binding 'SysAdminUnit_HRUser' with a warning of its own."]
		});

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(0, because: "the role is bound");
		_logger.Received(1).WriteWarning("The site saved binding 'SysAdminUnit_HRUser' with a warning of its own.");
	}

	[Test]
	[Description("create without a package creates the role only, as before.")]
	public void Execute_ShouldNotBind_WhenNoPackageIsNamed() {
		// Act
		int exitCode = _command.Execute(Create(package: null));

		// Assert
		exitCode.Should().Be(0, because: "the role was created");
		_binder.ReceivedCalls().Should().BeEmpty(because: "no package was asked for");
		using JsonDocument answer = JsonDocument.Parse(_infos.Single());
		answer.RootElement.TryGetProperty("package-binding", out _).Should().BeFalse(because: "nothing was bound");
	}
}

/// <summary>The MCP <c>manage-role</c> tool passes <c>package</c> to the command.</summary>
[TestFixture, Property("Module", "McpServer")]
public sealed class ManageRoleToolPackageTests : BaseClioModuleTests {

	private IToolCommandResolver _resolver;
	private IRolePackageBinder _binder;
	private IAdministrationService _administration;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		_resolver = Substitute.For<IToolCommandResolver>();
		_binder = Substitute.For<IRolePackageBinder>();
		_administration = Substitute.For<IAdministrationService>();
		services.AddSingleton(_resolver);
		services.AddSingleton(_binder);
		services.AddSingleton(_administration);
	}

	public override void TearDown() {
		_resolver.ClearReceivedCalls();
		_binder.ClearReceivedCalls();
		_administration.ClearReceivedCalls();
		base.TearDown();
	}

	[TestCase("UsrBkHrDocument")]
	[TestCase(null)]
	[Description("The package argument reaches the command options as given, and is absent when omitted.")]
	public void Manage_ShouldMapPackage(string package) {
		// Arrange
		ManageRoleOptions captured = null;
		_administration.ListUnits(default, default, default, default, default).ReturnsForAnyArgs(
			JsonDocument.Parse("[]").RootElement);
		_resolver.Resolve<ManageRoleCommand>(Arg.Do<EnvironmentOptions>(options => captured = (ManageRoleOptions)options))
			.Returns(Container.GetRequiredService<ManageRoleCommand>());

		// Act
		Container.GetRequiredService<ManageRoleTool>().Manage(new ManageRoleArgs {
			EnvironmentName = "dev", Action = "create", Id = Guid.NewGuid(), Name = "HR User", Type = 6,
			ParentId = Guid.Parse("a29a3ba5-4b0d-de11-9a51-005056c00008"), Package = package
		});

		// Assert
		captured.Should().NotBeNull(because: "the tool resolves the command for the environment");
		captured.Package.Should().Be(package, because: "the argument must not be dropped on the way");
		captured.Confirm.Should().BeTrue(because: "the destructive tool applies the mutation");
	}
}
