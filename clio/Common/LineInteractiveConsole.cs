using System;

namespace Clio.Common;

/// <summary>
/// An <see cref="IInteractiveConsole"/> that reads the answer as a line (y + Enter) instead of a single key.
/// </summary>
/// <remarks>
/// A service of its own, so <see cref="NonInteractiveConsole.ForceInContainer"/> does not replace it: a
/// <c>set-record-rights</c> scenario step without <c>--confirm</c> still asks when a terminal is attached. MCP tools
/// never reach the prompt, because they pass <c>--confirm</c>.
/// </remarks>
public interface ILineInteractiveConsole : IInteractiveConsole;

/// <inheritdoc cref="ILineInteractiveConsole" />
public sealed class LineInteractiveConsole : ILineInteractiveConsole {
	private readonly ILogger _logger;
	private readonly Func<bool> _isInputRedirected;
	private readonly Func<string> _readLine;

	/// <summary>Initializes a console bound to the real <see cref="Console"/>.</summary>
	/// <param name="logger">Where the question is written.</param>
	public LineInteractiveConsole(ILogger logger)
		: this(logger, () => Console.IsInputRedirected, Console.ReadLine) { }

	// Test seam: the redirected-input probe and the line source, so the prompt is testable without a terminal.
	internal LineInteractiveConsole(ILogger logger, Func<bool> isInputRedirected, Func<string> readLine) {
		_logger = logger;
		_isInputRedirected = isInputRedirected;
		_readLine = readLine;
	}

	/// <inheritdoc />
	public bool IsInteractive => !_isInputRedirected();

	/// <inheritdoc />
	public bool Prompt(string message) {
		if (!IsInteractive) {
			return false;
		}
		_logger.WriteInfo($"{message} (y/n)");
		string answer = _readLine();
		return !string.IsNullOrWhiteSpace(answer) && answer.StartsWith("y", StringComparison.CurrentCultureIgnoreCase);
	}
}
