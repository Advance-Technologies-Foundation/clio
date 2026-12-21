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
/// Freedom UI keeps a page's saved settings in <c>SysProfileData</c> under <c>Schema__&lt;PageSchemaName&gt;</c>, one row
/// per owner: a role row (for example "All employees") holds the defaults an administrator applied for everyone, a
/// user row holds that user's own settings. The row's <c>ObjectData</c> is a diff of the page: a list's saved columns
/// sit in <c>viewConfigDiff[name=&lt;list&gt;].values.columns[]</c> (<c>code</c>, <c>path</c>) or, in the newer shape, in
/// <c>values._designOptions.designSettings.columns[]</c> (<c>viewMetadata.code</c>, <c>modelMetadata.path</c>), and its
/// sorting in <c>viewModelConfig.attributes.&lt;items&gt;Sorting.value[].columnName</c> or <c>designSettings.sorting</c>.
/// Verified on a local Creatio on 20 Dec 2026.
/// <para>
/// How the browser uses them, read in the same stand's Freedom UI bundle: the saved columns replace the list's columns
/// for that owner; a column saved with its own <c>modelMetadata</c> gets its row attribute built from that path
/// (<c>_applyDataGridColumns</c>), which is how a column a user added from the object works; and a cell shows
/// "Column not found" only when the row has no attribute named after the column's code.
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
/// <param name="Owner">The user's or role's name.</param>
/// <param name="OwnerKind"><c>user</c>, or <c>role</c> for defaults an administrator applied to a role.</param>
/// <param name="List">The list's element name on the page.</param>
/// <param name="Columns">The saved column codes, or sorted column names, in question.</param>
public sealed record SavedListSettingsOwner(
	[property: JsonPropertyName("owner")] string Owner,
	[property: JsonPropertyName("owner-kind")] string OwnerKind,
	[property: JsonPropertyName("list")] string List,
	[property: JsonPropertyName("columns")] IReadOnlyList<string> Columns);

/// <summary>One <c>SysProfileData</c> row saved for a page.</summary>
/// <param name="Owner">The owner's name.</param>
/// <param name="IsRole">Whether the owner is a role rather than a user.</param>
/// <param name="ObjectData">The saved diff as JSON, or <see langword="null"/> when the site does not let clio read it.</param>
public sealed record SavedPageSettingsRow(string Owner, bool IsRole, string ObjectData);

/// <summary>The rows saved for a page, and why <c>ObjectData</c> could not be read when it could not.</summary>
public sealed record SavedPageSettingsRead(IReadOnlyList<SavedPageSettingsRow> Rows, string ObjectDataFailure);

/// <summary>Reads the <c>SysProfileData</c> rows Freedom UI saved for one page.</summary>
public interface ISavedPageSettingsReader {

	/// <summary>Reads every owner's saved settings for <paramref name="pageSchemaName"/>.</summary>
	SavedPageSettingsRead Read(string pageSchemaName);
}

/// <inheritdoc />
public sealed class SavedPageSettingsReader(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: ISavedPageSettingsReader {

	internal const string KeyPrefix = "Schema__";

	/// <summary>More owners than this for one page is not a list a caller acts on owner by owner.</summary>
	internal const int MaxRows = 2000;

	// SysAdminUnitTypeValue: 4 is a user, 5 a portal user; every other value is an organization unit or a role.
	private const int UserType = 4;
	private const int PortalUserType = 5;

	/// <inheritdoc />
	public SavedPageSettingsRead Read(string pageSchemaName) {
		try {
			return new SavedPageSettingsRead(Select(pageSchemaName, withObjectData: true), null);
		} catch (InvalidOperationException exception)
			when (exception.Message.StartsWith(SelectQueryHelper.FailureMessagePrefix, StringComparison.Ordinal)) {
			// A .NET Framework site refuses ObjectData in a select (NotSupportedException, clio ENG-95229 diary,
			// Aug 2026); Key and SysUser stay readable, so the owners can still be named.
			return new SavedPageSettingsRead(Select(pageSchemaName, withObjectData: false), exception.Message);
		}
	}

	private List<SavedPageSettingsRow> Select(string pageSchemaName, bool withObjectData) {
		var columns = new List<SelectQueryHelper.SelectQueryColumnDefinition> {
			new("Id", "Id", OrderDirection: 1, OrderPosition: 0),
			new("SysUser.Name", "SysUserName"),
			new("SysUser.SysAdminUnitTypeValue", "SysUserType"),
			new("Contact.Name", "ContactName")
		};
		if (withObjectData) {
			columns.Add(new("ObjectData", "ObjectData"));
		}
		object query = SelectQueryHelper.BuildSelectQuery("SysProfileData", columns,
			[new SelectQueryHelper.SelectQueryFilterDefinition("Key", KeyPrefix + pageSchemaName,
				SelectQueryHelper.TextDataValueType)],
			MaxRows);
		RowsResponse response = SelectQueryHelper.ExecuteSelectQuery<RowsResponse>(
			applicationClient, serviceUrlBuilder, query);
		return response.Rows.Select(row => new SavedPageSettingsRow(
				string.IsNullOrWhiteSpace(row.SysUserName) ? row.ContactName ?? string.Empty : row.SysUserName,
				!string.IsNullOrWhiteSpace(row.SysUserName) && row.SysUserType is not (UserType or PortalUserType),
				row.ObjectData))
			.ToList();
	}

	private sealed class RowsResponse : SelectQueryHelper.SelectQueryResponseBaseDto {

		[JsonPropertyName("rows")]
		public List<Row> Rows { get; set; } = [];
	}

	private sealed class Row {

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

	internal const string FixNote =
		"Each of them gets the current list by opening the list's settings and choosing \"Restore default "
		+ "settings\"; for a role, an administrator saves the role's default layout again.";

	internal const string NotComparedNote =
		"clio could not read the page as it was before the save, so it could not tell whose saved layout still shows "
		+ "columns this save took off the list.";

	internal const string NobodyChangedNote = "clio changed nobody's settings.";

	internal const string UncheckedNoteFormat =
		"These people have saved settings for this page, but the site does not let clio read them ({0}). If this "
		+ "save changed a list's columns, they may still see the old columns, or \"Column not found\", until they "
		+ "choose \"Restore default settings\" in the list's settings. clio changed nobody's settings.";

	private const string SortingSuffix = "Sorting";

	/// <summary>
	/// Returns the report, or <see langword="null"/> when no owner is affected, none was left unchecked and the
	/// comparison with the page before the save was made.
	/// </summary>
	/// <param name="read">The rows saved for the page.</param>
	/// <param name="pageBefore">The page's merged configuration before the write, or <see langword="null"/> when it
	/// could not be read; then no column is reported as replaced.</param>
	/// <param name="pageAfter">The page's merged configuration after the write.</param>
	/// <param name="entityColumns">An object's column names, or <see langword="null"/> when they could not be read;
	/// then a saved column with its own path is never reported as broken on a guess.</param>
	internal static SavedListSettingsReport Analyze(SavedPageSettingsRead read, PageBundleInfo pageBefore,
		PageBundleInfo pageAfter, Func<string, ObjectColumns> entityColumns) {
		if (read?.Rows is not { Count: > 0 } rows) {
			return null;
		}
		if (read.ObjectDataFailure is not null) {
			return new SavedListSettingsReport {
				UncheckedOwners = rows.Select(Describe).Distinct(StringComparer.Ordinal).ToList(),
				Note = string.Format(UncheckedNoteFormat, read.ObjectDataFailure)
			};
		}
		IReadOnlyDictionary<string, PageList> after = PageList.ReadAll(pageAfter);
		var comparison = new ListComparison(after,
			pageBefore is null ? null : PageList.ReadAll(pageBefore), entityColumns);
		var broken = new List<SavedListSettingsOwner>();
		var replaced = new List<SavedListSettingsOwner>();
		foreach (SavedPageSettingsRow row in rows) {
			comparison.Classify(row, SavedReferences(row.ObjectData, after), broken, replaced);
		}
		bool compared = pageBefore is not null;
		if (broken.Count == 0 && replaced.Count == 0 && compared) {
			return null;
		}
		return new SavedListSettingsReport {
			Broken = broken.Count == 0 ? null : Merge(broken),
			Replaced = replaced.Count == 0 ? null : Merge(replaced),
			Note = ComposeNote(broken.Count > 0, replaced.Count > 0, compared)
		};
	}

	private static string ComposeNote(bool anyBroken, bool anyReplaced, bool compared) {
		var note = new List<string>();
		if (anyBroken) {
			note.Add(BrokenNote);
		}
		if (anyReplaced) {
			note.Add(ReplacedNote);
		}
		if (anyBroken || anyReplaced) {
			note.Add(FixNote);
		}
		if (!compared) {
			note.Add(NotComparedNote);
		}
		note.Add(NobodyChangedNote);
		return string.Join(" ", note);
	}

	// An owner can hold more than one row for a page (one per culture on the stand this was verified on).
	private static List<SavedListSettingsOwner> Merge(List<SavedListSettingsOwner> owners) =>
		owners.GroupBy(owner => (owner.Owner, owner.OwnerKind, owner.List))
			.Select(group => new SavedListSettingsOwner(group.Key.Owner, group.Key.OwnerKind, group.Key.List,
				group.SelectMany(owner => owner.Columns).Distinct(StringComparer.Ordinal).ToList()))
			.ToList();

	private static string Describe(SavedPageSettingsRow row) => row.IsRole ? $"{row.Owner} (role)" : row.Owner;

	/// <summary>Each list's saved columns and sorted column names in one row.</summary>
	private static Dictionary<string, List<SavedReference>> SavedReferences(string objectData,
		IReadOnlyDictionary<string, PageList> lists) {
		var saved = new Dictionary<string, List<SavedReference>>(StringComparer.Ordinal);
		if (ReadSchema(objectData) is not { } schema) {
			return saved;
		}
		foreach (JsonObject operation in Objects(schema["viewConfigDiff"])) {
			if (Text(operation["name"]) is { } listName && operation["values"] is JsonObject values) {
				Add(saved, listName, ReadSavedColumns(values));
			}
		}
		if (schema["viewModelConfig"]?["attributes"] is JsonObject attributes) {
			AddSavedSorting(saved, attributes, lists);
		}
		return saved;
	}

	private static JsonNode ReadSchema(string objectData) {
		if (string.IsNullOrWhiteSpace(objectData)) {
			return null;
		}
		try {
			return JsonNode.Parse(objectData)?["schema"];
		} catch (JsonException) {
			return null;
		}
	}

	// Both shapes the platform saves: columns with code and path, and _designOptions.designSettings with
	// viewMetadata.code and modelMetadata.path. The newer shape's sorting ({direction, columnCode}) is not read:
	// the browser drops a sort whose code has no row attribute, so a stale one never shows "Column not found".
	private static List<SavedReference> ReadSavedColumns(JsonObject values) {
		List<SavedReference> references = [];
		foreach (JsonObject column in Objects(values["columns"])) {
			AddColumn(references, Text(column["code"]), Text(column["path"]));
		}
		JsonObject design = values["_designOptions"]?["designSettings"] as JsonObject;
		foreach (JsonObject column in Objects(design?["columns"])) {
			AddColumn(references, Text(column["viewMetadata"]?["code"]), Text(column["modelMetadata"]?["path"]));
		}
		return references;
	}

	// The older shape keeps a list's sorting in the view model, as <Items>Sorting.
	private static void AddSavedSorting(Dictionary<string, List<SavedReference>> saved, JsonObject attributes,
		IReadOnlyDictionary<string, PageList> lists) {
		foreach ((string attributeName, JsonNode attribute) in attributes) {
			if (SortedListName(attributeName, lists) is not { } listName) {
				continue;
			}
			List<SavedReference> references = [];
			foreach (JsonObject sort in Objects(attribute?["value"])) {
				AddSorted(references, Text(sort["columnName"]));
			}
			Add(saved, listName, references);
		}
	}

	private static string SortedListName(string attributeName, IReadOnlyDictionary<string, PageList> lists) {
		if (!attributeName.EndsWith(SortingSuffix, StringComparison.Ordinal)) {
			return null;
		}
		string items = attributeName[..^SortingSuffix.Length];
		return lists.Values.FirstOrDefault(list => list.ItemsAttribute == items)?.Name;
	}

	private static IEnumerable<JsonObject> Objects(JsonNode node) =>
		node is JsonArray array ? array.OfType<JsonObject>() : [];

	// A saved column is shown under its code, so an entry without one is not a column of the list: the newer shape
	// keeps the primary column ({"name":"Id","path":"Id"}) and hidden sort columns that way (read on a local Creatio,
	// 20 Dec 2026).
	private static void AddColumn(List<SavedReference> references, string code, string path) {
		if (code is not null) {
			references.Add(new SavedReference(code, path, false));
		}
	}

	private static void AddSorted(List<SavedReference> references, string columnName) {
		if (columnName is not null) {
			references.Add(new SavedReference(columnName, null, true));
		}
	}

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

	/// <summary>A saved column (its code and, when saved with one, its own path) or a sorted column name.</summary>
	private sealed record SavedReference(string Name, string Path, bool IsSort);

	/// <summary>The page's lists before and after the save, and each listed object's columns, read once per object.</summary>
	private sealed class ListComparison(
		IReadOnlyDictionary<string, PageList> after,
		IReadOnlyDictionary<string, PageList> before,
		Func<string, ObjectColumns> entityColumns) {

		private readonly Dictionary<string, ObjectColumns> _objectColumns = new(StringComparer.Ordinal);

		/// <summary>Adds the row's owner to <paramref name="broken"/> and <paramref name="replaced"/>, per list of
		/// <paramref name="savedLists"/>, the row's saved columns.</summary>
		internal void Classify(SavedPageSettingsRow row, Dictionary<string, List<SavedReference>> savedLists,
			List<SavedListSettingsOwner> broken, List<SavedListSettingsOwner> replaced) {
			string kind = row.IsRole ? "role" : "user";
			foreach ((string listName, List<SavedReference> saved) in savedLists) {
				// A list that is gone from the page is not shown, so its saved columns cannot break it.
				if (!after.TryGetValue(listName, out PageList list)) {
					continue;
				}
				PageList listBefore = before?.GetValueOrDefault(listName);
				var brokenNames = new List<string>();
				var replacedNames = new List<string>();
				foreach (SavedReference reference in saved) {
					if (list.IsBroken(reference, ColumnsOf)) {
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
		HashSet<string> Codes,
		HashSet<string> Paths,
		HashSet<string> RowAttributes,
		string EntitySchemaName) {

		/// <summary>Whether the list can no longer show a saved column, or sort by a saved column name.</summary>
		/// <remarks>
		/// A row has an attribute for a saved column when the page declares one under its code, or when the column was
		/// saved with its own path and that path still starts with a column of the object. With the object's columns
		/// unknown, a saved column with its own path is not judged, so a column a user added is never reported on a
		/// guess, and a column on a backward reference (an aggregated column) is never judged. A sorted name (older
		/// shape only) is broken only when it is none of the list's codes, paths or row attributes and the object has
		/// no such column.
		/// </remarks>
		internal bool IsBroken(SavedReference reference, Func<PageList, ObjectColumns> objectColumns) {
			if (Codes.Contains(reference.Name) || RowAttributes.Contains(reference.Name)) {
				return false;
			}
			if (reference.IsSort) {
				return !Paths.Contains(reference.Name) && objectColumns(this) is { } sortable
					&& !sortable.Has(FirstSegment(reference.Name));
			}
			if (string.IsNullOrEmpty(reference.Path)) {
				return true;
			}
			string first = FirstSegment(reference.Path);
			// A backward reference ([Activity:UsrTradeRequest].Id) is an aggregated column a user added, such as
			// "Number of activities"; the browser builds it from that path, so it is not judged by the object's columns.
			if (first.StartsWith('[')) {
				return false;
			}
			return objectColumns(this) is { } columns && !columns.Has(first);
		}

		private static string FirstSegment(string path) {
			int dot = path.IndexOf('.');
			return dot < 0 ? path : path[..dot];
		}

		internal static IReadOnlyDictionary<string, PageList> ReadAll(PageBundleInfo page) {
			var lists = new Dictionary<string, PageList>(StringComparer.Ordinal);
			JsonObject attributes = page?.ViewModelConfig?["attributes"] as JsonObject;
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
			JsonObject itemAttributes = attributes?[itemsAttribute]?["viewModelConfig"]?["attributes"] as JsonObject;
			string dataSourceName = Text(attributes?[itemsAttribute]?["modelConfig"]?["path"]);
			string entity = dataSourceName is null
				? null
				: Text(dataSources?[dataSourceName]?["config"]?["entitySchemaName"]);
			var codes = new HashSet<string>(StringComparer.Ordinal);
			var paths = new HashSet<string>(StringComparer.Ordinal);
			foreach (JsonObject column in columns.OfType<JsonObject>()) {
				ReadColumn(column, itemAttributes, dataSourceName, codes, paths);
			}
			var rowAttributes = new HashSet<string>(
				itemAttributes?.Select(pair => pair.Key) ?? [], StringComparer.Ordinal);
			return new PageList(name, itemsAttribute, codes, paths, rowAttributes, entity);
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
			if (Text(itemAttributes?[code]?["modelConfig"]?["path"]) is { } attributePath) {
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
