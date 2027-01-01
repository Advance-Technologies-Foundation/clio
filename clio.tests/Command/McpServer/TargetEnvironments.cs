using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.UserEnvironment;
using NSubstitute;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Site lookups for the tests of the services that build their own client.
/// </summary>
internal static class TargetEnvironments {

	/// <summary>
	/// The lookup of a caller that brought no credentials of its own: it finds what <paramref name="settings"/> has
	/// registered, as a console command or a stdio host does.
	/// </summary>
	internal static ITargetEnvironmentResolver Registered(ISettingsRepository settings) =>
		new TargetEnvironmentResolver(settings, new NullCredentialContextAccessor(),
			Substitute.For<IToolCommandResolver>());
}
