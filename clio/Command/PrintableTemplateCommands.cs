using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.Package;
using CommandLine;
using Clio.Common.BrowserSession;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command;

/// <summary>Options of <c>upload-printable-template</c>.</summary>
[Verb("upload-printable-template", HelpText = "Upload a .docx file as the template of an MS Word printable")]
public sealed class UploadPrintableTemplateOptions : EnvironmentOptions {

	/// <summary>Gets or sets the printable id (<c>SysModuleReport.Id</c>).</summary>
	[Option("printable-id", Required = true, HelpText = "Id of the MS Word printable (SysModuleReport.Id), a GUID")]
	public string PrintableId { get; set; } = string.Empty;

	/// <summary>Gets or sets the path of the .docx file to upload.</summary>
	[Option("file-name", Required = true, HelpText = "Path to an existing .docx file")]
	public string FileName { get; set; } = string.Empty;
}

/// <summary>Options of <c>download-printable-template</c>.</summary>
[Verb("download-printable-template", HelpText = "Save the .docx template of an MS Word printable to a new file")]
public sealed class DownloadPrintableTemplateOptions : EnvironmentOptions {

	/// <summary>Gets or sets the printable id (<c>SysModuleReport.Id</c>).</summary>
	[Option("printable-id", Required = true, HelpText = "Id of the MS Word printable (SysModuleReport.Id), a GUID")]
	public string PrintableId { get; set; } = string.Empty;

	/// <summary>Gets or sets the destination path.</summary>
	[Option("file-name", Required = true, HelpText = "Destination path including the filename, in an existing directory; must not exist")]
	public string FileName { get; set; } = string.Empty;
}

/// <summary>Options of <c>generate-printable</c>.</summary>
[Verb("generate-printable", HelpText = "Generate an MS Word printable for one record and save the document to a new file")]
public sealed class GeneratePrintableOptions : EnvironmentOptions {

	/// <summary>Gets or sets the printable id (<c>SysModuleReport.Id</c>).</summary>
	[Option("printable-id", Required = true, HelpText = "Id of the MS Word printable (SysModuleReport.Id), a GUID")]
	public string PrintableId { get; set; } = string.Empty;

	/// <summary>Gets or sets the id of the record the document is generated for.</summary>
	[Option("record-id", Required = true, HelpText = "Id of the record of the printable's entity, a GUID")]
	public string RecordId { get; set; } = string.Empty;

	/// <summary>Gets or sets the destination path.</summary>
	[Option("file-name", Required = true, HelpText = "Destination path including the filename, in an existing directory; must not exist. The format (.docx or .pdf) comes from the document, not from the extension")]
	public string FileName { get; set; } = string.Empty;
}

/// <summary>What a printable file operation transferred; the file content is never returned.</summary>
/// <param name="FileName">Absolute path of the local file that was read or written.</param>
/// <param name="ByteCount">Size of the file in bytes.</param>
/// <param name="Format">The document format, decided by its signature: <c>docx</c> or <c>pdf</c>.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the file.</param>
public sealed record PrintableFileReceipt(
	[property: JsonPropertyName("file-name")] string FileName,
	[property: JsonPropertyName("byte-count")] long ByteCount,
	[property: JsonPropertyName("format")] string Format,
	[property: JsonPropertyName("sha256")] string Sha256);

/// <summary>Local file rules shared by the printable template tools.</summary>
public interface IPrintableFiles {

	/// <summary>
	/// Resolves a destination: a filename in an existing directory, where no file or directory exists yet, so a
	/// download never overwrites anything.
	/// </summary>
	/// <param name="fileName">The caller's destination path.</param>
	/// <returns>The absolute destination path.</returns>
	/// <exception cref="ArgumentException">The path names no file.</exception>
	/// <exception cref="IOException">The destination exists.</exception>
	/// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
	string PrepareDestination(string fileName);

	/// <summary>Writes <paramref name="bytes"/> to a new file at <paramref name="destination"/>, never overwriting.</summary>
	/// <param name="destination">A path from <see cref="PrepareDestination"/>.</param>
	/// <param name="bytes">The document.</param>
	/// <param name="format">The format decided by the document's signature.</param>
	/// <returns>The receipt: path, size, format and SHA-256.</returns>
	PrintableFileReceipt Write(string destination, byte[] bytes, string format);
}

/// <summary>Uploads a .docx template into an MS Word printable.</summary>
public interface IPrintableTemplateUploader {

	/// <summary>
	/// Sends the file in one request, as the printable designer does. Requires forms authentication; the size limit is
	/// the smaller of <see cref="SysSettingsManager.MaxBinaryValueBytes"/> and <c>FileImportMaxFileSize</c>.
	/// </summary>
	/// <param name="printableId">The printable id, a GUID.</param>
	/// <param name="fileName">Path of an existing .docx file.</param>
	/// <returns>The receipt of the uploaded file.</returns>
	/// <exception cref="InvalidOperationException">The file or the environment does not allow the upload, or the
	/// environment refused it; the message says which.</exception>
	PrintableFileReceipt Upload(string printableId, string fileName);
}

/// <summary>Downloads the .docx template of an MS Word printable.</summary>
public interface IPrintableTemplateDownloader {

	/// <summary>Saves the template to a new file and returns its size and SHA-256, never its content.</summary>
	/// <param name="printableId">The printable id, a GUID.</param>
	/// <param name="fileName">A new file in an existing directory.</param>
	/// <returns>The receipt of the saved template.</returns>
	/// <exception cref="InvalidOperationException">The printable has no template, or the answer is not a .docx.</exception>
	PrintableFileReceipt Download(string printableId, string fileName);
}

/// <summary>Generates an MS Word printable for one record.</summary>
public interface IPrintableReportGenerator {

	/// <summary>
	/// Generates the document with the report service in one session (<c>CreateReport</c>, then <c>GetReportFile</c>
	/// once) and saves it to a new file. The printable's <c>ConvertInPDF</c> is passed on; the result is a PDF only
	/// when the environment has a PDF converter.
	/// </summary>
	/// <param name="printableId">The printable id, a GUID.</param>
	/// <param name="recordId">The record id, a GUID.</param>
	/// <param name="fileName">A new file in an existing directory.</param>
	/// <returns>The receipt of the saved document.</returns>
	/// <exception cref="InvalidOperationException">The printable is unknown or not an MS Word printable, or the
	/// answer is not a .docx or a .pdf.</exception>
	PrintableFileReceipt Generate(string printableId, string recordId, string fileName);
}

/// <summary>Format rules of the printable documents.</summary>
internal static class PrintableDocumentFormat {

	/// <summary>The format of a .docx document.</summary>
	internal const string Docx = "docx";

	/// <summary>The format of a .pdf document.</summary>
	internal const string Pdf = "pdf";

	/// <summary>Ceiling of a downloaded template or generated document.</summary>
	internal const long MaxDocumentBytes = 50L * 1024 * 1024;

	/// <summary>Length of the answer prefix an error quotes.</summary>
	internal const int QuotedPrefixLength = 80;

	/// <summary>Decides the format by signature: <c>PK</c> is .docx, <c>%PDF</c> is .pdf.</summary>
	/// <returns>The format, or <see langword="null"/> for anything else.</returns>
	internal static string? Detect(byte[] bytes) {
		if (bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K') {
			return Docx;
		}
		if (bytes.Length >= 4 && bytes[0] == (byte)'%' && bytes[1] == (byte)'P' && bytes[2] == (byte)'D'
			&& bytes[3] == (byte)'F') {
			return Pdf;
		}
		return null;
	}

	/// <summary>Quotes a bounded, printable prefix of an answer that is not a document.</summary>
	internal static string QuotePrefix(byte[] bytes) {
		string text = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, QuotedPrefixLength));
		StringBuilder builder = new(text.Length);
		foreach (char character in text) {
			builder.Append(char.IsControl(character) || char.IsWhiteSpace(character) ? ' ' : character);
		}
		string quoted = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
		return bytes.Length > QuotedPrefixLength ? $"\"{quoted}...\"" : $"\"{quoted}\"";
	}

	/// <summary>Returns the lower-case hex SHA-256 of <paramref name="bytes"/>.</summary>
	internal static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

/// <inheritdoc />
public sealed class PrintableFiles(IFileSystem fileSystem) : IPrintableFiles {

	/// <inheritdoc />
	public string PrepareDestination(string fileName) {
		if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(fileSystem.Path.GetFileName(fileName))) {
			throw new ArgumentException("file-name must include a filename, not only a directory.");
		}
		string destination = fileSystem.Path.GetFullPath(fileName);
		if (fileSystem.File.Exists(destination) || fileSystem.Directory.Exists(destination)) {
			throw new IOException($"Destination '{destination}' already exists; choose a new filename.");
		}
		string? directory = fileSystem.Path.GetDirectoryName(destination);
		if (string.IsNullOrEmpty(directory) || !fileSystem.Directory.Exists(directory)) {
			throw new DirectoryNotFoundException($"Destination directory '{directory}' does not exist.");
		}
		return destination;
	}

	/// <inheritdoc />
	public PrintableFileReceipt Write(string destination, byte[] bytes, string format) {
		string directory = fileSystem.Path.GetDirectoryName(destination);
		string temporary = fileSystem.Path.Combine(directory, $".clio-{Guid.NewGuid():N}.tmp");
		try {
			using (Stream stream = fileSystem.FileStream.New(temporary, FileMode.CreateNew, FileAccess.Write,
				FileShare.None)) {
				stream.Write(bytes);
			}
			fileSystem.File.Move(temporary, destination, overwrite: false);
		}
		finally {
			if (fileSystem.File.Exists(temporary)) {
				fileSystem.File.Delete(temporary);
			}
		}
		return new PrintableFileReceipt(destination, bytes.LongLength, format, PrintableDocumentFormat.Sha256(bytes));
	}
}

/// <inheritdoc />
public sealed class PrintableTemplateUploader(
	EnvironmentSettings environmentSettings,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	ISysSettingsManager sysSettingsManager,
	IFileSystem fileSystem) : IPrintableTemplateUploader {

	private const int LoginTimeout = 30_000;
	private const int UploadTimeout = 100_000;
	private const string FileImportMaxFileSizeCode = "FileImportMaxFileSize";
	private const string DocxMimeType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

	/// <inheritdoc />
	public PrintableFileReceipt Upload(string printableId, string fileName) {
		PrintableServiceRoutes.ParseId(printableId, "printable-id");
		if (string.IsNullOrWhiteSpace(fileName)) {
			throw new ArgumentException("file-name is required: the path of an existing .docx file.");
		}
		string path = fileSystem.Path.GetFullPath(fileName);
		if (!fileSystem.File.Exists(path)) {
			throw new FileNotFoundException($"File '{path}' does not exist.");
		}
		if (!string.Equals(fileSystem.Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException($"File '{path}' is not a .docx file; an MS Word printable takes a .docx template.");
		}
		long size = fileSystem.FileInfo.New(path).Length;
		if (size == 0) {
			throw new InvalidOperationException($"File '{path}' is empty.");
		}
		if (size > SysSettingsManager.MaxBinaryValueBytes) {
			throw new InvalidOperationException(DescribeTooLarge(path, size, SysSettingsManager.MaxBinaryValueBytes));
		}
		if (string.IsNullOrWhiteSpace(environmentSettings.Login) || string.IsNullOrWhiteSpace(environmentSettings.Password)) {
			throw new InvalidOperationException(
				"Uploading a printable template needs forms authentication: set the login and password of the "
				+ "environment in clio. An OAuth-only environment cannot upload it.");
		}
		long limit = ResolveSizeLimit();
		if (size > limit) {
			throw new InvalidOperationException(DescribeTooLarge(path, size, limit));
		}
		byte[] payload = fileSystem.File.ReadAllBytes(path);
		if (payload.LongLength != size || payload.LongLength > limit) {
			throw new InvalidOperationException($"File '{path}' changed while it was read; run the upload again.");
		}
		if (PrintableDocumentFormat.Detect(payload) != PrintableDocumentFormat.Docx) {
			throw new InvalidOperationException($"File '{path}' is not a .docx document: it does not start with a ZIP signature.");
		}

		string url = PrintableServiceRoutes.BuildUploadTemplateUrl(serviceUrlBuilder, printableId, Guid.NewGuid(),
			fileSystem.Path.GetFileName(path), payload.LongLength);
		(HttpStatusCode status, string body) = Send(url, payload, fileSystem.Path.GetFileName(path));
		ThrowIfRejected(status, body, printableId);
		return new PrintableFileReceipt(path, payload.LongLength, PrintableDocumentFormat.Docx,
			PrintableDocumentFormat.Sha256(payload));
	}

	/// <summary>
	/// The upload limit: the smaller of <see cref="SysSettingsManager.MaxBinaryValueBytes"/> and
	/// <c>FileImportMaxFileSize</c>, whose value is in MB and where 0 means no limit. An unreadable setting leaves the
	/// first limit; the environment still enforces its own and answers HTTP 411 above it.
	/// </summary>
	private long ResolveSizeLimit() {
		long limit = SysSettingsManager.MaxBinaryValueBytes;
		string raw;
		try {
			raw = sysSettingsManager.GetAllUsersDefaultByCode(FileImportMaxFileSizeCode);
		}
		catch (Exception exception) when (exception is not OperationCanceledException) {
			return limit;
		}
		if (long.TryParse(raw?.Trim(), out long megabytes) && megabytes > 0) {
			limit = Math.Min(limit, megabytes * 1024 * 1024);
		}
		return limit;
	}

	private (HttpStatusCode Status, string Body) Send(string url, byte[] payload, string fileName) {
		using IOwnedApplicationClient client = applicationClientFactory.CreateFormsEnvironmentClient(environmentSettings);
		Login(client);
		try {
			using HttpResponseMessage response = client
				.UploadImageAsync(url, payload, fileName, DocxMimeType, UploadTimeout)
				.GetAwaiter().GetResult();
			string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
			return (response.StatusCode, body);
		}
		catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
			or CreatioAuthenticationException or UnauthorizedAccessException) {
			throw new InvalidOperationException(
				$"The template upload was not confirmed ({exception.GetType().Name}: "
				+ $"{SensitiveErrorTextRedactor.Redact(exception.Message)}). The environment may have stored the template "
				+ "anyway: download it to check before you upload again.", exception);
		}
	}

	/// <summary>
	/// Logs in before the upload. A failure here sent nothing, so it is reported as a failed login, never as an
	/// upload whose outcome is unknown.
	/// </summary>
	private static void Login(IOwnedApplicationClient client) {
		const string Failed = "Authentication failed before the upload; nothing was sent. Check the login and password of "
			+ "the environment in clio.";
		try {
			using HttpResponseMessage login = client.LoginAsync(LoginTimeout).GetAwaiter().GetResult();
			if (!login.IsSuccessStatusCode) {
				throw new InvalidOperationException(Failed);
			}
		}
		catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
			or CreatioAuthenticationException or UnauthorizedAccessException) {
			throw new InvalidOperationException(
				$"{Failed} ({exception.GetType().Name}: {SensitiveErrorTextRedactor.Redact(exception.Message)})", exception);
		}
	}

	/// <summary>
	/// Classifies the answer. The service reports a rejection as HTTP 500 with <c>errorInfo.errorCode</c> in the body
	/// and no message text, and a too large file as HTTP 411 with the limit in MB as the message.
	/// </summary>
	internal static void ThrowIfRejected(HttpStatusCode status, string body, string printableId) {
		(bool? success, string? errorCode, string? message) = ReadBody(body);
		if (status == HttpStatusCode.Created || (status == HttpStatusCode.OK && success == true)) {
			return;
		}
		if (status == HttpStatusCode.LengthRequired || errorCode == "411") {
			string limit = string.IsNullOrWhiteSpace(message) ? "its" : $"the {message.Trim()} MB";
			throw new InvalidOperationException($"The environment refused the template as too large: it exceeds {limit} limit.");
		}
		throw new InvalidOperationException(errorCode switch {
			"406" => "The environment did not accept the file as a valid .docx template, or a concurrent upload "
				+ "removed its temporary file (the platform cleans temporary upload rows globally); run the upload again.",
			"404" => $"Printable '{printableId}' does not exist or is not an MS Word printable.",
			// The platform answers 405 for ANY exception of the save, a missing right included, so it names no cause.
			"405" => $"The environment could not save the template of printable '{printableId}': it answered error "
				+ "code 405, which the platform returns for any failure of the save. The usual cause is that the user of "
				+ "this environment has no right to change printables, so ask the user to upload it as a system "
				+ "administrator; the environment's log names the exact cause. Download the template with "
				+ "download-printable-template to see whether it changed.",
			_ => $"The template upload failed: HTTP {(int)status}"
				+ (string.IsNullOrWhiteSpace(errorCode) ? "." : $", error code {errorCode}.")
		});
	}

	private static (bool? Success, string? ErrorCode, string? Message) ReadBody(string body) {
		if (string.IsNullOrWhiteSpace(body)) {
			return (null, null, null);
		}
		try {
			using JsonDocument document = JsonDocument.Parse(body);
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object) {
				return (null, null, null);
			}
			bool? success = TryGet(root, "success", out JsonElement successElement)
				&& successElement.ValueKind is JsonValueKind.True or JsonValueKind.False
					? successElement.GetBoolean()
					: null;
			string? errorCode = null;
			string? message = null;
			if (TryGet(root, "errorInfo", out JsonElement errorInfo) && errorInfo.ValueKind == JsonValueKind.Object) {
				errorCode = TryGet(errorInfo, "errorCode", out JsonElement code)
					&& code.ValueKind is JsonValueKind.String or JsonValueKind.Number
						? Bound(code.ToString())
						: null;
				message = TryGet(errorInfo, "message", out JsonElement text) && text.ValueKind == JsonValueKind.String
					? Bound(text.GetString())
					: null;
			}
			return (success, errorCode, message);
		}
		catch (JsonException) {
			return (null, null, null);
		}
	}

	private static string? Bound(string? value) {
		if (value is null || value.Length <= 16) {
			return value;
		}
		return value[..16];
	}

	private static bool TryGet(JsonElement element, string name, out JsonElement value) {
		JsonProperty[] matches = element.EnumerateObject()
			.Where(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
			.Take(1)
			.ToArray();
		if (matches.Length == 0) {
			value = default;
			return false;
		}
		value = matches[0].Value;
		return true;
	}

	private static string DescribeTooLarge(string path, long size, long limit) =>
		$"File '{path}' is {size:N0} bytes; the template upload limit is {limit:N0} bytes.";
}

/// <inheritdoc />
public sealed class PrintableTemplateDownloader(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IPrintableFiles printableFiles) : IPrintableTemplateDownloader {

	private const int DownloadTimeout = 100_000;

	/// <inheritdoc />
	public PrintableFileReceipt Download(string printableId, string fileName) {
		string url = PrintableServiceRoutes.BuildDownloadTemplateUrl(serviceUrlBuilder, printableId);
		string destination = printableFiles.PrepareDestination(fileName);
		byte[] bytes = PrintableDocumentReader.Read(applicationClient, url, DownloadTimeout);
		if (bytes.Length == 0) {
			throw new InvalidOperationException(
				$"Printable '{printableId}' returned an empty template: it has no template, or it is not an MS Word printable.");
		}
		if (PrintableDocumentFormat.Detect(bytes) != PrintableDocumentFormat.Docx) {
			throw new InvalidOperationException(
				$"The template of printable '{printableId}' is not a .docx document; the environment answered "
				+ $"{PrintableDocumentFormat.QuotePrefix(bytes)}. No file was written.");
		}
		return printableFiles.Write(destination, bytes, PrintableDocumentFormat.Docx);
	}
}

/// <inheritdoc />
public sealed class PrintableReportGenerator(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder,
	IPrintableFiles printableFiles) : IPrintableReportGenerator {

	private const int ReportTimeout = 100_000;

	/// <inheritdoc />
	public PrintableFileReceipt Generate(string printableId, string recordId, string fileName) {
		Guid templateId = PrintableServiceRoutes.ParseId(printableId, "printable-id");
		Guid record = PrintableServiceRoutes.ParseId(recordId, "record-id");
		string destination = printableFiles.PrepareDestination(fileName);
		(bool convertInPdf, string? entityName) = ReadPrintable(templateId);
		CheckRecordExists(printableId, entityName, record);

		// templateId must not be empty: an empty one makes the report service pick another engine.
		string createBody = JsonSerializer.Serialize(new {
			entitySchemaUId = string.Empty,
			reportSchemaUId = string.Empty,
			templateId = templateId.ToString(),
			recordId = record.ToString(),
			reportParameters = string.Empty,
			convertInPDF = convertInPdf
		});
		string createResponse = applicationClient.ExecutePostRequest(
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.CreatePrintableReport), createBody, ReportTimeout);
		string reportKey = ReadReportKey(createResponse);
		// The same client keeps the session the key lives in. GetReportFile consumes the key, so it is read once.
		string fileUrl = PrintableServiceRoutes.BuildGetReportFileUrl(serviceUrlBuilder, reportKey);
		byte[] bytes = PrintableDocumentReader.Read(applicationClient, fileUrl, ReportTimeout);
		string? format = PrintableDocumentFormat.Detect(bytes);
		if (format is null) {
			throw new InvalidOperationException(
				$"Printable '{printableId}' produced no .docx or .pdf document for record '{record}'; the environment "
				+ $"answered {PrintableDocumentFormat.QuotePrefix(bytes)}. No file was written.");
		}
		return printableFiles.Write(destination, bytes, format);
	}

	/// <summary>Reads the printable's PDF flag and its entity, which the report service resolves the same way:
	/// <c>SysEntitySchema</c>, else the entity of its module.</summary>
	private (bool ConvertInPdf, string? EntityName) ReadPrintable(Guid templateId) {
		object query = SelectQueryHelper.BuildSelectQuery("SysModuleReport", [
			new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
			new SelectQueryHelper.SelectQueryColumnDefinition("ConvertInPDF", "ConvertInPDF"),
			new SelectQueryHelper.SelectQueryColumnDefinition("Type.Id", "TypeId"),
			new SelectQueryHelper.SelectQueryColumnDefinition("SysEntitySchema.Name", "EntitySchemaName"),
			new SelectQueryHelper.SelectQueryColumnDefinition(
				"SysModule.SysModuleEntity.[SysSchema:UId:SysEntitySchemaUId].Name", "ModuleEntitySchemaName")
		], [
			new SelectQueryHelper.SelectQueryFilterDefinition("Id", templateId.ToString(), SelectQueryHelper.GuidDataValueType)
		]);
		PrintableRowsResponse response = SelectQueryHelper.ExecuteSelectQuery<PrintableRowsResponse>(
			applicationClient, serviceUrlBuilder, query);
		PrintableRow row = response.Rows.FirstOrDefault()
			?? throw new InvalidOperationException($"Printable '{templateId}' does not exist or is not readable.");
		if (!string.Equals(row.TypeId, ListPrintablesCommand.MsWordPrintableTypeId, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(
				$"Printable '{templateId}' is not an MS Word printable, so generate-printable cannot generate it.");
		}
		string? entityName = string.IsNullOrWhiteSpace(row.EntitySchemaName) ? row.ModuleEntitySchemaName : row.EntitySchemaName;
		return (row.ConvertInPdf, string.IsNullOrWhiteSpace(entityName) ? null : entityName);
	}

	/// <summary>
	/// Refuses a record the printable's entity does not hold: the report service fills such a document with blanks and
	/// still answers with success. The read runs with the user's rights, as the report does. A printable whose entity
	/// cannot be read is left to the report service.
	/// </summary>
	private void CheckRecordExists(string printableId, string? entityName, Guid record) {
		if (entityName is null) {
			return;
		}
		object query = SelectQueryHelper.BuildSelectQuery(entityName,
			[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
			[new SelectQueryHelper.SelectQueryFilterDefinition("Id", record.ToString(), SelectQueryHelper.GuidDataValueType)],
			rowCount: 1);
		RecordRowsResponse response;
		try {
			response = SelectQueryHelper.ExecuteSelectQuery<RecordRowsResponse>(applicationClient, serviceUrlBuilder, query);
		} catch (InvalidOperationException exception) {
			throw new InvalidOperationException(
				$"Record '{record}' could not be read from '{entityName}', the entity of printable '{printableId}': "
				+ $"{exception.Message.TrimEnd('.')}. The user of this environment may have no right to read it. The report "
				+ "was not generated and no file was written.", exception);
		}
		if (response.Rows.Count == 0) {
			throw new InvalidOperationException(
				$"Record '{record}' was not found in '{entityName}', the entity of printable '{printableId}': it does not "
				+ "exist, belongs to another entity, or the user of this environment cannot read it. The report would be "
				+ "generated with every field blank, so it was not generated and no file was written.");
		}
	}

	/// <summary>Reads the report key from the wrapped answer of <c>CreateReport</c>.</summary>
	internal static string ReadReportKey(string response) {
		try {
			using JsonDocument document = JsonDocument.Parse(response ?? string.Empty);
			JsonElement root = document.RootElement;
			if (root.ValueKind == JsonValueKind.String) {
				return root.GetString() ?? string.Empty;
			}
			if (root.ValueKind == JsonValueKind.Object) {
				foreach (JsonProperty property in root.EnumerateObject()) {
					if (string.Equals(property.Name, "CreateReportResult", StringComparison.OrdinalIgnoreCase)
						&& property.Value.ValueKind == JsonValueKind.String) {
						return property.Value.GetString() ?? string.Empty;
					}
				}
			}
		}
		catch (JsonException) {
			// Reported below with the shape the caller can act on.
		}
		throw new InvalidOperationException(
			"The report service did not return a report key. Check that the printable's template is set and that "
			+ "the record belongs to the printable's entity.");
	}

	private sealed class PrintableRowsResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public System.Collections.Generic.List<PrintableRow> Rows { get; init; } = [];
	}

	private sealed class PrintableRow {
		[JsonPropertyName("Id")]
		public string? Id { get; init; }

		[JsonPropertyName("ConvertInPDF")]
		public bool ConvertInPdf { get; init; }

		[JsonPropertyName("TypeId")]
		public string? TypeId { get; init; }

		[JsonPropertyName("EntitySchemaName")]
		public string? EntitySchemaName { get; init; }

		[JsonPropertyName("ModuleEntitySchemaName")]
		public string? ModuleEntitySchemaName { get; init; }
	}

	private sealed class RecordRowsResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public System.Collections.Generic.List<RecordRow> Rows { get; init; } = [];
	}

	private sealed class RecordRow {
		[JsonPropertyName("Id")]
		public string? Id { get; init; }
	}
}

/// <summary>Reads a document with the bounded GET of the environment client.</summary>
internal static class PrintableDocumentReader {

	/// <summary>
	/// Reads the body of <paramref name="url"/> once, bounded by <see cref="PrintableDocumentFormat.MaxDocumentBytes"/>.
	/// clio adds no retry: the transport's session-recovery retry is the only one.
	/// </summary>
	/// <exception cref="InvalidOperationException">The client cannot stream, the body is too large, or the read timed
	/// out.</exception>
	internal static byte[] Read(IApplicationClient applicationClient, string url, int timeout) {
		if (applicationClient is not ICreatioApplicationClient client) {
			throw new InvalidOperationException(
				"This environment's client cannot read a bounded response, so the document is not downloaded.");
		}
		try {
			return client.ExecuteGetRequestBoundedAsync(url, PrintableDocumentFormat.MaxDocumentBytes, timeout)
				.GetAwaiter().GetResult();
		}
		catch (ResponseTooLargeException) {
			throw new InvalidOperationException(
				$"The document is larger than {PrintableDocumentFormat.MaxDocumentBytes:N0} bytes, so it was not downloaded.");
		}
		catch (TimeoutException) {
			throw new InvalidOperationException($"The environment did not deliver the document within {timeout / 1000} s.");
		}
	}
}

/// <summary>CLI adapter of <see cref="IPrintableTemplateUploader"/>.</summary>
public sealed class UploadPrintableTemplateCommand(IPrintableTemplateUploader uploader, ILogger logger)
	: Command<UploadPrintableTemplateOptions> {

	/// <inheritdoc />
	public override int Execute(UploadPrintableTemplateOptions options) {
		logger.WriteInfo(JsonSerializer.Serialize(Upload(options)));
		return 0;
	}

	/// <summary>Runs the upload for the CLI and the MCP tool.</summary>
	public PrintableFileReceipt Upload(UploadPrintableTemplateOptions options) =>
		uploader.Upload(options.PrintableId, options.FileName);
}

/// <summary>CLI adapter of <see cref="IPrintableTemplateDownloader"/>.</summary>
public sealed class DownloadPrintableTemplateCommand(IPrintableTemplateDownloader downloader, ILogger logger)
	: Command<DownloadPrintableTemplateOptions> {

	/// <inheritdoc />
	public override int Execute(DownloadPrintableTemplateOptions options) {
		logger.WriteInfo(JsonSerializer.Serialize(Download(options)));
		return 0;
	}

	/// <summary>Runs the download for the CLI and the MCP tool.</summary>
	public PrintableFileReceipt Download(DownloadPrintableTemplateOptions options) =>
		downloader.Download(options.PrintableId, options.FileName);
}

/// <summary>CLI adapter of <see cref="IPrintableReportGenerator"/>.</summary>
public sealed class GeneratePrintableCommand(IPrintableReportGenerator generator, ILogger logger)
	: Command<GeneratePrintableOptions> {

	/// <inheritdoc />
	public override int Execute(GeneratePrintableOptions options) {
		logger.WriteInfo(JsonSerializer.Serialize(Generate(options)));
		return 0;
	}

	/// <summary>Runs the generation for the CLI and the MCP tool.</summary>
	public PrintableFileReceipt Generate(GeneratePrintableOptions options) =>
		generator.Generate(options.PrintableId, options.RecordId, options.FileName);
}
