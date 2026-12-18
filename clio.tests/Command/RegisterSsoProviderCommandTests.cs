using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using CommandLine;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public class RegisterSsoProviderCommandTests : BaseCommandTests<RegisterSsoProviderOptions>
{

	private readonly IApplicationClient _applicationClient = Substitute.For<IApplicationClient>();
	private readonly ILogger _logger = Substitute.For<ILogger>();

	private const string SuccessResponse = "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"code\":\"okta\",\"name\":\"Okta\"}";

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		containerBuilder.AddSingleton(_applicationClient);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(SuccessResponse);
	}

	[TearDown]
	public override void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	private RegisterSsoProviderCommand CreateSut() {
		RegisterSsoProviderCommand command = Container.GetRequiredService<RegisterSsoProviderCommand>();
		command.Logger = _logger;
		return command;
	}

	private static RegisterSsoProviderOptions RequiredOptions() =>
		new() {
			Code = "okta",
			Name = "Okta",
			Url = "https://my-org.okta.com",
			OidcClientId = "my-client-id",
			OidcClientSecret = "s3cr3t"
		};

	[Test]
	[Description("Verifies the command posts to the 0/-prefixed route on a .NET Framework environment")]
	public void Execute_ShouldPostToPrefixedRoute_WhenEnvironmentIsNetFramework() {
		// Arrange (base EnvironmentSettings has IsNetCore = false, i.e. .NET Framework)
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(0, "because the server returned a valid provider payload");
		_applicationClient.Received().ExecutePostRequest(
			"http://localhost/0/api/SsoProvider/Register", Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Verifies the command posts to the unprefixed route on a .NET Core environment")]
	public void Execute_ShouldPostToUnprefixedRoute_WhenEnvironmentIsNetCore() {
		// Arrange
		EnvironmentSettings netCore = new() { Uri = "http://test", IsNetCore = true, Login = "", Password = "" };
		RegisterSsoProviderCommand command = new(_applicationClient, netCore) { Logger = _logger };

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(0, "because the server returned a valid provider payload");
		_applicationClient.Received().ExecutePostRequest(
			"http://test/api/SsoProvider/Register", Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Verifies the request body carries the required fields as camelCase properties")]
	public void Execute_ShouldSendCamelCasePayload_WhenRequiredOptionsProvided() {
		// Arrange
		string body = null;
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Do<string>(b => body = b),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(SuccessResponse);
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(0, "because the payload is valid");
		body.Should().Contain("\"code\":\"okta\"", "because the provider code is sent");
		body.Should().Contain("\"name\":\"Okta\"", "because the display name is sent");
		body.Should().Contain("\"url\":\"https://my-org.okta.com\"", "because the issuer url is sent");
		body.Should().Contain("\"clientId\":\"my-client-id\"", "because the OIDC client id is sent");
		body.Should().Contain("\"clientSecret\":\"s3cr3t\"", "because the resolved secret is sent");
	}

	[Test]
	[Description("Verifies optional fields are omitted from the payload when not provided")]
	public void Execute_ShouldOmitOptionalFields_WhenNotProvided() {
		// Arrange
		string body = null;
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Do<string>(b => body = b),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(SuccessResponse);
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		command.Execute(RequiredOptions());

		// Assert
		body.Should().NotContain("discoveryUrl", "because --discovery-url was not provided");
		body.Should().NotContain("logoutUrl", "because --logout-url was not provided");
	}

	[Description("Verifies the request body carries exactly the JIT flags that were switched on, as JSON true, and no flag as false")]
	[TestCase(false, false)]
	[TestCase(true, false)]
	[TestCase(false, true)]
	[TestCase(true, true)]
	public void Execute_ShouldSendOnlyEnabledJitFlags_WhenJitOptionsCombined(bool useJit, bool sspUseJit) {
		// Arrange
		string body = null;
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Do<string>(b => body = b),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(SuccessResponse);
		RegisterSsoProviderOptions options = RequiredOptions();
		options.UseJit = useJit;
		options.SspUseJit = sspUseJit;
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(options);

		// Assert
		result.Should().Be(0, "because the JIT options do not affect a valid registration");
		using JsonDocument document = JsonDocument.Parse(body);
		JsonElement root = document.RootElement;
		List<string> expectedProperties = ["code", "name", "url", "clientId", "clientSecret"];
		if (useJit) {
			expectedProperties.Add("useJit");
		}
		if (sspUseJit) {
			expectedProperties.Add("sspUseJit");
		}
		root.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(expectedProperties,
			"because a JIT flag is sent only when its option is set, so the server default applies otherwise "
			+ "and a server that does not know the fields keeps working");
		root.EnumerateObject().Where(p => p.Name is "useJit" or "sspUseJit")
			.Select(p => p.Value.ValueKind).Should().NotContain(kind => kind != JsonValueKind.True,
				"because a JIT flag is sent as the JSON boolean true and never as false or a string");
		root.GetProperty("code").GetString().Should().Be("okta", "because the other fields are still sent as strings");
	}

	[Description("Verifies the command line parser binds --use-jit and --ssp-use-jit as switches that are off by default")]
	[TestCase("", false, false)]
	[TestCase("--use-jit", true, false)]
	[TestCase("--ssp-use-jit", false, true)]
	[TestCase("--use-jit --ssp-use-jit", true, true)]
	public void Parse_ShouldBindJitSwitches_WhenPassedOnCommandLine(string jitArgs, bool expectUseJit,
		bool expectSspUseJit) {
		// Arrange
		string[] args = new[] {
			"--code", "okta", "--name", "Okta", "--issuer-url", "https://my-org.okta.com",
			"--oidc-client-id", "my-client-id"
		}.Concat(jitArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();
		RegisterSsoProviderOptions bound = null;

		using Parser parser = new(settings => settings.HelpWriter = null);

		// Act
		parser.ParseArguments<RegisterSsoProviderOptions>(args).WithParsed(o => bound = o);

		// Assert
		bound.Should().NotBeNull("because the JIT switches are valid options of the command");
		bound.UseJit.Should().Be(expectUseJit, "because --use-jit is a switch that is off when omitted");
		bound.SspUseJit.Should().Be(expectSspUseJit, "because --ssp-use-jit is a switch that is off when omitted");
	}

	[Description("Verifies a value written after a JIT switch fails the command without calling the server, so that 'false' never turns provisioning on")]
	[TestCase("--use-jit false", "false")]
	[TestCase("--use-jit=false", "false")]
	[TestCase("--use-jit FALSE", "FALSE")]
	[TestCase("--use-jit 0", "0")]
	[TestCase("--use-jit true", "true")]
	[TestCase("--ssp-use-jit false", "false")]
	[TestCase("--ssp-use-jit=false", "false")]
	[TestCase("--use-jit false --ssp-use-jit", "false")]
	[TestCase("--silent true", "true")]
	public void Execute_ShouldReturnOneWithoutCallingServer_WhenJitSwitchIsFollowedByValue(string jitArgs,
		string strayValue) {
		// Arrange
		string[] args = new[] {
			"--code", "okta", "--name", "Okta", "--issuer-url", "https://my-org.okta.com",
			"--oidc-client-id", "my-client-id"
		}.Concat(jitArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();
		RegisterSsoProviderOptions bound = null;
		using Parser parser = new(settings => settings.HelpWriter = null);
		parser.ParseArguments<RegisterSsoProviderOptions>(args).WithParsed(o => bound = o);
		bound.Should().NotBeNull("because the parser accepts the line and leaves the stray token to the command");
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(bound);

		// Assert
		result.Should().Be(1, "because the JIT options are switches and a value after one must not be dropped silently");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_logger.Received().WriteError(Arg.Is<string>(message =>
			message.Contains($"'{strayValue}'") && message.Contains("--use-jit") && message.Contains("--ssp-use-jit")));
	}

	[Test]
	[Description("Verifies an argument that belongs to no option fails the command without calling the server and is not echoed, because it may be part of an unquoted secret")]
	public void Execute_ShouldReturnOneWithoutEchoingArgument_WhenArgumentBelongsToNoOption() {
		// Arrange
		RegisterSsoProviderOptions options = RequiredOptions();
		options.UnexpectedArguments = ["s3cr3t-tail", "false", "another-piece"];
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(options);

		// Assert
		result.Should().Be(1, "because the command has no positional arguments and must not ignore one");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		_logger.Received().WriteError(Arg.Is<string>(message =>
			message.Contains("'false'") && message.Contains("2 not shown")));
		_logger.DidNotReceive().WriteError(Arg.Is<string>(message =>
			message.Contains("s3cr3t-tail") || message.Contains("another-piece")));
	}

	[Test]
	[Description("Verifies bare JIT switches leave no unexpected arguments and still register the provider")]
	public void Execute_ShouldReturnZero_WhenJitSwitchesHaveNoValue() {
		// Arrange
		string[] args = [
			"--code", "okta", "--name", "Okta", "--issuer-url", "https://my-org.okta.com",
			"--oidc-client-id", "my-client-id", "--use-jit", "--ssp-use-jit"
		];
		RegisterSsoProviderOptions bound = null;
		using Parser parser = new(settings => settings.HelpWriter = null);
		parser.ParseArguments<RegisterSsoProviderOptions>(args).WithParsed(o => bound = o);
		bound.Should().NotBeNull("because the parser accepts the line and leaves the stray token to the command");
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(bound);

		// Assert
		result.Should().Be(0, "because a switch without a value is the supported form");
		bound.UnexpectedArguments.Should().BeEmpty("because every token belongs to an option");
		_applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(), Arg.Is<string>(body => body.Contains("\"useJit\":true") && body.Contains("\"sspUseJit\":true")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Verifies providing both secret sources fails without calling the server")]
	public void Execute_ShouldReturnOne_WhenBothSecretSourcesProvided() {
		// Arrange
		RegisterSsoProviderOptions options = RequiredOptions();
		options.OidcClientSecretFile = "./some.secret";
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(options);

		// Assert
		result.Should().Be(1, "because the secret sources are mutually exclusive");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Verifies a missing secret file fails without calling the server")]
	public void Execute_ShouldReturnOne_WhenSecretFileMissing() {
		// Arrange
		RegisterSsoProviderOptions options = RequiredOptions();
		options.OidcClientSecret = null;
		options.OidcClientSecretFile = "./does-not-exist.secret";
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(options);

		// Assert
		result.Should().Be(1, "because the secret file does not exist");
		_applicationClient.DidNotReceive().ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Verifies an ErrorInfo response is treated as a failure")]
	public void Execute_ShouldReturnOne_WhenResponseIsErrorInfo() {
		// Arrange
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"error\":\"Conflict\",\"error_description\":\"provider already exists\"}");
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(1, "because an ErrorInfo payload is not a successful registration");
	}

	[Test]
	[Description("Verifies a non-JSON response (e.g. login page or 404) is treated as a failure")]
	public void Execute_ShouldReturnOne_WhenResponseIsNotJsonObject() {
		// Arrange
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("<!DOCTYPE html><html><body>Sign in</body></html>");
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(1, "because an HTML/non-JSON body means the request never reached the controller");
	}

	[Test]
	[Description("Verifies a bare JSON-string server message (e.g. a conflict) is surfaced as a failure")]
	public void Execute_ShouldReturnOne_WhenResponseIsJsonStringMessage() {
		// Arrange
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("\"SsoProvider with Code 'Test1code' already exists.\"");
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(1, "because the provider already exists (create-only conflict)");
		_logger.Received().WriteError("SsoProvider with Code 'Test1code' already exists.");
	}

	[Description("Verifies a JSON object that carries a server message instead of a provider is a failed registration")]
	[TestCase("{\"Message\":\"OIDC discovery endpoint is not reachable.\"}")]
	[TestCase("{\"message\":\"OIDC discovery endpoint is not reachable.\"}")]
	[TestCase("{\"Id\":null,\"Code\":null,\"Message\":\"OIDC discovery endpoint is not reachable.\"}")]
	[TestCase("{\"code\":\"DiscoveryUnreachable\",\"message\":\"OIDC discovery endpoint is not reachable.\"}")]
	public void Execute_ShouldReturnOne_WhenResponseObjectCarriesOnlyMessage(string response) {
		// Arrange
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response);
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(1, "because the server refused the registration and sent its message instead of a provider");
		_logger.Received().WriteError("OIDC discovery endpoint is not reachable.");
		_logger.DidNotReceive().WriteInfo(Arg.Is<string>(text => text.Contains("Registered SSO provider")));
	}

	[Description("Verifies a JSON object that neither describes a provider nor carries a message is a failed registration")]
	[TestCase("{\"title\":\"Bad Request\",\"status\":400,\"detail\":\"The request is invalid.\"}")]
	[TestCase("{\"id\":\"\",\"code\":\"okta\",\"name\":\"Okta\"}")]
	[TestCase("{}")]
	public void Execute_ShouldReturnOne_WhenResponseObjectIsNotAProvider(string response) {
		// Arrange
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response);
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(1, "because only an object with a provider id confirms the registration");
		_logger.Received().WriteError(Arg.Is<string>(text => text.Contains("NOT registered")));
		_logger.DidNotReceive().WriteInfo(Arg.Is<string>(text => text.Contains("Registered SSO provider")));
	}

	[Test]
	[Description("Verifies json format prints the refusal payload and still fails the command")]
	public void Execute_ShouldReturnOneAndPrintPayload_WhenRefusalObjectAndFormatIsJson() {
		// Arrange
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"Message\":\"OIDC discovery endpoint is not reachable.\"}");
		RegisterSsoProviderOptions options = RequiredOptions();
		options.Format = IdentityOutputFormat.Json;
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(options);

		// Assert
		result.Should().Be(1, "because a refusal is a failure in every output format");
		_logger.Received().WriteLine(Arg.Is<string>(text => text.Contains("OIDC discovery endpoint is not reachable.")));
		_logger.DidNotReceive().WriteInfo(Arg.Is<string>(text => text.Contains("Registered SSO provider")));
	}

	[Description("Verifies a provider object is a successful registration whatever the casing of its fields")]
	[TestCase("{\"Id\":\"11111111-1111-1111-1111-111111111111\",\"Code\":\"okta\",\"Name\":\"Okta\"}")]
	[TestCase("{\"id\":\"11111111-1111-1111-1111-111111111111\",\"code\":\"okta\",\"name\":\"Okta\",\"message\":\"created\"}")]
	public void Execute_ShouldReturnZero_WhenResponseDescribesProvider(string response) {
		// Arrange
		_applicationClient
			.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response);
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(RequiredOptions());

		// Assert
		result.Should().Be(0, "because an object with a provider id confirms the registration");
		_logger.Received().WriteInfo(Arg.Is<string>(text => text.Contains("Registered SSO provider")));
	}

	[Test]
	[Description("Verifies json format pretty-prints the full server payload")]
	public void Execute_ShouldPrintPayload_WhenFormatIsJson() {
		// Arrange
		RegisterSsoProviderOptions options = RequiredOptions();
		options.Format = IdentityOutputFormat.Json;
		RegisterSsoProviderCommand command = CreateSut();

		// Act
		int result = command.Execute(options);

		// Assert
		result.Should().Be(0, "because registration succeeded");
		_logger.Received().WriteLine(Arg.Is<string>(s => s.Contains("11111111-1111-1111-1111-111111111111")));
	}

}
