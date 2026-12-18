using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Clio.Command.ProcessModel;
using Clio.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// Unit tests for <see cref="ProcessStoredTextBound"/> - the pre-send refusal of a formula body, flow condition or
/// mapping expression longer than the bundled CrtProcessBuilder stores (APD-20811).
/// </summary>
[TestFixture]
[Property("Module", "ProcessModel")]
[Category("Unit")]
public sealed class ProcessStoredTextBoundTests {

	// A marker that must never be echoed back: the refusal names where the text is, not what it says.
	private const string Marker = "SecretMarker";

	private static string TextOf(int length) => (Marker + new string('x', length))[..length];

	private static string Descriptor(JsonArray elements = null, JsonArray flows = null, JsonArray mappings = null) {
		JsonObject descriptor = new() {
			["name"] = "UsrP",
			["packageName"] = "Custom",
			["elements"] = elements ?? new JsonArray(),
			["flows"] = flows ?? new JsonArray()
		};
		if (mappings is not null) {
			descriptor["mappings"] = mappings;
		}
		return descriptor.ToJsonString();
	}

	private static JsonArray FormulaElement(string name, string body) => new(new JsonObject {
		["name"] = name,
		["type"] = "formulaTask",
		["formula"] = new JsonObject { ["body"] = body }
	});

	private static string Check(string descriptor) => ProcessStoredTextBound.Check(JsonNode.Parse(descriptor));

	[Test]
	[Description("AC-1: a formula body over the limit is refused, naming the element, the length and the limit, and never the expression text.")]
	public void Check_Should_Refuse_A_Formula_Body_Over_The_Limit() {
		// Arrange
		string descriptor = Descriptor(FormulaElement("ComposeLeadName", TextOf(2282)));

		// Act
		string error = Check(descriptor);

		// Assert
		error.Should().NotBeNull(because: "the site refuses a formula body over 2048 characters");
		error.Should().Contain("formula element 'ComposeLeadName'", because: "the refusal names the element");
		error.Should().Contain("2282", because: "the refusal gives the length the caller sent");
		error.Should().Contain("2048", because: "the refusal gives the limit");
		error.Should().NotContain(Marker, because: "the expression text is never echoed back");
		error.Should().StartWith("Nothing was sent", because: "the build refuses before BuildProcess, like the key check");
	}

	[Test]
	[Description("AC-2: a formula body of exactly 2048 characters passes.")]
	public void Check_Should_Pass_A_Formula_Body_Of_Exactly_The_Limit() {
		// Act
		string error = Check(Descriptor(FormulaElement("Formula1", TextOf(2048))));

		// Assert
		error.Should().BeNull(because: "the site refuses only text LONGER than 2048 characters");
	}

	[Test]
	[Description("AC-1: the formula body is measured trimmed, as the site measures it, so surrounding whitespace does not count.")]
	public void Check_Should_Measure_The_Formula_Body_Trimmed() {
		// Act
		string error = Check(Descriptor(FormulaElement("Formula1", "  \n" + TextOf(2048) + " \t ")));

		// Assert
		error.Should().BeNull(because: "the site trims the body before it bounds it");
	}

	[Test]
	[Description("AC-4: a flow condition over the limit is refused, naming the flow by its endpoints.")]
	public void Check_Should_Refuse_A_Flow_Condition_Over_The_Limit() {
		// Arrange
		JsonArray flows = new(new JsonObject {
			["source"] = "Gateway1", ["target"] = "End1", ["kind"] = "conditional", ["condition"] = TextOf(2049)
		});

		// Act
		string error = Check(Descriptor(flows: flows));

		// Assert
		error.Should().Contain("condition on the flow from 'Gateway1' to 'End1' is 2049 characters long",
			because: "the refusal names the flow the way the site does");
		error.Should().NotContain(Marker, because: "the condition text is never echoed back");
	}

	[Test]
	[Description("AC-4: a flow condition of exactly 2048 characters passes.")]
	public void Check_Should_Pass_A_Flow_Condition_Of_Exactly_The_Limit() {
		// Arrange
		JsonArray flows = new(new JsonObject {
			["source"] = "Gateway1", ["target"] = "End1", ["condition"] = TextOf(2048)
		});

		// Act
		string error = Check(Descriptor(flows: flows));

		// Assert
		error.Should().BeNull(because: "2048 characters is within the limit");
	}

	[TestCase("{\"elementName\":\"Task1\",\"elementParameter\":\"Amount\"}", "'Task1.Amount'")]
	[TestCase("{\"targetProcessParameter\":\"Total\"}", "'Total'")]
	[Description("AC-4: a mapping expression over the limit is refused, naming the mapping's target as the site does.")]
	public void Check_Should_Refuse_A_Mapping_Expression_Over_The_Limit(string target, string expectedTarget) {
		// Arrange
		JsonObject mapping = JsonNode.Parse(target)!.AsObject();
		mapping["expression"] = TextOf(2100);

		// Act
		string error = Check(Descriptor(mappings: new JsonArray(mapping)));

		// Assert
		error.Should().Contain($"'expression' mapping for target {expectedTarget} is 2100 characters long",
			because: "the refusal names the mapping by its target");
		error.Should().NotContain(Marker, because: "the expression text is never echoed back");
	}

	[Test]
	[Description("Every text over the limit is named in one refusal, so the caller does not fix them one round trip at a time.")]
	public void Check_Should_Name_Every_Text_Over_The_Limit() {
		// Arrange
		JsonArray elements = FormulaElement("Formula1", TextOf(3000));
		elements.Add(new JsonObject {
			["name"] = "Formula2", ["type"] = "formulaTask", ["formula"] = new JsonObject { ["body"] = TextOf(2500) }
		});
		JsonArray flows = new(new JsonObject { ["source"] = "A", ["target"] = "B", ["condition"] = TextOf(2049) });

		// Act
		string error = Check(Descriptor(elements, flows));

		// Assert
		error.Should().Contain("'Formula1' is 3000", because: "the first formula over the limit is named");
		error.Should().Contain("'Formula2' is 2500", because: "the second formula over the limit is named too");
		error.Should().Contain("from 'A' to 'B' is 2049", because: "a flow over the limit is named in the same refusal");
	}

	[TestCase("{\"name\":\"P\"}")]
	[TestCase("{\"name\":\"P\",\"elements\":[{\"name\":\"F\",\"type\":\"formulaTask\",\"formula\":{\"body\":42}}]}")]
	[TestCase("{\"name\":\"P\",\"elements\":[{\"name\":\"F\",\"type\":\"formulaTask\",\"formula\":null}],\"flows\":null}")]
	[TestCase("{\"name\":\"P\",\"elements\":{},\"flows\":[\"x\"],\"mappings\":[{\"expression\":[]}]}")]
	[Description("A descriptor without such text, or with a shape the server refuses on its own, is not this check's to refuse.")]
	public void Check_Should_Pass_A_Descriptor_Without_Bounded_Text(string descriptor) {
		// Act
		string error = Check(descriptor);

		// Assert
		error.Should().BeNull(because: "only a string longer than the limit is refused here");
	}

	[TestCase(1024, true, TestName = "Check_Should_Pass_1024_Emoji_Which_Are_2048_Code_Units")]
	[TestCase(1025, false, TestName = "Check_Should_Refuse_1025_Emoji_Which_Are_2050_Code_Units")]
	[Description("The length is counted in UTF-16 code units, as the server's .NET string length counts it: an emoji outside the BMP is two.")]
	public void Check_Should_Count_UTF16_Code_Units(int emoji, bool passes) {
		// Arrange
		string body = string.Concat(Enumerable.Repeat("\U0001F600", emoji));

		// Act
		string error = Check(Descriptor(FormulaElement("Formula1", body)));

		// Assert
		if (passes) {
			error.Should().BeNull(because: "1024 emoji are 2048 code units, within the limit");
		} else {
			error.Should().Contain("'Formula1' is 2050 characters long", because: "1025 emoji are 2050 code units, "
				+ "and the refusal reports the length the server measures");
		}
	}

	[Test]
	[Description("2048 Cyrillic characters are 2048 code units and pass; the count is not in bytes.")]
	public void Check_Should_Pass_2048_Cyrillic_Characters() {
		// Act
		string error = Check(Descriptor(FormulaElement("Formula1", new string('\u0436', 2048))));

		// Assert
		error.Should().BeNull(because: "a Cyrillic letter is one UTF-16 code unit, though two bytes in UTF-8");
	}

	[Test]
	[Description("A formula body of 2049 characters is refused: the first length over the limit.")]
	public void Check_Should_Refuse_A_Formula_Body_Of_2049_Characters() {
		// Act
		string error = Check(Descriptor(FormulaElement("Formula1", TextOf(2049))));

		// Assert
		error.Should().Contain("'Formula1' is 2049 characters long", because: "2049 is over the 2048 limit");
	}

	[Test]
	[Description("A mapping expression of exactly 2048 characters passes.")]
	public void Check_Should_Pass_A_Mapping_Expression_Of_Exactly_The_Limit() {
		// Arrange
		JsonArray mappings = new(new JsonObject { ["targetProcessParameter"] = "Total", ["expression"] = TextOf(2048) });

		// Act
		string error = Check(Descriptor(mappings: mappings));

		// Assert
		error.Should().BeNull(because: "2048 characters is within the limit");
	}

	[Test]
	[Description("In a descriptor with texts on both sides of the limit, only the text over it is named.")]
	public void Check_Should_Name_Only_The_Texts_Over_The_Limit() {
		// Arrange
		JsonArray elements = FormulaElement("TooLong", TextOf(2049));
		elements.Add(new JsonObject {
			["name"] = "JustFits", ["type"] = "formulaTask", ["formula"] = new JsonObject { ["body"] = TextOf(2048) }
		});
		JsonArray flows = new(new JsonObject { ["source"] = "A", ["target"] = "B", ["condition"] = TextOf(2048) });

		// Act
		string error = Check(Descriptor(elements, flows));

		// Assert
		error.Should().Contain("'TooLong' is 2049", because: "the text over the limit is named");
		error.Should().NotContain("JustFits", because: "a formula within the limit is not named");
		error.Should().NotContain("from 'A' to 'B'", because: "a flow condition within the limit is not named");
	}

	[Test]
	[Description("A flow condition and a mapping expression are measured as sent, untrimmed, as the server measures them: surrounding whitespace counts.")]
	public void Check_Should_Measure_Conditions_And_Mapping_Expressions_Untrimmed() {
		// Arrange
		JsonArray flows = new(new JsonObject { ["source"] = "A", ["target"] = "B", ["condition"] = " " + TextOf(2048) + " " });
		JsonArray mappings = new(new JsonObject {
			["targetProcessParameter"] = "Total", ["expression"] = "\n" + TextOf(2048) + "\t"
		});

		// Act
		string error = Check(Descriptor(flows: flows, mappings: mappings));

		// Assert
		error.Should().Contain("from 'A' to 'B' is 2050 characters long",
			because: "the server bounds the condition as sent, so the two spaces count");
		error.Should().Contain("target 'Total' is 2050 characters long",
			because: "the server bounds the mapping expression as sent, so the newline and the tab count");
	}

	[TestCase("formula")]
	[TestCase("condition")]
	[TestCase("expression")]
	[Description("Whitespace-only text is not refused however long it is: the server stores no formula from blank text, so it does not bound it either.")]
	public void Check_Should_Pass_Whitespace_Only_Text_Over_The_Limit(string where) {
		// Arrange
		string blank = new(' ', 3000);
		string descriptor = where switch {
			"formula" => Descriptor(FormulaElement("Formula1", blank)),
			"condition" => Descriptor(flows: new JsonArray(new JsonObject {
				["source"] = "A", ["target"] = "B", ["condition"] = blank
			})),
			_ => Descriptor(mappings: new JsonArray(new JsonObject {
				["targetProcessParameter"] = "Total", ["expression"] = blank
			}))
		};

		// Act
		string error = Check(descriptor);

		// Assert
		error.Should().BeNull(because: "every server call site skips null or whitespace text before it bounds it");
	}

	[Test]
	[Description("AC-5: the resolve-only note says the length after name expansion and the other stored texts were NOT checked.")]
	public void NotCheckedNote_Should_Name_What_Resolve_Only_Did_Not_Measure() {
		// Assert
		ProcessStoredTextBound.NotCheckedNote.Should().Contain("after", because: "the site measures again after it "
			+ "expands element and parameter names, and clio cannot");
		ProcessStoredTextBound.NotCheckedNote.Should().Contain("filter", because: "the other bounded texts are named "
			+ "as not checked");
		ProcessStoredTextBound.NotCheckedNote.Should().NotContain("2048", because: "the limit has one source, "
			+ "MaxStoredTextLength; the note says 'the same limit'");
	}

	[Test]
	[Description("AC-6: clio's limit is the bundled CrtProcessBuilder's MaxExpressionLength; this fails when the two numbers differ.")]
	public void MaxStoredTextLength_Should_Equal_The_Bundled_Package_Limit() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act
		MatchCollection declarations = Regex.Matches(archive, @"internal const int MaxExpressionLength = (\d+);");

		// Assert
		declarations.Should().ContainSingle(because: "the bundled package declares its stored-text limit once");
		int.Parse(declarations[0].Groups[1].Value).Should().Be(ProcessStoredTextBound.MaxStoredTextLength,
			because: "a different number here would make resolve-only and the real build disagree");
	}

	// Each pin names ONE server call site: a pattern that also matched another bound in the archive (a connection
	// expression, a re-kind of a flow) would stay green after the site clio mirrors dropped its own bound.
	[TestCase("formula body", @"string body = descriptor\.Body\.Trim\(\);\s+(//[^\n]*\n\s*)*"
		+ @"ProcessFormulaValidator\.EnsureStoredTextIsBounded\(body,")]
	[TestCase("mapping expression", @"ProcessFormulaValidator\.EnsureStoredTextIsBounded\(descriptor\.Expression,\s+"
		+ @"DescribeExpressionUsage\(descriptor\)\);")]
	[Description("The bundled package still bounds the formula body (trimmed) and the mapping expression (as sent) at the one call site clio mirrors.")]
	public void Bundled_Package_Should_Still_Bound_The_Texts_Clio_Checks(string text, string serverSource) {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act
		int sites = Regex.Matches(archive, serverSource, RegexOptions.None, TimeSpan.FromSeconds(5)).Count;

		// Assert
		sites.Should().Be(1, because: $"clio mirrors the server's bound on the {text}; when it moves, re-check "
			+ "ProcessStoredTextBound");
	}

	[Test]
	[Description("The build path's AddFlow still bounds a flow condition as sent, in its own body - not only the re-kind path's EnsureConditionIsBounded.")]
	public void Bundled_Package_Should_Still_Bound_The_Flow_Condition_In_AddFlow() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();
		const string declaration = "private ProcessSchemaSequenceFlow AddFlow(ProcessSchema schema, "
			+ "ProcessSchemaFlowElement source,";
		int start = archive.IndexOf(declaration, StringComparison.Ordinal);

		// Act
		// The method ends where the next member's doc comment starts, two tabs in.
		int end = start < 0 ? -1 : archive.IndexOf("\t\t/// <summary>", start, StringComparison.Ordinal);
		string addFlow = start < 0 || end < 0 ? string.Empty : archive[start..end];

		// Assert
		addFlow.Should().NotBeEmpty(because: "the bundled ProcessGraphBuilder still declares the private AddFlow");
		Regex.IsMatch(addFlow, @"ProcessFormulaValidator\.EnsureStoredTextIsBounded\(condition,\s+"
				+ @"\$""condition on the flow from '\{SafeText\.Sanitize\(source\.Name\)\}' to """,
				RegexOptions.None, TimeSpan.FromSeconds(5))
			.Should().BeTrue(because: "AddFlow bounds the condition as sent; when it moves, re-check ProcessStoredTextBound");
	}
}
