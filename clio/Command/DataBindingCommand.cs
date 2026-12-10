using System;
using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Workspaces;
using CommandLine;

namespace Clio.Command;

/// <summary>
/// Options for the <c>create-data-binding</c> command.
/// </summary>
[Verb("create-data-binding", HelpText = "Create or regenerate a package data binding")]
public class CreateDataBindingOptions : EnvironmentOptions {
	[Option("package", Required = true, HelpText = "Target package name: a plain folder name under packages/")]
	public string PackageName { get; set; } = string.Empty;

	[Option("schema", Required = false, HelpText = "Entity schema name. Required unless --from-environment is set; with it, it must match the binding's schema")]
	public string SchemaName { get; set; } = string.Empty;

	/// <summary>
	/// Gets or sets whether the binding is written from the environment's stored binding instead of from
	/// <see cref="ValuesJson"/> and <see cref="LocalizationsJson"/>.
	/// </summary>
	[Option("from-environment", Required = false, HelpText = "Write the existing DB binding of --package from the environment to disk, exactly as the platform package export does: its UId, columns, rows and every culture's localization. The binding is --binding-name, or the --schema name when --binding-name is omitted. Replaces only that binding folder. Requires --environment or --uri; cannot be combined with --values or --localizations")]
	public bool FromEnvironment { get; set; }

	[Option("binding-name", Required = false, HelpText = "Binding folder name: a plain folder name under the package Data folder")]
	public string? BindingName { get; set; }

	[Option("install-type", Required = false, Default = 0, HelpText = "Descriptor install type")]
	public int InstallType { get; set; }

	/// <summary>Gets or sets the complete set of "update on install" marks; null keeps the marks of the existing
	/// descriptor, an empty list clears them.</summary>
	[Option("force-update-columns", Required = false, Separator = ',', HelpText = "Comma-separated columns an install overwrites on an environment that already has the row: the complete set of 'update on install' marks, replacing the ones in the existing descriptor.json. The key column cannot be listed; every listed column must be in the binding. \"\" clears every mark. Omitted: the marks of the existing descriptor are kept. Cannot be combined with --from-environment")]
	public IEnumerable<string>? ForceUpdateColumns { get; set; }

	[Option("values", Required = false, HelpText = "Row values as JSON object keyed by column name. Lookup and image-reference columns may use {\"value\":\"...\",\"displayValue\":\"...\"}; if displayValue is omitted, create-data-binding resolves it from Creatio when runtime lookup data is available. Image content columns accept either a base64 string or a path to a file inside the workspace to encode")]
	public string? ValuesJson { get; set; }

	[Option("localizations", Required = false, HelpText = "Localized values as JSON object keyed by culture name (for example en-US) and column name")]
	public string? LocalizationsJson { get; set; }

	/// <summary>Gets or sets the workspace root containing the .clio/workspaceSettings.json marker.</summary>
	[Option("workspace-path", Required = false, HelpText = "Workspace root containing .clio/workspaceSettings.json, not the package directory. Defaults to the current workspace")]
	public string? WorkspacePath { get; set; }
}

/// <summary>
/// Options for the <c>add-data-binding-row</c> command.
/// </summary>
[Verb("add-data-binding-row", HelpText = "Add or replace a row in a package data binding")]
public class AddDataBindingRowOptions {
	[Option("package", Required = true, HelpText = "Target package name: a plain folder name under packages/")]
	public string PackageName { get; set; } = string.Empty;

	[Option("binding-name", Required = true, HelpText = "Binding folder name: a plain folder name under the package Data folder")]
	public string BindingName { get; set; } = string.Empty;

	[Option("values", Required = true, HelpText = "Row values as JSON object keyed by column name. Non-null lookup and image-reference columns should use {\"value\":\"...\",\"displayValue\":\"...\"}. Image content columns accept either a base64 string or a path to a file inside the workspace to encode")]
	public string ValuesJson { get; set; } = string.Empty;

	[Option("localizations", Required = false, HelpText = "Localized values as JSON object keyed by culture name (for example en-US) and column name")]
	public string? LocalizationsJson { get; set; }

	/// <summary>Gets or sets the workspace root containing the .clio/workspaceSettings.json marker.</summary>
	[Option("workspace-path", Required = false, HelpText = "Workspace root containing .clio/workspaceSettings.json, not the package directory. Defaults to the current workspace")]
	public string? WorkspacePath { get; set; }
}

/// <summary>
/// Options for the <c>remove-data-binding-row</c> command.
/// </summary>
[Verb("remove-data-binding-row", HelpText = "Remove a row from a package data binding")]
public class RemoveDataBindingRowOptions {
	[Option("package", Required = true, HelpText = "Target package name: a plain folder name under packages/")]
	public string PackageName { get; set; } = string.Empty;

	[Option("binding-name", Required = true, HelpText = "Binding folder name: a plain folder name under the package Data folder")]
	public string BindingName { get; set; } = string.Empty;

	[Option("key-value", Required = true, HelpText = "Primary-key value of the row to delete")]
	public string KeyValue { get; set; } = string.Empty;

	/// <summary>Gets or sets the workspace root containing the .clio/workspaceSettings.json marker.</summary>
	[Option("workspace-path", Required = false, HelpText = "Workspace root containing .clio/workspaceSettings.json, not the package directory. Defaults to the current workspace")]
	public string? WorkspacePath { get; set; }
}

/// <summary>
/// Creates or regenerates package data-binding files from a resolved schema.
/// </summary>
public class CreateDataBindingCommand(IDataBindingService dataBindingService, ILogger logger)
	: Command<CreateDataBindingOptions> {
	public override int Execute(CreateDataBindingOptions options) {
		try {
			dataBindingService.CreateBinding(options);
			logger.WriteInfo("Done");
			return 0;
		}
		catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
/// Adds or replaces a row inside an existing package data binding.
/// </summary>
public class AddDataBindingRowCommand(IDataBindingService dataBindingService, ILogger logger)
	: Command<AddDataBindingRowOptions> {
	public override int Execute(AddDataBindingRowOptions options) {
		try {
			dataBindingService.AddOrUpdateRow(options);
			logger.WriteInfo("Done");
			return 0;
		}
		catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
/// Removes a row from an existing package data binding.
/// </summary>
public class RemoveDataBindingRowCommand(IDataBindingService dataBindingService, ILogger logger)
	: Command<RemoveDataBindingRowOptions> {
	public override int Execute(RemoveDataBindingRowOptions options) {
		try {
			dataBindingService.RemoveRow(options);
			logger.WriteInfo("Done");
			return 0;
		}
		catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}

/// <summary>
/// Shared data-binding service used by the CLI commands and MCP tools.
/// </summary>
public interface IDataBindingService {
	/// <summary>
	/// Creates or regenerates a binding folder from the requested schema.
	/// Validates and serializes all content before modifying binding files; input validation failures preserve existing artifacts.
	/// </summary>
	void CreateBinding(CreateDataBindingOptions options);

	/// <summary>
	/// Adds or replaces a row inside an existing binding.
	/// </summary>
	void AddOrUpdateRow(AddDataBindingRowOptions options);

	/// <summary>
	/// Removes a row from an existing binding.
	/// </summary>
	void RemoveRow(RemoveDataBindingRowOptions options);
}

internal interface IDataBindingSchemaClient {
	DataBindingSchema Fetch(string schemaName);
}

internal interface IDataBindingSchemaResolver {
	DataBindingSchema Resolve(string schemaName);
}

/// <summary>
/// Provides built-in offline data-binding schema templates for stable Creatio entities.
/// </summary>
public interface IDataBindingTemplateCatalog {
	/// <summary>
	/// Determines whether a built-in template exists for the requested schema.
	/// </summary>
	/// <param name="schemaName">The entity schema name.</param>
	/// <returns><c>true</c> when a built-in template exists; otherwise, <c>false</c>.</returns>
	bool HasTemplate(string schemaName);
}

internal interface IDataBindingTemplateSchemaCatalog : IDataBindingTemplateCatalog {
	bool TryGetTemplate(string schemaName, out DataBindingSchema schema);
}

internal interface IDataBindingSerializer {
	string SerializeDescriptor(DataBindingDescriptorFile descriptor);

	string SerializePackageData(DataBindingPackageDataFile dataFile);
}

internal interface IDataBindingValueConverter {
	/// <summary>Converts a JSON value to the CLR value a binding row stores for the column's data type.</summary>
	/// <param name="valueNode">The JSON value.</param>
	/// <param name="dataTypeUId">The column's data type.</param>
	/// <param name="columnName">The column name, for messages.</param>
	/// <param name="allowEmptyString">Whether an empty string is a valid value.</param>
	/// <param name="fileBasePath">
	/// The workspace root. For an image-content or a binary (Binary, File) column a value that names an existing file
	/// strictly inside it, reached through no link, is replaced by that file's bytes in base64. A path outside it is
	/// refused unless the value is valid base64; for a binary column a missing file is refused too.
	/// <see langword="null"/> reads no file at all, and a binary value must then be base64.
	/// </param>
	/// <returns>The converted value.</returns>
	object? ConvertValue(
		JsonNode? valueNode,
		Guid dataTypeUId,
		string columnName,
		bool allowEmptyString,
		string? fileBasePath = null);

	string NormalizeKeyValue(object? value, Guid dataTypeUId);

	bool IsStringLike(Guid dataTypeUId);
}

internal interface IDataBindingDisplayValueResolver {
	bool TryResolveDisplayValue(DataBindingColumnDefinition column, object? value, out string? displayValue);
}

internal sealed class DataBindingService(
	IDataBindingSchemaResolver schemaResolver,
	IDataBindingTemplateCatalog templateCatalog,
	IDataBindingSerializer serializer,
	IDataBindingValueConverter valueConverter,
	IDataBindingDisplayValueResolver displayValueResolver,
	IWorkspacePathBuilder workspacePathBuilder,
	IFileSystem fileSystem,
	IDataBindingSnapshotReader snapshotReader,
	IBindingBinaryColumnTypeResolver binaryColumnTypeResolver,
	ILogger logger) : IDataBindingService {
	private const string PackagesFolderName = "packages";
	private const string DataFolderName = "Data";
	private const string LocalizationFolderName = "Localization";
	private const string DescriptorFileName = "descriptor.json";
	private const string DataFileName = "data.json";
	private const string FilterFileName = "filter.json";
	private const string PackageNameLabel = "Package name";
	private const string BindingNameLabel = "Binding name";
	private const string DefaultBindingNameLabel = "Binding name (the schema name when binding-name is omitted)";

	public void CreateBinding(CreateDataBindingOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		if (options.FromEnvironment) {
			CreateBindingFromEnvironment(options);
			return;
		}

		ValidateCreateOptions(options);

		string workspaceRoot = ResolveWorkspaceRoot(options.WorkspacePath);
		string packagePath = ResolvePackagePath(workspaceRoot, options.PackageName);
		string bindingName = ResolveCreateBindingName(options);
		string bindingDirectoryPath = fileSystem.Combine(packagePath, DataFolderName, bindingName);
		EnsureBindingFilesConfined(workspaceRoot, bindingDirectoryPath);
		DataBindingSchema schema = schemaResolver.Resolve(options.SchemaName);

		DataBindingDescriptorFile? existingDescriptor =
			ReadExistingDescriptorOfSchema(bindingDirectoryPath, bindingName, schema.Name);

		Dictionary<string, JsonNode?>? values = ParseColumnObject(options.ValuesJson, "values", required: false);
		Dictionary<string, Dictionary<string, JsonNode?>>? localizations =
			ParseLocalizations(options.LocalizationsJson);

		HashSet<string>? selectedColumns = values?.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (selectedColumns is not null && localizations is not null) {
			selectedColumns.UnionWith(localizations.Values.SelectMany(columns => columns.Keys));
		}

		bool isTemplate = values is null;
		schema = WithBinaryColumnTypes(schema, isTemplate ? null : selectedColumns);
		List<DataBindingColumnDefinition> descriptorColumns = BuildDescriptorColumns(
			schema,
			selectedColumns,
			includeAllColumns: isTemplate,
			out IReadOnlyList<string> skippedColumns);
		if (skippedColumns.Count > 0) {
			logger.WriteWarning(
				$"Binding '{bindingName}' was written without column(s) of a type a binding cannot carry: "
				+ string.Join("; ", skippedColumns) + ".");
		}
		ApplyForceUpdateMarks(bindingName, descriptorColumns, existingDescriptor,
			DataBindingForceUpdateMarks.Normalize(options.ForceUpdateColumns));
		DataBindingDescriptorFile descriptor = BuildDescriptor(
			existingDescriptor?.Descriptor.UId,
			bindingName,
			options.InstallType,
			schema,
			descriptorColumns);

		DataBindingPackageDataFile dataFile = isTemplate
			? BuildTemplateData(descriptorColumns)
			: BuildDataFile(
				schema,
				descriptorColumns,
				values!,
				allowEmptyPrimaryKey: false,
				autoGeneratePrimaryKey: true,
				allowRemoteDisplayValueResolution:
				!string.IsNullOrWhiteSpace(options.Environment) || !string.IsNullOrWhiteSpace(options.Uri),
				valueFileBasePath: workspaceRoot);

		string descriptorContent = serializer.SerializeDescriptor(descriptor);
		string dataContent = serializer.SerializePackageData(dataFile);
		string localizationDirectoryPath = fileSystem.Combine(bindingDirectoryPath, LocalizationFolderName);
		Dictionary<string, string> localizationFiles = BuildLocalizationFiles(
				schema, dataFile, localizations, createTemplateDefault: isTemplate,
				descriptorColumns, valueFileBasePath: workspaceRoot)
			.ToDictionary(file => fileSystem.Combine(localizationDirectoryPath, file.Key), file => file.Value);
		EnsureWriteTargetsConfined(workspaceRoot, bindingDirectoryPath, localizationFiles.Keys);

		WriteBindingFolder(packagePath, bindingDirectoryPath, descriptorContent, dataContent, localizationFiles,
			createLocalizationFolder: true);
	}

	/// <summary>
	/// Writes one existing DB binding to the package folder as the platform's package export writes it.
	/// </summary>
	/// <remarks>
	/// Everything is read before anything is written, so a failed read leaves the folder on disk as it was. Only
	/// <c>Data/&lt;binding&gt;/</c> is replaced; the export's <c>Localization</c> folder exists only when the binding
	/// has a culture snapshot, so it is written only then.
	/// </remarks>
	private void CreateBindingFromEnvironment(CreateDataBindingOptions options) {
		ValidateFromEnvironmentOptions(options);
		string workspaceRoot = ResolveWorkspaceRoot(options.WorkspacePath);
		string packagePath = ResolvePackagePath(workspaceRoot, options.PackageName);
		string requestedBindingName = ResolveCreateBindingName(options);

		DataBindingSnapshot snapshot = snapshotReader.Read(options.PackageName, requestedBindingName);
		// The folder is named after the stored registration, as the export names it: the name lookup is not case
		// sensitive, and a folder named in the caller's casing would sit next to the export's on a case-sensitive
		// file system instead of replacing it.
		string bindingName = snapshot.Descriptor.Descriptor.Name;
		DataBindingPathGuard.RequirePlainName(bindingName, BindingNameLabel);
		string bindingDirectoryPath = fileSystem.Combine(packagePath, DataFolderName, bindingName);
		EnsureBindingFilesConfined(workspaceRoot, bindingDirectoryPath);
		string schemaName = snapshot.Descriptor.Descriptor.Schema.Name;
		if (!string.IsNullOrWhiteSpace(options.SchemaName) &&
			!string.Equals(options.SchemaName.Trim(), schemaName, StringComparison.OrdinalIgnoreCase)) {
			throw new InvalidOperationException(
				$"Binding '{bindingName}' is a binding of schema '{schemaName}', not '{options.SchemaName.Trim()}'.");
		}

		ReadExistingDescriptorOfSchema(bindingDirectoryPath, bindingName, schemaName);
		// A culture name comes from the environment and becomes a file name: it must be a plain culture name, and the
		// file must stay under Data/<binding>/Localization/.
		foreach (string culture in snapshot.Localizations.Keys) {
			DataBindingPathGuard.RequireCultureName(culture);
		}
		string localizationDirectoryPath = fileSystem.Combine(bindingDirectoryPath, LocalizationFolderName);
		Dictionary<string, string> localizationFiles = snapshot.Localizations.ToDictionary(
			pair => fileSystem.Combine(localizationDirectoryPath, $"data.{pair.Key}.json"), pair => pair.Value,
			StringComparer.OrdinalIgnoreCase);
		EnsureWriteTargetsConfined(workspaceRoot, bindingDirectoryPath, localizationFiles.Keys);
		WriteBindingFolder(packagePath, bindingDirectoryPath, serializer.SerializeDescriptor(snapshot.Descriptor),
			snapshot.Data, localizationFiles, createLocalizationFolder: localizationFiles.Count > 0);
	}

	/// <summary>
	/// Reads the descriptor already on disk, refusing it when it belongs to a binding of another schema.
	/// </summary>
	private DataBindingDescriptorFile? ReadExistingDescriptorOfSchema(
		string bindingDirectoryPath, string bindingName, string schemaName) {
		DataBindingDescriptorFile? existingDescriptor = TryReadDescriptor(bindingDirectoryPath);
		if (existingDescriptor is not null &&
			!string.Equals(existingDescriptor.Descriptor.Schema.Name, schemaName, StringComparison.Ordinal)) {
			throw new InvalidOperationException(
				$"Binding '{bindingName}' already exists for schema '{existingDescriptor.Descriptor.Schema.Name}'.");
		}

		return existingDescriptor;
	}

	/// <param name="localizationFiles">Localization file contents keyed by full file path, already confined.</param>
	private void WriteBindingFolder(
		string packagePath,
		string bindingDirectoryPath,
		string descriptorContent,
		string dataContent,
		Dictionary<string, string> localizationFiles,
		bool createLocalizationFolder) {
		fileSystem.CreateDirectoryIfNotExists(fileSystem.Combine(packagePath, DataFolderName));
		fileSystem.CreateDirectoryIfNotExists(bindingDirectoryPath);
		fileSystem.WriteAllTextToFile(fileSystem.Combine(bindingDirectoryPath, DescriptorFileName), descriptorContent);
		fileSystem.WriteAllTextToFile(fileSystem.Combine(bindingDirectoryPath, DataFileName), dataContent);
		fileSystem.WriteAllTextToFile(fileSystem.Combine(bindingDirectoryPath, FilterFileName), string.Empty);

		string localizationDirectoryPath = fileSystem.Combine(bindingDirectoryPath, LocalizationFolderName);
		fileSystem.DeleteDirectoryIfExists(localizationDirectoryPath);
		if (!createLocalizationFolder) {
			return;
		}

		fileSystem.CreateDirectoryIfNotExists(localizationDirectoryPath);
		WriteFiles(localizationFiles);
	}

	public void AddOrUpdateRow(AddDataBindingRowOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		ValidateAddOptions(options);

		string workspaceRoot = ResolveWorkspaceRoot(options.WorkspacePath);
		string bindingDirectoryPath = ResolveBindingDirectory(workspaceRoot, options.PackageName, options.BindingName);
		DataBindingDescriptorFile descriptor = ReadDescriptor(bindingDirectoryPath);
		DataBindingPackageDataFile dataFile = ReadDataFile(bindingDirectoryPath);

		Dictionary<string, JsonNode?> values = ParseColumnObject(options.ValuesJson, "values", required: true)!;
		Dictionary<string, Dictionary<string, JsonNode?>>? localizations =
			ParseLocalizations(options.LocalizationsJson);

		DataBindingRuntimeDescriptor runtimeDescriptor = DataBindingRuntimeDescriptor.FromDescriptor(descriptor, valueConverter);
		DataBindingRow newRow = BuildRow(
			runtimeDescriptor,
			values,
			allowEmptyPrimaryKey: false,
			autoGeneratePrimaryKey: true,
			allowRemoteDisplayValueResolution: false,
			valueFileBasePath: workspaceRoot);
		string key = GetPrimaryKey(newRow, runtimeDescriptor);
		int existingIndex = FindRowIndex(dataFile.PackageData, runtimeDescriptor, key);
		if (existingIndex >= 0) {
			dataFile.PackageData[existingIndex] = newRow;
		}
		else {
			dataFile.PackageData.Add(newRow);
		}
		Dictionary<string, string> localizationFiles = BuildLocalizationFilesForRow(
			workspaceRoot, bindingDirectoryPath, runtimeDescriptor, key, localizations);
		EnsureWriteTargetsConfined(workspaceRoot, bindingDirectoryPath, localizationFiles.Keys);

		fileSystem.WriteAllTextToFile(fileSystem.Combine(bindingDirectoryPath, DataFileName),
			serializer.SerializePackageData(dataFile));
		if (localizationFiles.Count > 0) {
			fileSystem.CreateDirectoryIfNotExists(fileSystem.Combine(bindingDirectoryPath, LocalizationFolderName));
		}
		WriteFiles(localizationFiles);
	}

	public void RemoveRow(RemoveDataBindingRowOptions options) {
		ArgumentNullException.ThrowIfNull(options);
		ValidateRemoveOptions(options);

		string workspaceRoot = ResolveWorkspaceRoot(options.WorkspacePath);
		string bindingDirectoryPath = ResolveBindingDirectory(workspaceRoot, options.PackageName, options.BindingName);
		DataBindingDescriptorFile descriptor = ReadDescriptor(bindingDirectoryPath);
		DataBindingPackageDataFile dataFile = ReadDataFile(bindingDirectoryPath);
		DataBindingRuntimeDescriptor runtimeDescriptor = DataBindingRuntimeDescriptor.FromDescriptor(descriptor, valueConverter);
		string normalizedKeyValue = valueConverter.NormalizeKeyValue(
			valueConverter.ConvertValue(JsonValue.Create(options.KeyValue), runtimeDescriptor.PrimaryColumn.DataTypeValueUId,
				runtimeDescriptor.PrimaryColumn.ColumnName, allowEmptyString: false),
			runtimeDescriptor.PrimaryColumn.DataTypeValueUId);
		int rowIndex = FindRowIndex(dataFile.PackageData, runtimeDescriptor, normalizedKeyValue);
		if (rowIndex < 0) {
			throw new InvalidOperationException(
				$"Row with key '{options.KeyValue}' was not found in binding '{options.BindingName}'.");
		}

		dataFile.PackageData.RemoveAt(rowIndex);
		IReadOnlyList<string> existingLocalizationFiles = ListLocalizationFiles(bindingDirectoryPath);
		EnsureConfined(workspaceRoot, existingLocalizationFiles);
		Dictionary<string, string> localizationFiles =
			BuildLocalizationFilesWithoutRow(existingLocalizationFiles, runtimeDescriptor, normalizedKeyValue);
		EnsureWriteTargetsConfined(workspaceRoot, bindingDirectoryPath, localizationFiles.Keys);

		fileSystem.WriteAllTextToFile(fileSystem.Combine(bindingDirectoryPath, DataFileName),
			serializer.SerializePackageData(dataFile));
		WriteFiles(localizationFiles);
	}

	private void ValidateCreateOptions(CreateDataBindingOptions options) {
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			throw new InvalidOperationException("--schema is required unless --from-environment is set.");
		}
		bool requiresEnvironment = !templateCatalog.HasTemplate(options.SchemaName);
		if (requiresEnvironment &&
			string.IsNullOrWhiteSpace(options.Environment) &&
			string.IsNullOrWhiteSpace(options.Uri)) {
			throw new InvalidOperationException("create-data-binding requires --environment or --uri.");
		}
		if (string.IsNullOrWhiteSpace(options.PackageName)) {
			throw new InvalidOperationException("--package is required.");
		}
		if (options.InstallType is < 0 or > 3) {
			throw new InvalidOperationException("--install-type must be between 0 and 3.");
		}
		DataBindingPathGuard.RequirePlainName(options.PackageName, PackageNameLabel);
		DataBindingPathGuard.RequirePlainName(ResolveCreateBindingName(options),
			string.IsNullOrWhiteSpace(options.BindingName) ? DefaultBindingNameLabel : BindingNameLabel);
	}

	private static void ValidateFromEnvironmentOptions(CreateDataBindingOptions options) {
		if (string.IsNullOrWhiteSpace(options.Environment) && string.IsNullOrWhiteSpace(options.Uri)) {
			throw new InvalidOperationException("create-data-binding --from-environment requires --environment or --uri.");
		}
		if (string.IsNullOrWhiteSpace(options.PackageName)) {
			throw new InvalidOperationException("--package is required.");
		}
		if (string.IsNullOrWhiteSpace(options.BindingName) && string.IsNullOrWhiteSpace(options.SchemaName)) {
			throw new InvalidOperationException(
				"--from-environment requires --binding-name, or --schema when the binding is named after its schema.");
		}
		if (options.ValuesJson is not null || options.LocalizationsJson is not null) {
			throw new InvalidOperationException(
				"--from-environment writes the binding's stored rows and localizations; it cannot be combined with "
				+ "--values or --localizations.");
		}
		if (DataBindingForceUpdateMarks.Normalize(options.ForceUpdateColumns) is not null) {
			throw new InvalidOperationException(
				"--from-environment writes the binding's stored marks as they are; it cannot be combined with "
				+ "--force-update-columns. Set the marks with create-data-binding-db --force-update-columns first.");
		}
		DataBindingPathGuard.RequirePlainName(options.PackageName, PackageNameLabel);
		DataBindingPathGuard.RequirePlainName(ResolveCreateBindingName(options),
			string.IsNullOrWhiteSpace(options.BindingName) ? DefaultBindingNameLabel : BindingNameLabel);
	}

	/// <summary>
	/// The binding to create or read: <c>--binding-name</c>, or the <c>--schema</c> name when it is omitted. The same
	/// rule holds with and without <c>--from-environment</c>.
	/// </summary>
	private static string ResolveCreateBindingName(CreateDataBindingOptions options) =>
		string.IsNullOrWhiteSpace(options.BindingName) ? options.SchemaName.Trim() : options.BindingName.Trim();

	private static void ValidateAddOptions(AddDataBindingRowOptions options) {
		if (string.IsNullOrWhiteSpace(options.PackageName)) {
			throw new InvalidOperationException("--package is required.");
		}
		if (string.IsNullOrWhiteSpace(options.BindingName)) {
			throw new InvalidOperationException("--binding-name is required.");
		}
		if (string.IsNullOrWhiteSpace(options.ValuesJson)) {
			throw new InvalidOperationException("--values is required.");
		}
		DataBindingPathGuard.RequirePlainName(options.PackageName, PackageNameLabel);
		DataBindingPathGuard.RequirePlainName(options.BindingName, BindingNameLabel);
	}

	private static void ValidateRemoveOptions(RemoveDataBindingRowOptions options) {
		if (string.IsNullOrWhiteSpace(options.PackageName)) {
			throw new InvalidOperationException("--package is required.");
		}
		if (string.IsNullOrWhiteSpace(options.BindingName)) {
			throw new InvalidOperationException("--binding-name is required.");
		}
		if (string.IsNullOrWhiteSpace(options.KeyValue)) {
			throw new InvalidOperationException("--key-value is required.");
		}
		DataBindingPathGuard.RequirePlainName(options.PackageName, PackageNameLabel);
		DataBindingPathGuard.RequirePlainName(options.BindingName, BindingNameLabel);
	}

	private string ResolveWorkspaceRoot(string? explicitWorkspacePath) {
		string rootPath = string.IsNullOrWhiteSpace(explicitWorkspacePath)
			? workspacePathBuilder.RootPath
			: fileSystem.GetFullPath(explicitWorkspacePath);
		if (!fileSystem.ExistsDirectory(rootPath)) {
			throw new InvalidOperationException($"Workspace path not found: {rootPath}");
		}

		string workspaceSettingsPath = fileSystem.Combine(rootPath, ".clio", "workspaceSettings.json");
		if (!fileSystem.ExistsFile(workspaceSettingsPath)) {
			throw new InvalidOperationException(
				$"Workspace root was not detected at '{rootPath}': missing '{workspaceSettingsPath}'. " +
				"Supply --workspace-path with the workspace root containing .clio/workspaceSettings.json, not the package directory. " +
				"The package is resolved under packages/<package-name> beneath that root.");
		}

		return rootPath;
	}

	private string ResolvePackagePath(string workspaceRoot, string packageName) {
		string packagePath = fileSystem.Combine(workspaceRoot, PackagesFolderName, packageName);
		EnsureConfined(workspaceRoot, [packagePath]);
		if (!fileSystem.ExistsDirectory(packagePath)) {
			throw new InvalidOperationException($"Package directory not found: {packagePath}");
		}

		return packagePath;
	}

	private string ResolveBindingDirectory(string workspaceRoot, string packageName, string bindingName) {
		string packagePath = ResolvePackagePath(workspaceRoot, packageName);
		string bindingDirectoryPath = fileSystem.Combine(packagePath, DataFolderName, bindingName);
		EnsureBindingFilesConfined(workspaceRoot, bindingDirectoryPath);
		if (!fileSystem.ExistsDirectory(bindingDirectoryPath)) {
			throw new InvalidOperationException($"Binding directory not found: {bindingDirectoryPath}");
		}

		return bindingDirectoryPath;
	}

	private IEnumerable<string> GetBindingFilePaths(string bindingDirectoryPath) => [
		fileSystem.Combine(bindingDirectoryPath, DescriptorFileName),
		fileSystem.Combine(bindingDirectoryPath, DataFileName),
		fileSystem.Combine(bindingDirectoryPath, FilterFileName),
		fileSystem.Combine(bindingDirectoryPath, LocalizationFolderName)
	];

	private void EnsureBindingFilesConfined(string workspaceRoot, string bindingDirectoryPath) =>
		EnsureConfined(workspaceRoot, GetBindingFilePaths(bindingDirectoryPath));

	// Run again right before the first write, after the schema fetch, the image reads and the reads of the existing
	// culture files, so a link swapped in during that time is still refused. Only the last few system calls before
	// each write remain unchecked.
	private void EnsureWriteTargetsConfined(string workspaceRoot, string bindingDirectoryPath,
		IEnumerable<string> localizationFilePaths) =>
		EnsureConfined(workspaceRoot, GetBindingFilePaths(bindingDirectoryPath).Concat(localizationFilePaths));

	/// <summary>
	/// Refuses a path that leaves <c>&lt;workspace&gt;/packages</c> or passes through a link anywhere below the
	/// workspace root, the <c>packages</c> folder included.
	/// </summary>
	/// <remarks>
	/// The names were validated already; the lexical check still holds if a later change lets a separator through.
	/// The link check is the one only the file system can answer: a link planted inside the workspace would carry a
	/// write, the recursive Localization delete or a read out of it. Unlike the nuget2dll writes, <c>packages</c> is
	/// probed too: the workspace path is an argument of the MCP caller, who can create that link as easily as any
	/// other. Only the workspace root and its ancestors are trusted, because they are what the caller named.
	/// </remarks>
	private void EnsureConfined(string workspaceRoot, IEnumerable<string> paths) {
		string fullWorkspaceRoot = fileSystem.GetFullPath(workspaceRoot);
		string packagesRoot = fileSystem.Combine(fullWorkspaceRoot, PackagesFolderName);
		foreach (string path in paths) {
			string fullPath = fileSystem.GetFullPath(path);
			if (!DataBindingPathGuard.IsStrictlyInside(packagesRoot, fullPath)) {
				throw new InvalidOperationException(
					$"Data binding path must stay inside the workspace packages folder '{packagesRoot}': {fullPath}");
			}
			if (fileSystem.HasLinkWithin(fullWorkspaceRoot, fullPath)) {
				throw new InvalidOperationException(
					$"Data binding path resolves through a symbolic link or a junction: {fullPath}. " +
					"Refusing to read or write through it; replace the link with a real folder or file.");
			}
		}
	}

	private void WriteFiles(IReadOnlyDictionary<string, string> files) {
		foreach ((string filePath, string content) in files) {
			fileSystem.WriteAllTextToFile(filePath, content);
		}
	}

	private DataBindingDescriptorFile? TryReadDescriptor(string bindingDirectoryPath) {
		string descriptorPath = fileSystem.Combine(bindingDirectoryPath, DescriptorFileName);
		if (!fileSystem.ExistsFile(descriptorPath)) {
			return null;
		}

		return JsonSerializer.Deserialize<DataBindingDescriptorFile>(fileSystem.ReadAllText(descriptorPath),
			DataBindingJson.Options);
	}

	private DataBindingDescriptorFile ReadDescriptor(string bindingDirectoryPath) {
		DataBindingDescriptorFile? descriptor = TryReadDescriptor(bindingDirectoryPath);
		if (descriptor is null) {
			throw new InvalidOperationException($"Binding descriptor not found in '{bindingDirectoryPath}'.");
		}

		return descriptor;
	}

	private DataBindingPackageDataFile ReadDataFile(string bindingDirectoryPath) {
		string dataPath = fileSystem.Combine(bindingDirectoryPath, DataFileName);
		if (!fileSystem.ExistsFile(dataPath)) {
			throw new InvalidOperationException($"Binding data file not found in '{bindingDirectoryPath}'.");
		}

		DataBindingPackageDataFile? dataFile = JsonSerializer.Deserialize<DataBindingPackageDataFile>(
			fileSystem.ReadAllText(dataPath),
			DataBindingJson.Options);
		return dataFile ?? new DataBindingPackageDataFile();
	}

	private static Dictionary<string, JsonNode?>? ParseColumnObject(string? json, string argumentName, bool required) {
		if (string.IsNullOrWhiteSpace(json)) {
			if (required) {
				throw new InvalidOperationException($"--{argumentName} must contain a JSON object.");
			}

			return null;
		}

		JsonNode? node;
		try {
			node = JsonNode.Parse(json);
		}
		catch (JsonException exception) {
			throw new InvalidOperationException($"--{argumentName} must contain valid JSON. {exception.Message}");
		}

		if (node is not JsonObject jsonObject) {
			throw new InvalidOperationException($"--{argumentName} must be a JSON object keyed by column name.");
		}

		return jsonObject.ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
	}

	private static Dictionary<string, Dictionary<string, JsonNode?>>? ParseLocalizations(string? json) {
		if (string.IsNullOrWhiteSpace(json)) {
			return null;
		}

		JsonNode? node;
		try {
			node = JsonNode.Parse(json);
		}
		catch (JsonException exception) {
			throw new InvalidOperationException($"--localizations must contain valid JSON. {exception.Message}");
		}

		if (node is not JsonObject culturesObject) {
			throw new InvalidOperationException("--localizations must be a JSON object keyed by culture.");
		}

		Dictionary<string, Dictionary<string, JsonNode?>> result = new(StringComparer.OrdinalIgnoreCase);
		foreach ((string culture, JsonNode? cultureNode) in culturesObject) {
			DataBindingPathGuard.RequireCultureName(culture);
			if (cultureNode is not JsonObject valuesObject) {
				throw new InvalidOperationException(
					$"--localizations entry '{culture}' must be a JSON object keyed by column name.");
			}

			result[culture] = valuesObject.ToDictionary(item => item.Key, item => item.Value,
				StringComparer.OrdinalIgnoreCase);
		}

		return result;
	}

	/// <summary>
	/// Gives every Blob (runtime 13) column the type its designer schema declares, File or Binary, because the runtime
	/// schema cannot tell them apart. Only the columns the binding carries are resolved: all of them in template mode
	/// (<paramref name="onlyColumns"/> is <see langword="null"/>), the selected ones otherwise.
	/// </summary>
	private DataBindingSchema WithBinaryColumnTypes(DataBindingSchema schema, IReadOnlySet<string>? onlyColumns) {
		bool changed = false;
		List<DataBindingSchemaColumn> columns = [];
		foreach (DataBindingSchemaColumn column in schema.Columns) {
			if (column.DataValueType != BlobRuntimeDataValueType || column.TemplateDataTypeValueUId.HasValue
				|| (onlyColumns is not null && !onlyColumns.Contains(column.Name))) {
				columns.Add(column);
				continue;
			}
			(Guid typeUId, bool fromDesigner) = binaryColumnTypeResolver.Resolve(schema.Name, column.Name, Guid.Empty);
			if (!fromDesigner) {
				logger.WriteWarning(
					$"Column '{column.Name}' of '{schema.Name}' is binary, but its designer type could not be read, so the "
					+ "binding declares it as Binary. A File column installs the same way; check the descriptor if a "
					+ "File type is required.");
			}
			columns.Add(column with { TemplateDataTypeValueUId = typeUId });
			changed = true;
		}
		return changed ? schema with { Columns = columns } : schema;
	}

	/// <summary>
	/// Sets the "update on install" marks of <paramref name="descriptorColumns"/>: the requested marks when the call
	/// gave <c>force-update-columns</c>, otherwise the marks the existing descriptor stores for the columns still in
	/// the binding. A stored mark is matched by column UId, then by name. Warns about each stored mark a call cleared.
	/// </summary>
	/// <exception cref="InvalidOperationException">A requested column is the key column or is not in the binding.
	/// </exception>
	private void ApplyForceUpdateMarks(string bindingName, List<DataBindingColumnDefinition> descriptorColumns,
		DataBindingDescriptorFile? existingDescriptor, IReadOnlyList<string>? requestedMarks) {
		List<string> storedMarks = (existingDescriptor?.Descriptor.Columns ?? [])
			.Where(stored => stored.IsForceUpdate)
			.Select(stored => descriptorColumns.FirstOrDefault(column =>
					(stored.ColumnUId != Guid.Empty && column.ColumnUId == stored.ColumnUId)
					|| string.Equals(column.ColumnName, stored.ColumnName, StringComparison.OrdinalIgnoreCase)))
			.Where(column => column is not null && !column.IsKey)
			.Select(column => column!.ColumnName)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		IReadOnlyList<string> marks = storedMarks;
		if (requestedMarks is not null) {
			marks = DataBindingForceUpdateMarks.Resolve(bindingName, requestedMarks,
				descriptorColumns.Select(column => column.ColumnName),
				descriptorColumns.Where(column => column.IsKey).Select(column => column.ColumnName));
			IReadOnlyList<string> cleared = DataBindingForceUpdateMarks.Cleared(storedMarks, marks);
			if (cleared.Count > 0) {
				logger.WriteWarning(DataBindingForceUpdateMarks.BuildClearedWarning(bindingName, cleared));
			}
		}
		foreach (DataBindingColumnDefinition column in descriptorColumns) {
			column.IsForceUpdate = marks.Contains(column.ColumnName, StringComparer.OrdinalIgnoreCase);
		}
	}

	/// <summary>The runtime <c>dataValueType</c> of a Blob column, which may be a Binary or a File column.</summary>
	private const int BlobRuntimeDataValueType = 13;

	private static List<DataBindingColumnDefinition> BuildDescriptorColumns(
		DataBindingSchema schema,
		HashSet<string>? selectedColumns,
		bool includeAllColumns,
		out IReadOnlyList<string> skippedColumns) {
		IEnumerable<DataBindingSchemaColumn> columns = includeAllColumns
			? schema.Columns
			: schema.Columns.Where(column =>
				selectedColumns!.Contains(column.Name) ||
				string.Equals(column.UId.ToString(), schema.PrimaryColumnUId.ToString(), StringComparison.OrdinalIgnoreCase));

		List<string> skipped = [];
		List<DataBindingColumnDefinition> descriptorColumns = [];
		foreach (DataBindingSchemaColumn column in columns) {
			Guid dataTypeValueUId;
			try {
				dataTypeValueUId = column.TemplateDataTypeValueUId
					?? DataValueTypeMap.FromRuntimeValueType(column.DataValueType);
			}
			catch (InvalidOperationException exception) when (includeAllColumns && column.UId != schema.PrimaryColumnUId) {
				// Template mode lists every column of the schema, so one column of an unsupported type must not fail
				// the whole template. A column the caller named in --values still fails below, because it is explicit.
				skipped.Add($"'{column.Name}' ({exception.Message})");
				continue;
			}
			descriptorColumns.Add(new DataBindingColumnDefinition {
				ColumnUId = column.UId,
				IsForceUpdate = false,
				IsKey = column.UId == schema.PrimaryColumnUId,
				ColumnName = column.Name,
				DataTypeValueUId = dataTypeValueUId,
				ReferenceSchemaName = column.ReferenceSchemaName
			});
		}
		descriptorColumns = descriptorColumns
			.OrderBy(column => column.ColumnName, StringComparer.Ordinal)
			.ToList();
		skippedColumns = skipped;

		if (!descriptorColumns.Any(column => column.IsKey)) {
			throw new InvalidOperationException($"Schema '{schema.Name}' does not expose a primary column.");
		}

		return descriptorColumns;
	}

	private static DataBindingDescriptorFile BuildDescriptor(
		Guid? existingUid,
		string bindingName,
		int installType,
		DataBindingSchema schema,
		List<DataBindingColumnDefinition> descriptorColumns) {
		return new DataBindingDescriptorFile {
			Descriptor = new DataBindingDescriptor {
				UId = existingUid ?? Guid.NewGuid(),
				Name = bindingName,
				ModifiedOnUtc = $"/Date({DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()})/",
				InstallType = installType,
				Schema = new DataBindingSchemaRef {
					UId = schema.UId,
					Name = schema.Name
				},
				Columns = descriptorColumns
			}
		};
	}

	private static DataBindingPackageDataFile BuildTemplateData(
		IReadOnlyCollection<DataBindingColumnDefinition> descriptorColumns) {
		List<DataBindingRowValue> row = descriptorColumns.Select(CreateTemplateRowValue).ToList();
		return new DataBindingPackageDataFile {
			PackageData = [new DataBindingRow { Row = row }]
		};
	}

	private static DataBindingRowValue CreateTemplateRowValue(DataBindingColumnDefinition column) {
		DataBindingRowValue rowValue = new() {
			SchemaColumnUId = column.ColumnUId,
			Value = string.Empty
		};
		if (RequiresDisplayValue(column)) {
			rowValue.DisplayValue = string.Empty;
		}

		return rowValue;
	}

	private DataBindingPackageDataFile BuildDataFile(
		DataBindingSchema schema,
		IReadOnlyCollection<DataBindingColumnDefinition> descriptorColumns,
		Dictionary<string, JsonNode?> values,
		bool allowEmptyPrimaryKey,
		bool autoGeneratePrimaryKey,
		bool allowRemoteDisplayValueResolution,
		string? valueFileBasePath = null) {
		DataBindingRuntimeDescriptor descriptor =
			DataBindingRuntimeDescriptor.FromSchema(schema, descriptorColumns, valueConverter);
		return new DataBindingPackageDataFile {
			PackageData = [
				BuildRow(
					descriptor,
					values,
					allowEmptyPrimaryKey,
					autoGeneratePrimaryKey,
					allowRemoteDisplayValueResolution,
					valueFileBasePath)
			]
		};
	}

	private DataBindingRow BuildRow(
		DataBindingRuntimeDescriptor descriptor,
		Dictionary<string, JsonNode?> values,
		bool allowEmptyPrimaryKey,
		bool autoGeneratePrimaryKey = false,
		bool allowRemoteDisplayValueResolution = false,
		string? valueFileBasePath = null) {
		Dictionary<string, JsonNode?> resolvedValues = EnsurePrimaryKeyValue(descriptor, values, autoGeneratePrimaryKey);
		List<DataBindingRowValue> row = [];
		foreach ((string columnName, JsonNode? node) in resolvedValues.OrderBy(item => item.Key, StringComparer.Ordinal)) {
			if (!descriptor.ColumnsByName.TryGetValue(columnName, out DataBindingColumnDefinition? column)) {
				throw new InvalidOperationException($"Column '{columnName}' is not part of binding '{descriptor.Name}'.");
			}

			row.Add(BuildMainRowValue(
				column,
				node,
				allowEmptyPrimaryKey || !column.IsKey,
				allowRemoteDisplayValueResolution,
				valueFileBasePath));
		}

		DataBindingColumnDefinition primaryColumn = descriptor.PrimaryColumn;
		if (row.All(value => value.SchemaColumnUId != primaryColumn.ColumnUId)) {
			throw new InvalidOperationException(
				$"Column '{primaryColumn.ColumnName}' is required because it is the binding primary key.");
		}

		return new DataBindingRow { Row = row };
	}

	private static Dictionary<string, JsonNode?> EnsurePrimaryKeyValue(
		DataBindingRuntimeDescriptor descriptor,
		Dictionary<string, JsonNode?> values,
		bool autoGeneratePrimaryKey) {
		if (TryGetExplicitPrimaryKeyValue(values, descriptor.PrimaryColumn.ColumnName, out JsonNode? primaryKeyValue) &&
			!IsMissingPrimaryKeyValue(primaryKeyValue)) {
			return values;
		}

		if (!autoGeneratePrimaryKey) {
			return values;
		}

		if (DataValueTypeMap.Resolve(descriptor.PrimaryColumn.DataTypeValueUId) != typeof(Guid)) {
			throw new InvalidOperationException(
				$"Column '{descriptor.PrimaryColumn.ColumnName}' is required because it is the binding primary key.");
		}

		Dictionary<string, JsonNode?> valuesWithPrimaryKey = new(values, StringComparer.OrdinalIgnoreCase) {
			[descriptor.PrimaryColumn.ColumnName] = JsonValue.Create(Guid.NewGuid().ToString())
		};
		return valuesWithPrimaryKey;
	}

	private static bool TryGetExplicitPrimaryKeyValue(
		Dictionary<string, JsonNode?> values,
		string primaryColumnName,
		out JsonNode? primaryKeyValue) {
		foreach ((string columnName, JsonNode? node) in values) {
			if (string.Equals(columnName, primaryColumnName, StringComparison.OrdinalIgnoreCase)) {
				primaryKeyValue = node;
				return true;
			}
		}

		primaryKeyValue = null;
		return false;
	}

	private static bool IsMissingPrimaryKeyValue(JsonNode? primaryKeyValue) {
		if (primaryKeyValue is null) {
			return true;
		}

		if (primaryKeyValue is JsonValue jsonValue && jsonValue.TryGetValue<string>(out string? stringValue)) {
			return string.IsNullOrWhiteSpace(stringValue);
		}

		return false;
	}

	private string GetPrimaryKey(DataBindingRow row, DataBindingRuntimeDescriptor descriptor) {
		DataBindingRowValue? keyValue =
			row.Row.SingleOrDefault(value => value.SchemaColumnUId == descriptor.PrimaryColumn.ColumnUId);
		if (keyValue is null) {
			throw new InvalidOperationException(
				$"Row does not contain the primary key column '{descriptor.PrimaryColumn.ColumnName}'.");
		}

		return valueConverter.NormalizeKeyValue(keyValue.Value, descriptor.PrimaryColumn.DataTypeValueUId);
	}

	private int FindRowIndex(IList<DataBindingRow> rows, DataBindingRuntimeDescriptor descriptor, string normalizedKey) {
		for (int index = 0; index < rows.Count; index++) {
			string rowKey = GetPrimaryKey(rows[index], descriptor);
			if (string.Equals(rowKey, normalizedKey, StringComparison.Ordinal)) {
				return index;
			}
		}

		return -1;
	}

	private DataBindingRowValue BuildMainRowValue(
		DataBindingColumnDefinition column,
		JsonNode? node,
		bool allowEmptyString,
		bool allowRemoteDisplayValueResolution,
		string? valueFileBasePath) {
		DataBindingParsedInputValue parsedValue = ParseInputValue(column, node);
		object? converted = valueConverter.ConvertValue(
			parsedValue.ValueNode,
			column.DataTypeValueUId,
			column.ColumnName,
			allowEmptyString,
			fileBasePath: valueFileBasePath);
		object? normalizedValue = NormalizeBindingRowValue(column, converted);
		DataBindingRowValue rowValue = new() {
			SchemaColumnUId = column.ColumnUId,
			Value = normalizedValue
		};
		if (RequiresDisplayValue(column)) {
			rowValue.DisplayValue = ResolveDisplayValue(
				column,
				normalizedValue,
				parsedValue,
				allowRemoteDisplayValueResolution);
		}

		return rowValue;
	}

	private string ResolveDisplayValue(
		DataBindingColumnDefinition column,
		object? normalizedValue,
		DataBindingParsedInputValue parsedValue,
		bool allowRemoteDisplayValueResolution) {
		if (parsedValue.HasDisplayValue) {
			return parsedValue.DisplayValue ?? string.Empty;
		}

		if (IsNullLikeValue(normalizedValue)) {
			return DataValueTypeMap.IsLookup(column.DataTypeValueUId) ? "null" : string.Empty;
		}

		if (allowRemoteDisplayValueResolution &&
			displayValueResolver.TryResolveDisplayValue(column, normalizedValue, out string? displayValue) &&
			displayValue is not null) {
			return displayValue;
		}

		throw new InvalidOperationException(
			$"Column '{column.ColumnName}' requires displayValue. Pass the value as an object like " +
			$"{{\"value\":\"{normalizedValue}\",\"displayValue\":\"...\"}}.");
	}

	private static DataBindingParsedInputValue ParseInputValue(DataBindingColumnDefinition column, JsonNode? node) {
		if (node is not JsonObject objectNode) {
			return new DataBindingParsedInputValue(node, HasDisplayValue: false, DisplayValue: null);
		}

		if (!RequiresDisplayValue(column)) {
			throw new InvalidOperationException(
				$"Column '{column.ColumnName}' expects a scalar JSON value and does not support an object payload.");
		}

		if (!objectNode.TryGetPropertyValue("value", out JsonNode? valueNode)) {
			throw new InvalidOperationException(
				$"Column '{column.ColumnName}' object payload must contain a 'value' property.");
		}

		bool hasDisplayValue = objectNode.TryGetPropertyValue("displayValue", out JsonNode? displayValueNode);
		string? displayValue = ReadDisplayValue(column.ColumnName, displayValueNode);
		return new DataBindingParsedInputValue(valueNode, hasDisplayValue, displayValue);
	}

	private static string? ReadDisplayValue(string columnName, JsonNode? displayValueNode) {
		if (displayValueNode is null) {
			return null;
		}

		if (displayValueNode is JsonValue displayValueJson &&
			displayValueJson.TryGetValue<string>(out string? displayValue)) {
			return displayValue;
		}

		throw new InvalidOperationException(
			$"Column '{columnName}' displayValue must be a JSON string.");
	}

	private static bool RequiresDisplayValue(DataBindingColumnDefinition column) {
		return DataValueTypeMap.IsLookup(column.DataTypeValueUId) ||
			DataValueTypeMap.IsImageReference(column.DataTypeValueUId);
	}

	private static object? NormalizeBindingRowValue(DataBindingColumnDefinition column, object? convertedValue) {
		if (!RequiresDisplayValue(column) || convertedValue is not null) {
			return convertedValue;
		}

		return "null";
	}

	private static bool IsNullLikeValue(object? value) {
		return value is null ||
			string.Equals(Convert.ToString(value, CultureInfo.InvariantCulture), "null", StringComparison.OrdinalIgnoreCase);
	}

	private Dictionary<string, string> BuildLocalizationFiles(
		DataBindingSchema schema,
		DataBindingPackageDataFile dataFile,
		Dictionary<string, Dictionary<string, JsonNode?>>? localizations,
		bool createTemplateDefault,
		IReadOnlyCollection<DataBindingColumnDefinition> descriptorColumns,
		string? valueFileBasePath = null) {
		Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
		DataBindingRuntimeDescriptor descriptor =
			DataBindingRuntimeDescriptor.FromSchema(schema, descriptorColumns, valueConverter);
		DataBindingRow sourceRow = dataFile.PackageData.Single();
		DataBindingRow? defaultTemplateRow = createTemplateDefault
			? BuildLocalizationRowTemplate(descriptor, sourceRow)
			: null;

		if (defaultTemplateRow is not null) {
			DataBindingPackageDataFile defaultFile = new() { PackageData = [defaultTemplateRow] };
			files["data.en-US.json"] = serializer.SerializePackageData(defaultFile);
		}

		if (localizations is null) {
			return files;
		}

		string primaryKey = GetPrimaryKey(sourceRow, descriptor);
		foreach ((string culture, Dictionary<string, JsonNode?> cultureValues) in localizations) {
			DataBindingRow localizedRow = BuildLocalizationRow(descriptor, primaryKey, cultureValues, valueFileBasePath);
			DataBindingPackageDataFile localizedFile = new() { PackageData = [localizedRow] };
			files[$"data.{culture}.json"] = serializer.SerializePackageData(localizedFile);
		}
		return files;
	}

	// Builds the new content of every culture file the row touches before anything is written: the existing files are
	// read and the localized values converted (an image path among them may be refused) while every file is intact.
	private Dictionary<string, string> BuildLocalizationFilesForRow(
		string workspaceRoot,
		string bindingDirectoryPath,
		DataBindingRuntimeDescriptor descriptor,
		string normalizedKey,
		Dictionary<string, Dictionary<string, JsonNode?>>? localizations) {
		Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
		if (localizations is null) {
			return files;
		}

		Dictionary<string, Dictionary<string, JsonNode?>> culturesByPath = localizations.ToDictionary(
			culture => GetCultureFilePath(bindingDirectoryPath, culture.Key), culture => culture.Value,
			StringComparer.OrdinalIgnoreCase);
		EnsureConfined(workspaceRoot, culturesByPath.Keys);
		foreach ((string culturePath, Dictionary<string, JsonNode?> cultureValues) in culturesByPath) {
			DataBindingPackageDataFile localizationFile = fileSystem.ExistsFile(culturePath)
				? JsonSerializer.Deserialize<DataBindingPackageDataFile>(fileSystem.ReadAllText(culturePath), DataBindingJson.Options) ?? new DataBindingPackageDataFile()
				: new DataBindingPackageDataFile();
			DataBindingRow localizedRow = BuildLocalizationRow(descriptor, normalizedKey, cultureValues, workspaceRoot);
			int existingIndex = FindRowIndex(localizationFile.PackageData, descriptor, normalizedKey);
			if (existingIndex >= 0) {
				localizationFile.PackageData[existingIndex] = localizedRow;
			}
			else {
				localizationFile.PackageData.Add(localizedRow);
			}

			files[culturePath] = serializer.SerializePackageData(localizationFile);
		}
		return files;
	}

	private IReadOnlyList<string> ListLocalizationFiles(string bindingDirectoryPath) {
		string localizationDirectoryPath = fileSystem.Combine(bindingDirectoryPath, LocalizationFolderName);
		return fileSystem.ExistsDirectory(localizationDirectoryPath)
			? fileSystem.GetFiles(localizationDirectoryPath, "data.*.json", SearchOption.TopDirectoryOnly)
			: [];
	}

	private string GetCultureFilePath(string bindingDirectoryPath, string culture) =>
		fileSystem.Combine(bindingDirectoryPath, LocalizationFolderName, $"data.{culture}.json");

	// The new content of every culture file that holds the removed row, built before anything is written.
	private Dictionary<string, string> BuildLocalizationFilesWithoutRow(
		IEnumerable<string> localizationFiles, DataBindingRuntimeDescriptor descriptor, string normalizedKeyValue) {
		Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
		foreach (string filePath in localizationFiles) {
			DataBindingPackageDataFile? localizationFile = JsonSerializer.Deserialize<DataBindingPackageDataFile>(
				fileSystem.ReadAllText(filePath),
				DataBindingJson.Options);
			if (localizationFile is null) {
				continue;
			}

			int existingIndex = FindRowIndex(localizationFile.PackageData, descriptor, normalizedKeyValue);
			if (existingIndex >= 0) {
				localizationFile.PackageData.RemoveAt(existingIndex);
				files[filePath] = serializer.SerializePackageData(localizationFile);
			}
		}
		return files;
	}

	private DataBindingRow BuildLocalizationRow(
		DataBindingRuntimeDescriptor descriptor,
		string normalizedKey,
		Dictionary<string, JsonNode?> values,
		string? valueFileBasePath = null) {
		List<DataBindingRowValue> row = [
			new DataBindingRowValue {
				SchemaColumnUId = descriptor.PrimaryColumn.ColumnUId,
				ColumnName = descriptor.PrimaryColumn.ColumnName,
				Value = RestoreKeyValue(normalizedKey, descriptor.PrimaryColumn)
			}
		];

		foreach ((string columnName, JsonNode? node) in values.OrderBy(item => item.Key, StringComparer.Ordinal)) {
			if (!descriptor.ColumnsByName.TryGetValue(columnName, out DataBindingColumnDefinition? column)) {
				throw new InvalidOperationException($"Localization column '{columnName}' is not part of binding '{descriptor.Name}'.");
			}

			if (!valueConverter.IsStringLike(column.DataTypeValueUId)) {
				throw new InvalidOperationException(
					$"Localization column '{columnName}' must be a string-compatible data type.");
			}

			row.Add(new DataBindingRowValue {
				SchemaColumnUId = column.ColumnUId,
				ColumnName = column.ColumnName,
				Value = valueConverter.ConvertValue(
					node,
					column.DataTypeValueUId,
					column.ColumnName,
					allowEmptyString: true,
					fileBasePath: valueFileBasePath)
			});
		}

		return new DataBindingRow { Row = row };
	}

	private DataBindingRow BuildLocalizationRowTemplate(DataBindingRuntimeDescriptor descriptor, DataBindingRow sourceRow) {
		List<DataBindingRowValue> row = [];
		string normalizedKey = GetPrimaryKey(sourceRow, descriptor);
		row.Add(new DataBindingRowValue {
			SchemaColumnUId = descriptor.PrimaryColumn.ColumnUId,
			ColumnName = descriptor.PrimaryColumn.ColumnName,
			Value = RestoreKeyValue(normalizedKey, descriptor.PrimaryColumn)
		});

		foreach (DataBindingColumnDefinition column in descriptor.Columns
			         .Where(column => !column.IsKey && valueConverter.IsStringLike(column.DataTypeValueUId))
			         .OrderBy(column => column.ColumnName, StringComparer.Ordinal)) {
			row.Add(new DataBindingRowValue {
				SchemaColumnUId = column.ColumnUId,
				ColumnName = column.ColumnName,
				Value = string.Empty
			});
		}

		return new DataBindingRow { Row = row };
	}

	private object RestoreKeyValue(string normalizedKey, DataBindingColumnDefinition primaryColumn) {
		if (string.IsNullOrWhiteSpace(normalizedKey)) {
			return string.Empty;
		}

		return valueConverter.ConvertValue(JsonValue.Create(normalizedKey), primaryColumn.DataTypeValueUId,
			primaryColumn.ColumnName, allowEmptyString: false)
			?? normalizedKey;
	}
}

internal sealed class DataBindingSchemaClient(IRuntimeEntitySchemaReader runtimeEntitySchemaReader)
	: IDataBindingSchemaClient {
	public DataBindingSchema Fetch(string schemaName) {
		RuntimeEntitySchemaResult runtimeSchema = runtimeEntitySchemaReader.GetByName(schemaName);
		List<DataBindingSchemaColumn> columns = runtimeSchema.Columns
			.Select(column => new DataBindingSchemaColumn(
				column.UId,
				column.Name,
				column.DataValueType,
				column.ReferenceSchemaName))
			.ToList();
		if (runtimeSchema.PrimaryColumnUId == Guid.Empty) {
			throw new InvalidOperationException($"Schema '{schemaName}' does not expose a primary column.");
		}

		return new DataBindingSchema(
			runtimeSchema.UId,
			runtimeSchema.Name,
			runtimeSchema.PrimaryColumnUId,
			columns,
			runtimeSchema.PrimaryDisplayColumnName);
	}
}

internal sealed class DataBindingDisplayValueResolver(
	IDataBindingSchemaClient schemaClient,
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder) : IDataBindingDisplayValueResolver {
	public bool TryResolveDisplayValue(DataBindingColumnDefinition column, object? value, out string? displayValue) {
		displayValue = null;
		if (string.IsNullOrWhiteSpace(column.ReferenceSchemaName) || value is null) {
			return false;
		}

		string normalizedValue = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
		if (string.IsNullOrWhiteSpace(normalizedValue) ||
			string.Equals(normalizedValue, "null", StringComparison.OrdinalIgnoreCase)) {
			return false;
		}

		DataBindingSchema referenceSchema = schemaClient.Fetch(column.ReferenceSchemaName);
		string? displayColumnName = ResolveDisplayColumnName(referenceSchema);
		if (string.IsNullOrWhiteSpace(displayColumnName)) {
			return false;
		}

		string response = applicationClient.ExecutePostRequest(
			serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select),
			BuildSelectDisplayValueRequest(column.ReferenceSchemaName, displayColumnName, normalizedValue));
		using JsonDocument responseDocument = JsonDocument.Parse(response);
		if (!responseDocument.RootElement.TryGetProperty("rows", out JsonElement rows) ||
			rows.ValueKind != JsonValueKind.Array ||
			rows.GetArrayLength() == 0) {
			return false;
		}

		JsonElement row = rows[0];
		if (!row.TryGetProperty(displayColumnName, out JsonElement displayValueElement)) {
			return false;
		}

		displayValue = displayValueElement.ValueKind switch {
			JsonValueKind.String => displayValueElement.GetString(),
			JsonValueKind.Null => null,
			_ => displayValueElement.GetRawText().Trim('"')
		};
		return displayValue is not null;
	}

	private static string? ResolveDisplayColumnName(DataBindingSchema schema) {
		if (!string.IsNullOrWhiteSpace(schema.PrimaryDisplayColumnName)) {
			return schema.PrimaryDisplayColumnName;
		}

		return schema.Columns.FirstOrDefault(column =>
				string.Equals(column.Name, "Name", StringComparison.OrdinalIgnoreCase))?.Name
			?? schema.Columns.FirstOrDefault(column =>
				string.Equals(column.Name, "Caption", StringComparison.OrdinalIgnoreCase))?.Name;
	}

	private static string BuildSelectDisplayValueRequest(
		string rootSchemaName,
		string displayColumnName,
		string value) {
		return $$"""
			{
			  "rootSchemaName": "{{rootSchemaName}}",
			  "filters": {
			    "isEnabled": true,
			    "trimDateTimeParameterToDate": false,
			    "filterType": 6,
			    "logicalOperation": 0,
			    "items": {
			      "idFilter": {
			        "filterType": 1,
			        "comparisonType": 3,
			        "isEnabled": true,
			        "trimDateTimeParameterToDate": false,
			        "leftExpression": {
			          "expressionType": 0,
			          "columnPath": "Id"
			        },
			        "isAggregative": false,
			        "dataValueType": 0,
			        "rightExpression": {
			          "expressionType": 2,
			          "parameter": {
			            "dataValueType": 0,
			            "value": "{{value}}",
			            "className": "Terrasoft.Parameter"
			          },
			          "className": "Terrasoft.ParameterExpression"
			        },
			        "className": "Terrasoft.CompareFilter"
			      }
			    }
			  },
			  "useLocalization": true,
			  "columns": {
			    "items": {
			      "{{displayColumnName}}": {
			        "expression": {
			          "expressionType": 0,
			          "columnPath": "{{displayColumnName}}"
			        }
			      }
			    }
			  }
			}
			""";
	}
}

internal sealed class DataBindingSchemaResolver(
	IDataBindingTemplateSchemaCatalog templateCatalog,
	IDataBindingSchemaClient schemaClient) : IDataBindingSchemaResolver {
	public DataBindingSchema Resolve(string schemaName) {
		if (templateCatalog.TryGetTemplate(schemaName, out DataBindingSchema schema)) {
			return schema;
		}

		return schemaClient.Fetch(schemaName);
	}
}

internal sealed class DataBindingTemplateCatalog : IDataBindingTemplateSchemaCatalog {
	private static readonly IReadOnlyDictionary<string, DataBindingSchema> Templates =
		new Dictionary<string, DataBindingSchema>(StringComparer.OrdinalIgnoreCase) {
			["SysSettings"] = new(
				new Guid("27aeadd6-d508-4572-8061-5b55b667c902"),
				"SysSettings",
				new Guid("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"),
				[
					new DataBindingSchemaColumn(
						new Guid("13aad544-ec30-4e76-a373-f0cff3202e24"),
						"Code",
						27,
						null),
					new DataBindingSchemaColumn(
						new Guid("64fadca1-ab7c-4471-9d25-68599acc729b"),
						"IsSSPAvailable",
						12,
						null),
					new DataBindingSchemaColumn(
						new Guid("736c30a7-c0ec-4fa9-b034-2552b319b633"),
						"Name",
						28,
						null),
					new DataBindingSchemaColumn(
						new Guid("764cd95a-59b3-4060-b17f-2797d5c76aaa"),
						"IsPersonal",
						12,
						null),
					new DataBindingSchemaColumn(
						new Guid("9e53fd7c-dde4-4502-a64c-b9e34148108b"),
						"Description",
						29,
						null),
					new DataBindingSchemaColumn(
						new Guid("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"),
						"Id",
						0,
						null),
					new DataBindingSchemaColumn(
						new Guid("b2280617-35f9-4006-8634-c557a2e121c2"),
						"ReferenceSchemaUId",
						0,
						"SysSchema"),
					new DataBindingSchemaColumn(
						new Guid("eb971f1a-dd41-4668-99aa-1f2a6b61a1b9"),
						"IsCacheable",
						12,
						null),
					new DataBindingSchemaColumn(
						new Guid("f7960a8a-1fd4-41d2-997a-fd78ea60075f"),
						"ValueTypeName",
						28,
						null)
				]),
			["SysModule"] = new(
				new Guid("2b2ed767-0b4b-4a7b-9de2-d48e14a2c0c5"),
				"SysModule",
				new Guid("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"),
				[
					new DataBindingSchemaColumn(new Guid("bd3cf32d-f9b5-471b-a0ca-f541296b979d"), "Attribute", 27, null),
					new DataBindingSchemaColumn(new Guid("327a0dc4-df63-4f6e-9d33-bc403d284cb6"), "CardSchemaUId", 0, null),
					new DataBindingSchemaColumn(new Guid("cb4bb1d2-d369-406e-8150-502dd7af2199"), "CardModuleUId", 0, null),
					new DataBindingSchemaColumn(new Guid("3da3c3b2-02fb-4cca-80c3-7946d4e8f565"), "Caption", 27, null),
					new DataBindingSchemaColumn(new Guid("e0c474a3-e4bc-457e-bb67-c1ec1b399f60"), "Code", 28, null),
					new DataBindingSchemaColumn(new Guid("48b260f5-5aad-608c-73a9-2b835ef697f4"), "Description", 29, null),
					new DataBindingSchemaColumn(new Guid("d3afc924-2d21-4c0e-b2f3-9f8c180221f9"), "FolderMode", 10, null),
					new DataBindingSchemaColumn(new Guid("eea74681-e019-4885-9a1e-e8261f2665ea"), "GlobalSearchAvailable", 12, null),
					new DataBindingSchemaColumn(new Guid("a0fd39b2-b680-4515-ac3c-72322db4f1b8"), "HasActions", 12, null),
					new DataBindingSchemaColumn(new Guid("34dfc288-1b25-4d53-bdf3-16b58a84e276"), "HasAnalytics", 12, null),
					new DataBindingSchemaColumn(new Guid("80769c54-f4f4-43cb-93f8-0824715969a6"), "HasRecent", 12, null),
					new DataBindingSchemaColumn(new Guid("9a366fd1-19c8-4ba7-9bdd-039f164c08ec"), "HelpContextId", 28, null),
					new DataBindingSchemaColumn(new Guid("ae0e45ca-c495-4fe7-a39d-3ab7278e1617"), "Id", 0, null),
					new DataBindingSchemaColumn(new Guid("48ed5be5-6dcd-44ba-6294-a29c8daef880"), "IconBackground", 27, null),
					new DataBindingSchemaColumn(new Guid("6d827ba7-a622-47cc-8f11-b40b91c7441a"), "Image16", 14, null, new Guid("fa6e6e49-b996-475e-a77e-73904e4c5a88")),
					new DataBindingSchemaColumn(new Guid("ed272316-b65f-41db-a9b4-e53ab939e4d6"), "Image20", 14, null, new Guid("fa6e6e49-b996-475e-a77e-73904e4c5a88")),
					new DataBindingSchemaColumn(new Guid("63f1eb37-455a-4a53-ace2-fa5ef4c3d10f"), "Image32", 1, null, new Guid("b039feb0-ee7c-4884-8aa6-d6d45d84316f")),
					new DataBindingSchemaColumn(new Guid("dedaabd6-732d-47ac-b229-50a8ee02292c"), "IsSystem", 12, null),
					new DataBindingSchemaColumn(new Guid("380d55b9-487c-429b-9aff-e04101ffc307"), "Logo", 1, null, new Guid("b039feb0-ee7c-4884-8aa6-d6d45d84316f")),
					new DataBindingSchemaColumn(new Guid("74a0895a-c418-9012-441c-0c888293e434"), "MobileSectionSchemaUId", 0, null),
					new DataBindingSchemaColumn(new Guid("7b904e78-84bf-408c-a7a1-1287e66837d3"), "ModuleHeader", 27, null),
					new DataBindingSchemaColumn(new Guid("af5bbb5e-9c78-44b7-8fdd-2bfc4353b4a8"), "SectionSchemaUId", 0, null),
					new DataBindingSchemaColumn(new Guid("d57c3c34-e293-4aed-bff6-91dc90408958"), "SectionModuleSchemaUId", 0, null),
					new DataBindingSchemaColumn(new Guid("3f098e0d-6cbd-4e8f-bc3e-00709f2d8d82"), "SysModuleEntity", 10, null),
					new DataBindingSchemaColumn(new Guid("e6243d2b-cc8f-4b2d-8646-36bac9fb48e9"), "SysModuleVisa", 10, null),
					new DataBindingSchemaColumn(new Guid("b3fefb7f-2aab-4b16-97aa-6ca3f3bd7ac2"), "SysPageSchemaUId", 0, null),
					new DataBindingSchemaColumn(new Guid("1e4741cc-9a6e-446f-9865-5f5910fadd67"), "Type", 4, null),
					new DataBindingSchemaColumn(new Guid("f3a29fb6-f13d-443e-8360-d4f51e8bcec8"), "TypeColumnValue", 0, null)
				]),
		};

	public bool HasTemplate(string schemaName) {
		return !string.IsNullOrWhiteSpace(schemaName) && Templates.ContainsKey(schemaName);
	}

	public bool TryGetTemplate(string schemaName, out DataBindingSchema schema) {
		if (string.IsNullOrWhiteSpace(schemaName)) {
			schema = default!;
			return false;
		}

		return Templates.TryGetValue(schemaName, out schema!);
	}
}

internal sealed class DataBindingSerializer : IDataBindingSerializer {
	public string SerializeDescriptor(DataBindingDescriptorFile descriptor) {
		return JsonSerializer.Serialize(descriptor, DataBindingJson.Options);
	}

	public string SerializePackageData(DataBindingPackageDataFile dataFile) {
		return JsonSerializer.Serialize(dataFile, DataBindingJson.Options);
	}
}

internal sealed class DataBindingValueConverter : IDataBindingValueConverter {
	private readonly IFileSystem _fileSystem;

	public DataBindingValueConverter(IFileSystem fileSystem) {
		_fileSystem = fileSystem;
	}

	public object? ConvertValue(
		JsonNode? valueNode,
		Guid dataTypeUId,
		string columnName,
		bool allowEmptyString,
		string? fileBasePath = null) {
		if (valueNode is null) {
			return null;
		}

		if (DataValueTypeMap.IsBinary(dataTypeUId)) {
			return ConvertBinaryValue(valueNode, columnName, allowEmptyString, fileBasePath);
		}

		Type targetType = DataValueTypeMap.Resolve(dataTypeUId);
		if (valueNode is JsonValue jsonValue) {
			if (targetType == typeof(bool)) {
				if (jsonValue.TryGetValue<bool>(out bool boolValue)) {
					return boolValue;
				}

				if (jsonValue.TryGetValue<string>(out string? boolText) &&
					bool.TryParse(boolText, out bool parsedBool)) {
					return parsedBool;
				}
			}
			else if (targetType == typeof(int)) {
				if (jsonValue.TryGetValue<int>(out int intValue)) {
					return intValue;
				}

				if (jsonValue.TryGetValue<string>(out string? intText) &&
					int.TryParse(intText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedInt)) {
					return parsedInt;
				}
			}
			else if (targetType == typeof(float)) {
				if (jsonValue.TryGetValue<double>(out double doubleValue)) {
					return Convert.ToSingle(doubleValue, CultureInfo.InvariantCulture);
				}

				if (jsonValue.TryGetValue<string>(out string? floatText) &&
					float.TryParse(floatText, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedFloat)) {
					return parsedFloat;
				}
			}
			else if (targetType == typeof(decimal)) {
				if (jsonValue.TryGetValue<decimal>(out decimal decimalValue)) {
					return decimalValue;
				}

				if (jsonValue.TryGetValue<string>(out string? decimalText) &&
					decimal.TryParse(decimalText, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsedDecimal)) {
					return parsedDecimal;
				}
			}
			else if (targetType == typeof(Guid)) {
				if (jsonValue.TryGetValue<Guid>(out Guid guidValue)) {
					return guidValue.ToString();
				}

				if (jsonValue.TryGetValue<string>(out string? guidText)) {
					if (string.Equals(guidText, "null", StringComparison.OrdinalIgnoreCase)) {
						return "null";
					}

					if (allowEmptyString && string.IsNullOrWhiteSpace(guidText)) {
						return string.Empty;
					}

					if (Guid.TryParse(guidText, out Guid parsedGuid)) {
						return parsedGuid.ToString();
					}
				}
			}
			else if (targetType == typeof(DateTime)) {
				if (jsonValue.TryGetValue<DateTime>(out DateTime dateTimeValue)) {
					return dateTimeValue.ToString("O", CultureInfo.InvariantCulture);
				}

				if (jsonValue.TryGetValue<string>(out string? dateText) &&
					DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
						out DateTime parsedDateTime)) {
					return parsedDateTime.ToString("O", CultureInfo.InvariantCulture);
				}
			}
			else if (jsonValue.TryGetValue<string>(out string? stringValue)) {
				if (!allowEmptyString && string.IsNullOrWhiteSpace(stringValue)) {
					throw new InvalidOperationException($"Column '{columnName}' cannot be empty.");
				}

				return TryConvertImageContentFile(stringValue, dataTypeUId, fileBasePath) ?? stringValue;
			}
		}

		//Color joins the string branch by WIRE format, not by CLR type: Creatio stores a Color column as a
		//"#RRGGBB" hex literal and the binding row carries that literal verbatim, so a valid Color value has
		//already returned from the string branch above. Resolve() still reports System.Drawing.Color, which
		//is what process signatures and codegen need. Deliberately no Color fallback here: a non-string wire
		//value is only ever reached by a number or an object, and stringifying those would ship "123" or
		//{"r":0,"g":157,"b":227} as a Color instead of raising the type-validation error below.
		if (targetType == typeof(string)) {
			string stringValue = valueNode.ToJsonString().Trim('"');
			if (!allowEmptyString && string.IsNullOrWhiteSpace(stringValue)) {
				throw new InvalidOperationException($"Column '{columnName}' cannot be empty.");
			}

			return TryConvertImageContentFile(stringValue, dataTypeUId, fileBasePath) ?? stringValue;
		}

		throw new InvalidOperationException(
			$"Column '{columnName}' value '{valueNode}' is not valid for data type '{targetType.Name}'.");
	}

	public string NormalizeKeyValue(object? value, Guid dataTypeUId) {
		if (value is null) {
			return string.Empty;
		}

		Type targetType = DataValueTypeMap.Resolve(dataTypeUId);
		if (targetType == typeof(Guid) && string.IsNullOrWhiteSpace(value.ToString())) {
			return string.Empty;
		}

		return targetType == typeof(Guid)
			? Guid.Parse(value.ToString()!).ToString()
			: Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
	}

	public bool IsStringLike(Guid dataTypeUId) {
		return DataValueTypeMap.Resolve(dataTypeUId) == typeof(string);
	}

	/// <summary>
	/// Converts the value of a Binary or File column to the base64 string a binding row stores. The value is either
	/// base64 already or the path of a file strictly inside the workspace, which is read and encoded. A path that leaves
	/// the workspace, goes through a link or names a missing file is refused and named, unless the value is valid base64.
	/// </summary>
	private string ConvertBinaryValue(JsonNode valueNode, string columnName, bool allowEmptyString, string? fileBasePath) {
		if (valueNode is not JsonValue jsonValue || !jsonValue.TryGetValue(out string? text)) {
			throw new InvalidOperationException(
				$"Column '{columnName}' is a binary column: pass a base64 string or the path of a file inside the "
				+ "workspace, not a JSON number or object.");
		}
		if (string.IsNullOrWhiteSpace(text)) {
			if (!allowEmptyString) {
				throw new InvalidOperationException($"Column '{columnName}' cannot be empty.");
			}
			return string.Empty;
		}
		if (string.IsNullOrWhiteSpace(fileBasePath)) {
			if (Base64.IsValid(text)) {
				return text;
			}
			throw new InvalidOperationException(
				$"Column '{columnName}' is a binary column: its value is not base64, and no workspace was given to read "
				+ "a file from.");
		}

		string workspaceRoot = _fileSystem.GetFullPath(fileBasePath);
		string filePath = _fileSystem.GetFullPath(_fileSystem.IsPathRooted(text)
			? text
			: _fileSystem.Combine(workspaceRoot, text));
		if (!DataBindingPathGuard.IsStrictlyInside(workspaceRoot, filePath)) {
			if (Base64.IsValid(text)) {
				return text;
			}
			throw new InvalidOperationException(
				$"Column '{columnName}': the binary file path must stay inside the workspace: {filePath}. A base64 value "
				+ "is kept as it is.");
		}
		if (_fileSystem.HasLinkWithin(workspaceRoot, filePath)) {
			throw new InvalidOperationException(
				$"Column '{columnName}': the binary file path resolves through a symbolic link or a junction: {filePath}. "
				+ "Copy the file into the workspace instead of linking to it.");
		}
		if (_fileSystem.ExistsFile(filePath)) {
			return ReadWorkspaceFileAsBase64(filePath);
		}
		if (Base64.IsValid(text)) {
			return text;
		}
		throw new InvalidOperationException(
			$"Column '{columnName}': the binary file was not found: {filePath}. Pass the path of an existing file "
			+ "inside the workspace, or a base64 value.");
	}

	private string? TryConvertImageContentFile(string stringValue, Guid dataTypeUId, string? fileBasePath) {
		if (!DataValueTypeMap.IsImageContent(dataTypeUId) ||
			string.IsNullOrWhiteSpace(stringValue) ||
			string.Equals(stringValue, "null", StringComparison.OrdinalIgnoreCase) ||
			string.IsNullOrWhiteSpace(fileBasePath)) {
			return null;
		}

		string workspaceRoot = _fileSystem.GetFullPath(fileBasePath);
		string filePath = _fileSystem.GetFullPath(_fileSystem.IsPathRooted(stringValue)
			? stringValue
			: _fileSystem.Combine(workspaceRoot, stringValue));
		if (!DataBindingPathGuard.IsStrictlyInside(workspaceRoot, filePath)) {
			// Decided before the file system is asked anything, so the outcome never tells whether a file exists
			// outside the workspace. Valid base64 is image data whatever it looks like: JPEG data starts with
			// "/9j/", which is a rooted path.
			if (Base64.IsValid(stringValue)) {
				return null;
			}
			throw new InvalidOperationException(
				$"Image file path must stay inside the workspace: {filePath}. A base64 image value is kept as it is.");
		}

		// Links before existence, for the same reason: a link inside the workspace leads outside it, and whether
		// the file behind it exists is not the caller's to learn.
		if (_fileSystem.HasLinkWithin(workspaceRoot, filePath)) {
			throw new InvalidOperationException(
				$"Image file path resolves through a symbolic link or a junction: {filePath}. " +
				"Copy the image into the workspace instead of linking to it.");
		}

		if (!_fileSystem.ExistsFile(filePath)) {
			return null;
		}

		return ReadWorkspaceFileAsBase64(filePath);
	}

	/// <summary>
	/// Reads a workspace file for a binding value as base64, refusing a file over
	/// <see cref="SysSettingsManager.MaxBinaryValueBytes"/> before it is read: the bytes, the base64 text and the JSON
	/// hold about 2.3 times the file in memory, and the platform installs no value that large.
	/// </summary>
	private string ReadWorkspaceFileAsBase64(string filePath) {
		long size = _fileSystem.GetFileSize(filePath);
		if (size > SysSettingsManager.MaxBinaryValueBytes) {
			throw new InvalidOperationException(
				$"File '{filePath}' is {size} bytes; a binding value read from a file is limited to "
				+ $"{SysSettingsManager.MaxBinaryValueBytes / (1024 * 1024)} MB.");
		}
		return Convert.ToBase64String(_fileSystem.ReadAllBytes(filePath));
	}
}

/// <summary>
/// Path rules of the data-binding commands. A package name, a binding name and a localization culture become folder
/// and file names under <c>&lt;workspace&gt;/packages</c>, and the commands run on the person's machine, outside any
/// sandbox of an agent that calls them over MCP, so every name is checked before it reaches a path.
/// </summary>
internal static partial class DataBindingPathGuard {
	// Characters that are invalid in a Windows file name, refused on every platform so a package stays portable,
	// with both separators: Path.GetInvalidFileNameChars() is only { '\0', '/' } on Linux and macOS.
	private static readonly SearchValues<char> NotInPlainName = SearchValues.Create("/\\:*?\"<>|");

	// Language, then up to four subtags: en-US, sr-Latn-RS, zh-Hans. \z, not $, so a trailing line break fails.
	[GeneratedRegex(@"^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8}){0,4}\z", RegexOptions.CultureInvariant)]
	private static partial Regex CultureNamePattern();

	/// <summary>
	/// Throws unless <paramref name="value"/> is a plain folder name: no separator, no drive or root, no character
	/// invalid in a file name, no control character, no leading or trailing space and no trailing dot (Windows drops
	/// both, so <c>"Pkg."</c> would name <c>Pkg</c>; the dot rule also covers <c>.</c> and <c>..</c>).
	/// </summary>
	/// <param name="value">The name to check.</param>
	/// <param name="label">What the name is, for the message.</param>
	internal static void RequirePlainName(string value, string label) {
		if (!IsPlainName(value)) {
			throw new InvalidOperationException(
				$"{label} '{value}' is not a plain folder name. Use a name without path separators, '..', a drive or " +
				"root, characters that are invalid in a file name, a leading or trailing space, or a trailing dot.");
		}
	}

	/// <summary>Throws unless <paramref name="culture"/> is a culture name such as <c>en-US</c>.</summary>
	/// <param name="culture">A key of the localizations argument; it becomes the file name <c>data.&lt;culture&gt;.json</c>.</param>
	internal static void RequireCultureName(string culture) {
		if (!CultureNamePattern().IsMatch(culture)) {
			throw new InvalidOperationException(
				$"Localization culture '{culture}' is not a culture name such as en-US. The culture becomes the file " +
				"name data.<culture>.json, so it may hold only letters, digits and hyphens.");
		}
	}

	/// <summary>
	/// Tells whether <paramref name="candidate"/> lies strictly below <paramref name="root"/>, spelled exactly as the
	/// root is. Letter case is compared ordinally on every platform: on a case-sensitive volume (Linux, a
	/// case-sensitive APFS volume, a Windows folder with case sensitivity on) a folder spelled differently is a
	/// different folder, possibly a link, and the link walk that follows stops at anything that looks like the root.
	/// </summary>
	/// <param name="root">Full path of the folder.</param>
	/// <param name="candidate">Full path to test.</param>
	/// <returns><see langword="true"/> for a descendant of <paramref name="root"/>; <see langword="false"/> for the
	/// root itself and for anything outside it.</returns>
	internal static bool IsStrictlyInside(string root, string candidate) {
		string trimmedRoot = Path.TrimEndingDirectorySeparator(root);
		string prefix = Path.EndsInDirectorySeparator(trimmedRoot) ? trimmedRoot : trimmedRoot + Path.DirectorySeparatorChar;
		return candidate.Length > prefix.Length && candidate.StartsWith(prefix, StringComparison.Ordinal);
	}

	/// <summary>Tells whether <paramref name="value"/> is a plain folder name, by the rule of <see cref="RequirePlainName"/>.</summary>
	/// <param name="value">The name to check.</param>
	internal static bool IsPlainName(string value) =>
		!string.IsNullOrWhiteSpace(value)
		&& string.Equals(value, value.Trim(), StringComparison.Ordinal)
		&& !value.EndsWith('.')
		&& value.AsSpan().IndexOfAny(NotInPlainName) < 0
		&& !value.Any(char.IsControl)
		&& !Path.IsPathRooted(value);
}

internal sealed record DataBindingSchema(
	Guid UId,
	string Name,
	Guid PrimaryColumnUId,
	IReadOnlyList<DataBindingSchemaColumn> Columns,
	string? PrimaryDisplayColumnName = null);

internal sealed record DataBindingSchemaColumn(
	Guid UId,
	string Name,
	int DataValueType,
	string? ReferenceSchemaName,
	Guid? TemplateDataTypeValueUId = null);

internal sealed record DataBindingParsedInputValue(JsonNode? ValueNode, bool HasDisplayValue, string? DisplayValue);

internal sealed class DataBindingRuntimeDescriptor {
	public required string Name { get; init; }

	public required IReadOnlyList<DataBindingColumnDefinition> Columns { get; init; }

	public required Dictionary<string, DataBindingColumnDefinition> ColumnsByName { get; init; }

	public required DataBindingColumnDefinition PrimaryColumn { get; init; }

	public static DataBindingRuntimeDescriptor FromSchema(
		DataBindingSchema schema,
		IReadOnlyCollection<DataBindingColumnDefinition> columns,
		IDataBindingValueConverter _valueConverter) {
		List<DataBindingColumnDefinition> columnList = columns.ToList();
		DataBindingColumnDefinition primaryColumn = columnList.Single(column => column.IsKey);
		return new DataBindingRuntimeDescriptor {
			Name = schema.Name,
			Columns = columnList,
			ColumnsByName = columnList.ToDictionary(column => column.ColumnName, column => column,
				StringComparer.OrdinalIgnoreCase),
			PrimaryColumn = primaryColumn
		};
	}

	public static DataBindingRuntimeDescriptor FromDescriptor(
		DataBindingDescriptorFile descriptor,
		IDataBindingValueConverter _valueConverter) {
		List<DataBindingColumnDefinition> columnList = descriptor.Descriptor.Columns;
		DataBindingColumnDefinition primaryColumn = columnList.Single(column => column.IsKey);
		return new DataBindingRuntimeDescriptor {
			Name = descriptor.Descriptor.Name,
			Columns = columnList,
			ColumnsByName = columnList.ToDictionary(column => column.ColumnName, column => column,
				StringComparer.OrdinalIgnoreCase),
			PrimaryColumn = primaryColumn
		};
	}
}

internal static class DataBindingJson {
	internal static readonly JsonSerializerOptions Options = new() {
		PropertyNamingPolicy = null,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		WriteIndented = true
	};
}

internal sealed class DataBindingDescriptorFile {
	[JsonPropertyName("Descriptor")]
	public DataBindingDescriptor Descriptor { get; set; } = new();
}

internal sealed class DataBindingDescriptor {
	[JsonPropertyName("UId")]
	public Guid UId { get; set; }

	[JsonPropertyName("Name")]
	public string Name { get; set; } = string.Empty;

	[JsonPropertyName("ModifiedOnUtc")]
	public string ModifiedOnUtc { get; set; } = string.Empty;

	[JsonPropertyName("InstallType")]
	public int InstallType { get; set; }

	[JsonPropertyName("Schema")]
	public DataBindingSchemaRef Schema { get; set; } = new();

	[JsonPropertyName("Columns")]
	public List<DataBindingColumnDefinition> Columns { get; set; } = [];
}

internal sealed class DataBindingSchemaRef {
	[JsonPropertyName("UId")]
	public Guid UId { get; set; }

	[JsonPropertyName("Name")]
	public string Name { get; set; } = string.Empty;
}

internal sealed class DataBindingColumnDefinition {
	[JsonPropertyName("ColumnUId")]
	public Guid ColumnUId { get; set; }

	[JsonPropertyName("IsForceUpdate")]
	public bool IsForceUpdate { get; set; }

	[JsonPropertyName("IsKey")]
	public bool IsKey { get; set; }

	[JsonPropertyName("ColumnName")]
	public string ColumnName { get; set; } = string.Empty;

	[JsonPropertyName("DataTypeValueUId")]
	public Guid DataTypeValueUId { get; set; }

	// Runtime lookup hint; Creatio's PackageSchemaDataColumnDescriptor reader rejects this property.
	[JsonIgnore]
	public string? ReferenceSchemaName { get; set; }
}

internal sealed class DataBindingPackageDataFile {
	[JsonPropertyName("PackageData")]
	public List<DataBindingRow> PackageData { get; set; } = [];
}

internal sealed class DataBindingRow {
	[JsonPropertyName("Row")]
	public List<DataBindingRowValue> Row { get; set; } = [];
}

internal sealed class DataBindingRowValue {
	[JsonPropertyName("SchemaColumnUId")]
	public Guid SchemaColumnUId { get; set; }

	[JsonPropertyName("ColumnName")]
	public string? ColumnName { get; set; }

	[JsonPropertyName("Value")]
	public object? Value { get; set; }

	[JsonPropertyName("DisplayValue")]
	public string? DisplayValue { get; set; }
}
