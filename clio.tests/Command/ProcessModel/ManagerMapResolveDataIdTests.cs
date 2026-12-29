using System.Collections.Generic;
using System.Linq;
using Clio.Command.ProcessModel;
using Clio.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// Unit tests for <see cref="ManagerMap.ResolveDataId"/> and <see cref="ManagerMap.ResolveRole"/>
/// — the single source of truth mapping designer <c>data-id</c> strings to the element taxonomy.
/// </summary>
[TestFixture]
[Property("Module", "ProcessModel")]
[Category("Unit")]
public sealed class ManagerMapResolveDataIdTests {

	[Test]
	[Category("Unit")]
	[Description("ResolveDataId maps every start-event data-id, and the build tokens of the Timer start and the Message start in both spellings, to its matching start EventType - never Unknown, which validate-process-graph would report as an error on a graph the server builds.")]
	[TestCase("startEvent", ManagerMap.EventType.StartEvent)]
	[TestCase("startEventSignal", ManagerMap.EventType.StartSignalEvent)]
	[TestCase("startEventTimer", ManagerMap.EventType.StartTimer)]
	// The Timer start's build/describe token (ENG-91849): it does not begin with the designer's "startEvent" prefix.
	[TestCase("timerStart", ManagerMap.EventType.StartTimer)]
	[TestCase("timerstart", ManagerMap.EventType.StartTimer)]
	[TestCase("startEventMessage", ManagerMap.EventType.StartMessageEvent)]
	// The Message start's build/describe token, the same case as the Timer start's.
	[TestCase("messageStart", ManagerMap.EventType.StartMessageEvent)]
	[TestCase("messagestart", ManagerMap.EventType.StartMessageEvent)]
	public void ResolveDataId_ShouldReturnStartEventType_WhenStartDataId(string dataId, ManagerMap.EventType expected) {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveDataId(dataId);

		// Assert
		actual.Should().Be(expected,
			because: "start-event data-ids must classify as their concrete start EventType for rule R1");
		ManagerMap.ResolveRole(actual).Should().Be(ManagerMap.ProcessElementRole.Start,
			because: "the connection rules and the binding warnings recognise a start by its role");
	}

	[Category("Unit")]
	[Description("ResolveRuntimeType maps the start-event runtime classes describe reports in 'type' to their start EventType, and anything else to Unknown, so an element described with no buildType - a message start from CrtProcessBuilder 1.6.6.187 - is still recognised as a start (TC-U-12).")]
	[TestCase("ProcessSchemaStartEvent", ManagerMap.EventType.StartEvent)]
	[TestCase("ProcessSchemaStartSignalEvent", ManagerMap.EventType.StartSignalEvent)]
	[TestCase("ProcessSchemaStartTimerEvent", ManagerMap.EventType.StartTimer)]
	[TestCase("ProcessSchemaStartMessageEvent", ManagerMap.EventType.StartMessageEvent)]
	[TestCase("ProcessSchemaUserTask", ManagerMap.EventType.Unknown)]
	[TestCase("ProcessSchemaIntermediateCatchMessageEvent", ManagerMap.EventType.Unknown)]
	[TestCase(null, ManagerMap.EventType.Unknown)]
	public void ResolveRuntimeType_ShouldReturnTheStartEventType_OnlyForStartClasses(string runtimeType,
		ManagerMap.EventType expected) {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveRuntimeType(runtimeType);

		// Assert
		actual.Should().Be(expected,
			because: "only the start-event classes are mapped; the fallback must not turn another element into a start");
	}

	[Test]
	[Category("Unit")]
	[Description("ResolveDataId maps the shared endEvent data-id to EventType.EndEvent (Simple end and Terminate share it).")]
	public void ResolveDataId_ShouldReturnEndEvent_WhenEndDataId() {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveDataId("endEvent");

		// Assert
		actual.Should().Be(ManagerMap.EventType.EndEvent,
			because: "Simple end and Terminate share the endEvent data-id and must classify as EndEvent");
	}

	[Test]
	[Category("Unit")]
	[Description("ResolveDataId maps activity data-ids (data ops, user tasks, formula, script, web service, sub-process) to activity EventTypes.")]
	[TestCase("readDataUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("addDataUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("changeDataUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("deleteDataUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("activityUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("userTask", ManagerMap.EventType.UserTask)]
	[TestCase("emailTemplateUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("sendEmail", ManagerMap.EventType.UserTask)]
	[TestCase("approvalUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("approval", ManagerMap.EventType.UserTask)]
	[TestCase("openEditPageUserTask", ManagerMap.EventType.UserTask)]
	// The dedicated build token, which does NOT end with the "usertask" suffix the fallback arm matches on — so a
	// missing explicit entry would resolve a VALID graph to Unknown and validate-process-graph would reject it.
	[TestCase("openEditPage", ManagerMap.EventType.UserTask)]
	[TestCase("formulaTask", ManagerMap.EventType.FormulaTask)]
	[TestCase("scriptTask", ManagerMap.EventType.ScriptTask)]
	[TestCase("webService", ManagerMap.EventType.WebServiceTask)]
	[TestCase("callActivity", ManagerMap.EventType.SubProcess)]
	// The BUILD token for the same element, and the same trap as openEditPage above: "subprocess" does not end in
	// the "usertask" suffix, so without an explicit arm a graph carrying an element create-business-process builds
	// correctly resolves to Unknown and validate-process-graph reports a hard Error on it.
	[TestCase("subProcess", ManagerMap.EventType.SubProcess)]
	[TestCase("subprocess", ManagerMap.EventType.SubProcess)]
	// The Pre-configured page build token, for the same reason: its data-id PreconfiguredPageUserTask resolves
	// through the suffix arm while the token itself did not, so a graph containing an element the server
	// builds happily was reported as UNKNOWN by validate-process-graph.
	[TestCase("preconfiguredpage", ManagerMap.EventType.UserTask)]
	[TestCase("preconfiguredPage", ManagerMap.EventType.UserTask)]
	// The Process file element's build token and its alias (ENG-96505), carried one release before any package
	// emits them: none ends in "usertask", so without the explicit entry a described file-processing element would
	// resolve to Unknown and validate-process-graph would reject a graph the server builds. The three data-ids end
	// in the suffix and classify through the fallback arm.
	[TestCase("fileProcessing", ManagerMap.EventType.UserTask)]
	[TestCase("fileprocessing", ManagerMap.EventType.UserTask)]
	[TestCase("processFile", ManagerMap.EventType.UserTask)]
	[TestCase("processfile", ManagerMap.EventType.UserTask)]
	[TestCase("objectFileProcessingUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("processFileProcessingUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("reportFileProcessingUserTask", ManagerMap.EventType.UserTask)]
	// The Send chat message element's build token (ENG-96034): it does not end in "usertask" either; its data-id
	// SendChatMessageUserTask classifies through the fallback arm.
	[TestCase("sendChatMessage", ManagerMap.EventType.UserTask)]
	[TestCase("sendchatmessage", ManagerMap.EventType.UserTask)]
	[TestCase("sendChatMessageUserTask", ManagerMap.EventType.UserTask)]
	// The Call Creatio.ai element's build token (ENG-108506): it does not end in "usertask" either; its data-id
	// ExecuteIntentUserTask classifies through the fallback arm.
	[TestCase("callCreatioAi", ManagerMap.EventType.UserTask)]
	[TestCase("callcreatioai", ManagerMap.EventType.UserTask)]
	[TestCase("executeIntentUserTask", ManagerMap.EventType.UserTask)]
	[TestCase("eventSubProcessExpanded", ManagerMap.EventType.EventSubProcess)]
	public void ResolveDataId_ShouldReturnActivityEventType_WhenActivityDataId(string dataId, ManagerMap.EventType expected) {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveDataId(dataId);

		// Assert
		actual.Should().Be(expected,
			because: "activity data-ids must classify as their activity EventType so the validator treats them as tasks");
	}

	[Test]
	[Category("Unit")]
	[Description("ResolveDataId maps every gateway data-id to its matching gateway EventType.")]
	[TestCase("exclusiveGateway", ManagerMap.EventType.ExclusiveGateway)]
	[TestCase("parallelGateway", ManagerMap.EventType.ParallelGateway)]
	[TestCase("inclusiveGateway", ManagerMap.EventType.InclusiveGateway)]
	[TestCase("eventBasedGateway", ManagerMap.EventType.EventBasedGateway)]
	public void ResolveDataId_ShouldReturnGatewayEventType_WhenGatewayDataId(string dataId, ManagerMap.EventType expected) {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveDataId(dataId);

		// Assert
		actual.Should().Be(expected,
			because: "gateway data-ids must classify as their gateway EventType for the split/merge rules R7–R11");
	}

	[Test]
	[Category("Unit")]
	[Description("ResolveDataId maps every intermediate event data-id and build token to its exact intermediate EventType: the five buildable kinds by an exact arm, in both spellings, and the remaining catch/throw ids (the throw signal's SDK palette id, any other catch id) by the coarse prefix arms.")]
	[TestCase("intermediateCatchEventSignal", ManagerMap.EventType.IntermediateCatchSignalEvent)]
	[TestCase("signalWait", ManagerMap.EventType.IntermediateCatchSignalEvent)]
	[TestCase("signalwait", ManagerMap.EventType.IntermediateCatchSignalEvent)]
	[TestCase("intermediateCatchEventTimer", ManagerMap.EventType.IntermediateCatchTimerEvent)]
	[TestCase("timerWait", ManagerMap.EventType.IntermediateCatchTimerEvent)]
	[TestCase("timerwait", ManagerMap.EventType.IntermediateCatchTimerEvent)]
	[TestCase("intermediateCatchEventMessage", ManagerMap.EventType.IntermediateCatchMessageEvent)]
	[TestCase("messageWait", ManagerMap.EventType.IntermediateCatchMessageEvent)]
	[TestCase("messagewait", ManagerMap.EventType.IntermediateCatchMessageEvent)]
	[TestCase("intermediateThrowEventSignal", ManagerMap.EventType.IntermediateThrowSignalEvent)]
	[TestCase("signalThrow", ManagerMap.EventType.IntermediateThrowSignalEvent)]
	[TestCase("signalthrow", ManagerMap.EventType.IntermediateThrowSignalEvent)]
	[TestCase("intermediateThrowEventMessage", ManagerMap.EventType.IntermediateThrowMessageEvent)]
	[TestCase("messageThrow", ManagerMap.EventType.IntermediateThrowMessageEvent)]
	[TestCase("messagethrow", ManagerMap.EventType.IntermediateThrowMessageEvent)]
	// The throw signal's SDK palette id carries no kind suffix and stays on the prefix arm.
	[TestCase("intermediateThrowEvent", ManagerMap.EventType.IntermediateThrowSignalEvent)]
	// Any other id with the catch prefix (a variant the builder never builds) still falls to the prefix arm.
	[TestCase("intermediateCatchEventOther", ManagerMap.EventType.IntermediateCatchSignalEvent)]
	public void ResolveDataId_ShouldReturnTheExactIntermediateEventType(string dataId, ManagerMap.EventType expected) {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveDataId(dataId);

		// Assert
		actual.Should().Be(expected,
			because: "an intermediate token or data-id must classify as its exact intermediate EventType, so a catch timer is never read as a catch signal");
		ManagerMap.ResolveRole(actual).Should().Be(ManagerMap.ProcessElementRole.Intermediate,
			because: "every intermediate kind keeps the Intermediate role that rule R10 and the reachability rules read");
	}

	[Test]
	[Category("Unit")]
	[Description("ResolveDataId returns EventType.Unknown for unrecognized or empty data-ids and never throws.")]
	[TestCase("totallyUnknownThing")]
	[TestCase("")]
	[TestCase(null)]
	public void ResolveDataId_ShouldReturnUnknown_WhenDataIdUnrecognized(string dataId) {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveDataId(dataId);

		// Assert
		actual.Should().Be(ManagerMap.EventType.Unknown,
			because: "an unrecognized data-id must resolve to Unknown so the validator surfaces a finding rather than crashing");
	}

	[Test]
	[Category("Unit")]
	[Description("ResolveDataId is case-insensitive and accepts the lowercase build/describe tokens (signalstart/usertask/endevent/startevent), not just the camelCase canvas data-ids, so the validate <-> create-business-process <-> describe-business-process loop round-trips (PR #715 vocabulary reconciliation). These cases all resolved to Unknown before the fix.")]
	[TestCase("startevent", ManagerMap.EventType.StartEvent)]          // build/describe lowercase token
	[TestCase("signalstart", ManagerMap.EventType.StartSignalEvent)]  // build/describe token for the run-on-save start
	[TestCase("signalStart", ManagerMap.EventType.StartSignalEvent)]  // create-business-process descriptor `type`
	[TestCase("endevent", ManagerMap.EventType.EndEvent)]             // build/describe lowercase token
	[TestCase("usertask", ManagerMap.EventType.UserTask)]             // build/describe lowercase token
	[TestCase("performtask", ManagerMap.EventType.UserTask)]          // build token the guidance example uses; the server builds it (alias -> Perform task)
		[TestCase("performTask", ManagerMap.EventType.UserTask)]          // create-business-process descriptor `type`
		[TestCase("StartEvent", ManagerMap.EventType.StartEvent)]         // case-insensitive vs the canvas data-id
	[TestCase("ENDEVENT", ManagerMap.EventType.EndEvent)]             // case-insensitive
	[TestCase("ReadDataUserTask", ManagerMap.EventType.UserTask)]     // *UserTask suffix, mixed case
	[TestCase("readData", ManagerMap.EventType.UserTask)]            // build token: the data-id ends in UserTask, the token does not
	[TestCase("changeData", ManagerMap.EventType.UserTask)]          // build token for the Modify data element
	[TestCase("addData", ManagerMap.EventType.UserTask)]             // build token for the Add data element
	[TestCase("deleteData", ManagerMap.EventType.UserTask)]          // build token for the Delete data element
	[TestCase("changeAccessRights", ManagerMap.EventType.UserTask)]  // build token for Change access rights (ENG-92717)
	[TestCase("changeaccessrights", ManagerMap.EventType.UserTask)]  // lowercase build/describe spelling
	public void ResolveDataId_ShouldAcceptBuildAndDescribeTokensCaseInsensitively_WhenVocabularyOrCaseDrifts(
			string token, ManagerMap.EventType expected) {
		// Act
		ManagerMap.EventType actual = ManagerMap.ResolveDataId(token);

		// Assert
		actual.Should().Be(expected,
			because: "the validator must accept the build/describe tokens and any casing so the three surfaces share one vocabulary — otherwise a valid graph (or a describe read-back) degrades to all-Unknown");
	}

	[Test]
	[Category("Unit")]
	[Description("EVERY element type token the bundled CrtProcessBuilder declares resolves to a known EventType. One missing arm is a hard UNKNOWN error from validate-process-graph on a graph the server builds, so the tokens are read from the archive and not from a copy here: a rebundle that brings a new token fails until its arm exists.")]
	public void ResolveDataId_ShouldKnowEveryElementTypeTokenOfTheBundledPackage() {
		// Arrange
		IReadOnlyList<string> tokens =
			BundledProcessBuilderSource.ElementTypeTokens(BundledProcessBuilderSource.ReadAsText());

		// Act
		string[] unknown = tokens
			.Where(token => ManagerMap.ResolveDataId(token) == ManagerMap.EventType.Unknown)
			.ToArray();

		// Assert
		tokens.Should().Contain(["startevent", "deletedata", "endevent"],
			because: "an empty or cut list would make the next check pass on nothing");
		unknown.Should().BeEmpty(
			because: "each of these is a type create-business-process builds and describe-business-process reports, "
				+ "so it needs an arm in ManagerMap.ResolveDataId");
	}

	[Test]
	[Category("Unit")]
	[Description("ResolveRole collapses each EventType into the coarse role (Start/End/Activity/Gateway/Intermediate/Other) the rules need.")]
	[TestCase(ManagerMap.EventType.StartSignalEvent, ManagerMap.ProcessElementRole.Start)]
	[TestCase(ManagerMap.EventType.StartTimer, ManagerMap.ProcessElementRole.Start)]
	[TestCase(ManagerMap.EventType.EndEvent, ManagerMap.ProcessElementRole.End)]
	[TestCase(ManagerMap.EventType.TerminateEvent, ManagerMap.ProcessElementRole.End)]
	[TestCase(ManagerMap.EventType.UserTask, ManagerMap.ProcessElementRole.Activity)]
	[TestCase(ManagerMap.EventType.FormulaTask, ManagerMap.ProcessElementRole.Activity)]
	[TestCase(ManagerMap.EventType.SubProcess, ManagerMap.ProcessElementRole.Activity)]
	[TestCase(ManagerMap.EventType.ExclusiveGateway, ManagerMap.ProcessElementRole.Gateway)]
	[TestCase(ManagerMap.EventType.ParallelGateway, ManagerMap.ProcessElementRole.Gateway)]
	[TestCase(ManagerMap.EventType.IntermediateCatchSignalEvent, ManagerMap.ProcessElementRole.Intermediate)]
	[TestCase(ManagerMap.EventType.SequenceFlow, ManagerMap.ProcessElementRole.Other)]
	[TestCase(ManagerMap.EventType.Unknown, ManagerMap.ProcessElementRole.Other)]
	public void ResolveRole_ShouldCollapseToCoarseRole_WhenEventTypeGiven(ManagerMap.EventType eventType, ManagerMap.ProcessElementRole expected) {
		// Act
		ManagerMap.ProcessElementRole actual = ManagerMap.ResolveRole(eventType);

		// Assert
		actual.Should().Be(expected,
			because: "the validator operates on coarse roles, so each EventType must map to exactly one role");
	}
}
