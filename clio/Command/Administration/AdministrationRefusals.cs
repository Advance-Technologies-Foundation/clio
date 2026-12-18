using System;

namespace Clio.Command.Administration;

/// <summary>
/// The account or role a create names already exists. Thrown before any write, so nothing was changed.
/// </summary>
/// <param name="message">A fixed diagnostic that contains no native response or secret value.</param>
public sealed class AdministrationConflictException(string message) : ArgumentException(message);

/// <summary>
/// Creatio answered an administration call with a refusal (for example its password policy refused the new
/// password). The site's own text is not kept: a native error may echo request values.
/// </summary>
/// <param name="message">A fixed diagnostic that contains no native response or secret value.</param>
public sealed class AdministrationRefusedException(string message) : InvalidOperationException(message);
