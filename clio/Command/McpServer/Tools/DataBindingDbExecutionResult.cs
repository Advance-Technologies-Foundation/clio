using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The answer of a <c>*-data-binding-db</c> tool: the command's log messages, unchanged, plus what the command did as
/// data, so a caller branches on <c>error-code</c> and reads rows and the schema without parsing the messages.
/// </summary>
public sealed record DataBindingDbExecutionResult : CommandExecutionResult {

	/// <summary>The <c>error-code</c> of a refused argument, before the command ran.</summary>
	public const string ArgumentErrorCode = "argument";

	private DataBindingDbExecutionResult(CommandExecutionResult result) : base(result) {
	}

	/// <summary>
	/// <c>null</c> on success. Otherwise: <c>binding-not-found</c>, <c>translations-failed-binding-saved</c>,
	/// <c>translations-failed-binding-not-saved</c>, <c>argument</c> or <c>failed</c>.
	/// </summary>
	[JsonPropertyName("error-code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Null on success; otherwise a code of error-contract.")]
	public string? ErrorCode { get; init; }

	/// <summary>The binding the call acted on.</summary>
	[JsonPropertyName("binding-name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("The binding acted on.")]
	public string? BindingName { get; init; }

	/// <summary>The binding's package.</summary>
	[JsonPropertyName("package-name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("The binding's package.")]
	public string? PackageName { get; init; }

	/// <summary>The entity schema the binding carries rows for.</summary>
	[JsonPropertyName("schema-name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("The entity schema the binding carries.")]
	public string? SchemaName { get; init; }

	/// <summary>The binding's identifier.</summary>
	[JsonPropertyName("binding-uid"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("The binding's identifier.")]
	public Guid? BindingUId { get; init; }

	/// <summary>The rows the call inserted.</summary>
	[JsonPropertyName("rows-created"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Rows inserted: id, values.")]
	public IReadOnlyList<DataBindingDbRow>? RowsCreated { get; init; }

	/// <summary>The rows the call bound to existing records without writing them.</summary>
	[JsonPropertyName("rows-skipped"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Rows bound to an existing record: id, matched-by (name or id), values.")]
	public IReadOnlyList<DataBindingDbRow>? RowsSkipped { get; init; }

	/// <summary>On a failed create, the ids of the rows it inserted before it failed.</summary>
	[JsonPropertyName("created-row-ids"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("On translations-failed-*: ids of the rows inserted.")]
	public IReadOnlyList<string>? CreatedRowIds { get; init; }

	/// <summary>The column names the binding ships.</summary>
	[JsonPropertyName("columns"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Columns the binding ships.")]
	public IReadOnlyList<string>? Columns { get; init; }

	/// <summary>The bound rows.</summary>
	[JsonPropertyName("rows"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Bound rows: column to value text.")]
	public IReadOnlyList<IReadOnlyDictionary<string, string>>? Rows { get; init; }

	/// <summary>The number of rows the deleted binding carried.</summary>
	[JsonPropertyName("bound-row-count"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[Description("Rows the deleted binding carried.")]
	public int? BoundRowCount { get; init; }

	/// <summary>Wraps a refusal produced before the command ran.</summary>
	internal static DataBindingDbExecutionResult FromArgumentError(CommandExecutionResult result) =>
		new(result) { ErrorCode = ArgumentErrorCode };

	/// <summary>
	/// Wraps the command's result with its <paramref name="outcome"/>. A failed run with no outcome (the command was
	/// never reached, for example the environment did not resolve) is <c>failed</c>.
	/// </summary>
	internal static DataBindingDbExecutionResult From(CommandExecutionResult result, DataBindingDbOutcome? outcome) {
		ArgumentNullException.ThrowIfNull(result);
		if (outcome is null) {
			return new DataBindingDbExecutionResult(result) {
				ErrorCode = result.ExitCode == 0 ? null : DataBindingDbOutcome.Failed
			};
		}
		return new DataBindingDbExecutionResult(result) {
			ErrorCode = result.ExitCode == 0 ? null : outcome.ErrorCode ?? DataBindingDbOutcome.Failed,
			BindingName = outcome.BindingName,
			PackageName = outcome.PackageName,
			SchemaName = outcome.SchemaName,
			BindingUId = outcome.BindingUId,
			RowsCreated = outcome.RowsCreated?.Select(DataBindingDbRow.From).ToArray(),
			RowsSkipped = outcome.RowsSkipped?.Select(DataBindingDbRow.From).ToArray(),
			CreatedRowIds = outcome.CreatedRowIds,
			Columns = outcome.Columns,
			Rows = outcome.Rows,
			BoundRowCount = outcome.BoundRowCount
		};
	}
}

/// <summary>One row a <c>create-data-binding-db</c> call created or skipped.</summary>
/// <param name="Id">The row's id: the inserted id, or the existing record's id for a skipped row.</param>
/// <param name="MatchedBy">For a skipped row, <c>name</c> or <c>id</c>; absent for a created row.</param>
/// <param name="Values">The row's column values as text.</param>
public sealed record DataBindingDbRow(
	[property: JsonPropertyName("id")] string Id,
	[property: JsonPropertyName("matched-by"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	string? MatchedBy,
	[property: JsonPropertyName("values")] IReadOnlyDictionary<string, string?> Values) {

	internal static DataBindingDbRow From(DataBindingCreatedRow row) => new(row.Id, row.MatchedBy, row.Values);
}
