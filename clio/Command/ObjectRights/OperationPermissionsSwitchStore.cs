using System;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.Common.ObjectRights;

namespace Clio.Command.ObjectRights;

/// <summary>What writing the stored "Use operation permissions" switch did.</summary>
public enum OperationPermissionsSwitchStatus {
	/// <summary>The schema layer already held the value and nothing asked for a publish, so nothing was sent.</summary>
	AlreadyStored,

	/// <summary>The schema layer was saved with the value, published and read back holding it.</summary>
	Stored,

	/// <summary>
	/// The schema layer already held the value, but the rights service read the other one before the call, so the
	/// configuration was published to rebuild the rights lists from the stored value.
	/// </summary>
	Published,

	/// <summary>Nothing was stored: the layer could not be read, the save was refused, or the layer dropped the value.</summary>
	NotStored,

	/// <summary>
	/// The schema layer holds the value, but a step after the save failed (<see cref="OperationPermissionsSwitchResult.FailedStep"/>:
	/// its database structure save or the publish that makes the rights service apply it), so nothing was published.
	/// </summary>
	StoredNotPublished,

	/// <summary>
	/// The schema layer holds the value and the publish was sent, but it got no usable answer (its request timeout, cut
	/// to the call's deadline, fired, the connection broke, or a page that is not the service's came back): the configuration may have been published, or the build may
	/// still be running.
	/// </summary>
	PublishOutcomeUnknown,

	/// <summary>
	/// The schema save, or the layer read that checks it, got no usable answer (a timeout, a broken connection, or
	/// a page that is not the service's): the value
	/// may or may not be stored. Nothing was published.
	/// </summary>
	OutcomeUnknown
}

/// <summary>The outcome of writing the stored switch.</summary>
/// <param name="Status">What the write did.</param>
/// <param name="Error">Why it did not finish, display-safe and redacted; <see langword="null"/> when it finished.</param>
/// <param name="FailedStep">The step that failed after the layer was saved, phrased for a message ("publishing the
/// configuration", "saving the object's database structure"); <see langword="null"/> otherwise.</param>
public sealed record OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus Status, string Error = null,
	string FailedStep = null) {

	/// <summary>Whether the switch is stored and published.</summary>
	public bool Succeeded => Status is OperationPermissionsSwitchStatus.AlreadyStored
		or OperationPermissionsSwitchStatus.Stored or OperationPermissionsSwitchStatus.Published;
}

/// <summary>
/// Stores an object's "Use operation permissions" switch in its schema, where the platform keeps it.
/// </summary>
/// <remarks>
/// RightManagementService.SaveAdministratedObject accepts <c>administratedByOperations</c> and answers success, but on
/// the platform the switch is an extra property of the entity schema (<c>AdministratedByOperations</c>, meta property
/// D15). Setting it on a schema instance only adds the schema to, or removes it from, the running application's
/// in-memory lists (<c>DBSecurityEngine.SetEntitySchemaAdministratedByOperations</c>), and Creatio 10.2.545 also keeps
/// it in a user-level property of the object. Neither writes the package layer: it keeps the old value, and
/// get-object-rights can keep reading it. The entity schema designer's SaveSchema is the call that stores it, and the
/// publish that follows makes the schema manager reload the item, which rebuilds the rights engine's lists from the
/// stored property (<c>EntitySchemaManager.InitializeEntitySchemaRights</c>).
/// </remarks>
public interface IOperationPermissionsSwitchStore {
	/// <summary>
	/// Writes <paramref name="value"/> into the object's schema layer in the package: reads the layer; when it holds the
	/// other value saves it through the entity schema designer, reads the layer back, saves the database structure and
	/// publishes; when it already holds the value publishes only if <paramref name="publishWhenStored"/>. The publish
	/// is bounded by the deadline of <paramref name="requestOptions"/>.
	/// </summary>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="packageName">The package whose layer of the schema receives the switch.</param>
	/// <param name="packageUId">The UId of that package.</param>
	/// <param name="value">The switch value to store.</param>
	/// <param name="publishWhenStored">Publish even when the layer already holds the value: the rights service read
	/// the other value before the call, so its lists were not rebuilt from the stored one.</param>
	/// <param name="requestOptions">The call's timeout, attempts and retry delay, applied to every designer request.</param>
	/// <returns>What the write did.</returns>
	OperationPermissionsSwitchResult Write(string schemaName, string packageName, Guid packageUId, bool value,
		bool publishWhenStored, CreatioRequestOptions requestOptions);
}

/// <inheritdoc />
internal sealed class OperationPermissionsSwitchStore(
	IRemoteEntitySchemaDesignerClient designerClient,
	IEntitySchemaPublisher publisher) : IOperationPermissionsSwitchStore {

	internal const string PublishContext = "had its 'Use operation permissions' switch saved";

	internal const string PublishStep = "publishing the configuration";

	internal const string DbStructureStep = "saving the object's database structure";

	/// <summary>
	/// What the publish can take, counted in the callers' time gates: the OData gate waits out a running OData
	/// entities build for up to <see cref="ODataBuildGate.PollAttemptCount"/> polls of
	/// <see cref="ODataBuildGate.PollInterval"/> (90 s), and the publish itself takes 25-45 s (ODataBuildGate).
	/// </summary>
	internal static readonly TimeSpan PublishCost =
		ODataBuildGate.PollInterval * ODataBuildGate.PollAttemptCount + TimeSpan.FromSeconds(45);

	/// <summary>The designer requests of a store besides the publish: the layer read, its save, its database
	/// structure save and the layer read-back.</summary>
	internal const int DesignerRequests = 4;

	/// <inheritdoc />
	public OperationPermissionsSwitchResult Write(string schemaName, string packageName, Guid packageUId, bool value,
		bool publishWhenStored, CreatioRequestOptions requestOptions) {
		RemoteCommandOptions options = ToRemoteOptions(requestOptions);
		EntityDesignSchemaDto layer;
		try {
			layer = ReadLayer(schemaName, packageUId, options);
		} catch (Exception ex) when (IsDesignerFailure(ex)) {
			return Result(OperationPermissionsSwitchStatus.NotStored, ex);
		}
		bool stored = layer.AdministratedByOperations == value;
		if (stored && !publishWhenStored) {
			return new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.AlreadyStored);
		}
		if (!stored) {
			layer.AdministratedByOperations = value;
			Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse response;
			try {
				response = designerClient.SaveSchema(layer, options);
			} catch (Exception ex) when (IsDesignerFailure(ex)) {
				// No verdict on the save: it may have been stored. A refusal of the service stored nothing.
				return Result(ObjectRightsSupport.LeavesOutcomeUnknown(ex)
					? OperationPermissionsSwitchStatus.OutcomeUnknown
					: OperationPermissionsSwitchStatus.NotStored, ex);
			}
			// The layer is read back BEFORE the publish, so a save the layer dropped publishes nothing, and every
			// failure from here to the publish can say truthfully that nothing was published.
			try {
				if (ReadLayer(schemaName, packageUId, options).AdministratedByOperations != value) {
					return new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.NotStored,
						$"the designer answered success, but the schema layer in package '{packageName}' still holds "
						+ (value ? "OFF" : "ON"));
				}
			} catch (Exception ex) when (IsDesignerFailure(ex)) {
				return Result(OperationPermissionsSwitchStatus.OutcomeUnknown, ex);
			}
			try {
				designerClient.SaveSchemaDbStructure(
					response?.SchemaUId is { } uid && uid != Guid.Empty ? uid : layer.UId, options);
			} catch (Exception ex) when (IsDesignerFailure(ex)) {
				return Result(OperationPermissionsSwitchStatus.StoredNotPublished, ex, DbStructureStep);
			}
		}
		try {
			// The publish is bounded by the call's own limit, less one request for the rights read-back after it.
			publisher.PublishSavedChanges(options, schemaName, PublishContext, ODataContractImpact.Unchanged,
				requestOptions?.Deadline, TimeSpan.FromMilliseconds(options.TimeOut));
		} catch (Exception ex) when (IsDesignerFailure(ex)) {
			// The publisher wraps the request's own failure; an unanswered publish may still have been carried out.
			return ObjectRightsSupport.LeavesOutcomeUnknown(ex.InnerException ?? ex)
				? Result(OperationPermissionsSwitchStatus.PublishOutcomeUnknown, ex, PublishStep)
				: Result(OperationPermissionsSwitchStatus.StoredNotPublished, ex, PublishStep);
		}
		return new OperationPermissionsSwitchResult(stored
			? OperationPermissionsSwitchStatus.Published
			: OperationPermissionsSwitchStatus.Stored);
	}

	// The package's own layer only (no full hierarchy): that is where the save writes, and what it reads back.
	private EntityDesignSchemaDto ReadLayer(string schemaName, Guid packageUId, RemoteCommandOptions options) {
		EntityDesignSchemaDto schema = designerClient.GetSchemaDesignItem(new GetSchemaDesignItemRequestDto {
				Name = schemaName, PackageUId = packageUId, UseFullHierarchy = false
			}, options)?.Schema
			?? throw new EntitySchemaDesignerException($"GetSchemaDesignItem returned no schema for '{schemaName}'.");
		// The same normalisation as the column manager's load, so the save sends what its saves send.
		schema.Columns = schema.Columns?.ToList() ?? [];
		schema.InheritedColumns = schema.InheritedColumns?.ToList() ?? [];
		schema.Indexes = schema.Indexes?.ToList() ?? [];
		return schema;
	}

	// The call's own limits: on MCP one attempt of at most the call's request timeout. The publish is not cut to a
	// request timeout (a configuration build needs longer): it gets what is left of the call's deadline instead.
	private static RemoteCommandOptions ToRemoteOptions(CreatioRequestOptions requestOptions) {
		CreatioRequestOptions source = requestOptions ?? new CreatioRequestOptions();
		return new RemoteCommandOptions {
			TimeOut = source.TimeOut, MaxAttempts = source.MaxAttempts, RetryDelay = source.RetryDelay
		};
	}

	private static bool IsDesignerFailure(Exception ex) =>
		ex is EntitySchemaDesignerException or ArgumentException || ObjectRightsSupport.IsServiceFailure(ex);

	private static OperationPermissionsSwitchResult Result(OperationPermissionsSwitchStatus status, Exception ex,
		string failedStep = null) =>
		new(status, ObjectRightsSupport.DisplayFailure(ex), failedStep);
}
