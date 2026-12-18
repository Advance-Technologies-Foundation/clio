using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer.Knowledge;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The <c>crt.*Request</c> names the platform documents, for the <c>undocumented-platform-api</c> lint rule.
/// </summary>
public interface IDocumentedRequestCatalog {

	/// <summary>
	/// Loads the documented request names for a platform version: the request registry of exactly that version, read
	/// from the file cache, together with the requests the installed request guide names. It
	/// never calls the CDN and never uses <c>latest</c> in place of the version, so a lint run never waits on the
	/// network. Never throws for a missing source: the result then carries no names and the reason the rule is
	/// skipped.
	/// </summary>
	/// <param name="platformVersion">A 3-part platform version, or null / empty for the cached <c>latest</c>.</param>
	/// <param name="cancellationToken">Cancels the cache read.</param>
	Task<DocumentedRequestList> LoadCachedAsync(string platformVersion, CancellationToken cancellationToken = default);
}

/// <summary>The lint options of a save path (update-page, update-client-unit-schema).</summary>
internal static class SaveLintOptions {

	/// <summary>
	/// The options a save lints with: the cached documented requests of the platform version the save already
	/// resolved, so <c>undocumented-platform-api</c> warns on save as validate-page does. The default (the rule is
	/// skipped) when the version is unknown (null, or the <c>latest</c> fallback of a failed probe: checking another
	/// version's list would warn on requests the target documents) or its list is not cached. Reads the cache only,
	/// never the network, and never probes the version itself: the advisory rule must not delay a save.
	/// </summary>
	/// <param name="catalog">The documented request catalog; null skips the rule.</param>
	/// <param name="targetVersion">The resolved platform version of the target environment.</param>
	/// <param name="cancellationToken">Cancels the cache read.</param>
	internal static async Task<PageLintOptions> ForTargetAsync(IDocumentedRequestCatalog catalog, string targetVersion,
		CancellationToken cancellationToken = default) {
		if (catalog is null || string.IsNullOrWhiteSpace(targetVersion)
			|| string.Equals(targetVersion.Trim(), ComponentRegistryClient.LatestVersion, StringComparison.OrdinalIgnoreCase)) {
			return PageLintOptions.Default;
		}
		DocumentedRequestList documented =
			await catalog.LoadCachedAsync(targetVersion, cancellationToken).ConfigureAwait(false);
		return documented.Names is null ? PageLintOptions.Default : new PageLintOptions {DocumentedRequests = documented.Names};
	}
}

/// <summary>
/// The documented request names, or the reason there are none. <see cref="Names"/> is null exactly when
/// <see cref="SkipReason"/> is set.
/// </summary>
/// <param name="Names">The documented request names; null when a source was unavailable.</param>
/// <param name="SkipReason">Why the list is unavailable; null when <paramref name="Names"/> is set.</param>
public sealed record DocumentedRequestList(IReadOnlySet<string> Names, string SkipReason);

/// <summary>
/// Joins the cached request registry with the request names of the <c>page-schema-handlers-requests</c> guide. The
/// registry alone lists a dozen requests per version; the guide documents the rest a page author may send.
/// </summary>
internal sealed class DocumentedRequestCatalog(IRequestRegistryClient registryClient, IKnowledgeGuidanceSource guidance)
	: IDocumentedRequestCatalog {

	internal const string RequestGuideName = "page-schema-handlers-requests";

	private static readonly Regex RequestName = new(@"crt\.\w+Request\b", RegexOptions.CultureInvariant,
		TimeSpan.FromSeconds(1));

	public async Task<DocumentedRequestList> LoadCachedAsync(string platformVersion,
		CancellationToken cancellationToken = default) {
		string version = string.IsNullOrWhiteSpace(platformVersion)
			? ComponentRegistryClient.LatestVersion
			: platformVersion.Trim();
		HashSet<string> names = new(StringComparer.Ordinal);
		try {
			RequestCatalogState state = await ReadCachedRegistryAsync(version, cancellationToken).ConfigureAwait(false);
			if (state is null) {
				return new DocumentedRequestList(null, $"the request registry for `{version}` is not in the local cache "
					+ $"(cache it online with `clio component-registry-refresh --version {version}`)");
			}
			// Checking against another version's requests would report requests that version does document.
			if (!string.Equals(state.ResolvedVersion, version, StringComparison.OrdinalIgnoreCase)) {
				return new DocumentedRequestList(null,
					$"the request registry for `{version}` is not available (only `{state.ResolvedVersion}` was found)");
			}
			names.UnionWith(state.Entries.Select(entry => entry.RequestType).Where(type => !string.IsNullOrWhiteSpace(type)));
		} catch (Exception exception) when (exception is not OperationCanceledException) {
			return new DocumentedRequestList(null, $"the request registry is unavailable ({exception.Message})");
		}
		KnowledgeArticleLookup lookup;
		try {
			lookup = guidance.FindByName(RequestGuideName);
		} catch (Exception exception) when (exception is not OperationCanceledException) {
			return new DocumentedRequestList(null, $"the request guide `{RequestGuideName}` is unavailable ({exception.Message})");
		}
		if (lookup.Status != KnowledgeArticleLookupStatus.Active || lookup.Article is null) {
			return new DocumentedRequestList(null,
				$"the request guide `{RequestGuideName}` is not available ({lookup.Status})");
		}
		names.UnionWith(RequestName.Matches(lookup.Article.Text ?? string.Empty).Select(match => match.Value));
		return new DocumentedRequestList(names, null);
	}

	private async Task<RequestCatalogState> ReadCachedRegistryAsync(string version, CancellationToken cancellationToken) {
		ComponentRegistryFetchResult fetch = await registryClient.TryGetCachedAsync(version, cancellationToken)
			.ConfigureAwait(false);
		if (fetch is null) {
			return null;
		}
		using (fetch.Content) {
			return RequestInfoCatalog.LoadFromStream(fetch.Content, fetch.ResolvedVersion, fetch.Source);
		}
	}
}
