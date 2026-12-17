using Clio.Command;
using Clio.UserEnvironment;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class McpSkillsTests {
	[TestCase(false)]
	[TestCase(true)]
	[Description("The shared HTTP and stdio builder advertises Skills only when the standalone feature is enabled.")]
	public void RegisterMcpServer_ShouldGateSkills_WhenBuildingHost(bool enabled) {
		// Arrange
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.GetEnvironment(Arg.Any<string>()).Returns(new EnvironmentSettings());
		settings.IsFeatureEnabled("mcp-skills").Returns(enabled);
		IServiceCollection services = new ServiceCollection();

		// Act
		BindingsModule.RegisterMcpServer(services, settings);
		using ServiceProvider provider = services.BuildServiceProvider();
		McpServerOptions options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;

		// Assert
		ExperimentalCommand.StandaloneFeatureKeys.Should().Contain("mcp-skills",
			because: "the preview must be manageable through clio experimental");
		bool advertised = options.Capabilities?.Extensions?.ContainsKey("io.modelcontextprotocol/skills") == true;
		advertised.Should().Be(enabled, because: "legacy installations must keep their discovery surface");
	}
}
