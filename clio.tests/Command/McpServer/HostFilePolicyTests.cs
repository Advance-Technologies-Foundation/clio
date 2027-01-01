using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Which hosts may be started with <c>mcp-http --allow-host-files</c>: only those that other computers cannot reach.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class HostFilePolicyTests {

	[TestCase("127.0.0.1")]
	[TestCase("127.0.0.2")]
	[TestCase("localhost")]
	[TestCase("::1")]
	[Description("A host that only programs on this machine can reach shares its files when it is asked to, and keeps them otherwise.")]
	public void EvaluateHostFilePolicy_ShouldDoWhatWasAsked_WhenOnlyThisMachineReachesTheHost(string host) {
		// Act
		HostFilePolicy asked = McpHttpServerCommand.EvaluateHostFilePolicy(host, allowHostFiles: true);
		HostFilePolicy notAsked = McpHttpServerCommand.EvaluateHostFilePolicy(host, allowHostFiles: false);

		// Assert
		asked.Should().Be(new HostFilePolicy(AllowsHostFiles: true), because: "every caller is a program on this machine");
		notAsked.Should().Be(new HostFilePolicy(AllowsHostFiles: false), because: "nobody asked for it");
	}

	[TestCase("0.0.0.0")]
	[TestCase("*")]
	[TestCase("::")]
	[TestCase("[::]")]
	[TestCase("192.168.1.20")]
	[TestCase("clio.example")]
	[Description("A host that other computers can reach does not start with the flag, and starts without it, keeping the files of this machine.")]
	public void EvaluateHostFilePolicy_ShouldRefuse_WhenOtherComputersReachTheHost(string host) {
		// Act
		HostFilePolicy asked = McpHttpServerCommand.EvaluateHostFilePolicy(host, allowHostFiles: true);
		HostFilePolicy notAsked = McpHttpServerCommand.EvaluateHostFilePolicy(host, allowHostFiles: false);

		// Assert
		asked.Should().BeNull(because: "a caller at another computer would read and write files of this machine");
		notAsked.Should().Be(new HostFilePolicy(AllowsHostFiles: false), because: "the address alone is no reason to refuse");
	}
}
