using System;

namespace Clio.Common.EntitySchema;

/// <summary>
/// The site answered that the requested entity schema does not exist at run time: it was never published, or it was
/// published moments ago and the schema manager has not finished refreshing it.
/// </summary>
/// <param name="message">The site's own message, or the reader's when the answer had none.</param>
public sealed class RuntimeEntitySchemaNotFoundException(string message) : InvalidOperationException(message);
