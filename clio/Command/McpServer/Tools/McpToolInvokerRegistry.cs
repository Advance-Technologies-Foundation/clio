using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Maps every registered MCP tool NAME to an invokable <see cref="McpServerTool"/> built over the
/// full feature-enabled tool catalog, so the generic <c>clio-run</c> / <c>clio-run-destructive</c>
/// executors can reach ANY MCP tool by name — including the long tail hidden from <c>tools/list</c>
/// in lazy mode and the ~42 MCP-only tools that have no CLI <c>[Verb]</c> (for example
/// <c>sync-schemas</c>, <c>odata-read</c>, <c>execute-esq</c>, <c>create-user-task</c>).
/// </summary>
/// <remarks>
/// This is the dispatch layer the executors resolve against, replacing the CLI-<c>[Verb]</c>-only
/// <c>ICommandOptionsRegistry</c> abstraction (which could never reach MCP-only tools). Lookups are
/// case-insensitive on the tool name.
/// </remarks>
public interface IMcpToolInvokerRegistry {
	/// <summary>
	/// Attempts to resolve the invokable <see cref="McpServerTool"/> for an MCP tool name.
	/// </summary>
	/// <remarks>
	/// The first call for a name builds the tool and its input schema; a failure to build it is thrown on every
	/// call for that name. To learn only a name, hint or description, use the other members: they build nothing.
	/// </remarks>
	/// <param name="toolName">The MCP tool name (the same name advertised in full-mode <c>tools/list</c>).</param>
	/// <param name="tool">The resolved tool when the lookup hits; otherwise <c>null</c>.</param>
	/// <returns><c>true</c> when a registered tool matches; otherwise <c>false</c> (no throw on miss).</returns>
	bool TryGetTool(string toolName, out McpServerTool tool);

	/// <summary>
	/// Determines whether the named tool is destructive, derived from its
	/// <c>[McpServerTool(Destructive = ...)]</c> annotation. An unknown tool fails CLOSED (treated as
	/// destructive) so it is refused on the safe <c>clio-run</c> surface.
	/// </summary>
	/// <param name="toolName">The MCP tool name.</param>
	/// <returns><c>true</c> when the tool is destructive or unknown; otherwise <c>false</c>.</returns>
	bool IsDestructive(string toolName);

	/// <summary>
	/// Determines whether the named tool is read-only, derived from its
	/// <c>[McpServerTool(ReadOnly = ...)]</c> annotation. An unknown tool — or one that leaves the hint
	/// unspecified — fails CLOSED (treated as write-capable), matching the MCP default for
	/// <c>readOnlyHint</c>.
	/// </summary>
	/// <remarks>
	/// This is the factual annotation, not a policy: the durable-invocation gate decides what to do with
	/// it. It is deliberately separate from <see cref="IsDestructive"/> because the two answer different
	/// questions — <c>readOnlyHint</c> is "does this tool mutate anything at all", while
	/// <c>destructiveHint</c> is "when it mutates, can the mutation destroy or overwrite existing state"
	/// (an additive-only write is correctly non-destructive per the MCP contract).
	/// </remarks>
	/// <param name="toolName">The MCP tool name.</param>
	/// <returns><c>true</c> only when the tool explicitly declares itself read-only; otherwise <c>false</c>.</returns>
	bool IsReadOnly(string toolName);

	/// <summary>
	/// Determines whether the named tool is retry-safe (read-only, or the get-page local-write read; never
	/// idempotent server writes, and excluding the get-app-info progress-streaming read), derived
	/// from its <c>[McpServerTool]</c> annotations via <see cref="McpReadDeadlineGate"/>. Used to decide
	/// whether an unmatched long-tail dispatch is eligible for the read-response deadline (ENG-93373). An
	/// unknown tool fails CLOSED (treated as NOT retry-safe) so it is never bounded on the assumption it is
	/// safe to abandon.
	/// </summary>
	/// <param name="toolName">The MCP tool name.</param>
	/// <returns><c>true</c> when the tool is retry-safe; otherwise <c>false</c> (including unknown).</returns>
	bool IsRetrySafe(string toolName);

	/// <summary>
	/// Reads the named tool's description without building the tool.
	/// </summary>
	/// <param name="toolName">The MCP tool name.</param>
	/// <param name="description">The declared description (empty when the tool declares none), or empty for an unknown tool.</param>
	/// <returns><c>true</c> when the tool is registered; otherwise <c>false</c>.</returns>
	bool TryGetDescription(string toolName, out string description);

	/// <summary>All registered MCP tool names, in discovery order.</summary>
	IReadOnlyCollection<string> ToolNames { get; }
}

/// <summary>
/// Builds the tool-name → <see cref="McpServerTool"/> map by reflecting <c>[McpServerTool]</c> methods
/// on the feature-enabled <c>[McpServerToolType]</c> classes and creating each tool through the SDK's
/// own <see cref="McpServerTool.Create(MethodInfo, object, McpServerToolCreateOptions)"/>. Because the
/// tools are SDK-built, invoking one reuses the SDK's argument binding and per-call DI instantiation —
/// the executor reaches the real tool method exactly as a direct <c>tools/call</c> would.
/// </summary>
/// <remarks>
/// The constructor reads names, hints and descriptions from the method's attributes only; a tool, and with it its
/// input schema, is built on the first <see cref="TryGetTool"/> for its name. Building every schema up front took
/// about half of the time of a per-call worker process, which needs a single tool (ENG-111106).
/// </remarks>
public sealed class McpToolInvokerRegistry : IMcpToolInvokerRegistry {
	private readonly Dictionary<string, ToolEntry> _tools;

	/// <summary>
	/// Builds the registry over the executing assembly using the supplied feature predicate and MCP
	/// serializer options, constructing tool instances from <paramref name="serviceProvider"/>.
	/// </summary>
	/// <param name="serviceProvider">
	/// The MCP root service provider used by the SDK to construct each tool-type instance per call
	/// (the same provider the SDK uses for the flat <c>WithTools</c> registration).
	/// </param>
	/// <param name="featureToggleService">The shared feature toggle rule gating each tool type.</param>
	public McpToolInvokerRegistry(
		IServiceProvider serviceProvider,
		IFeatureToggleService featureToggleService)
		: this(
			serviceProvider,
			Assembly.GetExecutingAssembly(),
			featureToggleService,
			BindingsModule.CreateMcpSerializerOptions()) {
	}

	/// <summary>
	/// Builds the registry from an explicit assembly + predicate + serializer options. Exposed for
	/// testability so a synthetic tool set can be injected without scanning the production assembly.
	/// </summary>
	/// <param name="serviceProvider">The provider used to construct tool-type instances per call.</param>
	/// <param name="assembly">The assembly to scan for <c>[McpServerToolType]</c> tool methods.</param>
	/// <param name="featureToggleService">The feature toggle rule gating each tool type.</param>
	/// <param name="serializerOptions">Serializer options governing tool argument marshalling.</param>
	/// <exception cref="ArgumentNullException">When any required argument is <c>null</c>.</exception>
	internal McpToolInvokerRegistry(
		IServiceProvider serviceProvider,
		Assembly assembly,
		IFeatureToggleService featureToggleService,
		JsonSerializerOptions serializerOptions)
		: this(serviceProvider, GetEnabledToolTypes(assembly, featureToggleService), serializerOptions) {
	}

	/// <summary>Builds the registry over an explicit set of tool types.</summary>
	/// <param name="serviceProvider">The provider used to construct tool-type instances per call.</param>
	/// <param name="toolTypes">The <c>[McpServerToolType]</c> classes whose tool methods to register.</param>
	/// <param name="serializerOptions">Serializer options governing tool argument marshalling.</param>
	/// <exception cref="ArgumentNullException">When any required argument is <c>null</c>.</exception>
	internal McpToolInvokerRegistry(
		IServiceProvider serviceProvider,
		IEnumerable<Type> toolTypes,
		JsonSerializerOptions serializerOptions) {
		ArgumentNullException.ThrowIfNull(serviceProvider);
		ArgumentNullException.ThrowIfNull(toolTypes);
		ArgumentNullException.ThrowIfNull(serializerOptions);

		_tools = new Dictionary<string, ToolEntry>(StringComparer.OrdinalIgnoreCase);

		McpServerToolCreateOptions createOptions = CreateToolOptions(serviceProvider, serializerOptions);

		foreach (Type toolType in toolTypes) {
			foreach (MethodInfo method in EnumerateToolMethods(toolType)) {
				ToolEntry entry = CreateEntry(method, () => CreateTool(method, toolType, serviceProvider, createOptions));
				string toolName = entry.Name;
				if (string.IsNullOrWhiteSpace(toolName)) {
					continue;
				}
				// Fail fast on a duplicate tool NAME rather than silently keeping the first one: two
				// [McpServerTool] methods advertising the same name make dispatch ambiguous and would let a
				// rename land as a silent second definition instead of a catalog alias. There are no
				// duplicate names in the production catalog today (verified), so this only fires on a
				// genuine authoring mistake — and because the MCP host resolves the registry EAGERLY right
				// after the container is built (BindingsModule.Register, registerMcpHost path; ValidateOnBuild
				// alone does not instantiate services), that mistake aborts host startup, not first dispatch.
				if (_tools.ContainsKey(toolName)) {
					throw new InvalidOperationException(
						$"Duplicate MCP tool name '{toolName}' is declared by more than one [McpServerTool] method. " +
						"Tool names must be unique; represent a renamed/legacy name as an entry in " +
						$"{nameof(IMcpToolCompatibilityCatalog)} instead of a second [McpServerTool] method.");
				}
				_tools[toolName] = entry;
			}
		}
	}

	/// <summary>How many tools have been built so far, for tests that guard against building the catalog up front.</summary>
	internal int BuiltToolCount => _tools.Values.Count(entry => entry.Tool.IsValueCreated);

	// Mirror the SDK's WithTools discovery (feature-enabled [McpServerToolType] classes, all their
	// [McpServerTool]-attributed instance/static methods), but always over the FULL enabled catalog
	// — never the lazy subset — so the long tail stays invokable even while hidden from tools/list.
	private static Type[] GetEnabledToolTypes(Assembly assembly, IFeatureToggleService featureToggleService) {
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(featureToggleService);
		return McpFeatureToggleFilter.GetEnabledTypes(
			assembly, typeof(McpServerToolTypeAttribute), featureToggleService.IsEnabled);
	}

	// An unspecified hint reads from the attribute as its MCP default: destructive, and not read-only. Both are the
	// fail-closed direction for the gates that ask.
	private static ToolEntry CreateEntry(MethodInfo method, Func<McpServerTool> createTool) {
		McpServerToolAttribute declaration = method.GetCustomAttribute<McpServerToolAttribute>();
		Lazy<McpServerTool> tool = new(createTool);
		// Only the SDK knows the name it derives for a method that declares none, so that tool is built now.
		string name = declaration.Name ?? tool.Value.ProtocolTool.Name;
		string description = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty;
		return new ToolEntry(name, description, declaration.ReadOnly, declaration.Destructive, tool);
	}

	private sealed record ToolEntry(
		string Name, string Description, bool IsReadOnly, bool IsDestructive, Lazy<McpServerTool> Tool);

	// Static tool methods need no target; instance methods are constructed per call from the request's
	// service provider (falling back to the registry's root provider), exactly as the SDK's WithTools
	// registration does, so the tool runs against the correct per-call DI graph.
	internal static McpServerTool CreateTool(
		MethodInfo method,
		Type toolType,
		IServiceProvider rootProvider,
		McpServerToolCreateOptions createOptions) {
		if (method.IsStatic) {
			return McpServerTool.Create(method, target: null, createOptions);
		}
		return McpServerTool.Create(
			method,
			request => ActivatorUtilities.CreateInstance(
				request.Services ?? rootProvider, toolType),
			createOptions);
	}

	/// <summary>
	/// The options every registry tool is created with. The SDK keeps the arguments it supplies itself out of the input
	/// schema through a table keyed by <see cref="ParameterInfo"/> object, then builds the schema from a second
	/// <see cref="MethodInfo.GetParameters"/> call. The runtime fills a method's parameter cache without a lock, so two
	/// threads reading it for the first time together can get different objects, and the table then misses:
	/// <c>server</c> and <c>requestContext</c> appeared as caller arguments. The schema filter here decides by type, which
	/// does not depend on which objects a thread got.
	/// </summary>
	/// <param name="serviceProvider">The provider tools are resolved from.</param>
	/// <param name="serializerOptions">Serializer options governing tool argument marshalling.</param>
	/// <returns>The create options.</returns>
	internal static McpServerToolCreateOptions CreateToolOptions(
		IServiceProvider serviceProvider,
		JsonSerializerOptions serializerOptions) {
		IServiceProviderIsService services = serviceProvider.GetService<IServiceProviderIsService>();
		return new() {
			Services = serviceProvider,
			SerializerOptions = serializerOptions,
			SchemaCreateOptions = new AIJsonSchemaCreateOptions {
				IncludeParameter = parameter => !IsSuppliedByHost(parameter, services),
				TransformSchemaNode = CloseRefusingRecord
			}
		};
	}

	// A record whose unknown keys clio refuses says so in its schema; every other object stays open, as clio binds it.
	// Only a node that lists the properties itself is closed: next to a $ref, additionalProperties false would refuse
	// every key, since the referenced properties do not count for it.
	private static JsonNode CloseRefusingRecord(AIJsonSchemaCreateContext context, JsonNode schema) {
		if (schema is JsonObject record && record.ContainsKey("properties") && !record.ContainsKey("$ref")
			&& context.TypeInfo.Type.IsDefined(typeof(RefusesUnknownKeysAttribute), inherit: false)) {
			record["additionalProperties"] = false;
		}
		return schema;
	}

	// The same rule as the SDK's parameter binding (AIFunctionMcpServerTool, ModelContextProtocol 2.2.0): the request's own
	// services, a registered service, or a keyed service.
	private static bool IsSuppliedByHost(ParameterInfo parameter, IServiceProviderIsService services) {
		Type type = parameter.ParameterType;
		return type == typeof(global::ModelContextProtocol.Server.McpServer)
			|| type == typeof(RequestContext<CallToolRequestParams>)
			|| type == typeof(IProgress<ProgressNotificationValue>)
			|| type == typeof(ClaimsPrincipal)
			|| services?.IsService(type) == true
			|| parameter.IsDefined(typeof(FromKeyedServicesAttribute), inherit: false);
	}

	internal static IEnumerable<MethodInfo> EnumerateToolMethods(Type toolType) {
		// Sonar S3011: BindingFlags.NonPublic is a deliberate, required accessibility bypass — NOT a leak.
		// This registry must enumerate EXACTLY the [McpServerTool] methods the SDK's own
		// WithTools(IEnumerable<Type>) registers, otherwise a tool reachable via tools/call would be
		// unreachable via clio-run dispatch (a parity regression). The SDK discovers tool methods with
		// `toolType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
		// BindingFlags.NonPublic)` (verified against ModelContextProtocol 1.4.0
		// McpServerBuilderExtensions.WithTools) — note the SDK does NOT pass DeclaredOnly, so a
		// [McpServerTool] method inherited from a base [McpServerToolType] is registered by the SDK; this
		// flag set is mirrored exactly (no DeclaredOnly) so inherited tools stay reachable via clio-run.
		// The reflected members are only filtered for [McpServerTool] and handed back to the SDK's
		// McpServerTool.Create; no private state is read or mutated.
#pragma warning disable S3011
		const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
			BindingFlags.Instance | BindingFlags.Static;
#pragma warning restore S3011
		return toolType.GetMethods(flags)
			.Where(method => method.GetCustomAttribute<McpServerToolAttribute>() is not null);
	}

	/// <inheritdoc />
	public IReadOnlyCollection<string> ToolNames => _tools.Keys;

	/// <inheritdoc />
	public bool TryGetTool(string toolName, out McpServerTool tool) {
		if (TryGetEntry(toolName, out ToolEntry entry)) {
			tool = entry.Tool.Value;
			return true;
		}
		tool = null;
		return false;
	}

	/// <inheritdoc />
	// Unknown tool → fail closed so the safe surface refuses it.
	public bool IsDestructive(string toolName) =>
		!TryGetEntry(toolName, out ToolEntry entry) || entry.IsDestructive;

	/// <inheritdoc />
	// Unknown tool → fail closed so the caller gates it rather than running it unchecked.
	public bool IsReadOnly(string toolName) =>
		TryGetEntry(toolName, out ToolEntry entry) && entry.IsReadOnly;

	/// <inheritdoc />
	// Unknown tool → fail closed so it is never bounded on the assumption it is safe to abandon.
	public bool IsRetrySafe(string toolName) =>
		TryGetEntry(toolName, out ToolEntry entry)
		&& McpReadDeadlineGate.IsRetrySafe(entry.Name, entry.IsReadOnly, entry.IsDestructive);

	/// <inheritdoc />
	public bool TryGetDescription(string toolName, out string description) {
		bool found = TryGetEntry(toolName, out ToolEntry entry);
		description = found ? entry.Description : string.Empty;
		return found;
	}

	private bool TryGetEntry(string toolName, out ToolEntry entry) {
		if (string.IsNullOrWhiteSpace(toolName)) {
			entry = null;
			return false;
		}
		return _tools.TryGetValue(toolName.Trim(), out entry);
	}
}
