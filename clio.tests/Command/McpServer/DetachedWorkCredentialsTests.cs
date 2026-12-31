using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The credentials a request brings, read by work that goes on after the request was answered at its response deadline.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class DetachedWorkCredentialsTests {

	private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(50);
	private static readonly TimeSpan NoDeadline = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	private readonly HttpContextAccessor _request = new();
	private CredentialContextAccessor _credentials;

	[SetUp]
	public void SetUp() => _credentials = new CredentialContextAccessor(_request);

	[Test]
	[Description("Work that outlives its answer keeps the credentials of its own request, also while another person's work and a third request run.")]
	public async Task Current_ShouldStayTheRequestsOwn_WhenTheWorkOutlivesTheAnswer() {
		// Arrange
		using ManualResetEventSlim everybodyIsAnswered = new();
		CredentialContext ReadLate() {
			everybodyIsAnswered.Wait(Patience);
			return _credentials.Current;
		}

		// Act
		Task<CredentialContext> first = await AnswerAtTheDeadlineAsync(CredentialsOf("first"), ReadLate);
		Task<CredentialContext> second = await AnswerAtTheDeadlineAsync(CredentialsOf("second"), ReadLate);
		Receive(new DefaultHttpContext(), CredentialsOf("third"));
		everybodyIsAnswered.Set();

		// Assert
		(await first).Should().Be(CredentialsOf("first"), because: "the later steps have to be signed in as the person who asked for them");
		(await second).Should().Be(CredentialsOf("second"), because: "two people's work runs at once, each with its own credentials");
		_credentials.Current.Should().Be(CredentialsOf("third"), because: "a request is not changed by work that others left running");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("The web server gives the HttpContext of a finished request to the next one, so work that outlives its request does not look there: it would find the next person's credentials.")]
	public async Task Current_ShouldNotBeTheNextRequests_WhenTheHttpContextIsUsedAgain(bool broughtCredentials) {
		// Arrange
		using ManualResetEventSlim contextIsUsedAgain = new();
		CredentialContext own = broughtCredentials ? CredentialsOf("first") : null;
		DefaultHttpContext context = new();
		Receive(context, own);

		// Act
		Task<CredentialContext> late = await RunAsync(() => {
			contextIsUsedAgain.Wait(Patience);
			return _credentials.Current;
		}, Deadline);
		context.Items = new Dictionary<object, object>();
		_credentials.Current = CredentialsOf("next");
		contextIsUsedAgain.Set();

		// Assert
		(await late).Should().Be(own, because: "work never acts for a person who did not ask for it");
	}

	[Test]
	[Description("The credentials are dropped with the end of the work: what the work itself left running cannot read them, though the request is still open.")]
	public async Task Current_ShouldBeGone_WhenTheWorkHasEnded() {
		// Arrange
		Receive(new DefaultHttpContext(), CredentialsOf("first"));
		CredentialContext atFirst = null;
		using ManualResetEventSlim hasRead = new();
		Task<bool> leftover = null;

		// Act
		await await RunAsync(() => {
			leftover = Task.Run(() => {
				atFirst = _credentials.Current;
				hasRead.Set();
				return SpinWait.SpinUntil(IsGone, Patience);
			});
			return hasRead.Wait(Patience);
		}, NoDeadline);

		// Assert
		(await leftover).Should().BeTrue(because: "nothing keeps the credentials once the work they were given for has ended");
		atFirst.Should().Be(CredentialsOf("first"), because: "what the work starts belongs to it while it runs");
	}

	[Test]
	[Description("A cancelled call takes the credentials away from its work, and reading them says so instead of looking like a request without credentials.")]
	public async Task Current_ShouldRefuse_WhenTheCallWasCancelled() {
		// Arrange
		Receive(new DefaultHttpContext(), CredentialsOf("first"));
		using CancellationTokenSource caller = new();
		using ManualResetEventSlim isCancelled = new();
		using ManualResetEventSlim started = new();
		TaskCompletionSource<CredentialContext> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Task<int> call = McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(server: null, progressToken: null, "late",
			() => Report(late, () => {
				started.Set();
				isCancelled.Wait(Patience);
				return _credentials.Current;
			}), NoDeadline, caller.Token);
		started.Wait(Patience);

		// Act
		await caller.CancelAsync();
		await call.Invoking(cancelled => cancelled).Should().ThrowAsync<OperationCanceledException>(because: "nobody waits for the answer any more");
		isCancelled.Set();

		// Assert
		await late.Task.Invoking(read => read).Should().ThrowAsync<OperationCanceledException>(
			because: "with 'no credentials' the rest of the work could go to an environment registered on this host");
	}

	private static CredentialContext CredentialsOf(string user) => new("https://site.example",
		CredentialMaterial.FromLoginPassword(user, "password"), true, McpTransport.Http, PassthroughModeEnabled: true);

	private void Receive(HttpContext context, CredentialContext credentials) {
		_request.HttpContext = context;
		_credentials.Current = credentials;
	}

	// A request from its start to its end, in a flow of its own as the web server runs it.
	private Task<Task<T>> AnswerAtTheDeadlineAsync<T>(CredentialContext credentials, Func<T> work) => Task.Run(async () => {
		Receive(new DefaultHttpContext(), credentials);
		Task<T> late = await RunAsync(work, Deadline);
		_request.HttpContext = null;
		return late;
	});

	private static async Task<Task<T>> RunAsync<T>(Func<T> work, TimeSpan deadline) {
		TaskCompletionSource<T> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
		try {
			await McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(server: null, progressToken: null, "late",
				() => Report(result, work), deadline);
		}
		catch (McpResponseDeadlineExceededException) {
			// The answer of a tool that goes on working.
		}
		return result.Task;
	}

	private static int Report<T>(TaskCompletionSource<T> result, Func<T> work) {
		try {
			result.SetResult(work());
		}
		catch (Exception exception) {
			result.SetException(exception);
		}
		return 0;
	}

	private bool IsGone() {
		try {
			return _credentials.Current is null;
		}
		catch (OperationCanceledException) {
			return true;
		}
	}
}
