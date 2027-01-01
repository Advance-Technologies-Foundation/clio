using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.UserEnvironment;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NUnit.Framework;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// A <see cref="PassthroughHost"/> with a scratch folder, and the call of one tool in it: what the tests need that
/// call the real tools with the credentials of a request.
/// </summary>
[Category("Integration")] // listens on loopback and works on real folders
[Property("Module", "McpServer")]
[NonParallelizable] // PassthroughHost and the working directory are process-wide
public abstract class PassthroughToolCallFixture(McpTransport transport, bool allowHostFiles) {

	/// <summary>The transport the calls of this fixture come over.</summary>
	protected McpTransport Transport { get; } = transport;

	// How long a tool may go on after its first signed-in request. The few that wait for a site to come back from a
	// restart have shown by then which site they are on.
	private static readonly TimeSpan Settling = TimeSpan.FromSeconds(2);
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

	private MockFileSystem _fileSystem;
	private protected PassthroughHost _host;
	private protected string _folder;
	private string _workingDirectory;

	[OneTimeSetUp]
	public void StartHost() {
		_folder = Directory.CreateTempSubdirectory("clio-passthrough-").FullName;
		_workingDirectory = Environment.CurrentDirectory;
		Environment.CurrentDirectory = Directory.CreateDirectory(Path.Combine(_folder, "workspace")).FullName;
		// The physical path, which is how the working directory reports it where the temporary folder is a link.
		_folder = Path.GetDirectoryName(Environment.CurrentDirectory);
		_fileSystem = new MockFileSystem(new Dictionary<string, MockFileData>(), Environment.CurrentDirectory);
		AddSampleFiles();
		_host = new PassthroughHost(Path.Combine(_folder, "home"), _fileSystem, allowHostFiles, Transport);
	}

	[OneTimeTearDown]
	public async Task StopHost() {
		if (_host is not null) {
			await _host.DisposeAsync();
		}
		Environment.CurrentDirectory = _workingDirectory;
		Directory.Delete(_folder, recursive: true);
	}

	private protected (CreatioSiteRequest[] Calls, CreatioSiteRequest[] Strays) TakeRequests(string site) => (
		[.. _host.RequestSite.TakeRequests().Where(request => request.Path.StartsWith(site, StringComparison.Ordinal))],
		[.. _host.RegisteredSite.TakeRequests()]);

	private protected async Task<string> CallAsync(string toolName, string arguments, string user) {
		string json = arguments
			.Replace(PassthroughSiteReachCatalog.FolderToken, Escape(_folder), StringComparison.Ordinal)
			.Replace(PassthroughSiteReachCatalog.TemporaryToken, Escape(_fileSystem.Path.GetTempPath().TrimEnd('/', '\\')), StringComparison.Ordinal);
		using CancellationTokenSource cut = new();
		RequestContext<CallToolRequestParams> context = McpRequestContextTestFactory.CreateCallToolContext(ClioRunTool.ToolName);
		context.Services = _host.Services;
		Task<CallToolResult> call = Task.Run(() => _host.RunCallAsync(() => _host.Services.GetRequiredService<IClioRunExecutor>()
			.RunAsync(toolName, JsonDocument.Parse(json).RootElement, destructiveSurface: true, context, cut.Token).AsTask()));
		Task signedIn = _host.RequestSite.WaitForRequestAsync(user, cut.Token);
		if (await Task.WhenAny(call, signedIn, Task.Delay(Patience, cut.Token)) != call) {
			await Task.WhenAny(call, Task.Delay(Settling, cut.Token));
		}
		bool finished = call.IsCompleted;
		await cut.CancelAsync();
		return finished
			? string.Join('\n', (await call).Content.OfType<TextContentBlock>().Select(block => block.Text))
			: "(still running)";
	}

	private static string Escape(string path) => JsonEncodedText.Encode(path).ToString();

	// Some tools read a file through clio's file system and some from disk, so the samples are in both.
	private void AddSampleFiles() {
		AddSampleFile("probe.txt", "probe"u8.ToArray());
		AddSampleFile("probe.zip", "probe"u8.ToArray());
		AddSampleFile("probe.docx", "probe"u8.ToArray());
		AddSampleFile("image.png", Convert.FromBase64String(
			"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
		AddSampleFile("workspace/.clio/workspaceSettings.json", """{"Packages":["UsrProbe"]}"""u8.ToArray());
		AddSampleFile("workspace/packages/UsrProbe/descriptor.json",
			"""{"Descriptor":{"UId":"11111111-1111-1111-1111-111111111111","Name":"UsrProbe","DependsOn":[]}}"""u8.ToArray());
		// A workspace remembers the environment it was made for: one more place a tool could take a name from.
		AddSampleFile("workspace/.clio/workspaceEnvironmentSettings.json", """{"Environment":"registered"}"""u8.ToArray());
		string secret = AddSampleFile($"home/{ClioSecretFileReader.FolderName}/probe", "New-Password-1"u8.ToArray());
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(secret, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	private string AddSampleFile(string relativePath, byte[] content) {
		string path = Path.Combine(_folder, Path.Combine(relativePath.Split('/')));
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllBytes(path, content);
		_fileSystem.AddFile(path, new MockFileData(content));
		return path;
	}
}
