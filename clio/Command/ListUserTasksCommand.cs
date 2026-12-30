using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Common;
using Clio.UserEnvironment;

namespace Clio.Command;

/// <summary>
/// Options for listing the user tasks of an environment: the visual designer palette, or what a search finds.
/// Consumed by the MCP <c>list-user-tasks</c> tool, which sets these properties directly.
/// </summary>
[RequiresPackage(BundledPackages.ProcessBuilderPackageName,
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public sealed class ListUserTasksOptions : EnvironmentOptions {

	/// <summary>
	/// Words to look for in the name or the caption of every user task; blank lists the designer palette.
	/// </summary>
	public string Search { get; set; }

	/// <summary>
	/// True when the call searches. It carries the package floor of the search, so a call without one keeps working on
	/// every package version that this clio accepts.
	/// </summary>
	[RequiresPackage(BundledPackages.ProcessBuilderPackageName, UserTaskLookupRequirement.MinimumProcessBuilderVersion,
		Hint = BundledPackages.ProcessBuilderInstallHint)]
	public bool IsSearch => !string.IsNullOrWhiteSpace(Search);
}

/// <summary>
/// Reads the user tasks of a Creatio environment via the ProcessDesignService package.
/// </summary>
public interface IListUserTasksService {
	/// <summary>
	/// Returns the user tasks registered in the environment's process designer palette or, with
	/// <paramref name="search"/>, every user task that the search finds, on the palette or not.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="search">Words that must all occur in the name or the caption (in the culture of the connection or the default one); blank reads the palette.</param>
	/// <returns>The tasks: name and UId, and with a search also caption, package and whether it is on the palette.</returns>
	IReadOnlyList<UserTaskInfoResult> GetUserTasks(string environmentName, string search = null);
}

/// <summary>
/// Default ProcessDesignService-backed implementation of <see cref="IListUserTasksService"/>.
/// </summary>
public sealed class ListUserTasksService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	ILogger logger)
	: IListUserTasksService {
	private static readonly JsonSerializerOptions JsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	/// <summary>The error for an environment that answered a search with the palette.</summary>
	internal const string SearchIgnoredError = "The environment ignored the search and answered with the designer palette, "
		+ "so its CrtProcessBuilder cannot search. Run install-process-builder, after user approval.";

	/// <inheritdoc />
	public IReadOnlyList<UserTaskInfoResult> GetUserTasks(string environmentName, string search = null) {
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));
		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.ListUserTasks, environmentSettings);
		logger.WriteInfo($"Reading user task catalog from '{environmentName}'...");

		// ProcessDesignService uses BodyStyle=Wrapped: an operation called without its argument takes an empty JSON object.
		bool isSearch = !string.IsNullOrWhiteSpace(search);
		string requestBody = isSearch
			? JsonSerializer.Serialize(new { request = new { search = search.Trim() } })
			: "{}";
		// A search reads every user task of the environment, so it is bounded as the signature is.
		string responseBody = isSearch
			? client.ExecutePostRequest(url, requestBody, UserTaskSignatureService.RequestTimeoutMilliseconds)
			: client.ExecutePostRequest(url, requestBody);
		ListUserTasksResponseEnvelope envelope =
			JsonSerializer.Deserialize<ListUserTasksResponseEnvelope>(responseBody, JsonOptions)
			?? throw new InvalidOperationException("ListUserTasks returned an empty response.");
		ListUserTasksResultDto result = envelope.Result
			?? throw new InvalidOperationException("ListUserTasks returned an unexpected response shape.");
		if (!result.Success) {
			throw new InvalidOperationException(result.ErrorMessage ?? "ListUserTasks failed.");
		}
		// Only a search fills this member. A package that does not know the search answers with the palette, and that must
		// not pass for the result: the version alone does not say which branch a package was cut from.
		if (isSearch && result.UserTasks?.Exists(task => task.OnPalette is null) == true) {
			throw new InvalidOperationException(SearchIgnoredError);
		}

		return (result.UserTasks ?? [])
			.Select(t => new UserTaskInfoResult(t.Name, t.UId, t.Caption, t.PackageName, t.OnPalette))
			.ToList();
	}

	#region DTOs (wire shape)

	private sealed class ListUserTasksResponseEnvelope {
		[JsonPropertyName("ListUserTasksResult")]
		public ListUserTasksResultDto? Result { get; set; }
	}

	private sealed class ListUserTasksResultDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("userTasks")]
		public List<UserTaskItemDto>? UserTasks { get; set; }

		[JsonPropertyName("errorMessage")]
		public string? ErrorMessage { get; set; }
	}

	private sealed class UserTaskItemDto {
		[JsonPropertyName("name")]
		public string? Name { get; set; }

		[JsonPropertyName("uid")]
		public string? UId { get; set; }

		[JsonPropertyName("caption")]
		public string? Caption { get; set; }

		[JsonPropertyName("packageName")]
		public string? PackageName { get; set; }

		[JsonPropertyName("onPalette")]
		public bool? OnPalette { get; set; }
	}

	#endregion
}

/// <summary>
/// Lists the user tasks of a Creatio environment and prints them to the logger, one per line.
/// </summary>
public class ListUserTasksCommand(
	IListUserTasksService listUserTasksService,
	ILogger logger)
	: Command<ListUserTasksOptions> {

	/// <summary>What to try when a search finds nothing.</summary>
	internal const string NothingFoundAdvice =
		"No user task has all of these words in its name or in its caption. Search again with fewer or shorter words, or with "
		+ "words of the name: a caption is searched only in the language of the connection and in the default one.";

	/// <inheritdoc />
	public override int Execute(ListUserTasksOptions options) {
		try {
			ArgumentNullException.ThrowIfNull(options);
			if (string.IsNullOrWhiteSpace(options.Environment)) {
				throw new InvalidOperationException("Environment name is required.");
			}

			IReadOnlyList<UserTaskInfoResult> userTasks = listUserTasksService.GetUserTasks(options.Environment, options.Search);
			foreach (UserTaskInfoResult userTask in userTasks) {
				logger.WriteInfo(options.IsSearch ? DescribeFound(userTask) : $"{userTask.Name}\t{userTask.UId}");
			}

			logger.WriteInfo($"Total user tasks: {userTasks.Count}");
			if (options.IsSearch && userTasks.Count == 0) {
				logger.WriteInfo(NothingFoundAdvice);
			}
			return 0;
		} catch (Exception exception) {
			logger.WriteError(exception.Message);
			return 1;
		}
	}

	/// <summary>
	/// A found task as one line: name and UId as in the palette list, then the labelled facts that a search adds. A fact
	/// the environment left out is left out here too.
	/// </summary>
	private static string DescribeFound(UserTaskInfoResult userTask) {
		List<string> parts = [userTask.Name, userTask.UId];
		if (!string.IsNullOrWhiteSpace(userTask.Caption)) {
			// Quoted, because a caption is free text: a tab, a line break or "package:" in it would read as another fact.
			parts.Add($"caption: {JsonSerializer.Serialize(userTask.Caption, DescribeProcessCommand.OutputOptions)}");
		}
		if (!string.IsNullOrWhiteSpace(userTask.PackageName)) {
			parts.Add($"package: {userTask.PackageName}");
		}
		if (userTask.OnPalette is { } onPalette) {
			parts.Add($"onPalette: {(onPalette ? "true" : "false")}");
		}
		return string.Join('\t', parts);
	}
}

/// <summary>
/// A user task available on an environment. The last three facts come only with a search.
/// </summary>
/// <param name="Name">User-task schema name/code (pass as the user-task name when building a process).</param>
/// <param name="UId">User-task schema UId.</param>
/// <param name="Caption">Caption, or <see langword="null"/> when it is empty.</param>
/// <param name="PackageName">Package the task is in.</param>
/// <param name="OnPalette">Whether the task has an element of its own in the designer palette.</param>
public sealed record UserTaskInfoResult(string? Name, string? UId, string? Caption = null, string? PackageName = null,
	bool? OnPalette = null);
