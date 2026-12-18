using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Clio.Command.McpServer.Tools;
using Clio.Tests.Infrastructure;
using Clio.UserEnvironment;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Locks the DI lifetime of odata-create's key-type cache (see <c>GoogleFontsDiRegistrationTests</c> for the pattern):
/// it must be one instance for the process, or every call, tenant and evicted container reads the multi-megabyte
/// <c>$metadata</c> again for a key type it already knew. A registration change that demotes it to a transient leaves
/// every other test green, so it must fail here.
/// </summary>
[TestFixture]
[Category("Unit")]
[NonParallelizable]
[Property("Module", "McpServer")]
public sealed class ODataKeyTypeCacheDiRegistrationTests {

	[Test]
	[Description("Two independently built containers, and the scopes of one, resolve the same key-type cache, and odata-create resolves with it")]
	public void KeyTypeCache_ShouldBeShared_AcrossContainersAndScopes() {
		// Arrange
		IFileSystem originalFileSystem = SettingsRepository.FileSystem;

		try {
			MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
			SettingsRepository.FileSystem = fileSystem;
			IServiceCollection first = new ServiceCollection();
			IServiceCollection second = new ServiceCollection();
			new BindingsModule(fileSystem).RegisterInto(first);
			new BindingsModule(fileSystem).RegisterInto(second);
			ServiceProviderOptions options = new() { ValidateOnBuild = true, ValidateScopes = true };

			// Act
			using ServiceProvider firstProvider = first.BuildServiceProvider(options);
			using ServiceProvider secondProvider = second.BuildServiceProvider(options);
			using IServiceScope scope = firstProvider.CreateScope();
			IODataKeyTypeCache cache = firstProvider.GetRequiredService<IODataKeyTypeCache>();

			// Assert
			scope.ServiceProvider.GetRequiredService<IODataKeyTypeCache>().Should().BeSameAs(cache,
				"because a scoped or transient cache would start empty for every call");
			secondProvider.GetRequiredService<IODataKeyTypeCache>().Should().BeSameAs(cache,
				"because the MCP resolver builds a container per tenant, and each would read $metadata again");
			firstProvider.GetRequiredService<ODataCreateTool>().KeyTypes.Should().BeSameAs(cache,
				"because odata-create takes the cache as an optional parameter, and a tool built without it reads $metadata for every batch");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}
}
