using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Common.McpWorker;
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
// NonParallelizable because RegisterMcpServer_ShouldSkipSkills_WhenRunningAsWorker mutates the
// process-global McpWorkerEnvironment.IsWorkerProcess and the frozen-features variable. A fixture
// running concurrently would otherwise resolve the frozen feature-toggle service.
[NonParallelizable]
public sealed class McpSkillsTests {
	private const string SkillsExtensionKey = "io.modelcontextprotocol/skills";

	[TestCase(false)]
	[TestCase(true)]
	[Description("The shared HTTP and stdio builder advertises Skills only when the standalone feature is enabled.")]
	public void RegisterMcpServer_ShouldGateSkills_WhenBuildingHost(bool enabled) {
		// Arrange
		ISettingsRepository settings = CreateSettings(enabled);

		// Act
		bool advertised = BuildAndCheckSkills(settings);

		// Assert
		ExperimentalCommand.StandaloneFeatureKeys.Should().Contain(McpSkills.FeatureName,
			because: "the preview must be manageable through clio experimental");
		advertised.Should().Be(enabled, because: "legacy installations must keep their discovery surface");
	}

	[Test]
	[Description("A worker process never registers Skills, even when the parent's frozen feature map enables them.")]
	public void RegisterMcpServer_ShouldSkipSkills_WhenRunningAsWorker() {
		// Arrange
		ISettingsRepository settings = CreateSettings(enabled: true);
		bool originalWorkerMode = McpWorkerEnvironment.IsWorkerProcess;
		string originalFrozen = Environment.GetEnvironmentVariable(McpWorkerEnvironment.FrozenFeaturesVariableName);
		try {
			McpWorkerEnvironment.IsWorkerProcess = true;
			Environment.SetEnvironmentVariable(McpWorkerEnvironment.FrozenFeaturesVariableName,
				McpWorkerEnvironment.Format(new Dictionary<string, bool> { [McpSkills.FeatureName] = true }));
			bool frozenEnabled = new FrozenFeatureToggleService(McpWorkerEnvironment.ReadFrozenFeatures())
				.IsFeatureEnabled(McpSkills.FeatureName);

			// Act
			bool advertised = BuildAndCheckSkills(settings);

			// Assert
			frozenEnabled.Should().BeTrue(
				because: "the worker inherits the parent's flag, so only the worker guard can keep Skills off");
			advertised.Should().BeFalse(
				because: "Skills are host metadata and must never reach the worker pinned to 2024-11-05");
		} finally {
			// The unit suite shares one process; a leaked worker flag or payload would make unrelated
			// fixtures resolve the frozen service.
			McpWorkerEnvironment.IsWorkerProcess = originalWorkerMode;
			Environment.SetEnvironmentVariable(McpWorkerEnvironment.FrozenFeaturesVariableName, originalFrozen);
		}
	}

	private static ISettingsRepository CreateSettings(bool enabled) {
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.GetEnvironment(Arg.Any<string>()).Returns(new EnvironmentSettings());
		settings.IsFeatureEnabled(McpSkills.FeatureName).Returns(enabled);
		return settings;
	}

	private static bool BuildAndCheckSkills(ISettingsRepository settings) {
		IServiceCollection services = new ServiceCollection();
		BindingsModule.RegisterMcpServer(services, settings);
		using ServiceProvider provider = services.BuildServiceProvider();
		McpServerOptions options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;
		return options.Capabilities?.Extensions?.ContainsKey(SkillsExtensionKey) == true;
	}
}
