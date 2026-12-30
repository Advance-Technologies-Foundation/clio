#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command.MobileModules;

/// <summary>Reads the <c>module-manifest.json</c> files of the mobile remote modules in a workspace.</summary>
public interface IMobileModuleManifestReader {

	/// <summary>
	/// Reads <c>packages/*/Files/src/mobile/*/module-manifest.json</c> of a workspace. A manifest with an unknown
	/// <c>manifestVersion</c> or invalid content is left out and named in <see cref="MobileModuleManifestSet.Warnings"/>,
	/// and so is a linked folder or file below <c>packages</c>.
	/// </summary>
	/// <param name="workspacePath">
	/// The workspace, or a folder inside it. Blank: the workspace is searched from the current directory upwards.
	/// </param>
	/// <returns>The manifests, or <see cref="MobileModuleManifestSet.Error"/> when the given path is no workspace.</returns>
	MobileModuleManifestSet Read(string? workspacePath);
}

/// <inheritdoc cref="IMobileModuleManifestReader"/>
public sealed partial class MobileModuleManifestReader : IMobileModuleManifestReader {

	internal const int SupportedManifestVersion = 1;
	internal const string ManifestFileName = "module-manifest.json";
	internal const string HttpMessage = "workspace-path is supported only by the local stdio MCP transport.";
	internal const string NonLocalMessage = "workspace-path must be a local path, not a network or a device path.";
	internal const string PassWorkspacePathAdvice = "Pass workspace-path with the root of the clio workspace.";
	internal const string HttpAdvice = "Module manifests are read only over the local stdio MCP transport.";
	internal const int MaxManifestBytes = 256 * 1024;

	private const string PackagesFolderName = "packages";
	private const string UnsupportedNamePlaceholder = "(unsupported name)";
	private const int MaxLinkHops = 8;

	private readonly IFileSystem _fileSystem;
	private readonly Func<McpHostTransportKind> _transportReader;

	/// <summary>Initializes a new instance of the <see cref="MobileModuleManifestReader"/> class.</summary>
	/// <param name="fileSystem">File system the workspace is on.</param>
	public MobileModuleManifestReader(IFileSystem fileSystem)
		: this(fileSystem, () => McpHostTransport.Current) {
	}

	internal MobileModuleManifestReader(IFileSystem fileSystem, Func<McpHostTransportKind> transportReader) {
		_fileSystem = fileSystem;
		_transportReader = transportReader;
	}

	/// <inheritdoc/>
	public MobileModuleManifestSet Read(string? workspacePath) {
		bool isExplicit = !string.IsNullOrWhiteSpace(workspacePath);
		// Over HTTP the folders of this machine are not the caller's: reading them would answer about someone else's files.
		if (_transportReader() == McpHostTransportKind.Http) {
			return isExplicit ? new MobileModuleManifestSet { Error = HttpMessage } : new MobileModuleManifestSet { NoWorkspaceAdvice = HttpAdvice };
		}
		// Opening a network path sends the credentials of this account to the server the path names.
		if (isExplicit && McpBodyFile.IsNetworkOrDevicePath(workspacePath!)) {
			return new MobileModuleManifestSet { Error = NonLocalMessage };
		}
		MobileModuleManifestSet notFound = isExplicit
			? NotAWorkspace(workspacePath!)
			: new MobileModuleManifestSet { NoWorkspaceAdvice = PassWorkspacePathAdvice };
		try {
			string start = PageOutputDirectoryResolver.ResolveFromCurrentDirectory(_fileSystem, isExplicit ? workspacePath : null);
			if (isExplicit && !McpBodyFile.HasLocalRoot(start, _fileSystem.Path)) {
				return new MobileModuleManifestSet { Error = NonLocalMessage };
			}
			string? root = _fileSystem.Directory.Exists(start)
				? PageOutputDirectoryResolver.FindWorkspaceRoot(_fileSystem, start)
				: null;
			return root is null ? notFound : ReadManifests(root);
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
				or ArgumentException or NotSupportedException) {
			return notFound;
		}
	}

	private static MobileModuleManifestSet NotAWorkspace(string workspacePath) => new() {
		Error = $"workspace-path '{workspacePath}' is not a clio workspace: no .clio/workspaceSettings.json there or above it."
	};

	private MobileModuleManifestSet ReadManifests(string root) {
		List<MobileModuleManifest> manifests = [];
		List<string> warnings = [];
		bool hasUnreadPaths = false;
		string packages = _fileSystem.Path.Combine(root, PackagesFolderName);
		if (LeadsToNetwork(packages)) {
			warnings.Add($"The folder '{PackagesFolderName}' is not read: it is a link that leads to a network path or cannot be followed.");
			return new MobileModuleManifestSet { WorkspaceRoot = root, Warnings = warnings, HasUnreadPaths = true };
		}
		foreach (string module in GetDirectories(packages).SelectMany(GetModules)) {
			string path = _fileSystem.Path.Combine(module, ManifestFileName);
			if (IsSkippedLink(path) || !_fileSystem.File.Exists(path)) {
				continue;
			}
			string relativePath = GetDisplayPath(path);
			try {
				manifests.Add(Parse(ReadText(path), relativePath));
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				warnings.Add($"The module manifest '{relativePath}' is not used: {DescribeReadFailure(exception)}");
				hasUnreadPaths = true;
			} catch (InvalidManifestException exception) {
				warnings.Add($"The module manifest '{relativePath}' is not used: {exception.Message}");
			} catch (Exception exception) when (exception is JsonException or InvalidOperationException) {
				// The message of the parser can quote the file, and an agent reads the warning.
				warnings.Add($"The module manifest '{relativePath}' is not used: the content is not valid JSON{DescribePosition(exception)}.");
			}
		}
		return new MobileModuleManifestSet {
			WorkspaceRoot = root, Manifests = manifests, Warnings = warnings, HasUnreadPaths = hasUnreadPaths
		};

		IEnumerable<string> GetModules(string package) {
			// One level at a time: asking about a folder behind a link already opens the target of the link.
			string folder = package;
			foreach (string name in new[] { "Files", "src", "mobile" }) {
				folder = _fileSystem.Path.Combine(folder, name);
				if (IsSkippedLink(folder)) {
					return [];
				}
			}
			return GetDirectories(folder);
		}

		List<string> GetDirectories(string path) {
			try {
				return _fileSystem.Directory.Exists(path)
					? _fileSystem.Directory.GetDirectories(path).Order(StringComparer.Ordinal)
						.Where(directory => !IsSkippedLink(directory)).ToList()
					: [];
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				warnings.Add($"The folder '{GetDisplayPath(path)}' is not read: {DescribeReadFailure(exception)}");
				hasUnreadPaths = true;
				return [];
			}
		}

		bool IsSkippedLink(string path) {
			if (!FileSystemLinks.IsLink(_fileSystem, path)) {
				return false;
			}
			warnings.Add($"'{GetDisplayPath(path)}' is not read: it is a link.");
			hasUnreadPaths = true;
			return true;
		}

		// Folder names come from the package too, so they follow the rule for names.
		string GetDisplayPath(string path) =>
			string.Join('/', _fileSystem.Path.GetRelativePath(root, path).Replace('\\', '/').Split('/')
				.Select(name => IsName(name) ? name : UnsupportedNamePlaceholder));
	}

	// The message of the exception repeats the full path, with the folder names as they are.
	private static string DescribeReadFailure(Exception exception) =>
		exception is UnauthorizedAccessException ? "access is denied." : "it cannot be read.";

	private static string DescribePosition(Exception exception) =>
		exception is JsonException { LineNumber: { } line } ? $" (line {line + 1})" : string.Empty;

	// The packages folder may be a link, for example to another drive, but not to a server.
	private bool LeadsToNetwork(string packages) {
		try {
			string link = packages;
			string remainder = string.Empty;
			for (int hop = 0; hop < MaxLinkHops; hop++) {
				if (GetLinkTarget(link) is not { } target) {
					return false;
				}
				if (McpBodyFile.IsNetworkOrDevicePath(target)) {
					return true;
				}
				string next = _fileSystem.Path.GetFullPath(
					_fileSystem.Path.Combine(_fileSystem.Path.GetDirectoryName(link) ?? string.Empty, target, remainder));
				if (FindFirstLink(next) is not { } found) {
					return false;
				}
				(link, remainder) = found;
			}
			return true;
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return true;
		}
	}

	// From the root down: asking about a folder behind a link already opens the target of the link.
	private (string Link, string Remainder)? FindFirstLink(string path) {
		string folder = _fileSystem.Path.GetPathRoot(path) ?? string.Empty;
		string[] names = path[folder.Length..].Split(
			[_fileSystem.Path.DirectorySeparatorChar, _fileSystem.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i < names.Length; i++) {
			folder = _fileSystem.Path.Combine(folder, names[i]);
			if (GetLinkTarget(folder) is not null) {
				return (folder, _fileSystem.Path.Combine(names[(i + 1)..]));
			}
		}
		return null;
	}

	private string? GetLinkTarget(string path) => _fileSystem.DirectoryInfo.New(path).LinkTarget;

	private string ReadText(string path) {
		using Stream stream = _fileSystem.File.OpenRead(path);
		if (stream.Length > MaxManifestBytes) {
			throw new InvalidManifestException($"the file is larger than {MaxManifestBytes / 1024} KB.");
		}
		using StreamReader reader = new(stream);
		return reader.ReadToEnd();
	}

	private static MobileModuleManifest Parse(string json, string filePath) {
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement root = document.RootElement;
		if (root.ValueKind != JsonValueKind.Object) {
			throw new InvalidManifestException("the content is not a JSON object.");
		}
		if (!root.TryGetProperty("manifestVersion", out JsonElement version)
			|| version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number)) {
			throw new InvalidManifestException("manifestVersion is not a whole number.");
		}
		if (number != SupportedManifestVersion) {
			throw new InvalidManifestException(
				$"manifestVersion {number} is not supported, this clio reads version {SupportedManifestVersion}. Update clio.");
		}
		return new MobileModuleManifest(filePath, ReadName(root, "module"), ReadViewElements(root));
	}

	private static List<MobileViewElementDeclaration>? ReadViewElements(JsonElement root) =>
		ReadArray(root, "viewElements")?.Select(element => {
			if (element.ValueKind != JsonValueKind.Object || ReadName(element, "type") is not { } type) {
				throw new InvalidManifestException("an entry of viewElements has no type.");
			}
			return new MobileViewElementDeclaration(type, ReadNames(element, "inputs"), ReadNames(element, "outputs"));
		}).ToList();

	private static List<string>? ReadNames(JsonElement element, string property) =>
		ReadArray(element, property)?.Select(name => name.ValueKind == JsonValueKind.String && IsName(name.GetString()!)
			? name.GetString()!
			: throw new InvalidManifestException($"{property} is not a list of names.")).ToList();

	private static IEnumerable<JsonElement>? ReadArray(JsonElement element, string property) {
		if (!element.TryGetProperty(property, out JsonElement value)) {
			return null;
		}
		return value.ValueKind == JsonValueKind.Array
			? value.EnumerateArray()
			: throw new InvalidManifestException($"{property} is not a list.");
	}

	private static string? ReadName(JsonElement element, string property) {
		if (!element.TryGetProperty(property, out JsonElement value)) {
			return null;
		}
		return value.ValueKind == JsonValueKind.String && IsName(value.GetString()!)
			? value.GetString()
			: throw new InvalidManifestException($"{property} is not a name.");
	}

	// An agent reads the names, and a package can come from anyone: free text in a name could pass for an instruction.
	private static bool IsName(string text) => NamePattern().IsMatch(text);

	[GeneratedRegex(@"^[\p{L}\p{Nd}_$@.:/-]{1,128}\z", RegexOptions.CultureInvariant)]
	private static partial Regex NamePattern();

	private sealed class InvalidManifestException(string message) : Exception(message);
}
