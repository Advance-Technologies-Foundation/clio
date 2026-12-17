using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Clio.Common.Skills;

/// <summary>
/// Default <see cref="ICursorPluginRuntimeInstaller"/> — a C# port of the toolkit
/// installer's <c>load_plugin_runtime_paths</c> + <c>copy_plugin_runtime_surface</c>, with the
/// <c>sources</c> assembly of its <c>build_plugin.assemble_paths</c>.
/// </summary>
/// <remarks>
/// A toolkit source checkout keeps its skills in layers (<c>toolkit/</c>, <c>portable/</c>), and its
/// <c>.release-manifest.json</c> maps each installed path to the source it is built from. A release tree is
/// already flat and has no <c>sources</c>. Both install the same flat tree, so the Cursor rule's probe of
/// the installed plugin sees the same layout either way.
/// </remarks>
public sealed class CursorPluginRuntimeInstaller(IFileSystem fileSystem) : ICursorPluginRuntimeInstaller {
	private const string ReleaseManifestFileName = ".release-manifest.json";
	private const string SourcesKey = "sources";

	private static readonly HashSet<string> SkippedNames = new(StringComparer.Ordinal) {
		"__pycache__",
		"node_modules"
	};

	private readonly IFileSystem _fileSystem = fileSystem;

	/// <inheritdoc />
	public void Install(string sourceRoot, string targetPluginDir) {
		ReleaseManifest manifest = LoadReleaseManifest(sourceRoot);
		_fileSystem.CreateDirectoryIfNotExists(targetPluginDir);

		foreach (string installedPath in manifest.RuntimePaths) {
			InstallOne(sourceRoot, targetPluginDir, installedPath, manifest.Sources);
		}
	}

	/// <summary>
	/// Installs one <c>plugin_runtime</c> path: its own repository path when it exists, with every source
	/// mapped under it laid over it, the shorter installed path first.
	/// </summary>
	private void InstallOne(string sourceRoot, string targetPluginDir, string installedPath,
		IReadOnlyDictionary<string, string> sources) {
		string ownSource = ResolveInside(sourceRoot, installedPath);
		string target = ResolveInside(targetPluginDir, installedPath);
		List<string> mapped = sources.Keys
			.Where(key => IsUnder(key, installedPath))
			.OrderBy(key => key.Count(c => c == '/'))
			.ThenBy(key => key, StringComparer.Ordinal)
			.ToList();

		string keptBeside = mapped.FirstOrDefault(key => key != installedPath && Exists(ResolveInside(sourceRoot, key)));
		if (keptBeside is not null) {
			throw new InvalidOperationException(
				$"Toolkit source at '{sourceRoot}' has '{keptBeside}' beside its source '{sources[keptBeside]}'; remove it.");
		}

		_fileSystem.DeleteDirectoryIfExists(target);
		// Missing own entries are skipped, matching the toolkit installer.
		CopyEntry(ownSource, target);
		foreach (string key in mapped) {
			string mappedSource = ResolveInside(sourceRoot, sources[key]);
			if (!Exists(mappedSource)) {
				throw new InvalidOperationException(
					$"{ReleaseManifestFileName} in '{sourceRoot}' maps '{key}' to missing source '{sources[key]}'.");
			}

			CopyEntry(mappedSource, ResolveInside(targetPluginDir, key));
		}
	}

	/// <summary>
	/// Copies a file, or merges a directory into <paramref name="target"/> keeping what is there.
	/// </summary>
	private void CopyEntry(string source, string target) {
		// Never dereference a symlinked entry — it could point at a sensitive file
		// outside the checkout. Skip it (the toolkit ships no symlinks).
		if (IsSymbolicLink(source)) {
			return;
		}

		if (_fileSystem.ExistsDirectory(source)) {
			MergeDirectory(source, target);
		}
		else if (_fileSystem.ExistsFile(source)) {
			CopyFile(source, target);
		}
	}

	private void MergeDirectory(string source, string target) {
		_fileSystem.CreateDirectoryIfNotExists(target);
		foreach (string file in _fileSystem.GetFiles(source)) {
			string name = _fileSystem.GetFilesInfos(file).Name;
			if (!name.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase)) {
				CopyEntry(file, _fileSystem.Combine(target, name));
			}
		}

		foreach (string directory in _fileSystem.GetDirectories(source)) {
			string name = _fileSystem.GetDirectoryInfo(directory).Name;
			if (!SkippedNames.Contains(name)) {
				CopyEntry(directory, _fileSystem.Combine(target, name));
			}
		}
	}

	private void CopyFile(string source, string target) {
		string targetDirectory = _fileSystem.GetDirectoryInfo(target).Parent?.FullName;
		if (!string.IsNullOrEmpty(targetDirectory)) {
			_fileSystem.CreateDirectoryIfNotExists(targetDirectory);
		}

		_fileSystem.CopyFile(source, target, overwrite: true);
	}

	private bool Exists(string path) => _fileSystem.ExistsDirectory(path) || _fileSystem.ExistsFile(path);

	private static bool IsUnder(string path, string parent) =>
		path == parent || path.StartsWith(parent + "/", StringComparison.Ordinal);

	/// <summary>
	/// Resolves a manifest path under <paramref name="root"/>. The manifest comes from an
	/// attacker-influenceable source (a cloned/--repo checkout), so an entry that would escape the
	/// root is rejected before any delete/copy touches the filesystem.
	/// </summary>
	private string ResolveInside(string root, string relativePath) {
		EnsureSafeRelativePath(relativePath);
		string candidate = _fileSystem.Combine([root, .. relativePath.Split('/')]);
		EnsureContained(candidate, root, relativePath);
		return candidate;
	}

	private void EnsureSafeRelativePath(string relativePath) {
		if (string.IsNullOrWhiteSpace(relativePath)
			|| _fileSystem.IsPathRooted(relativePath)
			|| relativePath.Contains(':', StringComparison.Ordinal)) {
			throw new InvalidOperationException(
				$"Unsafe {ReleaseManifestFileName} entry '{relativePath}': must be a relative path.");
		}

		foreach (string segment in relativePath.Split('/', '\\')) {
			if (segment == "..") {
				throw new InvalidOperationException(
					$"Unsafe {ReleaseManifestFileName} entry '{relativePath}': must not contain '..' segments.");
			}
		}
	}

	private void EnsureContained(string candidate, string root, string relativePath) {
		string fullRoot = _fileSystem.GetFullPath(root);
		string fullCandidate = _fileSystem.GetFullPath(candidate);
		string boundary = fullRoot.EndsWith(_fileSystem.DirectorySeparatorChar)
			? fullRoot
			: fullRoot + _fileSystem.DirectorySeparatorChar;
		if (!string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase)
			&& !fullCandidate.StartsWith(boundary, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(
				$"Unsafe {ReleaseManifestFileName} entry '{relativePath}': resolves outside '{fullRoot}'.");
		}
	}

	private bool IsSymbolicLink(string path) {
		if (_fileSystem.ExistsDirectory(path)) {
			return _fileSystem.GetDirectoryInfo(path).LinkTarget is not null;
		}

		if (_fileSystem.ExistsFile(path)) {
			return _fileSystem.GetFilesInfos(path).LinkTarget is not null;
		}

		return false;
	}

	private ReleaseManifest LoadReleaseManifest(string sourceRoot) {
		string manifestPath = _fileSystem.Combine(sourceRoot, ReleaseManifestFileName);
		if (!_fileSystem.ExistsFile(manifestPath)) {
			throw new InvalidOperationException(
				$"Toolkit source at '{sourceRoot}' is missing {ReleaseManifestFileName}; cannot resolve the Cursor plugin runtime surface.");
		}

		using JsonDocument document = JsonDocument.Parse(_fileSystem.ReadAllText(manifestPath));
		if (!document.RootElement.TryGetProperty("plugin_runtime", out JsonElement runtime)
			|| runtime.ValueKind != JsonValueKind.Array) {
			throw new InvalidOperationException(
				$"{ReleaseManifestFileName} in '{sourceRoot}' must contain 'plugin_runtime' as an array of strings.");
		}

		List<string> paths = [];
		foreach (JsonElement item in runtime.EnumerateArray()) {
			if (item.ValueKind != JsonValueKind.String) {
				throw new InvalidOperationException(
					$"{ReleaseManifestFileName} 'plugin_runtime' must contain only strings.");
			}

			paths.Add(item.GetString());
		}

		return new ReleaseManifest(paths, LoadSources(document.RootElement, sourceRoot));
	}

	private static Dictionary<string, string> LoadSources(JsonElement root, string sourceRoot) {
		Dictionary<string, string> sources = new(StringComparer.Ordinal);
		if (!root.TryGetProperty(SourcesKey, out JsonElement element) || element.ValueKind == JsonValueKind.Null) {
			return sources;
		}

		if (element.ValueKind != JsonValueKind.Object) {
			throw new InvalidOperationException(
				$"{ReleaseManifestFileName} in '{sourceRoot}' must contain '{SourcesKey}' as an object of strings.");
		}

		foreach (JsonProperty property in element.EnumerateObject()) {
			if (property.Value.ValueKind != JsonValueKind.String) {
				throw new InvalidOperationException(
					$"{ReleaseManifestFileName} '{SourcesKey}' must map paths to strings.");
			}

			sources[property.Name] = property.Value.GetString();
		}

		return sources;
	}

	private sealed record ReleaseManifest(IReadOnlyList<string> RuntimePaths, IReadOnlyDictionary<string, string> Sources);
}
