using System;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// ENG-108502: the CLI adapter of update-sys-setting-definition - option parsing, the mapping onto the MCP
/// arguments, the printed JSON and the exit code.
/// </summary>
[Property("Module", "Command")]
internal sealed class UpdateSysSettingDefinitionCommandTests : BaseCommandTests<UpdateSysSettingDefinitionOptions> {

	private static readonly Guid SettingId = new("5bfd3cbe-0000-4000-8000-000000000002");
	private static readonly Guid AllEmployees = new("a29a3ba5-4b0d-de11-9a51-005056c00008");

	private ISysSettingsManager _manager;
	private ILogger _logger;
	private UpdateSysSettingDefinitionCommand _command;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_manager = Substitute.For<ISysSettingsManager>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(_manager);
		containerBuilder.AddSingleton(_logger);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<UpdateSysSettingDefinitionCommand>();
		_manager.FindOtherCodesWithName(default, default).ReturnsForAnyArgs(Array.Empty<string>());
		_manager.FindDefinitionBindings(default, default).ReturnsForAnyArgs(Array.Empty<SysSettingDefinitionBinding>());
		_manager.UpdateSysSettingDefinition(default).ReturnsForAnyArgs(
			new SysSettingsManager.UpdateSysSettingDefinitionResponse(null, 1, true));
	}

	[TearDown]
	public override void TearDown() {
		_manager.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	[Test]
	[Description("--name \"\" parses to an empty string, not to an absent option, so it reaches the invalid-name refusal.")]
	public void Parse_ShouldKeepEmptyNameDistinctFromAbsent_WhenNameIsAnEmptyString() {
		// Arrange
		string[] withEmpty = ["update-sys-setting-definition", "--code", "UsrX", "--name", ""];
		string[] without = ["update-sys-setting-definition", "--code", "UsrX", "--description", "d"];

		// Act
		UpdateSysSettingDefinitionOptions empty = Parse(withEmpty);
		UpdateSysSettingDefinitionOptions absent = Parse(without);

		// Assert
		empty.Name.Should().Be(string.Empty, because: "an empty name is a request the command must refuse");
		absent.Name.Should().BeNull(because: "an absent name means keep the stored one");
	}

	[Test]
	[Description("--is-cacheable and --is-personal take an explicit true or false and stay null when absent.")]
	public void Parse_ShouldReadBooleansAndLeaveAbsentFlagsNull_WhenFlagsArePartlyGiven() {
		// Arrange
		string[] args = ["update-sys-setting-definition", "--code", "UsrX", "--is-cacheable", "false"];

		// Act
		UpdateSysSettingDefinitionOptions options = Parse(args);

		// Assert
		options.IsCacheable.Should().BeFalse(because: "false is a request to turn caching off");
		options.IsPersonal.Should().BeNull(because: "an absent flag means keep the stored one");
	}

	[Test]
	[Description("The hidden options go into the overflow bag under their MCP keys, so the CLI refuses them by the same rules as MCP.")]
	public void BuildArgs_ShouldMapHiddenOptionsIntoTheOverflowBag_WhenHiddenOptionsAreGiven() {
		// Arrange
		UpdateSysSettingDefinitionOptions options = new() {
			Environment = "dev", Code = "UsrX", Name = "X", ValueTypeName = "Text", NewCode = "UsrY",
			ReferenceSchemaName = "Contact", IsSSPAvailable = true, Value = "1", ValueFilePath = "v.txt", DryRun = true
		};

		// Act
		UpdateSysSettingDefinitionArgs args = UpdateSysSettingDefinitionCommand.BuildArgs(options);

		// Assert
		args.EnvironmentName.Should().Be("dev", because: "the environment is passed through");
		args.DryRun.Should().BeTrue(because: "--dry-run maps to dry-run");
		args.ExtensionData.Keys.Should().BeEquivalentTo(
			["value-type-name", "new-code", "reference-schema-name", "is-ssp-available", "value", "value-file-path"],
			because: "each hidden option is named by its MCP key");
		args.ExtensionData["is-ssp-available"].ValueKind.Should().Be(JsonValueKind.True,
			because: "the portal flag keeps its boolean kind");
	}

	[Test]
	[Description("No hidden option leaves the overflow bag null, so no unknown argument is reported.")]
	public void BuildArgs_ShouldLeaveOverflowNull_WhenNoHiddenOptionIsGiven() {
		// Arrange
		UpdateSysSettingDefinitionOptions options = new() { Environment = "dev", Code = "UsrX", Name = "X" };

		// Act
		UpdateSysSettingDefinitionArgs args = UpdateSysSettingDefinitionCommand.BuildArgs(options);

		// Assert
		args.ExtensionData.Should().BeNull(because: "nothing was passed outside the documented options");
		args.DryRun.Should().BeNull(because: "an absent --dry-run is not a dry run");
	}

	[Test]
	[Description("A successful change prints the result as JSON and exits 0.")]
	public void Execute_ShouldPrintJsonAndReturnZero_WhenUpdated() {
		// Arrange
		ArrangeSetting("Old", "New");
		string printed = null;
		_logger.WriteLine(Arg.Do<string>(line => printed = line));

		// Act
		int exitCode = _command.Execute(new UpdateSysSettingDefinitionOptions {
			Environment = "dev", Code = "UsrX", Name = "New"
		});

		// Assert
		exitCode.Should().Be(0, because: "the change was written as asked");
		using JsonDocument document = JsonDocument.Parse(printed);
		document.RootElement.GetProperty("status").GetString().Should().Be("updated",
			because: "the CLI prints the same result as the MCP tool");
	}

	[Test]
	[Description("A refusal prints the failure JSON and exits 1.")]
	public void Execute_ShouldReturnOne_WhenRefused() {
		// Arrange
		UpdateSysSettingDefinitionOptions options = new() { Environment = "dev", Code = "UsrX", Name = "" };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "a blank name is refused");
		_logger.Received(1).WriteLine(Arg.Is<string>(line => line.Contains("\"invalid-name\"")));
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	[Test]
	[Description("A dry run exits 0 and writes nothing.")]
	public void Execute_ShouldReturnZero_WhenDryRun() {
		// Arrange
		ArrangeSetting("Old");

		// Act
		int exitCode = _command.Execute(new UpdateSysSettingDefinitionOptions {
			Environment = "dev", Code = "UsrX", Name = "New", DryRun = true
		});

		// Assert
		exitCode.Should().Be(0, because: "a preview is a successful answer");
		_manager.DidNotReceiveWithAnyArgs().UpdateSysSettingDefinition(default);
	}

	private void ArrangeSetting(string name, string nameAfterWrite = null) {
		SysSettingDefinitionSnapshot before = new(SettingId, "UsrX", name, "", "Text", Guid.Empty, null, true, false,
			false, [
				new SysSettingValueRowSnapshot(Guid.NewGuid(), AllEmployees, true, "v", 0, 0m, false,
					DateTime.MinValue, Guid.Empty, DateTime.MinValue)
			]);
		//A write reads the definition first, again just before the write, and back after it.
		_manager.GetSysSettingDefinition(default).ReturnsForAnyArgs(before, before,
			before with { Name = nameAfterWrite ?? name });
	}

	private static UpdateSysSettingDefinitionOptions Parse(string[] args) {
		UpdateSysSettingDefinitionOptions parsed = null;
		new Parser(settings => settings.HelpWriter = null)
			.ParseArguments<UpdateSysSettingDefinitionOptions>(args[1..])
			.WithParsed(options => parsed = options);
		return parsed;
	}
}
