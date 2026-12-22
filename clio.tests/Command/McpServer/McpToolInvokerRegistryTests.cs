using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The invoker registry maps every feature-enabled MCP tool NAME (including the long tail hidden from
/// tools/list in lazy mode and the MCP-only tools with no CLI [Verb]) to an invokable
/// <see cref="McpServerTool"/>, so clio-run / clio-run-destructive can reach any tool by name.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class McpToolInvokerRegistryTests {

	private static McpToolInvokerRegistry BuildRegistryOverFullCatalog() {
		IServiceProvider provider = Substitute.For<IServiceProvider>();
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>()).Returns(true);
		return new McpToolInvokerRegistry(
			provider,
			typeof(SchemaSyncTool).Assembly,
			featureToggle,
			JsonSerializerOptions.Default);
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves the MCP-only sync-schemas tool by name, proving a tool with no CLI [Verb] is now reachable for clio-run dispatch.")]
	public void TryGetTool_ShouldResolveMcpOnlyTool_WhenToolHasNoCliVerb() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool found = registry.TryGetTool(SchemaSyncTool.ToolName, out McpServerTool tool);

		// Assert
		found.Should().BeTrue(
			because: "sync-schemas is an MCP-only tool and must be reachable via the invoker registry");
		tool.Should().NotBeNull(because: "a resolved tool must be invokable");
		tool.ProtocolTool.Name.Should().Be(SchemaSyncTool.ToolName,
			because: "the resolved tool is the real sync-schemas tool");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves additional MCP-only long-tail tools (execute-esq, odata-read) by name, confirming the whole long tail is reachable, not just one tool.")]
	public void TryGetTool_ShouldResolveLongTailTools_WhenRequestedByName() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool foundEsq = registry.TryGetTool(ExecuteEsqTool.ToolName, out _);
		bool foundODataRead = registry.TryGetTool(ODataReadTool.ToolName, out _);

		// Assert
		foundEsq.Should().BeTrue(because: "execute-esq is an MCP-only long-tail tool that must be reachable");
		foundODataRead.Should().BeTrue(because: "odata-read is an MCP-only long-tail tool that must be reachable");
	}

	[Test]
	[Category("Unit")]
	[Description("The registry's tool names equal the SDK's own WithTools discovery over the full catalog, so no tool is reachable via tools/call yet missing from clio-run dispatch (guards the BindingFlags parity, incl. inherited [McpServerTool] methods the SDK keeps and DeclaredOnly would drop).")]
	public void ToolNames_ShouldEqualSdkDiscoveredNames_OverFullCatalog() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();
		// SDK truth, verified against ModelContextProtocol 1.4.0 McpServerBuilderExtensions.WithTools:
		// toolType.GetMethods(Instance | Static | Public | NonPublic) — NO DeclaredOnly. Encoded here
		// independently of the registry's own constant so a drift in the registry fails this test.
		HashSet<string> expected = DiscoverSdkToolNamesOverFullCatalog();

		// Act
		HashSet<string> actual = registry.ToolNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

		// Assert
		expected.Should().NotBeEmpty(
			because: "the production catalog contains MCP tools, so the SDK-discovered set must be non-empty");
		actual.Should().BeEquivalentTo(expected,
			because: "every SDK-registered tool must be reachable via clio-run dispatch, and vice versa — no parity gap");
	}

	// Mirrors the SDK's WithTools(IEnumerable<Type>) method enumeration over the same feature-enabled
	// [McpServerToolType] set the registry scans, then derives each name through the SDK's own
	// McpServerTool.Create — so the ONLY variable this comparison isolates is the BindingFlags set.
	private static HashSet<string> DiscoverSdkToolNamesOverFullCatalog() {
		const BindingFlags sdkFlags = BindingFlags.Instance | BindingFlags.Static |
			BindingFlags.Public | BindingFlags.NonPublic;
		McpServerToolCreateOptions createOptions = new() {
			Services = Substitute.For<IServiceProvider>(),
			SerializerOptions = JsonSerializerOptions.Default
		};
		Type[] enabledToolTypes = McpFeatureToggleFilter.GetEnabledTypes(
			typeof(SchemaSyncTool).Assembly, typeof(McpServerToolTypeAttribute), _ => true);

		HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
		foreach (Type toolType in enabledToolTypes) {
			foreach (MethodInfo method in toolType.GetMethods(sdkFlags)
				.Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)) {
				// createTargetFunc is never invoked for name resolution; instance methods reject target:null.
				McpServerTool tool = method.IsStatic
					? McpServerTool.Create(method, target: null, createOptions)
					: McpServerTool.Create(method, (Func<RequestContext<CallToolRequestParams>, object>)(_ => null!), createOptions);
				string name = tool.ProtocolTool.Name;
				if (!string.IsNullOrWhiteSpace(name)) {
					names.Add(name);
				}
			}
		}
		return names;
	}

	[Test]
	[Category("Unit")]
	[Description("Reports an unknown tool name as a miss without throwing.")]
	public void TryGetTool_ShouldReturnMiss_WhenToolIsUnknown() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool found = registry.TryGetTool("definitely-not-a-tool", out McpServerTool tool);

		// Assert
		found.Should().BeFalse(because: "an unknown tool name must be a miss, not a throw");
		tool.Should().BeNull(because: "no tool resolves for an unknown name");
	}

	[Test]
	[Category("Unit")]
	[Description("Derives destructiveness from the tool's [McpServerTool(Destructive=...)] annotation: sync-schemas is destructive, list-pages is not.")]
	public void IsDestructive_ShouldReflectToolAnnotation_WhenToolIsRegistered() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool syncSchemasDestructive = registry.IsDestructive(SchemaSyncTool.ToolName);
		bool listPagesDestructive = registry.IsDestructive(PageListTool.ToolName);

		// Assert
		syncSchemasDestructive.Should().BeTrue(
			because: "sync-schemas is annotated Destructive = true");
		listPagesDestructive.Should().BeFalse(
			because: "list-pages is a read-only discovery tool and is not destructive");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies a read-only tool (list-pages) as retry-safe so the read-response deadline may bound it (ENG-93373).")]
	public void IsRetrySafe_ShouldBeTrue_WhenToolIsReadOnly() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool retrySafe = registry.IsRetrySafe(PageListTool.ToolName);

		// Assert
		retrySafe.Should().BeTrue(
			because: "list-pages is ReadOnly = true, the canonical retry-safe read");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies get-page (ReadOnly=false because it writes local .clio-pages files) as retry-safe: it is admitted by name because it reads from Creatio and a retry re-reads + overwrites (ENG-93373).")]
	public void IsRetrySafe_ShouldBeTrue_WhenToolIsGetPage() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool retrySafe = registry.IsRetrySafe(PageGetTool.ToolName);

		// Assert
		retrySafe.Should().BeTrue(
			because: "get-page reads from Creatio (its ReadOnly=false only reflects the local file write), so it is retry-safe");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies get-theme (ReadOnly=false because of its optional output-file write) as retry-safe: it is admitted by name because it reads from Creatio and a retry re-reads + rewrites (ENG-93373).")]
	public void IsRetrySafe_ShouldBeTrue_WhenToolIsGetTheme() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool retrySafe = registry.IsRetrySafe(GetThemeTool.ToolName);

		// Assert
		retrySafe.Should().BeTrue(
			because: "get-theme reads from Creatio (its ReadOnly=false only reflects the optional local file write), so it is retry-safe");
	}

	[Test]
	[Category("Unit")]
	[Description("Excludes an idempotent, non-destructive SERVER write (add-package-dependency) from retry-safe classification so the read deadline never bounds a server write (ENG-93373).")]
	public void IsRetrySafe_ShouldBeFalse_WhenToolIsIdempotentServerWrite() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act — add-package-dependency is ReadOnly=false, Destructive=false, Idempotent=true.
		bool retrySafe = registry.IsRetrySafe(AddPackageDependencyTool.AddPackageDependencyToolName);

		// Assert
		retrySafe.Should().BeFalse(
			because: "an idempotent server write is not safe to retry concurrently while an abandoned first call is still mutating the server");
	}

	[Test]
	[Category("Unit")]
	[Description("Excludes a destructive tool (sync-schemas) from retry-safe classification so it never gets the read deadline (it owns its own timeout contract) (ENG-93373).")]
	public void IsRetrySafe_ShouldBeFalse_WhenToolIsDestructive() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool retrySafe = registry.IsRetrySafe(SchemaSyncTool.ToolName);

		// Assert
		retrySafe.Should().BeFalse(
			because: "sync-schemas is Destructive = true, so a 'safe to retry' timeout would be wrong");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails closed for an unknown tool so it is never bounded on the assumption it is safe to abandon (ENG-93373).")]
	public void IsRetrySafe_ShouldFailClosed_WhenToolIsUnknown() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool retrySafe = registry.IsRetrySafe("definitely-not-a-tool");

		// Assert
		retrySafe.Should().BeFalse(
			because: "an unknown tool must not be assumed retry-safe");
	}

	// Two deliberately colliding tool types for the duplicate-name guard test below. They live in the
	// TEST assembly, so the production catalog stays collision-free while the guard is still provable.
	[McpServerToolType]
	private static class DuplicateNameToolTypeA {
		[McpServerTool(Name = "zz-duplicate-name-tool", Destructive = false)]
		[System.ComponentModel.Description("First declaration of a deliberately duplicated tool name.")]
		public static string RunA() => "a";
	}

	[McpServerToolType]
	private static class DuplicateNameToolTypeB {
		[McpServerTool(Name = "zz-duplicate-name-tool", Destructive = false)]
		[System.ComponentModel.Description("Second declaration of a deliberately duplicated tool name.")]
		public static string RunB() => "b";
	}

	[Test]
	[Category("Unit")]
	[Description("Throws on a duplicate MCP tool NAME instead of silently keeping the first declaration, so a rename can never ship as a second method (TC-U-05).")]
	public void Constructor_ShouldThrow_WhenTwoToolMethodsDeclareTheSameName() {
		// Arrange — scanning the TEST assembly picks up the two colliding fixture types above.
		IServiceProvider provider = Substitute.For<IServiceProvider>();
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>()).Returns(true);

		// Act
		Action act = () => _ = new McpToolInvokerRegistry(
			provider,
			typeof(McpToolInvokerRegistryTests).Assembly,
			featureToggle,
			JsonSerializerOptions.Default);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a duplicate tool name makes dispatch ambiguous and must fail fast at registry construction")
			.WithMessage("*Duplicate MCP tool name*");
	}

	[Test]
	[Category("Unit")]
	[Description("Derives read-only-ness from the tool's [McpServerTool(ReadOnly=...)] annotation: list-pages is read-only, sync-schemas is not (PR #984 review — IsReadOnly had no registry-level coverage while IsDestructive did).")]
	public void IsReadOnly_ShouldReflectToolAnnotation_WhenToolIsRegistered() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool listPagesReadOnly = registry.IsReadOnly(PageListTool.ToolName);
		bool syncSchemasReadOnly = registry.IsReadOnly(SchemaSyncTool.ToolName);

		// Assert
		listPagesReadOnly.Should().BeTrue(
			because: "list-pages is a read-only discovery tool and is annotated ReadOnly = true");
		syncSchemasReadOnly.Should().BeFalse(
			because: "sync-schemas writes schemas, so it must never be classified read-only");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails closed for an unknown tool so the durable gate confirms rather than runs it silently.")]
	public void IsReadOnly_ShouldFailClosed_WhenToolIsUnknown() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool result = registry.IsReadOnly("definitely-not-a-tool");

		// Assert
		result.Should().BeFalse(
			because: "an unknown tool must be treated as write-capable so the durable gate asks for " +
				"confirmation instead of executing it unchecked");
	}

	[TestCase("")]
	[TestCase("   ")]
	[TestCase(null)]
	[Category("Unit")]
	[Description("Fails closed for a blank tool name rather than throwing, matching IsDestructive's contract.")]
	public void IsReadOnly_ShouldFailClosed_WhenToolNameIsBlank(string? toolName) {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool result = registry.IsReadOnly(toolName!);

		// Assert
		result.Should().BeFalse(
			because: "there is no tool to classify, so the safe answer is write-capable");
	}

	[Test]
	[Category("Unit")]
	[Description("Trims the tool name before lookup, so a padded name is not mistaken for an unknown tool and silently gated.")]
	public void IsReadOnly_ShouldTrimToolName_BeforeLookup() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool result = registry.IsReadOnly($"  {PageListTool.ToolName}  ");

		// Assert
		result.Should().BeTrue(
			because: "the registry trims the name, so surrounding whitespace must not change the classification");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails closed for an unknown tool so the safe clio-run surface refuses it.")]
	public void IsDestructive_ShouldFailClosed_WhenToolIsUnknown() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		bool result = registry.IsDestructive("definitely-not-a-tool");

		// Assert
		result.Should().BeTrue(
			because: "an unknown tool must be treated as destructive so the safe surface refuses it");
	}

	[McpServerToolType]
	private static class UnannotatedToolType {
		public const string ToolName = "zz-unannotated-tool";

		[McpServerTool(Name = ToolName)]
		public static string Run() => "ok";
	}

	[McpServerToolType]
	private static class UnnamedToolType {
		[McpServerTool]
		public static string RunWithoutDeclaredName() => "ok";
	}

	private static McpToolInvokerRegistry BuildRegistryOver(params Type[] toolTypes) =>
		new(Substitute.For<IServiceProvider>(), toolTypes, JsonSerializerOptions.Default);

	[Test]
	[Category("Unit")]
	[Description("Answers names, hints and descriptions for the whole production catalog without building one tool: building all of them took more than half of a worker process's time (ENG-111106).")]
	public void MetadataQueries_ShouldBuildNoTool_OverFullCatalog() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		foreach (string toolName in registry.ToolNames) {
			registry.IsDestructive(toolName);
			registry.IsReadOnly(toolName);
			registry.IsRetrySafe(toolName);
			registry.TryGetDescription(toolName, out _);
		}

		// Assert
		registry.ToolNames.Should().NotBeEmpty(because: "the production catalog contains MCP tools");
		registry.BuiltToolCount.Should().Be(0,
			because: "the attributes answer these questions, and a tool that declares no Name would have to be built to learn it");
	}

	[Test]
	[Category("Unit")]
	[Description("Builds only the requested tool, once, even when many threads ask for it at the same time.")]
	public void TryGetTool_ShouldBuildTheRequestedToolOnce_WhenRequestedConcurrently() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();
		McpServerTool[] resolved = new McpServerTool[16];

		// Act
		Parallel.For(0, resolved.Length, index => {
			registry.TryGetTool(ODataReadTool.ToolName, out resolved[index]);
		});

		// Assert
		resolved.Should().NotContainNulls(because: "every caller asked for a registered tool");
		resolved.Distinct().Should().ContainSingle(because: "all callers share one built tool");
		registry.BuiltToolCount.Should().Be(1, because: "no other tool was requested");
	}

	[Test]
	[Category("Unit")]
	[Description("The name, hints and description read from the attributes equal the ones the SDK publishes for every production tool.")]
	public void MetadataQueries_ShouldMatchTheSdkBuiltTool_OverFullCatalog() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOverFullCatalog();

		// Act
		var mismatches = registry.ToolNames
			.Select(name => {
				registry.TryGetTool(name, out McpServerTool tool);
				registry.TryGetDescription(name, out string description);
				Tool published = tool.ProtocolTool;
				return (
					Declared: (name, registry.IsReadOnly(name), registry.IsDestructive(name), registry.IsRetrySafe(name), description),
					Published: (published.Name, published.Annotations?.ReadOnlyHint ?? false,
						published.Annotations?.DestructiveHint ?? true,
						McpReadDeadlineGate.IsRetrySafe(published.Name, published.Annotations),
						published.Description ?? string.Empty));
			})
			.Where(pair => pair.Declared != pair.Published)
			.ToArray();

		// Assert
		mismatches.Should().BeEmpty(
			because: "the gates and the index must answer what the client sees in the tool's own annotations");
	}

	[Test]
	[Category("Unit")]
	[Description("A tool that declares no hint is treated as destructive, write-capable and not retry-safe, and the SDK publishes no hint for it.")]
	public void MetadataQueries_ShouldFailClosed_WhenToolDeclaresNoHints() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOver(typeof(UnannotatedToolType));

		// Act
		bool isDestructive = registry.IsDestructive(UnannotatedToolType.ToolName);
		bool isReadOnly = registry.IsReadOnly(UnannotatedToolType.ToolName);
		bool isRetrySafe = registry.IsRetrySafe(UnannotatedToolType.ToolName);
		bool hasDescription = registry.TryGetDescription(UnannotatedToolType.ToolName, out string description);
		registry.TryGetTool(UnannotatedToolType.ToolName, out McpServerTool tool);

		// Assert
		isDestructive.Should().BeTrue(because: "an undeclared destructive hint means destructive");
		isReadOnly.Should().BeFalse(because: "an undeclared read-only hint means write-capable");
		isRetrySafe.Should().BeFalse(because: "a possibly destructive tool is never safe to retry");
		hasDescription.Should().BeTrue(because: "the tool is registered even though it declares no description");
		description.Should().BeEmpty(because: "the tool declares no description");
		(tool.ProtocolTool.Annotations?.DestructiveHint).Should().BeNull(
			because: "the fixture must stay a tool without hints for this test to mean anything");
	}

	[Test]
	[Category("Unit")]
	[Description("Registers a tool whose attribute declares no Name under the name the SDK derives for it.")]
	public void ToolNames_ShouldUseTheSdkDerivedName_WhenToolDeclaresNoName() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOver(typeof(UnnamedToolType));

		// Act
		string toolName = registry.ToolNames.Single();
		registry.TryGetTool(toolName, out McpServerTool tool);

		// Assert
		toolName.Should().NotBeNullOrWhiteSpace(because: "the SDK derives a name from the method");
		tool.ProtocolTool.Name.Should().Be(toolName, because: "clio-run must reach the tool by the name clients see");
	}

	[Test]
	[Category("Unit")]
	[Description("Reports an unknown tool as a miss with an empty description.")]
	public void TryGetDescription_ShouldReturnMiss_WhenToolIsUnknown() {
		// Arrange
		McpToolInvokerRegistry registry = BuildRegistryOver(typeof(UnannotatedToolType));

		// Act
		bool found = registry.TryGetDescription("definitely-not-a-tool", out string description);

		// Assert
		found.Should().BeFalse(because: "no such tool is registered");
		description.Should().BeEmpty(because: "an unknown tool has no description");
	}
}
