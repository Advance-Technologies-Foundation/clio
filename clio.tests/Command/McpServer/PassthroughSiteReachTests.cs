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
/// Calls every MCP tool the way an HTTP host does that gives credentials per request, and looks at which site the
/// tool signed in to; see <see cref="PassthroughHost"/>.
/// </summary>
[TestFixture]
[Category("Integration")] // listens on loopback and works on real folders
[Property("Module", "McpServer")]
[NonParallelizable] // PassthroughHost and the working directory are process-wide
public sealed class PassthroughSiteReachTests {

	// The uniform refusals: the resolver's, for a request that names an environment besides its own credentials, and
	// the tool guard's, for a tool that cannot act on the site of a request.
	private const string ResolverRefusal = "not accepted when credential passthrough is enabled";
	private const string GuardRefusal = "is not supported under credential passthrough";

	// Its environmentName is the name an environment is registered under, not one the tool opens.
	private const string RegWebAppToolName = "reg-web-app";

	// How long a tool may go on after its first signed-in request. The few that wait for a site to come back from a
	// restart have shown by then which site they are on.
	private static readonly TimeSpan Settling = TimeSpan.FromSeconds(2);
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

	private MockFileSystem _fileSystem;
	private PassthroughHost _host;
	private string _folder;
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
		_host = new PassthroughHost(Path.Combine(_folder, "home"), _fileSystem);
	}

	[OneTimeTearDown]
	public async Task StopHost() {
		if (_host is not null) {
			await _host.DisposeAsync();
		}
		Environment.CurrentDirectory = _workingDirectory;
		Directory.Delete(_folder, recursive: true);
	}

	[Test]
	[Description("Every tool clio registers has a row in the catalog and every row names a tool, so a new tool cannot ship without saying what it does with a request that brings its own credentials.")]
	public void Catalog_ShouldNameEveryTool_WhenToolsAreDiscovered() {
		// Act
		IReadOnlyList<string> tools = PassthroughToolClassificationGuardTests.DiscoverToolNames();

		// Assert
		PassthroughSiteReachCatalog.Rows.Keys.Should().BeEquivalentTo(tools,
			because: "a tool without a row is called by no test here, and a row without a tool is stale");
	}

	[Test]
	[Description("A tool that declares that it works on an environment is always called by the test below; only tools that take no site may be left out, and each says why.")]
	public void Catalog_ShouldCallEveryToolThatWorksOnAnEnvironment() {
		// Act
		string[] notCalled = [.. PassthroughSiteReachCatalog.Rows
			.Where(row => row.Value.Reach == PassthroughReach.NotCalled)
			.Select(row => row.Key)];

		// Assert
		notCalled.Should().OnlyContain(
			name => McpToolFactsReader.Declared.ContainsKey(name)
				&& McpToolFactsReader.Declared[name].Scope != McpToolScope.Environment,
			because: "a tool that works on an environment has to show which one it reaches");
		notCalled.Where(name => name != RegWebAppToolName).Should().OnlyContain(name => FindEnvironmentArgument(name) == null,
			because: "a tool that takes an environment's name can also take the wrong environment");
		notCalled.Should().OnlyContain(name => !string.IsNullOrWhiteSpace(PassthroughSiteReachCatalog.Rows[name].Reason),
			because: "a reader has to see why a tool is not called");
	}

	[TestCaseSource(nameof(CalledTools))]
	[Description("A request that brings its own credentials reaches the site they belong to, signed in as their user, or is refused with the uniform error. The registered active environment is never contacted, also not when the request names it.")]
	public async Task Call_ShouldReachOnlyTheSiteOfTheRequest_WhenTheRequestBringsItsOwnCredentials(string toolName) {
		// Arrange
		PassthroughReachCase row = PassthroughSiteReachCatalog.Rows[toolName];
		string user = $"user-of-{toolName}";
		// A site of its own: a tool that is cut off while it waits for a restart goes on calling it, and holds its build.
		string site = $"/{toolName}/";
		_host.ReceiveCredentials(user, site);
		string environmentArgument = FindEnvironmentArgument(toolName);

		// Act
		string answerWithName = environmentArgument is null
			? null
			: await CallAsync(toolName, AddEnvironment(row.Arguments, environmentArgument), user);
		(CreatioSiteRequest[] callsWithName, CreatioSiteRequest[] straysWithName) = TakeRequests(site);
		string answer = await CallAsync(toolName, row.Arguments, user);
		(CreatioSiteRequest[] calls, CreatioSiteRequest[] strays) = TakeRequests(site);

		// Assert
		strays.Should().BeEmpty(
			because: $"the caller named no registered environment, so '{toolName}' must not sign in to the active one; it answered: {answer}");
		straysWithName.Should().BeEmpty(
			because: $"credentials for one site must not open another, so '{toolName}' must refuse the name; it answered: {answerWithName}");
		callsWithName.Should().BeEmpty(
			because: $"a request with credentials and a name is ambiguous, so '{toolName}' must act on neither site; it answered: {answerWithName}");
		if (row.Reach == PassthroughReach.RequestSite) {
			calls.Should().Contain(call => call.User == user,
				because: $"'{toolName}' has to work on the site of the request, signed in as its user; it answered: {answer}");
			calls.Should().OnlyContain(call => call.User == user || call.User == null,
				because: $"nobody but the request's user signs in for '{toolName}'");
		}
		else {
			calls.Should().BeEmpty(because: $"'{toolName}' contacts no site under passthrough; it answered: {answer}");
		}
		if (row.Reach == PassthroughReach.Refusal) {
			answer.Should().ContainAny([ResolverRefusal, GuardRefusal],
				because: "a host tells a tool that cannot serve it from a failed one by the uniform refusal");
		}
		if (row.Reach == PassthroughReach.NoSite) {
			answer.Should().NotContain("environment-name is required",
				because: "the request may not name an environment, so its absence is no mistake of the caller");
		}
		if (environmentArgument is not null && row.RefusesName) {
			answerWithName.Should().ContainAny([ResolverRefusal, GuardRefusal],
				because: "naming an environment besides the credentials gets the one uniform refusal");
		}
	}

	[TestCase(ExecuteSqlScriptTool.ToolName, "file", """{"file":"$DIR/probe.txt"}""")]
	[TestCase(ExecuteSqlScriptTool.ToolName, "destination-path", """{"script":"SELECT 1","view":"csv","destination-path":"$DIR/result.csv"}""")]
	[TestCase(SetBackgroundImageTool.ToolName, "file", """{"file":"$DIR/image.png"}""")]
	[TestCase(PageSmokeTool.ToolName, "browser", """{"page":"UsrProbe","browser":"download"}""")]
	[TestCase(PageSmokeTool.ToolName, "browser-path", """{"page":"UsrProbe","browser-path":"$DIR/probe.txt"}""")]
	[Description("A tool that serves a request with its own credentials refuses the arguments that name a file or a program of the clio host, before it contacts any site: the caller owns a site, not that host.")]
	public async Task Call_ShouldRefuseTheArgument_WhenItIsAboutTheHostOfClio(string toolName, string argument, string arguments) {
		// Arrange
		const string User = "user-of-a-host-argument";
		const string Site = "/host-argument/";
		_host.ReceiveCredentials(User, Site);

		// Act
		string answer = await CallAsync(toolName, arguments, User);
		(CreatioSiteRequest[] calls, CreatioSiteRequest[] strays) = TakeRequests(Site);

		// Assert
		answer.Should().Contain($"Argument '{argument}' of tool '{toolName}' {GuardRefusal}",
			because: "the caller has to learn which argument to leave out");
		calls.Concat(strays).Should().BeEmpty(because: "the call is refused before any work starts");
	}

	private (CreatioSiteRequest[] Calls, CreatioSiteRequest[] Strays) TakeRequests(string site) => (
		[.. _host.RequestSite.TakeRequests().Where(request => request.Path.StartsWith(site, StringComparison.Ordinal))],
		[.. _host.RegisteredSite.TakeRequests()]);

	private static IEnumerable<string> CalledTools() => PassthroughSiteReachCatalog.Rows
		.Where(row => row.Value.Reach != PassthroughReach.NotCalled)
		.Select(row => row.Key);

	private async Task<string> CallAsync(string toolName, string arguments, string user) {
		string json = arguments
			.Replace(PassthroughSiteReachCatalog.FolderToken, Escape(_folder), StringComparison.Ordinal)
			.Replace(PassthroughSiteReachCatalog.TemporaryToken, Escape(_fileSystem.Path.GetTempPath().TrimEnd('/', '\\')), StringComparison.Ordinal);
		using CancellationTokenSource cut = new();
		RequestContext<CallToolRequestParams> context = McpRequestContextTestFactory.CreateCallToolContext(ClioRunTool.ToolName);
		context.Services = _host.Services;
		Task<CallToolResult> call = Task.Run(async () => await _host.Services.GetRequiredService<IClioRunExecutor>()
			.RunAsync(toolName, JsonDocument.Parse(json).RootElement, destructiveSurface: true, context, cut.Token));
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

	private string FindEnvironmentArgument(string toolName) {
		_host.Services.GetRequiredService<IMcpToolInvokerRegistry>().TryGetTool(toolName, out McpServerTool tool).Should().BeTrue(
			because: $"'{toolName}' is in the catalog, so the host serves it");
		JsonElement properties = tool.ProtocolTool.InputSchema.GetProperty("properties");
		if (properties.TryGetProperty("args", out JsonElement record) && record.TryGetProperty("properties", out JsonElement members)) {
			properties = members;
		}
		return properties.EnumerateObject().Select(property => property.Name)
			.FirstOrDefault(name => name is "environment-name" or "environmentName");
	}

	private static string AddEnvironment(string arguments, string argumentName) {
		Dictionary<string, JsonElement> named = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments);
		named[argumentName] = JsonSerializer.SerializeToElement(PassthroughHost.RegisteredName);
		return JsonSerializer.Serialize(named);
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
