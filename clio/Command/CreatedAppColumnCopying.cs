using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;

namespace Clio.Command;

/// <summary>
/// Switches copying on for the own columns of the objects that <c>create-app</c> has just made.
/// </summary>
/// <remarks>
/// CreateApp builds its first object from a Creatio template, and that template stores its Name column with
/// copying off. A user who copies a record then gets a copy without a name (APD-20255). clio sends no columns in
/// that call, so it can only correct the stored flag afterwards, the same way it creates a column of its own:
/// copying on, except for the key and an auto-numbered (Sequence) column.
/// </remarks>
public interface ICreatedAppColumnCopying
{
	/// <summary>
	/// Switches copying on for every own column of the objects in <paramref name="created"/> that has it off,
	/// except the primary column and an auto-numbered column.
	/// </summary>
	/// <param name="created">The application that CreateApp has just made.</param>
	/// <param name="optionalTemplateData">The template data of the create call. An application built on an
	/// existing object is left as it is: its columns are not the ones this call made.</param>
	/// <param name="environment">The environment the application was created on.</param>
	/// <returns><paramref name="created"/>; with a warning for every object whose columns could not be changed.
	/// The application itself stays created either way.</returns>
	ApplicationInfoResult SwitchOnCopying(ApplicationInfoResult created,
		ApplicationOptionalTemplateData? optionalTemplateData, EnvironmentOptions environment);
}

/// <inheritdoc />
public sealed class CreatedAppColumnCopying(IRemoteEntitySchemaColumnManager columnManager) : ICreatedAppColumnCopying
{
	private const string OwnColumnSource = "own";
	private const string SequenceDefaultValueSource = "Sequence";

	/// <inheritdoc />
	public ApplicationInfoResult SwitchOnCopying(ApplicationInfoResult created,
		ApplicationOptionalTemplateData? optionalTemplateData, EnvironmentOptions environment) {
		ArgumentNullException.ThrowIfNull(created);
		ArgumentNullException.ThrowIfNull(environment);
		if (optionalTemplateData?.UseExistingEntitySchema == true || string.IsNullOrWhiteSpace(created.PackageName)) {
			return created;
		}

		List<string> warnings = [];
		foreach (ApplicationEntityInfoResult entity in created.Entities ?? []) {
			if (entity.IsVirtual || string.IsNullOrWhiteSpace(entity.Name)) {
				continue;
			}
			try {
				SwitchOnCopying(created.PackageName, entity.Name, environment.Environment);
			} catch (Exception exception) {
				warnings.Add(BuildWarning(created.PackageName, entity.Name, exception.Message));
			}
		}

		return warnings.Count == 0
			? created
			: created with { Warnings = [.. created.Warnings ?? [], .. warnings] };
	}

	/// <summary>
	/// The warning for an object whose columns could not be changed. The message can carry the site's address,
	/// so it is redacted like every other error text an MCP answer returns.
	/// </summary>
	internal static string BuildWarning(string packageName, string schemaName, string? reason) =>
		$"The application was created, but copying could not be switched on for the columns of '{schemaName}': "
		+ $"{SensitiveErrorTextRedactor.Redact(reason)} A copied record may come out without these values. Switch it "
		+ $"on per column with modify-entity-schema-column --package {packageName} --schema-name {schemaName} "
		+ "--action modify --column-name <column> --cloneable true.";

	private void SwitchOnCopying(string packageName, string schemaName, string? environmentName) {
		EntitySchemaPropertiesInfo schema = columnManager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Environment = environmentName,
			Package = packageName,
			SchemaName = schemaName
		});
		List<string> columnNames = (schema.Columns ?? [])
			.Where(column => string.Equals(column.Source, OwnColumnSource, StringComparison.OrdinalIgnoreCase))
			// A copied record needs a key of its own.
			.Where(column => !string.Equals(column.Name, schema.PrimaryColumnName, StringComparison.OrdinalIgnoreCase))
			.Select(column => column.Name)
			.Where(columnName => IsCopyingToSwitchOn(packageName, schemaName, columnName, environmentName))
			.ToList();
		if (columnNames.Count == 0) {
			return;
		}

		columnManager.ModifyColumns(columnNames.Select(columnName => new ModifyEntitySchemaColumnOptions {
			Environment = environmentName,
			Package = packageName,
			SchemaName = schemaName,
			Action = "modify",
			ColumnName = columnName,
			Cloneable = true
		}));
	}

	private bool IsCopyingToSwitchOn(string packageName, string schemaName, string columnName,
		string? environmentName) {
		EntitySchemaColumnPropertiesInfo column = columnManager.GetColumnProperties(
			new GetEntitySchemaColumnPropertiesOptions {
				Environment = environmentName,
				Package = packageName,
				SchemaName = schemaName,
				ColumnName = columnName
			});
		// A copy of an auto-numbered value would repeat the number of the original record.
		return !column.Cloneable
			&& !string.Equals(column.DefaultValueSource, SequenceDefaultValueSource, StringComparison.OrdinalIgnoreCase);
	}
}
