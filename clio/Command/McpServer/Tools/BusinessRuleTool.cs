using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.BusinessRules;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Contract text shared by the page business-rule tool descriptions and get-tool-contract, so both state the
/// same accepted and rejected condition attributes as <see cref="PageBusinessRuleAttributeProvider"/>.
/// </summary>
internal static class PageBusinessRuleContractText {

	/// <summary>The condition attributes (AttributeValue paths) a page rule accepts.</summary>
	internal const string AcceptedConditionAttributes =
		"Condition attributes (AttributeValue paths) a page rule accepts: a declared page attribute bound to a direct "
		+ "data-source column (modelConfig.path '<data source>.<column>', for example PDS_Priority), the "
		+ "'<data source>.<column>' path itself (for example PDS.Priority), 'PageParameters.<Name>', and a stepper's "
		+ "active step (the plain attribute its activeStep is bound to, or '<stepper name>_ActiveStep' when unbound).";

	/// <summary>
	/// The condition attributes a page rule rejects and where such a condition belongs. Worded as a duty
	/// ("never"), so the short form of get-tool-contract keeps it whole.
	/// </summary>
	internal const string RejectedConditionAttributes =
		"Never name other virtual view-model attributes (no modelConfig.path), lookup paths or forward references "
		+ "(a column of a related object), operation rights (SysAdminOperation) or feature toggles: the page "
		+ "validator rejects them. Role membership is a SysValue CurrentUserRoles condition. Put a data condition in "
		+ "an entity business rule (create-entity-business-rules) and view-model state in a page handler.";

	/// <summary>Which condition attributes a page rule accepts and which it rejects.</summary>
	internal const string ConditionAttributes = AcceptedConditionAttributes + " " + RejectedConditionAttributes;
}

[McpServerToolType]
public sealed class CreateEntityBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver) {

	internal const string BusinessRuleCreateToolName = "create-entity-business-rules";

	/// <summary>
	/// Creates one or more Freedom UI business rules in a single batch call.
	/// </summary>
	/// <remarks>
	/// The declared return type is <see cref="object"/> because the method returns one of two shapes:
	/// a <see cref="BusinessRuleBatchResponse"/> with per-rule <c>succeeded</c>/<c>failed</c>/<c>results</c>
	/// on the normal (resolved-environment) path, or a <see cref="CommandExecutionResult"/> envelope when
	/// the environment cannot be resolved. The typed values are always delivered through the MCP text
	/// Content channel; schema-strict clients should not rely on a single SDK-derived output schema.
	/// </remarks>
	[McpServerTool(Name = BusinessRuleCreateToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Creates one or more entity-level Freedom UI business rules on a single entity schema in ONE batch call (one configuration rebuild for the whole batch): hide/show/enable/disable/require fields, set-values (including clearing a Lookup: value { type: Const, value: null }), apply-filter (dynamic dependent lookups), and apply-static-filter (restrict a lookup to records matching a fixed condition by ANY mechanism — attribute value, relative period, time-of-day, child existence/count, or gating by another field). " +
		"PREFER this over editing page DataSource staticFilters in body.js for any 'limit lookup / restrict lookup / show only X where …' request — entity rules apply everywhere the lookup is used. " +
		"Pass every rule for the same entity schema in the 'rules' array; a failed rule does not abort the others (the response reports per-rule status). " +
		"Read get-guidance `business-rules` / `business-rule-filters` and get-tool-contract `create-entity-business-rules` before calling.")]
	public object BusinessRuleCreate(
		[Description("environment-name, package-name, entity-schema-name, rules (all required).")]
		[Required]
		CreateEntityBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName }, () => CreateRules(args));

	private object CreateRules(CreateEntityBusinessRulesArgs args) {
		if (args.Rules is not { Count: > 0 }) {
			return BusinessRuleBatchResponse.RequestError("rules is required and must contain at least one rule.");
		}

		return BusinessRuleToolExecutor.Execute<IEntityBusinessRuleService>(
			commandResolver,
			args.EnvironmentName,
			service => BusinessRuleBatchResponse.From(service.Create(new BusinessRulesBatchRequest(
				args.PackageName,
				args.EntitySchemaName,
				// A null array element must not collapse the whole batch: keep it as a null entry so the
				// service isolates it as a single failed item instead of throwing during the projection.
				args.Rules.Select(rule => rule?.ToBusinessRule()!).ToList())), "create", args.EntitySchemaName),
			// A create-time failure is reported per-rule (not as a request-level error) so a batch-wide
			// exception still lands as one failed item per input rule.
			message => BusinessRuleBatchResponse.From(args.Rules
				.Select(rule => new BusinessRuleBatchItemResult(rule?.Caption ?? string.Empty, false, null, message))
				.ToList(), "create", args.EntitySchemaName));
	}
}

/// <summary>
/// MCP argument wrapper for batch entity-level business-rule creation.
/// </summary>
public sealed record CreateEntityBusinessRulesArgs
{
	/// <summary>
	/// Gets the registered Creatio environment name.
	/// </summary>
	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	/// <summary>
	/// Gets the target package name on the Creatio environment.
	/// </summary>
	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment.")]
	[Required]
	public string PackageName { get; init; } = null!;

	/// <summary>
	/// Gets the target entity schema name.
	/// </summary>
	[JsonPropertyName("entity-schema-name")]
	[Description("Target entity schema name.")]
	[Required]
	public string EntitySchemaName { get; init; } = null!;

	/// <summary>
	/// Gets the structured entity business-rule definitions to create in one batch.
	/// </summary>
	[JsonPropertyName("rules")]
	[Description("One or more structured entity business-rule definitions to create on this entity schema in a single batch (saved with one configuration rebuild).")]
	[Required]
	public List<EntityBusinessRuleMcpContract> Rules { get; init; } = [];
}

/// <summary>
/// MCP contract for an entity-level Freedom UI business rule.
/// </summary>
public sealed record EntityBusinessRuleMcpContract
{
	public EntityBusinessRuleMcpContract()
	{
	}

	public EntityBusinessRuleMcpContract(
		string caption,
		BusinessRuleConditionGroup condition,
		List<EntityBusinessRuleActionMcpContract> actions)
	{
		Caption = caption;
		Condition = condition;
		Actions = actions;
	}

	/// <summary>
	/// Gets the business-rule caption shown to No-code developers.
	/// </summary>
	[JsonPropertyName("caption")]
	[Description("Business-rule caption shown to No-code developers.")]
	[Required]
	public string Caption { get; init; } = null!;

	/// <summary>
	/// Gets the top-level condition group.
	/// </summary>
	[JsonPropertyName("condition")]
	[Description("Top-level condition group. Supports one group with logicalOperation AND or OR.")]
	[Required]
	public BusinessRuleConditionGroup Condition { get; init; } = null!;

	/// <summary>
	/// Gets the entity-level actions to execute when the condition group matches.
	/// </summary>
	[JsonPropertyName("actions")]
	[Description("One or more entity-level actions to execute when the condition group matches.")]
	[Required]
	public List<EntityBusinessRuleActionMcpContract> Actions { get; init; } = null!;

	[JsonPropertyName("name")]
	[Description("Internal unique rule name. Optional on create (generated when omitted); required match key for update.")]
	public string? Name { get; init; }

	[JsonPropertyName("enabled")]
	[Description("Whether the rule is active. Defaults to true on create; omitted on update preserves the existing value.")]
	public bool? Enabled { get; init; }

	/// <summary>
	/// Converts this MCP contract into the shared internal business-rule model.
	/// </summary>
	/// <returns>Shared business-rule model used by command services.</returns>
	public BusinessRule ToBusinessRule() {
		List<BusinessRuleAction> actions = [];
		foreach (EntityBusinessRuleActionMcpContract? action in Actions ?? []) {
			actions.Add(action?.ToBusinessRuleAction()!);
		}

		return new BusinessRule(Caption, Condition, actions) { Name = Name, Enabled = Enabled };
	}
}

/// <summary>
/// Base MCP action contract for entity-level business rules.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(EntityMakeEditableBusinessRuleActionMcpContract), "make-editable")]
[JsonDerivedType(typeof(EntityMakeReadOnlyBusinessRuleActionMcpContract), "make-read-only")]
[JsonDerivedType(typeof(EntityMakeRequiredBusinessRuleActionMcpContract), "make-required")]
[JsonDerivedType(typeof(EntityMakeOptionalBusinessRuleActionMcpContract), "make-optional")]
[JsonDerivedType(typeof(EntitySetValuesBusinessRuleActionMcpContract), "set-values")]
[JsonDerivedType(typeof(EntityApplyFilterBusinessRuleActionMcpContract), "apply-filter")]
[JsonDerivedType(typeof(EntityApplyStaticFilterBusinessRuleActionMcpContract), "apply-static-filter")]
public abstract record EntityBusinessRuleActionMcpContract
{
	protected EntityBusinessRuleActionMcpContract()
	{
	}

	[JsonPropertyName("uId")]
	[Description("Stable action identity (GUID) returned by read. Pass it back on update to preserve block identity; omit on create to generate a fresh id.")]
	public string? UId { get; init; }

	internal abstract BusinessRuleAction ToBusinessRuleAction();
}

/// <summary>
/// Base MCP action contract for entity field-selection actions.
/// </summary>
public abstract record EntityFieldSelectionBusinessRuleActionMcpContract : EntityBusinessRuleActionMcpContract
{
	protected EntityFieldSelectionBusinessRuleActionMcpContract()
	{
	}

	protected EntityFieldSelectionBusinessRuleActionMcpContract(List<string> items)
	{
		Items = items ?? [];
	}

	/// <summary>
	/// Gets target entity attribute names.
	/// </summary>
	[JsonPropertyName("items")]
	[Description("Target entity attribute names.")]
	[Required]
	public List<string> Items { get; init; } = [];
}

/// <summary>
/// MCP action contract that makes entity fields editable.
/// </summary>
public sealed record EntityMakeEditableBusinessRuleActionMcpContract : EntityFieldSelectionBusinessRuleActionMcpContract
{
	public EntityMakeEditableBusinessRuleActionMcpContract()
	{
	}

	public EntityMakeEditableBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeEditableBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that makes entity fields read-only.
/// </summary>
public sealed record EntityMakeReadOnlyBusinessRuleActionMcpContract : EntityFieldSelectionBusinessRuleActionMcpContract
{
	public EntityMakeReadOnlyBusinessRuleActionMcpContract()
	{
	}

	public EntityMakeReadOnlyBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeReadOnlyBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that makes entity fields required.
/// </summary>
public sealed record EntityMakeRequiredBusinessRuleActionMcpContract : EntityFieldSelectionBusinessRuleActionMcpContract
{
	public EntityMakeRequiredBusinessRuleActionMcpContract()
	{
	}

	public EntityMakeRequiredBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeRequiredBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that makes entity fields optional.
/// </summary>
public sealed record EntityMakeOptionalBusinessRuleActionMcpContract : EntityFieldSelectionBusinessRuleActionMcpContract
{
	public EntityMakeOptionalBusinessRuleActionMcpContract()
	{
	}

	public EntityMakeOptionalBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeOptionalBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that assigns constants, formulas, or attribute values to entity attributes.
/// </summary>
public sealed record EntitySetValuesBusinessRuleActionMcpContract : EntityBusinessRuleActionMcpContract
{
	public EntitySetValuesBusinessRuleActionMcpContract()
	{
	}

	public EntitySetValuesBusinessRuleActionMcpContract(List<BusinessRuleSetValueItem> items)
	{
		Items = items ?? [];
	}

	/// <summary>
	/// Gets target/value assignment items.
	/// </summary>
	[JsonPropertyName("items")]
	[Description("Target/value assignment items for Set values actions.")]
	[Required]
	public List<BusinessRuleSetValueItem> Items { get; init; } = [];

	internal override BusinessRuleAction ToBusinessRuleAction() => new SetValuesBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that applies dynamic filtering to a lookup field.
/// </summary>
public sealed record EntityApplyFilterBusinessRuleActionMcpContract : EntityBusinessRuleActionMcpContract
{
	/// <summary>
	/// Gets the target lookup attribute on the root entity.
	/// </summary>
	[JsonPropertyName("target")]
	[Description("Target lookup attribute on the root entity.")]
	[Required]
	public string Target { get; init; } = string.Empty;

	/// <summary>
	/// Gets the path inside the target lookup schema used for filtering.
	/// </summary>
	[JsonPropertyName("targetFilterPath")]
	[Description("Lookup-valued path inside the target lookup schema used for filtering. Must resolve to a Lookup attribute, not Guid, for example Country or Country.TimeZone")]
	[Required]
	public string TargetFilterPath { get; init; } = string.Empty;

	/// <summary>
	/// Gets the source lookup attribute on the root entity.
	/// </summary>
	[JsonPropertyName("source")]
	[Description("Source lookup attribute on the root entity.")]
	[Required]
	public string Source { get; init; } = string.Empty;

	/// <summary>
	/// Gets the optional path inside the source lookup schema used on the right side of the filter comparison.
	/// </summary>
	[JsonPropertyName("sourceFilterPath")]
	[Description("Optional lookup-valued path inside the source lookup schema used on the right side of the filter comparison. Must resolve to a Lookup attribute, not Guid.")]
	public string? SourceFilterPath { get; init; }

	/// <summary>
	/// Gets a value indicating whether the target lookup should be cleared when the source changes.
	/// </summary>
	[JsonPropertyName("clearValue")]
	[Description("When true, clears the target lookup when the source lookup value changes.")]
	public bool ClearValue { get; init; }

	/// <summary>
	/// Gets a value indicating whether the source lookup should be populated from the chosen target value.
	/// </summary>
	[JsonPropertyName("populateValue")]
	[Description("When true, populates the source lookup from the chosen target lookup value. Prefer true by default for standard dependent-lookup scenarios unless the user explicitly wants one-way filtering only.")]
	public bool PopulateValue { get; init; }

	internal override BusinessRuleAction ToBusinessRuleAction() => new ApplyFilterBusinessRuleAction(
		Target,
		TargetFilterPath,
		Source,
		SourceFilterPath,
		ClearValue,
		PopulateValue) { UId = UId };
}

/// <summary>
/// MCP action contract that applies a static ESQ filter to a lookup attribute on the entity.
/// </summary>
public sealed record EntityApplyStaticFilterBusinessRuleActionMcpContract : EntityBusinessRuleActionMcpContract
{
	/// <summary>
	/// Gets the target lookup attribute on the root entity whose dropdown is filtered.
	/// </summary>
	[JsonPropertyName("targetAttribute")]
	[Description("Target lookup attribute on the root entity. The lookup's reference schema is used as the filter root; rootSchemaName is never accepted from the caller.")]
	[Required]
	public string TargetAttribute { get; init; } = string.Empty;

	/// <summary>
	/// Gets the friendly filter definition.
	/// </summary>
	[JsonPropertyName("filter")]
	[Description("Friendly filter definition for apply-static-filter. Use get-guidance name=business-rule-filters for the full contract.")]
	[Required]
	public JsonElement Filter { get; init; }

	internal override BusinessRuleAction ToBusinessRuleAction() =>
		new ApplyStaticFilterBusinessRuleAction(TargetAttribute, Filter) { UId = UId };
}

/// <summary>
/// Page-variant of apply-static-filter exists only so payloads deserialize cleanly; page validator rejects it.
/// </summary>
/// <remarks>
/// Without it a page payload carrying the entity-only type fails in the JSON reader with the generic
/// "does not match the documented shape" error (the shape diagnosis cannot explain a polymorphic member), so the
/// agent never learns that a lookup filter is an entity rule. The page validator rejects it with that redirect.
/// The generated input schema still lists the type; the description says it is always rejected here.
/// </remarks>
[Description("Entity-only action, always rejected by the page tools: Freedom UI page rules have no lookup-filter action. Create a lookup filter with create-entity-business-rules.")]
public sealed record PageApplyStaticFilterBusinessRuleActionMcpContract : PageBusinessRuleActionMcpContract
{
	[JsonPropertyName("targetAttribute")]
	public string TargetAttribute { get; init; } = string.Empty;

	[JsonPropertyName("filter")]
	public JsonElement Filter { get; init; }

	internal override BusinessRuleAction ToBusinessRuleAction() =>
		new ApplyStaticFilterBusinessRuleAction(TargetAttribute, Filter) { UId = UId };
}

/// <summary>
/// MCP contract for a page-level Freedom UI business rule.
/// </summary>
public sealed record PageBusinessRuleMcpContract
{
	public PageBusinessRuleMcpContract()
	{
	}

	public PageBusinessRuleMcpContract(
		string caption,
		BusinessRuleConditionGroup condition,
		List<PageBusinessRuleActionMcpContract> actions)
	{
		Caption = caption;
		Condition = condition;
		Actions = actions;
	}

	/// <summary>
	/// Gets the business-rule caption shown to No-code developers.
	/// </summary>
	[JsonPropertyName("caption")]
	[Description("Business-rule caption shown to No-code developers.")]
	[Required]
	public string Caption { get; init; } = null!;

	/// <summary>
	/// Gets the top-level condition group.
	/// </summary>
	[JsonPropertyName("condition")]
	[Description("Top-level condition group. Supports one group with logicalOperation AND or OR.")]
	[Required]
	public BusinessRuleConditionGroup Condition { get; init; } = null!;

	/// <summary>
	/// Gets the page-level actions to execute when the condition group matches.
	/// </summary>
	[JsonPropertyName("actions")]
	[Description("One or more page-level actions to execute when the condition group matches.")]
	[Required]
	public List<PageBusinessRuleActionMcpContract> Actions { get; init; } = null!;

	[JsonPropertyName("name")]
	[Description("Internal unique rule name. Optional on create (generated when omitted); required match key for update.")]
	public string? Name { get; init; }

	[JsonPropertyName("enabled")]
	[Description("Whether the rule is active. Defaults to true on create; omitted on update preserves the existing value.")]
	public bool? Enabled { get; init; }

	/// <summary>
	/// Converts this MCP contract into the shared internal business-rule model.
	/// </summary>
	/// <returns>Shared business-rule model used by command services.</returns>
	public BusinessRule ToBusinessRule() {
		List<BusinessRuleAction> actions = [];
		foreach (PageBusinessRuleActionMcpContract? action in Actions ?? []) {
			actions.Add(action?.ToBusinessRuleAction()!);
		}

		return new BusinessRule(Caption, Condition, actions) { Name = Name, Enabled = Enabled };
	}
}

/// <summary>
/// Base MCP action contract for page-level business rules.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(PageHideElementBusinessRuleActionMcpContract), "hide-element")]
[JsonDerivedType(typeof(PageShowElementBusinessRuleActionMcpContract), "show-element")]
[JsonDerivedType(typeof(PageMakeEditableBusinessRuleActionMcpContract), "make-editable")]
[JsonDerivedType(typeof(PageMakeReadOnlyBusinessRuleActionMcpContract), "make-read-only")]
[JsonDerivedType(typeof(PageMakeRequiredBusinessRuleActionMcpContract), "make-required")]
[JsonDerivedType(typeof(PageMakeOptionalBusinessRuleActionMcpContract), "make-optional")]
[JsonDerivedType(typeof(PageApplyStaticFilterBusinessRuleActionMcpContract), "apply-static-filter")]
public abstract record PageBusinessRuleActionMcpContract
{
	protected PageBusinessRuleActionMcpContract()
	{
	}

	[JsonPropertyName("uId")]
	[Description("Stable action identity (GUID) returned by read. Pass it back on update to preserve block identity; omit on create to generate a fresh id.")]
	public string? UId { get; init; }

	internal abstract BusinessRuleAction ToBusinessRuleAction();
}

/// <summary>
/// Base MCP action contract for page element-selection actions.
/// </summary>
public abstract record PageElementSelectionBusinessRuleActionMcpContract : PageBusinessRuleActionMcpContract
{
	protected PageElementSelectionBusinessRuleActionMcpContract()
	{
	}

	protected PageElementSelectionBusinessRuleActionMcpContract(List<string> items)
	{
		Items = items ?? [];
	}

	/// <summary>
	/// Gets target page element names.
	/// </summary>
	[JsonPropertyName("items")]
	[Description("Target page element names from recursive viewConfig.")]
	[Required]
	public List<string> Items { get; init; } = [];
}

/// <summary>
/// MCP action contract that hides page elements.
/// </summary>
public sealed record PageHideElementBusinessRuleActionMcpContract : PageElementSelectionBusinessRuleActionMcpContract
{
	public PageHideElementBusinessRuleActionMcpContract()
	{
	}

	public PageHideElementBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new HideElementBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that shows page elements.
/// </summary>
public sealed record PageShowElementBusinessRuleActionMcpContract : PageElementSelectionBusinessRuleActionMcpContract
{
	public PageShowElementBusinessRuleActionMcpContract()
	{
	}

	public PageShowElementBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new ShowElementBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that makes page elements editable.
/// </summary>
public sealed record PageMakeEditableBusinessRuleActionMcpContract : PageElementSelectionBusinessRuleActionMcpContract
{
	public PageMakeEditableBusinessRuleActionMcpContract()
	{
	}

	public PageMakeEditableBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeEditableBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that makes page elements read-only.
/// </summary>
public sealed record PageMakeReadOnlyBusinessRuleActionMcpContract : PageElementSelectionBusinessRuleActionMcpContract
{
	public PageMakeReadOnlyBusinessRuleActionMcpContract()
	{
	}

	public PageMakeReadOnlyBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeReadOnlyBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that makes page elements required.
/// </summary>
public sealed record PageMakeRequiredBusinessRuleActionMcpContract : PageElementSelectionBusinessRuleActionMcpContract
{
	public PageMakeRequiredBusinessRuleActionMcpContract()
	{
	}

	public PageMakeRequiredBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeRequiredBusinessRuleAction(Items ?? []) { UId = UId };
}

/// <summary>
/// MCP action contract that makes page elements optional.
/// </summary>
public sealed record PageMakeOptionalBusinessRuleActionMcpContract : PageElementSelectionBusinessRuleActionMcpContract
{
	public PageMakeOptionalBusinessRuleActionMcpContract()
	{
	}

	public PageMakeOptionalBusinessRuleActionMcpContract(List<string> items) : base(items)
	{
	}

	internal override BusinessRuleAction ToBusinessRuleAction() => new MakeOptionalBusinessRuleAction(Items ?? []) { UId = UId };
}

[McpServerToolType]
public sealed class CreatePageBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string BusinessRuleCreateToolName = "create-page-business-rules";

	/// <summary>
	/// Creates one or more Freedom UI business rules in a single batch call.
	/// </summary>
	/// <remarks>
	/// The declared return type is <see cref="object"/> because the method returns one of two shapes:
	/// a <see cref="BusinessRuleBatchResponse"/> with per-rule <c>succeeded</c>/<c>failed</c>/<c>results</c>
	/// on the normal (resolved-environment) path, or a <see cref="CommandExecutionResult"/> envelope when
	/// the environment cannot be resolved. The typed values are always delivered through the MCP text
	/// Content channel; schema-strict clients should not rely on a single SDK-derived output schema.
	/// </remarks>
	[McpServerTool(Name = BusinessRuleCreateToolName, ReadOnly = false, Destructive = true, Idempotent = false,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Creates one or more page-level Freedom UI business rules on a single page in ONE batch call (one configuration rebuild for the whole batch) that change page element visibility, editability, or required state. Pass every rule for the same page in the 'rules' array and prefer one batch call over many single-rule calls; a failed rule does not abort the others and the response reports per-rule status. Lookup filters are entity rules only (create-entity-business-rules): page rules have no lookup-filter action. Before calling, read get-guidance business-rules and get-tool-contract for create-page-business-rules.")]
	public object BusinessRuleCreate(
		[Description("Parameters: environment-name, package-name, page-schema-name, rules (all required).")]
		[Required]
		CreatePageBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName }, () => CreateRules(args));

	private object CreateRules(CreatePageBusinessRulesArgs args) {
		// The request-shape check runs BEFORE the environment is resolved and names EVERY missing field in one
		// message (PR #1352 review): the executor resolves the environment first, so an unknown environment
		// name would answer ahead of the identity fields and hide which ones the caller forgot — and checking
		// only the collection field cost the caller one failed call per field (issue #1305, point 3).
		string? requestShapeError = BusinessRuleBatchValidation.MissingRequestFieldsError(
			IsTargetSiteMissing(args.EnvironmentName), args.PackageName, args.EffectivePageSchemaName,
			"page-schema-name", "rules", args.Rules?.Count ?? 0);
		if (requestShapeError is not null) {
			return BusinessRuleBatchResponse.RequestError(requestShapeError);
		}

		return BusinessRuleToolExecutor.Execute<IPageBusinessRuleService>(
			commandResolver,
			args.EnvironmentName,
			service => BusinessRuleBatchResponse.From(service.Create(new BusinessRulesBatchRequest(
				args.PackageName,
				args.EffectivePageSchemaName,
				// A null array element must not collapse the whole batch: keep it as a null entry so the
				// service isolates it as a single failed item instead of throwing during the projection.
				args.Rules.Select(rule => rule?.ToBusinessRule()!).ToList())), "create", args.EffectivePageSchemaName),
			// A create-time failure is reported per-rule (not as a request-level error) so a batch-wide
			// exception still lands as one failed item per input rule.
			message => BusinessRuleBatchResponse.From(args.Rules
				.Select(rule => new BusinessRuleBatchItemResult(rule?.Caption ?? string.Empty, false, null, message))
				.ToList(), "create", args.EffectivePageSchemaName));
	}
}

/// <summary>
/// The page a page-level business-rule tool targets, shared by every such tool's MCP arguments so the
/// canonical <c>page-schema-name</c> field and its <c>schema-name</c> alias are declared - and resolved -
/// in exactly one place. A per-tool copy is what let the alias be accepted by some page tools and silently
/// ignored by others.
/// </summary>
public abstract record PageBusinessRuleTargetArgs {

	[JsonPropertyName("page-schema-name")]
	[Description("Target Freedom UI page schema name. Alias: 'schema-name'.")]
	public string? PageSchemaName { get; init; }

	[JsonPropertyName("schema-name")]
	[Description("Alias for page-schema-name; page-schema-name wins when both are supplied.")]
	[McpArgumentAlias("page-schema-name", McpArgumentAliasAttribute.Accepted,
		"Read as page-schema-name; page-schema-name wins when both are supplied.")]
	public string? SchemaNameAlias { get; init; }

	/// <summary>
	/// The page schema name to act on: the canonical <c>page-schema-name</c> when supplied,
	/// otherwise the <c>schema-name</c> alias.
	/// </summary>
	internal string? EffectivePageSchemaName =>
		string.IsNullOrWhiteSpace(PageSchemaName) ? SchemaNameAlias : PageSchemaName;
}

/// <summary>
/// MCP argument wrapper for batch page-level business-rule creation.
/// </summary>
public sealed record CreatePageBusinessRulesArgs : PageBusinessRuleTargetArgs {
	/// <summary>
	/// Gets the registered Creatio environment name.
	/// </summary>
	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	/// <summary>
	/// Gets the target package name on the Creatio environment.
	/// </summary>
	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment.")]
	[Required]
	public string PackageName { get; init; } = null!;

	/// <summary>
	/// Gets the structured page business-rule definitions to create in one batch.
	/// </summary>
	[JsonPropertyName("rules")]
	[Description("One or more structured page business-rule definitions to create on this page in a single batch (saved with one configuration rebuild). Action items are page element names from bundle.viewConfig. " + PageBusinessRuleContractText.ConditionAttributes)]
	[Required]
	public List<PageBusinessRuleMcpContract> Rules { get; init; } = [];
}

internal static class BusinessRuleToolExecutor {

	/// <summary>
	/// Shared resolve-then-execute path for every business-rule tool. The environment is resolved BEFORE
	/// <paramref name="execute"/> runs so an unknown or unreachable environment surfaces as the standard
	/// command-execution envelope (exit code 1) referencing the requested environment, instead of being
	/// folded into per-rule batch results that would serialize with an implicit success exit code
	/// (ENG-91830 / ENG-91825). A failure inside <paramref name="execute"/> is turned into a response by
	/// <paramref name="requestError"/> — the tool decides whether that is a request-level error or a
	/// per-item batch failure.
	/// <para>
	/// Story 19 (ENG-95262): every caller must already be inside the OPTIONS-AWARE
	/// <c>BaseTool.ExecuteWithCleanLog(EnvironmentOptions, …)</c> for the SAME environment name, and must
	/// pass <c>commandResolver</c> to its <c>BaseTool</c> base constructor. This method resolves and calls
	/// a real per-tenant service, so running it under
	/// <see cref="McpToolExecutionLock.SharedFallbackKey"/> — which is what both the environment-less
	/// overload and a base constructor with no resolver produce — would serialize every unrelated tenant
	/// behind one business-rule call.
	/// </para>
	/// </summary>
	internal static object Execute<TService>(
		IToolCommandResolver commandResolver,
		string environmentName,
		Func<TService, object> execute,
		Func<string, object> requestError) where TService : class {
		EnvironmentOptions options = new() { Environment = environmentName };
		TService service;
		try {
			service = commandResolver.Resolve<TService>(options);
		} catch (EnvironmentResolutionException exception) {
			return CommandExecutionResult.FromResolverError(exception);
		} catch (Exception exception) {
			// Unexpected resolve/bootstrap failure → exit code -1 envelope (mirrors
			// BaseTool.InternalExecute) so a real bug is not swallowed by the MCP SDK generic error.
			return CommandExecutionResult.FromException(exception,
				redactSensitive: McpPassthroughRedaction.IsPassthroughKey(commandResolver.GetTenantKey(options)));
		}

		try {
			return execute(service);
		} catch (Exception exception) {
			return requestError(exception.Message);
		}
	}
}

[McpServerToolType]
public sealed class ReadEntityBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver) {

	internal const string ToolName = "read-entity-business-rules";

	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Reads ALL entity-level Freedom UI business rules persisted for an entity schema (full package hierarchy, so inherited rules are included). " +
		"Each rule is returned in the create/update contract shape with 'name', 'enabled', and block 'uId's — pass those uIds back to update-entity-business-rules so the platform stores a short diff. " +
		"apply-static-filter rules read back with the same friendly 'filter' shape used to create them. " +
		"Call this BEFORE updating or deleting rules to obtain exact rule names and uIds.")]
	public object BusinessRulesRead(
		[Description("environment-name, package-name, entity-schema-name (all required).")]
		[Required]
		ReadEntityBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName },
			() => BusinessRuleToolExecutor.Execute<IEntityBusinessRuleService>(
				commandResolver,
				args.EnvironmentName,
				service => BusinessRulesReadResponse.From(service.Read(
					new BusinessRulesReadRequest(args.PackageName, args.EntitySchemaName))),
				BusinessRulesReadResponse.RequestError));
}

public sealed record ReadEntityBusinessRulesArgs {

	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment.")]
	[Required]
	public string PackageName { get; init; } = null!;

	[JsonPropertyName("entity-schema-name")]
	[Description("Target entity schema name.")]
	[Required]
	public string EntitySchemaName { get; init; } = null!;
}

[McpServerToolType]
public sealed class ReadPageBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "read-page-business-rules";

	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Reads ALL page-level Freedom UI business rules persisted for a page schema (full package hierarchy, so inherited rules are included). " +
		"Each rule is returned in the create/update contract shape with 'name', 'enabled', and block 'uId's — pass those uIds back to update-page-business-rules so the platform stores a short diff. " +
		"Call this BEFORE updating or deleting rules to obtain exact rule names and uIds.")]
	public object BusinessRulesRead(
		[Description("environment-name, package-name, page-schema-name (all required).")]
		[Required]
		ReadPageBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName }, () => {
			// The missing-field check runs BEFORE the environment is resolved: an unknown environment name
			// would otherwise answer first and hide which identity fields the caller forgot, costing a
			// round trip per field (issue #1305, point 3). The same aggregate the other three page tools use,
			// so all four report one message and none of them omits `environment-name` (PR #1352 review).
			string? missingFieldsError = BusinessRuleBatchValidation.MissingRequestFieldsError(
				IsTargetSiteMissing(args.EnvironmentName), args.PackageName, args.EffectivePageSchemaName,
				"page-schema-name", null, 0);
			return missingFieldsError is not null
				? BusinessRulesReadResponse.RequestError(missingFieldsError)
				: BusinessRuleToolExecutor.Execute<IPageBusinessRuleService>(
					commandResolver,
					args.EnvironmentName,
					service => BusinessRulesReadResponse.From(service.Read(
						new BusinessRulesReadRequest(args.PackageName, args.EffectivePageSchemaName))),
					BusinessRulesReadResponse.RequestError);
		});
}

public sealed record ReadPageBusinessRulesArgs : PageBusinessRuleTargetArgs {

	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment.")]
	[Required]
	public string PackageName { get; init; } = null!;

}

[McpServerToolType]
public sealed class UpdateEntityBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver) {

	internal const string ToolName = "update-entity-business-rules";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Updates one or more entity-level Freedom UI business rules on a single entity schema in ONE batch call (one configuration rebuild for the whole batch). " +
		"Each rule REQUIRES 'name' (the match key — read it with read-entity-business-rules first) and fully replaces the matched rule's definition; there is no partial patch. " +
		"Pass the block 'uId's returned by read to preserve identity of unchanged conditions/expressions/actions so the platform stores a short diff; omit 'enabled' to keep the current value, or set it to enable/disable the rule. " +
		"An unknown name fails only that rule; the rest of the batch still saves. " +
		"Read get-guidance `business-rules` and get-tool-contract `update-entity-business-rules` before calling.")]
	public object BusinessRulesUpdate(
		[Description("environment-name, package-name, entity-schema-name, rules (all required; every rule requires name).")]
		[Required]
		UpdateEntityBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName }, () => UpdateRules(args));

	private object UpdateRules(UpdateEntityBusinessRulesArgs args) {
		if (args.Rules is not { Count: > 0 }) {
			return BusinessRuleBatchResponse.RequestError("rules is required and must contain at least one rule.");
		}

		return BusinessRuleToolExecutor.Execute<IEntityBusinessRuleService>(
			commandResolver,
			args.EnvironmentName,
			service => BusinessRuleBatchResponse.From(service.Update(new BusinessRulesBatchRequest(
				args.PackageName,
				args.EntitySchemaName,
				args.Rules.Select(rule => rule?.ToBusinessRule()!).ToList())), "update", args.EntitySchemaName),
			BusinessRuleBatchResponse.RequestError);
	}
}

public sealed record UpdateEntityBusinessRulesArgs {

	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment where the layered rule diff is stored.")]
	[Required]
	public string PackageName { get; init; } = null!;

	[JsonPropertyName("entity-schema-name")]
	[Description("Target entity schema name.")]
	[Required]
	public string EntitySchemaName { get; init; } = null!;

	[JsonPropertyName("rules")]
	[Description("Full replacement definitions for existing rules, matched by 'name'. Include block uIds from read-entity-business-rules to preserve unchanged-block identity.")]
	[Required]
	public List<EntityBusinessRuleMcpContract> Rules { get; init; } = [];
}

[McpServerToolType]
public sealed class UpdatePageBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "update-page-business-rules";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Updates one or more page-level Freedom UI business rules on a single page schema in ONE batch call (one configuration rebuild for the whole batch). " +
		"Each rule REQUIRES 'name' (the match key — read it with read-page-business-rules first) and fully replaces the matched rule's definition; there is no partial patch. " +
		"Pass the block 'uId's returned by read to preserve identity of unchanged conditions/expressions/actions so the platform stores a short diff; omit 'enabled' to keep the current value, or set it to enable/disable the rule. " +
		"An unknown name fails only that rule; the rest of the batch still saves. " +
		"Read get-guidance `business-rules` and get-tool-contract `update-page-business-rules` before calling.")]
	public object BusinessRulesUpdate(
		[Description("environment-name, package-name, page-schema-name, rules (all required; every rule requires name).")]
		[Required]
		UpdatePageBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName }, () => UpdateRules(args));

	private object UpdateRules(UpdatePageBusinessRulesArgs args) {
		// The request-shape check runs BEFORE the environment is resolved and names EVERY missing field in one
		// message (PR #1352 review): the executor resolves the environment first, so an unknown environment
		// name would answer ahead of the identity fields and hide which ones the caller forgot — and checking
		// only the collection field cost the caller one failed call per field (issue #1305, point 3).
		string? requestShapeError = BusinessRuleBatchValidation.MissingRequestFieldsError(
			IsTargetSiteMissing(args.EnvironmentName), args.PackageName, args.EffectivePageSchemaName,
			"page-schema-name", "rules", args.Rules?.Count ?? 0);
		if (requestShapeError is not null) {
			return BusinessRuleBatchResponse.RequestError(requestShapeError);
		}

		return BusinessRuleToolExecutor.Execute<IPageBusinessRuleService>(
			commandResolver,
			args.EnvironmentName,
			service => BusinessRuleBatchResponse.From(service.Update(new BusinessRulesBatchRequest(
				args.PackageName,
				args.EffectivePageSchemaName,
				args.Rules.Select(rule => rule?.ToBusinessRule()!).ToList())), "update", args.EffectivePageSchemaName),
			BusinessRuleBatchResponse.RequestError);
	}
}

public sealed record UpdatePageBusinessRulesArgs : PageBusinessRuleTargetArgs {

	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment where the layered rule diff is stored.")]
	[Required]
	public string PackageName { get; init; } = null!;

	[JsonPropertyName("rules")]
	[Description("Full replacement definitions for existing rules, matched by 'name'. Include block uIds from read-page-business-rules to preserve unchanged-block identity.")]
	[Required]
	public List<PageBusinessRuleMcpContract> Rules { get; init; } = [];
}

[McpServerToolType]
public sealed class DeleteEntityBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver) {

	internal const string ToolName = "delete-entity-business-rules";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Deletes one or more entity-level Freedom UI business rules by internal rule name in ONE batch call (one configuration rebuild for the whole batch). " +
		"Rule names come from read-entity-business-rules. Autogenerated apply-filter helper rules of a deleted rule are removed automatically. " +
		"Rules inherited from base packages are matched too — deleting one stores a layered removal in the target package. " +
		"An unknown name fails only that entry; the rest of the batch still deletes.")]
	public object BusinessRulesDelete(
		[Description("environment-name, package-name, entity-schema-name, rule-names (all required).")]
		[Required]
		DeleteEntityBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName }, () => DeleteRules(args));

	private object DeleteRules(DeleteEntityBusinessRulesArgs args) {
		if (args.RuleNames is not { Count: > 0 }) {
			return BusinessRuleBatchResponse.RequestError(
				"rule-names is required and must contain at least one rule name.");
		}

		return BusinessRuleToolExecutor.Execute<IEntityBusinessRuleService>(
			commandResolver,
			args.EnvironmentName,
			service => BusinessRuleBatchResponse.From(service.Delete(new BusinessRulesDeleteRequest(
				args.PackageName,
				args.EntitySchemaName,
				args.RuleNames)), "delete", args.EntitySchemaName),
			BusinessRuleBatchResponse.RequestError);
	}
}

public sealed record DeleteEntityBusinessRulesArgs {

	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment.")]
	[Required]
	public string PackageName { get; init; } = null!;

	[JsonPropertyName("entity-schema-name")]
	[Description("Target entity schema name.")]
	[Required]
	public string EntitySchemaName { get; init; } = null!;

	[JsonPropertyName("rule-names")]
	[Description("Internal rule names to delete (from read-entity-business-rules), not captions.")]
	[Required]
	public List<string> RuleNames { get; init; } = [];
}

[McpServerToolType]
public sealed class DeletePageBusinessRuleTool(
	IToolCommandResolver commandResolver,
	ILogger logger,
	ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<EnvironmentNameOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "delete-page-business-rules";

	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true,
		OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Deletes one or more page-level Freedom UI business rules by internal rule name in ONE batch call (one configuration rebuild for the whole batch). " +
		"Rule names come from read-page-business-rules. " +
		"Rules inherited from base packages are matched too — deleting one stores a layered removal in the target package. " +
		"An unknown name fails only that entry; the rest of the batch still deletes.")]
	public object BusinessRulesDelete(
		[Description("environment-name, package-name, page-schema-name, rule-names (all required).")]
		[Required]
		DeletePageBusinessRulesArgs args) =>
		ExecuteWithCleanLog(new EnvironmentOptions { Environment = args.EnvironmentName }, () => DeleteRules(args));

	private object DeleteRules(DeletePageBusinessRulesArgs args) {
		// The request-shape check runs BEFORE the environment is resolved and names EVERY missing field in one
		// message (PR #1352 review): the executor resolves the environment first, so an unknown environment
		// name would answer ahead of the identity fields and hide which ones the caller forgot — and checking
		// only the collection field cost the caller one failed call per field (issue #1305, point 3).
		string? requestShapeError = BusinessRuleBatchValidation.MissingRequestFieldsError(
			IsTargetSiteMissing(args.EnvironmentName), args.PackageName, args.EffectivePageSchemaName,
			"page-schema-name", "rule-names", args.RuleNames?.Count ?? 0);
		if (requestShapeError is not null) {
			return BusinessRuleBatchResponse.RequestError(requestShapeError);
		}

		return BusinessRuleToolExecutor.Execute<IPageBusinessRuleService>(
			commandResolver,
			args.EnvironmentName,
			service => BusinessRuleBatchResponse.From(service.Delete(new BusinessRulesDeleteRequest(
				args.PackageName,
				args.EffectivePageSchemaName,
				args.RuleNames)), "delete", args.EffectivePageSchemaName),
			BusinessRuleBatchResponse.RequestError);
	}
}

public sealed record DeletePageBusinessRulesArgs : PageBusinessRuleTargetArgs {

	[JsonPropertyName("environment-name")]
	[Description(McpToolDescriptions.EnvironmentName)]
	[Required]
	public string EnvironmentName { get; init; } = null!;

	[JsonPropertyName("package-name")]
	[Description("Target package name on the Creatio environment.")]
	[Required]
	public string PackageName { get; init; } = null!;

	[JsonPropertyName("rule-names")]
	[Description("Internal rule names to delete (from read-page-business-rules), not captions.")]
	[Required]
	public List<string> RuleNames { get; init; } = [];
}
