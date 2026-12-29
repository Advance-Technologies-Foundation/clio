using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The create-app texts an agent reads say what each template creates and when to use EmptyApp, so an app without
/// a section of its own is not built by creating a starter section and deleting it.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class CreateAppTemplateChoiceContractTests {

	private static ToolContractDefinition Contract(string toolName) =>
		new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([toolName]))
			.Tools!.Single();

	private static ToolContractDefinition CreateAppContract() =>
		Contract(ApplicationCreateTool.ApplicationCreateToolName);

	[Test]
	[Description("The template-code field says what each known template creates.")]
	public void TemplateCode_ShouldSayWhatEachTemplateCreates() {
		// Act
		string description = CreateAppContract().InputSchema.Properties
			.Single(field => field.Name == "template-code").Description;

		// Assert
		description.Should().Contain("AppFreedomUI (the default) and AppFreedomUIv2: a starter section with its entity and pages",
			because: "these two templates are the only ones that create a section");
		description.Should().Contain("AppWithHomePage: a home page, no section and no entity",
			because: "an agent must not expect a section from the home page template");
		description.Should().Contain("EmptyApp: only the app and its package, with no schemas and no package dependencies",
			because: "an agent picks EmptyApp only when it knows that nothing else is created");
	}

	[Test]
	[Description("No create-app text claims that every template creates a starter section.")]
	public void Contracts_ShouldNotClaimThatEveryTemplateCreatesASection() {
		// Act
		string createApp = JsonSerializer.Serialize(CreateAppContract());
		string compile = JsonSerializer.Serialize(Contract(CompileCreatioTool.CompileCreatioToolName));

		// Assert
		createApp.Should().NotContain("always creates", because: "EmptyApp and AppWithHomePage create no section");
		compile.Should().NotContain("provisions a starter section",
			because: "the compile rule holds for every template, whatever it creates");
	}

	[Test]
	[Description("The contract settles the section question before the call: EmptyApp without a section, ask when unclear, EmptyApp when nobody can answer.")]
	public void Preconditions_ShouldSettleTheTemplateBeforeTheCall() {
		// Act
		IReadOnlyList<string> preconditions = CreateAppContract().Preconditions!;

		// Assert
		string choice = preconditions.Should().ContainSingle(text => text.StartsWith("Whether the app needs a section"),
			because: "the template choice is one decision, stated once").Subject;
		choice.Should().Contain("Records for users to manage: keep AppFreedomUI",
			because: "an ordinary app must keep its starter section");
		choice.Should().Contain("Only a home page: AppWithHomePage",
			because: "a home-page-only app needs neither a starter section nor an empty package");
		choice.Should().Contain("template-code EmptyApp", because: "an app without a section has a template of its own");
		choice.Should().Contain("unclear, ask the user", because: "the section is the user's decision when the request leaves it open");
		choice.Should().Contain("when you cannot ask, use EmptyApp and say so in the final summary",
			because: "a section can be added later, but an unwanted one takes many deletes");
		string navigation = preconditions.Should().ContainSingle(text => text.StartsWith("Navigation placement"),
			because: "the placement is one decision, stated once").Subject;
		navigation.Should().Contain("except for EmptyApp",
			because: "an app that adds nothing to navigation has no placement to ask about");
		navigation.Should().Contain("puts the section or home page the template creates",
			because: "AppWithHomePage places a home page, not a section");
	}

	[Test]
	[Description("The EmptyApp flow adds package dependencies before the first schema, and the response is documented as having no main entity.")]
	public void EmptyAppFlow_ShouldAddDependenciesBeforeTheFirstSchema() {
		// Act
		ToolContractDefinition contract = CreateAppContract();

		// Assert
		contract.FallbackFlow.Should().Contain(flow => flow.Tools.SequenceEqual(new[] {
				ApplicationCreateTool.ApplicationCreateToolName,
				AddPackageDependencyTool.AddPackageDependencyToolName,
				SchemaSyncTool.ToolName
			}) && flow.Notes.Contains("EmptyApp") && flow.Notes.Contains("CrtCore"),
			because: "an EmptyApp package depends on nothing, so a schema with a BaseEntity parent is refused until CrtCore is added");
		contract.OutputContract.Fields.Single(field => field.Name == "canonical-main-entity-name").Description
			.Should().Contain("absent when the template creates no entity",
				because: "an agent must not wait for a main entity that EmptyApp never returns");
	}

	[Test]
	[Description("The contract names creating a starter section only to delete it as an anti-pattern, and keeps AppFreedomUI the default.")]
	public void AntiPatterns_ShouldRejectCreatingASectionOnlyToDeleteIt() {
		// Act
		ToolContractDefinition contract = CreateAppContract();

		// Assert
		contract.AntiPatterns.Should().Contain(antiPattern =>
				antiPattern.Pattern.Contains("to get an app without a section") && antiPattern.Why.Contains("EmptyApp"),
			because: "the cleanup is irreversible and leaves the entity's table behind");
		contract.Defaults.Should().Contain(value => value.Name == "template-code" && value.Value == "AppFreedomUI",
			because: "ordinary apps still get a section by default");
	}

	[Test]
	[Description("create-app-section allows the first section of an app whose template created none.")]
	public void CreateAppSection_ShouldAllowTheFirstSectionOfAnEmptyApp() {
		// Act
		string notes = Contract(ApplicationSectionCreateTool.ApplicationSectionCreateToolName).PreferredFlow.Notes;

		// Assert
		notes.Should().Contain("or the first section to an app that has none (EmptyApp, AppWithHomePage)",
			because: "otherwise the text forbids the only way to add a section to an empty app");
	}

	[Test]
	[Description("The create-app prompt carries the same choice as the contract.")]
	public void Prompt_ShouldCarryTheTemplateChoice() {
		// Act
		string prompt = ApplicationPrompt.ApplicationCreate("dev", "My App", "UsrMyApp", "AppFreedomUI", "#1F5F8B");

		// Assert
		prompt.Should().Contain("Keep `AppFreedomUI` when users manage records in the app",
			because: "an ordinary app must keep its starter section");
		prompt.Should().Contain("Use `EmptyApp` when the app needs neither a section nor a home page",
			because: "a client that reads only the prompt needs the rule too");
		prompt.Should().Contain("ask the user before the call", because: "an unclear request is the user's decision");
		prompt.Should().Contain("when you cannot ask, use `EmptyApp` and say so in the final summary",
			because: "an unattended run needs a rule for an unclear request");
		prompt.Should().Contain("`add-package-dependency` (at least `CrtCore`)",
			because: "the first schema of an empty app fails without a dependency");
	}

	[Test]
	[Description("The descriptions a client shows for the tool and its template-code argument point an app without a section to EmptyApp.")]
	public void ToolDescriptions_ShouldPointToEmptyApp() {
		// Arrange
		MethodInfo method = typeof(ApplicationCreateTool).GetMethod(nameof(ApplicationCreateTool.ApplicationCreate))!;
		using JsonDocument schema = EmittedSchemaProbe.EmittedInputSchema(ApplicationCreateTool.ApplicationCreateToolName);

		// Act
		string tool = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;
		string templateCode = EmittedSchemaProbe.PropertyDescription(
			EmittedSchemaProbe.EffectiveArgumentSchema(schema.RootElement), "template-code");

		// Assert
		tool.Should().Contain("for an app that needs neither a section nor a home page pass template-code EmptyApp",
			because: "an agent that skips the contract still sees the tool description");
		templateCode.Should().Contain("EmptyApp for an app that needs neither a section nor a home page",
			because: "the argument text is read at the moment the value is chosen");
	}
}
