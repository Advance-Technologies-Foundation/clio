using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>Unit coverage for the <c>resolve-column-types</c> MCP tool.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ResolveColumnTypesToolTests {

	private ResolveColumnTypesTool _tool;

	[SetUp]
	public void SetUp() {
		_tool = new ResolveColumnTypesTool();
	}

	[Test]
	[Description("Publishes a read-only, idempotent, closed-world tool that stays out of the always-listed core set.")]
	public void Resolve_ShouldBeReadOnlyLongTailTool_WhenInspected() {
		// Arrange
		MethodInfo method = typeof(ResolveColumnTypesTool).GetMethod(nameof(ResolveColumnTypesTool.Resolve));

		// Act
		McpServerToolAttribute attribute = method!.GetCustomAttribute<McpServerToolAttribute>();

		// Assert
		attribute!.Name.Should().Be("resolve-column-types", because: "a host calls the tool by this name");
		attribute.ReadOnly.Should().BeTrue(because: "the tool only translates text");
		attribute.Destructive.Should().BeFalse(because: "the tool changes nothing");
		attribute.Idempotent.Should().BeTrue(because: "the answer depends on the request alone");
		attribute.OpenWorld.Should().BeFalse(because: "the tool contacts no site");
		McpCoreToolProfile.IsResident(ResolveColumnTypesTool.ToolName).Should().BeFalse(
			because: "a host-side check must not grow the tools/list payload every session pays for");
	}

	[Test]
	[Description("Serializes one entry per requested text, in request order with repeats, to the exact agreed JSON.")]
	public void Resolve_ShouldReturnTheAgreedJson_WhenTextsAreMixed() {
		// Arrange
		ResolveColumnTypesArgs args = Bind("""{"types":["text50","date","nope","text50"," Short Text ","",null,"  "]}""");

		// Act
		string json = Serialize(_tool.Resolve(args));

		// Assert
		json.Should().Be(
			"""{"success":true,"resolved-types":[{"requested":"text50","type":"ShortText"},"""
			+ """{"requested":"date","type":"Date"},{"requested":"nope","supported":false},"""
			+ """{"requested":"text50","type":"ShortText"},{"requested":" Short Text ","type":"ShortText"},"""
			+ """{"requested":"","supported":false},{"requested":null,"supported":false},"""
			+ """{"requested":"  ","supported":false}]}""",
			because: "a host matches entries by position and text, so order, repeats and the echo are the contract, "
				+ "and a blank or null item is an unsupported entry rather than a failed call");
	}

	[TestCase("date", "Date")]
	[TestCase("time", "Time")]
	[TestCase("datetime", "DateTime")]
	[TestCase("float", "Float")]
	[TestCase("decimal", "Float")]
	[TestCase("decimal2", "Float")]
	[Description("Reports the type a text really asks for: each temporal type under its own name, and the one name several number texts share.")]
	public void Resolve_ShouldNameTheTypeTheWriteAsksFor(string requested, string expected) {
		// Arrange
		ResolveColumnTypesArgs args = new([requested]);

		// Act
		ResolveColumnTypesResponse response = _tool.Resolve(args);

		// Assert
		response.ResolvedTypes.Should().Equal([new ResolvedColumnType(requested, expected)],
			because: "the write path collapses this text, and the caller compares the answer with the read-back");
	}

	[Test]
	[Description("Answers every writable token and alias with exactly what the write resolver and the schema reads say.")]
	public void Resolve_ShouldAgreeWithTheSharedFunctions_ForEveryWritableText() {
		// Arrange
		string[] texts = EntitySchemaDesignerSupport.GetSupportedTypesList().Split(", ");
		IEnumerable<ResolvedColumnType> expected = texts.Select(text => {
			EntitySchemaDesignerSupport.TryResolveDataValueType(text, out int dataValueType);
			return new ResolvedColumnType(text, EntitySchemaDesignerSupport.GetFriendlyTypeName(dataValueType));
		});

		// Act
		ResolveColumnTypesResponse response = _tool.Resolve(new ResolveColumnTypesArgs(texts));

		// Assert
		texts.Should().HaveCountGreaterThan(50, because: "an empty vocabulary would make this comparison vacuous");
		response.ResolvedTypes.Should().Equal(expected,
			because: "a second type table inside the tool would drift from the writes and the reads it describes");
	}

	[TestCase("{}")]
	[TestCase("""{"types":null}""")]
	[TestCase("""{"types":[]}""")]
	[Description("Refuses a call without any type text.")]
	public void Resolve_ShouldRefuse_WhenTypesAreMissingOrEmpty(string payload) {
		// Arrange
		ResolveColumnTypesArgs args = Bind(payload);

		// Act
		ResolveColumnTypesResponse response = _tool.Resolve(args);

		// Assert
		response.Should().Be(new ResolveColumnTypesResponse(false, Error: "types is required and cannot be empty."),
			because: "an empty answer would read as 'nothing is unsupported'");
	}

	[Test]
	[Description("Refuses a null args object instead of throwing.")]
	public void Resolve_ShouldRefuse_WhenArgsAreNull() {
		// Act
		ResolveColumnTypesResponse response = _tool.Resolve(null);

		// Assert
		response.Success.Should().BeFalse(because: "there is nothing to resolve");
		response.Error.Should().Contain("types is required", because: "the refusal names the missing argument");
	}

	[Test]
	[Description("Accepts exactly the documented maximum and refuses one more, naming the limit and the count.")]
	public void Resolve_ShouldEnforceTheListCap_WhenTooManyTextsAreSent() {
		// Arrange
		string[] atLimit = [.. Enumerable.Repeat("text", ResolveColumnTypesTool.MaxTypes)];

		// Act
		ResolveColumnTypesResponse accepted = _tool.Resolve(new ResolveColumnTypesArgs(atLimit));
		ResolveColumnTypesResponse refused = _tool.Resolve(new ResolveColumnTypesArgs([.. atLimit, "text"]));

		// Assert
		accepted.ResolvedTypes.Should().HaveCount(500, because: "the limit itself is allowed");
		refused.Should().Be(
			new ResolveColumnTypesResponse(false, Error: "types takes at most 500 entries per call; 501 were sent."),
			because: "a partial answer would hide the texts that were left out");
	}

	[Test]
	[Description("Refuses an unknown argument, so a misspelled or environment argument is never dropped silently.")]
	public void Resolve_ShouldRefuse_WhenAnUnknownArgumentIsSent() {
		// Arrange
		ResolveColumnTypesArgs args = Bind("""{"types":["text"],"environmentName":"dev"}""");

		// Act
		ResolveColumnTypesResponse response = _tool.Resolve(args);

		// Assert
		response.Success.Should().BeFalse(because: "the caller believes the argument took effect");
		response.Error.Should().Be("Unknown args: 'environmentName'. Valid: types.",
			because: "the tool takes no environment, so it must not suggest another spelling of one");
	}

	[Test]
	[Description("States the limits of the answer in the contract a caller reads.")]
	public void Contract_ShouldStateWhatTheAnswerMeans_WhenRequested() {
		// Act
		ToolContractDefinition contract = new ToolContractGetTool()
			.GetToolContracts(new ToolContractGetArgs([ResolveColumnTypesTool.ToolName])).Tools!.Single();

		// Assert
		contract.Description.Should().Contain("not what the server stored",
			because: "only the read-back shows the stored type");
		contract.Description.Should().NotContain("DateTime",
			because: "date and time are types of their own, so the contract must not announce a shared one");
		contract.Description.Should().Contain("\"Float\"",
			because: "a caller must expect the name float, decimal and decimal2 share");
		contract.Description.Should().ContainAll(["package-name", "\"File\" column as \"Binary\""],
			because: "a read without the package reports another name, so a comparison with it would be a false mismatch");
		contract.Description.Should().Contain("release notes",
			because: "the returned names are a contract, and a caller needs to know how a rename is announced");
		contract.InputSchema.Required.Should().Equal(["types"], because: "types is the only argument");
		contract.OutputContract.SuccessField.Should().Be("success", because: "the answer is a success envelope");
	}

	private static ResolveColumnTypesArgs Bind(string json) =>
		JsonSerializer.Deserialize<ResolveColumnTypesArgs>(json, BindingsModule.CreateMcpSerializerOptions());

	private static string Serialize(ResolveColumnTypesResponse response) =>
		JsonSerializer.Serialize(response, BindingsModule.CreateMcpSerializerOptions());
}
