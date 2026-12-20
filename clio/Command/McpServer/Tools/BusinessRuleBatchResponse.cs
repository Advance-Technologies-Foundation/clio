using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;
using Clio.Command.BusinessRules;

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
	/// Gets the number of failed items the site may have kept: they were sent in an add-on save that failed. A subset
	/// of <see cref="Failed"/>. It follows <see cref="Failed"/> so a host that reads only the head of a long answer
	/// finds it (APD-21125).
	/// </summary>
	[JsonPropertyName("unverified")]
	[Description("Failed items the site may have kept, a subset of 'failed': they were sent in an add-on save that "
		+ "failed. Read the rules back before sending them again. The other failed items were refused before the save "
		+ "and changed nothing on the site.")]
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
	public static BusinessRuleBatchResponse From(IReadOnlyList<BusinessRuleBatchItemResult> items) {
		IReadOnlyList<BusinessRuleResultDto> results = items
			.Select(item => new BusinessRuleResultDto {
				Name = item.Name,
				Success = item.Success,
				RuleName = item.RuleName,
				Error = item.Error,
				FilterMatchCount = item.FilterMatchCount,
				Warning = item.Warning,
				Warnings = item.Warnings is { Count: > 0 } ? item.Warnings : null,
				Unverified = !item.Success && item.Unverified ? true : null
			})
			.ToList();
		return new BusinessRuleBatchResponse {
			Succeeded = results.Count(result => result.Success),
			Failed = results.Count(result => !result.Success),
			Unverified = results.Count(result => result.Unverified == true),
			Results = results
		};
	}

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

	/// <summary>Gets whether a failed item was sent in an add-on save that failed; absent otherwise.</summary>
	[JsonPropertyName("unverified")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("true on a failed item sent in an add-on save that failed: the site may have kept it, so read the "
		+ "rules back before sending it again. Absent on a failed item refused before the save, which changed nothing "
		+ "on the site.")]
	public bool? Unverified { get; init; }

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
