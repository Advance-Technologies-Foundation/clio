using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Clio.Command.ProcessModel;

/// <summary>
/// Adds a remedy to a process write that the platform refused for a name its formula engine does not know.
/// </summary>
/// <remarks>
/// <para>The verdict is the platform's: CrtProcessBuilder runs every build and edit through the pre-save gate the
/// process designer uses, and Creatio evaluates a formula with DynamicExpresso, which can name only the types
/// referenced into its session (spec/eng-95891-formula-expressions/eng-95891-formula-expressions-engine-reference.md
/// §2.3). Any other name, a .NET type such as <c>TimeZoneInfo</c> or <c>DayOfWeek</c> included, comes back as
/// <c>Formula value error: Parameter "X" not found</c>, which reads as a missing process parameter and names
/// neither the names that work nor what to write instead (D&amp;M rehearsal, 20 Dec 2026, APD-21134).</para>
/// <para>This only adds text after that verdict. It never decides whether a formula is valid, so it cannot
/// disagree with the platform; a message without the platform's sentence comes back unchanged.</para>
/// </remarks>
internal static class ProcessFormulaRefusal {

	/// <summary>The most unknown names one message gets a sentence for; the list of usable names follows once.</summary>
	private const int MaxNamesDescribed = 3;

	/// <summary>
	/// The names a formula can use, from the engine reference: DynamicExpresso's defaults, the engine's own
	/// references and the process value provider's.
	/// </summary>
	internal const string UsableNamesSentence =
		"A process formula refers to a process parameter as [#Name#] and can name only these types: the built-in "
		+ "number, text, char, bool and object types, DateTime, DateTimeKind, TimeSpan, Guid, Math, Convert, "
		+ "Enumerable, CultureInfo, Environment, ObjectList, EntityFileLocator, FormulaUtilities, DateTimeUtilities, "
		+ "SysSettings and Features. Names are case-sensitive, and a namespace-qualified name such as System.X does "
		+ "not resolve.";

	/// <summary>
	/// What to write instead of <c>DayOfWeek.Monday</c>. Both forms were evaluated against DynamicExpresso 2.16.1
	/// with the engine's references; <c>(int)d.DayOfWeek == 1</c> without the outer parentheses does not parse.
	/// </summary>
	internal const string DayOfWeekRemedy =
		"'DayOfWeek' is a .NET type the formula engine does not load, so DayOfWeek.Monday cannot be written. Compare "
		+ "the day by name, d.DayOfWeek.ToString() == \"Monday\", or by number, ((int)d.DayOfWeek) == 1. Here d is "
		+ "the date, for example [#StartDate#]; Sunday is 0, and the outer parentheses are required.";

	/// <summary>The types a caller reaches for to convert between time zones.</summary>
	private static readonly HashSet<string> TimeZoneTypes = new(StringComparer.Ordinal) {
		"TimeZoneInfo", "TimeZone", "DateTimeOffset"
	};

	private static readonly Regex UnknownName = new(
		@"Formula value error: Parameter ""(?<name>[A-Za-z_][A-Za-z0-9_]*)"" not found",
		RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	/// <summary>
	/// Returns <paramref name="message"/> followed by a remedy for each name the platform's formula engine did not
	/// know, or <paramref name="message"/> unchanged when it carries no such refusal.
	/// </summary>
	/// <remarks>
	/// Callers apply it to the finished message, so what the refusal says about the write itself (the operation
	/// index, a version that was created) stays next to the platform's verdict and the longer remedy comes last.
	/// </remarks>
	/// <param name="message">The refusal as clio is about to report it.</param>
	internal static string WithRemedy(string message) {
		if (string.IsNullOrEmpty(message)) {
			return message;
		}
		string[] names = UnknownNames(message);
		if (names.Length == 0) {
			return message;
		}
		var text = new StringBuilder(message.TrimEnd());
		foreach (string name in names.Take(MaxNamesDescribed)) {
			text.Append(' ').Append(Describe(name));
		}
		text.Append(' ').Append(UsableNamesSentence);
		return text.ToString();
	}

	private static string[] UnknownNames(string message) {
		try {
			return UnknownName.Matches(message)
				.Select(match => match.Groups["name"].Value)
				.Distinct(StringComparer.Ordinal)
				.ToArray();
		} catch (RegexMatchTimeoutException) {
			return [];
		}
	}

	private static string Describe(string name) {
		if (name == "DayOfWeek") {
			return DayOfWeekRemedy;
		}
		if (TimeZoneTypes.Contains(name)) {
			return $"'{name}' is a .NET type the formula engine does not load, so a process formula cannot convert "
				+ "between time zones. Convert in a script task, which is compiled C# and can use TimeZoneInfo.";
		}
		// The parameter hint goes first for every other name: a parameter can share a .NET type's name (Version,
		// Range, Type), and a type outside CoreLib (Regex, StringBuilder) is not recognised as one here.
		string parameterHint =
			$"'{name}' is not a name the formula engine knows; if it is a process parameter, write [#{name}#].";
		return IsSystemType(name)
			? $"{parameterHint} If it means the .NET type {name}, the formula engine does not load it."
			: parameterHint;
	}

	private static bool IsSystemType(string name) =>
		typeof(object).Assembly.GetType("System." + name, throwOnError: false) is { IsPublic: true };

}
