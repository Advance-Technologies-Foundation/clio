using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
public sealed class McpToolInvokerRegistrySchemaTests {

	[Test]
	[Description("The arguments the MCP host supplies stay out of a tool's input schema even when reflection hands out new ParameterInfo objects, as it does when two threads read a method's parameters for the first time together.")]
	public void ToolOptions_ShouldKeepHostSuppliedParametersOutOfTheSchema_WhenParameterInfoIsNotReused() {
		// Arrange
		MethodInfo execute = typeof(HostArgumentsProbeTool).GetMethod(nameof(HostArgumentsProbeTool.Execute))!;
		MethodInfo freshParameters = new FreshParametersMethod(execute);
		ServiceCollection services = new();
		services.AddSingleton(Substitute.For<IHostArgumentsProbeService>());
		services.AddKeyedSingleton(HostArgumentsProbeTool.ServiceKey, Substitute.For<IHostArgumentsProbeService>());
		using ServiceProvider provider = services.BuildServiceProvider();
		McpServerToolCreateOptions options = McpToolInvokerRegistry.CreateToolOptions(provider, JsonSerializerOptions.Default);

		// Act
		McpServerTool tool = McpServerTool.Create(freshParameters, new HostArgumentsProbeTool(), options);

		// Assert
		tool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name)
			.Should().Equal(HostArgumentsProbeTool.CallerArguments,
				because: "the server, request, progress, user and DI services come from the host, never from the caller");
	}
}
