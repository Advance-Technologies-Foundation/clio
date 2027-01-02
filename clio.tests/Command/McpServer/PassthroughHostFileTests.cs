using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Creatio;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Arguments that name a file of the machine clio runs on, in calls that bring their own credentials: the caller started
/// clio on that machine, so the tool takes them. The other calls of these tools are in
/// <see cref="PassthroughSiteReachTests"/>.
/// </summary>
[TestFixture]
public sealed class PassthroughHostFileTests : PassthroughToolCallFixture {

	[TestCase(ExecuteSqlScriptTool.ToolName, """{"file":"$DIR/probe.txt"}""")]
	[TestCase(ExecuteSqlScriptTool.ToolName, """{"script":"SELECT 1","view":"csv","destination-path":"$DIR/result.csv"}""")]
	[TestCase(SetBackgroundImageTool.ToolName, """{"file":"$DIR/image.png"}""")]
	[Description("A call that brings its own credentials and names a local file works on the site of those credentials only.")]
	public async Task Call_ShouldReachTheSiteOfTheRequest_WhenAnArgumentNamesALocalFile(string toolName, string arguments) {
		// Arrange
		string user = $"user-of-{toolName}";
		string site = $"/{TestContext.CurrentContext.Test.ID}/";
		_host.ReceiveCredentials(user, site);

		// Act
		string answer = await CallAsync(toolName, arguments, user);
		(CreatioSiteRequest[] calls, CreatioSiteRequest[] strays) = TakeRequests(site);

		// Assert
		calls.Should().Contain(call => call.User == user,
			because: $"'{toolName}' has to work on the site of the request, signed in as its user; it answered: {answer}");
		calls.Should().OnlyContain(call => call.User == user || call.User == null,
			because: $"nobody but the request's user signs in for '{toolName}'");
		strays.Should().BeEmpty(because: "a file of this machine is no reason to open the registered site");
	}
}
