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
	/// Loads the documented request names for a platform version: the request registry of that version (cache, then
	/// CDN) together with the requests the installed request guide names. Never throws for a missing source: the
	/// result then carries no names and the reason the rule is skipped.
	/// </summary>
	/// <param name="platformVersion">A 3-part platform version, or null / empty for the latest registry.</param>
	/// <param name="cancellationToken">Cancels the registry read.</param>
	Task<DocumentedRequestList> LoadAsync(string platformVersion, CancellationToken cancellationToken = default);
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
internal sealed class DocumentedRequestCatalog(IRequestInfoCatalog requestCatalog, IKnowledgeGuidanceSource guidance)
	: IDocumentedRequestCatalog {

	internal const string RequestGuideName = "page-schema-handlers-requests";

	private static readonly Regex RequestName = new(@"crt\.\w+Request\b", RegexOptions.CultureInvariant,
		TimeSpan.FromSeconds(1));

	public async Task<DocumentedRequestList> LoadAsync(string platformVersion, CancellationToken cancellationToken = default) {
		HashSet<string> names = new(StringComparer.Ordinal);
		try {
			RequestCatalogState state = await requestCatalog.LoadAsync(platformVersion, cancellationToken).ConfigureAwait(false);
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
}
