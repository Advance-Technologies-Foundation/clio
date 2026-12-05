using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class CreateAppSectionCommandTests : BaseClioModuleTests {
	private IApplicationSectionCreateService _applicationSectionCreateService = null!;
	private ILogger _logger = null!;
	private CreateAppSectionCommand _command = null!;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		_applicationSectionCreateService = Substitute.For<IApplicationSectionCreateService>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(_applicationSectionCreateService);
		containerBuilder.AddSingleton(_logger);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_command = Container.GetRequiredService<CreateAppSectionCommand>();
	}

	[TearDown]
	public override void TearDown() {
		_applicationSectionCreateService.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	[Test]
	[Description("Maps CLI options to the section-create service request and writes the structured result to the logger on success.")]
	public void Execute_Should_Map_Options_To_Service_Request() {
		// Arrange
		CreateAppSectionOptions options = new() {
			Environment = "sandbox",
			ApplicationCode = "UsrOrdersApp",
			Caption = "Orders",
			Description = "Order workspace",
			EntitySchemaName = "UsrOrder",
			WithMobilePages = true
		};
		_applicationSectionCreateService.CreateSection("sandbox", Arg.Any<ApplicationSectionCreateRequest>())
			.Returns(new ApplicationSectionCreateResult(
				"pkg-uid",
				"UsrOrdersApp",
				"app-id",
				"Orders App",
				"UsrOrdersApp",
				"8.3.0",
				new ApplicationSectionInfoResult("section-id", "UsrOrders", "Orders", null, "UsrOrder", "pkg-uid", null, null, "#123456", null),
				null,
				[]));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "successful section creation should return the standard success exit code");
		_applicationSectionCreateService.Received(1).CreateSection(
			"sandbox",
			Arg.Is<ApplicationSectionCreateRequest>(request =>
				request.ApplicationCode == "UsrOrdersApp" &&
				request.Caption == "Orders" &&
				request.Description == "Order workspace" &&
				request.EntitySchemaName == "UsrOrder" &&
				request.WithMobilePages));
		_logger.Received(1).WriteInfo(Arg.Is<string>(message => message.Contains("\"ApplicationId\":\"app-id\"")));
	}

	[Test]
	[Description("Returns a failure exit code and logs a readable error when the CLI call omits environment-name.")]
	public void Execute_Should_Fail_When_Environment_Is_Missing() {
		// Arrange
		CreateAppSectionOptions options = new() { Caption = "Orders", ApplicationCode = "UsrOrdersApp" };

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "the command should fail fast when environment resolution input is missing");
		_applicationSectionCreateService.DidNotReceiveWithAnyArgs().CreateSection(default(string)!, default!);
		_applicationSectionCreateService.DidNotReceiveWithAnyArgs().CreateSection(default(EnvironmentSettings)!, default!);
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("Environment name is required")));
	}

	[Test]
	[Description("ENG-107381: maps --package-name into the request and logs the service refusal as an error with a failure exit code.")]
	public void Execute_ShouldPassPackageNameAndFail_WhenServiceRefusesRequestedPackage() {
		// Arrange
		_applicationSectionCreateService.CreateSection("sandbox", Arg.Any<ApplicationSectionCreateRequest>())
			.Returns(_ => throw new System.InvalidOperationException("cannot be created in package 'Work'"));

		// Act
		int result = _command.Execute(new CreateAppSectionOptions {
			Environment = "sandbox",
			ApplicationCode = "Packages",
			Caption = "Orders",
			PackageName = "Work"
		});

		// Assert
		result.Should().Be(1, because: "a refused package is a failed command");
		_applicationSectionCreateService.Received(1).CreateSection(
			"sandbox",
			Arg.Is<ApplicationSectionCreateRequest>(request => request.PackageName == "Work"));
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("'Work'")));
	}
}
