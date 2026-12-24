using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Clio.Common;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// The DataService reads and checks that <see cref="SubAgentDesigner"/> and <see cref="SubAgentReader"/> share: the
/// <c>SysSchema</c> rows of a code, the stored captions, the code rule and what a Workflows Sub-agent is. None of them
/// calls the designer service.
/// </summary>
internal static class SubAgentSchemaRows {

	internal const string IntentManagerName = "CopilotIntentSchemaManager";
	internal const int MaxCodeLength = 41;

	/// <summary>The length of <c>SysSchema.Caption</c>; the platform fails a longer Sub-agent caption with a database error.</summary>
	internal const int MaxCaptionLength = 250;

	// Columns of the CopilotIntent and CopilotIntentParameter virtual entities.
	internal const string StatusColumn = "Status";
	internal const string DescriptionColumn = "Description";

	// Lookup values of the CopilotIntent virtual entity.
	internal static readonly Guid SkillTypeId = Guid.Parse("6d940b75-21c8-4a90-89ab-9867e6e4a045");
	internal static readonly Guid WorkflowsModeId = Guid.Parse("5f2dc095-4543-4972-b6bc-6599bf6bc3fd");

	/// <summary>
	/// A Sub-agent code or a parameter name: a letter, then letters, digits or _. The match timeout bounds a check of
	/// input the caller sent.
	/// </summary>
	internal static readonly Regex NamePattern = new("^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant,
		TimeSpan.FromSeconds(1));

	/// <summary>
	/// The parameters the Call Creatio.ai user task declares (CrtCopilot); a Sub-agent parameter of one of these names,
	/// ignoring case, makes the process tools refuse to call the Sub-agent. Keep in step with
	/// <c>ProcessDesignConstants.CreatioAi.FixedParameterNames</c> in CrtProcessBuilder, the list those tools check.
	/// </summary>
	internal static readonly string[] ElementParameterNames = [
		"ExecutionStatus", "ExecutionStatusId", "ErrorMessage", "WarningMessage", "ResponseText", "IntentSchemaUId",
		"CopilotSessionId", "CopilotRootSessionId"
	];

	/// <summary>The element's files slots, <c>Files1</c>, <c>Files2</c>, ..., recognized ignoring case.</summary>
	internal static readonly Regex FilesSlotPattern = new(@"^Files\d+$",
		RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

	internal static readonly string[] SchemaColumns = [
		"UId", "Name", "ManagerName", "ExtendParent", "SysPackage.Name", "SysPackage.UId", "SysPackage.Maintainer",
		"SysPackage.InstallType"
	];

	/// <summary>
	/// Reads a <c>CopilotIntent</c> or <c>CopilotIntentParameter</c> virtual entity. They are served from the Sub-agent
	/// schemas, and a read can be refused while another Sub-agent is being saved, so a refusal says to repeat the call.
	/// </summary>
	/// <exception cref="InvalidOperationException">The platform refused the read; the message says to repeat it.</exception>
	internal static IReadOnlyList<JsonObject> SelectIntentRows(IDataServiceRowReader reader, string entity,
		string[] columns, Dictionary<string, string> filters) {
		try {
			return reader.Select(entity, columns, filters);
		} catch (InvalidOperationException exception) {
			throw new InvalidOperationException($"{exception.Message.TrimEnd('.')}. Nothing was changed. The Sub-agent "
				+ "tables are read from the Sub-agent schemas, and such a read can fail while another Sub-agent is being "
				+ "saved: repeat the call once, a few seconds later; a failure that repeats has another cause.", exception);
		}
	}

	/// <summary>
	/// Why a schema of the Sub-agent manager has no <c>CopilotIntent</c> row: that entity lists Skills only, so an Agent
	/// (served by <c>CopilotAgent</c>) or a system skill or tool is not among its rows.
	/// </summary>
	/// <param name="reader">The DataService reader.</param>
	/// <param name="root">The schema the code names.</param>
	/// <param name="scope">What the tool does, for the refusal, e.g. "modify-sub-agent changes".</param>
	internal static string NotListedAsSubAgent(IDataServiceRowReader reader, SchemaRow root, string scope) {
		// The row is matched by Id as well: a virtual entity can drop a filter it does not implement.
		bool agent;
		try {
			agent = reader.Select("CopilotAgent", ["Id"], new Dictionary<string, string> { ["Id"] = root.UId.ToString() })
				.Any(row => DataServiceRow.Id(row, "Id") == root.UId);
		} catch (Exception) {
			// The read only words the refusal: without it the code is refused all the same, by the generic reason.
			agent = false;
		}
		return agent
			? $"'{root.Name}' is a Creatio.ai Agent, not a Sub-agent; {scope} Workflows Sub-agents only."
			: $"Creatio.ai does not list '{root.Name}' as a Sub-agent: it is a system Creatio.ai skill or tool, or its "
				+ $"record could not be read; {scope} Workflows Sub-agents only.";
	}

	/// <summary>Adds why <paramref name="code"/> cannot be a Sub-agent code, if it cannot.</summary>
	internal static void CheckCode(string code, List<string> errors) {
		if (string.IsNullOrEmpty(code)) {
			errors.Add("code is required");
			return;
		}
		if (!NamePattern.IsMatch(code)) {
			errors.Add($"code '{code}' must start with a letter and hold only letters, digits and _");
		}
		if (code.Length > MaxCodeLength) {
			errors.Add($"code '{code}' is longer than {MaxCodeLength} characters");
		}
	}

	/// <summary>
	/// Every schema whose name equals <paramref name="code"/> ignoring case, under any manager and in any package. The
	/// read filters with "contains", which matches a superset on any collation; the ignore-case match keeps the exact
	/// names. The code must have passed <see cref="CheckCode"/>: the platform does not escape LIKE wildcards.
	/// </summary>
	internal static IReadOnlyList<SchemaRow> FindSchemasNamed(IDataServiceRowReader reader, string code) =>
		reader.Select("SysSchema", SchemaColumns, new Dictionary<string, string> { ["Name"] = code },
				options: new RowReadOptions(RowFilterComparison.Contains))
			.Select(SchemaRow.From)
			.Where(row => string.Equals(row.Name, code, StringComparison.OrdinalIgnoreCase))
			.ToList();

	/// <summary>Every Sub-agent's stored captions, by code and culture (active or not), in one read.</summary>
	internal static Dictionary<string, Dictionary<string, List<string>>> ReadCaptions(IDataServiceRowReader reader) {
		var captions = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
		foreach (JsonObject row in reader.Select("SysLocalizableValue", ["SysSchema.Name", "SysCulture.Name", "Value"],
			new Dictionary<string, string> { ["Key"] = "Caption", ["SysSchema.ManagerName"] = IntentManagerName })) {
			string code = DataServiceRow.Text(row, "SysSchema.Name");
			string culture = DataServiceRow.Text(row, "SysCulture.Name");
			if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(culture)) {
				continue;
			}
			if (!captions.TryGetValue(code, out Dictionary<string, List<string>> byCulture)) {
				captions[code] = byCulture = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			}
			if (!byCulture.TryGetValue(culture, out List<string> values)) {
				byCulture[culture] = values = [];
			}
			values.Add(DataServiceRow.Text(row, "Value"));
		}
		return captions;
	}

	/// <summary>What a schema is, for a refusal: its kind, name and package.</summary>
	internal static string Describe(SchemaRow row) {
		string kind = row.ManagerName switch {
			IntentManagerName => "the Sub-agent",
			"EntitySchemaManager" => "the object",
			"ProcessSchemaManager" => "the business process",
			"ClientUnitSchemaManager" => "the client module",
			"SourceCodeSchemaManager" => "the source code schema",
			"ServiceSchemaManager" => "the web service",
			_ => $"the {row.ManagerName} schema"
		};
		return $"{kind} '{row.Name}' in package '{row.PackageName}'";
	}

	/// <summary>Whether the schema is a Sub-agent (or a replacement of one).</summary>
	internal static bool IsIntent(SchemaRow row) =>
		string.Equals(row.ManagerName, IntentManagerName, StringComparison.Ordinal);

	/// <summary>Whether a <c>CopilotIntent</c> row is a Skill in Workflows mode.</summary>
	internal static bool IsWorkflows(JsonObject intent) =>
		DataServiceRow.Id(intent, "Type") == SkillTypeId && DataServiceRow.Id(intent, "Mode") == WorkflowsModeId;

	/// <summary>A <c>SysSchema</c> row read with <see cref="SchemaColumns"/>.</summary>
	internal sealed record SchemaRow(Guid UId, string Name, string ManagerName, bool ExtendParent, string PackageName,
		Guid PackageUId, string PackageMaintainer, int? PackageInstallType) {
		internal static SchemaRow From(JsonObject row) =>
			new(DataServiceRow.Id(row, "UId"), DataServiceRow.Text(row, "Name"), DataServiceRow.Text(row, "ManagerName"),
				DataServiceRow.Bool(row, "ExtendParent") ?? false, DataServiceRow.Text(row, "SysPackage.Name"),
				DataServiceRow.Id(row, "SysPackage.UId"), DataServiceRow.Text(row, "SysPackage.Maintainer"),
				DataServiceRow.Int(row, "SysPackage.InstallType"));
	}
}
