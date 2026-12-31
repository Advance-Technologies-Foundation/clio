using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Clio.Command.ProcessPageUsages;

/// <summary>What to look for, and how far one call may go.</summary>
/// <param name="PageNames">Client schema names; a step that opens one of them matches.</param>
/// <param name="ObjectNames">Object names; a step that works with one of them matches.</param>
/// <param name="ElementTypes">Step types; when given, only steps of these types match.</param>
/// <param name="ContinueFrom">The <c>continue-from</c> of the previous reply, to go on where it ended.</param>
public sealed record ProcessPageUsageRequest(
	IReadOnlyList<string> PageNames = null,
	IReadOnlyList<string> ObjectNames = null,
	IReadOnlyList<string> ElementTypes = null,
	string ContinueFrom = null) {

	/// <summary>
	/// Whether to read only the versions that can start now: the active version of each process and case that is switched
	/// on. A schema the version list of the site has no row for is read too.
	/// </summary>
	public bool ActiveOnly { get; init; }

	/// <summary>
	/// How long the scan may go on, a page being read included; <see langword="null"/> for a scan to the end. The reads
	/// after it get <see cref="ProcessPageUsageFinder.LookupReserve"/> more.
	/// </summary>
	public TimeSpan? Budget { get; init; }

	/// <summary>
	/// Whether a reply is small enough for the caller; <see langword="null"/> when any size is. A reply that is not is
	/// ended at an earlier schema with a <c>continue-from</c>, so nothing is dropped.
	/// </summary>
	public Func<ProcessPageUsageResult, bool> Fits { get; init; }
}

/// <summary>The processes and cases that open a page or work with an object, and how much of the site was searched.</summary>
/// <param name="Success">Whether the search ran; <see langword="false"/> for a refusal.</param>
/// <param name="Error">Why the search was refused.</param>
/// <param name="Summary">What the reply does and does not prove, in one or two sentences.</param>
/// <param name="Complete">
/// Whether the scan reached the last schema. It says nothing about the schemas in <paramref name="UnreadableSchemas"/>,
/// nor, for a continued scan, about the ones before <c>continue-from</c>.
/// </param>
/// <param name="ContinueFrom">Send it back as <c>continue-from</c> to search the rest; absent when complete.</param>
/// <param name="SchemasSearched">Processes and cases this call covered, the unreadable ones included.</param>
/// <param name="SchemasTotal">Processes and cases the user can see, every version counted.</param>
/// <param name="StepTotals">How many steps <paramref name="Usages"/> has, by page type and by active version.</param>
/// <param name="Usages">The process and case versions with a matching step.</param>
/// <param name="UnreadableCount">How many schemas of this call could not be read, so may have such a step too.</param>
/// <param name="UnreadableSchemas">The schemas that could not be read.</param>
/// <param name="Notices">What the search does not cover, and what to know about the steps found.</param>
/// <param name="OutputFile">The file that has the whole reply when <paramref name="Usages"/> were left out of this one.</param>
public sealed record ProcessPageUsageResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("error")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Error = null,
	[property: JsonPropertyName("summary")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Summary = null,
	[property: JsonPropertyName("complete")] bool Complete = false,
	[property: JsonPropertyName("continue-from")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string ContinueFrom = null,
	[property: JsonPropertyName("schemas-searched")] int SchemasSearched = 0,
	[property: JsonPropertyName("schemas-total")] int SchemasTotal = 0,
	[property: JsonPropertyName("step-totals")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<ProcessPageStepTotal> StepTotals = null,
	[property: JsonPropertyName("usages")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<ProcessPageUsage> Usages = null,
	[property: JsonPropertyName("unreadable-count")] int UnreadableCount = 0,
	[property: JsonPropertyName("unreadable-schemas")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<UnreadableProcessSchema> UnreadableSchemas = null,
	[property: JsonPropertyName("notices")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<string> Notices = null,
	[property: JsonPropertyName("output-file")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string OutputFile = null);

/// <summary>The steps of one reply that have the same page type and stand in versions of the same state.</summary>
/// <param name="PageUiType"><c>classic</c>, <c>freedom</c> or <c>unknown</c>.</param>
/// <param name="ActiveVersion"><c>active</c>, <c>inactive</c> or <c>unknown</c>.</param>
/// <param name="Steps">The number of steps.</param>
/// <param name="Versions">
/// The number of process and case versions with such a step. A version with steps of two page types counts in both.
/// </param>
public sealed record ProcessPageStepTotal(
	[property: JsonPropertyName("page-ui-type")] string PageUiType,
	[property: JsonPropertyName("active-version")] string ActiveVersion,
	[property: JsonPropertyName("steps")] int Steps,
	[property: JsonPropertyName("versions")] int Versions);

/// <summary>One version of a process or a case with at least one matching step.</summary>
/// <remarks>
/// The MCP server leaves out null fields; <c>version</c>, <c>enabled</c> and <c>writable</c> stay, because their null means
/// "not known".
/// </remarks>
/// <param name="Kind"><c>process</c> or <c>case</c>.</param>
/// <param name="Code">The schema name; every version has its own.</param>
/// <param name="Caption">The caption, usually shared by the versions.</param>
/// <param name="UId">The schema UId.</param>
/// <param name="Version">The version number, or <see langword="null"/> when the version list has no row for it.</param>
/// <param name="ActiveVersion"><c>active</c>, <c>inactive</c>, or <c>unknown</c> when the version list has no row for it.</param>
/// <param name="Enabled">
/// Whether the process or case is switched on. The platform keeps one switch for all versions, so the active version of a
/// disabled process does not start. <see langword="null"/> when the version list has no row for it.
/// </param>
/// <param name="Package">The package the version is stored in.</param>
/// <param name="Writable">Whether the package accepts changes; <see langword="null"/> when that could not be checked.</param>
/// <param name="Steps">The matching steps.</param>
public sealed record ProcessPageUsage(
	[property: JsonPropertyName("kind")] string Kind,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("caption")] string Caption,
	[property: JsonPropertyName("uid")] Guid UId,
	[property: JsonPropertyName("version")] [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)]
	int? Version,
	[property: JsonPropertyName("active-version")] string ActiveVersion,
	[property: JsonPropertyName("enabled")] [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)]
	bool? Enabled,
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("writable")] [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)]
	bool? Writable,
	[property: JsonPropertyName("steps")] IReadOnlyList<ProcessPageStep> Steps);

/// <summary>One step that opens a page.</summary>
/// <param name="Name">The element name.</param>
/// <param name="UId">The element UId.</param>
/// <param name="Type">The step type, one of <see cref="ProcessPageStepType.Names"/>.</param>
/// <param name="Container"><c>process</c>, <c>event-sub-process</c> or <c>case-stage</c>.</param>
/// <param name="ContainerName">The event sub-process or stage name; absent for a step of the process itself.</param>
/// <param name="Match">
/// <c>exact</c>, or <c>possible</c> when the page or object is taken from a parameter or a formula, so only a run tells
/// what the step opens.
/// </param>
/// <param name="Page">The page name; absent when the step names none, takes it from a formula, or it no longer exists.</param>
/// <param name="PageUId">The page UId the step stores.</param>
/// <param name="PageUiType"><c>classic</c>, <c>freedom</c> or <c>unknown</c>.</param>
/// <param name="Object">The object name.</param>
/// <param name="ObjectUId">The object UId the step stores.</param>
/// <param name="PageTypeUId">The record type an Open edit page step stores.</param>
/// <param name="HasResultBranches">
/// Whether a branch of the process depends on this step: it selects a result or button of it, or its formula reads a
/// parameter of it.
/// </param>
public sealed record ProcessPageStep(
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("uid")] Guid UId,
	[property: JsonPropertyName("type")] string Type,
	[property: JsonPropertyName("container")] string Container,
	[property: JsonPropertyName("container-name")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string ContainerName,
	[property: JsonPropertyName("match")] string Match,
	[property: JsonPropertyName("page")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Page,
	[property: JsonPropertyName("page-uid")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	Guid? PageUId,
	[property: JsonPropertyName("page-ui-type")] string PageUiType,
	[property: JsonPropertyName("object")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Object,
	[property: JsonPropertyName("object-uid")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	Guid? ObjectUId,
	[property: JsonPropertyName("page-type-uid")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	Guid? PageTypeUId,
	[property: JsonPropertyName("has-result-branches")] bool HasResultBranches);

/// <summary>A process or case the search could not read, so it may have a matching step.</summary>
/// <param name="Kind"><c>process</c> or <c>case</c>.</param>
/// <param name="Code">The schema name.</param>
/// <param name="UId">The schema UId.</param>
/// <param name="Reason">Why it could not be read.</param>
public sealed record UnreadableProcessSchema(
	[property: JsonPropertyName("kind")] string Kind,
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("uid")] Guid UId,
	[property: JsonPropertyName("reason")] string Reason);
