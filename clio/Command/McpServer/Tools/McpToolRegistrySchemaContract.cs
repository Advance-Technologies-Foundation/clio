using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Synthesizes a <see cref="ToolContractDefinition"/> for an uncurated MCP tool directly from the
/// REAL <see cref="McpServerTool"/> input schema that <c>clio-run</c> / <c>clio-run-destructive</c>
/// dispatch against, so the contract advertised by <c>get-tool-contract</c> matches the invokable
/// argument shape exactly (Codex review #1, PR #743 / story-mcp-lazy-schema-6).
/// </summary>
/// <remarks>
/// This replaces the lossy reflection-over-options-types fallback (<see cref="McpToolSchemaCatalog"/>)
/// for any tool present in <see cref="IMcpToolInvokerRegistry"/>. The reflection catalog dropped
/// single-scalar parameters (for example the lone <c>environmentName</c> of <c>stop-creatio</c>) and
/// emitted an empty property list; the registered tool's JSON schema carries them.
/// </remarks>
internal static class McpToolRegistrySchemaContract {
	private const string ObjectType = "object";

	/// <summary>
	/// The type reported for a member that accepts ANY JSON value, which the SDK emits with no schema
	/// keyword at all (a <see cref="JsonElement"/> argument, ENG-100153).
	/// </summary>
	internal const string AnyType = "any";

	private const string TypePropertyName = "type";
	private const string PropertiesPropertyName = "properties";
	private const string RequiredPropertyName = "required";
	private const string DescriptionPropertyName = "description";
	private const string EnvironmentNamePropertyName = "environment-name";
	private const string UriPropertyName = "uri";

	// The keywords that only annotate a schema; a schema made of nothing else constrains no value (IsUnconstrained).
	private static readonly HashSet<string> AnnotationKeywords =
		[DescriptionPropertyName, "default", "title", "examples", "readOnly", "writeOnly", "deprecated"];

	// reg-web-app is the one tool whose `environment-name` + `uri` pair is NOT a connection selector:
	// `uri` is the application BEING REGISTERED and `environment-name` is the key it is stored under, so
	// the two are conjunctive inputs, not alternatives. It is told apart from the genuine fallbacks by the
	// environment-REGISTRATION surface it alone advertises. Description text deliberately is not used as
	// the discriminator: get-related-page-addon, list-printables and the mobile-page-conversion-guide args
	// all carry custom `uri` wording and are genuine fallbacks (issue #965, PR #1396 review).
	private static readonly string[] EnvironmentRegistrationPropertyNames =
		["active-environment", "add-from-iis"];
	// Tools whose call needs at least one of several optional arguments, a rule the SDK-emitted schema cannot
	// express. The registry-derived contract states it as an any-of with one group per argument, so a caller
	// reading get-tool-contract learns the rule before the tool refuses the call.
	private static readonly Dictionary<string, IReadOnlyList<string>> AtLeastOneOfByTool = new(System.StringComparer.Ordinal) {
		[SetEntitySchemaPropertiesTool.SetEntitySchemaPropertiesToolName] = SetEntitySchemaPropertiesTool.SettablePropertyNames
	};

	private const string Note =
		"Auto-generated from the registered MCP tool input schema (the same schema clio-run dispatches against); no curated contract is available for this tool yet.";

	/// <summary>
	/// Tries to build a contract for <paramref name="toolName"/> from the tool's registered input schema.
	/// </summary>
	/// <param name="registry">The invoker registry holding the real, dispatchable tools.</param>
	/// <param name="toolName">The requested MCP tool name.</param>
	/// <param name="contract">The synthesized contract when the tool is registered; otherwise <c>null</c>.</param>
	/// <returns><c>true</c> when a registered tool matched and a contract was built; otherwise <c>false</c>.</returns>
	internal static bool TryBuild(
		IMcpToolInvokerRegistry registry,
		string toolName,
		out ToolContractDefinition contract) {
		contract = null;
		if (registry is null || !registry.TryGetTool(toolName, out McpServerTool tool) || tool is null) {
			return false;
		}

		string description = tool.ProtocolTool.Description ?? string.Empty;
		string fullDescription = string.IsNullOrWhiteSpace(description) ? Note : $"{description}\n\n{Note}";
		ToolInputSchemaContract inputSchema = WithAtLeastOneOf(toolName, BuildInputSchema(tool.ProtocolTool.InputSchema));

		contract = new ToolContractDefinition(
			toolName,
			fullDescription,
			inputSchema,
			BuildOutputContract(toolName),
			new ToolErrorContract([
				new ToolErrorCodeContract("tool-not-found", "Requested tool name is not registered by clio MCP."),
				new ToolErrorCodeContract("missing-required-parameter", "A required parameter is missing."),
				new ToolErrorCodeContract("invalid-parameter-type", "A parameter value type does not match the tool contract.")
			]),
			Aliases: [],
			Defaults: [],
			Examples: [],
			PreferredFlow: new ToolFlowHint(
				[ClioRunTool.ToolName, toolName],
				"Registry-derived contract for a hidden tool: dispatch by name through clio-run for both reads and writes."),
			FallbackFlow: [],
			Deprecations: []);
		return true;
	}

	/// <summary>
	/// Tries to read the tool's RAW registered description (the <c>[Description]</c> on the MCP tool method,
	/// surfaced as <c>ProtocolTool.Description</c>) WITHOUT the uncurated "Auto-generated … no curated
	/// contract yet" <see cref="Note"/> that <see cref="TryBuild"/> appends. The compact discovery index
	/// uses this so a one-line purpose reflects only what the tool DOES, never the absence of curation; the
	/// full named-contract path keeps the note via <see cref="TryBuild"/> (unchanged).
	/// </summary>
	/// <param name="registry">The invoker registry holding the real, dispatchable tools.</param>
	/// <param name="toolName">The requested MCP tool name.</param>
	/// <param name="description">
	/// The raw tool description (possibly empty when the tool declares none) when the tool is registered;
	/// otherwise empty.
	/// </param>
	/// <returns><c>true</c> when a registered tool matched (even with an empty description); otherwise <c>false</c>.</returns>
	internal static bool TryGetRawDescription(
		IMcpToolInvokerRegistry registry,
		string toolName,
		out string description) {
		description = string.Empty;
		if (registry is null || !registry.TryGetTool(toolName, out McpServerTool tool) || tool is null) {
			return false;
		}
		description = tool.ProtocolTool.Description ?? string.Empty;
		return true;
	}

	// The registry knows the dispatchable JSON schema but not the tool method's RETURN type, so the
	// output shape is taken from the reflection catalog keyed by the same tool name. Without it every
	// registry-derived contract advertised `success == false` as its failure signal, which a tool
	// returning CommandExecutionResult never emits — the agent was pointed at a field that never
	// appears while `exit-code` and `execution-log-messages` carried the real verdict.
	private static ToolOutputContract BuildOutputContract(string toolName) =>
		McpToolSchemaCatalog.TryGetOutputContract(toolName, out ToolOutputContract outputContract)
			? outputContract
			: new ToolOutputContract(
				"tool-native-response",
				SuccessField: null,
				FailureSignals: ["success == false"],
				Fields: []);

	private static ToolInputSchemaContract BuildInputSchema(JsonElement schema) {
		if (schema.ValueKind != JsonValueKind.Object) {
			return new ToolInputSchemaContract([], []);
		}

		JsonElement effective = UnwrapSingleArgsWrapper(schema);

		List<string> required = ReadRequired(effective);
		List<ToolContractField> properties = [];
		bool advertisesEnvironmentName = false;
		bool advertisesUri = false;
		bool registersEnvironments = false;
		if (effective.TryGetProperty(PropertiesPropertyName, out JsonElement propertiesElement) &&
			propertiesElement.ValueKind == JsonValueKind.Object) {
			foreach (JsonProperty property in propertiesElement.EnumerateObject()) {
				string name = property.Name;
				advertisesEnvironmentName |= name == EnvironmentNamePropertyName;
				advertisesUri |= name == UriPropertyName;
				registersEnvironments |= EnvironmentRegistrationPropertyNames.Contains(name);
				string type = ReadType(property.Value);
				string description = property.Value.ValueKind == JsonValueKind.Object &&
					property.Value.TryGetProperty(DescriptionPropertyName, out JsonElement descriptionElement) &&
					descriptionElement.ValueKind == JsonValueKind.String
						? descriptionElement.GetString() ?? string.Empty
						: string.Empty;
				properties.Add(new ToolContractField(name, type, description, ReadClosedItems(property.Value)));
			}
		}

		// A tool that advertises BOTH a registered environment-name AND the explicit uri fallback accepts
		// either one, and neither is unconditionally mandatory — which is exactly what an empty `required`
		// alone fails to say. Emit the SAME `any-of` the curated contracts carry so the derived contract
		// states the alternative instead of leaving the caller to guess it (issue #965). A tool that also
		// advertises the environment-REGISTRATION surface is excluded: there the two names are the record
		// being written, not a way of reaching an environment (see EnvironmentRegistrationPropertyNames).
		IReadOnlyList<IReadOnlyList<string>> anyOf =
			advertisesEnvironmentName && advertisesUri && !registersEnvironments
				? ToolContractCatalog.EnvironmentOrExplicitConnectionRequirements()
				: null;
		return new ToolInputSchemaContract(required, properties, anyOf);
	}

	// The item schema of an array whose items take no other keys. The schema of an open item is left out: it would tell
	// a caller nothing to hold an item to, and it would grow every contract that takes an array of objects.
	private static JsonElement? ReadClosedItems(JsonElement property) =>
		property.ValueKind == JsonValueKind.Object
		&& property.TryGetProperty("items", out JsonElement items)
		&& items.ValueKind == JsonValueKind.Object
		&& items.TryGetProperty("properties", out _)
		&& !items.TryGetProperty("$ref", out _)
		&& items.TryGetProperty("additionalProperties", out JsonElement additional)
		&& additional.ValueKind == JsonValueKind.False
			? items.Clone()
			: null;

	private static ToolInputSchemaContract WithAtLeastOneOf(string toolName, ToolInputSchemaContract inputSchema) =>
		WithAtLeastOneOf(toolName, inputSchema, AtLeastOneOfByTool);

	/// <summary>
	/// Adds the at-least-one-of rule <paramref name="rules"/> holds for <paramref name="toolName"/> as an any-of with one
	/// group per argument; returns <paramref name="inputSchema"/> unchanged for a tool without a rule.
	/// </summary>
	/// <exception cref="System.InvalidOperationException">The schema already carries an any-of.</exception>
	internal static ToolInputSchemaContract WithAtLeastOneOf(
		string toolName,
		ToolInputSchemaContract inputSchema,
		IReadOnlyDictionary<string, IReadOnlyList<string>> rules) {
		if (!rules.TryGetValue(toolName, out IReadOnlyList<string> names)) {
			return inputSchema;
		}
		// One any-of list is one disjunction; a second rule on the same tool (the connection alternative)
		// cannot be added to it without changing what both mean.
		if (inputSchema.AnyOf is not null) {
			throw new System.InvalidOperationException(
				$"'{toolName}' already has an any-of, so its at-least-one-of rule cannot be stated in the same list.");
		}
		return inputSchema with { AnyOf = [.. names.Select(name => (IReadOnlyList<string>)[name])] };
	}

	// clio tools that take a single complex args record are emitted by the SDK as a single top-level
	// `args` object property (mirrors ClioRunTool.BuildChildParams' wrapper unwrap). Descend into that
	// inner object so the contract lists the real inner parameters; scalar/multi-param tools (e.g.
	// stop-creatio's lone `environmentName`) keep their top-level properties.
	private static JsonElement UnwrapSingleArgsWrapper(JsonElement schema) {
		if (!schema.TryGetProperty(PropertiesPropertyName, out JsonElement properties) ||
			properties.ValueKind != JsonValueKind.Object) {
			return schema;
		}
		List<JsonProperty> topLevel = properties.EnumerateObject().ToList();
		if (topLevel.Count != 1) {
			return schema;
		}
		JsonElement inner = topLevel[0].Value;
		if (inner.ValueKind == JsonValueKind.Object &&
			IsObjectType(inner) &&
			inner.TryGetProperty(PropertiesPropertyName, out JsonElement innerProperties) &&
			innerProperties.ValueKind == JsonValueKind.Object) {
			return inner;
		}
		return schema;
	}

	private static bool IsObjectType(JsonElement element) =>
		element.TryGetProperty(TypePropertyName, out JsonElement typeElement) &&
		NormalizeType(typeElement) == ObjectType;

	/// <summary>
	/// The names in a schema's top-level <c>required</c> array, in order; empty when the array is absent. Shared
	/// with <c>McpToolErrorFilter.TryCreateMissingArgumentError</c>, which reads a tool's input schema by it.
	/// </summary>
	internal static List<string> ReadRequired(JsonElement schema) {
		List<string> required = [];
		if (schema.TryGetProperty(RequiredPropertyName, out JsonElement requiredElement) &&
			requiredElement.ValueKind == JsonValueKind.Array) {
			foreach (JsonElement item in requiredElement.EnumerateArray()) {
				if (item.ValueKind == JsonValueKind.String) {
					required.Add(item.GetString()!);
				}
			}
		}
		return required;
	}

	/// <summary>
	/// A schema property's JSON type in one word: its <c>type</c>, the first non-null one for a nullable
	/// <c>["string","null"]</c>, <c>any</c> for a schema that constrains nothing, and <c>object</c> for anything
	/// else without a <c>type</c>. Shared with <c>McpToolErrorFilter.TryCreateMissingArgumentError</c>.
	/// </summary>
	internal static string ReadType(JsonElement propertyValue) {
		if (IsUnconstrained(propertyValue)) {
			return AnyType;
		}
		if (propertyValue.ValueKind != JsonValueKind.Object ||
			!propertyValue.TryGetProperty(TypePropertyName, out JsonElement typeElement)) {
			return ObjectType;
		}
		return NormalizeType(typeElement);
	}

	// A schema that constrains nothing: the boolean `true` schema, or an object carrying only annotations.
	// The SDK emits a JsonElement member this way - `{"description":"..."}` - and reporting it as "object"
	// would tell a caller that the process-designer `operations` ARRAY is an object (ENG-100153). Anything with
	// a real keyword ($ref, anyOf, properties, ...) keeps the old "object" fallback.
	private static bool IsUnconstrained(JsonElement propertyValue) =>
		propertyValue.ValueKind == JsonValueKind.True
		|| (propertyValue.ValueKind == JsonValueKind.Object
			&& propertyValue.EnumerateObject().All(member => AnnotationKeywords.Contains(member.Name)));

	// JSON-schema `type` is either a scalar string ("string") or an array of candidates where the SDK
	// emits nullable shapes as ["string","null"]. Collapse to the first non-null concrete type.
	private static string NormalizeType(JsonElement typeElement) {
		if (typeElement.ValueKind == JsonValueKind.String) {
			return typeElement.GetString() ?? ObjectType;
		}
		if (typeElement.ValueKind == JsonValueKind.Array) {
			foreach (JsonElement candidate in typeElement.EnumerateArray()) {
				if (candidate.ValueKind == JsonValueKind.String) {
					string? value = candidate.GetString();
					if (!string.IsNullOrEmpty(value) && value != "null") {
						return value;
					}
				}
			}
		}
		return ObjectType;
	}
}
