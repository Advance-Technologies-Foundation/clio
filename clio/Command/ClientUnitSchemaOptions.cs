namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using CommandLine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Options for the <c>update-client-unit-schema</c> command.
/// </summary>
[Verb("update-client-unit-schema",
	Aliases = ["client-unit-schema-update"],
	HelpText = "Update the raw body of any client unit schema (classic 7x or Freedom UI) without Freedom UI bundle/marker validation")]
public class ClientUnitSchemaUpdateOptions : EnvironmentOptions {

	[Option("schema-name", Required = true, HelpText = "Client unit schema name")]
	public string SchemaName { get; set; }

	[Option("body", Required = false, HelpText = "New raw JavaScript body to save. Use body-file for large bodies.")]
	public string Body { get; set; }

	[Option("body-file", Required = false, HelpText = "Absolute path to a file whose contents are used as the new schema body. Takes precedence over --body when both are provided.")]
	public string BodyFile { get; set; }

	[Option("dry-run", Required = false, HelpText = "Validate and resolve the schema without saving")]
	public bool DryRun { get; set; }

	/// <summary>
	/// Gets or sets the exact schema layer (<c>SysSchema.UId</c>) to write. Bypasses the top-layer name
	/// resolution; the layer must be a client unit schema named <see cref="SchemaName"/>.
	/// </summary>
	[Option("target-schema-uid", Required = false,
		HelpText = "Exact schema UId (layer) to write, bypassing top-layer resolution. Must be a client unit schema with the given schema-name.")]
	public string TargetSchemaUId { get; set; }

	/// <summary>
	/// Gets or sets the package whose existing layer of <see cref="SchemaName"/> is written. Selects an existing
	/// layer only; it never creates a replacing schema in that package.
	/// </summary>
	[Option("target-package-uid", Required = false,
		HelpText = "UId of the package whose existing layer of the schema is written. Never creates a new layer.")]
	public string TargetPackageUId { get; set; }

	/// <summary>
	/// Gets or sets the <c>SysSchema.Checksum</c> the edit is based on (from <c>get-client-unit-schema</c>). When set,
	/// the save is refused with a conflict when the server checksum of the target layer differs.
	/// </summary>
	[Option("expected-checksum", Required = false,
		HelpText = "Checksum returned by get-client-unit-schema; the save is refused with a conflict when the server checksum differs")]
	public string ExpectedChecksum { get; set; }

	/// <summary>
	/// Gets or sets whether a write that cannot be checked is refused: a missing <see cref="ExpectedChecksum"/> or a
	/// blank server checksum returns a conflict instead of saving unchecked.
	/// </summary>
	[Option("require-checksum", Required = false,
		HelpText = "Refuse the write with a conflict when no expected checksum is passed or the server checksum is blank")]
	public bool RequireChecksum { get; set; }
}

/// <summary>
/// Conflict reason codes of a client unit schema write that <see cref="PageConflictReasons"/> does not carry yet.
/// The strings are shared with the <c>update-page</c> <c>require-checksum</c> contract so an agent handles page and
/// module writes alike.
/// </summary>
public static class ClientUnitSchemaConflictReasons {

	/// <summary><c>require-checksum</c> is set and the server checksum of the target layer is blank.</summary>
	public const string ChecksumUnavailable = "checksum-unavailable";

	/// <summary><c>require-checksum</c> is set and the caller passed no expected checksum.</summary>
	public const string ChecksumMissing = "checksum-missing";
}

/// <summary>
/// Saves raw client unit schema bodies (classic 7x mixins, utilities, modules, Freedom UI, etc.)
/// through <c>ClientUnitSchemaDesignerService</c>, bypassing the Freedom UI-specific marker
/// validation, field-binding checks, and bundle merging performed by <see cref="PageUpdateCommand"/>.
/// </summary>
public class ClientUnitSchemaUpdateCommand : Command<ClientUnitSchemaUpdateOptions> {

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly ILogger _logger;

	public ClientUnitSchemaUpdateCommand(
		IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder,
		ILogger logger) {
		_applicationClient = applicationClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_logger = logger;
	}

	public virtual bool TryUpdateSchema(
		ClientUnitSchemaUpdateOptions options,
		out ClientUnitSchemaUpdateResponse response) {
		try {
			if (!TryValidateSchemaInput(options, out response)) {
				return false;
			}
			if (!TryValidateGuardOptions(options, out response)) {
				return false;
			}
			if (!TryResolveWriteTarget(options, out string schemaUId, out response)) {
				return false;
			}
			bool guarded = IsGuardedWrite(options);
			if (options.DryRun && !guarded) {
				response = CreateSuccessResponse(options, dryRun: true);
				return true;
			}
			if (!TryLoadSchemaForSave(options.SchemaName, schemaUId, out JObject schemaToSave, out response)) {
				return false;
			}
			// A guarded write (dry run included) loads the layer first: the same schema UId can be stored in several
			// packages, and only the loaded designer DTO says which package's layer the save would write. The
			// checksum is then read for that same UId and package.
			string packageUId = null;
			if (guarded && !TryConfirmLoadedLayer(options, schemaUId, schemaToSave, out packageUId, out response)) {
				return false;
			}
			// The check runs after the load and right before the save, to keep the check-then-save window as
			// short as the designer service allows: SaveSchema has no conditional form, so a save made between
			// this read and the save below is still overwritten.
			if (!TryCheckForExternalModification(options, schemaUId, packageUId, out bool checkApplied, out response)) {
				return false;
			}
			if (options.DryRun) {
				response = CreateSuccessResponse(options, dryRun: true);
				ApplyGuardOutcome(response, guarded, schemaUId, checkApplied);
				return true;
			}
			schemaToSave["body"] = options.Body;
			if (!TrySaveSchema(schemaToSave, out response)) {
				return false;
			}
			response = CreateSuccessResponse(options, dryRun: false);
			ApplyGuardOutcome(response, guarded, schemaUId, checkApplied);
			if (guarded) {
				PopulatePostSaveIdentity(schemaUId, packageUId, response);
			}
			return true;
		}
		catch (Exception ex) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = ex.Message
			};
			return false;
		}
	}

	// Checks the schema name and resolves the body (reading body-file when given) before any request is sent.
	private static bool TryValidateSchemaInput(
		ClientUnitSchemaUpdateOptions options,
		out ClientUnitSchemaUpdateResponse response) {
		response = null;
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = "schema-name is required"
			};
			return false;
		}
		if (!string.IsNullOrWhiteSpace(options.BodyFile)) {
			if (!System.IO.File.Exists(options.BodyFile)) {
				response = new ClientUnitSchemaUpdateResponse {
					Success = false,
					Error = $"body-file not found: '{options.BodyFile}'"
				};
				return false;
			}
			options.Body = System.IO.File.ReadAllText(options.BodyFile);
		}
		if (string.IsNullOrWhiteSpace(options.Body)) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = "body (or body-file) is required and must not be empty"
			};
			return false;
		}
		return true;
	}

	public override int Execute(ClientUnitSchemaUpdateOptions options) {
		bool success = TryUpdateSchema(options, out ClientUnitSchemaUpdateResponse response);
		_logger.WriteInfo(JsonConvert.SerializeObject(response));
		return success ? 0 : 1;
	}

	private const string NameColumn = "Name";
	private const string ChecksumColumn = "Checksum";
	private const string ModifiedOnColumn = "ModifiedOn";
	private const string PackageUIdColumn = "PackageUId";
	private const string PackageUIdColumnPath = "SysPackage.UId";
	private const string PackageNameColumn = "PackageName";
	private const string UIdColumn = "UId";

	// A write is guarded when the caller supplied any of the new targeting / conflict arguments. Only a guarded
	// write pays for the extra SysSchema reads, so a call without them sends exactly the requests it sent before.
	// Blank values never reach this point: TryValidateGuardOptions refuses them.
	private static bool IsGuardedWrite(ClientUnitSchemaUpdateOptions options) =>
		options.ExpectedChecksum is not null
		|| options.RequireChecksum
		|| options.TargetSchemaUId is not null
		|| options.TargetPackageUId is not null;

	// An argument that was passed blank (empty or whitespace) is refused rather than treated as omitted: a blank
	// target would otherwise send the write to the default top layer, and a blank checksum would silently disable
	// the comparison the caller asked for. Omitting the argument (null) keeps the legacy unguarded call.
	private static string FindBlankGuardArgument(ClientUnitSchemaUpdateOptions options) {
		if (options.ExpectedChecksum is not null && string.IsNullOrWhiteSpace(options.ExpectedChecksum)) {
			return "checksum (expected-checksum)";
		}
		if (options.TargetSchemaUId is not null && string.IsNullOrWhiteSpace(options.TargetSchemaUId)) {
			return "target-schema-uid";
		}
		if (options.TargetPackageUId is not null && string.IsNullOrWhiteSpace(options.TargetPackageUId)) {
			return "target-package-uid";
		}
		return null;
	}

	private static bool TryValidateGuardOptions(
		ClientUnitSchemaUpdateOptions options,
		out ClientUnitSchemaUpdateResponse response) {
		response = null;
		string blankArgument = FindBlankGuardArgument(options);
		if (blankArgument != null) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"{blankArgument} was passed blank. Pass a value, or omit the argument for an unguarded write. " +
					"Nothing was written."
			};
			return false;
		}
		// Trimmed like update-page does: a padded checksum would arm the check and then fail it as a mismatch.
		options.ExpectedChecksum = options.ExpectedChecksum?.Trim();
		bool hasSchemaTarget = options.TargetSchemaUId is not null;
		bool hasPackageTarget = options.TargetPackageUId is not null;
		string error = null;
		if (hasSchemaTarget && hasPackageTarget) {
			error = "Pass either target-schema-uid or target-package-uid, not both";
		} else if (hasSchemaTarget && !Guid.TryParse(options.TargetSchemaUId, out _)) {
			error = $"target-schema-uid '{options.TargetSchemaUId}' is not a valid GUID";
		} else if (hasPackageTarget && !Guid.TryParse(options.TargetPackageUId, out _)) {
			error = $"target-package-uid '{options.TargetPackageUId}' is not a valid GUID";
		}
		if (error != null) {
			response = new ClientUnitSchemaUpdateResponse { Success = false, SchemaName = options.SchemaName, Error = error };
			return false;
		}
		// Canonical form ("D"), so the filter, the designer calls and the returned schemaUId use the spelling
		// get-client-unit-schema returns, whatever GUID form the caller typed ({...}, N, upper case).
		if (hasSchemaTarget) {
			options.TargetSchemaUId = Guid.Parse(options.TargetSchemaUId).ToString("D");
		}
		if (hasPackageTarget) {
			options.TargetPackageUId = Guid.Parse(options.TargetPackageUId).ToString("D");
		}
		if (options.RequireChecksum && options.ExpectedChecksum == null) {
			response = CreateConflictResponse(options, new PageConflictDetails {
				Reason = ClientUnitSchemaConflictReasons.ChecksumMissing
			});
			return false;
		}
		return true;
	}

	// SaveSchema writes whatever uId and package the loaded DTO carries, so a guarded write confirms the designer
	// service handed back the very layer that was resolved and checked; otherwise the check would guard one layer and
	// the save write another. The same schema UId can be stored in several packages and GetSchema takes only the UId,
	// so with target-package-uid the loaded package must be the requested one. packageUId returns the package the
	// checksum must be read for: the requested package, or the loaded DTO's package (null when the DTO has none).
	private static bool TryConfirmLoadedLayer(
		ClientUnitSchemaUpdateOptions options,
		string schemaUId,
		JObject schemaToSave,
		out string packageUId,
		out ClientUnitSchemaUpdateResponse response) {
		response = null;
		packageUId = null;
		string loadedUId = schemaToSave["uId"]?.ToString();
		if (!(Guid.TryParse(loadedUId, out Guid loaded) && Guid.TryParse(schemaUId, out Guid resolved) && loaded == resolved)) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"The designer service returned layer '{loadedUId}' for schema '{options.SchemaName}' instead of " +
					$"'{schemaUId}'. Nothing was written."
			};
			return false;
		}
		string loadedPackage = NullIfBlank(schemaToSave["package"]?["uId"]?.ToString());
		Guid? loadedPackageUId = Guid.TryParse(loadedPackage, out Guid parsedPackage) ? parsedPackage : null;
		if (options.TargetPackageUId is null) {
			packageUId = loadedPackageUId?.ToString("D");
			return true;
		}
		if (loadedPackageUId != Guid.Parse(options.TargetPackageUId)) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"The designer service loaded layer '{schemaUId}' of schema '{options.SchemaName}' from package " +
					$"'{loadedPackage ?? "unknown"}', not from the requested package '{options.TargetPackageUId}'. This " +
					"schema UId is stored in more than one package and the designer service cannot load the requested " +
					"package's layer unambiguously. Nothing was written."
			};
			return false;
		}
		packageUId = options.TargetPackageUId;
		return true;
	}

	private bool TryResolveWriteTarget(
		ClientUnitSchemaUpdateOptions options,
		out string schemaUId,
		out ClientUnitSchemaUpdateResponse response) {
		if (!string.IsNullOrWhiteSpace(options.TargetSchemaUId)) {
			return TryVerifyTargetSchema(options, out schemaUId, out response);
		}
		if (!string.IsNullOrWhiteSpace(options.TargetPackageUId)) {
			return TryResolvePackageLayer(options, out schemaUId, out response);
		}
		return TryResolveSchemaUId(options.SchemaName, out schemaUId, out response);
	}

	// An explicit layer is loaded and saved by UId, so it must be checked to BE a layer of the named client unit
	// schema: a UId copied from another schema would otherwise receive this body. The same UId can also be stored in
	// several packages, and the designer service loads it by UId alone, so a schema-only target is exact only while
	// one package holds that UId; a shared UId is refused here — checksum or not — and needs target-package-uid.
	private bool TryVerifyTargetSchema(
		ClientUnitSchemaUpdateOptions options,
		out string schemaUId,
		out ClientUnitSchemaUpdateResponse response) {
		schemaUId = null;
		string targetUId = options.TargetSchemaUId.Trim();
		(JArray rows, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowsByUId(
			_applicationClient, _serviceUrlBuilder, targetUId,
			(NameColumn, NameColumn), (PackageUIdColumn, PackageUIdColumnPath));
		if (rows is null) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				// The read can fail for a missing row or for a transport/auth failure; the helper's error says which.
				Error = $"Could not verify target-schema-uid '{targetUId}' as a client unit layer of '{options.SchemaName}': " +
					$"{error}. Nothing was written."
			};
			return false;
		}
		JToken otherSchemaRow = rows.FirstOrDefault(row =>
			!string.Equals(row[NameColumn]?.ToString(), options.SchemaName, StringComparison.OrdinalIgnoreCase));
		if (otherSchemaRow is not null) {
			string actualName = otherSchemaRow[NameColumn]?.ToString();
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"target-schema-uid '{targetUId}' is a layer of schema '{actualName}', not '{options.SchemaName}'. " +
					"Nothing was written."
			};
			return false;
		}
		if (!ClientUnitSchemaLayerRows.TryPick(rows, null, out _)) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"target-schema-uid '{targetUId}' is stored in more than one package, so it does not name one " +
					$"layer of schema '{options.SchemaName}'. Pass target-package-uid instead. Nothing was written."
			};
			return false;
		}
		schemaUId = targetUId;
		response = null;
		return true;
	}

	// Selects the EXISTING layer of the schema in the named package. A package without a layer is an error: this
	// write never creates a replacing schema.
	private bool TryResolvePackageLayer(
		ClientUnitSchemaUpdateOptions options,
		out string schemaUId,
		out ClientUnitSchemaUpdateResponse response) {
		schemaUId = null;
		(JArray rows, string error) = PageSchemaMetadataHelper.QuerySysSchemaRows(
			_applicationClient, _serviceUrlBuilder, options.SchemaName, PageSchemaMetadataHelper.AllRows,
			(UIdColumn, UIdColumn), (PackageUIdColumn, PackageUIdColumnPath), (PackageNameColumn, "SysPackage.Name"));
		if (rows is null) {
			response = new ClientUnitSchemaUpdateResponse { Success = false, SchemaName = options.SchemaName, Error = error };
			return false;
		}
		Guid targetPackage = Guid.Parse(options.TargetPackageUId);
		JToken layer = rows.FirstOrDefault(row =>
			Guid.TryParse(row[PackageUIdColumn]?.ToString(), out Guid packageUId) && packageUId == targetPackage);
		string layerUId = layer?[UIdColumn]?.ToString();
		if (string.IsNullOrWhiteSpace(layerUId)) {
			string packages = string.Join(", ", rows.Select(row => $"{row[PackageNameColumn]} ({row[PackageUIdColumn]})"));
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"Schema '{options.SchemaName}' has no layer in package '{options.TargetPackageUId}'. " +
					$"Packages that hold a layer: {packages}. Nothing was written."
			};
			return false;
		}
		schemaUId = layerUId;
		response = null;
		return true;
	}

	/// <summary>
	/// Compares the caller's expected checksum with the server checksum of the layer about to be written and refuses
	/// the write with a conflict (the <c>update-page</c> shape) when they differ, or when <c>require-checksum</c> is set
	/// and the server checksum is blank.
	/// </summary>
	/// <param name="options">The write options.</param>
	/// <param name="schemaUId">The resolved layer.</param>
	/// <param name="checkApplied">Whether a checksum comparison actually ran.</param>
	/// <param name="response">The refusal, when the write must not proceed.</param>
	/// <returns><c>true</c> when the write may proceed.</returns>
	private bool TryCheckForExternalModification(
		ClientUnitSchemaUpdateOptions options,
		string schemaUId,
		string packageUId,
		out bool checkApplied,
		out ClientUnitSchemaUpdateResponse response) {
		checkApplied = false;
		response = null;
		if (options.ExpectedChecksum == null) {
			return true;
		}
		(JArray rows, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowsByUId(
			_applicationClient, _serviceUrlBuilder, schemaUId,
			(ChecksumColumn, ChecksumColumn), (ModifiedOnColumn, ModifiedOnColumn), (PackageUIdColumn, PackageUIdColumnPath));
		if (rows is null) {
			// Not a conflict: the layer was resolved a moment ago, so a failed read says nothing about an edit. It is
			// still a refusal — a write the caller asked to guard is never sent unchecked.
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = $"Could not read the checksum of schema '{options.SchemaName}' ({schemaUId}): {error}. Nothing was written."
			};
			return false;
		}
		// The checksum must belong to the same UId AND package as the layer about to be saved: another package's
		// row of the same UId has its own checksum.
		if (!ClientUnitSchemaLayerRows.TryPick(rows, packageUId, out JToken row)) {
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				SchemaName = options.SchemaName,
				Error = packageUId is null
					? $"Schema '{options.SchemaName}' ({schemaUId}) is stored in more than one package and the loaded " +
						"layer names no package, so its checksum cannot be matched to the layer being written. Pass " +
						"target-package-uid. Nothing was written."
					: $"Schema '{options.SchemaName}' ({schemaUId}) has no checksum row in package '{packageUId}', so the " +
						"checksum of the layer being written cannot be read. Nothing was written."
			};
			return false;
		}
		string actualChecksum = row[ChecksumColumn]?.ToString();
		if (string.IsNullOrWhiteSpace(actualChecksum)) {
			if (!options.RequireChecksum) {
				// Fail open like update-page: a blank checksum means "unavailable", not "edited elsewhere".
				return true;
			}
			response = CreateConflictResponse(options, new PageConflictDetails {
				Reason = ClientUnitSchemaConflictReasons.ChecksumUnavailable,
				ExpectedChecksum = options.ExpectedChecksum,
				ExpectedSchemaUId = schemaUId,
				ActualSchemaUId = schemaUId,
				ModifiedOn = row[ModifiedOnColumn]?.ToString()
			});
			return false;
		}
		checkApplied = true;
		if (!string.Equals(actualChecksum, options.ExpectedChecksum, StringComparison.Ordinal)) {
			response = CreateConflictResponse(options, new PageConflictDetails {
				Reason = PageConflictReasons.ChecksumMismatch,
				ExpectedChecksum = options.ExpectedChecksum,
				ActualChecksum = actualChecksum,
				ExpectedSchemaUId = schemaUId,
				ActualSchemaUId = schemaUId,
				ModifiedOn = row[ModifiedOnColumn]?.ToString()
			});
			return false;
		}
		return true;
	}

	private static ClientUnitSchemaUpdateResponse CreateConflictResponse(
		ClientUnitSchemaUpdateOptions options,
		PageConflictDetails details) =>
		new() {
			Success = false,
			Conflict = true,
			ConflictDetails = details,
			SchemaName = options.SchemaName,
			DryRun = options.DryRun,
			Error = BuildConflictErrorMessage(options.SchemaName, details.Reason)
		};

	private static string BuildConflictErrorMessage(string schemaName, string reason) {
		const string retry = "Nothing was written. Re-run get-client-unit-schema for this layer (schema-uid), " +
			"re-apply your change on top of the fresh body, and retry with the checksum it returns.";
		return reason switch {
			ClientUnitSchemaConflictReasons.ChecksumMissing =>
				$"require-checksum is set but no checksum was passed for client unit schema '{schemaName}'. {retry}",
			ClientUnitSchemaConflictReasons.ChecksumUnavailable =>
				$"Client unit schema '{schemaName}' has no server checksum, so the write cannot be checked and " +
				"require-checksum refuses it. Nothing was written. Retry without require-checksum only after the user " +
				"accepts an unchecked write.",
			_ =>
				$"Client unit schema '{schemaName}' was modified outside this session (external modification detected). " +
				$"Do NOT retry with the same body. {retry} Re-sending this response's actualChecksum as the checksum " +
				"argument is NOT a resolution - it discards the external change and needs explicit user confirmation."
		};
	}

	private static void ApplyGuardOutcome(
		ClientUnitSchemaUpdateResponse response,
		bool guarded,
		string schemaUId,
		bool checkApplied) {
		if (!guarded) {
			return;
		}
		response.SchemaUId = schemaUId;
		response.ConflictCheck = checkApplied
			? PageUpdateResponse.ConflictCheckApplied
			: PageUpdateResponse.ConflictCheckNotApplied;
		// Only a real save was preceded by the re-read; a dry run guarantees nothing about a later save.
		if (checkApplied && !response.DryRun) {
			response.ConflictGuarantee = ClientUnitSchemaUpdateResponse.RecheckBeforeSave;
		}
	}

	// Best-effort: the save already succeeded. newChecksum is informational; the caller re-reads before its next write.
	// It is read for the saved package's row only; another package's row of the same UId is left out.
	private void PopulatePostSaveIdentity(string schemaUId, string packageUId, ClientUnitSchemaUpdateResponse response) {
		try {
			(JArray rows, _) = PageSchemaMetadataHelper.QuerySysSchemaRowsByUId(
				_applicationClient, _serviceUrlBuilder, schemaUId,
				(ChecksumColumn, ChecksumColumn), (PackageUIdColumn, PackageUIdColumnPath));
			if (!ClientUnitSchemaLayerRows.TryPick(rows, packageUId, out JToken row)) {
				response.PackageUId = packageUId;
				return;
			}
			response.NewChecksum = NullIfBlank(row[ChecksumColumn]?.ToString());
			response.PackageUId = NullIfBlank(row[PackageUIdColumn]?.ToString());
		} catch (Exception) {
			// best-effort — see above
		}
	}

	private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

	private bool TryResolveSchemaUId(
		string schemaName,
		out string schemaUId,
		out ClientUnitSchemaUpdateResponse response) {
		// Resolve through the SAME deterministic top-layer resolution get-client-unit-schema uses.
		// A row-order-dependent single-row query here would read the top layer but WRITE a random
		// layer of a multi-package schema, corrupting a base layer with top-layer content.
		(string resolvedUId, string resolveError) = SchemaDesignerHelper.ResolveSchemaUId(
			_applicationClient,
			_serviceUrlBuilder,
			schemaName,
			SchemaDesignerKind.ClientUnit);
		if (resolveError != null) {
			schemaUId = null;
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = resolveError
			};
			return false;
		}
		schemaUId = resolvedUId;
		response = null;
		return true;
	}

	private bool TryLoadSchemaForSave(
		string schemaName,
		string schemaUId,
		out JObject schemaToSave,
		out ClientUnitSchemaUpdateResponse response) {
		// Route through the shared SchemaDesignerHelper.LoadSchema so load failures surface the designer
		// service's own errorInfo.message (permission / locked package / invalid UId) via single-sourced
		// routes and failure detection, instead of a hand-rolled hardcoded URL + generic message.
		(JObject schema, string error) = SchemaDesignerHelper.LoadSchema(
			_applicationClient,
			_serviceUrlBuilder,
			schemaUId,
			SchemaDesignerKind.ClientUnit,
			schemaName);
		if (error != null) {
			schemaToSave = null;
			response = new ClientUnitSchemaUpdateResponse {
				Success = false,
				Error = error
			};
			return false;
		}
		schemaToSave = schema;
		response = null;
		return true;
	}

	private bool TrySaveSchema(
		JObject schemaToSave,
		out ClientUnitSchemaUpdateResponse response) {
		// Route through the shared SchemaDesignerHelper.SaveSchema for single-sourced save route and error
		// parsing (errorInfo / validationErrors / addonsErrors) — same behavior the local BuildSaveErrorMessage
		// hand-rolled, now via PageSchemaMetadataHelper.ParseSaveErrorMessage.
		string error = SchemaDesignerHelper.SaveSchema(
			_applicationClient,
			_serviceUrlBuilder,
			schemaToSave,
			SchemaDesignerKind.ClientUnit,
			out bool outcomeUnknown);
		if (error == null) {
			response = null;
			return true;
		}
		// An unusable save answer says nothing about whether the schema was written, so the failure carries
		// that instead of reading as an observed rejection.
		response = new ClientUnitSchemaUpdateResponse {
			Success = false,
			Error = outcomeUnknown
				? $"{error} {SchemaDesignerHelper.SaveOutcomeUnknownNote}"
				: error
		};
		return false;
	}

	/// <summary>
	/// The code-quality warnings of a client-module body (<c>define("Name", [deps], function(...) { ... })</c>), formatted
	/// the way a page save returns them, so a module saved through this command is linted like the page that imports
	/// it. Empty when the body is not a client module (or does not parse) or breaks no rule; the lint never blocks the
	/// save.
	/// </summary>
	internal static List<string> ClientModuleLintWarnings(string body) {
		PageBodyAstLinter.TryLintClientModuleBody(body, out IReadOnlyList<PageBodyLintFinding> findings);
		return findings.Select(PageBodyAstLinter.FormatFinding).ToList();
	}

	// The body is linted only for a response that reports success: a save that fails returns before any lint work.
	private static ClientUnitSchemaUpdateResponse CreateSuccessResponse(
		ClientUnitSchemaUpdateOptions options,
		bool dryRun) {
		List<string> warnings = ClientModuleLintWarnings(options.Body);
		return new ClientUnitSchemaUpdateResponse {
			Success = true,
			SchemaName = options.SchemaName,
			BodyLength = options.Body.Length,
			DryRun = dryRun,
			Warnings = warnings.Count > 0 ? warnings : null
		};
	}
}

/// <summary>
/// Picks the client unit <c>SysSchema</c> row of one layer out of the rows of a schema UId. The same UId can be
/// stored in several packages, each row with its own checksum, so a row is matched by package.
/// </summary>
internal static class ClientUnitSchemaLayerRows {

	/// <summary>The alias of the <c>SysPackage.UId</c> column the rows must carry.</summary>
	internal const string PackageUIdColumn = "PackageUId";

	/// <summary>
	/// Finds the row of <paramref name="packageUId"/>; when no package is known, the row only when every row
	/// belongs to one package. Finds nothing when no row matches or the match is ambiguous.
	/// </summary>
	/// <param name="rows">The rows of one schema UId; may be <c>null</c>.</param>
	/// <param name="packageUId">The package of the layer, or <c>null</c> when it is not known.</param>
	/// <param name="row">The matching row, or <c>null</c> when nothing matches.</param>
	/// <returns><c>true</c> when one row matches.</returns>
	internal static bool TryPick(JArray rows, string packageUId, out JToken row) {
		row = null;
		if (rows is null || rows.Count == 0) {
			return false;
		}
		if (Guid.TryParse(packageUId, out Guid package)) {
			row = rows.FirstOrDefault(candidate => NormalizePackage(candidate) == package.ToString("D"));
		} else if (rows.Select(NormalizePackage).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1) {
			row = rows[0];
		}
		return row is not null;
	}

	private static string NormalizePackage(JToken row) {
		string value = row[PackageUIdColumn]?.ToString();
		return Guid.TryParse(value, out Guid parsed) ? parsed.ToString("D") : value;
	}
}

/// <summary>Response envelope for the <c>update-client-unit-schema</c> command.</summary>
public sealed class ClientUnitSchemaUpdateResponse {

	[JsonProperty("success")]
	[System.Text.Json.Serialization.JsonPropertyName("success")]
	public bool Success { get; set; }

	[JsonProperty("schemaName")]
	[System.Text.Json.Serialization.JsonPropertyName("schemaName")]
	public string SchemaName { get; set; }

	[JsonProperty("bodyLength")]
	[System.Text.Json.Serialization.JsonPropertyName("bodyLength")]
	public int BodyLength { get; set; }

	[JsonProperty("dryRun")]
	[System.Text.Json.Serialization.JsonPropertyName("dryRun")]
	public bool DryRun { get; set; }

	[JsonProperty("error")]
	[System.Text.Json.Serialization.JsonPropertyName("error")]
	public string Error { get; set; }

	/// <summary>
	/// Code-quality warnings of a client-module body (the module lint of <c>validate-page</c>). They never block the
	/// save; omitted when there are none or the body is not a client module.
	/// </summary>
	[JsonProperty("warnings", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("warnings")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public List<string> Warnings { get; set; }

	/// <summary>
	/// Gets or sets whether the write was refused because the target layer changed outside this session, or because
	/// <c>require-checksum</c> could not be satisfied. Same field as <c>update-page</c>'s <c>conflict</c>.
	/// </summary>
	[JsonProperty("conflict", DefaultValueHandling = DefaultValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("conflict")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
	public bool Conflict { get; set; }

	/// <summary>Gets or sets the conflict details when <see cref="Conflict"/> is <c>true</c>; the <c>update-page</c> shape.</summary>
	[JsonProperty("conflictDetails", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("conflictDetails")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public PageConflictDetails ConflictDetails { get; set; }

	/// <summary>
	/// Gets or sets whether the checksum was compared: <c>applied</c> or <c>not-applied</c> (no checksum passed, or the
	/// server checksum was blank). Set only on a write that passed a checksum, a target or <c>require-checksum</c>.
	/// </summary>
	[JsonProperty("conflictCheck", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("conflictCheck")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string ConflictCheck { get; set; }

	/// <summary>
	/// Gets or sets which guarantee the conflict check gave: <c>recheck-before-save</c> when the server checksum was
	/// compared right before the save request (the designer service has no conditional save, so a save landing in that
	/// one round trip is still overwritten). Same field as <c>update-page</c>'s. Omitted when no comparison ran.
	/// </summary>
	[JsonProperty("conflictGuarantee", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("conflictGuarantee")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string ConflictGuarantee { get; set; }

	/// <summary>Value of <see cref="ConflictGuarantee"/> when the checksum was re-read right before the save.</summary>
	public const string RecheckBeforeSave = "recheck-before-save";

	/// <summary>Gets or sets the UId of the layer written (or, in dry-run, the layer that would be written). Guarded writes only.</summary>
	[JsonProperty("schemaUId", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("schemaUId")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string SchemaUId { get; set; }

	/// <summary>Gets or sets the UId of the package that owns the written layer. Best-effort, guarded saves only.</summary>
	[JsonProperty("packageUId", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("packageUId")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string PackageUId { get; set; }

	/// <summary>
	/// Gets or sets the server checksum read after the save. Best-effort, guarded saves only. It is read after
	/// <c>SaveSchema</c> returns, so it can already include another editor's save: it is not a token for the next write.
	/// Before chaining another edit, re-read with <c>get-client-unit-schema</c> and pass the checksum it returns.
	/// </summary>
	[JsonProperty("newChecksum", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("newChecksum")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string NewChecksum { get; set; }
}
