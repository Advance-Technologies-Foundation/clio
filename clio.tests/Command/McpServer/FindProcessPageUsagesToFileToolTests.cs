using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.ProcessPageUsages;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[NonParallelizable]
[Property("Module", "McpServer")]
public sealed class FindProcessPageUsagesToFileToolTests {

	private IProcessPageUsageFinder _finder;
	private IMcpOutputFileWriter _writer;
	private FindProcessPageUsagesToFileTool _sut;
	private byte[] _written;

	[SetUp]
	public void SetUp() {
		_finder = Substitute.For<IProcessPageUsageFinder>();
		_writer = Substitute.For<IMcpOutputFileWriter>();
		_written = null;
		_writer.TryResolve(Arg.Any<string>(), out Arg.Any<string>(), out Arg.Any<string>()).Returns(call => {
			call[1] = "full:" + call.ArgAt<string>(0);
			return true;
		});
		_writer.TryWriteNew(Arg.Any<string>(), Arg.Any<byte[]>(), out Arg.Any<string>()).Returns(call => {
			_written = call.ArgAt<byte[]>(1);
			return true;
		});
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<FindProcessPageUsagesCommand>(Arg.Any<FindProcessPageUsagesOptions>())
			.Returns(new FindProcessPageUsagesCommand(_finder, ConsoleLogger.Instance));
		_sut = new FindProcessPageUsagesToFileTool(new FindProcessPageUsagesTool(
			new FindProcessPageUsagesCommand(_finder, ConsoleLogger.Instance), ConsoleLogger.Instance, resolver), _writer);
	}

	[TearDown]
	public void TearDown() => ConsoleLogger.Instance.ClearMessages();

	private static FindProcessPageUsagesToFileArgs Args(string file = "usages.json") =>
		new("dev", elementTypes: ["userQuestion"], continueFrom: "id", activeOnly: true) { OutputFile = file };

	private static ProcessPageUsageResult Found() => new(true, Complete: false, ContinueFrom: "next", StepTotals: [], Usages: [
		new ProcessPageUsage("process", "UsrProcess", "Заявка", Guid.Empty, 1, "active", true, "UsrPackage", true, [])
	]);

	[Test]
	[Description("The tool is declared as one that writes a file and may not be repeated.")]
	public void FindToFile_ShouldNotBeDeclaredReadOnly_WhenDiscovered() {
		// Act
		McpServerToolAttribute attribute = typeof(FindProcessPageUsagesToFileTool)
			.GetMethod(nameof(FindProcessPageUsagesToFileTool.FindToFile))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false).Cast<McpServerToolAttribute>().Single();

		// Assert
		(attribute.Name, attribute.ReadOnly, attribute.Destructive, attribute.Idempotent).Should().Be(
			("find-process-page-usages-to-file", false, false, false), because: "a call creates a file and refuses an existing one");
	}

	[Test]
	[Description("The file has the whole reply; the answer has everything but the usages, and no size limit stops the search.")]
	public void FindToFile_ShouldWriteTheUsagesToTheFile_WhenTheSearchSucceeds() {
		// Arrange
		ProcessPageUsageRequest request = null;
		_finder.Find(Arg.Do<ProcessPageUsageRequest>(value => request = value)).Returns(Found());

		// Act
		ProcessPageUsageResult result = _sut.FindToFile(Args());

		// Assert
		(result.Success, result.Usages, result.ContinueFrom, result.OutputFile).Should().Be(
			(true, null, "next", "full:usages.json"), because: "the agent only needs to know where to go on and where the file is");
		string text = System.Text.Encoding.UTF8.GetString(_written);
		JsonElement usage = JsonDocument.Parse(text).RootElement.GetProperty("usages")[0];
		usage.GetProperty("code").GetString().Should().Be("UsrProcess", because: "a script reads the usages from the file");
		text.Should().Contain("Заявка", because: "a caption must stay readable");
		request.Should().BeEquivalentTo(new {
			ElementTypes = new[] { "userQuestion" }, ContinueFrom = "id", ActiveOnly = true,
			Fits = (Func<ProcessPageUsageResult, bool>)null, Budget = TimeSpan.FromSeconds(45)
		}, because: "a file has no size limit, but a client still gives up after about a minute");
	}

	[Test]
	[Description("The answer names the first unreadable schemas only, so a site with hundreds of them does not flood it; the file and the count have all.")]
	public void FindToFile_ShouldShortenTheUnreadableSchemas_WhenThereAreMany() {
		// Arrange
		UnreadableProcessSchema[] unreadable = [.. Enumerable.Range(0, 200)
			.Select(i => new UnreadableProcessSchema("process", $"UsrProcess{i}", Guid.Empty, "empty"))];
		_finder.Find(Arg.Any<ProcessPageUsageRequest>())
			.Returns(Found() with { UnreadableCount = unreadable.Length, UnreadableSchemas = unreadable });

		// Act
		ProcessPageUsageResult result = _sut.FindToFile(Args());

		// Assert
		result.UnreadableSchemas.Should().Equal(unreadable.Take(20), because: "the answer must stay small");
		result.UnreadableCount.Should().Be(200, because: "the count tells that the list is cut");
		JsonDocument.Parse(_written).RootElement.GetProperty("unreadable-schemas").GetArrayLength().Should().Be(200,
			because: "the file is the whole reply");
	}

	[Test]
	[Description("A refused path costs no search, and a failed search or a misspelled argument writes no file.")]
	public void FindToFile_ShouldWriteNothing_WhenTheCallIsRefusedOrFails() {
		// Arrange
		_finder.Find(Arg.Any<ProcessPageUsageRequest>()).Returns(new ProcessPageUsageResult(false, "no rights"));
		FindProcessPageUsagesToFileArgs misspelled = JsonSerializer.Deserialize<FindProcessPageUsagesToFileArgs>(
			"""{ "environment-name": "dev", "element-types": ["userQuestion"], "output-file": "a.json", "activeOnly": true }""");

		// Act
		ProcessPageUsageResult failed = _sut.FindToFile(Args());
		_finder.ClearReceivedCalls();
		ProcessPageUsageResult unknown = _sut.FindToFile(misspelled);
		_writer.TryResolve(Arg.Any<string>(), out Arg.Any<string>(), out Arg.Any<string>()).Returns(call => {
			call[2] = "outside the workspace";
			return false;
		});
		ProcessPageUsageResult[] refused = [_sut.FindToFile(null), _sut.FindToFile(Args("C:/other/a.json"))];

		// Assert
		(failed.Success, failed.Error, failed.OutputFile).Should().Be((false, "no rights", null), because: "there is nothing to write");
		unknown.Error.Should().Contain("activeOnly", because: "a dropped argument would change what is searched");
		unknown.Error.Should().Contain("output-file", because: "the valid arguments of this tool are listed");
		refused[1].Error.Should().Be("outside the workspace", because: "the reason is passed on");
		_finder.DidNotReceive().Find(Arg.Any<ProcessPageUsageRequest>());
		_written.Should().BeNull(because: "no call had a reply to write");
	}

	[Test]
	[Description("When the file cannot be written, the call fails instead of losing the usages without a word.")]
	public void FindToFile_ShouldFail_WhenTheFileCannotBeWritten() {
		// Arrange
		_finder.Find(Arg.Any<ProcessPageUsageRequest>()).Returns(Found());
		_writer.TryWriteNew(Arg.Any<string>(), Arg.Any<byte[]>(), out Arg.Any<string>()).Returns(call => {
			call[2] = "the file exists";
			return false;
		});

		// Act
		ProcessPageUsageResult result = _sut.FindToFile(Args());

		// Assert
		(result.Success, result.Error).Should().Be((false, "the file exists"), because: "the answer without usages would look complete");
	}
}
