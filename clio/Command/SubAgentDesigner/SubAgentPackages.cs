using System;
using Clio.Common;

using static Clio.Command.SubAgentDesigner.SubAgentDesignSchema;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// The package rules the Sub-agent tools share: reading the <c>Maintainer</c> system setting without failing the
/// whole call, and naming a package this environment cannot change, which can be Creatio's or another vendor's.
/// </summary>
internal static class SubAgentPackages {

	/// <summary>
	/// What to do when the package check cannot run. The cause may be a permission refusal (a user who may not read
	/// system settings) or a transport failure, and the refusal text is localized, so the advice names both.
	/// </summary>
	internal const string UncheckedAdvice = "If that is a permission refusal, run it as a system administrator, or as a "
		+ "user who may read system settings and has 'Manage solution' (CanManageSolution); otherwise repeat the call";

	/// <summary>
	/// Reads the <c>Maintainer</c> system setting. A user without administrator rights usually may not read it, so a
	/// failure is returned rather than thrown: a read of a Sub-agent goes on without it, a change is refused with it.
	/// An <see cref="OperationCanceledException"/> is an HTTP timeout here, a failure like any other.
	/// </summary>
	/// <param name="editability">The editability check that reads the setting.</param>
	/// <param name="requestOptions">The timeout and deadline of the read; <see langword="null"/> sets no limit.</param>
	/// <returns>The setting, or the failure that stopped the read.</returns>
	internal static (string Maintainer, string Failure) TryReadSystemMaintainer(
		this IPackageEditabilityCheck editability, CreatioRequestOptions requestOptions = null) {
		try {
			return (editability.ReadSystemMaintainer(requestOptions), null);
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			return (null, $"the Maintainer system setting could not be read ({Message(exception)})");
		}
	}

	/// <summary>The refusal of a change whose package check could not run, before anything is saved.</summary>
	/// <param name="what">What could not be checked, e.g. "whether package 'Custom' can receive the Sub-agent".</param>
	/// <param name="failure">The failure <see cref="TryReadSystemMaintainer"/> returned.</param>
	internal static string Unchecked(string what, string failure) =>
		$"Cannot check {what}: {failure}. {UncheckedAdvice}. Nothing was saved.";

	/// <summary>
	/// Names a package this environment cannot change, with its maintainer, so a package of another vendor is not
	/// called Creatio's.
	/// </summary>
	/// <param name="name">The package name.</param>
	/// <param name="maintainer">The package's <c>SysPackage.Maintainer</c>; may be blank.</param>
	internal static string ReadOnlyPackage(string name, string maintainer) =>
		string.IsNullOrWhiteSpace(maintainer)
			? $"the read-only package '{name}'"
			: $"the read-only package '{name}' (maintainer '{maintainer}')";
}
