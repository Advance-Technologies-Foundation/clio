using System;
using System.Text.Json;

namespace Clio.Common;

/// <summary>
/// Base class for thin clients over native Creatio configuration services. Centralizes the shared
/// request/response plumbing — building the service URL from a <see cref="ServiceUrlBuilder.KnownRoute"/>,
/// serializing the request, POSTing it via <see cref="IApplicationClient"/>, and deserializing the JSON
/// response — so each concrete client only declares its route, its request/response shapes, and the mapping.
/// </summary>
public abstract class CreatioServiceClient
{
	private static readonly JsonSerializerOptions ResponseJsonOptions = new() {
		PropertyNameCaseInsensitive = true
	};

	// Redacted first, then capped: a token cut by the cap would no longer be recognised by the redactor.
	private const int MaxBodyPreviewLength = 200;

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _urlBuilder;

	/// <summary>
	/// Initializes a new instance of the <see cref="CreatioServiceClient"/> class.
	/// </summary>
	protected CreatioServiceClient(IApplicationClient applicationClient, IServiceUrlBuilder urlBuilder) {
		_applicationClient = applicationClient;
		_urlBuilder = urlBuilder;
	}

	/// <summary>
	/// POSTs <paramref name="request"/> to the service endpoint identified by <paramref name="route"/> and
	/// deserializes the JSON response into <typeparamref name="TResponse"/>.
	/// </summary>
	/// <typeparam name="TResponse">The expected response shape.</typeparam>
	/// <param name="route">The known service route to call.</param>
	/// <param name="request">The request payload; serialized with default options (honors JsonPropertyName).</param>
	/// <param name="requestOptions">The request timeout and retry settings.</param>
	/// <param name="maxResponseCharacters">
	/// When set, a longer reply is refused before it is deserialized, so its objects are never built; the text itself has
	/// already been read whole by the application client.
	/// </param>
	/// <param name="tooLargeMessage">The message of that refusal; a generic one when null.</param>
	/// <returns>The deserialized response.</returns>
	/// <exception cref="InvalidOperationException">
	/// The service returned an empty or non-JSON response, or one longer than <paramref name="maxResponseCharacters"/>.
	/// </exception>
	/// <exception cref="TimeoutException">The options' <see cref="CreatioRequestOptions.Deadline"/> is spent: nothing
	/// was sent.</exception>
	protected TResponse PostAndDeserialize<TResponse>(ServiceUrlBuilder.KnownRoute route, object request,
		CreatioRequestOptions requestOptions, long? maxResponseCharacters = null, string tooLargeMessage = null) =>
		PostAndRead<TResponse>(route, request, requestOptions, maxResponseCharacters, tooLargeMessage).Response;

	/// <summary>
	/// As <see cref="PostAndDeserialize{TResponse}"/>, but refuses a reply that parses as JSON yet does not carry the
	/// answer: <paramref name="hasAnswer"/> decides, and a reply it rejects (a <c>null</c>, or an error body such as
	/// <c>{"Message":"…"}</c> that the transport passes on for a non-2xx status) throws with a redacted preview of
	/// that reply, so it is never read as a default value.
	/// </summary>
	/// <exception cref="InvalidOperationException">The reply is empty, not JSON, or carries no answer.</exception>
	protected TResponse PostAndDeserializeAnswer<TResponse>(ServiceUrlBuilder.KnownRoute route, object request,
		CreatioRequestOptions requestOptions, Func<TResponse, bool> hasAnswer) where TResponse : class {
		(string url, string text, TResponse response) = PostAndRead<TResponse>(route, request, requestOptions, null, null);
		if (response is null || !hasAnswer(response)) {
			throw new InvalidOperationException($"The response from {url} carries no answer: {Preview(text)}");
		}
		return response;
	}

	private (string Url, string Text, TResponse Response) PostAndRead<TResponse>(ServiceUrlBuilder.KnownRoute route,
		object request, CreatioRequestOptions requestOptions, long? maxResponseCharacters, string tooLargeMessage) {
		string url = _urlBuilder.Build(route);
		string requestData = JsonSerializer.Serialize(request);
		CreatioRequestOptions sendOptions = requestOptions.ForNextRequest();
		string response = _applicationClient.ExecutePostRequest(url, requestData,
			sendOptions.TimeOut, sendOptions.MaxAttempts, sendOptions.RetryDelay);
		if (string.IsNullOrWhiteSpace(response)) {
			throw new InvalidOperationException($"Empty response from {url}.");
		}
		if (response.Length > maxResponseCharacters) {
			throw new InvalidOperationException(tooLargeMessage
				?? $"The response from {url} is longer than {maxResponseCharacters} characters.");
		}
		try {
			return (url, response, JsonSerializer.Deserialize<TResponse>(response, ResponseJsonOptions));
		}
		catch (JsonException) {
			throw new InvalidOperationException($"Unexpected response from {url}: {Preview(response)}");
		}
	}

	// An HTML page (a login redirect, an ASP.NET error page) is never previewed: it can carry session cookies,
	// request tokens and stack traces, and this text reaches the log and an agent transcript.
	private static string Preview(string response) =>
		TextUtilities.LooksLikeMarkup(response)
			? "an HTML page instead of JSON (a login redirect or a server error page)."
			: TextUtilities.SanitizeForDisplay(SensitiveErrorTextRedactor.Redact(response), MaxBodyPreviewLength);
}
