using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.EntitySchemaDesigner;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// MCP tool that says which column type each text asks for, in the words the schema reads use, so a host can show it
/// before an entity-schema write and compare it with a later read. Read-only, offline and stateless.
/// </summary>
/// <remarks>
/// MCP-only. It owns no type table: the answer is <see cref="EntitySchemaDesignerSupport.TryResolveDataValueType"/>
/// (what the writes resolve with) followed by <see cref="EntitySchemaDesignerSupport.GetFriendlyTypeName"/> (what the
/// reads print).
/// </remarks>
[McpServerToolType]
public sealed class ResolveColumnTypesTool {

	internal const string ToolName = "resolve-column-types";

	/// <summary>Most type texts one call accepts.</summary>
	internal const int MaxTypes = 500;

	// Shared with the curated get-tool-contract entry, which is the text a caller of a long-tail tool reads.
	internal const string ToolDescription = "Resolves column type texts. "
		+ "For each text, as sent for a column type to create-entity-schema, create-lookup, update-entity-schema or "
		+ "modify-entity-schema-column, returns the type clio asks the server for, named as get-entity-schema-properties "
		+ "and get-entity-schema-column-properties name it when called with package-name; without it they report a "
		+ "\"File\" column as \"Binary\". "
		+ "It is not what the server stored: only reading the column back shows that. "
		+ "Some texts share one type: date and time -> DateTime; float and decimal -> decimal2, which reads back as \"Float\". "
		+ "The returned names are a contract: a rename is named in the release notes. "
		+ "Needs no environment and contacts no site.";

	private static readonly Dictionary<string, string> NoAliases = new(StringComparer.Ordinal);

	/// <summary>Resolves each requested text to the column type name the schema reads report.</summary>
	/// <param name="args">The type texts.</param>
	/// <returns>One entry per requested text, in request order, or the argument error.</returns>
	[McpServerTool(Name = ToolName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(
		Location = McpToolExecutionLocation.InProcess,
		Lifetime = McpToolExecutionLifetime.NotApplicable,
		OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.None,
		RequiresClientRequests = McpToolClientRequests.None,
		SharedFileResource = McpToolSharedFileResource.None)]
	[Description(ToolDescription)]
	public ResolveColumnTypesResponse Resolve(
		[Description("Parameters: types (required).")]
		[Required] ResolveColumnTypesArgs args) {
		string unknownArgument = McpToolArgumentSupport.BuildLegacyAliasError(
			args?.ExtensionData, NoAliases, ".", "Valid: types.");
		if (unknownArgument is not null) {
			return Failure(unknownArgument);
		}
		if (args?.Types is not { Length: > 0 } types) {
			return Failure("types is required and cannot be empty.");
		}
		if (types.Length > MaxTypes) {
			return Failure($"types takes at most {MaxTypes} entries per call; {types.Length} were sent.");
		}
		return new ResolveColumnTypesResponse(true, [.. types.Select(ResolveType)]);
	}

	private static ResolvedColumnType ResolveType(string requested) =>
		EntitySchemaDesignerSupport.TryResolveDataValueType(requested, out int dataValueType)
			? new ResolvedColumnType(requested, Type: EntitySchemaDesignerSupport.GetFriendlyTypeName(dataValueType))
			: new ResolvedColumnType(requested, Supported: false);

	private static ResolveColumnTypesResponse Failure(string error) => new(false, Error: error);
}

/// <summary>Arguments of <see cref="ResolveColumnTypesTool"/>.</summary>
/// <param name="Types">The column type texts to resolve.</param>
public sealed record ResolveColumnTypesArgs(
	[property: JsonPropertyName("types"), Required,
		Description("Column type texts, as a column payload would send them, for example [\"text50\", \"date\"]. A blank item is answered as unsupported.")]
	string[] Types) {

	/// <summary>Overflow bag for unknown JSON fields; a non-empty bag refuses the call.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement> ExtensionData { get; init; }
}

/// <summary>Answer of <see cref="ResolveColumnTypesTool"/>.</summary>
/// <param name="Success">Whether the texts were resolved; an unsupported text does not fail the call.</param>
/// <param name="ResolvedTypes">One entry per requested text, in request order; absent on failure.</param>
/// <param name="Error">The argument error; absent on success.</param>
public sealed record ResolveColumnTypesResponse(
	[property: JsonPropertyName("success")] bool Success,
	[property: JsonPropertyName("resolved-types"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	IReadOnlyList<ResolvedColumnType> ResolvedTypes = null,
	[property: JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Error = null);

/// <summary>What one requested text asks for.</summary>
/// <param name="Requested">The text exactly as sent; written even when it was null.</param>
/// <param name="Type">The type name the schema reads report; absent when the text is unsupported.</param>
/// <param name="Supported">False when clio accepts no such type; absent otherwise.</param>
public sealed record ResolvedColumnType(
	[property: JsonPropertyName("requested"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Requested,
	[property: JsonPropertyName("type"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string Type = null,
	[property: JsonPropertyName("supported"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	bool? Supported = null);
