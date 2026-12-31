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
using Microsoft.Extensions.DependencyInjection;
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

	/// <summary>The name of the registered, active environment.</summary>
	internal const string RegisteredName = "registered";

	private const string HomeVariable = "CLIO_HOME";

	// A closed port: the component registry is not a site, and a unit test does not go to the internet for it.
	private const string NoRegistry = "http://127.0.0.1:9";

	private readonly RequestIdentity _identity = new();
	private readonly ServiceProvider _services;
	private readonly Action _restoreProcess;

	/// <summary>Starts both sites and builds the host's services.</summary>
	/// <param name="homeFolder">The folder that stands for clio's home.</param>
	/// <param name="fileSystem">clio's file system; the settings with the registered environment are added to it.</param>
	internal PassthroughHost(string homeFolder, MockFileSystem fileSystem) {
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
		services.AddSingleton<ICredentialContextAccessor>(_identity);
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

	/// <summary>
	/// Makes what the caller runs next, in this asynchronous flow, a request with its own credentials.
	/// </summary>
	/// <param name="user">The user of the request.</param>
	/// <param name="path">A path under <see cref="RequestSite"/>, for tests that tell their calls apart by it.</param>
	/// <returns>The address of the request's site.</returns>
	internal string ReceiveCredentials(string user, string path = "") {
		string url = RequestSite.Url + path;
		_identity.Current = new CredentialContext(url, CredentialMaterial.FromLoginPassword(user, "request-password"),
			true, McpTransport.Http, true);
		return url;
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

	/// <summary>
	/// The credentials of the current request. Like the HTTP host's, they follow the call they came with: a tool that
	/// outlives its call does not see the next one's.
	/// </summary>
	private sealed class RequestIdentity : ICredentialContextAccessor {
		private readonly AsyncLocal<CredentialContext> _current = new();

		public CredentialContext Current {
			get => _current.Value;
			set => _current.Value = value;
		}
	}
}
