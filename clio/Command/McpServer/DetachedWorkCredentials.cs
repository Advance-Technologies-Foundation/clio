using System;
using System.Threading;
using System.Threading.Tasks;

namespace Clio.Command.McpServer;

/// <summary>
/// The credentials of a call, and a copy of them for work that may go on after the call was answered.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CallCredentials"/> gives them to the call and drops them with its answer. So
/// <see cref="Tools.McpProgressHeartbeat"/> takes a copy before it starts work that may outlive the call, and the work
/// reads this copy from its first step on.
/// </para>
/// <para>
/// The copy belongs to one piece of work and lives as long as it: only the asynchronous flow of that work finds it, and
/// it is dropped when the work ends or its call is cancelled, whichever comes first. It is kept in memory only.
/// </para>
/// </remarks>
internal sealed class DetachedWorkCredentials {

	private static readonly AsyncLocal<DetachedWorkCredentials> CurrentWork = new();

	private readonly bool _wereGiven;
	private volatile CredentialContext _context;

	/// <summary>Keeps the credentials of a request.</summary>
	/// <param name="context">The credentials, or <see langword="null"/> when the request brought none.</param>
	internal DetachedWorkCredentials(CredentialContext context) {
		_context = context;
		_wereGiven = context is not null;
	}

	/// <summary>
	/// The credentials of the call or the work this flow belongs to, or <see langword="null"/> when it belongs to
	/// neither.
	/// </summary>
	internal static DetachedWorkCredentials OfCurrentWork => CurrentWork.Value;

	/// <summary>
	/// Takes the credentials of the current call for work that may outlive it. Call it before the call is answered.
	/// </summary>
	/// <returns>A copy of its own for that work; empty when the call brought no credentials.</returns>
	internal static DetachedWorkCredentials TakeForDetachedWork() => new(OfCurrentWork?.Context);

	/// <summary>What the request brought; <see langword="null"/> when it brought none.</summary>
	/// <exception cref="OperationCanceledException">
	/// The credentials were dropped. <see langword="null"/> would say that there never were any, and the rest of the
	/// work could then go to an environment registered on this host.
	/// </exception>
	internal CredentialContext Context => _context ?? (_wereGiven
		? throw new OperationCanceledException(
			"The call that brought the credentials was cancelled or its work has ended, so nothing more is done with them.")
		: null);

	/// <summary>Runs the work with these credentials and drops them when it ends.</summary>
	/// <typeparam name="TResult">The result of the work.</typeparam>
	/// <param name="work">The work.</param>
	/// <returns>What <paramref name="work"/> returned.</returns>
	internal TResult Run<TResult>(Func<TResult> work) {
		DetachedWorkCredentials outer = CurrentWork.Value;
		CurrentWork.Value = this;
		try {
			return work();
		}
		finally {
			CurrentWork.Value = outer;
			// What the work left running still holds this object, so it is emptied and not only let go.
			Drop();
		}
	}

	/// <summary>Runs a call with these credentials and drops them when it is answered.</summary>
	/// <typeparam name="TResult">The answer of the call.</typeparam>
	/// <param name="call">The call.</param>
	/// <returns>What <paramref name="call"/> returned.</returns>
	internal async ValueTask<TResult> RunAsync<TResult>(Func<ValueTask<TResult>> call) {
		// Set inside an asynchronous method, so the flow that called it does not see the change.
		CurrentWork.Value = this;
		try {
			return await call().ConfigureAwait(false);
		}
		finally {
			// What the call left running still holds this object, so it is emptied and not only let go.
			Drop();
		}
	}

	/// <summary>Drops the credentials: from here on nobody can read them.</summary>
	internal void Drop() => _context = null;
}
