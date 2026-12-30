using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio.Command;

/// <summary>
/// Stores the directions of user task parameters, which the platform's designer service has no field for: they are
/// written into the workspace metadata file, and the package is then loaded into the configuration database.
/// </summary>
public interface IUserTaskMetadataDirectionApplier {

	/// <summary>Tells why directions cannot be stored for a package, before anything is written.</summary>
	/// <param name="packageName">Package that owns, or will own, the user task.</param>
	/// <returns>
	/// The reason, or <see langword="null"/> when the workspace holds the package and the environment runs in file
	/// system development mode.
	/// </returns>
	string FindObstacle(string packageName);

	/// <summary>Reads when the metadata file of a user task was written last. Call it before the task is saved.</summary>
	/// <param name="packageName">Package that owns, or will own, the user task.</param>
	/// <param name="schemaName">User task schema name.</param>
	/// <returns>The UTC time, or <see langword="null"/> when the workspace has no such file yet.</returns>
	DateTime? FindMetadataWriteTime(string packageName, string schemaName);

	/// <summary>Stores directions of a saved user task and loads its package into the database.</summary>
	/// <param name="packageName">Package that owns the task.</param>
	/// <param name="schemaName">User task schema name.</param>
	/// <param name="directionsByParameterName">Direction values keyed by parameter name.</param>
	/// <param name="writtenBeforeSave">Result of <see cref="FindMetadataWriteTime"/> before the save.</param>
	/// <returns>
	/// The reason nothing was stored when the save did not write the task's metadata file in the workspace (the
	/// workspace is not linked to the environment), or <see langword="null"/> when the directions were stored.
	/// </returns>
	/// <remarks>Only this package is loaded: a load overwrites database-only changes of every package it covers.</remarks>
	/// <exception cref="InvalidOperationException">
	/// The metadata file is unusable, or the environment did not load the package after the file was changed.
	/// </exception>
	string Store(string packageName, string schemaName, IReadOnlyDictionary<string, int> directionsByParameterName,
		DateTime? writtenBeforeSave);
}

/// <inheritdoc />
public class UserTaskMetadataDirectionApplier(IWorkspacePathBuilder workspacePathBuilder, IFileSystem fileSystem,
	IFileDesignModePackages fileDesignModePackages, ILogger logger)
	: IUserTaskMetadataDirectionApplier {

	private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

	/// <inheritdoc />
	public string FindObstacle(string packageName) {
		//The name becomes a folder below the workspace's packages folder, so it has to be a plain name.
		DataBindingPathGuard.RequirePlainName(packageName, "Package name");
		if (!fileSystem.Directory.Exists(workspacePathBuilder.BuildPackagePath(packageName))) {
			return $"the workspace has no folder of package '{packageName}'";
		}
		return fileDesignModePackages.GetIsFileDesignModeEnabled() switch {
			true => null,
			false => "file system development mode is off on the environment",
			null => "the file system development mode state of the environment could not be read"
		};
	}

	/// <inheritdoc />
	public DateTime? FindMetadataWriteTime(string packageName, string schemaName) {
		string metadataPath = GetMetadataPath(packageName, schemaName);
		return fileSystem.File.Exists(metadataPath) ? fileSystem.File.GetLastWriteTimeUtc(metadataPath) : null;
	}

	/// <inheritdoc />
	public string Store(string packageName, string schemaName,
		IReadOnlyDictionary<string, int> directionsByParameterName, DateTime? writtenBeforeSave) {
		string metadataPath = GetMetadataPath(packageName, schemaName);
		// In file system development mode the save itself writes this file. An untouched file is a copy the environment
		// does not read: changing it would report a direction that never reaches the database.
		if (FindMetadataWriteTime(packageName, schemaName) is not { } written || written == writtenBeforeSave) {
			return $"the save did not write the metadata file '{metadataPath}', so the workspace is not linked to the environment";
		}

		logger.WriteInfo($"Storing the direction of {directionsByParameterName.Count} parameter(s) of '{schemaName}'...");
		try {
			WriteDirections(metadataPath, schemaName, directionsByParameterName);
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
			or InvalidOperationException) {
			// The file is written in the last step, so it still holds what the save wrote.
			return $"the metadata file '{metadataPath}' could not be changed ({exception.Message.TrimEnd('.')})";
		}
		string reason = FindLoadProblem(packageName);
		if (reason is null) {
			return null;
		}

		// Fail instead of warn: the file and the database may differ now, and the next load would silently change the task.
		throw new InvalidOperationException(
			$"The user task '{schemaName}' is saved on the environment, so do not repeat the call. Its parameter "
			+ $"directions are in the workspace files, but the database may not have them: {reason}. To finish, make sure "
			+ "that file system development mode is on (`clio turn-fsm on`), then set the same directions again from this "
			+ $"workspace with `clio modify-user-task-parameters {schemaName} --set-direction ...` and compile package "
			+ $"'{packageName}'.");
	}

	private string FindLoadProblem(string packageName) {
		FileDesignModeLoadResult loadResult;
		try {
			loadResult = fileDesignModePackages.LoadPackagesToDb([packageName]);
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// Whatever broke here, the task is saved and the file is changed: a lost connection, an error page of the web
			// server instead of JSON, an empty answer.
			return $"the load request gave no usable answer ({exception.GetReadableMessageException().TrimEnd('.')}), so its "
				+ "result is unknown";
		}
		return loadResult switch {
			FileDesignModeLoadResult.Completed => null,
			FileDesignModeLoadResult.FileDesignModeDisabled => "file system development mode is off on the environment",
			FileDesignModeLoadResult.FileDesignModeUnknown =>
				"the file system development mode state of the environment could not be read",
			_ => "the platform refused to load the package"
		};
	}

	private string GetMetadataPath(string packageName, string schemaName) {
		//Both names become folders below the workspace's packages folder, so they have to be plain names.
		DataBindingPathGuard.RequirePlainName(packageName, "Package name");
		DataBindingPathGuard.RequirePlainName(schemaName, "User task name");
		return fileSystem.Path.Combine(workspacePathBuilder.BuildPackagePath(packageName), "Schemas", schemaName,
			"metadata.json");
	}

	private void WriteDirections(string metadataPath, string schemaName,
		IReadOnlyDictionary<string, int> directionsByParameterName) {
		JsonObject root = JsonNode.Parse(fileSystem.File.ReadAllText(metadataPath))?.AsObject()
			?? throw new InvalidOperationException($"User task metadata file '{metadataPath}' is empty or invalid.");
		JsonArray parameters = root["MetaData"]?["Schema"]?["FJ1"]?.AsArray()
			?? throw new InvalidOperationException(
				$"User task metadata file '{metadataPath}' does not contain schema parameter metadata.");

		foreach ((string parameterName, int direction) in directionsByParameterName) {
			JsonObject parameter = parameters
				.OfType<JsonObject>()
				.FirstOrDefault(node =>
					string.Equals(node["A2"]?.GetValue<string>(), parameterName, StringComparison.OrdinalIgnoreCase))
				?? throw new InvalidOperationException(
					$"Parameter '{parameterName}' was not found in metadata for user task '{schemaName}'.");
			parameter["L12"] = direction;
		}

		fileSystem.File.WriteAllText(metadataPath, root.ToJsonString(Indented));
	}
}
