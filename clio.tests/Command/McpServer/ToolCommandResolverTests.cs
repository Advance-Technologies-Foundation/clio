using System;
using System.IO.Abstractions.TestingHelpers;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Tests.Infrastructure;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class ToolCommandResolverTests {

	private static ToolCommandResolver CreateResolver(
		ISettingsRepository settingsRepository,
		ISettingsBootstrapService settingsBootstrapService,
		ICredentialContextAccessor credentialContextAccessor = null,
		ITargetUrlValidator targetUrlValidator = null,
		ISessionContainerCache sessionContainerCache = null,
		ISessionTargetNormalizer sessionTargetNormalizer = null) =>
		new(
			settingsRepository,
			settingsBootstrapService,
			// A substitute accessor returns null Current by default → the non-passthrough (existing)
			// path, matching the stdio host's null-object behavior.
			credentialContextAccessor ?? Substitute.For<ICredentialContextAccessor>(),
			targetUrlValidator ?? Substitute.For<ITargetUrlValidator>(),
			sessionContainerCache
				?? new SessionContainerCache(SessionContainerCacheDefaults.IdleTtl, SessionContainerCacheDefaults.MaxSessions),
			// The real normaliser: the cache key it folds the target into is part of what these tests observe.
			sessionTargetNormalizer ?? new SessionTargetNormalizer());

	[Test]
	[Description("Rejects unknown environment names instead of resolving MCP commands against default localhost settings.")]
	[Category("Unit")]
	public void Resolve_Should_Reject_Unknown_Environment_Name() {
		// Arrange
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		settingsBootstrapService.GetReport().Returns(new SettingsBootstrapReport(
			"healthy",
			SettingsRepository.AppSettingsFile,
			"dev",
			"dev",
			1,
			[],
			[],
			true,
			true));
		settingsRepository.IsEnvironmentExists("missing-env").Returns(false);
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new() {
			Environment = "missing-env"
		};

		// Act
		Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(options);

		// Assert
		act.Should().Throw<EnvironmentResolutionException>()
			.WithMessage("*missing-env*",
				"because an unknown environment is an expected, caller-actionable resolution failure (mapped to exit code 1), not an unexpected runtime error, and must not fall back to default localhost credentials");
	}

	[Test]
	[Description("Allows explicit URI-based command resolution even when the persisted bootstrap report is broken.")]
	[Category("Unit")]
	public void Resolve_Should_Accept_Explicit_Uri_When_Bootstrap_Report_Is_Broken() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		settingsBootstrapService.GetReport().Returns(new SettingsBootstrapReport(
			"broken",
			SettingsRepository.AppSettingsFile,
			null,
			null,
			0,
			[new SettingsIssue(SettingsBootstrapService.SettingsFileUnreadableCode, "appsettings.json is unreadable.")],
			[],
			true,
			false));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new() {
			Uri = "http://localhost",
			Login = "Supervisor",
			Password = "Supervisor"
		};

		try {
			// Act
			Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(options);

			// Assert
			act.Should().NotThrow(
				because: "explicit URI-based MCP execution should stay available even when named-environment bootstrap is broken");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("Commands resolved for MCP execution get a NON-interactive console regardless of the host process's stdin, so a warn-and-proceed confirmation (e.g. compile-creatio's, ENG-93157) can never block on Console.ReadKey — closing the mcp-http-at-a-TTY deadlock hole.")]
	[Category("Unit")]
	public void Resolve_Should_ForceNonInteractiveConsole_InChildContainer() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		settingsBootstrapService.GetReport().Returns(new SettingsBootstrapReport(
			"broken",
			SettingsRepository.AppSettingsFile,
			null,
			null,
			0,
			[new SettingsIssue(SettingsBootstrapService.SettingsFileUnreadableCode, "appsettings.json is unreadable.")],
			[],
			true,
			false));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new() {
			Uri = "http://localhost",
			Login = "Supervisor",
			Password = "Supervisor"
		};

		try {
			// Act
			IInteractiveConsole resolvedConsole = resolver.Resolve<IInteractiveConsole>(options);

			// Assert
			// Assert the EXACT injected instance, not IsInteractive: under `dotnet test` stdin is redirected,
			// so a plain RealInteractiveConsole would ALSO report IsInteractive==false — that proxy would pass
			// even if ForceNonInteractiveConsole were removed (review RC-4). Only BeSameAs proves the child
			// container actually swapped in the non-interactive console.
			resolvedConsole.Should().BeSameAs(NonInteractiveConsole.Shared,
				because: "the per-request MCP child container must force the shared NonInteractiveConsole so a warn-and-proceed confirmation fails open instead of blocking on Console.ReadKey on a TTY-attached mcp-http host, independent of the test host's stdin redirection");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("RC-9: the resolver passes NonInteractiveConsole.Shared into EnvironmentSettings.Fill, so a Safe-flagged environment resolved over an mcp-http host started at a TTY cannot deadlock in Fill on Console.ReadKey. Asserts the exact console captured by a spy Fill, not a proxy that would also hold for a redirected-stdin RealInteractiveConsole.")]
	[Category("Unit")]
	public void Resolve_Should_PassNonInteractiveConsole_To_Fill() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		settingsBootstrapService.GetReport().Returns(new SettingsBootstrapReport(
			"healthy", SettingsRepository.AppSettingsFile, "dev", "dev", 1, [], [], true, true));
		settingsRepository.IsEnvironmentExists("dev").Returns(true);
		ConsoleCapturingEnvironmentSettings spy = new() {
			Uri = "http://localhost", Login = "Supervisor", Password = "Supervisor", Safe = true
		};
		settingsRepository.FindEnvironment("dev").Returns(spy);
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new() { Environment = "dev" };

		try {
			// Act
			resolver.Resolve<IInteractiveConsole>(options);

			// Assert
			spy.CapturedConsole.Should().BeSameAs(NonInteractiveConsole.Shared,
				because: "MCP resolution must pass a non-interactive console to Fill so a Safe-flagged environment fails closed instead of prompting on Console.ReadKey, independent of the host process stdin state");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("RC-14: the credential-passthrough resolve path also forces NonInteractiveConsole into its per-request child container, so the mcp-http multi-tenant edge cannot deadlock on Console.ReadKey.")]
	[Category("Unit")]
	public void Resolve_Should_ForceNonInteractiveConsole_InPassthroughChildContainer() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ICredentialContextAccessor accessor = Substitute.For<ICredentialContextAccessor>();
		accessor.Current.Returns(new CredentialContext(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("opaque-token", "Bearer"),
			false,
			McpTransport.Http,
			true));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService, accessor);

		try {
			// Act
			IInteractiveConsole resolvedConsole = resolver.Resolve<IInteractiveConsole>(new EnvironmentOptions());

			// Assert
			resolvedConsole.Should().BeSameAs(NonInteractiveConsole.Shared,
				because: "the credential-passthrough child container must force the non-interactive console too, or the multi-tenant mcp-http edge could reopen the Console.ReadKey deadlock");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("RC-14: ResolveWithoutEnvironment also forces NonInteractiveConsole into its per-request child container.")]
	[Category("Unit")]
	public void ResolveWithoutEnvironment_Should_ForceNonInteractiveConsole_InChildContainer() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);

		try {
			// Act
			IInteractiveConsole resolvedConsole =
				resolver.ResolveWithoutEnvironment<IInteractiveConsole>(new EnvironmentOptions());

			// Assert
			resolvedConsole.Should().BeSameAs(NonInteractiveConsole.Shared,
				because: "the environmentless child container must force the non-interactive console so its resolved commands never prompt");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	/// <summary>Spy that captures the <see cref="IInteractiveConsole"/> the resolver passes to Fill.</summary>
	private sealed class ConsoleCapturingEnvironmentSettings : EnvironmentSettings {
		public IInteractiveConsole CapturedConsole { get; private set; }

		public override EnvironmentSettings Fill(EnvironmentOptions options, IInteractiveConsole interactiveConsole) {
			CapturedConsole = interactiveConsole;
			return this;
		}
	}

	[Test]
	[Description("Keeps environmentless MCP resolution independent from the active configured environment.")]
	[Category("Unit")]
	public void ResolveWithoutEnvironment_Should_Not_Read_Default_Environment_When_Name_Is_Missing() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new();

		try {
			// Act
			Action act = () => resolver.ResolveWithoutEnvironment<CreateEntitySchemaCommand>(options);

			// Assert
			act.Should().NotThrow(
				because: "environmentless MCP tools should not depend on whatever active environment is configured locally");
			settingsRepository.DidNotReceive().FindEnvironment(Arg.Any<string>());
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("Maps an access-token credential context to an ephemeral EnvironmentSettings carrying the target URI, token, and token type.")]
	[Category("Unit")]
	public void BuildEphemeralSettings_Should_Map_Uri_And_AccessToken_When_Kind_Is_AccessToken() {
		// Arrange
		CredentialContext context = new(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("opaque-token", "Bearer"),
			false,
			McpTransport.Http,
			true);

		// Act
		EnvironmentSettings settings = ToolCommandResolver.BuildEphemeralSettings(context);

		// Assert
		settings.Uri.Should().Be("https://acme.creatio.com",
			because: "the ephemeral environment must target the URL supplied on the credential context, not any registered environment");
		settings.AccessToken.Should().Be("opaque-token",
			because: "the bearer token from the header must flow into the ephemeral settings so ApplicationClientFactory builds a bearer client");
		settings.AccessTokenType.Should().Be("Bearer",
			because: "the token type from the context must be preserved for the bearer client build");
		settings.Login.Should().BeNullOrEmpty(
			because: "an access-token context carries no login/password material");
		settings.Password.Should().BeNullOrEmpty(
			because: "an access-token context carries no login/password material");
		settings.IsNetCore.Should().BeFalse(
			because: "the explicit Framework runtime value must be copied into ephemeral settings");
	}

	[Test]
	[Description("Maps an explicit Core runtime selection to ephemeral settings and the root service URL layout.")]
	[Category("Unit")]
	public void BuildEphemeralSettings_ShouldMapCoreRuntime_WhenContextIsNetCore() {
		// Arrange
		CredentialContext context = new(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("opaque-token", "Bearer"),
			true,
			McpTransport.Http,
			true);

		// Act
		EnvironmentSettings settings = ToolCommandResolver.BuildEphemeralSettings(context);
		string route = new ServiceUrlBuilder(settings).Build("DataService/json/SyncReply/SelectQuery");

		// Assert
		settings.IsNetCore.Should().BeTrue(because: "the validated Core runtime must reach ephemeral settings");
		route.Should().NotContain("/0/", because: "Core tenants use the root service route layout");
	}

	[Test]
	[Description("Maps an explicit Framework runtime selection to the single /0/ service URL layout.")]
	[Category("Unit")]
	public void BuildEphemeralSettings_ShouldMapFrameworkRuntime_WhenContextIsNotNetCore() {
		// Arrange
		CredentialContext context = new(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("opaque-token", "Bearer"),
			false,
			McpTransport.Http,
			true);

		// Act
		EnvironmentSettings settings = ToolCommandResolver.BuildEphemeralSettings(context);
		string route = new ServiceUrlBuilder(settings).Build("DataService/json/SyncReply/SelectQuery");

		// Assert
		settings.IsNetCore.Should().BeFalse(because: "the validated Framework runtime must reach ephemeral settings");
		route.Split("/0/", StringSplitOptions.None).Length.Should().Be(2,
			because: "the Framework route must contain exactly one /0/ prefix");
	}

	[Test]
	[Description("Maps a login/password credential context to an ephemeral EnvironmentSettings carrying the URI, login, and password.")]
	[Category("Unit")]
	public void BuildEphemeralSettings_Should_Map_Login_And_Password_When_Kind_Is_LoginPassword() {
		// Arrange
		CredentialContext context = new(
			"https://acme.creatio.com",
			CredentialMaterial.FromLoginPassword("Supervisor", "s3cret"),
			false,
			McpTransport.Http,
			true);

		// Act
		EnvironmentSettings settings = ToolCommandResolver.BuildEphemeralSettings(context);

		// Assert
		settings.Uri.Should().Be("https://acme.creatio.com",
			because: "the ephemeral environment must target the credential-context URL");
		settings.Login.Should().Be("Supervisor",
			because: "the login from the header must flow into the ephemeral settings for the login/password client build");
		settings.Password.Should().Be("s3cret",
			because: "the password from the header must flow into the ephemeral settings for the login/password client build");
		settings.AccessToken.Should().BeNullOrEmpty(
			because: "a login/password context carries no bearer token");
		settings.IsNetCore.Should().BeFalse(
			because: "the explicit Framework runtime value must be copied for login/password auth too");
	}

	[Test]
	[Description("Validates the target URL before any settings/container are built, surfaces a blocked URL as an EnvironmentResolutionException (exit code 1), and does not consult the settings repository on the passthrough path.")]
	[Category("Unit")]
	public void Resolve_Should_Validate_Target_Url_Before_Resolution_When_Passthrough_Context_Present() {
		// Arrange
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ICredentialContextAccessor accessor = Substitute.For<ICredentialContextAccessor>();
		accessor.Current.Returns(new CredentialContext(
			"https://blocked.internal",
			CredentialMaterial.FromAccessToken("opaque-token", "Bearer"),
			false,
			McpTransport.Http,
			true));
		ITargetUrlValidator validator = Substitute.For<ITargetUrlValidator>();
		validator.When(v => v.EnsureAllowed(Arg.Any<string>()))
			.Do(_ => throw new TargetUrlNotAllowedException("Error: target url is blocked: loopback address"));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService, accessor, validator);

		// Act
		// A rejecting validator that stops the whole resolution proves EnsureAllowed runs before the
		// container/client are built: the method is linear, so no command is produced and no settings
		// repository lookup happens once the guard throws.
		Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(new EnvironmentOptions());

		// Assert
		act.Should().Throw<EnvironmentResolutionException>(
				because: "a blocked passthrough URL is caller-actionable and must map to exit code 1, not a -1 'clio bug' (SSRF egress guard, AC-04)")
			.Which.Message.Should().Contain("loopback",
				because: "the validator's secret-free reason must be preserved verbatim on the wrapped exception");
		validator.Received(1).EnsureAllowed("https://blocked.internal");
		settingsRepository.DidNotReceive().IsEnvironmentExists(Arg.Any<string>());
		settingsRepository.DidNotReceive().FindEnvironment(Arg.Any<string>());
	}

	[Test]
	[Description("Two different access tokens on the SAME target URL produce different passthrough cache keys, so a bearer session is never crossed between tenants (does not depend on hash truncation).")]
	[Category("Unit")]
	public void BuildPassthroughCacheKey_Should_Differ_When_Tokens_Differ_On_Same_Url() {
		// Arrange
		CredentialContext contextA = new(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("tenant-a-token", "Bearer"),
			false,
			McpTransport.Http,
			true);
		CredentialContext contextB = new(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("tenant-b-token", "Bearer"),
			false,
			McpTransport.Http,
			true);

		// Act
		string keyA = ToolCommandResolver.BuildPassthroughCacheKey(contextA);
		string keyB = ToolCommandResolver.BuildPassthroughCacheKey(contextB);

		// Assert
		keyA.Should().NotBe(keyB,
			because: "same URL, different token is the norm for passthrough, so the credential discriminator must produce distinct keys — a collision would reuse another tenant's session");
	}

	[Test]
	[Description("The passthrough cache key embeds the FULL SHA-256 hex hash (64 chars), not a 64-bit truncation, to minimize the credential-crossover collision surface.")]
	[Category("Unit")]
	public void BuildPassthroughCacheKey_Should_Use_Full_Sha256_Hash() {
		// Arrange
		CredentialContext context = new(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("tenant-a-token", "Bearer"),
			false,
			McpTransport.Http,
			true);

		// Act
		string key = ToolCommandResolver.BuildPassthroughCacheKey(context);

		// Assert
		string hashSegment = key[(key.LastIndexOf(':') + 1)..];
		hashSegment.Length.Should().Be(64,
			because: "a full SHA-256 render is 64 hex chars; a truncated 16-char key would widen the credential-crossover collision surface");
	}

	[Test]
	[Description("Resolves a passthrough command from the credential context without consulting or matching any registered environment.")]
	[Category("Unit")]
	public void Resolve_Should_Not_Consult_Settings_Repository_When_Passthrough_Context_Present() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		// A same-named registered environment exists; the passthrough path must NOT use it (AC-02).
		settingsRepository.IsEnvironmentExists(Arg.Any<string>()).Returns(true);
		settingsRepository.FindEnvironment(Arg.Any<string>()).Returns(new EnvironmentSettings {
			Uri = "https://registered.creatio.com",
			Login = "Registered",
			Password = "Registered"
		});
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ICredentialContextAccessor accessor = Substitute.For<ICredentialContextAccessor>();
		accessor.Current.Returns(new CredentialContext(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("opaque-token", "Bearer"),
			false,
			McpTransport.Http,
			true));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService, accessor);

		try {
			// Act
			Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(new EnvironmentOptions());

			// Assert
			act.Should().NotThrow(
				because: "an access-token passthrough context resolves against an ephemeral bearer environment without dialing");
			settingsRepository.DidNotReceive().IsEnvironmentExists(Arg.Any<string>());
			settingsRepository.DidNotReceive().FindEnvironment(Arg.Any<string>());
			settingsBootstrapService.DidNotReceive().GetReport();
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("Rejects a cookie credential context with a caller-actionable, secret-free error rather than a deep NotSupported wiring failure.")]
	[Category("Unit")]
	public void Resolve_Should_Reject_Cookie_Passthrough_With_Caller_Actionable_Error() {
		// Arrange
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ICredentialContextAccessor accessor = Substitute.For<ICredentialContextAccessor>();
		accessor.Current.Returns(new CredentialContext(
			"https://acme.creatio.com",
			CredentialMaterial.FromCookie("BPMCSRF=super-secret-cookie-value"),
			false,
			McpTransport.Http,
			true));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService, accessor);

		// Act
		Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(new EnvironmentOptions());

		// Assert
		act.Should().Throw<EnvironmentResolutionException>(
				because: "cookie auth is a caller-actionable limitation (exit code 1), not an unexpected wiring bug")
			.Which.Message.Should().NotContain("super-secret-cookie-value",
				"because credential material must never leak into error text (FR-11)");
	}

	[Test]
	[Description("Reports the real missing piece on the passthrough path and never the misleading environment-not-found wording (FR-12).")]
	[Category("Unit")]
	public void Resolve_Should_Not_Emit_Environment_Not_Found_Wording_When_Passthrough_Auth_Missing() {
		// Arrange
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ICredentialContextAccessor accessor = Substitute.For<ICredentialContextAccessor>();
		accessor.Current.Returns(new CredentialContext(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken(string.Empty, "Bearer"),
			false,
			McpTransport.Http,
			true));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService, accessor);

		// Act
		Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(new EnvironmentOptions());

		// Assert
		EnvironmentResolutionException exception = act.Should().Throw<EnvironmentResolutionException>(
				because: "supplied url + missing auth is a caller-actionable failure that must name the real missing piece")
			.Which;
		exception.Message.Should().NotContainAny(
			["environment not found", "not found", "name is required", "environment name"],
			"because FR-12 forbids the misleading environment-not-found wording when a credential context was supplied");
		exception.Message.Should().Contain("Authentication material",
			because: "the error must name the real missing piece (auth material)");
	}

	[Test]
	[Description("Rejects a non-Bearer access-token type with a caller-actionable error instead of a deep NotSupported wiring failure.")]
	[Category("Unit")]
	public void Resolve_Should_Reject_Non_Bearer_Token_Type_With_Caller_Actionable_Error() {
		// Arrange
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		ICredentialContextAccessor accessor = Substitute.For<ICredentialContextAccessor>();
		accessor.Current.Returns(new CredentialContext(
			"https://acme.creatio.com",
			CredentialMaterial.FromAccessToken("opaque-token", "Bearer misplaced-token"),
			false,
			McpTransport.Http,
			true));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService, accessor);

		// Act
		Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(new EnvironmentOptions());

		// Assert
		EnvironmentResolutionException exception = act.Should().Throw<EnvironmentResolutionException>(
				because: "a non-Bearer token type is a caller-actionable limitation (exit code 1), not an unexpected wiring bug")
			.Which;
		exception.Message.Should().NotContain("opaque-token",
			because: "the access token must never leak into error text (FR-11)");
		exception.Message.Should().NotContain("misplaced-token",
			because: "the agent reads the message, and a program can put the token into the type by mistake");
		exception.Message.Should().Contain("'Bearer'",
			because: "the error must name the real constraint (only Bearer is supported)");
	}

	[Test]
	[Description("ResolvePair takes both services out of ONE environment snapshot: an environment repointed between the two would-be resolutions cannot pair one environment's client with another environment's URL builder.")]
	[Category("Unit")]
	public void ResolvePair_Should_Resolve_Both_Services_From_One_Environment_Snapshot() {
		// Arrange - FindEnvironment answers a DIFFERENT uri on each call, which is what a repointed
		// environment looks like to the resolver: ResolveSettingsAndKey re-reads the settings on every
		// resolution, by design (ENG-94529).
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		settingsBootstrapService.GetReport().Returns(new SettingsBootstrapReport(
			"healthy", SettingsRepository.AppSettingsFile, "dev", "dev", 1, [], [], true, true));
		settingsRepository.IsEnvironmentExists("dev").Returns(true);
		settingsRepository.FindEnvironment("dev").Returns(
			new EnvironmentSettings { Uri = "http://first.creatio", Login = "Supervisor", Password = "Supervisor" },
			new EnvironmentSettings { Uri = "http://repointed.creatio", Login = "Supervisor", Password = "Supervisor" });
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new() { Environment = "dev" };

		try {
			// Act
			(IApplicationClient _, IServiceUrlBuilder pairedUrlBuilder) =
				resolver.ResolvePair<IApplicationClient, IServiceUrlBuilder>(options);
			// The control: two separate resolutions on the SAME repointed repository, which is what the
			// keyed writes used to do. Without it, a single Received(1) would also hold for a resolver that
			// simply never re-reads the settings, and the assertion would prove nothing about pairing.
			IServiceUrlBuilder separatelyResolved = resolver.Resolve<IServiceUrlBuilder>(options);

			// Assert
			// ONE read belongs to the pair and ONE to the separate control resolution. Three reads would
			// mean the pair itself straddled two snapshots, which is the defect under test.
			settingsRepository.Received(2).FindEnvironment("dev");
			pairedUrlBuilder.Build("odata/Contact").Should().StartWith("http://first.creatio",
				because: "both services of the pair must come from the snapshot the single settings read selected");
			separatelyResolved.Build("odata/Contact").Should().StartWith("http://repointed.creatio",
				because: "a second, independent resolution re-reads the settings and lands on the repointed environment - the divergence ResolvePair exists to remove");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("Tells the caller to restart the MCP session - not to repair the file - when the bootstrap failed on a shape mismatch, because the settings file is valid.")]
	[Category("Unit")]
	public void Resolve_Should_Say_Restart_The_Session_When_Bootstrap_Reports_A_Shape_Mismatch() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		settingsBootstrapService.GetReport().Returns(new SettingsBootstrapReport(
			"broken",
			SettingsRepository.AppSettingsFile,
			null,
			null,
			0,
			[new SettingsIssue(SettingsBootstrapService.SettingsShapeMismatchCode,
				"appsettings.json is valid JSON, but this clio version (0.0.0.0) cannot bind the "
				+ "following member(s): autoupdate.clio.enabled. A newer clio has written the file. Do "
				+ "NOT edit it - restart the resident process (the MCP session) so it runs the new clio "
				+ "build, or update this one with 'clio update-cli' when there is no session to restart.")],
			[],
			true,
			false));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new() { Environment = "dev" };

		try {
			// Act
			Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(options);

			// Assert
			EnvironmentResolutionException exception = act.Should().Throw<EnvironmentResolutionException>(
					because: "an unusable bootstrap is still a caller-actionable resolution failure")
				.Which;
			exception.Message.Should().Contain("restart the resident process",
				because: "restarting the resident process is the only thing that fixes a version skew");
			exception.Message.Should().NotContain("clio settings bootstrap is broken",
				because: "the file is valid, so the broken-bootstrap sentence would be false");
			exception.Message.Should().NotContain($"Repair {SettingsRepository.AppSettingsFile}",
				because: "sending the user to repair a file that is valid JSON is the misleading advice issue #1462 reported");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}

	[Test]
	[Description("Keeps the repair-the-file wording for a genuinely unreadable settings file.")]
	[Category("Unit")]
	public void Resolve_Should_Keep_Repair_Wording_When_Settings_File_Is_Unreadable() {
		// Arrange
		System.IO.Abstractions.IFileSystem originalFileSystem = SettingsRepository.FileSystem;
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		SettingsRepository.FileSystem = fileSystem;
		ISettingsRepository settingsRepository = Substitute.For<ISettingsRepository>();
		ISettingsBootstrapService settingsBootstrapService = Substitute.For<ISettingsBootstrapService>();
		settingsBootstrapService.GetReport().Returns(new SettingsBootstrapReport(
			"broken",
			SettingsRepository.AppSettingsFile,
			null,
			null,
			0,
			[new SettingsIssue(SettingsBootstrapService.SettingsFileUnreadableCode, "appsettings.json is unreadable.")],
			[],
			true,
			false));
		ToolCommandResolver resolver = CreateResolver(settingsRepository, settingsBootstrapService);
		EnvironmentOptions options = new() { Environment = "dev" };

		try {
			// Act
			Action act = () => resolver.Resolve<CreateEntitySchemaCommand>(options);

			// Assert
			act.Should().Throw<EnvironmentResolutionException>()
				.Which.Message.Should().Contain($"Repair {SettingsRepository.AppSettingsFile}",
					because: "a damaged file is exactly the case where repairing that file IS the fix");
		}
		finally {
			SettingsRepository.FileSystem = originalFileSystem;
		}
	}
}
