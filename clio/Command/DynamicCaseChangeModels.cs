using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clio.Command;

/// <summary>
/// The package floor of <c>describe-dynamic-case</c>, <c>modify-dynamic-case</c>,
/// <c>modify-dynamic-case-as-new-version</c> and <c>set-active-dynamic-case-version</c>.
/// </summary>
public static class DynamicCaseChangeRequirement {
	/// <summary>
	/// The lowest CrtProcessBuilder version this clio accepts for the four tools: one that carries
	/// <c>ModifyCaseAsNewVersion</c> and <c>SetActiveCaseVersion</c>, whose <c>DescribeCase</c> lists a case's
	/// <c>versions</c> and reads any family member by name, whose <c>ModifyCase</c> changes an inactive member in place,
	/// and that behaves as every tool description of the four says. The first cut with the version operations was
	/// 1.6.6.194; the remarks say why the floor is higher.
	/// </summary>
	/// <remarks>
	/// The one place the floor of the four tools is written. A version literal rather than presence: the version
	/// operations are operations an older package does not carry at all, so presence alone would let a call reach a
	/// package that answers its route with a 404. describe and modify share the floor because what they advertise
	/// moved with the versions: an older package answers describe without <c>versions</c>, which an agent would read as
	/// "this case has no versions", and refuses an inactive member that the tool descriptions say it accepts.
	/// 1.6.6.185 was the floor before (stage value rename, records per stage); 1.6.6.194 was the first cut with the
	/// versions (not 1.6.6.193: that number reached a shared test stand as a dev build of the same branch). 1.6.6.195
	/// resolves an object named by a unique caption and lists <c>Name (caption)</c> candidates when it is not unique,
	/// which the <c>entity-schema-name</c> descriptions of describe, modify and new-version promise. 1.6.6.196
	/// stops promising that a disabled family's new records start a version, which the tool descriptions rely on.
	/// 1.6.6.197 refuses an outranked activation without <c>confirmPackagePosition</c>, which
	/// <c>set-active-dynamic-case-version</c> sends as <c>confirm-package-position</c>. 1.6.6.198 stops warning at
	/// creation about a pinned member ranked below the version, a warning the new-version tool relays. 1.6.6.199 splits
	/// the records in a removed stage by whether their case still runs and gates disabling on the family's running
	/// cases, which the tool descriptions and the verdicts now defer to. 1.6.6.207 leaves the uIds out of a new-version
	/// dry run, which the new-version description and its E2E rely on, and words every note the stand measured. 1.6.6.204
	/// is the cut with the steps inside stages (ENG-107646): its stage item takes <c>steps</c> and <c>transitionType</c>
	/// and its describe reports them; an older package refuses a stage's steps and shows a stage with steps as one without
	/// them. 1.6.6.208 carries both: a stage with steps can be removed with them, and a new version refuses steps sent
	/// with it. 1.6.6.209 also drops what a removed stage's steps leave in the version (transitions, mappings).
	/// A step's <c>conditions</c> (ENG-107647) arrived on <c>main</c> in 1.6.6.206: an older package refuses a step's
	/// conditions, and its describe would show a step with conditions as one without them. 1.6.6.210 is the first cut
	/// that carries the versions and the conditions together: a stage removal takes its steps' conditions with it and is
	/// refused only as <c>stage-is-condition-target</c>, and a new version copies the steps with their conditions and
	/// reads back the change-stage tasks they need. 1.6.6.211 gives a new version's condition-target refusal a remedy
	/// that changes the version, not the running case, and shows the copied steps in the new-version answer. 1.6.6.216
	/// adds review round 1 and is numbered above 1.6.6.212-215 (another branch's cuts without the case versions).
	/// 1.6.6.217 carries the run-5 remarks: a set-active dry run reports the planned active member, and a new-version dry
	/// run previews the binding it adds, which the tool descriptions and the E2E rely on.
	/// 1.6.6.218 carries the versions and the other step types together: approval, open edit page, sub-process, send
	/// email and change access rights in a stage, and <c>confirmAllRecords</c> (ENG-107648); an older package refuses those
	/// types as not supported and the flag as an unknown key. 1.6.6.212 to 1.6.6.215 were that branch's cuts without the
	/// versions and before its review rounds, and reached no release. 1.6.6.219 takes a column of the case's record
	/// (the designer's "Main record") in every step field the designer offers it for - hints, a purpose, a subject, a
	/// role, a new record's pre-filled values - and links open-page and email steps to the case's record; 1.6.6.220 adds
	/// a column path through the record's lookups, an activity's time from a column, a Perform task's subject apart
	/// from its caption and a step's other connections; 1.6.6.222 checks a value taken from a column in every step
	/// field (a role's column, text around a macro, a recipient's column, a page's record) and bounds a path's depth.
	/// 1.6.6.218 to 1.6.6.221 reached no release. 1.6.6.224 carries the fixes of the steps' dev testing: a step sent
	/// back as describe returns it outlives the step it waited for (it starts with the stage instead of being refused
	/// <c>step-after-invalid</c>) and what only describe reports on a step is ignored without a warning, which the
	/// guide's whole-list rule relies on; <c>stage-is-condition-target</c> names every step that blocks the removal in
	/// one refusal; an approval purpose or an email subject with text around a column is refused in the case's words
	/// (<c>step-value-source-unsupported</c>) instead of the process's 'mappings' remedy, an Open edit page step's
	/// refused pre-filled value shows the 'value' shape, and a step whose role comes from a column of the case's record
	/// notes that the column must be filled on every record entering the stage. 1.6.6.223 was a cut of the first of
	/// those fixes and reached no release. 1.6.6.225 adds the gaps its review found: a step sent back as describe
	/// returns it keeps waiting for its earlier step when the same change renames that step; a [[...]] placeholder in an
	/// email subject, a macro other than one column of the case's record, or a placeholder, in a recipient's 'value' and a
	/// macro in the approval author's address are
	/// refused in the case's words; the 'leave conditions out' hint comes only when the old conditions are carried over;
	/// and <c>stage-is-condition-target</c> words its remedies for one step as for several. 1.6.6.224 reached no release.
	/// 1.6.6.226 ignores quietly only what DescribeCase itself reports on a step, so a key only a process read-back reports
	/// on a block a step shares with a process element (<c>subProcess.multiInstance</c>) is named in a warning again with
	/// the key that changes it, and notes that every stage of the final group, not only the last stage, ends the case and
	/// does not move on by itself. 1.6.6.225 reached no release. 1.6.6.228 takes text with a lone '[#' in a subject, a
	/// purpose or an address as text, as a process does (only '[#...#]' is a formula), refuses the designer's stored
	/// column macro there in the case's words, keeps quiet only what DescribeCase reports at that place of a step (an
	/// email step's performer.roleDisplay warns again) and puts the case designer outside "in the same change" in the
	/// condition-target remedies. 1.6.6.226 reached no release. 1.6.6.227 (ENG-106400) lets a new version take a stage's <c>steps</c> and
	/// <c>transitionType</c> as a change in place does and no longer refuses a version or its activation for an object
	/// with several settings rows when the family is linked to one of them; 1.6.6.230 carries it. 1.6.6.229 takes a lone
	/// '[#' as text in a Perform task's subject and hint and an Open edit page step's recommendation and hint too, and
	/// names the stage to remove in a new version's designer remedy. 1.6.6.228 reached no release. 1.6.6.230 is that
	/// package cut again with main's 1.6.6.227 (the case versioning of the steps) merged in, which drops the separate
	/// new-version remedy: a new version takes steps, so the in-place remedy holds for it too. 1.6.6.229 reached no
	/// release.
	/// </remarks>
	public const string MinimumProcessBuilderVersion = "1.6.6.230";

	/// <summary>
	/// The lowest CrtProcessBuilder version whose <c>ModifyCase</c> carries the object mode (ENG-106401): a change of
	/// the object's stage or filter column, sent as <c>stageColumnName</c>, <c>filterColumnName</c>, <c>packageName</c>,
	/// <c>deactivateCases</c>. Declared as a property-level <c>[RequiresPackage]</c> on
	/// <see cref="ModifyDynamicCaseOptions.IsColumnChange"/>, so it is enforced only for a column change.
	/// </summary>
	/// <remarks>
	/// It has to be a literal and not presence of the package: an older package refuses the four keys as
	/// <c>unknown-keys</c>, which names neither the package nor the install. Convergence usually answers first (an
	/// environment below the bundled version is refused before this requirement is read); the literal is the
	/// fail-closed backstop for the path on which convergence only warns, an unreadable or suffixed bundled version.
	/// The numbers 1.6.6.245-1.6.6.249 were cut by ENG-106719 without the object mode. 1.6.6.250-1.6.6.252 carry it,
	/// but their undo leaves the <c>Enabled</c> user property it made on a case of a read-only package, and they count a
	/// section row the Cases page created as an object-form row, refusing such an object <c>settings-conflict</c>.
	/// 1.6.6.253-1.6.6.256 do the column change, but the guidance relies on what 1.6.6.256 added and 1.6.6.257 completed: a column named by its
	/// caption, the plan shown before a read-only package is refused, and the warning of a missing package dependency;
	/// so the floor is 1.6.6.257. The guard fixture's capability probe
	/// (<c>BundledArchive_ShouldCarryTheColumnChange_WhenItMeetsItsFloor</c>) checks the bytes, not the number.
	/// </remarks>
	public const string ColumnChangeMinimumProcessBuilderVersion = "1.6.6.257";
}

/// <summary>
/// The outcome vocabulary of <c>modify-dynamic-case</c>: the server's <c>ModifyCase</c> outcomes passed through,
/// plus <see cref="Unknown"/>, which is clio's, because only clio can fail to read a reply.
/// </summary>
public static class DynamicCaseModifyOutcomes {
	/// <summary>A dry run: every check passed and nothing was written; the diff is the plan.</summary>
	public const string Planned = DynamicCaseOutcomes.Planned;

	/// <summary>The case was changed in place.</summary>
	public const string Modified = "modified";

	/// <summary>The case already matches the request; nothing was written.</summary>
	public const string Unchanged = "unchanged";

	/// <summary>A check refused the call before anything was written.</summary>
	public const string Refused = DynamicCaseOutcomes.Refused;

	/// <summary>The save failed its read-back and the server restored the case as it was.</summary>
	public const string FailedRestored = "failed-restored";

	/// <summary>The save failed and the server could not restore all of it.</summary>
	public const string FailedLeftover = DynamicCaseOutcomes.FailedLeftover;

	/// <summary>A write was sent and no readable answer came back, so whether it wrote is not known.</summary>
	public const string Unknown = DynamicCaseOutcomes.Unknown;

	/// <summary>Whether an outcome counts as a success of the call (exit code 0).</summary>
	/// <param name="outcome">One of the outcome constants.</param>
	public static bool IsSuccess(string outcome) => outcome is Planned or Modified or Unchanged;
}

/// <summary>
/// The package's <c>errorCode</c> values of a <c>modify-dynamic-case</c> column change (the object mode of
/// <c>ModifyCase</c>) that clio names in its tests and docs. The verdict words none of them specially: a refusal's
/// reason travels once, in <c>errorMessage</c>, and every code is passed through as it came.
/// </summary>
public static class DynamicCaseColumnChangeCodes {
	/// <summary>
	/// A column change WRITE would deactivate cases and the call did not carry the user's yes (<c>deactivate-cases</c>);
	/// the result's <c>deactivatedCases</c> lists them with their running cases. A dry run is not refused: it answers
	/// <c>planned</c> with the same list.
	/// </summary>
	public const string DeactivationConfirmationRequired = "deactivation-confirmation-required";
}

#region Wire shape (ProcessDesignService.DescribeCase and ModifyCase)

/// <summary>The body of a <c>DescribeCase</c> call, sent wrapped under <c>request</c>; one identity is named.</summary>
public sealed record DescribeCaseRequest {
	/// <summary>The case's schema name.</summary>
	[JsonPropertyName("caseName")]
	public string CaseName { get; init; }

	/// <summary>The case's schema UId.</summary>
	[JsonPropertyName("caseUId")]
	public string CaseUId { get; init; }

	/// <summary>The object: every case of it is described, enabled or not.</summary>
	[JsonPropertyName("entitySchemaName")]
	public string EntitySchemaName { get; init; }
}

/// <summary>One case settings row of the object, as stored; the same shape in the server answer and the result.</summary>
public sealed class DynamicCaseSettingsRow {
	/// <summary>The <c>SysDcmSettings</c> row Id.</summary>
	[JsonPropertyName("sysDcmSettingsId")]
	public string SysDcmSettingsId { get; init; }

	/// <summary>The stage column the row names.</summary>
	[JsonPropertyName("stageColumnName")]
	public string StageColumnName { get; init; }

	/// <summary>True when the row names a filter column: several cases split by it.</summary>
	[JsonPropertyName("hasFilterColumn")]
	public bool HasFilterColumn { get; init; }

	/// <summary>The filter column the row names; absent when it names none.</summary>
	[JsonPropertyName("filterColumnName")]
	public string FilterColumnName { get; init; }

	/// <summary>Any other member the package reports on the row (for example why a column change leaves it as it
	/// is), passed through as it came.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>The server's <c>DescribeCaseResult</c>.</summary>
public sealed class DescribeCaseResponse {
	/// <summary>True when the case or the object could be read.</summary>
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>A stable code for a refusal.</summary>
	[JsonPropertyName("errorCode")]
	public string ErrorCode { get; init; }

	/// <summary>The refusal text.</summary>
	[JsonPropertyName("errorMessage")]
	public string ErrorMessage { get; init; }

	/// <summary>The case named, or every case of the object; empty when the object has none.</summary>
	[JsonPropertyName("cases")]
	public List<BuildCaseCaseInfo> Cases { get; init; }

	/// <summary>The object's case settings rows; more than one is shown, never repaired.</summary>
	[JsonPropertyName("settings")]
	public List<DynamicCaseSettingsRow> Settings { get; init; }

	/// <summary>What the caller should relay to the user.</summary>
	[JsonPropertyName("notes")]
	public List<string> Notes { get; init; }

	/// <summary>Caveats of the call.</summary>
	[JsonPropertyName("warnings")]
	public List<string> Warnings { get; init; }
}

/// <summary>
/// One stage of the desired stage list of a change, on the wire. Every member but <c>value</c> left out keeps the
/// stored value, so a member is written only when the call named it; <c>group</c> is written as JSON
/// <c>null</c> when the call named it as null, because that takes the stage out of its group.
/// </summary>
[JsonConverter(typeof(CaseStageEditRequestJsonConverter))]
public sealed record CaseStageEditRequest {
	/// <summary>The lookup value: its Id, or its exact display value.</summary>
	public string Value { get; init; }

	/// <summary>The stage caption in the case; the lookup value itself is never renamed.</summary>
	public string Caption { get; init; }

	/// <summary>The stage colour, <c>#RRGGBB</c>.</summary>
	public string Color { get; init; }

	/// <summary>Whether <see cref="Group"/> is sent at all, <see langword="null"/> included.</summary>
	public bool GroupSent { get; init; }

	/// <summary>The parent stage's lookup value; <see langword="null"/> with <see cref="GroupSent"/> ungroups.</summary>
	public string Group { get; init; }

	/// <summary>False for a final stage that ends the case unsuccessfully.</summary>
	public bool? Successful { get; init; }

	/// <summary>The stage's whole step list as JSON, sent as it is; <see langword="null"/> keeps the steps.</summary>
	public string Steps { get; init; }

	/// <summary>When the case moves on from the stage by itself; <see langword="null"/> keeps the stored one.</summary>
	public string TransitionType { get; init; }
}

/// <summary>
/// Writes a <see cref="CaseStageEditRequest"/> with the members the call named: the serializer's ignore conditions
/// cannot tell an explicit null to send from an absent member to leave out.
/// </summary>
public sealed class CaseStageEditRequestJsonConverter : JsonConverter<CaseStageEditRequest> {
	/// <inheritdoc />
	public override CaseStageEditRequest Read(ref Utf8JsonReader reader, Type typeToConvert,
		JsonSerializerOptions options) =>
		throw new NotSupportedException("A stage edit is a request member only; the server never answers with one.");

	/// <inheritdoc />
	public override void Write(Utf8JsonWriter writer, CaseStageEditRequest value, JsonSerializerOptions options) {
		writer.WriteStartObject();
		writer.WriteString("value", value.Value);
		if (value.Caption is not null) {
			writer.WriteString("caption", value.Caption);
		}
		if (value.Color is not null) {
			writer.WriteString("color", value.Color);
		}
		if (value.GroupSent) {
			if (value.Group is null) {
				writer.WriteNull("group");
			} else {
				writer.WriteString("group", value.Group);
			}
		}
		if (value.Successful.HasValue) {
			writer.WriteBoolean("successful", value.Successful.Value);
		}
		if (value.Steps is not null) {
			writer.WritePropertyName("steps");
			writer.WriteRawValue(value.Steps);
		}
		if (value.TransitionType is not null) {
			writer.WriteString("transitionType", value.TransitionType);
		}
		writer.WriteEndObject();
	}
}

/// <summary>
/// The body of a <c>ModifyCase</c> call, sent wrapped under <c>request</c>. Declarative: <see cref="Stages"/> is the
/// whole desired list, and a member left <see langword="null"/> leaves that part of the case as it is.
/// </summary>
public sealed record ModifyCaseRequest {
	/// <summary>The case's schema name.</summary>
	[JsonPropertyName("caseName")]
	public string CaseName { get; init; }

	/// <summary>The case's schema UId.</summary>
	[JsonPropertyName("caseUId")]
	public string CaseUId { get; init; }

	/// <summary>The object's schema name, or a caption the package resolves when it names one object; accepted only when it has exactly one case.</summary>
	[JsonPropertyName("entitySchemaName")]
	public string EntitySchemaName { get; init; }

	/// <summary>The whole desired stage list in order; <see langword="null"/> leaves the stages as they are.</summary>
	[JsonPropertyName("stages")]
	public IReadOnlyList<CaseStageEditRequest> Stages { get; init; }

	/// <summary>The case caption; <see langword="null"/> leaves it.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; init; }

	/// <summary>Disable or enable the case; accepted only with no other change.</summary>
	[JsonPropertyName("enabled")]
	public bool? Enabled { get; init; }

	/// <summary>The user's yes to changing a case that has running cases.</summary>
	[JsonPropertyName("confirmRunningInstances")]
	public bool ConfirmRunningInstances { get; init; }

	/// <summary>The user's yes to removing a stage that records hold, finished cases included; null when not given,
	/// so the key is not sent to a package whose contract lacks it.</summary>
	[JsonPropertyName("confirmStageRecords")]
	public bool? ConfirmStageRecords { get; init; }

	/// <summary>The user's yes to renaming a stage's lookup value, which every record shares; null when not given.</summary>
	[JsonPropertyName("confirmValueRename")]
	public bool? ConfirmValueRename { get; init; }

	/// <summary>The user's separate yes to an access-rights step without a filter, which changes the rights on every
	/// record of its object each time a record enters the stage; null when not given.</summary>
	[JsonPropertyName("confirmAllRecords")]
	public bool? ConfirmAllRecords { get; init; }

	/// <summary>True to run every check and answer the planned change without writing anything.</summary>
	[JsonPropertyName("validateOnly")]
	public bool ValidateOnly { get; init; }

	/// <summary>
	/// The case's new filter, or its removal; <see langword="null"/> leaves the filter as it is. A removal is sent as
	/// JSON <c>null</c>, which the serializer's ignore condition would otherwise drop with an absent member.
	/// </summary>
	[JsonPropertyName("filter")]
	public CaseFilterPatch Filter { get; init; }

	// The object mode (a column change of the object's settings row) below. The four wire keys are the ModifyCase
	// request members of the object mode; they are named here and nowhere else, so a rename on the package side is a
	// one-line change.

	/// <summary>Column change only, and required there: the editable package the settings rows are bound into;
	/// <see langword="null"/> outside a column change.</summary>
	[JsonPropertyName("packageName")]
	public string PackageName { get; init; }

	/// <summary>Column change only: the object's new stage column; <see langword="null"/> keeps it.</summary>
	[JsonPropertyName("stageColumnName")]
	public string StageColumnName { get; init; }

	/// <summary>Column change only: the object's new filter column, an empty string to clear it;
	/// <see langword="null"/> keeps it.</summary>
	[JsonPropertyName("filterColumnName")]
	public string FilterColumnName { get; init; }

	/// <summary>Column change only: the user's yes to deactivating the cases the change leaves on the old column;
	/// null when not given, so the key is not sent to a package whose contract lacks it.</summary>
	[JsonPropertyName("deactivateCases")]
	public bool? DeactivateCases { get; init; }
}

/// <summary>
/// A case a column change deactivates (or would deactivate, on a dry run or a
/// <see cref="DynamicCaseColumnChangeCodes.DeactivationConfirmationRequired"/> refusal); the same shape in the server
/// answer and the result.
/// </summary>
public sealed class DynamicCaseDeactivatedCase {
	/// <summary>The case's schema name.</summary>
	[JsonPropertyName("caseName")]
	public string CaseName { get; init; }

	/// <summary>The package of the case's active version.</summary>
	[JsonPropertyName("packageName")]
	public string PackageName { get; init; }

	/// <summary>True when that package does not accept changes, so <c>modify-dynamic-case</c> cannot enable the case
	/// again through it; the case is deactivated all the same.</summary>
	[JsonPropertyName("readOnly")]
	public bool? ReadOnly { get; init; }

	/// <summary>The case's schema UId.</summary>
	[JsonPropertyName("caseUId")]
	public string CaseUId { get; init; }

	/// <summary>The case's running cases, which go on by the old column.</summary>
	[JsonPropertyName("runningInstances")]
	public int? RunningInstances { get; init; }

	/// <summary>The stage column the case is on.</summary>
	[JsonPropertyName("stageColumnName")]
	public string StageColumnName { get; init; }

	/// <summary>The filter column the case's filter is on; absent when it has none.</summary>
	[JsonPropertyName("filterColumnName")]
	public string FilterColumnName { get; init; }

	/// <summary>Any other member the package reports on the case, passed through as it came.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>A change of a case's filter: a new filter, or its removal.</summary>
/// <param name="NewFilter">The new filter; <see langword="null"/> removes the filter.</param>
[JsonConverter(typeof(CaseFilterPatchJsonConverter))]
public sealed record CaseFilterPatch(BuildCaseFilterRequest NewFilter);

/// <summary>Writes a <see cref="CaseFilterPatch"/> as the filter object, or as JSON <c>null</c> for a removal.</summary>
public sealed class CaseFilterPatchJsonConverter : JsonConverter<CaseFilterPatch> {
	/// <inheritdoc />
	public override CaseFilterPatch Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		throw new NotSupportedException("A filter change is a request member only; the server never answers with one.");

	/// <inheritdoc />
	public override void Write(Utf8JsonWriter writer, CaseFilterPatch value, JsonSerializerOptions options) {
		if (value.NewFilter is null) {
			writer.WriteNullValue();
			return;
		}
		JsonSerializer.Serialize(writer, value.NewFilter, options);
	}
}

/// <summary>One changed stage, or the case caption or enabled flag: what it was and what it becomes.</summary>
public sealed class DynamicCaseStageChange {
	/// <summary>The stage's lookup value Id.</summary>
	[JsonPropertyName("value")]
	public string Value { get; init; }

	/// <summary>The stage caption.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; init; }

	/// <summary>The stored value before the change.</summary>
	[JsonPropertyName("from")]
	public string From { get; init; }

	/// <summary>The value after the change.</summary>
	[JsonPropertyName("to")]
	public string To { get; init; }
}

/// <summary>What a change does to the stored case; the same block for a dry run and for a write.</summary>
public sealed class DynamicCaseDiff {
	/// <summary>Stages the change adds.</summary>
	[JsonPropertyName("added")]
	public List<DynamicCaseStageChange> Added { get; init; }

	/// <summary>Stages the change removes.</summary>
	[JsonPropertyName("removed")]
	public List<DynamicCaseStageChange> Removed { get; init; }

	/// <summary>Stages whose place among the stages that stay changed; positions are 1-based.</summary>
	[JsonPropertyName("moved")]
	public List<DynamicCaseStageChange> Moved { get; init; }

	/// <summary>Stages whose caption in the case changed.</summary>
	[JsonPropertyName("recaptioned")]
	public List<DynamicCaseStageChange> Recaptioned { get; init; }

	/// <summary>Stages whose colour changed.</summary>
	[JsonPropertyName("recolored")]
	public List<DynamicCaseStageChange> Recolored { get; init; }

	/// <summary>Stages that joined, left or changed a group; from / to are the parent captions.</summary>
	[JsonPropertyName("regrouped")]
	public List<DynamicCaseStageChange> Regrouped { get; init; }

	/// <summary>Final stages whose successful flag changed.</summary>
	[JsonPropertyName("successChanged")]
	public List<DynamicCaseStageChange> SuccessChanged { get; init; }

	/// <summary>The lookup values a stage rename renames, from / to; a stored caption may already read the new name,
	/// so <see cref="Recaptioned"/> alone can miss one.</summary>
	[JsonPropertyName("valueRenamed")]
	public List<DynamicCaseStageChange> ValueRenamed { get; init; }

	/// <summary>The case caption change, when there is one.</summary>
	[JsonPropertyName("caption")]
	public DynamicCaseStageChange Caption { get; init; }

	/// <summary>The enabled change, when there is one.</summary>
	[JsonPropertyName("enabled")]
	public DynamicCaseStageChange Enabled { get; init; }

	/// <summary>The case filter change in words, when there is one; <c>none</c> for no filter.</summary>
	[JsonPropertyName("filter")]
	public DynamicCaseStageChange Filter { get; init; }

	/// <summary>The steps the change adds, removes or changes, as the package lists them; absent when none.</summary>
	[JsonPropertyName("steps")]
	public JsonElement? Steps { get; init; }

	/// <summary>The stages whose transitionType changes; absent when none.</summary>
	[JsonPropertyName("transitionTypes")]
	public List<DynamicCaseStageChange> TransitionTypes { get; init; }
}

/// <summary>Running cases that sit in one stage.</summary>
public sealed class DynamicCaseStageCount {
	/// <summary>The stage's lookup value Id.</summary>
	[JsonPropertyName("value")]
	public string Value { get; init; }

	/// <summary>The stage caption.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; init; }

	/// <summary>How many running cases sit in the stage.</summary>
	[JsonPropertyName("count")]
	public int Count { get; init; }
}

/// <summary>The running cases of the case schema, in total and per stage.</summary>
public sealed class DynamicCaseRunningInstances {
	/// <summary>Every running case of the case schema.</summary>
	[JsonPropertyName("total")]
	public int Total { get; init; }

	/// <summary>The running cases per stage.</summary>
	[JsonPropertyName("perStage")]
	public List<DynamicCaseStageCount> PerStage { get; init; }
}

/// <summary>The server's <c>ModifyCaseResult</c>.</summary>
public sealed class ModifyCaseResponse {
	/// <summary>True for <c>planned</c>, <c>modified</c> and <c>unchanged</c>.</summary>
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>The server outcome; see <see cref="DynamicCaseModifyOutcomes"/>.</summary>
	[JsonPropertyName("outcome")]
	public string Outcome { get; init; }

	/// <summary>A stable code for a refusal or a failure.</summary>
	[JsonPropertyName("errorCode")]
	public string ErrorCode { get; init; }

	/// <summary>The refusal or failure text.</summary>
	[JsonPropertyName("errorMessage")]
	public string ErrorMessage { get; init; }

	/// <summary>The case after the change; for <c>planned</c>, the case as it would be.</summary>
	[JsonPropertyName("case")]
	public BuildCaseCaseInfo Case { get; init; }

	/// <summary>What the change does to the stored case.</summary>
	[JsonPropertyName("diff")]
	public DynamicCaseDiff Diff { get; init; }

	/// <summary>The running cases of the case schema.</summary>
	[JsonPropertyName("runningInstances")]
	public DynamicCaseRunningInstances RunningInstances { get; init; }

	/// <summary>The object's settings row when a first filter sets its filter column, or the rows a column change
	/// writes with the previous and the new columns; absent otherwise.</summary>
	[JsonPropertyName("settings")]
	public DynamicCaseSettings Settings { get; init; }

	/// <summary>Column change only: the cases it deactivates (or would, or that wait for the user's yes).</summary>
	[JsonPropertyName("deactivatedCases")]
	public List<DynamicCaseDeactivatedCase> DeactivatedCases { get; init; }

	/// <summary>Column change only: the object's other settings rows, which the change leaves as they are.</summary>
	[JsonPropertyName("otherRows")]
	public List<DynamicCaseSettingsRow> OtherRows { get; init; }

	/// <summary>The link row added for an inactive member that had none, which the case designer needs to open it;
	/// absent when it had one.</summary>
	[JsonPropertyName("linkRow")]
	public DynamicCaseSettings LinkRow { get; init; }

	/// <summary>What the caller owes after the call.</summary>
	[JsonPropertyName("obligations")]
	public DynamicCaseObligations Obligations { get; init; }

	/// <summary>What a failed restore left behind.</summary>
	[JsonPropertyName("leftovers")]
	public List<string> Leftovers { get; init; }

	/// <summary>What the caller should relay to the user.</summary>
	[JsonPropertyName("notes")]
	public List<string> Notes { get; init; }

	/// <summary>Caveats of the call.</summary>
	[JsonPropertyName("warnings")]
	public List<string> Warnings { get; init; }
}

#endregion

#region Result shape (describe-dynamic-case and modify-dynamic-case)

/// <summary>The result document of <c>describe-dynamic-case</c>.</summary>
public sealed class DescribeDynamicCaseResult {
	/// <summary>Whether the case or the object could be read.</summary>
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>A stable code for a refusal or a failure.</summary>
	[JsonPropertyName("errorCode")]
	public string ErrorCode { get; init; }

	/// <summary>The refusal or failure text.</summary>
	[JsonPropertyName("errorMessage")]
	public string ErrorMessage { get; init; }

	/// <summary>The case named, or every case of the object, each with its designer link.</summary>
	[JsonPropertyName("cases")]
	public List<DynamicCaseInfo> Cases { get; init; }

	/// <summary>The object's case settings rows.</summary>
	[JsonPropertyName("settings")]
	public List<DynamicCaseSettingsRow> Settings { get; init; }

	/// <summary>What the caller should relay to the user.</summary>
	[JsonPropertyName("notes")]
	public List<string> Notes { get; init; }

	/// <summary>Caveats of the call.</summary>
	[JsonPropertyName("warnings")]
	public List<string> Warnings { get; init; }
}

/// <summary>The result document of <c>modify-dynamic-case</c>.</summary>
public sealed class ModifyDynamicCaseResult {
	/// <summary>Whether the call succeeded; see <see cref="DynamicCaseModifyOutcomes.IsSuccess"/>.</summary>
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>One of <see cref="DynamicCaseModifyOutcomes"/>.</summary>
	[JsonPropertyName("outcome")]
	public string Outcome { get; init; }

	/// <summary>A stable code for a refusal or a failure.</summary>
	[JsonPropertyName("errorCode")]
	public string ErrorCode { get; init; }

	/// <summary>The refusal or failure text.</summary>
	[JsonPropertyName("errorMessage")]
	public string ErrorMessage { get; init; }

	/// <summary>The case after the change, or as it would be on a dry run, with its designer link.</summary>
	[JsonPropertyName("case")]
	public DynamicCaseInfo Case { get; init; }

	/// <summary>What the change does to the stored case.</summary>
	[JsonPropertyName("diff")]
	public DynamicCaseDiff Diff { get; init; }

	/// <summary>The running cases of the case schema.</summary>
	[JsonPropertyName("runningInstances")]
	public DynamicCaseRunningInstances RunningInstances { get; init; }

	/// <summary>The object's settings row when a first filter sets its filter column, or the rows a column change
	/// writes with the previous and the new columns; absent otherwise.</summary>
	[JsonPropertyName("settings")]
	public DynamicCaseSettings Settings { get; init; }

	/// <summary>Column change only: the cases it deactivates (or would, or that wait for the user's yes).</summary>
	[JsonPropertyName("deactivatedCases")]
	public List<DynamicCaseDeactivatedCase> DeactivatedCases { get; init; }

	/// <summary>Column change only: the object's other settings rows, which the change leaves as they are.</summary>
	[JsonPropertyName("otherRows")]
	public List<DynamicCaseSettingsRow> OtherRows { get; init; }

	/// <summary>The link row added for an inactive member that had none, which the case designer needs to open it;
	/// absent when it had one.</summary>
	[JsonPropertyName("linkRow")]
	public DynamicCaseSettings LinkRow { get; init; }

	/// <summary>What the caller owes after the call, per artifact.</summary>
	[JsonPropertyName("obligations")]
	public DynamicCaseObligations Obligations { get; init; }

	/// <summary>What a failed restore left behind.</summary>
	[JsonPropertyName("leftovers")]
	public List<string> Leftovers { get; init; }

	/// <summary>What the caller should relay to the user.</summary>
	[JsonPropertyName("notes")]
	public List<string> Notes { get; init; }

	/// <summary>Caveats of the call.</summary>
	[JsonPropertyName("warnings")]
	public List<string> Warnings { get; init; }
}

#endregion
