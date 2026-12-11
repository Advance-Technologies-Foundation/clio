using System;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common.ObjectRights;

namespace Clio.Command.ObjectRights;

/// <summary>What writing the stored "Use operation permissions" switch did.</summary>
public enum OperationPermissionsSwitchStatus {
	/// <summary>The schema layer already held the value, so nothing was saved.</summary>
	AlreadyStored,

	/// <summary>The schema layer was saved with the value, published and read back holding it.</summary>
	Stored,

	/// <summary>The value could not be stored; <see cref="OperationPermissionsSwitchResult.Error"/> says why.</summary>
	Failed
}

/// <summary>The outcome of writing the stored switch.</summary>
/// <param name="Status">What the write did.</param>
/// <param name="Error">Why it failed, display-safe and redacted; <see langword="null"/> unless it failed.</param>
public sealed record OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus Status, string Error = null);

/// <summary>
/// Stores an object's "Use operation permissions" switch in its schema, where the platform keeps it.
/// </summary>
/// <remarks>
/// RightManagementService.SaveAdministratedObject accepts <c>administratedByOperations</c> and answers success, but on
/// the platform the switch is an extra property of the entity schema (<c>AdministratedByOperations</c>, meta property
/// D15). Setting it on a schema instance only adds the schema to, or removes it from, the running application's
/// in-memory lists (<c>DBSecurityEngine.SetEntitySchemaAdministratedByOperations</c>); the stored schema stays as it
/// was, so get-object-rights and the package layer keep reading the old value. The entity schema designer's SaveSchema
/// is the call that stores it, and the publish that follows makes the schema manager reload the item, which rebuilds
/// the rights engine's lists from the stored property (<c>EntitySchemaManager.InitializeEntitySchemaRights</c>).
/// </remarks>
public interface IOperationPermissionsSwitchStore {
	/// <summary>
	/// Writes <paramref name="value"/> into the object's schema layer in <paramref name="packageName"/>: reads the layer,
	/// and when it holds another value saves it through the entity schema designer, publishes, and reads it back.
	/// </summary>
	/// <param name="schemaName">The object's code.</param>
	/// <param name="packageName">The package whose layer of the schema receives the switch.</param>
	/// <param name="value">The switch value to store.</param>
	/// <param name="options">The calling command's options (environment, timeouts).</param>
	/// <returns>What the write did.</returns>
	OperationPermissionsSwitchResult Write(string schemaName, string packageName, bool value,
		RemoteCommandOptions options);
}

/// <inheritdoc />
internal sealed class OperationPermissionsSwitchStore(IRemoteEntitySchemaColumnManager columnManager)
	: IOperationPermissionsSwitchStore {

	/// <inheritdoc />
	public OperationPermissionsSwitchResult Write(string schemaName, string packageName, bool value,
		RemoteCommandOptions options) {
		try {
			EntitySchemaPropertiesInfo stored = columnManager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
				Package = packageName, SchemaName = schemaName, Environment = options?.Environment
			});
			if (stored.AdministratedByOperations == value) {
				return new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.AlreadyStored);
			}
			// The designer reloads the layer after the save and fails when it does not hold the value, so a save the
			// server answers with success but drops is reported as a failure here.
			columnManager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
				Package = packageName, SchemaName = schemaName, AdministratedByOperations = value,
				Environment = options?.Environment
			});
			return new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.Stored);
		} catch (Exception ex) when (ex is EntitySchemaDesignerException or ArgumentException
			|| ObjectRightsSupport.IsServiceFailure(ex)) {
			return new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.Failed,
				ObjectRightsSupport.DisplayFailure(ex));
		}
	}
}
