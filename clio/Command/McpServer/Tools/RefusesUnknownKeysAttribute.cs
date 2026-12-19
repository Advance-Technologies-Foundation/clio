using System;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Marks a nested argument record whose unknown keys clio refuses. Its emitted JSON schema then says
/// <c>additionalProperties: false</c>, and <c>get-tool-contract</c> publishes the schema of an array of it under
/// <c>items</c>, so a caller can check an item before the call.
/// </summary>
/// <remarks>
/// The mark states what clio does; it does not do it. Put it only on a record that collects its unknown keys with
/// <c>[JsonExtensionData]</c> and whose tool refuses a call that has any.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RefusesUnknownKeysAttribute : Attribute;
