using System;
using Clio.Common;
using Clio.UserEnvironment;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The site a service works with, and how to name it to the caller.
/// </summary>
/// <param name="Settings">The settings to build every client and url of the call from.</param>
/// <param name="DisplayName">
/// The registered environment name or, when the request brought its own credentials and named none, the site's url.
/// </param>
public sealed record TargetEnvironment(EnvironmentSettings Settings, string DisplayName);

/// <summary>
/// Finds the site of a call for a service that is given an environment name and builds its own client.
/// </summary>
/// <remarks>
/// Under credential passthrough the site arrives with the credentials of the call and the name stays blank, and
/// <see cref="ISettingsRepository"/> answers a blank name with the active registered site and its stored
/// credentials. A service that can be reached from an MCP tool therefore asks here instead of the repository.
/// </remarks>
public interface ITargetEnvironmentResolver {

	/// <summary>
	/// Returns the registered environment called <paramref name="environmentName"/>, or the site of the request's
	/// own credentials when it brought some.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name, or blank under credential passthrough.</param>
	/// <returns>The site to work with.</returns>
	/// <exception cref="ArgumentException">
	/// The name is blank and the request brought no credentials, so nothing says which site is meant.
	/// </exception>
	/// <exception cref="InvalidOperationException">No environment is registered under the name.</exception>
	/// <exception cref="EnvironmentResolutionException">
	/// The request brought its own credentials and names an environment as well.
	/// </exception>
	TargetEnvironment Resolve(string? environmentName);
}

/// <inheritdoc />
public sealed class TargetEnvironmentResolver(
	ISettingsRepository settingsRepository,
	ICredentialContextAccessor credentialContextAccessor,
	IToolCommandResolver commandResolver)
	: ITargetEnvironmentResolver {

	/// <inheritdoc />
	public TargetEnvironment Resolve(string? environmentName) {
		if (credentialContextAccessor.Current is not null) {
			// The command resolver refuses a name here, as it does for every other tool: serving a registered site to
			// a request that brought its own credentials would act there with the credentials stored on this host.
			EnvironmentSettings connected = commandResolver.Resolve<EnvironmentSettings>(
				new EnvironmentOptions { Environment = environmentName });
			return new TargetEnvironment(connected, connected.Uri);
		}
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}
		EnvironmentSettings registered = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		return new TargetEnvironment(registered, environmentName);
	}
}
