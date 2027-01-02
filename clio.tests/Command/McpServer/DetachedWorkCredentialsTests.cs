using System;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The credentials of a call, read by work that goes on after the call was answered at its response deadline.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class DetachedWorkCredentialsTests {

	private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(50);
	private static readonly TimeSpan NoDeadline = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	private readonly CallCredentialContextAccessor _credentials = new();

	[Test]
	[Description("Work that outlives its answer keeps the credentials of its own call, also while another person's work and a third call run.")]
	public async Task Current_ShouldStayTheCallsOwn_WhenTheWorkOutlivesTheAnswer() {
		// Arrange
		using ManualResetEventSlim everybodyIsAnswered = new();
		CredentialContext ReadLate() {
			everybodyIsAnswered.Wait(Patience);
			return _credentials.Current;
		}

		// Act
		Task<CredentialContext> first = await CallAsync("first", () => RunAsync(ReadLate, Deadline));
		Task<CredentialContext> second = await CallAsync("second", () => RunAsync(ReadLate, Deadline));
		CredentialContext third = await CallAsync("third", async () => {
			everybodyIsAnswered.Set();
			await Task.WhenAll(first, second);
			return _credentials.Current;
		});

		// Assert
		(await first).Should().Be(CredentialsOf("first"), because: "the later steps have to be signed in as the person who asked for them");
		(await second).Should().Be(CredentialsOf("second"), because: "two people's work runs at once, each with its own credentials");
		third.Should().Be(CredentialsOf("third"), because: "a call is not changed by work that others left running");
	}

	[Test]
	[Description("Work of a call without credentials reads that there are none also after the answer, and gets no error as if they had been taken away.")]
	public async Task Current_ShouldStayEmpty_WhenTheCallBroughtNoCredentials() {
		// Arrange
		using ManualResetEventSlim isAnswered = new();

		// Act
		Task<CredentialContext> work = await new DetachedWorkCredentials(null).RunAsync(() => new ValueTask<Task<CredentialContext>>(
			RunAsync(() => {
				isAnswered.Wait(Patience);
				return _credentials.Current;
			}, Deadline)));
		isAnswered.Set();

		// Assert
		(await work).Should().BeNull(because: "such a call works with a registered environment, also in its later steps");
	}

	[Test]
	[Description("The credentials are dropped with the end of the work: what the work itself left running cannot read them, though the call is still open.")]
	public async Task Current_ShouldBeGone_WhenTheWorkHasEnded() {
		// Arrange
		CredentialContext atFirst = null;
		using ManualResetEventSlim hasRead = new();
		Task<bool> leftover = null;

		// Act
		bool isGone = await CallAsync("first", async () => {
			await await RunAsync(() => {
				leftover = Task.Run(() => {
					atFirst = _credentials.Current;
					hasRead.Set();
					return SpinWait.SpinUntil(IsGone, Patience);
				});
				return hasRead.Wait(Patience);
			}, NoDeadline);
			return await leftover;
		});

		// Assert
		isGone.Should().BeTrue(because: "nothing keeps the credentials once the work they were given for has ended");
		atFirst.Should().Be(CredentialsOf("first"), because: "what the work starts belongs to it while it runs");
	}

	[Test]
	[Description("A cancelled call takes the credentials away from its work, and reading them says so instead of looking like a call without credentials.")]
	public async Task Current_ShouldRefuse_WhenTheCallWasCancelled() {
		// Arrange
		using CancellationTokenSource caller = new();
		using ManualResetEventSlim isCancelled = new();
		using ManualResetEventSlim started = new();
		TaskCompletionSource<CredentialContext> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Task<int> call = CallAsync("first", () => McpProgressHeartbeat.RunWithProgressAndDeadlineAsync(server: null, progressToken: null, "late",
			() => Report(late, () => {
				started.Set();
				isCancelled.Wait(Patience);
				return _credentials.Current;
			}), NoDeadline, caller.Token)).AsTask();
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
		CredentialMaterial.FromLoginPassword(user, "password"), true);

	// A call from its start to its answer, as the host runs it.
	private static ValueTask<T> CallAsync<T>(string user, Func<Task<T>> call) =>
		new DetachedWorkCredentials(CredentialsOf(user)).RunAsync(() => new ValueTask<T>(call()));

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
