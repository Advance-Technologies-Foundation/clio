using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.Localization;
using Clio.Command.SubAgentDesigner;
using Clio.Command.WebServiceDesigner;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.SubAgentDesigner;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SubAgentDesignerTests {

	private static readonly Guid CustomUId = Guid.Parse("a00051f4-cde3-4f3f-b08e-c5ad1a5c735a");
	private static readonly Guid ProductPackageUId = Guid.Parse("b1111111-0000-4000-8000-000000000001");
	private static readonly Guid StoredUId = Guid.Parse("c2222222-0000-4000-8000-000000000002");
	private static readonly Guid ReplacementUId = Guid.Parse("d3333333-0000-4000-8000-000000000003");
	private const string MaxSizeText = "c0f04627-4620-4bc0-84e5-9419dc8516b1";
	private const string LongText = "5ca35f10-a101-4c67-a96a-383da6afacfc";
	private const string ShortText = "8b3f29bb-ea14-4ce5-a5c5-293a929b6ba2";

	private ISubAgentDesignerClient _client;
	private IDataServiceRowReader _reader;
	private ICreatioCultureCatalog _cultures;
	private IPrimaryCultureReader _primaryCulture;
	private IRetryDelay _retryDelay;
	private List<JsonObject> _schemas;
	private Func<List<JsonObject>> _schemaRead;
	private IWebServicePrefixReader _prefix;
	private IPackageEditabilityCheck _editability;
	private ICreatioRightsClient _rights;
	private ISubAgentCallerFinder _callers;
	private Clio.Command.SubAgentDesigner.SubAgentDesigner _sut;
	private Dictionary<string, Func<IReadOnlyDictionary<string, string>, IReadOnlyList<JsonObject>>> _tables;
	private List<JsonObject> _saved;
	private JsonObject _stored;
	private bool _readFails;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<ISubAgentDesignerClient>();
		_reader = Substitute.For<IDataServiceRowReader>();
		_cultures = Substitute.For<ICreatioCultureCatalog>();
		_primaryCulture = Substitute.For<IPrimaryCultureReader>();
		_retryDelay = Substitute.For<IRetryDelay>();
		_cultures.GetCultures().Returns([
			new CreatioCulture("en-US", true), new CreatioCulture("ru-RU", true), new CreatioCulture("de-DE", false)
		]);
		_primaryCulture.Read().Returns(new PrimaryCultureResult("en-US", null));
		_schemas = [];
		_schemaRead = null;
		_prefix = Substitute.For<IWebServicePrefixReader>();
		_editability = Substitute.For<IPackageEditabilityCheck>();
		_rights = Substitute.For<ICreatioRightsClient>();
		_callers = Substitute.For<ISubAgentCallerFinder>();
		_prefix.Read().Returns("Usr");
		_editability.ReadSystemMaintainer().Returns("Customer");
		_editability.Evaluate(default, default, default, default).ReturnsForAnyArgs(call =>
			new PackageEditability(call.ArgAt<string>(1) == "Customer" && call.ArgAt<int>(2) == 0, "it is foreign"));
		_rights.GetCanExecuteOperation(default, default).ReturnsForAnyArgs(true);
		_callers.FindCallers(default).ReturnsForAnyArgs([]);
		_tables = new() {
			["SysPackage"] = filter => new[] {
				Row(("UId", CustomUId.ToString()), ("Name", "Custom"), ("Maintainer", "Customer"), ("InstallType", "0")),
				Row(("UId", ProductPackageUId.ToString()), ("Name", "CrtProduct"), ("Maintainer", "Creatio"),
					("InstallType", "1"))
			}.Where(row => string.Equals(row["Name"]!.ToString(), filter["Name"], StringComparison.OrdinalIgnoreCase))
				.ToList(),
			["SysSchema"] = filter => (_schemaRead?.Invoke() ?? _schemas)
				.Where(row => row["Name"]!.ToString().Contains(filter["Name"], StringComparison.OrdinalIgnoreCase))
				.ToList(),
			["CopilotIntent"] = _ => [],
			["SysLocalizableValue"] = _ => [],
			["SysAdminOperation"] = _ => [Row(("Id", Guid.NewGuid().ToString()))],
			["CopilotIntentParameter"] = _ => [],
			// The save makes the replacement's package depend on the package of the schema it extends.
			["SysPackageDependency"] = _ => _saved.Count == 0 ? [] : [Row(("DependOnPackage.Name", "CrtProduct"))]
		};
		_reader.Select(default, default, default, default, default, default, default).ReturnsForAnyArgs(call =>
			_tables.TryGetValue(call.ArgAt<string>(0), out var table)
				? table(call.ArgAt<IReadOnlyDictionary<string, string>>(2) ?? new Dictionary<string, string>())
				: []);
		_client.CreateNewSchema(default, default, default).ReturnsForAnyArgs(call => new JsonObject {
			["uId"] = call.ArgAt<Guid>(1).ToString(), ["name"] = "UsrCopilotIntent_1a2b3c4",
			["caption"] = new JsonArray(
				new JsonObject { ["cultureName"] = "en-US", ["value"] = "CopilotIntent_1a2b3c4" },
				new JsonObject { ["cultureName"] = "ru-RU", ["value"] = "CopilotIntent_1a2b3c4" }),
			["package"] = new JsonObject { ["uId"] = call.ArgAt<Guid>(0).ToString(), ["name"] = "Custom" },
			["mode"] = "Chat", ["status"] = "InDevelopment", ["type"] = "Skill", ["useDefaultSystemPrompt"] = true
		});
		_saved = [];
		_client.When(client => client.SaveSchema(Arg.Any<JsonObject>()))
			.Do(call => _saved.Add((JsonObject)call.Arg<JsonObject>().DeepClone()));
		_readFails = false;
		_client.GetSchema(default, default).ReturnsForAnyArgs(_ => _readFails
			? throw new InvalidOperationException("NullReferenceException")
			: _saved.LastOrDefault() is { } last ? (JsonObject)last.DeepClone() : (JsonObject)_stored!.DeepClone());
		_client.GetActiveApiSchemas().Returns(call =>
			new SubAgentListAnswer(true, null, _saved.Select(item => Guid.Parse(item["uId"]!.ToString())).ToList()));
		_sut = new Clio.Command.SubAgentDesigner.SubAgentDesigner(_client, _reader, _prefix, _editability, _callers,
			new SubAgentCultureResolver(_cultures, _primaryCulture),
			new SubAgentSaveFollowUp(_client, _reader, _rights, _retryDelay));
	}

	private static JsonObject Row(params (string Key, string Value)[] values) {
		var row = new JsonObject();
		foreach ((string key, string value) in values) {
			row[key.Replace(".", string.Empty)] = value;
		}
		return row;
	}

	private static JsonObject Schema(Guid uId, string name, string manager, bool extendParent, string package,
		Guid packageUId, string maintainer, int installType) =>
		Row(("UId", uId.ToString()), ("Name", name), ("ManagerName", manager),
			("ExtendParent", extendParent ? "true" : "false"), ("SysPackage.Name", package),
			("SysPackage.UId", packageUId.ToString()), ("SysPackage.Maintainer", maintainer),
			("SysPackage.InstallType", installType.ToString()));

	private static JsonObject Lookup(Guid id) => new() { ["value"] = id.ToString(), ["displayValue"] = "" };

	private static JsonObject IntentRow(string code, Guid status, Guid? mode = null, Guid? id = null) => new() {
		["Id"] = (id ?? Guid.NewGuid()).ToString(), ["Code"] = code,
		["Type"] = Lookup(SubAgentSchemaRows.SkillTypeId),
		["Mode"] = Lookup(mode ?? SubAgentSchemaRows.WorkflowsModeId),
		["Status"] = Lookup(status)
	};

	private static JsonObject CaptionRow(string code, string culture, string value) =>
		Row(("SysSchema.Name", code), ("SysCulture.Name", culture), ("Value", value));

	private static CreateSubAgentArgs CreateArgs(string code = "UsrAddressSplitter", string caption = "Address splitter",
		string status = null, IReadOnlyList<SubAgentParameterArg> inputs = null,
		IReadOnlyList<SubAgentParameterArg> outputs = null, string package = "Custom") =>
		new("dev", package, code, caption, "Split [#FullAddress#].", "Splits an address.", status,
			inputs ?? [new SubAgentParameterArg("FullAddress", "MaxSizeText")],
			outputs ?? [new SubAgentParameterArg("Zip", "Text (500)")]);

	private void GivenStoredSubAgent(string packageName = "Custom", string maintainer = "Customer", int installType = 0,
		Guid? packageUId = null, params JsonObject[] extraRows) {
		_schemas = [
			Schema(StoredUId, "UsrAddressSplitter", "CopilotIntentSchemaManager", false, packageName,
				packageUId ?? CustomUId, maintainer, installType),
			.. extraRows
		];
		_tables["CopilotIntent"] = filter => filter is { Count: > 0 }
			? [IntentRow("UsrAddressSplitter", SubAgentStatus.Active.LookupId, id: StoredUId)]
			: [IntentRow("UsrAddressSplitter", SubAgentStatus.Active.LookupId, id: StoredUId)];
		_tables["CopilotIntentParameter"] = _ => [
			Row(("Code", "FullAddress"), ("SourceCollection", "InputParameters"), ("DataValueTypeUId", ShortText)),
			Row(("Code", "Zip"), ("SourceCollection", "OutputParameters"), ("DataValueTypeUId", LongText))
		];
		_stored = new JsonObject {
			["uId"] = StoredUId.ToString(), ["name"] = "UsrAddressSplitter",
			["caption"] = new JsonArray(
				new JsonObject { ["cultureName"] = "en-US", ["value"] = "Address splitter" },
				new JsonObject { ["cultureName"] = "ru-RU", ["value"] = "Разделитель адреса" }),
			["package"] = new JsonObject { ["uId"] = (packageUId ?? CustomUId).ToString(), ["name"] = packageName },
			["mode"] = "API", ["status"] = "Active", ["type"] = "Skill", ["prompt"] = "Old prompt",
			["intentDescription"] = "Old description", ["llmModel"] = "gpt-x",
			["responseFormatJsonSchema"] = "{\"type\":\"object\"}",
			["inputParameters"] = new JsonArray(new JsonObject {
				["uId"] = "e1111111-0000-4000-8000-000000000001", ["name"] = "FullAddress",
				["dataValueTypeUId"] = ShortText,
				["caption"] = new JsonArray(new JsonObject { ["cultureName"] = "ru-RU", ["value"] = "Адрес" }),
				["description"] = "The address"
			}),
			["outputParameters"] = new JsonArray(new JsonObject {
				["uId"] = "e1111111-0000-4000-8000-000000000002", ["name"] = "Zip", ["dataValueTypeUId"] = LongText,
				["caption"] = new JsonArray(new JsonObject { ["cultureName"] = "en-US", ["value"] = "Zip" }),
				["description"] = ""
			})
		};
	}

	#region Create

	[Test]
	[Description("A create without the package, caption, prompt or description is refused before any designer call, naming each missing field.")]
	public void Create_Should_Refuse_Missing_Fields_Before_Any_Designer_Call() {
		// Arrange
		var args = new CreateSubAgentArgs("dev", null, "UsrX", " ", null, "", null);

		// Act
		SubAgentResult result = _sut.Create(args);

		// Assert
		result.Success.Should().BeFalse(because: "every required field must be present");
		result.Error.Should().Contain("package-name is required", because: "the package is required")
			.And.Contain("caption is required", because: "the caption is required")
			.And.Contain("prompt is required", because: "the prompt is required")
			.And.Contain("description is required", because: "the refusal names every missing field at once");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[TestCase("usrAddress")]
	[TestCase("AddressSplitter")]
	[Description("A code without the schema-name prefix, compared case-sensitively as the platform does, is refused before CreateNewSchema writes any rights.")]
	public void Create_Should_Refuse_Code_Without_The_Prefix(string code) {
		// Arrange
		CreateSubAgentArgs args = CreateArgs(code);

		// Act
		SubAgentResult result = _sut.Create(args);

		// Assert
		result.Success.Should().BeFalse(because: "the platform refuses a code without the prefix");
		result.Error.Should().Contain("prefix 'Usr'", because: "the refusal names the prefix to use");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("A code that any schema uses, of any type and in any package, is refused and the refusal names that schema.")]
	public void Create_Should_Refuse_A_Code_Used_By_Another_Schema() {
		// Arrange
		_schemas = [
			Schema(Guid.NewGuid(), "USRADDRESSSPLITTER", "EntitySchemaManager", false, "Custom", CustomUId, "Customer", 0)
		];

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeFalse(because: "two schemas of one code break the package export");
		result.Error.Should().Contain("the object 'USRADDRESSSPLITTER' in package 'Custom'",
			because: "the refusal names the schema, its type and package");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("A create into a read-only package is refused with the editability reason, before any designer call.")]
	public void Create_Should_Refuse_A_Package_That_Is_Not_Writable() {
		// Act
		SubAgentResult result = _sut.Create(CreateArgs(package: "CrtProduct"));

		// Assert
		result.Success.Should().BeFalse(because: "a new Sub-agent goes into a writable package only");
		result.Error.Should().Contain("Package 'CrtProduct' cannot receive the Sub-agent: it is foreign",
			because: "the refusal says why the package is not writable");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("A caption another Active Workflows Sub-agent shows in some active culture, through the default-culture fallback and ignoring case and spaces, is refused.")]
	public void Create_Should_Refuse_A_Caption_Another_SubAgent_Shows_In_Any_Culture() {
		// Arrange
		_tables["CopilotIntent"] = _ => [
			IntentRow("UsrOther", SubAgentStatus.InDevelopment.LookupId)
		];
		_tables["SysLocalizableValue"] = _ => [CaptionRow("UsrOther", "en-US", " address SPLITTER ")];

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeFalse(because: "a duplicate caption breaks the element's Sub-agent list");
		result.Error.Should().Contain("'UsrOther'", because: "the refusal names the Sub-agent that has the caption");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("A caption equal to that of a Deactivated or a Prompt agents Sub-agent is allowed: neither is in the element's list.")]
	public void Create_Should_Allow_A_Caption_Only_Unlisted_SubAgents_Use() {
		// Arrange
		_tables["CopilotIntent"] = _ => [
			IntentRow("UsrOff", SubAgentStatus.Deactivated.LookupId),
			IntentRow("UsrChat", SubAgentStatus.Active.LookupId, mode: Guid.NewGuid())
		];
		_tables["SysLocalizableValue"] = _ => [
			CaptionRow("UsrOff", "en-US", "Address splitter"), CaptionRow("UsrChat", "en-US", "Address splitter")
		];

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeTrue(because: "only Active and In development Workflows Sub-agents are compared");
	}

	[Test]
	[Description("A Deactivated Sub-agent is saved without the caption check: it is not in the element's list.")]
	public void Create_Should_Skip_The_Caption_Check_For_A_Deactivated_SubAgent() {
		// Arrange
		_tables["CopilotIntent"] = _ => [IntentRow("UsrOther", SubAgentStatus.Active.LookupId)];
		_tables["SysLocalizableValue"] = _ => [CaptionRow("UsrOther", "en-US", "Address splitter")];

		// Act
		SubAgentResult result = _sut.Create(CreateArgs(status: "Deactivated"));

		// Assert
		result.Success.Should().BeTrue(because: "a Deactivated Sub-agent cannot break the list");
		_saved.Single()["status"]!.ToString().Should().Be("Deactivated", because: "the status is saved as given");
	}

	[Test]
	[Description("A bare Text type, a collection output and a duplicate parameter name are refused together, before any designer call.")]
	public void Create_Should_Refuse_Ambiguous_Types_And_Duplicate_Names() {
		// Arrange
		CreateSubAgentArgs args = CreateArgs(
			inputs: [new SubAgentParameterArg("Address", "Text"), new SubAgentParameterArg("Rows", "Collection")],
			outputs: [new SubAgentParameterArg("Items", "CompositeObjectList"), new SubAgentParameterArg("address", "Integer")]);

		// Act
		SubAgentResult result = _sut.Create(args);

		// Assert
		result.Success.Should().BeFalse(because: "the server stores any type and duplicate names unchecked");
		result.Error.Should().Contain("type 'Text' is ambiguous", because: "a bare Text has two meanings")
			.And.Contain("an output cannot be a collection", because: "the page offers a collection for inputs only")
			.And.Contain("parameter name 'Address' is used more than once", because: "names are unique ignoring case");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("A create saves a Workflows Skill with the code, the caption in every active culture, the prompt, description, status and typed parameters, and answers the Sub-agent as it reads back.")]
	public void Create_Should_Save_A_Workflows_SubAgent_And_Answer_The_Read_Back() {
		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeTrue(because: "every check passed");
		JsonObject saved = _saved.Single();
		saved["name"]!.ToString().Should().Be("UsrAddressSplitter", because: "the designer's default name is replaced");
		saved["mode"]!.ToString().Should().Be("API", because: "API is the designer's Workflows mode");
		saved["type"]!.ToString().Should().Be("Skill", because: "a Sub-agent is a Skill");
		saved["status"]!.ToString().Should().Be("Active", because: "Active is the default status");
		saved["caption"]!.AsArray().Select(item => $"{item!["cultureName"]}={item["value"]}").Should().Equal(
			["en-US=Address splitter", "ru-RU=Address splitter"],
			because: "the designer's default captions are replaced by the caption in every active culture");
		saved["responseFormatJsonSchema"].Should().BeNull(because: "a new Sub-agent answers with its outputs");
		JsonObject input = saved["inputParameters"]!.AsArray().Single()!.AsObject();
		input["dataValueTypeUId"]!.ToString().Should().Be(MaxSizeText, because: "the type name resolves to its UId");
		Guid.TryParse(input["uId"]!.ToString(), out _).Should().BeTrue(because: "a parameter without a UId is refused");
		input["caption"]!.AsArray().Select(item => item!["value"]!.ToString()).Should().Equal(
			["FullAddress", "FullAddress"],
			because: "a parameter without a caption is captioned with its name, in every active culture");
		saved["outputParameters"]!.AsArray().Single()!["dataValueTypeUId"]!.ToString().Should().Be(LongText,
			because: "the page's own type name is accepted");
		result.SubAgent.Mode.Should().Be("Workflows", because: "the answer reads the mode back");
		result.SubAgent.Inputs.Single().Type.Should().Be("MaxSizeText", because: "types are reported by name");
		result.Notices.Should().BeNull(because: "nothing needs the user's attention");
	}

	[Test]
	[Description("When the element's Sub-agent list fails after the save, the answer reports it as a notice and still succeeds.")]
	public void Create_Should_Report_A_Broken_Element_List() {
		// Arrange
		_client.GetActiveApiSchemas().Returns(new SubAgentListAnswer(false, "An entry with the same key already exists.", []));

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent is saved");
		result.Notices.Should().ContainSingle(notice => notice.Contains("fails for every user"),
			because: "a broken list must reach the user");
	}

	[Test]
	[Description("In development is saved with a notice when the environment has no CanDevelopAISkills operation.")]
	public void Create_Should_Save_In_Development_With_A_Notice_When_The_Operation_Is_Missing() {
		// Arrange
		_rights.GetCanExecuteOperation("CanDevelopAISkills", Arg.Any<CreatioRequestOptions>()).Returns(false);
		_tables["SysAdminOperation"] = _ => [];

		// Act
		SubAgentResult result = _sut.Create(CreateArgs(status: "In development"));

		// Assert
		result.Success.Should().BeTrue(because: "the save does not need the operation");
		_saved.Single()["status"]!.ToString().Should().Be("InDevelopment", because: "'In development' is accepted");
		result.Notices.Should().ContainSingle(notice => notice.Contains("nobody can select it")
			&& notice.Contains("InactiveIntent") && notice.Contains("CanDevelopAISkills"),
			because: "the user learns that nobody can select it, and that a process that calls it still runs it");
	}

	[Test]
	[Description("In development is saved with a notice when the connected user lacks CanDevelopAISkills.")]
	public void Create_Should_Notice_A_Missing_Develop_Right() {
		// Arrange
		_rights.GetCanExecuteOperation("CanDevelopAISkills", Arg.Any<CreatioRequestOptions>())
			.Throws(new InvalidOperationException("Access is denied."));

		// Act
		SubAgentResult result = _sut.Create(CreateArgs(status: "InDevelopment"));

		// Assert
		result.Success.Should().BeTrue(because: "the save does not check the operation");
		result.Notices.Should().ContainSingle(notice => notice.Contains("you do not have CanDevelopAISkills"),
			because: "a refused rights check means the user lacks the operation");
	}

	[Test]
	[Description("A user who has CanDevelopAISkills gets no In development notice, and the operation list, readable by administrators only, is not read.")]
	public void Create_Should_Not_Read_The_Operation_List_When_The_Develop_Right_Is_Granted() {
		// Arrange
		_tables["SysAdminOperation"] = _ => throw new InvalidOperationException("The platform refused to read SysAdminOperation.");

		// Act
		SubAgentResult result = _sut.Create(CreateArgs(status: "InDevelopment"));

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent is saved");
		result.Notices.Should().BeNull(because: "the rights check answers for the user, so nothing needs their attention");
		_reader.DidNotReceive().Select("SysAdminOperation", Arg.Any<IReadOnlyList<string>>(),
			Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(),
			Arg.Any<RowFilterComparison>());
	}

	[Test]
	[Description("A user without CanDevelopAISkills who may not read the operation list gets the plain missing-right notice, not a technical failure.")]
	public void Create_Should_Notice_A_Missing_Develop_Right_When_The_Operation_List_Is_Unreadable() {
		// Arrange
		_rights.GetCanExecuteOperation("CanDevelopAISkills", Arg.Any<CreatioRequestOptions>()).Returns(false);
		_tables["SysAdminOperation"] = _ => throw new InvalidOperationException("The platform refused to read SysAdminOperation.");

		// Act
		SubAgentResult result = _sut.Create(CreateArgs(status: "InDevelopment"));

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent is saved");
		result.Notices.Should().ContainSingle(because: "one notice explains the In development status").Which.Should()
			.Contain("you do not have CanDevelopAISkills", because: "the rights check already answered for this user")
			.And.Contain("InactiveIntent", because: "the notice says what a process that calls it does")
			.And.NotContain("could not run", because: "the check did run, only the operation list was out of reach")
			.And.NotContain("SysAdminOperation", because: "the refused technical read is not the user's concern");
	}

	[Test]
	[Description("A read-back that fails is retried, and a read-back that keeps failing still answers success with the saved schema and a notice.")]
	public void Create_Should_Retry_The_Read_Back() {
		// Arrange
		_readFails = true;

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		_client.ReceivedWithAnyArgs(3).GetSchema(default, default);
		_retryDelay.Received(2).Wait(SubAgentSaveFollowUp.ReadRetryDelay);
		result.Success.Should().BeTrue(because: "the save itself succeeded");
		result.SubAgent.Code.Should().Be("UsrAddressSplitter", because: "the answer falls back to the saved schema");
		result.Notices.Should().ContainSingle(notice => notice.Contains("reading the Sub-agent back failed"),
			because: "the user learns the answer was not read back");
	}

	[Test]
	[Description("A failed save is reported as a refusal, naming a Sub-agent another caller created with the same code meanwhile.")]
	public void Create_Should_Name_A_Concurrent_Create_When_The_Save_Fails() {
		// Arrange
		_client.When(client => client.SaveSchema(Arg.Any<JsonObject>()))
			.Do(_ => throw new InvalidOperationException("already exists"));
		int reads = 0;
		_schemaRead = () => reads++ == 0
			? []
			: [Schema(Guid.NewGuid(), "UsrAddressSplitter", "CopilotIntentSchemaManager", false, "Custom", CustomUId,
				"Customer", 0)];

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeFalse(because: "the save failed");
		result.Error.Should().Contain("was created with the code 'UsrAddressSplitter' while this call ran",
			because: "the other Sub-agent is not overwritten and the user learns why");
	}

	[Test]
	[Description("A culture the environment does not have active is refused before any designer call, naming the active cultures.")]
	public void Create_Should_Refuse_A_Culture_That_Is_Not_Active() {
		// Arrange
		CreateSubAgentArgs args = CreateArgs() with { Culture = "de-DE" };

		// Act
		SubAgentResult result = _sut.Create(args);

		// Assert
		result.Success.Should().BeFalse(because: "a caption in an inactive culture is shown to nobody");
		result.Error.Should().Contain("'de-DE' is not an active culture", because: "the refusal names the culture")
			.And.Contain("en-US, ru-RU", because: "the refusal lists the cultures that can be used");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("The culture is matched ignoring case and the captions are written in its canonical spelling.")]
	public void Create_Should_Write_The_Canonical_Culture_Name() {
		// Arrange
		CreateSubAgentArgs args = CreateArgs() with { Culture = "RU-ru" };

		// Act
		SubAgentResult result = _sut.Create(args);

		// Assert
		result.Success.Should().BeTrue(because: "ru-RU is an active culture");
		_saved.Single()["caption"]![0]!["cultureName"]!.ToString().Should().Be("ru-RU",
			because: "the designer keeps a value only under the culture's own spelling");
	}

	[Test]
	[Description("A create in a culture other than the connected user's still writes the caption in every active culture, the requested one first: the platform refuses a new schema whose caption lacks the user's culture.")]
	public void Create_Should_Write_The_Caption_In_Every_Active_Culture() {
		// Arrange
		CreateSubAgentArgs args = CreateArgs(caption: "Разделитель адреса") with { Culture = "ru-RU" };

		// Act
		SubAgentResult result = _sut.Create(args);

		// Assert
		result.Success.Should().BeTrue(because: "ru-RU is an active culture");
		_saved.Single()["caption"]!.AsArray().Select(item => $"{item!["cultureName"]}={item["value"]}").Should().Equal(
			["ru-RU=Разделитель адреса", "en-US=Разделитель адреса"],
			because: "a caption only in ru-RU is refused as not filled in for an en-US user, and the inactive de-DE is skipped");
	}

	[Test]
	[Description("A parameter named like a parameter of the Call Creatio.ai element or like its files slots, ignoring case, is refused before any designer call.")]
	public void Create_Should_Refuse_Reserved_Parameter_Names() {
		// Arrange
		CreateSubAgentArgs args = CreateArgs(
			inputs: [new SubAgentParameterArg("files1", "MaxSizeText")],
			outputs: [new SubAgentParameterArg("ExecutionStatus", "LongText"),
				new SubAgentParameterArg("errormessage", "LongText")]);

		// Act
		SubAgentResult result = _sut.Create(args);

		// Assert
		result.Success.Should().BeFalse(because: "a process could not call a Sub-agent with such a parameter");
		result.Error.Should().Contain("input name 'files1' is reserved", because: "a files slot name is matched ignoring case")
			.And.Contain("output name 'ExecutionStatus' is reserved", because: "the element has its own ExecutionStatus")
			.And.Contain("output name 'errormessage' is reserved", because: "the element's names are matched ignoring case");
		result.Error.Split("has its own parameters").Should().HaveCount(2,
			because: "the reason is given once, however many names are reserved");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("A step after the save that fails becomes a notice: the answer stays a success, so the save is not repeated.")]
	public void Create_Should_Keep_Success_When_A_Step_After_The_Save_Fails() {
		// Arrange
		_client.GetActiveApiSchemas().Throws(new TimeoutException("The request timed out."));

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent is saved");
		result.Notices.Should().Contain(notice => notice.Contains("Sub-agent list could not be checked"),
			because: "the user learns which check did not run");
	}

	[Test]
	[Description("A save whose answer was lost is a success when the Sub-agent turns out to be stored.")]
	public void Create_Should_Accept_A_Lost_Answer_When_The_SubAgent_Is_Stored() {
		// Arrange
		Guid? created = null;
		_client.When(client => client.SaveSchema(Arg.Any<JsonObject>())).Do(call => {
			created = Guid.Parse(call.Arg<JsonObject>()["uId"]!.ToString());
			throw new TimeoutException("The request timed out.");
		});
		_schemaRead = () => created is null
			? []
			: [Schema(created.Value, "UsrAddressSplitter", "CopilotIntentSchemaManager", false, "Custom", CustomUId,
				"Customer", 0)];
		_stored = new JsonObject { ["name"] = "UsrAddressSplitter", ["mode"] = "API" };

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent was stored though its answer was lost");
		result.Notices.Should().Contain(notice => notice.Contains("answer to the save was lost"),
			because: "the user learns the answer was lost");
	}

	[Test]
	[Description("A save whose answer was lost, with no Sub-agent of the code found, is reported as an unknown outcome, not a refusal.")]
	public void Create_Should_Report_An_Unknown_Outcome_When_The_Answer_Is_Lost() {
		// Arrange
		_client.When(client => client.SaveSchema(Arg.Any<JsonObject>()))
			.Do(_ => throw new TimeoutException("The request timed out."));

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeFalse(because: "no Sub-agent is found");
		result.Error.Should().Contain("is unknown", because: "the save may still have been stored");
	}

	#endregion

	#region Modify

	[Test]
	[Description("A modify of a code that is not a Sub-agent names what the code is, and of an unknown code points to create-sub-agent.")]
	public void Modify_Should_Refuse_A_Code_That_Is_Not_A_SubAgent() {
		// Arrange
		_schemas = [Schema(Guid.NewGuid(), "UsrAccount", "EntitySchemaManager", false, "Custom", CustomUId, "Customer", 0)];

		// Act
		SubAgentResult entity = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAccount", Prompt: "x"));
		SubAgentResult unknown = _sut.Modify(new ModifySubAgentArgs("dev", "UsrNone", Prompt: "x"));

		// Assert
		entity.Error.Should().Contain("the object 'UsrAccount'", because: "the refusal names what the code is");
		unknown.Error.Should().Contain("create-sub-agent creates one", because: "an unknown code points to create");
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
	}

	[Test]
	[Description("A modify with nothing to change, or with an empty prompt, is refused before any read.")]
	public void Modify_Should_Refuse_Nothing_To_Change() {
		// Act
		SubAgentResult nothing = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter"));
		SubAgentResult empty = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: " "));

		// Assert
		nothing.Error.Should().Contain("nothing to change", because: "a call that changes nothing is a mistake");
		empty.Error.Should().Contain("prompt cannot be empty", because: "the designer refuses an empty prompt");
		_reader.DidNotReceiveWithAnyArgs().Select(default, default, default, default, default, default, default);
	}

	[Test]
	[Description("A Prompt agents Sub-agent is refused: modify-sub-agent changes Workflows Sub-agents only.")]
	public void Modify_Should_Refuse_A_Prompt_Agents_SubAgent() {
		// Arrange
		GivenStoredSubAgent();
		_tables["CopilotIntent"] = _ => [
			IntentRow("UsrAddressSplitter", SubAgentStatus.Active.LookupId,
				mode: Guid.NewGuid(), id: StoredUId)
		];

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "x"));

		// Assert
		result.Error.Should().Contain("Workflows Sub-agents only", because: "chat Sub-agents are out of scope");
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
	}

	[Test]
	[Description("A Creatio.ai Agent is refused as an Agent before any designer call, not as a Sub-agent that could not be read.")]
	public void Modify_Should_Refuse_An_Agent() {
		// Arrange
		GivenStoredSubAgent();
		_tables["CopilotIntent"] = _ => [];
		_tables["CopilotAgent"] = _ => [Row(("Id", StoredUId.ToString()))];

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "x"));

		// Assert
		result.Error.Should().Contain("is a Creatio.ai Agent, not a Sub-agent",
			because: "the user learns why the code is refused instead of retrying a read");
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
	}

	[Test]
	[Description("A prompt change keeps every member it does not touch: mode, LLM model, JSON schema, captions and parameters; no callers are scanned.")]
	public void Modify_Should_Change_Only_The_Fields_Sent() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "New prompt"));

		// Assert
		result.Success.Should().BeTrue(because: "the change is valid");
		JsonObject saved = _saved.Single();
		saved["prompt"]!.ToString().Should().Be("New prompt", because: "the prompt was sent");
		saved["llmModel"]!.ToString().Should().Be("gpt-x", because: "the save is a full replace, so the read value is sent back");
		saved["responseFormatJsonSchema"]!.ToString().Should().Contain("object", because: "the JSON schema stays");
		saved["mode"]!.ToString().Should().Be("API", because: "a save without the mode turns the Sub-agent into a chat one");
		saved["inputParameters"]!.AsArray().Should().HaveCount(1, because: "parameters not sent stay");
		saved["caption"]!.AsArray().Should().HaveCount(2, because: "captions of every culture stay");
		result.Callers.Should().BeNull(because: "a prompt change does not affect the callers");
		_callers.DidNotReceiveWithAnyArgs().FindCallers(default);
	}

	[Test]
	[Description("A caption change overlays the given culture only, keeping the others.")]
	public void Modify_Should_Overlay_The_Caption_In_One_Culture() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		_sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Caption: "Address parser"));

		// Assert
		JsonArray captions = _saved.Single()["caption"]!.AsArray();
		captions.Single(item => item!["cultureName"]!.ToString() == "en-US")!["value"]!.ToString()
			.Should().Be("Address parser", because: "the en-US caption was sent");
		captions.Single(item => item!["cultureName"]!.ToString() == "ru-RU")!["value"]!.ToString()
			.Should().Be("Разделитель адреса", because: "another culture's caption is kept, as the page keeps it");
	}

	[Test]
	[Description("A change that sends neither a caption nor a listed status is saved even when another listed Sub-agent already shares the caption: the change does not create that clash.")]
	public void Modify_Should_Skip_The_Caption_Check_When_No_Caption_Or_Status_Is_Sent() {
		// Arrange
		GivenSubAgentSharingItsCaption();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "New prompt"));

		// Assert
		result.Success.Should().BeTrue(because: "a prompt change leaves the captions and the list as they were");
		_saved.Should().ContainSingle(because: "the prompt change is saved");
	}

	[Test]
	[Description("A caption or a status sent to Active is checked against the other listed Sub-agents, so a shared caption is refused.")]
	public void Modify_Should_Check_The_Caption_When_A_Caption_Or_A_Listed_Status_Is_Sent() {
		// Arrange
		GivenSubAgentSharingItsCaption();

		// Act
		SubAgentResult byCaption = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Caption: "Address splitter"));
		SubAgentResult byStatus = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Status: "Active"));

		// Assert
		byCaption.Success.Should().BeFalse(because: "the caption sent is shown by another listed Sub-agent");
		byCaption.Error.Should().Contain("'UsrOther'", because: "the refusal names the Sub-agent that has the caption");
		byStatus.Success.Should().BeFalse(because: "a status sent to Active puts the Sub-agent in the list with that caption");
		_saved.Should().BeEmpty(because: "a refused change saves nothing");
	}

	private void GivenSubAgentSharingItsCaption() {
		GivenStoredSubAgent();
		_tables["CopilotIntent"] = _ => [
			IntentRow("UsrAddressSplitter", SubAgentStatus.Active.LookupId, id: StoredUId),
			IntentRow("UsrOther", SubAgentStatus.Active.LookupId)
		];
		_tables["SysLocalizableValue"] = _ => [
			CaptionRow("UsrAddressSplitter", "en-US", "Address splitter"), CaptionRow("UsrOther", "en-US", "Address splitter")
		];
	}

	[Test]
	[Description("A listed parameter without type keeps its stored type, Text included; a new parameter without type is refused; a stored one left out is removed; callers are listed.")]
	public void Modify_Should_Merge_Parameters_By_Name() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult refused = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("Country")]));
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("fullAddress", Description: "Whole address"),
				new SubAgentParameterArg("Country", "LongText")]));

		// Assert
		refused.Error.Should().Contain("input 'Country' is new and needs a type", because: "a new parameter has no stored type");
		result.Success.Should().BeTrue(because: "the parameter list is valid");
		JsonArray inputs = _saved.Single()["inputParameters"]!.AsArray();
		JsonObject kept = inputs[0]!.AsObject();
		kept["uId"]!.ToString().Should().Be("e1111111-0000-4000-8000-000000000001", because: "a stored parameter keeps its UId");
		kept["dataValueTypeUId"]!.ToString().Should().Be(ShortText, because: "a stored Text parameter keeps its type");
		kept["description"]!.ToString().Should().Be("Whole address", because: "the description was sent");
		kept["caption"]!.AsArray().Single()!["value"]!.ToString().Should().Be("Адрес", because: "its captions stay");
		inputs[1]!["dataValueTypeUId"]!.ToString().Should().Be(LongText, because: "the new input takes the type given");
		_callers.Received(1).FindCallers(Arg.Is<IReadOnlyCollection<Guid>>(uIds => uIds.Contains(StoredUId)));
		result.Callers.Should().NotBeNull(because: "a changed parameter set puts the callers out of sync");
	}

	[Test]
	[Description("The parameters before a change are taken from the schema the designer opened, not from CopilotIntentParameter rows that may still show an earlier save: removing an input those rows lack still lists the callers.")]
	public void Modify_Should_List_Callers_When_The_Parameter_Rows_Lag_Behind() {
		// Arrange
		GivenStoredSubAgent();
		_stored["inputParameters"]!.AsArray().Add(new JsonObject {
			["uId"] = "e1111111-0000-4000-8000-000000000003", ["name"] = "Country", ["dataValueTypeUId"] = LongText,
			["caption"] = new JsonArray(new JsonObject { ["cultureName"] = "en-US", ["value"] = "Country" })
		});

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("FullAddress")]));

		// Assert
		result.Success.Should().BeTrue(because: "the input list is valid");
		_saved.Single()["inputParameters"]!.AsArray().Should().ContainSingle(because: "Country was left out and is removed");
		result.Callers.Should().NotBeNull(because: "the inputs changed although the stale rows show no Country");
		_callers.ReceivedWithAnyArgs(1).FindCallers(default);
	}

	[Test]
	[Description("Outputs sent to a Sub-agent that answers with a JSON structure are refused before the save, which would clear them and report success; one that answers with outputs takes them.")]
	public void Modify_Should_Refuse_Outputs_For_A_SubAgent_That_Answers_With_A_Json_Structure() {
		// Arrange
		GivenStoredSubAgent();
		var outputs = new List<SubAgentParameterArg> { new("City", "LongText") };

		// Act
		SubAgentResult refused = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Outputs: outputs));
		_stored["responseFormatJsonSchema"] = null;
		SubAgentResult saved = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Outputs: outputs));

		// Assert
		refused.Success.Should().BeFalse(because: "the platform drops outputs of a Sub-agent that answers with JSON");
		refused.Error.Should().Contain("answers with a JSON structure", because: "the refusal says why the outputs are not kept");
		saved.Success.Should().BeTrue(because: "a Sub-agent that answers with outputs keeps the outputs sent");
		_saved.Should().ContainSingle(because: "only the second change is saved")
			.Which!["outputParameters"]!.AsArray().Single()!["name"]!.ToString().Should().Be("City",
				because: "the outputs sent replace the stored ones");
	}

	[Test]
	[Description("Deactivating a Sub-agent lists its callers, which then take their failure branch.")]
	public void Modify_Should_List_Callers_When_Deactivated() {
		// Arrange
		GivenStoredSubAgent();
		_callers.FindCallers(default).ReturnsForAnyArgs([
			new SubAgentCaller("UsrProcess", "Process", "Custom", 1, true, true, ["Call Creatio.ai 1"])
		]);

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Status: "Deactivated"));

		// Assert
		result.Callers.Should().ContainSingle(because: "the caller of a deactivated Sub-agent is affected");
		result.Notices.Should().Contain(notice => notice.Contains("failure branch"), because: "the notice says why");
		result.Notices.Should().Contain(notice => notice.Contains("in all packages"),
			because: "the caller scan covers every package, and an agent must not tell the user that other packages were skipped");
	}

	[Test]
	[Description("A parameter list that leaves out a stored parameter names it in a notice, since the save removes it.")]
	public void Modify_Should_Name_The_Parameters_A_List_Removes() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("Country", "LongText")], Outputs: []));

		// Assert
		result.Success.Should().BeTrue(because: "the lists are valid");
		result.Notices.Should().ContainSingle(notice => notice.StartsWith("Removed "),
				because: "the user learns which parameters the save removed")
			.Which.Should().Contain("input 'FullAddress'", because: "the left-out input is named")
			.And.Contain("output 'Zip'", because: "an empty output list removes every output");
	}

	[Test]
	[Description("A list that keeps every stored parameter removes nothing, so no removal notice is given.")]
	public void Modify_Should_Not_Report_Removals_When_Every_Parameter_Is_Kept() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("fullAddress"), new SubAgentParameterArg("Country", "LongText")]));

		// Assert
		result.Success.Should().BeTrue(because: "the list is valid");
		result.Notices.Should().NotContain(notice => notice.StartsWith("Removed "),
			because: "a stored parameter named in another case is kept, not removed");
	}

	[TestCase("InDevelopment", "InactiveIntent")]
	[TestCase("Deactivated", "failure branch")]
	[Description("Any change of status lists the callers, with what the new status means for them.")]
	public void Modify_Should_List_Callers_When_The_Status_Changes(string status, string expected) {
		// Arrange
		GivenStoredSubAgent();
		_callers.FindCallers(default).ReturnsForAnyArgs([
			new SubAgentCaller("UsrProcess", "Process", "Custom", 1, true, true, ["Call Creatio.ai 1"])
		]);

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Status: status));

		// Assert
		result.Callers.Should().ContainSingle(because: "a change of status affects every caller");
		result.Notices.Should().Contain(notice => notice.Contains(expected) && notice.Contains("Freedom UI pages"),
			because: "the notice says what the status means for the callers and what the scan does not cover");
	}

	[Test]
	[Description("A change that touches neither parameters nor status nor package lists no callers.")]
	public void Modify_Should_Not_List_Callers_For_A_Prompt_Change() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "New prompt"));

		// Assert
		result.Success.Should().BeTrue(because: "the prompt is saved");
		result.Callers.Should().BeNull(because: "a new prompt does not put a caller out of sync");
		_callers.DidNotReceiveWithAnyArgs().FindCallers(default);
	}

	[Test]
	[Description("When no element calls the Sub-agent the notice says so, without claiming that pages or code do not call it.")]
	public void Modify_Should_Not_Promise_That_Nothing_Calls_The_SubAgent() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Status: "Deactivated"));

		// Assert
		result.Callers.Should().BeEmpty(because: "the scan found no caller");
		result.Notices.Should().Contain(notice => notice.Contains("No Call Creatio.ai element")
				&& notice.Contains("Freedom UI pages and code"),
			because: "only Call Creatio.ai elements are scanned");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A caption longer than SysSchema.Caption holds is refused before the first designer call.")]
	public void CreateOrModify_Should_Refuse_A_Caption_Longer_Than_250_Characters(bool create) {
		// Arrange
		GivenStoredSubAgent();
		string caption = new('a', 251);

		// Act
		SubAgentResult result = create
			? _sut.Create(CreateArgs(code: "UsrNewSplitter", caption: caption))
			: _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Caption: caption));

		// Assert
		result.Success.Should().BeFalse(because: "the platform cannot store the caption");
		result.Error.Should().Contain("caption is 251 characters long", because: "the refusal says what is wrong");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
	}

	[Test]
	[Description("A Sub-agent in a writable package stays there: a different package-name is refused.")]
	public void Modify_Should_Refuse_Another_Package_For_A_Writable_SubAgent() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Other", Prompt: "x"));

		// Assert
		result.Error.Should().Contain("Leave it out", because: "moving a Sub-agent is not supported");
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
	}

	[Test]
	[Description("A product Sub-agent without package-name is refused before GetSchema, which would write a rights row.")]
	public void Modify_Should_Require_A_Package_For_A_Product_SubAgent() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId);

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "x"));

		// Assert
		result.Error.Should().Contain("pass package-name", because: "a product Sub-agent changes through a replacement");
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
	}

	[Test]
	[Description("A product Sub-agent is changed by a replacement saved in the named package and reported with its dependency and callers.")]
	public void Modify_Should_Save_A_Replacement_Of_A_Product_SubAgent() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId);
		_stored["uId"] = ReplacementUId.ToString();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		result.Success.Should().BeTrue(because: "Custom is writable");
		_saved.Single()["package"]!["name"]!.ToString().Should().Be("Custom", because: "the replacement goes where asked");
		result.Replacement.Package.Should().Be("Custom", because: "the answer names the replacement's package");
		result.Replacement.Dependency.Should().Be("CrtProduct", because: "the save makes Custom depend on the product package");
		result.Replacement.UpdatedInPlace.Should().BeFalse(because: "there was no replacement in Custom yet");
		result.Replacement.UId.Should().Be(ReplacementUId.ToString(), because: "the new replacement keeps the UId the designer opened");
		result.Notices.Should().Contain(notice => notice.Contains($"--schema-uid {ReplacementUId:D} --package-name Custom"),
			because: "the replacement has the product Sub-agent's code, so the undo names its UId and package");
		_client.Received(1).GetSchema(StoredUId, Arg.Any<IReadOnlyList<string>>());
		_callers.ReceivedWithAnyArgs(1).FindCallers(default);
	}

	[Test]
	[Description("With a replacement already in another package, the dependency named is the one the save added, read from the package, not the product package.")]
	public void Modify_Should_Name_The_Dependency_The_Save_Added() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId,
			Schema(Guid.NewGuid(), "UsrAddressSplitter", "CopilotIntentSchemaManager", true, "UsrOther", Guid.NewGuid(),
				"Customer", 0));
		_stored["uId"] = ReplacementUId.ToString();
		_tables["SysPackageDependency"] = _ => _saved.Count == 0
			? [Row(("DependOnPackage.Name", "Base"))]
			: [Row(("DependOnPackage.Name", "Base")), Row(("DependOnPackage.Name", "UsrOther"))];

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		result.Replacement.Dependency.Should().Be("UsrOther",
			because: "the platform made Custom depend on the package of the replacement it extended");
		result.Notices.Should().Contain(notice => notice.Contains("made 'Custom' depend on 'UsrOther'"),
			because: "the notice names the dependency the user has to remove on undo");
	}

	[Test]
	[Description("A save that adds no dependency names none rather than guessing the product package.")]
	public void Modify_Should_Name_No_Dependency_When_The_Save_Added_None() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId);
		_stored["uId"] = ReplacementUId.ToString();
		_tables["SysPackageDependency"] = _ => [Row(("DependOnPackage.Name", "CrtProduct"))];

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		result.Replacement.Dependency.Should().BeNull(because: "Custom already depended on the product package");
		result.Notices.Should().Contain(notice => notice.Contains("added no package dependency"),
			because: "the user learns there is no new dependency to remove");
	}

	[Test]
	[Description("A save whose package dependencies cannot be read stays a success and names no dependency.")]
	public void Modify_Should_Report_An_Unread_Dependency_As_Unknown() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId);
		_stored["uId"] = ReplacementUId.ToString();
		_tables["SysPackageDependency"] = _ => throw new System.Text.Json.JsonException("not JSON");

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		result.Success.Should().BeTrue(because: "the replacement is saved even when its dependencies cannot be read");
		result.Replacement.Dependency.Should().BeNull(because: "an unread dependency is not guessed");
		result.Notices.Should().Contain(notice => notice.Contains("could not be read"),
			because: "the user is told to check the dependencies");
	}

	[Test]
	[Description("With a replacement in another package, the undo of this change says processes then run that replacement, not the product Sub-agent.")]
	public void Modify_Should_Not_Promise_The_Product_SubAgent_Back_While_Another_Replacement_Stays() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId,
			Schema(Guid.NewGuid(), "UsrAddressSplitter", "CopilotIntentSchemaManager", true, "UsrOther", Guid.NewGuid(),
				"Customer", 0));
		_stored["uId"] = ReplacementUId.ToString();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		result.Notices.Should().Contain(notice => notice.Contains("To drop this change")
				&& notice.Contains("run the replacement in 'UsrOther'") && notice.Contains("-e <environment>"),
			because: "deleting this replacement leaves the other one in effect");
		result.Notices.Should().NotContain(notice => notice.Contains("To return to the original Sub-agent"),
			because: "the product Sub-agent does not come back while another replacement stays");
	}

	[Test]
	[Description("A create by a user who may not read the Maintainer setting is refused with the rights it needs, before any designer call.")]
	public void Create_Should_Name_The_Needed_Rights_When_The_Maintainer_Setting_Cannot_Be_Read() {
		// Arrange
		_editability.ReadSystemMaintainer()
			.Throws(new InvalidOperationException("Current user does not have permissions for the \"SysSettingsValue\" object"));

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeFalse(because: "whether the package is writable cannot be checked");
		result.Error.Should().Contain("whether package 'Custom' can receive the Sub-agent",
				because: "the refusal says what could not be checked")
			.And.Contain("run it as a system administrator", because: "the user learns what to do instead of a bare object name")
			.And.Contain("'Manage solution' (CanManageSolution)", because: "the refusal names the right a change needs")
			.And.Contain("otherwise repeat the call", because: "a transport failure is not mistaken for missing rights")
			.And.Contain("Nothing was saved", because: "the refusal comes before any write");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
		_client.DidNotReceiveWithAnyArgs().SaveSchema(default);
	}

	[Test]
	[Description("A create by a user who may not read the SchemaNamePrefix setting is refused with the rights it needs, not told to retry.")]
	public void Create_Should_Name_The_Needed_Rights_When_The_Prefix_Setting_Cannot_Be_Read() {
		// Arrange
		_prefix.Read().Throws(new InvalidOperationException(
			"The SchemaNamePrefix system setting could not be read, so the prefix rule Studio applies cannot be checked; nothing was saved. Retry the call."));

		// Act
		SubAgentResult result = _sut.Create(CreateArgs());

		// Assert
		result.Success.Should().BeFalse(because: "the code prefix cannot be checked");
		result.Error.Should().Contain("the SchemaNamePrefix system setting could not be read",
				because: "the refusal names the setting it could not read")
			.And.Contain("run it as a system administrator", because: "a permission refusal is the usual cause for a non-administrator")
			.And.Contain("otherwise repeat the call", because: "a transport failure is not mistaken for missing rights")
			.And.Contain("Nothing was saved", because: "the refusal comes before any write")
			.And.NotContain("Retry the call.", because: "a bare retry does not help a user who lacks the right");
		_client.DidNotReceiveWithAnyArgs().CreateNewSchema(default, default, default);
	}

	[Test]
	[Description("A change by a user who may not read the Maintainer setting is refused with the rights it needs, before GetSchema writes a rights row.")]
	public void Modify_Should_Name_The_Needed_Rights_When_The_Maintainer_Setting_Cannot_Be_Read() {
		// Arrange
		GivenStoredSubAgent();
		_editability.ReadSystemMaintainer()
			.Throws(new InvalidOperationException("Current user does not have permissions for the \"SysSettingsValue\" object"));

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "x"));

		// Assert
		result.Success.Should().BeFalse(because: "whether the Sub-agent can be changed cannot be checked");
		result.Error.Should().Contain("CanManageSolution", because: "the refusal names the right the user needs")
			.And.Contain("Nothing was saved", because: "the refusal comes before any write");
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
		_client.DidNotReceiveWithAnyArgs().SaveSchema(default);
	}

	[Test]
	[Description("A Sub-agent in another vendor's package is named by its package and maintainer, never as Creatio-maintained.")]
	public void Modify_Should_Name_The_Maintainer_Of_Another_Vendors_Package() {
		// Arrange
		GivenStoredSubAgent("AcmeAddress", "Acme", 1, ProductPackageUId);

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Prompt: "x"));

		// Assert
		result.Error.Should().Contain("the read-only package 'AcmeAddress' (maintainer 'Acme')",
				because: "the package is named with its own maintainer")
			.And.NotContain("Creatio-maintained", because: "the package is not Creatio's");
	}

	[Test]
	[Description("The undo of a replacement of another vendor's Sub-agent returns to the original in its package, not to a product Sub-agent.")]
	public void Modify_Should_Undo_To_The_Original_SubAgent_In_Its_Package() {
		// Arrange
		GivenStoredSubAgent("AcmeAddress", "Acme", 1, ProductPackageUId);
		_stored["uId"] = ReplacementUId.ToString();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		result.Success.Should().BeTrue(because: "Custom is writable");
		result.Notices.Should().Contain(notice => notice.Contains("To return to the original Sub-agent in 'AcmeAddress'"),
				because: "the undo names the package of the Sub-agent the replacement extends")
			.And.NotContain(notice => notice.Contains("product Sub-agent"),
				because: "a Sub-agent of another vendor is not a product Sub-agent");
	}

	[Test]
	[Description("An existing replacement in the named package is updated in place: the save goes under its UId.")]
	public void Modify_Should_Update_An_Existing_Replacement_In_Place() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId,
			Schema(ReplacementUId, "UsrAddressSplitter", "CopilotIntentSchemaManager", true, "Custom", CustomUId,
				"Customer", 0));

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		_saved.Single()["uId"]!.ToString().Should().Be(ReplacementUId.ToString(),
			because: "the replacement already in Custom is saved again, not a second one");
		result.Replacement.UpdatedInPlace.Should().BeTrue(because: "the answer says the replacement was updated");
		_client.Received(1).GetSchema(StoredUId, Arg.Any<IReadOnlyList<string>>());
	}

	[Test]
	[Description("A product Sub-agent whose designer read answers the product's own UId is refused: saving it under the target package would move the product schema.")]
	public void Modify_Should_Refuse_A_Replacement_The_Designer_Did_Not_Open() {
		// Arrange
		GivenStoredSubAgent("CrtProduct", "Creatio", 1, ProductPackageUId);

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", "Custom", Prompt: "x"));

		// Assert
		result.Success.Should().BeFalse(because: "the designer answered the product's UId, not a new replacement");
		result.Error.Should().Contain("did not open a new replacement", because: "the refusal says why");
		_saved.Should().BeEmpty(because: "nothing may be saved under another schema's UId");
	}

	[Test]
	[Description("A caller scan that times out after the save leaves the answer a success and says the callers are unknown, not none.")]
	public void Modify_Should_Report_Unknown_Callers_When_The_Scan_Fails() {
		// Arrange
		GivenStoredSubAgent();
		_callers.FindCallers(default).ThrowsForAnyArgs(new System.Threading.Tasks.TaskCanceledException("The request timed out."));

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Status: "Deactivated"));

		// Assert
		result.Success.Should().BeTrue(because: "the change is saved");
		result.Callers.Should().BeNull(because: "no list was read");
		result.Notices.Should().Contain(notice => notice.Contains("unknown, not none") && !notice.Contains("Re-run"),
			because: "an empty list would read as no caller");
	}

	[Test]
	[Description("A listed parameter without a type whose stored type cannot be read is refused instead of saving an empty type.")]
	public void Modify_Should_Refuse_Keeping_A_Type_That_Cannot_Be_Read() {
		// Arrange
		GivenStoredSubAgent();
		_stored["inputParameters"]![0]!["dataValueTypeUId"] = "";

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("FullAddress")]));

		// Assert
		result.Success.Should().BeFalse(because: "an empty type would replace the stored one");
		result.Error.Should().Contain("stored type of input 'FullAddress' could not be read",
			because: "the refusal asks for the type");
		_client.DidNotReceiveWithAnyArgs().SaveSchema(default);
	}

	[Test]
	[Description("A parameter listed without a type keeps the type of the schema the designer opened, not the older type CopilotIntentParameter rows may still show; one those rows lack is not taken for a new parameter.")]
	public void Modify_Should_Keep_The_Schema_Type_When_The_Parameter_Rows_Lag_Behind() {
		// Arrange
		GivenStoredSubAgent();
		_stored["inputParameters"]![0]!["dataValueTypeUId"] = MaxSizeText;
		_stored["inputParameters"]!.AsArray().Add(new JsonObject {
			["uId"] = "e1111111-0000-4000-8000-000000000003", ["name"] = "Country", ["dataValueTypeUId"] = LongText,
			["caption"] = new JsonArray(new JsonObject { ["cultureName"] = "en-US", ["value"] = "Country" })
		});

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("FullAddress"), new SubAgentParameterArg("Country")]));

		// Assert
		result.Success.Should().BeTrue(because: "both inputs are stored in the schema, so neither needs a type");
		JsonArray saved = _saved.Single()["inputParameters"]!.AsArray();
		saved.Select(parameter => $"{parameter!["name"]}:{parameter["dataValueTypeUId"]}").Should().Equal(
			[$"FullAddress:{MaxSizeText}", $"Country:{LongText}"],
			because: "the types come from the schema the designer opened, not from the stale rows");
		result.Callers.Should().BeNull(because: "the names and types are unchanged, so no caller goes out of sync");
	}

	[Test]
	[Description("A type that is not on the Sub-agent page and cannot name a stored type is refused before the designer opens the Sub-agent.")]
	public void Modify_Should_Refuse_An_Unknown_Type_Before_Opening_The_SubAgent() {
		// Arrange
		GivenStoredSubAgent();

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter",
			Inputs: [new SubAgentParameterArg("FullAddress", "Number")]));

		// Assert
		result.Success.Should().BeFalse(because: "Number is no type the page offers");
		result.Error.Should().Contain("type 'Number' is not one the Sub-agent page offers",
			because: "the refusal names the type");
		_client.DidNotReceiveWithAnyArgs().GetSchema(default, default);
	}

	[Test]
	[Description("A writable Sub-agent that also has a replacement in another package lists that replacement's callers and warns that processes may run it.")]
	public void Modify_Should_Include_Replacements_In_Other_Packages() {
		// Arrange
		GivenStoredSubAgent("Custom", "Customer", 0, CustomUId,
			Schema(ReplacementUId, "UsrAddressSplitter", "CopilotIntentSchemaManager", true, "UsrOther",
				Guid.NewGuid(), "Customer", 0));

		// Act
		SubAgentResult result = _sut.Modify(new ModifySubAgentArgs("dev", "UsrAddressSplitter", Status: "Deactivated"));

		// Assert
		result.Success.Should().BeTrue(because: "the Sub-agent is writable");
		_callers.Received(1).FindCallers(Arg.Is<IReadOnlyCollection<Guid>>(uIds => uIds.Contains(ReplacementUId)));
		result.Notices.Should().Contain(notice => notice.Contains("also has a replacement in 'UsrOther'"),
			because: "a process may run the other replacement rather than this change");
	}

	#endregion
}
