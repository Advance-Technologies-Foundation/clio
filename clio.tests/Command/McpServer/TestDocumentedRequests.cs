using System.Collections.Generic;
using System.Threading;
using Clio.Command.McpServer.Tools;
using NSubstitute;

namespace Clio.Tests.Command.McpServer;

/// <summary>Documented-request catalogs for tests that build <see cref="PageValidateTool"/> by hand.</summary>
internal static class TestDocumentedRequests {

	/// <summary>A catalog with no list: <c>undocumented-platform-api</c> is skipped, as when the registry is offline.</summary>
	internal static IDocumentedRequestCatalog Unavailable() => Returning(new DocumentedRequestList(null, "not loaded in this test"));

	/// <summary>A catalog that documents exactly the given request names.</summary>
	internal static IDocumentedRequestCatalog Of(params string[] names) =>
		Returning(new DocumentedRequestList(new HashSet<string>(names), null));

	private static IDocumentedRequestCatalog Returning(DocumentedRequestList list) {
		IDocumentedRequestCatalog catalog = Substitute.For<IDocumentedRequestCatalog>();
		catalog.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(list);
		catalog.LoadCachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(list);
		return catalog;
	}
}
