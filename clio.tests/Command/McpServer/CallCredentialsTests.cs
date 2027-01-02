using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The credentials a stdio call brings in its <c>_meta</c>, from the moment it comes until it is answered. What the tools
/// do with them is in <see cref="PassthroughSiteReachTests"/>.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class CallCredentialsTests {

	private const string Password = "call-password";

	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	private readonly CallCredentialContextAccessor _credentials = new();
	private ServiceProvider _services;

	[OneTimeSetUp]
	public void CreateServices() => _services = new ServiceCollection()
		.AddSingleton<ICredentialHeaderParser, CredentialHeaderParser>()
		.BuildServiceProvider();

	[OneTimeTearDown]
	public void DisposeServices() => _services.Dispose();

	[Test]
	[Description("A call with credentials in its _meta runs with them: the site, the user and the kind of the site are the ones the program sent.")]
	public async Task Capture_ShouldGiveTheCallItsCredentials_WhenTheMetaBringsThem() {
		// Arrange
		CredentialContext seen = null;

		// Act
		CallToolResult answer = await CallAsync(MetaOf("https://site.example", "author"), () => seen = _credentials.Current);

		// Assert
		answer.IsError.Should().NotBe(true, because: "the credentials are in order");
		seen.Should().Be(new CredentialContext("https://site.example", CredentialMaterial.FromLoginPassword("author", Password),
			true, McpTransport.Stdio, PassthroughModeEnabled: true), because: "the tool signs in with what the call brought");
	}

	[Test]
	[Description("An access token and a site on .NET Framework arrive as they were sent: the kind of the site decides whether its services are under /0/.")]
	public async Task Capture_ShouldGiveTheCallItsToken_WhenTheSiteIsOnNetFramework() {
		// Arrange
		CredentialContext seen = null;
		JsonObject meta = MetaOf(new { url = "https://site.example", accessToken = "call-token", accessTokenType = "Bearer", isNetCore = false });

		// Act
		CallToolResult answer = await CallAsync(meta, () => seen = _credentials.Current);

		// Assert
		answer.IsError.Should().NotBe(true, because: "the credentials are in order");
		seen.Should().Be(new CredentialContext("https://site.example", CredentialMaterial.FromAccessToken("call-token", "Bearer"),
			false, McpTransport.Stdio, PassthroughModeEnabled: true), because: "a call with another kind of site or sign-in would go to the wrong address or as nobody");
	}

	[TestCase(null)]
	[TestCase("""{"progressToken":"1"}""")]
	[Description("A call without the field runs as it always did, with no credentials of its own.")]
	public async Task Capture_ShouldLeaveTheCallAlone_WhenTheMetaBringsNoCredentials(string meta) {
		// Arrange
		bool ran = false;
		CredentialContext seen = null;

		// Act
		await CallAsync(meta is null ? null : JsonNode.Parse(meta)!.AsObject(), () => {
			ran = true;
			seen = _credentials.Current;
		});

		// Assert
		ran.Should().BeTrue(because: "nothing is asked of a call that brings no credentials");
		seen.Should().BeNull(because: "such a call works with a registered environment");
	}

	[TestCase("null", "the value is not a string")]
	[TestCase("""{"url":"https://site.example","login":"author","password":"call-password","isNetCore":true}""", "the value is not a string")]
	[TestCase("\"\"", "credentials are empty")]
	[TestCase("\"call-password\"", "credentials are not valid base64")]
	[TestCase("\"Y2FsbC1wYXNzd29yZA==\"", "credentials are not valid JSON")]
	[Description("A call whose credentials cannot be read is refused before anything runs: without them it could work on an environment registered on this computer. The refusal says what is wrong and repeats nothing of the value.")]
	public async Task Capture_ShouldRefuseTheCall_WhenTheCredentialsCannotBeRead(string value, string reason) {
		// Arrange
		bool ran = false;
		JsonObject meta = new() { [CallCredentials.MetaKey] = JsonNode.Parse(value) };

		// Act
		CallToolResult answer = await CallAsync(meta, () => ran = true);

		// Assert
		ran.Should().BeFalse(because: "a call never goes on without the credentials it was sent with");
		answer.IsError.Should().BeTrue(because: "the program has to see that the call failed");
		string text = answer.Content.OfType<TextContentBlock>().Single().Text;
		text.Should().Contain(CallCredentials.MetaKey, because: "the program has to learn which field is wrong")
			.And.Contain(reason, because: "the program has to learn what is wrong with it")
			.And.NotContain(Password, because: "the answer goes to the agent, which must not see the credentials");
	}

	[Test]
	[Description("Calls that run at the same time keep their own credentials, and a call without any does not see those of its neighbours.")]
	public async Task Capture_ShouldKeepCallsApart_WhenTheyRunAtTheSameTime() {
		// Arrange
		string[] users = ["first", "second", null];
		using Barrier allRun = new(users.Length);

		// Act
		string[] seen = await Task.WhenAll(users.Select(user => Task.Run(async () => {
			string own = "(did not run)";
			await CallAsync(user is null ? null : MetaOf("https://site.example", user), () => {
				allRun.SignalAndWait(Patience);
				own = _credentials.Current?.Auth.Login;
			});
			return own;
		})));

		// Assert
		seen.Should().Equal(users, because: "each call acts only for the person it came from");
	}

	[Test]
	[Description("The credentials go with the answer: the flow of the caller does not have them, and what the call left running is told so instead of finding no credentials.")]
	public async Task Capture_ShouldDropTheCredentials_WhenTheCallIsAnswered() {
		// Arrange
		using ManualResetEventSlim isAnswered = new();
		Task<CredentialContext> late = null;

		// Act
		await CallAsync(MetaOf("https://site.example", "author"), () => {
			late = Task.Run(() => {
				isAnswered.Wait(Patience);
				return _credentials.Current;
			});
		});
		CredentialContext afterwards = _credentials.Current;
		isAnswered.Set();

		// Assert
		afterwards.Should().BeNull(because: "the next call starts with nothing");
		await late.Invoking(read => read).Should().ThrowAsync<OperationCanceledException>(
			because: "with 'no credentials' the rest of the work could go to an environment registered on this computer");
	}

	[Test]
	[Description("A tool that answers at its response deadline and goes on working keeps the credentials of its call until the work ends.")]
	public async Task Capture_ShouldLeaveTheCredentialsToTheWork_WhenItOutlivesTheAnswer() {
		// Arrange
		using ManualResetEventSlim isAnswered = new();
		TaskCompletionSource<CredentialContext> late = new(TaskCreationOptions.RunContinuationsAsynchronously);

		// Act
		await CallAsync(MetaOf("https://site.example", "author"), () =>
			McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(server: null, progressToken: null, "late", () => {
				isAnswered.Wait(Patience);
				late.SetResult(_credentials.Current);
				return 0;
			}, TimeSpan.FromMilliseconds(50)).Invoking(work => work).Should().ThrowAsync<McpResponseDeadlineExceededException>(
				because: "the work is still waiting when the deadline comes"));
		isAnswered.Set();

		// Assert
		(await late.Task.WaitAsync(Patience)).Auth.Login.Should().Be("author", because: "the later steps are signed in as the person who asked for them");
	}

	// Not async: an async method would give the caller its own flow back and hide credentials that leak into it.
	private Task<CallToolResult> CallAsync(JsonObject meta, Func<Task> work) {
		RequestContext<CallToolRequestParams> request = McpRequestContextTestFactory.CreateCallToolContext("any");
		request.Services = _services;
		request.Params.Meta = meta;
		return CallCredentials.Capture(async (_, _) => {
			await work();
			return new CallToolResult();
		})(request, CancellationToken.None).AsTask();
	}

	private Task<CallToolResult> CallAsync(JsonObject meta, Action work) => CallAsync(meta, () => {
		work();
		return Task.CompletedTask;
	});

	private static JsonObject MetaOf(string url, string login) => MetaOf(new { url, login, password = Password, isNetCore = true });

	private static JsonObject MetaOf(object credentials) => new() {
		[CallCredentials.MetaKey] = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(credentials)))
	};
}
