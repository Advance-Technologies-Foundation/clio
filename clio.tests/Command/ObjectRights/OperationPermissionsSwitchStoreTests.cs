using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.ObjectRights;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ObjectRights;

/// <summary>
/// The store that writes an object's "Use operation permissions" switch into its schema layer through the entity schema
/// designer (QA-045): it reads the package's own layer, saves the whole layer with only the switch changed, publishes,
/// reads the layer back, and reports exactly how far it got.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public class OperationPermissionsSwitchStoreTests {

	private static readonly Guid PackageUId = Guid.Parse("5a1c4f3e-0000-4000-8000-000000000002");

	// A layer as GetSchemaDesignItem answers it, with every flag the designer applies on save, so the test can show the
	// save sends them back unchanged.
	private const string LayerJson = """
		{"id":"11111111-1111-1111-1111-111111111111","uId":"22222222-2222-2222-2222-222222222222",
		 "name":"UsrHrDocument","caption":[{"cultureName":"en-US","value":"HR document"}],"description":[],
		 "columns":[],"inheritedColumns":[],"indexes":[],"extendParent":false,"isDBView":false,"isSSPAvailable":true,
		 "isVirtual":false,"useRecordDeactivation":false,"showInAdvancedMode":true,"isTrackChangesInDB":true,
		 "administratedByOperations":false,"administratedByColumns":true,"administratedByRecords":true,
		 "useDenyRecordRights":false,"useLiveEditing":true}
		""";

	private IRemoteEntitySchemaDesignerClient _designer;
	private IEntitySchemaPublisher _publisher;
	private OperationPermissionsSwitchStore _store;
	private EntityDesignSchemaDto _saved;
	private bool _layerValue;
	private List<RemoteCommandOptions> _options;

	[SetUp]
	public void SetUp() {
		_designer = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_publisher = Substitute.For<IEntitySchemaPublisher>();
		_store = new OperationPermissionsSwitchStore(_designer, _publisher);
		_saved = null;
		_options = [];
		_designer.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(call => {
				_options.Add(call.ArgAt<RemoteCommandOptions>(1));
				EntityDesignSchemaDto layer = JsonConvert.DeserializeObject<EntityDesignSchemaDto>(LayerJson)!;
				layer.AdministratedByOperations = _saved?.AdministratedByOperations ?? _layerValue;
				return new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> { Success = true, Schema = layer };
			});
		_designer.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(call => {
				_saved = call.ArgAt<EntityDesignSchemaDto>(0);
				_options.Add(call.ArgAt<RemoteCommandOptions>(1));
				return new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse { Success = true, SchemaUId = _saved.UId };
			});
	}

	private static CreatioRequestOptions CallLimits => new() { TimeOut = 25_000, MaxAttempts = 1, RetryDelay = 2 };

	private OperationPermissionsSwitchResult Write(bool value, bool publishWhenStored = true) =>
		_store.Write("UsrHrDocument", "UsrHrApp", PackageUId, value, publishWhenStored, CallLimits);

	[Test]
	[Description("Saves the package's own layer with the WHOLE body it read and only administratedByOperations changed, then publishes and reads the layer back.")]
	public void Write_ShouldSendTheWholeLayerWithOnlyTheSwitchChanged_WhenTheLayerHoldsTheOtherValue() {
		// Arrange
		_layerValue = false;

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.Stored, because: "the layer was saved, published and read back");
		// Every field the site served comes back with its value, compared with the RAW JSON rather than a DTO
		// round-trip, so a field the save drops fails here.
		JObject sent = JObject.Parse(JsonConvert.SerializeObject(_saved));
		foreach (JProperty served in JObject.Parse(LayerJson).Properties()) {
			JToken expected = served.Name == "administratedByOperations" ? new JValue(true) : served.Value;
			JToken.DeepEquals(sent[served.Name], expected).Should().BeTrue(
				because: $"the SaveSchema body sends '{served.Name}' as the layer held it (only the switch changes)");
		}
		_designer.Received().GetSchemaDesignItem(Arg.Is<GetSchemaDesignItemRequestDto>(r =>
			r.Name == "UsrHrDocument" && r.PackageUId == PackageUId && !r.UseFullHierarchy), Arg.Any<RemoteCommandOptions>());
		_designer.Received(1).SaveSchemaDbStructure(Guid.Parse("22222222-2222-2222-2222-222222222222"),
			Arg.Any<RemoteCommandOptions>());
		_publisher.Received(1).PublishSavedChanges(Arg.Any<RemoteCommandOptions>(), "UsrHrDocument",
			OperationPermissionsSwitchStore.PublishContext, ODataContractImpact.Unchanged,
			Arg.Any<RequestDeadline>(), Arg.Any<TimeSpan>());
	}

	[Test]
	[Description("Round 3 M1: every designer request carries the call's timeout, attempts and retry delay, not fresh defaults.")]
	public void Write_ShouldUseTheCallsLimits_ForEveryDesignerRequest() {
		// Arrange
		_layerValue = false;

		// Act
		Write(true);

		// Assert
		_options.Should().NotBeEmpty();
		_options.Should().OnlyContain(o => o.TimeOut == 25_000 && o.MaxAttempts == 1 && o.RetryDelay == 2,
			because: "on MCP each request gets one attempt of at most the call's timeout");
	}

	[Test]
	[Description("Saves and publishes nothing when the layer already holds the value and the rights service read it too.")]
	public void Write_ShouldSendNothing_WhenTheLayerHoldsTheValueAndNoPublishIsAsked() {
		// Arrange
		_layerValue = true;

		// Act
		OperationPermissionsSwitchResult result = Write(true, publishWhenStored: false);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.AlreadyStored);
		_designer.DidNotReceiveWithAnyArgs().SaveSchema(default, default);
		_publisher.DidNotReceiveWithAnyArgs().PublishSavedChanges(default, default, default, default, default, default);
	}

	[Test]
	[Description("Round 3 M2 retry repair: the layer already holds the value but the rights service read the other one before the call (an earlier publish failed), so the store publishes without saving and reports Published.")]
	public void Write_ShouldPublishWithoutSaving_WhenTheLayerHoldsTheValueButARepairIsAsked() {
		// Arrange
		_layerValue = true;

		// Act
		OperationPermissionsSwitchResult result = Write(true, publishWhenStored: true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.Published);
		_designer.DidNotReceiveWithAnyArgs().SaveSchema(default, default);
		_publisher.Received(1).PublishSavedChanges(Arg.Any<RemoteCommandOptions>(), "UsrHrDocument",
			OperationPermissionsSwitchStore.PublishContext, ODataContractImpact.Unchanged,
			Arg.Any<RequestDeadline>(), Arg.Any<TimeSpan>());
	}

	[Test]
	[Description("Round 3 M2: a publish that fails after the layer was saved is reported as stored but not published, with the redacted reason.")]
	public void Write_ShouldReportStoredNotPublished_WhenThePublishFails() {
		// Arrange
		_layerValue = false;
		_publisher.When(p => p.PublishSavedChanges(Arg.Any<RemoteCommandOptions>(), Arg.Any<string>(),
				Arg.Any<string>(), Arg.Any<ODataContractImpact>(), Arg.Any<RequestDeadline>(), Arg.Any<TimeSpan>()))
			.Do(_ => throw new InvalidOperationException("BuildWorkspace failed. password=hunter2"));

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.StoredNotPublished);
		_saved.Should().NotBeNull(because: "the layer was saved before the publish");
		result.Error.Should().Contain("BuildWorkspace failed").And.NotContain("hunter2",
			because: "error text reaching MCP output is redacted");
	}

	[Test]
	[Description("Round 3 M2: a schema save that times out leaves the outcome unknown, and nothing is published.")]
	public void Write_ShouldReportOutcomeUnknown_WhenTheSaveTimesOut() {
		// Arrange
		_layerValue = false;
		_designer.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns<Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse>(_ => throw new TimeoutException("The operation has timed out."));

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.OutcomeUnknown);
		_publisher.DidNotReceiveWithAnyArgs().PublishSavedChanges(default, default, default, default, default, default);
	}

	[Test]
	[Description("Round 3 M2: a schema save the designer refuses stores nothing, and nothing is published.")]
	public void Write_ShouldReportNotStored_WhenTheSaveIsRefused() {
		// Arrange
		_layerValue = false;
		_designer.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns<Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse>(_ => throw new InvalidOperationException("SaveSchema failed."));

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.NotStored);
		result.Error.Should().Contain("SaveSchema failed.");
		_publisher.DidNotReceiveWithAnyArgs().PublishSavedChanges(default, default, default, default, default, default);
	}

	[Test]
	[Description("Reports NotStored when the designer answers success but the layer read back still holds the old value.")]
	public void Write_ShouldReportNotStored_WhenTheLayerDropsTheValue() {
		// Arrange
		_layerValue = false;
		_designer.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse { Success = true });

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.NotStored);
		result.Error.Should().Contain("still holds OFF", because: "only the stored value counts");
	}

	[Test]
	[Description("Round 4 MJ1: the publish is bounded by the call's own deadline, keeping one request timeout for the rights read-back after it.")]
	public void Write_ShouldBoundThePublishByTheCallsDeadline() {
		// Arrange
		_layerValue = false;
		RequestDeadline deadline = new(TimeSpan.FromSeconds(360));

		// Act
		_store.Write("UsrHrDocument", "UsrHrApp", PackageUId, true, true, CallLimits with { Deadline = deadline });

		// Assert
		_publisher.Received(1).PublishSavedChanges(Arg.Any<RemoteCommandOptions>(), "UsrHrDocument",
			OperationPermissionsSwitchStore.PublishContext, ODataContractImpact.Unchanged, deadline,
			TimeSpan.FromMilliseconds(25_000));
	}

	[Test]
	[Description("Round 5 nit: a publish whose request got no answer (its cut-down timeout fired) is reported as possibly published, not as not published.")]
	public void Write_ShouldReportPublishOutcomeUnknown_WhenThePublishTimesOut() {
		// Arrange
		_layerValue = false;
		_publisher.When(p => p.PublishSavedChanges(Arg.Any<RemoteCommandOptions>(), Arg.Any<string>(),
				Arg.Any<string>(), Arg.Any<ODataContractImpact>(), Arg.Any<RequestDeadline>(), Arg.Any<TimeSpan>()))
			.Do(_ => throw new InvalidOperationException("publishing the configuration failed",
				new TimeoutException("The operation has timed out.")));

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.PublishOutcomeUnknown);
	}

	private static IEnumerable<TestCaseData> AnswersWithoutVerdict() {
		yield return new TestCaseData(new SiteHttpResponse(504, "<html><body>504 Gateway Time-out</body></html>")).SetArgDisplayNames("error page");
		yield return new TestCaseData(new SiteHttpResponse(502, string.Empty)).SetArgDisplayNames("empty body");
		yield return new TestCaseData(new SiteHttpResponse(504, "{\"message\":\"Endpoint request timed out\"}")).SetArgDisplayNames("JSON of a gateway");
		yield return new TestCaseData(new SiteHttpResponse(502, "upstream connect error")).SetArgDisplayNames("plain text");
	}

	private static IEnumerable<TestCaseData> Refusals() {
		yield return new TestCaseData(new SiteHttpResponse(200, "{\"success\":false,\"errorInfo\":{\"message\":\"No rights\"}}")).SetArgDisplayNames("refusal of the service");
		yield return new TestCaseData(new SiteHttpResponse(500, "{\"success\":false}")).SetArgDisplayNames("refusal with a 500");
		yield return new TestCaseData(new SiteHttpResponse(401, "{\"Message\":\"Authentication failed.\",\"StackTrace\":null,\"ExceptionType\":\"System.InvalidOperationException\"}")).SetArgDisplayNames("expired session");
		yield return new TestCaseData(new SiteHttpResponse(413, "<html><body>Request Entity Too Large</body></html>")).SetArgDisplayNames("refused without processing");
	}

	// The store over the real designer client and publisher, so the cases cover how the client reads each answer.
	private static OperationPermissionsSwitchResult WriteOverTheWire(SiteHttpResponse saveAnswer, SiteHttpResponse publishAnswer) {
		SiteHttpResponse success = new(200, "{\"success\":true}");
		IApplicationClient client = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		bool saved = false;
		((IStatusPreservingApplicationClient)client).SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(call => {
				string url = call.ArgAt<string>(1);
				if (url.EndsWith("/SaveSchema", StringComparison.Ordinal)) {
					saved = true;
					return saveAnswer;
				}
				if (url.EndsWith(nameof(ServiceUrlBuilder.KnownRoute.GetEntitySchemaDesignItem), StringComparison.Ordinal)) {
					string layer = saved
						? LayerJson.Replace("\"administratedByOperations\":false", "\"administratedByOperations\":true", StringComparison.Ordinal)
						: LayerJson;
					return new SiteHttpResponse(200, $"{{\"success\":true,\"schema\":{layer}}}");
				}
				return call.ArgAt<string>(2).Contains("buildChangedConfiguration", StringComparison.OrdinalIgnoreCase)
					&& !call.ArgAt<string>(2).Contains("22222222-2222-2222-2222-222222222222", StringComparison.Ordinal)
						? publishAnswer
						: success;
			});
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(Arg.Any<string>()).Returns(call => "http://site/" + call.ArgAt<string>(0));
		urls.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns(call => "http://site/" + call.ArgAt<ServiceUrlBuilder.KnownRoute>(0));
		RemoteEntitySchemaDesignerClient designer = new(client, new Clio.Common.JsonConverter(), urls);
		OperationPermissionsSwitchStore store = new(designer,
			new EntitySchemaPublisher(designer, Substitute.For<IODataBuildGate>(), Substitute.For<ILogger>()));
		return store.Write("UsrHrDocument", "UsrHrApp", PackageUId, true, true, CallLimits);
	}

	private static SiteHttpResponse Accepted => new(200, "{\"success\":true}");

	[TestCaseSource(nameof(AnswersWithoutVerdict))]
	[Description("GH-2121: a schema save answered without a verdict of the service may have been stored, so it isn't reported as not stored.")]
	public void Write_ShouldReportOutcomeUnknown_WhenTheSaveIsAnsweredWithoutAVerdict(SiteHttpResponse answer) {
		// Act
		OperationPermissionsSwitchResult result = WriteOverTheWire(answer, Accepted);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.OutcomeUnknown,
			because: "a gateway can answer after the service received the request");
		result.Error.Should().NotBeNullOrWhiteSpace(because: "the caller is told what came back");
	}

	[TestCaseSource(nameof(AnswersWithoutVerdict))]
	[Description("GH-2121: a publish answered without a verdict of the service may have been carried out, or the build may still run.")]
	public void Write_ShouldReportPublishOutcomeUnknown_WhenThePublishIsAnsweredWithoutAVerdict(SiteHttpResponse answer) {
		// Act
		OperationPermissionsSwitchResult result = WriteOverTheWire(Accepted, answer);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.PublishOutcomeUnknown,
			because: "a gateway gives up before a long configuration build ends");
	}

	[TestCaseSource(nameof(Refusals))]
	[Description("GH-2121: a refusal settles the outcome: nothing was stored.")]
	public void Write_ShouldReportNotStored_WhenTheSaveIsRefusedOnTheWire(SiteHttpResponse answer) {
		// Act
		OperationPermissionsSwitchResult result = WriteOverTheWire(answer, Accepted);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.NotStored, because: "the request was refused");
	}

	[TestCaseSource(nameof(Refusals))]
	[Description("GH-2121: a refused publish stays a definite failure.")]
	public void Write_ShouldReportStoredNotPublished_WhenThePublishIsRefusedOnTheWire(SiteHttpResponse answer) {
		// Act
		OperationPermissionsSwitchResult result = WriteOverTheWire(Accepted, answer);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.StoredNotPublished, because: "the request was refused");
	}

	[Test]
	[Description("Round 4 m1: the layer is read back BEFORE the publish, so a read-back that gets no answer leaves the outcome unknown with nothing published, and the message that says so is true.")]
	public void Write_ShouldPublishNothing_WhenTheLayerReadBackFails() {
		// Arrange
		_layerValue = false;
		int reads = 0;
		_designer.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(_ => ++reads == 1
				? new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
					Success = true, Schema = JsonConvert.DeserializeObject<EntityDesignSchemaDto>(LayerJson)!
				}
				: throw new TimeoutException("The operation has timed out."));

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.OutcomeUnknown);
		_publisher.DidNotReceiveWithAnyArgs().PublishSavedChanges(default, default, default, default, default, default);
		_designer.DidNotReceiveWithAnyArgs().SaveSchemaDbStructure(default, default);
	}

	[Test]
	[Description("Round 4 NIT: a database structure save that fails after the layer was stored is reported as stored and not published, naming that step rather than the publish.")]
	public void Write_ShouldNameTheStructureStep_WhenSaveSchemaDbStructureFails() {
		// Arrange
		_layerValue = false;
		_designer.When(d => d.SaveSchemaDbStructure(Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>()))
			.Do(_ => throw new InvalidOperationException("SaveSchemaDbStructure failed."));

		// Act
		OperationPermissionsSwitchResult result = Write(true);

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.StoredNotPublished);
		result.FailedStep.Should().Be(OperationPermissionsSwitchStore.DbStructureStep);
		_publisher.DidNotReceiveWithAnyArgs().PublishSavedChanges(default, default, default, default, default, default);
	}

	[Test]
	[Description("Round 3 MINOR 6: names the drop — the design DTO has no extension-data passthrough, so a field GetSchemaDesignItem returns that the DTO does not model is not sent back by SaveSchema. Every designer save clio makes shares this; if this test fails, a passthrough was added and the drop is gone.")]
	public void DesignDto_ShouldDropUnmodelledFields_WhenRoundTripped() {
		// Arrange
		string json = LayerJson.TrimEnd().TrimEnd('}') + ""","someUnmodelledDesignerField":"kept?"}""";

		// Act
		JObject sent = JObject.FromObject(JsonConvert.DeserializeObject<EntityDesignSchemaDto>(json)!);

		// Assert
		sent.ContainsKey("someUnmodelledDesignerField").Should().BeFalse(
			because: "the DTO round-trips only the fields it models");
		((bool)sent["administratedByColumns"]!).Should().BeTrue(because: "the modelled switches round-trip");
		((bool)sent["administratedByRecords"]!).Should().BeTrue(because: "the modelled switches round-trip");
	}
}
