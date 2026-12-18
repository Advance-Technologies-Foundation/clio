using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage of the <c>create-data-binding-db</c> refusals that need no Creatio site: the real clio MCP server
/// refuses <c>resolve-only</c> with <c>refresh</c>, and <c>rows</c> of a wrong shape, before it contacts the environment.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature("data-binding-db")]
public sealed class DataBindingDbResolveOnlyE2ETests : McpContractFixtureBase {
	private string _clioHome = string.Empty;

	/// <inheritdoc />
	private protected override void ConfigureMcpServerSettings(McpE2ESettings settings) {
		_clioHome = Path.Combine(Path.GetTempPath(), $"clio-mcp-e2e-{Guid.NewGuid():N}");
		Directory.CreateDirectory(_clioHome);
		// Port 9 (discard) has no listener: a call that contacts the site fails with another error code.
		File.WriteAllText(Path.Combine(_clioHome, "appsettings.json"), """
			{
			  "ActiveEnvironmentKey": "offline",
			  "Autoupdate": false,
			  "Environments": {
			    "offline": { "Uri": "http://127.0.0.1:9", "Login": "u", "Password": "p", "IsNetCore": true }
			  }
			}
			""");
		settings.ProcessEnvironmentVariables["CLIO_HOME"] = _clioHome;
	}

	/// <summary>Deletes the isolated clio home.</summary>
	[OneTimeTearDown]
	public void DeleteClioHome() {
		if (Directory.Exists(_clioHome)) {
			Directory.Delete(_clioHome, recursive: true);
		}
	}

	[Test]
	[AllureTag(CreateDataBindingDbTool.CreateDataBindingDbToolName)]
	[AllureName("create-data-binding-db refuses resolve-only with refresh before it contacts the site")]
	[Description("Calls create-data-binding-db with resolve-only and refresh through the real clio MCP server against an environment nothing listens on, and verifies the error-code argument.")]
	public async Task CreateDataBindingDb_Should_Refuse_Resolve_Only_With_Refresh_Offline() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallDestructiveAsync(
			CreateDataBindingDbTool.CreateDataBindingDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = "offline",
				["package-name"] = "Custom",
				["schema-name"] = "Lookup",
				["refresh"] = true,
				["resolve-only"] = true
			},
			context.CancellationTokenSource.Token);

		// Assert
		string answer = JsonSerializer.Serialize(callResult.Content) + callResult.StructuredContent;
		answer.Should().Contain("error-code").And.Contain("argument").And.Contain("cannot be combined with refresh",
			because: "the refusal names the two arguments, and an unreachable site was never asked");
	}

	[Test]
	[AllureTag(CreateDataBindingDbTool.CreateDataBindingDbToolName)]
	[AllureName("create-data-binding-db refuses a row with a column next to values before it contacts the site")]
	[Description("Calls create-data-binding-db with a column placed next to 'values' through the real clio MCP server against an environment nothing listens on, and verifies the error-code argument and the named key.")]
	public async Task CreateDataBindingDb_Should_Refuse_An_Unknown_Row_Key_Offline() {
		// Arrange
		await using ArrangeContext context = Arrange(TimeSpan.FromMinutes(3));

		// Act
		CallToolResult callResult = await context.Session.CallDestructiveAsync(
			CreateDataBindingDbTool.CreateDataBindingDbToolName,
			new Dictionary<string, object?> {
				["environment-name"] = "offline",
				["package-name"] = "Custom",
				["schema-name"] = "Lookup",
				["rows"] = """[{"values":{"Name":"New"},"Description":"Outside"}]"""
			},
			context.CancellationTokenSource.Token);

		// Assert
		string answer = JsonSerializer.Serialize(callResult.Content) + callResult.StructuredContent;
		answer.Should().Contain("error-code").And.Contain("argument").And.Contain("item #1 has unknown key").And.Contain("Description",
			because: "the refusal names the key to move, and an unreachable site was never asked");
	}
}
