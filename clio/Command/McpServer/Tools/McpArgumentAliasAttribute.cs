using System;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Marks an MCP argument property as a second spelling of another argument of the same type, so
/// <c>get-tool-contract</c> lists it under <c>aliases</c> from the binding code itself instead of from a
/// hand-written copy (see <see cref="McpArgumentAliasCatalog"/>).
/// </summary>
/// <param name="canonicalName">The JSON name of the argument this property is another spelling of.</param>
/// <param name="status"><see cref="Accepted"/> when the binding reads the alias as the canonical argument;
/// <see cref="Rejected"/> when it refuses it.</param>
/// <param name="message">What the caller needs to know about the alias: precedence, the cases it is read in, or
/// what to send instead.</param>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
internal sealed class McpArgumentAliasAttribute(string canonicalName, string status, string message) : Attribute {

	/// <summary>The status of an alias the binding reads as its canonical argument.</summary>
	internal const string Accepted = "accepted";

	/// <summary>The status of an alias the binding refuses.</summary>
	internal const string Rejected = "rejected";

	/// <summary>The JSON name of the argument this property is another spelling of.</summary>
	internal string CanonicalName { get; } = canonicalName;

	/// <summary><see cref="Accepted"/> or <see cref="Rejected"/>.</summary>
	internal string Status { get; } = status;

	/// <summary>What the caller needs to know about the alias.</summary>
	internal string Message { get; } = message;
}
