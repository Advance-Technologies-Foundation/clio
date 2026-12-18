using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Clio.Command;

/// <summary>One MS Word printable (<c>SysModuleReport</c> row) as <c>bind-printable</c> reads it.</summary>
/// <param name="Id">The printable id.</param>
/// <param name="Caption">The printable caption.</param>
/// <param name="TypeId">The <c>Type</c> lookup id; MS Word is <see cref="ListPrintablesCommand.MsWordPrintableTypeId"/>.</param>
/// <param name="EntitySchemaName">The <c>SysEntitySchema</c> name; empty when the printable has none.</param>
/// <param name="ModuleId">The <c>SysModule</c> id; <see langword="null"/> when the printable has none.</param>
/// <param name="ModuleEntitySchemaName">The schema name of the module's entity; empty when there is none.</param>
/// <param name="ModuleEntitySchemaUId">The schema UId of the module's entity; <see langword="null"/> when there is none.</param>
/// <param name="MacrosSettings">The field list.</param>
/// <param name="MacrosList">The older field list, read when <paramref name="MacrosSettings"/> is empty.</param>
internal sealed record PrintableRow(
	Guid Id,
	string Caption,
	Guid TypeId,
	string? EntitySchemaName,
	Guid? ModuleId,
	string? ModuleEntitySchemaName,
	Guid? ModuleEntitySchemaUId,
	string? MacrosSettings,
	string? MacrosList) {

	/// <summary>The entity the printable is bound under: <c>SysEntitySchema</c>, else the module's entity.</summary>
	public string? EntityName {
		get {
			if (!string.IsNullOrWhiteSpace(EntitySchemaName)) {
				return EntitySchemaName;
			}
			return string.IsNullOrWhiteSpace(ModuleEntitySchemaName) ? null : ModuleEntitySchemaName;
		}
	}
}

/// <summary>One table part (<c>SysModuleReportTable</c> row) of a printable.</summary>
/// <param name="Id">The table part id.</param>
/// <param name="PrintableId">The printable the table part belongs to.</param>
/// <param name="Name">The table part name.</param>
/// <param name="ObjectId">The UId of the entity schema the table part lists.</param>
/// <param name="ReferenceColumn">The column of <paramref name="ObjectId"/> that points at the report entity: a column
/// UId, or a caption in old data.</param>
/// <param name="ObjectColumnPath">The report entity column the reference matches, as a <c>metaPath</c>.</param>
/// <param name="MacrosSettings">The field list.</param>
/// <param name="MacrosList">The older field list.</param>
/// <param name="HasFilter">Whether the binary <c>Filter</c> holds a value.</param>
/// <param name="FilterSettings">The serialized filter.</param>
internal sealed record PrintableTablePartRow(
	Guid Id,
	Guid PrintableId,
	string Name,
	Guid ObjectId,
	string? ReferenceColumn,
	string? ObjectColumnPath,
	string? MacrosSettings,
	string? MacrosList,
	bool HasFilter,
	string? FilterSettings);

/// <summary>The schema a printable reference resolves against.</summary>
internal enum PrintableReferenceBase {
	/// <summary>The printable's entity.</summary>
	ReportEntity,

	/// <summary>The schema a table part lists (<see cref="PrintableTablePartRow.ObjectId"/>).</summary>
	TablePartObject
}

/// <summary>One segment of a <c>metaPath</c>.</summary>
/// <param name="ColumnUId">The column the segment names: the forward column, or the column of the reverse schema that
/// points back.</param>
internal abstract record MetaPathSegment(Guid ColumnUId);

/// <summary>A forward segment: a column of the current schema.</summary>
/// <param name="ColumnUId">The column UId.</param>
internal sealed record ColumnSegment(Guid ColumnUId) : MetaPathSegment(ColumnUId);

/// <summary>
/// A reverse segment <c>[schema:column(:leftColumn)]</c>: the rows of <paramref name="SchemaUId"/> whose
/// <paramref name="ColumnUId"/> points at the current schema, by its primary column or by
/// <paramref name="LeftColumnUId"/>, a column of the current (left) schema. The next segment resolves against
/// <paramref name="SchemaUId"/>.
/// </summary>
/// <param name="SchemaUId">The schema on the reverse side.</param>
/// <param name="ColumnUId">Its column that points at the current schema.</param>
/// <param name="LeftColumnUId">The column of the current schema it points at; <see langword="null"/> for the primary
/// column.</param>
internal sealed record ReverseSegment(Guid SchemaUId, Guid ColumnUId, Guid? LeftColumnUId)
	: MetaPathSegment(ColumnUId);

/// <summary>A schema a printable names by UId.</summary>
/// <param name="Owner">What names it, for messages.</param>
/// <param name="SchemaUId">The schema UId.</param>
internal sealed record PrintableSchemaReference(string Owner, Guid SchemaUId);

/// <summary>A column path a printable names by column UIds.</summary>
/// <param name="Owner">What names it, for messages.</param>
/// <param name="Base">The schema the path starts from.</param>
/// <param name="TablePartObjectUId">The table part's schema when <paramref name="Base"/> is
/// <see cref="PrintableReferenceBase.TablePartObject"/>.</param>
/// <param name="Segments">The path.</param>
internal sealed record PrintableColumnReference(
	string Owner,
	PrintableReferenceBase Base,
	Guid? TablePartObjectUId,
	IReadOnlyList<MetaPathSegment> Segments);

/// <summary>A filter condition a printable stores, with the lookup values it compares.</summary>
/// <param name="Owner">What stores it, for messages.</param>
/// <param name="Base">The schema the filter's root path starts from.</param>
/// <param name="TablePartObjectUId">The table part's schema when <paramref name="Base"/> is
/// <see cref="PrintableReferenceBase.TablePartObject"/>.</param>
/// <param name="RootPath">The column path from the base to the filter's root schema; empty when the root is the
/// base. A field's <c>subFilters</c> filter the rows of its last reverse segment.</param>
/// <param name="ColumnPath">The filtered column, as a dot-separated path of column names.</param>
/// <param name="ReferenceSchemaName">The lookup schema the filter names, when it names one.</param>
/// <param name="LookupValues">The GUID values the condition compares.</param>
internal sealed record PrintableFilterReference(
	string Owner,
	PrintableReferenceBase Base,
	Guid? TablePartObjectUId,
	IReadOnlyList<MetaPathSegment> RootPath,
	string ColumnPath,
	string? ReferenceSchemaName,
	IReadOnlyList<Guid> LookupValues);

/// <summary>Everything a printable and its table parts reference, and what could not be read.</summary>
/// <param name="Schemas">The schemas named by UId.</param>
/// <param name="Columns">The column paths.</param>
/// <param name="Filters">The filter conditions.</param>
/// <param name="Warnings">Entries that could not be read, each naming the entry.</param>
internal sealed record PrintableColumnReferenceSet(
	IReadOnlyList<PrintableSchemaReference> Schemas,
	IReadOnlyList<PrintableColumnReference> Columns,
	IReadOnlyList<PrintableFilterReference> Filters,
	IReadOnlyList<string> Warnings);

/// <summary>
/// Reads which schemas and columns an MS Word printable and its table parts reference: the field lists
/// (<c>MacrosSettings</c>, or <c>MacrosList</c> when it is empty) with their <c>subFilters</c>, and the table parts'
/// <c>ObjectId</c>, <c>ReferenceColumn</c>, <c>ObjectColumnPath</c> and <c>FilterSettings</c>.
/// </summary>
/// <remarks>
/// <para>A <c>metaPath</c> is a dot-separated list of column UIds. A prefix of one or two characters out of
/// <c>= &gt; &lt; *</c> is valid only on a single-segment path. A reverse segment <c>[schema:column(:leftColumn)]</c>
/// can appear only before the last segment.</para>
/// <para>Each field resolves against its own schema: the report's field list and a table part's
/// <c>ObjectColumnPath</c> against the report entity; a table part's <c>ReferenceColumn</c>, field list and filter
/// against its <c>ObjectId</c>.</para>
/// <para>The field lists are stored in the platform's lenient JSON (property names unquoted), which only a lenient
/// reader parses.</para>
/// </remarks>
internal interface IPrintableColumnReferenceReader {

	/// <summary>Reads the references of one printable and its table parts.</summary>
	/// <param name="printable">The printable.</param>
	/// <param name="tableParts">Its table parts.</param>
	/// <returns>The references and the warnings for entries that could not be read.</returns>
	PrintableColumnReferenceSet Read(PrintableRow printable, IReadOnlyList<PrintableTablePartRow> tableParts);
}

/// <inheritdoc />
internal sealed class PrintableColumnReferenceReader : IPrintableColumnReferenceReader {

	private const string PrefixCharacters = "=<>*";
	private const int MaxPrefixLength = 2;

	/// <inheritdoc />
	public PrintableColumnReferenceSet Read(PrintableRow printable, IReadOnlyList<PrintableTablePartRow> tableParts) {
		ArgumentNullException.ThrowIfNull(printable);
		ArgumentNullException.ThrowIfNull(tableParts);
		Collector collector = new();
		string printableOwner = $"printable '{printable.Caption}'";
		ReadFieldList(collector, printableOwner, PrintableReferenceBase.ReportEntity, null,
			printable.MacrosSettings, printable.MacrosList);
		foreach (PrintableTablePartRow tablePart in tableParts) {
			string owner = $"{printableOwner}, table part '{tablePart.Name}'";
			collector.Schemas.Add(new PrintableSchemaReference($"{owner} (ObjectId)", tablePart.ObjectId));
			ReadReferenceColumn(collector, owner, tablePart);
			if (!string.IsNullOrWhiteSpace(tablePart.ObjectColumnPath)) {
				AddPath(collector, $"{owner} (ObjectColumnPath)", PrintableReferenceBase.ReportEntity, null,
					tablePart.ObjectColumnPath);
			}
			ReadFieldList(collector, owner, PrintableReferenceBase.TablePartObject, tablePart.ObjectId,
				tablePart.MacrosSettings, tablePart.MacrosList);
			if (string.IsNullOrWhiteSpace(tablePart.FilterSettings)) {
				if (tablePart.HasFilter) {
					collector.Warnings.Add(
						$"{owner} has a filter only in the binary Filter column, which clio does not read (FilterSettings "
						+ "is empty), so its columns were not checked.");
				}
			} else {
				ReadFilter(collector, $"{owner} (FilterSettings)", PrintableReferenceBase.TablePartObject,
					tablePart.ObjectId, [], tablePart.FilterSettings);
			}
		}
		return new PrintableColumnReferenceSet(collector.Schemas, collector.Columns, collector.Filters,
			collector.Warnings);
	}

	private static void ReadReferenceColumn(Collector collector, string owner, PrintableTablePartRow tablePart) {
		if (string.IsNullOrWhiteSpace(tablePart.ReferenceColumn)) {
			return;
		}
		if (Guid.TryParse(tablePart.ReferenceColumn.Trim(), out Guid columnUId)) {
			collector.Columns.Add(new PrintableColumnReference($"{owner} (ReferenceColumn)",
				PrintableReferenceBase.TablePartObject, tablePart.ObjectId, [new ColumnSegment(columnUId)]));
			return;
		}
		collector.Warnings.Add(
			$"{owner} names its ReferenceColumn by caption ('{tablePart.ReferenceColumn}'), not by column UId, so it was "
			+ "not checked.");
	}

	private static void ReadFieldList(Collector collector, string owner, PrintableReferenceBase referenceBase,
		Guid? tablePartObjectUId, string? macrosSettings, string? macrosList) {
		string? text = string.IsNullOrWhiteSpace(macrosSettings) ? macrosList : macrosSettings;
		if (string.IsNullOrWhiteSpace(text)) {
			return;
		}
		string fieldListName = string.IsNullOrWhiteSpace(macrosSettings) ? "MacrosList" : "MacrosSettings";
		JToken? parsed = ParseLenient(text);
		if (parsed is not JArray fields) {
			collector.Warnings.Add($"The {fieldListName} of {owner} is not a field list, so its fields were not checked.");
			return;
		}
		foreach (JToken field in fields) {
			if (field is JObject fieldObject) {
				ReadField(collector, owner, referenceBase, tablePartObjectUId, fieldObject);
			} else {
				collector.Warnings.Add($"The {fieldListName} of {owner} holds an entry that is not a field; it was skipped.");
			}
		}
	}

	/// <summary>Records the <c>metaPath</c> of one field and the filters of its <c>subFilters</c>.</summary>
	private static void ReadField(Collector collector, string owner, PrintableReferenceBase referenceBase,
		Guid? tablePartObjectUId, JObject fieldObject) {
		string caption = fieldObject.Value<string>("caption") ?? fieldObject.Value<string>("metaPathCaption") ?? "?";
		string fieldOwner = $"{owner}, field '{caption}'";
		string? metaPath = fieldObject["metaPath"]?.Type == JTokenType.String ? fieldObject.Value<string>("metaPath") : null;
		if (string.IsNullOrWhiteSpace(metaPath)) {
			collector.Warnings.Add($"{fieldOwner} has no metaPath, so it was not checked.");
			return;
		}
		IReadOnlyList<MetaPathSegment>? segments = AddPath(collector, fieldOwner, referenceBase, tablePartObjectUId,
			metaPath);
		JToken? subFilters = fieldObject["subFilters"];
		if (segments is null || subFilters is null || subFilters.Type == JTokenType.Null) {
			return;
		}
		// A field's subFilters filter the rows of its last reverse segment; without one they filter the base.
		int lastReverse = segments.Select((segment, index) => segment is ReverseSegment ? index : -1).Max();
		IReadOnlyList<MetaPathSegment> rootPath = lastReverse < 0 ? [] : segments.Take(lastReverse + 1).ToList();
		string? subFiltersText = subFilters.Type == JTokenType.String
			? subFilters.Value<string>()
			: subFilters.ToString(Formatting.None);
		if (!string.IsNullOrWhiteSpace(subFiltersText)) {
			ReadFilter(collector, $"{fieldOwner} (subFilters)", referenceBase, tablePartObjectUId, rootPath,
				subFiltersText);
		}
	}

	/// <summary>Parses a <c>metaPath</c> and records it; returns the segments, or <see langword="null"/> when the path is
	/// malformed and was reported as a warning.</summary>
	private static IReadOnlyList<MetaPathSegment>? AddPath(Collector collector, string owner,
		PrintableReferenceBase referenceBase, Guid? tablePartObjectUId, string metaPath) {
		IReadOnlyList<MetaPathSegment>? segments = ParseMetaPath(metaPath, out string? error);
		if (segments is null) {
			collector.Warnings.Add($"{owner} has metaPath '{metaPath}', which {error}; it was not checked.");
			return null;
		}
		collector.Columns.Add(new PrintableColumnReference(owner, referenceBase, tablePartObjectUId, segments));
		return segments;
	}

	/// <summary>Parses a <c>metaPath</c> into segments.</summary>
	/// <param name="metaPath">The path.</param>
	/// <param name="error">Why the path is malformed; <see langword="null"/> when it parsed.</param>
	/// <returns>The segments, or <see langword="null"/> when the path is malformed.</returns>
	internal static IReadOnlyList<MetaPathSegment>? ParseMetaPath(string metaPath, out string? error) {
		error = null;
		string path = metaPath.Trim();
		int prefixLength = CountPrefix(path);
		path = path[prefixLength..];
		List<string> parts = SplitSegments(path);
		if (parts.Count == 0 || parts.Any(string.IsNullOrWhiteSpace)) {
			error = "has an empty segment";
			return null;
		}
		if (prefixLength > 0 && parts.Count > 1) {
			error = "has a prefix on a path of more than one segment";
			return null;
		}
		List<MetaPathSegment> segments = [];
		for (int index = 0; index < parts.Count; index++) {
			MetaPathSegment? segment = ParseSegment(parts[index].Trim(), index == parts.Count - 1, out error);
			if (segment is null) {
				return null;
			}
			segments.Add(segment);
		}
		return segments;
	}

	private static int CountPrefix(string path) {
		int prefixLength = 0;
		while (prefixLength < MaxPrefixLength && prefixLength < path.Length
			&& PrefixCharacters.Contains(path[prefixLength])) {
			prefixLength++;
		}
		return prefixLength;
	}

	/// <summary>Parses one segment of a <c>metaPath</c>; <see langword="null"/>, with <paramref name="error"/>, when it is
	/// malformed.</summary>
	private static MetaPathSegment? ParseSegment(string part, bool isLast, out string? error) {
		error = null;
		if (part.StartsWith('[')) {
			if (isLast) {
				error = "ends with a reverse segment";
				return null;
			}
			ReverseSegment? reverse = ParseReverse(part);
			if (reverse is null) {
				error = $"has a malformed reverse segment '{part}'";
			}
			return reverse;
		}
		if (!Guid.TryParse(part, out Guid columnUId)) {
			error = $"has a segment '{part}' that is not a column UId";
			return null;
		}
		return new ColumnSegment(columnUId);
	}

	private static List<string> SplitSegments(string path) {
		List<string> parts = [];
		int depth = 0;
		int start = 0;
		for (int index = 0; index < path.Length; index++) {
			char current = path[index];
			if (current == '[') {
				depth++;
			} else if (current == ']') {
				depth--;
			} else if (current == '.' && depth == 0) {
				parts.Add(path[start..index]);
				start = index + 1;
			}
		}
		parts.Add(path[start..]);
		return parts;
	}

	private static ReverseSegment? ParseReverse(string part) {
		if (!part.EndsWith(']')) {
			return null;
		}
		string[] uids = part[1..^1].Split(':');
		if (uids.Length is < 2 or > 3
			|| !Guid.TryParse(uids[0], out Guid schemaUId)
			|| !Guid.TryParse(uids[1], out Guid columnUId)) {
			return null;
		}
		Guid? leftColumnUId = null;
		if (uids.Length == 3) {
			if (!Guid.TryParse(uids[2], out Guid left)) {
				return null;
			}
			leftColumnUId = left;
		}
		return new ReverseSegment(schemaUId, columnUId, leftColumnUId);
	}

	private static void ReadFilter(Collector collector, string owner, PrintableReferenceBase referenceBase,
		Guid? tablePartObjectUId, IReadOnlyList<MetaPathSegment> rootPath, string text) {
		JToken? parsed = ParseLenient(text);
		if (parsed is not JObject filter) {
			collector.Warnings.Add($"The filter of {owner} is not a filter group, so its columns were not checked.");
			return;
		}
		CollectFilterConditions(collector, owner, referenceBase, tablePartObjectUId, rootPath, filter);
	}

	private static void CollectFilterConditions(Collector collector, string owner, PrintableReferenceBase referenceBase,
		Guid? tablePartObjectUId, IReadOnlyList<MetaPathSegment> rootPath, JObject filter) {
		string? columnPath = filter["leftExpression"]?["columnPath"]?.Type == JTokenType.String
			? filter["leftExpression"].Value<string>("columnPath")
			: null;
		if (!string.IsNullOrWhiteSpace(columnPath) && columnPath.Contains('[')) {
			// A reverse join filters another schema, and its nested conditions resolve against that schema.
			collector.Warnings.Add(
				$"The filter of {owner} joins '{columnPath}' in reverse, so that condition and its nested conditions were "
				+ "not checked.");
			return;
		}
		if (!string.IsNullOrWhiteSpace(columnPath)) {
			List<Guid> values = [];
			CollectGuidValue(filter["rightExpression"], values);
			if (filter["rightExpressions"] is JArray rightExpressions) {
				foreach (JToken expression in rightExpressions) {
					CollectGuidValue(expression, values);
				}
			}
			string? referenceSchemaName = filter["referenceSchemaName"]?.Type == JTokenType.String
				? filter.Value<string>("referenceSchemaName")
				: null;
			collector.Filters.Add(new PrintableFilterReference(owner, referenceBase, tablePartObjectUId, rootPath,
				columnPath, string.IsNullOrWhiteSpace(referenceSchemaName) ? null : referenceSchemaName,
				values.Distinct().ToList()));
		}
		foreach (JObject child in EnumerateChildFilters(filter["items"]).Concat(EnumerateChildFilters(filter["subFilters"]))) {
			CollectFilterConditions(collector, owner, referenceBase, tablePartObjectUId, rootPath, child);
		}
	}

	private static IEnumerable<JObject> EnumerateChildFilters(JToken? token) => token switch {
		JObject group when group["items"] is not null || group["leftExpression"] is not null => [group],
		JObject dictionary => dictionary.Properties().Select(property => property.Value).OfType<JObject>(),
		JArray array => array.OfType<JObject>(),
		_ => []
	};

	private static void CollectGuidValue(JToken? expression, List<Guid> values) {
		if (expression is not JObject expressionObject) {
			return;
		}
		JToken? value = expressionObject["parameterValue"]?["value"]
			?? expressionObject["parameter"]?["value"]
			?? expressionObject["parameterValue"];
		if (value is JValue { Type: JTokenType.String or JTokenType.Guid } scalar
			&& Guid.TryParse(scalar.ToString(), out Guid id) && id != Guid.Empty) {
			values.Add(id);
		}
	}

	/// <summary>Parses the platform's lenient JSON, where property names may be unquoted.</summary>
	/// <returns>The parsed token, or <see langword="null"/> when the text is not JSON.</returns>
	internal static JToken? ParseLenient(string text) {
		try {
			using JsonTextReader reader = new(new System.IO.StringReader(text)) {
				DateParseHandling = DateParseHandling.None
			};
			return JToken.ReadFrom(reader);
		} catch (JsonException) {
			return null;
		}
	}

	private sealed class Collector {
		public List<PrintableSchemaReference> Schemas { get; } = [];
		public List<PrintableColumnReference> Columns { get; } = [];
		public List<PrintableFilterReference> Filters { get; } = [];
		public List<string> Warnings { get; } = [];
	}
}
