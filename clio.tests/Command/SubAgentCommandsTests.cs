using System.Linq;
using Clio.Command;
using Clio.Command.SubAgentDesigner;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[Property("Module", "Command")]
internal sealed class SubAgentCommandsTests : BaseCommandTests<CreateSubAgentOptions> {

	private ISubAgentDesigner _designer;
	private ILogger _logger;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_designer = Substitute.For<ISubAgentDesigner>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(_designer);
		containerBuilder.AddSingleton(_logger);
	}

	[TearDown]
	public override void TearDown() {
		_designer.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	[Test]
	[Description("create-sub-agent maps its options and JSON parameter lists onto the designer's arguments and exits 0 on success.")]
	public void CreateSubAgent_Should_Map_Options_And_Parameters() {
		// Arrange
		CreateSubAgentCommand command = Container.GetRequiredService<CreateSubAgentCommand>();
		_designer.Create(Arg.Any<CreateSubAgentArgs>()).Returns(new SubAgentResult(true));
		var options = new CreateSubAgentOptions {
			Environment = "dev", PackageName = "Custom", Code = "UsrX", Caption = "X", Prompt = "P", Description = "D",
			Inputs = "[{\"name\":\"FullAddress\",\"type\":\"MaxSizeText\",\"caption\":\"Address\"}]"
		};

		// Act
		int exitCode = command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the designer created the Sub-agent");
		_designer.Received(1).Create(Arg.Is<CreateSubAgentArgs>(args => args.EnvironmentName == "dev"
			&& args.PackageName == "Custom" && args.Inputs.Single().Name == "FullAddress"
			&& args.Inputs.Single().Type == "MaxSizeText" && args.Inputs.Single().Caption == "Address"
			&& args.Outputs == null));
	}

	[Test]
	[Description("A parameter list that is not a JSON array is refused with exit code 1 and the designer is not called.")]
	public void CreateSubAgent_Should_Refuse_Malformed_Parameter_Json() {
		// Arrange
		CreateSubAgentCommand command = Container.GetRequiredService<CreateSubAgentCommand>();
		var options = new CreateSubAgentOptions { Environment = "dev", Code = "UsrX", Outputs = "{not json" };

		// Act
		int exitCode = command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the outputs cannot be read");
		_designer.DidNotReceiveWithAnyArgs().Create(default);
		_logger.Received(1).WriteLine(Arg.Is<string>(text => text.Contains("--outputs must be a JSON array")));
	}

	[Test]
	[Description("modify-sub-agent passes the package for a replacement and the status, and exits 1 on a refusal.")]
	public void ModifySubAgent_Should_Map_Options_And_Exit_1_On_Refusal() {
		// Arrange
		ModifySubAgentCommand command = Container.GetRequiredService<ModifySubAgentCommand>();
		_designer.Modify(Arg.Any<ModifySubAgentArgs>()).Returns(new SubAgentResult(false, "refused"));
		var options = new ModifySubAgentOptions {
			Environment = "dev", Code = "SkillAddressSplitter", PackageName = "Custom", Status = "Deactivated",
			Inputs = "[]"
		};

		// Act
		int exitCode = command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the designer refused the change");
		_designer.Received(1).Modify(Arg.Is<ModifySubAgentArgs>(args => args.PackageName == "Custom"
			&& args.Status == "Deactivated" && args.Inputs.Count == 0 && args.Outputs == null));
	}
}
