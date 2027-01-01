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
public sealed class PassthroughSiteReachTests() : PassthroughToolCallFixture(allowHostFiles: false) {

	// The uniform refusals: the resolver's, for a request that names an environment besides its own credentials, and
	// the tool guard's, for a tool that cannot act on the site of a request.
	private const string ResolverRefusal = "not accepted when credential passthrough is enabled";
	private const string GuardRefusal = "is not supported under credential passthrough";

	// Its environmentName is the name an environment is registered under, not one the tool opens.
	private const string RegWebAppToolName = "reg-web-app";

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

	private static IEnumerable<string> CalledTools() => PassthroughSiteReachCatalog.Rows
		.Where(row => row.Value.Reach != PassthroughReach.NotCalled)
		.Select(row => row.Key);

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

}
