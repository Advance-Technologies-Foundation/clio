using System;
using System.IO;
using System.Text.RegularExpressions;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command;

/// <summary>
/// Persists a successful <c>get-page</c> read to <c>.clio-pages/{schema}/</c> as
/// <c>body.js</c> / <c>bundle.json</c> / <c>meta.json</c> (the latter carrying the conflict-detection
/// baseline) and ensures the <c>.gitignore</c> hygiene file. Shared by the CLI <c>get-page</c> verb and
/// the MCP <c>get-page</c> tool so both produce a byte-identical workspace layout that the
/// <see cref="IPageBaselineGuard"/> can later discover for <c>update-page</c> / <c>sync-pages</c>.
/// </summary>
public interface IPageFileWriter {

	/// <summary>
	/// Writes the page files for a successful <paramref name="response"/> and returns the response
	/// enriched with the written file paths (<see cref="PageGetResponse.Files"/>). The heavy
	/// <c>bundle</c> / <c>raw</c> payloads are preserved on the returned object — callers that need a
	/// compact envelope (e.g. the MCP tool) strip them afterwards. On a write failure a failed
	/// <see cref="PageGetResponse"/> with a descriptive error is returned instead.
	/// </summary>
	/// <param name="response">The successful get-page response to persist.</param>
	/// <param name="schemaName">The page schema name (directory name under <c>.clio-pages</c>).</param>
	/// <param name="environmentName">Registered environment name captured into the baseline (nullable).</param>
	/// <param name="uri">Direct Creatio URI captured into the baseline (nullable).</param>
	/// <param name="outputDirectory">Optional explicit anchor override; <c>null</c> uses workspace/home resolution.</param>
	PageGetResponse WritePageFiles(
		PageGetResponse response,
		string schemaName,
		string environmentName,
		string uri,
		string outputDirectory);
}

/// <inheritdoc />
public sealed class PageFileWriter : IPageFileWriter {

	private const string ClioPagesDirectoryName = PageTreeFiles.ClioPagesDirectoryName;

	// Sibling of `.locks` at the `.clio-pages` root: every transient copy of a page tree lives under
	// `.staging/{schema}/`, so the pages root itself never carries litter and a purge of one schema's
	// residue is a WHOLE-SEGMENT match that cannot reach another schema's in-flight publication. The
	// `.gitignore` written at the root already excludes it, `.locks` included.
	private const string StagingDirectoryName = PageTreeFiles.StagingDirectoryName;

	// Platform client-unit schema names are alphanumeric + underscore. Validating before building the
	// target directory keeps the destructive swap below contained inside `.clio-pages/`: a name that
	// matches this pattern cannot contain a path separator, `..`, or a drive/volume marker, so neither the
	// published directory nor its `.staging/{schema}` counterpart can escape the workspace anchor.
	// The names clio gives a folder under `.staging/{schema}/`: a staging folder (8 hex digits), and a retired
	// generation (`old-` + 8 hex digits) as earlier clio versions left it there. The purge deletes no other
	// folder there.
	private static readonly Regex StagingResidueName =
		new(@"^(old-)?[0-9a-f]{8}\z", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

	// The files clio writes into a schema or staging folder, and the temp name WriteFileAtomically gives one
	// (`.<name>.<32 hex>.tmp`). A staging or retired folder is emptied of these and nothing else.
	private static readonly Regex OwnPageFileName = new(
		@"^(body\.js|bundle\.json|meta\.json|\.(body\.js|bundle\.json|meta\.json)\.[0-9a-f]{32}\.tmp)\z",
		RegexOptions.Compiled, TimeSpan.FromSeconds(1));

	private static readonly Regex SchemaNamePattern =
		new("^[A-Za-z0-9_]+$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

	private readonly IFileSystem _fileSystem;
	private readonly IInterprocessFileGate _fileGate;

	/// <summary>
	/// Initializes a new instance of the <see cref="PageFileWriter"/> class.
	/// </summary>
	/// <param name="fileSystem">File-system abstraction used to write the page files.</param>
	/// <param name="fileGate">
	/// Interprocess gate that serialises the destructive prepare-and-write of one schema's page
	/// directory against other clio processes in the same workspace, so a concurrent update-page cannot
	/// read a <c>meta.json</c> that this get-page is in the middle of deleting and rewriting. Optional
	/// with a <c>null</c> default only so the existing target-typed test instantiations across the
	/// page-tool fixtures keep compiling; in production the container always supplies it.
	/// </param>
	public PageFileWriter(IFileSystem fileSystem, IInterprocessFileGate fileGate = null) {
		_fileSystem = fileSystem;
		_fileGate = fileGate;
	}

	/// <inheritdoc />
	public PageGetResponse WritePageFiles(
		PageGetResponse response,
		string schemaName,
		string environmentName,
		string uri,
		string outputDirectory) {
		if (string.IsNullOrWhiteSpace(schemaName) || !SchemaNamePattern.IsMatch(schemaName)) {
			return new PageGetResponse {
				Success = false,
				Error = $"Invalid schema name '{schemaName}': only letters, digits and underscore are allowed."
			};
		}
		// H1: reading the process-global cwd to anchor page output must serialize against the MCP
		// workspace tools that PIN cwd. In the MCP path (get-page) this runs under the per-tenant lock
		// (ordering per-tenant → CwdLock); in the single-threaded CLI path CwdLock is uncontended.
		string anchor;
		lock (McpServer.Tools.McpToolExecutionLock.CwdLock) {
			anchor = PageOutputDirectoryResolver.ResolveAnchor(
				_fileSystem,
				_fileSystem.Directory.GetCurrentDirectory(),
				Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
				ClioRuntimePaths.Home,
				outputDirectory);
		}
		string rootDir = _fileSystem.Path.Combine(anchor, ClioPagesDirectoryName);
		string schemaDir = PageBaselineStore.ResolveSchemaDirectory(_fileSystem, rootDir, schemaName);
		// H-1 (ENG-95262): staging the three files and swapping them into place are one indivisible unit of
		// work on files another clio process (a CLI update-page, a second MCP call, a worker child) may be
		// reading or rewriting at the same instant. Hold the schema's interprocess gate across the whole
		// sequence — the sentinel lives in a sibling `.locks` directory precisely because the swap below
		// replaces the schema directory wholesale and would otherwise take the lock file with it.
		string lockFilePath = _fileGate is null
			? null
			: PageBaselineStore.ResolveSchemaLockFilePath(_fileSystem, rootDir, schemaName);
		// Before the gate, because taking it creates `.locks` and opens the lock file: a link at either would
		// otherwise be followed before anything else is checked.
		if (RefuseLinks(anchor, schemaName, schemaDir) is { } refused) {
			return refused;
		}
		try {
			return lockFilePath is null
				? WritePageFilesUnderLock(response, schemaName, environmentName, uri, anchor, schemaDir)
				: _fileGate.Enter(lockFilePath,
					() => WritePageFilesUnderLock(response, schemaName, environmentName, uri, anchor, schemaDir));
		} catch (TimeoutException ex) {
			return new PageGetResponse {
				Success = false,
				Error = $"Failed to write page files: another clio operation is still using '{schemaDir}' ({ex.Message})."
			};
		}
	}

	// ENG-95262: get-page runs in the worker cohort, so it is bounded by the parent KILLING the worker —
	// TerminateJobObject over the job on Windows, kill(-pid, SIGKILL) to the process group on Unix. No
	// `finally` runs, so whatever is on disk between two filesystem operations is what the user is left
	// with. Writing the three files straight into `.clio-pages/{schema}/` therefore had a durable failure
	// mode, not just an untidy one: meta.json is written LAST, so a kill after body.js left a directory
	// that reads as a successful get-page while carrying NO conflict baseline — PageBaselineStore then
	// answers "no baseline", the next update-page runs with no expected checksum, and an external change
	// can be overwritten silently. Nothing repaired it and nothing reported it.
	//
	// So the tree is BUILT elsewhere and SWAPPED in. A cross-platform atomic directory replacement does
	// not exist (renameat2(RENAME_EXCHANGE) is Linux-only and not exposed by .NET), so the swap is two
	// renames and there is a hairline in which the schema directory is absent. That residual state is the
	// honest "never fetched" one the rest of the page code already treats as legitimate ("fail toward no
	// check"), and it self-heals on retry — unlike a directory that exists with files missing.
	private PageGetResponse WritePageFilesUnderLock(
		PageGetResponse response,
		string schemaName,
		string environmentName,
		string uri,
		string anchor,
		string schemaDir) {
		// Again under the gate, right before the first write. The gate only holds back other clio processes; an
		// agent's own shell never takes it and may still change the tree, so every delete below walks again.
		if (RefuseLinks(anchor, schemaName, schemaDir) is { } refused) {
			return refused;
		}
		string rootDir = _fileSystem.Path.Combine(anchor, ClioPagesDirectoryName);
		string stagingRoot = _fileSystem.Path.Combine(rootDir, StagingDirectoryName, schemaName);
		string stagingDir;
		try {
			EnsureGitIgnoreEntry(rootDir);
			// Residue of THIS schema's own interrupted publication, cleared under the gate this call already
			// holds. Scoped to `.staging/{schema}/` and `.old-{schema}-*` as whole names: another schema's
			// staging is guarded by another schema's gate and may be in flight right now.
			PurgeStagingResidue(anchor, rootDir, stagingRoot, schemaName);
			// A short discriminator, not a full GUID: this segment is pure added depth against the Windows
			// MAX_PATH budget of a workspace tree. A leftover the purge kept (it holds files clio did not
			// write) may already have a name, so the name is drawn again until it is free.
			stagingDir = FreeName(stagingRoot, string.Empty);
			// Walked again right before the create: the purge's listing is the window in which an agent's shell
			// could have swapped a folder on this path, and the create would make the new folder wherever it points.
			PageTreeFiles.RefuseLinks(_fileSystem, anchor, [stagingRoot]);
			_fileSystem.Directory.CreateDirectory(stagingDir);
			PageTreeFiles.RefuseLinks(_fileSystem, anchor, [stagingDir]);
		} catch (Exception ex) {
			return new PageGetResponse {
				Success = false,
				Error = $"Failed to prepare output directory '{schemaDir}': {ex.Message}"
			};
		}
		string bodyFile = _fileSystem.Path.Combine(schemaDir, "body.js");
		string bundleFile = _fileSystem.Path.Combine(schemaDir, "bundle.json");
		string metaFile = _fileSystem.Path.Combine(schemaDir, "meta.json");
		string fetchedAt = DateTime.UtcNow.ToString("o");
		PageBaselineInfo baseline = BuildBaseline(schemaName, environmentName, uri, response, fetchedAt);
		try {
			// Created exclusively: the staging folder is new, so an entry already at either name is not ours.
			PageTreeFiles.WriteNewFile(_fileSystem, _fileSystem.Path.Combine(stagingDir, "body.js"), response.Raw.Body);
			PageTreeFiles.WriteNewFile(_fileSystem, _fileSystem.Path.Combine(stagingDir, "bundle.json"),
				System.Text.Json.JsonSerializer.Serialize(response.Bundle));
			// meta.json is the file every other page path reads, so it is written atomically even inside
			// staging: a reader outside this gate (an older clio, a foreign tool) must never observe a
			// truncated prefix once the directory is published.
			PageBaselineStore.WriteMetaAtomically(_fileSystem, _fileSystem.Path.Combine(stagingDir, "meta.json"),
				new PageMetaFileModel {
					FetchedAt = fetchedAt,
					Page = response.Page,
					Baseline = baseline
				});
			PublishStagedDirectory(anchor, rootDir, schemaName, stagingDir, schemaDir);
		} catch (Exception ex) {
			TryDeleteDirectory(anchor, stagingDir);
			return new PageGetResponse {
				Success = false,
				Error = $"Failed to write page files: {ex.Message}"
			};
		}
		return new PageGetResponse {
			Success = true,
			Page = response.Page,
			Bundle = response.Bundle,
			Raw = response.Raw,
			Editable = response.Editable,
			Warnings = response.Warnings,
			Files = new PageGetFilesInfo {
				BodyFile = bodyFile,
				BundleFile = bundleFile,
				MetaFile = metaFile,
				FetchedAt = fetchedAt
			}
		};
	}

	// Swaps the finished staging directory into place. The previous generation is RENAMED aside rather
	// than deleted first: a rename is O(1), so the window in which the schema directory does not exist is
	// two renames wide, whereas a recursive delete would stretch that window across the whole delete.
	// Nothing here is rollback for a kill (a kill runs no rollback) — the move-back only covers an
	// ordinary publish failure, so a plain error does not cost the user the tree they already had.
	//
	// The previous generation is retired INSIDE `.clio-pages` itself, as `.old-{schema}-{8 hex}`: its
	// contents are the agent's, and a rename within one folder cannot leave that folder. A swapped ancestor
	// moves both ends together, and a swapped leaf only renames the link. Retiring into another folder
	// (`.staging/...`) could be redirected by a link swapped in on that path, and would carry the whole tree
	// to wherever it points. The publish rename only brings the new staging folder in.
	private void PublishStagedDirectory(string anchor, string rootDir, string schemaName, string stagingDir,
		string schemaDir) {
		string retiredDir = FreeName(rootDir, $".old-{schemaName}-");
		bool retired = false;
		// Walked right before each rename (defence in depth: the last walk ran before the three writes).
		PageTreeFiles.RefuseLinks(_fileSystem, anchor, [stagingDir, schemaDir]);
		if (_fileSystem.Directory.Exists(schemaDir)) {
			_fileSystem.Directory.Move(schemaDir, retiredDir);
			retired = true;
		}
		try {
			PageTreeFiles.RefuseLinks(_fileSystem, anchor, [stagingDir, schemaDir]);
			_fileSystem.Directory.Move(stagingDir, schemaDir);
		} catch (Exception ex) {
			// Not walked: this is a rename within `.clio-pages`, which cannot leave it, and refusing it would
			// only leave the user's tree under its retired name.
			if (retired && !TryMoveDirectory(retiredDir, schemaDir)) {
				throw new IOException(
					$"{ex.Message} The previous page files could not be put back in place; they are in "
					+ $"'{_fileSystem.Path.Combine(ClioPagesDirectoryName, _fileSystem.Path.GetFileName(retiredDir))}'.",
					ex);
			}
			throw;
		}
		if (retired) {
			TryDeleteDirectory(anchor, retiredDir);
		}
	}

	// Clears whatever an earlier interrupted publication of THIS schema left behind. Best-effort: residue
	// is inert (nothing reads `.staging` or a `.old-{schema}-*` folder), so failing to remove it must never fail the fetch that repairs
	// the very state the residue came from.
	//
	// Only names clio itself gives a staging or retired folder are emptied (see TryDeleteDirectory), and each
	// one only after a full walk from the output directory finds no link on its way: the listing below runs on a path string, and
	// an agent's shell, which never takes the gate, can swap `.clio-pages`, `.staging` or the schema's
	// staging folder for a link between the walk under the gate and this listing. Without the walk the
	// listing would then name the link target's real subfolders, and the delete would empty them.
	private void PurgeStagingResidue(string anchor, string rootDir, string stagingRoot, string schemaName) {
		PurgeMatching(anchor, stagingRoot, StagingResidueName);
		PurgeMatching(anchor, rootDir, new Regex($@"^\.old-{Regex.Escape(schemaName)}-[0-9a-f]{{8}}\z",
			RegexOptions.None, TimeSpan.FromSeconds(1)));
	}

	private void PurgeMatching(string anchor, string folder, Regex name) {
		try {
			if (!_fileSystem.Directory.Exists(folder)) {
				return;
			}
			foreach (string leftover in _fileSystem.Directory.GetDirectories(folder)) {
				if (name.IsMatch(_fileSystem.Path.GetFileName(leftover))) {
					TryDeleteDirectory(anchor, leftover);
				}
			}
		} catch {
			// ignore — see PurgeStagingResidue.
		}
	}

	// A folder name under <paramref name="parent"/> made of <paramref name="prefix"/> and 8 hex digits that is
	// not taken yet.
	private string FreeName(string parent, string prefix) {
		for (int attempt = 0; attempt < FreeNameAttempts; attempt++) {
			string candidate = _fileSystem.Path.Combine(parent, prefix + Guid.NewGuid().ToString("N")[..8]);
			if (!_fileSystem.Directory.Exists(candidate) && !_fileSystem.File.Exists(candidate)) {
				return candidate;
			}
		}
		throw new IOException($"No free folder name '{prefix}<8 hex digits>' was found in '{parent}' after "
			+ $"{FreeNameAttempts} tries; clear the leftovers there and retry.");
	}

	private const int FreeNameAttempts = 16;

	// Deletes the files clio writes into a staging or retired folder, then the folder if that left it empty.
	// Never recursive: a recursive delete walks a tree the agent controls and deletes each entry by path
	// string, so a subfolder swapped for a link part-way through would be opened and emptied wherever it
	// points, for as long as the agent makes the tree. Each file and the folder are walked from the output
	// directory right before their own delete; a link, a path outside the output directory or a probe that
	// fails skips the delete. Anything clio does not name stays behind as inert residue (`.clio-pages` is
	// gitignored), and a folder that still holds it is left in place.
	private void TryDeleteDirectory(string anchor, string directory) {
		try {
			PageTreeFiles.RefuseLinks(_fileSystem, anchor, [directory]);
			if (!_fileSystem.Directory.Exists(directory)) {
				return;
			}
			foreach (string file in _fileSystem.Directory.GetFiles(directory)) {
				if (OwnPageFileName.IsMatch(_fileSystem.Path.GetFileName(file))) {
					PageTreeFiles.RefuseLinks(_fileSystem, anchor, [file]);
					_fileSystem.File.Delete(file);
				}
			}
			PageTreeFiles.RefuseLinks(_fileSystem, anchor, [directory]);
			_fileSystem.Directory.Delete(directory, recursive: false);
		} catch {
			// ignore — leftover staging is inert and is cleared by the next fetch of this schema.
		}
	}

	// Answers whether the previous generation is back; the caller reports where it is when it is not.
	private bool TryMoveDirectory(string source, string destination) {
		try {
			_fileSystem.Directory.Move(source, destination);
			return true;
		} catch {
			return false;
		}
	}

	private void EnsureGitIgnoreEntry(string rootDir) {
		try {
			if (!_fileSystem.Directory.Exists(rootDir)) {
				_fileSystem.Directory.CreateDirectory(rootDir);
			}
			string gitignorePath = _fileSystem.Path.Combine(rootDir, PageTreeFiles.GitIgnoreFileName);
			if (!_fileSystem.File.Exists(gitignorePath)) {
				PageTreeFiles.WriteFileAtomically(_fileSystem, gitignorePath, "*\n!.gitignore\n", overwrite: false);
			}
		} catch {
			// ignore — gitignore is best-effort hygiene; never block a successful get-page.
		}
	}

	// Answers a failed response naming the link, or null when the schema's page tree has none. A probe that
	// fails is answered the same way rather than thrown: the CLI must not lose a page it already fetched.
	private PageGetResponse RefuseLinks(string anchor, string schemaName, string schemaDir) =>
		PageTreeFiles.TryRefuseLinks(_fileSystem, anchor, schemaName, out string reason)
			? null
			: new PageGetResponse {
				Success = false,
				Error = $"Failed to write page files to '{schemaDir}': {reason}"
			};

	private static PageBaselineInfo BuildBaseline(
		string schemaName,
		string environmentName,
		string uri,
		PageGetResponse response,
		string fetchedAt) {
		if (response.Editable is null) {
			return null;
		}
		return new PageBaselineInfo {
			SchemaName = schemaName,
			EnvironmentName = string.IsNullOrWhiteSpace(environmentName) ? null : environmentName,
			EnvironmentUri = string.IsNullOrWhiteSpace(uri) ? null : uri,
			EditableSchemaExists = response.Editable.EditableSchemaExists,
			EditableSchemaUId = response.Editable.EditableSchemaUId,
			Checksum = response.Editable.Checksum,
			ModifiedOn = response.Editable.ModifiedOn,
			CapturedAt = fetchedAt
		};
	}
}
