using System;
using System.Linq;
using System.Reflection;
using Clio;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// What the MCP host puts around the tools: the forgiving handler for a name <c>tools/list</c> does not have
/// (ADR adr-mcp-durable-invocation D1/B3, TC-I-03), and one routing authority for the whole process.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class McpDurableHandlerHostWiringTests {

	// Reads McpServerHandlers.CallToolHandler regardless of getter visibility, so the assertion does not
	// depend on the SDK exposing a public getter.
	private static object ReadCallToolHandler(IServiceProvider provider) {
		McpServerOptions options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;
		object handlers = typeof(McpServerOptions)
			.GetProperty("Handlers", BindingFlags.Public | BindingFlags.Instance)!
			.GetValue(options);
		if (handlers is null) {
			return null;
		}
		return handlers.GetType()
			.GetProperty("CallToolHandler", BindingFlags.Public | BindingFlags.Instance)!
			.GetValue(handlers);
	}

	[Test]
	[Category("Unit")]
	[Description("The MCP host answers a tool name that is not in tools/list with the forgiving handler.")]
	public void Register_ShouldWireDurableHandler_WhenMcpHostIsRegistered() {
		// Arrange
		IServiceProvider provider = new BindingsModule().Register(applyBootstrapRepairs: false, registerMcpHost: true);

		// Act
		object callToolHandler = ReadCallToolHandler(provider);

		// Assert
		callToolHandler.Should().BeAssignableTo<Delegate>(
				because: "without it a renamed or long-tail tool called by its name ends in the SDK's unknown-tool error")
			.Which.Method.Module.Assembly.Should().BeSameAs(typeof(BindingsModule).Assembly,
				because: "a handler the SDK put there by itself would not know clio's tools");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Category("Unit")]
	[Description("The sibling invariant (ENG-95262 Stage 4b): a container pins ONE execution router for its whole lifetime, so the three dispatch sites can never be answered by different authorities. This holds for the MCP host and for the container of one call.")]
	public void Register_ShouldPinExecutionRouterAsSingleton(bool registerMcpHost) {
		// Arrange — the real builds. In the host one a mis-declared route also aborts startup: the
		// router is eagerly resolved there rather than on the first dispatch.
		BindingsModule module = new();
		IServiceProvider provider = module.Register(
			applyBootstrapRepairs: false,
			registerMcpHost: registerMcpHost);

		// Act
		Clio.Command.McpServer.IMcpExecutionRouter first =
			provider.GetRequiredService<Clio.Command.McpServer.IMcpExecutionRouter>();
		Clio.Command.McpServer.IMcpExecutionRouter second =
			provider.GetRequiredService<Clio.Command.McpServer.IMcpExecutionRouter>();

		// Assert
		second.Should().BeSameAs(first,
			because: "two routers would be two copies of one routing rule — exactly the drift the single-authority " +
				"design exists to prevent (ADR §9), and it would also rebuild the reflected metadata map per call");
	}

	[Test]
	[Category("Unit")]
	[Description("Both constructor-injected dispatch sites declare the routing authority as a dependency, so removing it from either one fails the build rather than silently un-routing that seam.")]
	public void DispatchSites_ShouldDeclareExecutionRouterDependency_ForBothConstructorInjectedSeams() {
		// Arrange — the third site (the static matched filter) has no constructor and is covered
		// behaviourally in McpExecutionRouterTests; these two are the ones a refactor could quietly drop.
		Type[] durableHandlerDependencies = typeof(Clio.Command.McpServer.McpDurableCallToolHandler)
			.GetConstructors()
			.SelectMany(constructor => constructor.GetParameters())
			.Select(parameter => parameter.ParameterType)
			.ToArray();
		Type[] clioRunDependencies = typeof(Clio.Command.McpServer.Tools.ClioRunExecutor)
			.GetConstructors()
			.SelectMany(constructor => constructor.GetParameters())
			.Select(parameter => parameter.ParameterType)
			.ToArray();

		// Act & Assert
		durableHandlerDependencies.Should().Contain(typeof(Clio.Command.McpServer.IMcpExecutionRouter),
			because: "the unmatched seam routes after its confirmation gate — an unrouted copy of it would let a " +
				"long-tail tool reached through a deprecated alias execute in a different place than its canonical sibling");
		clioRunDependencies.Should().Contain(typeof(Clio.Command.McpServer.IMcpExecutionRouter),
			because: "clio-run is the only place the UNWRAPPED inner name exists (ADR rule 7), so dropping the " +
				"dependency there would run the entire long tail on the wrapper's own in-process row");
	}
}
