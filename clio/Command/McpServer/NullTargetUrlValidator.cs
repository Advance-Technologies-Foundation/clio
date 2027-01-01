namespace Clio.Command.McpServer;

/// <summary>
/// Null-object <see cref="ITargetUrlValidator"/> registered as the shared default in
/// <c>BindingsModule.RegisterInto</c> so the credential-passthrough resolver's constructor
/// dependency is always satisfiable — including in the stdio host and the per-environment
/// ephemeral containers, where the real <see cref="TargetUrlValidator"/> (built at HTTP Run
/// time from the bound host + <c>--allowed-base-urls</c> policy) is deliberately absent. The
/// HTTP host registers the real validator after the shared registration, so last-registration-wins
/// gives the real validator in HTTP and this null object everywhere else. In the stdio host a call
/// with credentials of its own reaches it, and any address is right there: whoever starts clio over
/// stdio runs it as themselves and could register the same site.
/// </summary>
internal sealed class NullTargetUrlValidator : ITargetUrlValidator
{
	/// <inheritdoc />
	public void EnsureAllowed(string url) {
		// No-op: the egress guard belongs to the HTTP host, which registers TargetUrlValidator.
	}
}
