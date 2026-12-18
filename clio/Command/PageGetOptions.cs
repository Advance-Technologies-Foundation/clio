namespace Clio.Command;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using Clio.Common;
using CommandLine;
using Newtonsoft.Json.Linq;

/// <summary>
/// Options for the <c>get-page</c> command.
/// </summary>
[Verb("get-page", Aliases = ["page-get"], HelpText = "Get a Freedom UI page bundle and raw schema body")]
public class PageGetOptions : EnvironmentOptions {
	/// <summary>
	/// Gets or sets the schema name to fetch.
	/// </summary>
	[Option("schema-name", Required = true, HelpText = "Schema name to fetch")]
	public string SchemaName { get; set; }

	/// <summary>
	/// Gets or sets the directory that anchors the <c>.clio-pages</c> output tree. When omitted, output
	/// is anchored at the workspace root (or the managed clio home root when no workspace is found),
	/// matching the MCP <c>get-page</c> tool. Writing files is what lets a later CLI <c>update-page</c>
	/// discover the conflict-detection baseline.
	/// </summary>
	[Option("output-directory", Required = false, HelpText = "Directory that anchors the .clio-pages output tree (body.js/bundle.json/meta.json). Defaults to the workspace root, or the clio home root when no workspace is found.")]
	public string OutputDirectory { get; set; }

	/// <summary>
	/// Gets or sets the UId of one layer of the page to read exactly (ENG-109662). With <see cref="PackageName"/> it
	/// reads that layer's own body and checksum instead of resolving the top layer by name: a layer that does not
	/// exist is an error, never a generated empty body. An exact read writes no <c>.clio-pages</c> files, so the
	/// name-keyed conflict baseline of the page stays as the last default read left it.
	/// </summary>
	[Option("schema-uid", Required = false, HelpText = "Exact layer read: UId of the page layer to read. Needs --package-name. Writes no .clio-pages files")]
	public string SchemaUId { get; set; }

	/// <summary>Gets or sets the package that stores the layer named by <see cref="SchemaUId"/>.</summary>
	[Option("package-name", Required = false, HelpText = "Exact layer read: package that stores the layer named by --schema-uid")]
	public string PackageName { get; set; }

	/// <summary>Gets a value indicating whether this is an exact layer read (<see cref="SchemaUId"/> or
	/// <see cref="PackageName"/> passed).</summary>
	internal bool IsExactLayerRead => SchemaUId is not null || PackageName is not null;

	/// <summary>
	/// When <c>true</c>, <see cref="PageGetCommand.TryGetPage"/> additionally computes the merged config
	/// EXCLUDING the editable schema's own body and returns it in <see cref="PageGetResponse.BaseViewModelConfig"/>
	/// / <see cref="PageGetResponse.BaseModelConfig"/> — the runtime base a REPLACE-mode write layers over
	/// (replace overwrites the own body, so it is not part of that base). Set only by the internal mobile
	/// replace-mode validation resolver; it is not a CLI/MCP option and does not change the main bundle.
	/// </summary>
	public bool ExcludeOwnBody { get; set; }
}

/// <summary>
/// Reads Freedom UI pages as merged bundle-first envelopes.
/// </summary>
public class PageGetCommand : Command<PageGetOptions>, IProcessPageReader {
	private const string PackageUIdColumn = "PackageUId";
	private const string ChecksumColumn = "Checksum";
	private const string ModifiedOnColumn = "ModifiedOn";

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly ILogger _logger;
	private readonly IPageDesignerHierarchyClient _hierarchyClient;
	private readonly IPageSchemaBodyParser _bodyParser;
	private readonly IPageBundleBuilder _bundleBuilder;
	private readonly IPageFileWriter _pageFileWriter;
	private readonly IPageLayerInspector _layerInspector;

	/// <summary>
	/// Initializes a new instance of the <see cref="PageGetCommand"/> class.
	/// </summary>
	/// <param name="applicationClient">Remote Creatio client.</param>
	/// <param name="serviceUrlBuilder">Service URL builder.</param>
	/// <param name="logger">Logger used for CLI output.</param>
	/// <param name="hierarchyClient">Hierarchy client for designer schemas.</param>
	/// <param name="bodyParser">Parser for schema body markers.</param>
	/// <param name="bundleBuilder">Bundle builder that mirrors frontend merge logic.</param>
	/// <param name="pageFileWriter">Required shared writer that persists body.js/bundle.json/meta.json
	/// (incl. the conflict-detection baseline) into <c>.clio-pages/{schema}/</c>, so the CLI verb writes
	/// the same workspace layout as the MCP tool and a later <c>update-page</c> can find the baseline.
	/// Injected as a required dependency so a broken DI registration fails loudly at resolve time
	/// instead of silently disabling the baseline write.</param>
	/// <param name="layerInspector">Finds the page's replacing layers for <c>page.packageChoice</c>.</param>
	[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
		Justification = "DI constructor: each parameter is an independent collaborator of the page read.")]
	public PageGetCommand(
		IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder,
		ILogger logger,
		IPageDesignerHierarchyClient hierarchyClient,
		IPageSchemaBodyParser bodyParser,
		IPageBundleBuilder bundleBuilder,
		IPageFileWriter pageFileWriter,
		IPageLayerInspector layerInspector) {
		_applicationClient = applicationClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_logger = logger;
		_hierarchyClient = hierarchyClient;
		_bodyParser = bodyParser;
		_bundleBuilder = bundleBuilder;
		_pageFileWriter = pageFileWriter;
		_layerInspector = layerInspector;
	}

	/// <summary>
	/// Attempts to read the requested page as a merged bundle plus raw body envelope.
	/// </summary>
	/// <param name="options">Command options.</param>
	/// <param name="response">Response envelope.</param>
	/// <returns><c>true</c> when the page was read successfully; otherwise <c>false</c>.</returns>
	public bool TryGetPage(PageGetOptions options, out PageGetResponse response) {
		if (string.IsNullOrWhiteSpace(options.SchemaName)) {
			response = new PageGetResponse {
				Success = false,
				Error = "schemaName is required"
			};
			return false;
		}
		if (options.IsExactLayerRead) {
			return TryGetExactLayer(options, out response);
		}
		try {
			var (metadata, error) = PageSchemaMetadataHelper.QuerySysSchemaRow(
				_applicationClient,
				_serviceUrlBuilder,
				options.SchemaName,
				("Name", "Name"),
				("UId", "UId"),
				("PackageName", "SysPackage.Name"),
				(PackageUIdColumn, "SysPackage.UId"),
				("ParentSchemaName", "[SysSchema:Id:Parent].Name"));
			if (metadata is null) {
				response = new PageGetResponse {
					Success = false,
					Error = error
				};
				return false;
			}

			string schemaUId = metadata["UId"]?.ToString();
			string packageUId = metadata[PackageUIdColumn]?.ToString();
			if (string.IsNullOrWhiteSpace(schemaUId) || string.IsNullOrWhiteSpace(packageUId)) {
				response = new PageGetResponse {
					Success = false,
					Error = $"Schema '{options.SchemaName}' metadata is missing package or schema identifiers"
				};
				return false;
			}

			string designPackageUId = ResolveDesignPackageUId(schemaUId, packageUId);
			IReadOnlyList<PageDesignerHierarchySchema> initialHierarchy;
			try {
				initialHierarchy = _hierarchyClient.GetParentSchemas(schemaUId, designPackageUId);
			} catch (Exception hierarchyEx) {
				// Scope the phantom-cache recovery hint to the hierarchy READ only (mirrors
				// PageUpdateCommand.TryGetHierarchy). The outer catch must NOT attach it, or an exception
				// from any other step in this method could wrongly carry the "Restart Creatio" hint
				// (ENG-94418 review).
				response = new PageGetResponse {
					Success = false,
					Error = PageHierarchyRecoveryHint.Append($"Failed to load hierarchy for '{options.SchemaName}': {hierarchyEx.Message}")
				};
				return false;
			}
			if (initialHierarchy.Count == 0) {
				response = new PageGetResponse {
					Success = false,
					Error = $"Schema '{options.SchemaName}' hierarchy is empty"
				};
				return false;
			}

			string rootSchemaUId = PageHierarchyChain.FindRootSchemaUId(initialHierarchy, options.SchemaName) ?? schemaUId;
			IReadOnlyList<PageDesignerHierarchySchema> hierarchy = PageHierarchyChain.ReadFromRootVariant(
				_hierarchyClient, options.SchemaName, schemaUId, designPackageUId, initialHierarchy);

			PageDesignerHierarchySchema currentSchema = hierarchy[0];

			List<PageSchemaBundlePart> parts = BuildBundle(
				BuildBundleParts(hierarchy), out PageBundleInfo bundle, out IReadOnlyList<string> resolutionWarnings);
			var schemaChain = BuildSchemaChain(hierarchy);
			string designPackageName = PageSchemaMetadataHelper.QueryPackageName(
				_applicationClient, _serviceUrlBuilder, designPackageUId);
			PageDesignerHierarchySchema editableSchema = hierarchy.FirstOrDefault(
				s => string.Equals(s.PackageUId, designPackageUId, StringComparison.OrdinalIgnoreCase));
			if (editableSchema is null && !string.IsNullOrWhiteSpace(designPackageUId)) {
				editableSchema = LoadReplacingSchemaInDesignPackage(options.SchemaName, designPackageUId);
			}
			bool willCreateReplacing = editableSchema is null
				&& !string.IsNullOrWhiteSpace(designPackageUId)
				&& !string.Equals(designPackageUId, currentSchema.PackageUId, StringComparison.OrdinalIgnoreCase);
			PageSchemaType pageSchemaType = PageSchemaTypeExtensions.FromNumericValue(currentSchema.SchemaType);
			string editableBody = editableSchema?.Body ?? BuildEmptyBody(options.SchemaName, pageSchemaType);
			PageOwnBodySummary ownBodySummary = BuildOwnBodySummary(editableSchema ?? currentSchema, _bodyParser);
			PageEditableSchemaInfo editableInfo = BuildEditableSchemaInfo(editableSchema);
			(System.Text.Json.Nodes.JsonObject baseViewModelConfig, System.Text.Json.Nodes.JsonObject baseModelConfig) =
				BuildExcludedOwnBodyBase(options.ExcludeOwnBody, parts, editableSchema);
			PagePackageChoice packageChoice = _layerInspector.Inspect(options.SchemaName, hierarchy, designPackageUId);
			response = new PageGetResponse {
				Success = true,
				Page = new PageMetadataInfo {
					SchemaName = currentSchema.Name,
					SchemaUId = currentSchema.UId,
					PackageName = currentSchema.PackageName,
					PackageUId = currentSchema.PackageUId,
					ParentSchemaName = metadata["ParentSchemaName"]?.ToString(),
					OwnBodySummary = ownBodySummary,
					DesignPackageUId = designPackageUId,
					DesignPackageName = designPackageName,
					RootSchemaUId = rootSchemaUId,
					WillCreateReplacingInDesignPackage = willCreateReplacing,
					PackageChoice = packageChoice,
					SchemaType = pageSchemaType.ToLabel(),
					SchemaTypeValue = currentSchema.SchemaType
				},
				Bundle = new PageBundleInfo {
					Name = bundle.Name,
					ViewConfig = bundle.ViewConfig,
					ViewModelConfig = bundle.ViewModelConfig,
					ModelConfig = bundle.ModelConfig,
					Resources = bundle.Resources,
					Handlers = bundle.Handlers,
					Converters = bundle.Converters,
					Validators = bundle.Validators,
					Parameters = bundle.Parameters,
					Deps = bundle.Deps,
					Args = bundle.Args,
					OptionalProperties = bundle.OptionalProperties,
					Containers = bundle.Containers,
					Schemas = schemaChain
				},
				Raw = new PageRawInfo {
					Body = editableBody
				},
				Editable = editableInfo,
				BaseViewModelConfig = baseViewModelConfig,
				BaseModelConfig = baseModelConfig,
				Warnings = resolutionWarnings,
				Error = null
			};
			return true;
		}
		catch (JsonDiffApplierException resolveEx) {
			// Strict/server-faithful resolution rejected the merged inherited chain. Name the page and point at the
			// chain so the message is actionable instead of a bare applier error (e.g. "…is not a container").
			// Warn (distinct from the failure envelope) so operators can spot pages that relied on a tolerance the
			// retired resolver silently absorbed while rolling this change out.
			_logger.WriteWarning(
				$"Strict page-bundle resolution rejected the schema chain for '{options.SchemaName}': {resolveEx.Message}");
			response = new PageGetResponse {
				Success = false,
				Error = resolveEx.ToPageBundleResolutionError(options.SchemaName)
			};
			return false;
		}
		catch (Exception ex) {
			response = new PageGetResponse {
				Success = false,
				Error = ex.Message
			};
			return false;
		}
	}

	/// <summary>
	/// Reads exactly the layer <see cref="PageGetOptions.SchemaUId"/> stored in <see cref="PageGetOptions.PackageName"/>
	/// (ENG-109662): its own body, identity and checksum. No bundle is merged, so an inherited layer the strict differ
	/// rejects cannot cost the caller the checksum it reads this for. Unlike the default read nothing is resolved by
	/// name and no empty body is generated: a layer that does not exist, or that is not a layer of
	/// <see cref="PageGetOptions.SchemaName"/>, is an error.
	/// </summary>
	private bool TryGetExactLayer(PageGetOptions options, out PageGetResponse response) {
		string schemaUIdText = options.SchemaUId?.Trim();
		string packageName = options.PackageName?.Trim();
		if (string.IsNullOrEmpty(schemaUIdText) || string.IsNullOrEmpty(packageName)) {
			response = Failure("schema-uid and package-name read one layer together: pass both with a value.");
			return false;
		}
		if (!Guid.TryParse(schemaUIdText, out Guid schemaUId)) {
			response = Failure($"schema-uid '{schemaUIdText}' is not a valid GUID.");
			return false;
		}
		try {
			(Newtonsoft.Json.Linq.JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaLayerRow(
				_applicationClient, _serviceUrlBuilder, schemaUId, packageName,
				("Name", "Name"), (PackageUIdColumn, "SysPackage.UId"), (ChecksumColumn, ChecksumColumn), (ModifiedOnColumn, ModifiedOnColumn));
			if (row is null) {
				response = Failure($"Layer uId={schemaUId} of page '{options.SchemaName}' in package '{packageName}' "
					+ $"could not be read: {error}. No body was generated.");
				return false;
			}
			if (!string.Equals(row["Name"]?.ToString(), options.SchemaName, StringComparison.OrdinalIgnoreCase)) {
				response = Failure($"Schema uId={schemaUId} in package '{packageName}' is '{row["Name"]}', not a layer of "
					+ $"page '{options.SchemaName}'.");
				return false;
			}
			string packageUId = row[PackageUIdColumn]?.ToString();
			string layerUId = schemaUId.ToString("D");
			IReadOnlyList<PageDesignerHierarchySchema> hierarchy;
			try {
				IReadOnlyList<PageDesignerHierarchySchema> initial = _hierarchyClient.GetParentSchemas(layerUId, packageUId);
				hierarchy = PageHierarchyChain.ReadFromRootVariant(
					_hierarchyClient, options.SchemaName, layerUId, packageUId, initial ?? []);
			} catch (Exception hierarchyEx) {
				// The recovery hint is scoped to the hierarchy read, as in the default read.
				response = Failure(PageHierarchyRecoveryHint.Append(
					$"Failed to load hierarchy for '{options.SchemaName}': {hierarchyEx.Message}"));
				return false;
			}
			int layerIndex = hierarchy.ToList().FindIndex(s =>
				Guid.TryParse(s.UId, out Guid uId) && uId == schemaUId
				&& string.Equals(s.PackageUId, packageUId, StringComparison.OrdinalIgnoreCase));
			if (layerIndex < 0) {
				response = Failure($"Layer uId={schemaUId} of page '{options.SchemaName}' in package '{packageName}' is "
					+ "not in the page hierarchy read from that package. No body was generated.");
				return false;
			}
			List<PageDesignerHierarchySchema> chain = hierarchy.Skip(layerIndex).ToList();
			PageDesignerHierarchySchema layer = chain[0];
			PageSchemaType schemaType = PageSchemaTypeExtensions.FromNumericValue(layer.SchemaType);
			response = new PageGetResponse {
				Success = true,
				Page = new PageMetadataInfo {
					SchemaName = layer.Name,
					SchemaUId = layer.UId,
					PackageName = layer.PackageName,
					PackageUId = layer.PackageUId,
					OwnBodySummary = BuildOwnBodySummary(layer, _bodyParser),
					RootSchemaUId = PageHierarchyChain.FindRootSchemaUId(chain, options.SchemaName),
					SchemaType = schemaType.ToLabel(),
					SchemaTypeValue = layer.SchemaType
				},
				// The layer's own stored body, "" when it stores none - never the generated scaffold of a default read.
				Raw = new PageRawInfo { Body = layer.Body ?? string.Empty },
				Editable = new PageEditableSchemaInfo {
					EditableSchemaExists = true,
					EditableSchemaUId = layer.UId,
					Checksum = row[ChecksumColumn]?.ToString(),
					ModifiedOn = row[ModifiedOnColumn]?.ToString()
				}
			};
			return true;
		} catch (Exception ex) {
			response = Failure(
				$"Failed to read layer uId={schemaUId} of '{options.SchemaName}' in package '{packageName}': {ex.Message}");
			return false;
		}
	}

	private static PageGetResponse Failure(string error) => new() { Success = false, Error = error };

	/// <summary>
	/// Resolves the design (editable) package UId for a schema: the hierarchy client's design package,
	/// or <paramref name="fallbackPackageUId"/> when it cannot be determined (client threw, or returned blank).
	/// </summary>
	private string ResolveDesignPackageUId(string schemaUId, string fallbackPackageUId) {
		string designPackageUId;
		try {
			designPackageUId = _hierarchyClient.GetDesignPackageUId(schemaUId);
		} catch {
			designPackageUId = null;
		}
		return string.IsNullOrWhiteSpace(designPackageUId) ? fallbackPackageUId : designPackageUId;
	}

	/// <summary>
	/// Builds the merged bundle strictly, with one narrow recovery (GH-1752): when the strict build fails with the
	/// differ's not-a-container rejection of a <c>viewConfigDiff</c> insert/move that names a <c>parentName</c> but
	/// no <c>propertyName</c> — a shape that older clio versions saved — it builds again without the operation the
	/// rejection names and reports it, repeating while the next failure is another such rejection, so the page can
	/// still be read and its body repaired through clio. Slotless operations the differ does not reject stay in the
	/// chain. Any other failure, including one that remains after the skip, reaches the strict handler unchanged.
	/// </summary>
	/// <param name="parts">The hierarchy parts, current page first.</param>
	/// <param name="bundle">The merged bundle.</param>
	/// <param name="warnings">One advisory per skipped operation; <c>null</c> when nothing was skipped.</param>
	/// <returns>The parts the bundle was built from, so a second build over the same chain resolves too.</returns>
	private List<PageSchemaBundlePart> BuildBundle(
		List<PageSchemaBundlePart> parts, out PageBundleInfo bundle, out IReadOnlyList<string> warnings) {
		List<string> skipped = [];
		List<PageSchemaBundlePart> current = parts;
		while (true) {
			try {
				bundle = _bundleBuilder.Build(current);
				break;
			} catch (JsonDiffApplierException ex) {
				// Each pass removes at least one operation, so the loop ends.
				if (!TryWithoutRejectedPlacements(current, ex.Message, skipped,
						out List<PageSchemaBundlePart> reduced)) {
					throw;
				}
				current = reduced;
			}
		}
		foreach (string warning in skipped) {
			_logger.WriteWarning(warning);
		}
		warnings = skipped.Count > 0 ? skipped : null;
		return current;
	}

	// Only the rejection a slotless placement itself causes is recovered, and only the placement it names is
	// skipped. A chain that fails for another reason (a cycle, a merge without values, an insert into an undeclared
	// slot) stays a strict failure even when it also carries such a placement. Returns false when nothing matches.
	private static bool TryWithoutRejectedPlacements(
		List<PageSchemaBundlePart> parts, string rejectionMessage, List<string> skipped,
		out List<PageSchemaBundlePart> reduced) {
		bool removedAny = false;
		List<PageSchemaBundlePart> result = new(parts.Count);
		foreach (PageSchemaBundlePart part in parts) {
			List<SlotlessPlacement> rejected = PagePlacementSlotValidation.Find(part.ParsedBody.ViewConfigDiff)
				.Where(placement => PagePlacementSlotValidation.IsRejectionOf(placement, rejectionMessage))
				.ToList();
			if (rejected.Count == 0) {
				result.Add(part);
				continue;
			}
			removedAny = true;
			HashSet<int> skippedIndexes = rejected.Select(placement => placement.Index).ToHashSet();
			JArray kept = new(((JArray)part.ParsedBody.ViewConfigDiff)
				.Where((_, index) => !skippedIndexes.Contains(index))
				.Select(operation => operation.DeepClone()));
			skipped.AddRange(rejected.Select(placement =>
				PagePlacementSlotValidation.DescribeSkipped(part.Schema.Name, part.Schema.PackageName, placement)));
			result.Add(new PageSchemaBundlePart(part.Schema, part.ParsedBody.WithViewConfigDiff(kept)));
		}
		reduced = result;
		return removedAny;
	}

	/// <summary>
	/// Builds the bundle parts for every hierarchy schema — including a freshly-created own schema that has no
	/// body yet — so schema-level metadata (optionalProperties, parameters, resources) and the bundle identity
	/// resolve from the actual page, not the first body-bearing ancestor. A body-less schema contributes an
	/// empty parsed body, whose empty diffs merge to no-ops.
	/// </summary>
	private List<PageSchemaBundlePart> BuildBundleParts(IReadOnlyList<PageDesignerHierarchySchema> hierarchy) =>
		hierarchy
			.Select(schema => new PageSchemaBundlePart(
				schema,
				schema.Body != null ? _bodyParser.Parse(schema.Body) : new PageParsedSchemaBody()))
			.ToList();

	/// <summary>
	/// Projects the resolved hierarchy into the schema chain (HEAD→ROOT) surfaced on the response bundle.
	/// </summary>
	private static List<PageSchemaChainEntry> BuildSchemaChain(IReadOnlyList<PageDesignerHierarchySchema> hierarchy) =>
		hierarchy
			.Select(s => new PageSchemaChainEntry {
				SchemaUId = s.UId,
				SchemaName = s.Name,
				PackageUId = s.PackageUId,
				PackageName = s.PackageName,
				HasBody = s.Body != null
			})
			.ToList();

	/// <inheritdoc />
	public override int Execute(PageGetOptions options) {
		bool success = TryGetPage(options, out PageGetResponse response);
		// An exact layer read writes no files: .clio-pages/{schema}/meta.json is the name-keyed baseline of the
		// default read, and a layer's checksum stamped into it would make the next unpinned update-page compare the
		// wrong schema.
		if (options.IsExactLayerRead) {
			_logger.WriteInfo(JsonSerializer.Serialize(response));
			return success ? 0 : 1;
		}
		// Persist body.js/bundle.json/meta.json so a later CLI update-page can discover the
		// conflict-detection baseline — the same workspace layout the MCP get-page tool produces.
		// The fetched page is the primary deliverable; persisting the baseline is best-effort, so a
		// write failure (locked body.js, read-only dir, permissions) must NOT discard a page that was
		// successfully read from the server. Keep the fetched payload and exit 0, warning about the
		// baseline that could not be written.
		if (success) {
			PageGetResponse written = _pageFileWriter.WritePageFiles(
				response, options.SchemaName, options.Environment, options.Uri, options.OutputDirectory);
			if (written.Success) {
				response = written;
			} else {
				_logger.WriteWarning(
					$"Page fetched, but writing the .clio-pages baseline failed: {written.Error}");
			}
		}
		_logger.WriteInfo(JsonSerializer.Serialize(response));
		return success ? 0 : 1;
	}

	// Replace-mode validation base: the merged config the incoming body layers over at runtime is the chain
	// WITHOUT the editable schema's own body (replace overwrites that body, so it is not part of the base). When
	// the editable schema is not in the resolved chain — a will-create-replacing case, where the new replacing
	// layer sits on top of everything — exclude nothing: the full merged config IS the base. Built only on demand
	// (validation), so the normal get-page read pays nothing.
	private (System.Text.Json.Nodes.JsonObject ViewModelConfig, System.Text.Json.Nodes.JsonObject ModelConfig) BuildExcludedOwnBodyBase(
		bool excludeOwnBody,
		IReadOnlyList<PageSchemaBundlePart> parts,
		PageDesignerHierarchySchema editableSchema) {
		if (!excludeOwnBody) {
			return (null, null);
		}
		IReadOnlyList<PageSchemaBundlePart> baseParts = editableSchema is null
			? parts
			: parts.Where(p => !string.Equals(p.Schema.UId, editableSchema.UId, StringComparison.OrdinalIgnoreCase)).ToList();
		// baseParts may be EMPTY when the editable schema is the only entry in the chain (no ancestors — a
		// standalone schema, or a chain collapsed by the ENG-94418 recovery path). Do NOT fall back to the full
		// `parts` there: that would re-include the very own body this method exists to exclude and re-open the
		// replace-mode false-positive (an insert into an array that lived only in the soon-to-be-overwritten own
		// body would validate OK and then fail at runtime). The base is then an explicitly EMPTY object ({}), which
		// correctly fails such an insert and tells the data-source check "read, declares nothing". Build([]) itself
		// returns null configs, and null is reserved for "could not be read".
		PageBundleInfo baseBundle = _bundleBuilder.Build(baseParts);
		return (baseBundle.ViewModelConfig ?? new System.Text.Json.Nodes.JsonObject(),
			baseBundle.ModelConfig ?? new System.Text.Json.Nodes.JsonObject());
	}

	private PageDesignerHierarchySchema LoadReplacingSchemaInDesignPackage(string schemaName, string designPackageUId) {
		string replacingUId = PageSchemaMetadataHelper.FindExistingSchemaInPackage(
			_applicationClient, _serviceUrlBuilder, schemaName, designPackageUId);
		if (string.IsNullOrWhiteSpace(replacingUId)) {
			return null;
		}
		try {
			IReadOnlyList<PageDesignerHierarchySchema> replacingHierarchy =
				_hierarchyClient.GetParentSchemas(replacingUId, designPackageUId);
			return replacingHierarchy.FirstOrDefault(
				s => string.Equals(s.UId, replacingUId, StringComparison.OrdinalIgnoreCase));
		} catch {
			return null;
		}
	}

	/// <summary>
	/// Builds the conflict-detection baseline source for the editable schema. Best-effort: when the
	/// checksum query fails the method returns <c>null</c> so the caller degrades to "no baseline"
	/// instead of failing the whole <c>get-page</c> call.
	/// </summary>
	private PageEditableSchemaInfo BuildEditableSchemaInfo(PageDesignerHierarchySchema editableSchema) {
		if (editableSchema is null) {
			return new PageEditableSchemaInfo { EditableSchemaExists = false };
		}
		try {
			// Scoped to the editable schema's own package: the same UId can be stored in several packages, and
			// a UId-only read could record another package's checksum as this page's baseline.
			(Newtonsoft.Json.Linq.JToken row, _) = PageSchemaMetadataHelper.QuerySysSchemaRowByUIdInPackage(
				_applicationClient,
				_serviceUrlBuilder,
				editableSchema.UId,
				editableSchema.PackageUId,
				(ChecksumColumn, ChecksumColumn),
				(ModifiedOnColumn, ModifiedOnColumn));
			if (row is null) {
				return null;
			}
			return new PageEditableSchemaInfo {
				EditableSchemaExists = true,
				EditableSchemaUId = editableSchema.UId,
				Checksum = row[ChecksumColumn]?.ToString(),
				ModifiedOn = row[ModifiedOnColumn]?.ToString()
			};
		} catch {
			return null;
		}
	}

	private static string BuildEmptyBody(string schemaName, PageSchemaType schemaType) {
		if (schemaType == PageSchemaType.Mobile) {
			return "{\n\t\"viewConfigDiff\": [],\n\t\"viewModelConfigDiff\": [],\n\t\"modelConfigDiff\": []\n}";
		}
		return "define(\"" + schemaName + "\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {\n\treturn {\n\t\tviewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/,\n\t\tviewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/,\n\t\tmodelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/,\n\t\thandlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/,\n\t\tconverters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/,\n\t\tvalidators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/\n\t};\n});";
	}

	private static PageOwnBodySummary BuildOwnBodySummary(PageDesignerHierarchySchema schema, IPageSchemaBodyParser parser) {
		if (schema == null || string.IsNullOrWhiteSpace(schema.Body))
			return new PageOwnBodySummary { BodyLength = 0 };
		PageParsedSchemaBody parsed = parser.Parse(schema.Body);
		string handlers = parsed.Handlers?.Trim();
		(int handlerCount, var handlerRequests) = ExtractHandlerInfo(handlers);
		var ops = ExtractViewConfigOps(parsed);
		return new PageOwnBodySummary {
			BodyLength = schema.Body.Length,
			ViewConfigDiffOperations = (parsed.ViewConfigDiff as Newtonsoft.Json.Linq.JArray)?.Count ?? 0,
			ViewModelConfigDiffOperations = (parsed.ViewModelConfigDiff as Newtonsoft.Json.Linq.JArray)?.Count ?? 0,
			ModelConfigDiffOperations = (parsed.ModelConfigDiff as Newtonsoft.Json.Linq.JArray)?.Count ?? 0,
			HandlerEntries = handlerCount,
			ViewConfigDiffOps = ops,
			HandlerRequests = handlerRequests
		};
	}

	internal static (int count, List<string> requests) ExtractHandlerInfo(string handlers) {
		int count = 0;
		var requests = new List<string>();
		if (string.IsNullOrEmpty(handlers) || handlers == "[]")
			return (count, requests);
		int depth = 0;
		foreach (char ch in handlers) {
			if (ch == '{') {
				if (depth == 0) count++;
				depth++;
			} else if (ch == '}') {
				depth--;
			}
		}
		var requestRegex = new System.Text.RegularExpressions.Regex(
			@"request\s*:\s*[""']([^""']+)[""']",
			System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled,
			TimeSpan.FromSeconds(1));
		foreach (System.Text.RegularExpressions.Match m in requestRegex.Matches(handlers))
			requests.Add(m.Groups[1].Value);
		return (count, requests);
	}

	internal static List<PageOperationInfo> ExtractViewConfigOps(PageParsedSchemaBody parsed) {
		var ops = new List<PageOperationInfo>();
		if (parsed.ViewConfigDiff is not Newtonsoft.Json.Linq.JArray viewDiff)
			return ops;
		foreach (Newtonsoft.Json.Linq.JToken item in viewDiff) {
			if (item is not Newtonsoft.Json.Linq.JObject obj) continue;
			ops.Add(new PageOperationInfo {
				Operation = obj["operation"]?.ToString(),
				Name = obj["name"]?.ToString(),
				Type = obj["values"]?["type"]?.ToString(),
				ParentName = obj["parentName"]?.ToString()
			});
		}
		return ops;
	}
}
