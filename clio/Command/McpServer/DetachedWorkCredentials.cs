using System;
using System.Threading;

namespace Clio.Command.McpServer;

/// <summary>
/// The credentials of a request, kept for work that may go on after the request was answered.
/// </summary>
/// <remarks>
/// <para>
/// The web server ends a request with its answer: the <c>HttpContext</c> that holds the credentials is emptied, and
/// the next request may get it. So <see cref="Tools.McpProgressHeartbeat"/> takes the credentials before it starts such
/// work, and the work reads this copy instead of the request, from its first step on.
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
	/// The credentials of the work this flow belongs to, or <see langword="null"/> when the flow belongs to a request
	/// or to nothing of the kind.
	/// </summary>
	internal static DetachedWorkCredentials OfCurrentWork => CurrentWork.Value;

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

	/// <summary>Drops the credentials: from here on nobody can read them.</summary>
	internal void Drop() => _context = null;
}
