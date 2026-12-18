using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// ENG-99970: the text a tool result is serialized into is what the agent reads and pays for, so it is
/// written with the relaxed encoder - no HTML escaping of quotes, apostrophes, backticks, dashes or
/// non-ASCII - while control characters stay escaped.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class McpResultEncodingTests {

	[Test]
	[Category("Unit")]
	[Description("The MCP serializer writes a quote, an apostrophe, a backtick, a dash and a Cyrillic letter as themselves, not as six-character \\u escapes: a tool result is read over JSON-RPC, never embedded in HTML, so that escaping only inflated every result.")]
	public void McpSerializerOptions_Should_NotHtmlEscape_TheTextOfAResult() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();
		const string text = "the descriptor's \"name\" - `code` \u2014 \u041a\u043e\u043d\u0442\u0430\u043a\u0442";

		// Act
		string json = JsonSerializer.Serialize(new { value = text }, options);

		// Assert
		json.Should().Contain("descriptor's", because: "an apostrophe needs no escaping in JSON");
		json.Should().Contain("\\\"name\\\"", because: "a quote inside a string is escaped the short JSON way");
		json.Should().Contain("`code`", because: "a backtick needs no escaping in JSON");
		json.Should().Contain("\u2014", because: "a dash is written as itself, not as a six-character escape");
		json.Should().Contain("\u041a\u043e\u043d\u0442\u0430\u043a\u0442",
			because: "a non-English caption is written as its letters");
		json.Should().NotContain("\\u00", because: "none of these characters is escaped as a \\u sequence any more");
	}

	[TestCase("\u202E", "\\u202E", Description = "right-to-left override")]
	[TestCase("\u2066", "\\u2066", Description = "left-to-right isolate")]
	[TestCase("\u200B", "\\u200B", Description = "zero-width space")]
	[TestCase("\u00AD", "\\u00AD", Description = "soft hyphen")]
	[TestCase("\U000E0001", "\\uDB40\\uDC01", Description = "language tag (astral, Tags block)")]
	[TestCase("\U000E0041", "\\uDB40\\uDC41", Description = "tag Latin capital A (astral, Tags block - the ASCII-smuggling range)")]
	[Category("Unit")]
	[Description("The MCP serializer escapes an invisible Format character - a bidi control, a zero-width character, or an astral Tags-block character, which McpResultJsonEncoder leaves to the relaxed encoder - so a caption carrying one cannot show the agent's transcript, or an approval prompt quoting it, text other than what is stored.")]
	public void McpSerializerOptions_Should_StillEscape_InvisibleFormatCharacters(string character, string escape) {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		string json = JsonSerializer.Serialize(new { value = "Account" + character + "Owner" }, options);

		// Assert
		json.Should().NotContain(character, because: "an invisible Format character must not reach the reader raw");
		json.Should().Contain(escape, because: "it is escaped, not dropped, so the stored value stays readable");
		JsonDocument.Parse(json).RootElement.GetProperty("value").GetString().Should().Be("Account" + character + "Owner",
			because: "the escape round-trips to the stored value");
	}

	[Test]
	[Category("Unit")]
	[Description("The relaxed MCP serializer still escapes control characters, so an ESC sequence in data a tool returns cannot reach an agent CLI's terminal raw.")]
	public void McpSerializerOptions_Should_StillEscape_ControlCharacters() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		string json = JsonSerializer.Serialize(new { value = "Ocean\u001b[31m forged" }, options);

		// Assert
		json.Should().NotContain("\u001b", because: "a raw ESC in a result would be a terminal-injection vector");
		json.Should().ContainEquivalentOf("\\u001b", because: "the control character is escaped, not dropped");
	}

	[Test]
	[Category("Unit")]
	[Description("A describe-business-process result - the graph as a STRING inside the command result - carries no escaped quote once serialized for the agent: indented and escaped, a ten-element graph was 53-62 thousand characters and was spilled to a file on every describe of a measured run.")]
	public void DescribeResult_Should_NotCarryEscapedQuotes_InTheResultText() {
		// Arrange
		string graph = JsonSerializer.Serialize(
			new { name = "UsrContactHandling", caption = "\u041a\u043e\u043d\u0442\u0430\u043a\u0442", elements = new[] { new { name = "Start1" } } },
			DescribeProcessCommand.OutputOptions);
		CommandExecutionResult result = new(0, [new InfoMessage(graph)]);

		// Act - the SDK serializes a tool's return value with the options the tool is registered with; the
		// JSON-RPC frame around it is the SDK's own and is decoded before the agent reads the text.
		string wire = JsonSerializer.Serialize(result, Clio.BindingsModule.CreateMcpSerializerOptions());

		// Assert
		graph.Should().NotContain("\n", because: "the graph is compact - indentation is paid twice once it is a string");
		wire.Should().NotContain("\\u0022", because: "each quote of the embedded graph costs two characters, not six");
		wire.Should().Contain("\u041a\u043e\u043d\u0442\u0430\u043a\u0442",
			because: "a non-English caption is not turned into \\uXXXX and then doubled by the outer encoding");
	}

	[Test]
	[Category("Unit")]
	[Description("The MCP serializer leaves a null member out of a tool result. SDK 2.4 writes null properties by default, so without the WhenWritingNull override every tool result would gain a \"name\": null pair for each unset member - a wire change for every caller and more text the agent pays for.")]
	public void McpSerializerOptions_Should_OmitNullMembers_FromTheResult() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		string json = JsonSerializer.Serialize(new { present = "kept", absent = (string?)null }, options);

		// Assert
		using JsonDocument document = JsonDocument.Parse(json);
		document.RootElement.TryGetProperty("absent", out _).Should().BeFalse(
			because: "a null member is omitted, which keeps clio's compact tool result contract on SDK 2.4");
		document.RootElement.GetProperty("present").GetString().Should().Be("kept",
			because: "only null members are left out; a member with a value is still written");
	}
}
