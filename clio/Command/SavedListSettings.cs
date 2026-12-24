using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>
/// Which owners' saved layout of a Freedom UI list a page write leaves broken or out of date (APD-21135). clio only
/// reports; it changes nobody's settings.
/// </summary>
/// <remarks>
/// Freedom UI keeps saved layouts in <c>SysProfileData</c>, one row per owner and key: a role row (for example "All
/// employees") holds the defaults an administrator applied for everyone, a user row holds that user's own settings.
/// Two kinds of keys hold list layouts at once.
/// <para>
/// A list's own key, <c>&lt;Page&gt;__&lt;List&gt;</c>, is what the browser writes today; <c>__Folder__&lt;Id&gt;</c>
/// after it holds the layout for one folder, and <c>__&lt;Object&gt;</c> the layout of a selection window opened for
/// that object. The row's <c>ObjectData</c> is the list's design settings: <c>columns[]</c> with
/// <c>viewMetadata.code</c> and <c>modelMetadata.path</c>, and <c>sorting</c>. The browser keeps other settings under
/// <c>&lt;Page&gt;__</c> as well, such as the filter panel's (<c>&lt;Page&gt;__&lt;View&gt;_State</c>); they are not
/// layouts.
/// </para>
/// <para>
/// The page's key, <c>Schema__&lt;Page&gt;</c> (<c>Schema__&lt;Page&gt;__&lt;Object&gt;</c> for a selection window), is
/// where earlier versions kept list layouts. The browser still applies one until the owner saves the list again or a
/// role that includes the owner gets a layout under the list's own key. The row's <c>ObjectData</c> is a diff of the
/// page: a list's saved columns sit in
/// <c>viewConfigDiff[name=&lt;list&gt;].values.columns[]</c> (<c>code</c>, <c>path</c>) or, in the newer shape, in
/// <c>values._designOptions.designSettings</c>, which are the same design settings; its sorting is in
/// <c>viewModelConfig.attributes.&lt;items&gt;Sorting.value[].columnName</c> or <c>designSettings.sorting</c>.
/// </para>
/// <para>
/// How the browser uses them, read in a local Creatio's Freedom UI bundle on 20 Dec 2026: the saved columns replace
/// the list's columns for that owner; a column saved with its own <c>modelMetadata</c> gets its row attribute built
/// from that path (<c>_applyDataGridColumns</c>), which is how a column a user added from the object works; and a cell
/// shows "Column not found" only when the row has no attribute named after the column's code. An older-shape column's own
/// <c>path</c> builds nothing: the browser reads it for the cell's look and drops it. Its row has an attribute only
/// when the page declares one, or when the owner's saved diff is a schema part that declares one in its own view model
/// (<c>viewModelConfig.attributes.&lt;Items&gt;.viewModelConfig.attributes.&lt;code&gt;</c>, seen on a saved lookup
/// list, 21 Dec 2026).
/// </para>
/// </remarks>
public sealed class SavedListSettingsReport {

	/// <summary>Owners whose saved layout names a column the list can no longer show ("Column not found").</summary>
	[JsonPropertyName("broken")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<SavedListSettingsOwner> Broken { get; init; }

	/// <summary>Owners whose saved layout keeps columns this write took off the list, so they miss the change.</summary>
	[JsonPropertyName("replaced")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<SavedListSettingsOwner> Replaced { get; init; }

	/// <summary>Owners with saved settings for the page that clio could not check.</summary>
	[JsonPropertyName("unchecked-owners")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string> UncheckedOwners { get; init; }

	/// <summary>What the lists above mean and what the owners can do.</summary>
	[JsonPropertyName("note")]
	public string Note { get; init; }
}

/// <summary>One owner's saved layout of one list, and the saved columns that are broken or were replaced.</summary>
/// <param name="Owner">The user's or role's name, or the row's Id when the row names neither.</param>
/// <param name="OwnerKind"><c>user</c>; <c>role</c> for defaults an administrator applied to a role; <c>unknown</c>
/// for a row that names no owner.</param>
/// <param name="List">The list's element name on the page.</param>
/// <param name="Columns">The saved column codes, or sorted column names, in question.</param>
public sealed record SavedListSettingsOwner(
	[property: JsonPropertyName("owner")] string Owner,
	[property: JsonPropertyName("owner-kind")] string OwnerKind,
	[property: JsonPropertyName("list")] string List,
	[property: JsonPropertyName("columns")] IReadOnlyList<string> Columns);

/// <summary>One <c>SysProfileData</c> row saved for a page.</summary>
/// <param name="Owner">The owner's name, or a label with the row's Id when the row names nobody.</param>
/// <param name="IsRole">Whether the owner is a role rather than a user.</param>
/// <param name="ObjectData">The saved data as JSON, or <see langword="null"/> when the site does not let clio read
/// it.</param>
/// <param name="NamesOwner">Whether the row names a user or role; <see langword="false"/> makes
/// <paramref name="Owner"/> a label.</param>
/// <param name="ListKey">For a row under a list's own key, what follows the page name in it (<c>DataTable</c>,
/// <c>DataTable__Folder__&lt;Id&gt;</c>, <c>DataTable__&lt;Object&gt;</c>), and <paramref name="ObjectData"/> is that
/// list's design settings; <see langword="null"/> for a row under the page's key, whose data is a diff of the page.</param>
/// <param name="WindowObject">For a row under the page's key for a selection window,
/// <c>Schema__&lt;Page&gt;__&lt;Object&gt;</c>, that object; <see langword="null"/> for every other row.</param>
public sealed record SavedPageSettingsRow(string Owner, bool IsRole, string ObjectData, bool NamesOwner = true,
	string ListKey = null, string WindowObject = null);

/// <summary>The rows saved for a page.</summary>
/// <param name="Rows">The rows read, at most <see cref="SavedPageSettingsReader.MaxRows"/>.</param>
/// <param name="ObjectDataFailure">Why <c>ObjectData</c> could not be read, credentials redacted, or
/// <see langword="null"/> when it was.</param>
/// <param name="IsTruncated">Whether the page has more rows than were read.</param>
public sealed record SavedPageSettingsRead(IReadOnlyList<SavedPageSettingsRow> Rows, string ObjectDataFailure,
	bool IsTruncated = false);

/// <summary>Reads the <c>SysProfileData</c> rows Freedom UI saved for one page.</summary>
public interface ISavedPageSettingsReader {

	/// <summary>Reads every owner's saved settings for <paramref name="pageSchemaName"/> and for its lists.</summary>
	SavedPageSettingsRead Read(string pageSchemaName);
}

/// <inheritdoc />
public sealed class SavedPageSettingsReader(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: ISavedPageSettingsReader {

	internal const string KeyPrefix = "Schema__";

	internal const string KeySeparator = "__";

	/// <summary>How many rows one check reads. A page with more is reported as checked only in part, because that
	/// many owners is not a list a caller acts on owner by owner, and a row can carry a whole saved layout.</summary>
	internal const int MaxRows = 2000;

	// SysAdminUnitTypeValue: 4 is a user, 5 a portal user; every other value is an organization unit or a role.
	private const int UserType = 4;
	private const int PortalUserType = 5;

	/// <inheritdoc />
	public SavedPageSettingsRead Read(string pageSchemaName) {
		if (string.IsNullOrWhiteSpace(pageSchemaName)) {
			// A key that starts with nothing but the separator would match other pages' rows.
			return new SavedPageSettingsRead([], null);
		}
		try {
			return Select(pageSchemaName, withObjectData: true, objectDataFailure: null);
		} catch (InvalidOperationException exception)
			when (exception.Message.StartsWith(SelectQueryHelper.FailureMessagePrefix, StringComparison.Ordinal)) {
			// A .NET Framework site refuses ObjectData in a select (NotSupportedException, clio ENG-95229 diary,
			// Aug 2026); Key and SysUser stay readable, so the owners can still be named.
			return Select(pageSchemaName, withObjectData: false, SensitiveErrorTextRedactor.Redact(exception.Message));
		}
	}

	private SavedPageSettingsRead Select(string pageSchemaName, bool withObjectData, string objectDataFailure) {
		var columns = new List<SelectQueryHelper.SelectQueryColumnDefinition> {
			new("Id", "Id", OrderDirection: 1, OrderPosition: 0),
			new("Key", "Key"),
			new("SysUser.Name", "SysUserName"),
			new("SysUser.SysAdminUnitTypeValue", "SysUserType"),
			new("Contact.Name", "ContactName")
		};
		if (withObjectData) {
			columns.Add(new("ObjectData", "ObjectData"));
		}
		// One row past the limit tells a page with more rows from one with exactly MaxRows.
		object query = SelectQueryHelper.BuildSelectQueryMatchingAny("SysProfileData", columns, [
			new SelectQueryHelper.SelectQueryFilterDefinition("Key", KeyPrefix + pageSchemaName,
				SelectQueryHelper.TextDataValueType),
			new SelectQueryHelper.SelectQueryFilterDefinition("Key", KeyPrefix + pageSchemaName + KeySeparator,
				SelectQueryHelper.TextDataValueType, SelectQueryHelper.StartWithComparisonType),
			new SelectQueryHelper.SelectQueryFilterDefinition("Key", pageSchemaName + KeySeparator,
				SelectQueryHelper.TextDataValueType, SelectQueryHelper.StartWithComparisonType)
		], MaxRows + 1);
		RowsResponse response = SelectQueryHelper.ExecuteSelectQuery<RowsResponse>(
			applicationClient, serviceUrlBuilder, query);
		return new SavedPageSettingsRead(
			response.Rows.Take(MaxRows)
				.Select(row => ToSettings(row, pageSchemaName))
				.Where(settings => settings is not null)
				.ToList(),
			objectDataFailure, response.Rows.Count > MaxRows);
	}

	// Null for a row that holds no layout for this page: one of another page, which the select returns because an
	// underscore in a LIKE matches any character, or other settings the browser keeps under <Page>__.
	private static SavedPageSettingsRow ToSettings(Row row, string pageSchemaName) {
		string pageKey = KeyPrefix + pageSchemaName;
		string listKey = After(row.Key, pageSchemaName + KeySeparator);
		string windowObject = After(row.Key, pageKey + KeySeparator);
		if (listKey is null && windowObject is null
			&& !string.Equals(row.Key, pageKey, StringComparison.OrdinalIgnoreCase)) {
			return null;
		}
		if (listKey is not null && row.ObjectData?.Contains("\"columns\"", StringComparison.Ordinal) == false) {
			return null;
		}
		return OwnedBy(row) with { ListKey = listKey, WindowObject = windowObject };
	}

	// The case of a schema name is ignored: a site on MS SQL finds the page under any.
	private static string After(string key, string prefix) =>
		key?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
			? key[prefix.Length..]
			: null;

	private static SavedPageSettingsRow OwnedBy(Row row) {
		if (!string.IsNullOrWhiteSpace(row.SysUserName)) {
			return new SavedPageSettingsRow(row.SysUserName, row.SysUserType is not (UserType or PortalUserType),
				row.ObjectData);
		}
		return string.IsNullOrWhiteSpace(row.ContactName)
			? new SavedPageSettingsRow($"SysProfileData row {row.Id}", false, row.ObjectData, NamesOwner: false)
			: new SavedPageSettingsRow(row.ContactName, false, row.ObjectData);
	}

	private sealed class RowsResponse : SelectQueryHelper.SelectQueryResponseBaseDto {

		[JsonPropertyName("rows")]
		public List<Row> Rows { get; set; } = [];
	}

	private sealed class Row {

		[JsonPropertyName("Id")]
		public string Id { get; set; }

		[JsonPropertyName("Key")]
		public string Key { get; set; }

		[JsonPropertyName("SysUserName")]
		public string SysUserName { get; set; }

		[JsonPropertyName("SysUserType")]
		public int? SysUserType { get; set; }

		[JsonPropertyName("ContactName")]
		public string ContactName { get; set; }

		[JsonPropertyName("ObjectData")]
		public string ObjectData { get; set; }
	}
}

/// <summary>
/// Compares each owner's saved list columns with the lists of the page as it is now. Reads nothing itself.
/// </summary>
internal static class SavedListSettingsAnalyzer {

	internal const string BrokenNote =
		"The people in broken set up this list their own way earlier (they sorted it, resized it or picked its "
		+ "columns), and their layout names a column the list can no longer show, so they see \"Column not found\" "
		+ "there.";

	internal const string ReplacedNote =
		"The people in replaced set up this list their own way before this change (they sorted it, resized it or "
		+ "picked its columns), so they still see the old columns instead of the new ones.";

	internal const string UnreadableNote =
		"clio could not read the saved settings of the people in unchecked-owners. If this save changed a list's "
		+ "columns, they may still see the old columns, or \"Column not found\".";

	internal const string FixNote =
		"Each of them gets the current list by opening the list's settings and choosing \"Restore default "
		+ "settings\", with the folder selected if they set up the list for one folder; for a role, an administrator "
		+ "saves the role's default layout again.";

	internal const string NotComparedNoteFormat =
		"clio could not read the page as it was before the save ({0}), so it could not tell whose saved layout still "
		+ "shows columns this save took off the list.";

	internal static readonly string TruncatedNote =
		$"This page has more than {SavedPageSettingsReader.MaxRows} saved settings and clio read only that many, so it "
		+ "did not check the people behind the rest.";

	internal const string NobodyChangedNote = "clio changed nobody's settings.";

	internal const string UncheckedNoteFormat =
		"These people have saved settings for this page, but the site does not let clio read them ({0}). If this "
		+ "save changed a list's columns, they may still see the old columns, or \"Column not found\". " + FixNote + " "
		+ NobodyChangedNote;

	private const string SortingSuffix = "Sorting";

	private const string AttributesKey = "attributes";

	private const string FolderScope = SavedPageSettingsReader.KeySeparator + "Folder"
		+ SavedPageSettingsReader.KeySeparator;

	/// <summary>
	/// Returns the report, or <see langword="null"/> when it would name nobody: the answer then has no
	/// saved-list-settings field, as when nobody is affected.
	/// </summary>
	/// <param name="read">The rows saved for the page.</param>
	/// <param name="pageBefore">The page's merged configuration before the write, or <see langword="null"/> when it
	/// could not be read; then no column is reported as replaced.</param>
	/// <param name="pageBeforeFailure">Why the page before the write could not be read; said in the note when the
	/// report names somebody.</param>
	/// <param name="pageAfter">The page's merged configuration after the write; <see langword="null"/> only when the
	/// site refused the saved data and every row is under the page's key, which names its owner without the page.</param>
	/// <param name="entityColumns">An object's column names, or <see langword="null"/> when they could not be read;
	/// then a saved column with its own path is never reported as broken on a guess.</param>
	internal static SavedListSettingsReport Analyze(SavedPageSettingsRead read, PageBundleInfo pageBefore,
		string pageBeforeFailure, PageBundleInfo pageAfter, Func<string, ObjectColumns> entityColumns) {
		if (read?.Rows is not { Count: > 0 } rows) {
			return null;
		}
		if (read.ObjectDataFailure is not null) {
			return ReportUnchecked(read, pageAfter);
		}
		IReadOnlyDictionary<string, PageList> after = PageList.ReadAll(pageAfter);
		var comparison = new ListComparison(after,
			pageBefore is null ? null : PageList.ReadAll(pageBefore), entityColumns);
		var broken = new List<SavedListSettingsOwner>();
		var replaced = new List<SavedListSettingsOwner>();
		var uncheckedOwners = new List<string>();
		ILookup<string, SavedPageSettingsRow> current = rows.Where(row => row.ListKey is not null)
			.ToLookup(row => row.ListKey, StringComparer.Ordinal);
		foreach (SavedPageSettingsRow row in rows) {
			if (TryReadLayouts(row, after, out IReadOnlyList<SavedLayout> layouts)) {
				comparison.Classify(row, layouts.Where(layout => !IsSuperseded(row, layout.ListName, current)),
					broken, replaced);
			} else if (MayHoldAShownLayout(row, after, current)) {
				uncheckedOwners.Add(Describe(row));
			}
		}
		if (broken.Count == 0 && replaced.Count == 0 && uncheckedOwners.Count == 0) {
			return null;
		}
		return new SavedListSettingsReport {
			Broken = broken.Count == 0 ? null : Merge(broken),
			Replaced = replaced.Count == 0 ? null : Merge(replaced),
			UncheckedOwners = uncheckedOwners.Count == 0 ? null : uncheckedOwners.Distinct(StringComparer.Ordinal).ToList(),
			Note = ComposeNote(broken.Count > 0, replaced.Count > 0, uncheckedOwners.Count > 0,
				Gaps(read, pageBefore, pageBeforeFailure))
		};
	}

	// Without a row's data, only its key tells a list's layout from the other settings the browser keeps under <Page>__.
	private static SavedListSettingsReport ReportUnchecked(SavedPageSettingsRead read, PageBundleInfo page) {
		IReadOnlyDictionary<string, PageList> lists = PageList.ReadAll(page);
		List<string> owners = read.Rows
			.Where(row => row.ListKey is null || ListsUnder(row.ListKey, lists).Count > 0)
			.Select(Describe).Distinct(StringComparer.Ordinal).ToList();
		if (owners.Count == 0) {
			return null;
		}
		string note = string.Format(UncheckedNoteFormat, read.ObjectDataFailure);
		return new SavedListSettingsReport {
			UncheckedOwners = owners, Note = read.IsTruncated ? $"{note} {TruncatedNote}" : note
		};
	}

	/// <summary>What the check left out, one sentence each; empty when it covered everything. Rows whose data the site
	/// refused are not compared, so there the page before the save is not missed.</summary>
	internal static IReadOnlyList<string> Gaps(SavedPageSettingsRead read, PageBundleInfo pageBefore,
		string pageBeforeFailure) {
		List<string> gaps = [];
		if (pageBefore is null && read.ObjectDataFailure is null) {
			gaps.Add(string.Format(NotComparedNoteFormat,
				string.IsNullOrWhiteSpace(pageBeforeFailure) ? "no reason given" : pageBeforeFailure));
		}
		if (read.IsTruncated) {
			gaps.Add(TruncatedNote);
		}
		return gaps;
	}

	private static string ComposeNote(bool anyBroken, bool anyReplaced, bool anyUnchecked, IReadOnlyList<string> gaps) {
		var note = new List<string>();
		if (anyBroken) {
			note.Add(BrokenNote);
		}
		if (anyReplaced) {
			note.Add(ReplacedNote);
		}
		if (anyUnchecked) {
			note.Add(UnreadableNote);
		}
		note.Add(FixNote);
		note.AddRange(gaps);
		note.Add(NobodyChangedNote);
		return string.Join(" ", note);
	}

	// An owner can hold more than one row for a page: one per list and folder, or one per culture.
	private static List<SavedListSettingsOwner> Merge(List<SavedListSettingsOwner> owners) =>
		owners.GroupBy(owner => (owner.Owner, owner.OwnerKind, owner.List))
			.Select(group => new SavedListSettingsOwner(group.Key.Owner, group.Key.OwnerKind, group.Key.List,
				group.SelectMany(owner => owner.Columns).Distinct(StringComparer.Ordinal).ToList()))
			.ToList();

	private static string Describe(SavedPageSettingsRow row) => row.IsRole ? $"{row.Owner} (role)" : row.Owner;

	// The browser shows a layout from a list's own key, the owner's or else a role's, and one from the page's key only
	// without them; in a selection window both keys end with the window's object. Which roles a user has is not read, so
	// any role's layout counts: when in doubt, name nobody.
	private static bool IsSuperseded(SavedPageSettingsRow row, string listName,
		ILookup<string, SavedPageSettingsRow> current) {
		if (row.ListKey is not null) {
			return false;
		}
		string listKey = row.WindowObject is null
			? KeyNameOf(listName)
			: KeyNameOf(listName) + SavedPageSettingsReader.KeySeparator + row.WindowObject;
		return current[listKey].Any(newer => newer.IsRole == row.IsRole ? newer.Owner == row.Owner : newer.IsRole);
	}

	// For a row whose data cannot be read: whether its key alone lets it hold a layout the browser shows on this page.
	private static bool MayHoldAShownLayout(SavedPageSettingsRow row, IReadOnlyDictionary<string, PageList> lists,
		ILookup<string, SavedPageSettingsRow> current) =>
		row.ListKey is null
			? lists.Keys.Any(listName => !IsSuperseded(row, listName, current))
			: ListsUnder(row.ListKey, lists).Count > 0;

	// One owner's unreadable row never costs the others the check. A repeated property and a broken surrogate pair pass
	// the parser and throw only when they are read.
	private static bool TryReadLayouts(SavedPageSettingsRow row, IReadOnlyDictionary<string, PageList> lists,
		out IReadOnlyList<SavedLayout> layouts) {
		try {
			layouts = SavedLayouts(row, lists).ToList();
			return true;
		} catch (Exception exception) when (exception is JsonException or ArgumentException
			or InvalidOperationException) {
			layouts = [];
			return false;
		}
	}

	/// <summary>The layouts of the page's lists that one row holds.</summary>
	private static IEnumerable<SavedLayout> SavedLayouts(SavedPageSettingsRow row,
		IReadOnlyDictionary<string, PageList> lists) {
		JsonNode data = string.IsNullOrWhiteSpace(row.ObjectData) ? null : JsonNode.Parse(row.ObjectData);
		if (row.ListKey is null) {
			return SavedReferences(Child(data, "schema"), lists)
				.Select(saved => new SavedLayout(saved.Key, row.WindowObject is not null, saved.Value));
		}
		List<SavedReference> references = DesignSettingsColumns(data);
		return ListsUnder(row.ListKey, lists)
			.Select(list => new SavedLayout(list.Name, list.IsSelectionWindow, references));
	}

	// The browser keeps only these characters of a list's name in its key, so two lists can share one.
	private static string KeyNameOf(string listName) =>
		string.Concat(listName.Where(symbol => char.IsAsciiLetterOrDigit(symbol) || symbol == '_'));

	// The lists a list key belongs to. A list's name can start with another's and "__", so the longest name the key
	// starts with wins.
	private static IReadOnlyList<(string Name, bool IsSelectionWindow)> ListsUnder(string listKey,
		IReadOnlyDictionary<string, PageList> lists) {
		List<(string Name, string KeyName)> matches = lists.Keys
			.Select(name => (Name: name, KeyName: KeyNameOf(name)))
			.Where(list => listKey == list.KeyName || listKey.StartsWith(
				list.KeyName + SavedPageSettingsReader.KeySeparator, StringComparison.Ordinal))
			.ToList();
		int longest = matches.Select(list => list.KeyName.Length).DefaultIfEmpty().Max();
		string scope = listKey[longest..];
		bool isSelectionWindow = scope.Length > 0 && !scope.StartsWith(FolderScope, StringComparison.Ordinal);
		return matches.Where(list => list.KeyName.Length == longest)
			.Select(list => (list.Name, isSelectionWindow)).ToList();
	}

	/// <summary>Each list's saved columns and sorted column names in one saved diff of the page.</summary>
	private static Dictionary<string, List<SavedReference>> SavedReferences(JsonNode savedDiff,
		IReadOnlyDictionary<string, PageList> lists) {
		var saved = new Dictionary<string, List<SavedReference>>(StringComparer.Ordinal);
		if (savedDiff is not JsonObject schema) {
			return saved;
		}
		List<JsonObject> attributeParts = SavedAttributes(schema);
		foreach (JsonObject operation in Objects(schema["viewConfigDiff"])) {
			if (Text(operation["name"]) is { } listName && operation["values"] is JsonObject values) {
				Add(saved, listName, ReadSavedColumns(values, lists.GetValueOrDefault(listName), attributeParts));
			}
		}
		AddSavedSorting(saved, attributeParts, lists);
		return saved;
	}

	// The attributes the saved diff declares in its own view model, in the order the browser merges them: the older
	// part form (viewModelConfig.attributes) and the newer one (a viewModelConfigDiff merge whose path starts at
	// "attributes", re-rooted there).
	private static List<JsonObject> SavedAttributes(JsonObject schema) {
		List<JsonObject> parts = [];
		if (Child(schema["viewModelConfig"], AttributesKey) is JsonObject attributes) {
			parts.Add(attributes);
		}
		parts.AddRange(Objects(schema["viewModelConfigDiff"]).Where(IsAttributesMerge).Select(AttributesPart));
		return parts;
	}

	// A merge of plain values whose path starts at "attributes" and names every level below it.
	private static bool IsAttributesMerge(JsonObject operation) =>
		operation["values"] is JsonObject && operation["path"] is JsonArray { Count: > 0 } path
		&& Text(path[0]) == AttributesKey && path.Skip(1).All(segment => Text(segment) is not null);

	// Wraps an attributes merge's values in the levels its path names below "attributes".
	private static JsonObject AttributesPart(JsonObject operation) {
		var path = (JsonArray)operation["path"];
		JsonNode part = operation["values"].DeepClone();
		for (int index = path.Count - 1; index >= 1; index--) {
			part = new JsonObject { [Text(path[index])] = part };
		}
		return (JsonObject)part;
	}

	// Both shapes a saved diff of the page has: columns with code and path, and _designOptions.designSettings.
	private static List<SavedReference> ReadSavedColumns(JsonObject values, PageList list,
		List<JsonObject> attributeParts) {
		List<SavedReference> references = [];
		foreach (JsonObject column in Objects(values["columns"])) {
			if (Text(column["code"]) is { } code) {
				references.Add(OlderShapeColumn(code, list, attributeParts));
			}
		}
		references.AddRange(DesignSettingsColumns(Child(values["_designOptions"], "designSettings")));
		return references;
	}

	// A list's design settings: viewMetadata.code and modelMetadata.path. A saved column is shown under its code, so an
	// entry without one is not a column of the list: the settings keep the primary column ({"name":"Id","path":"Id"}) and
	// hidden sort columns that way (read on a local Creatio, 20 Dec 2026). Their sorting ({direction, columnCode}) is
	// not read: the browser drops a sort whose code has no row attribute, so a stale one never shows "Column not found".
	private static List<SavedReference> DesignSettingsColumns(JsonNode designSettings) {
		List<SavedReference> references = [];
		foreach (JsonObject column in Objects(Child(designSettings, "columns"))) {
			if (Text(Child(column["viewMetadata"], "code")) is { } code) {
				string path = Text(Child(column["modelMetadata"], "path"));
				// The browser builds this column's row attribute from modelMetadata (_applyDataGridColumns).
				references.Add(new SavedReference(code, path is not null, path, false));
			}
		}
		return references;
	}

	// An older-shape column's own path builds nothing. Its row has an attribute of the owner's own only when the saved
	// diff declares one under the list's items; that attribute's path then says which object column it shows.
	private static SavedReference OlderShapeColumn(string code, PageList list, List<JsonObject> attributeParts) {
		JsonObject own = list is null
			? null
			: attributeParts
				.Select(attributes => Child(Child(Child(attributes[list.ItemsAttribute], "viewModelConfig"),
					AttributesKey), code) as JsonObject)
				.LastOrDefault(found => found is not null);
		if (own is null) {
			return new SavedReference(code, false, null, false);
		}
		string attributePath = Text(Child(own["modelConfig"], "path"));
		return new SavedReference(code, true, attributePath is null ? null : list.ObjectPath(attributePath), false);
	}

	// The older shape keeps a list's sorting in the view model, as <Items>Sorting.
	private static void AddSavedSorting(Dictionary<string, List<SavedReference>> saved,
		List<JsonObject> attributeParts, IReadOnlyDictionary<string, PageList> lists) {
		foreach (JsonObject attributes in attributeParts) {
			foreach ((string attributeName, JsonNode attribute) in attributes) {
				if (SortedListName(attributeName, lists) is { } listName) {
					Add(saved, listName, SortedColumns(attribute));
				}
			}
		}
	}

	private static List<SavedReference> SortedColumns(JsonNode sorting) =>
		Objects(Child(sorting, "value"))
			.Select(sort => Text(sort["columnName"]))
			.Where(columnName => columnName is not null)
			.Select(columnName => new SavedReference(columnName, false, null, true))
			.ToList();

	private static string SortedListName(string attributeName, IReadOnlyDictionary<string, PageList> lists) {
		if (!attributeName.EndsWith(SortingSuffix, StringComparison.Ordinal)) {
			return null;
		}
		string items = attributeName[..^SortingSuffix.Length];
		return lists.Values.FirstOrDefault(list => list.ItemsAttribute == items)?.Name;
	}

	private static IEnumerable<JsonObject> Objects(JsonNode node) =>
		node is JsonArray array ? array.OfType<JsonObject>() : [];

	// A saved diff is someone else's data: a member that is not an object is read as absent, never thrown on.
	private static JsonNode Child(JsonNode node, string name) => node is JsonObject obj ? obj[name] : null;

	private static void Add(Dictionary<string, List<SavedReference>> saved, string listName,
		List<SavedReference> references) {
		if (references.Count == 0) {
			return;
		}
		if (!saved.TryGetValue(listName, out List<SavedReference> existing)) {
			saved[listName] = existing = [];
		}
		existing.AddRange(references);
	}

	private static string Text(JsonNode node) =>
		node is JsonValue value && value.TryGetValue(out string text) && !string.IsNullOrWhiteSpace(text)
			? text
			: null;

	/// <summary>A saved column or a sorted column name.</summary>
	/// <param name="Name">The column's code, or the sorted column's name.</param>
	/// <param name="HasOwnAttribute">Whether the owner's layout itself gives the row an attribute for the column: a
	/// newer-shape column with a modelMetadata path, or an older-shape one its saved view model declares.</param>
	/// <param name="OwnPath">The object path that attribute shows, or <see langword="null"/> when it cannot be read
	/// against the list's object.</param>
	/// <param name="IsSort">Whether this is a sorted column name rather than a saved column.</param>
	private sealed record SavedReference(string Name, bool HasOwnAttribute, string OwnPath, bool IsSort);

	/// <summary>One list's saved columns and sorted column names.</summary>
	/// <param name="ListName">The list's element name on the page.</param>
	/// <param name="IsSelectionWindow">Whether the owner saved it in a selection window. The browser gives such a page its
	/// object and some row attributes only as the window opens, so the saved page does not tell which columns are
	/// broken there.</param>
	/// <param name="References">The saved columns and sorted column names.</param>
	private sealed record SavedLayout(string ListName, bool IsSelectionWindow, IReadOnlyList<SavedReference> References);

	/// <summary>The page's lists before and after the save, and each listed object's columns, read once per object.</summary>
	private sealed class ListComparison(
		IReadOnlyDictionary<string, PageList> after,
		IReadOnlyDictionary<string, PageList> before,
		Func<string, ObjectColumns> entityColumns) {

		private readonly Dictionary<string, ObjectColumns> _objectColumns = new(StringComparer.Ordinal);

		/// <summary>Adds the row's owner to <paramref name="broken"/> and <paramref name="replaced"/>, per list of
		/// <paramref name="savedLayouts"/>, the layouts the row holds.</summary>
		internal void Classify(SavedPageSettingsRow row, IEnumerable<SavedLayout> savedLayouts,
			List<SavedListSettingsOwner> broken, List<SavedListSettingsOwner> replaced) {
			string kind = OwnerKind(row);
			foreach ((string listName, bool isSelectionWindow, IReadOnlyList<SavedReference> saved) in savedLayouts) {
				// A list that is gone from the page is not shown, so its saved columns cannot break it.
				if (!after.TryGetValue(listName, out PageList list)) {
					continue;
				}
				PageList listBefore = before?.GetValueOrDefault(listName);
				var brokenNames = new List<string>();
				var replacedNames = new List<string>();
				foreach (SavedReference reference in saved) {
					if (!isSelectionWindow && list.IsBroken(reference, ColumnsOf)) {
						brokenNames.Add(reference.Name);
					} else if (IsReplaced(reference, list, listBefore)) {
						replacedNames.Add(reference.Name);
					}
				}
				AddOwner(broken, row, kind, listName, brokenNames);
				AddOwner(replaced, row, kind, listName, replacedNames);
			}
		}

		// On the list before the save and not after it: the owner keeps seeing the column instead of what replaced it.
		private static bool IsReplaced(SavedReference reference, PageList list, PageList listBefore) =>
			!reference.IsSort && listBefore is not null && listBefore.Codes.Contains(reference.Name)
			&& !list.Codes.Contains(reference.Name);

		private static string OwnerKind(SavedPageSettingsRow row) {
			if (!row.NamesOwner) {
				return "unknown";
			}
			return row.IsRole ? "role" : "user";
		}

		private static void AddOwner(List<SavedListSettingsOwner> owners, SavedPageSettingsRow row, string kind,
			string listName, List<string> columns) {
			if (columns.Count > 0) {
				owners.Add(new SavedListSettingsOwner(row.Owner, kind, listName, columns));
			}
		}

		private ObjectColumns ColumnsOf(PageList list) {
			if (list.EntitySchemaName is null) {
				return null;
			}
			if (!_objectColumns.TryGetValue(list.EntitySchemaName, out ObjectColumns columns)) {
				columns = entityColumns(list.EntitySchemaName);
				_objectColumns[list.EntitySchemaName] = columns;
			}
			return columns;
		}
	}

	/// <summary>A list on the page: its column codes and paths, its rows' attributes and the object it lists.</summary>
	private sealed record PageList(
		string Name,
		string ItemsAttribute,
		string DataSourceName,
		HashSet<string> Codes,
		HashSet<string> Paths,
		HashSet<string> RowAttributes,
		string EntitySchemaName) {

		/// <summary>Whether the list can no longer show a saved column, or sort by a saved column name.</summary>
		/// <remarks>
		/// A row has an attribute for a saved column when the page declares one under its code, or when the owner's
		/// layout itself gives it one (<see cref="SavedReference.HasOwnAttribute"/>); a column with neither shows
		/// "Column not found", whatever its own saved path says. An attribute the owner's layout builds is judged by
		/// the object column it shows: with the object's columns unknown, or a path that cannot be read against the
		/// list's object, it is not judged, so a column a user added is never reported on a guess, and a column on a
		/// backward reference (an aggregated column) is never judged. A sorted name (older shape only) is broken only
		/// when it is none of the list's codes, paths or row attributes and the object has no such column.
		/// </remarks>
		internal bool IsBroken(SavedReference reference, Func<PageList, ObjectColumns> objectColumns) {
			if (Codes.Contains(reference.Name) || RowAttributes.Contains(reference.Name)) {
				return false;
			}
			if (reference.IsSort) {
				return !Paths.Contains(reference.Name) && objectColumns(this) is { } sortable
					&& !sortable.Has(FirstSegment(reference.Name));
			}
			if (!reference.HasOwnAttribute) {
				return true;
			}
			if (string.IsNullOrEmpty(reference.OwnPath)) {
				return false;
			}
			string first = FirstSegment(reference.OwnPath);
			// A backward reference ([Activity:UsrOrder].Id) is an aggregated column a user added, such as
			// "Number of activities"; the browser builds it from that path, so it is not judged by the object's columns.
			if (first.StartsWith('[')) {
				return false;
			}
			return objectColumns(this) is { } columns && !columns.Has(first);
		}

		/// <summary>A row attribute's path ("PDS.UsrPrice") as a path on the list's object ("UsrPrice"), or
		/// <see langword="null"/> when the attribute reads another data source.</summary>
		internal string ObjectPath(string attributePath) {
			int dot = attributePath.IndexOf('.');
			return dot > 0 && attributePath[..dot] == DataSourceName ? attributePath[(dot + 1)..] : null;
		}

		private static string FirstSegment(string path) {
			int dot = path.IndexOf('.');
			return dot < 0 ? path : path[..dot];
		}

		internal static IReadOnlyDictionary<string, PageList> ReadAll(PageBundleInfo page) {
			var lists = new Dictionary<string, PageList>(StringComparer.Ordinal);
			JsonObject attributes = page?.ViewModelConfig?[AttributesKey] as JsonObject;
			JsonObject dataSources = page?.ModelConfig?["dataSources"] as JsonObject;
			foreach (JsonObject element in Walk(page?.ViewConfig)) {
				if (ReadList(element, attributes, dataSources) is { } list) {
					lists[list.Name] = list;
				}
			}
			return lists;
		}

		// A list is a view element with columns whose items are bound to a collection attribute ("$Items").
		private static PageList ReadList(JsonObject element, JsonObject attributes, JsonObject dataSources) {
			string name = Text(element["name"]);
			if (name is null || element["columns"] is not JsonArray columns
				|| Text(element["items"]) is not { } items || !items.StartsWith('$')) {
				return null;
			}
			string itemsAttribute = items[1..];
			JsonObject itemAttributes =
				Child(Child(attributes?[itemsAttribute], "viewModelConfig"), AttributesKey) as JsonObject;
			string dataSourceName = Text(Child(Child(attributes?[itemsAttribute], "modelConfig"), "path"));
			string entity = dataSourceName is null
				? null
				: Text(Child(Child(dataSources?[dataSourceName], "config"), "entitySchemaName"));
			var codes = new HashSet<string>(StringComparer.Ordinal);
			var paths = new HashSet<string>(StringComparer.Ordinal);
			foreach (JsonObject column in columns.OfType<JsonObject>()) {
				ReadColumn(column, itemAttributes, dataSourceName, codes, paths);
			}
			var rowAttributes = new HashSet<string>(
				itemAttributes?.Select(pair => pair.Key) ?? [], StringComparer.Ordinal);
			return new PageList(name, itemsAttribute, dataSourceName, codes, paths, rowAttributes, entity);
		}

		private static void ReadColumn(JsonObject column, JsonObject itemAttributes, string dataSourceName,
			HashSet<string> codes, HashSet<string> paths) {
			if (Text(column["path"]) is { } path) {
				paths.Add(path);
			}
			if (Text(column["code"]) is not { } code) {
				return;
			}
			codes.Add(code);
			if (Text(Child(Child(itemAttributes?[code], "modelConfig"), "path")) is { } attributePath) {
				paths.Add(WithoutDataSource(attributePath, dataSourceName));
			}
		}

		// "PDS.Name" in the item attribute is "Name" in a saved column.
		private static string WithoutDataSource(string attributePath, string dataSourceName) {
			int dot = attributePath.IndexOf('.');
			return dot > 0 && attributePath[..dot] == dataSourceName ? attributePath[(dot + 1)..] : attributePath;
		}

		private static IEnumerable<JsonObject> Walk(JsonNode node) {
			switch (node) {
				case JsonArray array:
					foreach (JsonObject found in array.SelectMany(Walk)) {
						yield return found;
					}
					break;
				case JsonObject obj:
					yield return obj;
					foreach (JsonObject found in obj.Select(pair => pair.Value).SelectMany(Walk)) {
						yield return found;
					}
					break;
			}
		}
	}
}

/// <summary>
/// An object's column names as the site lists them. A read that failed is passed on as <see langword="null"/>
/// (unknown), never as an empty set, so no saved column is judged on a guess.
/// </summary>
internal sealed record ObjectColumns(IReadOnlySet<string> Names) {

	internal bool Has(string name) => Names.Contains(name);
}
