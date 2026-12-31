namespace Clio.Command.McpServer;

/// <summary>
/// <see cref="ICredentialContextAccessor"/> of a container that was built for one request's credentials. The host's
/// own accessor reads the HTTP request and is absent there, so without this one a service of that container that
/// resolves a second command would be told that the request brought no credentials.
/// </summary>
/// <param name="context">The credentials the container was built from.</param>
internal sealed class RequestCredentialContextAccessor(CredentialContext context) : ICredentialContextAccessor {
	/// <inheritdoc />
	public CredentialContext Current {
		get => context;
		set {
			// No-op: the container belongs to one set of credentials for its whole life.
		}
	}
}
