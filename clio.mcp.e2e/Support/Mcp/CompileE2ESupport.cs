using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Clio.Command.McpServer.Tools;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>
/// The compile-and-reload steps the compiling fixtures share: start a compile, wait for its verdict the way an agent
/// does, and restart the application where compiled code runs only after a restart.
/// </summary>
internal static class CompileE2ESupport {

	/// <summary>Compiles the package of one process and waits for the verdict.</summary>
	internal static Task<CompileOutcome> CompileProcessAndWaitAsync(ProcessDesignerArrangeContext context,
		string processName) => CompileAndWaitAsync(context, "process-name", processName);

	/// <summary>Compiles what has changed in one package, the compile a custom user task needs, and waits for the verdict.</summary>
	internal static Task<CompileOutcome> CompileChangedPackageAndWaitAsync(ProcessDesignerArrangeContext context,
		string packageName) => CompileAndWaitAsync(context, "package-name", packageName, changedOnly: true);

	/// <summary>
	/// Restarts the application when the stand is a .NET host, where newly compiled code runs only after a restart,
	/// and returns the restart's answer; <c>null</c> on .NET Framework, where the compile's own reload is enough.
	/// </summary>
	/// <remarks>
	/// The wait stays under the 150 s MCP response deadline the suite pins (TestConfiguration.Load; the built-in
	/// default is 45 s): past it the tool answers "in progress" with exit-code 0, which would let a following run
	/// start against an application still warming up.
	/// </remarks>
	internal static async Task<string?> RestartOnNetCoreHostAsync(ProcessDesignerArrangeContext context) {
		if (!await IsNetCoreHostAsync(context)) {
			return null;
		}
		return JsonSerializer.Serialize(await context.Session.CallToolAsync(
			RestartTool.RestartByEnvironmentNameToolName,
			new Dictionary<string, object?> {
				["environmentName"] = context.EnvironmentName,
				["waitReady"] = true,
				["waitTimeoutSeconds"] = 120
			},
			context.CancellationTokenSource.Token));
	}

	// Measured on a .NET 8 stand (2026-09-28): after a clean process-name compile the process kept answering
	// "Publish ... before starting it" until the application restarted. On .NET Framework the compile's own reload
	// is enough, and not restarting there is what keeps this fixture proving it.
	private static async Task<bool> IsNetCoreHostAsync(ProcessDesignerArrangeContext context) {
		CallToolResult listed = await context.Session.CallToolAsync(ShowWebAppListTool.ShowWebAppListToolName,
			new Dictionary<string, object?>(), context.CancellationTokenSource.Token);
		using JsonDocument payload = JsonDocument.Parse(listed.Content.OfType<TextContentBlock>().First().Text);
		JsonElement environment = payload.RootElement.GetProperty("environments").EnumerateArray().First(item =>
			string.Equals(item.GetProperty("name").GetString(), context.EnvironmentName, StringComparison.OrdinalIgnoreCase));
		return environment.GetProperty("isNetCore").GetBoolean();
	}

	/// <summary>
	/// Starts a compile and returns its outcome: the tool's own answer when it is final, otherwise
	/// the state of THAT operation read through compile-status - the path an agent takes once the MCP response
	/// deadline returns the compile as still in progress.
	/// </summary>
	/// <remarks>
	/// The final answer is preferred because it carries every compiler error line the server sent, the
	/// process's own first, while compile-status keeps only the tail of the output. Polling names the
	/// operation-id so a compile that was refused before it started cannot read as the previous one's result.
	/// </remarks>
	/// <param name="context">The arranged session.</param>
	/// <param name="scope">The compile-creatio argument that says what to compile, for example <c>process-name</c>.</param>
	/// <param name="name">Value of that argument.</param>
	/// <param name="changedOnly">Whether to build only what has changed.</param>
	private static async Task<CompileOutcome> CompileAndWaitAsync(ProcessDesignerArrangeContext context,
			string scope, string name, bool changedOnly = false) {
		CallToolResult compiled = await ProcessDesignerE2EArrange.CallToolAsync(context,
			CompileCreatioTool.CompileCreatioToolName, new Dictionary<string, object?> {
				["environment-name"] = context.EnvironmentName,
				[scope] = name,
				["changed-only"] = changedOnly
			});
		string answer = compiled.Content.OfType<TextContentBlock>().First().Text;
		Match inProgress = OperationId.Match(answer);
		if (!inProgress.Success) {
			return new CompileOutcome(answer.Contains("\"exit-code\":0", StringComparison.Ordinal), answer);
		}
		while (true) {
			CallToolResult status = await context.Session.CallToolAsync(CompileStatusTool.CompileStatusToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = context.EnvironmentName,
						["operation-id"] = inProgress.Groups[1].Value
					}
				},
				context.CancellationTokenSource.Token);
			string text = status.Content.OfType<TextContentBlock>().First().Text;
			using JsonDocument payload = JsonDocument.Parse(text);
			string? state = payload.RootElement.GetProperty("status").GetString();
			if (state != "running") {
				return new CompileOutcome(state == "succeeded", text);
			}
			await Task.Delay(TimeSpan.FromSeconds(10), context.CancellationTokenSource.Token);
		}
	}

	// The in-progress notice names the operation as "(operation-id '<id>')"; System.Text.Json writes the
	// apostrophes as \u0027, so both spellings are accepted.
	private static readonly Regex OperationId = new(@"operation-id (?:'|\\u0027)([0-9a-fA-F-]+)(?:'|\\u0027)",
		RegexOptions.CultureInvariant);
}

/// <summary>What one compile ended with, and the text that says so.</summary>
internal sealed record CompileOutcome(bool Succeeded, string Text);
