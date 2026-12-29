using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command.ProcessModel;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

/// <summary>
/// The package floor of <c>get-user-task-signature</c> and of the <c>search</c> of <c>list-user-tasks</c>.
/// </summary>
public static class UserTaskLookupRequirement {
	/// <summary>
	/// The first CrtProcessBuilder version whose <c>GetUserTaskSignature</c> operation, and <c>search</c> in
	/// <c>ListUserTasks</c>, answer with the member names that clio reads.
	/// </summary>
	/// <remarks>
	/// The one place this floor is written. A version and not presence: an older package has no route for the operation,
	/// and it has no request argument for the list, so it cannot be relied on to say that it did not search. 1.6.6.300 to
	/// 1.6.6.303 have both, but name some members differently, and clio would read those as absent.
	/// </remarks>
	public const string MinimumProcessBuilderVersion = "1.6.6.304";
}

/// <summary>Options for the <c>get-user-task-signature</c> command.</summary>
[Verb("get-user-task-signature", HelpText = "Read the parameters of a process user task")]
[RequiresPackage(BundledPackages.ProcessBuilderPackageName, UserTaskLookupRequirement.MinimumProcessBuilderVersion,
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public class GetUserTaskSignatureOptions : EnvironmentOptions {

	/// <summary>The code (schema name) or the schema UId of the user task.</summary>
	[Option("user-task-name", Required = true, HelpText = "User task code (schema name) or schema UId, not the caption")]
	public string UserTaskName { get; set; }
}

/// <summary>What a process needs to know about one user task before it uses it.</summary>
/// <remarks>
/// The members are those of the package's answer, plus <see cref="Guidance"/>, which clio fills. A member that has
/// nothing to say is left out.
/// </remarks>
public sealed record UserTaskSignature {

	/// <summary>The code (schema name): the <c>userTaskName</c> of a <c>userTask</c> element.</summary>
	[JsonPropertyName("name")]
	public string Name { get; init; }

	/// <summary>The schema UId.</summary>
	[JsonPropertyName("uid")]
	public string UId { get; init; }

	/// <summary>The caption.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; init; }

	/// <summary>The description.</summary>
	[JsonPropertyName("description")]
	public string Description { get; init; }

	/// <summary>The package the task is in: the one to compile.</summary>
	[JsonPropertyName("packageName")]
	public string PackageName { get; init; }

	/// <summary>Whether the task has an element of its own in the designer palette.</summary>
	[JsonPropertyName("onPalette")]
	public bool OnPalette { get; init; }

	/// <summary>Whether the platform has retired the task.</summary>
	[JsonPropertyName("deprecated")]
	public bool Deprecated { get; init; }

	/// <summary>The element type to use instead of <c>userTask</c>; absent for a task placed as a <c>userTask</c>.</summary>
	[JsonPropertyName("useInstead")]
	public string UseInstead { get; init; }

	/// <summary>Why the task cannot be built here, and what to use; absent for every task that can.</summary>
	[JsonPropertyName("cannotBuildReason")]
	public string CannotBuildReason { get; init; }

	/// <summary>
	/// Whether the class of the task is loaded in the running application; absent when that cannot be told. <c>true</c>
	/// does not say that the class is up to date, and a .NET host loads a compiled class only when it restarts.
	/// </summary>
	[JsonPropertyName("classLoaded")]
	public bool? ClassLoaded { get; init; }

	/// <summary>
	/// The clio guide to read before the task is used in a process; absent for a task that cannot be built here.
	/// </summary>
	[JsonPropertyName("guidance")]
	public string Guidance { get; init; }

	/// <summary>The parameters in the order of the task; empty when it has none.</summary>
	[JsonPropertyName("parameters")]
	public IReadOnlyList<UserTaskSignatureParameter> Parameters { get; init; }
}

/// <summary>One parameter of a user task, or one item of a list parameter.</summary>
public sealed record UserTaskSignatureParameter {

	/// <summary>The parameter code: the <c>elementParameter</c> of a mapping.</summary>
	[JsonPropertyName("name")]
	public string Name { get; init; }

	/// <summary>The caption.</summary>
	[JsonPropertyName("caption")]
	public string Caption { get; init; }

	/// <summary>The description.</summary>
	[JsonPropertyName("description")]
	public string Description { get; init; }

	/// <summary>The data value type name, for example <c>Text</c> or <c>Lookup</c>.</summary>
	[JsonPropertyName("type")]
	public string Type { get; init; }

	/// <summary><c>In</c>, <c>Out</c>, <c>Variable</c> or <c>Internal</c>; <c>Variable</c> means "not declared".</summary>
	[JsonPropertyName("direction")]
	public string Direction { get; init; }

	/// <summary>Whether the task marks the parameter required. The platform does not check it when the process runs.</summary>
	[JsonPropertyName("isRequired")]
	public bool IsRequired { get; init; }

	/// <summary>The stored result flag.</summary>
	[JsonPropertyName("isResult")]
	public bool IsResult { get; init; }

	/// <summary>The object a lookup parameter refers to.</summary>
	[JsonPropertyName("referenceSchema")]
	public string ReferenceSchema { get; init; }

	/// <summary>The items of a list parameter, mapped as <c>List.Item</c>.</summary>
	[JsonPropertyName("itemProperties")]
	public IReadOnlyList<UserTaskSignatureParameter> ItemProperties { get; init; }
}

/// <summary>The clio guide that says how to use a user task in a process.</summary>
internal static class UserTaskGuides {

	/// <summary>The guide of a task that is placed as a <c>userTask</c>: how its parameters are mapped.</summary>
	internal const string GenericTaskGuide = "process-parameters";

	/// <summary>The guide of every element type that <c>useInstead</c> can name.</summary>
	internal static readonly IReadOnlyDictionary<string, string> ByElementType =
		new Dictionary<string, string>(StringComparer.Ordinal) {
			["readData"] = "process-read-data",
			["changeData"] = "process-data-elements",
			["addData"] = "process-add-data",
			["deleteData"] = "process-delete-data",
			["changeAccessRights"] = "process-access-rights",
			["performTask"] = "process-perform-task",
			["sendEmail"] = "process-send-email",
			["sendChatMessage"] = "process-send-chat-message",
			["callCreatioAi"] = "process-call-creatio-ai",
			["openEditPage"] = "process-open-edit-page",
			["preconfiguredPage"] = "process-preconfigured-page",
			["approval"] = "process-approval",
			["fileProcessing"] = "process-files",
			["webService"] = "process-web-service"
		};

	/// <summary>The guide to read, or <see langword="null"/> when there is nothing to read about the task.</summary>
	/// <param name="signature">The task as the package described it.</param>
	internal static string Find(UserTaskSignature signature) {
		if (!string.IsNullOrWhiteSpace(signature.UseInstead)) {
			return ByElementType.GetValueOrDefault(signature.UseInstead);
		}
		return string.IsNullOrWhiteSpace(signature.CannotBuildReason) ? GenericTaskGuide : null;
	}
}

/// <summary>Reads the signature of a user task through the ProcessDesignService package.</summary>
public interface IUserTaskSignatureService {

	/// <summary>Reads the identity and the parameters of one user task.</summary>
	/// <param name="nameOrUId">The code (schema name) or the schema UId of the task.</param>
	/// <returns>The task, with the guide clio recommends for it.</returns>
	/// <exception cref="InvalidOperationException">
	/// The task was not found, the package refused, or its answer could not be read.
	/// </exception>
	UserTaskSignature Read(string nameOrUId);
}

/// <inheritdoc cref="IUserTaskSignatureService"/>
public sealed class UserTaskSignatureService(
	IApplicationClient applicationClient,
	IServiceUrlBuilder serviceUrlBuilder) : IUserTaskSignatureService {

	/// <summary>One read, bounded so the caller hears about a stalled environment within the time an MCP client waits.</summary>
	internal const int RequestTimeoutMilliseconds = 45_000;

	/// <inheritdoc />
	public UserTaskSignature Read(string nameOrUId) {
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetUserTaskSignature);
		string body = JsonSerializer.Serialize(new { request = new { userTaskName = nameOrUId } });
		string response = applicationClient.ExecutePostRequest(url, body, RequestTimeoutMilliseconds);
		(Outcome outcome, UserTaskSignature signature) = Parse(response);
		if (!outcome.Success) {
			throw new InvalidOperationException(string.IsNullOrWhiteSpace(outcome.ErrorMessage)
				? "GetUserTaskSignature failed and gave no reason."
				: outcome.ErrorMessage);
		}
		return signature with {
			Guidance = UserTaskGuides.Find(signature),
			Parameters = signature.Parameters ?? []
		};
	}

	private static (Outcome Outcome, UserTaskSignature Signature) Parse(string response) {
		try {
			// The outcome and the signature are members of one object; each type reads its own.
			if (!string.IsNullOrWhiteSpace(response)
				&& JsonSerializer.Deserialize<Envelope>(response)?.Result is { ValueKind: JsonValueKind.Object } result) {
				return (result.Deserialize<Outcome>(), result.Deserialize<UserTaskSignature>());
			}
		} catch (JsonException) {
			// The refusal below says what is known; the parser's position in an unexpected answer helps nobody.
		}
		throw new InvalidOperationException("GetUserTaskSignature returned an unexpected response."
			+ ProcessDesignServerFault.ServerSaid(ProcessDesignServerFault.ReadServerText(response)));
	}

	private sealed record Envelope([property: JsonPropertyName("GetUserTaskSignatureResult")] JsonElement Result);

	private sealed record Outcome(
		[property: JsonPropertyName("success")] bool Success,
		[property: JsonPropertyName("errorMessage")] string ErrorMessage);
}

/// <summary>Reads the parameters of a user task and prints them as JSON.</summary>
public class GetUserTaskSignatureCommand(IUserTaskSignatureService service, ILogger logger)
	: Command<GetUserTaskSignatureOptions> {

	/// <summary>The refusal of a call that names no task; the MCP tool gives it too.</summary>
	internal const string NameRequiredError = "user-task-name is required: the code or the schema UId of a user task.";

	/// <inheritdoc />
	public override int Execute(GetUserTaskSignatureOptions options) {
		if (string.IsNullOrWhiteSpace(options.UserTaskName)) {
			logger.WriteError(NameRequiredError);
			return 1;
		}
		try {
			UserTaskSignature signature = service.Read(options.UserTaskName.Trim());
			// The options of describe-business-process: compact, because the reply is encoded once more on its way to an agent.
			logger.WriteInfo(JsonSerializer.Serialize(signature, DescribeProcessCommand.OutputOptions));
			return 0;
		} catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}
}
