using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Prompts;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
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

	[Description("The template-code field says what each known template creates, in the default reply and in the short form a larger lookup returns.")]
	[TestCase(null)]
	[TestCase("short")]
	public void TemplateCode_ShouldSayWhatEachTemplateCreates(string? detail) {
		// Act
		string description = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([ApplicationCreateTool.ApplicationCreateToolName], detail))
			.Tools!.Single().InputSchema.Properties
			.Single(field => field.Name == "template-code").Description;

		// Assert
		description.Should().Contain("AppFreedomUI (default) and AppFreedomUIv2 a section with its entity and pages",
			because: "these two templates are the only ones that create a section");
		description.Should().Contain("AppWithHomePage only a home page",
			because: "an agent must not expect a section from the home page template");
		description.Should().Contain("EmptyApp only the app and its package",
			because: "an agent picks EmptyApp only when it knows that nothing else is created");
	}

	[Test]
	[Description("A default lookup that has to shorten contracts still carries the template rule: the names, the choice and the dependency step.")]
	public void ShortenedLookup_ShouldKeepTheTemplateRule() {
		// Act
		ToolContractDefinition contract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([ApplicationCreateTool.ApplicationCreateToolName], "short"))
			.Tools!.Single();

		// Assert
		contract.Detail.Should().Be("short", because: "the test must read the shortened form, not the full one");
		contract.Preconditions.Should().Contain(text => text.Contains("template-code EmptyApp"),
			because: "agents read create-app together with other contracts, and the choice must survive that");
		contract.FallbackFlow.Should().Contain(flow => flow.Notes.Contains("at least CrtCore"),
			because: "the dependency step must survive with the choice that makes it necessary");
	}

	[Test]
	[Description("create-app with EmptyApp forwards the template and succeeds without a main entity, so the response has no canonical-main-entity-name.")]
	public async Task ApplicationCreate_ShouldSucceedWithoutMainEntity_WhenTemplateIsEmptyApp() {
		// Arrange
		IApplicationCreateService createService = Substitute.For<IApplicationCreateService>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		EnvironmentSettings settings = new() { Uri = "https://sandbox.example.com" };
		commandResolver.Resolve<EnvironmentSettings>(Arg.Any<EnvironmentOptions>()).Returns(settings);
		createService.CreateApplication(settings, Arg.Any<ApplicationCreateRequest>(), Arg.Any<Action<string>>())
			.Returns(new ApplicationInfoResult("pkg-uid", "UsrSharedSchemas", [], [], ApplicationId: "app-id",
				ApplicationName: "Shared Schemas", ApplicationCode: "UsrSharedSchemas", ApplicationVersion: "1.0.0"));
		ApplicationCreateTool tool = new(Substitute.For<ILogger>(), commandResolver, createService,
			Substitute.For<IApplicationCreateEnrichmentService>());

		// Act
		ApplicationContextResponse response = await tool.ApplicationCreate(new ApplicationCreateArgs(
			EnvironmentName: "sandbox", Name: "Shared Schemas", Code: "SharedSchemas", TemplateCode: "EmptyApp"));
		string json = JsonSerializer.Serialize(response, BindingsModule.CreateMcpSerializerOptions());

		// Assert
		createService.Received(1).CreateApplication(settings,
			Arg.Is<ApplicationCreateRequest>(request => request.TemplateCode == "EmptyApp"), Arg.Any<Action<string>>());
		response.Success.Should().BeTrue(because: $"an app without entities is a valid result, not a failure: {response.Error}");
		response.PackageName.Should().Be("UsrSharedSchemas",
			because: "the package is what the agent adds dependencies and schemas to");
		json.Should().NotContain("canonical-main-entity-name",
			because: "the contract says the field is absent when the template creates no entity");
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
		prompt.Should().Contain("Use `AppWithHomePage` when the app needs only a home page",
			because: "a home-page-only app needs neither a starter section nor an empty package");
		prompt.Should().Contain("Use `EmptyApp` when the app needs neither a section nor a home page",
			because: "a client that reads only the prompt needs the rule too");
		prompt.Should().Contain("ask the user before the call", because: "an unclear request is the user's decision");
		prompt.Should().Contain("when you cannot ask, use `EmptyApp` and say so in the final summary",
			because: "an unattended run needs a rule for an unclear request");
		prompt.Should().Contain("`add-package-dependency` (at least `CrtCore`)",
			because: "the first schema of an empty app fails without a dependency");
		prompt.Should().Contain("the response has no `canonical-main-entity-name`",
			because: "an agent must not wait for a main entity that EmptyApp never returns");
		prompt.Should().Contain("the entity `create-app` returns (when the template creates one)",
			because: "the prompt must not promise a main entity for every template");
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
		templateCode.Should().Contain("use this default for an app with records to manage",
			because: "an ordinary app must keep its starter section");
		templateCode.Should().Contain("AppWithHomePage for an app that needs only a home page",
			because: "a home-page-only app has a template of its own");
		templateCode.Should().Contain("ask the user; when you cannot ask, use EmptyApp and say so in the final summary",
			because: "an agent that reads only this text needs the whole rule");
	}
}
