using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.AddonSchemaDesigner;
using Clio.Command.BusinessRules;
using Clio.Command.BusinessRules.Converters;
using Clio.Command.EntitySchemaDesigner;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class PageBusinessRuleServiceTests {
	[Test]
	[Category("Unit")]
	[Description("Orchestrates page business-rule creation through schema, attribute, element, converter, and add-on services.")]
	public void Create_Should_Create_Page_Rule_Through_Providers() {
		// Arrange
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		IPageBusinessRuleAttributeProvider attributeProvider = Substitute.For<IPageBusinessRuleAttributeProvider>();
		IPageBusinessRuleElementProvider elementProvider = Substitute.For<IPageBusinessRuleElementProvider>();
		IBusinessRuleAddonService addonService = Substitute.For<IBusinessRuleAddonService>();
		IBusinessRuleLookupReferenceValidator lookupReferenceValidator = Substitute.For<IBusinessRuleLookupReferenceValidator>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = new();
		BusinessRule rule = CreatePageRule();
		IReadOnlyList<BusinessRuleMetadataDto>? capturedMetadata = null;
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		attributeProvider.GetAttributes(bundle, packageUId, Arg.Any<IDictionary<string, string>?>()).Returns(new Dictionary<string, BusinessRuleAttributeDescriptor> {
			["PDS_Text"] = new("PDS_Text", "Text", null)
		});
		elementProvider.GetElementNames(bundle).Returns(new HashSet<string>(StringComparer.Ordinal) {
			"Input_One"
		});
		addonService.AppendRule(
				Arg.Any<AddonGetRequestDto>(),
				rule,
				Arg.Do<IReadOnlyList<BusinessRuleMetadataDto>>(metadata => capturedMetadata = metadata))
			.Returns(new BusinessRuleCreateResult("BusinessRule_1234567"));
		PageBusinessRuleService service = new(
			packageResolver,
			schemaProvider,
			attributeProvider,
			elementProvider,
			addonService,
			new PageBusinessRuleValidator(new BusinessRuleValidator(lookupReferenceValidator)),
			Substitute.For<ISysSettingConditionOperandResolver>());

		// Act
		BusinessRuleCreateResult result = service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		result.RuleName.Should().Be("BusinessRule_1234567",
			because: "the service should return the add-on service result after successful creation");
		addonService.Received(1).AppendRule(
			Arg.Is<AddonGetRequestDto>(request =>
				request.AddonName == "BusinessRule"
				// The page is sent as the PARENT so the add-on resolves in the requested writable
				// package; the target is an unresolvable placeholder, not the page's committed uId.
				&& request.TargetParentSchemaUId == Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb")
				&& request.TargetSchemaUId != Guid.Empty
				&& request.TargetSchemaUId != Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb")
				&& request.TargetPackageUId == packageUId
				&& request.TargetSchemaManagerName == "ClientUnitSchemaManager"
				&& request.UseFullHierarchy),
			rule,
			Arg.Any<IReadOnlyList<BusinessRuleMetadataDto>>());
		capturedMetadata.Should().NotBeNull(
			because: "the service should convert the validated page rule before saving the add-on");
		capturedMetadata!.Should().ContainSingle(
			because: "page business-rule creation should still emit one saved metadata rule");
		capturedMetadata[0].Cases.Single().Actions.Single().TypeName.Should().Be(BusinessRuleConstants.BusinessRuleShowElementTypeName,
			because: "page show-element actions should still be converted into the Creatio show element action type");
		lookupReferenceValidator.Received(1).Validate(
			rule,
			Arg.Any<IReadOnlyDictionary<string, BusinessRuleAttributeDescriptor>>());
	}

	[Test]
	[Category("Unit")]
	[Description("Hands the attributes the provider rejected, with their reasons, to the page validator, so a rejected attribute is explained in the error.")]
	public void Create_Should_Pass_Rejected_Attributes_To_Validator() {
		// Arrange
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		IPageBusinessRuleAttributeProvider attributeProvider = Substitute.For<IPageBusinessRuleAttributeProvider>();
		IPageBusinessRuleValidator validator = Substitute.For<IPageBusinessRuleValidator>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = new();
		BusinessRule rule = CreatePageRule();
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		attributeProvider
			.GetAttributes(bundle, packageUId, Arg.Do<IDictionary<string, string>?>(rejected => rejected!["UsrFlag"] = "virtual"))
			.Returns(new Dictionary<string, BusinessRuleAttributeDescriptor>());
		validator
			.When(v => v.Validate(
				Arg.Any<BusinessRule>(),
				Arg.Any<IReadOnlyDictionary<string, BusinessRuleAttributeDescriptor>>(),
				Arg.Any<IReadOnlySet<string>>(),
				Arg.Any<IReadOnlyDictionary<string, SysSettingOperandDescriptor>?>(),
				Arg.Any<IReadOnlyDictionary<string, string>?>()))
			.Do(_ => throw new ArgumentException("rejected"));
		PageBusinessRuleService service = new(
			packageResolver,
			schemaProvider,
			attributeProvider,
			Substitute.For<IPageBusinessRuleElementProvider>(),
			Substitute.For<IBusinessRuleAddonService>(),
			validator,
			Substitute.For<ISysSettingConditionOperandResolver>());

		// Act
		Action act = () => service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		act.Should().Throw<ArgumentException>(because: "the substitute validator rejects the rule once it is reached");
		validator.Received(1).Validate(
			rule,
			Arg.Any<IReadOnlyDictionary<string, BusinessRuleAttributeDescriptor>>(),
			Arg.Any<IReadOnlySet<string>>(),
			Arg.Any<IReadOnlyDictionary<string, SysSettingOperandDescriptor>?>(),
			Arg.Is<IReadOnlyDictionary<string, string>?>(rejected => rejected != null && rejected["UsrFlag"] == "virtual"));
	}

	[Test]
	[Category("Unit")]
	[Description("Stops before add-on mutation when page business-rule validation fails.")]
	public void Create_Should_Not_Append_Addon_When_Page_Rule_Validation_Fails() {
		// Arrange
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		IPageBusinessRuleAttributeProvider attributeProvider = Substitute.For<IPageBusinessRuleAttributeProvider>();
		IPageBusinessRuleElementProvider elementProvider = Substitute.For<IPageBusinessRuleElementProvider>();
		IBusinessRuleAddonService addonService = Substitute.For<IBusinessRuleAddonService>();
		IBusinessRuleLookupReferenceValidator lookupReferenceValidator = Substitute.For<IBusinessRuleLookupReferenceValidator>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = new();
		BusinessRule rule = CreatePageRule(actionElementName: "MissingInput");
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		attributeProvider.GetAttributes(bundle, packageUId, Arg.Any<IDictionary<string, string>?>()).Returns(new Dictionary<string, BusinessRuleAttributeDescriptor> {
			["PDS_Text"] = new("PDS_Text", "Text", null)
		});
		elementProvider.GetElementNames(bundle).Returns(new HashSet<string>(StringComparer.Ordinal) {
			"Input_One"
		});
		PageBusinessRuleService service = new(
			packageResolver,
			schemaProvider,
			attributeProvider,
			elementProvider,
			addonService,
			new PageBusinessRuleValidator(new BusinessRuleValidator(lookupReferenceValidator)),
			Substitute.For<ISysSettingConditionOperandResolver>());

		// Act
		Action act = () => service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("Unknown page element 'MissingInput' in rule.actions[*].items. Available page elements: Input_One.",
				because: "invalid page element targets should be rejected before destructive add-on writes");
		addonService.DidNotReceiveWithAnyArgs().AppendRule(default!, default!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Stops before add-on mutation when a page lookup condition references a missing lookup record.")]
	public void Create_Should_Not_Append_Addon_When_Page_Lookup_Validation_Fails() {
		// Arrange
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		IPageBusinessRuleAttributeProvider attributeProvider = Substitute.For<IPageBusinessRuleAttributeProvider>();
		IPageBusinessRuleElementProvider elementProvider = Substitute.For<IPageBusinessRuleElementProvider>();
		IBusinessRuleAddonService addonService = Substitute.For<IBusinessRuleAddonService>();
		IBusinessRuleLookupReferenceValidator lookupReferenceValidator = Substitute.For<IBusinessRuleLookupReferenceValidator>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = new();
		BusinessRule rule = CreatePageRule();
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		attributeProvider.GetAttributes(bundle, packageUId, Arg.Any<IDictionary<string, string>?>()).Returns(new Dictionary<string, BusinessRuleAttributeDescriptor> {
			["PDS_Text"] = new("PDS_Text", "Text", null)
		});
		elementProvider.GetElementNames(bundle).Returns(new HashSet<string>(StringComparer.Ordinal) {
			"Input_One"
		});
		lookupReferenceValidator
			.When(validator => validator.Validate(
				Arg.Any<BusinessRule>(),
				Arg.Any<IReadOnlyDictionary<string, BusinessRuleAttributeDescriptor>>()))
			.Do(_ => throw new ArgumentException("Lookup record was not found."));
		PageBusinessRuleService service = new(
			packageResolver,
			schemaProvider,
			attributeProvider,
			elementProvider,
			addonService,
			new PageBusinessRuleValidator(new BusinessRuleValidator(lookupReferenceValidator)),
			Substitute.For<ISysSettingConditionOperandResolver>());

		// Act
		Action act = () => service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("Lookup record was not found.",
				because: "page lookup references should be validated before destructive add-on writes");
		addonService.DidNotReceiveWithAnyArgs().AppendRule(default!, default!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Saves an entire batch of page rules with a single add-on round-trip and reports each created rule.")]
	public void Create_Batch_Should_Save_All_Rules_With_A_Single_Addon_RoundTrip() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRulesBatchRequest request = new(
			"UsrPkg",
			"UsrPage",
			[CreatePageRule(caption: "Rule A"), CreatePageRule(caption: "Rule B")]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(request);

		// Assert
		results.Should().OnlyContain(result => result.Success, because: "both page rules are valid");
		results.Select(result => result.Name).Should().Equal(["Rule A", "Rule B"],
			because: "per-rule outcomes are returned in input order keyed by caption");
		addonService.Received(1).AppendRules(Arg.Any<AddonGetRequestDto>(), Arg.Any<IReadOnlyList<BusinessRuleMetadataDto>>());
		addonService.DidNotReceiveWithAnyArgs().AppendRule(default!, default!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Isolates a per-rule validation failure: the bad page rule is excluded and reported while the remaining rules are still saved in the single batch write.")]
	public void Create_Batch_Should_Isolate_Per_Rule_Validation_Failure() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRulesBatchRequest request = new(
			"UsrPkg",
			"UsrPage",
			[
				CreatePageRule(caption: "Good 1"),
				CreatePageRule(caption: "Bad", actionElementName: "MissingInput"),
				CreatePageRule(caption: "Good 2")
			]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(request);

		// Assert
		results.Should().HaveCount(3, because: "every input rule gets an outcome entry");
		results[0].Success.Should().BeTrue(because: "the first rule is valid");
		results[1].Success.Should().BeFalse(because: "the rule targets an unknown page element");
		results[1].Error.Should().Contain("MissingInput", because: "the failure reports the unknown element");
		results[2].Success.Should().BeTrue(because: "a failed rule must not abort the remaining rules");
		addonService.Received(1).AppendRules(Arg.Any<AddonGetRequestDto>(), Arg.Any<IReadOnlyList<BusinessRuleMetadataDto>>());
	}

	[Test]
	[Category("Unit")]
	[Description("Saves a rule that only undoes a stored rule and returns an inverse-redundant warning on its result.")]
	public void Create_Batch_Should_Warn_When_Rule_Only_Undoes_Stored_Rule() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRule stored = CreatePageRule(caption: "Show input") with { Name = "BusinessRule_stored" };
		addonService.ReadRules(Arg.Any<AddonGetRequestDto>()).Returns([stored]);
		BusinessRule inverse = InverseOf(stored, "Hide input");

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [inverse]));

		// Assert
		results.Should().ContainSingle(because: "one rule was sent");
		results[0].Success.Should().BeTrue(because: "a redundancy finding is advisory and never blocks the save");
		results[0].Warnings.Should().ContainSingle(because: "the rule only undoes the stored show rule")
			.Which.Should().Contain(PageBusinessRuleRedundancy.RuleInverseRedundant,
				because: "the warning names the inverse-redundant rule");
	}

	[Test]
	[Category("Unit")]
	[Description("Saves a show-element rule on an element the page shows anyway and returns an already-visible warning on its result.")]
	public void Create_Batch_Should_Warn_When_Rule_Shows_Element_That_Is_Visible_Anyway() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService,
			new JsonArray { new JsonObject { ["name"] = "Input_One", ["type"] = "crt.Input" } });
		addonService.ReadRules(Arg.Any<AddonGetRequestDto>()).Returns([]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [CreatePageRule(caption: "Show input")]));

		// Assert
		results[0].Success.Should().BeTrue(because: "the finding is advisory and never blocks the save");
		results[0].Warnings.Should().ContainSingle(because: "the element is visible with and without the rule")
			.Which.Should().Contain(PageBusinessRuleVisibility.RuleAlreadyVisible,
				because: "the warning names its rule id");
	}

	[Test]
	[Category("Unit")]
	[Description("Skips the visibility check when the stored rules cannot be read, because one of them may hide the element.")]
	public void Create_Batch_Should_Not_Warn_About_Visibility_When_Stored_Rules_Unreadable() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService,
			new JsonArray { new JsonObject { ["name"] = "Input_One", ["type"] = "crt.Input" } });
		addonService.ReadRules(Arg.Any<AddonGetRequestDto>()).Returns(_ => throw new InvalidOperationException("read failed"));

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [CreatePageRule(caption: "Show input")]));

		// Assert
		results[0].Success.Should().BeTrue(because: "a read failure must not fail the save");
		results[0].Warnings.Should().BeNull(because: "a rule nobody could read may hide the element");
	}

	[Test]
	[Category("Unit")]
	[Description("Re-reads the stored rules after the save, so the batch's own saved rules come back too; each one replaces its stored copy by its generated name, and only the second rule of an inverse pair is flagged.")]
	public void Create_Batch_Should_Flag_Only_Second_Rule_Of_Inverse_Pair_When_Saved_Rules_Are_Read_Back() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRule show = CreatePageRule(caption: "Show input") with { Name = "UsrShow" };
		BusinessRule hide = InverseOf(show, "Hide input") with { Name = "UsrHide" };
		addonService.ReadRules(Arg.Any<AddonGetRequestDto>()).Returns([show, hide]);
		addonService.AppendRules(Arg.Any<AddonGetRequestDto>(), Arg.Any<IReadOnlyList<BusinessRuleMetadataDto>>())
			.Returns(new BusinessRuleCreateResult("UsrShow"));

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [show, hide]));

		// Assert
		results.Select(result => result.RuleName).Should().Equal(["UsrShow", "UsrHide"],
			because: "each saved item reports the name its stored copy is matched by");
		results[0].Warnings.Should().BeNull(
			because: "the stored copies of the batch's own rules are replaced by the batch rules, so the first rule is not compared with itself");
		results[1].Warnings.Should().ContainSingle(because: "the second rule only undoes the first one")
			.Which.Should().Contain(PageBusinessRuleRedundancy.RuleInverseRedundant,
				because: "the warning names the inverse-redundant rule");
	}

	[Test]
	[Category("Unit")]
	[Description("Saves the batch when the stored rules cannot be read, and still compares the batch's rules with each other.")]
	public void Create_Batch_Should_Still_Compare_Batch_Rules_When_Stored_Rules_Unreadable() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		addonService.ReadRules(Arg.Any<AddonGetRequestDto>()).Returns(_ => throw new InvalidOperationException("read failed"));
		BusinessRule show = CreatePageRule(caption: "Show input");

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [show, InverseOf(show, "Hide input")]));

		// Assert
		results.Should().OnlyContain(result => result.Success,
			because: "the advisory check fails open: a read failure must not fail the save");
		results[0].Warnings.Should().BeNull(because: "the first rule of the pair is the one that is needed");
		results[1].Warnings.Should().ContainSingle(
			because: "comparing the batch's rules with each other needs no stored rules");
	}

	[Test]
	[Category("Unit")]
	[Description("Update warns when the updated rule only undoes another stored rule; the stored rules come from the schema the update already fetched.")]
	public void Update_Should_Warn_When_Updated_Rule_Only_Undoes_Another_Stored_Rule() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRule show = CreatePageRule(caption: "Show input") with { Name = "UsrShow" };
		BusinessRule other = CreatePageRule(caption: "Other") with { Name = "UsrOther" };
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(BuildStoredRulesSchema(show, other));

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [InverseOf(show, "Other") with { Name = "UsrOther" }]));

		// Assert
		results[0].Success.Should().BeTrue(because: "a redundancy finding never blocks the update");
		results[0].Warnings.Should().ContainSingle(because: "the updated rule now only undoes the stored show rule")
			.Which.Should().Contain(PageBusinessRuleRedundancy.RuleInverseRedundant,
				because: "the warning names the inverse-redundant rule");
		addonService.Received(1).GetSchema(Arg.Any<AddonGetRequestDto>());
		addonService.DidNotReceiveWithAnyArgs().ReadRules(default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Update does not compare a rule with its own stored copy, even when it is rewritten into that copy's inverse.")]
	public void Update_Should_Not_Warn_When_Rule_Is_Rewritten_Into_Its_Own_Inverse() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRule show = CreatePageRule(caption: "Show input") with { Name = "UsrShow" };
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(BuildStoredRulesSchema(show));

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [InverseOf(show, "Show input") with { Name = "UsrShow" }]));

		// Assert
		results[0].Success.Should().BeTrue(because: "the rule exists and the payload is valid");
		results[0].Warnings.Should().BeNull(because: "the update replaces the stored copy, so there is nothing left to undo");
	}

	[Test]
	[Category("Unit")]
	[Description("Update never puts warnings on an item that failed.")]
	public void Update_Should_Not_Warn_On_Failed_Item() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRule show = CreatePageRule(caption: "Show input") with { Name = "UsrShow" };
		BusinessRule other = CreatePageRule(caption: "Other") with { Name = "UsrOther" };
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>()).Returns(BuildStoredRulesSchema(show, other));
		BusinessRule invalidInverse = InverseOf(show, "Other") with {
			Name = "UsrOther",
			Actions = [new HideElementBusinessRuleAction(["MissingInput"])]
		};

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [invalidInverse]));

		// Assert
		results[0].Success.Should().BeFalse(because: "the rule targets an unknown page element");
		results[0].Warnings.Should().BeNull(because: "a failed item was not saved, so it is not analyzed");
	}

	[Test]
	[Category("Unit")]
	[Description("Marks every converted page rule as failed with the save error when the single add-on save throws.")]
	public void Create_Batch_Should_Mark_All_Pending_Failed_When_Save_Throws() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		addonService
			.When(addon => addon.AppendRules(Arg.Any<AddonGetRequestDto>(), Arg.Any<IReadOnlyList<BusinessRuleMetadataDto>>()))
			.Do(_ => throw new InvalidOperationException("Add-on save failed."));
		BusinessRulesBatchRequest request = new(
			"UsrPkg",
			"UsrPage",
			[CreatePageRule(caption: "Rule A"), CreatePageRule(caption: "Rule B")]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(request);

		// Assert
		results.Should().HaveCount(2, because: "every input rule still gets an outcome");
		results.Should().OnlyContain(result => !result.Success,
			because: "a failed single add-on save fails the whole converted batch");
		results.Should().OnlyContain(result => result.Error!.Contains("Add-on save failed."),
			because: "all converted rules share the same save error");
	}

	[TestCase("", "UsrPage", "package-name is required.")]
	[TestCase("UsrPkg", "", "page-schema-name is required.")]
	[Category("Unit")]
	[Description("Rejects missing batch request-level fields before remote dependencies are invoked.")]
	public void Create_Batch_Should_Reject_Request_Level_Guards(
		string packageName,
		string pageSchemaName,
		string expectedMessage) {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out _);
		BusinessRulesBatchRequest request = new(packageName, pageSchemaName, [CreatePageRule()]);

		// Act
		Action act = () => service.Create(request);

		// Assert
		act.Should().Throw<ArgumentException>().WithMessage(expectedMessage,
			because: "request-level guards run before any remote call");
	}

	[Test]
	[Category("Unit")]
	[Description("Rejects a batch with no rules before remote dependencies are invoked.")]
	public void Create_Batch_Should_Reject_When_Rules_Empty() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out _);
		BusinessRulesBatchRequest request = new("UsrPkg", "UsrPage", []);

		// Act
		Action act = () => service.Create(request);

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("rules is required and must contain at least one rule.",
				because: "an empty batch is a request-level error");
	}

	[Test]
	[Category("Unit")]
	[Description("Reads the persisted page rules through the correct add-on schema request (BusinessRule addon, ClientUnitSchemaManager, full hierarchy).")]
	public void Read_Should_Return_Models_Through_Correct_Addon_Request() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRule model = new("Page rule", new BusinessRuleConditionGroup("AND", []), []) {
			Name = "BusinessRule_pg",
			Enabled = true
		};
		addonService.ReadRules(Arg.Any<AddonGetRequestDto>()).Returns([model]);

		// Act
		IReadOnlyList<BusinessRule> models = service.Read(new BusinessRulesReadRequest("UsrPkg", "UsrPage"));

		// Assert
		models.Should().ContainSingle(because: "the add-on service returned one rule");
		models[0].Should().BeSameAs(model,
			because: "the page service passes the add-on rules through unchanged");
		addonService.Received(1).ReadRules(
			Arg.Is<AddonGetRequestDto>(request =>
				request.AddonName == "BusinessRule"
				&& request.TargetParentSchemaUId == Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb")
				&& request.TargetSchemaUId != Guid.Empty
				&& request.TargetSchemaUId != Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb")
				&& request.TargetPackageUId == Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")
				&& request.TargetSchemaManagerName == "ClientUnitSchemaManager"
				&& request.UseFullHierarchy));
	}

	[TestCase("", "UsrPage", "package-name is required.")]
	[TestCase("UsrPkg", "", "page-schema-name is required.")]
	[Category("Unit")]
	[Description("Rejects missing read request-level fields before remote dependencies are invoked.")]
	public void Read_Should_Reject_Request_Level_Guards(
		string packageName,
		string pageSchemaName,
		string expectedMessage) {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);

		// Act
		Action act = () => service.Read(new BusinessRulesReadRequest(packageName, pageSchemaName));

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage(expectedMessage,
				because: "read request guards must run before any remote call");
		addonService.DidNotReceiveWithAnyArgs().ReadRules(default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Explains a rejected condition attribute with the provider's reason and the redirect in the per-rule result of a batch create, the path create-page-business-rules uses.")]
	public void Create_Batch_Should_Explain_Rejected_Attribute_In_Rule_Result() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out _);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Create(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [CreatePageRule(leftPath: "UsrFlag")]));

		// Assert
		results.Should().ContainSingle(because: "one input rule yields one outcome");
		results[0].Success.Should().BeFalse(because: "a virtual attribute is not a page condition source");
		results[0].Error.Should().Contain(VirtualFlagReason,
				because: "the provider's reason must reach the agent through the batch path the MCP tool calls")
			.And.Contain(PageBusinessRuleValidator.UnsupportedAttributeRedirect,
				because: "the agent must be told where the condition belongs instead");
	}

	[Test]
	[Category("Unit")]
	[Description("Explains a rejected condition attribute with the provider's reason and the redirect in the per-rule result of a batch update, the path update-page-business-rules uses.")]
	public void Update_Batch_Should_Explain_Rejected_Attribute_In_Rule_Result() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(BuildPageAddonSchema(("BusinessRule_pg", "pg-rule")));
		BusinessRule rule = CreatePageRule(leftPath: "UsrFlag") with { Name = "BusinessRule_pg" };

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(new BusinessRulesBatchRequest(
			"UsrPkg", "UsrPage", [rule]));

		// Assert
		results.Should().ContainSingle(because: "one input rule yields one outcome");
		results[0].Success.Should().BeFalse(because: "a virtual attribute is not a page condition source");
		results[0].Error.Should().Contain(VirtualFlagReason,
				because: "the provider's reason must reach the agent through the batch path the MCP tool calls")
			.And.Contain(PageBusinessRuleValidator.UnsupportedAttributeRedirect,
				because: "the agent must be told where the condition belongs instead");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails a rule without a name as an isolated per-rule failure result instead of throwing, and skips the add-on update when it is the only rule.")]
	public void Update_Should_Fail_Per_Rule_When_Name_Is_Missing() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRulesBatchRequest request = new(
			"UsrPkg",
			"UsrPage",
			[CreatePageRule(caption: "No name")]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(request);

		// Assert
		results.Should().ContainSingle(because: "one input rule yields one outcome");
		results[0].Success.Should().BeFalse(because: "update requires the rule name as the match key");
		results[0].Name.Should().Be("No name",
			because: "a rule without a name is identified by its caption in the outcome");
		results[0].Error.Should().Be("name is required to update a business rule.",
			because: "the failure must tell the caller the match key is missing");
		addonService.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Replaces the matched page rule in place preserving its persisted rule uId, trims the caller-supplied name, applies the explicit enabled=false intent, and saves exactly once through the correct schema request.")]
	public void Update_Should_Replace_Page_Rule_Preserving_Identity_And_Honoring_Enabled() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(BuildPageAddonSchema(("BusinessRule_pg", "pg-rule")));
		AddonSchemaDto? saved = null;
		addonService
			.When(addon => addon.SaveSchema(Arg.Any<AddonSchemaDto>()))
			.Do(callInfo => saved = callInfo.Arg<AddonSchemaDto>());
		BusinessRulesBatchRequest request = new(
			"UsrPkg",
			"UsrPage",
			[
				CreatePageRule(caption: "Updated rule") with {
					Name = " BusinessRule_pg ",
					Enabled = false
				}
			]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(request);

		// Assert
		results.Should().ContainSingle(because: "one input rule yields one outcome");
		results[0].Success.Should().BeTrue(because: "the trimmed name matches the persisted page rule");
		results[0].Name.Should().Be("BusinessRule_pg",
			because: "the caller-supplied name must be trimmed before matching and reporting");
		saved.Should().NotBeNull(because: "a matched update must persist the mutated metadata");
		using JsonDocument metaData = JsonDocument.Parse(saved!.MetaData);
		JsonElement[] rules = [.. metaData.RootElement.GetProperty("rules").EnumerateArray()];
		rules.Should().ContainSingle(because: "the matched page rule is replaced in place without adding new rules");
		rules[0].GetProperty("uId").GetString().Should().Be("pg-rule",
			because: "the persisted page rule uId must be preserved so the platform stores a short diff");
		rules[0].GetProperty("name").GetString().Should().Be("BusinessRule_pg",
			because: "the replacement keeps the persisted internal rule name");
		rules[0].GetProperty("enabled").GetBoolean().Should().BeFalse(
			because: "the caller's explicit enabled=false intent must be applied");
		rules[0].GetProperty("caption").GetString().Should().Be("Updated rule",
			because: "the replacement carries the new caption");
		addonService.Received(1).GetSchema(
			Arg.Is<AddonGetRequestDto>(addonRequest =>
				addonRequest.AddonName == "BusinessRule"
				&& addonRequest.TargetSchemaManagerName == "ClientUnitSchemaManager"
				&& addonRequest.UseFullHierarchy));
		addonService.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
	}

	[Test]
	[Category("Unit")]
	[Description("Isolates a per-rule validation failure inside an update batch: only the valid rule is saved and the invalid rule keeps its own error.")]
	public void Update_Should_Isolate_Validation_Failure_When_Batch_Has_Invalid_Rule() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(BuildPageAddonSchema(("BusinessRule_good", "good"), ("BusinessRule_bad", "bad")));
		BusinessRulesBatchRequest request = new(
			"UsrPkg",
			"UsrPage",
			[
				CreatePageRule(caption: "Good rule") with { Name = "BusinessRule_good" },
				CreatePageRule(caption: "Bad rule", actionElementName: "MissingInput") with { Name = "BusinessRule_bad" }
			]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(request);

		// Assert
		results.Should().HaveCount(2, because: "every input rule gets an outcome in input order");
		results[0].Success.Should().BeTrue(because: "the valid rule must be updated despite the failing sibling");
		results[1].Success.Should().BeFalse(because: "the second rule targets an unknown page element");
		results[1].Error.Should().Contain("MissingInput",
			because: "the validation failure keeps its own error message");
		addonService.Received(1).SaveSchema(Arg.Any<AddonSchemaDto>());
	}

	[TestCase(true)]
	[TestCase(false)]
	[Category("Unit")]
	[Description("Rejects delete requests without rule names before the add-on service is invoked.")]
	public void Delete_Should_Reject_When_RuleNames_Are_Missing(bool useNullList) {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		BusinessRulesDeleteRequest request = new(
			"UsrPkg",
			"UsrPage",
			useNullList ? null! : []);

		// Act
		Action act = () => service.Delete(request);

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("rule-names is required and must contain at least one rule name.",
				because: "delete without rule names is a request-level error");
		addonService.DidNotReceiveWithAnyArgs().DeleteRules(default!, default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Delegates delete to the add-on service with the requested names and the correct page add-on schema request.")]
	public void Delete_Should_Pass_Names_Through_Correct_Addon_Request() {
		// Arrange
		PageBusinessRuleService service = BuildBatchService(out IBusinessRuleAddonService addonService);
		addonService.DeleteRules(Arg.Any<AddonGetRequestDto>(), Arg.Any<IReadOnlyList<string>>())
			.Returns([new BusinessRuleBatchItemResult("BusinessRule_pg", true, "BusinessRule_pg", null)]);

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Delete(
			new BusinessRulesDeleteRequest("UsrPkg", "UsrPage", ["BusinessRule_pg"]));

		// Assert
		results.Should().ContainSingle(because: "the add-on service reported one outcome");
		results[0].Success.Should().BeTrue(because: "the add-on service reported a successful delete");
		addonService.Received(1).DeleteRules(
			Arg.Is<AddonGetRequestDto>(request =>
				request.AddonName == "BusinessRule"
				&& request.TargetSchemaManagerName == "ClientUnitSchemaManager"
				&& request.UseFullHierarchy),
			Arg.Is<IReadOnlyList<string>>(names => names.Count == 1 && names[0] == "BusinessRule_pg"));
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves system-setting operand types via ISysSettingConditionOperandResolver and threads the resolved map into the converter so the saved page metadata carries a typed SysSetting expression.")]
	public void Create_Should_Resolve_And_Persist_SysSetting_Operand() {
		// Arrange
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		IPageBusinessRuleAttributeProvider attributeProvider = Substitute.For<IPageBusinessRuleAttributeProvider>();
		IPageBusinessRuleElementProvider elementProvider = Substitute.For<IPageBusinessRuleElementProvider>();
		IBusinessRuleAddonService addonService = Substitute.For<IBusinessRuleAddonService>();
		IBusinessRuleLookupReferenceValidator lookupReferenceValidator = Substitute.For<IBusinessRuleLookupReferenceValidator>();
		ISysSettingConditionOperandResolver sysSettingResolver = Substitute.For<ISysSettingConditionOperandResolver>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = new();
		BusinessRule rule = new(
			"Hide input when equipment delivery is disabled",
			new BusinessRuleConditionGroup(
				"AND",
				[
					new BusinessRuleCondition(
						new BusinessRuleExpression("SysSetting", sysSettingName: "DisableEquipmentDelivery"),
						"equal",
						new BusinessRuleExpression("Const", null, JsonSerializer.Deserialize<JsonElement>("true")))
				]),
			[
				new HideElementBusinessRuleAction(["Input_One"])
			]);
		IReadOnlyList<BusinessRuleMetadataDto>? capturedMetadata = null;
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		attributeProvider.GetAttributes(bundle, packageUId, Arg.Any<IDictionary<string, string>?>()).Returns(new Dictionary<string, BusinessRuleAttributeDescriptor>());
		elementProvider.GetElementNames(bundle).Returns(new HashSet<string>(StringComparer.Ordinal) { "Input_One" });
		sysSettingResolver.Resolve(Arg.Any<BusinessRule>()).Returns(
			new Dictionary<string, SysSettingOperandDescriptor>(StringComparer.Ordinal) {
				["DisableEquipmentDelivery"] = new("DisableEquipmentDelivery", "Boolean", null)
			});
		addonService.AppendRule(
				Arg.Any<AddonGetRequestDto>(),
				rule,
				Arg.Do<IReadOnlyList<BusinessRuleMetadataDto>>(metadata => capturedMetadata = metadata))
			.Returns(new BusinessRuleCreateResult("BusinessRule_sysset"));
		PageBusinessRuleService service = new(
			packageResolver,
			schemaProvider,
			attributeProvider,
			elementProvider,
			addonService,
			new PageBusinessRuleValidator(new BusinessRuleValidator(lookupReferenceValidator)),
			sysSettingResolver);

		// Act
		service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		sysSettingResolver.Received(1).Resolve(rule);
		capturedMetadata.Should().NotBeNull(
			because: "the resolved SysSetting rule must be converted and handed to the add-on service");
		BusinessRuleConditionMetadataDto condition =
			((BusinessRuleGroupConditionMetadataDto)capturedMetadata![0].Cases[0].Condition!).Conditions[0];
		condition.LeftExpression.TypeName.Should().Be(BusinessRuleConstants.BusinessRuleSysSettingExpressionTypeName,
			because: "the resolved type must reach the converter so the persisted operand is a SysSetting expression");
		condition.LeftExpression.DataValueTypeName.Should().Be("Boolean",
			because: "the resolver-provided data value type must be persisted on the operand");
	}

	[Test]
	[Category("Unit")]
	[Description("Create accepts a condition on '<Stepper>_ActiveStep' resolved by the real attribute provider and saves it as an unscoped Text attribute compared with a Text constant.")]
	public void Create_Should_Accept_Stepper_Active_Step_Condition() {
		// Arrange
		PageBusinessRuleService service = BuildStepperService(out IBusinessRuleAddonService addonService);
		IReadOnlyList<BusinessRuleMetadataDto>? capturedMetadata = null;
		BusinessRule rule = CreateStepperRule();
		addonService.AppendRule(
				Arg.Any<AddonGetRequestDto>(),
				rule,
				Arg.Do<IReadOnlyList<BusinessRuleMetadataDto>>(metadata => capturedMetadata = metadata))
			.Returns(new BusinessRuleCreateResult("BusinessRule_1234567"));

		// Act
		BusinessRuleCreateResult result = service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		result.RuleName.Should().Be("BusinessRule_1234567",
			because: "a condition on the stepper's active step must pass validation and be saved");
		BusinessRuleConditionMetadataDto condition = ((BusinessRuleGroupConditionMetadataDto)capturedMetadata!.Single()
			.Cases.Single().Condition!).Conditions.Single();
		condition.LeftExpression.Path.Should().Be("RequestStepper_ActiveStep",
			because: "the saved path is the stepper's runtime attribute, as the Designer saves it");
		condition.LeftExpression.DataValueTypeName.Should().Be("Text",
			because: "the active step is addressed by step name");
		condition.LeftExpression.ScopeId.Should().BeNull(
			because: "the active-step attribute lives in the local view model scope");
		condition.RightExpression!.DataValueTypeName.Should().Be("Text",
			because: "the constant takes its type from the left operand");
		condition.RightExpression.Value!.ToString().Should().Be("DeliveryStep",
			because: "the right operand is the step name");
	}

	[Test]
	[Category("Unit")]
	[Description("On a stepper whose activeStep is bound to a plain page attribute, create saves a condition on that attribute and rejects the generated '<Stepper>_ActiveStep', listing the bound attribute first in the hint, ahead of data-source attributes that sort before it.")]
	public void Create_Should_Use_Bound_Attribute_For_Stepper_With_Bound_Active_Step() {
		// Arrange
		const string viewConfig = """
			[
				{ "type": "crt.Stepper", "name": "RentalStepper", "activeStep": "$RentalStep",
				  "items": [ { "type": "crt.StepperItem", "name": "DeliveryStep" } ] },
				{ "type": "crt.Input", "name": "Input_One" }
			]
			""";
		JsonObject attributes = new() {
			["AAA_Name"] = new JsonObject { ["modelConfig"] = new JsonObject { ["path"] = "PDS.Name" } },
			["RentalStep"] = new JsonObject { ["value"] = null }
		};
		JsonObject modelConfig = new() {
			["dataSources"] = new JsonObject {
				["PDS"] = new JsonObject { ["config"] = new JsonObject { ["entitySchemaName"] = "Contact" } }
			}
		};
		PageBusinessRuleService service = BuildStepperService(viewConfig, attributes, modelConfig, out IBusinessRuleAddonService addonService);
		IReadOnlyList<BusinessRuleMetadataDto>? capturedMetadata = null;
		BusinessRule rule = CreateStepperRule("RentalStep");
		addonService.AppendRule(
				Arg.Any<AddonGetRequestDto>(),
				rule,
				Arg.Do<IReadOnlyList<BusinessRuleMetadataDto>>(metadata => capturedMetadata = metadata))
			.Returns(new BusinessRuleCreateResult("BusinessRule_1234567"));

		// Act
		service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));
		Action generatedName = () => service.Create(
			new BusinessRuleCreateRequest("UsrPkg", "UsrPage", CreateStepperRule("RentalStepper_ActiveStep")));

		// Assert
		BusinessRuleConditionMetadataDto condition = ((BusinessRuleGroupConditionMetadataDto)capturedMetadata!.Single()
			.Cases.Single().Condition!).Conditions.Single();
		condition.LeftExpression.Path.Should().Be("RentalStep",
			because: "a bound stepper keeps its open step in the bound attribute");
		condition.LeftExpression.DataValueTypeName.Should().Be("Text",
			because: "the active step is addressed by step name");
		condition.LeftExpression.ScopeId.Should().BeNull(
			because: "the bound attribute lives in the local view model scope");
		generatedName.Should().Throw<ArgumentException>()
			.WithMessage("*RentalStepper_ActiveStep*Available condition attributes: RentalStep, AAA_Name*",
				because: "the generated name has no effect on a bound stepper, so it is rejected and the bound attribute is offered ahead of the data-source attributes");
	}

	[Test]
	[Category("Unit")]
	[Description("Update accepts a condition on '<Stepper>_ActiveStep' and persists it in the replaced rule.")]
	public void Update_Should_Accept_Stepper_Active_Step_Condition() {
		// Arrange
		PageBusinessRuleService service = BuildStepperService(out IBusinessRuleAddonService addonService);
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(BuildPageAddonSchema(("BusinessRule_pg", "pg-rule")));
		AddonSchemaDto? saved = null;
		addonService
			.When(addon => addon.SaveSchema(Arg.Any<AddonSchemaDto>()))
			.Do(callInfo => saved = callInfo.Arg<AddonSchemaDto>());

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> results = service.Update(
			new BusinessRulesBatchRequest("UsrPkg", "UsrPage", [CreateStepperRule() with { Name = "BusinessRule_pg" }]));

		// Assert
		results.Should().ContainSingle().Which.Success.Should().BeTrue(
			because: "the stepper's active-step attribute is a valid condition attribute on update too");
		using JsonDocument metaData = JsonDocument.Parse(saved!.MetaData);
		JsonElement condition = metaData.RootElement.GetProperty("rules")[0].GetProperty("cases")[0]
			.GetProperty("condition").GetProperty("conditions")[0];
		JsonElement left = condition.GetProperty("leftExpression");
		left.GetProperty("type").GetString().Should().Be("AttributeValue",
			because: "the condition addresses an attribute");
		left.GetProperty("path").GetString().Should().Be("RequestStepper_ActiveStep",
			because: "the persisted rule keeps the active-step condition path");
		left.GetProperty("dataValueTypeName").GetString().Should().Be("Text",
			because: "the active step is addressed by step name");
		left.TryGetProperty("scopeId", out _).Should().BeFalse(
			because: "the active-step attribute is unscoped");
		JsonElement right = condition.GetProperty("rightExpression");
		right.GetProperty("dataValueTypeName").GetString().Should().Be("Text",
			because: "the constant takes its type from the left operand");
		right.GetProperty("value").GetString().Should().Be("DeliveryStep",
			because: "the persisted constant is the step name");
	}

	[Test]
	[Category("Unit")]
	[Description("On a stepper whose activeStep is bound to a plain page attribute, update persists a condition on that attribute and rejects the generated '<Stepper>_ActiveStep'.")]
	public void Update_Should_Use_Bound_Attribute_For_Stepper_With_Bound_Active_Step() {
		// Arrange
		const string viewConfig = """
			[
				{ "type": "crt.Stepper", "name": "RentalStepper", "activeStep": "$RentalStep",
				  "items": [ { "type": "crt.StepperItem", "name": "DeliveryStep" } ] },
				{ "type": "crt.Input", "name": "Input_One" }
			]
			""";
		JsonObject attributes = new() { ["RentalStep"] = new JsonObject { ["value"] = null } };
		PageBusinessRuleService service = BuildStepperService(viewConfig, attributes, new JsonObject(), out IBusinessRuleAddonService addonService);
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(BuildPageAddonSchema(("BusinessRule_pg", "pg-rule")));
		AddonSchemaDto? saved = null;
		addonService
			.When(addon => addon.SaveSchema(Arg.Any<AddonSchemaDto>()))
			.Do(callInfo => saved = callInfo.Arg<AddonSchemaDto>());

		// Act
		IReadOnlyList<BusinessRuleBatchItemResult> bound = service.Update(
			new BusinessRulesBatchRequest("UsrPkg", "UsrPage", [CreateStepperRule("RentalStep") with { Name = "BusinessRule_pg" }]));
		AddonSchemaDto? savedBound = saved;
		saved = null;
		IReadOnlyList<BusinessRuleBatchItemResult> generated = service.Update(
			new BusinessRulesBatchRequest("UsrPkg", "UsrPage",
				[CreateStepperRule("RentalStepper_ActiveStep") with { Name = "BusinessRule_pg" }]));

		// Assert
		bound.Should().ContainSingle().Which.Success.Should().BeTrue(
			because: "the bound attribute is the stepper's active step on update too");
		using JsonDocument metaData = JsonDocument.Parse(savedBound!.MetaData);
		JsonElement left = metaData.RootElement.GetProperty("rules")[0].GetProperty("cases")[0]
			.GetProperty("condition").GetProperty("conditions")[0].GetProperty("leftExpression");
		left.GetProperty("path").GetString().Should().Be("RentalStep",
			because: "the persisted rule addresses the bound attribute, as the Designer saves it");
		left.GetProperty("dataValueTypeName").GetString().Should().Be("Text",
			because: "the active step is addressed by step name");
		left.TryGetProperty("scopeId", out _).Should().BeFalse(
			because: "the bound attribute is unscoped");
		BusinessRuleBatchItemResult generatedResult = generated.Should().ContainSingle(
			because: "one rule was sent").Subject;
		generatedResult.Success.Should().BeFalse(
			because: "the generated name has no effect on a bound stepper");
		generatedResult.Error.Should().Contain("RentalStepper_ActiveStep",
				because: "the failure names the rejected path")
			.And.Contain("Available condition attributes: RentalStep",
				because: "the failure offers the bound attribute instead");
		saved.Should().BeNull(because: "a rejected update writes nothing");
	}

	[TestCase("$PDS_Stage", TestName = "Create_And_Update_Should_Reject_Generated_Active_Step_For_Stepper_Bound_Elsewhere(column)")]
	[TestCase("$Stage.Value", TestName = "Create_And_Update_Should_Reject_Generated_Active_Step_For_Stepper_Bound_Elsewhere(nested)")]
	[Category("Unit")]
	[Description("On a stepper whose activeStep is bound to a record column or a nested path, create and update reject the generated '<Stepper>_ActiveStep' and persist nothing.")]
	public void Create_And_Update_Should_Reject_Generated_Active_Step_For_Stepper_Bound_Elsewhere(string activeStepBinding) {
		// Arrange
		string viewConfig = $$"""
			[
				{ "type": "crt.Stepper", "name": "RentalStepper", "activeStep": "{{activeStepBinding}}",
				  "items": [ { "type": "crt.StepperItem", "name": "DeliveryStep" } ] },
				{ "type": "crt.Input", "name": "Input_One" }
			]
			""";
		JsonObject attributes = new() {
			["PDS_Stage"] = new JsonObject { ["modelConfig"] = new JsonObject { ["path"] = "PDS.Stage" } },
			["Stage"] = new JsonObject { ["value"] = null }
		};
		PageBusinessRuleService service = BuildStepperService(viewConfig, attributes, new JsonObject(), out IBusinessRuleAddonService addonService);
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(BuildPageAddonSchema(("BusinessRule_pg", "pg-rule")));

		// Act
		Action create = () => service.Create(
			new BusinessRuleCreateRequest("UsrPkg", "UsrPage", CreateStepperRule("RentalStepper_ActiveStep")));
		IReadOnlyList<BusinessRuleBatchItemResult> updated = service.Update(
			new BusinessRulesBatchRequest("UsrPkg", "UsrPage",
				[CreateStepperRule("RentalStepper_ActiveStep") with { Name = "BusinessRule_pg" }]));

		// Assert
		create.Should().Throw<ArgumentException>()
			.WithMessage("*RentalStepper_ActiveStep*",
				because: "a stepper bound to a column or a nested path exposes no active-step attribute");
		BusinessRuleBatchItemResult updateResult = updated.Should().ContainSingle(
			because: "one rule was sent").Subject;
		updateResult.Success.Should().BeFalse(
			because: "update applies the same rule as create");
		updateResult.Error.Should().Contain("RentalStepper_ActiveStep",
			because: "the failure names the rejected path");
		addonService.DidNotReceiveWithAnyArgs().AppendRule(default!, default!, default!);
		addonService.DidNotReceiveWithAnyArgs().SaveSchema(default!);
	}

	[Test]
	[Category("Unit")]
	[Description("Still rejects an unknown condition attribute and lists the stepper attribute among the available ones.")]
	public void Create_Should_Reject_Unknown_Attribute_And_List_Stepper_Attribute() {
		// Arrange
		PageBusinessRuleService service = BuildStepperService(out _);
		BusinessRule rule = new(
			"Show input",
			new BusinessRuleConditionGroup("AND", [
				new BusinessRuleCondition(
					new BusinessRuleExpression("AttributeValue", "OtherStepper_ActiveStep", null),
					"equal",
					new BusinessRuleExpression("Const", null, JsonSerializer.Deserialize<JsonElement>("\"DeliveryStep\"")))
			]),
			[new ShowElementBusinessRuleAction(["Input_One"])]);

		// Act
		Action act = () => service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("*OtherStepper_ActiveStep*RequestStepper_ActiveStep*",
				because: "an undeclared stepper is still rejected and the hint offers the real stepper attribute");
	}

	[Test]
	[Category("Unit")]
	[Description("Lists the stepper attribute in the 'Available condition attributes' hint even when more than 20 data source attributes sort before it.")]
	public void Create_Should_List_Stepper_Attribute_In_Hint_On_Page_With_Many_Attributes() {
		// Arrange
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		IPageBusinessRuleAttributeProvider attributeProvider = Substitute.For<IPageBusinessRuleAttributeProvider>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = new();
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		Dictionary<string, BusinessRuleAttributeDescriptor> attributes = Enumerable.Range(1, 25)
			.ToDictionary(
				index => $"PDS.Col{index:00}",
				index => new BusinessRuleAttributeDescriptor($"Col{index:00}", "Text", null, "PDS"));
		attributes["RequestStepper_ActiveStep"] =
			new BusinessRuleAttributeDescriptor("RequestStepper_ActiveStep", "Text", null) { IsComponentAttribute = true };
		attributeProvider.GetAttributes(bundle, packageUId, Arg.Any<IDictionary<string, string>?>()).Returns(attributes);
		PageBusinessRuleService service = new(
			packageResolver,
			schemaProvider,
			attributeProvider,
			new PageBusinessRuleElementProvider(),
			Substitute.For<IBusinessRuleAddonService>(),
			new PageBusinessRuleValidator(new BusinessRuleValidator(Substitute.For<IBusinessRuleLookupReferenceValidator>())),
			Substitute.For<ISysSettingConditionOperandResolver>());
		BusinessRule rule = new(
			"Show input",
			new BusinessRuleConditionGroup("AND", [
				new BusinessRuleCondition(
					new BusinessRuleExpression("AttributeValue", "Missing_ActiveStep", null),
					"equal",
					new BusinessRuleExpression("Const", null, JsonSerializer.Deserialize<JsonElement>("\"x\"")))
			]),
			[new ShowElementBusinessRuleAction(["Input_One"])]);

		// Act
		Action act = () => service.Create(new BusinessRuleCreateRequest("UsrPkg", "UsrPage", rule));

		// Assert
		act.Should().Throw<ArgumentException>()
			.WithMessage("*Available condition attributes: RequestStepper_ActiveStep, PDS.Col01*",
				because: "component attributes are listed first so the 20-item cap never hides them");
	}

	private static BusinessRule CreateStepperRule(string activeStepPath = "RequestStepper_ActiveStep") =>
		new(
			"Require on step",
			new BusinessRuleConditionGroup("AND", [
				new BusinessRuleCondition(
					new BusinessRuleExpression("AttributeValue", activeStepPath, null),
					"equal",
					new BusinessRuleExpression("Const", null, JsonSerializer.Deserialize<JsonElement>("\"DeliveryStep\"")))
			]),
			[new ShowElementBusinessRuleAction(["Input_One"])]);

	private static PageBusinessRuleService BuildStepperService(out IBusinessRuleAddonService addonService) =>
		BuildStepperService(
			"""
			[
				{ "type": "crt.Stepper", "name": "RequestStepper", "items": [ { "type": "crt.StepperItem", "name": "DeliveryStep" } ] },
				{ "type": "crt.Input", "name": "Input_One" }
			]
			""",
			new JsonObject(),
			new JsonObject(),
			out addonService);

	private static PageBusinessRuleService BuildStepperService(
		string viewConfigJson,
		JsonObject attributes,
		JsonObject modelConfig,
		out IBusinessRuleAddonService addonService) {
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = new() {
			ModelConfig = modelConfig,
			ViewModelConfig = new JsonObject { ["attributes"] = attributes },
			ViewConfig = JsonNode.Parse(viewConfigJson)!.AsArray()
		};
		IEntityBusinessRuleAttributeProvider entityAttributeProvider = Substitute.For<IEntityBusinessRuleAttributeProvider>();
		entityAttributeProvider.GetAttributes(Arg.Any<string>(), packageUId).Returns(new EntityBusinessRuleAttributeContext(
			new EntityDesignSchemaDto(),
			new Dictionary<string, BusinessRuleAttributeDescriptor> { ["Name"] = new("Name", "Text", null) }));
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		addonService = Substitute.For<IBusinessRuleAddonService>();
		addonService.AppendRules(Arg.Any<AddonGetRequestDto>(), Arg.Any<IReadOnlyList<BusinessRuleMetadataDto>>())
			.Returns(new BusinessRuleCreateResult("BusinessRule_1234567"));
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(new AddonSchemaDto { MetaData = string.Empty, Resources = [] });
		return new PageBusinessRuleService(
			packageResolver,
			schemaProvider,
			new PageBusinessRuleAttributeProvider(entityAttributeProvider, [new StepperActiveStepAttributeSource()]),
			new PageBusinessRuleElementProvider(),
			addonService,
			new PageBusinessRuleValidator(new BusinessRuleValidator(Substitute.For<IBusinessRuleLookupReferenceValidator>())),
			Substitute.For<ISysSettingConditionOperandResolver>());
	}

	private static PageBusinessRuleService BuildBatchService(out IBusinessRuleAddonService addonService,
		JsonArray? viewConfig = null) {
		IBusinessRulePackageResolver packageResolver = Substitute.For<IBusinessRulePackageResolver>();
		IPageBusinessRuleSchemaProvider schemaProvider = Substitute.For<IPageBusinessRuleSchemaProvider>();
		IPageBusinessRuleAttributeProvider attributeProvider = Substitute.For<IPageBusinessRuleAttributeProvider>();
		IPageBusinessRuleElementProvider elementProvider = Substitute.For<IPageBusinessRuleElementProvider>();
		IBusinessRuleLookupReferenceValidator lookupReferenceValidator = Substitute.For<IBusinessRuleLookupReferenceValidator>();
		Guid packageUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
		PageBundleInfo bundle = viewConfig is null ? new() : new() { ViewConfig = viewConfig };
		packageResolver.ResolveUId("UsrPkg").Returns(packageUId);
		schemaProvider.GetSchema("UsrPage", packageUId).Returns(new PageBusinessRuleSchemaContext(
			"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
			Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"),
			bundle));
		attributeProvider
			.GetAttributes(bundle, packageUId, Arg.Do<IDictionary<string, string>?>(rejected => {
				if (rejected is not null) {
					rejected["UsrFlag"] = VirtualFlagReason;
				}
			}))
			.Returns(new Dictionary<string, BusinessRuleAttributeDescriptor> {
				["PDS_Text"] = new("PDS_Text", "Text", null)
			});
		elementProvider.GetElementNames(bundle).Returns(new HashSet<string>(StringComparer.Ordinal) {
			"Input_One"
		});
		addonService = Substitute.For<IBusinessRuleAddonService>();
		addonService.AppendRules(Arg.Any<AddonGetRequestDto>(), Arg.Any<IReadOnlyList<BusinessRuleMetadataDto>>())
			.Returns(new BusinessRuleCreateResult("BusinessRule_1234567"));
		addonService.GetSchema(Arg.Any<AddonGetRequestDto>())
			.Returns(new AddonSchemaDto { MetaData = string.Empty, Resources = [] });
		return new PageBusinessRuleService(
			packageResolver,
			schemaProvider,
			attributeProvider,
			elementProvider,
			addonService,
			new PageBusinessRuleValidator(new BusinessRuleValidator(lookupReferenceValidator)),
			Substitute.For<ISysSettingConditionOperandResolver>());
	}

	private static AddonSchemaDto BuildPageAddonSchema(params (string Name, string UId)[] rules) {
		string rulesJson = string.Join(",", rules.Select(rule => $$"""
			{
			  "typeName": "{{BusinessRuleConstants.BusinessRuleTypeName}}",
			  "uId": "{{rule.UId}}",
			  "name": "{{rule.Name}}",
			  "enabled": true,
			  "caption": "{{rule.Name}}",
			  "cases": [{ "typeName": "{{BusinessRuleConstants.BusinessRuleCaseTypeName}}", "uId": "{{rule.UId}}-case", "actions": [] }],
			  "triggers": []
			}
			"""));
		return new AddonSchemaDto {
			MetaData = $$"""{ "typeName": "{{BusinessRuleConstants.BusinessRulesMetadataTypeName}}", "rules": [{{rulesJson}}] }""",
			Resources = []
		};
	}

	private const string VirtualFlagReason = "'UsrFlag' is a virtual view-model attribute.";

	/// <summary>The rule that only undoes <paramref name="rule"/>: its condition negated, show turned into hide.</summary>
	private static BusinessRule InverseOf(BusinessRule rule, string caption) =>
		CreatePageRule(caption: caption) with {
			Condition = new BusinessRuleConditionGroup("AND", [
				rule.Condition.Conditions[0] with { ComparisonType = "not-equal" }
			]),
			Actions = [new HideElementBusinessRuleAction(["Input_One"])]
		};

	/// <summary>An add-on schema whose metadata stores <paramref name="rules"/>, built the way a save writes them.</summary>
	private static AddonSchemaDto BuildStoredRulesSchema(params BusinessRule[] rules) {
		Dictionary<string, BusinessRuleAttributeDescriptor> attributes = new() {
			["PDS_Text"] = new("PDS_Text", "Text", null)
		};
		JsonArray metadataRules = new(rules
			.Select(rule => BusinessRuleAddonMetadata.SerializeCreatedRule(SimpleToFullBusinessRuleConverter.ToPageMetadata(
				attributes, rule, existingRule: null, new Dictionary<string, SysSettingOperandDescriptor>())))
			.ToArray());
		JsonObject metadata = new() {
			["typeName"] = BusinessRuleConstants.BusinessRulesMetadataTypeName,
			["rules"] = metadataRules
		};
		return new AddonSchemaDto { MetaData = metadata.ToJsonString(), Resources = [] };
	}

	private static BusinessRule CreatePageRule(
		string actionElementName = "Input_One",
		string caption = "Show input",
		string leftPath = "PDS_Text") =>
		new(
			caption,
			new BusinessRuleConditionGroup(
				"AND",
				[
					new BusinessRuleCondition(
						new BusinessRuleExpression("AttributeValue", leftPath, null),
						"equal",
						new BusinessRuleExpression("Const", null, JsonSerializer.Deserialize<JsonElement>("\"Ready\"")))
				]),
			[
				new ShowElementBusinessRuleAction([actionElementName])
			]);
}
