using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// An existing column that a create, or an <c>add</c> of <c>update-entity</c>, names with another type. Neither
/// changes the type of an existing column: only an explicit <c>modify</c> does, because a changed type can lose
/// what people entered.
/// </summary>
/// <param name="ColumnName">The column's name.</param>
/// <param name="ExistingType">The column's type on the server.</param>
/// <param name="RequestedType">The type the request names.</param>
internal sealed record ColumnTypeCollision(string ColumnName, string? ExistingType, string? RequestedType) {

	/// <summary>Names every colliding column with its type now and the one asked for.</summary>
	/// <param name="collisions">The collisions of one operation.</param>
	internal static string Describe(IEnumerable<ColumnTypeCollision> collisions) =>
		string.Join("; ", collisions.Select(collision =>
			$"'{collision.ColumnName}' exists as '{ToReadableName(collision.ExistingType)}' but was requested as "
			+ $"'{collision.RequestedType}'"));

	/// <summary>
	/// Says what the caller can do. A change between <c>DateTime</c>, <c>Date</c> and <c>Time</c> that
	/// loses data is refused by <c>modify</c> too, so those columns get their own answer.
	/// </summary>
	/// <param name="collisions">The collisions of one operation.</param>
	/// <param name="changeTypeRemedy">The advice for a type that an explicit <c>modify</c> can change.</param>
	internal static string DescribeRemedy(IReadOnlyCollection<ColumnTypeCollision> collisions, string changeTypeRemedy) {
		ColumnTypeCollision[] temporal = [.. collisions.Where(collision => collision.IsLossyTemporalChange())];
		if (temporal.Length == 0) {
			return changeTypeRemedy;
		}
		string names = string.Join(", ", temporal.Select(collision => $"'{collision.ColumnName}'"));
		string temporalRemedy = $"For {names}: {EntitySchemaDesignerSupport.LossyTemporalChangeRefusal}";
		return temporal.Length == collisions.Count ? temporalRemedy : $"{changeTypeRemedy} {temporalRemedy}";
	}

	private bool IsLossyTemporalChange() =>
		EntitySchemaDesignerSupport.TryResolveDataValueType(ExistingType, out int existing)
		&& EntitySchemaDesignerSupport.TryResolveDataValueType(RequestedType, out int requested)
		&& EntitySchemaDesignerSupport.IsLossyTemporalChange(existing, requested);

	// A type clio doesn't write (Enum, HashText) is read back as its number, which says nothing to a caller.
	private static string? ToReadableName(string? type) =>
		int.TryParse(type, NumberStyles.None, CultureInfo.InvariantCulture, out int code)
			? CreatioDataValueType.GetNameOrOrdinal(code)
			: type;
}
