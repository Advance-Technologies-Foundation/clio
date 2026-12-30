namespace Clio.Command;

using System;
using System.Collections.Generic;
using Clio.Common;
using CommandLine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

[Verb("update-schema", Aliases = ["schema-update"],
	HelpText = "Update the C# body of a source-code schema or a process user task on a remote Creatio environment")]
public class SourceCodeSchemaUpdateOptions : EnvironmentOptions {

	[Option("schema-name", Required = true, HelpText = "Name of the C# source-code schema or process user task")]
	public string SchemaName { get; set; }

	[Option("body", Required = false, HelpText = "New C# body to save. Use body-file for large bodies.")]
	public string Body { get; set; }

	[Option("body-file", Required = false, HelpText = "Absolute path to a file whose contents are used as the new schema body. Takes precedence over --body when both are provided.")]
	public string BodyFile { get; set; }

	[Option("dry-run", Required = false, HelpText = "Validate and resolve the schema without saving")]
	public bool DryRun { get; set; }
}

public class SourceCodeSchemaUpdateCommand : Command<SourceCodeSchemaUpdateOptions> {

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly ILogger _logger;
	private readonly ICSharpSchemaSaveLint _saveLint;
	private readonly EnvironmentSettings _environmentSettings;

	public SourceCodeSchemaUpdateCommand(
		IApplicationClient applicationClient,
		IServiceUrlBuilder serviceUrlBuilder,
		ILogger logger,
		ICSharpSchemaSaveLint saveLint,
		EnvironmentSettings environmentSettings) {
		_applicationClient = applicationClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_logger = logger;
		_saveLint = saveLint;
		_environmentSettings = environmentSettings;
	}

	public bool TryUpdateSchema(
		SourceCodeSchemaUpdateOptions options,
		out SourceCodeSchemaUpdateResponse response) {
		try {
			if (string.IsNullOrWhiteSpace(options.SchemaName)) {
				response = new SourceCodeSchemaUpdateResponse { Success = false, Error = "schema-name is required" };
				return false;
			}
			(string body, string bodyError) = SchemaDesignerHelper.ResolveBody(options.Body, options.BodyFile);
			if (bodyError != null) {
				response = new SourceCodeSchemaUpdateResponse { Success = false, Error = bodyError };
				return false;
			}
			options.Body = body;
			((string schemaUId, string resolveError), SchemaDesignerKind kind) =
				SchemaDesignerHelper.ResolveSourceCodeOrUserTask(_applicationClient, _serviceUrlBuilder, options.SchemaName);
			if (resolveError != null) {
				response = new SourceCodeSchemaUpdateResponse { Success = false, Error = resolveError };
				return false;
			}
			return kind == SchemaDesignerKind.UserTask
				? TryUpdateUserTask(options, schemaUId, out response)
				: TryUpdateSourceCode(options, schemaUId, out response);
		}
		catch (Exception ex) {
			response = new SourceCodeSchemaUpdateResponse { Success = false, Error = ex.Message };
			return false;
		}
	}

	private bool TryUpdateSourceCode(SourceCodeSchemaUpdateOptions options, string schemaUId,
		out SourceCodeSchemaUpdateResponse response) {
		// Linted before the dry-run answer, so a dry run shows what the save would warn about.
		IReadOnlyList<string> warnings = _saveLint.Lint(options.SchemaName, options.Body);
		if (options.DryRun) {
			response = CreateSuccessResponse(options, SchemaDesignerKind.SourceCode, dryRun: true, warnings);
			return true;
		}
		return TryLoad(options, schemaUId, SchemaDesignerKind.SourceCode, out JObject schema, out response)
			&& TrySave(options, schema, SchemaDesignerKind.SourceCode, warnings, out response);
	}

	// Loaded before the checks, dry run included: the class has to carry the stored name of the task, and the
	// caller may have typed it in another case.
	private bool TryUpdateUserTask(SourceCodeSchemaUpdateOptions options, string schemaUId,
		out SourceCodeSchemaUpdateResponse response) {
		if (!TryLoad(options, schemaUId, SchemaDesignerKind.UserTask, out JObject schema, out response)) {
			return false;
		}
		string taskName = schema["name"]?.ToString() ?? options.SchemaName;
		if (!TryCheckUserTaskBody(options.Body, taskName, schema, out string partialWarning, out string problem)) {
			response = new SourceCodeSchemaUpdateResponse { Success = false, Error = problem };
			return false;
		}
		IReadOnlyList<string> warnings = _saveLint.Lint(taskName, options.Body);
		if (partialWarning is not null) {
			warnings = [partialWarning, .. warnings];
		}
		if (options.DryRun) {
			response = CreateSuccessResponse(options, SchemaDesignerKind.UserTask, dryRun: true, warnings);
			return true;
		}
		if (!TrySave(options, schema, SchemaDesignerKind.UserTask, warnings, out response)) {
			return false;
		}
		response.Note = UserTaskCompilation.DescribeOwedCompile(
			(schema["package"] as JObject)?["name"]?.ToString(), _environmentSettings.IsNetCore);
		return true;
	}

	// A partial task without InternalExecute in its stored code usually keeps the method in the source-code schema
	// '<task>Partial', with the other half of the class. The flag and the missing method do not prove it: the platform returns
	// the same for a partial task that has lost its code or never had any. So the schema is looked up, and without it the
	// caller decides, with a warning, because only the name is a convention and the other half can have another one.
	private bool TryCheckUserTaskBody(string body, string taskName, JObject schema, out string warning, out string problem) {
		warning = null;
		bool executeElsewhere = false;
		if (schema["partial"] is JValue { Value: true } && !UserTaskBodyRules.DeclaresExecute(schema["body"]?.ToString())) {
			string otherHalf = UserTaskBodyRules.OtherHalfName(taskName);
			SchemaResolveResult found = SchemaDesignerHelper.ResolveSchemaUId(
				_applicationClient, _serviceUrlBuilder, otherHalf, SchemaDesignerKind.SourceCode);
			if (!found.IsResolved && !found.IsNotFound) {
				problem = $"Could not check whether '{otherHalf}' has the other half of the class: {found.Error}";
				return false;
			}
			bool declaresExecute = UserTaskBodyRules.DeclaresExecute(body);
			executeElsewhere = found.IsResolved || !declaresExecute;
			if (found.IsNotFound) {
				warning = $"User task '{taskName}' is partial, and there is no C# source-code schema '{otherHalf}' with the other "
					+ "half of the class. " + (declaresExecute
						? "If another schema has it with InternalExecute, the build fails: the method is then declared twice."
						: "This body has no InternalExecute: unless another schema has it, the task does nothing when it runs.");
			}
		}
		problem = UserTaskBodyRules.FindProblem(body, taskName, executeElsewhere);
		if (problem is not null && warning is not null) {
			// No other half was found, so the refusal must show the full class: the short one would say that the method is elsewhere.
			problem = UserTaskBodyRules.FindProblem(body, taskName);
		}
		return problem is null;
	}

	private bool TryLoad(SourceCodeSchemaUpdateOptions options, string schemaUId, SchemaDesignerKind kind,
		out JObject schema, out SourceCodeSchemaUpdateResponse response) {
		(schema, string loadError) = SchemaDesignerHelper.LoadSchema(
			_applicationClient, _serviceUrlBuilder, schemaUId, kind, options.SchemaName);
		response = loadError is null ? null : new SourceCodeSchemaUpdateResponse { Success = false, Error = loadError };
		return loadError is null;
	}

	private bool TrySave(SourceCodeSchemaUpdateOptions options, JObject schema, SchemaDesignerKind kind,
		IReadOnlyList<string> warnings, out SourceCodeSchemaUpdateResponse response) {
		schema["body"] = options.Body;
		string saveError = SchemaDesignerHelper.SaveSchema(
			_applicationClient, _serviceUrlBuilder, schema, kind, out bool outcomeUnknown);
		if (saveError != null) {
			// An unusable save answer says nothing about whether the body was written, so the failure
			// carries that instead of reading as an observed rejection.
			response = new SourceCodeSchemaUpdateResponse {
				Success = false,
				Error = SchemaDesignerHelper.DescribeSaveFailure(saveError, outcomeUnknown),
				Warnings = warnings
			};
			return false;
		}
		response = CreateSuccessResponse(options, kind, dryRun: false, warnings);
		return true;
	}

	public override int Execute(SourceCodeSchemaUpdateOptions options) {
		bool success = TryUpdateSchema(options, out SourceCodeSchemaUpdateResponse response);
		_logger.WriteInfo(JsonConvert.SerializeObject(response));
		return success ? 0 : 1;
	}

	private static SourceCodeSchemaUpdateResponse CreateSuccessResponse(
		SourceCodeSchemaUpdateOptions options,
		SchemaDesignerKind kind,
		bool dryRun,
		IReadOnlyList<string> warnings) {
		return new SourceCodeSchemaUpdateResponse {
			Success = true,
			SchemaName = options.SchemaName,
			SchemaKind = kind.AnswerName,
			BodyLength = options.Body.Length,
			DryRun = dryRun,
			Warnings = warnings
		};
	}
}

public sealed class SourceCodeSchemaUpdateResponse {

	[JsonProperty("success")]
	[System.Text.Json.Serialization.JsonPropertyName("success")]
	public bool Success { get; set; }

	[JsonProperty("schemaName")]
	[System.Text.Json.Serialization.JsonPropertyName("schemaName")]
	public string SchemaName { get; set; }

	/// <summary>
	/// Gets or sets which of the two kinds that can share a name was resolved: <c>source-code</c> or <c>user-task</c>; null in a
	/// failed answer, and then omitted from the JSON.
	/// </summary>
	[JsonProperty("schemaKind", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("schemaKind")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string SchemaKind { get; set; }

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
	/// Gets or sets what the saved schema still needs before it runs. Set for a process user task, whose code runs only
	/// after a compile; null for a source-code schema, and then omitted from the JSON.
	/// </summary>
	[JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("note")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string Note { get; set; }

	/// <summary>
	/// Gets or sets the lint findings of the body (the rules of <c>lint-page --schema</c>), one formatted line each, and before
	/// them a warning about a partial user task whose other half was not found; null when there are none (an empty list is
	/// stored as null), and then omitted from the JSON. They never fail the save.
	/// </summary>
	[JsonProperty("warnings", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("warnings")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string> Warnings {
		get => _warnings;
		set => _warnings = value is { Count: > 0 } ? value : null;
	}

	private IReadOnlyList<string> _warnings;
}
