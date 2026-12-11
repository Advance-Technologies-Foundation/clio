namespace Clio.Command.PackageCommand;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clio.Common;
using Clio.Package;

/// <summary>
/// What an application held before <c>AppInstallerService.svc/UninstallApp</c> was called. Those rows leave with
/// the application, so they are read BEFORE the call and the read-back compares against them.
/// </summary>
/// <param name="AppId">The <c>SysInstalledApp</c> identifier.</param>
/// <param name="AppName">The application name as the environment stores it.</param>
/// <param name="AppCode">The application code as the environment stores it.</param>
/// <param name="Packages">The packages the uninstall should remove: those linked to the application and to no
/// other installed application.</param>
/// <param name="Schemas">The entity schema rows of those packages.</param>
/// <param name="Warnings">What the snapshot could not read, so a clean read-back is not over-read.</param>
public sealed record ApplicationDeletionSnapshot(
	string AppId,
	string AppName,
	string AppCode,
	IReadOnlyList<string> Packages,
	IReadOnlyList<ApplicationDeletionSchema> Schemas,
	IReadOnlyList<string> Warnings);

/// <summary>
/// One entity schema row recorded before the uninstall.
/// </summary>
/// <param name="Id">The <c>SysSchema</c> row identifier; the read-back looks for this exact row.</param>
/// <param name="Name">The schema name.</param>
/// <param name="OwnsTable"><see langword="true"/> for a new entity, which owns a database table;
/// <see langword="false"/> for a replacement, whose table belongs to the parent schema.</param>
public sealed record ApplicationDeletionSchema(string Id, string Name, bool OwnsTable);

/// <summary>
/// A row the uninstall should have removed and the read-back still finds.
/// </summary>
/// <param name="Kind">The table the row is in: <c>SysInstalledApp</c>, <c>SysPackage</c> or <c>SysSchema</c>.</param>
/// <param name="Name">The application, package or schema name.</param>
public sealed record ApplicationDeletionLeftover(
	[property: JsonPropertyName("kind")] string Kind,
	[property: JsonPropertyName("name")] string Name);

/// <summary>
/// What the read-back after the uninstall found.
/// </summary>
/// <param name="Leftovers">Rows still present; any of them fails the delete.</param>
/// <param name="Warnings">What survives by design (tables, package folders), what could not be verified, and a
/// stale server cache.</param>
/// <param name="CacheReset"><see langword="true"/> when the configuration cache was reset after the read-back.</param>
public sealed record ApplicationDeletionReadBack(
	IReadOnlyList<ApplicationDeletionLeftover> Leftovers,
	IReadOnlyList<string> Warnings,
	bool CacheReset) {

	/// <summary>
	/// Builds the failure sentence that names every leftover row; <see langword="null"/> when there is none.
	/// </summary>
	public string? DescribeLeftovers() => Leftovers.Count == 0
		? null
		: "The uninstall call completed, but the read-back still finds these rows, so the application is not fully "
			+ "removed: " + string.Join(", ", Leftovers.Select(row => $"{row.Kind} '{row.Name}'")) + ".";
}

/// <summary>
/// Records what an application holds before <c>delete-app</c> uninstalls it, and reads the environment back
/// afterwards. Performs reads only: it never deletes what it finds.
/// </summary>
public interface IApplicationDeletionVerifier {

	/// <summary>
	/// Reads the application, its packages and their entity schema rows. Performs no write.
	/// </summary>
	/// <param name="appNameOrId">The application name or code (case-insensitive) or its identifier.</param>
	/// <returns>The snapshot.</returns>
	/// <exception cref="InvalidOperationException">The application is not installed, or it could not be read.</exception>
	ApplicationDeletionSnapshot Snapshot(string appNameOrId);

	/// <summary>
	/// Reads back <c>SysInstalledApp</c>, <c>SysPackage</c> and <c>SysSchema</c> for the recorded rows, then checks
	/// what survives by design (database tables, package folders in file system mode) and resets the
	/// configuration cache. Never throws: a read that fails becomes a "could not verify" warning.
	/// </summary>
	/// <param name="snapshot">The snapshot taken before the uninstall.</param>
	/// <returns>The read-back.</returns>
	ApplicationDeletionReadBack ReadBack(ApplicationDeletionSnapshot snapshot);
}

/// <summary>
/// Reads through DataService Select (database queries, not the configuration cache), and through cliogate's
/// <c>ExecuteSqlScript</c> for the row counts of surviving tables when cliogate is installed.
/// </summary>
/// <remarks>
/// Creatio's <c>UninstallApp</c> removes schema rows but leaves the physical tables of the application's entities,
/// and in file system mode the package folders. Both are reported as warnings: a same-name entity created later
/// takes the old table over with its rows, and the next pkg-to-db registers a surviving folder again.
/// </remarks>
public sealed class ApplicationDeletionVerifier : IApplicationDeletionVerifier {

	#region Constants: Private

	internal const string AppKind = "SysInstalledApp";
	internal const string PackageKind = "SysPackage";
	internal const string SchemaKind = "SysSchema";
	private const string AppPackageLinkSchema = "SysPackageInInstalledApp";
	private const string EntitySchemaManager = "EntitySchemaManager";

	/// <summary>
	/// The cliogate version whose <c>ExecuteSqlScript</c> the <c>execute-sql-script</c> tool requires.
	/// </summary>
	internal const string SqlClioGateVersion = "2.0.0.41";

	private const string SqlErrorPrefix = "ExecuteSQL ERROR: ";
	private const int SchemaRowCount = 1000;

	#endregion

	#region Fields: Private

	/// <summary>
	/// Only a plain identifier is put into the row-count SQL; Creatio entity names always are one.
	/// </summary>
	private static readonly Regex TableNamePattern = new("^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

	/// <summary>
	/// How MSSQL and PostgreSQL say the table does not exist.
	/// </summary>
	private static readonly string[] MissingTableMarkers = ["Invalid object name", "does not exist"];

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly EnvironmentSettings _environmentSettings;
	private readonly IAppTargetPackageResolver _appTargetPackageResolver;
	private readonly IClioGateway _clioGateway;
	private readonly ISqlScriptExecutor _sqlScriptExecutor;
	private readonly INavigationCacheResetter _navigationCacheResetter;
	private readonly IFileDesignModeStateReader _fileDesignModeStateReader;
	private readonly IEnvironmentPackageFolderResolver _packageFolderResolver;
	private readonly ILogger _logger;

	#endregion

	#region Constructors: Public

	/// <summary>
	/// Initializes a new instance of the <see cref="ApplicationDeletionVerifier"/> class.
	/// </summary>
	public ApplicationDeletionVerifier(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder,
		EnvironmentSettings environmentSettings, IAppTargetPackageResolver appTargetPackageResolver,
		IClioGateway clioGateway, ISqlScriptExecutor sqlScriptExecutor,
		INavigationCacheResetter navigationCacheResetter, IFileDesignModeStateReader fileDesignModeStateReader,
		IEnvironmentPackageFolderResolver packageFolderResolver, ILogger logger) {
		_applicationClient = applicationClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_environmentSettings = environmentSettings;
		_appTargetPackageResolver = appTargetPackageResolver;
		_clioGateway = clioGateway;
		_sqlScriptExecutor = sqlScriptExecutor;
		_navigationCacheResetter = navigationCacheResetter;
		_fileDesignModeStateReader = fileDesignModeStateReader;
		_packageFolderResolver = packageFolderResolver;
		_logger = logger;
	}

	#endregion

	#region Methods: Public

	/// <inheritdoc />
	public ApplicationDeletionSnapshot Snapshot(string appNameOrId) {
		if (string.IsNullOrWhiteSpace(appNameOrId)) {
			throw new InvalidOperationException("The application name is empty.");
		}
		AppRowDto app = ResolveApplication(appNameOrId.Trim());
		List<string> warnings = [];
		IReadOnlyList<string> packages = [];
		try {
			packages = ReadOwnPackages(app.Id);
		} catch (Exception exception) {
			warnings.Add(CouldNotVerify("the application's packages", exception));
		}
		List<ApplicationDeletionSchema> schemas = [];
		foreach (string package in packages) {
			try {
				schemas.AddRange(ReadEntitySchemas(package));
			} catch (Exception exception) {
				warnings.Add(CouldNotVerify($"the entity schemas of package '{package}'", exception));
			}
		}
		return new ApplicationDeletionSnapshot(app.Id, app.Name, app.Code, packages,
			schemas.GroupBy(schema => schema.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First())
				.ToList(),
			warnings);
	}

	/// <inheritdoc />
	public ApplicationDeletionReadBack ReadBack(ApplicationDeletionSnapshot snapshot) {
		ArgumentNullException.ThrowIfNull(snapshot);
		List<ApplicationDeletionLeftover> leftovers = [];
		List<string> warnings = [..snapshot.Warnings];

		try {
			if (ReadAppStillInstalled(snapshot.AppId)) {
				leftovers.Add(new ApplicationDeletionLeftover(AppKind,
					string.IsNullOrWhiteSpace(snapshot.AppCode) ? snapshot.AppName : snapshot.AppCode));
			}
		} catch (Exception exception) {
			warnings.Add(CouldNotVerify("that the SysInstalledApp row is gone", exception));
		}

		bool packagesVerified = true;
		IReadOnlyList<(string Name, int Rows)> leftoverPackages = [];
		if (snapshot.Packages.Count > 0) {
			try {
				leftoverPackages = ReadLeftoverPackages(snapshot.Packages);
				leftovers.AddRange(leftoverPackages.Select(package => new ApplicationDeletionLeftover(PackageKind,
					package.Rows > 1 ? $"{package.Name} ({package.Rows} rows)" : package.Name)));
			} catch (Exception exception) {
				packagesVerified = false;
				warnings.Add(CouldNotVerify("that the SysPackage rows are gone", exception));
			}
		}

		IReadOnlyList<ApplicationDeletionSchema> leftoverSchemas = [];
		if (snapshot.Schemas.Count > 0) {
			try {
				leftoverSchemas = ReadLeftoverSchemas(snapshot.Schemas);
				leftovers.AddRange(leftoverSchemas
					.Select(schema => schema.Name)
					.Distinct(StringComparer.OrdinalIgnoreCase)
					.Select(name => new ApplicationDeletionLeftover(SchemaKind, name)));
			} catch (Exception exception) {
				warnings.Add(CouldNotVerify("that the SysSchema rows are gone", exception));
			}
		}

		HashSet<string> survivingSchemaIds = leftoverSchemas.Select(schema => schema.Id)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		AddTableWarnings(snapshot.Schemas
			.Where(schema => schema.OwnsTable && !survivingSchemaIds.Contains(schema.Id))
			.Select(schema => schema.Name)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
			.ToList(), warnings);

		HashSet<string> survivingPackages = leftoverPackages.Select(package => package.Name)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		AddPackageFolderWarnings(snapshot.Packages.Where(package => !survivingPackages.Contains(package)).ToList(),
			warnings);

		bool cacheReset = ResetConfigurationCache(packagesVerified && leftoverPackages.Count == 0, warnings);
		return new ApplicationDeletionReadBack(leftovers, warnings, cacheReset);
	}

	#endregion

	#region Methods: Private

	private static string CouldNotVerify(string what, Exception exception) =>
		$"Could not verify {what}: {UntrustedText.Fenced(SensitiveErrorTextRedactor.Redact(exception.Message))}";

	/// <summary>
	/// Resolves the application the way <c>uninstall-app-remote</c> does: by identifier when the argument is a GUID,
	/// otherwise by name or code, case-insensitively.
	/// </summary>
	private AppRowDto ResolveApplication(string appNameOrId) {
		AppSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<AppSelectResponse>(_applicationClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(AppKind,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Code", "Code")
				],
				[]));
		List<AppRowDto> rows = response?.Rows ?? [];
		AppRowDto? app = Guid.TryParse(appNameOrId, out Guid id)
			? rows.FirstOrDefault(row => Guid.TryParse(row.Id, out Guid rowId) && rowId == id)
			: rows.FirstOrDefault(row => string.Equals(row.Name, appNameOrId, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(row.Code, appNameOrId, StringComparison.OrdinalIgnoreCase));
		return app ?? throw new InvalidOperationException($"Application with name '{appNameOrId}' not found.");
	}

	/// <summary>
	/// The application's packages, minus any another installed application also links: the uninstall keeps those.
	/// </summary>
	private IReadOnlyList<string> ReadOwnPackages(string appId) {
		IReadOnlyList<string> packages = _appTargetPackageResolver
			.ReadApplicationPackages(_applicationClient, _serviceUrlBuilder, appId)
			.Select(package => package.Name)
			.ToList();
		if (packages.Count == 0) {
			return packages;
		}
		AppPackageLinkSelectResponse links = SelectQueryHelper.ExecuteSelectQuery<AppPackageLinkSelectResponse>(
			_applicationClient, _serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQueryWithInFilter(AppPackageLinkSchema,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("SysInstalledApp.Id", "AppId"),
					new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", "PackageName")
				],
				"SysPackage.Name", packages, SelectQueryHelper.TextDataValueType));
		HashSet<string> shared = (links?.Rows ?? [])
			.Where(row => !string.Equals(row.AppId, appId, StringComparison.OrdinalIgnoreCase))
			.Select(row => row.PackageName)
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		return packages.Where(package => !shared.Contains(package))
			.OrderBy(package => package, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	private IEnumerable<ApplicationDeletionSchema> ReadEntitySchemas(string package) {
		SchemaSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<SchemaSelectResponse>(_applicationClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(SchemaKind,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
					new SelectQueryHelper.SelectQueryColumnDefinition("ExtendParent", "ExtendParent")
				],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition("SysPackage.Name", package,
						SelectQueryHelper.TextDataValueType),
					new SelectQueryHelper.SelectQueryFilterDefinition("ManagerName", EntitySchemaManager,
						SelectQueryHelper.TextDataValueType)
				],
				SchemaRowCount));
		return (response?.Rows ?? [])
			.Where(row => !string.IsNullOrWhiteSpace(row.Id) && !string.IsNullOrWhiteSpace(row.Name))
			.Select(row => new ApplicationDeletionSchema(row.Id, row.Name, !row.ExtendParent));
	}

	private bool ReadAppStillInstalled(string appId) {
		AppSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<AppSelectResponse>(_applicationClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQuery(AppKind,
				[new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id")],
				[new SelectQueryHelper.SelectQueryFilterDefinition("Id", appId, SelectQueryHelper.GuidDataValueType)],
				rowCount: 1));
		return (response?.Rows ?? []).Count > 0;
	}

	/// <summary>
	/// Counts the <c>SysPackage</c> rows per recorded name. DataService Select reads the database, so a row it finds
	/// is a row left behind, not a stale cache entry.
	/// </summary>
	private IReadOnlyList<(string Name, int Rows)> ReadLeftoverPackages(IReadOnlyList<string> packages) {
		NameSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<NameSelectResponse>(_applicationClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQueryWithInFilter(PackageKind,
				[new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")],
				"Name", packages, SelectQueryHelper.TextDataValueType));
		HashSet<string> recorded = packages.ToHashSet(StringComparer.OrdinalIgnoreCase);
		return (response?.Rows ?? [])
			.Select(row => row.Name)
			.Where(name => !string.IsNullOrWhiteSpace(name) && recorded.Contains(name))
			.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
			.Select(group => (group.Key, group.Count()))
			.OrderBy(package => package.Key, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	private IReadOnlyList<ApplicationDeletionSchema> ReadLeftoverSchemas(IReadOnlyList<ApplicationDeletionSchema> schemas) {
		NameSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<NameSelectResponse>(_applicationClient,
			_serviceUrlBuilder,
			SelectQueryHelper.BuildSelectQueryWithInFilter(SchemaKind,
				[
					new SelectQueryHelper.SelectQueryColumnDefinition("Id", "Id"),
					new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")
				],
				"Id", schemas.Select(schema => schema.Id).ToList(), SelectQueryHelper.GuidDataValueType));
		HashSet<string> found = (response?.Rows ?? [])
			.Select(row => row.Id)
			.Where(id => !string.IsNullOrWhiteSpace(id))
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		return schemas.Where(schema => found.Contains(schema.Id)).ToList();
	}

	/// <summary>
	/// Names the entity tables the uninstall left in the database. With cliogate it counts their rows; without it,
	/// it names every table that may survive. It never drops anything.
	/// </summary>
	private void AddTableWarnings(IReadOnlyList<string> entities, List<string> warnings) {
		if (entities.Count == 0) {
			return;
		}
		List<string> unverified = [];
		if (CanRunSql()) {
			foreach (string entity in entities) {
				(bool? exists, int rows, string? problem) = CountTableRows(entity);
				if (exists == true) {
					warnings.Add($"Table {entity} survived the uninstall with {rows} row(s); a same-name entity created "
						+ "later takes these rows over. clio deleted nothing.");
				} else if (exists is null) {
					unverified.Add(entity);
					_logger.WriteDebug($"Row count of table {entity} could not be read: {problem}");
				}
			}
		} else {
			unverified.AddRange(entities);
		}
		if (unverified.Count > 0) {
			warnings.Add("UninstallApp drops schema rows, not tables, so these entity tables may survive with their "
				+ $"data: {string.Join(", ", unverified)}. A same-name entity created later takes their rows over.");
		}
	}

	private bool CanRunSql() {
		try {
			return _clioGateway.IsCompatibleWith(SqlClioGateVersion);
		} catch (Exception exception) {
			_logger.WriteDebug($"cliogate detection failed, table row counts skipped: {exception.Message}");
			return false;
		}
	}

	/// <summary>
	/// Counts the rows of one table. Double-quoted identifiers work on both MSSQL (QUOTED_IDENTIFIER is on for
	/// client connections) and PostgreSQL, where Creatio keeps the entity's case.
	/// </summary>
	/// <returns>Whether the table exists (<see langword="null"/> when that could not be told), its row count, and
	/// the problem when the answer could not be read.</returns>
	private (bool? Exists, int Rows, string? Problem) CountTableRows(string entity) {
		if (!TableNamePattern.IsMatch(entity)) {
			return (null, 0, "the name is not a plain identifier");
		}
		string answer;
		try {
			answer = _sqlScriptExecutor.Execute($"SELECT COUNT(*) AS \"RowCount\" FROM \"{entity}\"",
				_applicationClient, _environmentSettings) ?? string.Empty;
		} catch (Exception exception) {
			return (null, 0, SensitiveErrorTextRedactor.Redact(exception.Message));
		}
		if (answer.StartsWith(SqlErrorPrefix, StringComparison.Ordinal)) {
			return MissingTableMarkers.Any(marker => answer.Contains(marker, StringComparison.OrdinalIgnoreCase))
				? (false, 0, null)
				: (null, 0, answer[SqlErrorPrefix.Length..]);
		}
		return TryReadCount(answer, out int count) ? (true, count, null) : (null, 0, "the answer is not a row count");
	}

	private static bool TryReadCount(string answer, out int count) {
		count = 0;
		try {
			using JsonDocument document = JsonDocument.Parse(answer);
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0
				|| root[0].ValueKind != JsonValueKind.Object) {
				return false;
			}
			JsonProperty value = root[0].EnumerateObject().FirstOrDefault();
			return value.Value.ValueKind switch {
				JsonValueKind.Number => value.Value.TryGetInt32(out count),
				JsonValueKind.String => int.TryParse(value.Value.GetString(), out count),
				_ => false
			};
		} catch (JsonException) {
			return false;
		}
	}

	/// <summary>
	/// In file system mode the site reads <c>Pkg/&lt;package&gt;</c> from disk, and the uninstall does not remove
	/// those folders; the next pkg-to-db registers a surviving one again. Names them; deletes nothing.
	/// </summary>
	private void AddPackageFolderWarnings(IReadOnlyList<string> packages, List<string> warnings) {
		if (packages.Count == 0) {
			return;
		}
		bool? isFileDesignMode;
		try {
			isFileDesignMode = _fileDesignModeStateReader.GetIsFileDesignModeEnabled();
		} catch (Exception exception) {
			_logger.WriteDebug($"File system mode probe failed: {exception.Message}");
			isFileDesignMode = null;
		}
		if (isFileDesignMode == false) {
			return;
		}
		string folders = string.Join(", ", packages.Select(package => $"Pkg/{package}"));
		if (isFileDesignMode is null) {
			warnings.Add($"Could not check whether the site is in file system mode; if it is, these package folders "
				+ $"may survive on the server: {folders}.");
			return;
		}
		string environmentPath = _environmentSettings?.EnvironmentPath;
		if (string.IsNullOrWhiteSpace(environmentPath)) {
			warnings.Add("The site is in file system mode and no local site folder (EnvironmentPath) is registered, "
				+ $"so these package folders may survive on the server: {folders}. The next pkg-to-db registers a "
				+ "surviving one again.");
			return;
		}
		foreach (string package in packages) {
			EnvironmentPackageFolderResolution folder;
			try {
				folder = _packageFolderResolver.Resolve(null, package, environmentPath);
			} catch (Exception exception) {
				warnings.Add($"Could not check the local folder of package '{package}': {SensitiveErrorTextRedactor.Redact(exception.Message)}");
				continue;
			}
			if (folder.IsResolved) {
				warnings.Add($"The site is in file system mode and package folder '{folder.PackageFolderPath}' is still "
					+ $"on disk; the next pkg-to-db registers package '{package}' again. clio deleted nothing.");
			}
		}
	}

	/// <summary>
	/// Resets the server configuration cache with the existing navigation cache reset. A failure while the database
	/// holds no leftover package rows means the cache still serves the removed packages.
	/// </summary>
	private bool ResetConfigurationCache(bool databaseClean, List<string> warnings) {
		string? failure = _navigationCacheResetter.TryReset(_applicationClient, _environmentSettings);
		if (string.IsNullOrWhiteSpace(failure)) {
			return true;
		}
		if (databaseClean) {
			string serverText = failure.StartsWith(NavigationCacheResetter.WarningPrefix, StringComparison.Ordinal)
				? failure[NavigationCacheResetter.WarningPrefix.Length..]
				: failure;
			warnings.Add("The server configuration cache is stale: the database holds no leftover package rows, but "
				+ $"the configuration cache still reports: {serverText}. Restart the site or clear its cache.");
		} else {
			warnings.Add(failure);
		}
		return false;
	}

	#endregion

	#region Classes: Private

	private sealed class AppSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<AppRowDto> Rows { get; init; } = [];
	}

	private sealed class AppRowDto {
		[JsonPropertyName("Id")]
		public string Id { get; init; }

		[JsonPropertyName("Name")]
		public string Name { get; init; }

		[JsonPropertyName("Code")]
		public string Code { get; init; }
	}

	private sealed class AppPackageLinkSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<AppPackageLinkRowDto> Rows { get; init; } = [];
	}

	private sealed class AppPackageLinkRowDto {
		[JsonPropertyName("AppId")]
		public string AppId { get; init; }

		[JsonPropertyName("PackageName")]
		public string PackageName { get; init; }
	}

	private sealed class SchemaSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<SchemaRowDto> Rows { get; init; } = [];
	}

	private sealed class SchemaRowDto {
		[JsonPropertyName("Id")]
		public string Id { get; init; }

		[JsonPropertyName("Name")]
		public string Name { get; init; }

		[JsonPropertyName("ExtendParent")]
		public bool ExtendParent { get; init; }
	}

	private sealed class NameSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
		[JsonPropertyName("rows")]
		public List<NameRowDto> Rows { get; init; } = [];
	}

	private sealed class NameRowDto {
		[JsonPropertyName("Id")]
		public string Id { get; init; }

		[JsonPropertyName("Name")]
		public string Name { get; init; }
	}

	#endregion
}
