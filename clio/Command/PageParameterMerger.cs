namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Clio.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>One page parameter requested through the <c>page-parameters</c> argument.</summary>
/// <param name="Name">The parameter name; a page binding addresses it as <c>PageParameters.&lt;Name&gt;</c>.</param>
/// <param name="DataValueType">The Creatio data value type code.</param>
/// <param name="EntitySchemaName">The object a <c>Lookup</c> parameter points at; <c>null</c> for every other type.</param>
/// <param name="Caption">The caption, or <c>null</c> when the caller did not pass one.</param>
/// <param name="Required">Whether the parameter is required, or <c>null</c> when the caller did not say.</param>
internal sealed record PageParameterSpec(
	string Name,
	int DataValueType,
	string EntitySchemaName,
	string Caption,
	bool? Required);

/// <summary>The outcome of merging the requested parameters into a page schema.</summary>
/// <param name="Added">The parameters the schema did not have.</param>
/// <param name="Updated">The parameters whose caption or required flag changed.</param>
/// <param name="Error">Why the merge was refused, or <c>null</c> when it was applied.</param>
internal sealed record PageParameterMergeResult(
	IReadOnlyList<string> Added,
	IReadOnlyList<string> Updated,
	string Error) {

	/// <summary>The outcome of a call that requested no parameters.</summary>
	internal static readonly PageParameterMergeResult Empty = new([], [], null);
}

/// <summary>
/// Parses and applies the <c>page-parameters</c> argument of <c>update-page</c>: adds parameters to the schema's
/// <c>parameters</c> and changes the caption or required flag of its own ones. A parameter the argument does not name
/// is left as it is, and nothing is ever removed.
/// </summary>
internal static class PageParameterMerger {

	/// <summary>The system data source page parameters are bound through; every page has it at run time.</summary>
	internal const string DataSourceName = "PageParameters";

	/// <summary>The canonical error for a malformed <c>page-parameters</c> payload.</summary>
	internal const string InvalidPayloadError =
		"page-parameters must be a JSON array of {name, type, entitySchemaName?, caption?, required?} objects, for "
		+ "example [{\"name\":\"UsrOwner\",\"type\":\"Lookup\",\"entitySchemaName\":\"Contact\"}]";

	private const string LookupTypeName = "Lookup";
	private const string NameKey = "name";
	private const string TypeKey = "type";
	private const string EntitySchemaNameKey = "entitySchemaName";
	private const string CaptionKey = "caption";
	private const string RequiredKey = "required";
	private const string UIdKey = "uId";
	private const string ParentSchemaUIdKey = "parentSchemaUId";
	private const string LookupKey = "lookup";

	// The types the Freedom UI page designer offers for a new page parameter, plus the text and number variants of them.
	private static readonly string[] SupportedTypeNames = [
		"Text", "ShortText", "MediumText", "LongText", "MaxSizeText", "RichText", "PhoneText", "EmailText", "WebText",
		"Integer", "Float0", "Float1", "Float2", "Float3", "Float4", "Float8", "Money",
		"Date", "Time", "DateTime", "Boolean", "Guid", LookupTypeName
	];

	private static readonly HashSet<string> KnownKeys =
		new([NameKey, TypeKey, EntitySchemaNameKey, CaptionKey, RequiredKey], StringComparer.Ordinal);

	private static readonly Regex NamePattern =
		new("^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	/// <summary>Parses the <c>page-parameters</c> argument without touching the network.</summary>
	/// <param name="payload">The JSON array, or <c>null</c>/blank for no parameters.</param>
	/// <param name="parameters">The requested parameters in request order; empty when there are none.</param>
	/// <param name="error">Why the payload is refused; <c>null</c> when it is absent or well-formed.</param>
	/// <returns><c>true</c> when the payload is absent or well-formed.</returns>
	internal static bool TryParse(string payload, out IReadOnlyList<PageParameterSpec> parameters, out string error) {
		parameters = [];
		error = null;
		if (string.IsNullOrWhiteSpace(payload)) {
			return true;
		}
		JArray items;
		try {
			items = JToken.Parse(payload) as JArray;
		} catch (JsonException) {
			items = null;
		}
		if (items is null) {
			error = InvalidPayloadError;
			return false;
		}
		var result = new List<PageParameterSpec>();
		foreach (JToken item in items) {
			if (!TryParseItem(item, out PageParameterSpec parameter, out error)) {
				return false;
			}
			if (result.Any(other => NamesMatch(other.Name, parameter.Name))) {
				error = $"page-parameters names '{parameter.Name}' twice.";
				return false;
			}
			result.Add(parameter);
		}
		parameters = result;
		return true;
	}

	/// <summary>
	/// Merges <paramref name="requested"/> into the <c>parameters</c> of <paramref name="schema"/>. Refuses, leaving
	/// the schema untouched, a different type or object for an existing parameter (a process step that shows the page
	/// would drop the value mapped to it), a name that differs from an existing one only in case (a binding to it would
	/// resolve to nothing) and any change of an inherited one.
	/// </summary>
	/// <param name="schema">The schema DTO about to be saved.</param>
	/// <param name="requested">The requested parameters.</param>
	/// <param name="inherited">The parameters declared by the page's parent schemas.</param>
	/// <param name="resolveEntityUId">Resolves an object name to its schema UId, or to the error that prevented it.</param>
	/// <returns>What changed, or the refusal.</returns>
	internal static PageParameterMergeResult Apply(JObject schema, IReadOnlyCollection<PageParameterSpec> requested,
		IReadOnlyCollection<JObject> inherited, Func<string, (string uId, string error)> resolveEntityUId) {
		if (requested.Count == 0) {
			return PageParameterMergeResult.Empty;
		}
		string schemaUId = schema[UIdKey]?.ToString();
		JArray merged = schema["parameters"]?.DeepClone() as JArray ?? [];
		var added = new List<string>();
		var updated = new List<string>();
		foreach (PageParameterSpec parameter in requested) {
			string entityUId = Guid.Empty.ToString();
			if (parameter.EntitySchemaName is not null) {
				(entityUId, string error) = resolveEntityUId(parameter.EntitySchemaName);
				if (error is not null) {
					return Refuse(parameter.Name, error);
				}
			}
			JObject existing = Find(merged.OfType<JObject>().Concat(inherited), parameter.Name);
			if (existing is null) {
				merged.Add(Create(parameter, schemaUId, entityUId));
				added.Add(parameter.Name);
				continue;
			}
			string existingName = existing[NameKey]?.ToString();
			if (!string.Equals(existingName, parameter.Name, StringComparison.Ordinal)) {
				return Refuse(parameter.Name, $"the page already has the parameter '{existingName}', and a binding must "
					+ "spell the name the same way. Use that spelling, or another name");
			}
			if (!HasSameType(existing, parameter, entityUId)) {
				return Refuse(parameter.Name, "the page already has a parameter with this name and another type or "
					+ "object, and process steps that show the page would lose the value mapped to it. Use another name");
			}
			if (!HasChanges(existing, parameter)) {
				continue;
			}
			if (!merged.Contains(existing) || !UIdsMatch(existing[ParentSchemaUIdKey]?.ToString(), schemaUId)) {
				return Refuse(parameter.Name, "it is inherited from a parent page; change it there");
			}
			ApplyChanges(existing, parameter);
			updated.Add(parameter.Name);
		}
		schema["parameters"] = merged;
		return new PageParameterMergeResult(added, updated, null);
	}

	/// <summary>
	/// Finds the page parameters the body's view model binds, each once. Looks at every <c>path</c> value and not at the
	/// operations around it: the value names its parameter the same way in every shape an attribute can be written in.
	/// </summary>
	/// <param name="body">The web page body.</param>
	/// <returns>The names in body order.</returns>
	/// <exception cref="InvalidOperationException">A section of the body cannot be parsed.</exception>
	internal static IReadOnlyList<string> FindBoundNames(string body) {
		PageParsedSchemaBody parsed = PageSchemaBodyParser.ParseBody(body);
		return new[] { parsed.ViewModelConfig, parsed.ViewModelConfigDiff }
			.OfType<JContainer>()
			.SelectMany(section => section.DescendantsAndSelf().OfType<JProperty>())
			.Where(property => property.Name == "path" && property.Value.Type == JTokenType.String)
			.Select(property => property.Value.ToString().Split('.'))
			.Where(path => path.Length > 1 && path[0] == DataSourceName)
			.Select(path => path[1])
			.Distinct(StringComparer.Ordinal)
			.ToList();
	}

	/// <summary>
	/// Builds the warning for attributes bound to a parameter the page does not have: the binding resolves to nothing.
	/// </summary>
	/// <param name="bound">The parameter names the body binds, from <see cref="FindBoundNames"/>.</param>
	/// <param name="declared">Every parameter of the page, its own and the inherited ones.</param>
	/// <returns>The warning, or <c>null</c> when every binding has its parameter.</returns>
	internal static string DescribeUndeclared(IReadOnlyCollection<string> bound, IEnumerable<JObject> declared) {
		var names = declared.Select(parameter => parameter[NameKey]?.ToString()).ToHashSet(StringComparer.Ordinal);
		List<string> missing = bound.Where(name => !names.Contains(name)).ToList();
		return missing.Count == 0
			? null
			: $"The body binds attributes to page parameters the page does not have: {string.Join(", ", missing)}. "
				+ "These bindings resolve to nothing. Add the parameters with page-parameters, or fix the names.";
	}

	private static bool TryParseItem(JToken item, out PageParameterSpec parameter, out string error) {
		parameter = null;
		error = InvalidPayloadError;
		if (item is not JObject entry
			|| !TryReadString(entry, NameKey, out string name) || name is null
			|| !TryReadString(entry, TypeKey, out string typeName) || typeName is null
			|| !TryReadString(entry, EntitySchemaNameKey, out string entitySchemaName)
			|| !TryReadString(entry, CaptionKey, out string caption)
			|| entry[RequiredKey] is { Type: not JTokenType.Boolean and not JTokenType.Null }) {
			return false;
		}
		string unknownKey = entry.Properties().Select(property => property.Name).FirstOrDefault(key => !KnownKeys.Contains(key));
		if (unknownKey is not null) {
			error = $"page-parameters entry '{name}' has an unknown field '{unknownKey}'. {InvalidPayloadError}";
			return false;
		}
		if (!NamePattern.IsMatch(name)) {
			error = $"page-parameters name '{name}' must start with a letter and hold only letters, digits and underscores.";
			return false;
		}
		string supportedType = SupportedTypeNames.FirstOrDefault(type => NamesMatch(type, typeName));
		if (supportedType is null) {
			error = $"page-parameters type '{typeName}' of '{name}' is not supported. Use one of: "
				+ string.Join(", ", SupportedTypeNames) + ".";
			return false;
		}
		if (supportedType == LookupTypeName != entitySchemaName is not null) {
			error = $"page-parameters entry '{name}': entitySchemaName is required for type Lookup and not allowed for other types.";
			return false;
		}
		error = null;
		parameter = new PageParameterSpec(name, CreatioDataValueType.GetCode(supportedType)!.Value, entitySchemaName,
			caption, entry[RequiredKey]?.Value<bool?>());
		return true;
	}

	private static bool TryReadString(JObject entry, string key, out string value) {
		JToken token = entry[key];
		value = token?.Type == JTokenType.String ? token.ToString().Trim() : null;
		return token is null or { Type: JTokenType.Null } || !string.IsNullOrEmpty(value);
	}

	private static JObject Create(PageParameterSpec parameter, string schemaUId, string entityUId) {
		var caption = new JArray();
		ResourceStringHelper.SetCultureValue(caption, ResourceStringHelper.DefaultCultureName,
			parameter.Caption ?? parameter.Name);
		return new JObject {
			[UIdKey] = Guid.NewGuid().ToString(),
			[NameKey] = parameter.Name,
			[ParentSchemaUIdKey] = schemaUId,
			[CaptionKey] = caption,
			[TypeKey] = parameter.DataValueType,
			[LookupKey] = entityUId,
			["schema"] = parameter.EntitySchemaName ?? string.Empty,
			[RequiredKey] = parameter.Required ?? false,
			["itemProperties"] = new JArray()
		};
	}

	private static bool HasSameType(JObject existing, PageParameterSpec parameter, string entityUId) =>
		existing[TypeKey]?.Value<int?>() == parameter.DataValueType
		&& (parameter.EntitySchemaName is null || UIdsMatch(existing[LookupKey]?.ToString(), entityUId));

	private static bool HasChanges(JObject existing, PageParameterSpec parameter) {
		bool requiredDiffers = parameter.Required is { } required
			&& required != (existing[RequiredKey]?.Value<bool?>() ?? false);
		// Written to a copy: the answer must not change the stored caption.
		return requiredDiffers || parameter.Caption is not null && ResourceStringHelper.SetCultureValue(
			existing[CaptionKey]?.DeepClone() as JArray ?? [], ResourceStringHelper.DefaultCultureName, parameter.Caption);
	}

	private static void ApplyChanges(JObject stored, PageParameterSpec parameter) {
		if (parameter.Required is { } required) {
			stored[RequiredKey] = required;
		}
		if (parameter.Caption is null) {
			return;
		}
		if (stored[CaptionKey] is not JArray caption) {
			caption = [];
			stored[CaptionKey] = caption;
		}
		ResourceStringHelper.SetCultureValue(caption, ResourceStringHelper.DefaultCultureName, parameter.Caption);
	}

	// The exact name wins: the platform lets a page have two parameters whose names differ only in case.
	private static JObject Find(IEnumerable<JObject> parameters, string name) {
		List<JObject> matches = parameters.Where(parameter => NamesMatch(parameter[NameKey]?.ToString(), name)).ToList();
		return matches.Find(parameter => parameter[NameKey]?.ToString() == name) ?? matches.FirstOrDefault();
	}

	private static bool NamesMatch(string left, string right) =>
		string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

	private static bool UIdsMatch(string left, string right) =>
		Guid.TryParse(left, out Guid leftUId) && Guid.TryParse(right, out Guid rightUId) && leftUId == rightUId;

	private static PageParameterMergeResult Refuse(string name, string reason) =>
		new([], [], $"page-parameters cannot set '{name}': {reason.TrimEnd('.')}. Nothing was saved.");
}
