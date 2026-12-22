using System.IO.Compression;
using System.Security.Cryptography;
using Clio.Mcp.E2E.Support.Configuration;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>
/// Benchmark seam: replaces ONLY the stdio MCP server the suite talks to with another server that
/// answers clio's MCP contracts (creatio-mcp-go). Every clio CLI arrange step, the HTTP server
/// sessions and the raw process fixtures keep running clio, so two runs of the same commit differ in
/// the server under test and in nothing else.
/// </summary>
/// <remarks>
/// Off unless <c>McpE2E__McpServerProcessPath</c> (a local executable) or
/// <c>McpE2E__McpServerArchiveUrl</c> with <c>McpE2E__McpServerArchiveSha256</c> (a zip holding one
/// <c>.exe</c>) is set.
/// </remarks>
internal static class ExternalMcpServer {
	private static string? _executablePath;

	/// <summary>
	/// Resolves the executable once, before any fixture starts, so a download never counts as server
	/// start time. Throws when the archive cannot be fetched or verified: falling back to clio would
	/// measure clio twice and look like "no difference".
	/// </summary>
	public static async Task PrepareAsync(McpE2ESettings settings, CancellationToken cancellationToken) {
		if (!string.IsNullOrWhiteSpace(settings.McpServerProcessPath)) {
			_executablePath = Path.GetFullPath(settings.McpServerProcessPath);
			if (!File.Exists(_executablePath)) {
				throw new FileNotFoundException("McpE2E:McpServerProcessPath does not exist.", _executablePath);
			}
			return;
		}
		if (string.IsNullOrWhiteSpace(settings.McpServerArchiveUrl)) {
			return;
		}
		if (string.IsNullOrWhiteSpace(settings.McpServerArchiveSha256)) {
			throw new InvalidOperationException("McpE2E:McpServerArchiveUrl needs McpE2E:McpServerArchiveSha256.");
		}

		using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };
		byte[] archive = await http.GetByteArrayAsync(settings.McpServerArchiveUrl, cancellationToken);
		string actual = Convert.ToHexString(SHA256.HashData(archive));
		if (!string.Equals(actual, settings.McpServerArchiveSha256.Trim(), StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(
				$"MCP server archive checksum mismatch: expected {settings.McpServerArchiveSha256}, got {actual}.");
		}

		string directory = Path.Combine(AppContext.BaseDirectory, "external-mcp-server");
		Directory.CreateDirectory(directory);
		using ZipArchive zip = new(new MemoryStream(archive), ZipArchiveMode.Read);
		ZipArchiveEntry entry = zip.Entries.Single(candidate =>
			candidate.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
		string target = Path.Combine(directory, entry.Name);
		entry.ExtractToFile(target, overwrite: true);
		_executablePath = target;
	}

	/// <summary>
	/// Returns the external server's descriptor, or <paramref name="clio"/> unchanged when none is
	/// configured. The working directory stays clio's, so relative output paths are the same.
	/// </summary>
	public static ClioProcessDescriptor Substitute(ClioProcessDescriptor clio) =>
		_executablePath is null
			? clio
			: new ClioProcessDescriptor(Command: _executablePath, Arguments: [], WorkingDirectory: clio.WorkingDirectory);
}
