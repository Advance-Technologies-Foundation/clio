namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using JsonIgnoreAttribute = System.Text.Json.Serialization.JsonIgnoreAttribute;

/// <summary>
/// One page button that can complete a Pre-configured page process element.
/// </summary>
[DataContract]
public sealed class ProcessPageButton {
	/// <summary>
	/// Gets or sets the button's view-element name on the page — the identity the process element stores.
	/// </summary>
	[DataMember(Name = "name")]
	[JsonProperty("name")]
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>
	/// Gets or sets the caption the process designer records: the page button's resolved caption and the element
	/// name, joined as <c>"Save | SaveButton"</c>.
	/// </summary>
	[DataMember(Name = "caption")]
	[JsonProperty("caption")]
	[JsonPropertyName("caption")]
	public string Caption { get; set; }

	/// <summary>
	/// Gets or sets the page event that completes the page. Always <c>clicked</c> — the designer records no other,
	/// and the value also forms the element's stored tag.
	/// </summary>
	[DataMember(Name = "event")]
	[JsonProperty("event")]
	[JsonPropertyName("event")]
	public string Event { get; set; }

	/// <summary>
	/// Gets or sets the page requests the button's click handler issues (for example
	/// <c>crt.SaveRecordRequest</c>). Empty when the button declares no handler.
	/// </summary>
	[DataMember(Name = "requests")]
	[JsonProperty("requests")]
	[JsonPropertyName("requests")]
	public List<string> Requests { get; set; }

	/// <summary>
	/// Gets or sets a value indicating whether the entry is an item of a button's menu rather than a button. The
	/// shell completes a process step only from a <c>crt.Button</c>, so a menu item never completes one. Internal
	/// to clio: menu items are not reported as candidates, so the value is not part of the response.
	/// </summary>
	[JsonIgnore]
	internal bool IsMenuItem => MenuItemType is not null;

	/// <summary>
	/// Gets or sets the type of the menu entry (<c>crt.MenuItem</c> when the page names none), or <c>null</c> for a
	/// button.
	/// </summary>
	[JsonIgnore]
	internal string MenuItemType { get; set; }
}

/// <summary>
/// One page-scoped entity data source of a page. Each becomes an element parameter carrying the id of the record
/// the page added or modified.
/// </summary>
[DataContract]
public sealed class ProcessPageDataSource {
	/// <summary>Gets or sets the data source's name on the page (for example <c>PDS</c>).</summary>
	[DataMember(Name = "name")]
	[JsonProperty("name")]
	[JsonPropertyName("name")]
	public string Name { get; set; }

	/// <summary>Gets or sets the entity the data source reads and writes.</summary>
	[DataMember(Name = "entitySchemaName")]
	[JsonProperty("entitySchemaName")]
	[JsonPropertyName("entitySchemaName")]
	public string EntitySchemaName { get; set; }
}

/// <summary>
/// The facts a Pre-configured page process element needs about a Freedom UI page.
/// </summary>
[DataContract]
public sealed class ProcessPageFactsResponse {
	/// <summary>Gets or sets a value indicating whether the request succeeded.</summary>
	[DataMember(Name = "success")]
	[JsonProperty("success")]
	[JsonPropertyName("success")]
	public bool Success { get; set; }

	/// <summary>Gets or sets the page schema name the facts were read from.</summary>
	[DataMember(Name = "schema-name")]
	[JsonProperty("schema-name")]
	[JsonPropertyName("schema-name")]
	public string SchemaName { get; set; }

	/// <summary>
	/// Gets or sets the buttons eligible to complete the page. A button is eligible when its click handler issues
	/// one of the page-completing requests, or when it declares no requests at all. An item of a button's menu is
	/// never eligible.
	/// </summary>
	[DataMember(Name = "completingButtonCandidates")]
	[JsonProperty("completingButtonCandidates")]
	[JsonPropertyName("completingButtonCandidates")]
	public List<ProcessPageButton> CompletingButtonCandidates { get; set; }

	/// <summary>Gets or sets the page-scoped entity data sources.</summary>
	[DataMember(Name = "dataSources")]
	[JsonProperty("dataSources")]
	[JsonPropertyName("dataSources")]
	public List<ProcessPageDataSource> DataSources { get; set; }

	/// <summary>Gets or sets the error message for failed requests.</summary>
	[DataMember(Name = "error")]
	[JsonProperty("error")]
	[JsonPropertyName("error")]
	public string Error { get; set; }

	/// <summary>
	/// Gets or sets caveats about a SUCCESSFUL read — null when there are none. Two cases: the page
	/// passed the Freedom-UI guard but yielded no completing-button candidates, which is ambiguous between "the
	/// page has no buttons" and "the bundle's shape was not recognised", and must not read as a clean answer; and
	/// the page has menu items that look like completing buttons but never complete a process step.
	/// </summary>
	[DataMember(Name = "warnings")]
	[JsonProperty("warnings")]
	[JsonPropertyName("warnings")]
	public List<string> Warnings { get; set; }
}

/// <summary>
/// Projects a merged Freedom UI page bundle into the facts a Pre-configured page process element needs: the
/// buttons that could complete the page, and the page-scoped entity data sources.
/// <para>This lives in clio rather than in the CrtProcessBuilder package for one reason: the answer is only
/// knowable from the MERGED page (a page inherits its buttons from its template chain), the platform performs that
/// merge client-side in the process designer's Angular bundle, and no server-side merged-view API exists. clio
/// already merges the chain to produce a page bundle, so the projection is a small step on top of work it does
/// anyway.</para>
/// <para>The rules below are not invented — they are transcribed from the shipped process-designer bundle
/// (<c>ProcessPageMetadataService</c> and its <c>crt.Button</c> provider) and verified against a designer-built
/// element. Keeping them here, in code with tests, is the point: expressed as prose in agent guidance instead,
/// every caller would re-derive them and get them subtly wrong.</para>
/// </summary>
public static class ProcessPageFactsProjection {

	#region Constants: Private

	private const string ButtonElementType = "crt.Button";
	private const string EntityDataSourceType = "crt.EntityDataSource";
	private const string PageScope = "page";
	private const string MenuClickMode = "menu";
	private const string DefaultMenuItemType = "crt.MenuItem";
	private const string ClickedEvent = "clicked";
	private const string DefaultCulture = "en-US";

	/// <summary>
	/// The requests that make a button a page-completing candidate. Mirrors the designer's own allow-list; a button
	/// declaring NO requests is also a candidate, because a custom button that only runs code can still be chosen.
	/// </summary>
	private static readonly string[] CompletingRequests = [
		"crt.SaveRecordRequest", "crt.ClosePageRequest", "crt.CancelRecordChangesRequest"
	];

	/// <summary>Menu entries a user cannot press, so nobody takes them for a completing button.</summary>
	private static readonly string[] StaticMenuEntryTypes = ["crt.MenuLabel", "crt.MenuDivider"];

	#endregion

	#region Methods: Public

	/// <summary>
	/// Projects a merged page bundle into the process-page facts. The buttons include the items of button menus,
	/// marked with <see cref="ProcessPageButton.IsMenuItem"/>, so a caller can tell a name the page does not carry
	/// from a name that belongs to a menu item.
	/// </summary>
	/// <param name="bundle">The merged page bundle (as produced for <c>get-page</c>'s <c>bundle.json</c>).</param>
	/// <param name="culture">Culture used to resolve resource-backed captions; defaults to <c>en-US</c>.</param>
	public static (List<ProcessPageButton> Buttons, List<ProcessPageDataSource> DataSources) Project(JObject bundle,
		string culture = null) {
		ArgumentNullException.ThrowIfNull(bundle);
		JObject strings = bundle["resources"]?["strings"] as JObject;
		string effectiveCulture = string.IsNullOrWhiteSpace(culture) ? DefaultCulture : culture;
		List<ProcessPageButton> buttons = [];
		CollectButtons(bundle["viewConfig"], strings, effectiveCulture, buttons);
		return (Distinct(buttons), CollectDataSources(bundle["modelConfig"]?["dataSources"] as JObject));
	}

	/// <summary>
	/// Every data-source NAME the merged page declares — unfiltered, unlike the data sources
	/// <see cref="Project"/> reports.
	/// </summary>
	/// <remarks>
	/// <para>The two sets answer different questions, and a data-source name in a descriptor has to be tested
	/// against both. The facts report only PAGE-scoped entity sources, because those are the ones the designer's
	/// own card offers and the only ones that yield a usable element parameter. The RUN TIME is looser: it
	/// resolves a stored data-source parameter against the page view model's whole data-source map, whatever the
	/// scope or type. So a name outside the facts set may still resolve at run time, while a name outside THIS
	/// set cannot resolve at all.</para>
	/// <para>That difference is the whole reason this method exists — it is the same refuse-versus-warn split the
	/// button check already makes, for the same reason.</para>
	/// </remarks>
	/// <param name="bundle">The merged page bundle, as passed to <see cref="Project"/>.</param>
	public static List<string> CollectAllDataSourceNames(JObject bundle) {
		ArgumentNullException.ThrowIfNull(bundle);
		List<string> names = [];
		if (bundle["modelConfig"]?["dataSources"] is not JObject dataSources) {
			return names;
		}
		foreach (JProperty property in dataSources.Properties()) {
			if (!string.IsNullOrWhiteSpace(property.Name)) {
				names.Add(property.Name);
			}
		}
		return names;
	}

	/// <summary>
	/// Whether a button is eligible to complete the page: its handler issues one of the completing requests, or it
	/// declares no requests at all. A menu item is never eligible, whatever its handler issues: at run time the
	/// shell looks for the configured buttons among the page's <c>crt.Button</c> elements only and skips the rest
	/// without an error. The process designer still offers the items of a menu button (APD-3952), so this is a
	/// deliberate difference from it.
	/// </summary>
	public static bool IsCompletingCandidate(ProcessPageButton button) {
		ArgumentNullException.ThrowIfNull(button);
		return !button.IsMenuItem && HasCompletingHandler(button);
	}

	/// <summary>
	/// Whether an entry is a menu item that would be a completing candidate if it were a button. These are the
	/// ones a caller could mistake for a completing button, so they are named in a warning. Labels and dividers of a
	/// menu cannot be pressed and are not among them.
	/// </summary>
	public static bool IsMenuItemThatLooksCompleting(ProcessPageButton button) {
		ArgumentNullException.ThrowIfNull(button);
		return button.IsMenuItem
			&& !StaticMenuEntryTypes.Contains(button.MenuItemType, StringComparer.Ordinal)
			&& HasCompletingHandler(button);
	}

	#endregion

	#region Methods: Private

	private static bool HasCompletingHandler(ProcessPageButton button) =>
		button.Requests is null or { Count: 0 }
			|| button.Requests.Any(request => CompletingRequests.Contains(request, StringComparer.Ordinal));

	/// <summary>
	/// Collapses buttons that share a NAME, preferring the most informative entry rather than blindly the first:
	/// walk order is JSON property order, which means nothing, and the first copy of a duplicated button can be
	/// the one WITHOUT a handler (or with a non-completing one) while its twin carries
	/// <c>crt.SaveRecordRequest</c> — keep-first would then either drop the button from the candidate list
	/// entirely or report empty <c>requests</c> the caller passes verbatim into the descriptor.
	/// <para>Measured, not defensive: a real Freedom UI page carries the same <c>ActionButtonsContainer</c> in two
	/// places — the desktop header and the responsive action container — so <c>Accounts_FormPage</c> on a 8.1.3
	/// stand reports Save/Cancel/Close TWICE (7 nodes, 4 distinct; probed 2026-08-26). The process element
	/// identifies a button by name, so those are one button, and emitting both is worse than noise: the server
	/// keys its button-id reuse map by name, so an agent that passes both would write two collection items that
	/// collapse onto one id.</para>
	/// </summary>
	private static List<ProcessPageButton> Distinct(List<ProcessPageButton> buttons) {
		Dictionary<string, int> indexByName = new(StringComparer.Ordinal);
		List<ProcessPageButton> distinct = [];
		foreach (ProcessPageButton button in buttons) {
			if (!indexByName.TryGetValue(button.Name, out int index)) {
				indexByName[button.Name] = distinct.Count;
				distinct.Add(button);
				continue;
			}
			if (Rank(button) > Rank(distinct[index])) {
				distinct[index] = button;
			}
		}
		return distinct;
	}

	/// <summary>
	/// How informative a duplicated button entry is: a completing candidate outranks a non-candidate, and among
	/// candidates one that names its requests outranks one with none. A menu item ranks below every button, so it
	/// never hides a button of the same name. First occurrence wins ties.
	/// </summary>
	private static int Rank(ProcessPageButton button) {
		if (button.IsMenuItem) {
			return -1;
		}
		return (IsCompletingCandidate(button) ? 2 : 0) + (button.Requests is { Count: > 0 } ? 1 : 0);
	}

	/// <summary>
	/// Walks the merged view config for <c>crt.Button</c> nodes. A menu button contributes one entry per leaf menu
	/// item rather than one for itself: pressing the button only opens the menu. A split button, which has its own
	/// click action and a menu beside it, contributes both. The items are marked as menu items, because they do not
	/// complete a process step.
	/// </summary>
	private static void CollectButtons(JToken node, JObject strings, string culture,
		List<ProcessPageButton> collected) {
		switch (node) {
			case JArray array: {
				foreach (JToken item in array) {
					CollectButtons(item, strings, culture, collected);
				}
				break;
			}
			case JObject element: {
				if (string.Equals(element["type"]?.Value<string>(), ButtonElementType, StringComparison.Ordinal)) {
					AppendButton(element, strings, culture, collected);
				}
				foreach (JProperty property in element.Properties()) {
					CollectButtons(property.Value, strings, culture, collected);
				}
				break;
			}
		}
	}

	/// <summary>
	/// Appends a button node's entries: the button itself, unless pressing it only opens a menu, and the leaf items
	/// of its menu.
	/// </summary>
	private static void AppendButton(JObject element, JObject strings, string culture,
		List<ProcessPageButton> collected) {
		string caption = ResolveCaption(element["caption"], strings, culture);
		string name = element["name"]?.Value<string>();
		bool onlyOpensMenu =
			string.Equals(element["clickMode"]?.Value<string>(), MenuClickMode, StringComparison.Ordinal);
		if (!onlyOpensMenu && !string.IsNullOrWhiteSpace(name)) {
			collected.Add(BuildButton(name, caption, element[ClickedEvent]));
		}
		AppendMenuItems(element["menuItems"], strings, culture, caption, collected);
	}

	/// <summary>
	/// Appends a menu's leaf items, carrying the caption path down as <c>"parent | item"</c> exactly as the
	/// designer composes it. Every named leaf entry is kept, whatever its type, so its name is never reported as
	/// missing from the page. An entry that only opens a submenu is left out: it issues no request.
	/// </summary>
	private static void AppendMenuItems(JToken menuItems, JObject strings, string culture, string parentCaption,
		List<ProcessPageButton> collected) {
		if (menuItems is not JArray items) {
			return;
		}
		foreach (JToken item in items) {
			if (item is not JObject menuItem) {
				continue;
			}
			string caption = $"{parentCaption} | {ResolveCaption(menuItem["caption"], strings, culture)}";
			if (menuItem["items"] is JArray { Count: > 0 } nested) {
				AppendMenuItems(nested, strings, culture, caption, collected);
				continue;
			}
			string name = menuItem["name"]?.Value<string>();
			if (!string.IsNullOrWhiteSpace(name)) {
				ProcessPageButton entry = BuildButton(name, caption, menuItem[ClickedEvent]);
				entry.MenuItemType = menuItem["type"]?.Value<string>() ?? DefaultMenuItemType;
				collected.Add(entry);
			}
		}
	}

	/// <summary>Builds one button entry, including the designer's <c>"caption | name"</c> composition.</summary>
	private static ProcessPageButton BuildButton(string name, string caption, JToken clicked) => new() {
		Name = name,
		// The designer stores the resolved caption AND the element name together; the element name is what
		// disambiguates two buttons that happen to share a caption.
		Caption = $"{caption} | {name}",
		Event = ClickedEvent,
		Requests = ReadRequests(clicked)
	};

	/// <summary>
	/// Reads the requests a click handler issues. The designer takes exactly the handler's own
	/// <c>request</c> — one request, or none — so a handler shape it does not recognise yields an empty list, which
	/// still leaves the button eligible.
	/// </summary>
	private static List<string> ReadRequests(JToken clicked) {
		string request = clicked?["request"]?.Value<string>();
		return string.IsNullOrWhiteSpace(request) ? [] : [request];
	}

	/// <summary>
	/// Resolves a caption that may be a resource macro. Both shipped forms are handled —
	/// <c>#ResourceString(Key)#</c> and <c>$Resources.Strings.Key</c> — against the merged bundle's own resource
	/// strings, falling back to the raw text when the key is absent so a caption is never reported as empty.
	/// </summary>
	private static string ResolveCaption(JToken caption, JObject strings, string culture) {
		string raw = caption?.Type == JTokenType.String ? caption.Value<string>() : null;
		if (string.IsNullOrWhiteSpace(raw)) {
			return string.Empty;
		}
		string key = null;
		if (raw.StartsWith("#ResourceString(", StringComparison.Ordinal) && raw.EndsWith(")#", StringComparison.Ordinal)) {
			key = raw.Substring("#ResourceString(".Length, raw.Length - "#ResourceString(".Length - ")#".Length);
		} else if (raw.StartsWith("$Resources.Strings.", StringComparison.Ordinal)) {
			key = raw["$Resources.Strings.".Length..];
		}
		if (string.IsNullOrWhiteSpace(key) || strings?[key] is not JObject localized) {
			return raw;
		}
		return localized[culture]?.Value<string>()
			?? localized[DefaultCulture]?.Value<string>()
			?? localized.Properties().FirstOrDefault()?.Value?.Value<string>()
			?? raw;
	}

	/// <summary>
	/// Collects the PAGE-scoped entity data sources. The scope filter is load-bearing and easy to miss: the
	/// designer requests <c>scope === Page</c> only, so the view-element-scoped sources behind lists and detail
	/// grids are deliberately excluded — including them would generate element parameters the page never fills.
	/// </summary>
	private static List<ProcessPageDataSource> CollectDataSources(JObject dataSources) {
		List<ProcessPageDataSource> collected = [];
		if (dataSources is null) {
			return collected;
		}
		foreach (JProperty property in dataSources.Properties()) {
			if (property.Value is not JObject dataSource) {
				continue;
			}
			if (!string.Equals(dataSource["scope"]?.Value<string>(), PageScope, StringComparison.Ordinal)
				|| !string.Equals(dataSource["type"]?.Value<string>(), EntityDataSourceType, StringComparison.Ordinal)) {
				continue;
			}
			string entitySchemaName = dataSource["config"]?["entitySchemaName"]?.Value<string>();
			if (string.IsNullOrWhiteSpace(entitySchemaName)) {
				continue;
			}
			collected.Add(new ProcessPageDataSource {
				Name = property.Name,
				EntitySchemaName = entitySchemaName
			});
		}
		return collected;
	}

	#endregion

}
