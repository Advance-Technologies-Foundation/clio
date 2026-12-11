using System.Text.Json;

namespace Clio.Common;

/// <summary>
/// Reads the answer of <c>AppInstallerService.svc</c>. Creatio refuses an application operation with
/// HTTP 200 and its <c>BaseResponse</c> envelope (<c>{"success":false,"errorInfo":{...}}</c>), so a caller
/// that only checks the status code reports a refused uninstall as done.
/// </summary>
internal static class AppInstallerServiceResponse {

	/// <summary>
	/// Tells whether <paramref name="body"/> is a refusal: a recognized Creatio error envelope (explicit
	/// <c>success:false</c>, or a populated <c>errorInfo</c>), or an HTML error page in place of JSON.
	/// </summary>
	/// <param name="body">The raw response body.</param>
	/// <param name="reason">The server's reason when the method returns <see langword="true"/>.</param>
	/// <returns><see langword="true"/> when the service refused the operation.</returns>
	internal static bool TryGetRefusal(string? body, out string reason) {
		reason = string.Empty;
		if (string.IsNullOrWhiteSpace(body)) {
			return false;
		}
		if (CreatioResponseError.IsMarkup(body)) {
			reason = CreatioResponseError.DescribeNonJsonResponse(body);
			return true;
		}
		try {
			using JsonDocument document = JsonDocument.Parse(body);
			if (!CreatioResponseError.TryDetect(document.RootElement, CreatioResponseContext.Service,
					out string message)) {
				return false;
			}
			reason = string.IsNullOrWhiteSpace(message) ? "the service answered success:false with no detail" : message;
			return true;
		}
		catch (JsonException) {
			return false;
		}
	}
}
