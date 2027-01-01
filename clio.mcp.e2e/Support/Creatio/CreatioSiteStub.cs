using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Clio.Mcp.E2E.Support.Creatio;

/// <summary>One request a <see cref="CreatioSiteStub"/> answered.</summary>
/// <param name="User">Who the request was signed in as, or <see langword="null"/> when it carried no session.</param>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The requested path with its query.</param>
/// <param name="Table">The table a data query reads or writes, or <see langword="null"/> for any other request.</param>
internal sealed record CreatioSiteRequest(string? User, string Method, string Path, string? Table = null) {

	/// <inheritdoc />
	public override string ToString() => $"{Method} {Path} {Table} as {User ?? "nobody"}";
}

/// <summary>
/// In-process stand-in for a Creatio site on a loopback port. It signs in anyone, answers an OData read with a row that
/// names the reader and every other call with an empty success, and remembers who called what, so a test can tell which
/// of several sites a call reached and under whose identity. Its version and its installed packages meet every
/// requirement of a tool, and it has an editable package <c>UsrProbe</c>, so a tool goes on to its own work instead of
/// stopping at a check.
/// </summary>
internal sealed class CreatioSiteStub : IDisposable {

	private const string AuthCookieName = ".ASPXAUTH";
	private const string LoginPath = "/ServiceModel/AuthService.svc/Login";
	private const string LoginAnswer = """{"Code":0,"Message":"","Exception":null,"PasswordChangeUrl":null,"RedirectUrl":null}""";
	private const string VersionPath = "/ServiceModel/ApplicationInfoService.svc/GetApplicationInfo";
	private const string VersionAnswer = """{"applicationInfo":{"sysValues":{"coreVersion":"99.0.0.0","userCulture":{"displayValue":"en-US"}}}}""";
	private const string PackagesAnswer = """
		{"success":true,"rowConfig":{},"rows":[
		{"Name":"cliogate","UId":"11111111-1111-1111-1111-111111111111","Maintainer":"stub","Version":"99.0.0.0","Type":0,"ProjectPath":""},
		{"Name":"CrtProcessBuilder","UId":"22222222-2222-2222-2222-222222222222","Maintainer":"stub","Version":"99.0.0.0","Type":0,"ProjectPath":""},
		{"Name":"UsrProbe","UId":"33333333-3333-3333-3333-333333333333","Maintainer":"stub","Version":"1.0.0","Type":0,"ProjectPath":""}]}
		""";
	private const string EmptyAnswer = """{"success":true,"value":null,"errorInfo":null,"rowConfig":{},"rows":[],"rowsAffected":0}""";

	private readonly HttpListener _listener;
	private readonly ManualResetEventSlim _answers = new(initialState: true);
	private readonly List<CreatioSiteRequest> _requests = [];
	private readonly Dictionary<string, TaskCompletionSource> _arrivals = new(StringComparer.Ordinal);

	/// <summary>Starts the stand-in on a free loopback port.</summary>
	public CreatioSiteStub() {
		(_listener, Url) = Listen();
		_ = Task.Run(ServeAsync);
	}

	/// <summary>The site's address, without a trailing slash.</summary>
	public string Url { get; }

	/// <summary>A page the site has, for tests that read and save one; without it no page is found.</summary>
	public FreedomPageStub? Page { get; set; }

	/// <summary>An object the site has with its rows, for tests that write some; without it no object is found.</summary>
	public EntityTableStub? Table { get; set; }

	/// <summary>
	/// The objects of the users who have one of their own instead of <see cref="Table"/>, so a call that comes under
	/// somebody else's sign-in shows in the wrong table.
	/// </summary>
	public Dictionary<string, EntityTableStub> TablesByUser { get; } = new(StringComparer.Ordinal);

	/// <summary>While <see langword="false"/>, requests are counted and get no answer.</summary>
	public bool Answers {
		get => _answers.IsSet;
		set {
			if (value) {
				_answers.Set();
			}
			else {
				_answers.Reset();
			}
		}
	}

	/// <summary>Takes the requests answered since the last call, in the order they came.</summary>
	/// <returns>The requests; empty when nobody called.</returns>
	public IReadOnlyList<CreatioSiteRequest> TakeRequests() {
		lock (_requests) {
			CreatioSiteRequest[] taken = [.. _requests];
			_requests.Clear();
			return taken;
		}
	}

	/// <summary>Waits until a request signed in as <paramref name="user"/> has come, whoever took it since.</summary>
	/// <param name="user">The user to wait for.</param>
	/// <param name="cancellationToken">Ends the wait.</param>
	/// <returns>A task that ends with the request, or is cancelled.</returns>
	public Task WaitForRequestAsync(string user, CancellationToken cancellationToken) {
		TaskCompletionSource arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);
		cancellationToken.Register(() => arrival.TrySetCanceled(cancellationToken));
		lock (_requests) {
			_arrivals[user] = arrival;
		}
		return arrival.Task;
	}

	/// <inheritdoc />
	public void Dispose() {
		_answers.Set();
		_listener.Close();
	}

	// HttpListener takes no port 0, so a free port is asked of the OS first; another process can take it in
	// between, hence the retry.
	private static (HttpListener Listener, string Url) Listen() {
		const int attempts = 10;
		for (int attempt = 1; ; attempt++) {
			using TcpListener probe = new(IPAddress.Loopback, 0);
			probe.Start();
			string url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
			probe.Stop();
			HttpListener listener = new();
			listener.Prefixes.Add($"{url}/");
			try {
				listener.Start();
				return (listener, url);
			}
			catch (HttpListenerException) when (attempt < attempts) {
				listener.Close();
			}
		}
	}

	private async Task ServeAsync() {
		while (_listener.IsListening) {
			HttpListenerContext context;
			try {
				context = await _listener.GetContextAsync().ConfigureAwait(false);
			}
			catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException or InvalidOperationException) {
				return;
			}
			_ = Task.Run(() => Answer(context));
		}
	}

	private void Answer(HttpListenerContext context) {
		try {
			using StreamReader reader = new(context.Request.InputStream, Encoding.UTF8);
			string body = reader.ReadToEnd();
			bool signsIn = context.Request.Url!.AbsolutePath.EndsWith(LoginPath, StringComparison.OrdinalIgnoreCase);
			string? user = signsIn ? ReadUserName(body) : context.Request.Cookies[AuthCookieName]?.Value;
			lock (_requests) {
				_requests.Add(new CreatioSiteRequest(user, context.Request.HttpMethod, context.Request.RawUrl!, ReadTable(body)));
				if (user is not null && !signsIn && _arrivals.Remove(user, out TaskCompletionSource? arrival)) {
					arrival.TrySetResult();
				}
			}
			_answers.Wait();
			if (signsIn) {
				foreach (string cookie in (string[])[$"{AuthCookieName}={user}", "BPMCSRF=stub", "BPMSESSIONID=stub"]) {
					context.Response.Headers.Add(HttpResponseHeader.SetCookie, $"{cookie}; path=/");
				}
			}
			byte[] answer = Encoding.UTF8.GetBytes(signsIn ? LoginAnswer : AnswerTo(context.Request.Url.AbsolutePath, body, user));
			context.Response.ContentType = "application/json";
			context.Response.ContentLength64 = answer.Length;
			context.Response.OutputStream.Write(answer);
			context.Response.Close();
		}
		catch (Exception gone) when (gone is HttpListenerException or IOException or ObjectDisposedException) {
			// The caller hung up, or the test is over: there is nobody left to answer.
		}
	}

	private string AnswerTo(string path, string body, string? user) =>
		(Page?.AnswerTo(path, body) ?? TableOf(user)?.AnswerTo(path, body)) is { } answer ? answer
		: path.EndsWith(VersionPath, StringComparison.OrdinalIgnoreCase) ? VersionAnswer
		: path.EndsWith("/SelectQuery", StringComparison.OrdinalIgnoreCase)
			&& body.Contains("\"rootSchemaName\":\"SysPackage\"", StringComparison.Ordinal) ? PackagesAnswer
		: path.Contains("/odata/", StringComparison.OrdinalIgnoreCase) ? ODataAnswerTo(path, user)
		: EmptyAnswer;

	// One row that tells who reads, so a test sees whose answer a call got.
	private static string ODataAnswerTo(string path, string? user) =>
		$$"""{"@odata.context":"$metadata#{{path[(path.LastIndexOf('/') + 1)..]}}","value":[{"ReadBy":"{{user}}"}]}""";

	private EntityTableStub? TableOf(string? user) =>
		user is not null && TablesByUser.TryGetValue(user, out EntityTableStub? own) ? own : Table;

	private static string? ReadTable(string body) {
		Match table = Regex.Match(body, "\"rootSchemaName\":\"(\\w+)\"");
		return table.Success ? table.Groups[1].Value : null;
	}

	private static string? ReadUserName(string body) {
		using JsonDocument login = JsonDocument.Parse(body);
		return login.RootElement.GetProperty("UserName").GetString();
	}
}
