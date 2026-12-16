using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Clio.Common;

namespace Clio.Command;

/// <summary>The outcome of a delete pre-flight.</summary>
internal enum SysSettingDeletionPlanStatus {

	/// <summary>Every fact is known and none refuses the delete.</summary>
	Ready,

	/// <summary>The code is not a sys-setting code.</summary>
	InvalidRequest,

	/// <summary>No setting has this exact code.</summary>
	NotFound,

	/// <summary>The user lacks <c>CanManageSysSettings</c> or <c>CanManageSolution</c>.</summary>
	Forbidden,

	/// <summary>Bindings in editable packages ship the setting and the user did not agree to keep them.</summary>
	BoundInPackage,

	/// <summary>A binding in a package that cannot be edited here ships the setting.</summary>
	ForeignPackage,

	/// <summary>Nothing ships the setting and its code lacks the environment's prefix.</summary>
	CodeWithoutPrefix,

	/// <summary>A read the pre-flight needs failed.</summary>
	Unavailable
}

/// <summary>A binding that ships the setting, with the editability of its package.</summary>
/// <param name="Match">The matched binding.</param>
/// <param name="PackageEditable">Whether the package can be changed on this environment.</param>
internal sealed record SysSettingDeletionBinding(SysSettingBindingMatch Match, bool PackageEditable);

/// <summary>What a delete would remove and what refuses or qualifies it. The pre-flight writes nothing.</summary>
internal sealed record SysSettingDeletionPlan {

	public required SysSettingDeletionPlanStatus Status { get; init; }

	public required string Code { get; init; }

	public bool KeepPackageBindings { get; init; }

	public SysSettingDefinitionSnapshot Definition { get; init; }

	public string DefaultValue { get; init; }

	public IReadOnlyList<SysSettingValueUnit> ValueUnits { get; init; } = [];

	/// <summary>The values of users and portal users, counted once for the preview and its warning alike.</summary>
	public int UserValueCount => ValueUnits.Count(unit => unit.Kind is SysSettingAdminUnitKind.User
		or SysSettingAdminUnitKind.PortalUser);

	/// <summary>The values of roles other than All employees, counted once for the preview and its warning alike.</summary>
	public int RoleValueCount => ValueUnits.Count(unit => unit.Kind is SysSettingAdminUnitKind.Role
		or SysSettingAdminUnitKind.AllExternalUsers);

	public IReadOnlyList<SysSettingDeletionBinding> Bindings { get; init; } = [];

	public IReadOnlyList<SysSettingDeleteWarning> Warnings { get; init; } = [];

	public string DidYouMean { get; init; }

	public string SchemaNamePrefix { get; init; }

	public string Checksum { get; init; }

	/// <summary>For <see cref="SysSettingDeletionPlanStatus.Unavailable"/>: the fixed noun of what could not be read.</summary>
	public string UnavailableFact { get; init; }

	/// <summary>For <see cref="SysSettingDeletionPlanStatus.Unavailable"/>: the failure, when a read threw.</summary>
	public Exception Failure { get; init; }
}

/// <summary>What the database holds of a setting after a delete call.</summary>
/// <param name="DefinitionPresent">Whether the definition row is there; <see langword="null"/> when the read failed.</param>
/// <param name="ValueRows">How many value rows are left; <see langword="null"/> when the read failed.</param>
internal sealed record SysSettingAbsenceProbe(bool? DefinitionPresent, int? ValueRows) {

	public bool ReadFailed => DefinitionPresent is null || ValueRows is null;

	public bool Absent => DefinitionPresent == false && ValueRows == 0;
}

/// <summary>
/// Establishes, without writing, every fact that decides whether a system setting may be deleted.
/// </summary>
internal interface ISysSettingDeletionPreflight {

	/// <summary>Reads the facts and decides.</summary>
	/// <param name="code">The exact code.</param>
	/// <param name="keepPackageBindings">The user's separate yes to delete while editable packages keep shipping it.</param>
	/// <returns>The plan; never throws for an environment failure, which becomes
	/// <see cref="SysSettingDeletionPlanStatus.Unavailable"/>.</returns>
	SysSettingDeletionPlan Assess(string code, bool keepPackageBindings);

	/// <summary>Reads back from the database whether the definition and its value rows are gone.</summary>
	/// <param name="settingId">The deleted setting's Id.</param>
	SysSettingAbsenceProbe ProbeAbsent(Guid settingId);
}

/// <inheritdoc />
internal sealed class SysSettingDeletionPreflight(
	ISysSettingsManager sysSettingsManager,
	ICreatioRightsClient rightsClient,
	IPackageEditabilityCheck packageEditability,
	IPackageDataBindingWriter bindingWriter,
	EnvironmentSettings environmentSettings,
	ILogger logger) : ISysSettingDeletionPreflight {

	internal const string ManageSysSettingsOperation = "CanManageSysSettings";
	internal const string ManageSolutionOperation = "CanManageSolution";
	internal const int MaxListedUnits = 25;
	internal const int MaxListedUnverifiedBindings = 10;

	internal const string RightsFact = "rights";
	internal const string DefinitionFact = "the definition";
	internal const string ValuesFact = "the values";
	internal const string AllValuesFact = "every value of the setting";
	internal const string MaintainerFact = "the Maintainer setting";
	internal const string BindingsFact = "the package bindings";
	internal const string PrefixFact = "the schema name prefix";

	/// <inheritdoc />
	public SysSettingDeletionPlan Assess(string code, bool keepPackageBindings) {
		SysSettingDeletionPlan plan = new() {
			Status = SysSettingDeletionPlanStatus.Ready,
			Code = code,
			KeepPackageBindings = keepPackageBindings
		};
		if (!SysSettingCodes.IsValid(code)) {
			return plan with { Status = SysSettingDeletionPlanStatus.InvalidRequest };
		}
		string step = RightsFact;
		try {
			if (!rightsClient.GetCanExecuteOperation(ManageSysSettingsOperation, new CreatioRequestOptions())
				|| !rightsClient.GetCanExecuteOperation(ManageSolutionOperation, new CreatioRequestOptions())) {
				return plan with { Status = SysSettingDeletionPlanStatus.Forbidden };
			}
			step = DefinitionFact;
			SysSettingDefinitionSnapshot definition = sysSettingsManager.GetSysSettingDefinitionWithoutValueRows(code);
			if (definition is null || !string.Equals(definition.Code, code, StringComparison.Ordinal)) {
				return plan with {
					Status = SysSettingDeletionPlanStatus.NotFound,
					DidYouMean = definition?.Code ?? FindDidYouMean(code)
				};
			}
			plan = plan with { Definition = definition };
			step = ValuesFact;
			SysSettingValueRows valueRows = sysSettingsManager.ReadSysSettingValueUnits(definition.Id);
			IReadOnlyList<SysSettingValueUnit> units = valueRows.Units;
			(string rawDefault, _) = sysSettingsManager.GetAllUsersDefaultWithType(code);
			plan = plan with {
				ValueUnits = units,
				DefaultValue = SysSettingsCommand.MaskValueForDisplay(definition.ValueTypeName, rawDefault ?? string.Empty)
			};
			step = BindingsFact;
			BindingScan scan = ScanBindings(code, definition.Id, units.Select(unit => unit.ValueRowId).ToArray());
			if (scan.Blocked) {
				return plan with { Status = SysSettingDeletionPlanStatus.Unavailable, UnavailableFact = BindingsFact };
			}
			step = MaintainerFact;
			string systemMaintainer = packageEditability.ReadSystemMaintainer();
			SysSettingDeletionBinding[] bindings = scan.Matches
				.Select(match => new SysSettingDeletionBinding(match, packageEditability.Evaluate(
					match.Binding.PackageName, match.Binding.PackageMaintainer,
					match.Binding.PackageInstallType ?? PackageEditabilityCheck.UnknownInstallType,
					systemMaintainer).IsEditable))
				.ToArray();
			plan = plan with { Bindings = bindings };
			if (bindings.Any(binding => !binding.PackageEditable)) {
				return Finish(plan with { Status = SysSettingDeletionPlanStatus.ForeignPackage }, scan);
			}
			if (bindings.Length > 0) {
				return Finish(keepPackageBindings
					? ReadyWithEveryValue(plan, valueRows)
					: plan with { Status = SysSettingDeletionPlanStatus.BoundInPackage }, scan);
			}
			step = PrefixFact;
			string prefix = SysSettingCodes.ReadSchemaNamePrefix(sysSettingsManager);
			plan = plan with { SchemaNamePrefix = prefix };
			if (!string.IsNullOrEmpty(prefix) && !code.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
				return Finish(plan with { Status = SysSettingDeletionPlanStatus.CodeWithoutPrefix }, scan);
			}
			return Finish(ReadyWithEveryValue(plan, valueRows), scan);
		}
		//Every fact decides whether a delete is safe, so a fact that cannot be read refuses the delete whatever the
		//failure was; nothing has been written yet.
		catch (Exception ex) {
			logger.WriteDebug($"The delete pre-flight could not read {step} ({ex.GetType().Name}).");
			return plan with { Status = SysSettingDeletionPlanStatus.Unavailable, UnavailableFact = step, Failure = ex };
		}
	}

	//The user would confirm too low counts, and a value past the cap could change without a plan-changed. Decided after
	//every other refusal, because this one points the user to the System settings section: a setting that a package or
	//the product ships must be refused for that reason instead.
	private static SysSettingDeletionPlan ReadyWithEveryValue(SysSettingDeletionPlan plan, SysSettingValueRows valueRows) =>
		valueRows.Truncated
			? plan with { Status = SysSettingDeletionPlanStatus.Unavailable, UnavailableFact = AllValuesFact }
			: plan;

	/// <inheritdoc />
	public SysSettingAbsenceProbe ProbeAbsent(Guid settingId) {
		bool? present = null;
		int? valueRows = null;
		try {
			present = sysSettingsManager.SysSettingExists(settingId);
		} catch (Exception ex) {
			logger.WriteDebug($"The read-back of the setting definition failed ({ex.GetType().Name}).");
		}
		try {
			valueRows = sysSettingsManager.ReadSysSettingValueUnits(settingId).Units.Count;
		} catch (Exception ex) {
			logger.WriteDebug($"The read-back of the setting values failed ({ex.GetType().Name}).");
		}
		return new SysSettingAbsenceProbe(present, valueRows);
	}

	private string FindDidYouMean(string code) {
		try {
			return sysSettingsManager.FindCodeDifferingInCase(code);
		}
		//A suggestion only; the answer is not-found with or without it.
		catch (Exception ex) {
			logger.WriteDebug($"The case-insensitive code lookup failed ({ex.GetType().Name}).");
			return null;
		}
	}

	private SysSettingDeletionPlan Finish(SysSettingDeletionPlan plan, BindingScan scan) {
		List<SysSettingDeleteWarning> warnings = [
			new(SysSettingDeleteWarningKinds.UsagesNotChecked,
				"clio does not check what reads this code: entity column defaults taken from this setting, "
				+ $"[#SysSettings.{plan.Code}#] in process formulas and scripts, C# and client code. They fail after "
				+ "the delete.")
		];
		int userValues = plan.UserValueCount;
		int roleValues = plan.RoleValueCount;
		if (userValues + roleValues > 0) {
			warnings.Add(new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.ValuesOfOtherUnits,
				$"{Count(userValues, "user value")} and {Count(roleValues, "role value")} are deleted with the setting."));
		}
		if (plan.Definition?.IsSSPAvailable == true) {
			warnings.Add(new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.PortalReadable,
				"Portal users can read this setting; portal pages and processes that read it fail after the delete."));
		}
		if (scan.Unverified.Count > 0) {
			warnings.Add(new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.UnverifiedBindings,
				$"The data of {Count(scan.Unverified.Count, "package binding")} could not be read, so clio could not "
				+ "check whether they ship this setting: "
				+ string.Join(", ", scan.Unverified.Take(MaxListedUnverifiedBindings)
					.Select(binding => $"{binding.PackageName}/{binding.Name}"))
				+ (scan.Unverified.Count > MaxListedUnverifiedBindings ? ", ..." : string.Empty) + "."));
		}
		if (plan.Status == SysSettingDeletionPlanStatus.Ready && plan.Bindings.Count > 0) {
			warnings.Add(new SysSettingDeleteWarning(SysSettingDeleteWarningKinds.PackageBindingsKept,
				PackageNames(plan.Bindings).Count <= 1
					? $"The {DescribePackages(plan.Bindings)} still ships this setting after the delete; its next "
						+ "install, here or on another environment, creates it again."
					: $"The {DescribePackages(plan.Bindings)} still ship this setting after the delete; their next "
						+ "install, here or on another environment, creates it again."));
		}
		plan = plan with { Warnings = warnings };
		return plan.Status == SysSettingDeletionPlanStatus.Ready ? plan with { Checksum = ComputeChecksum(plan, scan) } : plan;
	}

	//The unverified bindings are part of the hash: the user agreed to delete knowing which ones could not be checked.
	private string ComputeChecksum(SysSettingDeletionPlan plan, BindingScan scan) =>
		SysSettingPlanChecksum.Compute(environmentSettings?.Uri,
			plan.Definition.Id.ToString("D"),
			plan.Code,
			plan.Definition.ValueTypeName ?? string.Empty,
			SortedIds(plan.ValueUnits.Select(unit => unit.ValueRowId)),
			"keep-package-bindings=" + (plan.KeepPackageBindings ? "1" : "0"),
			SortedIds(plan.Bindings.Select(binding => binding.Match.Binding.UId)),
			SortedIds(scan.Unverified.Select(binding => binding.UId)));

	private static string SortedIds(IEnumerable<Guid> ids) =>
		string.Join(",", ids.Select(id => id.ToString("D")).OrderBy(id => id, StringComparer.Ordinal));

	/// <summary>The package names of the bindings, once each, in listing order.</summary>
	internal static IReadOnlyList<string> PackageNames(IEnumerable<SysSettingDeletionBinding> bindings) =>
		bindings.Select(binding => binding.Match.Binding.PackageName)
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();

	/// <summary>Package and code names that free text may carry; any other environment value stays in the data fields.</summary>
	internal static readonly Regex PlainName = new(@"^[A-Za-z0-9_]+\z", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

	//Package names come from the environment; only plain identifiers go into free text, the rest stays in the
	//bindings list, which is data.
	/// <summary>"package 'A'" or "packages 'A', 'B' and 2 other packages", for a message about these bindings.</summary>
	internal static string DescribePackages(IEnumerable<SysSettingDeletionBinding> bindings) {
		IReadOnlyList<string> names = PackageNames(bindings);
		string[] plain = names.Where(name => PlainName.IsMatch(name)).Select(name => $"'{name}'").ToArray();
		string noun = names.Count == 1 ? "package" : "packages";
		string listed = plain.Length == 0 ? string.Empty : " " + string.Join(", ", plain);
		int unnamed = names.Count - plain.Length;
		if (unnamed == 0) {
			return noun + listed;
		}
		string separator = plain.Length > 0 ? " and " : " ";
		return noun + listed + separator + Count(unnamed, "other package");
	}

	private static string Count(int count, string noun) =>
		count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? string.Empty : "s");

	private BindingScan ScanBindings(string code, Guid settingId, IReadOnlyCollection<Guid> valueRowIds) {
		DataBindingDbSchema definitionSchema = bindingWriter.FetchSchema(SysSettingBindingMatcher.DefinitionSchema);
		DataBindingDbSchema valueSchema = bindingWriter.FetchSchema(SysSettingBindingMatcher.ValueSchema);
		SysSettingBindingColumns columns = SysSettingBindingColumns.Known.With(
			ColumnUIds(definitionSchema, "Code"),
			ColumnUIds(definitionSchema, "Id").Concat(ColumnUIds(valueSchema, "Id")),
			ColumnUIds(valueSchema, "SysSettings"));
		PackageBindingRows definitionRows = sysSettingsManager.ReadPackageBindingRows(SysSettingBindingMatcher.DefinitionSchema);
		PackageBindingRows valueRows = sysSettingsManager.ReadPackageBindingRows(SysSettingBindingMatcher.ValueSchema);
		if (definitionRows.Truncated || valueRows.Truncated) {
			return new BindingScan([], [], Blocked: true);
		}
		List<PackageBindingRow> unverified = [];
		List<DecodedPackageBinding> definitions = Decode(definitionRows.Rows, columns, unverified);
		List<DecodedPackageBinding> values = Decode(valueRows.Rows, columns, unverified);
		if (unverified.Any(binding => SysSettingBindingMatcher.IsNamedFor(binding, code))) {
			return new BindingScan([], unverified, Blocked: true);
		}
		IReadOnlyList<SysSettingBindingMatch> matches = SysSettingBindingMatcher.Match(code, settingId, valueRowIds,
			definitions, values, columns);
		return new BindingScan(matches, unverified, Blocked: false);
	}

	private List<DecodedPackageBinding> Decode(IReadOnlyList<PackageBindingRow> rows, SysSettingBindingColumns columns,
		List<PackageBindingRow> unverified) {
		List<DecodedPackageBinding> decoded = [];
		foreach (PackageBindingRow row in rows) {
			//Missing or empty Data takes the undecodable path: a binding row always carries its data (no SysSettings or
			//SysSettingsValue binding on the measured stand had empty Data), so an empty cell is a failed read, and
			//reading it as "ships nothing" would let a bound setting be deleted.
			if (PackageBindingData.TryReadRows(row.Data, out IReadOnlyList<IReadOnlyList<BindingCell>> cells)
				|| TryReadBoundRows(row, columns, out cells)) {
				decoded.Add(new DecodedPackageBinding(row, cells));
			} else {
				unverified.Add(row);
			}
		}
		return decoded;
	}

	//A binding whose Data is missing or cannot be decoded is read again through the binding service, by column name.
	//An empty answer is a failed read, not "no rows": the service answers an error body with no items as an empty
	//list.
	private bool TryReadBoundRows(PackageBindingRow binding, SysSettingBindingColumns columns,
		out IReadOnlyList<IReadOnlyList<BindingCell>> cells) {
		cells = [];
		if (binding.UId == Guid.Empty) {
			return false;
		}
		try {
			List<Dictionary<string, JsonNode>> rows = bindingWriter.FetchBoundRows(binding.UId);
			if (rows is null || rows.Count == 0) {
				return false;
			}
			cells = rows.Select(row => (IReadOnlyList<BindingCell>)row
					.Select(cell => ToCell(cell.Key, cell.Value, columns))
					.Where(cell => cell.ColumnUId is not null)
					.ToArray())
				.ToArray();
			return true;
		} catch (Exception ex) {
			logger.WriteDebug($"The rows of a package binding could not be read again ({ex.GetType().Name}).");
			return false;
		}
	}

	private static BindingCell ToCell(string columnName, JsonNode value, SysSettingBindingColumns columns) {
		Guid? columnUId = columnName switch {
			"Code" => columns.CodeColumnUIds.First(),
			"Id" => columns.IdColumnUIds.First(),
			"SysSettings" => columns.SettingColumnUIds.First(),
			_ => null
		};
		return new BindingCell(columnUId?.ToString("D"), ReadNodeText(value));
	}

	private static string ReadNodeText(JsonNode node) {
		if (node is JsonObject lookup) {
			return lookup.TryGetPropertyValue("value", out JsonNode inner) ? ReadNodeText(inner) : null;
		}
		if (node is JsonValue scalar) {
			return scalar.TryGetValue(out string text) ? text : scalar.ToJsonString();
		}
		return null;
	}

	private static IEnumerable<Guid> ColumnUIds(DataBindingDbSchema schema, string columnName) =>
		(schema?.SchemaColumns ?? [])
			.Where(column => string.Equals(column.Name, columnName, StringComparison.Ordinal)
				&& column.UId != Guid.Empty)
			.Select(column => column.UId);

	private sealed record BindingScan(
		IReadOnlyList<SysSettingBindingMatch> Matches,
		IReadOnlyList<PackageBindingRow> Unverified,
		bool Blocked);
}
