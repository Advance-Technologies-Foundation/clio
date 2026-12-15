using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Clio.Command.McpServer;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
public sealed class McpToolsListSchemaTests {

	[Test]
	[Description("A tool the server lists keeps the arguments the MCP host supplies out of its input schema even when reflection hands out new ParameterInfo objects, as it does when two threads read a method's parameters for the first time together.")]
	public void WithToolMethods_ShouldKeepHostSuppliedParametersOutOfTheSchema_WhenParameterInfoIsNotReused() {
		// Arrange
		MethodInfo execute = typeof(HostArgumentsProbeTool).GetMethod(nameof(HostArgumentsProbeTool.Execute))!;
		ServiceCollection services = new();
		services.AddSingleton(NSubstitute.Substitute.For<IHostArgumentsProbeService>());
		services.AddKeyedSingleton(HostArgumentsProbeTool.ServiceKey, NSubstitute.Substitute.For<IHostArgumentsProbeService>());
		IMcpServerBuilder builder = services.AddMcpServer();

		// Act
		builder.WithToolMethods([new FreshParametersMethod(execute)], JsonSerializerOptions.Default);
		using ServiceProvider provider = services.BuildServiceProvider();
		McpServerTool tool = provider.GetServices<McpServerTool>().Single();

		// Assert
		tool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name)
			.Should().Equal(HostArgumentsProbeTool.CallerArguments,
				because: "the server, request, progress, user and DI services come from the host, never from the caller");
	}

	[Test]
	[Description("Every tool the server lists has the same name and input schema the SDK's own WithTools registration gives it, so building tools through clio's options changes nothing but the race.")]
	public void RegisterEnabledPrimitives_ShouldListTheSdkSchemas_ForEveryRegisteredTool() {
		// Arrange
		Assembly clioAssembly = typeof(McpFeatureToggleFilter).Assembly;
		ServiceCollection production = new();
		McpFeatureToggleFilter.RegisterEnabledPrimitives(
			production.AddMcpServer(), clioAssembly, _ => true, JsonSerializerOptions.Default);
		ServiceCollection sdk = new();
		sdk.AddMcpServer().WithToolsFromAssembly(clioAssembly, JsonSerializerOptions.Default);

		// Act
		Dictionary<string, string> listed = Schemas(production);
		Dictionary<string, string> sdkSchemas = Schemas(sdk);

		// Assert
		listed.Should().NotBeEmpty(because: "the server lists its core tools");
		foreach ((string name, string schema) in listed) {
			sdkSchemas.Should().ContainKey(name, because: $"{name} is a clio tool the SDK registers too");
			schema.Should().Be(sdkSchemas[name], because: $"{name} must keep the schema clients already know");
		}
	}

	private static Dictionary<string, string> Schemas(ServiceCollection services) {
		using ServiceProvider provider = services.BuildServiceProvider();
		return provider.GetServices<McpServerTool>()
			.ToDictionary(tool => tool.ProtocolTool.Name, tool => tool.ProtocolTool.InputSchema.GetRawText());
	}
}
