namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Shared, terse <c>[Description]</c> text for the parameters that repeat across nearly every MCP
/// tool (the connection arguments). These are compile-time <c>const</c> strings so they can be used
/// directly in <c>[Description(...)]</c> attributes.
/// </summary>
/// <remarks>
/// <para>
/// Referencing one constant does NOT shrink the serialized <c>tools/list</c> payload — every tool
/// still emits its own copy of the string. The win comes from the strings being SHORT: the
/// connection-argument prose was previously inlined verbosely on each tool (the <c>uri</c> blurb
/// alone repeated 11×, the credential blurb 36×, the <c>environment-name</c> description ~184×).
/// Centralizing the terse form here keeps them consistent and prevents the verbose forms creeping
/// back in.
/// </para>
/// <para>
/// Full per-command argument contracts (defaults, required flags, enums) are served on demand by
/// <c>get-tool-contract</c>; these descriptions are intentionally minimal.
/// </para>
/// </remarks>
internal static class McpToolDescriptions {
	/// <summary>Terse description for the <c>environment-name</c> connection argument.</summary>
	internal const string EnvironmentName = "Registered clio environment name. Preferred.";

	/// <summary>Description for the <c>allow-packages-only-backup</c> argument of the installing tools.</summary>
	internal const string AllowPackagesOnlyBackup = "When true and Creatio refuses the app-aware backup with "
		+ "ValidateException, as it does for an archive whose packages carry more than one app's descriptor, backs up "
		+ "the packages only and installs; restore-configuration then cannot put those apps' installed-app records "
		+ "back. Without it that refusal fails the call. Set it only when the user accepts that.";

	/// <summary>
	/// The post-write digest sentence of the four process write tools (ENG-103023), so each says the same thing.
	/// </summary>
	internal const string ProcessWriteDigest =
		" Success also returns a digest {summary, changes}: the saved version's mode=summary and what changed - "
		+ "confirm the write from it.";

	/// <summary>
	/// The correlation-id promise, stated identically by every odata-* tool so the three
	/// <c>[Description]</c> attributes cannot drift into three different promises.
	/// </summary>
	internal const string CorrelationIdOnEveryResponse =
		"Every response - success or failure - carries a correlation-id, which matches this call to clio's own log lines. ";

	/// <summary>
	/// The <c>workspace-path</c> argument of the page tools and <c>get-component-info</c>: where the module manifests of
	/// custom mobile components are.
	/// </summary>
	internal const string MobileWorkspacePath =
		"Mobile. Absolute path of the clio workspace whose module manifests declare custom (usr.*) components. "
		+ "Always pass it in a workspace.";

	/// <summary>The <c>confirm-custom-components</c> argument of the page write tools.</summary>
	internal const string ConfirmCustomComponents =
		"Mobile. New custom (usr.*) types to add. Do not pass a type until the user has explicitly agreed to it.";

	/// <summary>Terse description for the <c>uri</c> direct-connection argument.</summary>
	internal const string Uri = "Direct Creatio URL; emergency/bootstrap fallback. Prefer environment-name.";

	/// <summary>Terse description for the <c>login</c> direct-connection argument.</summary>
	internal const string Login = "Direct login paired with uri; fallback only.";

	/// <summary>Terse description for the <c>password</c> direct-connection argument.</summary>
	internal const string Password = "Direct password paired with uri; fallback only.";

	/// <summary>
	/// Terse description for the page <c>resources</c> argument (localizable string key/value pairs).
	/// The full contract — which keys to pass, the no-inline-literals rule, and auto-provided DS-bound
	/// captions — lives in the <c>page-schema-resources</c> guidance.
	/// </summary>
	internal const string PageResources =
		"JSON object string of localizable string key/value pairs the platform does NOT auto-provide " +
		"(custom titles, button captions, validator messages, explicit caption overrides). Omit keys that " +
		"match an existing DS-bound attribute (auto-provided). Inline placeholder/label/caption/title/tooltip " +
		"literals in the body are REJECTED — bind via $Resources.Strings.<Key> and register the key here " +
		"(an unregistered inserted widget/metric title is REJECTED too), except for the rare controls whose " +
		"property does not read a resource (e.g. crt.ImageInput.tooltip, which must stay a literal). " +
		"See get-guidance `page-schema-resources` for the full rule.";

	/// <summary>
	/// Appended to <see cref="PageResources"/> on the two WRITE tools, <c>update-page</c> and
	/// <c>sync-pages</c> — both of their pre-execution gates now consult the keys already persisted on the
	/// schema, so both honour the additive rule (issues #1320, #1464). It must not go on
	/// the shared
	/// constant either: that constant is also served by a resident tool, and the resident tools/list payload
	/// is held under a hard byte budget by
	/// <c>McpFeatureToggleFilterTests.RegisterEnabledPrimitives_ShouldKeepToolsSerializedSizeWithinBudget_WhenCalled</c>.
	/// </summary>
	internal const string PageResourcesAdditive =
		" Adds missing keys and updates supplied en-US values; preserves resource identity, other cultures, " +
		"and omitted keys. A key already stored on the schema stays registered without being re-sent. " +
		"Server save only: preserve local edits, capture the affected workspace package with restore-workspace " +
		"and review metadata/resource XML before push-workspace, which can revert uncaptured changes. " +
		"Follow workspace instructions for linked FSM packages. For other cultures use localize-page.";
}
