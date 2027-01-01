using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Creatio;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The tools that work with files of the clio host, on a host started with <c>--allow-host-files</c>: an application
/// started clio on the computer of the person it works for, which over stdio is always so. Without the flag an HTTP host
/// refuses; see <see cref="PassthroughSiteReachTests"/>.
/// </summary>
[TestFixture(McpTransport.Http)]
[TestFixture(McpTransport.Stdio)]
public sealed class PassthroughHostFileTests(McpTransport transport)
	: PassthroughToolCallFixture(transport, allowHostFiles: true) {

	[TestCase(UploadFileTool.ToolName)]
	[TestCase(UploadImageTool.ToolName)]
	[TestCase(SetLogoTool.ToolName)]
	[TestCase(UploadPrintableTemplateTool.ToolName)]
	[TestCase(DownloadPrintableTemplateTool.ToolName)]
	[TestCase(GeneratePrintableTool.ToolName)]
	[TestCase(DownloadSysSettingFileTool.ToolName)]
	[TestCase(DownloadPackageTool.ToolName)]
	[Description("A tool whose work is a file of the clio host serves a request with its own credentials once the host was started for a caller on the same machine, and works on the site of the request only.")]
	public Task Call_ShouldReachTheSiteOfTheRequest_WhenTheHostSharesItsFiles(string toolName) =>
		AssertReachesTheSiteOfTheRequestAsync(toolName, PassthroughSiteReachCatalog.Rows[toolName].Arguments);

	[TestCase(ExecuteSqlScriptTool.ToolName, """{"file":"$DIR/probe.txt"}""")]
	[TestCase(ExecuteSqlScriptTool.ToolName, """{"script":"SELECT 1","view":"csv","destination-path":"$DIR/result.csv"}""")]
	[TestCase(SetBackgroundImageTool.ToolName, """{"file":"$DIR/image.png"}""")]
	[Description("The same for the arguments that name such a file.")]
	public Task Call_ShouldAcceptTheArgument_WhenTheHostSharesItsFiles(string toolName, string arguments) =>
		AssertReachesTheSiteOfTheRequestAsync(toolName, arguments);

	private async Task AssertReachesTheSiteOfTheRequestAsync(string toolName, string arguments) {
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
