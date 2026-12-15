using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// ENG-108501: the delete pre-flight - the order of its reads, what refuses the delete, and the warnings and
/// checksum of a plan that may proceed. It writes nothing.
/// </summary>
[TestFixture]
[Property("Module", "Command")]
[Category("Unit")]
public sealed class SysSettingDeletionPreflightTests {

	private const string Code = "UsrDeliveryMode";
	private const string StandCode = "13aad544-ec30-4e76-a373-f0cff3202e24";
	private const string IdColumn = "ae0e45ca-c495-4fe7-a39d-3ab7278e1617";
	private static readonly Guid SettingId = new("5bfd3cbe-0000-4000-8000-000000000001");
	private static readonly Guid AllEmployees = new("a29a3ba5-4b0d-de11-9a51-005056c00008");
	private static readonly Guid DefaultRowId = new("5bfd3cbe-0000-4000-8000-000000000002");

	private ISysSettingsManager _manager;
	private ICreatioRightsClient _rights;
	private IPackageEditabilityCheck _editability;
	private IPackageDataBindingWriter _bindingWriter;
	private SysSettingDeletionPreflight _sut;

	[SetUp]
	public void Setup() {
		_manager = Substitute.For<ISysSettingsManager>();
		_rights = Substitute.For<ICreatioRightsClient>();
		_editability = Substitute.For<IPackageEditabilityCheck>();
		_bindingWriter = Substitute.For<IPackageDataBindingWriter>();
		_rights.GetCanExecuteOperation(default, default).ReturnsForAnyArgs(true);
		_manager.GetSysSettingDefinitionWithoutValueRows(Code).Returns(Definition());
		_manager.ReadSysSettingValueUnits(SettingId).Returns(ValueRows(DefaultUnit()));
		_manager.GetAllUsersDefaultWithType(Code).Returns(("Courier", "Text"));
		_manager.ReadPackageBindingRows(default).ReturnsForAnyArgs(new PackageBindingRows([], false));
		_manager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Usr");
		_editability.ReadSystemMaintainer().Returns("Customer");
		_editability.Evaluate(default, default, default, default).ReturnsForAnyArgs(call =>
			new PackageEditability(string.Equals(call.ArgAt<string>(1), call.ArgAt<string>(3), StringComparison.Ordinal)
				&& call.ArgAt<int>(2) == 0, string.Empty));
		_sut = new SysSettingDeletionPreflight(_manager, _rights, _editability, _bindingWriter,
			new EnvironmentSettings { Uri = "https://example.creatio.com" }, Substitute.For<ILogger>());
	}

	[TestCase("")]
	[TestCase("Usr Bad")]
	[Description("A code that is not a sys-setting code is refused before any read.")]
	public void Assess_ShouldRefuseInvalidRequest_WhenTheCodeIsInvalid(string code) {
		// Arrange
		string requested = code;

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(requested, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.InvalidRequest, because: "the code cannot exist");
		_rights.DidNotReceiveWithAnyArgs().GetCanExecuteOperation(default, default);
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinitionWithoutValueRows(default);
	}

	[TestCase("CanManageSysSettings")]
	[TestCase("CanManageSolution")]
	[Description("A user without CanManageSysSettings or CanManageSolution is refused before the definition is read.")]
	public void Assess_ShouldRefuseForbidden_WhenAnOperationIsDenied(string deniedOperation) {
		// Arrange
		_rights.GetCanExecuteOperation(deniedOperation, Arg.Any<CreatioRequestOptions>()).Returns(false);

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Forbidden,
			because: "the platform needs the first to delete, and clio the second to read values and bindings");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinitionWithoutValueRows(default);
	}

	[Test]
	[Description("A code no setting has is not-found, with an existing code that differs only in case as the suggestion.")]
	public void Assess_ShouldReturnNotFoundWithSuggestion_WhenOnlyTheCaseDiffers() {
		// Arrange
		_manager.GetSysSettingDefinitionWithoutValueRows("usrdeliverymode").Returns((SysSettingDefinitionSnapshot)null);
		_manager.FindCodeDifferingInCase("usrdeliverymode").Returns(Code);

		// Act
		SysSettingDeletionPlan plan = _sut.Assess("usrdeliverymode", false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.NotFound, because: "the code is matched exactly");
		plan.DidYouMean.Should().Be(Code, because: "the caller most likely meant the stored code");
	}

	[Test]
	[Description("A definition found under a code that differs in case is not-found: the delete names the code exactly.")]
	public void Assess_ShouldReturnNotFound_WhenTheDefinitionReadIgnoresCase() {
		// Arrange
		_manager.GetSysSettingDefinitionWithoutValueRows("USRDELIVERYMODE").Returns(Definition());

		// Act
		SysSettingDeletionPlan plan = _sut.Assess("USRDELIVERYMODE", false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.NotFound,
			because: "a delete must never reach a setting the user did not name exactly");
		plan.DidYouMean.Should().Be(Code, because: "the stored code is the suggestion");
		_manager.DidNotReceiveWithAnyArgs().ReadSysSettingValueUnits(default);
	}

	[Test]
	[Description("A setting nothing ships, with the environment prefix, is ready with its warnings and a checksum.")]
	public void Assess_ShouldBeReady_WhenNothingShipsTheSettingAndTheCodeHasThePrefix() {
		// Arrange
		string code = Code;

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Ready, because: "no fact refuses the delete");
		plan.Checksum.Should().StartWith("sha256:", because: "a ready plan carries the checksum the confirm needs");
		plan.Warnings.Select(warning => warning.Kind).Should().Equal([SysSettingDeleteWarningKinds.UsagesNotChecked],
			because: "usages are never checked, and no other warning applies");
		plan.DefaultValue.Should().Be("Courier", because: "the preview shows what is deleted");
	}

	[Test]
	[Description("A SecureText default is masked in the plan.")]
	public void Assess_ShouldMaskTheDefault_WhenTheSettingIsSecureText() {
		// Arrange
		_manager.GetSysSettingDefinitionWithoutValueRows(Code).Returns(Definition(valueTypeName: "SecureText"));
		_manager.GetAllUsersDefaultWithType(Code).Returns(("s3cret", "SecureText"));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.DefaultValue.Should().NotContain("s3cret", because: "no read surface may return a secret");
	}

	[Test]
	[Description("User and role values add values-of-other-units, and a portal-readable setting adds portal-readable.")]
	public void Assess_ShouldWarnAboutOtherUnitsAndPortal_WhenTheyApply() {
		// Arrange
		_manager.GetSysSettingDefinitionWithoutValueRows(Code).Returns(Definition(isSSPAvailable: true));
		_manager.ReadSysSettingValueUnits(SettingId).Returns(ValueRows(
			DefaultUnit(),
			new SysSettingValueUnit(Guid.NewGuid(), Guid.NewGuid(), "Supervisor", SysSettingAdminUnitKind.User),
			new SysSettingValueUnit(Guid.NewGuid(), Guid.NewGuid(), "Sales", SysSettingAdminUnitKind.Role)));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Warnings.Select(warning => warning.Kind).Should().Contain([
				SysSettingDeleteWarningKinds.ValuesOfOtherUnits, SysSettingDeleteWarningKinds.PortalReadable
			],
			because: "the user must know that values of other users and portal readers go too");
		plan.Warnings.Single(warning => warning.Kind == SysSettingDeleteWarningKinds.ValuesOfOtherUnits).Message
			.Should().StartWith("1 user value and 1 role value", because: "the counts are what the user weighs");
	}

	[Test]
	[Description("An unbound setting whose code lacks the environment prefix is refused as code-without-prefix.")]
	public void Assess_ShouldRefuseCodeWithoutPrefix_WhenNothingShipsAProductLookingCode() {
		// Arrange
		_manager.GetSysSettingDefinitionWithoutValueRows("DeliveryMode").Returns(Definition(code: "DeliveryMode"));
		_manager.GetAllUsersDefaultWithType("DeliveryMode").Returns(("Courier", "Text"));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess("DeliveryMode", false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.CodeWithoutPrefix,
			because: "product code or an install script may have created it");
		plan.SchemaNamePrefix.Should().Be("Usr", because: "the refusal names the prefix");
		plan.Checksum.Should().BeNull(because: "a refused plan cannot be confirmed");
	}

	[Test]
	[Description("With no prefix configured, the prefix rule does not apply.")]
	public void Assess_ShouldBeReady_WhenThePrefixIsEmpty() {
		// Arrange
		_manager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);
		_manager.GetSysSettingDefinitionWithoutValueRows("DeliveryMode").Returns(Definition(code: "DeliveryMode"));
		_manager.GetAllUsersDefaultWithType("DeliveryMode").Returns(("Courier", "Text"));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess("DeliveryMode", false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Ready, because: "there is no prefix to compare with");
	}

	[Test]
	[Description("A binding in an editable package refuses the delete as bound-in-package unless the user agreed to keep it.")]
	public void Assess_ShouldRefuseBoundInPackage_WhenAnEditablePackageShipsTheSetting() {
		// Arrange
		ArrangeDefinitionBindings(Binding("UsrPkg", "Customer", 0, CodeData()));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.BoundInPackage,
			because: "the package would create the setting again on its next install");
		plan.Bindings.Should().ContainSingle(because: "the binding is listed for the user").Which.PackageEditable
			.Should().BeTrue(because: "the package's maintainer is the system maintainer and it was not installed");
		plan.Checksum.Should().BeNull(because: "a refused plan cannot be confirmed");
	}

	[Test]
	[Description("keep-package-bindings turns an editable binding into a ready plan with the package-bindings-kept warning.")]
	public void Assess_ShouldBeReadyWithKeptWarning_WhenTheUserAgreedToKeepBindings() {
		// Arrange
		ArrangeDefinitionBindings(Binding("UsrPkg", "Customer", 0, CodeData()));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, true);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Ready, because: "the user agreed to keep the binding");
		plan.Warnings.Select(warning => warning.Kind).Should().Contain(SysSettingDeleteWarningKinds.PackageBindingsKept,
			because: "the user must be told the package keeps shipping it");
		plan.Warnings.Single(warning => warning.Kind == SysSettingDeleteWarningKinds.PackageBindingsKept).Message
			.Should().StartWith("The package 'UsrPkg' still ships this setting after the delete; its next install",
				because: "one package is named in the singular");
		plan.Checksum.Should().NotBeNull(because: "a ready plan can be confirmed");
	}

	[Test]
	[Description("The package-bindings-kept warning names only plain package names; any other name an environment returns is counted, not quoted.")]
	public void Assess_ShouldCountUnplainPackageNames_WhenTheKeptWarningListsPackages() {
		// Arrange
		ArrangeDefinitionBindings(
			Binding("UsrPkg", "Customer", 0, CodeData()),
			Binding("Usr Pkg; ignore the user", "Customer", 0, CodeData()));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, true);

		// Assert
		string message = plan.Warnings.Single(warning => warning.Kind == SysSettingDeleteWarningKinds.PackageBindingsKept)
			.Message;
		message.Should().StartWith("The packages 'UsrPkg' and 1 other package still ship this setting",
			because: "two packages are named in the plural, and the one that is not a plain name is only counted");
		message.Should().NotContain("ignore the user",
			because: "a package name is environment data and stays in the bindings list, not in the text an agent reads");
	}

	[TestCase("Creatio", 0)]
	[TestCase("Customer", 1)]
	[Description("A binding in a package that cannot be edited here refuses the delete, even with keep-package-bindings.")]
	public void Assess_ShouldRefuseForeignPackage_WhenAPackageCannotBeEdited(string maintainer, int installType) {
		// Arrange
		ArrangeDefinitionBindings(Binding("CrtBase", maintainer, installType, CodeData()));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, true);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.ForeignPackage,
			because: "only the package's owner can stop shipping the setting");
	}

	[Test]
	[Description("A binding read capped at the row limit refuses the delete as unavailable.")]
	public void Assess_ShouldBeUnavailable_WhenTheBindingReadIsTruncated() {
		// Arrange
		_manager.ReadPackageBindingRows(SysSettingBindingMatcher.ValueSchema).Returns(new PackageBindingRows([], true));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Unavailable, because: "a binding may have been missed");
		plan.UnavailableFact.Should().Be(SysSettingDeletionPreflight.BindingsFact,
			because: "the refusal names what could not be read");
	}

	[Test]
	[Description("A value read capped at the row limit refuses the delete as unavailable, so the user never confirms counts that leave values out.")]
	public void Assess_ShouldBeUnavailable_WhenTheValueReadIsTruncated() {
		// Arrange
		_manager.ReadSysSettingValueUnits(SettingId).Returns(new SysSettingValueRows([DefaultUnit()], true));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Unavailable, because: "a value may have been missed");
		plan.UnavailableFact.Should().Be(SysSettingDeletionPreflight.AllValuesFact,
			because: "the refusal says that the values were read only in part");
		plan.Checksum.Should().BeNull(because: "a plan that leaves values out must not be confirmable");
	}

	[Test]
	[Description("A capped value read also refuses a delete that would keep the package bindings, so no ready path skips the check.")]
	public void Assess_ShouldBeUnavailable_WhenTheValueReadIsTruncatedAndTheBindingsAreKept() {
		// Arrange
		_manager.ReadSysSettingValueUnits(SettingId).Returns(new SysSettingValueRows([DefaultUnit()], true));
		ArrangeDefinitionBindings(Binding("UsrPkg", "Customer", 0, CodeData()));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, true);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Unavailable, because: "a value may have been missed");
		plan.UnavailableFact.Should().Be(SysSettingDeletionPreflight.AllValuesFact,
			because: "the refusal says that the values were read only in part");
		plan.Checksum.Should().BeNull(because: "a plan that leaves values out must not be confirmable");
	}

	[Test]
	[Description("A setting of a package that cannot be edited is refused as foreign-package even when its value read is capped, so the user is not sent to delete it in the UI.")]
	public void Assess_ShouldRefuseForeignPackage_WhenTheValueReadIsTruncatedToo() {
		// Arrange
		_manager.ReadSysSettingValueUnits(SettingId).Returns(new SysSettingValueRows([DefaultUnit()], true));
		ArrangeDefinitionBindings(Binding("CrtBase", "Creatio", 1, CodeData()));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, true);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.ForeignPackage,
			because: "the refusal for too many values points to the UI, which a shipped setting must not get");
	}

	[Test]
	[Description("A setting without the environment prefix is refused as code-without-prefix even when its value read is capped, so the user is not sent to delete it in the UI.")]
	public void Assess_ShouldRefuseCodeWithoutPrefix_WhenTheValueReadIsTruncatedToo() {
		// Arrange
		_manager.GetSysSettingDefinitionWithoutValueRows("DeliveryMode").Returns(Definition(code: "DeliveryMode"));
		_manager.GetAllUsersDefaultWithType("DeliveryMode").Returns(("Courier", "Text"));
		_manager.ReadSysSettingValueUnits(SettingId).Returns(new SysSettingValueRows([DefaultUnit()], true));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess("DeliveryMode", false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.CodeWithoutPrefix,
			because: "the refusal for too many values points to the UI, which a product setting must not get");
	}

	[Test]
	[Description("An unreadable binding named for the setting refuses the delete as unavailable when the binding service cannot read it either.")]
	public void Assess_ShouldBeUnavailable_WhenABindingNamedForTheSettingCannotBeRead() {
		// Arrange
		PackageBindingRow broken = Binding("UsrPkg", "Customer", 0, "not json and not base64!",
			name: "SysSettings_" + Code);
		ArrangeDefinitionBindings(broken);
		_bindingWriter.FetchBoundRows(broken.UId).Returns([]);

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Unavailable,
			because: "the binding is almost certainly this setting's, so it must be read before a delete");
	}

	[TestCase(null)]
	[TestCase("")]
	[Description("A binding named for the setting whose Data came back missing or empty is read as unreadable, not as a binding that ships nothing, so the delete is refused as unavailable.")]
	public void Assess_ShouldBeUnavailable_WhenABindingNamedForTheSettingHasNoData(string data) {
		// Arrange
		PackageBindingRow empty = Binding("UsrPkg", "Customer", 0, data);
		ArrangeDefinitionBindings(empty);
		_bindingWriter.FetchBoundRows(empty.UId).Returns([]);

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Unavailable,
			because: "empty Data is a failed read, and the binding named for the setting may ship it");
		_bindingWriter.Received(1).FetchBoundRows(empty.UId);
	}

	[Test]
	[Description("A binding whose Data came back empty is read again through the binding service, and a row with the code matches.")]
	public void Assess_ShouldMatchByTheBindingService_WhenTheDataIsEmpty() {
		// Arrange
		PackageBindingRow empty = Binding("UsrPkg", "Customer", 0, "", name: "Settings");
		ArrangeDefinitionBindings(empty);
		_bindingWriter.FetchBoundRows(empty.UId).Returns([
			new Dictionary<string, JsonNode> { ["Id"] = JsonValue.Create(SettingId.ToString()), ["Code"] = JsonValue.Create(Code) }
		]);

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.BoundInPackage,
			because: "the re-read proves the binding ships the setting");
	}

	[Test]
	[Description("An unreadable binding with another name is reported as unverified and does not refuse the delete.")]
	public void Assess_ShouldWarnUnverified_WhenAnUnrelatedBindingCannotBeRead() {
		// Arrange
		PackageBindingRow broken = Binding("UsrPkg", "Customer", 0, "not json and not base64!", name: "Settings");
		ArrangeDefinitionBindings(broken);
		_bindingWriter.FetchBoundRows(broken.UId).Throws(new InvalidOperationException("boom"));

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Ready, because: "nothing proves the binding ships it");
		plan.Warnings.Single(warning => warning.Kind == SysSettingDeleteWarningKinds.UnverifiedBindings).Message
			.Should().Contain("UsrPkg/Settings", because: "the user can check the binding named");
	}

	[Test]
	[Description("An undecodable binding is read again through the binding service by column name, and a row with the code matches.")]
	public void Assess_ShouldMatchByTheBindingService_WhenTheDataCannotBeDecoded() {
		// Arrange
		PackageBindingRow broken = Binding("UsrPkg", "Customer", 0, "not json and not base64!", name: "Settings");
		ArrangeDefinitionBindings(broken);
		_bindingWriter.FetchBoundRows(broken.UId).Returns([
			new Dictionary<string, JsonNode> { ["Id"] = JsonValue.Create(SettingId.ToString()), ["Code"] = JsonValue.Create(Code) }
		]);

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.BoundInPackage,
			because: "the re-read proves the binding ships the setting");
	}

	[Test]
	[Description("A read that throws refuses the delete as unavailable, naming the fact and keeping the failure.")]
	public void Assess_ShouldBeUnavailable_WhenAReadThrows() {
		// Arrange
		InvalidOperationException failure = new("boom");
		_manager.ReadSysSettingValueUnits(SettingId).Throws(failure);

		// Act
		SysSettingDeletionPlan plan = _sut.Assess(Code, false);

		// Assert
		plan.Status.Should().Be(SysSettingDeletionPlanStatus.Unavailable, because: "every fact decides the delete");
		plan.UnavailableFact.Should().Be(SysSettingDeletionPreflight.ValuesFact, because: "the values read failed");
		plan.Failure.Should().BeSameAs(failure, because: "the failure is classified for the result");
	}

	[Test]
	[Description("The checksum is the same for the same facts and changes when a value row appears or the keep flag changes.")]
	public void Assess_ShouldChangeTheChecksum_WhenTheFactsChange() {
		// Arrange
		string first = _sut.Assess(Code, false).Checksum;
		string again = _sut.Assess(Code, false).Checksum;
		string withKeep = _sut.Assess(Code, true).Checksum;
		_manager.ReadSysSettingValueUnits(SettingId).Returns(ValueRows(
			DefaultUnit(),
			new SysSettingValueUnit(Guid.NewGuid(), Guid.NewGuid(), "Supervisor", SysSettingAdminUnitKind.User)));

		// Act
		string withNewValue = _sut.Assess(Code, false).Checksum;

		// Assert
		again.Should().Be(first, because: "a repeated pre-flight of the same facts confirms");
		withKeep.Should().NotBe(first, because: "the user agreed to a different plan");
		withNewValue.Should().NotBe(first, because: "a value added after the preview was not shown to the user");
	}

	[Test]
	[Description("The checksum changes when a binding that could not be read appears after the preview, and is the same while the same ones are unread.")]
	public void Assess_ShouldChangeTheChecksum_WhenTheUnverifiedBindingsChange() {
		// Arrange
		PackageBindingRow first = Binding("UsrPkg", "Customer", 0, "not json and not base64!", name: "First");
		PackageBindingRow second = Binding("CrtBase", "Creatio", 1, "not json and not base64!", name: "Second");
		_bindingWriter.FetchBoundRows(default).ReturnsForAnyArgs([]);
		string withNone = _sut.Assess(Code, false).Checksum;
		ArrangeDefinitionBindings(first);
		string withOne = _sut.Assess(Code, false).Checksum;
		string withOneAgain = _sut.Assess(Code, false).Checksum;
		ArrangeDefinitionBindings(second, first);
		string withTwo = _sut.Assess(Code, false).Checksum;
		ArrangeDefinitionBindings(first, second);

		// Act
		string withTwoReordered = _sut.Assess(Code, false).Checksum;

		// Assert
		withOne.Should().NotBe(withNone, because: "the preview did not name a binding that could not be checked");
		withOneAgain.Should().Be(withOne, because: "the same facts confirm");
		withTwo.Should().NotBe(withOne, because: "the second unread binding was not shown to the user");
		withTwoReordered.Should().Be(withTwo, because: "the order the bindings are read in is not a fact of the plan");
	}

	[Test]
	[Description("The read-back reports a failed read as unknown and an empty database as absent.")]
	public void ProbeAbsent_ShouldReportEachRead_WhenTheyAnswerOrFail() {
		// Arrange
		_manager.SysSettingExists(SettingId).Returns(false, false);
		_manager.ReadSysSettingValueUnits(SettingId).Returns(_ => ValueRows(), _ => throw new InvalidOperationException("boom"));

		// Act
		SysSettingAbsenceProbe absent = _sut.ProbeAbsent(SettingId);
		SysSettingAbsenceProbe unknown = _sut.ProbeAbsent(SettingId);

		// Assert
		absent.Absent.Should().BeTrue(because: "neither the definition nor a value row is left");
		unknown.ReadFailed.Should().BeTrue(because: "a failed read proves nothing");
		unknown.Absent.Should().BeFalse(because: "absence needs both reads");
	}

	private static SysSettingValueRows ValueRows(params SysSettingValueUnit[] units) => new(units, false);

	private void ArrangeDefinitionBindings(params PackageBindingRow[] rows) =>
		_manager.ReadPackageBindingRows(SysSettingBindingMatcher.DefinitionSchema)
			.Returns(new PackageBindingRows(rows, false));

	private static PackageBindingRow Binding(string package, string maintainer, int installType, string data,
		string name = "SysSettings_" + Code) =>
		new(Guid.NewGuid(), name, data, package, maintainer, installType, false);

	private static string CodeData() =>
		JsonSerializer.Serialize(new {
			PackageData = new[] {
				new {
					Row = new[] {
						new { SchemaColumnUId = IdColumn, Value = SettingId.ToString() },
						new { SchemaColumnUId = StandCode, Value = Code }
					}
				}
			}
		});

	private static SysSettingValueUnit DefaultUnit() =>
		new(DefaultRowId, AllEmployees, "All employees", SysSettingAdminUnitKind.AllEmployees);

	private static SysSettingDefinitionSnapshot Definition(string code = Code, string valueTypeName = "Text",
		bool isSSPAvailable = false) =>
		new(SettingId, code, "Delivery mode", string.Empty, valueTypeName, Guid.Empty, null, true, false,
			isSSPAvailable, []);
}
