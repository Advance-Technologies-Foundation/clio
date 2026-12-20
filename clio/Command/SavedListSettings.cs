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
/// Who will see "Column not found" in a Freedom UI list after a page write, because their saved settings for that
/// list name a column the list no longer has (APD-21135). clio only reports; it changes nobody's settings.
/// </summary>
/// <remarks>
/// Freedom UI keeps a page's saved settings in <c>SysProfileData</c> under <c>Schema__&lt;PageSchemaName&gt;</c>, one row
/// per owner: a role row (for example "All employees") holds the defaults an administrator applied for everyone, a
/// user row holds that user's own settings. The row's <c>ObjectData</c> is a diff of the page: a list's saved columns
/// sit in <c>viewConfigDiff[name=&lt;list&gt;].values.columns[]</c> (<c>code</c>, <c>path</c>) or, in the newer shape, in
/// <c>values._designOptions.designSettings.columns[]</c> (<c>viewMetadata.code</c>, <c>modelMetadata.path</c>), and its
/// sorting in <c>viewModelConfig.attributes.&lt;items&gt;Sorting.value[].columnName</c> or <c>designSettings.sorting</c>.
/// Verified on a local Creatio on 20 Dec 2026.
/// </remarks>
public sealed class SavedListSettingsReport {

	/// <summary>Owners whose saved settings name a column the list no longer has.</summary>
	[JsonPropertyName("affected")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<SavedListSettingsOwner> Affected { get; init; }

	/// <summary>Owners with saved settings for the page that clio could not check.</summary>
	[JsonPropertyName("unchecked-owners")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string> UncheckedOwners { get; init; }

	/// <summary>What the lists above mean and what the owners can do.</summary>
	[JsonPropertyName("note")]
	public string Note { get; init; }
}

/// <summary>One owner's saved settings for one list that name columns the list no longer has.</summary>
/// <param name="Owner">The user's or role's name.</param>
/// <param name="OwnerKind"><c>user</c>, or <c>role</c> for defaults an administrator applied to a role.</param>
/// <param name="List">The list's element name on the page.</param>
/// <param name="Columns">The saved column codes or paths the list no longer has.</param>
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

	internal const string AffectedNote =
		"These owners' saved settings for this page name list columns the page no longer has, so they see "
		+ "\"Column not found\" in that list until they choose \"Restore default settings\" in the list's settings "
		+ "(for a role, an administrator saves the role's defaults again). clio changed nobody's settings.";

	internal const string UncheckedNoteFormat =
		"These owners have saved settings for this page, but the site does not let clio read them ({0}). If this "
		+ "write removed or renamed a list column, they may see \"Column not found\" in that list until they choose "
		+ "\"Restore default settings\". clio changed nobody's settings.";

	private const string SortingSuffix = "Sorting";

	/// <summary>
	/// Returns the report, or <see langword="null"/> when no owner is affected and none was left unchecked.
	/// </summary>
	/// <param name="read">The rows saved for the page.</param>
	/// <param name="page">The page's merged configuration after the write.</param>
	/// <param name="entityColumns">An object's column names, or <see langword="null"/> when they could not be read.</param>
	internal static SavedListSettingsReport Analyze(SavedPageSettingsRead read, PageBundleInfo page,
		Func<string, IReadOnlySet<string>> entityColumns) {
		if (read?.Rows is not { Count: > 0 } rows) {
			return null;
		}
		if (read.ObjectDataFailure is not null) {
			return new SavedListSettingsReport {
				UncheckedOwners = rows.Select(Describe).Distinct(StringComparer.Ordinal).ToList(),
				Note = string.Format(UncheckedNoteFormat, read.ObjectDataFailure)
			};
		}
		IReadOnlyDictionary<string, PageList> lists = PageList.ReadAll(page);
		var entityCache = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
		var affected = new List<SavedListSettingsOwner>();
		foreach (SavedPageSettingsRow row in rows) {
			foreach ((string listName, List<string> saved) in SavedColumns(row.ObjectData, lists)) {
				if (!lists.TryGetValue(listName, out PageList list)) {
					// A list that is gone from the page is not shown, so its saved columns cannot break it.
					continue;
				}
				IReadOnlySet<string> objectColumns = list.EntitySchemaName is null
					? null
					: entityCache.TryGetValue(list.EntitySchemaName, out IReadOnlySet<string> cached)
						? cached
						: entityCache[list.EntitySchemaName] = entityColumns(list.EntitySchemaName);
				List<string> stale = saved.Where(reference => !list.Resolves(reference, objectColumns))
					.Select(Display).Distinct(StringComparer.Ordinal).ToList();
				if (stale.Count > 0) {
					affected.Add(new SavedListSettingsOwner(row.Owner, row.IsRole ? "role" : "user", listName, stale));
				}
			}
		}
		if (affected.Count == 0) {
			return null;
		}
		// An owner can hold more than one row for a page (one per culture on the stand this was verified on).
		List<SavedListSettingsOwner> merged = affected
			.GroupBy(owner => (owner.Owner, owner.OwnerKind, owner.List))
			.Select(group => new SavedListSettingsOwner(group.Key.Owner, group.Key.OwnerKind, group.Key.List,
				group.SelectMany(owner => owner.Columns).Distinct(StringComparer.Ordinal).ToList()))
			.ToList();
		return new SavedListSettingsReport { Affected = merged, Note = AffectedNote };
	}

	private static string Describe(SavedPageSettingsRow row) => row.IsRole ? $"{row.Owner} (role)" : row.Owner;

	/// <summary>Each list's saved column references in one row: codes, paths and sorted column names.</summary>
	private static Dictionary<string, List<string>> SavedColumns(string objectData,
		IReadOnlyDictionary<string, PageList> lists) {
		var saved = new Dictionary<string, List<string>>(StringComparer.Ordinal);
		JsonNode schema;
		try {
			schema = string.IsNullOrWhiteSpace(objectData) ? null : JsonNode.Parse(objectData)?["schema"];
		} catch (JsonException) {
			return saved;
		}
		if (schema is null) {
			return saved;
		}
		foreach (JsonObject operation in (schema["viewConfigDiff"] as JsonArray ?? []).OfType<JsonObject>()) {
			string listName = Text(operation["name"]);
			if (listName is null || operation["values"] is not JsonObject values) {
				continue;
			}
			List<string> references = [];
			foreach (JsonObject column in (values["columns"] as JsonArray ?? []).OfType<JsonObject>()) {
				AddColumn(references, Text(column["code"]), Text(column["path"]));
			}
			JsonObject design = values["_designOptions"]?["designSettings"] as JsonObject;
			foreach (JsonObject column in (design?["columns"] as JsonArray ?? []).OfType<JsonObject>()) {
				AddColumn(references, Text(column["viewMetadata"]?["code"]), Text(column["modelMetadata"]?["path"]));
			}
			foreach (JsonObject sort in (design?["sorting"] as JsonArray ?? []).OfType<JsonObject>()) {
				AddSorted(references, Text(sort["columnName"]));
			}
			if (references.Count > 0) {
				Add(saved, listName, references);
			}
		}
		if (schema["viewModelConfig"]?["attributes"] is JsonObject attributes) {
			foreach ((string attributeName, JsonNode attribute) in attributes) {
				if (!attributeName.EndsWith(SortingSuffix, StringComparison.Ordinal)
					|| attribute?["value"] is not JsonArray sorting) {
					continue;
				}
				string items = attributeName[..^SortingSuffix.Length];
				string listName = lists.Values.FirstOrDefault(list => list.ItemsAttribute == items)?.Name;
				if (listName is null) {
					continue;
				}
				List<string> references = [];
				foreach (JsonObject sort in sorting.OfType<JsonObject>()) {
					AddSorted(references, Text(sort["columnName"]));
				}
				Add(saved, listName, references);
			}
		}
		return saved;
	}

	// A saved column is one reference: its code when it has one, else its path. The pair travels joined so the
	// check can accept either half; the report shows the code.
	private static void AddColumn(List<string> references, string code, string path) {
		if (code is null && path is null) {
			return;
		}
		references.Add(path is null ? code : $"{code}\u0001{path}");
	}

	private static string Display(string reference) {
		int separator = reference.IndexOf('\u0001');
		return separator <= 0 ? reference[(separator + 1)..] : reference[..separator];
	}

	private static void AddSorted(List<string> references, string columnName) {
		if (columnName is not null) {
			references.Add($"\u0001{columnName}");
		}
	}

	private static void Add(Dictionary<string, List<string>> saved, string listName, List<string> references) {
		if (!saved.TryGetValue(listName, out List<string> existing)) {
			saved[listName] = existing = [];
		}
		existing.AddRange(references);
	}

	private static string Text(JsonNode node) =>
		node is JsonValue value && value.TryGetValue(out string text) && !string.IsNullOrWhiteSpace(text)
			? text
			: null;

	/// <summary>A list on the page as it is now: its columns and the object it lists.</summary>
	private sealed record PageList(
		string Name,
		string ItemsAttribute,
		HashSet<string> Codes,
		HashSet<string> Paths,
		string EntitySchemaName) {

		/// <summary>
		/// Whether a saved reference still points at something: a column of the list, or a column of the listed
		/// object, which the browser can add back from its path (a column a user added in the list's settings).
		/// </summary>
		internal bool Resolves(string reference, IReadOnlySet<string> objectColumns) {
			int separator = reference.IndexOf('\u0001');
			string code = separator < 0 ? reference : reference[..separator];
			string path = separator < 0 ? null : reference[(separator + 1)..];
			if (!string.IsNullOrEmpty(code) && Codes.Contains(code)) {
				return true;
			}
			if (string.IsNullOrEmpty(path)) {
				return false;
			}
			if (Codes.Contains(path) || Paths.Contains(path)) {
				return true;
			}
			// With the object's columns unknown, a saved column that has a path is not judged, so a column a user
			// added from the object is never reported as broken on a guess.
			return objectColumns is null || objectColumns.Contains(path.Split('.')[0]);
		}

		internal static IReadOnlyDictionary<string, PageList> ReadAll(PageBundleInfo page) {
			var lists = new Dictionary<string, PageList>(StringComparer.Ordinal);
			JsonObject attributes = page?.ViewModelConfig?["attributes"] as JsonObject;
			JsonObject dataSources = page?.ModelConfig?["dataSources"] as JsonObject;
			foreach (JsonObject element in Walk(page?.ViewConfig)) {
				string name = Text(element["name"]);
				if (name is null || element["columns"] is not JsonArray columns
					|| Text(element["items"]) is not { } items || !items.StartsWith('$')) {
					continue;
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
					if (Text(column["code"]) is { } code) {
						codes.Add(code);
						// "PDS.Name" in the item attribute is "Name" in a saved column.
						if (Text(itemAttributes?[code]?["modelConfig"]?["path"]) is { } attributePath) {
							int dot = attributePath.IndexOf('.');
							paths.Add(dot < 0 ? attributePath : attributePath[(dot + 1)..]);
						}
					}
					if (Text(column["path"]) is { } path) {
						paths.Add(path);
					}
				}
				lists[name] = new PageList(name, itemsAttribute, codes, paths, entity);
			}
			return lists;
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
