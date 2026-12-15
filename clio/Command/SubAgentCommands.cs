using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.SubAgentDesigner;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>Options of <c>create-sub-agent</c>.</summary>
[Verb("create-sub-agent", HelpText = "Create a Workflows-mode Creatio.ai Sub-agent in a writable package")]
public sealed class CreateSubAgentOptions : EnvironmentOptions {

	/// <summary>Gets or sets the writable package that receives the Sub-agent.</summary>
	[Option("package-name", Required = true, HelpText = "Existing writable package, e.g. Custom")]
	public string PackageName { get; set; }

	/// <summary>Gets or sets the Sub-agent code.</summary>
	[Option("code", Required = true,
		HelpText = "Code with the schema-name prefix, e.g. UsrAddressSplitter; no schema may use it")]
	public string Code { get; set; }

	/// <summary>Gets or sets the caption.</summary>
	[Option("caption", Required = true,
		HelpText = "Title; unique among Active and In development Workflows Sub-agents")]
	public string Caption { get; set; }

	/// <summary>Gets or sets the prompt.</summary>
	[Option("prompt", Required = true, HelpText = "Instructions the model follows; an input is [#Name#]")]
	public string Prompt { get; set; }

	/// <summary>Gets or sets the description the model reads.</summary>
	[Option("description", Required = true, HelpText = "What the Sub-agent does, for the model to decide when it applies")]
	public string Description { get; set; }

	/// <summary>Gets or sets the status.</summary>
	[Option("status", Required = false, HelpText = "Active (default), InDevelopment or Deactivated")]
	public string Status { get; set; }

	/// <summary>Gets or sets the inputs as a JSON array.</summary>
	[Option("inputs", Required = false,
		HelpText = "JSON array of inputs: [{\"name\":\"FullAddress\",\"type\":\"MaxSizeText\",\"caption\":\"...\",\"description\":\"...\"}]")]
	public string Inputs { get; set; }

	/// <summary>Gets or sets the outputs as a JSON array.</summary>
	[Option("outputs", Required = false, HelpText = "JSON array of outputs, as inputs; never a collection")]
	public string Outputs { get; set; }

	/// <summary>Gets or sets the culture of the captions.</summary>
	[Option("culture", Required = false, HelpText = "Culture the captions are written in: an active culture of the environment; default en-US")]
	public string Culture { get; set; }
}

/// <summary>Options of <c>modify-sub-agent</c>.</summary>
[Verb("modify-sub-agent", HelpText = "Change a Workflows-mode Creatio.ai Sub-agent: caption, prompt, description, status, inputs or outputs")]
public sealed class ModifySubAgentOptions : EnvironmentOptions {

	/// <summary>Gets or sets the Sub-agent code.</summary>
	[Option("code", Required = true, HelpText = "Code of an existing Workflows Sub-agent")]
	public string Code { get; set; }

	/// <summary>Gets or sets the package that receives a replacement of a product Sub-agent.</summary>
	[Option("package-name", Required = false,
		HelpText = "Only for a Sub-agent in a Creatio-maintained package: the writable package that receives its replacement")]
	public string PackageName { get; set; }

	/// <summary>Gets or sets the new caption.</summary>
	[Option("caption", Required = false, HelpText = "New title in the culture given")]
	public string Caption { get; set; }

	/// <summary>Gets or sets the new prompt.</summary>
	[Option("prompt", Required = false, HelpText = "New prompt")]
	public string Prompt { get; set; }

	/// <summary>Gets or sets the new description.</summary>
	[Option("description", Required = false, HelpText = "New description")]
	public string Description { get; set; }

	/// <summary>Gets or sets the new status.</summary>
	[Option("status", Required = false, HelpText = "Active, InDevelopment or Deactivated")]
	public string Status { get; set; }

	/// <summary>Gets or sets the complete new list of inputs as a JSON array.</summary>
	[Option("inputs", Required = false,
		HelpText = "JSON array: the complete new list of inputs; a stored input left out is removed, [] removes all")]
	public string Inputs { get; set; }

	/// <summary>Gets or sets the complete new list of outputs as a JSON array.</summary>
	[Option("outputs", Required = false, HelpText = "JSON array: the complete new list of outputs")]
	public string Outputs { get; set; }

	/// <summary>Gets or sets the culture of the captions.</summary>
	[Option("culture", Required = false, HelpText = "Culture the captions are written in: an active culture of the environment; default en-US")]
	public string Culture { get; set; }
}

/// <summary>CLI adapter of <see cref="ISubAgentDesigner.Create"/>: the MCP tool's arguments and answer, printed as JSON.</summary>
public sealed class CreateSubAgentCommand(ISubAgentDesigner designer, ILogger logger)
	: Command<CreateSubAgentOptions> {

	/// <summary>Creates the Sub-agent and prints the answer.</summary>
	/// <returns>0 when it was created; 1 otherwise.</returns>
	public override int Execute(CreateSubAgentOptions options) =>
		SubAgentCommandOutput.Print(logger, () => designer.Create(new CreateSubAgentArgs(options.Environment,
			options.PackageName, options.Code, options.Caption, options.Prompt, options.Description, options.Status,
			SubAgentCommandOutput.ParseParameters(options.Inputs, "inputs"),
			SubAgentCommandOutput.ParseParameters(options.Outputs, "outputs"), options.Culture)));
}

/// <summary>CLI adapter of <see cref="ISubAgentDesigner.Modify"/>: the MCP tool's arguments and answer, printed as JSON.</summary>
public sealed class ModifySubAgentCommand(ISubAgentDesigner designer, ILogger logger)
	: Command<ModifySubAgentOptions> {

	/// <summary>Changes the Sub-agent and prints the answer.</summary>
	/// <returns>0 when it was changed; 1 otherwise.</returns>
	public override int Execute(ModifySubAgentOptions options) =>
		SubAgentCommandOutput.Print(logger, () => designer.Modify(new ModifySubAgentArgs(options.Environment,
			options.Code, options.PackageName, options.Caption, options.Prompt, options.Description, options.Status,
			SubAgentCommandOutput.ParseParameters(options.Inputs, "inputs"),
			SubAgentCommandOutput.ParseParameters(options.Outputs, "outputs"), options.Culture)));
}

/// <summary>The JSON parsing and printing the two Sub-agent commands share.</summary>
internal static class SubAgentCommandOutput {

	private static readonly JsonSerializerOptions OutputOptions = new() {
		WriteIndented = true,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	/// <summary>Runs the designer call, prints its answer and returns the exit code.</summary>
	internal static int Print(ILogger logger, Func<SubAgentResult> call) {
		SubAgentResult result;
		try {
			result = call();
		} catch (Exception exception) {
			// Any failure, a transport one or a timeout (an OperationCanceledException) included, is printed as the
			// JSON answer, as the MCP tool returns it.
			result = new SubAgentResult(false, SensitiveErrorTextRedactor.Redact(exception.Message));
		}
		logger.WriteLine(JsonSerializer.Serialize(result, OutputOptions));
		return result.Success ? 0 : 1;
	}

	/// <summary>Reads a parameter list given as a JSON array; <see langword="null"/> when the option is absent.</summary>
	/// <exception cref="ArgumentException">The text is not a JSON array of parameters.</exception>
	internal static IReadOnlyList<SubAgentParameterArg> ParseParameters(string json, string option) {
		if (json is null) {
			return null;
		}
		try {
			return JsonSerializer.Deserialize<List<SubAgentParameterArg>>(json)
				?? throw new ArgumentException($"--{option} must be a JSON array.");
		} catch (JsonException exception) {
			throw new ArgumentException($"--{option} must be a JSON array of {{name, type, caption, description}}: "
				+ exception.Message);
		}
	}
}
