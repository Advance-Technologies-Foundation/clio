using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// ENG-108502: <see cref="SysSettingsCommand.TryUpdateSysSettingDefinition"/> - the processing order, the refusals,
/// the merge that sends the stored code, type, Lookup schema and portal flag back, the facts and the warnings - and
/// the definition fields of get-sys-setting.
/// </summary>
[TestFixture]
[Property("Module", "Command")]
internal sealed class SysSettingDefinitionUpdateTests : BaseCommandTests<SysSettingsOptions> {

	private const string Code = "UsrDeliveryMode";
	private const string Environment = "dev";
	private static readonly Guid SettingId = new("5bfd3cbe-0000-4000-8000-000000000001");
	private static readonly Guid AllEmployees = new("a29a3ba5-4b0d-de11-9a51-005056c00008");
	private static readonly Guid ContactSchemaUId = new("16be3651-8fe2-4159-8dd0-a803d4683dd3");
	private static readonly DateTime ModifiedOn = new(2026, 12, 4, 10, 0, 0);
	private static readonly SysSettingValueRowSnapshot DefaultRow = Row(AllEmployees);

	private ISysSettingsManager _manager;
	private ILogger _logger;
	private IPackageEditabilityCheck _editability;
	private SysSettingsCommand _command;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_manager = Substitute.For<ISysSettingsManager>();
		_logger = Substitute.For<ILogger>();
		_editability = Substitute.For<IPackageEditabilityCheck>();
		containerBuilder.AddSingleton(_manager);
		containerBuilder.AddSingleton(_logger);
		containerBuilder.AddSingleton(_editability);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<SysSettingsCommand>();
		_manager.FindOtherCodesWithName(default, default).ReturnsForAnyArgs(Array.Empty<string>());
		_manager.FindDefinitionBindings(default, default).ReturnsForAnyArgs(Array.Empty<SysSettingDefinitionBinding>());
		_manager.UpdateSysSettingDefinition(default).ReturnsForAnyArgs(Saved(1));
		_editability.Evaluate(default, default, default, default).ReturnsForAnyArgs(call =>
			new PackageEditability(PackageEditabilityCheck.IsEditable(call.ArgAt<string>(1), call.ArgAt<int>(2),
				call.ArgAt<string>(3)), string.Empty));
	}

	[TearDown]
	public override void TearDown() {
		_manager.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		_editability.ClearReceivedCalls();
		base.TearDown();
	}

	[Test]
	[Description("A call that gives none of name, description, is-cacheable and is-personal is refused as nothing-to-change before any request.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseNothingToChange_WhenNoPropertyIsGiven() {
		// Arrange
		UpdateSysSettingDefinitionArgs args = Args(dryRun: true);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(args);

		// Assert
		result.Success.Should().BeFalse(because: "an empty request is a caller mistake");
		result.Status.Should().Be(SysSettingDefinitionStatuses.NothingToChange,
			because: "the caller must learn that it passed no property to change");
		result.ErrorCategory.Should().Be(SysSettingErrorCategories.Validation, because: "it is refused by clio itself");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
	}

	[TestCase("")]
	[TestCase("   ")]
	[Description("A blank name is refused as invalid-name before any request.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseInvalidName_WhenNameIsBlank(string name) {
		// Arrange
		UpdateSysSettingDefinitionArgs args = Args(name: name);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(args);

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.InvalidName,
			because: "a setting cannot be left without a display name");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
	}

	[TestCase("Usr'Delivery")]
	[TestCase("1Delivery")]
	[TestCase("")]
	[Description("A missing or malformed code is refused as invalid-request before any request.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseInvalidCode_WhenCodeIsMalformed(string code) {
		// Arrange
		UpdateSysSettingDefinitionArgs args = Args(code: code, name: "Delivery");

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(args);

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.InvalidRequest,
			because: "a code that is not a Creatio identifier never reaches the environment");
		result.Error.Should().NotContain(code.Length > 0 ? code : "\u0000",
			because: "the caller's malformed text is not echoed into the error line");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
	}

	[Test]
	[Description("A key the tool does not know is refused as unknown-argument with the list of valid arguments.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseUnknownArgument_WhenOverflowBagHasUnknownKey() {
		// Arrange
		UpdateSysSettingDefinitionArgs args = Args(name: "Delivery", overflow: new() { ["type"] = "Text" });

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(args);

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.UnknownArgument,
			because: "a misspelled key must not be dropped silently");
		result.Cause.Should().Contain("'type'", because: "the caller must see which key was not understood")
			.And.Contain("environment-name, code, name, description, is-cacheable, is-personal, dry-run",
				because: "the caller must see what it can pass instead");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
	}

	[TestCase("value")]
	[TestCase("value-file-path")]
	[Description("A value or value file is refused as value-not-accepted before any request.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseValue_WhenValueOrValueFilePathIsGiven(string key) {
		// Arrange
		UpdateSysSettingDefinitionArgs args = Args(name: "Delivery", overflow: new() { [key] = "42" });

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(args);

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.ValueNotAccepted,
			because: "this tool never changes the value");
		result.RecoveryAction.Should().Contain("update-sys-setting", because: "the refusal names the tool for the value");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSetting(default, default, default);
	}

	[Test]
	[Description("A code no setting has is answered not-found naming the environment, and nothing is written.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnNotFound_WhenSettingIsMissing() {
		// Arrange
		_manager.GetSysSettingDefinition(Code).Returns((SysSettingDefinitionSnapshot)null);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.NotFound, because: "no setting has the code");
		result.Error.Should().Be($"Sys-setting '{Code}' was not found on environment '{Environment}'. Nothing was changed.",
			because: "the error names the code and the environment it looked in");
		result.ErrorCategory.Should().Be(SysSettingErrorCategories.NotFound,
			because: "every sys-setting tool reports an unknown code with the NotFound category");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("A different value type is refused with its own status, and nothing is written.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseValueTypeChange_WhenTypeDiffers() {
		// Arrange
		ArrangeDefinition(Snapshot(type: "Integer"));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(overflow: new() { ["value-type-name"] = "Text" }));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.ValueTypeChangeNotSupported,
			because: "a type change loses the stored values, so it is refused even when it is the only thing asked");
		result.Id.Should().Be(SettingId, because: "a refusal after the read identifies the setting");
		result.Before.ValueTypeName.Should().Be("Integer", because: "the refusal shows the stored definition");
		result.RecoveryAction.Should().Contain("create-sys-setting", because: "the refusal names the alternative");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[TestCase("Float", "Decimal")]
	[TestCase("Money", "Currency")]
	[TestCase("Text", "text")]
	[Description("A value type equal to the stored one after alias normalization is ignored, and the requested change proceeds.")]
	public void TryUpdateSysSettingDefinition_ShouldIgnoreValueTypeName_WhenEqualAfterAliasNormalization(
		string stored, string requested) {
		// Arrange
		ArrangeDefinition(Snapshot(type: stored), Snapshot(type: stored, name: "Delivery"));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(name: "Delivery", overflow: new() { ["value-type-name"] = requested }));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated,
			because: "a caller that echoes the type it read is not asking to change it");
		_manager.Received(1).UpdateSysSettingDefinition(Arg.Is<SysSettingDefinitionWrite>(write =>
			write.ValueTypeName == stored));
	}

	[Test]
	[Description("A new code that differs from the stored one only by case is refused as a code change.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseCodeChange_WhenNewCodeDiffersOnlyByCase() {
		// Arrange
		ArrangeDefinition(Snapshot());

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(name: "Delivery", overflow: new() { ["new-code"] = "USRDELIVERYMODE" }));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.CodeChangeNotSupported,
			because: "a case change is a code change: rights and readers refer to the code text");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[TestCase("reference-schema-name", "Account", SysSettingDefinitionStatuses.ReferenceSchemaChangeNotSupported)]
	[TestCase("is-ssp-available", true, SysSettingDefinitionStatuses.SspFlagNotSupported)]
	[TestCase("is-ssp-available", "yes", SysSettingDefinitionStatuses.SspFlagNotSupported)]
	[Description("A different Lookup schema or portal flag is refused with its own status, and nothing is written.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuse_WhenReferenceSchemaOrSspDiffersFromStored(string key, object value,
		string expectedStatus) {
		// Arrange
		ArrangeDefinition(Snapshot(type: "Lookup", referenceSchemaUId: ContactSchemaUId, referenceSchemaName: "Contact"));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(name: "Delivery", overflow: new() { [key] = value }));

		// Assert
		result.Status.Should().Be(expectedStatus, because: "each refused property has its own status");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("A Lookup schema and portal flag equal to the stored ones are ignored, the schema compared ignoring case.")]
	public void TryUpdateSysSettingDefinition_ShouldIgnoreReferenceSchemaAndSsp_WhenEqualToStored() {
		// Arrange
		SysSettingDefinitionSnapshot before = Snapshot(type: "Lookup", referenceSchemaUId: ContactSchemaUId,
			referenceSchemaName: "Contact");
		ArrangeDefinition(before, before with { Name = "Delivery" });

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery",
			overflow: new() { ["reference-schema-name"] = "contact", ["is-ssp-available"] = false }));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated,
			because: "echoing the stored schema and flag is not a request to change them");
	}

	[TestCase("Binary")]
	[TestCase("LongText")]
	[TestCase("MaxSizeText")]
	[TestCase("SecureText")]
	[TestCase("Date")]
	[TestCase("Time")]
	[TestCase("DateTime")]
	[Description("Turning caching on for a type Creatio does not cache is refused, and nothing is written.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseCacheableTrue_WhenTypeIsNotCacheable(string type) {
		// Arrange
		ArrangeDefinition(Snapshot(type: type, cacheable: false));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(cacheable: true));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.CacheableNotAllowedForType,
			because: "the system settings card does not allow caching this type");
		result.Error.Should().Contain($"of type {type}", because: "the error names the type");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("is-cacheable true on a Date setting that is already cached is no change, with the cacheable-type warning.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnNoChangeWithWarning_WhenCacheableTrueEqualsStoredTrue_OnDateSetting() {
		// Arrange
		ArrangeDefinition(Snapshot(type: "Date", cacheable: true));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(cacheable: true));

		// Assert
		result.Success.Should().BeTrue(because: "a setting clio created cached is not an error to repeat");
		result.Status.Should().Be(SysSettingDefinitionStatuses.NoChange, because: "the flag already has the value");
		result.Warnings.Select(warning => warning.Kind).Should().Equal([SysSettingDefinitionWarningKinds.CacheableType],
			because: "the caller is told that caching has no effect for this type");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("Turning caching off is allowed for a type Creatio does not cache.")]
	public void TryUpdateSysSettingDefinition_ShouldAllowCacheableFalse_WhenTypeIsNotCacheable() {
		// Arrange
		ArrangeDefinition(Snapshot(type: "SecureText", cacheable: true), Snapshot(type: "SecureText", cacheable: false));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(cacheable: false));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: "false matches what the card allows");
		_manager.Received(1).UpdateSysSettingDefinition(Arg.Is<SysSettingDefinitionWrite>(write => !write.IsCacheable));
	}

	[Test]
	[Description("A rename of a Date setting that is cached keeps it cached, because the flag was not asked about.")]
	public void TryUpdateSysSettingDefinition_ShouldPreserveStoredCacheableTrue_WhenOnlyNameChanges_OnDateSetting() {
		// Arrange
		ArrangeDefinition(Snapshot(type: "Date", cacheable: true), Snapshot(type: "Date", cacheable: true, name: "Start"));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Start"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: "a rename is allowed on any type");
		_manager.Received(1).UpdateSysSettingDefinition(Arg.Is<SysSettingDefinitionWrite>(write => write.IsCacheable));
	}

	[Test]
	[Description("When every given property already has the requested value, the answer is no-change and nothing is written.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnNoChange_WhenEveryGivenPropertyIsEqual() {
		// Arrange
		ArrangeDefinition(Snapshot());

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(name: "Delivery mode", description: "", cacheable: true, personal: false));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.NoChange, because: "nothing differs");
		result.Changed.Should().BeEmpty(because: "no property differs");
		result.After.Should().Be(result.Before, because: "the definition is the stored one");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[TestCase("name")]
	[TestCase("description")]
	[TestCase("is-cacheable")]
	[TestCase("is-personal")]
	[Description("Only the requested property differs in the write; every other field is the stored one.")]
	public void TryUpdateSysSettingDefinition_ShouldMergeOnlyTheProperty_WhenOnePropertyIsGiven(string property) {
		// Arrange
		SysSettingDefinitionSnapshot before = Snapshot(description: "Old");
		UpdateSysSettingDefinitionArgs args = property switch {
			"name" => Args(name: "New name"),
			"description" => Args(description: "New description"),
			"is-cacheable" => Args(cacheable: false),
			_ => Args(personal: true)
		};
		SysSettingDefinitionWrite expected = new(SettingId, Code, args.Name ?? before.Name,
			args.Description ?? before.Description, before.ValueTypeName, Guid.Empty, args.IsCacheable ?? true,
			args.IsPersonal ?? false, false);
		ArrangeDefinition(before, before with {
			Name = expected.Name, Description = expected.Description, IsCacheable = expected.IsCacheable,
			IsPersonal = expected.IsPersonal
		});

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(args);

		// Assert
		result.Changed.Should().Equal([property], because: "only the requested property changed");
		_manager.Received(1).UpdateSysSettingDefinition(expected);
	}

	[Test]
	[Description("The write sends the stored code, value type, Lookup schema and portal flag, whatever case the request used for the code.")]
	public void TryUpdateSysSettingDefinition_ShouldSendStoredCodeTypeReferenceAndSsp_WhenWriting() {
		// Arrange
		SysSettingDefinitionSnapshot before = Snapshot(type: "Lookup", referenceSchemaUId: ContactSchemaUId,
			referenceSchemaName: "Contact", ssp: true);
		ArrangeDefinition(before, before with { Name = "Delivery" });

		// Act
		_command.TryUpdateSysSettingDefinition(Args(code: "usrdeliverymode", name: "Delivery"));

		// Assert
		_manager.Received(1).UpdateSysSettingDefinition(Arg.Is<SysSettingDefinitionWrite>(write =>
			write.Code == Code && write.ValueTypeName == "Lookup" && write.ReferenceSchemaUId == ContactSchemaUId
			&& write.IsSSPAvailable));
		_manager.Received().GetSysSettingDefinition(Code);
	}

	[Test]
	[Description("An empty description clears the stored one.")]
	public void TryUpdateSysSettingDefinition_ShouldClearDescription_WhenEmptyStringIsGiven() {
		// Arrange
		ArrangeDefinition(Snapshot(description: "Old"), Snapshot(description: ""));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(description: ""));

		// Assert
		result.Changed.Should().Equal(["description"], because: "an empty string is a request to clear it");
		_manager.Received(1).UpdateSysSettingDefinition(Arg.Is<SysSettingDefinitionWrite>(write =>
			write.Description == string.Empty));
	}

	[Test]
	[Description("A successful definition change never writes a value.")]
	public void TryUpdateSysSettingDefinition_ShouldNotPostAValue_WhenWriting() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));

		// Act
		_command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSetting(default, default, default);
		_manager.DidNotReceiveWithAnyArgs().CreateSysSettingIfNotExists(default, default, default);
	}

	[Test]
	[Description("A dry run returns the merged definition and the facts, and writes nothing.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnPreview_WhenDryRun() {
		// Arrange
		ArrangeDefinition(Snapshot());

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(name: "Default delivery mode", dryRun: true));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Preview, because: "a dry run writes nothing");
		result.After.Name.Should().Be("Default delivery mode", because: "the preview shows the merged definition");
		result.PackageBindings.Should().BeEmpty(because: "the preview carries the facts");
		result.DuplicateNameCodes.Should().BeEmpty(because: "the preview carries the facts");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("A dry run whose properties all equal the stored ones answers no-change, scans nothing and writes nothing.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnNoChange_WhenDryRunAndEveryGivenPropertyIsEqual() {
		// Arrange
		ArrangeDefinition(Snapshot());

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(name: "Delivery mode", dryRun: true));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.NoChange,
			because: "the contract answers no-change when nothing differs, preview or not");
		result.Changed.Should().BeEmpty(because: "no property differs");
		_manager.DidNotReceiveWithAnyArgs().FindDefinitionBindings(default, default);
		_manager.DidNotReceiveWithAnyArgs().FindOtherCodesWithName(default, default);
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("rowsAffected 0 for a setting that is gone after the write is answered not-found.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnNotFound_WhenRowsAffectedIsZeroAndSettingIsGone() {
		// Arrange
		ArrangeDefinition(Snapshot(), (SysSettingDefinitionSnapshot)null);
		_manager.UpdateSysSettingDefinition(default).ReturnsForAnyArgs(Saved(0));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.NotFound,
			because: "the setting was deleted between the read and the write");
		result.Before.Should().NotBeNull(because: "the caller sees what the setting was");
	}

	[Test]
	[Description("rowsAffected 0 for a setting that still exists is answered failed, as a provider failure, with before and the re-read definition.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnFailed_WhenRowsAffectedIsZeroAndSettingStillExists() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot());
		_manager.UpdateSysSettingDefinition(default).ReturnsForAnyArgs(Saved(0));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Success.Should().BeFalse(because: "success:true with no saved row is not a save");
		result.Status.Should().Be(SysSettingDefinitionStatuses.Failed, because: "the environment did not save it");
		result.ErrorCategory.Should().Be(SysSettingErrorCategories.ProviderFailure,
			because: "the environment answered but did not apply the change");
		result.After.Should().Be(result.Before, because: "the re-read shows the definition is unchanged");
	}

	[Test]
	[Description("success:false from the platform is a provider failure.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnFailed_WhenPlatformAnswersSuccessFalse() {
		// Arrange
		ArrangeDefinition(Snapshot());
		_manager.UpdateSysSettingDefinition(default).ReturnsForAnyArgs(
			new SysSettingsManager.UpdateSysSettingDefinitionResponse(
				new SysSettingsManager.ResponseStatus("Error", "Name is too long", []), 0, false));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Failed, because: "the platform refused the save");
		result.Error.Should().Contain("Name is too long", because: "the platform's own message reaches the caller");
		result.ErrorCategory.Should().Be(SysSettingErrorCategories.ProviderFailure,
			because: "the platform's own answer is the diagnosis");
		result.CorrelationId.Should().NotBeNullOrWhiteSpace(because: "every failure carries the ID of its log line");
	}

	[Test]
	[Description("A requested property that reads back differently after rowsAffected 1 is read-back-mismatch.")]
	public void TryUpdateSysSettingDefinition_ShouldReportReadBackMismatch_WhenPropertyDiffersAfterWrite() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Something else"));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Success.Should().BeFalse(because: "the requested name did not land");
		result.Status.Should().Be(SysSettingDefinitionStatuses.ReadBackMismatch, because: "the read-back differs");
		result.After.Name.Should().Be("Something else", because: "the caller sees what was read back");
	}

	[Test]
	[Description("A property the caller did not ask for that reads back differently does not fail the change.")]
	public void TryUpdateSysSettingDefinition_ShouldIgnoreUnrequestedProperty_WhenItReadsBackDifferently() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Fallback culture text", personal: true));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(personal: true));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated,
			because: "a name read in another culture must not fail a flag change");
	}

	[Test]
	[Description("Equal value rows before and after give value-unchanged true, also when they come back in another order.")]
	public void TryUpdateSysSettingDefinition_ShouldReportValueUnchanged_WhenSameRowsComeBackInAnotherOrder() {
		// Arrange
		SysSettingValueRowSnapshot first = Row(AllEmployees);
		SysSettingValueRowSnapshot second = Row(Guid.NewGuid());
		ArrangeDefinition(Snapshot(rows: [first, second]), Snapshot(name: "Delivery", rows: [second, first]));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.ValueUnchanged.Should().BeTrue(because: "the value-row read has no ordering");
		result.Warnings.Should().NotContain(warning => warning.Kind == SysSettingDefinitionWarningKinds.ValueRowsChanged,
			because: "no row changed");
	}

	[Test]
	[Description("A value row whose ModifiedOn moved during the call gives value-unchanged false and the value-rows-changed warning; the status stays updated.")]
	public void TryUpdateSysSettingDefinition_ShouldWarnValueRowsChanged_WhenModifiedOnDiffers() {
		// Arrange
		SysSettingValueRowSnapshot row = Row(AllEmployees);
		ArrangeDefinition(Snapshot(rows: [row]),
			Snapshot(name: "Delivery", rows: [row with { ModifiedOn = ModifiedOn.AddSeconds(1) }]));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: "the definition was written as asked");
		result.ValueUnchanged.Should().BeFalse(because: "a value row was written during the call");
		result.Warnings.Should().Contain(warning => warning.Kind == SysSettingDefinitionWarningKinds.ValueRowsChanged,
			because: "the caller learns that someone else changed the value");
	}

	[Test]
	[Description("A caching change adds the cache-reload warning, and a name change the name-culture warning.")]
	public void TryUpdateSysSettingDefinition_ShouldWarnCacheReloadAndNameCulture_WhenTheyChange() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery", cacheable: false));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(name: "Delivery", cacheable: false));

		// Assert
		result.Warnings.Select(warning => warning.Kind).Should().Equal(
			[SysSettingDefinitionWarningKinds.NameCulture, SysSettingDefinitionWarningKinds.CacheReload],
			because: "the name is written in one culture and the cached value is reloaded");
	}

	[TestCase(true, "a user's own value wins")]
	[TestCase(false, "a role value set later can override")]
	[Description("A personal-flag change with user or role values adds the personal-precedence warning with the count and the new precedence.")]
	public void TryUpdateSysSettingDefinition_ShouldWarnPersonalPrecedence_WhenFlagChangesAndUserOrRoleRowsExist(
		bool personal, string expectedRule) {
		// Arrange
		SysSettingValueRowSnapshot[] rows = [Row(AllEmployees), Row(Guid.NewGuid()), Row(Guid.NewGuid())];
		ArrangeDefinition(Snapshot(personal: !personal, rows: rows), Snapshot(personal: personal, rows: rows));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(personal: personal));

		// Assert
		result.UserOrRoleValueCount.Should().Be(2, because: "the All employees row is not a user or role value");
		result.Warnings.Single(warning => warning.Kind == SysSettingDefinitionWarningKinds.PersonalPrecedence)
			.Message.Should().StartWith("2 value(s)", because: "the warning carries the count")
			.And.Contain(expectedRule, because: "the warning says which value wins now");
	}

	[Test]
	[Description("Other settings with the same name are reported in duplicate-name-codes with a duplicate-name warning; the change is not refused.")]
	public void TryUpdateSysSettingDefinition_ShouldReportDuplicateNameCodes_WhenOtherSettingsHaveTheName() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Publisher"));
		_manager.FindOtherCodesWithName("Publisher", SettingId).Returns(["Maintainer"]);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Publisher"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: "a duplicate name is reported, not refused");
		result.DuplicateNameCodes.Should().Equal(["Maintainer"], because: "the caller sees which settings share it");
		result.Warnings.Should().Contain(warning => warning.Kind == SysSettingDefinitionWarningKinds.DuplicateName,
			because: "a binding that matches by name could pick the wrong setting");
	}

	[Test]
	[Description("Package bindings are listed with editable false for an installed package or another maintainer, and each adds a package-binding-stale warning.")]
	public void TryUpdateSysSettingDefinition_ShouldListBindingsWithEditability_WhenPackagesShipTheDefinition() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));
		_manager.FindDefinitionBindings(SettingId, Code).Returns([
			new SysSettingDefinitionBinding("UsrDelivery", "SysSettings_UsrDeliveryMode", "Customer", 0, false),
			new SysSettingDefinitionBinding("Installed", "SysSettings_Installed", "Customer", 1, false),
			new SysSettingDefinitionBinding("Foreign", "SysSettings_Foreign", "Creatio", 0, true)
		]);
		_editability.ReadSystemMaintainer().Returns("Customer");

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.PackageBindings.Should().Equal([
				new SysSettingBindingView("UsrDelivery", "SysSettings_UsrDeliveryMode", true, false),
				new SysSettingBindingView("Installed", "SysSettings_Installed", false, false),
				new SysSettingBindingView("Foreign", "SysSettings_Foreign", false, true)
			], because: "a package can be changed only when it is developed here by this environment's maintainer");
		result.Warnings.Where(warning => warning.Kind == SysSettingDefinitionWarningKinds.PackageBindingStale)
			.Should().HaveCount(3, because: "every binding ships the old properties");
	}

	[Test]
	[Description("A failed binding scan leaves package-bindings null with the bindings-not-checked warning, and the change still succeeds.")]
	public void TryUpdateSysSettingDefinition_ShouldStillSucceed_WhenBindingScanFails() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));
		_manager.FindDefinitionBindings(default, default).ThrowsForAnyArgs(
			new HttpRequestException("scan", new SocketException((int)SocketError.TimedOut)));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated,
			because: "the binding list is a fact for the caller, not a precondition");
		result.PackageBindings.Should().BeNull(because: "unknown is not the same as none");
		result.Warnings.Should().Contain(warning => warning.Kind == SysSettingDefinitionWarningKinds.BindingsNotChecked,
			because: "the caller learns the bindings were not checked");
	}

	[Test]
	[Description("A transport failure is classified into the shared envelope, and the log line carries the same correlation ID.")]
	public void TryUpdateSysSettingDefinition_ShouldClassifyWithCorrelationId_WhenTransportFails() {
		// Arrange
		_manager.GetSysSettingDefinition(default).ThrowsForAnyArgs(
			new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Failed, because: "the call did not complete");
		result.ErrorCategory.Should().Be(SysSettingErrorCategories.Network, because: "the environment was not reached");
		result.Cause.Should().NotBeNullOrWhiteSpace(because: "the envelope names the cause");
		result.RecoveryAction.Should().NotBeNullOrWhiteSpace(because: "the envelope names the next step");
		_logger.Received().WriteError(Arg.Is<string>(line => line.Contains(result.CorrelationId)));
	}

	[Test]
	[Description("A refusal writes one log line that carries the correlation ID of the result.")]
	public void TryUpdateSysSettingDefinition_ShouldLogTheResultCorrelationId_WhenRefused() {
		// Arrange
		ArrangeDefinition(Snapshot(type: "Integer"));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(overflow: new() { ["value-type-name"] = "Text" }));

		// Assert
		result.CorrelationId.Should().NotBeNullOrWhiteSpace(because: "the refusal carries the ID its log line repeats");
		_logger.Received(1).WriteError(Arg.Is<string>(line => line.Contains(result.CorrelationId)));
	}

	[Test]
	[Description("get-sys-setting returns the definition fields with the value, and keeps the SecureText mask on the value.")]
	public void TryGetSysSetting_ShouldReturnDefinitionFieldsAndKeepMask_WhenSettingIsSecureText() {
		// Arrange
		_manager.GetAllUsersDefaultWithType(Code).Returns(("secret", "SecureText"));
		_manager.GetSysSettingDefinitionWithoutValueRows(Code)
			.Returns(Snapshot(type: "SecureText", cacheable: false, description: "Token"));

		// Act
		SysSettingGetResult result = _command.TryGetSysSetting(new GetSysSettingArgs(Environment, Code));

		// Assert
		result.Value.Should().Be("***", because: "the definition fields do not weaken the SecureText mask");
		result.Id.Should().Be(SettingId, because: "the Id identifies the setting");
		result.Name.Should().Be("Delivery mode", because: "the name is part of the definition");
		result.Description.Should().Be("Token", because: "the description is part of the definition");
		result.ValueTypeName.Should().Be("SecureText", because: "the type is part of the definition");
		result.IsCacheable.Should().BeFalse(because: "the flags are part of the definition");
		result.IsPersonal.Should().BeFalse(because: "the flags are part of the definition");
		result.IsSSPAvailable.Should().BeFalse(because: "the flags are part of the definition");
	}

	[Test]
	[Description("ENG-108501 S5: get-sys-setting for an unknown code answers NotFound with no definition fields.")]
	public void TryGetSysSetting_ShouldReturnNotFound_WhenCodeIsUnknown() {
		// Arrange
		_manager.GetAllUsersDefaultWithType("UsrNoSuch").Returns(((string)null, (string)null));

		// Act
		SysSettingGetResult result = _command.TryGetSysSetting(new GetSysSettingArgs(Environment, "UsrNoSuch"));

		// Assert
		result.Success.Should().BeFalse(because: "no setting has the code");
		result.ErrorCategory.Should().Be(SysSettingErrorCategories.NotFound,
			because: "the category tells an agent the code is wrong, not the environment");
		result.Cause.Should().Be(SysSettingFailureTexts.DefinitionNotFoundCause,
			because: "the cause is the same one update-sys-setting-definition gives for an unknown code");
		result.Id.Should().BeNull(because: "there is no definition to report");
		result.Name.Should().BeNull(because: "there is no definition to report");
	}

	[Test]
	[Description("get-sys-setting reads the definition without its value rows: a personal setting can hold a value row per user, and the get reports the definition only.")]
	public void TryGetSysSetting_ShouldReadTheDefinitionWithoutValueRows_WhenReportingTheDefinition() {
		// Arrange
		_manager.GetAllUsersDefaultWithType(Code).Returns(("Courier", "Text"));
		_manager.GetSysSettingDefinitionWithoutValueRows(Code).Returns(Snapshot());

		// Act
		SysSettingGetResult result = _command.TryGetSysSetting(new GetSysSettingArgs(Environment, Code));

		// Assert
		result.Id.Should().Be(SettingId, because: "the definition fields come from the read without value rows");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
	}

	[Test]
	[Description("The quiet probe read does not read the definition.")]
	public void TryGetSysSettingQuietly_ShouldNotReadDefinition_WhenProbing() {
		// Arrange
		_manager.GetAllUsersDefaultWithType(Code).Returns(("1", "Integer"));

		// Act
		_command.TryGetSysSettingQuietly(new GetSysSettingArgs(Environment, Code));

		// Assert
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinitionWithoutValueRows(default);
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
	}

	[Test]
	[Description("A Lookup target that reads back differently after rowsAffected 1 is read-back-mismatch, although the caller only asked for a rename.")]
	public void TryUpdateSysSettingDefinition_ShouldReportReadBackMismatch_WhenPreservedLookupTargetDiffersAfterWrite() {
		// Arrange
		ArrangeDefinition(Snapshot(type: "Lookup", referenceSchemaUId: ContactSchemaUId, referenceSchemaName: "Contact"),
			Snapshot(type: "Lookup", name: "Delivery"));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.ReadBackMismatch,
			because: "the write promises to keep the Lookup target, so a lost one is a failure even unasked");
		result.Cause.Should().Be(SysSettingFailureTexts.ReadBackMismatchCause, because: "the setting was read back");
	}

	[TestCase("value-type-name")]
	[TestCase("is-ssp-available")]
	[Description("A value type or portal flag that reads back differently after rowsAffected 1 is read-back-mismatch.")]
	public void TryUpdateSysSettingDefinition_ShouldReportReadBackMismatch_WhenPreservedFieldDiffersAfterWrite(string field) {
		// Arrange
		SysSettingDefinitionSnapshot readBack = field == "value-type-name"
			? Snapshot(type: "MediumText", name: "Delivery")
			: Snapshot(name: "Delivery", ssp: true);
		ArrangeDefinition(Snapshot(), readBack);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.ReadBackMismatch,
			because: $"{field} is sent back unchanged, so a different read-back means the write did not keep it");
	}

	[Test]
	[Description("A read-back that finds no setting after rowsAffected 1 is read-back-mismatch with the missing cause.")]
	public void TryUpdateSysSettingDefinition_ShouldReportReadBackMissing_WhenSettingIsGoneAfterWrite() {
		// Arrange
		ArrangeDefinition(Snapshot(), (SysSettingDefinitionSnapshot)null);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.ReadBackMismatch, because: "the save was confirmed");
		result.Cause.Should().Be(SysSettingFailureTexts.ReadBackMissingCause,
			because: "the cause says the setting could not be read back, not that it differs");
	}

	[Test]
	[Description("A read-back that throws after rowsAffected 1 says the change was saved; it is not reported as an ordinary failure.")]
	public void TryUpdateSysSettingDefinition_ShouldSaySaved_WhenReadBackThrowsAfterWrite() {
		// Arrange
		_manager.GetSysSettingDefinition(default).ReturnsForAnyArgs(
			_ => Snapshot(),
			_ => Snapshot(),
			_ => throw new HttpRequestException("reset", new SocketException((int)SocketError.ConnectionReset)));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.ReadBackMismatch,
			because: "the environment confirmed the save, so failed would send the caller into a needless retry");
		result.Error.Should().StartWith($"The change to sys-setting '{Code}' was saved",
			because: "the caller must learn the change landed");
		result.RecoveryAction.Should().Be(SysSettingFailureTexts.ReadBackFailedRecovery,
			because: "the next step is to confirm the change, not to repeat it blindly");
		_manager.Received(1).UpdateSysSettingDefinition(Arg.Any<SysSettingDefinitionWrite>());
	}

	[Test]
	[Description("A write request that throws is failed, and the recovery says the change may have been saved.")]
	public void TryUpdateSysSettingDefinition_ShouldSayTheChangeMayBeSaved_WhenWriteThrows() {
		// Arrange
		ArrangeDefinition(Snapshot());
		_manager.UpdateSysSettingDefinition(default).ThrowsForAnyArgs(
			new HttpRequestException("timeout", new SocketException((int)SocketError.TimedOut)));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Failed, because: "the write got no answer");
		result.ErrorCategory.Should().Be(SysSettingErrorCategories.Network, because: "the transport failed");
		result.RecoveryAction.Should().EndWith(SysSettingFailureTexts.DefinitionWriteUnconfirmedRecovery,
			because: "a request that failed in flight may have been saved, so the caller must read before retrying");
		result.Before.Should().NotBeNull(because: "the caller still sees what was stored before");
	}

	[Test]
	[Description("A saved-row count other than 0 or 1 is failed with the unexpected-rows cause.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnFailed_WhenRowsAffectedIsUnexpected() {
		// Arrange
		ArrangeDefinition(Snapshot());
		_manager.UpdateSysSettingDefinition(default).ReturnsForAnyArgs(Saved(2));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Failed, because: "one setting saves one row");
		result.Cause.Should().Be(SysSettingFailureTexts.DefinitionUnexpectedRowsCause,
			because: "the cause names the unexpected count");
	}

	[Test]
	[Description("A definition that changed between the first read and the write is refused as failed, and nothing is written.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuseTheWrite_WhenDefinitionChangedDuringTheCall() {
		// Arrange
		_manager.GetSysSettingDefinition(default).ReturnsForAnyArgs(Snapshot(), Snapshot(ssp: true));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Failed,
			because: "writing now would send the old portal flag back and undo the other change");
		result.Cause.Should().Be(SysSettingFailureTexts.DefinitionChangedConcurrentlyCause,
			because: "the cause names the concurrent change");
		result.After.IsSSPAvailable.Should().BeTrue(because: "after shows the definition as it is now");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("A setting deleted between the first read and the write is not-found, and nothing is written.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnNotFound_WhenSettingIsDeletedBeforeTheWrite() {
		// Arrange
		_manager.GetSysSettingDefinition(default).ReturnsForAnyArgs(Snapshot(), (SysSettingDefinitionSnapshot)null);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.NotFound, because: "the setting is gone");
		result.Cause.Should().Be(SysSettingFailureTexts.DefinitionDeletedCause, because: "it existed when first read");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("Turning caching on for a type Creatio caches is written; the non-cacheable rule does not reach it.")]
	public void TryUpdateSysSettingDefinition_ShouldTurnCachingOn_WhenTypeIsCacheable() {
		// Arrange
		ArrangeDefinition(Snapshot(type: "Integer", cacheable: false), Snapshot(type: "Integer", cacheable: true));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(cacheable: true));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: "Integer settings can be cached");
		_manager.Received(1).UpdateSysSettingDefinition(Arg.Is<SysSettingDefinitionWrite>(write => write.IsCacheable));
	}

	[Test]
	[Description("A stored name that is blank in the user's culture is refused before a flag-only write sends it back.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuse_WhenStoredNameIsBlankAndNoNameIsGiven() {
		// Arrange
		ArrangeDefinition(Snapshot(name: string.Empty));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(personal: true));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.InvalidName,
			because: "every write sends the name back, and a blank one is never written");
		result.Cause.Should().Be(SysSettingFailureTexts.StoredNameBlankCause, because: "the stored name is the problem");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("A stored name that is blank in the user's culture does not refuse a request whose flags already have the requested values: nothing is written, so the answer is no-change.")]
	public void TryUpdateSysSettingDefinition_ShouldReturnNoChange_WhenStoredNameIsBlankAndEveryGivenFlagIsEqual() {
		// Arrange
		ArrangeDefinition(Snapshot(name: string.Empty));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(
			Args(cacheable: true, personal: false));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.NoChange,
			because: "an all-equal request answers no-change, and only a write would send the blank name back");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("A failed duplicate-name lookup leaves duplicate-name-codes null with the duplicate-name-not-checked warning, and the change still succeeds.")]
	public void TryUpdateSysSettingDefinition_ShouldStillSucceed_WhenDuplicateNameLookupFails() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));
		_manager.FindOtherCodesWithName(default, default).ThrowsForAnyArgs(
			new HttpRequestException("scan", new SocketException((int)SocketError.TimedOut)));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: "a duplicate name is a warning only");
		result.DuplicateNameCodes.Should().BeNull(because: "unknown is not the same as none");
		result.Warnings.Should().Contain(
			warning => warning.Kind == SysSettingDefinitionWarningKinds.DuplicateNameNotChecked,
			because: "the caller learns the names were not checked");
	}

	[Test]
	[Description("The duplicate-name lookup runs only when the name changes.")]
	public void TryUpdateSysSettingDefinition_ShouldNotLookForDuplicateNames_WhenNameDoesNotChange() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(personal: true));

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(personal: true));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated, because: "the flag change is valid");
		result.DuplicateNameCodes.Should().BeEmpty(because: "a kept name raises no new duplicate");
		_manager.DidNotReceiveWithAnyArgs().FindOtherCodesWithName(default, default);
	}

	[TestCaseSource(nameof(ClioDefects))]
	[Description("An exception in the binding scan that is not an environment failure fails the call before the write, including the InvalidOperationExceptions that are not SelectQuery's own answer.")]
	public void TryUpdateSysSettingDefinition_ShouldFailBeforeTheWrite_WhenBindingScanHasADefect(Exception defect) {
		// Arrange
		ArrangeDefinition(Snapshot());
		_manager.FindDefinitionBindings(default, default).ThrowsForAnyArgs(defect);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Failed,
			because: "a defect in clio is not hidden as an unchecked fact");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[TestCase(null, 0, "an unset Maintainer setting makes no package editable")]
	[TestCase("Customer", null, "an install type that could not be read is not treated as editable")]
	[Description("A binding's package is not editable when the Maintainer setting is unset or its install type is unknown.")]
	public void TryUpdateSysSettingDefinition_ShouldMarkBindingNotEditable_WhenEditabilityIsUnknown(
		string systemMaintainer, int? installType, string reason) {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));
		_manager.FindDefinitionBindings(SettingId, Code).Returns([
			new SysSettingDefinitionBinding("UsrDelivery", "SysSettings_UsrDeliveryMode", "Customer", installType, false)
		]);
		_editability.ReadSystemMaintainer().Returns(systemMaintainer);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.PackageBindings.Single().Editable.Should().BeFalse(because: reason);
		_editability.Received(1).Evaluate("UsrDelivery", "Customer",
			installType ?? PackageEditabilityCheck.UnknownInstallType, systemMaintainer);
	}

	[TestCaseSource(nameof(WrappedReadFailures))]
	[Description("A read failure the client wraps - an AggregateException, a non-JSON page, a provider verdict - leaves the bindings unchecked instead of failing the change.")]
	public void TryUpdateSysSettingDefinition_ShouldStillSucceed_WhenBindingScanFailsInAWrappedException(
		Exception failure) {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));
		_manager.FindDefinitionBindings(default, default).ThrowsForAnyArgs(failure);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated,
			because: "the client's synchronous waits wrap a transport failure, and it is still a failed read");
		result.Warnings.Should().Contain(warning => warning.Kind == SysSettingDefinitionWarningKinds.BindingsNotChecked,
			because: "the caller learns the bindings were not checked");
	}

	[TestCaseSource(nameof(WrappedReadFailures))]
	[Description("get-sys-setting keeps the value it read when the definition read fails in a wrapped exception.")]
	public void TryGetSysSetting_ShouldKeepTheValue_WhenDefinitionReadFailsInAWrappedException(Exception failure) {
		// Arrange
		_manager.GetAllUsersDefaultWithType(Code).Returns(("Courier", "Text"));
		_manager.GetSysSettingDefinitionWithoutValueRows(Code).Throws(failure);

		// Act
		SysSettingGetResult result = _command.TryGetSysSetting(new GetSysSettingArgs(Environment, Code));

		// Assert
		result.Success.Should().BeTrue(because: "the value was read, and only the definition fields are missing");
		result.Value.Should().Be("Courier", because: "the value is not dropped for a failed second read");
	}

	private static IEnumerable<TestCaseData> WrappedReadFailures() {
		yield return new TestCaseData(new AggregateException(
			new HttpRequestException("timeout", new SocketException((int)SocketError.TimedOut)))).SetName("{m}(aggregate)");
		yield return new TestCaseData(new AggregateException(new TaskCanceledException("timeout")))
			.SetName("{m}(aggregate-cancel)");
		yield return new TestCaseData(new NonJsonServiceResponseException(
			"SelectQuery returned an HTML page instead of JSON.")).SetName("{m}(non-json)");
		yield return new TestCaseData(new DataProviderFailureException("SelectQuery failed: denied"))
			.SetName("{m}(provider)");
		yield return new TestCaseData(new InvalidOperationException(
			SelectQueryHelper.FailureMessagePrefix + "Current user does not have permissions for SysPackage"))
			.SetName("{m}(select-query-refused)");
		yield return new TestCaseData(new AggregateException(new InvalidOperationException(
			SelectQueryHelper.FailureMessagePrefix + "Transaction was deadlocked"))).SetName("{m}(aggregate-select-query)");
	}

	private static IEnumerable<TestCaseData> ClioDefects() {
		yield return new TestCaseData(new NullReferenceException()).SetName("{m}(null-reference)");
		yield return new TestCaseData(new ObjectDisposedException("client")).SetName("{m}(disposed)");
		yield return new TestCaseData(new InvalidOperationException("Sequence contains no elements"))
			.SetName("{m}(invalid-operation)");
	}

	[TestCaseSource(nameof(WrappedReadFailures))]
	[Description("A failed read of the Maintainer setting keeps the bindings already found and reports none of them as editable.")]
	public void TryUpdateSysSettingDefinition_ShouldKeepBindingsAsNotEditable_WhenMaintainerReadFails(Exception failure) {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));
		_manager.FindDefinitionBindings(SettingId, Code).Returns([
			new SysSettingDefinitionBinding("UsrDelivery", "SysSettings_UsrDeliveryMode", "Customer", 0, false)
		]);
		_editability.ReadSystemMaintainer().Throws(failure);

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.Updated,
			because: "editability decides only how a binding is reported");
		result.PackageBindings.Should().Equal(
			[new SysSettingBindingView("UsrDelivery", "SysSettings_UsrDeliveryMode", false, false)],
			because: "the binding was found, and a package not known to be editable is not reported as editable");
		result.Warnings.Should().NotContain(warning => warning.Kind == SysSettingDefinitionWarningKinds.BindingsNotChecked,
			because: "the bindings were read; only their editability is unknown");
	}

	[Test]
	[Description("Each kind of binding gets its own package-binding-stale wording: re-create, report, check first, or report an unread one.")]
	public void TryUpdateSysSettingDefinition_ShouldWordEachStaleBindingWarning_WhenBindingsDifferInEditabilityOrVerification() {
		// Arrange
		ArrangeDefinition(Snapshot(), Snapshot(name: "Delivery"));
		_manager.FindDefinitionBindings(SettingId, Code).Returns([
			new SysSettingDefinitionBinding("Editable", "SysSettings_A", "Customer", 0, false),
			new SysSettingDefinitionBinding("Installed", "SysSettings_B", "Customer", 1, false),
			new SysSettingDefinitionBinding("Unread", "SysSettings_C", "Customer", 0, true),
			new SysSettingDefinitionBinding("UnreadInstalled", "SysSettings_D", "Customer", 1, true)
		]);
		_editability.ReadSystemMaintainer().Returns("Customer");

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(Args(name: "Delivery"));

		// Assert
		string[] messages = result.Warnings
			.Where(warning => warning.Kind == SysSettingDefinitionWarningKinds.PackageBindingStale)
			.Select(warning => warning.Message).ToArray();
		messages.Should().HaveCount(4, because: "every binding is reported");
		messages[0].Should().Contain("until it is created again", because: "an editable package can be fixed here");
		messages[1].Should().Contain("is not confirmed as editable on this environment",
				because: "an installed package keeps shipping the old properties")
			.And.Contain("report it rather than change it", because: "nobody should write into a package not developed here");
		messages[2].Should().Contain("may or may not ship this setting",
				because: "an unread binding may hold another setting's data")
			.And.Contain("read-data-binding-db",
				because: "an unread binding in an editable package is checked before it is created again");
		messages[3].Should().Contain("may or may not ship this setting",
				because: "this binding's data could not be read either")
			.And.Contain("report it rather than change it",
				because: "an unread binding in a package not editable here is reported, never re-created")
			.And.NotContain("create it again", because: "the warning must not invite a write into that package");
	}

	[Test]
	[Description("A code with a trailing newline is refused as invalid-request before any read.")]
	public void TryUpdateSysSettingDefinition_ShouldRefuse_WhenCodeEndsWithANewline() {
		// Arrange
		UpdateSysSettingDefinitionArgs args = Args(code: Code + "\n", name: "Delivery");

		// Act
		SysSettingDefinitionUpdateResult result = _command.TryUpdateSysSettingDefinition(args);

		// Assert
		result.Status.Should().Be(SysSettingDefinitionStatuses.InvalidRequest,
			because: "a line break in the code would split the error and log lines it is echoed into");
		_manager.DidNotReceiveWithAnyArgs().GetSysSettingDefinition(default);
	}

	[Test]
	[Description("The arguments the unknown-argument refusal lists are exactly the properties of the args record.")]
	public void DefinitionValidArguments_ShouldMatchTheArgsRecord_WhenComparedPropertyByProperty() {
		// Arrange
		string[] recordProperties = typeof(UpdateSysSettingDefinitionArgs).GetProperties()
			.Select(property => property.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false)
				.Cast<System.Text.Json.Serialization.JsonPropertyNameAttribute>().SingleOrDefault()?.Name)
			.Where(name => name is not null).ToArray();

		// Act
		string[] listed = SysSettingsCommand.DefinitionValidArguments.Split(", ");

		// Assert
		listed.Should().BeEquivalentTo(recordProperties,
			because: "an argument missing from either side becomes unknown-argument for callers that follow the message");
	}

	[Test]
	[Description("A value row's string form leaves the stored text out, because a SecureText row holds the secret there.")]
	public void SysSettingValueRowSnapshot_ToString_ShouldOmitTextValue_WhenRowHoldsASecret() {
		// Arrange
		SysSettingValueRowSnapshot row = new(Guid.NewGuid(), AllEmployees, true, "s3cret-token", 0, 0m, false,
			DateTime.MinValue, Guid.Empty, ModifiedOn);

		// Act
		string text = row.ToString();

		// Assert
		text.Should().NotContain("s3cret-token", because: "the stored secret must not reach a log line");
		text.Should().Contain(row.Id.ToString(), because: "the row stays identifiable");
	}

	[Test]
	[Description("get-sys-setting keeps the value when the definition read fails; only the definition fields are left out.")]
	public void TryGetSysSetting_ShouldKeepTheValue_WhenDefinitionReadFails() {
		// Arrange
		_manager.GetAllUsersDefaultWithType(Code).Returns(("Courier", "Text"));
		_manager.GetSysSettingDefinitionWithoutValueRows(Code).Throws(new DataProviderFailureException("SysSchema read denied"));

		// Act
		SysSettingGetResult result = _command.TryGetSysSetting(new GetSysSettingArgs(Environment, Code));

		// Assert
		result.Success.Should().BeTrue(because: "the value was read, as before the definition fields existed");
		result.Value.Should().Be("Courier", because: "the value is returned");
		result.Id.Should().BeNull(because: "the definition could not be read");
	}

	[TestCaseSource(nameof(ClioDefects))]
	[Description("get-sys-setting fails with a correlation ID when the definition read hits a defect in clio, so the defect is seen rather than hidden behind a value without its definition.")]
	public void TryGetSysSetting_ShouldFail_WhenDefinitionReadHasADefect(Exception defect) {
		// Arrange
		_manager.GetAllUsersDefaultWithType(Code).Returns(("Courier", "Text"));
		_manager.GetSysSettingDefinitionWithoutValueRows(Code).Throws(defect);

		// Act
		SysSettingGetResult result = _command.TryGetSysSetting(new GetSysSettingArgs(Environment, Code));

		// Assert
		result.Success.Should().BeFalse(because: "only an environment read failure keeps the value without the definition");
		result.Value.Should().BeEmpty(because: "a failed get carries no value");
		result.CorrelationId.Should().NotBeNullOrWhiteSpace(because: "the failure is reported with an ID the log line repeats");
	}

	//A write reads the definition three times: first, again just before the write, and back after it. The second
	//read repeats the first here; a test about a change between them arranges the reads itself.
	private void ArrangeDefinition(SysSettingDefinitionSnapshot first, params SysSettingDefinitionSnapshot[] next) =>
		_manager.GetSysSettingDefinition(default).ReturnsForAnyArgs(first, [first, .. next]);

	private static SysSettingsManager.UpdateSysSettingDefinitionResponse Saved(int rowsAffected) =>
		new(null, rowsAffected, true);

	private static UpdateSysSettingDefinitionArgs Args(string code = Code, string name = null,
		string description = null, bool? cacheable = null, bool? personal = null, bool? dryRun = null,
		Dictionary<string, object> overflow = null) =>
		new(Environment, code, name, description, cacheable, personal, dryRun) {
			ExtensionData = overflow?.ToDictionary(pair => pair.Key,
				pair => JsonSerializer.SerializeToElement(pair.Value))
		};

	private static SysSettingDefinitionSnapshot Snapshot(string type = "Text", bool cacheable = true,
		bool personal = false, string name = "Delivery mode", string description = "", bool ssp = false,
		Guid referenceSchemaUId = default, string referenceSchemaName = null,
		IReadOnlyList<SysSettingValueRowSnapshot> rows = null) =>
		new(SettingId, Code, name, description, type, referenceSchemaUId, referenceSchemaName, cacheable, personal,
			ssp, rows ?? [DefaultRow]);

	private static SysSettingValueRowSnapshot Row(Guid unitId) =>
		new(Guid.NewGuid(), unitId, unitId == AllEmployees, "Courier", 0, 0m, false, DateTime.MinValue, Guid.Empty,
			ModifiedOn);
}
