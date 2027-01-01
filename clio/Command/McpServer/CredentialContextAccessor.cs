using Microsoft.AspNetCore.Http;

namespace Clio.Command.McpServer;

/// <summary>
/// Provides per-request access to the current <see cref="CredentialContext"/>.
/// Each call reads its own context on an independent async flow: over HTTP it comes from a request header
/// (<see cref="CredentialContextAccessor"/>), over stdio from the <c>_meta</c> of the call
/// (<see cref="CallCredentialContextAccessor"/>). Returns <see langword="null"/> when the call brought no credentials.
/// </summary>
public interface ICredentialContextAccessor
{
	/// <summary>
	/// Gets or sets the credential context for the current request. The getter
	/// returns <see langword="null"/> when the request brought no credentials; the setter is a no-op
	/// without an active <c>HttpContext</c>. Work that goes on after its request was answered
	/// reads the credentials of that request until it ends; see <see cref="DetachedWorkCredentials"/>.
	/// </summary>
	CredentialContext Current { get; set; }
}

/// <summary>
/// Default <see cref="ICredentialContextAccessor"/> that stores the context in
/// <see cref="HttpContext.Items"/> under a stable key.
/// </summary>
public sealed class CredentialContextAccessor : ICredentialContextAccessor
{
	internal const string ItemsKey = "clio.mcp.credential-context";

	// HttpContextAccessor has no state of its own: every instance reads the HttpContext of the current flow.
	private static readonly HttpContextAccessor CurrentRequest = new();

	private readonly IHttpContextAccessor _httpContextAccessor;

	/// <summary>
	/// Initializes a new instance of the <see cref="CredentialContextAccessor"/> class.
	/// </summary>
	/// <param name="httpContextAccessor">Accessor for the ambient <c>HttpContext</c>.</param>
	public CredentialContextAccessor(IHttpContextAccessor httpContextAccessor) {
		_httpContextAccessor = httpContextAccessor;
	}

	/// <summary>
	/// Takes the credentials of the current request for work that may outlive it. Call it before the request is
	/// answered.
	/// </summary>
	/// <returns>A copy of its own for that work; empty when the request brought no credentials.</returns>
	internal static DetachedWorkCredentials TakeForDetachedWork() => new(Read(CurrentRequest));

	/// <inheritdoc />
	public CredentialContext Current {
		get => Read(_httpContextAccessor);
		set {
			HttpContext httpContext = _httpContextAccessor.HttpContext;
			if (httpContext is null) {
				return;
			}
			httpContext.Items[ItemsKey] = value;
		}
	}

	private static CredentialContext Read(IHttpContextAccessor request) {
		if (DetachedWorkCredentials.OfCurrentWork is { } work) {
			// Never the HttpContext: it may serve the next request by now.
			return work.Context;
		}
		return request.HttpContext is { } httpContext && httpContext.Items.TryGetValue(ItemsKey, out object value)
			? value as CredentialContext
			: null;
	}
}
