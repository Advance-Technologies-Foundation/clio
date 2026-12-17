using System;
using System.Linq;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// The data value types a Sub-agent parameter can take: exactly the lists the Sub-agent form page offers for a new
/// parameter (a collection for inputs only), each also by the caption the page shows it with, plus <c>Text</c>, which product Sub-agents use but the page does not
/// offer, so a change keeps it and a new parameter cannot take it.
/// </summary>
internal static class SubAgentDataTypes {

	/// <summary>The collection type, offered for inputs only.</summary>
	internal static readonly Guid CompositeObjectList = Guid.Parse("651ec16f-d140-46db-b9e2-825c985a8ac2");

	/// <summary>Short text, used by product Sub-agents and never offered for a new parameter.</summary>
	internal static readonly Guid Text = Guid.Parse("8b3f29bb-ea14-4ce5-a5c5-293a929b6ba2");

	private static readonly (string Name, Guid UId, string[] Aliases)[] PageTypes = [
		("Date", Guid.Parse("603d4960-a1a2-45e9-b232-206a54421b01"), []),
		("Time", Guid.Parse("04cc757b-8f06-482c-8a1a-0c0e171d2410"), []),
		("DateTime", Guid.Parse("d21e9ef4-c064-4012-b286-fa1a8171da44"), ["Date/Time", "Date Time"]),
		("Guid", Guid.Parse("23018567-a13c-4320-8687-fd6f9e3699bd"), ["UniqueIdentifier", "Unique identifier"]),
		("Boolean", Guid.Parse("90b65bf8-0ffc-4141-8779-2420877af907"), ["Bool"]),
		("LongText", Guid.Parse("5ca35f10-a101-4c67-a96a-383da6afacfc"), ["Text (500)", "Text(500)", "Text (500 characters)"]),
		("MaxSizeText", Guid.Parse("c0f04627-4620-4bc0-84e5-9419dc8516b1"), ["Unlimited text", "UnlimitedText", "Unlimited length text"]),
		("Integer", Guid.Parse("6b6b74e2-820d-490e-a017-2b73d4ccf2b0"), ["Int"]),
		("Float2", Guid.Parse("5cc8060d-6d10-4773-89fc-8c12d6f659a6"), ["Decimal", "Decimal (0.01)"]),
		("Money", Guid.Parse("969093e2-2b4e-463b-883a-3d3b8c61f0cd"), ["Currency"]),
		("CompositeObjectList", CompositeObjectList, ["Collection"])
	];

	/// <summary>The type names a new input may take, as the refusal lists them.</summary>
	internal static string InputTypeNames => string.Join(", ", PageTypes.Select(type => type.Name));

	/// <summary>The type names a new output may take, as the refusal lists them.</summary>
	internal static string OutputTypeNames =>
		string.Join(", ", PageTypes.Where(type => type.UId != CompositeObjectList).Select(type => type.Name));

	/// <summary>
	/// Resolves a type a request names for a new or retyped parameter: a page type's name, one of its unambiguous
	/// aliases, or its UId, ignoring case.
	/// </summary>
	/// <param name="value">The type as the request gives it.</param>
	/// <param name="isInput">Whether the parameter is an input; an output never takes the collection type.</param>
	/// <param name="error">Why the type is refused, or <see langword="null"/>.</param>
	/// <returns>The data value type UId, or <see langword="null"/> when refused.</returns>
	internal static Guid? Resolve(string value, bool isInput, out string error) {
		error = null;
		string text = value?.Trim() ?? string.Empty;
		string allowed = isInput ? InputTypeNames : OutputTypeNames;
		if (string.Equals(text, "Text", StringComparison.OrdinalIgnoreCase)) {
			// clio's process tools read a bare "Text" as short text, which the page does not offer for a Sub-agent.
			error = $"type 'Text' is ambiguous: say LongText (text up to 500 characters) or MaxSizeText (unlimited "
				+ $"text). Allowed: {allowed}.";
			return null;
		}
		(string Name, Guid UId, string[] Aliases) match = PageTypes.FirstOrDefault(type =>
			string.Equals(type.Name, text, StringComparison.OrdinalIgnoreCase)
			|| type.Aliases.Any(alias => string.Equals(alias, text, StringComparison.OrdinalIgnoreCase))
			|| (Guid.TryParse(text, out Guid uId) && uId == type.UId));
		if (match.Name is null) {
			error = $"type '{text}' is not one the Sub-agent page offers. Allowed: {allowed}.";
			return null;
		}
		if (!isInput && match.UId == CompositeObjectList) {
			error = $"an output cannot be a collection (CompositeObjectList). Allowed: {allowed}.";
			return null;
		}
		return match.UId;
	}

	/// <summary>The name a stored data value type is reported by: a page type's name, Text, or its UId.</summary>
	/// <param name="uId">The data value type UId as stored.</param>
	/// <returns>The type name.</returns>
	internal static string NameOf(string uId) {
		if (!Guid.TryParse(uId, out Guid parsed)) {
			return uId;
		}
		if (parsed == Text) {
			return "Text";
		}
		(string Name, Guid UId, string[] Aliases) match = PageTypes.FirstOrDefault(type => type.UId == parsed);
		return match.Name ?? parsed.ToString("D");
	}
}
