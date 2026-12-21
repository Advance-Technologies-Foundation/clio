namespace Clio.Common;

/// <summary>
/// The one remediation text clio shows when a command needs the cliogate package and the target environment has
/// none, or has an older version.
/// </summary>
/// <remarks>
/// An agent reads this text in a refusal or a warning and decides what to do next. It must name
/// <c>install-gate</c>, and it must say that the install restarts the site, so the agent asks the user before
/// installing instead of taking the refusal as permission. The same rule is in the <c>install-gate</c> tool
/// description and in the clio-knowledge <c>core-rules</c> article. Keep one wording here so every gate-dependent
/// command says the same thing.
/// </remarks>
public static class ClioGateInstallHint {

	/// <summary>
	/// What to do when cliogate is missing or too old: install it with <c>install-gate</c> after the user agrees,
	/// because the install restarts the site.
	/// </summary>
	public const string Text =
		"Install or update cliogate with 'clio install-gate -e <environment>' (or the install-gate MCP tool), then retry. "
		+ "The install restarts the site for every connected user, so an agent must ask the user before installing.";

}
