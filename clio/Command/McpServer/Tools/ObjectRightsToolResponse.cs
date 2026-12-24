using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.ObjectRights;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Structured response shared by the object-rights MCP tools (get-object-rights / set-object-rights):
/// success plus the command's collected output. BOTH paths are redacted here, because a structured
/// return is not scrubbed by the MCP pipeline and a SUCCESSFUL run can still carry raw service text: a
/// per-object read failure is reported as a warning with exit 0, and the connected-object fallback logs the
/// exception message — either can embed the request URI or an HTML error body from the service.
/// </summary>
public sealed class ObjectRightsToolResponse {

	/// <summary>Whether the command exited with code 0.</summary>
	[JsonPropertyName("success")]
	public bool Success { get; init; }

	/// <summary>The command's collected log output on success (redacted).</summary>
	[JsonPropertyName("output")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Output { get; init; }

	/// <summary>The failure text (redacted) when <see cref="Success"/> is false.</summary>
	[JsonPropertyName("error")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Error { get; init; }

	/// <summary>set-object-rights only: whether the call changed the object's rights on the site.</summary>
	[JsonPropertyName("site-change")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("set-object-rights only. Whether this call changed the object's rights on the site, apart from the package: none (this call changed nothing; the rights may already be in place), applied (in place and read back) or unknown (it started to write and what it left is not established).")]
	public string? SiteChange { get; init; }

	/// <summary>set-object-rights only: what became of the package part.</summary>
	[JsonPropertyName("package-binding")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("set-object-rights only. Whether the object's rows are in the package: bound, removed (no rows left, the binding was removed), nothing-to-bind, left-to-existing (a binding made by hand holds them and was not updated), failed, not-attempted (a refusal, a preview or a failure on the site) or unknown (the call still runs, or the write got no verdict from the site). success=false with site-change=applied and package-binding=failed means the rights work on this site but do not travel with the app; a repeat that fails the same way answers none with failed.")]
	public string? PackageBinding { get; init; }

	/// <summary>set-object-rights only: the roles that keep the rows out of the package.</summary>
	[JsonPropertyName("unbound-roles")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("set-object-rights only. The roles no package carries, a parent before its children: in a refusal or a failed binding the cause, in a preview what would make the binding fail. An empty list: none is missing. A list can be incomplete when a role or a parent could not be read, and it is absent when nothing is known (not checked, or not read); output or error then says so.")]
	public IReadOnlyList<ObjectRightsUnboundRole>? UnboundRoles { get; init; }

	/// <summary>The same response with what a set-object-rights call did on the site and to the package.</summary>
	/// <param name="siteChange">Whether the call changed the rights on the site.</param>
	/// <param name="packageBinding">What became of the package part.</param>
	/// <param name="unboundRoles">The roles that keep the rows out of the package; <see langword="null"/> when not
	/// known.</param>
	/// <returns>The response with the three fields.</returns>
	internal ObjectRightsToolResponse With(ObjectRightsSiteChange siteChange, ObjectRightsPackageOutcome packageBinding,
		IReadOnlyList<UnboundRole>? unboundRoles = null) => new() {
		Success = Success,
		Output = Output,
		Error = Error,
		SiteChange = JsonNamingPolicy.KebabCaseLower.ConvertName(siteChange.ToString()),
		PackageBinding = JsonNamingPolicy.KebabCaseLower.ConvertName(packageBinding.ToString()),
		UnboundRoles = unboundRoles?.Select(role => new ObjectRightsUnboundRole(role.Id, role.Name, role.Type,
			JsonNamingPolicy.KebabCaseLower.ConvertName(role.Kind.ToString()))).ToArray()
	};

	/// <summary>
	/// Builds the response from a completed command execution (output and error both redacted). A failure's
	/// <see cref="Error"/> starts with the lines the command logged as errors, then every other line in the order it
	/// was logged: a host shows a failure's first line as its reason, and a warning or progress line logged before the
	/// failure is not the reason (APD-21127: the OData build-status warning was read as the cause of a binding failure).
	/// </summary>
	public static ObjectRightsToolResponse From(CommandExecutionResult result) {
		bool failed = result.ExitCode != 0;
		string? messages = ResolveMessages(result, failuresFirst: failed);
		string? redacted = messages is null ? null : SensitiveErrorTextRedactor.Redact(messages);
		return failed
			? new ObjectRightsToolResponse { Success = false, Error = redacted }
			: new ObjectRightsToolResponse { Success = true, Output = redacted };
	}

	/// <summary>Builds a failure response from an argument-validation message (already caller-safe text).</summary>
	public static ObjectRightsToolResponse FromValidationError(string message) =>
		new() { Success = false, Error = message };

	/// <summary>Builds a failure response from an exception, with the message redacted.</summary>
	public static ObjectRightsToolResponse FromError(Exception exception) =>
		new() { Success = false, Error = SensitiveErrorTextRedactor.Redact(exception.Message) };

	private static string? ResolveMessages(CommandExecutionResult result, bool failuresFirst) {
		LogMessage[] logged = (result.Output ?? []).Where(message => message is not null).ToArray();
		// OrderBy is stable, so each group keeps the order it was logged in.
		IEnumerable<LogMessage> ordered = failuresFirst
			? logged.OrderBy(message => message.LogDecoratorType == LogDecoratorType.Error ? 0 : 1)
			: logged;
		string[] messages = ordered
			.Select(message => message.Value?.ToString())
			.Where(message => !string.IsNullOrWhiteSpace(message))
			.ToArray();
		return messages.Length > 0 ? string.Join("\n", messages) : null;
	}
}

/// <summary>A role that no package carries.</summary>
/// <param name="Id">Its <c>SysAdminUnit</c> id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its <c>SysAdminUnitTypeValue</c>.</param>
/// <param name="Kind"><c>functional</c>, <c>organizational</c> or <c>user</c>.</param>
public sealed record ObjectRightsUnboundRole(
	[property: JsonPropertyName("id")] Guid Id,
	[property: JsonPropertyName("name")] string Name,
	[property: JsonPropertyName("type")]
	[property: Description("SysAdminUnitTypeValue: 6 functional role; 0 to 3 organizational role; 4, 5, 7 user.")]
	int Type,
	[property: JsonPropertyName("kind")]
	[property: Description("functional: bind the role first, then repeat the call. organizational or user: do not bind it, give the rights to a functional role.")]
	string Kind);
