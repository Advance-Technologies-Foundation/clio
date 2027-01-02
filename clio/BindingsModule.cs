#pragma warning disable CLIO001 // This is DI class, warning not applicable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using ATF.Repository;
using ATF.Repository.Providers;
using Clio.Command;
using Clio.Command.AddonSchemaDesigner;
using Clio.Command.SchemaTransfer;
using Clio.Command.ApplicationCommand;
using Clio.Command.BusinessRules;
using Clio.Command.ChainItems;
using Clio.Command.CreatioInstallCommand;
using Clio.Command.IdentityServiceDeployment;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Knowledge;
using Clio.Command.McpServer.Resources;
using Clio.Command.McpServer.Tools.MobilePageConverter;
using Clio.Command.PackageCommand;
using Clio.Command.ProcessModel;
using Clio.Command.PageModalSize;
using Clio.Command.RelatedPages;
using Clio.Command.EntityConnections;
using Clio.Command.RuntimeVerification;
using Clio.Command.SqlScriptCommand;
using Clio.Command.Branding;
using Clio.Command.Theming;
using Clio.Command.TIDE;
using Clio.Command.Update;
using Clio.Common;
using Clio.Common.Assertions;
using Clio.Common.db;
using Clio.Common.DeploymentStrategies;
using Clio.Common.McpWorker;
using Clio.Common.SystemServices;
using Clio.Common.Telemetry;
using Clio.Common.K8;
using Clio.Common.Kubernetes;
using Clio.Common.IIS;
using Clio.Common.Database;
using Clio.Common.ScenarioHandlers;
using Clio.Common.DataForge;
using Clio.Common.EntitySchema;
using Clio.ComposableApplication;
using Clio.Help;
using Clio.Package;
using Clio.Package.NuGet;
using Clio.Project;
using Clio.Project.NuGet;
using Clio.Query;
using Clio.Requests;
using Clio.Requests.Validators;
using Clio.Theming;
using Clio.Utilities;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Workspace;
using Clio.Workspaces;
using Clio.UserEnvironment;
using Clio.YAML;
using Creatio.Client;
using FluentValidation;
using k8s;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using FileSystem = System.IO.Abstractions.FileSystem;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio;

public enum BindingsModuleRegistrationProfile {
	Bootstrap,
	EnvironmentScoped
}

public class BindingsModule {

	#region Fields: Private

	public static string k8sDns = "127.0.0.1";
	private static readonly object BootstrapDiagnosticsSyncRoot = new();
	private static readonly Version DevelopmentKnowledgeBundleClioVersion = new(8, 1, 0);
	private static bool _bootstrapDiagnosticsLogged;
	private readonly IFileSystem _fileSystem;

	#endregion

	#region Constructors: Public

	private static readonly Clio.Theming.IGoogleFontsAvailabilityCache SharedGoogleFontsAvailabilityCache =
		new Clio.Theming.GoogleFontsAvailabilityCache(TimeProvider.System);

	// One for the process, like the Google Fonts memo: the MCP resolver builds a container per tenant and the session
	// cache evicts them, so a per-container cache would read the multi-megabyte $metadata again for every tenant and
	// after every eviction. Its key, the collection URL, names the service, so sharing it across tenants is safe.
	private static readonly IODataKeyTypeCache SharedODataKeyTypeCache = new ODataKeyTypeCache();

	public BindingsModule(IFileSystem fileSystem = null){
		_fileSystem = fileSystem;
	}

	#endregion

	#region Methods: Public

	/// <summary>
	/// Builds the clio dependency-injection container, validating the whole graph at build time
	/// (<c>ValidateOnBuild</c> + <c>ValidateScopes</c>).
	/// </summary>
	/// <param name="settings">
	/// The environment settings to bind, or <c>null</c> to resolve them from the bootstrap profile.
	/// </param>
	/// <param name="additionalRegistrations">
	/// An optional hook invoked after the core registrations so tests (and callers) can add or
	/// override services before the provider is built.
	/// </param>
	/// <param name="profile">
	/// The registration profile. Defaults to <see cref="BindingsModuleRegistrationProfile.Bootstrap"/>
	/// when <paramref name="settings"/> is <c>null</c>, otherwise
	/// <see cref="BindingsModuleRegistrationProfile.EnvironmentScoped"/>.
	/// </param>
	/// <param name="applyBootstrapRepairs">
	/// When <c>true</c> the settings bootstrap service may repair/migrate <c>appsettings.json</c>;
	/// pass <c>false</c> for read-only help/parser builds that must not write settings.
	/// </param>
	/// <param name="registerMcpHost">
	/// When <c>true</c> registers the Model Context Protocol stdio host (<c>AddMcpServer</c> +
	/// transport + request filters + per-primitive schema generation) and the
	/// <see cref="Command.McpServer.McpServerCommand"/> that depends on the resulting
	/// <c>McpServer</c> singleton. Defaults to <c>false</c> (fail-safe): every non-mcp CLI build, the
	/// bootstrap build, and the per-environment <c>ToolCommandResolver</c> builds never resolve
	/// <c>McpServer</c>, so they skip the host registration and its eager schema-generation cost. Set
	/// <c>true</c> ONLY on the single container build from which <see cref="Command.McpServer.McpServerCommand"/>
	/// is resolved. Do NOT derive this from a process-wide static inside this module — it must be
	/// threaded explicitly so a live MCP session's per-environment builds stay gated off.
	/// </param>
	/// <param name="validateGraph">
	/// When <c>true</c> (default) the provider is built with <c>ValidateOnBuild</c> + <c>ValidateScopes</c>
	/// so a scope/lifetime or missing-registration mistake fails fast. Pass <c>false</c> ONLY for the
	/// per-request ephemeral session-container builds on the credential-passthrough hot path of both MCP hosts
	/// (review): the <see cref="BindingsModuleRegistrationProfile.EnvironmentScoped"/> graph SHAPE is
	/// structurally invariant across tenants (only <see cref="EnvironmentSettings"/> values differ), so it
	/// is validated once via <see cref="ValidateEnvironmentScopedGraph"/> (at mcp-http host startup, and by a unit
	/// test for the stdio host) and re-validating on every rotating-token cache miss is pure startup-grade cost.
	/// Never pass <c>false</c> for a build whose graph shape is not already covered by that one-time validation.
	/// </param>
	/// <returns>The built (and, unless <paramref name="validateGraph"/> is <c>false</c>, validated) service provider.</returns>
	public IServiceProvider Register(EnvironmentSettings settings = null,
		Action<IServiceCollection> additionalRegistrations = null,
		BindingsModuleRegistrationProfile? profile = null,
		bool applyBootstrapRepairs = true,
		bool registerMcpHost = false,
		bool validateGraph = true){
		IServiceCollection services = new ServiceCollection();
		ISettingsRepository settingsRepository = RegisterInto(services, settings, profile, applyBootstrapRepairs);
		if (registerMcpHost) {
			services.AddTransient<McpServerCommand>();
			// A call may bring its own credentials in _meta. The one who starts a stdio host is the one who uses it, so
			// such a call keeps the files of this computer, as every other stdio call does.
			services.AddSingleton<Command.McpServer.ICredentialHeaderParser, Command.McpServer.CredentialHeaderParser>();
			services.AddSingleton<Command.McpServer.ICredentialContextAccessor, Command.McpServer.CallCredentialContextAccessor>();
			services.AddSingleton(new HostFilePolicy(AllowsHostFiles: true));
			// The durable (forgiving) unmatched-name handler is registered HERE — at the stdio call-site —
			// and deliberately NOT inside the transport-neutral RegisterMcpServer, which the unreleased
			// mcp-http host also calls (McpHttpServerCommand): the forgiving invocation contract is scoped
			// to the stdio transport only (ADR adr-mcp-durable-invocation, D1). The SDK invokes the handler
			// only on a ToolCollection miss, so advertised (resident) tools are never shadowed.
			RegisterMcpServer(services, settingsRepository, takesCallCredentials: true)
				.WithStdioServerTransport()
				.WithCallToolHandler(static (request, cancellationToken) =>
					request.Services.GetRequiredService<Command.McpServer.IMcpDurableCallToolHandler>()
						.HandleAsync(request, cancellationToken));
			// The invoker registry's constructor reflects every enabled [McpServerToolType], and
			// it keeps each tool it has built. The assembly-scan transient registration would repeat the scan
			// and lose the built tools on every call (and the unmatched-name path resolves it
			// twice: handler + executor). Pin both the registry and the compatibility catalog as
			// singletons for the host's lifetime; the tool surface is fixed at process start anyway
			// (tools/list is registered once), so a singleton also makes feature-flag reads consistent
			// for the whole session.
			// ORDERING DEPENDENCY: both types are ALSO auto-registered as transients by the reflection
			// interface-scan inside RegisterInto (they implement Clio.* interfaces). These AddSingleton
			// calls win only because RegisterInto ran earlier (line above) — last-registration-wins. If the
			// scan were ever moved after this block, the lifetime would silently revert to transient and
			// rescan every tool method on each unmatched-name call. Keep this block after RegisterInto.
			services.AddSingleton<Command.McpServer.Tools.IMcpToolInvokerRegistry,
				Command.McpServer.Tools.McpToolInvokerRegistry>();
			services.AddSingleton<Command.McpServer.IMcpToolCompatibilityCatalog,
				Command.McpServer.McpToolCompatibilityCatalog>();
			// ENG-100157: the counting meter replaces the inert default RegisterInto installs, and ONLY here.
			// A stdio process is one agent session and this is its one host container, so a container
			// singleton is the session's count. mcp-http never enters this block and keeps the inert meter:
			// it serves many sessions from one process, where one count would stamp a session's cost on
			// another session's events. Same ORDERING DEPENDENCY as the two singletons above.
			services.AddSingleton<IServedContentMeter, ServedContentMeter>();
			// The execution-metadata reader and the execution router are deliberately NOT registered here.
			// "One routing authority per host" must hold on BOTH transports, and this block runs for the
			// stdio host only — mcp-http builds its graph from RegisterInto + RegisterMcpServer and never
			// enters it. Both live in RegisterInto (transport-neutral) and are skip-listed out of the
			// assembly auto-scan, so neither host can end up with a per-resolution transient copy of the
			// routing rule (ENG-95262 Stage 4b, ADR §9).
		}
		additionalRegistrations?.Invoke(services);
		ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions {
			ValidateOnBuild = validateGraph,
			ValidateScopes = validateGraph
		});
		if (registerMcpHost) {
			// Fail-fast validation of the durable-invocation surface. ValidateOnBuild verifies the DI
			// graph's call sites but does NOT instantiate transients/singletons, so a malformed
			// compatibility catalog (duplicate canonical/alias) or a duplicate MCP tool NAME would
			// otherwise surface only on the first tools/call. Resolving both here makes a malformed
			// surface abort HOST STARTUP instead — the constructors throw on any collision.
			provider.GetRequiredService<Command.McpServer.IMcpToolCompatibilityCatalog>();
			provider.GetRequiredService<Command.McpServer.Tools.IMcpToolInvokerRegistry>();
			// Warms the reflected execution-metadata map once at host startup rather than on the first
			// routing question, and is the resolution that keeps the RegisterInto registration from reading
			// as dead (CLIO005) while Stage 1 has no routing consumer yet.
			provider.GetRequiredService<Command.McpServer.IMcpToolExecutionMetadataReader>();
			// Resolving the router at STARTUP rather than on the first dispatch: it is the authority three
			// dispatch sites depend on, so a mis-declared route (a missing metadata-reader registration, a
			// wrong lifetime) must abort host startup instead of surfacing as a failed tool call mid-session.
			// Constructing it also warms the reflected metadata map it reads.
			provider.GetRequiredService<Command.McpServer.IMcpExecutionRouter>();
		}
		return provider;
	}

	/// <summary>
	/// Validates the <see cref="BindingsModuleRegistrationProfile.EnvironmentScoped"/> graph SHAPE once —
	/// builds a representative environment-scoped container with <c>ValidateOnBuild</c> + <c>ValidateScopes</c>
	/// and disposes it. Called once at mcp-http host startup, and by a unit test for the stdio host, so the
	/// per-request ephemeral builds can skip per-build validation (review) while a scope/lifetime or
	/// missing-registration mistake in that profile still fails fast rather than on the first passthrough
	/// request. The representative settings
	/// are non-connecting (a loopback URI); validation reflects over the graph without any Creatio round-trip
	/// because every client is registered lazily.
	/// </summary>
	/// <param name="fileSystem">The file system to read the settings from; the real one when it is not given.</param>
	public static void ValidateEnvironmentScopedGraph(IFileSystem fileSystem = null) {
		EnvironmentSettings representative = new() { Uri = $"{Uri.UriSchemeHttp}://localhost", IsNetCore = true };
		IServiceProvider probe = new BindingsModule(fileSystem).Register(
			representative, profile: BindingsModuleRegistrationProfile.EnvironmentScoped, validateGraph: true);
		(probe as IDisposable)?.Dispose();
	}

	/// <summary>
	/// Registers all clio services into the supplied <paramref name="services"/> collection without
	/// building the provider. Use <see cref="Register"/> for a self-contained build; call this method
	/// directly when injecting clio's DI graph into an external host (e.g.
	/// <c>WebApplicationBuilder.Services</c> for the HTTP MCP transport).
	/// </summary>
	/// <returns>The <see cref="ISettingsRepository"/> needed by <see cref="RegisterMcpServer"/>.</returns>
	internal ISettingsRepository RegisterInto(
		IServiceCollection services,
		EnvironmentSettings settings = null,
		BindingsModuleRegistrationProfile? profile = null,
		bool applyBootstrapRepairs = true) {
		BindingsModuleRegistrationProfile registrationProfile = profile
			?? (settings is null ? BindingsModuleRegistrationProfile.Bootstrap : BindingsModuleRegistrationProfile.EnvironmentScoped);
		RegisterAssemblyInterfaceTypes(services);
		services.AddTransient(sp => new EntitySchemaColumnResolvers(
			sp.GetRequiredService<IEntitySchemaDefaultValueSourceResolver>(),
			sp.GetRequiredService<ILookupDefaultDisplayValueResolver>(),
			sp.GetRequiredService<IEntitySchemaCaptionCultureResolver>(),
			sp.GetRequiredService<Clio.Command.Localization.ICultureAvailabilityGuard>(),
			sp.GetRequiredService<IInheritedLookupOverride>(),
			sp.GetRequiredService<IReplacingLayerPermissionSwitches>(),
			sp.GetRequiredService<IMissingReferenceSchemaExplainer>()));
		services.AddSingleton<IWorkspacePathBuilder, WorkspacePathBuilder>();
		services.AddTransient<IVsProjectFactory, VsProjectFactory>();
		services.AddTransient<ICreatioPkgProjectCreator, CreatioPkgProjectCreator>();
		services.AddSingleton<ILogger>(ConsoleLogger.Instance);
		services.AddSingleton<IDbOperationLogContextAccessor, DbOperationLogContextAccessor>();
		services.AddSingleton<IDbOperationLogSessionFactory, DbOperationLogSessionFactory>();
		services.AddTransient<IContainerRegistryCredentialProvider, ContainerRegistryCredentialProvider>();
		services.AddHttpClient();
		services.AddTransient<IRingDistributionService, RingDistributionService>();
		services.AddTransient<RingCommand>();
		services.AddHttpClient<IContainerRegistryPreflightService, ContainerRegistryPreflightService>();
		services.AddSingleton(SharedGoogleFontsAvailabilityCache);
		services.AddHttpClient<Clio.Theming.IGoogleFontsCatalog, Clio.Theming.GoogleFontsCatalog>()
			.ConfigureHttpClient(client => {
				client.Timeout = Clio.Theming.GoogleFontsCatalog.ProbeTimeout;
				client.DefaultRequestHeaders.UserAgent.TryParseAdd("clio");
			})
			.ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler {
				UseCookies = false,
				AllowAutoRedirect = false
			});
		// Named HttpClient for the component-registry CDN + docs pipelines. Timeout is
		// configured once here so callers never mutate HttpClient.Timeout after construction
		// (avoids `InvalidOperationException` on reused instances and races on a shared
		// mutable property — see code-review #1 on PR #599).
		services.AddHttpClient(ComponentRegistryClient.HttpClientName)
			.ConfigureHttpClient(client => client.Timeout = ComponentRegistryClient.CdnFetchTimeout);
		// Named HttpClient for background telemetry uploads — same registration-time-only
		// timeout rule as the component-registry client above.
		services.AddHttpClient(TelemetryFlushService.HttpClientName)
			.ConfigureHttpClient(client => client.Timeout = TelemetryFlushService.PostTimeout);
		// Dedicated client for the unauthenticated sysenums.js fetch (ENG-95412 enumVocabulary). Timeout is 120s
		// (a cold stand's first hit measured 29-92s in the field; a probe-sized timeout would misreport a merely-slow
		// stand as unreachable). AllowAutoRedirect=false + UseCookies=false match the auth/upload clients above — an
		// unauthenticated GET to an operator-registered host has no reason to follow a redirect. The response-size
		// cap is a defence-in-depth bound: sysenums.js is a small static file (~50KB today), so a multi-megabyte
		// response is itself the signal something is wrong, well before the brace-matched parser would need to look at it.
		// Dedicated client for the unauthenticated runtime-detection probes of reg-web-app. AllowAutoRedirect=false
		// is load-bearing, not hygiene: a .NET Framework site answers /0/Login/NuiLogin.aspx with a 302 to the same
		// page off the site root, and detection reads a 404 as proof that a runtime is absent — so following the
		// redirect would let the status of a different URL convict the wrong runtime. Timeout is set here, once,
		// under the same rule as the clients above.
		// S4830: accepting any certificate is deliberate here for the same reason the availability probe
		// below does it (PR #1429 review). reg-web-app registers a stand that every LATER request reaches
		// through creatio.client, which trusts any certificate. A probe that validates would refuse exactly
		// the self-signed dev stands the command exists to register, and detection would read the absent
		// HTTP response as "the runtime is absent" - so a certificate this product otherwise accepts would
		// convict a runtime that is running. The two probes against a Creatio stand must agree on trust.
#pragma warning disable S4830
		services.AddHttpClient(EnvironmentRuntimeDetectionService.HttpClientName)
			.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(10))
			.ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler {
				UseCookies = false,
				AllowAutoRedirect = false,
				ServerCertificateCustomValidationCallback = (_, _, _, _) => true
			});
#pragma warning restore S4830
		services.AddHttpClient(ClassicEnumVocabularyResolver.HttpClientName)
			.ConfigureHttpClient(client => {
				client.Timeout = TimeSpan.FromSeconds(120);
				client.MaxResponseContentBufferSize = 10 * 1024 * 1024;
			})
			.ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler {
				UseCookies = false,
				AllowAutoRedirect = false
			});
		// Dedicated client for the compile-completion availability probe (#1422). It accepts any server
		// certificate on purpose: every other request this feature makes - the compile POST and the verdict
		// read - goes through creatio.client, which trusts any certificate (see the remarks on
		// HealthCheckCommand.HttpMessageHandlerFactory). With the default client the probe would be the only
		// part that validates, so on a self-signed stand it would fail forever, EnvironmentReachable would
		// never be true, both completion rules would be disabled and an ordinary build would wait out the
		// full timeout and exit 1. Redirects are not followed: a 302 to the login page already proves the
		// application is answering, and following it only spends time the probe is sampled on.
		// S4830: accepting any certificate is the deliberate behaviour described above - the probe must
		// reach exactly the stands creatio.client already reaches, including self-signed ones, or the
		// feature reports a healthy stand as unreachable.
#pragma warning disable S4830
		services.AddHttpClient(Clio.Common.EnvironmentAvailabilityProbe.HttpClientName)
			.ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler {
				AllowAutoRedirect = false,
				UseCookies = false,
				ServerCertificateCustomValidationCallback = (_, _, _, _) => true
			});
#pragma warning restore S4830

		ISettingsBootstrapService settingsBootstrapService = new SettingsBootstrapService(_fileSystem, applyBootstrapRepairs);
		SettingsBootstrapResult bootstrapResult = settingsBootstrapService.GetResult();
		// RealInteractiveConsole fails closed on redirected stdin (MCP stdio / CI), so this single
		// composition-root binding is correct for both the interactive CLI and the per-environment
		// MCP containers that ToolCommandResolver builds from BindingsModule.
		IInteractiveConsole interactiveConsole = new RealInteractiveConsole();
		services.AddSingleton<IInteractiveConsole>(interactiveConsole);
		SettingsRepository settingsRepository = new(_fileSystem, settingsBootstrapService, interactiveConsole);
		services.AddSingleton<ISettingsBootstrapService>(settingsBootstrapService);
		services.AddSingleton<ISettingsRepository>(settingsRepository);
		LogBootstrapDiagnostics(registrationProfile, bootstrapResult.Report);

		EnvironmentSettings activeSettings = ResolveActiveSettings(settings, registrationProfile, bootstrapResult);

		if (activeSettings is not null) {
			RegisterActiveEnvironmentServices(services, activeSettings);
		}

		services.AddTransient<IKubernetes>(_ => CreateKubernetesClient());

		// NoReauthExecutor is the ONLY DI-resolved IReauthExecutor: it is injected into
		// ApplicationClientFactory to build the credential-passthrough (bearer) client, which must
		// never re-login. It does NOT hijack reauth globally — the login/password + OAuth paths use
		// CreatioClientAdapter's own internal closure-based ReauthExecutor (not resolved from DI).
		services.AddSingleton<IReauthExecutor, NoReauthExecutor>();

		services.AddTransient<IKubernetesClient, KubernetesClient>();
		services.AddTransient<K8ContextValidator>();
		services.AddTransient<IK8ServiceResolver, K8ServiceResolver>();
		services.AddTransient<IK8DatabaseDiscovery, K8DatabaseDiscovery>();
		services.AddTransient<IDatabaseConnectivityChecker, DatabaseConnectivityChecker>();
		services.AddTransient<IDatabaseCapabilityChecker, DatabaseCapabilityChecker>();
		services.AddTransient<IRedisDatabaseSelector, RedisDatabaseSelector>();
		services.AddTransient<K8DatabaseAssertion>();
		services.AddTransient<K8RedisAssertion>();
		services.AddTransient<Common.Assertions.FsPathAssertion>();
		services.AddTransient<Common.Assertions.FsPermissionAssertion>();
		services.AddTransient<ILocalDatabaseAssertion, LocalDatabaseAssertion>();
		services.AddTransient<ILocalRedisAssertion, LocalRedisAssertion>();
		services.AddTransient<k8Commands>();
		services.AddTransient<IInfrastructurePathProvider, InfrastructurePathProvider>();
		services.AddTransient<IDeployCreatioDefaultsResolver, DeployCreatioDefaultsResolver>();
		services.AddTransient<InstallerCommand>();
		services.AddTransient<PinCertificateCommand>();
		services.AddTransient<DeployIdentityCommand>();
		services.AddTransient<UninstallIdentityCommand>();
		services.AddTransient<IIdentityReferenceCleanup, IdentityReferenceCleanup>();
		services.AddTransient<IIdentityServiceLifecycle, IdentityServiceLifecycle>();
		services.AddTransient<IIdentityServiceArchiveResolver, IdentityServiceArchiveResolver>();
		services.AddTransient<IIdentityServiceCreatioClient, IdentityServiceCreatioClient>();
		services.AddTransient<IIdentityServiceRoleGrantService, IdentityServiceRoleGrantService>();
		services.AddTransient<IIdentityServiceSystemUserResolver, IdentityServiceSystemUserResolver>();
		services.AddTransient<IIdentityServiceDeploymentService, IdentityServiceDeploymentService>();
		services.AddSingleton<Command.OAuthAppConfiguration.IIdentityServerUrlResolver, Command.OAuthAppConfiguration.IdentityServerUrlResolver>();
		services.AddTransient<Command.OAuthAppConfiguration.IIdentityServerProbe, Command.OAuthAppConfiguration.IdentityServerProbe>();
		services.AddTransient<Command.OAuthAppConfiguration.GetIdentityServiceConfigCommand>();
		services.AddTransient<Command.OAuthAppConfiguration.ResolveOAuthSystemUserCommand>();
		services.AddTransient<Command.OAuthAppConfiguration.CreateOAuthTechnicalUserCommand>();
		services.AddTransient<Command.OAuthAppConfiguration.CreateServerToServerOAuthAppCommand>();
		services.AddTransient<Command.OAuthAppConfiguration.VerifyOAuthAppCommand>();
		services.AddTransient<IDockerTemplatePathProvider, DockerTemplatePathProvider>();
		services.AddTransient<IBuildDockerImageService, BuildDockerImageService>();
		services.AddHttpClient<ICodeServerArchiveCache, CodeServerArchiveCache>();

		if (_fileSystem is not null) {
			services.AddSingleton(_fileSystem);
		}
		else {
			services.AddTransient<IFileSystem, FileSystem>();
		}

		services.AddTransient<Clio.Command.RecordRights.GetRecordRightsCommand>();
		services.AddTransient<Clio.Command.RecordRights.SetRecordRightsCommand>();
		services.AddTransient<Clio.Command.ObjectRights.SetObjectRightsCommand>();
		services.AddTransient<Clio.Command.ObjectRights.GetObjectRightsCommand>();
		services.AddTransient<Clio.Command.ObjectRights.GetColumnRightsCommand>();
		services.AddTransient<Clio.Command.ObjectRights.SetColumnRightsCommand>();
		services.AddTransient<Clio.Command.ObjectRights.SetDefaultRecordRightsCommand>();
		services.AddTransient<Clio.Command.ObjectRights.ApplyDefaultRecordRightsCommand>();
		services.AddTransient<Clio.Common.ObjectRights.IObjectRecordCounter, Clio.Common.ObjectRights.ObjectRecordCounter>();
		services.AddTransient<Clio.Command.ObjectRights.IRecordRightsActualization, Clio.Command.ObjectRights.RecordRightsActualizationClient>();
		services.AddTransient<Clio.Command.ObjectRights.IConnectedObjectsResolver, Clio.Command.ObjectRights.ConnectedObjectsResolver>();
		services.AddTransient<Clio.Command.ObjectRights.IObjectRightsPackageBinder, Clio.Command.ObjectRights.ObjectRightsPackageBinder>();
		services.AddTransient<Clio.Command.ObjectRights.IUnboundRoleFinder, Clio.Command.ObjectRights.UnboundRoleFinder>();
		services.AddTransient<Clio.Command.ObjectRights.IOperationPermissionsSwitchStore, Clio.Command.ObjectRights.OperationPermissionsSwitchStore>();
		services.AddTransient<Clio.Command.Administration.ManageUserCommand>();
		services.AddTransient<Clio.Command.Administration.IRolePackageBinder, Clio.Command.Administration.RolePackageBinder>();
		services.AddTransient<Clio.Command.Administration.ManageRoleCommand>();
		services.AddTransient<Clio.Command.Administration.ManageAccessCommand>();
		services.AddTransient<Clio.Command.Administration.ManageLicenseCommand>();
		services.AddTransient<Clio.Common.IFileSystem, Clio.Common.FileSystem>();
		// Issue #1462 - the resident-MCP-host presence marker the startup update check consults, and the
		// process-liveness seam that keeps a marker left by a killed host from deferring updates forever.
		// SINGLETON because both are stateless answers about this machine, and the CLI reads them once per
		// run: a transient copy would buy nothing and the explicit pair states the intended lifetime
		// instead of inheriting the assembly scan's transient default.
		services.AddSingleton<IProcessLivenessProbe, ProcessLivenessProbe>();
		services.AddSingleton<IMcpHostPresenceRegistry, McpHostPresenceRegistry>();
		services.AddTransient<IFileSecurityHardening, FileSecurityHardening>();
		services.AddTransient<Clio.Common.BrowserSession.IBrowserSessionCache, Clio.Common.BrowserSession.BrowserSessionCache>();
		services.AddTransient<Clio.Common.BrowserSession.IBrowserSessionService>(sp =>
			new Clio.Common.BrowserSession.BrowserSessionService(
				sp.GetRequiredService<IApplicationClientFactory>(),
				sp.GetRequiredService<Clio.Common.BrowserSession.IBrowserSessionCache>(),
				sp.GetRequiredService<Clio.Common.IFileSystem>()));
		services.AddTransient<Clio.Common.BrowserSession.IChromiumLocator, Clio.Common.BrowserSession.ChromiumLocator>();
		services.AddTransient<Clio.Common.BrowserSession.IAuthenticatedBrowserLauncher, Clio.Common.BrowserSession.AuthenticatedBrowserLauncher>();
		services.AddTransient<Clio.Common.BrowserSession.IHeadlessBrowserLauncher, Clio.Common.BrowserSession.HeadlessBrowserLauncher>();
		services.AddTransient<Clio.Common.BrowserSession.IPipeBrowserSpawner, Clio.Common.BrowserSession.PipeBrowserSpawner>();
		services.AddTransient<Clio.Common.BrowserSession.IBrowserCacheLocator, Clio.Common.BrowserSession.BrowserCacheLocator>();
		services.AddTransient<Clio.Common.BrowserSession.IHeadlessShellSource, Clio.Common.BrowserSession.ChromeForTestingHeadlessShellSource>();
		services.AddTransient<Clio.Common.BrowserSession.IHeadlessShellInstaller, Clio.Common.BrowserSession.HeadlessShellInstaller>();
		// The browser download honours HTTPS_PROXY / HTTP_PROXY / NO_PROXY even in MCP mode, where the default proxy is
		// cleared for calls to Creatio (see AmbientProxy). Its time is bounded by the installer's own budget.
		services.AddHttpClient(Clio.Common.BrowserSession.HeadlessShellInstaller.HttpClientName)
			.ConfigureHttpClient(client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan)
			.ConfigurePrimaryHttpMessageHandler(Clio.Common.BrowserSession.HeadlessShellInstaller.CreateHttpHandler);
		services.AddTransient<Clio.Common.BrowserSession.IPageSmokeBrowserResolver, Clio.Common.BrowserSession.PageSmokeBrowserResolver>();
		services.AddSingleton<IOAuthTokenStore, OAuthTokenStore>();
		services.AddSingleton<IOAuthAuthorizationCodeService, OAuthAuthorizationCodeService>();
		IDeserializer deserializer = new DeserializerBuilder()
			.WithNamingConvention(UnderscoredNamingConvention.Instance)
			.IgnoreUnmatchedProperties()
			.Build();
		ISerializer serializer = new SerializerBuilder()
			.WithNamingConvention(UnderscoredNamingConvention.Instance)
			.ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitDefaults | DefaultValuesHandling.OmitEmptyCollections)
			.Build();
		services.AddSingleton(deserializer);
		services.AddSingleton(serializer);

		services.AddTransient<IProcessExecutor, ProcessExecutor>();
		services.AddTransient<IDotnetExecutor, DotnetExecutor>();
		services.AddTransient<IPackageUtilities, PackageUtilities>();
		services.AddKeyedTransient<IFollowupUpChainItem, DconfChainItem>(nameof(DconfChainItem));
		services.AddTransient<IFollowUpChain, FollowUpChain>();
		services.AddTransient<FeatureCommand>();
		services.AddTransient<IFeatureStateService, FeatureStateService>();
		services.AddTransient<SetFileContentStorageConnectionStringCommand>();
		services.AddTransient<SysSettingsCommand>();
		services.AddTransient<IDownloadSysSettingFileService, DownloadSysSettingFileService>();
		services.AddTransient<DownloadSysSettingFileCommand>();
		services.AddTransient<UpdateSysSettingDefinitionCommand>();
		services.AddTransient<DeleteSysSettingCommand>();
		services.AddTransient<CreateSubAgentCommand>();
		services.AddTransient<ModifySubAgentCommand>();
		services.AddTransient<GetSubAgentCommand>();
		services.AddTransient<IPrintableFiles, PrintableFiles>();
		services.AddTransient<IPrintableTemplateUploader, PrintableTemplateUploader>();
		services.AddTransient<IPrintableTemplateDownloader, PrintableTemplateDownloader>();
		services.AddTransient<IPrintableReportGenerator, PrintableReportGenerator>();
		services.AddTransient<UploadPrintableTemplateCommand>();
		services.AddTransient<DownloadPrintableTemplateCommand>();
		services.AddTransient<GeneratePrintableCommand>();
		services.AddTransient<IPackageEditabilityCheck, PackageEditabilityCheck>();
		services.AddTransient<IPrintableColumnReferenceReader, PrintableColumnReferenceReader>();
		services.AddTransient<IPrintableBindingReader, PrintableBindingReader>();
		services.AddTransient<IPrintableColumnCheck, PrintableColumnCheck>();
		services.AddTransient<IPrintableBinder, PrintableBinder>();
		services.AddTransient<BindPrintableCommand>();
		services.AddTransient<BuildInfoCommand>();
		services.AddTransient<BuildDockerImageCommand>();
		services.AddTransient<InstallSkillsCommand>();
		services.AddTransient<UpdateSkillCommand>();
		services.AddTransient<DeleteSkillCommand>();
		services.AddTransient<BuildThemeCommand>();
		services.AddTransient<PushPackageCommand>();
		services.AddTransient<InstallApplicationCommand>();
		// Singleton so its per-key SemaphoreSlim registry is process-wide (shared across the CLI verb and the
		// MCP tool); injected into ApplicationSectionCreateService, so it stays CLIO005-alive (ENG-93089).
		services.AddSingleton<ISectionCreateSerializationGuard, SectionCreateSerializationGuard>();
		services.AddTransient<IApplicationSectionCreateService, ApplicationSectionCreateService>();
		services.AddTransient<CreateAppSectionCommand>();
		services.AddTransient<IApplicationSectionUpdateService, ApplicationSectionUpdateService>();
		services.AddTransient<IApplicationSectionLocalizationClient, ApplicationSectionLocalizationClient>();
		services.AddTransient<ISectionLocalizationPlanner, SectionLocalizationPlanner>();
		services.AddTransient<Clio.Command.Localization.ICreatioCultureCatalogFactory, Clio.Command.Localization.CreatioCultureCatalogFactory>();
		services.AddTransient<UpdateAppSectionCommand>();
		services.AddTransient<IAddonSchemaDesignerClient, AddonSchemaDesignerClient>();
		services.AddTransient<ISchemaTransferClient, SchemaTransferClient>();
		services.AddTransient<ISchemaBundleStore, SchemaBundleStore>();
		services.AddTransient<IPageSchemaResolver, PageSchemaResolver>();
		services.AddTransient<IEntityAddonTargetResolver, EntityAddonTargetResolver>();
		services.AddTransient<IRelatedPageSchemaResolver, RelatedPageSchemaResolver>();
		services.AddTransient<IRelatedPageRoleSupportProbe, RelatedPageRoleSupportProbe>();
		services.AddTransient<IRelatedPageRoleResolver, RelatedPageRoleResolver>();
		services.AddTransient<IRelatedPageAddonService, RelatedPageAddonService>();
		services.AddTransient<IPageModalSizeService, PageModalSizeService>();
		services.AddTransient<IAppearanceSettingsLayerLocator, AppearanceSettingsLayerLocator>();
		services.AddTransient<IEntityConnectionsAddonMetadata, EntityConnectionsAddonMetadata>();
		services.AddTransient<IEntityConnectionsReader, EntityConnectionsReader>();
		services.AddTransient<IEntityConnectionsService, EntityConnectionsService>();
		services.AddTransient<IBusinessRuleAddonService, BusinessRuleAddonService>();
		services.AddTransient<IBusinessRulePackageResolver, BusinessRulePackageResolver>();
		services.AddTransient<IBusinessRuleFormulaValidationService, BusinessRuleFormulaValidationService>();
		services.AddTransient<IBusinessRuleLookupReferenceValidator, BusinessRuleLookupReferenceValidator>();
		services.AddTransient<IBusinessRuleValidator, BusinessRuleValidator>();
		services.AddTransient<IEntityBusinessRuleSchemaProvider, EntityBusinessRuleSchemaProvider>();
		services.AddTransient<Clio.Command.Filters.IEsqFilterSemanticValidatorFactory, Clio.Command.Filters.EsqFilterSemanticValidatorFactory>();
		services.AddTransient<Clio.Command.Filters.IWidgetFilterValidator, Clio.Command.Filters.WidgetFilterValidator>();
		services.AddTransient<IEntityBusinessRuleAttributeProvider, EntityBusinessRuleAttributeProvider>();
		services.AddTransient<IEntityBusinessRuleService, EntityBusinessRuleService>();
		services.AddTransient<IPageBusinessRuleSchemaProvider, PageBusinessRuleSchemaProvider>();
		services.AddTransient<IPageBusinessRuleAttributeProvider, PageBusinessRuleAttributeProvider>();
		services.AddTransient<IPageBusinessRuleElementProvider, PageBusinessRuleElementProvider>();
		services.AddTransient<IPageBusinessRuleValidator, PageBusinessRuleValidator>();
		services.AddTransient<IPageBusinessRuleService, PageBusinessRuleService>();
		services.AddTransient<ISysSettingConditionOperandResolver, SysSettingConditionOperandResolver>();
		// Routed through CreateFeatureToggleService so a WORKER child reads the parent's frozen generation
		// instead of appsettings.json. This registration and the one inside RegisterMcpServer must stay on the
		// same factory: the first gates which verbs the parser accepts, the second gates which MCP primitives
		// are registered, and the two disagreeing is exactly the defect the frozen generation prevents.
		services.AddTransient<IFeatureToggleService>(sp =>
			CreateFeatureToggleService(sp.GetRequiredService<ISettingsRepository>()));
		services.AddTransient<IApplicationSectionDeleteService, ApplicationSectionDeleteService>();
		services.AddTransient<DeleteAppSectionCommand>();
		services.AddTransient<IListUserTasksService, ListUserTasksService>();
		services.AddTransient<ListUserTasksCommand>();
		services.AddTransient<ICreateBusinessProcessService, CreateBusinessProcessService>();
		services.AddTransient<CreateBusinessProcessCommand>();
		services.AddTransient<IModifyBusinessProcessService, ModifyBusinessProcessService>();
		services.AddTransient<ModifyBusinessProcessCommand>();
		services.AddTransient<IModifyProcessAsNewVersionService, ModifyProcessAsNewVersionService>();
		services.AddTransient<ModifyProcessAsNewVersionCommand>();
		services.AddTransient<ISetActiveProcessVersionService, SetActiveProcessVersionService>();
		services.AddTransient<SetActiveProcessVersionCommand>();
		services.AddTransient<ICompileBusinessProcessService, CompileBusinessProcessService>();
		services.AddTransient<CompileBusinessProcessCommand>();
		services.AddTransient<IBuildCaseClient, BuildCaseClient>();
		services.AddTransient<IEntityClientSchemaReader, ListEntityClientSchemasCommand>();
		services.AddTransient<IPageBodyWriter, PageUpdateCommand>();
		services.AddTransient<IDynamicCaseRecordPageResolver, DynamicCaseRecordPageResolver>();
		services.AddTransient<IDynamicCasePageStep, DynamicCasePageStep>();
		services.AddTransient<IDynamicCaseService, DynamicCaseService>();
		services.AddTransient<CreateDynamicCaseCommand>();
		services.AddTransient<DescribeDynamicCaseCommand>();
		services.AddTransient<ModifyDynamicCaseCommand>();
		services.AddTransient<ModifyDynamicCaseAsNewVersionCommand>();
		services.AddTransient<SetActiveDynamicCaseVersionCommand>();
		services.AddTransient<IApplicationSectionGetListService, ApplicationSectionGetListService>();
		services.AddTransient<GetAppSectionsCommand>();
		services.AddTransient<IdentityProviderListCommand>();
		services.AddTransient<IdentityProviderUpsertCommand>();
		services.AddTransient<IdentityProviderSetSecretCommand>();
		services.AddTransient<IdentityProviderDeleteCommand>();
		services.AddTransient<IdentityProviderSetDefaultCommand>();
		services.AddTransient<IdentityProviderBindCommand>();
		services.AddTransient<IdentityProviderUnbindCommand>();
		services.AddTransient<IdentityProviderServicesCommand>();
		services.AddTransient<CreateAppCommand>();
		services.AddTransient<GetAppInfoCommand>();
		services.AddTransient<CreateLookupCommand>();
		services.AddTransient<PageListCommand>();
		services.AddTransient<PageGetCommand>();
		services.AddTransient<ProcessPageFactsCommand>();
		services.AddTransient<GetPageHierarchyCommand>();
		services.AddTransient<PageUpdateCommand>();
		services.AddTransient<LocalizePageCommand>();
		services.AddTransient<ILocalizePageService, LocalizePageCommand>();
		services.AddTransient<LintPageCommand>();
		services.AddTransient<Clio.Command.Localization.ICreatioCultureCatalog, Clio.Command.Localization.CreatioCultureCatalog>();
		services.AddTransient<Clio.Command.Localization.IPrimaryCultureReader, Clio.Command.Localization.PrimaryCultureReader>();
		// Shared page conflict-baseline + file-output services consumed by both the CLI verbs
		// (get-page / update-page) and the MCP tools (get-page / update-page / sync-pages).
		services.AddTransient<IPageBaselineGuard, PageBaselineGuard>();
		services.AddTransient<IPageBaselineRequestIdentity, PageBaselineRequestIdentity>();
		services.AddTransient<IPageLayerInspector, PageLayerInspector>();
		services.AddTransient<IPageReplacingParentGuard, PageReplacingParentGuard>();
		// Owns the persisted-resource-key read for one logical page write. Transient is deliberate: the
		// caching scope is flow-local and STATIC inside the implementation, so the page tools (resolved
		// from this container) and PageUpdateCommand (resolved from a SEPARATE per-tenant container built
		// by another `new BindingsModule().Register`, which does not share this one's singletons) share ONE
		// cache whatever lifetime is registered here.
		services.AddTransient<IPersistedResourceKeyReader, PersistedResourceKeyReader>();
		services.AddTransient<IPageFileWriter, PageFileWriter>();
		// H-1 (ENG-95262): the cross-process gate for .clio-pages/{schema}. Registered explicitly as a
		// SINGLETON because the intent is one gate per host: RegisterAssemblyInterfaceTypes would otherwise
		// pick the type up as a transient and which registration wins would depend on declaration order
		// rather than on intent. Correctness does not rest on the lifetime — the monitor table inside the
		// gate is static, precisely so a second instance cannot become a second lock domain — but the
		// lifetime should still say what it means.
		services.AddSingleton<IInterprocessFileGate, InterprocessFileGate>();
		services.AddTransient<PageCreateCommand>();
		services.AddTransient<CreateRelatedPageAddonCommand>();
		services.AddTransient<GetRelatedPageAddonCommand>();
		services.AddTransient<GetPageModalSizeCommand>();
		services.AddTransient<SetPageModalSizeCommand>();
		services.AddTransient<GetEntityConnectionsCommand>();
		services.AddTransient<UpdateEntityConnectionsCommand>();
		services.AddTransient<PageTemplatesListCommand>();
		services.AddTransient<ICSharpSchemaSaveLint, CSharpSchemaSaveLint>();
		services.AddTransient<SourceCodeSchemaCreateCommand>();
		services.AddTransient<SourceCodeSchemaUpdateCommand>();
		services.AddTransient<GetSourceCodeSchemaCommand>();
		services.AddTransient<ClientUnitSchemaCreateCommand>();
		services.AddTransient<ClientUnitSchemaUpdateCommand>();
		services.AddTransient<GetClientUnitSchemaCommand>();
		services.AddTransient<GetClassicPageSourcesCommand>();
		services.AddTransient<IClassicListColumnParser, ClassicListColumnParser>();
		services.AddTransient<IClassicListProfileReader, ClassicListProfileReader>();
		services.AddTransient<ISavedPageSettingsReader, SavedPageSettingsReader>();
		services.AddTransient<IClassicListColumnResolver, ClassicListColumnResolver>();
		services.AddTransient<GetClassicListColumnsCommand>();
		services.AddTransient<ListEntityClientSchemasCommand>();
		services.AddTransient<FindProcessPageUsagesCommand>();
		services.AddTransient<SetBusinessProcessEnabledCommand>();
		services.AddTransient<GetUserTaskSignatureCommand>();
		services.AddTransient<IUserTaskSignatureService, UserTaskSignatureService>();
		services.AddTransient<Clio.Command.ProcessModel.IProcessEnabledService, Clio.Command.ProcessModel.ProcessEnabledService>();
		services.AddTransient<Clio.Command.ProcessPageUsages.IProcessPageUsageFinder, Clio.Command.ProcessPageUsages.ProcessPageUsageFinder>();
		services.AddTransient<SqlSchemaCreateCommand>();
		services.AddTransient<RegisterProcessElementCommand>();
		services.AddTransient<IProcessElementRegistration, ProcessElementRegistration>();
		services.AddTransient<SqlSchemaGetCommand>();
		services.AddTransient<SqlSchemaUpdateCommand>();
		services.AddTransient<SqlSchemaInstallCommand>();
		services.AddTransient<ISchemaTemplateCatalog, SchemaTemplateCatalog>();
		services.AddTransient<IPageDesignerHierarchyClient, PageDesignerHierarchyClient>();
		services.AddTransient<IClassicSectionSchemaResolver, ClassicSectionSchemaResolver>();
		services.AddTransient<IClassicDetailEditPageResolver, ClassicDetailEditPageResolver>();
		services.AddTransient<IClassicEnumVocabularySourceParser, ClassicEnumVocabularySourceParser>();
		services.AddTransient<IClassicEnumVocabularyResolver, ClassicEnumVocabularyResolver>();
		services.AddTransient<IPageSchemaBodyParser, PageSchemaBodyParser>();
		services.AddTransient<IPageDataSourceReferenceValidator, PageDataSourceReferenceValidator>();
		// The diff appliers retain per-chain alias state, so PageBundleBuilder needs a FRESH instance per diff
		// chain (not one shared instance): inject the factory and call it per chain. Registered as Func<> here
		// (and skipped in RegisterAssemblyInterfaceTypes) because the applier ctor takes a primitive bool arg DI
		// cannot resolve, so a plain type registration would fail ValidateOnBuild.
		services.AddTransient<Func<IJsonDiffApplier>>(_ => () => new JsonDiffApplier());
		services.AddTransient<Func<IJsonPathDiffApplier>>(_ => () => new JsonPathDiffApplier());
		services.AddTransient<IPageBundleBuilder, PageBundleBuilder>();
		services.AddTransient<IPageEntityDataSourceSeeder, PageEntityDataSourceSeeder>();
		services.AddTransient<IPageUnresolvedMergeDetector, PageUnresolvedMergeDetector>();
		services.AddSingleton<TimeProvider>(TimeProvider.System);
		services.AddSingleton<IComponentRegistryCacheStore, ComponentRegistryCacheStore>();
		services.AddSingleton<IComponentRegistryDocsCacheStore, ComponentRegistryDocsCacheStore>();
		services.AddSingleton<IComponentRegistryClient, ComponentRegistryClient>();
		// Mobile shares the same client implementation but uses a separate cache
		// subdirectory + a different CDN file + its own local-override env var. The
		// cache store is registered as a flavor-specific factory to keep the disk
		// layout web/mobile-isolated.
		services.AddSingleton<IMobileComponentRegistryClient>(sp => new MobileComponentRegistryClient(
			sp.GetRequiredService<IHttpClientFactory>(),
			ComponentRegistryCacheStore.WithSubdirectory(
				sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
				sp.GetRequiredService<TimeProvider>(),
				RegistryFlavor.Mobile.CacheSubdirectoryName),
			sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
			sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MobileComponentRegistryClient>>()));
		// Requests flavor (Freedom UI request catalog, get-request-info): same transport
		// chain, its own CDN file / cache subdirectory / local-override env var. The
		// envelope differs from components, so parsing goes through RequestInfoCatalog.
		services.AddSingleton<IRequestRegistryClient>(sp => new RequestRegistryClient(
			sp.GetRequiredService<IHttpClientFactory>(),
			ComponentRegistryCacheStore.WithSubdirectory(
				sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
				sp.GetRequiredService<TimeProvider>(),
				RegistryFlavor.Requests.CacheSubdirectoryName),
			sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
			sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RequestRegistryClient>>()));
		// Mobile requests flavor (get-request-info schema-type=mobile): same transport chain as the
		// web requests flavor, its own CDN file (MobileRequestRegistry.json) / cache subdirectory /
		// local-override env var. Envelope is identical to the web request catalog, so parsing reuses
		// RequestInfoCatalog through the mobile catalog below.
		services.AddSingleton<IMobileRequestRegistryClient>(sp => new MobileRequestRegistryClient(
			sp.GetRequiredService<IHttpClientFactory>(),
			ComponentRegistryCacheStore.WithSubdirectory(
				sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
				sp.GetRequiredService<TimeProvider>(),
				RegistryFlavor.MobileRequests.CacheSubdirectoryName),
			sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
			sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MobileRequestRegistryClient>>()));
		services.AddSingleton<IComponentRegistryDocsClient, ComponentRegistryDocsClient>();
		services.AddSingleton<IComponentInfoCatalog, ComponentInfoCatalog>();
		services.AddSingleton<IMobileComponentInfoCatalog, MobileComponentInfoCatalog>();
		services.AddSingleton<IThemeCssBuilder, ThemeCssBuilder>();
		services.AddSingleton<IThemeTemplateProvider, ThemeTemplateProvider>();
		services.AddSingleton<IThemePaletteAdvisor, ThemePaletteAdvisor>();
		services.AddSingleton<IRequestInfoCatalog, RequestInfoCatalog>();
		services.AddSingleton<IMobileRequestInfoCatalog, MobileRequestInfoCatalog>();
		services.AddSingleton<IDocumentedRequestCatalog, DocumentedRequestCatalog>();
		services.AddSingleton<IWebToMobilePageConversionRulesRegistryClient>(sp => new WebToMobilePageConversionRulesRegistryClient(
			sp.GetRequiredService<IHttpClientFactory>(),
			ComponentRegistryCacheStore.WithSubdirectory(
				sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
				sp.GetRequiredService<TimeProvider>(),
				RegistryFlavor.WebToMobilePageConversionRules.CacheSubdirectoryName),
			sp.GetRequiredService<System.IO.Abstractions.IFileSystem>(),
			sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<WebToMobilePageConversionRulesRegistryClient>>()));
		services.AddSingleton<IWebToMobilePageConversionRulesCatalog, WebToMobilePageConversionRulesCatalog>();
		// Only the per-environment IPlatformVersionResolverFactory is registered: both the
		// get-component-info MCP tool and the CLI verb resolve the platform version from
		// per-call arguments (environment-name / uri / version), never from an ambient
		// singleton bound to the server's startup environment. A singleton resolver would
		// probe the wrong environment and report a falsely authoritative "environment" tier.
		services.AddSingleton<IPlatformVersionResolverFactory, PlatformVersionResolverFactory>();
		// Profile-culture resolution (ENG-91044): the cache is a singleton so a resolved culture
		// survives across CLI/MCP calls (env-URI-keyed); the factory builds a per-environment
		// resolver per call, sharing that singleton cache.
		services.AddSingleton<ICurrentUserCultureCache, CurrentUserCultureCache>();
		services.AddSingleton<ICurrentUserCultureResolverFactory, CurrentUserCultureResolverFactory>();
		services.AddTransient<GetUserCultureCommand>();
		services.AddTransient<ComponentRegistryRefreshCommand>();
		services.AddTransient<ComponentInfoCommand>();
		services.AddTransient<ExportComponentRegistryCommand>();
		
		// MCP Tools
		services.AddTransient<PageListTool>();
		services.AddTransient<ApplicationGetListTool>();
		services.AddTransient<ApplicationGetInfoTool>();
		services.AddTransient<ApplicationCreateTool>();
		services.AddTransient<ApplicationSectionCreateTool>();
		services.AddTransient<ApplicationSectionUpdateTool>();
		services.AddTransient<CreateEntityBusinessRuleTool>();
		services.AddTransient<CreatePageBusinessRuleTool>();
		services.AddTransient<ReadEntityBusinessRuleTool>();
		services.AddTransient<ReadPageBusinessRuleTool>();
		services.AddTransient<UpdateEntityBusinessRuleTool>();
		services.AddTransient<UpdatePageBusinessRuleTool>();
		services.AddTransient<DeleteEntityBusinessRuleTool>();
		services.AddTransient<DeletePageBusinessRuleTool>();
		services.AddTransient<ApplicationSectionDeleteTool>();
		services.AddTransient<ApplicationSectionGetListTool>();
		services.AddTransient<ApplicationDeleteTool>();
		services.AddTransient<ToolContractGetTool>();
		services.AddTransient<ValidateProcessGraphTool>();
		services.AddTransient<DescribeProcessTool>();
		// Inert by default: only the stdio MCP host (Register with registerMcpHost) counts what a session
		// served, because only there is one process one agent session. Registered for every container so
		// the telemetry service and the guidance and contract tools always resolve a meter.
		services.AddSingleton<IServedContentMeter, NullServedContentMeter>();
		// Singleton: the service is effectively stateless (its only shared mutable state is a static
		// lock), so a single instance is safe and keeps the lifetime consistent with the singleton
		// flusher that depends on it (no captured-dependency lifetime mismatch).
		services.AddSingleton<ITelemetryService>(sp => new TelemetryService(
			sp.GetRequiredService<IFileSystem>(),
			timeProvider: sp.GetRequiredService<TimeProvider>(),
			logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TelemetryService>>(),
			servedContentMeter: sp.GetRequiredService<IServedContentMeter>()));
		services.AddSingleton<ITelemetryFlushOptionsProvider, TelemetryFlushOptionsProvider>();
		services.AddSingleton<ITelemetryFlushService>(sp => new TelemetryFlushService(
			sp.GetRequiredService<IFileSystem>(),
			sp.GetRequiredService<IHttpClientFactory>(),
			sp.GetRequiredService<ITelemetryService>(),
			sp.GetRequiredService<ITelemetryFlushOptionsProvider>(),
			timeProvider: sp.GetRequiredService<TimeProvider>(),
			logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TelemetryFlushService>>()));
		services.AddSingleton<ITelemetryFlushScheduler>(sp => new TelemetryFlushScheduler(
			sp.GetRequiredService<ITelemetryFlushService>(),
			sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TelemetryFlushScheduler>>()));
		services.AddTransient<GetTelemetryConsentTool>();
		services.AddTransient<SendTelemetryTool>();
		services.AddTransient<WithdrawTelemetryConsentTool>();
		services.AddTransient<PageGetTool>();
		services.AddTransient<PageUpdateTool>();
		services.AddTransient<LocalizePageTool>();
		services.AddTransient<PageCreateTool>();
		services.AddTransient<CreateRelatedPageAddonTool>();
		services.AddTransient<GetRelatedPageAddonTool>();
		services.AddTransient<GetPageModalSizeTool>();
		services.AddTransient<SetPageModalSizeTool>();
		services.AddTransient<GetEntityConnectionsTool>();
		services.AddTransient<UpdateEntityConnectionsTool>();
		services.AddTransient<PageTemplatesListTool>();
		services.AddTransient<SchemaCreateTool>();
		services.AddTransient<SchemaUpdateTool>();
		services.AddTransient<GetSchemaTool>();
		services.AddTransient<GetProcessSignatureTool>();
		services.AddTransient<RunProcessTool>();
		services.AddTransient<ListPrintablesTool>();
		services.AddTransient<ClientUnitSchemaCreateTool>();
		services.AddTransient<ClientUnitSchemaUpdateTool>();
		services.AddTransient<GetClientUnitSchemaTool>();
		services.AddTransient<GetClassicPageSourcesTool>();
		services.AddTransient<ListEntityClientSchemasTool>();
		services.AddTransient<FindProcessPageUsagesTool>();
		services.AddTransient<Clio.Command.McpServer.Tools.ProcessDesigner.SetBusinessProcessEnabledTool>();
		services.AddTransient<Clio.Command.McpServer.Tools.ProcessDesigner.GetUserTaskSignatureTool>();
		services.AddTransient<ListEntityClientSchemasToFileTool>();
		services.AddTransient<SqlSchemaCreateTool>();
		services.AddTransient<RegisterProcessElementTool>();
		services.AddTransient<SqlSchemaGetTool>();
		services.AddTransient<SqlSchemaUpdateTool>();
		services.AddTransient<SqlSchemaInstallTool>();
		services.AddTransient<DeleteSchemaTool>();
		services.AddTransient<ExportSchemaTool>();
		services.AddTransient<ImportSchemaTool>();
		services.AddTransient<PageSyncTool>();
		services.AddTransient<MobilePageConversionGuideTool>();
		services.AddTransient<GuidanceGetTool>();
		services.AddTransient<KnowledgeManagementTools>();
		services.AddSingleton<IEnvironmentKnowledgeBundleTrustStore, EnvironmentKnowledgeBundleTrustStore>();
		services.AddSingleton<IBuiltInKnowledgeBundleTrustStore, BuiltInKnowledgeBundleTrustStore>();
		services.AddSingleton<IKnowledgeBundleTrustStore, ConfiguredKnowledgeBundleTrustStore>();
		services.AddSingleton<IKnowledgeTrustFingerprintService, KnowledgeTrustFingerprintService>();
		services.AddHttpClient(KnowledgeBundleNuGetClient.HttpClientName)
			.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(15))
			.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
		services.AddSingleton<KnowledgeBundleNuGetClient>();
		services.AddSingleton<IKnowledgeArtifactTransport>(provider =>
			provider.GetRequiredService<KnowledgeBundleNuGetClient>());
		services.AddHttpClient(KnowledgeGitHubReleaseTransport.HttpClientName)
			.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(15))
			// Redirects are resolved by the transport so every hop can be checked against the host and
			// scheme allowlist before it is followed.
			.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
			.ConfigureHttpClient(client => client.DefaultRequestHeaders.UserAgent.ParseAdd("clio-knowledge-client"));
		services.AddSingleton<KnowledgeGitHubReleaseTransport>();
		services.AddSingleton<IKnowledgeArtifactTransport>(provider =>
			provider.GetRequiredService<KnowledgeGitHubReleaseTransport>());
		services.AddSingleton<KnowledgeGitTransport>();
		services.AddSingleton<IKnowledgeRepositoryTransport>(provider => provider.GetRequiredService<KnowledgeGitTransport>());
		services.AddSingleton(new KnowledgeBundleNuGetOptions(TransportDeadlineMilliseconds: 15_000));
		services.AddSingleton(new KnowledgeGitHubReleaseOptions(TransportDeadlineMilliseconds: 15_000));
		services.AddSingleton(new KnowledgeBundleActivationOptions(
			FailureRetryMilliseconds: 1_000, ColdStartLockWaitMilliseconds: 10_000,
			HostTransportReader: () => McpHostTransport.Current));
		services.AddSingleton(new KnowledgeInstallationStoreOptions(LockTimeoutMilliseconds: 30_000));
		services.AddSingleton(provider => new KnowledgeBundleClientCapabilities(
			ResolveKnowledgeBundleClioVersion(typeof(BindingsModule).Assembly.GetName().Version),
			new Version(1, 1, 0),
			provider.GetRequiredService<IMcpToolInvokerRegistry>().ToolNames.ToHashSet(StringComparer.Ordinal)));
		services.AddSingleton<IInstalledKnowledgeVersions, InstalledKnowledgeVersions>();
		// LOCAL DEV TOGGLE (off by default): let a Git knowledge bundle that omits the explicit
		// "sequence" (e.g. clio-knowledge master) load for local iteration. The key is declared in
		// ExperimentalCommand.StandaloneFeatureKeys so `clio experimental` lists and sets it.
		services.AddSingleton(provider => new KnowledgeUnsequencedGitOptions(
			provider.GetRequiredService<IFeatureToggleService>()
				.IsFeatureEnabled(KnowledgeUnsequencedGitOptions.FeatureName)));
		services.AddSingleton<IKnowledgeResolver, KnowledgeResolver>();
		services.AddSingleton<IKnowledgeBundleRuntime, KnowledgeBundleRuntime>();
		services.AddSingleton<IKnowledgeRootPathProvider, KnowledgeRootPathProvider>();
		services.AddSingleton<IKnowledgeManagedTreeDeleter, KnowledgeManagedTreeDeleter>();
		services.AddSingleton<IKnowledgeSourceInstallationStore, KnowledgeSourceInstallationStore>();
		services.AddSingleton<IKnowledgeRuntimeConfigurationProvider, KnowledgeRuntimeConfigurationProvider>();
		services.AddSingleton<IKnowledgeGitRepositoryReader, KnowledgeGitRepositoryReader>();
		services.AddSingleton<IKnowledgeSourceManagementService, KnowledgeSourceManagementService>();
		services.AddSingleton<ICuratedKnowledgeBootstrapService, CuratedKnowledgeBootstrapService>();
		services.AddSingleton<IKnowledgeReferenceExampleParser, KnowledgeReferenceExampleParser>();
		services.AddSingleton<IKnowledgeReferenceExampleService, KnowledgeReferenceExampleService>();
		services.AddSingleton<IKnowledgeBundleActivator, KnowledgeMultiSourceActivator>();
		services.AddSingleton<IKnowledgeRefreshTrigger, KnowledgeRefreshTrigger>();
		services.AddSingleton<IKnowledgeGuidanceSource, KnowledgeGuidanceSource>();
		services.AddSingleton<IKnowledgeGuidanceResourceAdapter, KnowledgeGuidanceResourceAdapter>();
		services.AddTransient<InstallKnowledgeCommand>();
		services.AddTransient<UpdateKnowledgeCommand>();
		services.AddTransient<InfoKnowledgeCommand>();
		services.AddTransient<DeleteKnowledgeCommand>();
		services.AddTransient<AddKnowledgeSourceCommand>();
		services.AddTransient<RemoveKnowledgeSourceCommand>();
		services.AddTransient<EnableKnowledgeSourceCommand>();
		services.AddTransient<DisableKnowledgeSourceCommand>();
		services.AddTransient<ListKnowledgeSourcesCommand>();
		services.AddTransient<ListKnowledgeExamplesCommand>();
		services.AddTransient<ComponentInfoTool>();
		services.AddTransient<ComponentInfoToFileTool>();
		services.AddTransient<ExportComponentRegistryTool>();
		services.AddTransient<RequestInfoTool>();
		services.AddTransient<RequestInfoToFileTool>();
		services.AddTransient<BuildThemeTool>();
		services.AddTransient<AdviseThemePaletteTool>();
		services.AddTransient<ResolveColumnTypesTool>();
		services.AddTransient<ClearThemesCacheTool>();
		services.AddTransient<ListThemesTool>();
		services.AddTransient<GetThemeTool>();
		services.AddTransient<CreateThemeTool>();
		services.AddTransient<UpdateThemeTool>();
		services.AddTransient<DeleteThemeTool>();
		services.AddTransient<SetUserThemeTool>();
		services.AddTransient<UploadImageTool>();
		services.AddTransient<UploadFileTool>();
		services.AddTransient<SetBackgroundImageTool>();
		services.AddTransient<SetLogoTool>();
		services.AddTransient<CheckThemingAccessTool>();
		services.AddTransient<CheckOperationRightsTool>();
		services.AddTransient<GetUserCultureTool>();
		services.AddTransient<GetRecordRightsTool>();
		services.AddTransient<SetRecordRightsTool>();
		services.AddTransient<ManageUserTool>();
		services.AddTransient<ManageRoleTool>();
		services.AddTransient<ManageAccessTool>();
		services.AddTransient<ManageLicenseTool>();
		services.AddTransient<PackageHotfixTool>();
		services.AddTransient<AddPackageDependencyTool>();
		services.AddTransient<AddCustomLoggingTool>();
		services.AddTransient<RemovePackageDependencyTool>();
		services.AddTransient<CreatePackageTool>();
		services.AddTransient<PlaceSectionInWorkplaceTool>();
		services.AddTransient<CreateUiProjectTool>();
		services.AddTransient<DataForgeTool>();
		services.AddTransient<GetTargetPackageTool>();
		services.AddTransient<PackageFileTool>();
		services.AddTransient<SysSettingGetTool>();
		services.AddTransient<RegisterWebServiceTool>();
		services.AddTransient<ListWebServicesTool>();
		services.AddTransient<DescribeWebServiceTool>();
		services.AddTransient<ModifyWebServiceTool>();
		services.AddTransient<TestWebServiceMethodTool>();
		services.AddTransient<ReadWsdlTool>();
		services.AddTransient<SysSettingsListTool>();
		services.AddTransient<SysSettingCreateTool>();
		services.AddTransient<SysSettingUpdateTool>();
		services.AddTransient<InstallGateTool>();
		services.AddTransient<InstallProcessBuilderTool>();
		services.AddTransient<InstallDashboardsMigratorTool>();
		services.AddTransient<ExperimentalTool>();
		services.AddTransient<ListCreatioBuildsTool>();
		services.AddTransient<GetCreatioInfoTool>();
		services.AddTransient<IDataForgeEnrichmentBuilder, DataForgeEnrichmentBuilder>();
		services.AddTransient<IApplicationCreateEnrichmentService, ApplicationCreateEnrichmentService>();
		services.AddTransient<ISchemaEnrichmentService, SchemaEnrichmentService>();
		services.AddSingleton<ISchemaSyncBatchJournal, SchemaSyncBatchJournal>();
		services.AddTransient<ISchemaConvergenceService, SchemaConvergenceService>();
		// Synchronous backoff for the sync-schemas per-operation transient-retry loop (ENG-93374). The
		// loop runs inside the per-tenant McpToolExecutionLock where await is illegal, so the delay must
		// be synchronous. Registered as the shared stateless singleton; tests substitute a zero-delay
		// double so retry logic runs instantly.
		services.AddSingleton<IRetryDelay>(ThreadSleepRetryDelay.Shared);
		// Shared null-object defaults for the credential-passthrough seam so ToolCommandResolver's
		// ctor deps are always satisfiable (CLI + per-environment ephemeral containers, where
		// the real accessor/validator are absent). Each MCP host registers its REAL accessor AFTER this shared
		// build (mcp-http in McpHttpServerCommand.Run, with TargetUrlValidator; stdio in Register below the
		// shared block), so last-registration-wins resolves the real ones there and these null objects everywhere else.
		// Both interfaces stay in the RegisterAssemblyInterfaceTypes skip-list, which suppresses
		// auto-registration of BOTH the real and the null implementations (the skip is keyed on the interface).
		services.AddSingleton<ICredentialContextAccessor, NullCredentialContextAccessor>();
		services.AddSingleton<ITargetUrlValidator, NullTargetUrlValidator>();
		// Centralized credential-passthrough fail-fast guard (FR-04, ENG-93347). Reads the SAME
		// ICredentialContextAccessor seam registered above (null object here, the real per-request
		// accessor in an MCP host via last-registration-wins), so the guard is inert in the
		// CLI and fires only on requests that bring their own credentials. Consumed by guard-only tools
		// (link-from-repository-*) through the BaseTool.RejectIfPassthroughUnsupported helper.
		services.AddSingleton(new HostFilePolicy(AllowsHostFiles: false));
		services.AddSingleton<ICredentialPassthroughToolGuard, CredentialPassthroughToolGuard>();
		// Shared DEFAULT session-container cache (FR-08). The mcp-http host re-registers a run-time
		// configured instance AFTER this shared build (McpHttpServerCommand.Run) from --session-idle-ttl
		// / --max-sessions, so last-registration-wins gives the configured cache in HTTP and this
		// default everywhere else. It stays in the RegisterAssemblyInterfaceTypes skip-list: the impl
		// ctor takes primitive TimeSpan/int args that cannot be auto-resolved, so an auto-registration
		// would break ValidateOnBuild.
		services.AddSingleton<ISessionContainerCache>(_ => new SessionContainerCache(
			SessionContainerCacheDefaults.IdleTtl, SessionContainerCacheDefaults.MaxSessions));
		// Per-tenant execution lock provider (FR-05). The process-wide shared instance so the SAME
		// tenant serializes on the SAME lock regardless of which container (root or per-session
		// ephemeral) the call flows through, while DIFFERENT tenants use distinct locks.
		services.AddSingleton<ITenantExecutionLockProvider>(TenantExecutionLockProvider.Shared);
		// Process-wide compile-creatio operation tracker (ENG-91315). A singleton (not the auto-scanned
		// transient default) so compile-creatio's Begin/Finish calls and compile-status's later lookup
		// share the SAME in-memory table regardless of which container resolves them.
		services.AddSingleton<ICompileOperationRegistry, CompileOperationRegistry>();
		// Process-wide restart readiness-wait tracker (ENG-91315). A singleton for the same reason as the
		// compile registry: restart-by-environment-name's Begin/Finish and restart-status's later lookup must
		// share the SAME in-memory table regardless of which container resolves them.
		services.AddSingleton<IRestartOperationRegistry, RestartOperationRegistry>();
		// Session-target normalisation (ENG-95262 story 7, AC-00). Stateless and pure, so one SINGLETON
		// instance is registered explicitly rather than left to the assembly auto-scan's transient default:
		// every tenant-keyed registry stage 7 moves to the parent must fold a target through the SAME
		// algorithm, and an explicit registration makes that intent readable instead of order-dependent.
		services.AddSingleton<ISessionTargetNormalizer, SessionTargetNormalizer>();
		services.AddTransient<IToolCommandResolver, ToolCommandResolver>();
		services.AddTransient<ITargetEnvironmentResolver, TargetEnvironmentResolver>();
		services.AddTransient<IDataForgePlatformVersionGuard, DataForgePlatformVersionGuard>();
		services.AddTransient<IDataForgeReadClient, DataForgeReadClient>();
		services.AddTransient<IDataForgeMaintenanceClient, DataForgeMaintenanceClient>();
		services.AddTransient<IRuntimeEntitySchemaReader, RuntimeEntitySchemaReader>();
		services.AddTransient<IODataBuildGate, ODataBuildGate>();
		services.AddTransient<IODataModelFreshnessCheck, ODataModelFreshnessCheck>();
		services.AddTransient<IEntitySchemaPublisher, EntitySchemaPublisher>();
		services.AddTransient<IDataForgeContextService, DataForgeContextService>();
		services.AddTransient<IConfinedFileAccess, ConfinedFileAccess>();
		services.AddTransient<IConfinedFolderCleaner, ConfinedFolderCleaner>();
		services.AddTransient<IODataFileContract, ODataFileContract>();
		services.AddTransient<IODataWriteVerifier, ODataWriteVerifier>();
		services.AddSingleton(SharedODataKeyTypeCache);
		services.AddTransient<IMcpOutputFileWriter, McpOutputFileWriter>();
		services.AddTransient<ODataReadTool>();
		services.AddTransient<ODataReadToFileTool>();
		services.AddTransient<ODataCreateTool>();
		services.AddTransient<ODataUpdateTool>();
		services.AddTransient<ODataDeleteTool>();
		services.AddTransient<TriggerSmokeTool>();
		services.AddTransient<PageSmokeTool>();
		services.AddTransient<IEmailTemplateContentService, EmailTemplateContentService>();
		services.AddTransient<EmailTemplateTool>();
		services.AddTransient<OpenCfgCommand>();
		services.AddTransient<InstallGateCommand>();
		services.AddTransient<InstallProcessBuilderCommand>();
		services.AddTransient<InstallDashboardsMigratorCommand>();
		services.AddTransient<PingAppCommand>();
		services.AddTransient<ReferenceCommand>();
		// NewPkgCommand depends on the reference command via its Command<ReferenceOptions> base type.
		services.AddTransient<Command<ReferenceOptions>, ReferenceCommand>();
		services.AddTransient<NewPkgCommand>();
		services.AddTransient<SqlScriptCommand>();
		services.AddTransient<CompressPackageCommand>();
		services.AddTransient<PushNuGetPackagesCommand>();
		services.AddTransient<PackNuGetPackageCommand>();
		services.AddTransient<RestoreNugetPackageCommand>();
		services.AddTransient<InstallNugetPackageCommand>();
		services.AddTransient<SetPackageVersionCommand>();
		services.AddTransient<GetPackageVersionCommand>();
		services.AddTransient<CheckNugetUpdateCommand>();
		services.AddHttpClient<INugetPackagesProvider, NugetPackagesProvider>();
		services.AddTransient<UpdateCliCommand>();
		services.AddTransient<SetAutoupdateCommand>();
		services.AddTransient<ReadDataBindingDbCommand>();
		services.AddTransient<ExperimentalCommand>();
		services.AddTransient<ConfigCommand>();
		services.AddTransient<RegisterCommand>();
		services.AddTransient<UnregisterCommand>();
		
		services.AddTransient<IUserPromptService, UserPromptService>();
		services.AddSingleton<Creatio.ConflictResolver.IConflictResolver,
			Creatio.ConflictResolver.ConflictResolver>();
		services.AddSingleton<ICreatioArtifactMergeService, CreatioArtifactMergeService>();
		services.AddTransient<CreatioArtifactMergeCommand>();
		services.AddTransient<DeletePackageCommand>();
		services.AddTransient<IPackageDeletionPreflight, PackageDeletionPreflight>();
		services.AddTransient<IApplicationDeletionVerifier, ApplicationDeletionVerifier>();
		services.AddTransient<GetPkgListCommand>();
		services.AddTransient<RestoreWorkspaceCommand>();
		services.AddTransient<CreateWorkspaceCommand>();
		services.AddTransient<PushWorkspaceCommand>();
		services.AddSingleton<IDataBindingTemplateSchemaCatalog, DataBindingTemplateCatalog>();
		services.AddSingleton<IDataBindingTemplateCatalog>(provider =>
			provider.GetRequiredService<IDataBindingTemplateSchemaCatalog>());
		services.AddTransient<IDataBindingSchemaClient, DataBindingSchemaClient>();
		services.AddTransient<IDataBindingSchemaResolver, DataBindingSchemaResolver>();
		services.AddTransient<IDataBindingSerializer, DataBindingSerializer>();
		services.AddTransient<IDataBindingValueConverter, DataBindingValueConverter>();
		services.AddTransient<IDataBindingDisplayValueResolver, DataBindingDisplayValueResolver>();
		services.AddTransient<IDataBindingSnapshotReader, DataBindingSnapshotReader>();
		services.AddTransient<IBindingBinaryColumnTypeResolver, BindingBinaryColumnTypeResolver>();
		services.AddTransient<IDataBindingService, DataBindingService>();
		services.AddTransient<ILookupRegistrationService, LookupRegistrationService>();
		services.AddTransient<CreateDataBindingCommand>();
		services.AddTransient<AddDataBindingRowCommand>();
		services.AddTransient<RemoveDataBindingRowCommand>();
		services.AddTransient<IDataBindingDbService, DataBindingDbService>();
		services.AddTransient<IDataBindingDbLocalizer, DataBindingDbLocalizer>();
		services.AddTransient<CreateDataBindingDbCommand>();
		services.AddTransient<UpsertDataBindingRowDbCommand>();
		services.AddTransient<RemoveDataBindingRowDbCommand>();
		services.AddTransient<DeleteDataBindingDbCommand>();
		services.AddTransient<IPackageTargetResolver, PackageTargetResolver>();
		services.AddTransient<IWorkplaceRepository, WorkplaceRepository>();
		services.AddTransient<IWorkplacePlacementService, WorkplacePlacementService>();
		services.AddTransient<IPackageDataBindingWriter, PackageDataBindingWriter>();
		services.AddTransient<IPackageDataBinder, EnvironmentPackageDataBinder>();
		services.AddTransient<GetTargetPackageCommand>();
		services.AddTransient<IWorkspaceMerger, WorkspaceMerger>();
		services.AddTransient<IWorkspacePackageFilter, WorkspacePackageFilter>();
		services.AddTransient<IWorkspacePageTextInspector, WorkspacePageTextInspector>();
		services.AddTransient<MergeWorkspacesCommand>();
		services.AddTransient<LoadPackagesToFileSystemCommand>();
		services.AddTransient<LoadPackagesToDbCommand>();
		services.AddTransient<UploadLicensesCommand>();
		services.AddTransient<DistributeLicenseCommand>();
		services.AddTransient<HealthCheckCommand>();
		services.AddTransient<ShowLocalEnvironmentsCommand>();
		services.AddTransient<ClearLocalEnvironmentCommand>();
		services.AddTransient<AddPackageCommand>();
		services.AddTransient<IValidator<AddCustomLoggingOptions>, AddCustomLoggingOptionsValidator>();
		services.AddTransient<ICustomLoggingConfigurator, CustomLoggingConfigurator>();
		services.AddTransient<IEnvironmentRestartService, EnvironmentRestartService>();
		services.AddTransient<AddCustomLoggingCommand>();
		services.AddTransient<UnlockPackageCommand>();
		services.AddTransient<LockPackageCommand>();
		services.AddTransient<DataServiceQuery>();
		services.AddTransient<CallServiceCommand>();
		services.AddTransient<RestoreFromPackageBackupCommand>();
		services.AddTransient<Marketplace>();
		services.AddTransient<CreateUiProjectCommand>();
		services.AddTransient<CreateUiProjectOptionsValidator>();
		services.AddTransient<SetIconParametersValidator>();
		services.AddTransient<DownloadConfigurationCommand>();
		services.AddTransient<DeployCommand>();
		services.AddTransient<InfoCommand>();
		services.AddTransient<QuizCommand>();
		services.AddTransient<ExtractPackageCommand>();
		// ExternalLinkCommand has an internal constructor (its IExternalLinkHandler dependency is
		// internal), so wire it via an explicit composition-root factory rather than container
		// reflection, which only selects public constructors.
		services.AddTransient(sp => new ExternalLinkCommand(
			sp.GetServices<IExternalLinkHandler>(),
			sp.GetRequiredService<IValidator<ExternalLinkOptions>>(),
			sp.GetRequiredService<ILogger>()));
		services.AddTransient<PowerShellFactory>();
		services.AddTransient<IEnvironmentRuntimeDetectionService, EnvironmentRuntimeDetectionService>();
		services.AddTransient<IIisEnvironmentDiscoveryService, IisEnvironmentDiscoveryService>();
		services.AddTransient<RegAppCommand>();
		services.AddTransient<UnregAppCommand>();
		services.AddTransient<RestartCommand>();
		services.AddTransient<StartCommand>();
		services.AddTransient<StopCommand>();
		services.AddTransient<HostsCommand>();
		services.AddTransient<RedisCommand>();
		services.AddTransient<ClearThemesCacheCommand>();
		services.AddTransient<ListThemesCommand>();
		services.AddTransient<IThemeCatalog, ListThemesCommand>();
		services.AddTransient<GetThemeCommand>();
		services.AddTransient<CreateThemeCommand>();
		services.AddTransient<IBrandingBackgroundService, BrandingBackgroundService>();
		services.AddTransient<IThemeBackgroundWriter, ThemeBackgroundWriter>();
		services.AddTransient<UpdateThemeCommand>();
		services.AddTransient<DeleteThemeCommand>();
		services.AddTransient<IUserThemeApplier, UserThemeApplier>();
		services.AddTransient<SetUserThemeCommand>();
		services.AddTransient<ISysImageUploader>(sp => new SysImageUploader(
			sp.GetRequiredService<EnvironmentSettings>(),
			sp.GetRequiredService<IApplicationClientFactory>(),
			sp.GetRequiredService<IServiceUrlBuilder>(),
			sp.GetRequiredService<Clio.Common.IFileSystem>()));
		services.AddTransient<UploadImageCommand>();
		services.AddTransient<UploadFileCommand>();
		services.AddTransient<SetBackgroundImageCommand>();
		services.AddTransient<SetLogoCommand>();
		services.AddTransient<CheckThemingAccessCommand>();
		services.AddTransient<Clio.Command.Rights.CheckOperationRightsCommand>();
		services.AddTransient<ICreatioRightsClient, CreatioRightsClient>();
		services.AddTransient<IDataServiceRowReader, DataServiceRowReader>();
		services.AddTransient<Clio.Command.WebServiceDesigner.IWebServiceDesignerClient, Clio.Command.WebServiceDesigner.WebServiceDesignerClient>();
		services.AddTransient<Clio.Command.WebServiceDesigner.IWebServiceDesigner, Clio.Command.WebServiceDesigner.WebServiceDesigner>();
		services.AddTransient<Clio.Command.WebServiceDesigner.IWebServicePrefixReader, Clio.Command.WebServiceDesigner.WebServicePrefixReader>();
		services.AddTransient<Clio.Command.SubAgentDesigner.ISubAgentDesignerClient, Clio.Command.SubAgentDesigner.SubAgentDesignerClient>();
		services.AddTransient<Clio.Command.SubAgentDesigner.ISubAgentCallerCache, Clio.Command.SubAgentDesigner.SubAgentCallerCache>();
		services.AddTransient<Clio.Command.SubAgentDesigner.ISubAgentCallerFinder, Clio.Command.SubAgentDesigner.SubAgentCallerFinder>();
		services.AddTransient<Clio.Command.SubAgentDesigner.ISubAgentCultureResolver, Clio.Command.SubAgentDesigner.SubAgentCultureResolver>();
		services.AddTransient<Clio.Command.SubAgentDesigner.ISubAgentSaveFollowUp, Clio.Command.SubAgentDesigner.SubAgentSaveFollowUp>();
		services.AddTransient<Clio.Command.SubAgentDesigner.ISubAgentDesigner, Clio.Command.SubAgentDesigner.SubAgentDesigner>();
		services.AddTransient<Clio.Command.SubAgentDesigner.ISubAgentReader, Clio.Command.SubAgentDesigner.SubAgentReader>();
		services.AddTransient<Clio.Command.WebServiceDesigner.IWsdlParser, Clio.Command.WebServiceDesigner.WsdlParser>();
		services.AddTransient<Clio.Command.WebServiceDesigner.IWsdlReader, Clio.Command.WebServiceDesigner.WsdlReader>();
		services.AddTransient<Clio.Common.ObjectRights.IObjectRightsReader, Clio.Common.ObjectRights.RightManagementServiceClient>();
		services.AddTransient<Clio.Common.ObjectRights.IObjectRightsWriter, Clio.Common.ObjectRights.RightManagementServiceClient>();
		services.AddTransient<Clio.Common.ObjectRights.IGranteeLookup, Clio.Common.ObjectRights.RightManagementServiceClient>();
		services.AddTransient<Clio.Common.ObjectRights.IObjectRightsPlanner, Clio.Common.ObjectRights.ObjectRightsPlanner>();
		services.AddTransient<Clio.Common.ObjectRights.IObjectRightsReadBackVerifier, Clio.Common.ObjectRights.ObjectRightsReadBackVerifier>();
		services.AddTransient<Clio.Common.ObjectRights.IDefaultRecordRightsWriter, Clio.Common.ObjectRights.RightManagementServiceClient>();
		services.AddTransient<Clio.Common.ObjectRights.IColumnRightsWriter, Clio.Common.ObjectRights.RightManagementServiceClient>();
		services.AddTransient<Clio.Common.ObjectRights.IColumnRightsStorageReader, Clio.Common.ObjectRights.ColumnRightsStorageReader>();
		services.AddTransient<Clio.Common.ObjectRights.IAdministratedObjectWriteLease, Clio.Common.ObjectRights.AdministratedObjectWriteLease>();
		services.AddTransient<Clio.Common.ObjectRights.IColumnRightsPlanner, Clio.Common.ObjectRights.ColumnRightsPlanner>();
		services.AddTransient<Clio.Common.ObjectRights.IColumnRightsReadBackVerifier, Clio.Common.ObjectRights.ColumnRightsReadBackVerifier>();
		services.AddTransient<Clio.Common.ObjectRights.IDefaultRecordRightsPlanner, Clio.Common.ObjectRights.DefaultRecordRightsPlanner>();
		services.AddTransient<ICreatioLicenseClient, CreatioLicenseClient>();
		services.AddTransient<IFsmModeStatusService, FsmModeStatusService>();
		services.AddTransient<IEnvironmentPackageFolderResolver, EnvironmentPackageFolderResolver>();
		services.AddTransient<IDeletedItemFileCleaner, DeletedItemFileCleaner>();
		services.AddTransient<SetFsmConfigCommand>();
		services.AddTransient<TurnFsmCommand>();
		services.AddTransient<TurnFarmModeCommand>();
		services.AddTransient<ScenarioRunnerCommand>();
		services.AddTransient<CompressAppCommand>();
		services.AddTransient<Scenario>();
		services.AddTransient<ConfigureWorkspaceCommand>();
		services.AddTransient<CreateInfrastructureCommand>();
		services.AddTransient<DeployInfrastructureCommand>();
		services.AddTransient<DeleteInfrastructureCommand>();
		services.AddTransient<OpenInfrastructureCommand>();
		services.AddTransient<CheckWindowsFeaturesCommand>();
		services.AddTransient<ManageWindowsFeaturesCommand>();
		services.AddTransient<CreateTestProjectCommand>();
		services.AddTransient<CreateIntegrationTestProjectCommand>();
		services.AddTransient<IValidator<CreateIntegrationTestProjectOptions>, CreateIntegrationTestProjectOptionsValidator>();
		services.AddTransient<ListenCommand>();
		services.AddTransient<ShowPackageFileContentCommand>();
		services.AddTransient<CompilePackageCommand>();
		services.AddTransient<SwitchNugetToDllCommand>();
		services.AddTransient<NugetMaterializer>();
		services.AddTransient<PropsBuilder>();
		services.AddTransient<UninstallAppCommand>();
		services.AddTransient<DownloadAppCommand>();
		services.AddTransient<DeployAppCommand>();
		services.AddTransient<ApplicationManager>();
		services.AddTransient<RestoreDbCommand>();
		services.AddTransient<PruneDbTemplatesCommand>();
		services.AddTransient<IDbTemplatePruneService, DbTemplatePruneService>();
		services.AddTransient<IDbTemplatePruneConsole, DbTemplatePruneConsole>();
		services.AddTransient<IDbClientFactory, DbClientFactory>();
		services.AddTransient<IDbConnectionTester, DbConnectionTester>();
		services.AddTransient<IBackupFileDetector, BackupFileDetector>();
		services.AddSingleton<IPostgresToolsPathDetector, PostgresToolsPathDetector>();
		services.AddTransient<SetWebServiceUrlCommand>();
		services.AddTransient<ListInstalledAppsCommand>();
		services.AddTransient<GetCreatioInfoCommand>();
		services.AddTransient<SetApplicationVersionCommand>();
		services.AddTransient<ApplyEnvironmentManifestCommand>();
		services.AddTransient<IEnvironmentManager, EnvironmentManager>();
		services.AddTransient<GetWebServiceUrlCommand>();
		services.AddTransient<MockDataCommand>();
		services.AddTransient<AssertCommand>();
		services.AddTransient<ConsoleProgressbar>();
		services.AddTransient<ApplicationLogProvider>();
		services.AddTransient<LastCompilationLogCommand>();
		services.AddTransient<WatchCompilationCommand>();
		services.AddTransient<LinkWorkspaceWithTideRepositoryCommand>();
		services.AddTransient<CheckWebFarmNodeConfigurationsCommand>();
		services.AddTransient<GetAppHashCommand>();
		services.AddTransient<ShowAppListCommand>();
		services.AddTransient<EnvManageUiCommand>();
		services.AddTransient<IEnvManageUiService, EnvManageUiService>();
		services.AddTransient<IInstalledApplication, InstalledApplication>();
		services.AddTransient<Link4RepoCommand>();
		services.AddTransient<Link2RepoCommand>();
		services.AddTransient<LinkPackageStoreCommand>();
		services.AddTransient<LinkCoreSrcCommand>();
		services.AddTransient<RfsEnvironment>();

		services.AddTransient<IisScannerHandler>();
		services.AddTransient<IIisScanner, IisScannerHandler>();

		// ExternalLink deep-link handlers.
		services.AddTransient<IExternalLinkHandler, RegisterEnvironmentHandler>();
		services.AddTransient<IExternalLinkHandler, UnregisterEnvironmentHandler>();
		services.AddTransient<IExternalLinkHandler, RestartHandler>();
		services.AddTransient<IExternalLinkHandler, OpenUrlHandler>();
		services.AddTransient<IExternalLinkHandler, GetAppSettingsFilePathHandler>();
		services.AddTransient<IExternalLinkHandler, RegisterOAuthCredentialsHandler>();
		services.AddTransient<IExternalLinkHandler, IisScannerHandler>();

		services.AddTransient<ExternalLinkOptionsValidator>();
		services.AddTransient<SetFsmConfigOptionsValidator>();
		services.AddTransient<TurnFarmModeOptionsValidator>();
		services.AddTransient<UninstallCreatioCommandOptionsValidator>();
		services.AddTransient<Link4RepoOptionsValidator>();
		services.AddTransient<LinkPackageStoreOptionsValidator>();
		services.AddTransient<DownloadConfigurationCommandOptionsValidator>();
		services.AddTransient<AddItemOptionsValidator>();
		services.AddTransient<ICreatioUninstaller, CreatioUninstaller>();
		services.AddSingleton<IWindowsUserProfileApi, WindowsUserProfileApi>();
		services.AddSingleton<IProfileDeletionRetryDelay, ProfileDeletionRetryDelay>();
		if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
			services.AddTransient<IAppPoolProfileCleaner, WindowsAppPoolProfileCleaner>();
		}
		else {
			services.AddTransient<IAppPoolProfileCleaner, NonWindowsAppPoolProfileCleaner>();
		}
		services.AddTransient<ICreateIISSiteHandler, CreateIISSiteRequestHandler>();
		RegisterIisHttpsServices(services);
		services.AddTransient<IConfigureConnectionStringHandler, ConfigureConnectionStringRequestHandler>();
		services.AddTransient<IUpdateIISSitePhysicalPathHandler, UpdateIISSitePhysicalPathRequestHandler>();
		services.AddTransient<GitSyncCommand>();

		services.AddTransient<DeactivatePackageCommand>();
		services.AddTransient<PublishWorkspaceCommand>();
		services.AddTransient<ActivatePackageCommand>();
		services.AddTransient<PackageHotFixCommand>();
		services.AddTransient<PackageEditableMutator>();
		services.AddTransient<AddPackageDependencyCommand>();
		services.AddTransient<RemovePackageDependencyCommand>();
		services.AddTransient<CreatePackageCommand>();
		services.AddTransient<PackageDependencyManager>();
		services.AddTransient<SaveSettingsToManifestCommand>();
		services.AddTransient<ShowDiffEnvironmentsCommand>();
		services.AddTransient<CloneEnvironmentCommand>();
		services.AddTransient<PullPkgCommand>();
		services.AddTransient<AssemblyCommand>();
		services.AddTransient<UninstallCreatioCommand>();
		services.AddTransient<InstallDbHubCommand>();
		services.AddTransient<SyncDbHubCommand>();
		services.AddTransient<AddSchemaCommand>();
		services.AddTransient<CreateEntitySchemaCommand>();
		services.AddTransient<UpdateEntitySchemaCommand>();
		services.AddTransient<ModifyEntitySchemaColumnCommand>();
		services.AddTransient<GetEntitySchemaColumnPropertiesCommand>();
		services.AddTransient<GetEntitySchemaPropertiesCommand>();
		services.AddTransient<SequenceEnrollmentCommand>();
		services.AddTransient<SequenceContextCommand>();
		services.AddTransient<DataServiceBatchCommand>();
		services.AddTransient<SetEntitySchemaPropertiesCommand>();
		services.AddTransient<FindEntitySchemaCommand>();
		services.AddTransient<FindAppCommand>();
		services.AddTransient<CreateUserTaskCommand>();
		services.AddTransient<CreateUserTaskPageCommand>();
		services.AddTransient<CreateUserTaskPageTool>();
		services.AddTransient<IUserTaskPageScaffolder, UserTaskPageScaffolder>();
		services.AddTransient<ModifyUserTaskParametersCommand>();
		services.AddTransient<DeleteSchemaCommand>();
		services.AddTransient<ExportSchemaCommand>();
		services.AddTransient<ImportSchemaCommand>();
		services.AddTransient<CreatioInstallerService>();
		services.AddTransient<SetApplicationIconCommand>();
		services.AddTransient<CustomizeDataProtectionCommand>();
		services.AddTransient<GenerateProcessModelCommand>();
		services.AddTransient<DescribeProcessCommand>();
		services.AddTransient<GetProcessSignatureCommand>();
		services.AddTransient<IProcessRunLogReader, ProcessRunLogReader>();
		services.AddTransient<IProcessRunMonitor, ProcessRunMonitor>();
		services.AddTransient<ICreatedRecordWatcher, CreatedRecordWatcher>();
		services.AddTransient<ICreatedRecordCleaner, CreatedRecordCleaner>();
		services.AddTransient<IRunRecordProvenance, RunRecordProvenance>();
		services.AddTransient<IRunVerificationServices, RunVerificationServices>();
		services.AddTransient<IRecordDeletionService, RecordDeletionService>();
		services.AddTransient<ITriggerSmokeRunner, TriggerSmokeRunner>();
		services.AddTransient<IPageSmokeRunner, PageSmokeRunner>();
		services.AddTransient<IPageSmokeModeResolver, PageSmokeModeResolver>();
		services.AddTransient<RunProcessCommand>();
		services.AddTransient<ListPrintablesCommand>();
		services.AddTransient<AddItemCommand>();
		services.AddTransient<IZipFile, ZipFileWrapper>();
		services.AddTransient<IProcessModelGenerator, ProcessModelGenerator>();
		services.AddTransient<IProcessCredentialSourceDetector, ProcessCredentialSourceDetector>();
		services.AddTransient<IProcessModelWriter, ProcessModelWriter>();
		services.AddTransient<IZipBasedApplicationDownloader, ZipBasedApplicationDownloader>();
		services.AddTransient<ICreatioHostService, CreatioHostService>();
		services.AddTransient<IISDeploymentStrategy>();
		services.AddTransient<DotNetDeploymentStrategy>();
		services.AddTransient<DeploymentStrategyFactory>();
		services.AddTransient<OpenAppCommand>();
		services.AddTransient<GetBrowserSessionCommand>();
		services.AddTransient<ClearBrowserSessionCommand>();
		services.AddSingleton<ISystemServiceManager>(sp => {
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
				return new LinuxSystemServiceManager(sp.GetRequiredService<System.IO.Abstractions.IFileSystem>());
			if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
				return new MacOSSystemServiceManager(sp.GetRequiredService<IProcessExecutor>());
			return new WindowsSystemServiceManager();
		});
		services.AddSingleton<Common.IIS.IIISSiteDetector>(sp =>
			RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
				? new Common.IIS.WindowsIISSiteDetector(sp.GetRequiredService<IProcessExecutor>())
				: new Common.IIS.StubIISSiteDetector());
		// ENG-95262 Stage 2 — the MCP worker execution boundary's process supervisor.
		// Containment is chosen by an explicit runtime OS check, not by the assembly auto-scan: the scan
		// would register BOTH implementations against IProcessContainment and let declaration order pick
		// the winner, which on macOS or Linux would silently hand the caller the Windows job-object path.
		// The whole Clio.Common.McpWorker interface namespace is excluded from the auto-scan for that
		// reason and for the lifetimes below — see RegisterAssemblyInterfaceTypes.
		services.AddSingleton<Common.McpWorker.IProcessContainment>(_ => CreateProcessContainment());
		services.AddSingleton<Common.McpWorker.IClioExecutablePathProvider,
			Common.McpWorker.ClioExecutablePathProvider>();
		services.AddSingleton<Common.McpWorker.IStaleWorkerRegistry, Common.McpWorker.StaleWorkerRegistry>();
		// Registered by hand for the same reason as its neighbours: the whole Clio.Common.McpWorker
		// interface namespace is outside the auto-scan. Singleton because the sweep is host-startup work
		// with no per-call state, and one instance keeps it that way.
		services.AddSingleton<Common.McpWorker.IWorkerTempResidueSweeper,
			Common.McpWorker.WorkerTempResidueSweeper>();
		// SINGLETON because the concurrency cap IS the instance: the semaphore, the resource accounting and
		// the recorded owner identity all live in it, so a transient supervisor would give every call its
		// own cap and bound nothing at all.
		services.AddSingleton<Common.McpWorker.IWorkerProcessSupervisor,
			Common.McpWorker.WorkerProcessSupervisor>();
		// ENG-95262 Stage 7 — the NARROW supervisor surface, and it must FORWARD to the singleton above
		// rather than being registered as its own implementation. Two WorkerProcessSupervisor instances
		// would give each its own concurrency cap AND make every ReachExisting throw "the lease was not
		// issued by this supervisor", because a lease is validated against the instance that created it.
		// The narrowing exists for the CONSUMER (StickyWorkerPoll, which must have no member that can
		// acquire an admission slot — ADR §3.2c), not for the implementation.
		services.AddSingleton<Common.McpWorker.IWorkerReach>(sp =>
			sp.GetRequiredService<Common.McpWorker.IWorkerProcessSupervisor>());
		// ENG-95262 Stage 4b — the execution-metadata reader and the single execution-routing authority.
		// TRANSPORT-NEUTRAL on purpose: the property is "one routing authority per host", and a host is not
		// only the stdio one. mcp-http builds its graph from RegisterInto + RegisterMcpServer and never runs
		// the registerMcpHost block in Register(), so a registration made there would leave HTTP reaching the
		// router through the assembly auto-scan's TRANSIENT — a fresh copy of the routing rule per
		// resolution, which is precisely the drift ADR §9 forbids. Registering here covers stdio, mcp-http
		// and the per-request tenant containers with one line.
		// Both interfaces are ALSO in the RegisterAssemblyInterfaceTypes skip-list rather than relying on
		// last-registration-wins: the scan CAN construct both, so without the skip the lifetime would depend
		// on declaration order rather than on intent (same reasoning as IBundledPackageCatalog and
		// ICompileOperationRegistry above).
		// SINGLETON because both wrap a reflected map of the whole tool catalog; construction stays lazy, so
		// a non-MCP CLI build that never resolves them pays nothing.
		services.AddSingleton<Command.McpServer.IMcpToolExecutionMetadataReader,
			Command.McpServer.McpToolExecutionMetadataReader>();
		// ENG-95262 Stage 6 — the process-level worker-path gate the router consults. Registered next to
		// the router and skip-listed with it: it answers a question about the PROCESS (which transport this
		// host serves, and whether this process is itself a worker), so a per-resolution transient copy
		// would be as wrong here as it is for the router.
		services.AddSingleton<Command.McpServer.IMcpWorkerPathGate, Command.McpServer.McpWorkerPathGate>();
		// ENG-95262 Stage 6/8 — which worker-classified tools have a worker path built for them yet. Not a
		// toggle: the shipped membership is compile-time data (McpWorkerCohort.ShippedNames) with no
		// runtime switch. It is a registration only because ADR §5 requires membership to be substitutable
		// in DI for tests, which is how TC-E-603's in-process arm is obtained.
		services.AddSingleton<Command.McpServer.IMcpWorkerCohort, Command.McpServer.McpWorkerCohort>();
		services.AddSingleton<Command.McpServer.IMcpExecutionRouter,
			Command.McpServer.McpExecutionRouter>();
		// ENG-95262 Stage 6 — the worker relay's dispatch surface. Its namespace is excluded from the
		// assembly auto-scan (see RegisterAssemblyInterfaceTypes), so these three are registered by hand:
		// the relay and the transport owner are stateless and TRANSIENT, while the dispatcher is a
		// SINGLETON because it caches the budget resolved once from the environment and is the seam three
		// dispatch sites share.
		services.AddTransient<Command.McpServer.Relay.IWorkerChildTransportOwner,
			Command.McpServer.Relay.WorkerChildTransportOwner>();
		services.AddTransient<Command.McpServer.Relay.IWorkerMcpRelay,
			Command.McpServer.Relay.WorkerMcpRelay>();
		// ENG-95262 Stage 7 — parent-owned sticky supervision. All three are SINGLETONS because each IS
		// its state: the registry owns the leases of every live sticky worker (a transient copy would own
		// none and reap none), and the reservation dictionary is the exclusion itself — a per-resolution
		// copy would exclude nothing while looking exactly like a working guard.
		services.AddSingleton<Command.McpServer.Relay.IStickyWorkerRegistry,
			Command.McpServer.Relay.StickyWorkerRegistry>();
		services.AddSingleton<Command.McpServer.Relay.ISharedResourceReservation,
			Command.McpServer.Relay.SharedResourceReservation>();
		services.AddSingleton<Command.McpServer.Relay.IStickyWorkerPoll,
			Command.McpServer.Relay.StickyWorkerPoll>();
		services.AddSingleton<Command.McpServer.Relay.IMcpWorkerCallDispatcher,
			Command.McpServer.Relay.McpWorkerCallDispatcher>();
		services.AddSingleton<Common.IIS.IPlatformDetector, Common.IIS.PlatformDetector>();
		services.AddSingleton<Common.IIS.ITcpPortReservationReader, Common.IIS.TcpPortReservationReader>();
		services.AddTransient<Common.IIS.IAvailableIisPortService, Common.IIS.AvailableIisPortService>();
		services.AddSingleton<Common.IIS.IIISAppPoolManager>(sp =>
			RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
				? new Common.IIS.WindowsIISAppPoolManager(sp.GetRequiredService<IProcessExecutor>())
				: new Common.IIS.StubIISAppPoolManager());
		services.AddTransient<ClioGateway>();
		// Singleton so the descriptor is decompressed out of the bundled archive once rather than once per
		// gated call: the archive cannot change under a running container, and on the MCP path this sits on
		// the hot path of every gated tool invocation. It is excluded from RegisterAssemblyInterfaceTypes for
		// the reason recorded there — an auto-registered transient would win or lose on declaration order.
		// IBundledPackageConvergence is NOT registered here: it is stateless, so the auto-scan's transient
		// is correct for it.
		services.AddSingleton<IBundledPackageCatalog, BundledPackageCatalog>();
		services.AddTransient<IRequiredPackageChecker, RequiredPackageChecker>();
		services.AddTransient<CompileConfigurationCommand>();
		services.AddTransient<CompileWorkspaceCommand>();
		services.AddTransient<GenerateSourceCodeCommand>();
		services.AddTransient<GetIdentityAssertionCommand>();
		services.AddTransient<GetIdentityPublicJwkCommand>();
		services.AddTransient<RegenerateIdentitySigningKeyCommand>();
		services.AddTransient<CheckAuthCodeFlowCommand>();
		services.AddTransient<RegisterSsoProviderCommand>();
		services.AddTransient<GetSsoSecurityEventsCommand>();
		services.AddTransient<EnableSsoSecurityEventsCommand>();
		services.AddTransient<DisableSsoSecurityEventsCommand>();
		services.AddTransient<SendSsoSecurityTestEventCommand>();
		services.AddTransient<SetSsoSecurityEventsAddressCommand>();
		services.AddTransient<UpdateSsoProviderCommand>();
		services.AddTransient<RemoveSsoProviderCommand>();
		services.AddTransient<IMssql, Mssql>();
		services.AddTransient<IPostgres, Postgres>();
		services.AddSingleton<CommandHelpCatalog>();
		services.AddTransient<CommandHelpRenderer>();
		services.AddSingleton<IOptionSuggestionService, OptionSuggestionService>();
		// HelpArtifactExporter is constructed directly in Program.ExportHelpArtifacts with a
		// deterministic export-baseline IFeatureToggleService (see ExportFeatureToggleService) so
		// committed docs never depend on local feature flags. It is therefore not DI-resolved.
		services.AddTransient<LocalHelpViewer>();
		services.AddTransient<WikiHelpViewer>();
		
		// The per-environment manager gets the SAME dependency set as the DI-resolved one - in particular
		// the ClassifyingDataProvider wrapper, without which every command reached through this factory
		// would keep reporting a rejected read as an empty success (the defect issue #1222 fixes).
		// The client stays lazy, so building the factory result costs no HTTP call on its own.
		//
		// EVERY DEPENDENCY IS RESOLVED HERE, EAGERLY, AND THE RETURNED DELEGATE CAPTURES THE INSTANCES
		// RATHER THAN THE PROVIDER (issue #1421). The delegate is invoked long after it is created, and on
		// the MCP surface it can be invoked long after the provider it came from is GONE: the SDK gives
		// every request its own service scope (McpServerOptions.ScopeRequests defaults to true) and disposes
		// that scope the moment the tool's response is returned, while the long-running tools deliberately
		// leave work running past their response deadline. A delegate that closed over `sp` therefore threw
		// ObjectDisposedException on its first call in that detached continuation - and because the response
		// had already been sent, the caller was told the work was still in progress when it had in fact
		// stopped, which is how create-app-section came to report section-created=in-progress for a section
		// it never created.
		//
		// KEEP EVERY SERVICE IN THIS LIST NON-DISPOSABLE. Microsoft.Extensions.DependencyInjection tracks
		// a disposable TRANSIENT in the scope it was resolved from and disposes it with that scope, so a
		// disposable added here would be captured already-dead and reproduce the same silent failure one
		// layer down - where neither of the tests guarding this factory would see it. Today all five are
		// safe: ILogger and IReauthExecutor are stateless singletons, and the two file systems and the
		// working-directories provider are transients that implement no IDisposable.
		services.AddTransient<Func<EnvironmentSettings, ISysSettingsManager>>(sp => {
			IWorkingDirectoriesProvider workingDirectoriesProvider =
				sp.GetRequiredService<IWorkingDirectoriesProvider>();
			Clio.Common.IFileSystem clioFileSystem = sp.GetRequiredService<Clio.Common.IFileSystem>();
			IFileSystem fileSystem = sp.GetRequiredService<IFileSystem>();
			ILogger logger = sp.GetRequiredService<ILogger>();
			IOAuthAuthorizationCodeService oauthService = sp.GetRequiredService<IOAuthAuthorizationCodeService>();
			IApplicationClientFactory applicationClientFactory = sp.GetRequiredService<IApplicationClientFactory>();
			return envSettings => BuildEnvironmentScopedSysSettingsManager(
				envSettings, workingDirectoriesProvider, clioFileSystem, fileSystem, logger, oauthService, applicationClientFactory);
		});

		// The container-bound ICompilationHistoryPoller closes over the PROCESS-ACTIVE environment (see the
		// IDataProvider registration in RegisterActiveEnvironmentServices). Any caller that compiles a
		// DIFFERENT environment - env-manage-ui clones settings per menu selection - therefore has to build
		// its own, or it reads compilation history from the wrong stand. Since the completion rule decides
		// the exit code from those rows, reading the wrong stand's history does not degrade the output: it
		// reports a successful build as a transport failure.
		services.AddTransient<Func<EnvironmentSettings, ICompilationHistoryPoller>>(sp => {
			IOAuthAuthorizationCodeService oauthService = sp.GetRequiredService<IOAuthAuthorizationCodeService>();
			return env => BuildEnvironmentScopedCompilationHistoryPoller(env, oauthService);
		});

		RegisterFluentValidators(services);
		return settingsRepository;
	}

	// Extracted from RegisterInto rather than left as an inline factory lambda: the OS branch is the only
	// conditional the containment registration needs, and keeping it out of that already very long
	// registration body is what holds RegisterInto inside its cognitive-complexity budget.
	private static Common.McpWorker.IProcessContainment CreateProcessContainment() =>
		RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
			? new Common.McpWorker.WindowsJobObjectContainment()
			: new Common.McpWorker.UnixProcessGroupContainment();

	/// <summary>
	/// Builds the feature-toggle service this process must run on: the live settings-backed one for an
	/// ordinary clio, and the immutable frozen one for an MCP worker child.
	/// </summary>
	/// <remarks>
	/// A worker's tool surface is fixed inside this container build — MCP primitive registration happens
	/// before the stdio transport is attached — so the generation has to be present at process start. It
	/// arrives in an environment variable the parent composed at spawn; an absent payload freezes every gated
	/// feature OFF rather than falling back to <c>appsettings.json</c>, because that fallback is precisely the
	/// parent/child disagreement being prevented.
	/// </remarks>
	/// <param name="settingsRepository">The settings repository backing the live service.</param>
	/// <returns>The feature-toggle service for this process.</returns>
	private static IFeatureToggleService CreateFeatureToggleService(ISettingsRepository settingsRepository) {
		return McpWorkerEnvironment.IsWorkerProcess
			? new FrozenFeatureToggleService(McpWorkerEnvironment.ReadFrozenFeatures())
			: new FeatureToggleService(settingsRepository);
	}

	private static void RegisterIisHttpsServices(IServiceCollection services) {
		services.AddTransient<INetFrameworkHttpsConfigurator, NetFrameworkHttpsConfigurator>();
		services.AddTransient<IIisCertificateResolver, IisCertificateResolver>();
		services.AddTransient<ICertificateSelectionPrompt, ConsoleCertificateSelectionPrompt>();
		if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
			services.AddTransient<IIisCertificateProvider, WindowsIisCertificateProvider>();
			services.AddTransient<IIisCertificateBindingService, WindowsIisCertificateBindingService>();
		}
		else {
			services.AddTransient<IIisCertificateProvider, NonWindowsIisCertificateProvider>();
			services.AddTransient<IIisCertificateBindingService, NonWindowsIisCertificateBindingService>();
		}
	}

	// Fallback base address for the no-credential local bootstrap case only (never a multi-tenant
	// target): used when the environment supplies no explicit Uri.
	// Composed from Uri.UriSchemeHttp rather than a literal so this loopback bootstrap fallback is not
	// a hardcoded absolute URI (Sonar S1075). It is only ever used when the environment supplies no Uri.
	private static readonly string DefaultLocalhostUri = $"{Uri.UriSchemeHttp}://localhost";

	/// <summary>
	/// Builds a <see cref="SysSettingsManager"/> for one environment with the same dependency set the
	/// DI-resolved manager gets - including the <see cref="ClassifyingDataProvider"/> wrapper, so a read
	/// rejected by authentication is reported as a failure rather than as an empty success.
	/// </summary>
	/// <remarks>
	/// Takes the already-resolved collaborators instead of an <see cref="IServiceProvider"/> ON PURPOSE.
	/// The factory that calls this is invoked from work that outlives the request whose scope produced it
	/// (see the registration site), so resolving anything here would resolve from a disposed provider.
	/// Keeping the provider out of this signature makes that mistake unavailable rather than merely
	/// unmade (issue #1421).
	/// </remarks>
	/// <param name="envSettings">The environment the manager reads settings from.</param>
	/// <param name="workingDirectoriesProvider">Working-directory provider.</param>
	/// <param name="clioFileSystem">clio's own file-system abstraction.</param>
	/// <param name="fileSystem">The <c>System.IO.Abstractions</c> file system.</param>
	/// <param name="logger">Logger.</param>
	/// <returns>A manager bound to <paramref name="envSettings"/>.</returns>
	private static ISysSettingsManager BuildEnvironmentScopedSysSettingsManager(
		EnvironmentSettings envSettings,
		IWorkingDirectoriesProvider workingDirectoriesProvider,
		Clio.Common.IFileSystem clioFileSystem,
		IFileSystem fileSystem,
		ILogger logger,
		IOAuthAuthorizationCodeService oauthService,
		IApplicationClientFactory applicationClientFactory) {
		// Same token rule as RegisterActiveEnvironmentServices: with an access token OR an OAuth client
		// the adapter must never fall back to CreatioClient.Login() when it receives a login page -
		// that crosses the bearer credential boundary (multi-tenant safety, ENG-93208 B1), and an OAuth
		// profile has no username/password to log in with at all.
		IApplicationClient applicationClient = applicationClientFactory.CreateEnvironmentClient(envSettings);
		return new SysSettingsManager(
			applicationClient,
			new ServiceUrlBuilder(envSettings),
			new ClassifyingDataProvider(BuildRemoteDataProvider(envSettings, oauthService)),
			workingDirectoriesProvider,
			clioFileSystem,
			fileSystem,
			logger);
	}

	/// <summary>
	/// Builds a compilation-history poller bound to <paramref name="envSettings"/> rather than to the
	/// process-active environment.
	/// </summary>
	/// <param name="envSettings">The environment whose <c>CompilationHistory</c> is to be read.</param>
	/// <returns>A poller reading that environment.</returns>
	private static ICompilationHistoryPoller BuildEnvironmentScopedCompilationHistoryPoller(
		EnvironmentSettings envSettings, IOAuthAuthorizationCodeService oauthService) =>
		new CompilationHistoryPoller(new LazyDataProvider(() => BuildRemoteDataProvider(envSettings, oauthService)),
			ConsoleLogger.Instance, TimeProvider.System, new CancellableDelay());

	// Builds an ATF RemoteDataProvider for the environment. Bearer-first: an AccessToken is
	// consumed via the dedicated bearer ctor and must never reach the login/password path
	// (multi-tenant safety, ENG-93208 B1). Login/password are passed as-is (no Supervisor default).
	private static RemoteDataProvider BuildRemoteDataProvider(EnvironmentSettings settings, IOAuthAuthorizationCodeService oauthService = null) {
		Clio.Common.ExternalAccess.ExternalAccessSettingsGuard.Validate(settings);
		// ATF.Repository has no session-cookie constructor, so an external-access session cannot back a
		// data provider. Fail closed and name the reason: falling through would build a provider from the
		// login/password branch below - with no credentials present that is the "Supervisor" default, a
		// silent connection as the WRONG identity.
		if (!string.IsNullOrEmpty(settings.ExternalAccessToken)) {
			throw new NotSupportedException(
				"This command reads through ATF.Repository, which cannot run on an external-access session: "
				+ "it accepts a login and password, an OAuth client, or an API token, but not session cookies. "
				+ "Use a command that goes through the Creatio services, or connect with credentials.");
		}
		if (settings.AuthFlow == OAuthFlow.AuthorizationCode) {
			OAuthTokenSet token = oauthService?.ResolveAsync(settings).GetAwaiter().GetResult()
				?? throw new InvalidOperationException("Environment uses SSO sign-in and has no valid session. Run: clio login.");
			return new RemoteDataProvider(settings.Uri, token.AccessToken, settings.IsNetCore);
		}
		if (!string.IsNullOrEmpty(settings.AccessToken)) {
			return new RemoteDataProvider(settings.Uri, settings.AccessToken, settings.IsNetCore);
		}
		if (string.IsNullOrEmpty(settings.ClientId)) {
			return new RemoteDataProvider(settings.Uri, settings.Login, settings.Password, settings.IsNetCore);
		}
		return new RemoteDataProvider(settings.Uri, settings.AuthAppUri, settings.ClientId,
			settings.ClientSecret, settings.IsNetCore);
	}

	// Builds a CreatioClient for the environment. Bearer-first: an AccessToken is consumed via the
	// bearer ctor and must never reach the "Supervisor" fallback (multi-tenant safety, ENG-93208 B1).
	// The Supervisor/localhost default stays reachable ONLY for the no-credential bootstrap case.
	private static CreatioClient BuildCreatioClient(EnvironmentSettings settings, IOAuthAuthorizationCodeService oauthService = null) {
		// Same rule as the application-client factory and Program, asked in one place: a token the
		// caller combined with an access token or an OAuth client must be refused here too, not
		// silently preferred over the identity they named.
		Clio.Common.ExternalAccess.ExternalAccessSettingsGuard.Validate(settings);
		// External access first: the session is established by exchanging the token, and the resulting
		// cookies are imported into a client with NO credentials, so creatio.client treats it as already
		// authenticated and never attempts a login. Falling through to the branches below would connect
		// as "Supervisor" instead - the silent wrong-identity failure this ordering exists to prevent.
		if (!string.IsNullOrEmpty(settings.ExternalAccessToken)) {
			CreatioClient externalAccessClient = new(settings.Uri, userName: null, userPassword: null,
				useUntrustedSsl: false, settings.IsNetCore);
			externalAccessClient.ImportSessionCookies(
				Clio.Common.ExternalAccess.ExternalAccessSessionProvider.CreateDefault()
					.GetSession(settings, settings.ExternalAccessToken));
			return externalAccessClient;
		}
		if (settings.AuthFlow == OAuthFlow.AuthorizationCode) {
			OAuthTokenSet token = oauthService?.ResolveAsync(settings).GetAwaiter().GetResult()
				?? throw new InvalidOperationException("Environment uses SSO sign-in and has no valid session. Run: clio login.");
			return new CreatioClient(settings.Uri ?? DefaultLocalhostUri, token.AccessToken, settings.IsNetCore);
		}
		if (!string.IsNullOrEmpty(settings.AccessToken)) {
			return new CreatioClient(settings.Uri ?? DefaultLocalhostUri, settings.AccessToken, settings.IsNetCore);
		}
		if (string.IsNullOrEmpty(settings.ClientId)) {
			return new CreatioClient(settings.Uri ?? DefaultLocalhostUri, settings.Login ?? "Supervisor",
				settings.Password ?? "Supervisor", true, settings.IsNetCore);
		}
		return CreatioClient.CreateOAuth20Client(settings.Uri, settings.AuthAppUri,
			settings.ClientId, settings.ClientSecret, settings.IsNetCore);
	}

	private static void RegisterActiveEnvironmentServices(
		IServiceCollection services, EnvironmentSettings activeSettings) {
		services.AddSingleton(activeSettings);
		// ClassifyingDataProvider is NOT optional decoration: without it an ATF response whose Success is
		// false reaches the caller as an empty collection and the command reports success (issue #1222).
		// The SAME wrapping is applied in BuildEnvironmentScopedSysSettingsManager - that per-environment
		// path is a second construction site, and a provider left raw there is unprotected.
		services.AddTransient<IDataProvider>(sp => {
			IOAuthAuthorizationCodeService oauthService = sp.GetRequiredService<IOAuthAuthorizationCodeService>();
			return new ClassifyingDataProvider(new LazyDataProvider(() => BuildRemoteDataProvider(activeSettings, oauthService)));
		});
		// Bearer-first; AccessToken must never reach the "Supervisor" fallback below
		// (multi-tenant safety, ENG-93208 B1).
		// Keep the directly resolvable compatibility service separate from the adapter's transport.
		// Microsoft DI owns/disposes factory-returned IDisposable services, so sharing that instance
		// would bypass the adapter's SignalR listener guard during provider teardown. Both remain lazy,
		// which is required because constructing an OAuth client fetches its token over the network.
		services.AddSingleton<CreatioClient>(sp => {
			IOAuthAuthorizationCodeService oauthService = sp.GetRequiredService<IOAuthAuthorizationCodeService>();
			return BuildCreatioClient(activeSettings, oauthService);
		});
		services.AddSingleton<IApplicationClient>(sp => {
			IApplicationClientFactory applicationClientFactory = sp.GetRequiredService<IApplicationClientFactory>();
			// Bearer path must never re-login: wire NoReauthExecutor (the DI'd IReauthExecutor)
			// so an ephemeral bearer client cannot fall back to a login/password re-auth
			// (multi-tenant safety, ENG-93208 B1). Non-bearer keeps the adapter's default
			// internal closure-based ReauthExecutor byte-for-byte. The adapter is the sole
			// lifetime owner; registering the raw disposable client would bypass its listener
			// teardown guard when the child provider is disposed.
			// An OAuth client (ClientId) is a token shape too and has no username/password, so it takes
			// the same no-login executor; only a login/password profile keeps the login-capable one.
			return applicationClientFactory.CreateEnvironmentClient(activeSettings);
		});
		services.AddTransient<SysSettingsManager>();
	}

	private static IKubernetes CreateKubernetesClient() {
		try {
			KubernetesClientConfiguration config = KubernetesClientConfiguration.BuildConfigFromConfigFile();
			Uri.TryCreate(config.Host, UriKind.Absolute, out Uri uriResult);
			if (uriResult is null || (uriResult.Scheme != Uri.UriSchemeHttp && uriResult.Scheme != Uri.UriSchemeHttps)) {
				throw new InvalidOperationException("Invalid Kubernetes configuration host.");
			}
			k8sDns = uriResult.Host;
			return new Kubernetes(config);
		}
		catch {
			return new FakeKubernetes();
		}
	}

	/// <summary>
	/// Registers the MCP server host (options, request filters, feature-gated tool/resource/prompt
	/// types) into <paramref name="services"/> and returns the <see cref="IMcpServerBuilder"/> so
	/// the caller can chain the transport (<c>.WithStdioServerTransport()</c> or
	/// <c>.WithHttpTransport()</c>).
	/// </summary>
	internal static IMcpServerBuilder RegisterMcpServer(
		IServiceCollection services,
		ISettingsRepository settingsRepository,
		bool takesCallCredentials = false) {
		JsonSerializerOptions mcpSerializerOptions = CreateMcpSerializerOptions();
		Assembly mcpAssembly = Assembly.GetExecutingAssembly();
		IFeatureToggleService mcpFeatureToggleService = CreateFeatureToggleService(settingsRepository);
		IMcpServerBuilder mcpServerBuilder = services.AddMcpServer(options => {
					options.Capabilities ??= new();
					// MCP9005: advertise the deprecated Logging capability for legacy initialize clients
					// retained by the hybrid HTTP transport. Modern discovery-first clients do not depend on it.
#pragma warning disable MCP9005
					options.Capabilities.Logging = new();
#pragma warning restore MCP9005
					options.ServerInstructions = McpServerInstructions.Text;
				})
				.WithRequestFilters(filters => {
					if (takesCallCredentials) {
						filters.AddCallToolFilter(CallCredentials.Capture);
					}
					filters.AddCallToolFilter(McpToolErrorFilter.HandleCallToolErrors);
					filters.AddListResourcesFilter(KnowledgeResourceDiscoveryFilter.AppendKnowledgeResources);
				});
		McpFeatureToggleFilter.RegisterEnabledPrimitives(
			mcpServerBuilder, mcpAssembly, mcpFeatureToggleService.IsEnabled, mcpSerializerOptions);
		if (!McpWorkerEnvironment.IsWorkerProcess && mcpFeatureToggleService.IsFeatureEnabled(McpSkills.FeatureName)) {
			McpSkills.Register(mcpServerBuilder);
		}
		// After the SDK fills the tool collection: each listed tool's _meta carries what it does (McpToolFacts).
		services.PostConfigure<McpServerOptions>(McpToolFactsListing.Attach);
		return mcpServerBuilder;
	}

	private static EnvironmentSettings ResolveActiveSettings(
		EnvironmentSettings settings,
		BindingsModuleRegistrationProfile profile,
		SettingsBootstrapResult bootstrapResult) {
		if (settings is not null) {
			return settings;
		}
		if (profile == BindingsModuleRegistrationProfile.EnvironmentScoped) {
			return bootstrapResult.ResolvedEnvironment ?? CreateBootstrapPlaceholderEnvironment();
		}
		return CreateBootstrapPlaceholderEnvironment();
	}

	/// <summary>
	/// Creates <see cref="JsonSerializerOptions"/> for MCP tool/prompt argument deserialization and for the
	/// text a tool's return value is serialized into.
	/// Enables out-of-order metadata properties so that the
	/// <c>"type"</c> polymorphic discriminator does not have to be the first JSON property —
	/// LLMs do not guarantee JSON property ordering.
	/// </summary>
	/// <remarks>
	/// <see cref="Clio.Command.McpServer.McpResultJsonEncoder"/> (ENG-99970): the default encoder escapes for
	/// embedding in HTML, writing a quote inside a string as <c>\u0022</c> and an apostrophe, backtick, dash or
	/// any non-ASCII character as a six-character sequence. A tool result is read by an agent over JSON-RPC and
	/// never embedded in a page, so that escaping only costs: guidance articles came back ~10% larger, and
	/// describe-business-process's graph, carried as a string, paid six characters for every quote. The encoder
	/// is relaxed except for invisible Format characters (bidi, zero-width), which stay escaped.
	/// </remarks>
	internal static JsonSerializerOptions CreateMcpSerializerOptions() {
		JsonSerializerOptions options = new(McpJsonUtilities.DefaultOptions);
		// SDK 2.4 includes null properties by default. Keep clio's existing compact tool response contract.
		options.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
		options.AllowOutOfOrderMetadataProperties = true;
		options.Encoder = Clio.Command.McpServer.McpResultJsonEncoder.Instance;
		return options;
	}

	private static EnvironmentSettings CreateBootstrapPlaceholderEnvironment() {
		return new EnvironmentSettings {
			Uri = CreateBootstrapPlaceholderUri(),
			Login = string.Empty,
			Password = string.Empty
		};
	}

	private static string CreateBootstrapPlaceholderUri() {
		return new UriBuilder(Uri.UriSchemeHttp, "localhost")
			.Uri
			.GetComponents(UriComponents.SchemeAndServer, UriFormat.Unescaped);
	}

	private static void LogBootstrapDiagnostics(
		BindingsModuleRegistrationProfile profile,
		SettingsBootstrapReport report) {
		if (profile != BindingsModuleRegistrationProfile.Bootstrap) {
			return;
		}
		lock (BootstrapDiagnosticsSyncRoot) {
			if (_bootstrapDiagnosticsLogged) {
				return;
			}
			if (BuildBootstrapDiagnosticMessage(report) is not string message) {
				return;
			}
			ConsoleLogger.Instance.WriteWarning(message);
			_bootstrapDiagnosticsLogged = true;
		}
	}

	/// <summary>
	/// Builds the one startup diagnostic line a bootstrap report deserves, or <see langword="null"/>
	/// when it deserves none.
	/// </summary>
	/// <remarks>
	/// A shape mismatch is reported for BOTH the degraded and the broken status, and WITHOUT the
	/// "fix or delete it" tail: the file is valid JSON that a newer clio wrote, so the hand fix that
	/// sentence asks for is the wrong action (issue #1462). Reporting it in the degraded case matters
	/// most - there the command goes on working, and without this line a section the running build
	/// silently dropped would never be mentioned outside the MCP health tool.
	/// </remarks>
	/// <param name="report">The bootstrap report to describe.</param>
	/// <returns>The warning text, or <see langword="null"/> when the report is unremarkable.</returns>
	internal static string BuildBootstrapDiagnosticMessage(SettingsBootstrapReport report) {
		if (report.RepairsApplied.Count > 0) {
			string repairs = string.Join("; ", report.RepairsApplied.Select(repair => repair.Message));
			return $"clio settings bootstrap repaired {repairs}. "
				+ $"Active environment: {report.ResolvedActiveEnvironmentKey ?? "<none>"}.";
		}
		SettingsIssue shapeMismatch = report.ShapeMismatch;
		if (shapeMismatch is not null) {
			return $"clio settings bootstrap is degraded. {shapeMismatch.Message} "
				+ $"File path: {report.SettingsFilePath}.";
		}
		if (string.Equals(report.Status, "broken", StringComparison.OrdinalIgnoreCase)) {
			string issue = report.Issues.FirstOrDefault()?.Message
				?? "appsettings.json is unreadable.";
			return $"clio settings bootstrap is degraded. {issue} File path: {report.SettingsFilePath}. "
				+ "Fix or delete it and retry — clio never rewrites a broken settings file on its own, "
				+ "so a hand fix (or deletion, if the registered environments are not worth recovering) "
				+ "is the only way forward.";
		}
		return null;
	}
	
	private static void RegisterAssemblyInterfaceTypes(IServiceCollection services){
		Type[] types = Assembly.GetExecutingAssembly().GetTypes();
		foreach (Type type in types) {
			if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition || type == typeof(ConsoleLogger)
				// The frozen feature-toggle service takes a runtime-only constructor argument — the immutable
				// map the parent handed this worker at spawn — so the scan cannot construct it and
				// ValidateOnBuild would stop every host from starting. CreateFeatureToggleService is the only
				// site allowed to build it, which is also what keeps the parser gate and the MCP tool surface
				// on one generation.
				|| type == typeof(FrozenFeatureToggleService)) {
				continue;
			}
			// An exception is never a service. Registering one (they carry a marker interface such as
			// IAuthoritativeErrorMessage) makes DI try to construct it, and its `string message` ctor cannot be
			// resolved — ValidateOnBuild then fails and the whole host, mcp-server included, refuses to start.
			if (typeof(Exception).IsAssignableFrom(type)) {
				continue;
			}
			foreach (Type implementedInterface in type.GetInterfaces()) {
				if (implementedInterface.Namespace is null
					|| !implementedInterface.Namespace.StartsWith("Clio", StringComparison.Ordinal)
					|| !implementedInterface.Name.StartsWith("I", StringComparison.Ordinal)
					|| implementedInterface == typeof(IDbOperationLogSession)
					|| implementedInterface == typeof(IMessageChannelHubConnection)
					// ReauthExecutor requires a per-adapter Login closure; it is created by
					// CreatioClientAdapter rather than resolved from DI.
					|| implementedInterface == typeof(IReauthExecutor)
					// LoginDiagnostics holds per-adapter state (client correlation token, attempt
					// counter); it is created by CreatioClientAdapter, not resolved from DI.
					|| implementedInterface == typeof(ILoginDiagnostics)
					// CreatioClientTransport wraps the adapter's own Lazy<CreatioClient>; like the two
					// above it is per-adapter state created by CreatioClientAdapter, and its only
					// constructor argument is that lazy client, which DI cannot supply.
					|| implementedInterface == typeof(ICreatioClientTransport)
					// Application-client implementations have ownership-sensitive constructors and
					// are registered explicitly for the active environment. Auto-registration would
					// either create an unbound adapter or introduce a circular ownership lease.
					|| implementedInterface == typeof(IApplicationClient)
					|| implementedInterface == typeof(ICreatioApplicationClient)
					|| implementedInterface == typeof(IOwnedApplicationClient)
					// These services retain obsolete public constructors for binary compatibility;
					// their modern constructors are selected by explicit factory registrations.
					|| implementedInterface == typeof(Clio.Common.BrowserSession.IBrowserSessionService)
					|| implementedInterface == typeof(ISysImageUploader)
					// CliogateHttpReadinessProbe takes runtime-only ctor args (an HttpClient, the
					// attempt budget, and inter-attempt delays); it is constructed by the e2e
					// readiness wait, not resolved from DI.
					|| implementedInterface == typeof(ICliogateHttpReadinessProbe)
					// A CDP session and its transport are per-connection objects the headless launcher builds around the
					// DevTools pipe of the browser it started, and the browser handle around that process; none is a service
					// DI can construct (page-smoke, ENG-103032, ENG-103330).
					|| implementedInterface == typeof(Clio.Common.BrowserSession.ICdpSession)
					|| implementedInterface == typeof(Clio.Common.BrowserSession.ICdpTransport)
					|| implementedInterface == typeof(Clio.Common.BrowserSession.IHeadlessBrowser)
					// The native lifetime of a browser the pipe spawner started (an unreaped child, an open process
					// handle) exists only around that process (ENG-103330).
					|| implementedInterface == typeof(Clio.Common.BrowserSession.IPipeProcessLifetime)
					// Each MCP host registers the credential-passthrough seam explicitly (the
					// registerMcpHost block for stdio, McpHttpServerCommand.Run for mcp-http): the
					// HTTP accessor depends on IHttpContextAccessor, which is not part of the stdio
					// graph. Auto-registering them here would fail ValidateOnBuild in that graph.
					|| implementedInterface == typeof(ICredentialContextAccessor)
					|| implementedInterface == typeof(ICredentialHeaderParser)
					// The edge API-key gate is registered as an instance in the mcp-http host
					// (McpHttpServerCommand.Run) because its key set is resolved at Run time from
					// the CLI flag + env var. Auto-registering the type here has no key set and
					// pollutes the stdio graph.
					|| implementedInterface == typeof(IPlatformApiKeyGate)
					// The SSRF / egress target-url validator is registered as an instance in the
					// mcp-http host (McpHttpServerCommand.Run) because its policy (bound host +
					// --allowed-base-urls allowlist) is resolved at Run time. Auto-registering the
					// type here has no policy and pollutes the stdio graph.
					|| implementedInterface == typeof(ITargetUrlValidator)
					// The session-container cache is registered explicitly (a DEFAULT singleton in the
					// shared build, a run-time-configured instance in the mcp-http host). Its impl ctor
					// takes primitive TimeSpan/int args that DI cannot resolve, so auto-registering the
					// type here would fail ValidateOnBuild.
					|| implementedInterface == typeof(ISessionContainerCache)
					// The per-tenant execution lock provider (FR-05) is registered explicitly as the
					// process-wide shared instance. Its impl ctor is private (locks must be shared across
					// every container the host builds), so auto-registering the type would fail
					// ValidateOnBuild.
					|| implementedInterface == typeof(ITenantExecutionLockProvider)
					// The compile-creatio operation registry (ENG-91315) is registered explicitly as a
					// SINGLETON. Its ctor has no unresolvable args, so the auto-scan COULD register it —
					// but only as a transient, which would give compile-creatio and compile-status each
					// their own empty table and silently break status polling.
					|| implementedInterface == typeof(ICompileOperationRegistry)
					// The restart readiness-wait registry (ENG-91315), like the compile registry above, is
					// registered explicitly as a SINGLETON; the auto-scan would give restart-by-environment-name
					// and restart-status each their own empty table and silently break status polling.
					|| implementedInterface == typeof(IRestartOperationRegistry)
					// The bundled-package catalog is registered explicitly as a SINGLETON so the archive's
					// descriptor is decompressed once instead of on every gated call. Its ctor resolves
					// cleanly, so the auto-scan WOULD register it — as a transient, and which registration
					// won would then depend on declaration order rather than on intent.
					|| implementedInterface == typeof(IBundledPackageCatalog)
					// odata-create's key-type cache is registered explicitly as a SINGLETON: as a transient each
					// call would get an empty cache and read the multi-megabyte $metadata again for every batch.
					|| implementedInterface == typeof(IODataKeyTypeCache)
					// Knowledge services use explicit singleton registrations because they retain immutable
					// runtime snapshots, source locks, and transport clients across MCP requests.
					|| implementedInterface.Namespace == typeof(Command.McpServer.Knowledge.IKnowledgeBundleRuntime).Namespace
					// The MCP worker execution boundary (ENG-95262 Stage 2) registers its whole namespace
					// explicitly, and every reason is a correctness one rather than a preference:
					// IProcessContainment has two implementations and the scan would let declaration order
					// decide which platform's containment a host gets; the supervisor must be a SINGLETON or
					// its concurrency cap bounds nothing; and the per-worker handle, lease and contained-worker
					// types take runtime-only constructor arguments (streams and delegates over one live
					// process), so auto-registering them would fail ValidateOnBuild and stop the host from
					// starting at all.
					|| implementedInterface.Namespace == typeof(Common.McpWorker.IProcessContainment).Namespace
					// The worker MCP relay namespace (ENG-95262 Stage 4a/6) is registered explicitly in
					// RegisterInto — with deliberate, differing lifetimes — rather than swept up by the scan.
					// Skipping it also keeps the per-worker runtime types out of the container: WorkerRelaySession
					// takes a live transport no container can supply, and auto-registering that would fail
					// ValidateOnBuild and stop every host from starting.
					|| implementedInterface.Namespace == typeof(Command.McpServer.Relay.IWorkerMcpRelay).Namespace
					// The execution-routing authority and the metadata reader it wraps (ENG-95262 Stage 4b)
					// are registered explicitly as SINGLETONS in RegisterInto. Their constructors resolve
					// cleanly, so the scan WOULD register them — as transients, and every dispatch site would
					// then get its own copy of the routing rule on whichever transport did not override the
					// lifetime. Skipping them here makes "one authority per host" a property of the
					// registration rather than of declaration order.
					|| implementedInterface == typeof(Command.McpServer.IMcpToolExecutionMetadataReader)
					|| implementedInterface == typeof(Command.McpServer.IMcpExecutionRouter)
					// The worker-path gate is registered explicitly as a SINGLETON beside the router it
					// feeds (ENG-95262 Stage 6), for the same reason: a transient copy per resolution turns
					// "this process may not spawn workers" into a per-call re-derivation.
					|| implementedInterface == typeof(Command.McpServer.IMcpWorkerPathGate)
					|| implementedInterface == typeof(Command.McpServer.IMcpWorkerCohort)
					|| implementedInterface == typeof(IKnowledgeSourceManagementService)
					|| implementedInterface == typeof(IKnowledgeReferenceExampleService)
					|| implementedInterface == typeof(IKnowledgeGuidanceResourceAdapter)
					// The page-bundle diff appliers are registered explicitly as per-call Func<> factories
					// (they retain per-chain alias state, so each diff chain needs its own instance). Their ctor
					// takes a primitive bool arg DI cannot resolve, so auto-registering the type here would fail
					// ValidateOnBuild.
					|| implementedInterface == typeof(IJsonDiffApplier)
					|| implementedInterface == typeof(IJsonPathDiffApplier)) {
					continue;
				}
				services.AddTransient(implementedInterface, type);
			}
		}
	}

	internal static Version ResolveKnowledgeBundleClioVersion(Version assemblyVersion) {
		if (assemblyVersion is null
				|| (assemblyVersion.Major == 0
					&& assemblyVersion.Minor == 0
					&& assemblyVersion.Build <= 0
					&& assemblyVersion.Revision <= 0)) {
			return DevelopmentKnowledgeBundleClioVersion;
		}
		return assemblyVersion;
	}

	private static void RegisterFluentValidators(IServiceCollection services){
		Type validatorInterfaceType = typeof(IValidator<>);
		Type[] types = Assembly.GetExecutingAssembly().GetTypes();
		foreach (Type type in types) {
			if (!type.IsClass || type.IsAbstract) {
				continue;
			}
			Type[] validatorInterfaces = type.GetInterfaces();
			foreach (Type validatorInterface in validatorInterfaces) {
				if (!validatorInterface.IsGenericType
					|| validatorInterface.GetGenericTypeDefinition() != validatorInterfaceType) {
					continue;
				}
				services.AddTransient(validatorInterface, type);
			}
		}
	}

	#endregion

	private sealed class LazyDataProvider : IDataProvider {
		private readonly Lazy<IDataProvider> _lazy;
		internal LazyDataProvider(Func<IDataProvider> factory) => _lazy = new(factory);
		public IDefaultValuesResponse GetDefaultValues(string entitySchemaName) => _lazy.Value.GetDefaultValues(entitySchemaName);
		public IItemsResponse GetItems(ISelectQuery selectQuery) => _lazy.Value.GetItems(selectQuery);
		public IExecuteResponse BatchExecute(List<IBaseQuery> queries) => _lazy.Value.BatchExecute(queries);
		public T GetSysSettingValue<T>(string sysSettingCode) => _lazy.Value.GetSysSettingValue<T>(sysSettingCode);
		public bool GetFeatureEnabled(string featureCode) => _lazy.Value.GetFeatureEnabled(featureCode);
		public IExecuteProcessResponse ExecuteProcess(IExecuteProcessRequest request) => _lazy.Value.ExecuteProcess(request);
	}

}
#pragma warning restore CLIO001 // Non-nullable field is uninitialized.
