namespace Clio.Command.McpServer;

/// <summary>
/// <see cref="ICredentialContextAccessor"/> of a container that was built for one call's credentials. The host's
/// own accessor is absent there, so without this one a service of that container that resolves a second command would
/// be told that the call brought no credentials.
/// </summary>
/// <param name="context">The credentials the container was built from.</param>
internal sealed class RequestCredentialContextAccessor(CredentialContext context) : ICredentialContextAccessor {
	/// <inheritdoc />
	public CredentialContext Current => context;
}
