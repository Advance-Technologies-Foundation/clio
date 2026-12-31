using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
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
	[TestCase("neither a `Name` nor an `Id`")]
	[Description("The default sync-schemas contract states that schema operations replay safely and that a seed row with neither a Name nor an Id does not, even when the reply is shortened to fit.")]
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
	[TestCase("not-done", "`success` is then false")]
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

	[Test]
	[Description("The default sync-schemas contract lists run-again as an optional boolean input, so an agent that reads the input schema finds the argument that applies the same batch again.")]
	public void Default_SchemaSync_Contract_Should_List_RunAgain_As_Optional_Input() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractDefinition contract = tool
			.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName])).Tools!.Single();

		// Assert
		ToolContractField runAgain = contract.InputSchema.Properties.Should().ContainSingle(field => field.Name == "run-again",
			because: "SchemaSyncArgs binds run-again, and a contract that leaves it out sends agents to a re-submit that only answers the stored result").Subject;
		runAgain.Type.Should().Be("boolean",
			because: "run-again is bound as a nullable bool");
		runAgain.Description.Should().Contain("`earlier-run`",
			because: "the field must say what the call answers without it");
		runAgain.Description.Should().Contain("seed-data included",
			because: "the field must say that it re-runs seed-data, which the description says is not replay-safe");
		contract.InputSchema.Required.Should().NotContain("run-again",
			because: "run-again is optional; the default answers the stored result");
	}

	[Test]
	[Description("The sync-schemas contract and tool description say a seed row is bound by its Name or its Id and only a row with neither is inserted again, instead of the stale claim that a stable-Id row PK-conflicts on replay.")]
	public void SchemaSync_Texts_Should_Describe_Seed_Rows_Matched_By_Name_Or_Id() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractDefinition contract = tool
			.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName], ToolContractShortForm.FullDetail)).Tools!.Single();
		string toolDescription = typeof(SchemaSyncTool).GetMethod(nameof(SchemaSyncTool.SchemaSync))!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;

		// Assert
		contract.Description.Should().Contain("neither a `Name` nor an `Id`",
			because: "a row is bound by its Id when the Id is already in the table, so only a row with neither key is inserted again");
		contract.Description.Should().NotContain("PK-conflict",
			because: "a row whose Id is already in the table is bound to it, not inserted, so it does not conflict");
		contract.AntiPatterns!.Should().Contain(pattern => pattern.Why.Contains("neither a `Name` nor an `Id`"),
			because: "the anti-pattern names the row that is really inserted again: one with neither a Name nor an Id");
		toolDescription.Should().Contain("neither a 'Name' nor an 'Id'",
			because: "the tools/list description must agree with the curated contract");
		toolDescription.Should().NotContain("PK-conflict",
			because: "the tool description must not repeat the stale claim");
	}

	[Test]
	[Description("The curated sync-schemas input schema lists exactly the arguments SchemaSyncArgs binds, so the next optional argument cannot be bound by the tool and missing from get-tool-contract, as run-again was.")]
	public void SchemaSync_Contract_Input_Should_Match_The_Bound_Args() {
		// Arrange
		ToolContractGetTool tool = new();
		string[] boundArgumentNames = typeof(SchemaSyncArgs)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.GetCustomAttribute<JsonExtensionDataAttribute>() is null)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name)
			.ToArray();

		// Act
		ToolContractDefinition contract = tool
			.GetToolContracts(new ToolContractGetArgs([SchemaSyncTool.ToolName], ToolContractShortForm.FullDetail)).Tools!.Single();

		// Assert
		contract.InputSchema.Properties.Select(field => field.Name).Should().BeEquivalentTo(boundArgumentNames,
			because: "the curated contract must advertise every argument the binder accepts and no stale one");
	}

	private static string DescriptionOf(ToolContractGetResponse response, string fieldName) =>
		response.Tools!.Single().OutputContract.Fields.Single(field => field.Name == fieldName).Description;
}
