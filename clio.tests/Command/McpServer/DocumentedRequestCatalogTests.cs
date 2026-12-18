using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command.McpServer.Knowledge;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The documented request list behind <c>undocumented-platform-api</c> (ENG-108577, D3): the cached request registry of
/// the platform version joined with the requests the <c>page-schema-handlers-requests</c> guide names, or a skip reason
/// when either source is missing.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class DocumentedRequestCatalogTests {

	private IRequestRegistryClient _registryClient;
	private IKnowledgeGuidanceSource _guidance;
	private DocumentedRequestCatalog _sut;

	[SetUp]
	public void SetUp() {
		_registryClient = Substitute.For<IRequestRegistryClient>();
		_guidance = Substitute.For<IKnowledgeGuidanceSource>();
		_sut = new DocumentedRequestCatalog(_registryClient, _guidance);
	}

	// The cache answers for any version with `resolvedVersion`, or with the version it was asked for when that is null.
	private void Cached(string resolvedVersion, params string[] requestTypes) {
		string requests = string.Join(", ", requestTypes.Select(type => $"{{ \"requestType\": \"{type}\" }}"));
		_registryClient.TryGetCachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
			new ComponentRegistryFetchResult(
				new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(
					$"{{ \"requests\": [ {requests} ], \"references\": {{}} }}")),
				resolvedVersion ?? call.ArgAt<string>(0), ComponentRegistrySource.FileCache));
	}

	private void Guide(string text, KnowledgeArticleLookupStatus status = KnowledgeArticleLookupStatus.Active) =>
		_guidance.FindByName(DocumentedRequestCatalog.RequestGuideName).Returns(new KnowledgeArticleLookup(status,
			text is null ? null : new KnowledgeArticle(DocumentedRequestCatalog.RequestGuideName, "docs://guide", text),
			1));

	[Test]
	[Description("The list is the cached registry's request types joined with the crt.*Request names the guide text contains")]
	public async Task LoadCachedAsync_ShouldJoinRegistryAndGuideNames() {
		// Arrange
		Cached(null, "crt.ClosePageRequest", " ", "");
		Guide("Send `crt.OpenPageRequest` or crt.SaveRecordRequest; crt.OpenPageRequestHandler is a class, not a request.");

		// Act
		DocumentedRequestList list = await _sut.LoadCachedAsync("8.3.0");

		// Assert
		list.SkipReason.Should().BeNull(because: "both sources were available");
		list.Names.Should().BeEquivalentTo(["crt.ClosePageRequest", "crt.OpenPageRequest", "crt.SaveRecordRequest"],
			because: "blank registry types are dropped and a name that only starts like a request is not one");
	}

	[TestCase(" 8.2.1 ", "8.2.1")]
	[TestCase(null, "latest")]
	[Description("The cache is read for the given version, trimmed, or for latest when no version is given")]
	public async Task LoadCachedAsync_ShouldReadTheCacheOfTheGivenVersion(string platformVersion, string expected) {
		// Arrange
		Cached(null, "crt.ClosePageRequest");
		Guide("crt.OpenPageRequest");

		// Act
		await _sut.LoadCachedAsync(platformVersion);

		// Assert
		await _registryClient.Received(1).TryGetCachedAsync(expected, Arg.Any<CancellationToken>());
	}

	[Test]
	[Description("A version that is not cached gives no list and says how to cache it, instead of reaching the network")]
	public async Task LoadCachedAsync_ShouldSkip_WhenTheVersionIsNotCached() {
		// Arrange
		_registryClient.TryGetCachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
			.Returns((ComponentRegistryFetchResult)null);
		Guide("crt.OpenPageRequest");

		// Act
		DocumentedRequestList list = await _sut.LoadCachedAsync("8.2.1");

		// Assert
		list.Names.Should().BeNull(because: "an uncached version cannot be checked without the network");
		list.SkipReason.Should().Contain("component-registry-refresh --version 8.2.1",
			because: "the reason tells the caller how to cache the version");
		await _registryClient.DidNotReceive().GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
	}

	[Test]
	[Description("A cached file of another version gives no list, so another version's requests are never used")]
	public async Task LoadCachedAsync_ShouldSkip_WhenTheCacheHoldsAnotherVersion() {
		// Arrange
		Cached("latest", "crt.ClosePageRequest");
		Guide("crt.OpenPageRequest");

		// Act
		DocumentedRequestList list = await _sut.LoadCachedAsync("8.2.1");

		// Assert
		list.Names.Should().BeNull(because: "latest's request list is not the list of 8.2.1");
		list.SkipReason.Should().Contain("8.2.1").And.Contain("latest", because: "the reason names both versions");
	}

	[Test]
	[Description("A cache that cannot be read gives no list and the reason, so the rule is skipped instead of failing")]
	public async Task LoadCachedAsync_ShouldSkip_WhenTheCacheThrows() {
		// Arrange
		_registryClient.TryGetCachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
			.ThrowsAsync(new InvalidOperationException("corrupt"));
		Guide("crt.OpenPageRequest");

		// Act
		DocumentedRequestList list = await _sut.LoadCachedAsync(null);

		// Assert
		list.Names.Should().BeNull(because: "half a list would report documented requests as undocumented");
		list.SkipReason.Should().Contain("request registry").And.Contain("corrupt",
			because: "the skip reason says which source failed and why");
	}

	[Test]
	[Description("A guide lookup that throws gives no list and the reason")]
	public async Task LoadCachedAsync_ShouldSkip_WhenGuideLookupThrows() {
		// Arrange
		Cached(null, "crt.ClosePageRequest");
		_guidance.FindByName(Arg.Any<string>()).Throws(new InvalidOperationException("bundle corrupt"));

		// Act
		DocumentedRequestList list = await _sut.LoadCachedAsync("8.3.0");

		// Assert
		list.Names.Should().BeNull(because: "the registry alone lists only a dozen requests per version");
		list.SkipReason.Should().Contain(DocumentedRequestCatalog.RequestGuideName).And.Contain("bundle corrupt",
			because: "the skip reason names the guide and the error");
	}

	[TestCase("NotFound", "crt.OpenPageRequest")]
	[TestCase("Unavailable", "crt.OpenPageRequest")]
	[TestCase("Active", null)]
	[Description("A guide that is not active, or has no article, gives no list and the lookup status as the reason")]
	public async Task LoadCachedAsync_ShouldSkip_WhenGuideIsNotAvailable(string statusName, string text) {
		// Arrange
		KnowledgeArticleLookupStatus status = Enum.Parse<KnowledgeArticleLookupStatus>(statusName);
		Cached(null, "crt.ClosePageRequest");
		Guide(text, status);

		// Act
		DocumentedRequestList list = await _sut.LoadCachedAsync("8.3.0");

		// Assert
		list.Names.Should().BeNull(because: "without the guide the list is incomplete");
		list.SkipReason.Should().Contain(status.ToString(), because: "the reason carries the lookup status");
	}

	[Test]
	[Description("Cancelling the cache read cancels the load instead of turning into a skip reason")]
	public async Task LoadCachedAsync_ShouldPropagateCancellation() {
		// Arrange
		_registryClient.TryGetCachedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
			.ThrowsAsync(new OperationCanceledException());

		// Act
		Func<Task> act = () => _sut.LoadCachedAsync("8.3.0");

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>(because: "a cancelled call is not an unavailable source");
	}
}
