using System;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer;

/// <summary>
/// The credentials a stdio call brings in its <c>_meta</c>. The program that started clio adds them to the request, so
/// they stand neither in clio's settings nor among the arguments the agent writes.
/// </summary>
/// <remarks>
/// A call that runs in a worker process brings them there the same way: the relay passes <c>_meta</c> on untouched, over
/// the standard input of the worker. See <c>spec/adr/adr-mcp-stdio-call-credentials.md</c>.
/// </remarks>
internal static class CallCredentials {

	/// <summary>The <c>_meta</c> member; its value has the format of <c>X-Integration-Credentials</c>.</summary>
	internal const string MetaKey = "com.creatio.clio/credentials";

	/// <summary>
	/// Takes the credentials of a call before anything else looks at it, and drops them once the call is answered.
	/// </summary>
	/// <param name="next">The rest of the pipeline.</param>
	/// <returns>The wrapped handler.</returns>
	internal static McpRequestHandler<CallToolRequestParams, CallToolResult> Capture(
		McpRequestHandler<CallToolRequestParams, CallToolResult> next) => (request, cancellationToken) => {
		if (request.Params?.Meta is not { } meta || !meta.TryGetPropertyValue(MetaKey, out JsonNode value)) {
			return next(request, cancellationToken);
		}
		if (!TryRead(request.Services, value, out CredentialContext credentials, out string error)) {
			// Never goes on without them: the call could then work on an environment registered on this computer.
			return new(new CallToolResult {
				IsError = true,
				Content = [new TextContentBlock { Text = $"The credentials in '{MetaKey}' of the call cannot be used: {error}. Nothing ran." }]
			});
		}
		return new DetachedWorkCredentials(credentials).RunAsync(() => next(request, cancellationToken));
	};

	private static bool TryRead(IServiceProvider services, JsonNode value, out CredentialContext credentials,
		out string error) {
		credentials = null;
		if (value is not JsonValue text || !text.TryGetValue(out string payload)) {
			error = "the value is not a string";
			return false;
		}
		if (!services.GetRequiredService<ICredentialHeaderParser>()
			.TryParse(payload, out CredentialParseResult parsed, out error)) {
			return false;
		}
		credentials = new CredentialContext(parsed.Url, parsed.Auth, parsed.IsNetCore, McpTransport.Stdio,
			PassthroughModeEnabled: true);
		return true;
	}
}

/// <summary>
/// <see cref="ICredentialContextAccessor"/> of the stdio host, where only the call itself brings credentials.
/// </summary>
internal sealed class CallCredentialContextAccessor : ICredentialContextAccessor {
	/// <inheritdoc />
	public CredentialContext Current {
		get => DetachedWorkCredentials.OfCurrentWork?.Context;
		set {
			// No-op: CallCredentials.Capture gives them to the whole call at once.
		}
	}
}
