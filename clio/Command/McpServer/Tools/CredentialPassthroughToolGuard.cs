using System.Linq;
using Microsoft.AspNetCore.Http;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Centralized fail-fast guard for MCP tools (or individual tool branches) that are NOT supported
/// under credential passthrough (FR-04, ENG-93347). Guard-only tools call it FIRST — before any
/// Creatio-reaching work — so a request with its own credentials gets one
/// uniform, tool-owned rejection instead of a confused-deputy call against a registered
/// environment's stored credentials.
/// </summary>
public interface ICredentialPassthroughToolGuard {

	/// <summary>
	/// Gets a value indicating whether a credential-passthrough context is active for the current
	/// request: an authorized <c>X-Integration-Credentials</c> header was accepted by the
	/// <c>mcp-http</c> middleware, or a stdio call brought credentials in its <c>_meta</c>. <see langword="false"/>
	/// for a request that brought none.
	/// </summary>
	bool IsPassthroughActive { get; }

	/// <summary>
	/// Gets a value indicating whether a request with its own credentials may name files and programs of the machine
	/// clio runs on. Over HTTP only the one who starts the host can say so (<c>mcp-http --allow-host-files</c>): the
	/// header tells whose site this is, not who sits at that machine. Over stdio it is always so: the caller started
	/// clio on that machine.
	/// </summary>
	bool AllowsHostFiles { get; }

	/// <summary>
	/// Builds the single, uniform "not supported under credential passthrough" message shared by
	/// every tool-level fail-fast path. The message names the rejected tool and the supported
	/// alternative and never echoes header/credential material.
	/// </summary>
	/// <param name="toolName">The MCP tool name being rejected (e.g. <c>link-from-repository-by-environment</c>).</param>
	/// <param name="alternativeGuidance">The supported alternative to point the caller at (register the environment / a passthrough-safe branch).</param>
	/// <returns>The uniform rejection message.</returns>
	string BuildUnsupportedMessage(string toolName, string alternativeGuidance);
}

/// <summary>
/// Whether requests with their own credentials may name files and programs of the machine clio runs on. The shared
/// container forbids it; the <c>mcp-http</c> host replaces the policy with what it was started with, and the stdio
/// host with one that allows it.
/// </summary>
/// <param name="AllowsHostFiles"><see langword="true"/> when the caller runs on this machine as the same person.</param>
public sealed record HostFilePolicy(bool AllowsHostFiles);

/// <summary>
/// What a tool that cannot work with a request's own credentials tells the caller to do instead.
/// </summary>
internal static class PassthroughRefusalGuidance {

	/// <summary>
	/// For a tool that works on the files, the processes or the database of an installation on the clio host: only a
	/// registered environment says where that installation is, and no request header can.
	/// </summary>
	internal const string LocalInstallation =
		"It works on a Creatio installation on the clio host, which only a registered environment describes. "
		+ RegisteredEnvironment;

	/// <summary>What to do instead when only a registered environment will do.</summary>
	internal const string RegisteredEnvironment =
		"Register the environment and call the tool with its name, in a request without credentials of its own.";

	/// <summary>
	/// For a tool whose work is a file of the clio host. The credentials of a request open a site and say nothing
	/// about that host: a path the caller names would read the files of whoever runs clio, or write among them.
	/// </summary>
	internal const string HostFile =
		"It works with a file on the machine clio runs on; call it over stdio from a host that shares that file system.";

	/// <summary>The same for one argument of a tool that serves the request without it.</summary>
	internal const string HostArgument =
		"It is about the machine clio runs on; leave it out, or call the tool over stdio from a host that shares that "
		+ "file system.";
}

/// <summary>
/// The site question every tool asks before it works with a site, in one place for the tools that derive from
/// <see cref="BaseTool{T}"/> and for those that do not.
/// </summary>
internal static class CredentialPassthroughToolGuardExtensions {

	/// <summary>
	/// True when a call says nothing about the site it works with: it names no environment, and its request brought
	/// no credentials to stand in for one. A tool that requires the name refuses on this and not on a blank name
	/// alone, because a credential-passthrough request has to leave the name out.
	/// </summary>
	/// <param name="passthroughGuard">The guard, or <see langword="null"/> when none is wired (never active).</param>
	/// <param name="environmentName">The environment name the call gave, if any.</param>
	/// <returns><see langword="true"/> when the tool has to refuse the call.</returns>
	internal static bool IsTargetSiteMissing(this ICredentialPassthroughToolGuard? passthroughGuard,
		string? environmentName) =>
		passthroughGuard?.IsPassthroughActive != true && string.IsNullOrWhiteSpace(environmentName);

	/// <summary>
	/// The same question for a command, which also takes a site by its address.
	/// </summary>
	/// <param name="passthroughGuard">The guard, or <see langword="null"/> when none is wired (never active).</param>
	/// <param name="options">The options of the command.</param>
	/// <returns><see langword="true"/> when the command has to refuse the call.</returns>
	internal static bool IsTargetSiteMissing(this ICredentialPassthroughToolGuard? passthroughGuard,
		EnvironmentOptions options) =>
		passthroughGuard.IsTargetSiteMissing(options.Environment) && string.IsNullOrWhiteSpace(options.Uri);

	/// <summary>
	/// Why a tool that answers from its own records cannot serve the call as it stands, or <see langword="null"/> when
	/// it can. Such a tool resolves no site, so nothing behind it would refuse a call that names none or two.
	/// </summary>
	/// <param name="passthroughGuard">The guard, or <see langword="null"/> when none is wired (never active).</param>
	/// <param name="environmentName">The environment name the call gave, if any.</param>
	/// <returns>The refusal for the caller, or <see langword="null"/>.</returns>
	internal static string? FindTargetSiteError(this ICredentialPassthroughToolGuard? passthroughGuard,
		string? environmentName) {
		if (passthroughGuard.IsTargetSiteMissing(environmentName)) {
			return "environment-name is required and cannot be empty.";
		}
		return passthroughGuard?.IsPassthroughActive == true && !string.IsNullOrWhiteSpace(environmentName)
			? ToolCommandResolver.ExplicitTargetRefusal
			: null;
	}

	/// <summary>
	/// True when a file the call names is out of the caller's reach: the call came over HTTP, so the caller may sit at
	/// another machine or be another person at this one. Only a request with its own credentials can be the caller this
	/// host was started for, because the host accepts those with its key alone.
	/// </summary>
	/// <param name="passthroughGuard">The guard, or <see langword="null"/> when none is wired (shares no files).</param>
	/// <param name="httpContextAccessor">Accessor of the HTTP request, absent on the stdio transport.</param>
	/// <returns><see langword="true"/> when the tool has to refuse the file.</returns>
	internal static bool IsHostFileOutOfReach(this ICredentialPassthroughToolGuard? passthroughGuard,
		IHttpContextAccessor? httpContextAccessor) =>
		httpContextAccessor?.HttpContext is not null
			&& passthroughGuard is not { IsPassthroughActive: true, AllowsHostFiles: true };

	/// <summary>
	/// Why a tool that reads or writes a file of the clio host cannot serve the request, or <see langword="null"/>
	/// when the request brought no credentials of its own or this host was started for a caller on the same machine.
	/// </summary>
	/// <param name="passthroughGuard">The guard, or <see langword="null"/> when none is wired (never active).</param>
	/// <param name="toolName">The MCP tool name.</param>
	/// <returns>The refusal for the caller, or <see langword="null"/>.</returns>
	internal static string? FindHostFileError(this ICredentialPassthroughToolGuard? passthroughGuard, string toolName) =>
		passthroughGuard is { IsPassthroughActive: true, AllowsHostFiles: false }
			? passthroughGuard.BuildUnsupportedMessage(toolName, PassthroughRefusalGuidance.HostFile)
			: null;

	/// <summary>
	/// The same for a tool that serves the request as long as the call leaves out the arguments about the clio host.
	/// </summary>
	/// <param name="passthroughGuard">The guard, or <see langword="null"/> when none is wired (never active).</param>
	/// <param name="toolName">The MCP tool name.</param>
	/// <param name="hostArguments">Those arguments with what the call gave for them.</param>
	/// <returns>The refusal, naming the first argument that was given, or <see langword="null"/>.</returns>
	internal static string? FindHostArgumentError(this ICredentialPassthroughToolGuard? passthroughGuard, string toolName,
		params (string Name, string? Value)[] hostArguments) {
		if (passthroughGuard is not { IsPassthroughActive: true, AllowsHostFiles: false }) {
			return null;
		}
		string? given = hostArguments.FirstOrDefault(argument => !string.IsNullOrWhiteSpace(argument.Value)).Name;
		return given is null
			? null
			: $"Argument '{given}' of tool '{toolName}' is not supported under credential passthrough. "
				+ PassthroughRefusalGuidance.HostArgument;
	}
}

/// <summary>
/// Default <see cref="ICredentialPassthroughToolGuard"/> backed by the ENG-93208 passthrough seam:
/// passthrough is active exactly when <see cref="ICredentialContextAccessor.Current"/> is non-null.
/// In the shared container the accessor is the null object (never active); each host swaps in its own
/// per-request accessor, so the guard fires only on requests that bring credentials.
/// </summary>
public sealed class CredentialPassthroughToolGuard(
	ICredentialContextAccessor credentialContextAccessor, HostFilePolicy hostFilePolicy)
	: ICredentialPassthroughToolGuard {

	/// <inheritdoc />
	public bool IsPassthroughActive => credentialContextAccessor.Current is not null;

	/// <inheritdoc />
	public bool AllowsHostFiles => hostFilePolicy.AllowsHostFiles;

	/// <inheritdoc />
	public string BuildUnsupportedMessage(string toolName, string alternativeGuidance) =>
		$"Tool '{toolName}' is not supported under credential passthrough. {alternativeGuidance}";
}
