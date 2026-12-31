using System;

namespace Clio.Command.McpServer;

/// <summary>
/// Marks a flat tool parameter that names the environment: optional to a request that brings its own
/// credentials, required from every other caller.
/// </summary>
/// <remarks>
/// The input schema is one for both callers, and the SDK reads "required" from the absence of a default value,
/// so such a parameter carries a default and the schema lists it as optional. This attribute keeps the refusal a
/// caller without credentials gets for leaving it out, or for spelling it <c>environment-name</c>: see
/// <see cref="McpToolErrorFilter"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class RequiredOutsidePassthroughAttribute : Attribute;
