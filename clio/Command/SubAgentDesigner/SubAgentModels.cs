using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.McpServer.Tools;

namespace Clio.Command.SubAgentDesigner;

/// <summary>One input or output of a Sub-agent as a request gives it.</summary>
public sealed record SubAgentParameterArg(
	[property: JsonPropertyName("name")]
	[property: Description("Parameter code: a letter, then letters, digits or _. Unique among all inputs and outputs, ignoring case")]
	string Name,

	[property: JsonPropertyName("type")]
	[property: Description("Data type: Date, Time, DateTime, Guid, Boolean, LongText (500), MaxSizeText (unlimited), Integer, Float2, Money, or CompositeObjectList (inputs only). Required for a new parameter; omitted on modify keeps the stored type. A bare 'Text' is refused as ambiguous")]
	string Type = null,

	[property: JsonPropertyName("caption")]
	[property: Description("Title in the culture given; defaults to the name for a new parameter, kept for an existing one")]
	string Caption = null,

	[property: JsonPropertyName("description")]
	[property: Description("What the parameter holds; the model reads it. Kept for an existing parameter when omitted")]
	string Description = null) {
	/// <summary>Gets the arguments the contract does not define; they are refused, not ignored.</summary>
	[JsonExtensionData] public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>Arguments of <c>create-sub-agent</c>.</summary>
public sealed record CreateSubAgentArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("package-name")]
	[property: Description("Existing writable package that receives the Sub-agent, e.g. Custom. A read-only package (Creatio's or another vendor's) is refused")]
	[property: Required]
	string PackageName,

	[property: JsonPropertyName("code")]
	[property: Description("Sub-agent code with the environment's schema-name prefix, e.g. UsrAddressSplitter. Must not be used by any schema, in any package")]
	[property: Required]
	string Code,

	[property: JsonPropertyName("caption")]
	[property: Description("Title shown in the Sub-agent list and the Call Creatio.ai element. Must be unique among Workflows Sub-agents that are Active or In development")]
	[property: Required]
	string Caption,

	[property: JsonPropertyName("prompt")]
	[property: Description("The instructions the model follows; reference an input as [#Name#]")]
	[property: Required]
	string Prompt,

	[property: JsonPropertyName("description")]
	[property: Description("What the Sub-agent does: the model reads it to decide when the Sub-agent applies, so describe the task fully")]
	[property: Required]
	string Description,

	[property: JsonPropertyName("status")]
	[property: Description("Active (default), InDevelopment or Deactivated")]
	string Status = null,

	[property: JsonPropertyName("inputs")]
	[property: Description("Inputs [{name, type, caption?, description?}]")]
	IReadOnlyList<SubAgentParameterArg> Inputs = null,

	[property: JsonPropertyName("outputs")]
	[property: Description("Outputs [{name, type, caption?, description?}]; never a collection")]
	IReadOnlyList<SubAgentParameterArg> Outputs = null,

	[property: JsonPropertyName("culture")]
	[property: Description("Culture the captions are written in: an active culture of the environment; default en-US")]
	string Culture = null) {
	/// <summary>Gets the arguments the contract does not define; they are refused, not ignored.</summary>
	[JsonExtensionData] public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>Arguments of <c>modify-sub-agent</c>.</summary>
public sealed record ModifySubAgentArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("code")]
	[property: Description("Code of an existing Workflows Sub-agent")]
	[property: Required]
	string Code,

	[property: JsonPropertyName("package-name")]
	[property: Description("Only for a Sub-agent in a read-only package (Creatio's or another vendor's): the writable package that receives its replacement (an existing replacement there is updated). A Sub-agent in a writable package stays in its own package")]
	string PackageName = null,

	[property: JsonPropertyName("caption")]
	[property: Description("New title in the culture given")]
	string Caption = null,

	[property: JsonPropertyName("prompt")]
	[property: Description("The whole new prompt, replacing the stored one (read it with get-sub-agent); empty is refused")]
	string Prompt = null,

	[property: JsonPropertyName("description")]
	[property: Description("New description; empty is refused")]
	string Description = null,

	[property: JsonPropertyName("status")]
	[property: Description("Active, InDevelopment or Deactivated")]
	string Status = null,

	[property: JsonPropertyName("inputs")]
	[property: Description("The complete new list of inputs: a stored input not listed is removed, [] removes all, omitted keeps them. A listed input without type keeps its stored type")]
	IReadOnlyList<SubAgentParameterArg> Inputs = null,

	[property: JsonPropertyName("outputs")]
	[property: Description("The complete new list of outputs, by the same rules as inputs")]
	IReadOnlyList<SubAgentParameterArg> Outputs = null,

	[property: JsonPropertyName("culture")]
	[property: Description("Culture the captions are written in: an active culture of the environment; default en-US")]
	string Culture = null) {
	/// <summary>Gets the arguments the contract does not define; they are refused, not ignored.</summary>
	[JsonExtensionData] public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>The answer of <c>create-sub-agent</c> and <c>modify-sub-agent</c>.</summary>
public sealed record SubAgentResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("error")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Error = null,
	[property: JsonPropertyName("sub-agent")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	SubAgentView SubAgent = null,
	[property: JsonPropertyName("replacement")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	SubAgentReplacement Replacement = null,
	[property: JsonPropertyName("callers")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<SubAgentCaller> Callers = null,
	[property: JsonPropertyName("notices")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<string> Notices = null);

/// <summary>A Sub-agent as it reads back after the save.</summary>
public sealed record SubAgentView(
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("uid")] string UId,
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("caption")] string Caption,
	[property: JsonPropertyName("status")] string Status,
	[property: JsonPropertyName("mode")] string Mode,
	[property: JsonPropertyName("inputs")] IReadOnlyList<SubAgentParameterView> Inputs,
	[property: JsonPropertyName("outputs")] IReadOnlyList<SubAgentParameterView> Outputs);

/// <summary>One parameter as it reads back.</summary>
public sealed record SubAgentParameterView(
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("type")] string Type,
	[property: JsonPropertyName("caption")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Caption = null,
	[property: JsonPropertyName("description")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Description = null);

/// <summary>
/// The replacement a change of a product Sub-agent saved, as the Sub-agent page saves one: a diff in a writable
/// package that every caller of the product Sub-agent now runs.
/// </summary>
/// <param name="UId">The replacement's UId.</param>
/// <param name="Package">The writable package that holds it.</param>
/// <param name="UpdatedInPlace">Whether an existing replacement in that package was updated rather than created.</param>
/// <param name="Dependency">
/// The packages the save made the replacement's package depend on, as read before and after it: the product package,
/// or the package of a replacement already there; <see langword="null"/> when none was added or they could not be read.
/// </param>
public sealed record SubAgentReplacement(
	[property: JsonPropertyName("uid")] string UId,
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("updated-in-place")] bool UpdatedInPlace,
	[property: JsonPropertyName("dependency")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Dependency);

/// <summary>One process version whose Call Creatio.ai elements call the Sub-agent.</summary>
public sealed record SubAgentCaller(
	[property: JsonPropertyName("process")] string Process,
	[property: JsonPropertyName("caption")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Caption,
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("version")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	int? Version,
	[property: JsonPropertyName("active")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	bool? Active,
	[property: JsonPropertyName("writable")] bool Writable,
	[property: JsonPropertyName("elements")] IReadOnlyList<string> Elements);

/// <summary>Arguments of <c>get-sub-agent</c>: a code reads one Sub-agent, no code lists them.</summary>
public sealed record GetSubAgentArgs(
	[property: JsonPropertyName("environment-name")]
	[property: Description(McpToolDescriptions.EnvironmentName)]
	[property: Required]
	string EnvironmentName,

	[property: JsonPropertyName("code")]
	[property: Description("Code of a Workflows Sub-agent: returns it whole, its prompt and parameters included. Omit it to list Sub-agents")]
	string Code = null,

	[property: JsonPropertyName("search")]
	[property: Description("List only: text the code or a caption, in any culture, contains (case ignored)")]
	string Search = null,

	[property: JsonPropertyName("package-name")]
	[property: Description("List only: Sub-agents in this package or replaced in it")]
	string PackageName = null,

	[property: JsonPropertyName("status")]
	[property: Description("List only: Active, InDevelopment or Deactivated")]
	string Status = null) {
	/// <summary>Gets the arguments the contract does not define; they are refused, not ignored.</summary>
	[JsonExtensionData] public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>The answer of <c>get-sub-agent</c>.</summary>
public sealed record SubAgentReadResult(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("error")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Error = null,
	[property: JsonPropertyName("sub-agent")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	SubAgentDetails SubAgent = null,
	[property: JsonPropertyName("sub-agents")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<SubAgentSummary> SubAgents = null,
	[property: JsonPropertyName("notices")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<string> Notices = null,
	[property: JsonPropertyName("callers")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<SubAgentCaller> Callers = null);

/// <summary>One Sub-agent with the values in effect: what <c>modify-sub-agent</c> merges into.</summary>
/// <param name="Code">The code.</param>
/// <param name="UId">The UId of the Sub-agent (the product one when it is replaced).</param>
/// <param name="Package">The package that holds it.</param>
/// <param name="Writable">Whether it changes in its own package; otherwise a change needs <c>package-name</c>.</param>
/// <param name="Caption">The caption in effect.</param>
/// <param name="Status">Active, InDevelopment or Deactivated.</param>
/// <param name="Mode">Always Workflows.</param>
/// <param name="Description">The description the model reads.</param>
/// <param name="Prompt">The prompt in effect.</param>
/// <param name="Inputs">The inputs with type, caption and description.</param>
/// <param name="Outputs">The outputs with type, caption and description.</param>
/// <param name="Replacements">The replacements of a product Sub-agent, by package.</param>
public sealed record SubAgentDetails(
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("uid")] string UId,
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("writable")] bool Writable,
	[property: JsonPropertyName("caption")] string Caption,
	[property: JsonPropertyName("status")] string Status,
	[property: JsonPropertyName("mode")] string Mode,
	[property: JsonPropertyName("description")] string Description,
	[property: JsonPropertyName("prompt")] string Prompt,
	[property: JsonPropertyName("inputs")] IReadOnlyList<SubAgentParameterView> Inputs,
	[property: JsonPropertyName("outputs")] IReadOnlyList<SubAgentParameterView> Outputs,
	[property: JsonPropertyName("replacements")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<SubAgentPackageRef> Replacements = null);

/// <summary>One Sub-agent in a list: enough to choose it, without the prompt; parameters by name and type only.</summary>
public sealed record SubAgentSummary(
	[property: JsonPropertyName("code")] string Code,
	[property: JsonPropertyName("caption")] string Caption,
	[property: JsonPropertyName("status")] string Status,
	[property: JsonPropertyName("package")] string Package,
	[property: JsonPropertyName("writable")] bool Writable,
	[property: JsonPropertyName("description")] string Description,
	[property: JsonPropertyName("replaced-in")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<string> ReplacedIn = null,
	[property: JsonPropertyName("inputs")] IReadOnlyList<SubAgentParameterView> Inputs = null,
	[property: JsonPropertyName("outputs")] IReadOnlyList<SubAgentParameterView> Outputs = null);

/// <summary>A replacement of a product Sub-agent.</summary>
public sealed record SubAgentPackageRef(
	[property: JsonPropertyName("uid")] string UId,
	[property: JsonPropertyName("package")] string Package);
