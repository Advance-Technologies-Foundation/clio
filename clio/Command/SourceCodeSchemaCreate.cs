namespace Clio.Command {
	using System;
	using System.Collections.Generic;
	using Clio.Common;
	using CommandLine;
	using Newtonsoft.Json;
	using Newtonsoft.Json.Linq;

	[Verb("create-schema", Aliases = ["schema-create"], HelpText = "Create a new C# source-code schema on a remote Creatio environment")]
	public class SourceCodeSchemaCreateOptions : EnvironmentOptions {
		/// <summary>Gets or sets optional initial C# source; omission keeps the platform template.</summary>
		[Option("body", Required = false, HelpText = "Optional initial C# body. Use body-file for large bodies.")]
		public string Body { get; set; }

		/// <summary>Gets or sets a source file whose content takes precedence over <see cref="Body"/>.</summary>
		[Option("body-file", Required = false, HelpText = "Path to a UTF-8 C# source file. Takes precedence over --body. The supplied file must not be empty.")]
		public string BodyFile { get; set; }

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

	public class SourceCodeSchemaCreateResponse {
		public bool Success { get; set; }
		public string SchemaName { get; set; }
		public string SchemaUId { get; set; }
		public string PackageName { get; set; }
		public string PackageUId { get; set; }
		public string Caption { get; set; }
		public string Error { get; set; }

		/// <summary>
		/// Gets or sets the lint findings of the saved body (the rules of <c>lint-page --schema</c>), one formatted line each;
		/// null when there are none (an empty list is stored as null), and then omitted from the JSON. They never fail the
		/// save.
		/// </summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
		public IReadOnlyList<string> Warnings {
			get => _warnings;
			set => _warnings = value is { Count: > 0 } ? value : null;
		}

		private IReadOnlyList<string> _warnings;
	}

	public class SourceCodeSchemaCreateCommand : Command<SourceCodeSchemaCreateOptions> {

		private static readonly SchemaDesignerKind Kind = SchemaDesignerKind.SourceCode;

		private readonly IApplicationClient _applicationClient;
		private readonly IServiceUrlBuilder _serviceUrlBuilder;
		private readonly ILogger _logger;
		private readonly Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver _captionCultureResolver;
		private readonly ICSharpSchemaSaveLint _saveLint;

		public SourceCodeSchemaCreateCommand(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			ILogger logger,
			Clio.Command.EntitySchemaDesigner.ICaptionCultureResolver captionCultureResolver,
			ICSharpSchemaSaveLint saveLint) {
			_applicationClient = applicationClient;
			_serviceUrlBuilder = serviceUrlBuilder;
			_logger = logger;
			_captionCultureResolver = captionCultureResolver;
			_saveLint = saveLint;
		}

		public bool TryCreate(SourceCodeSchemaCreateOptions options, out SourceCodeSchemaCreateResponse response) {
			try {
				int stepNumber = 0;
				const int totalSteps = 4;
				LogStep(ref stepNumber, totalSteps, "Validating inputs");
				if (options is null) {
					response = new SourceCodeSchemaCreateResponse { Success = false, Error = "options is required" };
					LogFailure(response.Error);
					return false;
				}
				string validationError = SchemaDesignerHelper.ValidateCreateInput(options.SchemaName, options.PackageName);
				if (validationError != null) {
					response = new SourceCodeSchemaCreateResponse { Success = false, Error = validationError };
					LogFailure(response.Error);
					return false;
				}
				string body = null;
				if (options.Body != null || options.BodyFile != null) {
					string bodyError;
					(body, bodyError) = SchemaDesignerHelper.ResolveBody(options.Body, options.BodyFile);
					if (bodyError != null) {
						response = new SourceCodeSchemaCreateResponse { Success = false, Error = bodyError };
						LogFailure(response.Error);
						return false;
					}
				}
				LogStep(ref stepNumber, totalSteps, $"Resolving package '{options.PackageName}'");
				(string packageUId, string packageError) = PageSchemaMetadataHelper.QueryPackageUId(
					_applicationClient, _serviceUrlBuilder, options.PackageName);
				if (packageError != null) {
					response = new SourceCodeSchemaCreateResponse { Success = false, Error = packageError };
					LogFailure(response.Error);
					return false;
				}
				_logger.WriteInfo($"         package : {options.PackageName} (uId={packageUId})");
				LogStep(ref stepNumber, totalSteps, $"Checking schema-name uniqueness for '{options.SchemaName}'");
				SourceCodeSchemaCreateResponse duplicateFailure = CheckSchemaIsAbsent(options.SchemaName);
				if (duplicateFailure != null) {
					response = duplicateFailure;
					LogFailure(response.Error);
					return false;
				}
				// Linted before CreateNewSchema: it needs only the name and body, so its prefix read (bounded) or a cancellation
				// never lands between the server-side create and the save of the body.
				IReadOnlyList<string> warnings = _saveLint.Lint(options.SchemaName, body);
				string caption = string.IsNullOrWhiteSpace(options.Caption) ? options.SchemaName : options.Caption.Trim();
				LogStep(ref stepNumber, totalSteps, $"Creating schema '{options.SchemaName}' in package '{options.PackageName}'");
				(JObject schema, string createError) = SchemaDesignerHelper.CreateNewSchema(
					_applicationClient, _serviceUrlBuilder, packageUId, Kind);
				if (createError != null) {
					response = new SourceCodeSchemaCreateResponse { Success = false, Error = createError };
					LogFailure(response.Error);
					return false;
				}
				string captionCulture = _captionCultureResolver.Resolve(options, options.CaptionCulture);
				SchemaDesignerHelper.ApplySchemaMetadata(schema, options.SchemaName, caption, options.Description, captionCulture);
				if (body != null) {
					schema["body"] = body;
				}
				string saveError = SchemaDesignerHelper.SaveSchema(
					_applicationClient, _serviceUrlBuilder, schema, Kind, out bool outcomeUnknown);
				if (saveError != null) {
					response = new SourceCodeSchemaCreateResponse {
						Success = false,
						Error = SchemaDesignerHelper.DescribeSaveFailure(saveError, outcomeUnknown),
						Warnings = warnings
					};
					LogFailure(response.Error);
					return false;
				}
				string schemaUId = schema["uId"]?.ToString();
				_logger.WriteInfo($"Schema '{options.SchemaName}' created successfully (schemaUId={schemaUId}).");
				response = new SourceCodeSchemaCreateResponse {
					Success = true,
					SchemaName = options.SchemaName,
					SchemaUId = schemaUId,
					PackageName = options.PackageName,
					PackageUId = packageUId,
					Caption = caption,
					Warnings = warnings
				};
				return true;
			} catch (Exception ex) {
				response = new SourceCodeSchemaCreateResponse { Success = false, Error = ex.Message };
				LogFailure(response.Error);
				return false;
			}
		}

		/// <summary>
		/// Checks that the target schema name is free, returning the failure response when it is taken or
		/// when the check could not be answered.
		/// </summary>
		/// <remarks>
		/// Branches on the discriminated resolve outcome, the same way create-sql-schema does: only an
		/// answered "there is no such schema" licenses the create. An unanswerable check (an empty or HTML
		/// SelectQuery body, a DataService failure envelope) says nothing about the schema, so it aborts
		/// instead of reading as "absent" and creating over an existing schema.
		/// A user task counts too: Creatio checks a name only within one schema manager, and get-schema and
		/// update-schema take the source-code schema first, so the new schema would hide the task.
		/// </remarks>
		/// <param name="schemaName">Schema name the create would take.</param>
		/// <returns>The failure response, or <see langword="null"/> when the name is free.</returns>
		private SourceCodeSchemaCreateResponse CheckSchemaIsAbsent(string schemaName) {
			SchemaResolveResult existing = SchemaDesignerHelper.ResolveSchemaUId(
				_applicationClient, _serviceUrlBuilder, schemaName, Kind);
			if (existing.IsResolved) {
				return new SourceCodeSchemaCreateResponse {
					Success = false,
					Error = $"Schema '{schemaName}' already exists in this environment."
				};
			}
			if (existing.IsNotFound) {
				existing = SchemaDesignerHelper.ResolveSchemaUId(
					_applicationClient, _serviceUrlBuilder, schemaName, SchemaDesignerKind.UserTask);
				if (existing.IsNotFound) {
					return null;
				}
				if (existing.IsResolved) {
					return new SourceCodeSchemaCreateResponse {
						Success = false,
						Error = $"A process user task named '{schemaName}' already exists. Nothing was created: choose another name, "
							+ "because get-schema and update-schema would then read and change the new schema instead of the task."
					};
				}
			}
			return new SourceCodeSchemaCreateResponse {
				Success = false,
				Error = $"Could not check whether schema '{schemaName}' already exists: {existing.Error}"
			};
		}

		public override int Execute(SourceCodeSchemaCreateOptions options) {
			bool success = TryCreate(options, out SourceCodeSchemaCreateResponse response);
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
	}
}
