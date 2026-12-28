using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Clio.Mcp.E2E.Support.Creatio;

/// <summary>
/// Loopback fake of the Creatio surface the OData check needs: forms-auth login and one fixed answer, by default an
/// OData collection, for any entity read. Every other request answers 404.
/// </summary>
internal sealed class FakeCreatioODataStub : IAsyncDisposable {
	private const string SessionCookie = ".ASPXAUTH=stub-session";

	private readonly CancellationTokenSource _cancellationTokenSource = new();
	private readonly HttpListener _listener;
	private readonly Task _listenerLoop;

	private readonly HttpStatusCode _odataStatus;
	private readonly string _odataBody;
	private readonly bool _acceptLogin;

	private FakeCreatioODataStub(HttpListener listener, string applicationUri, HttpStatusCode odataStatus,
		string odataBody, bool acceptLogin) {
		_acceptLogin = acceptLogin;
		_listener = listener;
		_odataStatus = odataStatus;
		_odataBody = odataBody;
		ApplicationUri = applicationUri;
		_listenerLoop = Task.Run(ListenAsync);
	}

	public string ApplicationUri { get; }

	/// <summary>The path and query of every OData read, in order.</summary>
	public ConcurrentQueue<string> ProbeQueries { get; } = new();

	/// <summary>Starts the fake on a free loopback port.</summary>
	/// <param name="odataStatus">The status of every OData read.</param>
	/// <param name="odataBody">The body of every OData read; by default an empty collection.</param>
	/// <param name="acceptLogin">Whether the forms login succeeds; otherwise it answers that the credentials are wrong.</param>
	public static FakeCreatioODataStub Start(HttpStatusCode odataStatus = HttpStatusCode.OK,
		string odataBody = "{\"@odata.context\":\"stub\",\"value\":[]}", bool acceptLogin = true) {
		for (int attempt = 0; attempt < 5; attempt++) {
			int port = Random.Shared.Next(20_000, 60_000);
			HttpListener listener = new();
			listener.Prefixes.Add($"http://127.0.0.1:{port}/");
			try {
				listener.Start();
				return new FakeCreatioODataStub(listener, $"http://127.0.0.1:{port}", odataStatus, odataBody,
					acceptLogin);
			}
			catch (HttpListenerException) {
				listener.Close();
			}
		}
		throw new InvalidOperationException("Unable to start the Creatio OData loopback fake.");
	}

	public async ValueTask DisposeAsync() {
		await _cancellationTokenSource.CancelAsync();
		_listener.Stop();
		try {
			await _listenerLoop.ConfigureAwait(false);
		}
		catch (OperationCanceledException) {
			// Expected when the test stops the listener.
		}
		finally {
			_listener.Close();
			_cancellationTokenSource.Dispose();
		}
	}

	private async Task ListenAsync() {
		while (!_cancellationTokenSource.IsCancellationRequested) {
			HttpListenerContext context;
			try {
				context = await _listener.GetContextAsync()
					.WaitAsync(_cancellationTokenSource.Token)
					.ConfigureAwait(false);
			}
			catch (OperationCanceledException) {
				return;
			}
			catch (HttpListenerException) when (_cancellationTokenSource.IsCancellationRequested) {
				return;
			}
			catch (ObjectDisposedException) when (_cancellationTokenSource.IsCancellationRequested) {
				return;
			}
			try {
				await RespondAsync(context).ConfigureAwait(false);
			}
			catch (HttpListenerException) {
				// The client closed the connection; the next request is still served.
			}
			catch (IOException) {
				// The same, reported by the response stream.
			}
		}
	}

	private async Task RespondAsync(HttpListenerContext context) {
		string path = context.Request.Url?.AbsolutePath ?? string.Empty;
		byte[] bytes;
		if (path.EndsWith("/ServiceModel/AuthService.svc/Login", StringComparison.Ordinal)) {
			if (_acceptLogin) {
				context.Response.Headers.Add("Set-Cookie", SessionCookie + "; path=/; HttpOnly; SameSite=Lax");
			}
			context.Response.ContentType = "application/json";
			bytes = Encoding.UTF8.GetBytes(_acceptLogin ? "{\"Code\":0}" : "{\"Code\":1,\"Message\":\"Invalid user name or password\"}");
		}
		else if (context.Request.HttpMethod == "GET" && (path.StartsWith("/odata/", StringComparison.Ordinal)
				|| path.StartsWith("/0/odata/", StringComparison.Ordinal))) {
			ProbeQueries.Enqueue(Uri.UnescapeDataString(context.Request.Url!.PathAndQuery));
			context.Response.StatusCode = (int)_odataStatus;
			context.Response.ContentType = _odataBody.StartsWith('<') ? "text/html" : "application/json";
			bytes = Encoding.UTF8.GetBytes(_odataBody);
		}
		else {
			context.Response.StatusCode = (int)HttpStatusCode.NotFound;
			context.Response.ContentType = "text/plain";
			bytes = Encoding.UTF8.GetBytes("Not Found");
		}
		context.Response.ContentLength64 = bytes.Length;
		await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
		context.Response.Close();
	}
}
