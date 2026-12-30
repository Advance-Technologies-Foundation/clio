using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Clio.Common;

#region Class: ClioIdentifier

/// <summary>
/// The one identifier rule clio applies to names it concatenates into generated C# code and into
/// directory names - package names and schema-name prefixes alike.
/// </summary>
/// <remarks>
/// Kept in a single place on purpose: a package name and a schema-name prefix end up in the same
/// generated string, so two copies of the rule can only ever disagree. Callers add their own extra
/// constraints (a length cap, a reserved value) on top of this predicate rather than restating it.
/// </remarks>
internal static class ClioIdentifier {

	#region Fields: Private

	private static readonly Regex IdentifierPattern = new("\\A[A-Za-z_][A-Za-z0-9_]*\\z",
		RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	private static readonly HashSet<string> ReservedWords = new(StringComparer.Ordinal) {
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
		"class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum",
		"event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto",
		"if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
		"new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
		"readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
		"struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
		"unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
	};

	#endregion

	#region Methods: Internal

	/// <summary>
	/// Tells whether <paramref name="value"/> is a non-empty fragment usable inside a C# identifier.
	/// </summary>
	/// <param name="value">Candidate value.</param>
	/// <returns><see langword="true"/> when the value starts with a letter or underscore and continues
	/// with letters, digits or underscores only.</returns>
	internal static bool IsIdentifierFragment(string value) =>
		!string.IsNullOrEmpty(value) && IdentifierPattern.IsMatch(value);

	/// <summary>
	/// Tells whether <paramref name="value"/> is a reserved word of C#, which cannot name a member as it is.
	/// </summary>
	/// <param name="value">Candidate value.</param>
	/// <returns><see langword="true"/> for a reserved word in its exact, lowercase spelling.</returns>
	internal static bool IsReservedWord(string value) =>
		value is not null && ReservedWords.Contains(value);

	#endregion

}

#endregion
