using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

public record CommandExecutionResult(

	[property: JsonPropertyName("exit-code"), Description("Command execution exit code")]
	int ExitCode,

	[property: JsonPropertyName("execution-log-messages"), Description("Command execution output")]
	IEnumerable<LogMessage> Output,

	[property: JsonPropertyName("log-file-path"), Description("Optional path to the generated database operation log file")]
	string LogFilePath = null,

	[property: JsonPropertyName("dataforge")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Optional Data Forge enrichment diagnostics returned when DataForge was queried during the operation.")]
	ApplicationDataForgeResult DataForge = null,

	[property: JsonPropertyName("correlation-id")]
	[property: Description("Unique identifier for tracing this tool execution across logs and diagnostics.")]
	string CorrelationId = null,

	[property: JsonPropertyName("note")]
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[property: Description("Optional deterministic post-operation hint, e.g. that compile-creatio is not required after this tool.")]
	string Note = null
) {

	internal bool CompileOutcomeUnconfirmed { get; init; }

	/// <summary>
	/// What the Creatio site itself answered to the call that made this command fail: its HTTP status and,
	/// when the body carries them, its own message and error code. Absent on success, when no HTTP response
	/// exists, and when the failure is clio's own. Nothing in it is clio's wording.
	/// </summary>
	[JsonPropertyName("site-response")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("What the Creatio site itself answered to the call that made this command fail: status (the HTTP status), message and code (the site's own, when the body carries them) and body (json, html, text or empty). Absent on success, when no HTTP response exists (timeout, DNS, TLS, connection refused) and when the failure is clio's own.")]
	public SiteResponse SiteResponse { get; init; }

	/// <summary>
	/// Beside <see cref="SiteResponse"/>: whether the site's refusal proves the command applied nothing
	/// (<c>side-effect</c> <c>none</c>) or not (<c>unknown</c>). Absent whenever <see cref="SiteResponse"/> is.
	/// </summary>
	[JsonPropertyName("diagnostic")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Present beside site-response. side-effect is none only when the command's sole write, sent once (not re-sent or redirected, nothing written before it), was refused unprocessed (HTTP 405, 413, 414 or 415, body empty, page or plain text; never a 401, which the HTTP client re-sends unseen, or a 403, which a gateway can send after the write) or create-business-process said it left nothing, or a process write asked a pre-save confirmation; else unknown. retry-advice says what to do next. Absent whenever site-response is.")]
	public DataWriteDiagnostic Diagnostic { get; init; }

	public const string CompileNotRequiredNote = "compile-creatio not required";

	/// <summary>
	/// Replaces <see cref="CompileNotRequiredNote"/> when the request itself put a user task into the process: the
	/// process needs no compile, but a custom user task may, and clio cannot tell one from a platform one here.
	/// </summary>
	public const string UserTaskCompileNote = "the process itself needs no compile. A custom user task that it uses must "
		+ "have been compiled after its last change: if you created or changed one and have not compiled it since, call "
		+ "`compile-creatio package-name=<its package> changed-only=true` (" + UserTaskCompilation.OlderCoreAdvice
		+ "); if you have, nothing is owed";

	/// <summary>
	/// Substring of the server's own "cannot execute until the configuration is compiled" warning. Matching on
	/// it is how <see cref="WithCompileNotRequiredNote"/> avoids contradicting the environment.
	/// </summary>
	/// <remarks>
	/// A wire-text match, which is worth being explicit about: it mirrors
	/// <c>ProcessVersionSaveHandler.NotInterpretableWarning</c> and <c>ScriptTaskNotices.CompileRequiredMarker</c>
	/// (the Script task's compile demand on create and modify, from CrtProcessBuilder 1.6.6.30, and the demand for any
	/// edit of a process the runtime does not interpret, from 1.6.6.298) and <c>GenericUserTaskNotices.Uncompiled</c> (a
	/// user task whose class is not loaded, from 1.6.6.300), and can only be kept in step by hand. It is
	/// a substring rather than the whole sentence so a reworded warning that keeps the clause still suppresses the
	/// note, because the failure that matters is asserting the OPPOSITE of what the server said. The cleaner shape is
	/// for the server to report <c>isInterpretable</c> as a field and for this to gate on that; until the contract
	/// carries one, this is the signal available.
	/// </remarks>
	public const string CompileRequiredWarningMarker = "until the configuration is compiled";

	/// <summary>
	/// Appends <see cref="CompileNotRequiredNote"/> unless the execution log already says a compile IS required.
	/// </summary>
	/// <remarks>
	/// The note used to be appended unconditionally on every exit code 0, which let one response carry both
	/// "compile-creatio not required" and the server's warning that the artifact cannot execute until the
	/// configuration is compiled. Those cannot both be acted on, and an agent that believed the note skipped
	/// the compile and activated a version that throws <c>NotImplementedException</c> out of
	/// <c>CreateProcess</c> on first run - <c>IsInterpretable</c> is inherited by a clone through the metadata
	/// round-trip and is never recomputed server-side, so a version taken from a non-interpretable source
	/// reaches exactly that state.
	/// </remarks>
	/// <param name="addsUserTask">
	/// Whether the request itself carries a <c>userTask</c> element; the note is then <see cref="UserTaskCompileNote"/>.
	/// </param>
	public CommandExecutionResult WithCompileNotRequiredNote(bool addsUserTask = false) {
		if (MentionsCompileRequirement()) {
			return this;
		}

		string note = addsUserTask ? UserTaskCompileNote : CompileNotRequiredNote;
		return this with {
			Note = string.IsNullOrWhiteSpace(Note) ? note : Note + " " + note
		};
	}

	private bool MentionsCompileRequirement() {
		foreach (LogMessage message in Output ?? []) {
			if (message?.Value?.ToString()?.Contains(CompileRequiredWarningMarker,
					StringComparison.OrdinalIgnoreCase) == true) {
				return true;
			}
		}

		return false;
	}

	// MCP exit-code contract (ENG-91825):
	//   • exit code  1  → EXPECTED, caller-actionable failure: input/argument validation, a missing
	//                     environment, or a refused precondition (e.g. a required package is absent).
	//                     Use FromValidationError(...) or FromResolverError(...).
	//   • exit code 78  → EXPECTED, caller-actionable refusal of the Creatio platform version gate: the
	//                     target environment runs an older core version than the command's
	//                     [RequiresCreatioVersion] floor, or its version is undeterminable (fail-closed).
	//                     Deliberately distinct from the generic 1 so callers can branch specifically on a
	//                     version-gate refusal; the message embeds the stable machine-readable ErrorCode.
	//                     Use FromCreatioVersionRequirementError(...). Mirrors the CLI's
	//                     Program.CreatioVersionRequirementExitCode.
	//   • exit code -1  → UNEXPECTED runtime failure: an exception the caller cannot have anticipated
	//                     (DI/bootstrap/wiring bugs, a failed HTTP/verification call). Use FromError(...)
	//                     for a message or FromException(...) for the full exception chain.
	//   • exit code  0  → success. Also used for an IN-PROGRESS notice (FromInfo): the requested
	//                     operation was started and has not finished at the MCP response
	//                     deadline — not a failure, so it stays on the success code, with the actionable
	//                     "poll for status" guidance carried in the message (ENG-91315).
	// Keeping the failure classes on distinct codes lets MCP callers / e2e tell "you passed bad
	// input" apart from "clio itself broke". See docs/McpCapabilityMap.md → "MCP tool exit codes".

	/// <summary>
	/// Creates a failed <see cref="CommandExecutionResult"/> with exit code -1 (an UNEXPECTED runtime
	/// failure). For an EXPECTED, caller-actionable validation error use <see cref="FromValidationError"/>.
	/// </summary>
	/// <remarks>
	/// The <paramref name="message"/> is surfaced to the MCP client VERBATIM — it is NOT run through
	/// <see cref="SensitiveErrorTextRedactor"/>. Callers must pass only static / secret-free text; route
	/// any dynamic exception text (which on a credential-passthrough request can carry the target URI,
	/// host, or a credential value) through <see cref="FromException"/> with <c>redactSensitive: true</c>
	/// instead, which redacts before the message crosses the MCP boundary (FR-11, ENG-93208). Breaking this
	/// keeps the audited secret-hygiene invariant silently.
	/// </remarks>
	public static CommandExecutionResult FromError(string message) =>
		new(-1, [new ErrorMessage(message)]);

	/// <summary>
	/// Creates a failed <see cref="CommandExecutionResult"/> with exit code 1 for an EXPECTED,
	/// caller-actionable validation error (missing/empty argument, refused precondition). This is the
	/// message-based sibling of <see cref="FromResolverError"/>; contrast with <see cref="FromError"/>,
	/// which signals an unexpected runtime failure (-1).
	/// </summary>
	public static CommandExecutionResult FromValidationError(string message) =>
		new(1, [new ErrorMessage(message)]);

	/// <summary>
	/// Creates a successful <see cref="CommandExecutionResult"/> (exit code 0) carrying an informational
	/// message instead of command output. Use for an IN-PROGRESS notice — a long-running operation
	/// (e.g. <c>restart-by-environment-name</c> waiting for readiness, or <c>compile-creatio</c> exceeding
	/// the MCP response deadline) that was started and has not finished: not a failure, so
	/// it stays on the success code, with actionable "poll for status" guidance in <paramref name="message"/>.
	/// </summary>
	public static CommandExecutionResult FromInfo(string message) =>
		new(0, [new InfoMessage(message)]);

	/// <summary>
	/// Creates a failed <see cref="CommandExecutionResult"/> for a Creatio platform version-gate refusal,
	/// using the distinct exit code <see cref="Program.CreatioVersionRequirementExitCode"/> (78) and
	/// embedding the stable, machine-readable <see cref="CreatioVersionRequirementException.ErrorCode"/>
	/// in the message, exactly as the CLI dispatch gate surfaces it. This is the version-gate sibling of
	/// <see cref="FromValidationError"/>; it is kept on a distinct code so MCP callers can branch on a
	/// version-gate refusal specifically rather than collapsing it into the generic validation code 1.
	/// </summary>
	/// <param name="exception">The version-requirement exception raised by the version checker.</param>
	public static CommandExecutionResult FromCreatioVersionRequirementError(CreatioVersionRequirementException exception) =>
		new(Program.CreatioVersionRequirementExitCode, [new ErrorMessage($"{exception.Message} [{exception.ErrorCode}]")]);

	/// <summary>
	/// Validates that url, userName and password are non-empty.
	/// Returns a failed result (exit code 1 — an expected validation error) on the first missing value,
	/// or <c>null</c> when all values are valid.
	/// </summary>
	public static CommandExecutionResult ValidateCredentials(string url, string userName, string password) {
		if (string.IsNullOrWhiteSpace(url)) {
			return FromValidationError("url is required and cannot be empty.");
		}
		if (string.IsNullOrWhiteSpace(userName)) {
			return FromValidationError("userName is required and cannot be empty.");
		}
		if (string.IsNullOrWhiteSpace(password)) {
			return FromValidationError("password is required and cannot be empty.");
		}
		return null;
	}

	/// <summary>
	/// Creates a failed <see cref="CommandExecutionResult"/> with exit code 1 and the formatted
	/// exception message. Use for <see cref="EnvironmentResolutionException"/> — expected, caller-actionable
	/// environment/resolver failures, not unexpected runtime exceptions (those use <see cref="FromException"/>).
	/// </summary>
	public static CommandExecutionResult FromResolverError(Exception exception) {
		return new CommandExecutionResult(1, [new ErrorMessage(FormatExceptionChain(exception))]);
	}

	/// <summary>
	/// Creates a failed <see cref="CommandExecutionResult"/> with exit code -1 and full exception details
	/// including inner exception chain, preserving diagnostic information for debugging. Use for UNEXPECTED
	/// runtime failures; for an expected validation error use <see cref="FromValidationError"/>.
	/// </summary>
	/// <param name="exception">The unexpected runtime exception to surface on the -1 envelope.</param>
	/// <param name="priorLogs">Optional log messages captured before the failure, prepended verbatim.</param>
	/// <param name="correlationId">Optional correlation id threaded onto the envelope for tracing.</param>
	/// <param name="redactSensitive">
	/// When <see langword="true"/> the formatted exception chain is scrubbed through
	/// <see cref="SensitiveErrorTextRedactor"/> before it crosses the MCP boundary. Pass <see langword="true"/>
	/// ONLY on a credential-passthrough request (FR-11, ENG-93208), where an inner-most data/HTTP/DB message
	/// routinely carries the target URI, host, or a Bearer/cookie/password value. The default
	/// <see langword="false"/> preserves the full exception text — the CLI and a call for a
	/// registered environment carry no injected passthrough secret and must stay full-fidelity for diagnosability.
	/// </param>
	public static CommandExecutionResult FromException(Exception exception, IEnumerable<LogMessage> priorLogs = null, string correlationId = null, bool redactSensitive = false) {
		var messages = new List<LogMessage>();
		if (priorLogs != null) {
			messages.AddRange(priorLogs);
		}
		// FR-11 (ENG-93208): the -1 catch-all envelope surfaces an unanticipated exception verbatim to the
		// MCP client, and an inner-most data/HTTP/DB message on a credential-passthrough request routinely
		// carries the target URI, host, or a Bearer/cookie/password value. Unlike the per-tool error paths
		// (which redact at each call site) and the McpToolErrorFilter (which only redacts EXCEPTIONS that
		// propagate — this envelope is RETURNED, so the filter never sees it), this chain is unredacted by
		// default. Scrub it ONLY when the caller flags a passthrough request (redactSensitive); the CLI and a
		// call for a registered environment carry no injected secret and keep full-fidelity text (no
		// diagnosability regression). The exit-1 caller-actionable messages (FromResolverError/FromValidationError) are
		// deliberately secret-free and are never redacted.
		string exceptionChain = FormatExceptionChain(exception);
		messages.Add(new ErrorMessage(
			redactSensitive ? SensitiveErrorTextRedactor.Redact(exceptionChain) : exceptionChain));
		return new CommandExecutionResult(-1, messages, CorrelationId: correlationId);
	}

	/// <summary>
	/// Formats an exception and its inner exception chain into a single diagnostic string.
	/// </summary>
	private static string FormatExceptionChain(Exception ex) {
		if (ex.InnerException == null) {
			return $"[{ex.GetType().Name}] {ex.Message}";
		}
		var parts = new List<string>();
		var current = ex;
		int depth = 0;
		while (current != null && depth < 5) {
			parts.Add($"[{current.GetType().Name}] {current.Message}");
			current = current.InnerException;
			depth++;
		}
		return string.Join(" → ", parts);
	}
}
