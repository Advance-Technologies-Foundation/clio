using System;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class TargetEnvironmentResolverTests {

	private const string SiteUrl = "https://request.example.test";
	private const string RegisteredName = "dev";

	private ISettingsRepository _settings;
	private ICredentialContextAccessor _credentials;
	private IToolCommandResolver _commands;
	private TargetEnvironmentResolver _resolver;

	[SetUp]
	public void CreateResolver() {
		_settings = Substitute.For<ISettingsRepository>();
		_credentials = Substitute.For<ICredentialContextAccessor>();
		_commands = Substitute.For<IToolCommandResolver>();
		_resolver = new TargetEnvironmentResolver(_settings, _credentials, _commands);
	}

	[Test]
	[Description("A request with its own credentials gets the settings they resolve to, named by the site's address, and the registered environments are not asked.")]
	public void Resolve_ShouldReturnTheSiteOfTheRequest_WhenTheRequestBringsItsOwnCredentials() {
		// Arrange
		BringCredentials();
		EnvironmentSettings connected = new() { Uri = SiteUrl, Login = "request-user" };
		_commands.Resolve<EnvironmentSettings>(Arg.Is<EnvironmentOptions>(options => options.Environment == null))
			.Returns(connected);

		// Act
		TargetEnvironment target = _resolver.Resolve(null);

		// Assert
		target.Settings.Should().BeSameAs(connected, because: "every client of the call has to use the request's credentials");
		target.DisplayName.Should().Be(SiteUrl, because: "the caller gave no name, so the messages call the site by its address");
		_settings.ReceivedCalls().Should().BeEmpty(because: "a registered environment is another site");
	}

	[Test]
	[Description("A request with its own credentials that names an environment as well is refused the way every other tool refuses it.")]
	public void Resolve_ShouldPassTheNameOn_WhenTheRequestBringsItsOwnCredentialsAndNamesAnEnvironment() {
		// Arrange
		BringCredentials();
		_commands.Resolve<EnvironmentSettings>(Arg.Is<EnvironmentOptions>(options => options.Environment == RegisteredName))
			.Returns(_ => throw new EnvironmentResolutionException("refused"));

		// Act
		Action act = () => _resolver.Resolve(RegisteredName);

		// Assert
		act.Should().Throw<EnvironmentResolutionException>(
			because: "the command resolver owns the refusal, so it has to see the name");
		_settings.ReceivedCalls().Should().BeEmpty(because: "the name must not be looked up either");
	}

	[Test]
	[Description("A caller without credentials gets the environment registered under the name.")]
	public void Resolve_ShouldReturnTheRegisteredEnvironment_WhenItIsNamed() {
		// Arrange
		EnvironmentSettings registered = new() { Uri = "https://dev.example.test" };
		_settings.FindEnvironment(RegisteredName).Returns(registered);

		// Act
		TargetEnvironment target = _resolver.Resolve(RegisteredName);

		// Assert
		target.Settings.Should().BeSameAs(registered, because: "the name says which site is meant");
		target.DisplayName.Should().Be(RegisteredName, because: "the caller knows the site by the name it gave");
	}

	[TestCase(null)]
	[TestCase(" ")]
	[Description("A caller without credentials that names no environment is refused, not given the active one.")]
	public void Resolve_ShouldRefuse_WhenNothingSaysWhichSiteIsMeant(string environmentName) {
		// Arrange
		_settings.FindEnvironment(environmentName).Returns(new EnvironmentSettings { Uri = "https://active.example.test" });

		// Act
		Action act = () => _resolver.Resolve(environmentName);

		// Assert
		act.Should().Throw<ArgumentException>(because: "a write on the active environment would be a guess")
			.WithMessage("Environment name is required.*", because: "the caller has to learn what is missing");
	}

	[Test]
	[Description("A name nothing is registered under is reported as such.")]
	public void Resolve_ShouldFail_WhenTheNameIsNotRegistered() {
		// Act
		Action act = () => _resolver.Resolve("missing");

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "there is no site to work with")
			.WithMessage("*missing*", because: "the caller has to see which name was wrong");
	}

	private void BringCredentials() => _credentials.Current.Returns(new CredentialContext(SiteUrl,
		CredentialMaterial.FromLoginPassword("request-user", "request-password"), true, McpTransport.Http, true));
}
