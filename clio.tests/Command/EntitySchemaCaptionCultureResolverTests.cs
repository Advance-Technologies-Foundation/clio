using System;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
internal sealed class EntitySchemaCaptionCultureResolverTests
{
	private ICurrentUserCultureResolverFactory _cultureResolverFactory = null!;
	private ISettingsRepository _settingsRepository = null!;
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Structure", "NUnit1032:An IDisposable field/property should be Disposed in a TearDown method",
		Justification = "The system under test owns and disposes the factory-returned substitute.")]
	private IOwnedCurrentUserCultureResolver _cultureResolver = null!;
	private ILogger _logger = null!;
	private EnvironmentSettings _connectedEnvironment = null!;
	private IEntitySchemaCaptionCultureResolver _resolver = null!;

	[SetUp]
	public void Setup() {
		_cultureResolverFactory = Substitute.For<ICurrentUserCultureResolverFactory>();
		_settingsRepository = Substitute.For<ISettingsRepository>();
		_cultureResolver = Substitute.For<IOwnedCurrentUserCultureResolver>();
		_logger = Substitute.For<ILogger>();
		_connectedEnvironment = new EnvironmentSettings { Uri = "http://connected.example" };
		_settingsRepository.GetEnvironment(Arg.Any<EnvironmentOptions>()).Returns(new EnvironmentSettings());
		_cultureResolverFactory.Create(Arg.Any<EnvironmentSettings>()).Returns(_cultureResolver);
		_resolver = new EntitySchemaCaptionCultureResolver(
			_cultureResolverFactory, _settingsRepository, _connectedEnvironment, _logger);
	}

	[Test]
	[Description("Returns the normalized override culture when an explicit caption-culture override is supplied.")]
	public void ResolveEffectiveCulture_ShouldReturnOverride_WhenOverrideIsValid() {
		// Act
		string result = _resolver.ResolveEffectiveCulture(new RemoteCommandOptions(), "uk-ua");

		// Assert
		result.Should().Be("uk-UA",
			because: "an explicit override wins and is normalized to the canonical culture name");
		_settingsRepository.DidNotReceive().GetEnvironment(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Description("Throws a friendly error when the caption-culture override is not a valid culture name.")]
	public void ResolveEffectiveCulture_ShouldThrow_WhenOverrideIsInvalid() {
		// Arrange — a name longer than the platform culture-name limit reliably fails on ICU and NLS.
		string invalidCulture = new('z', 90);

		// Act
		Action act = () => _resolver.ResolveEffectiveCulture(new RemoteCommandOptions(), invalidCulture);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*is not a valid culture name*",
				because: "an invalid explicit override must fail fast instead of silently degrading");
	}

	[Test]
	[Description("A well-formed but non-existent culture tag is rejected, not manufactured into a fallback culture.")]
	public void ResolveEffectiveCulture_ShouldThrow_WhenOverrideIsAWellFormedButInventedCulture() {
		// Arrange — distinct from ResolveEffectiveCulture_ShouldThrow_WhenOverrideIsInvalid on purpose:
		// that one uses a 90-character name, past the platform culture-name limit, which throws on the
		// single-argument CultureInfo.GetCultureInfo overload too and so cannot detect the loss of
		// predefinedOnly: true. "xx-YY" is well-formed, and on ICU the single-argument overload
		// MANUFACTURES a fallback culture for it rather than throwing — which would then be written as the
		// caption culture of a published schema. Do not "simplify" the resolver back to the one-argument
		// overload; this case is what stops it.
		const string wellFormedButInventedCulture = "xx-YY";

		// Act
		Action act = () => _resolver.ResolveEffectiveCulture(new RemoteCommandOptions(), wellFormedButInventedCulture);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*is not a valid culture name*",
				because: "ICU manufactures a fallback culture for a well-formed but invented tag, so only predefinedOnly: true keeps it out of a published schema");
	}

	[Test]
	[Description("Returns the resolved profile culture when no override is supplied and resolution succeeds.")]
	public void ResolveEffectiveCulture_ShouldReturnProfileCulture_WhenResolvedAndNoOverride() {
		// Arrange
		_cultureResolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(CultureResolution.Resolved("uk-UA")));

		// Act
		string result = _resolver.ResolveEffectiveCulture(new RemoteCommandOptions(), null);

		// Assert
		result.Should().Be("uk-UA",
			because: "with no override the connected user's resolved profile culture is used");
	}

	[Test]
	[Description("Treats a whitespace-only caption-culture override as no override and falls through to the profile/en-US path.")]
	public void ResolveEffectiveCulture_ShouldIgnoreWhitespaceOverride_AndUseFallback() {
		// Arrange
		_cultureResolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(CultureResolution.Failed(CurrentUserCultureResolver.ReasonUserCultureMissing)));

		// Act
		string result = _resolver.ResolveEffectiveCulture(new RemoteCommandOptions { Environment = "dev" }, "   ");

		// Assert
		result.Should().Be("en-US",
			because: "a whitespace-only override is ignored and resolution falls through to profile then the en-US fallback");
		_settingsRepository.Received().GetEnvironment(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Description("Falls back to en-US when no override is supplied and profile resolution fails.")]
	public void ResolveEffectiveCulture_ShouldFallBackToEnUs_WhenResolutionFails() {
		// Arrange
		_cultureResolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(CultureResolution.Failed(CurrentUserCultureResolver.ReasonUserCultureMissing)));

		// Act
		string result = _resolver.ResolveEffectiveCulture(new RemoteCommandOptions(), null);

		// Assert
		result.Should().Be("en-US",
			because: "a failed profile resolution must degrade to the en-US fallback so scripted writes keep working");
	}

	[Test]
	[Description("Warns and falls back to en-US when profile resolution throws unexpectedly.")]
	public void ResolveEffectiveCulture_ShouldWarnAndFallBack_WhenResolutionThrows() {
		// Arrange
		_settingsRepository.GetEnvironment(Arg.Any<EnvironmentOptions>())
			.Returns(_ => throw new InvalidOperationException("environment lookup failed"));

		// Act
		string result = _resolver.ResolveEffectiveCulture(new RemoteCommandOptions { Environment = "dev" }, null);

		// Assert
		result.Should().Be("en-US",
			because: "an unexpected resolution failure must not abort the write; it degrades to en-US");
		_logger.Received().WriteWarning(Arg.Is<string>(message => message.Contains("Could not resolve the user profile culture")));
	}

	[Test]
	[Description("Reads the culture from the site the command is connected to when the options name no site, as under per-request credentials.")]
	public void ResolveEffectiveCulture_ShouldUseConnectedEnvironment_WhenOptionsNameNoTarget() {
		// Arrange
		_cultureResolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(CultureResolution.Resolved("uk-UA")));

		// Act
		string result = _resolver.ResolveEffectiveCulture(new RemoteCommandOptions(), null);

		// Assert
		result.Should().Be("uk-UA", because: "the connected user's culture applies");
		_cultureResolverFactory.Received(1).Create(_connectedEnvironment);
		_settingsRepository.DidNotReceive().GetEnvironment(Arg.Any<EnvironmentOptions>());
	}

	[TestCase("dev", null)]
	[TestCase(null, "http://named.example")]
	[Description("Reads the culture from the site the options name, by environment name or by URI.")]
	public void ResolveEffectiveCulture_ShouldUseNamedEnvironment_WhenOptionsNameATarget(string? environment, string? uri) {
		// Arrange
		EnvironmentSettings named = new() { Uri = "http://named.example" };
		_settingsRepository.GetEnvironment(Arg.Any<EnvironmentOptions>()).Returns(named);
		_cultureResolver.ResolveAsync(Arg.Any<CancellationToken>())
			.Returns(Task.FromResult(CultureResolution.Resolved("uk-UA")));

		// Act
		string result = _resolver.ResolveEffectiveCulture(
			new RemoteCommandOptions { Environment = environment, Uri = uri }, null);

		// Assert
		result.Should().Be("uk-UA", because: "the named site's user culture applies");
		_cultureResolverFactory.Received(1).Create(named);
	}
}
