using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Clio.Command;

/// <summary>
/// What a <c>create-data-binding-db</c> call would do, read from the site without writing anything.
/// </summary>
public sealed record DataBindingResolution {

	/// <summary>The binding the call would create or save again.</summary>
	public required string BindingName { get; init; }

	/// <summary>The entity schema the rows belong to, as the site spells it.</summary>
	public required string SchemaName { get; init; }

	/// <summary>The existing binding's identifier; <see langword="null"/> when the call would create the binding.</summary>
	public Guid? BindingUId { get; init; }

	/// <summary>The columns the saved binding would ship.</summary>
	public required IReadOnlyList<string> Columns { get; init; }

	/// <summary>The rows the existing binding carries; <see langword="null"/> when there is no binding.</summary>
	public int? RowsAlreadyBound { get; init; }

	/// <summary>Whether the read of the site's names hit its row limit, so a match may be missing.</summary>
	public bool NamesIncomplete { get; init; }

	/// <summary>What the call would do with each requested row, in request order.</summary>
	public required IReadOnlyList<DataBindingResolvedRow> Rows { get; init; }
}

/// <summary>
/// What a <c>create-data-binding-db</c> call would do with one requested row. It never carries a column value.
/// </summary>
public sealed record DataBindingResolvedRow {

	/// <summary>The row would be inserted.</summary>
	public const string Create = "create";

	/// <summary>The row would be bound to a record that exists, without writing that record.</summary>
	public const string BindExisting = "bind-existing";

	/// <summary>The row's position in the request.</summary>
	[JsonPropertyName("index")]
	public required int Index { get; init; }

	/// <summary><see cref="Create"/> or <see cref="BindExisting"/>.</summary>
	[JsonPropertyName("action")]
	public required string Action { get; init; }

	/// <summary>The id the row would end up with; <see langword="null"/> when the real call would generate it. Always
	/// written, unlike the optional fields, so "no id yet" is told apart from an older clio.</summary>
	[JsonPropertyName("id"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
	public string? Id { get; init; }

	/// <summary>How the row matched: <see cref="DataBindingCreatedRow.MatchedByName"/> or
	/// <see cref="DataBindingCreatedRow.MatchedById"/>; absent for a row that would be created.</summary>
	[JsonPropertyName("matched-by"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? MatchedBy { get; init; }

	/// <summary>The earlier row of the same call this row matched, when it is not a record of the site.</summary>
	[JsonPropertyName("matched-row"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? MatchedRow { get; init; }

	/// <summary>The id the call sent, when the row's Name matched a different record.</summary>
	[JsonPropertyName("requested-id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? RequestedId { get; init; }

	/// <summary>The ids of the site's records that carry the row's Name, when there are two or more; capped.</summary>
	[JsonPropertyName("name-candidates"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? NameCandidates { get; init; }

	/// <summary>How many records carry the row's Name, before the cap.</summary>
	[JsonPropertyName("name-candidate-count"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? NameCandidateCount { get; init; }

	/// <summary>Culture to the columns whose translation the call would write; never the texts.</summary>
	[JsonPropertyName("localized-columns"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyDictionary<string, IReadOnlyList<string>>? LocalizedColumns { get; init; }
}
