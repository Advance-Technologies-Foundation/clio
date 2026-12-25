using System;
using System.Collections.Generic;
using ATF.Repository.Mock;
using Clio.Command.ProcessModel;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public sealed class ProcessEnabledServiceTests {

	private const string Code = "UsrOrderApproval";
	private const string EnableUrl = "https://site/EnableProcess";
	private const string DisableUrl = "https://site/DisableProcess";
	private static readonly Guid SchemaId = Guid.Parse("11111111-1111-4111-8111-111111111111");
	private static readonly Guid SchemaUId = Guid.Parse("22222222-2222-4222-8222-222222222222");

	private IApplicationClient _client;
	private Dictionary<string, object> _row;
	private List<Dictionary<string, object>> _rows;
	private ProcessEnabledService _sut;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(ServiceUrlBuilder.KnownRoute.EnableProcess).Returns(EnableUrl);
		urls.Build(ServiceUrlBuilder.KnownRoute.DisableProcess).Returns(DisableUrl);
		_row = new Dictionary<string, object> {
			["Id"] = SchemaUId, ["UId"] = SchemaUId, ["Name"] = Code, ["SysSchemaId"] = SchemaId, ["Enabled"] = true
		};
		_rows = [_row];
		DataProviderMock provider = new();
		provider.MockItems("VwProcessLib").Returns(_rows);
		_sut = new ProcessEnabledService(provider, _client, urls);
	}

	[TestCase(true, DisableUrl)]
	[TestCase(false, EnableUrl)]
	[Description("The opposite state is requested with the schema record Id in the query string, and the read-back confirms it.")]
	public void SetEnabled_ShouldSendTheOperationOnce_WhenTheStateDiffers(bool initial, string expectedUrl) {
		// Arrange
		_row["Enabled"] = initial;
		Answer("""{"success":true,"errorInfo":null}""", stateAfter: !initial);

		// Act
		ProcessEnabledResult result = _sut.SetEnabled(new ProcessIdentity($" {Code} ", null, null), !initial);

		// Assert
		result.Should().Be(new ProcessEnabledResult(Code, SchemaUId, true),
			because: "the environment reports the requested state after the write");
		_client.ReceivedCalls().Should().ContainSingle(because: "the operation is sent exactly once");
		_client.Received(1).ExecuteNonReplayablePostRequest($"{expectedUrl}?sysSchemaId={SchemaId}", string.Empty,
			ProcessEnabledService.RequestTimeoutMs);
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A process that is already in the requested state is reported unchanged and nothing is sent.")]
	public void SetEnabled_ShouldSendNothing_WhenTheStateAlreadyMatches(bool state) {
		// Arrange
		_row["Enabled"] = state;

		// Act
		ProcessEnabledResult result = _sut.SetEnabled(new ProcessIdentity(null, SchemaUId.ToString(), null), state);

		// Assert
		result.Changed.Should().BeFalse(because: "a repeated enable would register the timer jobs again");
		_client.ReceivedCalls().Should().BeEmpty(because: "there is nothing to change");
	}

	[Test]
	[Description("A process the library does not hold, a malformed UId and a row without the schema Id are refused before anything is sent.")]
	public void SetEnabled_ShouldRefuseBeforeSending_WhenTheProcessCannotBeAddressed() {
		// Act
		Action unknownCode = () => _sut.SetEnabled(new ProcessIdentity("UsrOther", null, null), false);
		Action unknownUId = () => _sut.SetEnabled(new ProcessIdentity(null, Guid.NewGuid().ToString(), null), false);
		Action malformedUId = () => _sut.SetEnabled(new ProcessIdentity(null, "abc", null), false);
		Action noSchemaId = () => {
			_row["SysSchemaId"] = Guid.Empty;
			_sut.SetEnabled(new ProcessIdentity(Code, null, null), false);
		};

		// Assert
		unknownCode.Should().Throw<ProcessEnabledException>(because: "another process must never be switched")
			.WithMessage("*'UsrOther'*not the caption*");
		unknownUId.Should().Throw<ProcessEnabledException>(because: "no row has this UId");
		malformedUId.Should().Throw<ProcessEnabledException>(because: "the value is not a GUID")
			.WithMessage("*not a valid GUID*");
		noSchemaId.Should().Throw<ProcessEnabledException>(because: "the endpoint needs the schema record Id")
			.WithMessage("*nothing was sent*");
		_client.ReceivedCalls().Should().BeEmpty(because: "every refusal comes before the write");
	}

	[Test]
	[Description("A refusal inside an HTTP 200 answer fails with the platform's message and without its stack trace.")]
	public void SetEnabled_ShouldRelayTheMessage_WhenThePlatformRefuses() {
		// Arrange
		Answer("""{"success":false,"errorInfo":{"errorCode":"SecurityException","message":"No permission","stackTrace":"at Secret.Frame"}}""",
			stateAfter: true);

		// Act
		Action act = () => _sut.SetEnabled(new ProcessIdentity(Code, null, null), false);

		// Assert
		string message = act.Should().Throw<ProcessEnabledException>(because: "the platform said no").Which.Message;
		message.Should().Contain("No permission", because: "the caller needs the reason")
			.And.Contain("reports it as enabled", because: "the state was read back")
			.And.NotContain("Secret.Frame", because: "a stack trace is not for the caller");
	}

	[Test]
	[Description("A success answer is not enough: a read-back with the old state fails.")]
	public void SetEnabled_ShouldFail_WhenTheReadBackDisagrees() {
		// Arrange
		Answer("""{"success":true}""", stateAfter: true);

		// Act
		Action act = () => _sut.SetEnabled(new ProcessIdentity(Code, null, null), false);

		// Assert
		act.Should().Throw<ProcessEnabledException>(because: "the environment still reports the old state")
			.WithMessage("*not confirmed as disabled*reports it as enabled*");
	}

	[Test]
	[Description("A row that is gone after the write means an unknown state, not a disabled process.")]
	public void SetEnabled_ShouldReportAnUnknownState_WhenTheRowIsGoneAfterTheWrite() {
		// Arrange
		_client.ExecuteNonReplayablePostRequest(default, default).ReturnsForAnyArgs(_ => {
			_rows.Clear();
			return """{"success":true}""";
		});

		// Act
		Action act = () => _sut.SetEnabled(new ProcessIdentity(Code, null, null), false);

		// Assert
		act.Should().Throw<ProcessEnabledException>(because: "no row proves neither state").WithMessage("*unknown*");
	}

	[TestCase("<html>login</html>")]
	[TestCase("")]
	[TestCase("{}")]
	[TestCase(null)]
	[Description("When the answer is lost or is not the operation's result, the call fails even if the state matches, because the timers are not confirmed.")]
	public void SetEnabled_ShouldNameTheTimers_WhenTheAnswerIsUnusableButTheStateChanged(string answer) {
		// Arrange
		_row["Enabled"] = false;
		if (answer is null) {
			_client.ExecuteNonReplayablePostRequest(default, default).ThrowsForAnyArgs(_ => {
				_row["Enabled"] = true;
				return new TimeoutException("timed out");
			});
		} else {
			Answer(answer, stateAfter: true);
		}

		// Act
		Action act = () => _sut.SetEnabled(new ProcessIdentity(Code, null, null), true);

		// Assert
		act.Should().Throw<ProcessEnabledException>(because: "the platform updates the timers after the state")
			.WithMessage("*reports it as enabled*start timers may not have been updated*");
	}

	private void Answer(string response, bool stateAfter) =>
		_client.ExecuteNonReplayablePostRequest(default, default).ReturnsForAnyArgs(_ => {
			_row["Enabled"] = stateAfter;
			return response;
		});
}
