using System.Collections.Generic;

namespace Clio.Command.ObjectRights;

/// <summary>Whether a set-object-rights call changed the object's rights on the site.</summary>
public enum ObjectRightsSiteChange {
	/// <summary>The call changed nothing on the object: a refusal, a preview, or rights that already were in place.</summary>
	None,
	/// <summary>The change is in place and was read back.</summary>
	Applied,
	/// <summary>The call started to write, and what it left is not established; the message says what is known.</summary>
	Unknown
}

/// <summary>What became of the package part of a set-object-rights call.</summary>
public enum ObjectRightsPackageOutcome {
	/// <summary>The call ended before the package part: a refusal, a preview, or a failure on the site.</summary>
	NotAttempted,
	/// <summary>The package holds the object's rows.</summary>
	Bound,
	/// <summary>The object has no stored rows, and the binding that carried them was removed.</summary>
	Removed,
	/// <summary>The object has no stored rows and no binding.</summary>
	NothingToBind,
	/// <summary>A binding made by hand holds the rows; this call did not update it.</summary>
	LeftToExisting,
	/// <summary>The rows are not in the package, or the package holds the previous ones.</summary>
	Failed,
	/// <summary>The call still runs, or the binding write got no verdict from the site.</summary>
	Unknown
}

/// <summary>
/// The site part and the package part of one set-object-rights call, for a caller that needs them apart from the exit
/// code (MCP): a call whose rights are in place and whose binding failed exits 1 like a call that changed nothing.
/// </summary>
internal sealed class ObjectRightsCallReport {

	/// <summary>Whether the call changed the object's rights on the site.</summary>
	public ObjectRightsSiteChange SiteChange { get; set; }

	/// <summary>What became of the package part.</summary>
	public ObjectRightsPackageOutcome PackageBinding { get; set; }

	/// <summary>
	/// The roles that keep the rows out of the package, a parent before its children; empty when none does, and
	/// <see langword="null"/> when that is not known (not checked, or the check could not read the bindings).
	/// </summary>
	public IReadOnlyList<UnboundRole> UnboundRoles { get; set; }
}
