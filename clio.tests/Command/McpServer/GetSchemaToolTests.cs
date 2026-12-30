using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class GetSchemaToolTests {

	[Test]
	[Category("Unit")]
	public void GetSchema_Should_Resolve_Command_For_Requested_Environment() {
		ConsoleLogger.Instance.ClearMessages();
		FakeGetSourceCodeSchemaCommand defaultCommand = new();
		FakeGetSourceCodeSchemaCommand resolvedCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetSourceCodeSchemaCommand>(Arg.Any<GetSourceCodeSchemaOptions>())
			.Returns(resolvedCommand);
		GetSchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		GetSourceCodeSchemaResponse response = tool.GetSchema(new GetSchemaArgs("UsrHelper") {
			OutputFile = "/tmp/out.cs", EnvironmentName = "docker_fix2" });

		response.Success.Should().BeTrue();
		resolvedCommand.CapturedOptions.Should().NotBeNull();
		resolvedCommand.CapturedOptions.SchemaName.Should().Be("UsrHelper");
		resolvedCommand.CapturedOptions.OutputFile.Should().Be("/tmp/out.cs");
		resolvedCommand.CapturedOptions.Environment.Should().Be("docker_fix2");
		defaultCommand.CapturedOptions.Should().BeNull();
		ConsoleLogger.Instance.ClearMessages();
	}

	[Test]
	[Category("Unit")]
	public void GetSchema_Should_Return_Error_When_Command_Resolution_Fails() {
		ConsoleLogger.Instance.ClearMessages();
		FakeGetSourceCodeSchemaCommand defaultCommand = new();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<GetSourceCodeSchemaCommand>(Arg.Any<GetSourceCodeSchemaOptions>())
			.Returns(_ => throw new System.InvalidOperationException("Environment 'missing' is not registered."));
		GetSchemaTool tool = new(defaultCommand, ConsoleLogger.Instance, commandResolver);

		GetSourceCodeSchemaResponse response = tool.GetSchema(new GetSchemaArgs("UsrHelper") {
			EnvironmentName = "missing" });

		response.Success.Should().BeFalse();
		response.Error.Should().Contain("missing");
		ConsoleLogger.Instance.ClearMessages();
	}

	[TestCase(typeof(GetSchemaTool), nameof(GetSchemaTool.GetSchema))]
	[TestCase(typeof(SchemaUpdateTool), nameof(SchemaUpdateTool.UpdateSchema))]
	[Category("Unit")]
	[Description("The published texts of get-schema and update-schema name process user tasks, because no other tool tells an agent how to read or change the code of a task.")]
	public void SchemaTools_ShouldNameUserTasks_InTheirDescription(System.Type tool, string method) {
		// Arrange
		System.Reflection.MethodInfo toolMethod = tool.GetMethod(method)!;

		// Act
		string description = System.Reflection.CustomAttributeExtensions
			.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>(toolMethod)!.Description;

		// Assert
		description.Should().Contain("process user task",
			because: "an agent chooses a tool by its text and would otherwise look for a separate one");
	}

	private sealed class FakeGetSourceCodeSchemaCommand : GetSourceCodeSchemaCommand {
		public GetSourceCodeSchemaOptions CapturedOptions { get; private set; }

		public FakeGetSourceCodeSchemaCommand()
			: base(Substitute.For<IApplicationClient>(), Substitute.For<IServiceUrlBuilder>(),
				Substitute.For<System.IO.Abstractions.IFileSystem>(), ConsoleLogger.Instance,
				Substitute.For<Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver>(), new EnvironmentSettings()) {
		}

		public override bool TryGetSchema(GetSourceCodeSchemaOptions options, out GetSourceCodeSchemaResponse response) {
			CapturedOptions = options;
			response = new GetSourceCodeSchemaResponse {
				Success = true,
				SchemaName = options.SchemaName
			};
			return true;
		}
	}
}
