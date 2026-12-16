using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Knowledge;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Pins <c>CLIO_KNOWLEDGE_CURATED_API_BASE_URL</c> as a contract with hosts that serve a pinned knowledge
/// bundle from a loopback Releases API: the variable's name, the values it accepts, and the requests clio
/// sends to that base URL.
/// </summary>
/// <remarks>
/// A host that embeds clio's MCP server depends on every assertion here. A change that makes one fail
/// breaks such hosts silently, because clio ignores a value it does not accept and goes to GitHub instead;
/// update the mcp-server docs and call the change out in the release notes.
/// The fixture sets a process-wide variable, so it must not run in parallel with other fixtures.
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
[NonParallelizable]
public sealed class CuratedKnowledgeLocationOverrideContractTests {
	private const string Variable = "CLIO_KNOWLEDGE_CURATED_API_BASE_URL";
	private const string GitHubApiBase = "https://api.github.com/";
	private const string LoopbackBase = "http://127.0.0.1:41234/kb/";
	private const string LatestUrl =
		"http://127.0.0.1:41234/kb/repos/Advance-Technologies-Foundation/clio-knowledge/releases/latest";
	private const string AssetUrl = "http://127.0.0.1:41234/kb/assets/clio-knowledge-bundle.zip";
	private const string PinnedTag = "1.15.317";

	private static readonly byte[] BundleBytes = Encoding.UTF8.GetBytes("pinned-loopback-bundle");

	[Test]
	[Description("Hosts set the variable by this exact name; renaming it makes clio ignore their pin without a warning.")]
	public void LocationOverrideVariable_ShouldKeepItsPublishedName_WhenHostsSetIt() {
		// Act
		string name = CuratedKnowledgeSourceDefaults.LocationOverrideVariable;

		// Assert
		name.Should().Be(Variable,
			because: "a host serving a pinned bundle sets this variable by name");
	}

	[TestCase("http://127.0.0.1:41234/", "http://127.0.0.1:41234/")]
	[TestCase("http://127.0.0.1:41234", "http://127.0.0.1:41234/")]
	[TestCase("https://localhost:8443/", "https://localhost:8443/")]
	[TestCase("http://[::1]:5000/", "http://[::1]:5000/")]
	[TestCase("http://127.0.0.1:41234/kb/", "http://127.0.0.1:41234/kb/")]
	[Description("An absolute loopback http or https URL, with or without a path prefix, becomes the built-in source's API base URL.")]
	public void ResolveLocation_ShouldUseTheOverride_WhenItIsALoopbackHttpUrl(string value, string expected) {
		// Arrange
		using EnvironmentVariableScope scope = new(Variable, value);

		// Act
		string location = CuratedKnowledgeSourceDefaults.ResolveLocation();

		// Assert
		location.Should().Be(expected,
			because: "a host's loopback Releases API is accepted as the built-in source's base URL");
	}

	[TestCase(null)]
	[TestCase("   ")]
	[TestCase("https://example.com/")]
	[TestCase("http://10.0.0.5:8080/")]
	[TestCase("ftp://127.0.0.1/")]
	[TestCase("file:///tmp/kb/")]
	[TestCase("http://user:secret@127.0.0.1:41234/")]
	[TestCase("http://127.0.0.1:41234/?ref=1")]
	[TestCase("http://127.0.0.1:41234/#top")]
	[TestCase("kb/relative")]
	[Description("Any value that is not an absolute loopback http or https URL without user info, query or fragment is ignored, and the built-in source uses GitHub.")]
	public void ResolveLocation_ShouldFallBackToGitHub_WhenTheOverrideIsNotALoopbackHttpUrl(string? value) {
		// Arrange
		using EnvironmentVariableScope scope = new(Variable, value);

		// Act
		string location = CuratedKnowledgeSourceDefaults.ResolveLocation();

		// Assert
		location.Should().Be(GitHubApiBase,
			because: "the variable must never redirect an installation to a foreign host");
	}

	[Test]
	[Description("The override changes only the API base URL: the library, repository and asset stay fixed.")]
	public void CreateConfiguration_ShouldPointOnlyTheApiBaseUrlAtTheOverride_WhenItIsSet() {
		// Arrange
		using EnvironmentVariableScope scope = new(Variable, LoopbackBase);

		// Act
		KnowledgeSourceConfiguration source = CuratedKnowledgeSourceDefaults.CreateConfiguration();

		// Assert
		source.Location.Should().Be(LoopbackBase, because: "the host's base URL replaces api.github.com");
		source.Type.Should().Be(KnowledgeSourceType.GitHubRelease,
			because: "the host serves the same Releases API shape GitHub does");
		source.LibraryId.Should().Be("com.creatio.clio", because: "the library identity is fixed");
		source.RepositoryOwner.Should().Be("Advance-Technologies-Foundation", because: "the owner is fixed");
		source.RepositoryName.Should().Be("clio-knowledge", because: "the repository is fixed");
		source.AssetName.Should().Be("clio-knowledge-bundle.zip", because: "the asset name is fixed");
	}

	[Test]
	[Description("Discovery sends GET releases/latest with the GitHub JSON headers under the loopback base URL, then downloads the declared asset, and needs no release field beyond the documented ones.")]
	public void Retrieve_ShouldSendTheDocumentedRequestsToTheLoopbackBaseUrl_WhenTheOverrideIsSet() {
		// Arrange
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl));
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request());

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Downloaded,
			because: "the documented release fields are all a host has to serve");
		result.ResolvedRevision.Should().Be(PinnedTag, because: "the release tag is the installed revision");
		result.CandidateBytes.Should().Equal(BundleBytes, because: "the host's bytes reach clio unchanged");
		api.Requests.Select(request => request.Url).Should().Equal(
			[LatestUrl, AssetUrl],
			because: "the release metadata and the asset are the only requests a host has to answer");
		RecordedRequest metadata = api.Requests[0];
		metadata.Method.Should().Be("GET", because: "release discovery is a GET");
		metadata.Accept.Should().Equal(["application/vnd.github+json"],
			because: "the metadata request asks for GitHub's JSON media type");
		metadata.ApiVersion.Should().Be("2022-11-28", because: "the request pins the Releases API version");
		metadata.IfNoneMatch.Should().BeNull(because: "a first discovery has no entity tag to send");
		RecordedRequest asset = api.Requests[1];
		asset.Method.Should().Be("GET", because: "the asset download is a GET");
		asset.Accept.Should().Equal(["application/octet-stream"],
			because: "the asset request asks for the raw archive bytes");
		asset.ApiVersion.Should().Be("2022-11-28", because: "the asset request pins the same API version");
	}

	[Test]
	[Description("Repairing an installed revision asks the loopback base URL for releases/tags/<tag>, not for the latest release.")]
	public void Retrieve_ShouldAskTheTagEndpoint_WhenRepairingAnInstalledRevision() {
		// Arrange
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl));
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request(exactRevision: PinnedTag));

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Downloaded,
			because: "a host serving the pinned tag lets clio repair that revision");
		api.Requests.Select(request => request.Url).Should().Equal(
			[
				"http://127.0.0.1:41234/kb/repos/Advance-Technologies-Foundation/clio-knowledge/releases/tags/1.15.317",
				AssetUrl
			],
			because: "a repair addresses the recorded tag under the same base URL");
	}

	[Test]
	[Description("The quoted ETag the loopback base URL answers with becomes the fingerprint an update sends back if it asks for the latest release again.")]
	public void Retrieve_ShouldKeepTheEntityTag_WhenTheLoopbackBaseUrlAnswersWithOne() {
		// Arrange
		const string entityTag = "\"pinned-1.15.317\"";
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl)) { EntityTag = entityTag };
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request());

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Downloaded,
			because: "a first discovery downloads the pinned release");
		result.CatalogFingerprint.Should().Be(entityTag,
			because: "a repeated releases/latest request within the same update sends it as If-None-Match");
	}

	[Test]
	[Description("When an update asks for the latest release again, its entity tag goes as If-None-Match, and a 304 from the loopback base URL downloads nothing.")]
	public void Retrieve_ShouldSendTheEntityTagAndDownloadNothing_WhenTheLoopbackBaseUrlAnswersNotModified() {
		// Arrange
		const string entityTag = "\"pinned-1.15.317\"";
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl)) { EntityTag = entityTag };
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request(catalogFingerprint: entityTag));

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.NoCandidate,
			because: "304 Not Modified means the pinned release has not changed");
		api.Requests.Should().ContainSingle(because: "nothing is downloaded after a 304")
			.Which.IfNoneMatch.Should().Be(entityTag,
				because: "the entity tag lets the host answer that its pinned release has not changed");
	}

	[TestCase("https://api.github.com/repos/Advance-Technologies-Foundation/clio-knowledge/releases/assets/9001")]
	[TestCase("http://127.0.0.1:41235/kb/assets/clio-knowledge-bundle.zip")]
	[TestCase("https://127.0.0.1:41234/kb/assets/clio-knowledge-bundle.zip")]
	[Description("With a loopback base URL the asset must be on a loopback URL with the same scheme and port; any other asset URL fails the retrieval without being requested.")]
	public void Retrieve_ShouldRefuseTheAsset_WhenItIsNotOnTheLoopbackSchemeAndPort(string assetUrl) {
		// Arrange
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(assetUrl));
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request());

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Failed,
			because: "a loopback release may not send clio to another scheme, port or host");
		result.Diagnostic.Should().Contain("release asset download URL",
			because: "the asset URL, not any other part of the release, is what was refused");
		api.Requests.Select(request => request.Url).Should().Equal([LatestUrl],
			because: "the refused asset URL is never requested");
	}

	[Test]
	[Description("An asset redirect that stays on the loopback scheme and port is followed.")]
	public void Retrieve_ShouldFollowTheAssetRedirect_WhenItStaysOnTheLoopbackSchemeAndPort() {
		// Arrange
		const string redirectTarget = "http://127.0.0.1:41234/kb/download/clio-knowledge-bundle.zip";
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl)) { AssetRedirect = redirectTarget };
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request());

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Downloaded,
			because: "a host may redirect the asset within its own loopback server");
		api.Requests.Select(request => request.Url).Should().Equal([LatestUrl, AssetUrl, redirectTarget],
			because: "the redirect target is requested after the declared asset URL");
	}

	[TestCase("https://objects.githubusercontent.com/download/clio-knowledge-bundle.zip")]
	[TestCase("http://127.0.0.1:41235/kb/download/clio-knowledge-bundle.zip")]
	[TestCase("https://127.0.0.1:41234/kb/download/clio-knowledge-bundle.zip")]
	[Description("An asset redirect that leaves the loopback scheme and port fails the retrieval without being followed, even to a GitHub download host.")]
	public void Retrieve_ShouldRefuseTheAssetRedirect_WhenItLeavesTheLoopbackSchemeAndPort(string redirectTarget) {
		// Arrange
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl)) { AssetRedirect = redirectTarget };
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request());

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Failed,
			because: "a loopback server may never send clio to another scheme, port or host");
		result.Diagnostic.Should().Contain("redirect targeted a host or scheme that is not allowed",
			because: "the redirect target, not the redirect limit or the release, is what was refused");
		api.Requests.Select(request => request.Url).Should().Equal([LatestUrl, AssetUrl],
			because: "the refused redirect target is never requested");
	}

	[Test]
	[Description("An mcp-server or mcp-http start with the variable set saves the loopback base URL over a saved GitHub location.")]
	public void Prepare_ShouldSaveTheLoopbackBaseUrl_WhenTheVariableIsSetAndGitHubIsSaved() {
		// Arrange
		ISettingsRepository settings = SettingsWith(SourceResolvedWith(null));
		ICuratedKnowledgeBootstrapService service = BootstrapService(settings);
		using EnvironmentVariableScope scope = new(Variable, LoopbackBase);

		// Act
		service.Prepare();

		// Assert
		settings.Received(1).EnsureKnowledgeSource(
			CuratedKnowledgeSourceDefaults.Alias,
			Arg.Is<KnowledgeSourceConfiguration>(source => source.Location == LoopbackBase));
	}

	[Test]
	[Description("An mcp-server or mcp-http start without the variable on the same clio home points the saved source back at GitHub; this is why a host needs its own CLIO_HOME.")]
	public void Prepare_ShouldSaveGitHub_WhenTheVariableIsUnsetAndALoopbackBaseUrlIsSaved() {
		// Arrange
		ISettingsRepository settings = SettingsWith(SourceResolvedWith(LoopbackBase));
		ICuratedKnowledgeBootstrapService service = BootstrapService(settings);
		using EnvironmentVariableScope scope = new(Variable, null);

		// Act
		service.Prepare();

		// Assert
		settings.Received(1).EnsureKnowledgeSource(
			CuratedKnowledgeSourceDefaults.Alias,
			Arg.Is<KnowledgeSourceConfiguration>(source => source.Location == GitHubApiBase));
	}

	[Test]
	[Description("A path prefix given without a trailing slash is kept: the release request still goes under /kb/.")]
	public void Retrieve_ShouldKeepThePathPrefix_WhenTheBaseUrlHasNoTrailingSlash() {
		// Arrange
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl));
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request(baseUrl: "http://127.0.0.1:41234/kb"));

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Downloaded,
			because: "a host may set the prefix with or without the trailing slash");
		api.Requests[0].Url.Should().Be(LatestUrl, because: "the prefix is not dropped from the release request");
	}

	[Test]
	[Description("A repair asks for its exact tag and never sends If-None-Match, even when the update holds an entity tag.")]
	public void Retrieve_ShouldSendNoEntityTag_WhenRepairingAnInstalledRevision() {
		// Arrange
		const string entityTag = "\"pinned-1.15.317\"";
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(AssetUrl)) { EntityTag = entityTag };
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request(catalogFingerprint: entityTag,
			exactRevision: PinnedTag));

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Downloaded,
			because: "a 304 would leave the damaged revision unrepaired");
		api.Requests[0].IfNoneMatch.Should().BeNull(because: "a repair's tag request is never conditional");
	}

	[Test]
	[Description("Any loopback host is accepted for the asset: with a 127.0.0.1 base, a localhost asset on the same scheme and port is downloaded.")]
	public void Retrieve_ShouldAcceptTheAsset_WhenItIsOnAnotherLoopbackHostWithTheSameSchemeAndPort() {
		// Arrange
		const string localhostAsset = "http://localhost:41234/kb/assets/clio-knowledge-bundle.zip";
		using LoopbackReleasesApi api = new(CreateMinimalReleaseJson(localhostAsset)) { ServedAsset = localhostAsset };
		KnowledgeGitHubReleaseTransport transport = api.Transport();

		// Act
		KnowledgeTransportResult result = transport.Retrieve(Request());

		// Assert
		result.Status.Should().Be(KnowledgeTransportStatus.Downloaded,
			because: "127.0.0.1 and localhost are the same loopback server to a host");
		api.Requests.Select(request => request.Url).Should().Equal([LatestUrl, localhostAsset],
			because: "the asset is requested where the release declares it");
	}

	[Test]
	[Description("A curated Git override saved in the clio home wins over the variable: a start with the variable set leaves it untouched.")]
	public void Prepare_ShouldKeepTheSavedGitOverride_WhenTheVariableIsSet() {
		// Arrange
		ISettingsRepository settings = SettingsWith(new KnowledgeSourceConfiguration {
			LibraryId = CuratedKnowledgeSourceDefaults.LibraryId,
			Type = KnowledgeSourceType.Git,
			Location = CuratedKnowledgeSourceDefaults.GitRepositoryLocation,
			Priority = CuratedKnowledgeSourceDefaults.Priority,
			Participation = KnowledgeSourceParticipation.Authoritative
		});
		ICuratedKnowledgeBootstrapService service = BootstrapService(settings);
		using EnvironmentVariableScope scope = new(Variable, LoopbackBase);

		// Act
		CuratedKnowledgeBootstrapResult result = service.Prepare();

		// Assert
		result.Success.Should().BeTrue(because: "a saved Git override is a valid configuration, not a failure");
		settings.DidNotReceive().EnsureKnowledgeSource(Arg.Any<string>(), Arg.Any<KnowledgeSourceConfiguration>());
	}

	private static KnowledgeSourceConfiguration SourceResolvedWith(string? variableValue) {
		using EnvironmentVariableScope scope = new(Variable, variableValue);
		return CuratedKnowledgeSourceDefaults.CreateConfiguration();
	}

	private static ISettingsRepository SettingsWith(KnowledgeSourceConfiguration saved) {
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.GetKnowledgeConfiguration().Returns(new KnowledgeConfiguration {
			Sources = new Dictionary<string, KnowledgeSourceConfiguration>(StringComparer.OrdinalIgnoreCase) {
				[CuratedKnowledgeSourceDefaults.Alias] = saved
			}
		});
		settings.EnsureKnowledgeSource(Arg.Any<string>(), Arg.Any<KnowledgeSourceConfiguration>())
			.Returns(call => call.ArgAt<KnowledgeSourceConfiguration>(1));
		return settings;
	}

	private static ICuratedKnowledgeBootstrapService BootstrapService(ISettingsRepository settings) =>
		new CuratedKnowledgeBootstrapService(
			settings,
			Substitute.For<IKnowledgeSourceInstallationStore>(),
			Substitute.For<IKnowledgeSourceManagementService>(),
			TimeProvider.System);

	private static KnowledgeTransportRequest Request(string? catalogFingerprint = null, string? exactRevision = null,
		string baseUrl = LoopbackBase) {
		using EnvironmentVariableScope scope = new(Variable, baseUrl);
		return new KnowledgeTransportRequest(
			"creatio-curated",
			CuratedKnowledgeSourceDefaults.CreateConfiguration(),
			new HashSet<string>(StringComparer.Ordinal),
			ActiveRevision: null,
			HighestObservedRevision: null,
			FallbackCeilingRevision: null,
			catalogFingerprint,
			StagingDirectory: string.Empty,
			ExactRevision: exactRevision);
	}

	// Only the fields the transport reads; a host need not serve anything else.
	private static string CreateMinimalReleaseJson(string assetUrl) => $$"""
		{
		  "tag_name": "{{PinnedTag}}",
		  "draft": false,
		  "prerelease": false,
		  "immutable": true,
		  "assets": [
		    {
		      "name": "clio-knowledge-bundle.zip",
		      "state": "uploaded",
		      "content_type": "application/zip",
		      "size": {{BundleBytes.Length}},
		      "digest": "sha256:{{Convert.ToHexString(SHA256.HashData(BundleBytes)).ToLowerInvariant()}}",
		      "url": "{{assetUrl}}"
		    }
		  ]
		}
		""";

	private sealed record RecordedRequest(
		string Method,
		string Url,
		IReadOnlyList<string> Accept,
		string? ApiVersion,
		string? IfNoneMatch);

	/// <summary>
	/// A host's loopback Releases API: one pinned release document and its asset, recording every request
	/// clio sends with the headers the contract names.
	/// </summary>
	private sealed class LoopbackReleasesApi : HttpMessageHandler {
		private readonly string _releaseJson;
		private readonly List<RecordedRequest> _requests = [];
		private readonly HttpClient _client;

		internal LoopbackReleasesApi(string releaseJson) {
			_releaseJson = releaseJson;
			_client = new HttpClient(this, disposeHandler: false);
		}

		internal string? EntityTag { get; init; }

		internal string? AssetRedirect { get; init; }

		internal string ServedAsset { get; init; } = AssetUrl;

		internal IReadOnlyList<RecordedRequest> Requests {
			get {
				lock (_requests) {
					return _requests.ToArray();
				}
			}
		}

		internal KnowledgeGitHubReleaseTransport Transport() {
			IHttpClientFactory factory = Substitute.For<IHttpClientFactory>();
			factory.CreateClient(KnowledgeGitHubReleaseTransport.HttpClientName).Returns(_client);
			return new KnowledgeGitHubReleaseTransport(factory,
				new KnowledgeGitHubReleaseOptions(TransportDeadlineMilliseconds: 5_000));
		}

		protected override void Dispose(bool disposing) {
			if (disposing) {
				_client.Dispose();
			}
			base.Dispose(disposing);
		}

		// The transport sends synchronously, and the base Send throws NotSupportedException.
		protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
			SendAsync(request, cancellationToken).GetAwaiter().GetResult();

		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken) {
			string url = request.RequestUri!.AbsoluteUri;
			string? ifNoneMatch = request.Headers.TryGetValues("If-None-Match", out IEnumerable<string>? tags)
				? tags.Single()
				: null;
			lock (_requests) {
				_requests.Add(new RecordedRequest(
					request.Method.Method,
					url,
					request.Headers.Accept.Select(value => value.MediaType ?? string.Empty).ToArray(),
					request.Headers.TryGetValues("X-GitHub-Api-Version", out IEnumerable<string>? versions)
						? versions.Single()
						: null,
					ifNoneMatch));
			}
			if (url == AssetUrl && AssetRedirect is not null) {
				HttpResponseMessage redirect = new(HttpStatusCode.Found);
				redirect.Headers.Location = new Uri(AssetRedirect, UriKind.Absolute);
				return Task.FromResult(redirect);
			}
			if (url == ServedAsset || url == AssetRedirect) {
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
					Content = new ByteArrayContent(BundleBytes)
				});
			}
			if (!url.Contains("/releases/", StringComparison.Ordinal)) {
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			}
			if (EntityTag is not null && ifNoneMatch == EntityTag) {
				HttpResponseMessage notModified = new(HttpStatusCode.NotModified);
				notModified.Headers.TryAddWithoutValidation("ETag", EntityTag);
				return Task.FromResult(notModified);
			}
			HttpResponseMessage release = new(HttpStatusCode.OK) {
				Content = new StringContent(_releaseJson, Encoding.UTF8, "application/json")
			};
			if (EntityTag is not null) {
				release.Headers.TryAddWithoutValidation("ETag", EntityTag);
			}
			return Task.FromResult(release);
		}
	}
}
