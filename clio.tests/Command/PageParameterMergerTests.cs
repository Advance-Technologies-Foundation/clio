namespace Clio.Tests.Command;

using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageParameterMergerTests {

	private const string SchemaUId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string ParentUId = "11111111-bbbb-cccc-dddd-eeeeeeeeeeee";
	private const string ContactUId = "16be3651-8fe2-4159-8dd0-a803d4683dd3";
	private const string AccountUId = "25d7c1ab-1de0-460d-b402-02e0e5a72d6e";

	private static IReadOnlyList<PageParameterSpec> Parse(string payload) {
		PageParameterMerger.TryParse(payload, out IReadOnlyList<PageParameterSpec> parameters, out string error)
			.Should().BeTrue(because: $"the arranged payload is valid. Error: {error}");
		return parameters;
	}

	private static JObject Parameter(string name, int type, string owner = SchemaUId, string lookup = null) => new() {
		["uId"] = Guid.NewGuid().ToString(), ["name"] = name, ["parentSchemaUId"] = owner, ["type"] = type,
		["lookup"] = lookup ?? Guid.Empty.ToString(), ["required"] = false,
		["caption"] = new JArray(
			new JObject { ["cultureName"] = "en-US", ["value"] = name },
			new JObject { ["cultureName"] = "uk-UA", ["value"] = "Назва" })
	};

	private static JObject Schema(params JObject[] parameters) =>
		new() { ["uId"] = SchemaUId, ["parameters"] = new JArray(parameters.Cast<object>().ToArray()) };

	private static (string, string) Resolve(string name) => name switch {
		"Contact" => (ContactUId, null),
		"Account" => (AccountUId, null),
		_ => (null, $"Entity schema '{name}' not found.")
	};

	private static PageParameterMergeResult Apply(JObject schema, string payload, params JObject[] inherited) =>
		PageParameterMerger.Apply(schema, Parse(payload), inherited, Resolve);

	[TestCase(null)]
	[TestCase("  ")]
	[TestCase("[]")]
	[Description("An absent or empty payload is valid and requests nothing.")]
	public void TryParse_ShouldReturnNoParameters_WhenPayloadIsEmpty(string payload) {
		// Act
		IReadOnlyList<PageParameterSpec> parameters = Parse(payload);

		// Assert
		parameters.Should().BeEmpty(because: "an ordinary save requests no page parameters");
	}

	[TestCase("{not json", "must be a JSON array")]
	[TestCase("{\"name\":\"A\",\"type\":\"Text\"}", "must be a JSON array")]
	[TestCase("[\"A\"]", "must be a JSON array")]
	[TestCase("[{\"type\":\"Text\"}]", "must be a JSON array")]
	[TestCase("[{\"name\":\"A\"}]", "must be a JSON array")]
	[TestCase("[{\"name\":\"A\",\"type\":\"Text\",\"required\":\"yes\"}]", "must be a JSON array")]
	[TestCase("[{\"name\":\"A\",\"type\":\"Text\",\"caption\":5}]", "must be a JSON array")]
	[TestCase("[{\"name\":\"A\",\"type\":\"Text\",\"value\":\"x\"}]", "unknown field 'value'")]
	[TestCase("[{\"name\":\"1A\",\"type\":\"Text\"}]", "must start with a letter")]
	[TestCase("[{\"name\":\"A.B\",\"type\":\"Text\"}]", "must start with a letter")]
	[TestCase("[{\"name\":\"A\",\"type\":\"Image\"}]", "type 'Image' of 'A' is not supported")]
	[TestCase("[{\"name\":\"A\",\"type\":\"Lookup\"}]", "entitySchemaName is required for type Lookup")]
	[TestCase("[{\"name\":\"A\",\"type\":\"Text\",\"entitySchemaName\":\"Contact\"}]", "not allowed for other types")]
	[TestCase("[{\"name\":\"A\",\"type\":\"Text\"},{\"name\":\"a\",\"type\":\"Guid\"}]", "names 'a' twice")]
	[Description("A malformed payload is refused with an error that names the problem.")]
	public void TryParse_ShouldRefuse_WhenPayloadIsInvalid(string payload, string expected) {
		// Act
		bool valid = PageParameterMerger.TryParse(payload, out IReadOnlyList<PageParameterSpec> parameters, out string error);

		// Assert
		valid.Should().BeFalse(because: "the payload cannot be applied");
		error.Should().Contain(expected, because: "the caller must be able to correct the payload from the error");
		parameters.Should().BeEmpty(because: "a refused payload requests nothing");
	}

	[Test]
	[Description("Every type name the argument accepts resolves to a data value type code.")]
	public void TryParse_ShouldResolveTypeCodes_ForEverySupportedType() {
		// Arrange
		PageParameterMerger.TryParse("[{\"name\":\"A\",\"type\":\"Nope\"}]", out _, out string error);
		string[] types = error.Split("Use one of: ")[1].TrimEnd('.').Split(", ");

		// Act
		int[] codes = types.Select(type => Parse(new JArray(new JObject {
			["name"] = "A", ["type"] = type, ["entitySchemaName"] = type == "Lookup" ? "Contact" : null
		}).ToString()).Single().DataValueType).ToArray();

		// Assert
		codes.Should().OnlyHaveUniqueItems(because: "each listed name must be a type of its own");
	}

	[Test]
	[Description("A new parameter is appended in the designer's shape, owned by the saved schema; the stored ones stay.")]
	public void Apply_ShouldAppendParameter_WhenPageHasNone() {
		// Arrange
		JObject stored = Parameter("Existing", 1);
		JObject schema = Schema(stored);

		// Act
		PageParameterMergeResult result = Apply(schema,
			"[{\"name\":\"UsrOwner\",\"type\":\"lookup\",\"entitySchemaName\":\"Contact\",\"caption\":\"Owner\",\"required\":true},"
			+ "{\"name\":\"UsrRemind\",\"type\":\"Boolean\"}]");

		// Assert
		result.Error.Should().BeNull(because: "both parameters are new");
		result.Added.Should().Equal(["UsrOwner", "UsrRemind"], because: "the response names what was added");
		result.Updated.Should().BeEmpty(because: "no stored parameter was named");
		var parameters = (JArray)schema["parameters"];
		parameters.Should().HaveCount(3, because: "the platform deletes a parameter that is missing from the saved list");
		JToken.DeepEquals(parameters[0], stored).Should().BeTrue(because: "a parameter the argument does not name is untouched");
		JToken owner = parameters[1];
		Guid.TryParse(owner["uId"]?.ToString(), out Guid uId).Should().BeTrue(because: "the parameter needs an identity");
		uId.Should().NotBe(Guid.Empty, because: "the identity must be unique");
		owner["parentSchemaUId"]?.ToString().Should().Be(SchemaUId, because: "the parameter belongs to the saved page");
		owner["type"]?.Value<int>().Should().Be(10, because: "10 is the Lookup code");
		owner["lookup"]?.ToString().Should().Be(ContactUId, because: "the platform reads the object from its UId");
		owner["required"]?.Value<bool>().Should().BeTrue(because: "the caller asked for it");
		owner["caption"]?[0]?["value"]?.ToString().Should().Be("Owner", because: "the caller passed the caption");
		parameters[2]["caption"]?[0]?["value"]?.ToString().Should().Be("UsrRemind",
			because: "the name is the caption when none is passed");
		parameters[2]["lookup"]?.ToString().Should().Be(Guid.Empty.ToString(), because: "a Boolean has no object");
	}

	[Test]
	[Description("Repeating a stored parameter changes nothing, so a retried call is safe.")]
	public void Apply_ShouldChangeNothing_WhenParameterIsTheSame() {
		// Arrange
		JObject schema = Schema(Parameter("UsrOwner", 10, lookup: ContactUId));
		JToken before = schema.DeepClone();

		// Act
		PageParameterMergeResult result = Apply(schema,
			"[{\"name\":\"UsrOwner\",\"type\":\"Lookup\",\"entitySchemaName\":\"Contact\",\"caption\":\"UsrOwner\",\"required\":false}]");

		// Assert
		result.Should().BeEquivalentTo(PageParameterMergeResult.Empty, because: "nothing differs");
		JToken.DeepEquals(schema, before).Should().BeTrue(because: "an equal parameter must not be rewritten");
	}

	[Test]
	[Description("Caption and required of an own parameter change in place; its identity and other cultures stay.")]
	public void Apply_ShouldUpdateCaptionAndRequired_WhenParameterIsOwn() {
		// Arrange
		JObject stored = Parameter("UsrNote", 1);
		JObject schema = Schema(stored);

		// Act
		PageParameterMergeResult result = Apply(schema,
			"[{\"name\":\"UsrNote\",\"type\":\"Text\",\"caption\":\"Note\",\"required\":true}]");

		// Assert
		result.Updated.Should().Equal(["UsrNote"], because: "the response names what changed");
		result.Added.Should().BeEmpty(because: "the parameter exists");
		JToken saved = schema["parameters"]![0]!;
		saved["uId"]?.ToString().Should().Be(stored["uId"]?.ToString(), because: "process mappings point at the UId");
		saved["required"]?.Value<bool>().Should().BeTrue(because: "the caller asked for it");
		saved["caption"]!.Select(value => value["value"]?.ToString()).Should().Equal(["Note", "Назва"],
			because: "only the en-US caption is written");
	}

	[TestCase("[{\"name\":\"UsrOwner\",\"type\":\"Text\"}]", "another type or object")]
	[TestCase("[{\"name\":\"UsrOwner\",\"type\":\"Lookup\",\"entitySchemaName\":\"Account\"}]", "another type or object")]
	[TestCase("[{\"name\":\"UsrNew\",\"type\":\"Text\"},{\"name\":\"UsrBad\",\"type\":\"Lookup\",\"entitySchemaName\":\"Nope\"}]", "'Nope' not found")]
	[TestCase("[{\"name\":\"Inherited\",\"type\":\"Text\",\"required\":true}]", "inherited from a parent page")]
	[TestCase("[{\"name\":\"Cloned\",\"type\":\"Text\",\"required\":true}]", "inherited from a parent page")]
	[TestCase("[{\"name\":\"usrOwner\",\"type\":\"Lookup\",\"entitySchemaName\":\"Contact\"}]", "already has the parameter 'UsrOwner'")]
	[TestCase("[{\"name\":\"inherited\",\"type\":\"Text\"}]", "already has the parameter 'Inherited'")]
	[Description("A change that would break mappings, an unknown object, a name that differs only in case and a change of an inherited parameter are refused, and the schema stays as it was.")]
	public void Apply_ShouldRefuseAndLeaveSchema_WhenChangeIsNotAllowed(string payload, string expected) {
		// Arrange
		JObject schema = Schema(Parameter("UsrOwner", 10, lookup: ContactUId), Parameter("Cloned", 1, ParentUId));
		JToken before = schema.DeepClone();

		// Act
		PageParameterMergeResult result = Apply(schema, payload, Parameter("Inherited", 1, ParentUId));

		// Assert
		result.Error.Should().Contain(expected, because: "the error must say why the parameter cannot be set")
			.And.Contain("Nothing was saved", because: "the caller must know that the page is unchanged");
		JToken.DeepEquals(schema, before).Should().BeTrue(because: "a refused call must not leave a half-applied schema");
	}

	[Test]
	[Description("When two own parameters differ only in case, the one with the exact name is changed.")]
	public void Apply_ShouldUpdateExactName_WhenAnotherParameterDiffersOnlyInCase() {
		// Arrange
		JObject schema = Schema(Parameter("UsrNote", 1), Parameter("usrNote", 1));

		// Act
		PageParameterMergeResult result = Apply(schema, "[{\"name\":\"usrNote\",\"type\":\"Text\",\"required\":true}]");

		// Assert
		result.Error.Should().BeNull(because: "the page has a parameter with exactly this name");
		result.Updated.Should().Equal(["usrNote"], because: "the exact name wins over the first match");
		schema["parameters"]!.Select(parameter => parameter["required"]!.Value<bool>()).Should().Equal([false, true],
			because: "the other parameter must stay as it was");
	}

	[Test]
	[Description("An inherited parameter with the exact name wins over an own one that differs only in case.")]
	public void Apply_ShouldFindInheritedExactName_WhenOwnParameterDiffersOnlyInCase() {
		// Arrange
		JObject schema = Schema(Parameter("UsrNote", 1));
		JToken before = schema.DeepClone();

		// Act
		PageParameterMergeResult result = Apply(schema, "[{\"name\":\"usrNote\",\"type\":\"Text\"}]",
			Parameter("usrNote", 1, ParentUId));

		// Assert
		result.Should().BeEquivalentTo(PageParameterMergeResult.Empty, because: "the page already inherits this parameter");
		JToken.DeepEquals(schema, before).Should().BeTrue(because: "the own parameter was not named");
	}

	[Test]
	[Description("Naming an inherited parameter without a change is accepted and does not redeclare it on the page.")]
	public void Apply_ShouldNotRedeclare_WhenInheritedParameterIsTheSame() {
		// Arrange
		JObject schema = Schema();

		// Act
		PageParameterMergeResult result = Apply(schema, "[{\"name\":\"Inherited\",\"type\":\"Text\"}]",
			Parameter("Inherited", 1, ParentUId));

		// Assert
		result.Should().BeEquivalentTo(PageParameterMergeResult.Empty, because: "the page already has the parameter");
		((JArray)schema["parameters"]).Should().BeEmpty(because: "a second declaration would shadow the parent's one");
	}

	[Test]
	[Description("A binding is found in every shape an attribute can be written in, each parameter once; another data source, the bare data source name, a comment and the handlers are not bindings.")]
	public void FindBoundNames_ShouldFindEveryOperationShape() {
		// Arrange
		const string body = """
			define("UsrPage", [], function() { return {
			viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{"attributes":{"H":{"modelConfig":{"path":"PageParameters.InFullConfig"}}}}/**SCHEMA_VIEW_MODEL_CONFIG*/,
			viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[
			 // {"operation":"merge","path":["attributes"],"values":{"X":{"modelConfig":{"path":"PageParameters.InComment"}}}},
			 {"operation":"merge","path":["attributes"],"values":{"A":{"modelConfig":{"path":"PageParameters.InMerge"}}}},
			 {"operation":"insert","path":["attributes"],"propertyName":"B","values":{"modelConfig":{"path":"PageParameters.InInsert"}}},
			 {"operation":"insert","path":["attributes"],"propertyName":"C","values":{"modelConfig":{"path":"PageParameters.InSecondInsert"}}},
			 {"operation":"merge","path":["attributes","D","modelConfig"],"values":{"path" : "PageParameters.InModelConfig"}},
			 {"operation":"merge","path":["attributes"],"values":{"E":{"modelConfig":{"path":"PageParameters.InMerge"}},
			  "F":{"modelConfig":{"path":"PDS.Other"}},"G":{"modelConfig":{"path":"PageParameters"}}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/,
			handlers: /**SCHEMA_HANDLERS*/[{ request: "crt.X", handler: () => ({ path: "PageParameters.InHandler" }) }]/**SCHEMA_HANDLERS*/ }; });
			""";

		// Act
		IReadOnlyList<string> names = PageParameterMerger.FindBoundNames(body);

		// Assert
		names.Should().Equal(["InFullConfig", "InMerge", "InInsert", "InSecondInsert", "InModelConfig"],
			because: "a shape that is missed hides a mistyped parameter name");
	}

	[Test]
	[Description("Only bindings to page parameters that are not declared are reported, case-sensitively, as the client resolves them.")]
	public void DescribeUndeclared_ShouldNameOnlyMissingParameters() {
		// Act
		string warning = PageParameterMerger.DescribeUndeclared(["UsrOwner", "UsrMissing", "usrowner"], [Parameter("UsrOwner", 1)]);
		string clean = PageParameterMerger.DescribeUndeclared(["UsrOwner"], [Parameter("UsrOwner", 1)]);

		// Assert
		warning.Should().Contain(": UsrMissing, usrowner.", because: "each missing name is listed once");
		clean.Should().BeNull(because: "every binding has its parameter");
	}
}
