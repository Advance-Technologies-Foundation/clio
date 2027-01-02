using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clio.Command.BusinessRules;

/// <summary>
/// ENG-94586: finds <c>show-element</c> rules on elements the page shows anyway, so
/// <c>create-page-business-rules</c> and <c>update-page-business-rules</c> can warn about them at save time.
/// </summary>
/// <remarks>
/// A page state rule sets the state while its condition is true and returns the element to its own state when it
/// turns false. An element is visible unless the page hides it, so "show when X" on such an element never changes
/// the page: the element is also visible when X is false. An element is skipped when its <c>visible</c> is
/// <c>false</c> or a binding, or when an enabled rule of the page hides it. The check never rejects a rule.
/// </remarks>
internal static class PageBusinessRuleVisibility {

	internal const string RuleAlreadyVisible = "already-visible";

	private const string VisiblePropertyName = "visible";

	/// <summary>
	/// Returns the warnings for each incoming rule, in input order (an empty list when there is nothing to say).
	/// </summary>
	/// <param name="viewConfig">The merged view config of the page.</param>
	/// <param name="stored">The rules already saved on the page; a rule of the batch replaces its stored copy.</param>
	/// <param name="incoming">The rules being created or updated, in batch order; a <see langword="null"/> entry
	/// gets no warnings.</param>
	public static IReadOnlyList<IReadOnlyList<string>> Analyze(JsonNode? viewConfig,
		IReadOnlyList<BusinessRule> stored, IReadOnlyList<BusinessRule?> incoming) {
		(IReadOnlyList<BusinessRule> untouched, IReadOnlyList<BusinessRule?> effective) =
			PageBusinessRuleRedundancy.Reconcile(stored, incoming);
		HashSet<string> visible = GetVisibleByDefault(viewConfig);
		visible.ExceptWith(untouched.Concat(effective)
			.Where(rule => rule is { Enabled: not false })
			.SelectMany(rule => GetItems<HideElementBusinessRuleAction>(rule!)));
		return effective.Select(rule => FindWarnings(rule, visible)).ToList();
	}

	private static IReadOnlyList<string> FindWarnings(BusinessRule? rule, IReadOnlySet<string> visible) {
		if (rule is null or { Enabled: false }) {
			return [];
		}
		List<string> items = GetItems<ShowElementBusinessRuleAction>(rule)
			.Where(visible.Contains)
			.Distinct(StringComparer.Ordinal)
			.ToList();
		if (items.Count == 0) {
			return [];
		}
		string names = string.Join(", ", items.Select(item => $"'{item}'"));
		return [
			$"{RuleAlreadyVisible} — rule '{rule.Caption}' shows {names}, but the page shows it anyway: it stays visible "
			+ "when the condition is false. For \"visible only when the condition is true\" keep the rule and set "
			+ "\"visible\": false on the element in the page body, or replace the rule with one hide-element rule on the "
			+ "negated condition (add OR is-not-filled-in for a field that can be empty)."
		];
	}

	private static IEnumerable<string> GetItems<TAction>(BusinessRule rule)
		where TAction : FieldSelectionBusinessRuleAction =>
		(rule.Actions ?? []).OfType<TAction>().SelectMany(action => action.Items ?? []);

	private static HashSet<string> GetVisibleByDefault(JsonNode? viewConfig) {
		var visible = new HashSet<string>(StringComparer.Ordinal);
		var changeable = new HashSet<string>(StringComparer.Ordinal);
		foreach ((_, string name, JsonObject element) in ViewConfigTraversal.EnumerateNamedElements(viewConfig)) {
			JsonNode? state = element[VisiblePropertyName];
			(state is null || state.GetValueKind() == JsonValueKind.True ? visible : changeable).Add(name);
		}
		visible.ExceptWith(changeable);
		return visible;
	}
}
