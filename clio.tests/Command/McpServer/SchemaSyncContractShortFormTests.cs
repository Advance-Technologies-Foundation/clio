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

	[TestCase("results", "`created` | `reconciled` | `already-satisfied` | `collision`")]
	[TestCase("results", "`collision-info`")]
	[TestCase("results", "A `modify` the backend rejects is NOT a collision")]
	[TestCase("results", "a `create-entity` with `extend-parent: true` replaces another package's schema: `created`, NOT a collision")]
	[TestCase("results", "`operation-index` `-1`")]
	[TestCase("resume-plan", "`failed-operation`")]
	[TestCase("resume-plan", "ready to resubmit as a new sync-schemas call")]
	[TestCase("resume-plan", "not replay-safe")]
	[TestCase("results", "absent on any other failure")]
	[TestCase("resume-plan", "only if the rows are not on the site yet")]
	[TestCase("resume-plan", "applies nothing and answers its stored result")]
	[TestCase("resume-plan", "`run-again: true`")]
	[Description("The default sync-schemas contract keeps what a caller needs to read a failed batch and resume it: the outcomes, the collision shape, the index of a rejected call and what to resubmit.")]
	public void Default_SchemaSync_Contract_Should_Keep_The_Recovery_Facts(string fieldName, string phrase) {
		// Act
		ToolContractDefinition contract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName])).Tools!.Single();

		// Assert
		contract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "the facts have to survive the short form, which is what a default lookup returns");
		contract.OutputContract.Fields.Single(field => field.Name == fieldName).Description.Should().Contain(phrase,
			because: "a caller recovering from a failed batch reads this without asking for detail=full");
	}

	[TestCase("results")]
	[TestCase("resume-plan")]
	[Description("The default sync-schemas contract returns the results and resume-plan descriptions whole, not cut to their first sentence.")]
	public void Default_SchemaSync_Contract_Should_Return_The_Recovery_Fields_Whole(string fieldName) {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		string byDefault = DescriptionOf(tool.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName])), fieldName);
		string full = DescriptionOf(tool.GetToolContracts(
			new ToolContractGetArgs([SchemaSyncTool.ToolName], ToolContractShortForm.FullDetail)), fieldName);

		// Assert
		byDefault.Should().Be(full,
			because: "the short form keeps a field whole only while its text carries a duty marker, and a rewording can drop it");
	}

	private static string DescriptionOf(ToolContractGetResponse response, string fieldName) =>
		response.Tools!.Single().OutputContract.Fields.Single(field => field.Name == fieldName).Description;
}
