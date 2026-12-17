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

	[TestCase("string body = descriptor.Body.Trim();")]
	[TestCase("$\"condition on the flow from '{SafeText.Sanitize(source.Name)}' to \"")]
	[TestCase("ProcessFormulaValidator.EnsureStoredTextIsBounded(descriptor.Expression,")]
	[Description("The bundled package still bounds the three texts clio checks, measured the way clio measures them.")]
	public void Bundled_Package_Should_Still_Bound_The_Texts_Clio_Checks(string serverSource) {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Assert
		archive.Should().Contain(serverSource, because: "clio mirrors this server check; when it moves, re-check "
			+ "ProcessStoredTextBound");
	}
}
