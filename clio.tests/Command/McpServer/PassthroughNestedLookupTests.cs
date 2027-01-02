using System;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Threading.Tasks;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Tools;
using Clio.UserEnvironment;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The lookups a service makes deep inside a call, where no tool argument and no tool guard reaches: they have to
/// find the site of the request as well.
/// </summary>
[TestFixture]
[Category("Integration")] // listens on loopback
[Property("Module", "McpServer")]
[NonParallelizable] // PassthroughHost swaps process-wide state
public sealed class PassthroughNestedLookupTests {

	private const string RequestUser = "request-user";

	private PassthroughHost _host;

	[SetUp]
	public void StartHost() {
		MockFileSystem fileSystem = new();
		_host = new PassthroughHost(fileSystem.Path.Combine(fileSystem.Path.GetTempPath(), "clio-home"), fileSystem);
	}

	[TearDown]
	public async Task StopHost() => await _host.DisposeAsync();

	[Test]
	[Description("Settings lookups without a name answer the request's site inside the container of a request that brought its own credentials.")]
	public async Task SettingsLookup_ShouldAnswerTheSiteOfTheRequest_WhenNoNameIsGiven() {
		// Arrange
		string site = _host.ReceiveCredentials(RequestUser);

		// Act
		ISettingsRepository settings = await ResolveAsync<ISettingsRepository>();
		EnvironmentSettings[] answers = [
			settings.GetEnvironment(),
			settings.FindEnvironment(),
			settings.GetEnvironment(new EnvironmentOptions())
		];

		// Assert
		answers.Should().OnlyContain(answer => answer.Uri == site && answer.Login == RequestUser,
			because: "the active environment is another site, reached with the credentials stored on this host");
		settings.GetDefaultEnvironmentName().Should().BeNull(
			because: "a caller that asks for the default name and looks it up would come to the active environment too");
	}

	[Test]
	[Description("The host's own settings, and those of a caller without credentials, go on answering a blank name with the active environment after a request with credentials was served.")]
	public async Task SettingsLookup_ShouldAnswerTheActiveEnvironment_WhenItIsNotTheRequestsContainer() {
		// Arrange
		_host.ReceiveCredentials(RequestUser);
		_ = await ResolveAsync<ISettingsRepository>();

		// Act
		EnvironmentSettings answer = _host.Services.GetRequiredService<ISettingsRepository>().GetEnvironment();

		// Assert
		answer.Uri.Should().Be(_host.RegisteredSite.Url,
			because: "a request's site must stay inside its own container and never become the default of the host");
	}

	[Test]
	[Description("The caption culture, which create-page and the schema tools look up by a blank name, is read from the request's site as the request's user.")]
	public async Task CaptionCulture_ShouldBeReadFromTheSiteOfTheRequest_WhenTheCommandHasNoEnvironmentName() {
		// Arrange
		_host.ReceiveCredentials(RequestUser);

		// Act
		await InACallAsync(() => Resolve<ICaptionCultureResolver>().Resolve(new EnvironmentOptions(), null));

		// Assert
		_host.RegisteredSite.TakeRequests().Should().BeEmpty(
			because: "the profile culture of another site's user says nothing about this request");
		_host.RequestSite.TakeRequests().Should().Contain(request => request.User == RequestUser,
			because: "the captions are written for the user of the request");
	}

	[Test]
	[Description("A service that resolves a second command inside a request with credentials gets the same site, and the same refusal when it passes a name.")]
	public async Task NestedResolve_ShouldStayOnTheSiteOfTheRequest_WhenAServiceResolvesAnotherCommand() {
		// Arrange
		string site = _host.ReceiveCredentials(RequestUser);

		// Act
		EnvironmentSettings connected = await InACallAsync(() =>
			Resolve<IToolCommandResolver>().Resolve<EnvironmentSettings>(new EnvironmentOptions()));
		Func<Task> named = () => InACallAsync(() => Resolve<IToolCommandResolver>().Resolve<EnvironmentSettings>(
			new EnvironmentOptions { Environment = PassthroughHost.RegisteredName }));

		// Assert
		connected.Uri.Should().Be(site, because: "the second command belongs to the same call");
		await named.Should().ThrowAsync<EnvironmentResolutionException>(
			because: "a nested call may not open a registered site for a request with its own credentials either");
	}

	private Task<TService> ResolveAsync<TService>() => InACallAsync(Resolve<TService>);

	private Task<TResult> InACallAsync<TResult>(Func<TResult> work) => _host.RunCallAsync(() => Task.FromResult(work()));

	private TService Resolve<TService>() =>
		_host.Services.GetRequiredService<IToolCommandResolver>().Resolve<TService>(new EnvironmentOptions());
}
