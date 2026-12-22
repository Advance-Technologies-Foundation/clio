using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Command.BusinessRules;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Response for every batch business-rule tool (create / update / delete, entity and page). Carries an
/// aggregate succeeded/failed summary plus a per-item result array so a partial failure never hides the
/// items that did succeed. The operation is named by the tool, so the count field stays neutral.
/// </summary>
public sealed record BusinessRuleBatchResponse {

	/// <summary>Gets the number of items that succeeded.</summary>
	[JsonPropertyName("succeeded")]
	[Description("Number of items that succeeded.")]
	public int Succeeded { get; init; }

	/// <summary>Gets the number of items that failed.</summary>
	[JsonPropertyName("failed")]
	[Description("Number of items that failed.")]
	public int Failed { get; init; }

	/// <summary>
	/// Gets the number of failed items the site may have kept: they were sent in an add-on save that failed, and their
	/// diagnostic's side effect is <c>unknown</c>. A subset of <see cref="Failed"/>. It follows <see cref="Failed"/> so a host that reads only
	/// the head of a long answer finds it (APD-21125).
	/// </summary>
	[JsonPropertyName("unverified")]
	[Description("Failed items the site may have kept, a subset of 'failed': sent in an add-on save that failed, so "
		+ "their diagnostic's side-effect is unknown. Read the rules back before sending them again. The other failed "
		+ "items have side-effect not-attempted: refused before the save, nothing changed on the site.")]
	public int Unverified { get; init; }

	/// <summary>Gets the per-item outcomes, one entry per input item, in input order.</summary>
	[JsonPropertyName("results")]
	[Description("Per-item outcomes, in input order.")]
	public IReadOnlyList<BusinessRuleResultDto> Results { get; init; } = [];

	/// <summary>Gets a request-level error that prevented the whole batch from running.</summary>
	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Request-level error that prevented the whole batch from running.")]
	public string? Error { get; init; }

	/// <summary>Builds a response from per-item batch outcomes.</summary>
	/// <param name="items">The per-item outcomes, in input order.</param>
	/// <param name="operation">The write the tool performs: create, update or delete.</param>
	/// <param name="schemaName">The entity or page schema whose add-on holds the rules.</param>
	public static BusinessRuleBatchResponse From(IReadOnlyList<BusinessRuleBatchItemResult> items, string operation,
		string schemaName) {
		IReadOnlyList<BusinessRuleResultDto> results = items
			.Select((item, index) => new BusinessRuleResultDto {
				Name = item.Name,
				Success = item.Success,
				RuleName = item.RuleName,
				Error = item.Error,
				FilterMatchCount = item.FilterMatchCount,
				Warning = item.Warning,
				Warnings = item.Warnings is { Count: > 0 } ? item.Warnings : null,
				Diagnostic = item.Success ? null : DiagnosticOf(item.Unverified, operation, schemaName, index)
			})
			.ToList();
		return new BusinessRuleBatchResponse {
			Succeeded = results.Count(result => result.Success),
			Failed = results.Count(result => !result.Success),
			Unverified = results.Count(result => result.Diagnostic is { WriteAttempted: true }),
			Results = results
		};
	}

	/// <summary>
	/// The data-write diagnostic of a failed rule: sent in an add-on save that failed, so neither the answer nor the
	/// side effect is known; or refused before the save and never sent. The message stays on the item's
	/// <c>error</c>, as beside a site-response diagnostic.
	/// </summary>
	private static DataWriteDiagnostic DiagnosticOf(bool sentInFailedSave, string operation, string schemaName,
		int index) =>
		DataWriteDiagnostic.Create(operation, schemaName, index, sentInFailedSave, false, false, null);

	/// <summary>Builds a response for a request-level failure (no per-item work was attempted).</summary>
	public static BusinessRuleBatchResponse RequestError(string message) =>
		new() { Error = message };
}

public sealed record BusinessRulesReadResponse {

	[JsonPropertyName("count")]
	[Description("Number of rules returned.")]
	public int Count { get; init; }

	[JsonPropertyName("rules")]
	[Description("Persisted business rules in the create/update contract shape, including name, enabled, and block uIds for update round-trips.")]
	public IReadOnlyList<BusinessRule> Rules { get; init; } = [];

	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Request-level error that prevented the read.")]
	public string? Error { get; init; }

	public static BusinessRulesReadResponse From(IReadOnlyList<BusinessRule> rules) =>
		new() { Count = rules.Count, Rules = rules };

	public static BusinessRulesReadResponse RequestError(string message) =>
		new() { Error = message };
}

/// <summary>Per-item outcome inside a <see cref="BusinessRuleBatchResponse"/>.</summary>
public sealed record BusinessRuleResultDto {

	[JsonPropertyName("name")]
	[Description("Caller-supplied item identifier: the rule caption for create, the internal rule name for update/delete.")]
	public string Name { get; init; } = string.Empty;

	[JsonPropertyName("success")]
	[Description("Whether the operation succeeded for this item.")]
	public bool Success { get; init; }

	[JsonPropertyName("ruleName")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Internal rule name when the item succeeded (generated on create; the match key on update/delete).")]
	public string? RuleName { get; init; }

	/// <summary>Gets the failure reason when not created.</summary>
	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("The failure reason when not created.")]
	public string? Error { get; init; }

	/// <summary>Gets what a failed item's write got to, as every data-write tool reports it; absent on success.</summary>
	[JsonPropertyName("diagnostic")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("On a failed item: item-index, write-attempted, transport-outcome, side-effect and retry-advice. "
		+ "side-effect not-attempted = refused before the save, nothing changed; unknown = sent in an add-on save that "
		+ "failed, so read the rules back before sending it again.")]
	public DataWriteDiagnostic? Diagnostic { get; init; }

	[JsonPropertyName("filterMatchCount")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("apply-static-filter only: how many records of the target lookup the filter matched on the environment when the rule was checked.")]
	public int? FilterMatchCount { get; init; }

	[JsonPropertyName("warning")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Set when something about the rule could not be checked (for apply-static-filter: the filter could not be run on the environment).")]
	public string? Warning { get; init; }

	/// <summary>Gets advisory findings about a saved rule; absent when there are none.</summary>
	[JsonPropertyName("warnings")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Advisory findings about a saved rule, for example a rule another rule already covers. The rule is saved.")]
	public IReadOnlyList<string>? Warnings { get; init; }
}
