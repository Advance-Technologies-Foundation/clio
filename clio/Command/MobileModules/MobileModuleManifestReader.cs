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
		if (isExplicit && LocalPaths.IsNetworkOrDevicePath(workspacePath!)) {
			return new MobileModuleManifestSet { Error = NonLocalMessage };
		}
		MobileModuleManifestSet notFound = isExplicit
			? NotAWorkspace(workspacePath!)
			: new MobileModuleManifestSet { NoWorkspaceAdvice = PassWorkspacePathAdvice };
		try {
			string start = PageOutputDirectoryResolver.ResolveFromCurrentDirectory(_fileSystem, isExplicit ? workspacePath : null);
			if (isExplicit && !LocalPaths.HasLocalRoot(start, _fileSystem.Path)) {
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
		string packages = _fileSystem.Path.Combine(root, PackagesFolderName);
		if (IsUnsafeLink(packages)) {
			return new MobileModuleManifestSet {
				WorkspaceRoot = root, HasUnreadPaths = true,
				Warnings = [$"The folder '{PackagesFolderName}' is not read: it is a link, and its target has to be a full local path without another link."]
			};
		}
		ManifestScan scan = new(_fileSystem, root);
		List<MobileModuleManifest> manifests = scan.GetDirectories(packages).SelectMany(scan.GetModules)
			.Select(scan.ReadManifest).OfType<MobileModuleManifest>().ToList();
		return new MobileModuleManifestSet {
			WorkspaceRoot = root, Manifests = manifests, Warnings = scan.Warnings, HasUnreadPaths = scan.HasUnreadPaths
		};
	}

	// The message of the exception repeats the full path, with the folder names as they are.
	private static string DescribeReadFailure(Exception exception) =>
		exception is UnauthorizedAccessException ? "access is denied." : "it cannot be read.";

	private static string DescribePosition(Exception exception) =>
		exception is JsonException { LineNumber: { } line } ? $" (line {line + 1})" : string.Empty;

	// Opening a path on a server sends the credentials of this account to it. So a linked packages folder is read only when
	// the target is a full local path, and no folder on the way is another link, checked from the root down.
	private bool IsUnsafeLink(string packages) {
		try {
			if (_fileSystem.DirectoryInfo.New(packages).LinkTarget is not { } target) {
				return FileSystemLinks.IsLink(_fileSystem, packages);
			}
			if (LocalPaths.IsNetworkOrDevicePath(target) || !_fileSystem.Path.IsPathFullyQualified(target)
					|| !LocalPaths.HasLocalRoot(target, _fileSystem.Path)) {
				return true;
			}
			string folder = _fileSystem.Path.GetPathRoot(target)!;
			foreach (string name in target[folder.Length..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)) {
				folder = _fileSystem.Path.Combine(folder, name);
				// .NET drops a dot or a space at the end of a name, so it would check another folder than Windows opens.
				if (name[^1] is '.' or ' ' || FileSystemLinks.IsLink(_fileSystem, folder)) {
					return true;
				}
			}
			return false;
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return true;
		}
	}

	private static MobileModuleManifest Parse(string json, string filePath) {
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement root = document.RootElement;
		if (root.ValueKind != JsonValueKind.Object) {
			throw new InvalidDataException("the content is not a JSON object.");
		}
		if (!root.TryGetProperty("manifestVersion", out JsonElement version)
			|| version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number)) {
			throw new InvalidDataException("manifestVersion is not a whole number.");
		}
		if (number != SupportedManifestVersion) {
			throw new InvalidDataException(
				$"manifestVersion {number} is not supported, this clio reads version {SupportedManifestVersion}. Update clio.");
		}
		return new MobileModuleManifest(filePath, ReadName(root, "module"), ReadViewElements(root));
	}

	private static List<MobileViewElementDeclaration>? ReadViewElements(JsonElement root) =>
		ReadArray(root, "viewElements")?.Select(element => {
			if (element.ValueKind != JsonValueKind.Object || ReadName(element, "type") is not { } type) {
				throw new InvalidDataException("an entry of viewElements has no type.");
			}
			return new MobileViewElementDeclaration(type, ReadNames(element, "inputs"), ReadNames(element, "outputs"));
		}).ToList();

	private static List<string>? ReadNames(JsonElement element, string property) =>
		ReadArray(element, property)?.Select(name => name.ValueKind == JsonValueKind.String && IsName(name.GetString()!)
			? name.GetString()!
			: throw new InvalidDataException($"{property} is not a list of names.")).ToList();

	private static IEnumerable<JsonElement>? ReadArray(JsonElement element, string property) {
		if (!element.TryGetProperty(property, out JsonElement value)) {
			return null;
		}
		return value.ValueKind == JsonValueKind.Array
			? value.EnumerateArray()
			: throw new InvalidDataException($"{property} is not a list.");
	}

	private static string? ReadName(JsonElement element, string property) {
		if (!element.TryGetProperty(property, out JsonElement value)) {
			return null;
		}
		return value.ValueKind == JsonValueKind.String && IsName(value.GetString()!)
			? value.GetString()
			: throw new InvalidDataException($"{property} is not a name.");
	}

	// An agent reads the names, and a package can come from anyone: free text in a name could pass for an instruction.
	private static bool IsName(string text) => NamePattern().IsMatch(text);

	[GeneratedRegex(@"^[\p{L}\p{Nd}_$@.:/-]{1,128}\z", RegexOptions.CultureInvariant)]
	private static partial Regex NamePattern();

	/// <summary>One walk over the packages of a workspace; it collects what was not read, and why.</summary>
	private sealed class ManifestScan(IFileSystem fileSystem, string root) {

		private readonly List<string> _warnings = [];

		internal IReadOnlyList<string> Warnings => _warnings;

		internal bool HasUnreadPaths { get; private set; }

		internal IReadOnlyList<string> GetDirectories(string path) {
			try {
				return fileSystem.Directory.Exists(path)
					? fileSystem.Directory.GetDirectories(path).Order(StringComparer.Ordinal)
						.Where(directory => !IsSkippedLink(directory)).ToList()
					: [];
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				AddUnread($"The folder '{GetDisplayPath(path)}' is not read: {DescribeReadFailure(exception)}");
				return [];
			}
		}

		internal IReadOnlyList<string> GetModules(string package) {
			// One level at a time: asking about a folder behind a link already opens the target of the link.
			string folder = package;
			foreach (string name in new[] { "Files", "src", "mobile" }) {
				folder = fileSystem.Path.Combine(folder, name);
				if (IsSkippedLink(folder)) {
					return [];
				}
			}
			return GetDirectories(folder);
		}

		/// <summary>Reads the manifest of a module folder; <see langword="null"/> when there is none or it is not used.</summary>
		internal MobileModuleManifest? ReadManifest(string module) {
			string path = fileSystem.Path.Combine(module, ManifestFileName);
			if (IsSkippedLink(path) || !fileSystem.File.Exists(path)) {
				return null;
			}
			string displayPath = GetDisplayPath(path);
			string notUsed = $"The module manifest '{displayPath}' is not used: ";
			try {
				return Parse(ReadText(path), displayPath);
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				AddUnread(notUsed + DescribeReadFailure(exception));
			} catch (InvalidDataException exception) {
				_warnings.Add(notUsed + exception.Message);
			} catch (Exception exception) when (exception is JsonException or InvalidOperationException) {
				// The message of the parser can quote the file, and an agent reads the warning.
				_warnings.Add($"{notUsed}the content is not valid JSON{DescribePosition(exception)}.");
			}
			return null;
		}

		private string ReadText(string path) {
			using Stream stream = fileSystem.File.OpenRead(path);
			if (stream.Length > MaxManifestBytes) {
				throw new InvalidDataException($"the file is larger than {MaxManifestBytes / 1024} KB.");
			}
			using StreamReader reader = new(stream);
			return reader.ReadToEnd();
		}

		private bool IsSkippedLink(string path) {
			if (!FileSystemLinks.IsLink(fileSystem, path)) {
				return false;
			}
			AddUnread($"'{GetDisplayPath(path)}' is not read: it is a link.");
			return true;
		}

		private void AddUnread(string warning) {
			_warnings.Add(warning);
			HasUnreadPaths = true;
		}

		// Folder names come from the package too, so they follow the rule for names.
		private string GetDisplayPath(string path) =>
			string.Join('/', fileSystem.Path.GetRelativePath(root, path).Replace('\\', '/').Split('/')
				.Select(name => IsName(name) ? name : UnsupportedNamePlaceholder));
	}
}
