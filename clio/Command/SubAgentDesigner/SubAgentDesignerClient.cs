using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Common;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// Thin client over <c>CopilotIntentSchemaDesignerService</c>, the service the Creatio.ai Sub-agent page uses. Every
/// answer is the designer's raw design schema.
/// </summary>
public interface ISubAgentDesignerClient {
	/// <summary>
	/// Asks the designer for a new, unsaved design schema. The call already writes the default operation rights of
	/// <paramref name="schemaUId"/>, so everything that can refuse the create must run before it.
	/// </summary>
	/// <param name="packageUId">The package that receives the Sub-agent.</param>
	/// <param name="schemaUId">The UId of the new Sub-agent.</param>
	/// <param name="cultures">The cultures the captions are returned in.</param>
	/// <returns>The design schema with the designer's defaults.</returns>
	/// <exception cref="InvalidOperationException">The designer refused; the message is redacted.</exception>
	JsonObject CreateNewSchema(Guid packageUId, Guid schemaUId, IReadOnlyList<string> cultures);

	/// <summary>
	/// Reads a Sub-agent with its whole hierarchy. For a Sub-agent in a Creatio-maintained package the designer answers
	/// a new, unsaved replacement in its current design package and writes default rights for that new UId.
	/// </summary>
	/// <param name="schemaUId">The Sub-agent UId.</param>
	/// <param name="cultures">The cultures the captions are returned in.</param>
	/// <returns>The design schema.</returns>
	/// <exception cref="InvalidOperationException">The designer refused; the message is redacted.</exception>
	JsonObject GetSchema(Guid schemaUId, IReadOnlyList<string> cultures);

	/// <summary>Saves a whole design schema: every member left out is cleared, not kept.</summary>
	/// <param name="schema">The complete design schema.</param>
	/// <exception cref="InvalidOperationException">The designer refused; the message is redacted.</exception>
	void SaveSchema(JsonObject schema);

	/// <summary>Reads the Sub-agent list the Call Creatio.ai element offers.</summary>
	/// <returns>The listed Sub-agents, or the designer's redacted error when the list cannot be built.</returns>
	SubAgentListAnswer GetActiveApiSchemas();

}

/// <summary>The Sub-agent list the element offers, or why it cannot be read.</summary>
/// <param name="Success">Whether the designer built the list.</param>
/// <param name="Error">The designer's redacted message when it did not.</param>
/// <param name="UIds">The listed Sub-agent UIds.</param>
public sealed record SubAgentListAnswer(bool Success, string Error, IReadOnlyCollection<Guid> UIds);

/// <inheritdoc cref="ISubAgentDesignerClient"/>
public sealed class SubAgentDesignerClient(IApplicationClient applicationClient, IServiceUrlBuilder urlBuilder)
	: CreatioServiceClient(applicationClient, urlBuilder), ISubAgentDesignerClient {

	/// <summary>A save can take far longer than a lookup on a loaded stand; one attempt, because a save is not repeated.</summary>
	private static readonly CreatioRequestOptions RequestOptions = new() { TimeOut = 300_000, MaxAttempts = 1 };

	/// <inheritdoc />
	public JsonObject CreateNewSchema(Guid packageUId, Guid schemaUId, IReadOnlyList<string> cultures) =>
		SchemaOf(Post(ServiceUrlBuilder.KnownRoute.CopilotIntentCreateNewSchema, new JsonObject {
			["packageUId"] = packageUId.ToString(),
			["schemaUId"] = schemaUId.ToString(),
			["extendParent"] = false,
			["cultures"] = Cultures(cultures)
		}, "create the Sub-agent"), "create the Sub-agent");

	/// <inheritdoc />
	public JsonObject GetSchema(Guid schemaUId, IReadOnlyList<string> cultures) =>
		SchemaOf(Post(ServiceUrlBuilder.KnownRoute.CopilotIntentGetSchema, new JsonObject {
			["schemaUId"] = schemaUId.ToString(),
			["useFullHierarchy"] = true,
			["cultures"] = Cultures(cultures)
		}, "read the Sub-agent"), "read the Sub-agent");

	/// <inheritdoc />
	public void SaveSchema(JsonObject schema) =>
		Post(ServiceUrlBuilder.KnownRoute.CopilotIntentSaveSchema, schema, "save the Sub-agent");

	/// <inheritdoc />
	public SubAgentListAnswer GetActiveApiSchemas() {
		JsonObject answer = PostAndDeserialize<JsonObject>(ServiceUrlBuilder.KnownRoute.CopilotIntentGetActiveApiSchemas,
			new JsonObject(), RequestOptions);
		if (!Succeeded(answer)) {
			return new SubAgentListAnswer(false, ErrorOf(answer), []);
		}
		List<Guid> uIds = (answer?["copilotSchemas"] as JsonArray ?? [])
			.OfType<JsonObject>()
			.Select(item => Guid.TryParse(item["uId"]?.ToString(), out Guid uId) ? uId : Guid.Empty)
			.Where(uId => uId != Guid.Empty)
			.ToList();
		return new SubAgentListAnswer(true, null, uIds);
	}

	private JsonObject Post(ServiceUrlBuilder.KnownRoute route, JsonObject body, string action) {
		JsonObject answer = PostAndDeserialize<JsonObject>(route, body, RequestOptions);
		if (!Succeeded(answer)) {
			string error = ErrorOf(answer);
			throw new InvalidOperationException(error is null
				? $"The platform refused to {action}."
				: $"The platform refused to {action}: {error}");
		}
		return answer;
	}

	private static JsonObject SchemaOf(JsonObject answer, string action) =>
		answer["schema"] as JsonObject
		?? throw new InvalidOperationException($"The platform did not {action}: it returned no schema.");

	private static bool Succeeded(JsonObject answer) =>
		answer?["success"] is JsonValue success && success.TryGetValue(out bool value) && value;

	/// <summary>The designer's message without its stack trace, redacted: it can echo request values.</summary>
	private static string ErrorOf(JsonObject answer) {
		string message = answer?["errorInfo"]?["message"]?.ToString();
		if (string.IsNullOrWhiteSpace(message)) {
			message = answer?["message"]?.ToString();
		}
		return string.IsNullOrWhiteSpace(message) ? null : SensitiveErrorTextRedactor.Redact(message);
	}

	private static JsonArray Cultures(IReadOnlyList<string> cultures) =>
		new([.. (cultures ?? []).Select(culture => (JsonNode)JsonValue.Create(culture))]);
}
