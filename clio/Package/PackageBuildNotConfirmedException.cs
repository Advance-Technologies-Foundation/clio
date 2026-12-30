using System;

namespace Clio.Package;

/// <summary>
/// The result of a package build is not known, for a reason that clio itself describes.
/// </summary>
/// <remarks>
/// The message is written by clio. It may name the package, but it quotes no answer of the environment, so a caller may
/// print it as it is.
/// </remarks>
/// <param name="message">Why the result is not known and what to check.</param>
/// <param name="innerException">The failure behind it, if there is one.</param>
public sealed class PackageBuildNotConfirmedException(string message, Exception innerException = null)
	: InvalidOperationException(message, innerException);
