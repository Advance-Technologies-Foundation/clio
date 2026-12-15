using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// The batch goes in parts of 20 inside a 100 s budget; a part with no answer is the only thing that stops it
/// (APD-20599: a 63-row batch whose leads start processes timed out as a whole and every row read "unknown").
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class DataServiceBatchPartsTests {
	private const string BatchUrl = "http://site/batch";
	private const string SelectUrl = "http://site/select";
	private IApplicationClient _client;
	private ManualTime _time;
	private List<(string Body, int Timeout)> _sent;
	private List<(string Body, int Timeout)> _selects;
	private DataServiceBatchService _service;
	private IServiceUrlBuilder _urls;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(ServiceUrlBuilder.KnownRoute.BatchQuery).Returns(BatchUrl);
		urls.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		_time = new ManualTime();
		_sent = [];
		_selects = [];
		_urls = urls;
		// The Accelerator's 420 s response deadline: the full 100 s budget.
		_service = new DataServiceBatchService(_client, urls, _time, TimeSpan.FromSeconds(420));
	}

	private static DataServiceBatchOperation Insert(string schema = "Lead") => new("insert", schema, Guid.NewGuid(),
		new() { ["Notes"] = new(1, JsonSerializer.SerializeToElement("Synthetic")) });

	private static DataServiceBatchOperation Update() => new("update", "Lead", Guid.NewGuid(),
		new() { ["Notes"] = new(1, JsonSerializer.SerializeToElement("Synthetic")) });

	// Each part is answered by the next step in order: a duration and an outcome (answer, throw, or per-item failure).
	private void AnswerParts(params Func<string, string>[] steps) {
		int call = 0;
		_client.ExecuteNonReplayablePostRequest(BatchUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(info => {
				string body = info.ArgAt<string>(1);
				_sent.Add((body, info.ArgAt<int>(2)));
				return steps[call++](body);
			});
	}

	private Func<string, string> Answer(TimeSpan takes, params int[] failedItems) => body => {
		_time.Advance(takes);
		JsonArray results = [];
		int position = 0;
		foreach (JsonNode item in JsonNode.Parse(body)!["items"]!.AsArray()) {
			bool fails = failedItems.Contains(position++);
			results.Add(new JsonObject {
				["queryId"] = item!["queryId"]!.GetValue<Guid>(), ["success"] = !fails, ["rowsAffected"] = fails ? 0 : 1,
				["responseStatus"] = fails ? new JsonObject { ["Message"] = "Synthetic item failure" } : null
			});
		}
		return new JsonObject { ["queryResults"] = results }.ToJsonString();
	};

	// Answers only the items at the given positions of the part; the site's answer leaves the others out.
	private Func<string, string> AnswerOnly(params int[] answeredItems) => body => {
		JsonArray results = [];
		JsonArray items = JsonNode.Parse(body)!["items"]!.AsArray();
		foreach (int position in answeredItems) {
			results.Add(new JsonObject {
				["queryId"] = items[position]!["queryId"]!.GetValue<Guid>(), ["success"] = true, ["rowsAffected"] = 1
			});
		}
		return new JsonObject { ["queryResults"] = results }.ToJsonString();
	};

	private Func<string, string> TimeOut(TimeSpan after) => _ => {
		_time.Advance(after);
		throw new AggregateException(new TaskCanceledException("A task was canceled."));
	};

	private void AnswerSelects(Func<string, string> answer) {
		_client.ExecuteNonReplayablePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(info => {
				_selects.Add((info.ArgAt<string>(1), info.ArgAt<int>(2)));
				return answer(info.ArgAt<string>(1));
			});
	}

	private static string Rows(params Guid[] ids) => new JsonObject {
		["success"] = true,
		["rows"] = new JsonArray(ids.Select(id => (JsonNode)new JsonObject { ["Id"] = id.ToString() }).ToArray())
	}.ToJsonString();

	[Test]
	[Description("60 inserts go as three parts of 20, in input order, and all complete.")]
	public void Execute_ShouldSendPartsOfTwenty_InInputOrder() {
		// Arrange
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 60).Select(_ => Insert()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(12)), Answer(TimeSpan.FromSeconds(12)), Answer(TimeSpan.FromSeconds(12)));
		List<string> progress = [];

		// Act
		DataServiceBatchResult result = _service.Execute(operations, progress.Add);

		// Assert
		_sent.Should().HaveCount(3, because: "a slow site gets bounded requests, not one request for every row");
		_sent.Select(sent => JsonNode.Parse(sent.Body)!["items"]!.AsArray().Count).Should().Equal(20, 20, 20);
		_sent.Should().OnlyContain(sent => JsonNode.Parse(sent.Body)!["continueIfError"]!.GetValue<bool>(),
			because: "each part keeps the native per-item continuation");
		result.Success.Should().BeTrue();
		result.CompletedCount.Should().Be(60);
		result.Items.Select(item => item.RecordId).Should().Equal(operations.Select(operation => operation.RecordId),
			because: "results stay correlated with the input index across parts");
		progress.Should().HaveCount(3, because: "one progress line goes out after each part");
	}

	[Test]
	[Description("Part 2 of 3 times out: part 1 keeps its outcome, part 2 is unknown with a timeout text, part 3 is not sent and counted as failed.")]
	public void Execute_ShouldStopAfterAPartTimesOut_AndNotSendTheRest() {
		// Arrange
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 60).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(10)), TimeOut(TimeSpan.FromSeconds(60)));

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_sent.Should().HaveCount(2, because: "rows after an unknown part may refer to its rows, so they are not sent");
		result.Items.Take(20).Should().OnlyContain(item => item.State == "completed");
		result.Items.Skip(20).Take(20).Should().OnlyContain(item => item.State == "unknown"
			&& item.Error.Contains("No answer from the site within 60 s for part 2")
			&& item.Error.Contains("may still be writing")
			&& item.Diagnostic.RetryAdvice.Contains("may still be writing"),
			because: "a timeout is named, with its length, and not reported as \"A task was canceled\"");
		result.Items.Skip(40).Should().OnlyContain(item => item.State == "failed"
			&& item.Error == "not sent: part 2 timed out before it; send it again after the unknown rows are settled"
			&& item.Diagnostic.RetryAdvice.EndsWith("once the unknown rows are settled.")
			&& item.Diagnostic.WriteAttempted == false);
		(result.CompletedCount, result.FailedCount, result.UnknownCount).Should().Be((20, 20, 20));
		result.Success.Should().BeFalse();
	}

	[Test]
	[Description("An item that fails inside a part does not stop its part or the next one: only a part with no answer stops the call.")]
	public void Execute_ShouldGoOn_WhenAnItemFailsInsideAPart() {
		// Arrange
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 40).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(1), 5), Answer(TimeSpan.FromSeconds(1)));

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_sent.Should().HaveCount(2);
		result.Items[5].State.Should().Be("failed");
		result.Items[5].Error.Should().Contain("Synthetic item failure");
		(result.CompletedCount, result.FailedCount, result.UnknownCount).Should().Be((39, 1, 0));
	}

	[Test]
	[Description("A part that ends at 59 s followed by one that times out: every wait fits the 100 s budget, read-back included, so the answer comes before the 120 s worker kill.")]
	public void Execute_ShouldKeepEveryWaitInsideTheBudget_WhenALongPartIsFollowedByATimeout() {
		// Arrange
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 60).Select(_ => Insert()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(59)), body => TimeOut(TimeSpan.FromMilliseconds(_sent[^1].Timeout))(body));
		AnswerSelects(_ => { _time.Advance(TimeSpan.FromMilliseconds(_selects[^1].Timeout)); throw new TaskCanceledException(); });

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_sent.Select(sent => sent.Timeout).Should().Equal([60_000, 31_000],
			"the second part waits only what is left less the 10 s reserve");
		_selects.Should().ContainSingle().Which.Timeout.Should().Be(10_000);
		_time.Elapsed.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(100),
			because: "the whole call ends inside its budget, below the 120 s worker kill");
		result.Items.Skip(20).Take(20).Should().OnlyContain(item => item.State == "unknown",
			because: "a read-back that times out settles nothing");
	}

	[Test]
	[Description("A part that starts with less than 30 s left is not sent; its rows fail with the budget reason.")]
	public void Execute_ShouldNotStartAPart_WhenLessThanThirtySecondsAreLeft() {
		// Arrange
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 60).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(59)), Answer(TimeSpan.FromSeconds(15)));

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_sent.Should().HaveCount(2, because: "26 s left is too little to start a part safely");
		result.UnknownCount.Should().Be(0, because: "both parts sent were answered in full");
		result.Items.Skip(40).Should().OnlyContain(item => item.State == "failed"
			&& item.Error == "not sent: the call's 100 s budget ran out before part 3; send it again"
			&& item.Diagnostic.RetryAdvice == "Nothing was sent for this row. Send it again, with the same record-id.",
			because: "no row is unknown, so a resend has nothing to wait for");
	}

	[Test]
	[Description("After a timeout, inserts the read-back finds become completed with a text that does not claim this call wrote them; the others stay unknown, and updates are never read back.")]
	public void Execute_ShouldSettleOnlyInsertsTheReadBackFinds() {
		// Arrange
		DataServiceBatchOperation[] operations = [
			.. Enumerable.Range(0, 3).Select(_ => Insert("UsrTradeShow")),
			.. Enumerable.Range(0, 3).Select(_ => Insert()),
			Update()
		];
		AnswerParts(TimeOut(TimeSpan.FromSeconds(60)));
		Guid[] onSite = [operations[0].RecordId, operations[3].RecordId, operations[4].RecordId];
		AnswerSelects(body => Rows(onSite.Where(id => body.Contains(id.ToString())).ToArray()));

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_selects.Should().HaveCount(2, because: "one select per object, Id in the part's insert ids");
		_selects.Should().NotContain(select => select.Body.Contains(operations[6].RecordId.ToString()),
			because: "an update cannot be settled by the row's existence");
		result.Items.Where(item => onSite.Contains(item.RecordId)).Should().OnlyContain(item => item.State == "completed"
			&& item.Error.Contains("not that this call wrote it"));
		result.Items.Where(item => !onSite.Contains(item.RecordId)).Should().OnlyContain(item => item.State == "unknown",
			because: "a row not found may still be on its way; it is never reported as not written");
	}

	[Test]
	[Description("A mixed answer keeps three kinds of rows apart: saved, unknown (read back before any resend) and never sent (resend), so no row is reported as merely attempted.")]
	public void Execute_ShouldTellSavedUnknownAndNotSentRowsApart() {
		// Arrange: part 1 answers 19 of its 20 inserts, so the 20th is unknown and parts 2 and 3 are not sent.
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 42).Select(_ => Insert()).ToArray();
		AnswerParts(AnswerOnly(Enumerable.Range(0, 19).ToArray()));
		AnswerSelects(_ => Rows());

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		(result.CompletedCount, result.UnknownCount, result.FailedCount).Should().Be((19, 1, 22));
		result.Items.Take(19).Should().OnlyContain(item => item.State == "completed"
			&& item.Diagnostic.SideEffect == "acknowledged");
		DataServiceBatchItemResult unknown = result.Items[19];
		unknown.State.Should().Be("unknown");
		unknown.Diagnostic.WriteAttempted.Should().BeTrue(because: "this row was sent, so it may be on the site");
		unknown.Diagnostic.RetryAdvice.Should().Contain("Read affected records before deciding whether to resubmit",
			because: "an unknown row is read back before any resend");
		result.Items.Skip(20).Should().OnlyContain(item => item.State == "failed"
			&& item.Error.StartsWith("not sent: part 1 was answered without 1 of its rows before it")
			&& !item.Diagnostic.WriteAttempted
			&& item.Diagnostic.RetryAdvice.StartsWith("Nothing was sent for this row. Send it again"),
			because: "a row never sent is resent, and nothing calls it attempted");
		_selects.Should().ContainSingle(because: "the unknown insert is read back once, and a row not found stays unknown");
	}

	[TestCase("45", 40)]
	[TestCase("420", 100)]
	[TestCase("not-a-number", 40)]
	[TestCase("10", 15)]
	[Description("The budget is clio's response deadline less 5 s, at most 100 s (under the 120 s worker kill) and at least 15 s; an unparsable deadline falls back to 45 s.")]
	public void ResolveBudget_ShouldFollowTheResponseDeadline(string rawDeadline, int expectedSeconds) {
		// Act
		TimeSpan budget = DataServiceBatchService.ResolveBudget(
			Clio.Command.McpServer.Tools.McpProgressHeartbeat.ResolveResponseDeadline(rawDeadline));

		// Assert
		budget.Should().Be(TimeSpan.FromSeconds(expectedSeconds));
	}

	[Test]
	[Description("At the default 45 s deadline every wait ends by 40 s: a first part that times out waits 30 s and the read-back 10 s, so a client that gives up at 60 s still gets the per-row report.")]
	public void Execute_ShouldEndEveryWaitByFortySeconds_AtTheDefaultDeadline() {
		// Arrange
		_service = new DataServiceBatchService(_client, _urls, _time, TimeSpan.FromSeconds(45));
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 60).Select(_ => Insert()).ToArray();
		AnswerParts(body => TimeOut(TimeSpan.FromMilliseconds(_sent[^1].Timeout))(body));
		AnswerSelects(_ => { _time.Advance(TimeSpan.FromMilliseconds(_selects[^1].Timeout)); throw new TaskCanceledException(); });

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_sent.Should().ContainSingle().Which.Timeout.Should().Be(30_000, because: "40 s budget less the 10 s reserve");
		_selects.Should().ContainSingle().Which.Timeout.Should().Be(10_000);
		_time.Elapsed.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(40));
		(result.CompletedCount, result.UnknownCount, result.FailedCount).Should().Be((0, 20, 40));
	}

	[Test]
	[Description("At the default 45 s deadline a slow first part that answers leaves too little for the next: the later rows are not sent, and no row is lost.")]
	public void Execute_ShouldNotSendTheRest_WhenASlowFirstPartUsesTheDefaultBudget() {
		// Arrange
		_service = new DataServiceBatchService(_client, _urls, _time, TimeSpan.FromSeconds(45));
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 60).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(25)));

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_sent.Should().ContainSingle(because: "15 s left is under the 20 s a part needs to start");
		result.Items.Take(20).Should().OnlyContain(item => item.State == "completed");
		result.Items.Skip(20).Should().OnlyContain(item => item.State == "failed"
			&& item.Error.StartsWith("not sent: the call's 40 s budget ran out before part 2")
			&& !item.Diagnostic.WriteAttempted,
			because: "every row is accounted for: saved, or not sent and safe to resend");
		_time.Elapsed.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(40));
	}

	[TestCase(10, 5_000)]
	[TestCase(24, 9_000)]
	[Description("A short deadline still sends part 1, waiting what the budget leaves less the reserve, so a resend never loops on \"not sent\" for every row.")]
	public void Execute_ShouldSendPartOne_WhenTheBudgetIsShort(int deadlineSeconds, int expectedTimeout) {
		// Arrange
		_service = new DataServiceBatchService(_client, _urls, _time, TimeSpan.FromSeconds(deadlineSeconds));
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 40).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(1)));

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_sent.Should().ContainSingle().Which.Timeout.Should().Be(expectedTimeout);
		result.Items.Take(20).Should().OnlyContain(item => item.State == "completed");
		result.Items.Skip(20).Should().OnlyContain(item => item.State == "failed" && item.Error.Contains("before part 2"));
	}

	[Test]
	[Description("Time the call spent before the service, waiting for the tenant lock, comes off the budget.")]
	public void Execute_ShouldCountTheTimeSpentBeforeStart() {
		// Arrange
		_service = new DataServiceBatchService(_client, _urls, _time, TimeSpan.FromSeconds(45));
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 40).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(1)));

		// Act
		DataServiceBatchResult result = _service.Execute(operations, spentBeforeStart: TimeSpan.FromSeconds(20));

		// Assert
		_sent.Should().ContainSingle(because: "19 s are left after part 1, under the 20 s a later part needs")
			.Which.Timeout.Should().Be(10_000, because: "40 s budget less 20 s spent less the 10 s reserve");
		result.Items.Skip(20).Should().OnlyContain(item => item.State == "failed");
	}

	[TestCase(25)]
	[TestCase(30)]
	[Description("A lock wait that leaves less than part 1 needs (20 s of the default 40 s budget) sends nothing rather than a part with a wait too short for rows that start processes, and names the wait.")]
	public void Execute_ShouldSendNothing_WhenTheLockWaitUsedTheBudget(int lockWaitSeconds) {
		// Arrange
		_service = new DataServiceBatchService(_client, _urls, _time, TimeSpan.FromSeconds(45));
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 5).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(1)));

		// Act
		DataServiceBatchResult result = _service.Execute(operations, spentBeforeStart: TimeSpan.FromSeconds(lockWaitSeconds));

		// Assert
		_sent.Should().BeEmpty(because: "a part sent with a wait of a few seconds would leave rows that start processes unknown");
		result.Items.Should().OnlyContain(item => item.State == "failed"
			&& item.Error.StartsWith($"not sent: waiting {lockWaitSeconds} s for another call on this environment left too little")
			&& !item.Diagnostic.WriteAttempted);
	}

	[Test]
	[Description("A cancel stops the call before the next part: the rows sent keep their outcome, the rest are not sent.")]
	public void Execute_ShouldSendNoFurtherPart_WhenCancelled() {
		// Arrange
		using CancellationTokenSource cancel = new();
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 60).Select(_ => Update()).ToArray();
		AnswerParts(body => { cancel.Cancel(); return Answer(TimeSpan.FromSeconds(1))(body); });

		// Act
		DataServiceBatchResult result = _service.Execute(operations, cancellationToken: cancel.Token);

		// Assert
		_sent.Should().ContainSingle();
		result.Items.Take(20).Should().OnlyContain(item => item.State == "completed");
		result.Items.Skip(20).Should().OnlyContain(item => item.State == "failed"
			&& item.Error == "not sent: the call was cancelled before part 2; send it again"
			&& item.Diagnostic.RetryAdvice == "Nothing was sent for this row. Send it again, with the same record-id."
			&& !item.Diagnostic.WriteAttempted);
	}

	[Test]
	[Description("A cancel while a part is in flight does not abort it: the part's own timeout is reported as a timeout, no further part is sent and the read-back is skipped for the caller who left.")]
	public void Execute_ShouldReportThePartTimeout_AndSkipTheReadBack_WhenCancelledDuringAPart() {
		// Arrange
		using CancellationTokenSource cancel = new();
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 40).Select(_ => Insert()).ToArray();
		AnswerParts(body => { cancel.Cancel(); return TimeOut(TimeSpan.FromSeconds(60))(body); });
		AnswerSelects(_ => Rows());

		// Act
		DataServiceBatchResult result = _service.Execute(operations, cancellationToken: cancel.Token);

		// Assert
		_sent.Should().ContainSingle(because: "the cancel stops the call before part 2");
		_selects.Should().BeEmpty(because: "nobody waits for a read-back after a cancel");
		result.Items.Take(20).Should().OnlyContain(item => item.State == "unknown"
			&& item.Error.StartsWith("No answer from the site within 60 s for part 1"),
			because: "the request is not tied to the token, so what it throws is its own timeout");
		result.Items.Skip(20).Should().OnlyContain(item => item.State == "failed"
			&& item.Error == "not sent: part 1 timed out before it; send it again after the unknown rows are settled",
			because: "the unknown part, not the cancel, is what the resend has to wait for");
	}

	[Test]
	[Description("A read-back that does not answer with rows settles nothing: a failed select, a malformed answer and a spent budget all leave the inserts unknown.")]
	[TestCase("{\"success\":false,\"rows\":[]}", 60)]
	[TestCase("not json", 60)]
	[TestCase("throws", 60)]
	[TestCase("never sent", 100)]
	public void Execute_ShouldLeaveInsertsUnknown_WhenTheReadBackSettlesNothing(string selectAnswer, int partTakesSeconds) {
		// Arrange
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 5).Select(_ => Insert()).ToArray();
		AnswerParts(TimeOut(TimeSpan.FromSeconds(partTakesSeconds)));
		AnswerSelects(_ => selectAnswer == "throws"
			? throw new InvalidOperationException("Synthetic select failure")
			: selectAnswer);

		// Act
		DataServiceBatchResult result = _service.Execute(operations);

		// Assert
		_selects.Should().HaveCount(selectAnswer == "never sent" ? 0 : 1,
			because: "a select goes out only while some of the budget is left");
		result.Items.Should().OnlyContain(item => item.State == "unknown"
			&& item.Error.StartsWith("No answer from the site within 60 s for part 1"),
			because: "only a select that returns the row may settle it");
	}

	[Test]
	[Description("The answer's head keeps its field order byte for byte: the Accelerator reads it with a strict pattern.")]
	public void Result_ShouldKeepTheHeadFieldOrder() {
		// Arrange
		DataServiceBatchOperation[] operations = Enumerable.Range(0, 30).Select(_ => Update()).ToArray();
		AnswerParts(Answer(TimeSpan.FromSeconds(1)), TimeOut(TimeSpan.FromSeconds(60)));

		// Act
		string json = JsonSerializer.Serialize(_service.Execute(operations), BindingsModule.CreateMcpSerializerOptions());

		// Assert
		json.Should().StartWith("{\"success\":false,\"completed-count\":20,\"failed-count\":0,\"unknown-count\":10,");
		Regex.IsMatch(json, "^\\{\"success\":(?:true|false),\"completed-count\":(\\d+),\"failed-count\":(\\d+),\"unknown-count\":(\\d+)[,}]")
			.Should().BeTrue(because: "this is the head pattern the Accelerator's call outcome reader matches");
	}

	private sealed class ManualTime : TimeProvider {
		private long _ticks;
		public TimeSpan Elapsed => TimeSpan.FromTicks(_ticks);
		public void Advance(TimeSpan by) => _ticks += by.Ticks;
		public override long TimestampFrequency => TimeSpan.TicksPerSecond;
		public override long GetTimestamp() => _ticks;
	}
}
