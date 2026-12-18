using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
internal class GetEntitySchemaPropertiesCommandTests : BaseCommandTests<GetEntitySchemaPropertiesOptions>
{
	private GetEntitySchemaPropertiesCommand _command;
	private IRemoteEntitySchemaColumnManager _columnManager;
	private ILogger _logger;

	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<GetEntitySchemaPropertiesCommand>();
	}

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_columnManager = Substitute.For<IRemoteEntitySchemaColumnManager>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddTransient(_ => _columnManager);
		containerBuilder.AddTransient(_ => _logger);
	}

	[Test]
	[Description("Prints schema properties when all required identifiers are provided.")]
	public void Execute_ReadsStructuredSchemaProperties_WhenOptionsAreValid() {
		// Arrange
		GetEntitySchemaPropertiesOptions options = new() {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		};
		_columnManager.GetSchemaProperties(options).Returns(new EntitySchemaPropertiesInfo(
			"UsrVehicle",
			"Vehicle",
			"Vehicle catalog",
			"UsrPkg",
			"BaseEntity",
			true,
			"Id",
			"Name",
			2,
			1,
			3,
			true,
			false,
			true,
			false,
			false,
			true,
			false,
			true,
			false,
			false,
			true,
			[
				new EntitySchemaPropertyColumnInfo(
					"Name",
					System.Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
					"own",
					"Vehicle name",
					"Primary vehicle name",
					"Text",
					true,
					true,
					null),
				new EntitySchemaPropertyColumnInfo(
					"CreatedOn",
					System.Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
					"inherited",
					"Created on",
					null,
					"DateTime",
					false,
					false,
					null)
			]));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "valid schema read options should call the remote reader");
		_columnManager.Received(1).GetSchemaProperties(options);
		_logger.Received(1).WriteInfo("Entity schema properties");
		_logger.Received(1).WriteInfo("Parent schema: BaseEntity");
		_logger.Received(1).WriteInfo("Use live editing: true");
		_logger.Received(1).WriteInfo("Own columns");
		_logger.Received(1).WriteInfo("Inherited columns");
		_logger.Received(1).WriteInfo(Arg.Is<string>(message =>
			message.Contains("- Name")
			&& message.Contains("type: Text")
			&& message.Contains("required: true")
			&& message.Contains("description: Primary vehicle name")));
	}

	[Test]
	[Description("Reads the merged effective schema when the package is omitted.")]
	public void Execute_ReadsMergedSchemaProperties_WhenPackageIsOmitted() {
		// Arrange
		GetEntitySchemaPropertiesOptions options = new() {
			SchemaName = "Account"
		};
		_columnManager.GetSchemaProperties(options).Returns(new EntitySchemaPropertiesInfo(
			"Account",
			null,
			null,
			"(merged: all packages)",
			null,
			false,
			"Id",
			"Name",
			1,
			0,
			0,
			false,
			false,
			false,
			false,
			false,
			false,
			false,
			false,
			false,
			false,
			null,
			[
				new EntitySchemaPropertyColumnInfo(
					"UsrColumn40",
					System.Guid.Parse("34343434-3434-3434-3434-343434343434"),
					"own",
					"Contract",
					null,
					"Lookup",
					false,
					false,
					"Contract")
			]));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "omitting the package must be a valid request that returns the merged schema");
		_columnManager.Received(1).GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(received =>
			received == options && received.ResolveEffectiveLiveEditing && received.UseProfileCulture));
		_logger.Received(1).WriteInfo($"Use live editing: {GetEntitySchemaPropertiesCommand.MergedLiveEditingHint}");
	}

	[Test]
	[Description("Leaves the effective live-editing read off when an internal caller (sync-schemas convergence) uses GetSchemaProperties for columns only.")]
	public void GetSchemaProperties_DoesNotRequestEffectiveLiveEditing_WhenCalledInternally() {
		// Arrange
		GetEntitySchemaPropertiesOptions options = new() {
			SchemaName = "Account"
		};

		// Act
		_ = _command.GetSchemaProperties(options);

		// Assert
		options.ResolveEffectiveLiveEditing.Should().BeFalse(
			because: "only the CLI entry point and the MCP tool pay for the extra full-hierarchy read");
		options.UseProfileCulture.Should().BeFalse(
			because: "an internal caller may name no environment to read the profile culture from");
		_columnManager.Received(1).GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(received =>
			!received.ResolveEffectiveLiveEditing));
	}

	[Test]
	[Description("Prints the effective Enable live data update value a merged read resolved, instead of the unknown hint.")]
	public void Execute_PrintsEffectiveLiveEditing_WhenMergedReadResolvesIt() {
		// Arrange
		GetEntitySchemaPropertiesOptions options = new() {
			SchemaName = "Account"
		};
		_columnManager.GetSchemaProperties(options).Returns(new EntitySchemaPropertiesInfo(
			"Account", null, null, "(merged: all packages)", null, false, "Id", "Name", 1, 0,
			null, false, false, null, false, null, false, false, false, false, null, true, []));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a merged read that resolved the flag is a successful read");
		_logger.Received(1).WriteInfo("Use live editing: true");
		_logger.DidNotReceive().WriteInfo($"Use live editing: {GetEntitySchemaPropertiesCommand.MergedLiveEditingHint}");
	}

	[Test]
	[Description("Returns a failure exit code and logs the error when the merged read fails.")]
	public void Execute_ReturnsFailure_WhenMergedReadThrows() {
		// Arrange
		GetEntitySchemaPropertiesOptions options = new() {
			SchemaName = "Account"
		};
		_columnManager.GetSchemaProperties(options)
			.Returns(_ => throw new EntitySchemaDesignerException("Runtime schema 'Account' was not returned by Creatio."));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "a failed merged read must surface as a non-zero exit code");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("was not returned by Creatio")));
	}

	[Test]
	[Description("Rejects requests that omit the schema name.")]
	public void Execute_ReturnsFailure_WhenSchemaNameIsMissing() {
		// Arrange
		GetEntitySchemaPropertiesOptions options = new() {
			Package = "UsrPkg",
			SchemaName = ""
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "schema identity is required for a schema read");
		_columnManager.DidNotReceiveWithAnyArgs().GetSchemaProperties(default);
		// The WHOLE rendered message, not a Contains (PR #1352 review): everything issue #1304 is about
		// lives in the suffix `ArgumentException.Message` appends, so a substring assertion is satisfied
		// by `(Parameter 'Package')` just as well as by the clean message and cannot tell the fix from the
		// revert. The negative guard is the half that actually pins it.
		_logger.Received(1).WriteError("schema-name is required.");
		_logger.DidNotReceive().WriteError(Arg.Is<string>(message => message.Contains("(Parameter '")));
	}
}
