using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Clio.Common;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// The design schema of a Sub-agent as the designer service exchanges it: its keys, the view an answer shows of it,
/// and the redacted text of a failed designer call. <see cref="SubAgentDesigner"/> and
/// <see cref="SubAgentSaveFollowUp"/> share it.
/// </summary>
internal static class SubAgentDesignSchema {

	/// <summary>The designer's Where to use: <c>API</c> is Workflows; anything else is Prompt agents (Chat).</summary>
	internal const string WorkflowsDesignerMode = "API";

	// Keys of the design schema, also the names the requests use for the same fields.
	internal const string CaptionKey = "caption";
	internal const string PromptKey = "prompt";
	internal const string DescriptionKey = "description";
	internal const string InputParametersKey = "inputParameters";
	internal const string OutputParametersKey = "outputParameters";
	internal const string CultureNameKey = "cultureName";

	/// <summary>The JSON structure a Sub-agent answers with instead of outputs; empty when it answers with outputs.</summary>
	internal const string ResponseFormatJsonSchemaKey = "responseFormatJsonSchema";

	/// <summary>The Sub-agent a design schema describes, captions in the culture given.</summary>
	internal static SubAgentView ViewOf(JsonObject schema, string culture) {
		string mode = schema["mode"]?.ToString();
		return new SubAgentView(schema["name"]?.ToString(), schema["uId"]?.ToString(),
			schema["package"]?["name"]?.ToString(), CaptionIn(schema[CaptionKey], culture), schema["status"]?.ToString(),
			string.Equals(mode, WorkflowsDesignerMode, StringComparison.Ordinal) ? "Workflows" : $"Prompt agents ({mode})",
			ParameterViews(schema[InputParametersKey], culture), ParameterViews(schema[OutputParametersKey], culture));
	}

	/// <summary>The JSON objects of an array node; none when the node is not an array.</summary>
	internal static List<JsonObject> Items(JsonNode node) => (node as JsonArray ?? []).OfType<JsonObject>().ToList();

	/// <summary>An exception's message, redacted: a transport error can carry the request URL.</summary>
	internal static string Message(Exception exception) =>
		SensitiveErrorTextRedactor.Redact(exception.Message).TrimEnd('.');

	private static List<SubAgentParameterView> ParameterViews(JsonNode parameters, string culture) =>
		Items(parameters).Select(item => new SubAgentParameterView(item["name"]?.ToString(),
			SubAgentDataTypes.NameOf(item["dataValueTypeUId"]?.ToString()), CaptionIn(item[CaptionKey], culture)))
			.ToList();

	private static string CaptionIn(JsonNode captions, string culture) {
		List<JsonObject> items = Items(captions);
		JsonObject match = items.FirstOrDefault(item =>
			string.Equals(item[CultureNameKey]?.ToString(), culture, StringComparison.OrdinalIgnoreCase))
			?? items.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item["value"]?.ToString()));
		return match?["value"]?.ToString();
	}
}
