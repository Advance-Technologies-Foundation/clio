using System.IO.Abstractions.TestingHelpers;
using System.Net.Http;
using Clio.Command.McpServer.Knowledge;
using Clio.Tests.Infrastructure;
using Clio.UserEnvironment;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Locks the transport setting the curated knowledge release requests rely on.
/// </summary>
/// <remarks>
/// <see cref="KnowledgeGitHubReleaseTransport"/> checks every redirect hop itself (scheme, host and port against
/// the configured base) only because its named client does not follow redirects on its own. The contract tests
/// inject their own in-memory handler, so they stay green if the registration drops
/// <c>AllowAutoRedirect = false</c>, while <see cref="HttpClientHandler"/> would then follow a 302 to another host
/// before the transport ever saw it. The container is the only place this can be observed.
/// </remarks>
[TestFixture]
[Category("Unit")]
[NonParallelizable]
[Property("Module", "McpServer")]
public sealed class KnowledgeGitHubReleaseTransportDiRegistrationTests {

	[Test]
	[Description("The knowledge release client is built on a handler that does not follow redirects, so the transport checks every hop itself.")]
	public void ReleaseClient_Should_NotFollowRedirects() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;

		try {
			MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
			SettingsRepository.FileSystem = fileSystem;
			IServiceCollection services = new ServiceCollection();
			new BindingsModule(fileSystem).RegisterInto(services);

			// Act
			using ServiceProvider provider = services.BuildServiceProvider();
			HttpMessageHandler primaryHandler = PrimaryHandlerOf(provider
				.GetRequiredService<IHttpMessageHandlerFactory>()
				.CreateHandler(KnowledgeGitHubReleaseTransport.HttpClientName));

			// Assert
			primaryHandler.Should().BeOfType<HttpClientHandler>(
					"because the redirect guard lives on the primary handler the factory builds for this client")
				.Which.AllowAutoRedirect.Should().BeFalse(
					"because a redirect the handler follows by itself never reaches the transport's per-hop check");
		} finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	private static HttpMessageHandler PrimaryHandlerOf(HttpMessageHandler handler) {
		while (handler is DelegatingHandler delegatingHandler) {
			handler = delegatingHandler.InnerHandler;
		}
		return handler;
	}
}
