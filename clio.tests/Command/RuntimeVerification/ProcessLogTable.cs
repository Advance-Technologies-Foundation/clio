using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Clio.Tests.Command.RuntimeVerification;

/// <summary>
/// Answers a SelectQuery on <c>SysProcessLog</c> and <c>SysProcessElementData</c> the way DataService does, measured on
/// a 10.3.1314 stand (APD-21431): a selected column whose path the schema does not have is left out of the rows and
/// listed in <c>notFoundColumns</c> while the answer stays <c>success: true</c>, a filter by such a path fails the whole
/// select, and a lookup column comes back as an object with <c>value</c> and <c>displayValue</c>.
/// </summary>
internal sealed class ProcessLogTable(params ProcessLogTable.Run[] runs) {

	/// <summary>A run's default start, as the server writes it: session time zone, no offset.</summary>
	internal const string DefaultStart = "2026-12-29T10:00:01.250";

	/// <summary>One run; <paramref name="RootId"/> is the run itself for a run nothing called.</summary>
	internal sealed record Run(string Id, string RootId, string Caption = "", string Code = "", string FamilyCode = "",
		int Status = 2, string Error = "", string Started = DefaultStart);

	/// <summary>True for a platform older than the <c>Root</c> lookups (both are there since 8.0.5).</summary>
	internal bool WithoutRoot { get; init; }

	/// <summary>The live elements: element data id and the id of the run it belongs to.</summary>
	internal IReadOnlyDictionary<string, string> Elements { get; init; } = new Dictionary<string, string>();

	/// <summary>The response body for <paramref name="query"/>.</summary>
	internal string Answer(JObject query) {
		List<Dictionary<string, JToken>> table = query.Value<string>("rootSchemaName") == "SysProcessElementData"
			? Elements.Select(ElementRow).ToList()
			: runs.Select(LogRow).ToList();
		HashSet<string> known = [.. LogRow(new Run("", "")).Keys, .. ElementRow(new KeyValuePair<string, string>("", "")).Keys];
		List<(string Path, HashSet<string> Values)> filters = ((JObject)query["filters"]["items"]).Properties()
			.Select(property => ReadFilter((JObject)property.Value))
			.ToList();
		List<(string Alias, string Path)> selected = ((JObject)query["columns"]["items"]).Properties()
			.Select(property => (property.Name, property.Value["expression"].Value<string>("columnPath")))
			.ToList();
		string unmodelled = filters.Select(filter => filter.Path).Concat(selected.Select(column => column.Path))
			.FirstOrDefault(path => !IsMissing(path) && !known.Contains(path));
		if (unmodelled is not null) {
			throw new NotSupportedException($"The stub does not know what the server answers for the path '{unmodelled}'.");
		}
		string missing = filters.Select(filter => filter.Path).FirstOrDefault(IsMissing);
		if (missing is not null) {
			return new JObject {
				["responseStatus"] = new JObject {
					["ErrorCode"] = "ItemNotFoundException",
					["Message"] = $"Column by path {missing} not found in schema {query.Value<string>("rootSchemaName")}."
				},
				["success"] = false
			}.ToString(Formatting.None);
		}
		ILookup<bool, (string Alias, string Path)> columns = selected.ToLookup(column => IsMissing(column.Path));
		IEnumerable<JObject> rows = table
			.Where(row => filters.All(filter => filter.Values.Contains(Text(row[filter.Path]))))
			.Take(query.Value<int>("rowCount"))
			.Select(row => new JObject(columns[false].Select(column => new JProperty(column.Alias, row[column.Path]))));
		return new JObject {
			["rows"] = new JArray(rows),
			["notFoundColumns"] = new JArray(columns[true].Select(column => column.Alias)),
			["success"] = true
		}.ToString(Formatting.None);
	}

	// The first three are database columns of the lookups, which are not schema columns.
	private bool IsMissing(string path) => path is "RootId" or "SysProcessId" or "SysProcess.RootId"
		|| (WithoutRoot && path is ("Root" or "SysProcess.Root"));

	private Dictionary<string, JToken> LogRow(Run run) => new() {
		["Id"] = run.Id,
		["Root"] = Lookup(run.RootId, runs.FirstOrDefault(root => root.Id == run.RootId)?.Caption),
		["ErrorDescription"] = run.Error,
		["StartDate"] = run.Started,
		["Status.Value"] = run.Status,
		["SysSchema.Name"] = run.Code,
		["SysSchema.Parent.Name"] = run.FamilyCode
	};

	private Dictionary<string, JToken> ElementRow(KeyValuePair<string, string> element) => new() {
		["Id"] = element.Key,
		["SysProcess"] = Lookup(element.Value, null),
		["SysProcess.Root"] = Lookup(runs.FirstOrDefault(run => run.Id == element.Value)?.RootId ?? element.Value, null)
	};

	private static JObject Lookup(string id, string caption) => new() {
		["value"] = id, ["displayValue"] = caption ?? string.Empty
	};

	private static (string Path, HashSet<string> Values) ReadFilter(JObject filter) {
		IEnumerable<JToken> expressions = filter["rightExpressions"] ?? new JArray(filter["rightExpression"]);
		return (filter["leftExpression"].Value<string>("columnPath"),
			expressions.Select(expression => expression["parameter"]["value"].ToString())
				.ToHashSet(StringComparer.OrdinalIgnoreCase));
	}

	private static string Text(JToken cell) => cell is JObject lookup ? lookup.Value<string>("value") : cell.ToString();
}
