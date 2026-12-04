namespace Clio.Command {
	using System;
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
		/// <c>SysSchema.Checksum</c> of the new schema, informational only: it is read in a separate request after the
		/// save, so it can already identify another editor's change. A guarded write takes its checksum from a
		/// <c>get-client-unit-schema</c> read whose body the edit is based on. Best-effort: omitted when the server has
		/// none yet or it could not be read.
		/// </summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
		public string Checksum { get; set; }
	}

	public class ClientUnitSchemaCreateCommand : Command<ClientUnitSchemaCreateOptions> {
		private const string ClientUnitManagerName = "ClientUnitSchemaManager";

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

		public bool TryCreate(ClientUnitSchemaCreateOptions options, out ClientUnitSchemaCreateResponse response) {
			try {
				int stepNumber = 0;
				const int totalSteps = 4;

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

				LogStep(ref stepNumber, totalSteps, $"Checking schema-name uniqueness for '{options.SchemaName}'");
				if (SchemaNameExists(options.SchemaName)) {
					response = new ClientUnitSchemaCreateResponse {
						Success = false,
						Error = $"Schema '{options.SchemaName}' already exists in this environment."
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

				_logger.WriteInfo($"Schema '{options.SchemaName}' created successfully (schemaUId={newSchemaUId}).");
				response = new ClientUnitSchemaCreateResponse {
					Success = true,
					SchemaName = options.SchemaName,
					SchemaUId = newSchemaUId,
					PackageName = options.PackageName,
					PackageUId = packageUId,
					Caption = caption,
					Checksum = ReadChecksum(newSchemaUId)
				};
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

		// Best-effort: the schema is already created, so a failed read leaves the checksum out instead of failing.
		private string ReadChecksum(string schemaUId) {
			try {
				(JToken row, _) = PageSchemaMetadataHelper.QuerySysSchemaRowByUId(
					_applicationClient, _serviceUrlBuilder, schemaUId, ("Checksum", "Checksum"));
				string checksum = row?["Checksum"]?.ToString();
				return string.IsNullOrWhiteSpace(checksum) ? null : checksum;
			} catch (Exception) {
				return null;
			}
		}

		private bool SchemaNameExists(string schemaName) {
			(JToken row, _) = PageSchemaMetadataHelper.QuerySysSchemaRow(
				_applicationClient, _serviceUrlBuilder, schemaName, ("UId", "UId"));
			return row != null;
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
