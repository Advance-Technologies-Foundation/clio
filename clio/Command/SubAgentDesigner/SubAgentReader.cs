using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Clio.Common;
using static Clio.Command.SubAgentDesigner.SubAgentSchemaRows;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// Reads Workflows Sub-agents through DataService only. The designer's <c>GetSchema</c> writes operation rights every
/// time it opens a product Sub-agent, so a read never calls the designer service.
/// </summary>
public interface ISubAgentReader {
	/// <summary>
	/// Reads one Sub-agent by code, with the values in effect (its prompt and parameters included) and the process
	/// versions that call it, or, without a code, lists the Sub-agents that match the filters.
	/// </summary>
	/// <param name="args">The code, or the list filters.</param>
	/// <param name="callerScanBudget">
	/// How long a read by code waits for the callers scan; past it the callers are unknown, with a notice, and the scan
	/// goes on in this process. <see langword="null"/> waits for the scan to finish, as the CLI does: its process ends with
	/// the answer, so an abandoned scan would never fill the cache.
	/// </param>
	/// <returns>The Sub-agent, the list, or why nothing was read.</returns>
	SubAgentReadResult Get(GetSubAgentArgs args, TimeSpan? callerScanBudget = null);
}

/// <inheritdoc cref="ISubAgentReader"/>
public sealed class SubAgentReader(
	IDataServiceRowReader reader,
	IPackageEditabilityCheck editability,
	ISubAgentCallerFinder callerFinder) : ISubAgentReader {

	private static readonly string[] IntentColumns =
		["Id", "Code", "Name", DescriptionColumn, StatusColumn, "Mode", "Type"];

	/// <summary>How many listed Sub-agents get their inputs and outputs: each costs one read.</summary>
	internal const int ParameterListLimit = 50;

	private static readonly string[] ParameterColumns =
		["Code", "Name", DescriptionColumn, "DataValueTypeUId", "SourceCollection"];

	/// <inheritdoc />
	public SubAgentReadResult Get(GetSubAgentArgs args, TimeSpan? callerScanBudget = null) {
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
		return errors.Count > 0 ? Refused(string.Join("; ", errors) + ".") : Read(code, callerScanBudget);
	}

	private SubAgentReadResult Read(string code, TimeSpan? callerScanBudget) {
		IReadOnlyList<SchemaRow> rows = FindSchemasNamed(reader, code);
		SchemaRow root = rows.FirstOrDefault(row => IsIntent(row) && !row.ExtendParent);
		if (root is null) {
			return Refused(NotFound(code, rows));
		}
		// The row is matched by Id as well: this virtual entity drops a filter it does not implement and returns every row.
		JsonObject intent = SelectIntentRows(reader, "CopilotIntent", [.. IntentColumns, "Prompt"],
				new Dictionary<string, string> { ["Id"] = root.UId.ToString() })
			.FirstOrDefault(row => DataServiceRow.Id(row, "Id") == root.UId);
		if (intent is null) {
			return Refused(NotListedAsSubAgent(reader, root, "get-sub-agent reads"));
		}
		if (!IsWorkflows(intent)) {
			return Refused($"'{root.Name}' is a Prompt agents (chat) Sub-agent or not a Sub-agent at all; "
				+ "get-sub-agent reads Workflows Sub-agents only.");
		}
		// The virtual entity returns no parameter rows unless the read filters by the Sub-agent.
		List<JsonObject> parameters = SelectIntentRows(reader, "CopilotIntentParameter", ParameterColumns,
			new Dictionary<string, string> { ["[CopilotIntent:Id:Intent].Id"] = root.UId.ToString() }).ToList();
		(string systemMaintainer, string maintainerFailure) = editability.TryReadSystemMaintainer();
		bool writable = maintainerFailure is null && IsWritable(root, systemMaintainer);
		List<SubAgentPackageRef> replacements = rows
			.Where(row => IsIntent(row) && row.ExtendParent)
			.Select(row => new SubAgentPackageRef(row.UId.ToString(), row.PackageName))
			.ToList();
		var notices = new List<string>();
		if (maintainerFailure is not null) {
			notices.Add(WritableUnknown(maintainerFailure));
		} else if (!writable) {
			notices.Add($"'{root.Name}' is in {SubAgentPackages.ReadOnlyPackage(root.PackageName, root.PackageMaintainer)}: "
				+ "modify-sub-agent changes it through a replacement in a writable package-name.");
		}
		if (replacements.Count > 0) {
			notices.Add($"'{root.Name}' is replaced in "
				+ string.Join(", ", replacements.Select(item => $"'{item.Package}'"))
				+ ": the caption, status, description, prompt, inputs and outputs shown are those in effect, the "
				+ "replacement's, not the original's; uid and package are the original Sub-agent's. Every process "
				+ "that calls it runs the replacement.");
		}
		ListCallers(root, replacements, callerScanBudget, notices, out IReadOnlyList<SubAgentCaller> callers);
		return new SubAgentReadResult(true, SubAgent: new SubAgentDetails(DataServiceRow.Text(intent, "Code") ?? root.Name,
			root.UId.ToString(), root.PackageName, writable, DataServiceRow.Text(intent, "Name"),
			StatusName(intent), "Workflows", DataServiceRow.Text(intent, DescriptionColumn),
			DataServiceRow.Text(intent, "Prompt"), ParameterViews(parameters, isInput: true),
			ParameterViews(parameters, isInput: false), replacements.Count > 0 ? replacements : null),
			Notices: notices.Count > 0 ? notices : null, Callers: callers);
	}

	/// <summary>
	/// The process versions that call the Sub-agent or one of its replacements, so a change can be weighed before it is
	/// saved; <paramref name="callers"/> is <see langword="null"/>, unknown rather than none, when they cannot be listed,
	/// and a notice says so.
	/// </summary>
	private void ListCallers(SchemaRow root, IEnumerable<SubAgentPackageRef> replacements, TimeSpan? budget,
		List<string> notices, out IReadOnlyList<SubAgentCaller> callers) {
		callers = null;
		var uIds = new HashSet<Guid> { root.UId };
		uIds.UnionWith(replacements.Select(item => Guid.Parse(item.UId)));
		try {
			IReadOnlyList<SubAgentCaller> found;
			if (budget is { } wait) {
				// The MCP tool answers under its read deadline, and the first scan on an environment reads every process:
				// past the budget the callers are reported as unknown, and the scan, left running in the MCP server
				// process, still fills the cache for the next read.
				Task<IReadOnlyList<SubAgentCaller>> scan = Task.Run(() => callerFinder.FindCallers(uIds));
				if (!scan.Wait(wait)) {
					notices.Add($"The processes that call this Sub-agent were not listed within {wait.TotalSeconds:0} "
						+ "seconds (the first scan on an environment reads every process): they are unknown, not none. "
						+ "Read it again later, or see the callers modify-sub-agent lists after a change.");
					return;
				}
				found = scan.Result;
			} else {
				found = callerFinder.FindCallers(uIds);
			}
			notices.Add(found.Count == 0
				? SubAgentCallerFinder.NoneFound
				: $"{found.Count} process version(s), in all packages, call this Sub-agent and are listed in callers: "
					+ $"a change of its inputs, outputs or status, or a replacement, affects them. {SubAgentCallerFinder.NotScanned}");
			callers = found;
		} catch (Exception exception) {
			// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
			exception = exception is AggregateException { InnerException: { } inner } ? inner : exception;
			notices.Add($"The processes that call this Sub-agent could not be listed ({SubAgentDesignSchema.Message(exception)}): "
				+ "they are unknown, not none.");
		}
	}

	/// <summary>Why no Sub-agent has the code: another kind of schema has it, only replacements have it, or nothing does.</summary>
	private static string NotFound(string code, IReadOnlyList<SchemaRow> rows) {
		SchemaRow other = rows.FirstOrDefault(row => !IsIntent(row));
		if (other is not null) {
			return $"'{code}' is {Describe(other)}, not a Sub-agent.";
		}
		List<string> orphans = rows.Where(row => IsIntent(row) && row.ExtendParent)
			.Select(row => row.PackageName).ToList();
		if (orphans.Count > 0) {
			return $"'{code}' has replacements in {string.Join(", ", orphans.Select(name => $"'{name}'"))} but no "
				+ "Sub-agent they replace; it cannot be read.";
		}
		return $"No Sub-agent has the code '{code}'. Call get-sub-agent without code, or with search, to find it.";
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
		(string systemMaintainer, string maintainerFailure) = editability.TryReadSystemMaintainer();
		var found = new List<(JsonObject Intent, SubAgentSummary Summary)>();
		foreach (JsonObject intent in SelectIntentRows(reader, "CopilotIntent", IntentColumns, null).Where(IsWorkflows)) {
			string code = DataServiceRow.Text(intent, "Code");
			if (string.IsNullOrEmpty(code) || !HasStatus(intent, status)) {
				continue;
			}
			roots.TryGetValue(code, out SchemaRow root);
			List<string> replaced = replacedIn[code].Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			string caption = DataServiceRow.Text(intent, "Name");
			if (InPackage(package, root, replaced) && MatchesSearch(search, code, caption, captions)) {
				found.Add((intent, Summarize(intent, code, caption, root, replaced, systemMaintainer,
					maintainerFailure is null)));
			}
		}
		var notices = new List<string>();
		if (maintainerFailure is not null && found.Count > 0) {
			notices.Add(WritableUnknown(maintainerFailure));
		}
		List<SubAgentSummary> listed = WithParameters(
			[.. found.OrderBy(item => item.Summary.Code, StringComparer.OrdinalIgnoreCase)], notices);
		return new SubAgentReadResult(true, SubAgents: listed, Notices: notices.Count > 0 ? notices : null);
	}

	/// <summary>
	/// Adds the inputs and outputs, name and type only, to the first <see cref="ParameterListLimit"/> Sub-agents. The
	/// virtual entity serves the parameters of one Sub-agent per read: an IN or OR filter returns those of the first
	/// Sub-agent only, and no filter returns none. So each one costs a read, and a read that fails leaves that Sub-agent
	/// without parameters rather than failing the list.
	/// </summary>
	private List<SubAgentSummary> WithParameters(List<(JsonObject Intent, SubAgentSummary Summary)> found,
		List<string> notices) {
		var unread = new List<string>();
		var listed = new List<SubAgentSummary>(found.Count);
		foreach ((JsonObject intent, SubAgentSummary summary) in found) {
			if (listed.Count >= ParameterListLimit) {
				listed.Add(summary);
				continue;
			}
			try {
				List<JsonObject> parameters = [.. reader.Select("CopilotIntentParameter", ParameterColumns,
					new Dictionary<string, string> {
						["[CopilotIntent:Id:Intent].Id"] = DataServiceRow.Id(intent, "Id").ToString()
					})];
				listed.Add(summary with {
					Inputs = Signature(parameters, isInput: true), Outputs = Signature(parameters, isInput: false)
				});
			} catch (Exception) {
				unread.Add(summary.Code);
				listed.Add(summary);
			}
		}
		if (found.Count > ParameterListLimit) {
			notices.Add($"Inputs and outputs are shown for the first {ParameterListLimit} of {found.Count} Sub-agents "
				+ "only: each costs one read. Narrow the list with search, package-name or status, or read one by code.");
		}
		if (unread.Count > 0) {
			notices.Add($"The inputs and outputs of {string.Join(", ", unread.Select(code => $"'{code}'"))} could not be "
				+ "read: read each by code.");
		}
		return listed;
	}

	private SubAgentSummary Summarize(JsonObject intent, string code, string caption, SchemaRow root,
		List<string> replaced, string systemMaintainer, bool maintainerKnown) {
		bool writable = maintainerKnown && root is not null && IsWritable(root, systemMaintainer);
		return new SubAgentSummary(code, caption, StatusName(intent), root?.PackageName, writable,
			DataServiceRow.Text(intent, DescriptionColumn), replaced.Count > 0 ? replaced : null);
	}

	private static List<SubAgentParameterView> Signature(IEnumerable<JsonObject> parameters, bool isInput) =>
		[.. ParameterViews(parameters, isInput).Select(view => new SubAgentParameterView(view.Name, view.Type))];

	private static bool HasStatus(JsonObject intent, SubAgentStatus status) =>
		status is null || DataServiceRow.Id(intent, StatusColumn) == status.LookupId;

	/// <summary>Whether the Sub-agent is in the package, or replaced in it; true without a package filter.</summary>
	private static bool InPackage(string package, SchemaRow root, List<string> replaced) =>
		package is null || string.Equals(root?.PackageName, package, StringComparison.OrdinalIgnoreCase)
		|| replaced.Contains(package, StringComparer.OrdinalIgnoreCase);

	private static bool MatchesSearch(string search, string code, string caption,
		IReadOnlyDictionary<string, Dictionary<string, List<string>>> captions) {
		if (search is null) {
			return true;
		}
		IEnumerable<string> texts = [code, caption];
		if (captions.TryGetValue(code, out Dictionary<string, List<string>> byCulture)) {
			texts = texts.Concat(byCulture.Values.SelectMany(values => values));
		}
		return texts.Any(text => text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
	}

	/// <summary>
	/// Why writable reads false for every Sub-agent shown: the package check could not run, which a user who may read
	/// Sub-agents but not the Maintainer setting meets.
	/// </summary>
	private static string WritableUnknown(string failure) =>
		$"Whether a Sub-agent can be changed in place could not be checked, so writable reads false for the Sub-agents "
		+ $"and their callers: {failure}. {SubAgentPackages.UncheckedAdvice}.";

	private bool IsWritable(SchemaRow row, string systemMaintainer) =>
		editability.Evaluate(row.PackageName, row.PackageMaintainer,
			row.PackageInstallType ?? PackageEditabilityCheck.UnknownInstallType, systemMaintainer).IsEditable;

	private static string StatusName(JsonObject intent) =>
		SubAgentStatus.ById(DataServiceRow.Id(intent, StatusColumn))?.Name ?? DataServiceRow.Text(intent, StatusColumn);

	private static List<SubAgentParameterView> ParameterViews(IEnumerable<JsonObject> parameters, bool isInput) =>
		parameters
			.Where(row => string.Equals(DataServiceRow.Text(row, "SourceCollection"), "InputParameters",
				StringComparison.OrdinalIgnoreCase) == isInput)
			.Select(row => new SubAgentParameterView(DataServiceRow.Text(row, "Code"),
				SubAgentDataTypes.NameOf(DataServiceRow.Id(row, "DataValueTypeUId").ToString()),
				DataServiceRow.Text(row, "Name"),
				NullIfBlank(DataServiceRow.Text(row, DescriptionColumn))))
			.ToList();

	private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	private static SubAgentReadResult Refused(string error) => new(false, Error: error);
}
