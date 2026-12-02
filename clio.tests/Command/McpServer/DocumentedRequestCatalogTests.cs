using System;
using System.Collections.Generic;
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
/// The documented request list behind <c>undocumented-platform-api</c> (ENG-108577, D3): the request registry of the
/// platform version joined with the requests the <c>page-schema-handlers-requests</c> guide names, or a skip reason
/// when either source is missing.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class DocumentedRequestCatalogTests {

	private IRequestInfoCatalog _registry;
	private IKnowledgeGuidanceSource _guidance;
	private DocumentedRequestCatalog _sut;

	[SetUp]
	public void SetUp() {
		_registry = Substitute.For<IRequestInfoCatalog>();
		_guidance = Substitute.For<IKnowledgeGuidanceSource>();
		_sut = new DocumentedRequestCatalog(_registry, _guidance);
	}

	private void Registry(params string[] requestTypes) =>
		_registry.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new RequestCatalogState(
			requestTypes.Select(type => new RequestRegistryEntry {RequestType = type}).ToList(),
			new Dictionary<string, RequestRegistryEntry>(), "8.3.0", ComponentRegistrySource.FileCache));

	private void Guide(string text, KnowledgeArticleLookupStatus status = KnowledgeArticleLookupStatus.Active) =>
		_guidance.FindByName(DocumentedRequestCatalog.RequestGuideName).Returns(new KnowledgeArticleLookup(status,
			text is null ? null : new KnowledgeArticle(DocumentedRequestCatalog.RequestGuideName, "docs://guide", text),
			1));

	[Test]
	[Description("The list is the registry's request types joined with the crt.*Request names the guide text contains")]
	public async Task LoadAsync_ShouldJoinRegistryAndGuideNames() {
		// Arrange
		Registry("crt.ClosePageRequest", " ", "");
		Guide("Send `crt.OpenPageRequest` or crt.SaveRecordRequest; crt.OpenPageRequestHandler is a class, not a request.");

		// Act
		DocumentedRequestList list = await _sut.LoadAsync("8.3.0");

		// Assert
		list.SkipReason.Should().BeNull(because: "both sources were available");
		list.Names.Should().BeEquivalentTo(["crt.ClosePageRequest", "crt.OpenPageRequest", "crt.SaveRecordRequest"],
			because: "blank registry types are dropped and a name that only starts like a request is not one");
	}

	[Test]
	[Description("The platform version is passed to the registry as given")]
	public async Task LoadAsync_ShouldReadTheRegistryOfTheGivenVersion() {
		// Arrange
		Registry("crt.ClosePageRequest");
		Guide("crt.OpenPageRequest");

		// Act
		await _sut.LoadAsync("8.2.1");

		// Assert
		await _registry.Received(1).LoadAsync("8.2.1", Arg.Any<CancellationToken>());
	}

	[Test]
	[Description("A registry that cannot be read gives no list and the reason, so the rule is skipped instead of failing")]
	public async Task LoadAsync_ShouldSkip_WhenRegistryThrows() {
		// Arrange
		_registry.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("offline"));
		Guide("crt.OpenPageRequest");

		// Act
		DocumentedRequestList list = await _sut.LoadAsync(null);

		// Assert
		list.Names.Should().BeNull(because: "half a list would report documented requests as undocumented");
		list.SkipReason.Should().Contain("request registry").And.Contain("offline",
			because: "the skip reason says which source failed and why");
	}

	[Test]
	[Description("A guide lookup that throws gives no list and the reason")]
	public async Task LoadAsync_ShouldSkip_WhenGuideLookupThrows() {
		// Arrange
		Registry("crt.ClosePageRequest");
		_guidance.FindByName(Arg.Any<string>()).Throws(new InvalidOperationException("bundle corrupt"));

		// Act
		DocumentedRequestList list = await _sut.LoadAsync("8.3.0");

		// Assert
		list.Names.Should().BeNull(because: "the registry alone lists only a dozen requests per version");
		list.SkipReason.Should().Contain(DocumentedRequestCatalog.RequestGuideName).And.Contain("bundle corrupt",
			because: "the skip reason names the guide and the error");
	}

	[TestCase("NotFound", "crt.OpenPageRequest")]
	[TestCase("Unavailable", "crt.OpenPageRequest")]
	[TestCase("Active", null)]
	[Description("A guide that is not active, or has no article, gives no list and the lookup status as the reason")]
	public async Task LoadAsync_ShouldSkip_WhenGuideIsNotAvailable(string statusName, string text) {
		// Arrange
		KnowledgeArticleLookupStatus status = Enum.Parse<KnowledgeArticleLookupStatus>(statusName);
		Registry("crt.ClosePageRequest");
		Guide(text, status);

		// Act
		DocumentedRequestList list = await _sut.LoadAsync("8.3.0");

		// Assert
		list.Names.Should().BeNull(because: "without the guide the list is incomplete");
		list.SkipReason.Should().Contain(status.ToString(), because: "the reason carries the lookup status");
	}

	[Test]
	[Description("Cancelling the registry read cancels the load instead of turning into a skip reason")]
	public async Task LoadAsync_ShouldPropagateCancellation() {
		// Arrange
		_registry.LoadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new OperationCanceledException());

		// Act
		Func<Task> act = () => _sut.LoadAsync("8.3.0");

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>(because: "a cancelled call is not an unavailable source");
	}
}
