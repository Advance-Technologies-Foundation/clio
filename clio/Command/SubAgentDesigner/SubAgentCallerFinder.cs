using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using IFileSystem = System.IO.Abstractions.IFileSystem;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Clio.Common;
using Clio;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// Finds the process versions whose Call Creatio.ai elements call a Sub-agent. The platform keeps no index of it, so
/// every process schema's metadata is read; what each process calls is cached per environment by
/// <c>SysSchema.Checksum</c>, and only the processes whose checksum changed are read again.
/// </summary>
public interface ISubAgentCallerFinder {
	/// <summary>Lists the callers of any of the given Sub-agent UIds, in all packages and all versions.</summary>
	/// <param name="subAgentUIds">The Sub-agent and its replacements.</param>
	/// <returns>
	/// The callers. A process whose metadata cannot be read, or whose element takes the Sub-agent from something other
	/// than a constant, is listed too: the scan fails closed.
	/// </returns>
	/// <exception cref="InvalidOperationException">The platform refused a read.</exception>
	IReadOnlyList<SubAgentCaller> FindCallers(IReadOnlyCollection<Guid> subAgentUIds);
}

/// <summary>What one process schema calls, as cached between scans.</summary>
/// <param name="Checksum">The <c>SysSchema.Checksum</c> the entry was read at.</param>
/// <param name="Unreadable">The metadata names the element's task but could not be read.</param>
/// <param name="References">The Call Creatio.ai elements and the Sub-agent each calls.</param>
public sealed record ProcessSubAgentReferences(string Checksum, bool Unreadable,
	IReadOnlyList<SubAgentReference> References);

/// <summary>One Call Creatio.ai element.</summary>
/// <param name="Element">The element name.</param>
/// <param name="SubAgentUId">The Sub-agent it calls, or <see langword="null"/> when it is not a constant.</param>
public sealed record SubAgentReference(string Element, Guid? SubAgentUId);

/// <summary>The per-environment store of <see cref="ProcessSubAgentReferences"/>.</summary>
public interface ISubAgentCallerCache {
	/// <summary>Reads the cache of the current environment.</summary>
	/// <returns>The entries keyed by <c>SysSchema.Id</c>; empty when there is none or it cannot be read.</returns>
	Dictionary<Guid, ProcessSubAgentReferences> Load();

	/// <summary>Replaces the cache of the current environment; a failed write is ignored.</summary>
	/// <param name="entries">The entries keyed by <c>SysSchema.Id</c>.</param>
	void Save(IReadOnlyDictionary<Guid, ProcessSubAgentReferences> entries);

	/// <summary>
	/// Holds the current environment's scan gate until the result is disposed, so one scan of an environment runs at a
	/// time in this process: a second scan waits and then reads only what the first left unread, instead of reading every
	/// process again alongside it (a get-sub-agent scan past its budget keeps running while the next call starts).
	/// </summary>
	/// <returns>The held gate; dispose it to let the next scan run.</returns>
	IDisposable AcquireScan();
}

/// <inheritdoc cref="ISubAgentCallerFinder"/>
public sealed class SubAgentCallerFinder(
	IDataServiceRowReader reader,
	ISubAgentCallerCache cache,
	IPackageEditabilityCheck editability) : ISubAgentCallerFinder {

	/// <summary>The notice for a scan that found no caller: never "nothing calls it", since pages and code are not scanned.</summary>
	internal const string NoneFound = "No Call Creatio.ai element in any process calls this Sub-agent. " + NotScanned;

	/// <summary>What the scan does not cover, said with every list of callers.</summary>
	internal const string NotScanned = "Only Call Creatio.ai elements of processes are checked: Freedom UI pages and "
		+ "code (script tasks, user tasks, services) that call the Sub-agent are not listed.";

	/// <summary>The task schema of the Call Creatio.ai element, <c>ExecuteIntentUserTask</c>.</summary>
	internal const string ExecuteIntentTaskUId = "d5dd65c4-238a-4541-81b2-0445a1fb3f91";

	/// <summary>Changed processes read one by one; more than this and the whole paged scan is cheaper.</summary>
	internal const int SingleReadLimit = 20;

	private const string UserTaskType = "Terrasoft.Core.Process.ProcessSchemaUserTask";
	private const string IntentParameter = "IntentSchemaUId";
	private const string ChecksumColumn = "Checksum";

	private static readonly string[] ListColumns = [
		"Id", "UId", "Name", "Caption", "SysPackage.Name", "SysPackage.Maintainer", "SysPackage.InstallType",
		ChecksumColumn
	];

	/// <inheritdoc />
	public IReadOnlyList<SubAgentCaller> FindCallers(IReadOnlyCollection<Guid> subAgentUIds) {
		using IDisposable gate = cache.AcquireScan();
		IReadOnlyList<JsonObject> processes = reader.Select("SysSchema", ListColumns,
			new Dictionary<string, string> { ["ManagerName"] = ProcessMetadataScan.ProcessManagerName });
		Dictionary<Guid, ProcessSubAgentReferences> known = cache.Load();
		var current = new Dictionary<Guid, ProcessSubAgentReferences>();
		var changed = new List<Guid>();
		foreach (JsonObject row in processes) {
			Guid id = DataServiceRow.Id(row, "Id");
			string checksum = DataServiceRow.Text(row, ChecksumColumn);
			// A process that could not be read is read again: the cache is shared by every user of the environment, and
			// another user, or the same one after a rights change, may be able to read it.
			if (known.TryGetValue(id, out ProcessSubAgentReferences entry) && !entry.Unreadable
				&& !string.IsNullOrEmpty(checksum) && string.Equals(entry.Checksum, checksum, StringComparison.Ordinal)) {
				current[id] = entry;
			} else {
				changed.Add(id);
			}
		}
		foreach ((Guid id, ProcessSubAgentReferences entry) in ReadChanged(changed)) {
			current[id] = entry;
		}
		// A process deleted since the last scan drops out with the rows not listed now.
		cache.Save(current);
		return Callers(processes, current, subAgentUIds);
	}

	/// <summary>What one process's metadata calls; also the matcher of the paged scan.</summary>
	/// <param name="checksum">The checksum the metadata was read at.</param>
	/// <param name="metadata">The process metadata text.</param>
	/// <returns>The references, empty when the process has no Call Creatio.ai element.</returns>
	internal static ProcessSubAgentReferences ReferencesIn(string checksum, string metadata) {
		if (string.IsNullOrEmpty(metadata)) {
			// Column rights can hide the metadata; such a process is a possible caller, not a non-caller.
			return new ProcessSubAgentReferences(checksum, true, []);
		}
		if (!metadata.Contains(ExecuteIntentTaskUId, StringComparison.OrdinalIgnoreCase)) {
			return new ProcessSubAgentReferences(checksum, false, []);
		}
		IReadOnlyList<JsonObject> elements = ProcessMetadataScan.FindNodes(metadata, IsCallCreatioAiElement);
		if (elements is not { Count: > 0 }) {
			// The task UId is there, but no element could be read as one: count it as a possible caller.
			return new ProcessSubAgentReferences(checksum, true, []);
		}
		return new ProcessSubAgentReferences(checksum, false,
			elements.Select(element => new SubAgentReference(element["A2"]?.ToString(), IntentOf(element))).ToList());
	}

	private IEnumerable<(Guid Id, ProcessSubAgentReferences Entry)> ReadChanged(IReadOnlyCollection<Guid> changed) {
		string[] columns = ["Id", ChecksumColumn, ProcessMetadataScan.MetaDataColumn];
		if (changed.Count == 0) {
			return [];
		}
		if (changed.Count > SingleReadLimit) {
			return ProcessMetadataScan.Scan<(Guid, ProcessSubAgentReferences)>(reader, columns, row => [Read(row)]);
		}
		return changed.SelectMany(id => reader.Select("SysSchema", columns,
			new Dictionary<string, string> { ["Id"] = id.ToString() }).Select(Read)).ToList();
	}

	private static (Guid, ProcessSubAgentReferences) Read(JsonObject row) =>
		(DataServiceRow.Id(row, "Id"), ReferencesIn(DataServiceRow.Text(row, ChecksumColumn),
			DataServiceRow.Text(row, ProcessMetadataScan.MetaDataColumn)));

	private List<SubAgentCaller> Callers(IReadOnlyList<JsonObject> processes,
		IReadOnlyDictionary<Guid, ProcessSubAgentReferences> references, IReadOnlyCollection<Guid> subAgentUIds) {
		var matched = new List<(JsonObject Row, List<string> Elements)>();
		foreach (JsonObject row in processes) {
			// A listed process the read did not return (a page that shifted, a row the user cannot read) is unknown,
			// so it is listed as a possible caller rather than skipped.
			references.TryGetValue(DataServiceRow.Id(row, "Id"), out ProcessSubAgentReferences entry);
			List<string> elements = entry is null || entry.Unreadable
				? ["(the process metadata could not be read, so it may call the Sub-agent)"]
				: entry.References
					.Where(reference => reference.SubAgentUId is null || subAgentUIds.Contains(reference.SubAgentUId.Value))
					.Select(reference => reference.SubAgentUId is null
						? $"{reference.Element} (its Sub-agent is not a constant, so it may call this one)"
						: reference.Element)
					.ToList();
			if (elements.Count > 0) {
				matched.Add((row, elements));
			}
		}
		if (matched.Count == 0) {
			return [];
		}
		// A user who may not read the Maintainer setting still gets the callers, each read as not writable.
		(string systemMaintainer, string maintainerFailure) = editability.TryReadSystemMaintainer();
		Dictionary<Guid, (int? Version, bool? Active)> versions = Versions();
		return matched.Select(match => {
			string package = DataServiceRow.Text(match.Row, "SysPackage.Name");
			bool writable = maintainerFailure is null && editability.Evaluate(package,
				DataServiceRow.Text(match.Row, "SysPackage.Maintainer"),
				DataServiceRow.Int(match.Row, "SysPackage.InstallType") ?? PackageEditabilityCheck.UnknownInstallType,
				systemMaintainer).IsEditable;
			versions.TryGetValue(DataServiceRow.Id(match.Row, "UId"), out (int? Version, bool? Active) version);
			return new SubAgentCaller(DataServiceRow.Text(match.Row, "Name"), DataServiceRow.Text(match.Row, "Caption"),
				package, version.Version, version.Active, writable, match.Elements);
		}).ToList();
	}

	/// <summary>
	/// The version and active flag of every process from <c>VwProcessLib</c>, whose <c>Id</c> is the schema UId, in
	/// one read.
	/// </summary>
	private Dictionary<Guid, (int? Version, bool? Active)> Versions() {
		try {
			var versions = new Dictionary<Guid, (int?, bool?)>();
			foreach (JsonObject row in reader.Select("VwProcessLib", ["Id", "Version", "IsActiveVersion"], null)) {
				versions[DataServiceRow.Id(row, "Id")] =
					(DataServiceRow.Int(row, "Version"), DataServiceRow.Bool(row, "IsActiveVersion"));
			}
			return versions;
		} catch (InvalidOperationException) {
			// The version is a detail of the list; a refused read leaves it out rather than losing the callers.
			return [];
		}
	}

	private static bool IsCallCreatioAiElement(JsonObject node) =>
		string.Equals(node["BL1"]?.ToString(), UserTaskType, StringComparison.Ordinal)
		&& (IsTask(node["BL7"]) || IsTask(node["J6"]));

	private static bool IsTask(JsonNode value) =>
		value is JsonValue && string.Equals(value.ToString(), ExecuteIntentTaskUId, StringComparison.OrdinalIgnoreCase);

	/// <summary>The constant value of the element's <c>IntentSchemaUId</c> parameter, if it has one.</summary>
	private static Guid? IntentOf(JsonObject element) {
		JsonObject parameter = (element["BP2"] as JsonArray ?? [])
			.OfType<JsonObject>()
			.FirstOrDefault(item => string.Equals(item["A2"]?.ToString(), IntentParameter, StringComparison.Ordinal));
		string value = parameter?["L8"]?["GS2"]?.ToString();
		return Guid.TryParse(value, out Guid uId) ? uId : null;
	}
}

/// <inheritdoc cref="ISubAgentCallerCache"/>
/// <remarks>
/// One file per environment under the clio cache folder, named by a hash of the environment URI so no address is
/// written into a file name. The cache only saves reads: a missing, corrupt or unwritable file means a full scan.
/// </remarks>
public sealed class SubAgentCallerCache(EnvironmentSettings environment, IFileSystem fileSystem)
	: ISubAgentCallerCache {

	/// <summary>The folder under the clio cache root.</summary>
	internal const string DirectoryName = "sub-agent-callers";

	private const int FormatVersion = 1;

	// Keyed by the cache file, which is keyed by the environment: one gate per environment for the process's lifetime.
	private static readonly ConcurrentDictionary<string, SemaphoreSlim> ScanGates = new(StringComparer.Ordinal);

	/// <inheritdoc />
	public IDisposable AcquireScan() {
		SemaphoreSlim gate = ScanGates.GetOrAdd(FilePath(), _ => new SemaphoreSlim(1, 1));
		gate.Wait();
		return new HeldGate(gate);
	}

	/// <inheritdoc />
	public Dictionary<Guid, ProcessSubAgentReferences> Load() {
		try {
			string path = FilePath();
			if (!fileSystem.File.Exists(path)) {
				return [];
			}
			CacheFile file = JsonSerializer.Deserialize<CacheFile>(fileSystem.File.ReadAllText(path));
			return file?.Version == FormatVersion && file.Processes is not null ? new(file.Processes) : [];
		} catch (Exception exception) when (exception is JsonException or System.IO.IOException
			or UnauthorizedAccessException or NotSupportedException) {
			return [];
		}
	}

	/// <inheritdoc />
	public void Save(IReadOnlyDictionary<Guid, ProcessSubAgentReferences> entries) {
		try {
			string path = FilePath();
			fileSystem.Directory.CreateDirectory(fileSystem.Path.GetDirectoryName(path));
			// Written aside and moved over the file, so a concurrent scan never reads half a file.
			string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
			fileSystem.File.WriteAllText(temporary, JsonSerializer.Serialize(new CacheFile {
				Version = FormatVersion, Processes = entries.ToDictionary(entry => entry.Key, entry => entry.Value)
			}));
			fileSystem.File.Move(temporary, path, overwrite: true);
		} catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException
			or NotSupportedException) {
			// Only a later scan is slower.
		}
	}

	private string FilePath() {
		string key = (environment?.Uri ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
		string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
		return fileSystem.Path.Combine(ClioRuntimePaths.CacheRoot, DirectoryName, $"{name}.json");
	}

	private sealed class HeldGate(SemaphoreSlim gate) : IDisposable {
		private int _released;

		public void Dispose() {
			if (Interlocked.Exchange(ref _released, 1) == 0) {
				gate.Release();
			}
		}
	}

	private sealed class CacheFile {
		public int Version { get; init; }
		public Dictionary<Guid, ProcessSubAgentReferences> Processes { get; init; }
	}
}
