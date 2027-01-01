using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.ObjectRights;
using Clio.Common;
using Clio.Common.ObjectRights;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Behaviour of the object-rights MCP tools beyond their attributes: how the args map onto the command options,
/// the one-call apply (the host approval is the confirmation) with <c>preview</c> as a dry run, the refusal of
/// unknown or misspelled argument names before any read or write, and redaction of both the success and the
/// failure payloads.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ObjectRightsToolBehaviourTests {

	private const string Grantee = "720b771c-e7a7-4f31-9cfb-52cd21c3739f";
	private static readonly Guid GranteeId = Guid.Parse(Grantee);
	private static readonly Guid AllEmployees = Guid.Parse("a29a3ba5-4b0d-de11-9a51-005056c00008");
	private const string SecretUri = "https://tenant.example/0/ServiceModel/RightManagementService.svc/GetAdministratedObject";

	private ILogger _logger;
	private IObjectRightsWriter _writer;
	private IObjectRightsReader _reader;
	private Clio.Tests.Command.ObjectRights.RunningAsListedReader _rights;
	private IConnectedObjectsResolver _connected;
	private IToolCommandResolver _resolver;
	private SetObjectRightsOptions _capturedSet;
	private GetObjectRightsOptions _capturedGet;

	[SetUp]
	public void SetUp() {
		_logger = Substitute.For<ILogger>();
		// BaseTool snapshots the tool logger's captured messages after the run and clears them; the substitute
		// captures what the command writes so the response carries it, as the real logger does.
		List<LogMessage> messages = new();
		_logger.LogMessages.Returns(_ => messages.ToList());
		_logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => messages.Add(new InfoMessage((string)call[0])));
		_logger.When(l => l.WriteWarning(Arg.Any<string>())).Do(call => messages.Add(new WarningMessage((string)call[0])));
		_logger.When(l => l.WriteError(Arg.Any<string>())).Do(call => messages.Add(new ErrorMessage((string)call[0])));
		_logger.When(l => l.ClearMessages()).Do(_ => messages.Clear());
		_writer = Substitute.For<IObjectRightsWriter>();
		// null is a successful save (a substitute would otherwise return an empty string, which is an error).
		_writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(), Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())
			.Returns(ObjectRightsSaveResult.Saved);
		_reader = Substitute.For<IObjectRightsReader>();
		_rights = new Clio.Tests.Command.ObjectRights.RunningAsListedReader(_reader);
		_connected = Substitute.For<IConnectedObjectsResolver>();
		_connected.Resolve(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<int?>())
			.Returns(callInfo => new ConnectedObjectsResolution(new[] { (string)callInfo[0] }, Array.Empty<string>()));
		// The object before the change, then the object as the save left it (the read-back).
		ObjectRightsInfo before = new(true, "UsrFoo", "UsrFoo", true,
			new[] { new RoleOperationRights(AllEmployees, "All employees", 0, true, true, true, true) });
		ObjectRightsInfo after = before with {
			Roles = before.Roles.Append(new RoleOperationRights(GranteeId, "Grantee", 1, true, true, true, false)).ToArray()
		};
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>()).Returns(before, before, after);
		_resolver = Substitute.For<IToolCommandResolver>();
		_capturedSet = null;
		_switchStore = null;
		_binder = null;
		_unboundRoles = null;
		_capturedGet = null;
		_resolver.Resolve<SetObjectRightsCommand>(Arg.Do<EnvironmentOptions>(o => _capturedSet = (SetObjectRightsOptions)o))
			.Returns(_ => SetCommand());
		_resolver.Resolve<GetObjectRightsCommand>(Arg.Do<EnvironmentOptions>(o => _capturedGet = (GetObjectRightsOptions)o))
			.Returns(_ => new GetObjectRightsCommand(_reader, _connected, Substitute.For<IObjectRecordCounter>(), _logger));
	}

	private SetObjectRightsCommand SetCommand() =>
		new(_rights, _rights.RuntimeReader, _writer, new ObjectRightsPlanner(), Granted(), new ObjectRightsReadBackVerifier(),
			_binder ?? Clio.Tests.Command.ObjectRights.ObjectRightsBinderStub.Binding(),
			_unboundRoles ?? Clio.Tests.Command.ObjectRights.ObjectRightsBinderStub.UnboundRoles(),
			Clio.Tests.Command.ObjectRights.ObjectRightsBinderStub.Lease(),
			_switchStore ?? Clio.Tests.Command.ObjectRights.ObjectRightsBinderStub.SwitchStore(),
			Substitute.For<IInteractiveConsole>(), _logger);

	private IOperationPermissionsSwitchStore _switchStore;
	private IObjectRightsPackageBinder _binder;
	private IUnboundRoleFinder _unboundRoles;

	private SetObjectRightsTool SetTool() => new(SetCommand(), _logger, _resolver);

	private ObjectRightsToolResponse Set(SetObjectRightsArgs args) =>
		SetTool().SetObjectRights(args).GetAwaiter().GetResult();

	private GetObjectRightsTool GetTool() => new(new GetObjectRightsCommand(_reader, _connected, Substitute.For<IObjectRecordCounter>(), _logger), _logger, _resolver);

	private static IGranteeLookup Granted() {
		IGranteeLookup lookup = Substitute.For<IGranteeLookup>();
		lookup.ResolveGranteeName(Arg.Any<Guid>(), Arg.Any<CreatioRequestOptions>()).Returns("Grantee");
		return lookup;
	}

	private static T Bind<T>(string json) =>
		JsonSerializer.Deserialize<T>(json, Clio.BindingsModule.CreateMcpSerializerOptions())!;

	private void NothingSaved() => _writer.DidNotReceiveWithAnyArgs().Save(default, default, default, default);

	[TestCase("revok")]
	[TestCase("operation")]
	[TestCase("disable-operation-permission")]
	[TestCase("include-connected")]
	[TestCase("confirmation-code")]
	[TestCase("confirm")]
	[TestCase("allow-security-object")]
	[Description("A misspelled or retired set-object-rights argument is refused before any read or write — a typo is never dropped by the serializer and turned into the opposite change, and a caller still on the old contract (include-connected, confirmation-code, confirm, allow-security-object) is told so instead of being half-understood.")]
	public void SetObjectRights_ShouldRefuseBeforeAnyReadOrWrite_WhenAnArgumentIsUnknown(string unknown) {
		// Arrange
		SetObjectRightsArgs args = Bind<SetObjectRightsArgs>(
			$$"""{"environment-name":"dev","entity-schema-name":"UsrFoo","grantee":"{{Grantee}}","operations":"read","{{unknown}}":true}""");

		// Act
		ObjectRightsToolResponse response = Set(args);

		// Assert
		response.Success.Should().BeFalse(because: "an unknown argument name must be refused, not silently dropped");
		response.Error.Should().Contain(unknown, because: "the refusal names the offending key");
		_resolver.DidNotReceive().Resolve<SetObjectRightsCommand>(Arg.Any<EnvironmentOptions>());
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
		NothingSaved();
	}

	[Test]
	[Description("A call whose rights are in place and whose package part failed answers success=false, and the fields say which part failed and which role is the cause.")]
	public void SetObjectRights_ShouldTellTheTwoPartsApart_WhenOnlyTheBindingFails() {
		// Arrange
		_binder = Clio.Tests.Command.ObjectRights.ObjectRightsBinderStub.Binding();
		_binder.Bind(default, default, default).ReturnsForAnyArgs(
			new ObjectRightsBindingResult(ObjectRightsBindingStatus.Failed, Error: "SaveSchema failed"));
		_unboundRoles = Clio.Tests.Command.ObjectRights.ObjectRightsBinderStub.UnboundOnlyAtTheBinding(
			new UnboundRole(GranteeId, "Grantee", 6, AllEmployees, 0, true));

		// Act
		ObjectRightsToolResponse response = Set(new SetObjectRightsArgs("dev", "UsrFoo", Grantee, "read,create,edit"));
		using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(response));

		// Assert
		response.Success.Should().BeFalse(because: "the app does not carry the rights yet");
		json.RootElement.GetProperty("site-change").GetString().Should().Be("applied", because: "the rights are in place");
		json.RootElement.GetProperty("package-binding").GetString().Should().Be("failed", because: "the binding was refused");
		JsonElement role = json.RootElement.GetProperty("unbound-roles")[0];
		role.GetProperty("id").GetGuid().Should().Be(GranteeId, because: "the cause is named by id");
		role.GetProperty("kind").GetString().Should().Be("functional", because: "the next step depends on the kind");
	}

	[Test]
	[Description("A grant to a role that no package carries is refused before the first write: success=false, nothing changed on the site, the package part not attempted, and the role named as data.")]
	public void SetObjectRights_ShouldSayNothingChanged_WhenARoleIsInNoPackage() {
		// Arrange
		_unboundRoles = Clio.Tests.Command.ObjectRights.ObjectRightsBinderStub.UnboundRoles(
			new UnboundRole(GranteeId, "Grantee", 6, AllEmployees, 0, true));

		// Act
		ObjectRightsToolResponse response = Set(new SetObjectRightsArgs("dev", "UsrFoo", Grantee, "read"));
		using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(response));

		// Assert
		response.Success.Should().BeFalse(because: "the rows could not be bound");
		json.RootElement.GetProperty("site-change").GetString().Should().Be("none", because: "nothing was written");
		json.RootElement.GetProperty("package-binding").GetString().Should().Be("not-attempted",
			because: "the call ended before the package part");
		json.RootElement.GetProperty("unbound-roles")[0].GetProperty("id").GetGuid().Should().Be(GranteeId,
			because: "the cause is named by id");
		NothingSaved();
	}

	[Test]
	[Description("The contract an agent reads names every value of the two status fields and what an empty and an absent unbound-roles mean: the contract lists no output fields.")]
	public void SetObjectRightsDescription_ShouldNameEveryValueOfTheResultFields() {
		// Act
		McpToolSchemaCatalog.TryGetSchemaContract(SetObjectRightsTool.ToolName, out ToolContractDefinition contract);

		// Assert
		ResultValues<ObjectRightsSiteChange>("site-change").Should().BeSubsetOf(Listed("site-change"),
			because: "the caller branches on the value");
		ResultValues<ObjectRightsPackageOutcome>("package-binding").Should().BeSubsetOf(Listed("package-binding"),
			because: "the caller branches on the value");
		contract.Description.Should().Contain("unbound-roles: [] = none missing, absent = not known",
			because: "an absent list read as none missing sends the caller the wrong way");

		static string[] ResultValues<T>(string field) where T : struct, Enum => Enum.GetNames<T>()
			.Select(JsonNamingPolicy.KebabCaseLower.ConvertName).ToArray();

		string[] Listed(string field) {
			string text = contract.Description;
			int start = text.IndexOf(field + ": ", StringComparison.Ordinal);
			start.Should().BeGreaterThan(-1, because: $"{field} is described");
			start += field.Length + 2;
			return text[start..text.IndexOf('.', start)].Split(" | ").Select(value => value.Split(' ')[0]).ToArray();
		}
	}

	[Test]
	[Description("A refused argument changes nothing and attempts no binding, and get-object-rights answers none of the write's fields.")]
	public void Responses_ShouldCarryTheWriteFieldsOnlyForWrites() {
		// Arrange
		SetObjectRightsArgs refused = Bind<SetObjectRightsArgs>(
			$$"""{"environment-name":"dev","entity-schema-name":"UsrFoo","grantee":"{{Grantee}}","operations":"read","revok":true}""");

		// Act
		ObjectRightsToolResponse write = Set(refused);
		ObjectRightsToolResponse read = GetTool().GetObjectRights(Bind<GetObjectRightsArgs>(
			"""{"environment-name":"dev","entity-schema-name":"UsrFoo"}"""));

		// Assert
		write.SiteChange.Should().Be("none", because: "the call was refused before any write");
		write.PackageBinding.Should().Be("not-attempted", because: "the call was refused before the binding");
		JsonSerializer.Serialize(write).Should().NotContain("unbound-roles", because: "nothing was checked");
		JsonSerializer.Serialize(read).Should().NotContain("site-change", because: "a read changes nothing")
			.And.NotContain("package-binding", because: "a read binds nothing");
	}

	[Test]
	[Description("A misspelled get-object-rights argument is refused instead of silently reporting every role.")]
	public void GetObjectRights_ShouldRefuse_WhenAnArgumentIsUnknown() {
		// Arrange
		GetObjectRightsArgs args = Bind<GetObjectRightsArgs>(
			$$"""{"environment-name":"dev","entity-schema-name":"UsrFoo","grantee-id":"{{Grantee}}"}""");

		// Act
		ObjectRightsToolResponse response = GetTool().GetObjectRights(args);

		// Assert
		response.Success.Should().BeFalse(because: "an unknown argument name must be refused");
		response.Error.Should().Contain("grantee-id", because: "the refusal names the offending key");
		_resolver.DidNotReceive().Resolve<GetObjectRightsCommand>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Description("With only the required args, the tool maps to a confirmed, non-revoking grant with every transition flag off: the host's approval of the call is the confirmation.")]
	public void SetObjectRights_ShouldMapToAConfirmedGrant_WhenOnlyTheRequiredArgsArePassed() {
		// Arrange
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read,create,edit");

		// Act
		ObjectRightsToolResponse response = Set(args);

		// Assert
		response.Success.Should().BeTrue(because: $"the grant was saved and read back. Error: {response.Error}");
		_capturedSet.Should().NotBeNull(because: "the command must have been resolved for the call");
		_capturedSet.Environment.Should().Be("dev", because: "environment-name maps onto Environment");
		_capturedSet.EntitySchemaName.Should().Be("UsrFoo", because: "entity-schema-name maps through");
		_capturedSet.Grantee.Should().Be(Grantee, because: "grantee maps through");
		_capturedSet.Operations.Should().Be("read,create,edit", because: "operations maps through");
		_capturedSet.Revoke.Should().BeFalse(because: "an omitted revoke is a grant");
		_capturedSet.EnableOperationPermissions.Should().BeFalse(because: "enabling is an explicit opt-in only");
		_capturedSet.DisableOperationPermissions.Should().BeFalse(because: "disabling is an explicit opt-in only");
		_capturedSet.Preview.Should().BeFalse(because: "a call without preview applies the change");
		_capturedSet.Confirm.Should().BeTrue(because: "MCP cannot prompt; the host approval of the call is the confirmation");
		_capturedSet.Package.Should().BeNull(because: "an omitted package leaves the choice to the object's own package");
		_writer.ReceivedWithAnyArgs(1).Save(default, default, default, default);
	}

	[Test]
	[Description("preview=true maps to an unconfirmed dry run: nothing is saved.")]
	public void SetObjectRights_ShouldRunADryRun_WhenPreviewIsTrue() {
		// Arrange
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read,create,edit", Preview: true);

		// Act
		ObjectRightsToolResponse response = Set(args);

		// Assert
		response.Success.Should().BeTrue(because: "a preview of an allowed change is not a failure");
		_capturedSet.Preview.Should().BeTrue(because: "preview maps through");
		_capturedSet.Confirm.Should().BeFalse(because: "a dry run is never confirmed");
		response.Output.Should().Contain("PREVIEW", because: "the dry run says that nothing was changed");
		NothingSaved();
	}

	[Test]
	[Description("Every explicit transition flag maps through: enable on a grant, and a disable alone, with no grantee and no operations.")]
	public void SetObjectRights_ShouldMapTransitionFlags_WhenProvided() {
		// Arrange
		SetObjectRightsArgs grant = new("dev", "UsrFoo", Grantee, Operations: "read", EnableOperationPermissions: true);
		SetObjectRightsArgs disable = new("dev", "UsrFoo", DisableOperationPermissions: true);

		// Act
		Set(grant);
		SetObjectRightsOptions grantOptions = _capturedSet;
		Set(disable);

		// Assert
		grantOptions.EnableOperationPermissions.Should().BeTrue(because: "enable-operation-permissions maps through");
		grantOptions.Operations.Should().Be("read", because: "operations maps through");
		_capturedSet.DisableOperationPermissions.Should().BeTrue(because: "disable-operation-permissions maps through");
		_capturedSet.Grantee.Should().BeNull(because: "a disable names no grantee");
		_capturedSet.Operations.Should().BeNull(because: "a disable names no operation");
	}

	[Test]
	[Description("package maps through, so it decides which package the object's rows are bound to.")]
	public void SetObjectRights_ShouldMapPackage_WhenProvided() {
		// Arrange
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read", Package: "UsrAppRights");

		// Act
		Set(args);

		// Assert
		_capturedSet.Should().NotBeNull(because: "the command must have been resolved for the call");
		_capturedSet.Package.Should().Be("UsrAppRights", because: "package maps onto the command's Package");
	}

	[Test]
	[Description("disable-operation-permissions alone turns the switch off over MCP in one call: the rows are saved as read and the result says the switch is off.")]
	public void SetObjectRights_ShouldTurnTheSwitchOff_WhenDisableIsCalledAlone() {
		// Arrange
		ObjectRightsInfo before = new(true, "UsrFoo", "UsrFoo", true,
			new[] { new RoleOperationRights(AllEmployees, "All employees", 0, true, true, true, true) });
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(before, before, before with { AdministratedByOperations = false });

		// Act
		ObjectRightsToolResponse response = Set(
			new SetObjectRightsArgs("dev", "UsrFoo", DisableOperationPermissions: true));

		// Assert
		response.Success.Should().BeTrue(because: $"the switch went off as planned. Error: {response.Error}");
		response.Output.Should().Contain("operation permissions turned OFF", because: "the result names the switch");
		_writer.Received(1).Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Is<ObjectPermissionSwitches>(sent => !sent.Operations),
			Arg.Is<ObjectRightsState>(state => !state.AdministratedByOperations && state.Roles.Count == 1),
			Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("On MCP each get-object-rights read gets one attempt of at most 30 s and the listing a 90 s budget, so the answer arrives before the MCP read deadline instead of being lost to it.")]
	public void GetObjectRights_ShouldBoundTheRead_WhenCalledOverMcp() {
		// Arrange
		GetObjectRightsArgs args = new("dev", "UsrFoo", IncludeConnected: true);

		// Act
		GetTool().GetObjectRights(args);

		// Assert
		_capturedGet.TimeOut.Should().Be(30_000, because: "one read may take at most 30 s");
		_capturedGet.MaxAttempts.Should().Be(1, because: "a hang is not retried under the read deadline");
		_capturedGet.ReadBudget.Should().Be(TimeSpan.FromSeconds(90), because: "the listing stops before the 120 s deadline");
	}

	[TestCase(null, false, "--operations is required", TestName = "SetObjectRights_ShouldRefuseAGrant_WhenOperationsAreOmitted")]
	[TestCase(null, true, "--operations is required", TestName = "SetObjectRights_ShouldRefuseARevoke_WhenOperationsAreOmitted")]
	[TestCase("", true, "no operation given", TestName = "SetObjectRights_ShouldRefuseARevoke_WhenOperationsAreEmpty")]
	[Description("A call must name its operations: the approved arguments show what is granted or taken away, and nothing is granted by default.")]
	public void SetObjectRights_ShouldRefuse_WhenTheCallNamesNoOperation(string operations, bool revoke, string expected) {
		// Arrange
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, Operations: operations, Revoke: revoke);

		// Act
		ObjectRightsToolResponse response = Set(args);

		// Assert
		response.Success.Should().BeFalse(because: "a call with no named operation is refused");
		response.Error.Should().Contain(expected, because: "the refusal names what is missing");
		_reader.DidNotReceiveWithAnyArgs().GetObjectRights(default, default);
		NothingSaved();
	}

	[Test]
	[Description("A refused change (a grant that would turn operation permissions on without the flag) fails the call and saves nothing.")]
	public void SetObjectRights_ShouldFailAndNotSave_WhenPlanIsRefused() {
		// Arrange
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(new ObjectRightsInfo(true, "UsrFoo", "UsrFoo", false,
				new[] { new RoleOperationRights(AllEmployees, "All employees", 0, true, true, true, true) }));

		// Act
		ObjectRightsToolResponse response = Set(new SetObjectRightsArgs("dev", "UsrFoo", Grantee, "read"));

		// Assert
		response.Success.Should().BeFalse(because: "turning operation permissions on must be named in the arguments");
		response.Error.Should().Contain("enable-operation-permissions", because: "the refusal names the flag to pass");
		NothingSaved();
	}

	[Test]
	[Description("get-object-rights maps its args onto the command options.")]
	public void GetObjectRights_ShouldMapEveryArgument_WhenAllArePassed() {
		// Arrange
		GetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, IncludeConnected: true);

		// Act
		ObjectRightsToolResponse response = GetTool().GetObjectRights(args);

		// Assert
		response.Success.Should().BeTrue(because: "the read succeeded");
		_capturedGet.Environment.Should().Be("dev", because: "environment-name maps onto Environment");
		_capturedGet.EntitySchemaName.Should().Be("UsrFoo", because: "entity-schema-name maps through");
		_capturedGet.Grantee.Should().Be(Grantee, because: "grantee maps through");
		_capturedGet.IncludeConnected.Should().BeTrue(because: "include-connected maps through");
	}

	[Test]
	[Description("When the command throws, the tool fails and the service URI in the exception text is redacted.")]
	public void SetObjectRights_ShouldFailRedacted_WhenCommandThrows() {
		// Arrange
		_reader.GetObjectRights(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => throw new ArgumentException("failed at " + SecretUri));

		// Act
		ObjectRightsToolResponse response = Set(new SetObjectRightsArgs("dev", "UsrFoo", Grantee, "read"));

		// Assert
		response.Success.Should().BeFalse(because: "a thrown command is a failure");
		response.Error.Should().NotBeNullOrWhiteSpace(because: "the failure carries the exception text, redacted");
		response.Error.Should().NotContain("tenant.example",
			because: "service URIs must not cross the MCP boundary unredacted");
		response.Error.Should().Contain("[redacted-uri]", because: "the URI is replaced, not dropped with the message");
	}

	// ---- ObjectRightsToolResponse redaction ----

	[Test]
	[Description("A successful (exit 0) run maps its output and still redacts embedded service text such as a request URI or an HTML error body.")]
	public void From_ShouldRedactOutput_WhenExitCodeIsZero() {
		// Arrange
		CommandExecutionResult result = new(0, [
			new InfoMessage("  UsrFoo: granted [read] for grantee " + Grantee + "."),
			new WarningMessage("  UsrBar: could not read object rights (" + SecretUri + " <html>Request Error</html>).")
		]);

		// Act
		ObjectRightsToolResponse response = ObjectRightsToolResponse.From(result);

		// Assert
		response.Success.Should().BeTrue(because: "exit code 0 is a success");
		response.Output.Should().Contain("granted [read]", because: "the ordinary output is preserved");
		response.Output.Should().Contain("[redacted-uri]", because: "a request URI in a success-path warning is redacted");
		response.Output.Should().NotContain("tenant.example", because: "the host must not leak on the success path");
	}

	[Test]
	[Description("A failed (exit 1) run maps its messages to a redacted error.")]
	public void From_ShouldRedactError_WhenExitCodeIsNonZero() {
		// Arrange
		CommandExecutionResult result = new(1, [new ErrorMessage("  UsrFoo: save failed at " + SecretUri)]);

		// Act
		ObjectRightsToolResponse response = ObjectRightsToolResponse.From(result);

		// Assert
		response.Success.Should().BeFalse(because: "a non-zero exit code is a failure");
		response.Error.Should().Contain("[redacted-uri]", because: "the error path is redacted");
		response.Output.Should().BeNull(because: "a failure carries its text in error, not output");
	}

	[Test]
	[Description("APD-21127: a failed run answers with the failure as the first line of error, even when "
		+ "the command logged a warning and its progress first. A host shows a failure's first line as its reason.")]
	public void From_ShouldPutTheFailureFirst_WhenWarningsAndProgressWereLoggedBeforeIt() {
		// Arrange: the order set-object-rights logged in a rehearsal: the OData build-status warning,
		// the publish and the grant, and only then the binding failure.
		const string buildStatusWarning = "The OData entities build status could not be read - the environment did not "
			+ "answer IsODataBuildRunning with a usable response. Starting 'UsrOrder' without waiting for a "
			+ "running build.";
		const string failure = "Error: 'Order' (UsrOrder): the operation permissions are in place, but "
			+ "they are NOT bound to package 'UsrOrder': SaveSchema failed: Data is not bound for connected "
			+ "object \"SysAdminUnit\" by column \"SysAdminUnit\".";
		CommandExecutionResult result = new(1, [
			new WarningMessage(buildStatusWarning),
			new InfoMessage("Schema 'UsrOrder' published in 25.0s."),
			new InfoMessage("'Order' (UsrOrder): granted [read/create/edit] to grantee 'Order managers'."),
			new ErrorMessage(failure)
		]);

		// Act
		ObjectRightsToolResponse response = ObjectRightsToolResponse.From(result);

		// Assert
		response.Success.Should().BeFalse(because: "a non-zero exit code is a failure");
		response.Error.Split('\n')[0].Should().Be(failure,
			because: "the failure, not a warning logged before it, is what the call's first line must name");
		response.Error.Should().Contain(buildStatusWarning, because: "the warning still travels, after the failure");
		response.Error.Should().Contain("published in 25.0s",
			because: "what the call did before it failed still travels, after the failure");
		response.Error.IndexOf("published", StringComparison.Ordinal).Should()
			.BeLessThan(response.Error.IndexOf("granted", StringComparison.Ordinal),
				because: "the lines after the failure keep the order they were logged in");
	}

	[Test]
	[Description("An exception maps to a redacted failure.")]
	public void FromError_ShouldRedactTheMessage_WhenTheExceptionCarriesAHost() {
		// Arrange
		Exception exception = new InvalidOperationException("boom at " + SecretUri);

		// Act
		ObjectRightsToolResponse response = ObjectRightsToolResponse.FromError(exception);

		// Assert
		response.Success.Should().BeFalse(because: "an exception is a failure");
		response.Error.Should().Contain("[redacted-uri]", because: "exception text is redacted");
		response.Error.Should().NotContain("tenant.example", because: "the host must not leak");
	}

	[Test]
	[Description("Round 4 MJ1: a switch call that has not finished by the response deadline answers an IN PROGRESS note (not a verdict) that tells the caller not to re-run and when to read the object back, while the work goes on.")]
	public void SetObjectRights_ShouldAnswerInProgress_WhenASwitchCallOutlivesTheResponseDeadline() {
		// Arrange
		using System.Threading.ManualResetEventSlim release = new(false);
		using System.Threading.ManualResetEventSlim storeReached = new(false);
		_switchStore = Substitute.For<IOperationPermissionsSwitchStore>();
		_switchStore.Write(default, default, default, default, default, default).ReturnsForAnyArgs(_ => {
			storeReached.Set();
			release.Wait(TimeSpan.FromSeconds(10));
			return new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.Stored);
		});
		SetObjectRightsTool tool = SetTool();
		tool.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(200);
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read", EnableOperationPermissions: true);

		// Act
		ObjectRightsToolResponse response;
		bool reached;
		try {
			response = tool.SetObjectRights(args).GetAwaiter().GetResult();
			reached = storeReached.Wait(TimeSpan.FromSeconds(10));
		} finally {
			release.Set();
		}

		// Assert
		reached.Should().BeTrue(because: "the work goes on past the deadline");
		response.Success.Should().BeFalse(because: "nothing is confirmed yet");
		response.SiteChange.Should().Be("unknown", because: "the work goes on");
		response.PackageBinding.Should().Be("unknown", because: "the work goes on");
		response.Error.Should().StartWith("IN PROGRESS").And.Contain("Do NOT run the call again at once")
			.And.Contain($"after about {SetObjectRightsTool.McpSwitchCallBudget.TotalSeconds:0} s, longer while the binding is written")
			.And.Contain("every clio call to this environment waits")
			.And.Contain("run the SAME set-object-rights call once more, whatever get-object-rights reads")
			.And.Contain("get-object-rights entity-schema-name=UsrFoo");
	}

	[Test]
	[Description("Round 4 MJ1: a switch call that finishes within the response deadline returns its own result through the envelope.")]
	public void SetObjectRights_ShouldReturnTheResult_WhenASwitchCallFinishesInTime() {
		// Arrange
		SetObjectRightsTool tool = SetTool();
		tool.ResponseDeadlineOverride = TimeSpan.FromSeconds(30);
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read", EnableOperationPermissions: true);

		// Act
		ObjectRightsToolResponse response = tool.SetObjectRights(args).GetAwaiter().GetResult();

		// Assert
		(response.Output ?? response.Error).Should().NotStartWith("IN PROGRESS",
			because: "a finished call answers with its own verdict");
	}

	[TestCase(true, false, false, true)]
	[TestCase(false, true, false, true)]
	[TestCase(true, false, true, false)]
	[TestCase(false, false, false, false)]
	[Description("Round 4 MJ1: only a confirmed call that turns the switch runs under the response-deadline envelope; a preview or a call without a switch flag answers inline.")]
	public void WritesSwitch_ShouldSelectOnlyConfirmedSwitchCalls(bool enable, bool disable, bool preview, bool expected) {
		// Arrange
		SetObjectRightsOptions options = new() {
			EnableOperationPermissions = enable, DisableOperationPermissions = disable, Preview = preview
		};

		// Act
		bool writes = SetObjectRightsTool.WritesSwitch(options);

		// Assert
		writes.Should().Be(expected);
	}

	[Test]
	[Description("Round 5 item 4: a client cancel before the call's first write answers that nothing was changed, and the detached work then writes nothing.")]
	public void SetObjectRights_ShouldChangeNothing_WhenCancelledBeforeTheFirstWrite() {
		// Arrange
		using System.Threading.ManualResetEventSlim workEnded = new(false);
		_logger.When(l => l.WriteError(Arg.Is<string>(m => m.Contains("cancelled before its first write"))))
			.Do(_ => workEnded.Set());
		using System.Threading.CancellationTokenSource cancel = new();
		cancel.Cancel();
		SetObjectRightsTool tool = SetTool();
		tool.ResponseDeadlineOverride = TimeSpan.FromSeconds(30);
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read", EnableOperationPermissions: true);

		// Act
		ObjectRightsToolResponse response = tool.SetObjectRights(args, cancellationToken: cancel.Token)
			.GetAwaiter().GetResult();

		// Assert
		workEnded.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue(because: "the work stops at its point of no return");
		response.Success.Should().BeFalse();
		response.Error.Should().Contain("cancelled before its first write").And.Contain("Nothing was changed");
		response.SiteChange.Should().Be("none", because: "nothing was written");
		response.PackageBinding.Should().Be("not-attempted", because: "nothing was written");
		NothingSaved();
	}

	[Test]
	[Description("A switch call whose turn comes after it answered IN PROGRESS still writes, although the end of its request has cancelled the request's token by then.")]
	public async System.Threading.Tasks.Task SetObjectRights_ShouldWrite_WhenItsTurnComesAfterItsRequestEnded() {
		// Arrange
		using System.Threading.ManualResetEventSlim isItsTurn = new(false);
		using System.Threading.ManualResetEventSlim saved = new(false);
		_resolver.Resolve<SetObjectRightsCommand>(Arg.Any<EnvironmentOptions>()).Returns(_ => {
			isItsTurn.Wait(TimeSpan.FromSeconds(10));
			return SetCommand();
		});
		_writer.When(writer => writer.Save(Arg.Any<ObjectRightsSnapshot>(), Arg.Any<ObjectPermissionSwitches>(),
			Arg.Any<ObjectRightsState>(), Arg.Any<CreatioRequestOptions>())).Do(_ => saved.Set());
		using System.Threading.CancellationTokenSource request = new();
		SetObjectRightsTool tool = SetTool();
		tool.ResponseDeadlineOverride = TimeSpan.FromMilliseconds(100);
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read", EnableOperationPermissions: true);

		// Act
		ObjectRightsToolResponse response = await tool.SetObjectRights(args, cancellationToken: request.Token);
		await request.CancelAsync();
		isItsTurn.Set();
		bool wrote = saved.Wait(TimeSpan.FromSeconds(10));

		// Assert
		response.Error.Should().StartWith("IN PROGRESS", because: "the call was answered before its turn came");
		wrote.Should().BeTrue(because: "the answer said that the work goes on");
	}

	[Test]
	[Description("Round 5 item 4: a client cancel after the call started writing answers the IN PROGRESS note (the work cannot be stopped), not a bare cancellation error.")]
	public void SetObjectRights_ShouldAnswerInProgress_WhenCancelledAfterWritingStarted() {
		// Arrange
		using System.Threading.ManualResetEventSlim release = new(false);
		using System.Threading.ManualResetEventSlim storeReached = new(false);
		_switchStore = Substitute.For<IOperationPermissionsSwitchStore>();
		_switchStore.Write(default, default, default, default, default, default).ReturnsForAnyArgs(_ => {
			storeReached.Set();
			release.Wait(TimeSpan.FromSeconds(10));
			return new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.Stored);
		});
		using System.Threading.CancellationTokenSource cancel = new();
		SetObjectRightsTool tool = SetTool();
		tool.ResponseDeadlineOverride = TimeSpan.FromSeconds(30);
		SetObjectRightsArgs args = new("dev", "UsrFoo", Grantee, "read", EnableOperationPermissions: true);

		// Act
		ObjectRightsToolResponse response;
		try {
			System.Threading.Tasks.Task<ObjectRightsToolResponse> call = tool.SetObjectRights(args, cancellationToken: cancel.Token);
			storeReached.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
			cancel.Cancel();
			response = call.GetAwaiter().GetResult();
		} finally {
			// The detached work holds the per-environment lock until it ends: never leave it blocked for the next test.
			release.Set();
		}

		// Assert
		response.Success.Should().BeFalse();
		response.Error.Should().StartWith("IN PROGRESS")
			.And.Contain("The request was cancelled after the call had started writing, so it could not be stopped");
		response.SiteChange.Should().Be("unknown", because: "the work could not be stopped");
		response.PackageBinding.Should().Be("unknown", because: "the work could not be stopped");
		_writer.ReceivedWithAnyArgs(1).Save(default, default, default, default);
	}
}
