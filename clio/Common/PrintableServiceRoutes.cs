using System;
using System.Text.RegularExpressions;

namespace Clio.Common;

/// <summary>
/// Builds the URLs of the MS Word printable services from their <see cref="ServiceUrlBuilder.KnownRoute"/> base paths.
/// Every value appended to a path or query is validated first, so no caller-supplied text reaches a URL unchecked.
/// </summary>
internal static class PrintableServiceRoutes {

	private static readonly Regex ReportKeyPattern = new(
		"^ReportCacheKey_[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
		RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

	private const string DocxMimeType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

	/// <summary>Builds the template upload URL with the query shape of the printable designer.</summary>
	/// <remarks>The file service sets the <c>Id</c> of the temporary <c>SysReportTemplate</c> row from
	/// <c>parentColumnValue</c> and then reads the row back by <c>fileId</c>, so both carry the same id, as the MS Word
	/// designer sends them. The temporary row also takes <c>ReportId</c> from <c>additionalParams</c>, as the designer
	/// sends it.</remarks>
	/// <param name="urlBuilder">Builder of the environment's service URLs.</param>
	/// <param name="printableId">The <c>SysModuleReport</c> id, a GUID.</param>
	/// <param name="fileId">Id of the temporary file row the upload creates.</param>
	/// <param name="fileName">Name of the uploaded file; URL-escaped.</param>
	/// <param name="totalFileLength">Size of the whole file in bytes.</param>
	/// <exception cref="ArgumentException"><paramref name="printableId"/> is not a GUID.</exception>
	internal static string BuildUploadTemplateUrl(IServiceUrlBuilder urlBuilder, string printableId, Guid fileId,
		string fileName, long totalFileLength) {
		Guid reportId = ParseId(printableId, "printable-id");
		return urlBuilder.Build(ServiceUrlBuilder.KnownRoute.UploadPrintableTemplate)
			+ $"?reportId={reportId}"
			+ $"&fileId={fileId}"
			+ "&entitySchemaName=SysReportTemplate"
			+ "&columnName=File"
			+ "&parentColumnName=Id"
			+ $"&parentColumnValue={fileId}"
			+ $"&mimeType={Uri.EscapeDataString(DocxMimeType)}"
			+ "&maxFileSizeSysSettingsName=FileImportMaxFileSize"
			+ $"&additionalParams={Uri.EscapeDataString($"{{\"ReportId\":\"{reportId}\"}}")}"
			+ $"&fileName={Uri.EscapeDataString(fileName)}"
			+ $"&totalFileLength={totalFileLength}";
	}

	/// <summary>Builds the template download URL of a printable.</summary>
	/// <param name="urlBuilder">Builder of the environment's service URLs.</param>
	/// <param name="printableId">The <c>SysModuleReport</c> id, a GUID.</param>
	/// <exception cref="ArgumentException"><paramref name="printableId"/> is not a GUID.</exception>
	internal static string BuildDownloadTemplateUrl(IServiceUrlBuilder urlBuilder, string printableId) =>
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.DownloadPrintableTemplate) + "/"
		+ ParseId(printableId, "printable-id");

	/// <summary>Builds the report download URL for a report key returned by <c>CreateReport</c>.</summary>
	/// <param name="urlBuilder">Builder of the environment's service URLs.</param>
	/// <param name="reportKey">The key: <c>ReportCacheKey_</c> followed by a GUID.</param>
	/// <exception cref="ArgumentException"><paramref name="reportKey"/> has another shape.</exception>
	internal static string BuildGetReportFileUrl(IServiceUrlBuilder urlBuilder, string reportKey) {
		if (string.IsNullOrEmpty(reportKey) || !ReportKeyPattern.IsMatch(reportKey)) {
			throw new ArgumentException(
				"The report service returned no report key of the expected shape (ReportCacheKey_ followed by a GUID).",
				nameof(reportKey));
		}
		return urlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetPrintableReportFile) + "/"
			+ Uri.EscapeDataString(reportKey);
	}

	/// <summary>Parses a caller-supplied id as a GUID.</summary>
	/// <param name="value">The id.</param>
	/// <param name="argumentName">The argument name, used in the error.</param>
	/// <exception cref="ArgumentException"><paramref name="value"/> is not a GUID.</exception>
	internal static Guid ParseId(string value, string argumentName) =>
		Guid.TryParse(value?.Trim(), out Guid id) && id != Guid.Empty
			? id
			: throw new ArgumentException($"{argumentName} must be a GUID; got '{Truncate(value)}'.", argumentName);

	private static string Truncate(string value) {
		if (value is null) {
			return string.Empty;
		}
		return value.Length <= 64 ? value : value[..64] + "...";
	}
}
