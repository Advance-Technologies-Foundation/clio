using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Common;
using static Clio.Command.SubAgentDesigner.SubAgentSchemaRows;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// Reads Workflows Sub-agents through DataService only. The designer's <c>GetSchema</c> writes operation rights every
/// time it opens a product Sub-agent, so a read never calls the designer service.
/// </summary>
public interface ISubAgentReader {
	/// <summary>
	/// Reads one Sub-agent by code, with the values in effect (its prompt and parameters included), or, without a code,
	/// lists the Sub-agents that match the filters.
	/// </summary>
	/// <param name="args">The code, or the list filters.</param>
	/// <returns>The Sub-agent, the list, or why nothing was read.</returns>
	SubAgentReadResult Get(GetSubAgentArgs args);
}

/// <inheritdoc cref="ISubAgentReader"/>
public sealed class SubAgentReader(IDataServiceRowReader reader, IPackageEditabilityCheck editability)
	: ISubAgentReader {

	private static readonly string[] IntentColumns = ["Id", "Code", "Name", "Description", "Status", "Mode", "Type"];

	private static readonly string[] ParameterColumns =
		["Code", "Name", "Description", "DataValueTypeUId", "SourceCollection"];

	/// <inheritdoc />
	public SubAgentReadResult Get(GetSubAgentArgs args) {
		string code = NullIfBlank(args.Code);
		string search = NullIfBlank(args.Search);
		string package = NullIfBlank(args.PackageName);
		string status = NullIfBlank(args.Status);
		if (code is null) {
			return List(search, package, status);
		}
		if (search is not null || package is not null || status is not null) {
			return Refused("search, package-name and status filter the list; leave them out when code is given.");
		}
		// The code is checked before it reaches a LIKE filter: the platform does not escape '%' or '_'.
		var errors = new List<string>();
		CheckCode(code, errors);
		return errors.Count > 0 ? Refused(string.Join("; ", errors) + ".") : Read(code);
	}

	private SubAgentReadResult Read(string code) {
		IReadOnlyList<SchemaRow> rows = FindSchemasNamed(reader, code);
		SchemaRow root = rows.FirstOrDefault(row => IsIntent(row) && !row.ExtendParent);
		if (root is null) {
			SchemaRow other = rows.FirstOrDefault(row => !IsIntent(row));
			List<string> orphans = rows.Where(row => IsIntent(row) && row.ExtendParent)
				.Select(row => row.PackageName).ToList();
			return Refused(other is not null
				? $"'{code}' is {Describe(other)}, not a Sub-agent."
				: orphans.Count > 0
					? $"'{code}' has replacements in {string.Join(", ", orphans.Select(name => $"'{name}'"))} but no "
						+ "Sub-agent they replace; it cannot be read."
					: $"No Sub-agent has the code '{code}'. Call get-sub-agent without code, or with search, to find it.");
		}
		// The row is matched by Id as well: this virtual entity drops a filter it does not implement and returns every row.
		JsonObject intent = reader.Select("CopilotIntent", [.. IntentColumns, "Prompt"],
				new Dictionary<string, string> { ["Id"] = root.UId.ToString() })
			.FirstOrDefault(row => DataServiceRow.Id(row, "Id") == root.UId);
		if (intent is null) {
			return Refused($"The Sub-agent '{root.Name}' could not be read.");
		}
		if (!IsWorkflows(intent)) {
			return Refused($"'{root.Name}' is a Prompt agents (chat) Sub-agent or not a Sub-agent at all; "
				+ "get-sub-agent reads Workflows Sub-agents only.");
		}
		// The virtual entity returns no parameter rows unless the read filters by the Sub-agent.
		List<JsonObject> parameters = reader.Select("CopilotIntentParameter", ParameterColumns,
			new Dictionary<string, string> { ["[CopilotIntent:Id:Intent].Id"] = root.UId.ToString() }).ToList();
		bool writable = IsWritable(root, editability.ReadSystemMaintainer());
		List<SubAgentPackageRef> replacements = rows
			.Where(row => IsIntent(row) && row.ExtendParent)
			.Select(row => new SubAgentPackageRef(row.UId.ToString(), row.PackageName))
			.ToList();
		var notices = new List<string>();
		if (!writable) {
			notices.Add($"'{root.Name}' is in the Creatio-maintained package '{root.PackageName}': modify-sub-agent "
				+ "changes it through a replacement in a writable package-name.");
		}
		if (replacements.Count > 0) {
			notices.Add("The values shown are those in effect, with the replacement in "
				+ string.Join(", ", replacements.Select(item => $"'{item.Package}'")) + " applied.");
		}
		return new SubAgentReadResult(true, SubAgent: new SubAgentDetails(DataServiceRow.Text(intent, "Code") ?? root.Name,
			root.UId.ToString(), root.PackageName, writable, DataServiceRow.Text(intent, "Name"),
			StatusName(intent), "Workflows", DataServiceRow.Text(intent, "Description"),
			DataServiceRow.Text(intent, "Prompt"), ParameterViews(parameters, isInput: true),
			ParameterViews(parameters, isInput: false), replacements.Count > 0 ? replacements : null),
			Notices: notices.Count > 0 ? notices : null);
	}

	private SubAgentReadResult List(string search, string package, string statusText) {
		SubAgentStatus status = null;
		if (statusText is not null) {
			status = SubAgentStatus.Parse(statusText);
			if (status is null) {
				return Refused($"status '{statusText}' is not one of {SubAgentStatus.Names}.");
			}
		}
		List<SchemaRow> schemas = reader.Select("SysSchema", SchemaColumns,
				new Dictionary<string, string> { ["ManagerName"] = IntentManagerName })
			.Select(SchemaRow.From)
			.ToList();
		Dictionary<string, SchemaRow> roots = schemas.Where(row => !row.ExtendParent)
			.GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
		ILookup<string, string> replacedIn = schemas.Where(row => row.ExtendParent)
			.ToLookup(row => row.Name, row => row.PackageName, StringComparer.OrdinalIgnoreCase);
		Dictionary<string, Dictionary<string, List<string>>> captions =
			search is null ? null : ReadCaptions(reader);
		string systemMaintainer = editability.ReadSystemMaintainer();
		var found = new List<SubAgentSummary>();
		foreach (JsonObject intent in reader.Select("CopilotIntent", IntentColumns, null).Where(IsWorkflows)) {
			string code = DataServiceRow.Text(intent, "Code");
			if (string.IsNullOrEmpty(code)
				|| (status is not null && DataServiceRow.Id(intent, "Status") != status.LookupId)) {
				continue;
			}
			roots.TryGetValue(code, out SchemaRow root);
			List<string> replaced = replacedIn[code].Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			string caption = DataServiceRow.Text(intent, "Name");
			if ((package is not null && !string.Equals(root?.PackageName, package, StringComparison.OrdinalIgnoreCase)
					&& !replaced.Contains(package, StringComparer.OrdinalIgnoreCase))
				|| (search is not null && !Matches(search, code, caption, captions))) {
				continue;
			}
			found.Add(new SubAgentSummary(code, caption, StatusName(intent), root?.PackageName,
				root is not null && IsWritable(root, systemMaintainer), DataServiceRow.Text(intent, "Description"),
				replaced.Count > 0 ? replaced : null));
		}
		return new SubAgentReadResult(true,
			SubAgents: found.OrderBy(item => item.Code, StringComparer.OrdinalIgnoreCase).ToList());
	}

	private static bool Matches(string search, string code, string caption,
		IReadOnlyDictionary<string, Dictionary<string, List<string>>> captions) {
		IEnumerable<string> texts = [code, caption];
		if (captions.TryGetValue(code, out Dictionary<string, List<string>> byCulture)) {
			texts = texts.Concat(byCulture.Values.SelectMany(values => values));
		}
		return texts.Any(text => text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
	}

	private bool IsWritable(SchemaRow row, string systemMaintainer) =>
		editability.Evaluate(row.PackageName, row.PackageMaintainer,
			row.PackageInstallType ?? PackageEditabilityCheck.UnknownInstallType, systemMaintainer).IsEditable;

	private static string StatusName(JsonObject intent) =>
		SubAgentStatus.ById(DataServiceRow.Id(intent, "Status"))?.Name ?? DataServiceRow.Text(intent, "Status");

	private static List<SubAgentParameterView> ParameterViews(IEnumerable<JsonObject> parameters, bool isInput) =>
		parameters
			.Where(row => string.Equals(DataServiceRow.Text(row, "SourceCollection"), "InputParameters",
				StringComparison.OrdinalIgnoreCase) == isInput)
			.Select(row => new SubAgentParameterView(DataServiceRow.Text(row, "Code"),
				SubAgentDataTypes.NameOf(DataServiceRow.Id(row, "DataValueTypeUId").ToString()),
				DataServiceRow.Text(row, "Name"),
				NullIfBlank(DataServiceRow.Text(row, "Description"))))
			.ToList();

	private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	private static SubAgentReadResult Refused(string error) => new(false, Error: error);
}
