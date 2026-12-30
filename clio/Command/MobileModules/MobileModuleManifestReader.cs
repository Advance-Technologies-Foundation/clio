#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command.MobileModules;

/// <summary>Reads the <c>module-manifest.json</c> files of the mobile remote modules in a workspace.</summary>
public interface IMobileModuleManifestReader {

	/// <summary>
	/// Reads <c>packages/*/Files/src/mobile/*/module-manifest.json</c> of a workspace. A manifest with an unknown
	/// <c>manifestVersion</c> or invalid content is left out and named in <see cref="MobileModuleManifestSet.Warnings"/>.
	/// </summary>
	/// <param name="workspacePath">
	/// The workspace, or a folder inside it. Blank: the workspace is searched from the current directory upwards.
	/// </param>
	/// <returns>The manifests, or <see cref="MobileModuleManifestSet.Error"/> when the given path is no workspace.</returns>
	MobileModuleManifestSet Read(string? workspacePath);
}

/// <inheritdoc cref="IMobileModuleManifestReader"/>
public sealed class MobileModuleManifestReader : IMobileModuleManifestReader {

	internal const int SupportedManifestVersion = 1;
	internal const string ManifestFileName = "module-manifest.json";
	internal const string HttpMessage = "workspace-path is supported only by the local stdio MCP transport.";
	internal const string NonLocalMessage = "workspace-path must be a local path, not a network or a device path.";
	internal const string PassWorkspacePathAdvice = "Pass workspace-path with the root of the clio workspace.";

	private const string PackagesFolderName = "packages";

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
			return isExplicit ? new MobileModuleManifestSet { Error = HttpMessage } : new MobileModuleManifestSet();
		}
		// Opening a network path sends the credentials of this account to the server the path names.
		if (isExplicit && McpBodyFile.IsNetworkOrDevicePath(workspacePath!)) {
			return new MobileModuleManifestSet { Error = NonLocalMessage };
		}
		try {
			string start = ResolveStart(isExplicit ? workspacePath : null);
			if (isExplicit && !McpBodyFile.HasLocalRoot(start, _fileSystem.Path)) {
				return new MobileModuleManifestSet { Error = NonLocalMessage };
			}
			string? root = _fileSystem.Directory.Exists(start)
				? PageOutputDirectoryResolver.FindWorkspaceRoot(_fileSystem, start)
				: null;
			if (root is not null) {
				return ReadManifests(root);
			}
			return isExplicit
				? NotAWorkspace(workspacePath!)
				: new MobileModuleManifestSet { NoWorkspaceAdvice = PassWorkspacePathAdvice };
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
				or ArgumentException or NotSupportedException) {
			return isExplicit
				? NotAWorkspace(workspacePath!)
				: new MobileModuleManifestSet { NoWorkspaceAdvice = PassWorkspacePathAdvice };
		}
	}

	private static MobileModuleManifestSet NotAWorkspace(string workspacePath) => new() {
		Error = $"workspace-path '{workspacePath}' is not a clio workspace: no .clio/workspaceSettings.json there or above it."
	};

	private string ResolveStart(string? workspacePath) {
		// The MCP workspace tools change the current directory of the process under this lock.
		lock (McpToolExecutionLock.CwdLock) {
			return workspacePath is null
				? _fileSystem.Directory.GetCurrentDirectory()
				: _fileSystem.Path.GetFullPath(workspacePath);
		}
	}

	private MobileModuleManifestSet ReadManifests(string root) {
		List<MobileModuleManifest> manifests = [];
		List<string> warnings = [];
		foreach (string path in FindManifestFiles(root)) {
			string relativePath = _fileSystem.Path.GetRelativePath(root, path).Replace('\\', '/');
			try {
				manifests.Add(Parse(_fileSystem.File.ReadAllText(path), relativePath));
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
					or JsonException or InvalidManifestException) {
				warnings.Add($"The module manifest '{relativePath}' is not used: {exception.Message}");
			}
		}
		return new MobileModuleManifestSet { WorkspaceRoot = root, Manifests = manifests, Warnings = warnings };
	}

	private IEnumerable<string> FindManifestFiles(string root) =>
		GetDirectories(_fileSystem.Path.Combine(root, PackagesFolderName))
			.SelectMany(package => GetDirectories(_fileSystem.Path.Combine(package, "Files", "src", "mobile")))
			.Select(module => _fileSystem.Path.Combine(module, ManifestFileName))
			.Where(_fileSystem.File.Exists);

	private IEnumerable<string> GetDirectories(string path) =>
		_fileSystem.Directory.Exists(path)
			? _fileSystem.Directory.GetDirectories(path).Order(StringComparer.Ordinal)
			: [];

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
		return new MobileModuleManifest(filePath, ReadString(root, "module"), ReadViewElements(root));
	}

	private static List<MobileViewElementDeclaration>? ReadViewElements(JsonElement root) =>
		ReadArray(root, "viewElements")?.Select(element => {
			if (element.ValueKind != JsonValueKind.Object || ReadString(element, "type") is not { Length: > 0 } type) {
				throw new InvalidManifestException("an entry of viewElements has no type.");
			}
			return new MobileViewElementDeclaration(type, ReadNames(element, "inputs"), ReadNames(element, "outputs"));
		}).ToList();

	private static List<string>? ReadNames(JsonElement element, string property) =>
		ReadArray(element, property)?.Select(name => name.ValueKind == JsonValueKind.String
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

	private static string? ReadString(JsonElement element, string property) {
		if (!element.TryGetProperty(property, out JsonElement value)) {
			return null;
		}
		return value.ValueKind == JsonValueKind.String
			? value.GetString()
			: throw new InvalidManifestException($"{property} is not a string.");
	}

	private sealed class InvalidManifestException(string message) : Exception(message);
}
