namespace Clio.Command.McpServer;

/// <summary>
/// Null-object <see cref="ICredentialContextAccessor"/> registered as the shared default in
/// <c>BindingsModule.RegisterInto</c> so the credential-passthrough resolver's constructor
/// dependency is always satisfiable — including in the CLI and the per-environment
/// ephemeral containers, which serve no calls. The MCP host registers <see cref="CallCredentialContextAccessor"/>
/// after the shared registration, so last-registration-wins gives the real accessor in the host and this null object
/// everywhere else. <see cref="Current"/> is always <see langword="null"/>, which the resolver reads as
/// "no passthrough request" (existing path).
/// </summary>
internal sealed class NullCredentialContextAccessor : ICredentialContextAccessor
{
	/// <inheritdoc />
	public CredentialContext Current => null;
}
