namespace Clio.Command;

using System;
using System.Collections.Generic;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using CommandLine;
using Newtonsoft.Json.Linq;
using IoFileSystem = System.IO.Abstractions.IFileSystem;

/// <summary>Options for the <c>get-client-unit-schema</c> command.</summary>
[Verb("get-client-unit-schema", Aliases = ["client-unit-schema-get"],
	HelpText = "Read the body and metadata of a client unit (JavaScript) schema from a remote Creatio environment")]
public class GetClientUnitSchemaOptions : EnvironmentOptions {

	/// <summary>Schema name to resolve; required unless <see cref="SchemaUId"/> is provided.</summary>
	[Option("schema-name", Required = false, HelpText = "Client unit schema name (required unless --schema-uid is provided)")]
	public string SchemaName { get; set; }

	[Option("output-file", Required = false,
		HelpText = "Absolute path to write the schema body to. When set, body is omitted from the response.")]
	public string OutputFile { get; set; }

	[Option("full-hierarchy", Required = false,
		HelpText = "Also return the localizable strings MERGED across the full inheritance/package hierarchy " +
			"(each with its parentSchemaUId provenance). The body stays this schema's own top layer — the merge " +
			"folds localization and metadata, not the view. Default false.")]
	public bool FullHierarchy { get; set; }

	[Option("schema-uid", Required = false,
		HelpText = "Fetch this exact schema UId directly, bypassing name resolution. Use to target a " +
			"specific layer of a multi-layer classic schema deterministically.")]
	public string SchemaUId { get; set; }
}

/// <summary>Response envelope for the <c>get-client-unit-schema</c> command.</summary>
public sealed class GetClientUnitSchemaResponse {

	[System.Text.Json.Serialization.JsonPropertyName("success")]
	public bool Success { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("schemaName")]
	public string SchemaName { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("schemaUId")]
	public string SchemaUId { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("packageName")]
	public string PackageName { get; set; }

	/// <summary>
	/// UId of the package that owns the returned layer — the value <c>update-client-unit-schema</c> accepts as
	/// <c>target-package-uid</c>. Best-effort: omitted when it could not be read.
	/// </summary>
	[System.Text.Json.Serialization.JsonPropertyName("packageUId")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string PackageUId { get; set; }

	/// <summary>
	/// <c>SysSchema.Checksum</c> of the returned layer — pass it unchanged as <c>checksum</c> to
	/// <c>update-client-unit-schema</c> to refuse the write if the layer changed since this read. Best-effort: omitted
	/// when the server has none or it could not be read.
	/// </summary>
	[System.Text.Json.Serialization.JsonPropertyName("checksum")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string Checksum { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("caption")]
	public string Caption { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("body")]
	public string Body { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("bodyLength")]
	public int BodyLength { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("fullHierarchy")]
	public bool FullHierarchy { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("localizableStringCount")]
	public int LocalizableStringCount { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("localizableStrings")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<MergedLocalizableString> LocalizableStrings { get; set; }

	[System.Text.Json.Serialization.JsonPropertyName("error")]
	public string Error { get; set; }
}

/// <summary>
/// Reads a client unit schema (body + metadata) from a remote Creatio environment, resolving a
/// multi-layer name deterministically to the top (most-derived) layer, or fetching an exact layer
/// by <c>--schema-uid</c>. With <c>--full-hierarchy</c> it also extracts the localizable strings
/// merged across the whole inheritance/package chain.
/// </summary>
public class GetClientUnitSchemaCommand : Command<GetClientUnitSchemaOptions> {

	private static readonly SchemaDesignerKind Kind = SchemaDesignerKind.ClientUnit;

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly IoFileSystem _ioFileSystem;
	private readonly ILogger _logger;
	private readonly ICaptionCultureResolver _captionCultureResolver;
	private readonly EnvironmentSettings _environmentSettings;

	/// <summary>
	/// Creates the command with the collaborators it needs to fetch and persist client-unit schemas.
	/// </summary>
	/// <param name="applicationClient">Client used to call the designer service on the target environment.</param>
	/// <param name="serviceUrlBuilder">Builds the absolute designer-service URLs for the target environment.</param>
	/// <param name="ioFileSystem">File-system abstraction used for every write this command performs.</param>
	/// <param name="logger">Logger for progress and error output.</param>
	/// <param name="captionCultureResolver">Resolves the profile culture the returned caption is picked in.</param>
	/// <param name="environmentSettings">The environment the schema is read from; its user's profile culture picks the caption.</param>
	/// <remarks>
	/// Every write this command performs goes through <c>OutputPathConfinement</c>, which takes
	/// <see cref="IoFileSystem"/> — so that is the only file-system abstraction it needs.
	/// </remarks>
	public GetClientUnitSchemaCommand(
		IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder,
		IoFileSystem ioFileSystem,
		ILogger logger,
		ICaptionCultureResolver captionCultureResolver,
		EnvironmentSettings environmentSettings) {
		_applicationClient = applicationClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_ioFileSystem = ioFileSystem;
		_logger = logger;
		_captionCultureResolver = captionCultureResolver;
		_environmentSettings = environmentSettings;
	}

	/// <summary>
	/// Fetches the schema described by <paramref name="options"/>. Returns <c>true</c> with a populated
	/// response, or <c>false</c> with <see cref="GetClientUnitSchemaResponse.Error"/> set when neither
	/// name nor UId is provided, resolution fails, or the designer service reports a failure.
	/// </summary>
	public virtual bool TryGetSchema(GetClientUnitSchemaOptions options, out GetClientUnitSchemaResponse response) {
		try {
			// Confine an explicit output-file BEFORE any network call: this tool is MCP-callable and
			// non-destructive, so the output path can be agent-supplied and the host does not prompt on the
			// write. Writing it verbatim would let a `..` traversal, absolute system path, or symlink overwrite an
			// arbitrary file. rejectExistingTarget:true refuses an existing target (never overwrites), keeping the
				// Destructive=false contract honest. Shared guard with get-classic-page-sources (OutputPathConfinement).
			string outputPath = null;
			if (!string.IsNullOrWhiteSpace(options.OutputFile)) {
				string pathError;
				(outputPath, pathError) = OutputPathConfinement.Resolve(_ioFileSystem, options.OutputFile);
				if (pathError != null) {
					response = new GetClientUnitSchemaResponse { Success = false, Error = pathError };
					return false;
				}
			}
			(string schemaUId, string uIdError) = ResolveTargetSchemaUId(options);
			if (uIdError != null) {
				response = new GetClientUnitSchemaResponse { Success = false, Error = uIdError };
				return false;
			}
			// The checksum is read BEFORE the body: a save landing between the two reads then leaves the returned
			// checksum older than the body, which costs at most a spurious conflict on the next guarded write. Read
			// after the body, the same race would hand out a checksum newer than the body, and that write would
			// silently overwrite the save.
			JArray layerRows = ReadLayerRows(schemaUId);
			(JObject schema, string loadError) = SchemaDesignerHelper.LoadSchema(
				_applicationClient, _serviceUrlBuilder, schemaUId, Kind, options.SchemaName, options.FullHierarchy);
			if (loadError != null) {
				response = new GetClientUnitSchemaResponse { Success = false, Error = loadError };
				return false;
			}
			string body = schema["body"]?.ToString() ?? string.Empty;
			string caption = SchemaDesignerHelper.ExtractCaption(
				schema, () => _captionCultureResolver.ResolveOrDefault(_environmentSettings));
			string packageName = schema["package"]?["name"]?.ToString();
			string schemaName = schema["name"]?.ToString() ?? options.SchemaName;
			// The same schema UId can be stored in several packages, each row with its own checksum: the checksum is
			// returned only when its row matches the package of the loaded body, and omitted otherwise.
			string loadedPackageUId = NullIfBlank(schema["package"]?["uId"]?.ToString());
			ClientUnitSchemaLayerRows.TryPick(layerRows, loadedPackageUId, out JToken layerRow);
			string checksum = NullIfBlank(layerRow?["Checksum"]?.ToString());
			string packageUId = NullIfBlank(layerRow?["PackageUId"]?.ToString()) ?? loadedPackageUId;
			response = new GetClientUnitSchemaResponse {
				Success = true,
				SchemaName = schemaName,
				SchemaUId = schemaUId,
				PackageName = packageName,
				PackageUId = packageUId,
				Checksum = checksum,
				Caption = caption,
				BodyLength = body.Length,
				FullHierarchy = options.FullHierarchy
			};
			if (options.FullHierarchy) {
				IReadOnlyList<MergedLocalizableString> localizableStrings =
					SchemaDesignerHelper.ExtractMergedLocalizableStrings(schema);
				response.LocalizableStringCount = localizableStrings.Count;
				if (!string.IsNullOrWhiteSpace(options.OutputFile)) {
					// Honest --full-hierarchy contract: write the MERGED localizable strings (the real content the
					// merge adds, WITH parentSchemaUId provenance) as a documented structure — NOT a raw
					// DesignSchemaDto dump. body stays the single top-layer body (the view is not folded).
					var fileContent = new {
						schemaName,
						schemaUId,
						fullHierarchy = true,
						body,
						localizableStrings
					};
					// Atomic no-overwrite write (FileMode.CreateNew): closes the resolve→write TOCTOU window a bare
					// WriteAllTextToFile leaves open (a symlink/file planted at outputPath after Resolve would be
					// followed/overwritten), and creates the parent directory that Resolve deliberately does not.
					OutputPathConfinement.WriteAtomic(_ioFileSystem, outputPath,
						System.Text.Json.JsonSerializer.Serialize(fileContent,
							new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
				} else {
					response.Body = body;
					response.LocalizableStrings = localizableStrings;
				}
			} else if (!string.IsNullOrWhiteSpace(options.OutputFile)) {
				OutputPathConfinement.WriteAtomic(_ioFileSystem, outputPath, body);
			} else {
				response.Body = body;
			}
			return true;
		}
		catch (Exception ex) {
			response = new GetClientUnitSchemaResponse { Success = false, Error = ex.Message };
			return false;
		}
	}

	// Best-effort read of the checksum and owning package of every row of the UId: a failed lookup returns no rows,
	// which leaves the two fields out instead of failing the read.
	private JArray ReadLayerRows(string schemaUId) {
		try {
			(JArray rows, _) = PageSchemaMetadataHelper.QuerySysSchemaRowsByUId(
				_applicationClient, _serviceUrlBuilder, schemaUId,
				("Checksum", "Checksum"), ("PackageUId", "SysPackage.UId"));
			return rows;
		} catch (Exception) {
			return new JArray();
		}
	}

	private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

	// An explicit --schema-uid targets that exact layer as given; otherwise the name resolves deterministically to
	// the top (most-derived) layer. Neither supplied is a caller error, not a lookup miss.
	private (string schemaUId, string error) ResolveTargetSchemaUId(GetClientUnitSchemaOptions options) {
		if (!string.IsNullOrWhiteSpace(options.SchemaUId)) {
			return (options.SchemaUId, null);
		}
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			return (null, "schema-name or schema-uid is required");
		}
		(string resolvedUId, string resolveError) = SchemaDesignerHelper.ResolveSchemaUId(
			_applicationClient, _serviceUrlBuilder, options.SchemaName, Kind);
		return (resolvedUId, resolveError);
	}

	public override int Execute(GetClientUnitSchemaOptions options) {
		bool success = TryGetSchema(options, out GetClientUnitSchemaResponse response);
		_logger.WriteInfo(System.Text.Json.JsonSerializer.Serialize(response));
		return success ? 0 : 1;
	}
}
