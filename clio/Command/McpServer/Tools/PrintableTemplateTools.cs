using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Tools;

/// <summary>Long-tail MCP adapter of <c>upload-printable-template</c>.</summary>
[McpServerToolType]
public sealed class UploadPrintableTemplateTool(ILogger logger, IToolCommandResolver commandResolver, ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<UploadPrintableTemplateOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "upload-printable-template";

	/// <summary>Uploads a .docx file as the template of an MS Word printable.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
	[McpToolExecution(Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall, OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Uploads a printable template. " +
		"Replaces the template of the MS Word printable printable-id with the .docx at the absolute file-name, in one request, as the printable designer does. " +
		"Needs forms authentication (login and password); the file must exist, be a .docx and fit the smaller of 10 MB and FileImportMaxFileSize. " +
		"Returns file-name, byte-count, format and sha256, never content. Find printable-id with list-printables (its templateId). " +
		"For MS Word printables, read get-guidance name=word-printable.")]
	public PrintableFileResult Upload([Required] UploadPrintableTemplateArgs args) {
		if (FindHostFileError(ToolName) is { } refusal) {
			return PrintableFileResult.Failure(refusal);
		}
		if (args is null) {
			return PrintableFileResult.Failure("Arguments are required.");
		}
		string? argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData,
			UploadPrintableTemplateArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return PrintableFileResult.Failure(argumentError);
		}
		if (!PrintableToolPaths.IsLocalAbsolutePath(args.FileName)) {
			return PrintableFileResult.Failure("file-name must be the local absolute path of an existing .docx file; a network share or device path is refused.");
		}
		if (IsTargetSiteMissing(args.EnvironmentName) || string.IsNullOrWhiteSpace(args.PrintableId)) {
			return PrintableFileResult.Failure("environment-name and printable-id are required.");
		}
		UploadPrintableTemplateOptions options = new() {
			Environment = args.EnvironmentName, PrintableId = args.PrintableId, FileName = args.FileName
		};
		return ExecuteResolved<UploadPrintableTemplateCommand, PrintableFileResult>(options,
			command => PrintableFileResult.Success("Printable template uploaded.", command.Upload(options)),
			PrintableFileResult.Failure);
	}
}

/// <summary>Long-tail MCP adapter of <c>download-printable-template</c>.</summary>
[McpServerToolType]
public sealed class DownloadPrintableTemplateTool(ILogger logger, IToolCommandResolver commandResolver, ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<DownloadPrintableTemplateOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "download-printable-template";

	/// <summary>Saves the .docx template of an MS Word printable to a new file.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall, OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Saves a printable template. " +
		"Writes the .docx template of the MS Word printable printable-id to a new absolute file-name in an existing directory; never overwrites. " +
		"Refuses an empty template and an answer that is not a .docx, leaving no file. " +
		"Returns file-name, byte-count, format and sha256, never content. Find printable-id with list-printables (its templateId). " +
		"For MS Word printables, read get-guidance name=word-printable.")]
	public PrintableFileResult Download([Required] DownloadPrintableTemplateArgs args) {
		if (FindHostFileError(ToolName) is { } refusal) {
			return PrintableFileResult.Failure(refusal);
		}
		if (args is null) {
			return PrintableFileResult.Failure("Arguments are required.");
		}
		string? argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData,
			DownloadPrintableTemplateArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return PrintableFileResult.Failure(argumentError);
		}
		if (!PrintableToolPaths.IsLocalAbsolutePath(args.FileName)) {
			return PrintableFileResult.Failure("file-name must be a local absolute path including the destination filename; a network share or device path is refused.");
		}
		if (IsTargetSiteMissing(args.EnvironmentName) || string.IsNullOrWhiteSpace(args.PrintableId)) {
			return PrintableFileResult.Failure("environment-name and printable-id are required.");
		}
		DownloadPrintableTemplateOptions options = new() {
			Environment = args.EnvironmentName, PrintableId = args.PrintableId, FileName = args.FileName
		};
		return ExecuteResolved<DownloadPrintableTemplateCommand, PrintableFileResult>(options,
			command => PrintableFileResult.Success("Printable template saved.", command.Download(options)),
			PrintableFileResult.Failure);
	}
}

/// <summary>Long-tail MCP adapter of <c>generate-printable</c>.</summary>
[McpServerToolType]
public sealed class GeneratePrintableTool(ILogger logger, IToolCommandResolver commandResolver, ICredentialPassthroughToolGuard passthroughGuard = null)
	: BaseTool<GeneratePrintableOptions>(null, logger, commandResolver, passthroughGuard: passthroughGuard) {

	internal const string ToolName = "generate-printable";

	/// <summary>Generates an MS Word printable for one record and saves the document to a new file.</summary>
	[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
	[McpToolExecution(Location = McpToolExecutionLocation.Worker,
		Lifetime = McpToolExecutionLifetime.PerCall, OperationFamily = McpToolOperationFamily.None,
		BudgetPolicy = McpToolBudgetPolicy.ParentKillDefault,
		RequiresClientRequests = McpToolClientRequests.None, SharedFileResource = McpToolSharedFileResource.None)]
	[Description("Generates a printable. " +
		"Runs the MS Word printable printable-id for one record-id with the report service and writes the document to a new absolute file-name in an existing directory; never overwrites. " +
		"The format comes from the document: .pdf when the printable converts to PDF and the environment has a converter, else .docx. " +
		"Returns file-name, byte-count, format and sha256, never content. Find printable-id with list-printables (its templateId). " +
		"For MS Word printables, read get-guidance name=word-printable.")]
	public PrintableFileResult Generate([Required] GeneratePrintableArgs args) {
		if (FindHostFileError(ToolName) is { } refusal) {
			return PrintableFileResult.Failure(refusal);
		}
		if (args is null) {
			return PrintableFileResult.Failure("Arguments are required.");
		}
		string? argumentError = McpToolArgumentSupport.BuildUnknownArgumentError(args.ExtensionData,
			GeneratePrintableArgs.ValidArguments);
		if (!string.IsNullOrWhiteSpace(argumentError)) {
			return PrintableFileResult.Failure(argumentError);
		}
		if (!PrintableToolPaths.IsLocalAbsolutePath(args.FileName)) {
			return PrintableFileResult.Failure("file-name must be a local absolute path including the destination filename; a network share or device path is refused.");
		}
		if (IsTargetSiteMissing(args.EnvironmentName) || string.IsNullOrWhiteSpace(args.PrintableId)
			|| string.IsNullOrWhiteSpace(args.RecordId)) {
			return PrintableFileResult.Failure("environment-name, printable-id and record-id are required.");
		}
		GeneratePrintableOptions options = new() {
			Environment = args.EnvironmentName, PrintableId = args.PrintableId, RecordId = args.RecordId,
			FileName = args.FileName
		};
		return ExecuteResolved<GeneratePrintableCommand, PrintableFileResult>(options,
			command => PrintableFileResult.Success("Printable generated.", command.Generate(options)),
			PrintableFileResult.Failure);
	}
}

/// <summary>Arguments of <c>upload-printable-template</c>.</summary>
/// <param name="EnvironmentName">Registered Creatio environment.</param>
/// <param name="PrintableId">The printable id.</param>
/// <param name="FileName">Absolute path of the .docx file.</param>
public sealed record UploadPrintableTemplateArgs(
	[property: JsonPropertyName("environment-name"), Required, Description("Registered Creatio environment name.")] string EnvironmentName,
	[property: JsonPropertyName("printable-id"), Required, Description(PrintableToolDescriptions.PrintableId)] string PrintableId,
	[property: JsonPropertyName("file-name"), Required, Description("Absolute path of an existing .docx file.")] string FileName) {

	internal const string ValidArguments = "Valid: environment-name, printable-id, file-name.";

	/// <summary>Unknown arguments, refused with the valid names.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>Arguments of <c>download-printable-template</c>.</summary>
/// <param name="EnvironmentName">Registered Creatio environment.</param>
/// <param name="PrintableId">The printable id.</param>
/// <param name="FileName">Absolute destination path.</param>
public sealed record DownloadPrintableTemplateArgs(
	[property: JsonPropertyName("environment-name"), Required, Description("Registered Creatio environment name.")] string EnvironmentName,
	[property: JsonPropertyName("printable-id"), Required, Description(PrintableToolDescriptions.PrintableId)] string PrintableId,
	[property: JsonPropertyName("file-name"), Required, Description(PrintableToolDescriptions.Destination)] string FileName) {

	internal const string ValidArguments = "Valid: environment-name, printable-id, file-name.";

	/// <summary>Unknown arguments, refused with the valid names.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>Arguments of <c>generate-printable</c>.</summary>
/// <param name="EnvironmentName">Registered Creatio environment.</param>
/// <param name="PrintableId">The printable id.</param>
/// <param name="RecordId">The record id.</param>
/// <param name="FileName">Absolute destination path.</param>
public sealed record GeneratePrintableArgs(
	[property: JsonPropertyName("environment-name"), Required, Description("Registered Creatio environment name.")] string EnvironmentName,
	[property: JsonPropertyName("printable-id"), Required, Description(PrintableToolDescriptions.PrintableId)] string PrintableId,
	[property: JsonPropertyName("record-id"), Required, Description("Id of a record of the printable's entity, a GUID.")] string RecordId,
	[property: JsonPropertyName("file-name"), Required, Description(PrintableToolDescriptions.Destination + " The format comes from the document, not from the extension.")] string FileName) {

	internal const string ValidArguments = "Valid: environment-name, printable-id, record-id, file-name.";

	/// <summary>Unknown arguments, refused with the valid names.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? ExtensionData { get; init; }
}

/// <summary>The path rule of the printable template tools.</summary>
internal static class PrintableToolPaths {

	/// <summary>
	/// Accepts a fully qualified path on a local drive, and refuses a UNC share (<c>\\host\share</c>) and a device path
	/// (<c>\\?\</c>, <c>\\.\</c>, <c>\??\</c>). The tools read and write files for an agent: a share would send
	/// environment data off the machine, and on Windows the user's credentials with it.
	/// </summary>
	/// <remarks>
	/// Windows treats any two leading separators as a share, so <c>/\host\share</c> and <c>\/host/share</c> are refused
	/// like <c>\\host\share</c>; the normalized path is checked as well, because that is what the tools open.
	/// </remarks>
	/// <param name="path">The <c>file-name</c> argument.</param>
	/// <returns><see langword="true"/> when the path is absolute and local.</returns>
	internal static bool IsLocalAbsolutePath(string? path) {
		if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathFullyQualified(path) || IsShareOrDevice(path)) {
			return false;
		}
		try {
			return !IsShareOrDevice(System.IO.Path.GetFullPath(path));
		}
		catch (System.Exception exception) when (exception is System.ArgumentException or System.NotSupportedException
			or System.IO.PathTooLongException or System.Security.SecurityException) {
			return false;
		}
	}

	private static bool IsShareOrDevice(string path) =>
		(path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]))
		|| path.StartsWith(@"\??\", System.StringComparison.Ordinal);

	private static bool IsSeparator(char value) => value is '\\' or '/';
}

/// <summary>Argument descriptions shared by the printable template tools.</summary>
internal static class PrintableToolDescriptions {

	/// <summary>Description of <c>printable-id</c>.</summary>
	internal const string PrintableId = "Id of the MS Word printable (SysModuleReport.Id), a GUID: the templateId list-printables returns.";

	/// <summary>Description of a destination <c>file-name</c>.</summary>
	internal const string Destination = "Absolute path of a new file in an existing directory; an existing file is refused.";
}

/// <summary>Result of a printable template tool: what was transferred, never the content.</summary>
/// <param name="ExitCode">Zero on success; nonzero on failure.</param>
/// <param name="Output">Information or error diagnostics.</param>
/// <param name="FileName">Absolute path of the file read or written, on success.</param>
/// <param name="ByteCount">Size of the file in bytes, on success.</param>
/// <param name="Format">The document format, docx or pdf, on success.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the file, on success.</param>
public sealed record PrintableFileResult(
	[property: JsonPropertyName("exit-code")] int ExitCode,
	[property: JsonPropertyName("execution-log-messages")] LogMessage[] Output,
	[property: JsonPropertyName("file-name")] string? FileName,
	[property: JsonPropertyName("byte-count")] long? ByteCount,
	[property: JsonPropertyName("format")] string? Format,
	[property: JsonPropertyName("sha256")] string? Sha256) {

	/// <summary>Builds a success result from a receipt.</summary>
	internal static PrintableFileResult Success(string message, PrintableFileReceipt receipt) =>
		new(0, [new InfoMessage(message)], receipt.FileName, receipt.ByteCount, receipt.Format, receipt.Sha256);

	/// <summary>Builds a failure result; the message is redacted.</summary>
	internal static PrintableFileResult Failure(string message) =>
		new(1, [new ErrorMessage(SensitiveErrorTextRedactor.Redact(message))], null, null, null, null);
}
