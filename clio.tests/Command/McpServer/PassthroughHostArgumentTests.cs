using System.Linq;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Creatio;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The arguments that name a file or a program of the clio host, on an HTTP host that keeps its files; a host that
/// shares them is in <see cref="PassthroughHostFileTests"/>.
/// </summary>
[TestFixture]
public sealed class PassthroughHostArgumentTests()
	: PassthroughToolCallFixture(McpTransport.Http, allowHostFiles: false) {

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
		answer.Should().Contain($"Argument '{argument}' of tool '{toolName}' is not supported under credential passthrough",
			because: "the caller has to learn which argument to leave out");
		calls.Concat(strays).Should().BeEmpty(because: "the call is refused before any work starts");
	}
}
