namespace Clio.Command.McpServer;

/// <summary>
/// Null-object <see cref="ICredentialContextAccessor"/> registered as the shared default in
/// <c>BindingsModule.RegisterInto</c> so the credential-passthrough resolver's constructor
/// dependency is always satisfiable — including in the CLI and the per-environment
/// ephemeral containers, which serve no calls. Each host registers its own accessor after the shared
/// registration (<see cref="CredentialContextAccessor"/> for HTTP, <see cref="CallCredentialContextAccessor"/>
/// for stdio), so last-registration-wins gives the real accessor
/// in a host and this null object everywhere else. Its <see cref="Current"/> getter always returns
/// <see langword="null"/>, which the resolver reads as "no passthrough request" (existing path).
/// </summary>
internal sealed class NullCredentialContextAccessor : ICredentialContextAccessor
{
	/// <inheritdoc />
	public CredentialContext Current {
		get => null;
		set {
			// No-op: there is no per-request store outside a host.
		}
	}
}
