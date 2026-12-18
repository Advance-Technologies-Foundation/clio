using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.SubAgentDesigner;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.SubAgentDesigner;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SubAgentReaderTests {

	private static readonly Guid ChatModeId = Guid.Parse("326bba59-302a-4a5e-857c-2576e1a38ab0");
	private static readonly Guid OwnUId = Guid.Parse("c2222222-0000-4000-8000-000000000002");
	private static readonly Guid ProductUId = Guid.Parse("c2222222-0000-4000-8000-000000000003");
	private static readonly Guid ChatUId = Guid.Parse("e4444444-0000-4000-8000-000000000004");
	private static readonly Guid ReplacementUId = Guid.Parse("d3333333-0000-4000-8000-000000000003");
	private const string MaxSizeText = "c0f04627-4620-4bc0-84e5-9419dc8516b1";
	private const string LongText = "5ca35f10-a101-4c67-a96a-383da6afacfc";

	private IDataServiceRowReader _reader;
	private IPackageEditabilityCheck _editability;
	private ISubAgentCallerFinder _callers;
	private SubAgentReader _sut;
	private List<JsonObject> _schemas;
	private List<JsonObject> _intents;
	private List<JsonObject> _agents;
	private HashSet<string> _unreadableParameters;
	private List<JsonObject> _parameters;
	private List<JsonObject> _captions;
	private bool _intentIdFilterDropped;

	[SetUp]
	public void SetUp() {
		_reader = Substitute.For<IDataServiceRowReader>();
		_editability = Substitute.For<IPackageEditabilityCheck>();
		_editability.ReadSystemMaintainer().Returns("Customer");
		_editability.Evaluate(default, default, default, default).ReturnsForAnyArgs(call =>
			new PackageEditability(call.ArgAt<string>(1) == "Customer", "it is foreign"));
		_schemas = [
			Schema(OwnUId, "UsrAddressSplitter", SubAgentSchemaRows.IntentManagerName, false, "Custom", "Customer"),
			Schema(ProductUId, "SkillAddressSplitter", SubAgentSchemaRows.IntentManagerName, false, "CrtProduct", "Creatio"),
			Schema(ReplacementUId, "SkillAddressSplitter", SubAgentSchemaRows.IntentManagerName, true, "Custom", "Customer"),
			Schema(ChatUId, "UsrChat", SubAgentSchemaRows.IntentManagerName, false, "Custom", "Customer"),
			Schema(Guid.NewGuid(), "Account", "EntitySchemaManager", false, "CrtBase", "Creatio")
		];
		_agents = [];
		_unreadableParameters = [];
		_intents = [
			Intent(OwnUId, "UsrAddressSplitter", "Address splitter", SubAgentStatus.Active.LookupId, prompt: "Split it."),
			Intent(ProductUId, "SkillAddressSplitter", "Product splitter", SubAgentStatus.Deactivated.LookupId,
				prompt: "Replaced prompt."),
			Intent(ChatUId, "UsrChat", "Chat helper", SubAgentStatus.Active.LookupId, mode: ChatModeId)
		];
		_parameters = [
			Parameter(OwnUId, "FullAddress", "Full address", MaxSizeText, "InputParameters", "The address."),
			Parameter(OwnUId, "Zip", "Zip", LongText, "OutputParameters", "")
		];
		_captions = [CaptionRow("UsrAddressSplitter", "ru-RU", "Разделитель адреса")];
		_reader.Select(default, default, default, default, default, default, default).ReturnsForAnyArgs(call => {
			IReadOnlyDictionary<string, string> filter = call.ArgAt<IReadOnlyDictionary<string, string>>(2)
				?? new Dictionary<string, string>();
			return call.ArgAt<string>(0) switch {
				"SysSchema" when filter.TryGetValue("Name", out string name) => _schemas
					.Where(row => row["Name"]!.ToString().Contains(name, StringComparison.OrdinalIgnoreCase)).ToList(),
				"SysSchema" => _schemas
					.Where(row => row["ManagerName"]!.ToString() == filter["ManagerName"]).ToList(),
				"CopilotIntent" when !_intentIdFilterDropped && filter.TryGetValue("Id", out string id) => _intents
					.Where(row => row["Id"]!.ToString() == id).ToList(),
				"CopilotIntent" => _intents,
				"CopilotIntentParameter" when _unreadableParameters.Contains(filter["[CopilotIntent:Id:Intent].Id"]) =>
					throw new InvalidOperationException("The platform refused to read CopilotIntentParameter."),
				"CopilotIntentParameter" => _parameters
					.Where(row => row["Intent"]!.ToString() == filter["[CopilotIntent:Id:Intent].Id"]).ToList(),
				"SysLocalizableValue" => _captions,
				"CopilotAgent" => _agents,
				_ => (IReadOnlyList<JsonObject>)[]
			};
		});
		_callers = Substitute.For<ISubAgentCallerFinder>();
		_callers.FindCallers(default).ReturnsForAnyArgs([]);
		_sut = new SubAgentReader(_reader, _editability, _callers);
	}

	private static JsonObject Schema(Guid uId, string name, string manager, bool extendParent, string package,
		string maintainer) => new() {
		["UId"] = uId.ToString(), ["Name"] = name, ["ManagerName"] = manager,
		["ExtendParent"] = extendParent ? "true" : "false", ["SysPackageName"] = package,
		["SysPackageUId"] = Guid.NewGuid().ToString(), ["SysPackageMaintainer"] = maintainer,
		["SysPackageInstallType"] = "0"
	};

	private static JsonObject Lookup(Guid id) => new() { ["value"] = id.ToString(), ["displayValue"] = "" };

	private static JsonObject Intent(Guid id, string code, string caption, Guid status, Guid? mode = null,
		string prompt = null) => new() {
		["Id"] = id.ToString(), ["Code"] = code, ["Name"] = caption, ["Description"] = $"{caption} description",
		["Prompt"] = prompt, ["Type"] = Lookup(SubAgentSchemaRows.SkillTypeId), ["Mode"] = Lookup(mode ?? SubAgentSchemaRows.WorkflowsModeId),
		["Status"] = Lookup(status)
	};

	private static JsonObject Parameter(Guid intent, string code, string caption, string type, string collection,
		string description) => new() {
		["Intent"] = intent.ToString(), ["Code"] = code, ["Name"] = caption, ["DataValueTypeUId"] = type,
		["SourceCollection"] = collection, ["Description"] = description
	};

	private static JsonObject CaptionRow(string code, string culture, string value) => new() {
		["SysSchemaName"] = code, ["SysCultureName"] = culture, ["Value"] = value
	};

	[Test]
	[Description("A code reads the Sub-agent whole: prompt, description, writable package and typed parameters split into inputs and outputs.")]
	public void Get_Should_Read_One_SubAgent_With_Prompt_And_Parameters() {
		// Arrange
		var args = new GetSubAgentArgs("dev", " UsrAddressSplitter ");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent exists");
		SubAgentDetails subAgent = result.SubAgent;
		subAgent.Should().NotBeNull(because: "a code returns one Sub-agent");
		subAgent.Prompt.Should().Be("Split it.", because: "an agent reads the prompt before replacing it");
		subAgent.Description.Should().Be("Address splitter description", because: "the description is replaced whole too");
		subAgent.Package.Should().Be("Custom", because: "the package is the root schema's");
		subAgent.Writable.Should().BeTrue(because: "Custom is writable, so modify needs no package-name");
		subAgent.Status.Should().Be("Active", because: "the status is named as the tools take it");
		subAgent.Inputs.Should().ContainSingle(because: "the stored inputs are listed")
			.Which.Should().Be(new SubAgentParameterView("FullAddress", "MaxSizeText", "Full address", "The address."),
				because: "an input carries its type, caption and description");
		subAgent.Outputs.Should().ContainSingle(because: "the stored outputs are listed")
			.Which.Should().Be(new SubAgentParameterView("Zip", "LongText", "Zip"),
				because: "an empty description is left out");
		subAgent.Replacements.Should().BeNull(because: "the Sub-agent has no replacement");
		result.Callers.Should().BeEmpty(because: "no process calls the Sub-agent");
		result.Notices.Should().ContainSingle(because: "only the callers scan needs explaining")
			.Which.Should().Contain("No Call Creatio.ai element", because: "the agent learns before a change that no process "
				+ "calls it").And.Contain("Freedom UI pages", because: "the scan does not cover pages and code");
		_reader.DidNotReceive().Select("SysLocalizableValue", Arg.Any<IReadOnlyList<string>>(),
			Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(),
			Arg.Any<RowFilterComparison>());
	}

	[Test]
	[Description("A product Sub-agent reads as not writable, with its replacements listed and the values in effect explained.")]
	public void Get_Should_Report_A_Product_SubAgent_And_Its_Replacements() {
		// Arrange
		var args = new GetSubAgentArgs("dev", "SkillAddressSplitter");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeTrue(because: "the product Sub-agent exists");
		result.SubAgent.Writable.Should().BeFalse(because: "a read-only package is changed through a replacement");
		result.SubAgent.UId.Should().Be(ProductUId.ToString(), because: "the UId is the product Sub-agent's, not the replacement's");
		result.SubAgent.Prompt.Should().Be("Replaced prompt.", because: "the values are those in effect");
		result.SubAgent.Status.Should().Be("Deactivated", because: "the status lookup is read");
		result.SubAgent.Replacements.Should().ContainSingle(because: "the replacement in Custom is listed")
			.Which.Should().Be(new SubAgentPackageRef(ReplacementUId.ToString(), "Custom"),
				because: "a replacement is named by UId and package");
		result.Notices.Should().HaveCount(3,
			because: "the product package, the replacement and the callers scan need explaining");
		result.Notices.Should().Contain(notice => notice.Contains("package-name")
				&& notice.Contains("the read-only package 'CrtProduct' (maintainer 'Creatio')"),
			because: "the agent learns the package and its maintainer, and that modify-sub-agent needs a writable package-name");
		result.Notices.Should().Contain(notice => notice.Contains("'SkillAddressSplitter' is replaced in 'Custom'")
				&& notice.Contains("the replacement's, not the original's"),
			because: "the user learns that the prompt shown under the product package is the replacement's");
	}

	[Test]
	[Description("A user who may read Sub-agents but not the Maintainer setting still reads one, as not writable, with a notice naming the rights a change needs.")]
	public void Get_Should_Read_A_SubAgent_When_The_Maintainer_Setting_Cannot_Be_Read() {
		// Arrange
		_editability.ReadSystemMaintainer()
			.Returns(_ => throw new InvalidOperationException("Current user does not have permissions for the \"SysSettingsValue\" object"));

		// Act
		SubAgentReadResult result = _sut.Get(new GetSubAgentArgs("dev", "UsrAddressSplitter"));

		// Assert
		result.Success.Should().BeTrue(because: "reading a Sub-agent does not need the Maintainer setting");
		result.SubAgent.Prompt.Should().Be("Split it.", because: "the Sub-agent is read whole");
		result.SubAgent.Writable.Should().BeFalse(because: "a package that cannot be checked is not reported as writable");
		result.Notices.Should().Contain(notice => notice.Contains("could not be checked, so writable reads false")
				&& notice.Contains("CanManageSolution"),
			because: "the user learns why writable is false and which right a change needs");
		result.Notices.Should().NotContain(notice => notice.Contains("read-only package"),
			because: "the package is not known to be read-only");
	}

	[Test]
	[Description("A list read by a user who may not read the Maintainer setting shows every Sub-agent as not writable, with one notice.")]
	public void Get_Should_List_SubAgents_When_The_Maintainer_Setting_Cannot_Be_Read() {
		// Arrange
		_editability.ReadSystemMaintainer()
			.Returns(_ => throw new InvalidOperationException("Current user does not have permissions for the \"SysSettingsValue\" object"));

		// Act
		SubAgentReadResult result = _sut.Get(new GetSubAgentArgs("dev"));

		// Assert
		result.Success.Should().BeTrue(because: "listing Sub-agents does not need the Maintainer setting");
		result.SubAgents.Should().HaveCount(2, because: "both Workflows Sub-agents are listed");
		result.SubAgents.Should().OnlyContain(item => !item.Writable,
			because: "a package that cannot be checked is not reported as writable");
		result.Notices.Should().ContainSingle(notice => notice.Contains("could not be checked, so writable reads false"),
			because: "one notice explains the whole list");
	}

	[TestCase("Account", "the object 'Account'")]
	[TestCase("UsrNothing", "No Sub-agent has the code 'UsrNothing'")]
	[TestCase("UsrChat", "Workflows Sub-agents only")]
	[Description("A code that is another schema, no schema or a Prompt agents Sub-agent is refused with what it is.")]
	public void Get_Should_Refuse_A_Code_That_Is_Not_A_Workflows_SubAgent(string code, string expected) {
		// Arrange
		var args = new GetSubAgentArgs("dev", code);

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeFalse(because: "only a Workflows Sub-agent is read");
		result.Error.Should().Contain(expected, because: "the refusal says what the code is");
		result.SubAgent.Should().BeNull(because: "nothing was read");
	}

	[Test]
	[Description("A code with a list filter is refused before anything is read.")]
	public void Get_Should_Refuse_A_Code_With_A_Filter() {
		// Arrange
		var args = new GetSubAgentArgs("dev", "UsrAddressSplitter", Status: "Active");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeFalse(because: "a filter would be ignored silently");
		result.Error.Should().Contain("leave them out when code is given", because: "the refusal says how to call");
		_reader.DidNotReceiveWithAnyArgs().Select(default, default, default, default, default, default, default);
	}

	[Test]
	[Description("Without a code the list holds the Workflows Sub-agents only, sorted by code, without prompt, with the packages that replace one and each one's inputs and outputs, read one Sub-agent at a time.")]
	public void Get_Should_List_Workflows_SubAgents() {
		// Arrange
		var args = new GetSubAgentArgs("dev");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeTrue(because: "the list was read");
		result.SubAgents.Select(item => item.Code).Should().Equal(["SkillAddressSplitter", "UsrAddressSplitter"],
			because: "a Prompt agents Sub-agent is left out and the list is sorted by code");
		SubAgentSummary product = result.SubAgents[0];
		product.Package.Should().Be("CrtProduct", because: "the package is the root schema's");
		product.Writable.Should().BeFalse(because: "the product package is not writable");
		product.ReplacedIn.Should().Equal(["Custom"], because: "the replacement's package is named");
		result.SubAgents[1].ReplacedIn.Should().BeNull(because: "a Sub-agent without replacements names none");
		result.SubAgents[1].Inputs.Select(input => $"{input.Name}:{input.Type}").Should().Equal(["FullAddress:MaxSizeText"],
			because: "the list shows each Sub-agent's inputs with their types");
		result.SubAgents[1].Outputs.Select(output => output.Name).Should().Equal(["Zip"],
			because: "the list shows each Sub-agent's outputs");
		result.SubAgents[1].Inputs[0].Caption.Should().BeNull(because: "the list keeps to name and type");
		product.Inputs.Should().BeEmpty(because: "a Sub-agent without parameters lists none");
		_reader.Received(2).Select("CopilotIntentParameter", Arg.Any<IReadOnlyList<string>>(),
			Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(),
			Arg.Any<RowFilterComparison>());
	}

	[TestCase("адрес", null, null, new[] { "UsrAddressSplitter" })]
	[TestCase("splitter", null, null, new[] { "SkillAddressSplitter", "UsrAddressSplitter" })]
	[TestCase(null, "custom", null, new[] { "SkillAddressSplitter", "UsrAddressSplitter" })]
	[TestCase(null, "CrtProduct", null, new[] { "SkillAddressSplitter" })]
	[TestCase(null, null, "deactivated", new[] { "SkillAddressSplitter" })]
	[TestCase("splitter", "Custom", "Active", new[] { "UsrAddressSplitter" })]
	[Description("search matches the code or a caption in any culture, package-name matches the root or a replacement package, status the lookup; all ignore case and combine.")]
	public void Get_Should_Filter_The_List(string search, string package, string status, string[] expected) {
		// Arrange
		var args = new GetSubAgentArgs("dev", Search: search, PackageName: package, Status: status);

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeTrue(because: "the filters are valid");
		result.SubAgents.Select(item => item.Code).Should().Equal(expected, because: "only matching Sub-agents are listed");
	}

	[Test]
	[Description("An unknown status is refused before anything is read, naming the valid ones.")]
	public void Get_Should_Refuse_An_Unknown_Status() {
		// Arrange
		var args = new GetSubAgentArgs("dev", Status: "Published");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeFalse(because: "the status names no Sub-agent status");
		result.Error.Should().Contain("Active, InDevelopment, Deactivated", because: "the refusal lists the valid statuses");
		_reader.DidNotReceiveWithAnyArgs().Select(default, default, default, default, default, default, default);
	}

	[TestCase("%")]
	[TestCase("Usr_%")]
	[TestCase("UsrAVeryLongSubAgentCodeThatPassesTheLimitOf41")]
	[Description("A code that is not a valid Sub-agent code is refused before it reaches the LIKE filter of the schema read.")]
	public void Get_Should_Refuse_An_Invalid_Code_Before_Reading(string code) {
		// Arrange
		var args = new GetSubAgentArgs("dev", code);

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeFalse(because: "a wildcard or an over-long code names no Sub-agent");
		result.Error.Should().Contain("code", because: "the refusal names the code rule");
		_reader.DidNotReceiveWithAnyArgs().Select(default, default, default, default, default, default, default);
	}

	[Test]
	[Description("When the CopilotIntent read ignores the Id filter and returns every row, the Sub-agent's own row is still the one shown.")]
	public void Get_Should_Take_The_Row_Of_The_SubAgent_When_The_Id_Filter_Is_Dropped() {
		// Arrange
		_intentIdFilterDropped = true;
		var args = new GetSubAgentArgs("dev", "UsrAddressSplitter");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent's row is among the rows returned");
		result.SubAgent.Prompt.Should().Be("Split it.",
			because: "another Sub-agent's prompt would be sent back whole to modify-sub-agent");
		result.SubAgent.Caption.Should().Be("Address splitter", because: "the row is matched by Id");
	}

	[Test]
	[Description("A Sub-agent schema whose CopilotIntent row cannot be found is refused rather than read as empty.")]
	public void Get_Should_Refuse_When_The_Intent_Row_Is_Missing() {
		// Arrange
		_intents.RemoveAll(row => row["Id"]!.ToString() == OwnUId.ToString());
		var args = new GetSubAgentArgs("dev", "UsrAddressSplitter");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeFalse(because: "there is nothing to show");
		result.Error.Should().Contain("does not list 'UsrAddressSplitter' as a Sub-agent",
			because: "the refusal says Creatio.ai has no Sub-agent record for it");
	}

	[Test]
	[Description("A code of a Creatio.ai Agent is refused as an Agent, not as a Sub-agent that could not be read.")]
	public void Get_Should_Name_An_Agent() {
		// Arrange
		_intents.RemoveAll(row => row["Id"]!.ToString() == OwnUId.ToString());
		_agents.Add(new JsonObject { ["Id"] = OwnUId.ToString() });
		var args = new GetSubAgentArgs("dev", "UsrAddressSplitter");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeFalse(because: "an Agent is not a Sub-agent");
		result.Error.Should().Contain("is a Creatio.ai Agent",
			because: "the user learns why the code is refused instead of retrying a read");
	}

	[Test]
	[Description("Replacements without the Sub-agent they replace are named, not reported as no Sub-agent at all.")]
	public void Get_Should_Name_Replacements_Without_A_Root() {
		// Arrange
		_schemas.RemoveAll(row => row["UId"]!.ToString() == ProductUId.ToString());
		var args = new GetSubAgentArgs("dev", "SkillAddressSplitter");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeFalse(because: "there is no Sub-agent to read");
		result.Error.Should().Contain("replacements in 'Custom'",
			because: "the list shows the code, so the read must not send the agent back to the list");
	}

	[Test]
	[Description("A listed Sub-agent with no root schema row has no package and is not writable.")]
	public void Get_Should_List_A_SubAgent_Without_A_Root_As_Not_Writable() {
		// Arrange
		_schemas.RemoveAll(row => row["UId"]!.ToString() == OwnUId.ToString());
		var args = new GetSubAgentArgs("dev", Search: "UsrAddress");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		SubAgentSummary item = result.SubAgents.Should().ContainSingle(because: "the CopilotIntent row is still listed").Subject;
		item.Package.Should().BeNull(because: "no schema row names the package");
		item.Writable.Should().BeFalse(because: "an unknown package is never reported writable");
	}

	[Test]
	[Description("A code read lists the processes that call the Sub-agent or its replacements, so a change can be weighed before it is saved.")]
	public void Get_Should_List_The_Callers_Of_The_SubAgent_And_Its_Replacements() {
		// Arrange
		var caller = new SubAgentCaller("UsrFillZip", "Fill zip", "Custom", 1, true, true, ["CallSplitter"]);
		_callers.FindCallers(default).ReturnsForAnyArgs([caller]);
		var args = new GetSubAgentArgs("dev", "SkillAddressSplitter");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Callers.Should().ContainSingle(because: "the calling process is listed")
			.Which.Should().Be(caller, because: "the caller is returned as the scan found it");
		_callers.Received(1).FindCallers(Arg.Is<IReadOnlyCollection<Guid>>(uIds =>
			uIds.Count == 2 && uIds.Contains(ProductUId) && uIds.Contains(ReplacementUId)));
		result.Notices.Should().Contain(notice => notice.Contains("1 process version(s)"),
			because: "the notice counts the callers");
	}

	[Test]
	[Description("A read whose caller scan fails still answers, with the callers unknown rather than none.")]
	public void Get_Should_Report_Unknown_Callers_When_The_Scan_Fails() {
		// Arrange
		_callers.FindCallers(default).ReturnsForAnyArgs<IReadOnlyList<SubAgentCaller>>(
			_ => throw new InvalidOperationException("The platform refused to read SysSchema."));
		var args = new GetSubAgentArgs("dev", "UsrAddressSplitter");

		// Act
		SubAgentReadResult result = _sut.Get(args);

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent itself was read");
		result.Callers.Should().BeNull(because: "callers that could not be listed are unknown, not none");
		result.Notices.Should().ContainSingle(notice => notice.Contains("unknown, not none"),
			because: "the agent must not tell the user that nothing calls it");
	}

	[Test]
	[Description("A refused read of the Sub-agent tables says to repeat the call, since it can fail while another Sub-agent is saved.")]
	public void Get_Should_Advise_Repeating_A_Refused_Intent_Read() {
		// Arrange
		_reader.Select("CopilotIntent", default, default, default, default, default, default).ReturnsForAnyArgs(
			call => call.ArgAt<string>(0) == "CopilotIntent"
				? throw new InvalidOperationException("The platform refused to read CopilotIntent.")
				: (IReadOnlyList<JsonObject>)_schemas);
		var args = new GetSubAgentArgs("dev");

		// Act
		Action act = () => _sut.Get(args);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the read was refused")
			.WithMessage("*repeat the call once, a few seconds later*", because: "the refusal says what to do");
	}

	[Test]
	[Description("A Sub-agent whose parameters cannot be read is listed without them, with a notice, rather than failing the list.")]
	public void Get_Should_List_A_SubAgent_Whose_Parameters_Cannot_Be_Read() {
		// Arrange
		_unreadableParameters.Add(ProductUId.ToString());

		// Act
		SubAgentReadResult result = _sut.Get(new GetSubAgentArgs("dev"));

		// Assert
		result.Success.Should().BeTrue(because: "one unread Sub-agent does not fail the list");
		result.SubAgents.Single(item => item.Code == "SkillAddressSplitter").Inputs.Should().BeNull(
			because: "parameters that could not be read are absent, not empty");
		result.SubAgents.Single(item => item.Code == "UsrAddressSplitter").Inputs.Should().NotBeEmpty(
			because: "the other Sub-agent's parameters are read");
		result.Notices.Should().ContainSingle(notice => notice.Contains("'SkillAddressSplitter' could not be read"),
			because: "the notice names the Sub-agent to read by code");
	}

	[Test]
	[Description("Past the limit, listed Sub-agents carry no parameters and a notice says how to narrow the list.")]
	public void Get_Should_Read_Parameters_Of_The_First_Fifty_SubAgents_Only() {
		// Arrange
		for (int index = 0; index < SubAgentReader.ParameterListLimit; index++) {
			Guid uId = Guid.NewGuid();
			string code = $"UsrBulk{index:D2}";
			_schemas.Add(Schema(uId, code, SubAgentSchemaRows.IntentManagerName, false, "Custom", "Customer"));
			_intents.Add(Intent(uId, code, $"Bulk {index}", SubAgentStatus.Active.LookupId));
		}

		// Act
		SubAgentReadResult result = _sut.Get(new GetSubAgentArgs("dev"));

		// Assert
		result.SubAgents.Should().HaveCount(SubAgentReader.ParameterListLimit + 2, because: "the list itself is whole");
		result.SubAgents.Count(item => item.Inputs is null).Should().Be(2,
			because: "only the first fifty Sub-agents cost a parameter read");
		result.Notices.Should().ContainSingle(notice => notice.Contains("first 50 of 52"),
			because: "the notice says the parameters stop at the limit");
	}

	[Test]
	[Description("A callers scan that outlasts its budget leaves the callers unknown, with a notice, and the Sub-agent is still read.")]
	public void Get_Should_Report_Unknown_Callers_When_The_Scan_Is_Too_Slow() {
		// Arrange
		using var release = new System.Threading.ManualResetEventSlim();
		_callers.FindCallers(default).ReturnsForAnyArgs(_ => {
			release.Wait(TimeSpan.FromSeconds(5));
			return [];
		});

		// Act
		SubAgentReadResult result = _sut.Get(new GetSubAgentArgs("dev", "UsrAddressSplitter"), TimeSpan.FromMilliseconds(50));
		release.Set();

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent itself was read");
		result.SubAgent.Prompt.Should().Be("Split it.", because: "the prompt does not wait for the scan");
		result.Callers.Should().BeNull(because: "callers not listed in time are unknown, not none");
		result.Notices.Should().Contain(notice => notice.Contains("were not listed within"),
			because: "the notice says the scan ran out of time");
	}

	[Test]
	[Description("A read with no callers budget, as the CLI's, waits for the whole scan: its process ends with the answer, so an abandoned scan would never fill the cache.")]
	public void Get_Should_Wait_For_The_Whole_Scan_When_No_Budget_Is_Given() {
		// Arrange
		var caller = new SubAgentCaller("UsrAccountProcess", "Account process", "Custom", 1, true, true, ["Call Creatio.ai 1"]);
		using var release = new System.Threading.ManualResetEventSlim();
		_callers.FindCallers(default).ReturnsForAnyArgs(_ => {
			release.Wait(TimeSpan.FromSeconds(5));
			return [caller];
		});
		// The scan is held well past the 50 ms an MCP budget in the other test allows.
		using var releaser = new System.Threading.Timer(_ => release.Set(), null, TimeSpan.FromMilliseconds(200),
			System.Threading.Timeout.InfiniteTimeSpan);

		// Act
		SubAgentReadResult result = _sut.Get(new GetSubAgentArgs("dev", "UsrAddressSplitter"));

		// Assert
		result.Callers.Should().ContainSingle(because: "the read waited for the scan however long it took")
			.Which.Should().Be(caller, because: "the scan's answer is returned");
		result.Notices.Should().NotContain(notice => notice != null && notice.Contains("were not listed within"),
			because: "no budget was given, so none ran out");
	}
}
