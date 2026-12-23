namespace Clio.Command {
	using System;
	using System.Collections.Generic;
	using System.Linq;
	using Clio.Command.EntitySchemaDesigner;
	using Clio.Common;
	using CommandLine;
	using Newtonsoft.Json;
	using Newtonsoft.Json.Linq;

	[Verb("create-client-unit-schema", Aliases = ["client-unit-schema-create"],
		HelpText = "Create a new JavaScript (ClientUnit) schema on a remote Creatio environment")]
	public class ClientUnitSchemaCreateOptions : EnvironmentOptions {
		[Option("schema-name", Required = true, HelpText = "New schema name, e.g. 'UsrMyHelper'")]
		public string SchemaName { get; set; }

		[Option("package-name", Required = true, HelpText = "Target package name that will own the new schema")]
		public string PackageName { get; set; }

		[Option("caption", Required = false, HelpText = "Optional display caption; defaults to schema-name")]
		public string Caption { get; set; }

		[Option("description", Required = false, HelpText = "Optional schema description")]
		public string Description { get; set; }

		[Option("caption-culture", Required = false, HelpText = "Override the culture used for the generated schema caption (e.g. en-US, uk-UA). Precedence: this override > the connected user's profile culture > en-US. Supplying it skips the profile-culture lookup.")]
		public string? CaptionCulture { get; set; }
	}

	public class ClientUnitSchemaCreateResponse {
		public bool Success { get; set; }
		public string SchemaName { get; set; }
		public string SchemaUId { get; set; }
		public string PackageName { get; set; }
		public string PackageUId { get; set; }
		public string Caption { get; set; }
		public string Error { get; set; }

		/// <summary>
		/// <c>SysSchema.Checksum</c> of the new schema, read back by its UId after the save. A guarded write takes its
		/// checksum from a <c>get-client-unit-schema</c> read whose body the edit is based on. Omitted only when the
		/// server reports a blank checksum, which cannot guard a write.
		/// </summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
		public string Checksum { get; set; }
	}

	public class ClientUnitSchemaCreateCommand : Command<ClientUnitSchemaCreateOptions> {
		private const string ClientUnitManagerName = "ClientUnitSchemaManager";
		private const int MaxDescribedSchemas = 3;

		private readonly IApplicationClient _applicationClient;
		private readonly IServiceUrlBuilder _serviceUrlBuilder;
		private readonly ILogger _logger;
		private readonly ICaptionCultureResolver _captionCultureResolver;

		public ClientUnitSchemaCreateCommand(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			ILogger logger,
			ICaptionCultureResolver captionCultureResolver) {
			_applicationClient = applicationClient;
			_serviceUrlBuilder = serviceUrlBuilder;
			_logger = logger;
			_captionCultureResolver = captionCultureResolver;
		}

		/// <summary>
		/// Creates a client unit schema in the named package. The name is refused when any schema in any package,
		/// layer or manager type already has it. After the save the new module is read back by its UId and the name is
		/// checked again: a second module with the same name that appears in between is reported, never deleted here.
		/// </summary>
		public bool TryCreate(ClientUnitSchemaCreateOptions options, out ClientUnitSchemaCreateResponse response) {
			try {
				int stepNumber = 0;
				const int totalSteps = 6;

				LogStep(ref stepNumber, totalSteps, "Validating inputs");
				ClientUnitSchemaCreateResponse validationError = ValidateInput(options);
				if (validationError != null) {
					response = validationError;
					LogFailure(response.Error);
					return false;
				}

				LogStep(ref stepNumber, totalSteps, $"Resolving package '{options.PackageName}'");
				(string packageUId, string packageError) = PageSchemaMetadataHelper.QueryPackageUId(_applicationClient, _serviceUrlBuilder, options.PackageName);
				if (packageError is not null) {
					response = new ClientUnitSchemaCreateResponse { Success = false, Error = packageError };
					LogFailure(response.Error);
					return false;
				}
				_logger.WriteInfo($"         package : {options.PackageName} (uId={packageUId})");

				LogStep(ref stepNumber, totalSteps, $"Checking schema-name uniqueness for '{options.SchemaName}' in every package, layer and manager type");
				(string existingSchemas, string nameError) = DescribeSchemasWithName(options.SchemaName);
				if (nameError is not null) {
					response = new ClientUnitSchemaCreateResponse { Success = false, Error = nameError };
					LogFailure(response.Error);
					return false;
				}
				if (existingSchemas is not null) {
					response = new ClientUnitSchemaCreateResponse {
						Success = false,
						Error = $"Schema '{options.SchemaName}' already exists in this environment: {existingSchemas}."
					};
					LogFailure(response.Error);
					return false;
				}

				string caption = string.IsNullOrWhiteSpace(options.Caption) ? options.SchemaName : options.Caption.Trim();
				string newSchemaUId = Guid.NewGuid().ToString("D");

				LogStep(ref stepNumber, totalSteps, $"Saving schema '{options.SchemaName}' (uId={newSchemaUId})");
				string captionCulture = _captionCultureResolver.Resolve(options, options.CaptionCulture);
				// ENG-91044: the schema caption is stored under the effective culture, so reject text whose
				// script does not match it (e.g. Cyrillic under en-US).
				CaptionCultureScriptGuard.EnsureCaptionMatchesCulture(captionCulture, caption, "caption");
				CaptionCultureScriptGuard.EnsureCaptionMatchesCulture(captionCulture, options.Description, "description");
				JObject payload = BuildSaveSchemaPayload(newSchemaUId, options.SchemaName, caption,
					options.Description, packageUId, options.PackageName, captionCulture);
				if (!TrySaveSchema(payload, out string saveError)) {
					response = new ClientUnitSchemaCreateResponse { Success = false, Error = saveError };
					LogFailure(response.Error);
					return false;
				}

				// The module exists from here on, so every failure below still reports the created UId.
				response = new ClientUnitSchemaCreateResponse {
					Success = false,
					SchemaName = options.SchemaName,
					SchemaUId = newSchemaUId,
					PackageName = options.PackageName,
					PackageUId = packageUId,
					Caption = caption
				};

				string createdMessage = $"Schema '{options.SchemaName}' was created (schemaUId={newSchemaUId})";
				LogStep(ref stepNumber, totalSteps, $"Reading schema back by UId '{newSchemaUId}'");
				(string checksum, string readBackError) = ReadBackChecksum(newSchemaUId);
				if (readBackError is not null) {
					response.Error = $"{createdMessage}, but reading it back by UId failed: {readBackError}";
					LogFailure(response.Error);
					return false;
				}

				LogStep(ref stepNumber, totalSteps, $"Checking schema-name uniqueness for '{options.SchemaName}' after the save");
				(string otherUIds, string recheckError) = FindOtherSchemasWithName(options.SchemaName, newSchemaUId);
				if (recheckError is not null) {
					response.Error = $"{createdMessage}, but the name check after the save failed: {recheckError}";
					LogFailure(response.Error);
					return false;
				}
				if (otherUIds is not null) {
					response.Error = $"Schema '{options.SchemaName}' also exists with schemaUId {otherUIds} in another package or layer. The new module was created with schemaUId={newSchemaUId} and was not deleted.";
					LogFailure(response.Error);
					return false;
				}

				_logger.WriteInfo($"Schema '{options.SchemaName}' created successfully (schemaUId={newSchemaUId}).");
				response.Success = true;
				response.Checksum = checksum;
				return true;
			} catch (Exception ex) {
				response = new ClientUnitSchemaCreateResponse { Success = false, Error = ex.Message };
				LogFailure(response.Error);
				return false;
			}
		}

		public override int Execute(ClientUnitSchemaCreateOptions options) {
			bool success = TryCreate(options, out ClientUnitSchemaCreateResponse response);
			_logger.WriteInfo(JsonConvert.SerializeObject(response));
			return success ? 0 : 1;
		}

		private void LogStep(ref int stepNumber, int totalSteps, string message) {
			stepNumber++;
			_logger.WriteInfo($"[{stepNumber}/{totalSteps}] {message}...");
		}

		private void LogFailure(string error) {
			_logger.WriteInfo($"  failed: {error}");
		}

		private static ClientUnitSchemaCreateResponse ValidateInput(ClientUnitSchemaCreateOptions options) {
			if (options is null) {
				return new ClientUnitSchemaCreateResponse { Success = false, Error = "options is required" };
			}
			if (string.IsNullOrWhiteSpace(options.SchemaName)) {
				return new ClientUnitSchemaCreateResponse { Success = false, Error = "schema-name is required" };
			}
			if (!PageSchemaMetadataHelper.IsValidSchemaName(options.SchemaName)) {
				return new ClientUnitSchemaCreateResponse {
					Success = false,
					Error = PageSchemaMetadataHelper.SchemaNameFormatError
				};
			}
			if (string.IsNullOrWhiteSpace(options.PackageName)) {
				return new ClientUnitSchemaCreateResponse { Success = false, Error = "package-name is required" };
			}
			return null;
		}

		// Names the schemas that hold the name, or returns null when the name is free. The original schemas come before
		// their replacing layers, because an original is what the user has to look for. A failed query is not "free":
		// the create must not save on an unknown answer.
		private (string existingSchemas, string error) DescribeSchemasWithName(string schemaName) {
			(JArray rows, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowsByNameAnyManager(
				_applicationClient, _serviceUrlBuilder, schemaName, PageSchemaMetadataHelper.AllRows,
				("UId", "UId"), ("Name", "Name"), ("ManagerName", "ManagerName"), ("ExtendParent", "ExtendParent"),
				("PackageName", "SysPackage.Name"));
			if (error is not null) {
				return (null, error);
			}
			if (rows.Count == 0) {
				return (null, null);
			}
			string described = string.Join("; ", rows
				.OrderBy(IsReplacingLayer)
				.ThenBy(row => row["PackageName"]?.ToString(), StringComparer.OrdinalIgnoreCase)
				.Take(MaxDescribedSchemas)
				.Select(row => $"{row["ManagerName"]} schema '{row["Name"]}' in package '{row["PackageName"]}' (schemaUId={row["UId"]})"));
			int notShown = rows.Count - MaxDescribedSchemas;
			return (notShown > 0 ? $"{described}; and {notShown} more" : described, null);
		}

		private static bool IsReplacingLayer(JToken row) =>
			bool.TryParse(row["ExtendParent"]?.ToString(), out bool extendParent) && extendParent;

		// Every row with the name, in any package, layer or manager type. A row with a blank UId still counts as a row.
		private (List<string> uIds, string error) FindSchemaUIdsByName(string schemaName) {
			(JArray rows, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowsByNameAnyManager(
				_applicationClient, _serviceUrlBuilder, schemaName, PageSchemaMetadataHelper.AllRows, ("UId", "UId"));
			if (error is not null) {
				return (null, error);
			}
			var uIds = new List<string>();
			foreach (JToken row in rows) {
				uIds.Add(row["UId"]?.ToString());
			}
			return (uIds, null);
		}

		// Read back by UId right after the save. A failure is reported with the created UId, never as a clean create.
		private (string checksum, string error) ReadBackChecksum(string schemaUId) {
			try {
				(JToken row, string error) = PageSchemaMetadataHelper.QuerySysSchemaRowByUId(
					_applicationClient, _serviceUrlBuilder, schemaUId, ("Checksum", "Checksum"));
				if (row is null) {
					return (null, error);
				}
				string checksum = row["Checksum"]?.ToString();
				return (string.IsNullOrWhiteSpace(checksum) ? null : checksum, null);
			} catch (Exception ex) {
				return (null, ex.Message);
			}
		}

		// The save takes no precondition, so a second module with the name can appear between the pre-save check and
		// the save. Any row whose UId is not the new module's is such a duplicate. Returns the other UIds, or null.
		private (string otherUIds, string error) FindOtherSchemasWithName(string schemaName, string createdUId) {
			try {
				(List<string> uIds, string error) = FindSchemaUIdsByName(schemaName);
				if (error is not null) {
					return (null, error);
				}
				List<string> others = uIds
					.Where(uId => !string.IsNullOrWhiteSpace(uId)
						&& !string.Equals(uId, createdUId, StringComparison.OrdinalIgnoreCase))
					.ToList();
				return (others.Count == 0 ? null : string.Join(", ", others), null);
			} catch (Exception ex) {
				return (null, ex.Message);
			}
		}

		private static JObject BuildSaveSchemaPayload(string newSchemaUId, string schemaName, string caption,
			string description, string packageUId, string packageName, string cultureName = null) {
			// Anchor the schema caption/description to the effective culture (override > profile > en-US).
			// A null cultureName preserves the legacy en-US default; CurrentCulture is never read.
			string effectiveCulture = string.IsNullOrWhiteSpace(cultureName) ? "en-US" : cultureName;
			var localizableCaption = new JObject { ["cultureName"] = effectiveCulture, ["value"] = caption };
			return new JObject {
				["uId"] = newSchemaUId,
				["name"] = schemaName,
				["caption"] = new JArray { localizableCaption },
				["description"] = string.IsNullOrWhiteSpace(description) ? new JArray() : new JArray(new JObject {
					["cultureName"] = effectiveCulture,
					["value"] = description
				}),
				["package"] = new JObject {
					["uId"] = packageUId,
					["name"] = packageName
				},
				["managerName"] = ClientUnitManagerName,
				["extendParent"] = false,
				["body"] = string.Empty,
				["localizableStrings"] = new JArray(),
				["parameters"] = new JArray(),
				["messages"] = new JArray(),
				["images"] = new JArray()
			};
		}

		private bool TrySaveSchema(JObject payload, out string error) {
			error = null;
			string url = _serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.SaveClientUnitDesignerSchema);
			string responseJson = _applicationClient.ExecutePostRequest(url, payload.ToString(Formatting.None));
			JObject response = JObject.Parse(responseJson);
			if (response["success"]?.Value<bool>() ?? false) {
				return true;
			}
			error = PageSchemaMetadataHelper.ParseSaveErrorMessage(response, "Failed to create schema");
			return false;
		}

	}
}
