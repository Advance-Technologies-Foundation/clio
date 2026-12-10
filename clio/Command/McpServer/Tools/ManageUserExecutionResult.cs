using System;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.Administration;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The answer of <c>manage-user</c> and <c>inspect-user</c>: the command's log messages, unchanged, plus a stable
/// <c>error-code</c> on failure and the action's answer as data on success, so a caller does not match clio's
/// sentences or parse the logged JSON.
/// </summary>
public sealed record ManageUserExecutionResult : CommandExecutionResult {

	private ManageUserExecutionResult(CommandExecutionResult result) : base(result) {
	}

	/// <summary>
	/// Null on success. Otherwise one of <see cref="ManageUserErrorCodes"/>: <c>already-exists</c>,
	/// <c>site-refused</c>, <c>readback-differs</c>, <c>argument</c>, <c>version</c> or <c>failed</c>.
	/// </summary>
	[JsonPropertyName("error-code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Null on success. already-exists: the id or login exists, nothing written. site-refused: Creatio refused " +
		"the call (for example its password policy), its text not shown. readback-differs: sent, but the read-back " +
		"differs; partial changes may exist. argument: refused before any write. version: Creatio is below the floor " +
		"for create and password. failed: any other failure; partial changes may exist.")]
	public string ErrorCode { get; init; }

	/// <summary>The action's answer, the same JSON the command logs: the account row, the list page, or the receipt.</summary>
	[JsonPropertyName("result"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("On success, the action's answer as data (the same JSON as the log line): the account for create, " +
		"update and unlock, the page for list, {id, blocked} for lock-status, {id, deleted} for delete, the receipt for password.")]
	public JsonElement? Result { get; init; }

	/// <summary>Wraps a refusal produced before the command ran.</summary>
	internal static ManageUserExecutionResult FromArgumentError(CommandExecutionResult result) =>
		new(result) { ErrorCode = ManageUserErrorCodes.Argument };

	/// <summary>Wraps an unexpected failure around the command.</summary>
	internal static ManageUserExecutionResult FromFailure(CommandExecutionResult result) =>
		new(result) { ErrorCode = ManageUserErrorCodes.Failed };

	/// <summary>
	/// Wraps the command's result. The version gate refuses before the command runs (exit code 78); any other failure
	/// with no code from the command (for example the environment did not resolve) is <c>failed</c>.
	/// </summary>
	internal static ManageUserExecutionResult From(CommandExecutionResult result, ManageUserCommand ran) {
		ArgumentNullException.ThrowIfNull(result);
		if (result.ExitCode == 0) {
			return new ManageUserExecutionResult(result) { Result = ran?.Result };
		}
		string errorCode = result.ExitCode == Program.CreatioVersionRequirementExitCode
			? ManageUserErrorCodes.Version
			: ran?.ErrorCode ?? ManageUserErrorCodes.Failed;
		return new ManageUserExecutionResult(result) { ErrorCode = errorCode };
	}
}
