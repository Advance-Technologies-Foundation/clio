using System;
using System.IO;
using System.Text.RegularExpressions;
using Clio.Command.McpServer;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The place that declares which transport this MCP host serves: <see cref="McpHostTransport.Current"/> is what
/// <see cref="McpWorkerPathGate"/> reads to allow worker processes.
/// </summary>
/// <remarks>
/// <b>Why a declaration test and not a behavioural one.</b> The assignment is the first statement of a process entry
/// point, which cannot be invoked from a unit test without starting a host, and <see cref="McpHostTransport.Current"/> is
/// a settable static, so a test that assigned it would prove only its own assignment. The end-to-end wedge scenario also
/// pins it: without the declaration no worker is spawned and its request counters fail.
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class McpHostTransportDeclarationTests {

	private static readonly string RepositoryRoot =
		Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

	// Tolerant of whitespace, line breaks and namespace qualification, because the assertion is about the
	// declaration EXISTING, not about how it is spelled or where the using directives sit.
	private static readonly Regex StdioDeclaration =
		new(@"McpHostTransport\s*\.\s*Current\s*=\s*(?:[\w.]*\.)?McpHostTransportKind\s*\.\s*Stdio",
			RegexOptions.Singleline, TimeSpan.FromSeconds(5));

	[Test]
	[Description("The stdio entry point declares the stdio transport, without which the gate reads Unknown and the worker execution boundary is silently off for every clio mcp-server session.")]
	public void StdioHost_ShouldDeclareTheStdioTransport() {
		// Arrange
		string entryPoint = Path.Combine(RepositoryRoot, "clio", "Program.cs");
		File.Exists(entryPoint).Should().BeTrue(
			because: "the declaration can only be pinned in the file that carries it, and a moved entry point must fail loudly rather than silently stop being checked");

		// Act
		string source = File.ReadAllText(entryPoint);

		// Assert
		StdioDeclaration.IsMatch(source).Should().BeTrue(
			because: "clio mcp-server may spawn workers because it declares itself — delete this line and every cohort tool quietly runs in-process again");
	}

	[Test]
	[Description("The property defaults to Unknown, the fail-closed value: an ordinary CLI process, a hand-built test container or a future host that declares nothing must read as 'not stdio' rather than inheriting the worker path on an unstated assumption.")]
	public void Transport_ShouldDefaultToTheFailClosedValue() {
		// Arrange & Act
		McpHostTransportKind zeroValue = default;

		// Assert
		zeroValue.Should().Be(McpHostTransportKind.Unknown,
			because: "the zero value is what every process that declared nothing carries, and if it ever became Stdio the gate would open by omission");
	}
}
