namespace Clio.Common.Skills;

/// <summary>
/// Copies the toolkit plugin runtime surface into Cursor's local plugins directory.
/// </summary>
public interface ICursorPluginRuntimeInstaller {
	/// <summary>
	/// Replaces <paramref name="targetPluginDir"/> with the paths listed in the source's
	/// <c>.release-manifest.json</c> <c>plugin_runtime</c> array.
	/// </summary>
	/// <remarks>
	/// <para>
	/// An installed path is the source path of the same name when it exists (a missing one is skipped), with
	/// every <c>sources</c> entry mapped under it laid over it, the shorter installed path first. An overlay
	/// merges into what is already there, so a <c>sources</c> key equal to its installed path is laid over the
	/// source path of the same name, as in the toolkit's <c>build_plugin.assemble_paths</c>.
	/// </para>
	/// <para>
	/// Compiled Python (<c>*.pyc</c>), <c>__pycache__</c> and <c>node_modules</c> are skipped at every depth,
	/// and symbolic links are never followed.
	/// </para>
	/// <para>
	/// The whole manifest is checked before <paramref name="targetPluginDir"/> is touched. A path that is not
	/// relative or resolves outside its root, a mapped path kept beside its source, or a mapped source that
	/// does not exist is refused, and the previous install stays as it was.
	/// </para>
	/// </remarks>
	/// <param name="sourceRoot">Resolved toolkit checkout/extract root.</param>
	/// <param name="targetPluginDir">Destination plugin directory under Cursor; removed and rebuilt.</param>
	/// <exception cref="System.InvalidOperationException">
	/// The release manifest is missing or malformed, or one of its paths is refused.
	/// </exception>
	void Install(string sourceRoot, string targetPluginDir);
}
