using System.Linq;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The default (fitted) sync-schemas contract keeps its replay-safety duty. The contract grew past the inline budget
/// once its aliases were derived from the binding, so it is served short; the duty must survive that, as the MCP e2e
/// test <c>ToolContractGet_Should_Advertise_Convergent_SchemaSync_Contract</c> checks end to end.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class SchemaSyncContractShortFormTests {

	[TestCase("convergent")]
	[TestCase("already-satisfied/reconciled")]
	[TestCase("`Name`")]
	[TestCase("NOT replay-safe")]
	[Description("The default sync-schemas contract states that schema operations replay safely and that a no-Name seed row does not, even when the reply is shortened to fit.")]
	public void Default_SchemaSync_Contract_Should_Keep_The_Replay_Safety_Duty(string phrase) {
		// Act
		ToolContractDefinition contract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName])).Tools!.Single();

		// Assert
		contract.Description.Should().Contain(phrase,
			because: "a caller recovering from a failed batch must learn which operations replay safely without asking for detail=full");
	}
}
