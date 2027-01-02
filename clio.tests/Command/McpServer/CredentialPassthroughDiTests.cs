using System;
using System.IO.Abstractions.TestingHelpers;
using Clio;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Tests.Infrastructure;
using Clio.UserEnvironment;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// What the shared container build gives a process that is no MCP host: the services of credential passthrough resolve, and
/// nobody finds credentials in them. The MCP host is in <c>BindingsModuleMcpHostGateTests</c>.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class CredentialPassthroughDiTests {

	[Test]
	[Description("The shared graph builds under ValidateOnBuild+ValidateScopes, and its credential accessor is the one that never has any.")]
	[Category("Unit")]
	public void SharedGraph_Should_BuildAndHaveNoCredentials_When_ItIsNotAnMcpHost() {
		// Arrange
		IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		IServiceCollection services = new ServiceCollection();
		new BindingsModule(fileSystem).RegisterInto(services);

		try {
			// Act
			ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions {
				ValidateOnBuild = true,
				ValidateScopes = true
			});

			// Assert
			provider.GetRequiredService<IReauthExecutor>().Should().BeOfType<NoReauthExecutor>(
				because: "NoReauthExecutor is registered in the shared build and must resolve there");
			provider.GetRequiredService<ISessionContainerCache>().Should()
				.BeOfType<SessionContainerCache>(
					because: "the shared build registers the session cache");
			provider.GetRequiredService<ITenantExecutionLockProvider>().Should().NotBeNull(
				because: "the process-wide shared execution lock provider is registered in the shared build");
			provider.GetRequiredService<ICredentialContextAccessor>().Should().BeOfType<NullCredentialContextAccessor>(
				because: "only the MCP host puts the accessor of a call in its place");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}
}
