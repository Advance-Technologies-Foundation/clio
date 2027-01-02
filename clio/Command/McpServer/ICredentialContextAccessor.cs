namespace Clio.Command.McpServer;

/// <summary>
/// Gives access to the <see cref="CredentialContext"/> of the current call. Each call reads its own on an independent
/// async flow, from the <c>_meta</c> it came with (<see cref="CallCredentialContextAccessor"/>).
/// </summary>
public interface ICredentialContextAccessor
{
	/// <summary>
	/// Gets the credentials of the current call, or <see langword="null"/> when it brought none. Work that goes on after
	/// its call was answered reads the credentials of that call until it ends; see <see cref="DetachedWorkCredentials"/>.
	/// </summary>
	CredentialContext Current { get; }
}
