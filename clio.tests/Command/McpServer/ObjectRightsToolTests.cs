using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public class ObjectRightsToolTests {

	[Test]
	[Category("Unit")]
	[Description("Declares set-object-rights as a destructive, non-read-only, idempotent tool under its canonical name.")]
	public void SetObjectRightsTool_ShouldDeclareDestructiveSafetyFlags_WhenInspectingAttribute() {
		// Arrange & Act
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(SetObjectRightsTool)
			.GetMethod(nameof(SetObjectRightsTool.SetObjectRights))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Assert
		attribute.Name.Should().Be(SetObjectRightsTool.ToolName, because: "the tool publishes under its canonical kebab-case name");
		attribute.ReadOnly.Should().BeFalse(because: "granting object permissions mutates state");
		attribute.Destructive.Should().BeTrue(because: "changing access rights is destructive");
		attribute.Idempotent.Should().BeTrue(because: "re-granting the same object access is safe to repeat");
	}

	[Test]
	[Category("Unit")]
	[Description("The set-object-rights description tells the agent that the object is named by its code, that a title is refused, and to name the object by code and title before a write: the contract an agent reads even when it skips the guidance.")]
	public void SetObjectRightsTool_ShouldTellTheAgentTheObjectIsNamedByItsCode_WhenInspectingDescription() {
		// Arrange & Act
		string description = DescriptionOf(typeof(SetObjectRightsTool), nameof(SetObjectRightsTool.SetObjectRights));

		// Assert
		description.Should().Contain("entity-schema-name is the object's CODE, not its title",
			because: "the developer's word can be another object's title");
		description.Should().Contain("a title is refused with the code it belongs to",
			because: "the agent learns what a title gets it before it sends one");
		description.Should().Contain("before a write, name the object to the developer by both",
			because: "the developer is the one who can tell which object was meant");
	}

	[Test]
	[Category("Unit")]
	[Description("The get-object-rights description says that a title is read when no object has the code, and that the output shows the title next to the code.")]
	public void GetObjectRightsTool_ShouldTellTheAgentHowATitleIsRead_WhenInspectingDescription() {
		// Arrange & Act
		string description = DescriptionOf(typeof(GetObjectRightsTool), nameof(GetObjectRightsTool.GetObjectRights));

		// Assert
		description.Should().Contain("when no object has that code, the object with that title is read",
			because: "the code always wins, and a title is read only when no object has the code");
		description.Should().Contain("each object is shown by its title next to its code",
			because: "the agent can relay which object it read");
	}

	private static string DescriptionOf(Type toolType, string methodName) =>
		((System.ComponentModel.DescriptionAttribute)toolType.GetMethod(methodName)!
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
			.Single()).Description;

	[Test]
	[Category("Unit")]
	[Description("Marks the single args wrapper as schema-required on set-object-rights so an omitted args object fails with a structured error.")]
	public void SetObjectRightsTool_ShouldRequireArgsWrapper_WhenInspectingMethodSignature() {
		// Arrange & Act
		object[] required = typeof(SetObjectRightsTool)
			.GetMethod(nameof(SetObjectRightsTool.SetObjectRights))!
			.GetParameters()[0]
			.GetCustomAttributes(typeof(RequiredAttribute), false);

		// Assert
		required.Should().NotBeEmpty(because: "the args wrapper must be schema-required so an omitted args object fails cleanly");
	}

	[Test]
	[Category("Unit")]
	[Description("Binds the set-object-rights arguments from kebab-case JSON using the real MCP serializer options.")]
	public void SetObjectRightsArgs_ShouldBindKebabCaseFields_WhenDeserializedWithMcpOptions() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		SetObjectRightsArgs args = JsonSerializer.Deserialize<SetObjectRightsArgs>(
			"""{"environment-name":"sandbox","entity-schema-name":"UsrPortalSpike","grantee":"720b771c-e7a7-4f31-9cfb-52cd21c3739f","operations":"read,edit","revoke":true,"disable-operation-permissions":true,"enable-operation-permissions":false,"preview":true}""",
			options)!;

		// Assert
		args.EnvironmentName.Should().Be("sandbox", because: "the kebab-case environment-name binds");
		args.EntitySchemaName.Should().Be("UsrPortalSpike", because: "the kebab-case entity-schema-name binds");
		args.Grantee.Should().Be("720b771c-e7a7-4f31-9cfb-52cd21c3739f", because: "the grantee id binds");
		args.Operations.Should().Be("read,edit", because: "the operations list binds");
		args.Revoke.Should().BeTrue(because: "the revoke flag binds");
		args.DisableOperationPermissions.Should().BeTrue(because: "the disable flag binds");
		args.EnableOperationPermissions.Should().BeFalse(because: "the enable flag binds");
		args.Preview.Should().BeTrue(because: "the dry-run flag binds");
		args.ExtensionData.Should().BeNullOrEmpty(because: "every key is a known argument");
	}

	[Test]
	[Category("Unit")]
	[Description("Binds the move and remove arguments of set-object-rights from kebab-case JSON and maps them one to one onto the command options.")]
	public void SetObjectRightsArgs_ShouldBindAndMapLayoutArguments_WhenDeserializedWithMcpOptions() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		SetObjectRightsArgs args = JsonSerializer.Deserialize<SetObjectRightsArgs>(
			"""{"environment-name":"sandbox","entity-schema-name":"UsrRepairJob","grantee":"11111111-1111-1111-1111-111111111111","position":2,"above":"a29a3ba5-4b0d-de11-9a51-005056c00008","remove-row":true}""",
			options)!;
		Clio.Command.ObjectRights.SetObjectRightsOptions mapped = SetObjectRightsTool.BuildOptions(args);

		// Assert
		args.ExtensionData.Should().BeNullOrEmpty(because: "position, above and remove-row are known arguments");
		mapped.Position.Should().Be(2, because: "position maps to --position");
		mapped.Above.Should().Be("a29a3ba5-4b0d-de11-9a51-005056c00008", because: "above maps to --above");
		mapped.RemoveRow.Should().BeTrue(because: "remove-row maps to --remove-row");
		SetObjectRightsTool.ValidArguments.Should().Contain("position, above, remove-row",
			because: "an unknown-argument refusal lists every valid argument");
	}

	[Test]
	[Category("Unit")]
	[Description("QA-045: exclusive binds from kebab-case JSON as a known argument and maps onto --exclusive, so an agent can make the named operations the grantee's alone in one call.")]
	public void SetObjectRightsArgs_ShouldBindAndMapExclusive_WhenDeserializedWithMcpOptions() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		SetObjectRightsArgs args = JsonSerializer.Deserialize<SetObjectRightsArgs>(
			"""{"environment-name":"sandbox","entity-schema-name":"UsrHrDocument","grantee":"11111111-1111-1111-1111-111111111111","operations":"read,edit","enable-operation-permissions":true,"exclusive":true}""",
			options)!;
		Clio.Command.ObjectRights.SetObjectRightsOptions mapped = SetObjectRightsTool.BuildOptions(args);

		// Assert
		args.ExtensionData.Should().BeNullOrEmpty(because: "exclusive is a known argument, not one the call refuses");
		mapped.Exclusive.Should().BeTrue(because: "exclusive maps to --exclusive");
		mapped.EnableOperationPermissions.Should().BeTrue(because: "the enable flag still maps alongside it");
		SetObjectRightsTool.ValidArguments.Should().Contain("exclusive",
			because: "an unknown-argument refusal lists every valid argument");
	}

	[Test]
	[Category("Unit")]
	[Description("below is not an argument of set-object-rights (a move down is position, or above the next row), so it lands in the overflow bag that refuses the call.")]
	public void SetObjectRightsArgs_ShouldTreatBelowAsUnknown_WhenDeserializedWithMcpOptions() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		SetObjectRightsArgs args = JsonSerializer.Deserialize<SetObjectRightsArgs>(
			"""{"environment-name":"sandbox","entity-schema-name":"UsrRepairJob","grantee":"11111111-1111-1111-1111-111111111111","below":"a29a3ba5-4b0d-de11-9a51-005056c00008"}""",
			options)!;

		// Assert
		args.ExtensionData.Should().ContainKey("below", because: "an argument the tool does not have is refused, never dropped");
		SetObjectRightsTool.ValidArguments.Should().NotContain("below", because: "the refusal must not list it as valid");
	}

	[Test]
	[Category("Unit")]
	[Description("A set-object-rights call with no layout argument maps to no move and no removal: an omitted key never turns into a row change.")]
	public void SetObjectRightsTool_ShouldMapNoLayoutChange_WhenLayoutArgumentsAreOmitted() {
		// Arrange
		SetObjectRightsArgs args = new("sandbox", "UsrFoo", "720b771c-e7a7-4f31-9cfb-52cd21c3739f", "read");

		// Act
		Clio.Command.ObjectRights.SetObjectRightsOptions options = SetObjectRightsTool.BuildOptions(args);

		// Assert
		options.Position.Should().BeNull(because: "no position was sent");
		options.Above.Should().BeNull(because: "no above was sent");
		options.RemoveRow.Should().BeFalse(because: "a removal is never implied");
	}

	[TestCase("""{"environment-name":"dev","entity-schema-name":"UsrFoo","grantee":"720b771c-e7a7-4f31-9cfb-52cd21c3739f"}""",
		null, TestName = "SetObjectRightsArgs_ShouldBindNullOperations_WhenTheKeyIsMissing")]
	[TestCase("""{"environment-name":"dev","entity-schema-name":"UsrFoo","grantee":"720b771c-e7a7-4f31-9cfb-52cd21c3739f","Operations":"read"}""",
		"read", TestName = "SetObjectRightsArgs_ShouldBindOperations_WhenTheKeyIsCapitalized")]
	[Category("Unit")]
	[Description("operations binds exactly what the caller sent with the real MCP serializer options: a missing key binds null, which the command refuses, and a differently cased key is the same argument, not an unknown one.")]
	public void SetObjectRightsArgs_ShouldBindOperationsExactly_WhenDeserializedWithMcpOptions(string json, string expected) {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		SetObjectRightsArgs args = JsonSerializer.Deserialize<SetObjectRightsArgs>(json, options)!;

		// Assert
		args.Operations.Should().Be(expected, because: "no default operation is added on the way in");
		args.ExtensionData.Should().BeNullOrEmpty(because: "a differently cased known key is not an unknown argument");
	}

	[Test]
	[Category("Unit")]
	[Description("Declares get-object-rights as a read-only, non-destructive, idempotent tool under its canonical name.")]
	public void GetObjectRightsTool_ShouldDeclareReadOnlySafetyFlags_WhenInspectingAttribute() {
		// Arrange & Act
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(GetObjectRightsTool)
			.GetMethod(nameof(GetObjectRightsTool.GetObjectRights))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();

		// Assert
		attribute.Name.Should().Be(GetObjectRightsTool.ToolName, because: "the tool publishes under its canonical kebab-case name");
		attribute.ReadOnly.Should().BeTrue(because: "reading object rights does not mutate state");
		attribute.Destructive.Should().BeFalse(because: "a read does not change access rights");
		attribute.Idempotent.Should().BeTrue(because: "reading the same object rights is safe to repeat");
	}

	[Test]
	[Category("Unit")]
	[Description("Marks the single args wrapper as schema-required on get-object-rights so an omitted args object fails with a structured error.")]
	public void GetObjectRightsTool_ShouldRequireArgsWrapper_WhenInspectingMethodSignature() {
		// Arrange & Act
		object[] required = typeof(GetObjectRightsTool)
			.GetMethod(nameof(GetObjectRightsTool.GetObjectRights))!
			.GetParameters()[0]
			.GetCustomAttributes(typeof(RequiredAttribute), false);

		// Assert
		required.Should().NotBeEmpty(because: "the args wrapper must be schema-required so an omitted args object fails cleanly");
	}

	[Test]
	[Category("Unit")]
	[Description("Binds the get-object-rights arguments from kebab-case JSON using the real MCP serializer options.")]
	public void GetObjectRightsArgs_ShouldBindKebabCaseFields_WhenDeserializedWithMcpOptions() {
		// Arrange
		JsonSerializerOptions options = Clio.BindingsModule.CreateMcpSerializerOptions();

		// Act
		GetObjectRightsArgs args = JsonSerializer.Deserialize<GetObjectRightsArgs>(
			"""{"environment-name":"sandbox","entity-schema-name":"UsrPortalSpike","grantee":"720b771c-e7a7-4f31-9cfb-52cd21c3739f","include-connected":true}""",
			options)!;

		// Assert
		args.EnvironmentName.Should().Be("sandbox", because: "the kebab-case environment-name binds");
		args.EntitySchemaName.Should().Be("UsrPortalSpike", because: "the kebab-case entity-schema-name binds");
		args.Grantee.Should().Be("720b771c-e7a7-4f31-9cfb-52cd21c3739f", because: "the grantee id binds");
		args.IncludeConnected.Should().BeTrue(because: "the include-connected flag binds");
	}

	[Test]
	[Category("Unit")]
	[Description("An MCP set-object-rights call fits the worker budget (120 s): one attempt of at most 25 s per request, a shared 100 s limit — six sequential requests at most, the save sent only while two timeouts are left — and a confirmed write unless it is a preview.")]
	public void SetObjectRightsTool_ShouldBoundEveryRequestByTheCallBudget_WhenBuildingOptions() {
		// Arrange
		SetObjectRightsArgs args = new("sandbox", "UsrFoo", "720b771c-e7a7-4f31-9cfb-52cd21c3739f", "read", Revoke: true);

		// Act
		Clio.Command.ObjectRights.SetObjectRightsOptions options = SetObjectRightsTool.BuildOptions(args);

		// Assert
		options.TimeOut.Should().Be(25_000, because: "one request may take at most 25 s");
		options.MaxAttempts.Should().Be(1, because: "a retry would multiply the wait inside the worker budget");
		options.CallBudget.Should().Be(TimeSpan.FromSeconds(100),
			because: "all requests share a limit below the 120 s worker kill, so the result is reported before it");
		(options.CallBudget!.Value.TotalMilliseconds).Should().BeGreaterThanOrEqualTo(4.0 * options.TimeOut,
			because: "the budget leaves room for the reads before the save and for the save plus its read-back");
		options.Confirm.Should().BeTrue(because: "the host's approval of the call is the confirmation");
		options.Revoke.Should().BeTrue(because: "the arguments map one to one");
	}

	// The facts a host reads for one call, by the catalog's rule: the entries whose argument value matches (or whose
	// argument is absent, for a when-absent entry), and the widest of each fact among them; no match keeps the tool's.
	private static (Clio.Command.McpServer.McpToolEffect Effect, Clio.Command.McpServer.McpToolEnvironmentImpact Impact)
		FactsFor(params (string Argument, string Value)[] call) {
		Clio.Command.McpServer.McpToolFactsReader.TryGet(SetObjectRightsTool.ToolName, out var facts).Should().BeTrue();
		var matched = facts.ByArgument.Where(entry => call.Any(arg => arg.Argument == entry.Argument)
				? call.Any(arg => arg.Argument == entry.Argument
					&& string.Equals(arg.Value, entry.Value, StringComparison.OrdinalIgnoreCase))
				: entry.WhenAbsent)
			.ToList();
		return matched.Count == 0
			? (facts.Effect, facts.EnvironmentImpact)
			: (matched.Max(entry => entry.Effect), matched.Max(entry => entry.EnvironmentImpact));
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 MINOR 5: set-object-rights rebuilds the environment (a configuration publish) only when it turns the operation-permissions switch; a plain grant is a change that rebuilds nothing, and exclusive and remove-row stay destroy.")]
	public void SetObjectRightsFacts_ShouldRebuildOnlyWhenTheSwitchTurns() {
		// Arrange
		var none = Clio.Command.McpServer.McpToolEnvironmentImpact.None;
		var change = Clio.Command.McpServer.McpToolEffect.Change;
		var destroy = Clio.Command.McpServer.McpToolEffect.Destroy;

		// Act
		var grant = FactsFor(("operations", "read"));
		var enable = FactsFor(("enable-operation-permissions", "true"));
		var disable = FactsFor(("disable-operation-permissions", "true"));
		var exclusive = FactsFor(("exclusive", "true"));
		var removeRow = FactsFor(("remove-row", "true"));

		// Assert
		grant.Should().Be((change, none), because: "a grant without a switch flag saves rows only");
		enable.Impact.Should().NotBe(none, because: "enabling stores the switch in the schema and publishes");
		disable.Impact.Should().NotBe(none, because: "disabling stores the switch in the schema and publishes");
		exclusive.Should().Be((destroy, none), because: "exclusive clears the operations on every other row, and publishes nothing");
		removeRow.Should().Be((destroy, none), because: "removing a row can widen access, and publishes nothing");
	}

	[Test]
	[Category("Unit")]
	[Description("Round 3 M1: a call that turns the operation-permissions switch also saves the schema and publishes, so it gets the longer switch budget (room for seven requests) while each request keeps one attempt of at most 25 s, and the tool is declared ParentKillExtended like the other calls that build the configuration.")]
	[TestCase(true, false)]
	[TestCase(false, true)]
	public void SetObjectRightsTool_ShouldUseTheSwitchBudget_WhenTheCallTurnsTheSwitch(bool enable, bool disable) {
		// Arrange
		SetObjectRightsArgs args = new("sandbox", "UsrFoo", "6a4c2f1e-8b3d-4e5a-9c7f-0d1e2b3a4c5d", "read",
			EnableOperationPermissions: enable ? true : null, DisableOperationPermissions: disable ? true : null);

		// Act
		Clio.Command.ObjectRights.SetObjectRightsOptions options = SetObjectRightsTool.BuildOptions(args);

		// Assert
		options.TimeOut.Should().Be(25_000, because: "each designer request keeps the call's request timeout");
		options.MaxAttempts.Should().Be(1, because: "a retry would multiply the wait");
		options.CallBudget.Should().Be(SetObjectRightsTool.McpSwitchCallBudget);
		(options.CallBudget!.Value - Clio.Command.ObjectRights.OperationPermissionsSwitchStore.PublishCost)
			.TotalMilliseconds.Should().BeGreaterThanOrEqualTo(9.0 * options.TimeOut,
				because: "the reads before the row save, the row save, the store's designer requests, the read-back and the publish's own cost must fit");
		System.Reflection.CustomAttributeExtensions.GetCustomAttribute<Clio.Command.McpServer.McpToolExecutionAttribute>(
				typeof(SetObjectRightsTool).GetMethod(nameof(SetObjectRightsTool.SetObjectRights))!)!
			.BudgetPolicy.Should().Be(Clio.Command.McpServer.McpToolBudgetPolicy.ParentKillExtended,
				because: "a call that publishes the configuration is declared like the other configuration builds");
	}

	[Test]
	[Category("Unit")]
	[Description("An MCP get-object-rights call fits the read deadline (120 s): one attempt of at most 30 s per request and a shared 90 s limit.")]
	public void GetObjectRightsTool_ShouldBoundEveryRequestByTheReadBudget_WhenBuildingOptions() {
		// Arrange
		GetObjectRightsArgs args = new("sandbox", "UsrFoo", IncludeConnected: true);

		// Act
		Clio.Command.ObjectRights.GetObjectRightsOptions options = GetObjectRightsTool.BuildOptions(args);

		// Assert
		options.TimeOut.Should().Be(30_000, because: "one request may take at most 30 s");
		options.MaxAttempts.Should().Be(1, because: "a retry would multiply the wait inside the read deadline");
		options.ReadBudget.Should().Be(TimeSpan.FromSeconds(90), because: "the listing stops before the 120 s deadline");
		options.IncludeConnected.Should().BeTrue(because: "the arguments map one to one");
	}
}
