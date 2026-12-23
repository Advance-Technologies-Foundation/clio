using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The MCP host build must validate the durable-invocation surface EAGERLY: <c>ValidateOnBuild</c>
/// verifies the DI graph but does not instantiate services, so without the explicit eager resolution in
/// <c>BindingsModule.Register</c> (registerMcpHost path) a malformed compatibility catalog or a
/// duplicate tool name would surface only on the first <c>tools/call</c>. These tests pin that a
/// malformed catalog or a duplicate tool name aborts host construction, that startup builds no registry tool
/// (ENG-111106), and that the registry/catalog are host-lifetime singletons.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class McpHostStartupValidationTests {

	/// <summary>A tool without a curated contract, so its contract is derived from the built tool's schema.</summary>
	private const string UncuratedToolName = "install-sql-schema";

	private static ServiceProvider BuildHost() =>
		(ServiceProvider)new BindingsModule().Register(applyBootstrapRepairs: false, registerMcpHost: true);

	private static McpToolCompatibilityEntry CollidingEntry(string canonical, params string[] aliases) =>
		new(
			CanonicalName: canonical,
			Aliases: aliases,
			Kind: McpToolCompatibilityKind.DeprecatedAlias,
			DeprecatedSince: null,
			Replacement: null,
			Owner: McpToolSurfaceOwner.Clio);

	[Test]
	[Category("Unit")]
	[Description("A malformed compatibility catalog (duplicate alias) aborts MCP HOST construction — startup fails fast instead of deferring the collision to the first tools/call (TC-U-16).")]
	public void Register_ShouldThrowAtHostBuild_WhenCompatibilityCatalogIsMalformed() {
		// Arrange — override the catalog registration with a factory producing a colliding catalog; the
		// factory runs during the host's eager validation resolve, not at registration time.
		BindingsModule module = new();
		Action act = () => module.Register(
			applyBootstrapRepairs: false,
			registerMcpHost: true,
			additionalRegistrations: services => services.AddSingleton<IMcpToolCompatibilityCatalog>(_ =>
				new McpToolCompatibilityCatalog(new List<McpToolCompatibilityEntry> {
					CollidingEntry("tool-a", "shared-alias"),
					CollidingEntry("tool-b", "shared-alias")
				})));

		// Act & Assert
		act.Should().Throw<InvalidOperationException>(
			because: "a catalog collision must abort host startup, not surface on the first unmatched tools/call");
	}

	[Test]
	[Category("Unit")]
	[Description("Two tools with one name abort MCP HOST construction instead of surfacing on the first call that needs the registry.")]
	public void Register_ShouldThrowAtHostBuild_WhenTwoToolsShareAName() {
		// Arrange
		BindingsModule module = new();
		Type[] collidingTypes = [
			typeof(McpToolInvokerRegistryTests.DuplicateNameToolTypeA),
			typeof(McpToolInvokerRegistryTests.DuplicateNameToolTypeB)
		];

		// Act
		Action act = () => module.Register(
			applyBootstrapRepairs: false,
			registerMcpHost: true,
			additionalRegistrations: services => services.AddSingleton<IMcpToolInvokerRegistry>(provider =>
				new McpToolInvokerRegistry(provider, collidingTypes, JsonSerializerOptions.Default)));

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "building tools on first use must not move the duplicate-name check past host startup")
			.WithMessage("*Duplicate MCP tool name*");
	}

	[Test]
	[Category("Unit")]
	[Description("Host startup and the get-tool-contract index build no registry tool, and a named contract builds only its own, so a worker pays only for the tool it serves (ENG-111106).")]
	public void Register_ShouldBuildRegistryToolsOnDemand_WhenMcpHostIsRegistered() {
		// Arrange
		using ServiceProvider provider = BuildHost();
		McpToolInvokerRegistry registry = (McpToolInvokerRegistry)provider.GetRequiredService<IMcpToolInvokerRegistry>();
		ToolContractGetTool contracts = provider.GetRequiredService<ToolContractGetTool>();

		// Act
		int builtAtStartup = registry.BuiltToolCount;
		ToolContractGetResponse index = contracts.GetToolContracts();
		int builtForIndex = registry.BuiltToolCount;
		ToolContractGetResponse named = contracts.GetToolContracts(new ToolContractGetArgs([UncuratedToolName]));
		int builtForNamedContract = registry.BuiltToolCount;

		// Assert
		builtAtStartup.Should().Be(0, because: "startup validation needs tool names, not tool schemas");
		index.Success.Should().BeTrue(because: "the index must actually have been served");
		builtForIndex.Should().Be(0,
			because: "the index shows names, purposes and destructive hints, which the attributes already carry");
		named.Success.Should().BeTrue(because: "the named contract must actually have been served");
		builtForNamedContract.Should().Be(1, because: "a contract derived from the schema needs that one tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Every enabled tool can be built from the real host container, because host startup no longer builds them and a broken schema would otherwise surface on a user's call.")]
	public void TryGetTool_ShouldBuildEveryEnabledTool_FromTheRealHostContainer() {
		// Arrange
		using ServiceProvider provider = BuildHost();
		McpToolInvokerRegistry registry = (McpToolInvokerRegistry)provider.GetRequiredService<IMcpToolInvokerRegistry>();

		// Act
		McpServerTool[] tools = registry.ToolNames
			.Select(name => registry.TryGetTool(name, out McpServerTool tool) ? tool : null)
			.ToArray();

		// Assert
		tools.Should().NotBeEmpty(because: "the host registers the production tools");
		tools.Should().NotContainNulls(because: "every registered name must resolve to a tool");
		registry.BuiltToolCount.Should().Be(tools.Length, because: "every tool was requested");
	}

	[Test]
	[Category("Unit")]
	[Description("The MCP host resolves the invoker registry and compatibility catalog as host-lifetime singletons, so the expensive reflection scan runs once per process instead of once per call.")]
	public void Register_ShouldPinRegistryAndCatalogAsSingletons_WhenMcpHostIsRegistered() {
		// Arrange
		BindingsModule module = new();
		IServiceProvider provider = module.Register(
			applyBootstrapRepairs: false,
			registerMcpHost: true);

		// Act
		IMcpToolInvokerRegistry registryFirst = provider.GetRequiredService<IMcpToolInvokerRegistry>();
		IMcpToolInvokerRegistry registrySecond = provider.GetRequiredService<IMcpToolInvokerRegistry>();
		IMcpToolCompatibilityCatalog catalogFirst = provider.GetRequiredService<IMcpToolCompatibilityCatalog>();
		IMcpToolCompatibilityCatalog catalogSecond = provider.GetRequiredService<IMcpToolCompatibilityCatalog>();

		// Assert
		registrySecond.Should().BeSameAs(registryFirst,
			because: "the registry scans every tool method and keeps the tools it has built, so one host must share one registry");
		catalogSecond.Should().BeSameAs(catalogFirst,
			because: "the catalog is immutable and must be validated/built once per host");
	}
}
