using System;
using System.Net.WebSockets;
using System.Threading;
using Clio.Common;
using Clio.Common.Responses;
using Creatio.Client.Dto;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>
/// Compile-time fixture for the stable <see cref="IApplicationClient"/> contract.
/// <see cref="LegacyApplicationClient"/> deliberately implements every member the interface had
/// BEFORE PUT was introduced and nothing more: if PUT is ever made abstract again, this file stops
/// compiling with CS0535 - which is exactly what a downstream implementer would hit, and what the
/// in-tree <c>ApplicationClientLease</c> already hit once.
/// </summary>
[TestFixture]
[Property("Module", "Common")]
[Category("Unit")]
public class LegacyApplicationClientCompatibilityTests {

	[Test]
	[Description("A client written before PUT existed still satisfies IApplicationClient, so adding PUT is not source-breaking")]
	public void LegacyImplementer_ShouldSatisfyTheContract_WithoutImplementingPut() {
		// Act
		IApplicationClient client = new LegacyApplicationClient();

		// Assert
		client.Should().BeAssignableTo<IApplicationClient>(
			because: "the fixture below omits ExecutePutRequest on purpose; had the member stayed "
				+ "abstract, this file would not compile at all");
	}

	[Test]
	[Description("Calling PUT on a client that does not support it fails loudly at the call site instead of silently doing nothing")]
	public void LegacyImplementer_ShouldThrowNotSupported_WhenPutIsCalled() {
		// Arrange
		IApplicationClient client = new LegacyApplicationClient();

		// Act
		Action act = () => client.ExecutePutRequest("/x", "data");

		// Assert
		act.Should().Throw<NotSupportedException>(
			because: "a default that quietly returned null would let a failed write look like a "
				+ "successful one")
			.WithMessage($"*{nameof(LegacyApplicationClient)}*");
	}

	[Test]
	[Description("A client written before the download deadline existed refuses a download with a deadline instead of ignoring it")]
	public void LegacyImplementer_ShouldThrowNotSupported_WhenADownloadWithADeadlineIsCalled() {
		// Arrange
		IApplicationClient client = new LegacyApplicationClient();

		// Act
		Action act = () => client.DownloadFile("/x", "/tmp/file.zip", "[]", 600_000);

		// Assert
		act.Should().Throw<NotSupportedException>(
			because: "a default that fell back to the transport's own deadline would break the bound the caller asked for")
			.WithMessage($"*{nameof(LegacyApplicationClient)}*");
	}

	[Test]
	[Description("The lease that wraps a factory's client passes a download with a deadline on with every argument")]
	public void ApplicationClientLease_ShouldForwardADownloadWithADeadline_WhenCalled() {
		// Arrange
		IApplicationClient wrapped = Substitute.For<IApplicationClient>();
		ApplicationClientLease lease = new(wrapped);

		// Act
		lease.DownloadFile("/x", "/tmp/file.zip", "[]", 600_000);

		// Assert
		wrapped.Received(1).DownloadFile("/x", "/tmp/file.zip", "[]", 600_000);
	}

	[Test]
	[Description("A client written before the non-replayable POST existed still answers it, by forwarding to its own POST with every argument preserved")]
	public void LegacyImplementer_ShouldForwardNonReplayablePostToItsOwnPost_WhenCalled() {
		// Arrange
		LegacyApplicationClient legacy = new();
		IApplicationClient client = legacy;

		// Act
		string result = client.ExecuteNonReplayablePostRequest("/x", "body", 7_000, 3, 5);

		// Assert
		result.Should().Be(LegacyApplicationClient.PostResult,
			because: "the defaulted member must reach the implementer's own POST, not return a silent null");
		legacy.LastPost.Should().Be(("/x", "body", 7_000, 3, 5),
			because: "an implementer with no replay behaviour of its own is already correct with the default body, "
				+ "but only if every argument survives the forward");
	}

	/// <summary>An IApplicationClient frozen at the shape it had before PUT was added.</summary>
	private sealed class LegacyApplicationClient : IApplicationClient {

		internal const string PostResult = "legacy-post";

		/// <summary>Arguments the last POST arrived with, so the forwarding test can compare them.</summary>
		internal (string Url, string Body, int Timeout, int MaxAttempts, int DelaySec) LastPost { get; private set; }

		public event EventHandler<WebSocketState> ConnectionStateChanged;

		public event EventHandler<WsMessage> MessageReceived;

		public string CallConfigurationService(string serviceName, string serviceMethod,
			string requestData, int requestTimeout = 10000) => string.Empty;

		public void DownloadFile(string url, string filePath, string requestData) { }

		public string ExecuteDeleteRequest(string url, string requestData,
			int requestTimeout = Timeout.Infinite, int maxAttempts = 1, int delaySec = 1) => string.Empty;

		public string ExecuteGetRequest(string url, int requestTimeout = Timeout.Infinite,
			int maxAttempts = 1, int delaySec = 1) => string.Empty;

		public string ExecutePostRequest(string url, string requestData,
			int requestTimeout = Timeout.Infinite, int maxAttempts = 1, int delaySec = 1) {
			LastPost = (url, requestData, requestTimeout, maxAttempts, delaySec);
			return PostResult;
		}

		public T ExecutePostRequest<T>(string url, string requestData,
			int requestTimeout = Timeout.Infinite, int maxAttempts = 1, int delaySec = 1)
			where T : BaseResponse, new() => new();

		public string ExecutePatchRequest(string url, string requestData,
			int requestTimeout = Timeout.Infinite, int maxAttempts = 1, int delaySec = 1) => string.Empty;

		public void Listen(CancellationToken cancellationToken) { }

		public void Login() { }

		public string UploadAlmFile(string url, string filePath) => string.Empty;

		public string UploadAlmFileByChunk(string url, string filePath) => string.Empty;

		public string UploadFile(string url, string filePath) => string.Empty;

		// Referenced so the compiler does not warn the events are never raised.
		internal void RaiseForCompilerOnly() {
			ConnectionStateChanged?.Invoke(this, WebSocketState.Open);
			MessageReceived?.Invoke(this, null);
		}
	}

}
