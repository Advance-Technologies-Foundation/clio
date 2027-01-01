using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.UserEnvironment;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The services of a host that gets credentials with each call, in a header over HTTP or in <c>_meta</c> over stdio,
/// with two stand-in sites listening: the one the call's credentials belong to, and the one registered as clio's active
/// environment.
/// </summary>
/// <remarks>
/// The registered site is the trap. A lookup by a blank name answers with it, so code that forgets the request's
/// credentials signs in to a site the caller never named. Nothing may ever reach it from a request like that.
/// It swaps clio's file system, home and transport, which are process-wide, so its tests do not run in parallel.
/// </remarks>
internal sealed class PassthroughHost : IAsyncDisposable {

	/// <summary>The password every request brings.</summary>
	internal const string RequestPassword = "request-password";

	/// <summary>The name of the registered, active environment.</summary>
	internal const string RegisteredName = "registered";

	private const string HomeVariable = "CLIO_HOME";

	// A closed port: the component registry is not a site, and a unit test does not go to the internet for it.
	private const string NoRegistry = "http://127.0.0.1:9";

	private readonly HttpContextAccessor _request = new();
	private readonly AsyncLocal<CancellationTokenSource> _requestEnd = new();
	private readonly ICredentialContextAccessor _credentials;
	private readonly McpTransport _transport;
	private readonly IServiceProvider _services;
	private readonly Action _restoreProcess;
	private JsonObject _meta;

	/// <summary>Starts both sites and builds the host's services.</summary>
	/// <param name="homeFolder">The folder that stands for clio's home.</param>
	/// <param name="fileSystem">clio's file system; the settings with the registered environment are added to it.</param>
	/// <param name="allowHostFiles">
	/// Whether an HTTP host was started with <c>--allow-host-files</c>; a stdio host always shares its files.
	/// </param>
	/// <param name="transport">The transport of the host.</param>
	internal PassthroughHost(string homeFolder, MockFileSystem fileSystem, bool allowHostFiles = false,
		McpTransport transport = McpTransport.Http) {
		_transport = transport;
		_credentials = new CredentialContextAccessor(_request);
		_restoreProcess = RedirectProcess(homeFolder, fileSystem, transport);
		fileSystem.AddFile(SettingsRepository.AppSettingsFile, new MockFileData(JsonSerializer.Serialize(new {
			ActiveEnvironmentKey = RegisteredName,
			Autoupdate = false,
			features = new Dictionary<string, bool> { ["deploy-identity"] = true, ["watch-compilation"] = true },
			Environments = new Dictionary<string, object> {
				[RegisteredName] = new {
					Uri = RegisteredSite.Url, Login = "registered-user", Password = "registered-password", IsNetCore = true
				}
			}
		})));
		_services = transport == McpTransport.Stdio ? BuildStdioHost(fileSystem) : BuildHttpHost(fileSystem, allowHostFiles);
	}

	/// <summary>The site the credentials of the requests belong to.</summary>
	internal CreatioSiteStub RequestSite { get; } = new();

	/// <summary>The site registered as the active environment, with its own stored credentials.</summary>
	internal CreatioSiteStub RegisteredSite { get; } = new();

	/// <summary>The host's services.</summary>
	internal IServiceProvider Services => _services;

	/// <summary>The token a tool gets with the current request of this asynchronous flow.</summary>
	internal CancellationToken RequestToken => _requestEnd.Value.Token;

	/// <summary>
	/// Makes what the caller runs next, in this asynchronous flow, a request with its own credentials. The request
	/// before it in this flow is over.
	/// </summary>
	/// <param name="user">The user of the request.</param>
	/// <param name="path">A path under <see cref="RequestSite"/>, for tests that tell their calls apart by it.</param>
	/// <returns>The address of the request's site.</returns>
	internal string ReceiveCredentials(string user, string path = "") {
		string url = RequestSite.Url + path;
		EndRequest();
		_requestEnd.Value = new CancellationTokenSource();
		if (_transport == McpTransport.Stdio) {
			_meta = MetaOf(url, user);
			return url;
		}
		_request.HttpContext = new DefaultHttpContext();
		_credentials.Current = new CredentialContext(url, CredentialMaterial.FromLoginPassword(user, RequestPassword),
			true, McpTransport.Http, true);
		return url;
	}

	/// <summary>
	/// Runs what a call does as the host runs it, with the credentials of <see cref="ReceiveCredentials"/>.
	/// </summary>
	/// <typeparam name="TResult">The answer of the call.</typeparam>
	/// <param name="call">The call.</param>
	/// <returns>What <paramref name="call"/> returned.</returns>
	internal async Task<TResult> RunCallAsync<TResult>(Func<Task<TResult>> call) {
		if (_transport == McpTransport.Http) {
			return await call();
		}
		RequestContext<CallToolRequestParams> request = McpRequestContextTestFactory.CreateCallToolContext("any");
		request.Services = _services;
		request.Params.Meta = _meta;
		TResult result = default;
		bool ran = false;
		CallToolResult answer = await CallCredentials.Capture(async (_, _) => {
			ran = true;
			result = await call();
			return new CallToolResult();
		})(request, CancellationToken.None);
		return ran ? result : throw new InvalidOperationException($"The call was refused: {JsonSerializer.Serialize(answer.Content)}");
	}

	/// <summary>The <c>_meta</c> of a stdio call that brings credentials.</summary>
	/// <param name="url">The address of the site.</param>
	/// <param name="user">The user.</param>
	/// <returns>The <c>_meta</c>.</returns>
	internal static JsonObject MetaOf(string url, string user) => new() {
		[CallCredentials.MetaKey] = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
			url, login = user, password = RequestPassword, isNetCore = true
		})))
	};

	/// <summary>
	/// Ends the request of this asynchronous flow as the web server does once it is answered: also what the request
	/// left running finds no <see cref="HttpContext"/> any more, and <see cref="RequestToken"/> is cancelled.
	/// </summary>
	internal void EndRequest() {
		_request.HttpContext = null;
		_requestEnd.Value?.Cancel();
	}

	/// <inheritdoc />
	public async ValueTask DisposeAsync() {
		await ((IAsyncDisposable)_services).DisposeAsync();
		RequestSite.Dispose();
		RegisteredSite.Dispose();
		_restoreProcess();
	}

	private ServiceProvider BuildHttpHost(IFileSystem fileSystem, bool allowHostFiles) {
		ServiceCollection services = new();
		ISettingsRepository settings = new BindingsModule(fileSystem).RegisterInto(services);
		BindingsModule.RegisterMcpServer(services, settings);
		services.AddSingleton(_credentials);
		services.AddSingleton(new HostFilePolicy(allowHostFiles));
		services.AddSingleton<ITargetUrlValidator>(new TargetUrlValidator("127.0.0.1", [RequestSite.Url]));
		AddStandIns(services);
		return services.BuildServiceProvider();
	}

	// What `clio mcp-server` builds. It answers as a worker process does, which a relayed call reaches with its _meta:
	// the host itself would start one, and a test has no clio to start.
	private static IServiceProvider BuildStdioHost(IFileSystem fileSystem) =>
		new BindingsModule(fileSystem).Register(registerMcpHost: true, additionalRegistrations: services => {
			services.AddSingleton<IMcpWorkerPathGate>(new McpWorkerPathGate(() => McpHostTransportKind.Stdio, () => true));
			AddStandIns(services);
		});

	private static void AddStandIns(IServiceCollection services) {
		// clio's files are in memory here, where no owner can be set on them.
		services.AddSingleton(Substitute.For<IFileSecurityHardening>());
		services.AddSingleton<ISessionContainerCache>(new SessionContainerCache(TimeSpan.FromMinutes(5), 300));
	}

	private static Action RedirectProcess(string homeFolder, IFileSystem fileSystem, McpTransport hostTransport) {
		IFileSystem original = SettingsRepository.FileSystem;
		McpHostTransportKind transport = McpHostTransport.Current;
		string home = Environment.GetEnvironmentVariable(HomeVariable);
		string registry = Environment.GetEnvironmentVariable(ComponentRegistryClient.CdnBaseUrlEnvironmentVariable);
		SettingsRepository.FileSystem = fileSystem;
		McpHostTransport.Current = hostTransport == McpTransport.Stdio ? McpHostTransportKind.Stdio : McpHostTransportKind.Http;
		Environment.SetEnvironmentVariable(HomeVariable, homeFolder);
		Environment.SetEnvironmentVariable(ComponentRegistryClient.CdnBaseUrlEnvironmentVariable, NoRegistry);
		return () => {
			SettingsRepository.FileSystem = original;
			McpHostTransport.Current = transport;
			Environment.SetEnvironmentVariable(HomeVariable, home);
			Environment.SetEnvironmentVariable(ComponentRegistryClient.CdnBaseUrlEnvironmentVariable, registry);
		};
	}
}
