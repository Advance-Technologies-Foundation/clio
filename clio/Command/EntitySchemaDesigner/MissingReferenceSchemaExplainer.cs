using System;
using System.Linq;
using System.Text;
using Clio.Common;

namespace Clio.Command.EntitySchemaDesigner;

/// <summary>
/// A reference schema that the designer does not list for the target package, and where it was requested.
/// </summary>
/// <param name="SchemaName">Name of the requested reference schema.</param>
/// <param name="PackageUId">Identifier of the package being edited.</param>
/// <param name="PackageName">Name of the package being edited.</param>
/// <param name="Usage">
/// Words that follow "was not found" and name the column, for example <c>for lookup column 'Owner'</c>.
/// </param>
/// <param name="NonVirtualRule">
/// Rule reported when the schema is listed but virtual, for example
/// <c>lookup column 'Owner' can reference only a non-virtual schema</c>.
/// </param>
internal sealed record MissingReferenceSchema(
	string SchemaName,
	Guid PackageUId,
	string PackageName,
	string Usage,
	string NonVirtualRule);

/// <summary>
/// Explains why a lookup column cannot reference a schema that the designer does not list for the target package.
/// </summary>
internal interface IMissingReferenceSchemaExplainer {
	/// <summary>
	/// Builds the error text: the schema is virtual, exists in packages the target package does not depend on,
	/// could not be searched for, or was not found. Reads only; no dependency is added.
	/// </summary>
	/// <param name="missing">The requested schema and the place it was requested for.</param>
	/// <param name="options">Remote environment options.</param>
	/// <returns>The error text to surface.</returns>
	string Explain(MissingReferenceSchema missing, RemoteCommandOptions options);
}

internal sealed class MissingReferenceSchemaExplainer(IRemoteEntitySchemaDesignerClient designerClient,
	IEntitySchemaDependencyResolver dependencyResolver, ILogger logger) : IMissingReferenceSchemaExplainer {

	/// <inheritdoc />
	public string Explain(MissingReferenceSchema missing, RemoteCommandOptions options) {
		ArgumentNullException.ThrowIfNull(missing);
		// Must run before the package search: a virtual schema is absent from the non-virtual list even when the
		// package depends on its owner, so the search alone would advise a dependency that changes nothing.
		if (IsVirtual(missing, options)) {
			return $"Reference schema '{missing.SchemaName}' is virtual; {missing.NonVirtualRule}.";
		}
		EntitySchemaDependencyResolution resolution = dependencyResolver.Resolve(missing.SchemaName,
			missing.PackageUId, missing.PackageName);
		// The clio-knowledge guides quote this opening, so the explanation is appended to it.
		StringBuilder message = new($"Reference schema '{missing.SchemaName}' was not found {missing.Usage}.");
		if (!resolution.LookupSucceeded) {
			// The reason stays in the warning the resolver logs: sync-schemas retries an operation whose error text
			// looks like a network failure, and the schema is missing whatever stopped the search.
			message.Append($" clio could not check whether it exists in a package that '{missing.PackageName}' does "
				+ "not depend on; see find-entity-schema.");
		} else if (resolution.Candidates.Count > 0) {
			AppendDependencyHint(message, missing, resolution);
		}
		return message.ToString();
	}

	private bool IsVirtual(MissingReferenceSchema missing, RemoteCommandOptions options) {
		try {
			AvailableEntitySchemasResponse withVirtual = designerClient.GetAvailableReferenceSchemas(
				new GetAvailableSchemasRequestDto {
					PackageUId = missing.PackageUId,
					UseFullHierarchy = false,
					AllowVirtual = true
				},
				options);
			return (withVirtual.Items ?? []).Any(item =>
				string.Equals(item.Name, missing.SchemaName, StringComparison.OrdinalIgnoreCase));
		} catch (Exception ex) when (ex is not OutOfMemoryException) {
			// The caller already knows that the schema is missing, and a failed diagnostic read must not replace that.
			logger.WriteWarning($"Could not check whether reference schema '{missing.SchemaName}' is virtual: "
				+ SensitiveErrorTextRedactor.Redact(ex.Message));
			return false;
		}
	}

	private static void AppendDependencyHint(StringBuilder message, MissingReferenceSchema missing,
		EntitySchemaDependencyResolution resolution) {
		bool isSingle = resolution.Candidates.Count == 1;
		string candidates = resolution.FormatCandidates(missing.SchemaName);
		if (!resolution.DependenciesKnown) {
			message.Append($" It exists in: {candidates}. clio could not read the dependencies of "
				+ $"'{missing.PackageName}', so a package listed here may already be one of them.");
		} else if (isSingle) {
			message.Append($" It exists in package '{candidates}', which is not a dependency of "
				+ $"'{missing.PackageName}'.");
		} else {
			message.Append($" It exists in packages that are not dependencies of '{missing.PackageName}'"
				+ (resolution.ApplicationCandidateCount > 0 ? ", installed applications first" : string.Empty)
				+ $": {candidates}.");
		}
		message.Append($" Add the dependency with: clio add-package-dependency --package-name {missing.PackageName} "
			+ $"--dependencies {(isSingle ? candidates : "<PACKAGE>")}");
	}
}
