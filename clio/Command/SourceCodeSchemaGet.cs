namespace Clio.Command;

using System;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using CommandLine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using IoFileSystem = System.IO.Abstractions.IFileSystem;

[Verb("get-schema", Aliases = ["schema-get"],
	HelpText = "Read the C# body and metadata of a source-code schema or a process user task from a remote Creatio environment")]
public class GetSourceCodeSchemaOptions : EnvironmentOptions {

	[Option("schema-name", Required = true, HelpText = "Name of the C# source-code schema or process user task")]
	public string SchemaName { get; set; }

	[Option("output-file", Required = false,
		HelpText = "Absolute path to write the schema body to. When set, body is omitted from the response.")]
	public string OutputFile { get; set; }
}

public sealed class GetSourceCodeSchemaResponse {

	[JsonProperty("success")]
	[System.Text.Json.Serialization.JsonPropertyName("success")]
	public bool Success { get; set; }

	[JsonProperty("schemaName")]
	[System.Text.Json.Serialization.JsonPropertyName("schemaName")]
	public string SchemaName { get; set; }

	/// <summary>
	/// Gets or sets which of the two kinds that can share a name was read: <c>source-code</c> or <c>user-task</c>; null in a
	/// failed answer, and then omitted from the JSON.
	/// </summary>
	[JsonProperty("schemaKind", NullValueHandling = NullValueHandling.Ignore)]
	[System.Text.Json.Serialization.JsonPropertyName("schemaKind")]
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string SchemaKind { get; set; }

	[JsonProperty("schemaUId")]
	[System.Text.Json.Serialization.JsonPropertyName("schemaUId")]
	public string SchemaUId { get; set; }

	[JsonProperty("packageName")]
	[System.Text.Json.Serialization.JsonPropertyName("packageName")]
	public string PackageName { get; set; }

	[JsonProperty("caption")]
	[System.Text.Json.Serialization.JsonPropertyName("caption")]
	public string Caption { get; set; }

	[JsonProperty("body")]
	[System.Text.Json.Serialization.JsonPropertyName("body")]
	public string Body { get; set; }

	[JsonProperty("bodyLength")]
	[System.Text.Json.Serialization.JsonPropertyName("bodyLength")]
	public int BodyLength { get; set; }

	[JsonProperty("error")]
	[System.Text.Json.Serialization.JsonPropertyName("error")]
	public string Error { get; set; }
}

public class GetSourceCodeSchemaCommand : Command<GetSourceCodeSchemaOptions> {

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly IoFileSystem _ioFileSystem;
	private readonly ILogger _logger;
	private readonly ICaptionCultureResolver _captionCultureResolver;
	private readonly EnvironmentSettings _environmentSettings;

	public GetSourceCodeSchemaCommand(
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

	public virtual bool TryGetSchema(GetSourceCodeSchemaOptions options, out GetSourceCodeSchemaResponse response) {
		try {
			if (string.IsNullOrWhiteSpace(options.SchemaName)) {
				response = new GetSourceCodeSchemaResponse { Success = false, Error = "schema-name is required" };
				return false;
			}
			// Confine an agent-suppliable output-file BEFORE any network call (this command is MCP-callable via
			// get-schema): resolve symlinks, drop an untrusted anchor, keep the write inside the workspace or OS
			// temp dir, and refuse an existing target so the Destructive=false classification stays honest.
			string resolvedOutputPath = null;
			if (!string.IsNullOrWhiteSpace(options.OutputFile)) {
				string pathError;
				(resolvedOutputPath, pathError) = OutputPathConfinement.Resolve(_ioFileSystem, options.OutputFile);
				if (pathError != null) {
					response = new GetSourceCodeSchemaResponse { Success = false, Error = pathError };
					return false;
				}
			}
			((string schemaUId, string resolveError), SchemaDesignerKind kind) =
				SchemaDesignerHelper.ResolveSourceCodeOrUserTask(_applicationClient, _serviceUrlBuilder, options.SchemaName);
			if (resolveError != null) {
				response = new GetSourceCodeSchemaResponse { Success = false, Error = resolveError };
				return false;
			}
			(JObject schema, string loadError) = SchemaDesignerHelper.LoadSchema(
				_applicationClient, _serviceUrlBuilder, schemaUId, kind, options.SchemaName);
			if (loadError != null) {
				response = new GetSourceCodeSchemaResponse { Success = false, Error = loadError };
				return false;
			}
			string body = schema["body"]?.ToString() ?? string.Empty;
			string caption = SchemaDesignerHelper.ExtractCaption(
				schema, () => _captionCultureResolver.ResolveOrDefault(_environmentSettings));
			string packageName = schema["package"]?["name"]?.ToString();
			string schemaName = schema["name"]?.ToString() ?? options.SchemaName;
			response = new GetSourceCodeSchemaResponse {
				Success = true,
				SchemaName = schemaName,
				SchemaKind = kind.AnswerName,
				SchemaUId = schemaUId,
				PackageName = packageName,
				Caption = caption,
				BodyLength = body.Length
			};
			if (resolvedOutputPath != null) {
				// Atomic no-overwrite write (FileMode.CreateNew): closes the resolve→write TOCTOU window that a
				// bare WriteAllText left open across the two network round-trips above, and keeps Destructive=false
				// honest even if the target appeared after the confinement check.
				OutputPathConfinement.WriteAtomic(_ioFileSystem, resolvedOutputPath, body);
			} else {
				response.Body = body;
			}
			return true;
		}
		catch (Exception ex) {
			response = new GetSourceCodeSchemaResponse { Success = false, Error = ex.Message };
			return false;
		}
	}

	public override int Execute(GetSourceCodeSchemaOptions options) {
		bool success = TryGetSchema(options, out GetSourceCodeSchemaResponse response);
		_logger.WriteInfo(JsonConvert.SerializeObject(response));
		return success ? 0 : 1;
	}
}
