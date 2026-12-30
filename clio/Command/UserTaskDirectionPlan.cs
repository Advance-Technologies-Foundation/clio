using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// The parameter directions one call asked for, and whether they can be stored. Decided before the first write.
/// </summary>
/// <param name="PackageName">Package that owns the task.</param>
/// <param name="TaskName">Name of the task.</param>
/// <param name="Directions">Direction values keyed by parameter name.</param>
/// <param name="Obstacle">Why they cannot be stored, or <see langword="null"/>.</param>
/// <param name="MetadataWrittenAt">When the task's metadata file was written last before the save, if it exists.</param>
internal sealed record UserTaskDirectionPlan(string PackageName, string TaskName,
	IReadOnlyDictionary<string, int> Directions, string Obstacle, DateTime? MetadataWrittenAt) {

	/// <summary>Decides whether the directions can be stored. Asks nothing when there are none.</summary>
	/// <param name="applier">Reads the workspace and the environment state.</param>
	/// <param name="packageName">Package that owns the task.</param>
	/// <param name="taskName">Name of the task.</param>
	/// <param name="hasWorkspace">Whether the call has a workspace.</param>
	/// <param name="directions">Requested directions.</param>
	/// <returns>The plan.</returns>
	internal static UserTaskDirectionPlan Create(IUserTaskMetadataDirectionApplier applier, string packageName,
		string taskName, bool hasWorkspace, IReadOnlyDictionary<string, int> directions) {
		if (directions.Count == 0) {
			return new UserTaskDirectionPlan(packageName, taskName, directions, null, null);
		}
		string obstacle = hasWorkspace ? applier.FindObstacle(packageName) : "no workspace was given";
		DateTime? metadataWrittenAt = obstacle is null
			? applier.FindMetadataWriteTime(packageName, taskName)
			: null;
		return new UserTaskDirectionPlan(packageName, taskName, directions, obstacle, metadataWrittenAt);
	}

	/// <summary>Names the directions that a call which stopped early did not store, and the call that stores them.</summary>
	/// <returns>The sentence for the caller.</returns>
	internal string DescribeOwedDirections() =>
		$"The direction of {QuotedNames} was not stored either: after the code is stored, set it with "
		+ "modify-user-task-parameters.";

	private string QuotedNames => string.Join(", ", Directions.Keys.Select(name => $"'{name}'"));

	/// <summary>Stores the directions of the saved task, or says which ones were not stored.</summary>
	/// <param name="applier">Stores the directions.</param>
	/// <param name="logger">Command output.</param>
	/// <param name="isWholeRequest">Whether the call asked for nothing else, which makes a missing direction an error.</param>
	/// <returns><see langword="true"/> when every requested direction is stored.</returns>
	internal bool Store(IUserTaskMetadataDirectionApplier applier, ILogger logger, bool isWholeRequest = false) {
		if (Directions.Count == 0) {
			return true;
		}
		string obstacle = Obstacle ?? applier.Store(PackageName, TaskName, Directions, MetadataWrittenAt);
		if (obstacle is not null && isWholeRequest) {
			logger.WriteError($"The direction of {QuotedNames} was not stored: {obstacle}. It is what it was before the call.");
		} else if (obstacle is not null) {
			logger.WriteWarning(
				$"The direction of {QuotedNames} was not stored: "
				+ $"{obstacle}. The task is saved and works without it: a direction that is not stored is Variable, "
				+ "which maps both ways, or what it was before the call.");
		}
		return obstacle is null;
	}
}
