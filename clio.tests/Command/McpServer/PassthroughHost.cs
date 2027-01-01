using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.UserEnvironment;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The services of an HTTP host that gives credentials per request, with two stand-in sites listening: the one the
/// request's credentials belong to, and the one registered as clio's active environment.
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
	private readonly ServiceProvider _services;
	private readonly Action _restoreProcess;

	/// <summary>Starts both sites and builds the host's services.</summary>
	/// <param name="homeFolder">The folder that stands for clio's home.</param>
	/// <param name="fileSystem">clio's file system; the settings with the registered environment are added to it.</param>
	/// <param name="allowHostFiles">Whether the host was started with <c>--allow-host-files</c>.</param>
	internal PassthroughHost(string homeFolder, MockFileSystem fileSystem, bool allowHostFiles = false) {
		_credentials = new CredentialContextAccessor(_request);
		_restoreProcess = RedirectProcess(homeFolder, fileSystem);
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
		ServiceCollection services = new();
		ISettingsRepository settings = new BindingsModule(fileSystem).RegisterInto(services);
		BindingsModule.RegisterMcpServer(services, settings);
		services.AddSingleton(_credentials);
		services.AddSingleton(new HostFilePolicy(allowHostFiles));
		// clio's files are in memory here, where no owner can be set on them.
		services.AddSingleton(Substitute.For<IFileSecurityHardening>());
		services.AddSingleton<ITargetUrlValidator>(new TargetUrlValidator("127.0.0.1", [RequestSite.Url]));
		services.AddSingleton<ISessionContainerCache>(new SessionContainerCache(TimeSpan.FromMinutes(5), 300));
		_services = services.BuildServiceProvider();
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
		_request.HttpContext = new DefaultHttpContext();
		_credentials.Current = new CredentialContext(url, CredentialMaterial.FromLoginPassword(user, RequestPassword),
			true, McpTransport.Http, true);
		return url;
	}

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
		await _services.DisposeAsync();
		RequestSite.Dispose();
		RegisteredSite.Dispose();
		_restoreProcess();
	}

	private static Action RedirectProcess(string homeFolder, IFileSystem fileSystem) {
		IFileSystem original = SettingsRepository.FileSystem;
		McpHostTransportKind transport = McpHostTransport.Current;
		string home = Environment.GetEnvironmentVariable(HomeVariable);
		string registry = Environment.GetEnvironmentVariable(ComponentRegistryClient.CdnBaseUrlEnvironmentVariable);
		SettingsRepository.FileSystem = fileSystem;
		McpHostTransport.Current = McpHostTransportKind.Http;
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
