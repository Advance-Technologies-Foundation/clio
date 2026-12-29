using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Classifies an OData read by what its body cannot say: the HTTP status the site answered with, or the fault that
/// ended the request without an answer.
/// </summary>
/// <remarks>
/// Creatio answers an entity set missing from its OData model (404) and a refused read (401) with the same body - an
/// "An error occurred" page on .NET Framework, no body on .NET - so only the status tells a rebuild to wait for from an
/// access problem (APD-21747). Every text here is authored by clio; nothing of the site's answer is copied into it.
/// </remarks>
internal static class ODataReadStatus {

	private static readonly Regex SignInStatus = new("^The authentication endpoint returned HTTP ([1-5][0-9]{2})\\b",
		RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	private const string NoAnswer =
		"Creatio did not answer this OData read: the connection failed (host name, port or certificate) or the "
		+ "request timed out. This is a transport problem rather than a query-shape problem; verify the environment is "
		+ "reachable, then retry.";

	/// <summary>
	/// What a 404, 401 or 403 stands for, whatever the body holds and wherever the status was read: the transport or an
	/// error page's title. <see langword="null"/> for any other status, where the body decides.
	/// </summary>
	/// <param name="entityName">The requested entity set.</param>
	/// <param name="statusCode">The HTTP status, or null when none is known.</param>
	internal static (string ErrorCode, string Text)? Diagnose(string entityName, int? statusCode) => statusCode switch {
		(int)HttpStatusCode.NotFound => (ODataReadErrorCodes.EntityNotFound,
			$"Entity '{entityName}' is not in the OData model yet or is not exposed over OData (HTTP {statusCode}). "
			+ $"{CreatioResponseError.UnregisteredEntityHint} Use execute-esq to read a schema that is not exposed over "
			+ "OData. If every entity answers this way, check the environment URL."),
		(int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden => (ODataReadErrorCodes.AccessDenied,
			DescribeRefused(entityName, $"the read (HTTP {statusCode})")),
		_ => null
	};

	/// <summary>
	/// The failure a fault of the request stands for: a refused sign-in is an access problem, a connection fault or a
	/// timeout means the site did not answer. <see langword="null"/> for a fault that is not about the request.
	/// </summary>
	/// <remarks>
	/// The type and shape of the fault are examined before its text: a host such as <c>ssl.example.com</c> or
	/// <c>crm-401.example.com</c> would otherwise turn a refused sign-in into a TLS failure and a refused connection
	/// into rejected credentials. The text of an HTTP fault never reaches the caller, because it can quote the site.
	/// </remarks>
	/// <param name="entityName">The requested entity set.</param>
	/// <param name="exception">What the request threw, possibly inside an <see cref="AggregateException"/>.</param>
	internal static ODataReadResponse? ClassifyFault(string entityName, Exception exception) {
		if (LoginDiagnostics.TryFindLoginRejection(exception, out _)) {
			return RefusedSignIn(entityName);
		}
		Exception fault = Unwrap(exception);
		if (fault is OperationCanceledException or TimeoutException or WebException { Response: null }
				or HttpRequestException { StatusCode: null, InnerException: not null }) {
			return ODataReadResponse.Failure(NoAnswer, ODataReadErrorCodes.Transport, entity: entityName);
		}
		if (fault is HttpRequestException or WebException) {
			int? status = StatusOf(fault);
			return status is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden
				? RefusedSignIn(entityName)
				: ODataReadResponse.Failure(DescribeFailedRequest(entityName, status), ODataReadErrorCodes.Transport,
					entity: entityName);
		}
		//The rejection of a sign-in is already recognized above, so this type now means a local file: the OAuth token
		//store or the output file of odata-read-to-file.
		return fault is not UnauthorizedAccessException && AuthenticationFailureClassifier.IsAuthenticationFailure(fault)
			? RefusedSignIn(entityName)
			: null;
	}

	/// <summary>The exception a task wrapper carries, or the exception itself.</summary>
	/// <param name="exception">The caught exception.</param>
	internal static Exception Unwrap(Exception exception) =>
		exception is AggregateException { InnerExceptions.Count: 1 } aggregate
			? Unwrap(aggregate.InnerExceptions[0])
			: exception;

	private static ODataReadResponse RefusedSignIn(string entityName) =>
		ODataReadResponse.Failure(DescribeRefused(entityName, "the sign-in"), ODataReadErrorCodes.AccessDenied,
			entity: entityName);

	private static int? StatusOf(Exception fault) {
		if (fault is HttpRequestException { StatusCode: { } typed }) {
			return (int)typed;
		}
		if (fault is WebException { Response: HttpWebResponse response }) {
			return (int)response.StatusCode;
		}
		//creatio.client keeps the status of a failed sign-in in an internal exception type, so its text is the only source.
		Match match = SignInStatus.Match(fault.Message);
		return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
	}

	private static string DescribeFailedRequest(string entityName, int? status) =>
		status is { } known
			? $"The sign-in before the OData read of entity '{entityName}' was answered with HTTP {known}, so the read was "
				+ "not sent. Verify the environment is up and its URL and proxy are right, then retry."
			: $"The OData read of entity '{entityName}' failed before a usable HTTP answer. Verify the environment URL, its "
				+ "port and any proxy, then retry.";

	private static string DescribeRefused(string entityName, string what) =>
		$"Creatio refused {what} for entity '{entityName}'. This is an access problem, not a missing entity, so waiting "
		+ "does not help: check the credentials registered for the environment and the user's permissions, then retry.";
}
