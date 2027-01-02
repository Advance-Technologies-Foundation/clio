using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ATF.Repository.Mock;
using ATF.Repository.Providers;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.CreatioModel;
using ErrorOr;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// HTTP-layer tests for <see cref="ServerProcessDescriber"/>: the wrapped <c>{"request":{name|uid}}</c> body, the
/// resolved DescribeProcess route, and each <see cref="ErrorOr{T}"/> branch (success / server-failure / empty /
/// unexpected shape / no identity). These exercise the actual clio→server contract, which the tool tests fake.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public sealed class ServerProcessDescriberTests {

	private const string DescribeUrl = "http://sandbox/0/rest/ProcessDesignService/DescribeProcess";

	private const string RootUId = "332eac25-1443-4e4e-a972-6c0e66cb9243";
	private const string ChildUId = "b5e5162a-254a-430f-8978-4738c6ebf76b";
	/// <summary>A second family, so a caption shared by two DISTINCT processes can be expressed.</summary>
	private const string OtherFamilyUId = "7c1d4f6e-9b02-4a55-8d31-1f0a5e2c7b48";

	private const string PackageUId = "864d1545-a641-46c3-b866-e57bd6d39579";
	private const string PackageName = "Invoice";

	/// <summary>
	/// The version reader defaults to one that establishes nothing, so every pre-existing describe assertion
	/// keeps running against the shape a failed version read is required not to disturb.
	/// </summary>
	private static ServerProcessDescriber CreateDescriber(IApplicationClient client,
		IProcessVersionLibReader versionLibReader = null, IDataProvider dataProvider = null) {
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.DescribeProcess).Returns(DescribeUrl);
		return new ServerProcessDescriber(client,
			dataProvider ?? Substitute.For<IDataProvider>(), urlBuilder,
			versionLibReader ?? ReaderReturning(new ProcessVersionFacts { Warning = "not read in this test" }));
	}

	[Test]
	[Category("Unit")]
	[Description("branchesOnActivityResult round-trips by its WIRE NAME, and the OUTBOUND assertion is the one that pins it. Two independent string literals have to agree - [DataMember(Name = \"branchesOnActivityResult\")] on the server contract and [JsonPropertyName] here. The inbound half does NOT depend on the attribute: ServerProcessDescriber.JsonOptions sets PropertyNameCaseInsensitive, and the JSON key differs from the C# property only in its first letter, so deserialization binds them with the attribute deleted outright. Serialization has no such fallback, which is why the third assertion - reading the key back out of the re-serialized JSON - is what reddens. Worth pinning at all because the field is a bool: a mismatched or dropped attribute yields false for EVERY flow, silently and in the reassuring direction, so a branch whose condition the platform ignores reads back as one it evaluates. A mis-SPELLED attribute value, as opposed to a missing one, would also escape the inbound assertion.")]
	public void Describe_ShouldRoundTripBranchesOnActivityResult() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"task1\",\"target\":\"end1\",\"kind\":\"conditional\","
			+ "\"condition\":\"[#Amount#] > 100\",\"branchesOnActivityResult\":true}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].BranchesOnActivityResult.Should().BeTrue(
			because: "the server said this branch is decided by the activity's RESULT, so the condition text "
				+ "below it will never be evaluated - a caller that does not learn this reasons about a branch "
				+ "that cannot run");
		result.Value.Flows[0].Condition.Should().Be("[#Amount#] > 100",
			because: "both fields come off the same flow, so asserting the flag alone would pass on a describe "
				+ "that dropped the condition");
		JsonNode output = JsonNode.Parse(reserialized);
		output["flows"]![0]!["branchesOnActivityResult"]!.GetValue<bool>().Should().BeTrue(
			because: "the outbound half is separate: without the property the field vanishes on the way OUT, "
				+ "and a bool that vanishes reads as false rather than as missing");
	}

	[Test]
	[Category("Unit")]
	[Description("A server that never SENDS branchesOnActivityResult must not have a false invented for it. describe is allowed on an environment whose package predates the field - its [RequiresPackage] is presence-only, with no version literal - so this is the ordinary case on an older stand, not an edge case. While the property was a non-nullable bool it deserialized to default(bool) and WhenWritingNull could not omit a value type, so the payload asserted 'this branch is decided by its condition' for every flow on a server that said nothing at all, in the reassuring direction. The sibling test above pins the value when the server DOES send it; this one pins the absence, and the two together are what make the field trustworthy.")]
	public void Describe_ShouldNotInventBranchesOnActivityResult_WhenTheServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"task1\",\"target\":\"end1\",\"kind\":\"conditional\","
			+ "\"condition\":\"[#Amount#] > 100\"}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].BranchesOnActivityResult.Should().BeNull(
			because: "the server said nothing about it, and 'nothing' is not 'false' - a caller must be able "
				+ "to tell an old package from a branch whose condition really is evaluated");
		result.Value.Flows[0].Condition.Should().Be("[#Amount#] > 100",
			because: "the rest of the flow still round-trips; asserting the absence alone would pass on a "
				+ "describe that dropped everything");
		JsonNode output = JsonNode.Parse(reserialized);
		output["flows"]![0]!.AsObject().ContainsKey("branchesOnActivityResult").Should().BeFalse(
			because: "an absent value must be OMITTED rather than emitted as false; while the property was a "
				+ "non-nullable bool, WhenWritingNull could not omit it and the payload fabricated an answer");
	}

	[Test]
	[Category("Unit")]
	[Description("results and resultsActivity round-trip by their WIRE NAMES, and as with branchesOnActivityResult the OUTBOUND assertion is the one that pins them. The inbound half does not depend on the attributes at all: ServerProcessDescriber.JsonOptions sets PropertyNameCaseInsensitive and both keys differ from their C# property only in the first letter, so deserialization binds them with [JsonPropertyName] deleted outright. Serialization has no such fallback - it would emit \"Results\" and \"ResultsActivity\" - and DescribedFlow carries a [JsonExtensionData] bag, so the caller's payload still LOOKS right while every typed reader sees null. resultsActivity deliberately names an element that is NOT the flow's source here, because that is the whole reason the member exists: the designer keys a selection on the deciding ACTIVITY, which for a connector leaving a gateway is upstream of it, and a caller that assumed the source would re-key the selection onto the gateway.")]
	public void Describe_ShouldRoundTripFlowResultsAndResultsActivity() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"Route\",\"target\":\"end1\",\"kind\":\"conditional\","
			+ "\"branchesOnActivityResult\":true,\"results\":[\"Positive\",\"Canceled\"],"
			+ "\"resultsActivity\":\"ApproveOrder\"}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].Results.Should().Equal(new[] { "Positive", "Canceled" },
			because: "the captions are what the write surface accepts, so a read that loses them leaves a "
				+ "caller unable to verify, diff or preserve a selection it did not mean to change");
		result.Value.Flows[0].ResultsActivity.Should().Be("ApproveOrder",
			because: "the deciding activity is reported rather than assumed, and here it is NOT the flow's "
				+ "source - writing the selection back onto 'Route' would change which activity decides");
		JsonNode output = JsonNode.Parse(reserialized);
		output["flows"]![0]!["results"]!.AsArray().Should().HaveCount(2,
			because: "the outbound half is separate: without the attribute the key is emitted as 'Results', "
				+ "the extension-data bag keeps the payload looking correct, and every typed reader sees null");
		output["flows"]![0]!["resultsActivity"]!.GetValue<string>().Should().Be("ApproveOrder",
			because: "two members, two independent attribute literals - asserting one would pass on a drop "
				+ "of the other");
	}

	[Test]
	[Category("Unit")]
	[Description("A server that never SENDS results must not have an empty array invented for it. describe is allowed on an environment whose CrtProcessBuilder predates the member - its [RequiresPackage] is presence-only - so this is the ordinary case on an older stand rather than an edge case. The distinction is load-bearing in the contract: null means 'this is a FORMULA branch', an empty array would mean 'a selection that selects nothing', and the write path refuses to create that state at all. Absence must also survive the way OUT, or WhenWritingNull is not doing the job the two dialects rely on to stay distinguishable from the read alone.")]
	public void Describe_ShouldNotInventFlowResults_WhenTheServerOmitsThem() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"task1\",\"target\":\"end1\",\"kind\":\"conditional\","
			+ "\"condition\":\"[#Amount#] > 100\"}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].Results.Should().BeNull(
			because: "null says 'formula branch' and an empty array would say 'a selection that selects "
				+ "nothing' - a state the write path refuses, so inventing one describes an impossible flow");
		result.Value.Flows[0].ResultsActivity.Should().BeNull(
			because: "there is no selection to name an activity for");
		JsonNode output = JsonNode.Parse(reserialized);
		output["flows"]![0]!.AsObject().ContainsKey("results").Should().BeFalse(
			because: "the WhenWritingNull half is what keeps the two dialects distinguishable from the read "
				+ "alone, and an emitted null reads to a consumer as a field the server answered");
	}

	[Test]
	[Category("Unit")]
	[Description("A flow's label round-trips by its WIRE NAME, and this is the only place the JSON member is exercised at all: FlowLabelExpectationTests builds DescribedFlow with an object initialiser, so a renamed or dropped [JsonPropertyName] there changes nothing. The consequence of getting it wrong is not a missing field, it is a WRONG WARNING - the post-write guard reads Label typed, finds null on every flow, and tells the caller their labels did not land and their CrtProcessBuilder is out of date, on a build that worked perfectly. DescribedFlow also carries a [JsonExtensionData] bag, so the value still reaches the caller's output through AdditionalData and the describe result looks entirely correct while the guard is crying wolf.")]
	public void Describe_ShouldRoundTripAFlowLabel() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"task1\",\"target\":\"end1\",\"kind\":\"conditional\","
			+ "\"condition\":\"[#Amount#] > 100\",\"label\":\"Above the threshold\"}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].Label.Should().Be("Above the threshold",
			because: "the TYPED property is what the post-write guard reads by name; a value that only survives "
				+ "in the extension-data bag leaves the guard reporting a dropped label on a build that worked");
		result.Value.Flows[0].Condition.Should().Be("[#Amount#] > 100",
			because: "both fields come off the same flow, so asserting the label alone would pass on a describe "
				+ "that dropped everything else");
		JsonNode output = JsonNode.Parse(reserialized);
		output["flows"]![0]!["label"]!.GetValue<string>().Should().Be("Above the threshold",
			because: "the outbound half is separate, and this field is what the shipped guidance tells an agent "
				+ "to read before overwriting a human's label");
	}

	[Test]
	[Category("Unit")]
	[Description("A flow the server reports WITHOUT a label must not gain an explicit null on the way out. The server omits the member for an unlabelled flow - measured on a 1.6.0.8 stand - and clio mirrors that omission rather than fabricating a value. Note what this does NOT buy, because an earlier revision of the property's docblock claimed it did: absence still cannot distinguish 'this flow has no label' from 'this package predates the field', since both produce the same bytes. What it does buy is that clio does not ASSERT the first of those. Nothing tells them apart, the installed version included - clio normally refuses a package older than the one it ships, so a high number is no evidence the member is present - which is why the guidance now says to treat an all-absent read as uninformative rather than to go and check a number.")]
	public void Describe_ShouldNotInventAFlowLabel_WhenTheServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"task1\",\"target\":\"end1\",\"kind\":\"sequence\"}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].Label.Should().BeNull(
			because: "the server said nothing about a label, and clio must not turn that into a claim");
		result.Value.Flows[0].Source.Should().Be("task1",
			because: "the rest of the flow still round-trips; asserting the absence alone would pass on a "
				+ "describe that dropped everything");
		JsonNode output = JsonNode.Parse(reserialized);
		output["flows"]![0]!.AsObject().ContainsKey("label").Should().BeFalse(
			because: "an absent label is OMITTED, matching what the server itself does for an unlabelled flow - "
				+ "emitting null here would only move the ambiguity into clio's own output");
	}

	[TestCase("full", null)]
	[TestCase("summary", null)]
	[TestCase(null, "Task1")]
	[Category("Unit")]
	[Description("The notices in the server's root member warnings reach every graph reply through the real wire envelope, and a server that sends no such member - an older package - gets no key.")]
	public void Describe_ShouldPassTheServerWarningsOn_InEveryGraphMode(string mode, string element) {
		// Arrange
		const string graph = "\"name\":\"UsrProc\",\"elements\":[{\"name\":\"Task1\"}],\"flows\":[],\"parameters\":[]}}";
		ServerProcessDescriber warning = CreateDescriber(ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"warnings\":[\"Read from the generated class.\"]," + graph));
		ServerProcessDescriber silent = CreateDescriber(ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true," + graph));

		// Act
		JsonObject warned = Reply(warning);
		JsonObject unwarned = Reply(silent);

		// Assert
		warned.ContainsKey("warnings").Should().BeTrue(because: "the server said something about the whole answer");
		warned["warnings"]!.AsArray().Select(item => item!.GetValue<string>()).Should().Equal(
			["Read from the generated class."], because: "the notice is passed on as the server worded it");
		unwarned.ContainsKey("warnings").Should().BeFalse(because: "the server said nothing, so clio adds nothing");

		JsonObject Reply(ServerProcessDescriber describer) {
			ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
			return JsonNode.Parse(DescribeProcessCommand.BuildReply(result.Value, mode, element, out _))!.AsObject();
		}
	}

	/// <summary>
	/// Caption-resolution candidates, keyed by the view's column names as ATF replays them. The family key
	/// is per-row and REQUIRED: sharing one across every row makes distinct processes look like one family,
	/// which is what let the ambiguity test pass while feeding two members of the same family.
	/// </summary>
	private static IDataProvider CaptionCandidates(
		params (string Name, string Caption, bool? IsActive, string Family)[] rows) {
		DataProviderMock provider = new();
		provider.MockItems("VwProcessLib").Returns(rows
			.Select(row => new Dictionary<string, object> {
				["Id"] = Guid.NewGuid(),
				["UId"] = Guid.NewGuid(),
				["Name"] = row.Name,
				["Caption"] = row.Caption,
				["IsActiveVersion"] = row.IsActive,
				["VersionParentUId"] = Guid.Parse(row.Family),
				["PackageUId"] = Guid.Parse(PackageUId),
				["Enabled"] = true
			})
			.ToList());
		return provider;
	}

	/// <summary>
	/// A reader answering the same facts through EITHER entry point, so a test that does not care which one
	/// the describer chose cannot break when the caption arm starts reusing the row it already fetched.
	/// </summary>
	private static IProcessVersionLibReader ReaderReturning(ProcessVersionFacts facts) {
		IProcessVersionLibReader reader = Substitute.For<IProcessVersionLibReader>();
		reader.Read(Arg.Any<string>()).Returns(facts);
		reader.Read(Arg.Any<VwProcessLib>()).Returns(facts);
		reader.Read(Arg.Any<string>(), Arg.Any<TimeSpan>()).Returns(facts);
		reader.ReadByName(Arg.Any<string>(), Arg.Any<TimeSpan>()).Returns(facts);
		return reader;
	}

	/// <summary>One caption candidate whose UId is FIXED, so it can be matched against a described graph.</summary>
	private static IDataProvider CaptionCandidateWithUId(string uid, string name, string caption, bool? isActive,
		string family) {
		DataProviderMock provider = new();
		provider.MockItems("VwProcessLib").Returns([
			new Dictionary<string, object> {
				["Id"] = Guid.Parse(uid),
				["UId"] = Guid.Parse(uid),
				["Name"] = name,
				["Caption"] = caption,
				["Version"] = 1,
				["IsActiveVersion"] = isActive,
				["VersionParentUId"] = Guid.Parse(family),
				["PackageUId"] = Guid.Parse(PackageUId),
				["Enabled"] = true
			}
		]);
		return provider;
	}

	private static ProcessVersionFamilyMember Member(string uid, string name, int version, bool isActive,
		bool isRoot) =>
		new() {
			SchemaUId = uid,
			Name = name,
			Caption = "Invoice approval",
			Version = version,
			IsActiveVersion = isActive,
			IsRoot = isRoot,
			PackageUId = PackageUId,
			PackageName = PackageName,
			Enabled = true
		};

	/// <summary>A minimal successful graph, so a version assertion is not buried in element JSON.</summary>
	private static string GraphResponse(string schemaUId, string extraRootFields = "") =>
		"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"schemaUId\":\"" + schemaUId
		+ "\"" + extraRootFields + ",\"elements\":[],\"flows\":[],\"parameters\":[]}}";
	private static IApplicationClient ClientReturning(string response) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(DescribeUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response);
		return client;
	}

	[Test]
	[Description("A best-effort read spends ONE attempt at half the timeout. It is a VERIFICATION of a "
		+ "write that already committed, and the caller treats a failure as a caveat rather than an error, "
		+ "so the full budget - three attempts at ten seconds - would stall the common success path for "
		+ "about half a minute to establish something that then gets reported as unverified anyway. The "
		+ "population that pays all of it is the one these guards target: an environment whose "
		+ "DescribeProcess route is failing. Asserted here because every other stub in this fixture passes "
		+ "Arg.Any<int>() in both positions, so deleting the whole budget leaves the suite green.")]
	public void Describe_ShouldSpendTheShortBudget_WhenBestEffort() {
		// Arrange
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		describer.Describe(new ProcessIdentity("UsrProc", null, null), null,
			includeVersionFacts: false, bestEffort: true);

		// Assert
		client.Received(1).ExecutePostRequest(DescribeUrl, Arg.Any<string>(), 5_000, 1, 1);
		client.DidNotReceive().ExecutePostRequest(DescribeUrl, Arg.Any<string>(), 10_000, 3, 1);
	}

	[Test]
	[Description("An ORDINARY read keeps the full retry budget. Here the description is the caller's "
		+ "answer rather than a caveat on something already done, so a transient failure has to be retried "
		+ "instead of reported. Asserted separately because a version that always took the short budget "
		+ "would satisfy the best-effort test above.")]
	public void Describe_ShouldSpendTheFullBudget_WhenNotBestEffort() {
		// Arrange
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		client.Received(1).ExecutePostRequest(DescribeUrl, Arg.Any<string>(), 10_000, 3, 1);
		client.DidNotReceive().ExecutePostRequest(DescribeUrl, Arg.Any<string>(), 5_000, 1, 1);
	}

	[Test]
	[Description("Posts the process code wrapped under 'request.name' to the DescribeProcess route and returns the parsed graph on success.")]
	public void Describe_ShouldPostWrappedNameToDescribeRoute_AndReturnResult_OnSuccess() {
		// Arrange — the element carries its name (= local handle/Name) and uid (= element UId); both must survive.
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\"}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "a successful describe returns the graph, not an error");
		result.Value.Name.Should().Be("UsrProc", because: "the process name is read from the server result");
		result.Value.Elements[0].Name.Should().Be("task1", because: "the element local handle (Name) is read back");
		result.Value.Elements[0].Uid.Should().Be("a1b2c3d4-0000-0000-0000-000000000001",
			because: "the element UId must be surfaced, not dropped (PR #715 review)");
		client.Received(1).ExecutePostRequest(DescribeUrl,
			Arg.Is<string>(body => Wrapped(body)["name"].GetValue<string>() == "UsrProc"),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Deserializes the decoded source of a value that reads ONE column of another element's record - sourceElement / sourceElementParameter / sourceColumn - into the DescribedParameter DTO. The DTO carries no overflow bag, so a field it does not declare is dropped on the way in with nothing said (ENG-91844).")]
	public void Describe_ShouldReadTheRecordColumnSource_WhenServerReportsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"Call\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"OwnerId\",\"uid\":\"p1\",\"type\":\"Lookup\",\"source\":\"Script\",\"value\":\"[#...#]\","
			+ "\"sourceElement\":\"ReadContact\",\"sourceElementParameter\":\"ResultEntity\",\"sourceColumn\":\"Owner\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter parameter = result.Value.Elements[0].Parameters[0];
		parameter.SourceElement.Should().Be("ReadContact", because: "the source element's name must be read");
		parameter.SourceElementParameter.Should().Be("ResultEntity", because: "the record parameter must be read");
		parameter.SourceColumn.Should().Be("Owner", because: "the column must be read, or the trio cannot feed addMapping");
	}

	[Test]
	[Description("Deserializes an element parameter's direction and isResult from the server response into the DescribedParameter DTO (so callers can tell an element's outputs, mappable as a source, from its inputs).")]
	public void Describe_ShouldReadParameterDirectionAndIsResult_WhenServerReportsThem() {
		// Arrange — a user task whose parameter is an output (isResult true) while its direction is Variable
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"PResult\",\"uid\":\"p1\",\"type\":\"Guid\",\"direction\":\"Variable\",\"isResult\":true,\"source\":\"None\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter parameter = result.Value.Elements[0].Parameters[0];
		parameter.Direction.Should().Be("Variable",
			because: "the parameter's direction must be read from the server, not dropped by the clio DTO");
		parameter.IsResult.Should().BeTrue(
			because: "isResult marks an element output usable as a mapping source and must be deserialized");
	}

	[Test]
	[Description("Deserializes an element parameter's isOutput from the server response into the DescribedParameter DTO. On a Read data collection element the shaped ResultCompositeObjectList carries isOutput true with isResult false, and without a declared property the field was dropped here, before any caller saw it (ENG-99967).")]
	public void Describe_ShouldReadParameterIsOutput_WhenServerReportsIt() {
		// Arrange — the raw server shape measured on a stand for a collection Read data element
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"read1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"ResultCompositeObjectList\",\"uid\":\"p1\",\"type\":\"CompositeObjectList\",\"direction\":\"Variable\",\"isResult\":false,\"isOutput\":true,\"source\":\"None\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter parameter = result.Value.Elements[0].Parameters[0];
		parameter.IsOutput.Should().BeTrue(
			because: "isOutput is the output marker the describe tool tells agents to read, and must be deserialized");
		parameter.IsResult.Should().BeFalse(because: "the stored flag is read as reported, independently");
	}

	[Test]
	[Description("Deserializes a process parameter's mergeFrom (ENG-103990). DescribedParameter has no extension-data bag, so without the declared property the list was dropped here and describe -> modify lost the merge.")]
	public void Describe_ShouldReadProcessParameterMergeFrom_WhenServerReportsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[{\"name\":\"ContactId\",\"uid\":\"p1\",\"type\":\"Guid\",\"direction\":\"Internal\","
			+ "\"mergeFrom\":[\"OnAdded.RecordId\",\"OnChanged.RecordId\"]}]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		result.Value.Parameters[0].MergeFrom.Should().Equal(new[] { "OnAdded.RecordId", "OnChanged.RecordId" },
			because: "DescribedParameter has no extension-data bag, so mergeFrom must be a typed property that keeps "
				+ "the server's order, or describe -> modify loses the merge");
	}

	[Test]
	[Description("ENG-105557: every describe asks for value lists (readsFilterValues), because CrtProcessBuilder returns a condition over several lookup records whole only to a caller that says it reads 'values'; without the flag it describes the condition as its first record, marked, for a clio that predates them.")]
	public void Describe_ShouldAskForFilterValueLists() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[]}}");
		string sentBody = null;
		client.When(c => c.ExecutePostRequest(DescribeUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
				Arg.Any<int>()))
			.Do(call => sentBody = call.ArgAt<string>(1));
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		sentBody.Should().NotBeNull(because: "describe posts one request to the server");
		JsonNode flag = Wrapped(sentBody)["readsFilterValues"];
		flag.Should().NotBeNull(because: "the request must carry the flag, or the package narrows every value list");
		flag.GetValue<bool>().Should().BeTrue(
			because: "the package returns a list of lookup records whole only to a caller that asks for it");
	}

	[Test]
	[Description("Deserializes a filter condition's values (ENG-105557): CrtProcessBuilder 1.6.6.162 reads a condition over several lookup records back whole for a caller that asks for it, and DescribedFilterCondition has no extension-data bag, so without the typed property the records would be dropped here and describe -> setFilter would keep none of them.")]
	public void Describe_ShouldReadFilterConditionValues_WhenServerReportsThem() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"flows\":[],\"parameters\":[],"
			+ "\"elements\":[{\"name\":\"ReadContacts\",\"uid\":\"e1\",\"filterDecodedCompletely\":true,"
			+ "\"filter\":{\"object\":\"Contact\",\"logicalOperation\":\"and\",\"conditions\":[{\"column\":\"Country\","
			+ "\"comparison\":\"notEqual\",\"values\":[\"a0f7cbdf-dc18-4502-a97c-55f96fed5bc6\","
			+ "\"caf1be51-a314-414a-acb7-0db927354055\"],\"displayValue\":\"Algeria; Andorra\"}]}}]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFilterCondition condition = result.Value.Elements[0].Filter.Conditions[0];
		condition.Values.Should().Equal(
			new[] { "a0f7cbdf-dc18-4502-a97c-55f96fed5bc6", "caf1be51-a314-414a-acb7-0db927354055" },
			because: "every record of the condition reaches the caller, in the server's order");
		condition.Value.Should().BeNull(because: "a value list is the condition's one right-hand source");
		condition.DisplayValue.Should().Be("Algeria; Andorra", because: "the joined captions are read back as sent");
	}

	[Test]
	[Description("Deserializes a collection parameter's provenance tag and its per-item shape (itemProperties, each a parameter with name/type/tag) into the DescribedParameter DTO - the design-time contract a consumer binds against - so the shape the server reports is not dropped by the client the way an untyped field would be (ENG-96230).")]
	public void Describe_ShouldReadParameterTagAndItemProperties_WhenServerReportsThem() {
		// Arrange — a process-level collection mirrored from a read element's shaped output, plus a scalar beside it
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[{\"name\":\"Contacts\",\"uid\":\"c1\",\"type\":\"CompositeObjectList\",\"direction\":\"Out\",\"isResult\":false,"
			+ "\"source\":\"Script\",\"value\":\"[#...#]\",\"tag\":\"ReadContacts.ResultCompositeObjectList\","
			+ "\"itemProperties\":[{\"name\":\"Name\",\"uid\":\"i1\",\"type\":\"ShortText\",\"direction\":\"Out\",\"tag\":\"a5cca792-47dd-428a-83fb-5c92bdd97ff8\"},"
			+ "{\"name\":\"Email\",\"uid\":\"i2\",\"type\":\"ShortText\",\"direction\":\"Out\",\"tag\":\"dbf202ec-c444-479b-bcf4-d8e5b1863201\"}]},"
			+ "{\"name\":\"RowsRead\",\"uid\":\"r1\",\"type\":\"Integer\",\"direction\":\"Out\",\"source\":\"Script\",\"value\":\"[#...#]\",\"tag\":null,\"itemProperties\":null}]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter collection = result.Value.Parameters[0];
		collection.Tag.Should().Be("ReadContacts.ResultCompositeObjectList",
			because: "the provenance stamp is what a caller re-mirrors from (the designer's Regenerate)");
		collection.ItemProperties.Should().HaveCount(2, because: "the per-item shape is the contract a consumer binds to");
		collection.ItemProperties[0].Name.Should().Be("Name",
			because: "an item is named after the column it carries, which is how a consumer binds to it");
		collection.ItemProperties[0].Type.Should().Be("ShortText",
			because: "each item reports its own resolved type, so a caller can tell what the column holds");
		collection.ItemProperties[0].Tag.Should().Be("a5cca792-47dd-428a-83fb-5c92bdd97ff8",
			because: "each item keeps the column UId the platform stamped when it shaped the source output");
		collection.ItemProperties[1].Name.Should().Be("Email",
			because: "every column of the shape is deserialized, in order, not just the first");
		collection.ItemProperties[0].ItemProperties.Should().BeNull(
			because: "an item carries no shape of its own, and an absent nested field must read as null rather than an empty shape");
		DescribedParameter scalar = result.Value.Parameters[1];
		scalar.Tag.Should().BeNull(because: "a parameter without provenance reports no tag");
		scalar.ItemProperties.Should().BeNull(because: "a scalar has no item shape, and absence must not read as an empty shape");
		JsonNode output = JsonNode.Parse(JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions));
		output["parameters"]![0]!["itemProperties"]![0]!["tag"]!.GetValue<string>().Should().Be("a5cca792-47dd-428a-83fb-5c92bdd97ff8",
			because: "the shape must survive re-serialization to the caller, not merely deserialization into the DTO");
		output["parameters"]![1]!.AsObject().ContainsKey("tag").Should().BeFalse(
			because: "an untagged parameter must OMIT the field rather than emit null, so an older server and an untagged parameter read alike");
		output["parameters"]![1]!.AsObject().ContainsKey("itemProperties").Should().BeFalse(
			because: "a shapeless parameter must omit the shape for the same reason");
	}

	[Test]
	[Description("Deserializes the two file types a CrtProcessBuilder from 1.6.6.99 reports - FileLocator for a single file and FileCollection for a collection whose only item is a file - verbatim into the DescribedParameter DTO, keeps the collection's File item, and omits the absent tag on re-serialization (ENG-95984, CU-01).")]
	public void Describe_ShouldReadFileLocatorAndFileCollectionTypes_WhenServerReportsThem() {
		// Arrange — a single-file parameter and a file collection declared by type (no tag: it mirrors no element)
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[{\"name\":\"Contract\",\"uid\":\"f1\",\"type\":\"FileLocator\",\"direction\":\"In\",\"source\":\"None\"},"
			+ "{\"name\":\"Archive\",\"uid\":\"f2\",\"type\":\"FileCollection\",\"direction\":\"Out\",\"source\":\"None\","
			+ "\"itemProperties\":[{\"name\":\"File\",\"uid\":\"f3\",\"type\":\"FileLocator\",\"direction\":\"Variable\"}]}]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		result.Value.Parameters[0].Type.Should().Be("FileLocator",
			because: "the type is a string carried verbatim, so a file type the client has no enum for still reaches the caller");
		DescribedParameter collection = result.Value.Parameters[1];
		collection.Type.Should().Be("FileCollection",
			because: "the server names a collection of one file item FileCollection, the same token the write side accepts");
		collection.ItemProperties.Should().ContainSingle(
			because: "a FileCollection carries exactly one item, its File");
		collection.ItemProperties[0].Name.Should().Be("File", because: "the item keeps the name the server reports");
		collection.ItemProperties[0].Type.Should().Be("FileLocator", because: "the item of a file collection is a single file");
		JsonNode output = JsonNode.Parse(JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions));
		output["parameters"]![1]!["type"]!.GetValue<string>().Should().Be("FileCollection",
			because: "the type must survive re-serialization to the caller, not merely deserialization into the DTO");
		output["parameters"]![1]!["itemProperties"]![0]!["type"]!.GetValue<string>().Should().Be("FileLocator",
			because: "the item type must survive re-serialization too");
		output["parameters"]![1]!.AsObject().ContainsKey("tag").Should().BeFalse(
			because: "a file collection declared by type carries no provenance, and an absent tag is omitted, not null");
	}

	[Test]
	[Description("Deserializes a DECLARED item shape - untagged items, a lookup item's referenceSchema, and a nested collection with its own item - into the DescribedParameter DTO and keeps all of it on re-serialization, the second level included, omitting the absent tags. This is the output a caller re-sends as type + itemProperties to rebuild the shape, so a member lost here would rebuild a different shape green.")]
	public void Describe_ShouldReadADeclaredItemShape_WithItsNestedLevel() {
		// Arrange — a record collection declared with its columns, one of them a collection of its own
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[{\"name\":\"Rows\",\"uid\":\"r1\",\"type\":\"CompositeObjectList\",\"direction\":\"Out\",\"source\":\"None\","
			+ "\"itemProperties\":[{\"name\":\"Contact\",\"uid\":\"r2\",\"type\":\"Lookup\",\"direction\":\"Variable\",\"referenceSchema\":\"Contact\"},"
			+ "{\"name\":\"Parts\",\"uid\":\"r3\",\"type\":\"CompositeObjectList\",\"direction\":\"Variable\","
			+ "\"itemProperties\":[{\"name\":\"Text\",\"uid\":\"r4\",\"type\":\"ShortText\",\"direction\":\"Variable\"}]}]}]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter rows = result.Value.Parameters[0];
		rows.ItemProperties.Select(item => item.Name).Should().Equal(["Contact", "Parts"],
			because: "the declared items are deserialized in order");
		rows.ItemProperties[0].ReferenceSchema.Should().Be("Contact", because: "a lookup item keeps its object");
		rows.ItemProperties[1].ItemProperties.Should().ContainSingle(
			because: "a nested collection's own item is part of the shape");
		JsonNode output = JsonNode.Parse(JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions));
		JsonNode item = output["parameters"]![0]!["itemProperties"]!;
		item[0]!["referenceSchema"]!.GetValue<string>().Should().Be("Contact",
			because: "the lookup item's object must survive re-serialization, or a rebuild makes a lookup to nothing");
		item[1]!["itemProperties"]![0]!["type"]!.GetValue<string>().Should().Be("ShortText",
			because: "the second level must survive re-serialization too");
		item[0]!.AsObject().ContainsKey("tag").Should().BeFalse(
			because: "a declared item has no column identity, and the absent tag is omitted, not null");
	}

	[Test]
	[Description("Deserializes the decoded source of a value that IS another element's output - sourceElement / sourceElementParameter without sourceColumn - on a collection and on its item (the dotted item path), and omits the absent sourceColumn on re-serialization (ENG-95984, CU-02).")]
	public void Describe_ShouldReadElementOutputSource_WhenValueIsAnotherElementsOutput() {
		// Arrange — an element input bound to another element's collection output, its item to that output's item
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000002\",\"name\":\"PF1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"Files\",\"uid\":\"p1\",\"type\":\"CompositeObjectList\",\"direction\":\"In\",\"source\":\"Script\","
			+ "\"value\":\"[#...#]\",\"sourceElement\":\"OF1\",\"sourceElementParameter\":\"ObjectFiles\","
			+ "\"itemProperties\":[{\"name\":\"File\",\"uid\":\"p2\",\"type\":\"FileLocator\",\"direction\":\"In\",\"source\":\"Script\","
			+ "\"value\":\"[#...#]\",\"sourceElement\":\"OF1\",\"sourceElementParameter\":\"ObjectFiles.File\"}]}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter files = result.Value.Elements[0].Parameters[0];
		files.SourceElement.Should().Be("OF1", because: "the outer level names the element whose output it is");
		files.SourceElementParameter.Should().Be("ObjectFiles", because: "the outer level names that output");
		files.SourceColumn.Should().BeNull(because: "a value that IS an output reads no column of it");
		DescribedParameter item = files.ItemProperties[0];
		item.SourceElement.Should().Be("OF1", because: "the item level is decoded too, so both levels feed back into addMapping");
		item.SourceElementParameter.Should().Be("ObjectFiles.File",
			because: "an item's source is the dotted item path of the source collection");
		JsonNode output = JsonNode.Parse(JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions));
		JsonObject outer = output["elements"]![0]!["parameters"]![0]!.AsObject();
		outer["sourceElementParameter"]!.GetValue<string>().Should().Be("ObjectFiles",
			because: "the decoded pair must survive re-serialization to the caller");
		outer.ContainsKey("sourceColumn").Should().BeFalse(
			because: "an absent column is omitted rather than written as null, so it never reads as a column named null");
	}

	[Test]
	[Description("Deserializes a Lookup ConstValue's valueDisplay - the referenced record's NAME - into the DescribedParameter DTO, beside the unchanged bare-Guid value, so a caller can show a word without a second read.")]
	public void Describe_ShouldReadParameterValueDisplay_WhenServerReportsIt() {
		// Arrange - a Lookup constant the server resolved a name for (ENG-96325); value stays the bare record id
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"ActivityCategory\",\"uid\":\"p1\",\"type\":\"Lookup\",\"source\":\"ConstValue\","
			+ "\"value\":\"03df85bf-6b19-4dea-8463-d5d49b80bb28\",\"valueDisplay\":\"Call\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter parameter = result.Value.Elements[0].Parameters[0];
		parameter.Value.Should().Be("03df85bf-6b19-4dea-8463-d5d49b80bb28",
			because: "the runtime encoding is the bare record Guid and the display name must not replace it");
		parameter.ValueDisplay.Should().Be("Call",
			because: "valueDisplay is what the designer renders; dropping it in the clio DTO reinstates the Guid the "
				+ "fix removed, and only the manual e2e suite would notice");
	}

	[Test]
	[Description("Deserializes valueCulture, the language of a constant that has no text in the connection's own, and leaves it out for every other value (ENG-94586).")]
	public void Describe_ShouldReadParameterValueCulture_WhenServerReportsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"page1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"Buttons\",\"uid\":\"p1\",\"source\":\"ConstValue\",\"value\":\"[1]\",\"valueCulture\":\"ru-RU\"},"
			+ "{\"name\":\"Elements\",\"uid\":\"p2\",\"source\":\"ConstValue\",\"value\":\"[2]\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");

		// Act
		ErrorOr<DescribeProcessResult> result = CreateDescriber(client).Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		result.Value.Elements[0].Parameters[0].ValueCulture.Should().Be("ru-RU",
			because: "the caller has to know that the text is not in the user's language");
		result.Value.Elements[0].Parameters[1].ValueCulture.Should().BeNull(
			because: "a value of the connection's own culture carries no mark");
	}

	[Test]
	[Description("Leaves valueDisplay unset (null) when the server omits it - an older package, or a record whose name did not resolve - so the absent field serializes away instead of becoming an empty string.")]
	public void Describe_ShouldLeaveValueDisplayNull_WhenServerOmitsIt() {
		// Arrange - a pre-1.4.0.40 package: the Lookup constant is reported without a display name
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"ActivityCategory\",\"uid\":\"p1\",\"type\":\"Lookup\",\"source\":\"ConstValue\","
			+ "\"value\":\"03df85bf-6b19-4dea-8463-d5d49b80bb28\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "an older package omitting the field is not an error");
		result.Value.Elements[0].Parameters[0].ValueDisplay.Should().BeNull(
			because: "an omitted display name must stay null so it serializes away, rather than surfacing as an empty "
				+ "label a caller would render");
	}

	[Test]
	[Description("Deserializes the scriptTask block, the process-level usings and the process methods by name (ENG-92711). The describe output is re-serialized from this model, so a member it does not declare reaches nobody; the body is what a caller edits and the variant flag decides which parameter-access style compiles, so both are asserted individually, as are the namespace and the alias of each using.")]
	public void Describe_ShouldReadTheScriptTaskBlockUsingsAndMethods_WhenServerReportsThem() {
		// Arrange - a script task and two usings reported the way CrtProcessBuilder 1.6.6.30 writes them
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000002\",\"name\":\"CalcTotal\","
			+ "\"type\":\"ProcessSchemaScriptTask\",\"buildType\":\"scripttask\","
			+ "\"scriptTask\":{\"body\":\"Set(\\\"Total\\\", 1);\\nreturn true;\",\"forInterpretedProcess\":true},"
			+ "\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[],"
			+ "\"usings\":[{\"namespace\":\"System.Linq\",\"alias\":null},"
			+ "{\"namespace\":\"Terrasoft.Core.Configuration.SysSettings\",\"alias\":\"SysSettings\"}],"
			+ "\"methods\":\"private int Doubled(int v) => v * 2;\",\"compiledMethods\":\"public void Old() { }\",\"legacyMethodCount\":2}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedScriptTask block = result.Value.Elements[0].ScriptTask;
		block.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared block");
		block.Body.Should().Be("Set(\"Total\", 1);\nreturn true;",
			because: "the body is reported verbatim so a caller can edit it and send it back");
		block.ForInterpretedProcess.Should().BeTrue(
			because: "the flag tells a caller whether Get/Set compile in this element");
		result.Value.Usings.Should().HaveCount(2, because: "both usings the server reported must survive");
		result.Value.Usings[0].Namespace.Should().Be("System.Linq", because: "the namespace is read by name");
		result.Value.Usings[0].Alias.Should().BeNull(because: "a plain using carries no alias");
		result.Value.Usings[1].Alias.Should().Be("SysSettings",
			because: "the alias is what makes an aliased type name compile, so losing it breaks the round trip");
		result.Value.Methods.Should().Be("private int Doubled(int v) => v * 2;",
			because: "the process methods are read back verbatim so a caller can edit and resend them");
		result.Value.CompiledMethods.Should().Be("public void Old() { }",
			because: "the compiled variant's text is read back too, so a typo in its wire name would lose it");
		result.Value.LegacyMethodCount.Should().Be(2,
			because: "the count is the only sign of the older list that makes setMethods refuse");
	}

	[Test]
	[Description("Deserializes the whole subProcess block - every one of its five members by name. A member the DTO does not declare, or one whose JsonPropertyName drifts from the server's DataMember, is dropped SILENTLY on re-serialize, so each name is asserted individually rather than by spot check. Before this element the read-back carried no reference to the called process at all.")]
	public void Describe_ShouldReadTheSubProcessBlock_WhenServerReportsIt() {
		// Arrange - a call activity reported the way CrtProcessBuilder writes it
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\","
			+ "\"processUId\":\"5f2b0f6a-2b1e-4f0e-9f9d-2a1c4b7e8d90\","
			+ "\"processCaption\":\"Order approval\",\"multiInstance\":false,\"inSync\":true},"
			+ "\"parameters\":[{\"name\":\"OrderId\",\"uid\":\"p1\",\"type\":\"Guid\","
			+ "\"direction\":\"In\",\"isRequired\":true,\"source\":\"None\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedSubProcess block = result.Value.Elements[0].SubProcess;
		block.Should().NotBeNull(
			because: "a null here is the silent-drop signature: the describe output is re-serialized from this "
				+ "model, so a block the model does not declare reaches nobody");
		block.Process.Should().Be("UsrOrderApproval",
			because: "the schema NAME is what a caller passes back to re-select the process unambiguously");
		block.ProcessUId.Should().Be("5f2b0f6a-2b1e-4f0e-9f9d-2a1c4b7e8d90",
			because: "the UId is what a caller round-tripping a describe straight back in already has");
		block.ProcessCaption.Should().Be("Order approval",
			because: "the caption is what a human recognises, and it comes from the server rather than being derived");
		block.MultiInstance.Should().BeFalse(
			because: "the flag that tells a caller the element's parameters are not where they look - two "
				+ "collections and three counters instead of the callee's - has to survive the round trip");
		block.InSync.Should().BeTrue(
			because: "inSync is the one field that says whether a re-synchronization is owed");
		result.Value.Elements[0].Parameters[0].IsRequired.Should().BeTrue(
			because: "requiredness is never validated for a sub-process call on either side, so reporting it is "
				+ "the only way a caller learns a required input is unmapped");
	}

	[Test]
	[Description("TC-26: the subProcess block and isRequired survive RE-SERIALIZATION under the describe command's own options, which is what the caller actually receives. An inbound-only assertion cannot see a JsonPropertyName that drifted from the server's DataMember, because the same wrong name reads and writes consistently.")]
	public void Describe_ShouldReserializeTheSubProcessBlock_UnderTheCommandsOwnOptions() {
		// Arrange - the same payload the inbound test reads, so a drift shows up as a difference between the two
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\","
			+ "\"processUId\":\"5f2b0f6a-2b1e-4f0e-9f9d-2a1c4b7e8d90\","
			+ "\"processCaption\":\"Order approval\",\"multiInstance\":false,\"inSync\":true,"
			+ "\"futureSubProcessFact\":\"kept\"},"
			+ "\"parameters\":[{\"name\":\"OrderId\",\"uid\":\"p1\",\"type\":\"Guid\","
			+ "\"direction\":\"In\",\"isRequired\":true,\"source\":\"None\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act - the command's OWN options object, not a copy: a hand-made copy stops the assertion seeing a
		// change to DescribeProcessCommand.OutputOptions, which is the mistake the connections test records.
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		JsonNode output = JsonNode.Parse(reserialized);
		JsonNode block = output["elements"]![0]!["subProcess"]!;
		block["process"]!.GetValue<string>().Should().Be("UsrOrderApproval",
			because: "the wire NAME is what the caller reads and what they pass back to re-select the process; a "
				+ "JsonPropertyName that drifted from the server's DataMember reads and writes consistently, so "
				+ "only the outbound side can catch it");
		block["processUId"]!.GetValue<string>().Should().Be("5f2b0f6a-2b1e-4f0e-9f9d-2a1c4b7e8d90",
			because: "the UId is the unambiguous half of the round trip");
		block["processCaption"]!.GetValue<string>().Should().Be("Order approval",
			because: "the caption is what a human recognises in the output");
		block["multiInstance"]!.GetValue<bool>().Should().BeFalse(
			because: "the flag that says this element carries collections and counters rather than the callee's "
				+ "parameters has to reach the reader");
		block["inSync"]!.GetValue<bool>().Should().BeTrue(
			because: "inSync is the field a caller decides a re-synchronization on");
		block["futureSubProcessFact"]!.GetValue<string>().Should().Be("kept",
			because: "the block carries the overflow bag every server-built block here carries, and capturing an "
				+ "undeclared field is only half of it - it has to come back out");
		output["elements"]![0]!["parameters"]![0]!["isRequired"]!.GetValue<bool>().Should().BeTrue(
			because: "requiredness is reported for this element kind precisely so a caller can see an unmapped "
				+ "required input, and it reaches them only through the serialized output");
	}

	private const string FileProcessingBlock =
		"{\"source\":\"attachments\",\"action\":\"saveToAttachments\",\"actionStored\":true,"
		+ "\"attachments\":{\"object\":\"Account\",\"storage\":\"dedicated\",\"fileObject\":\"AccountFile\","
		+ "\"linkColumn\":\"Account\",\"recordId\":{\"processParameter\":\"PAccount\",\"display\":\"Account\","
		+ "\"futureValueFact\":1},\"numberOfRecords\":50,"
		+ "\"sort\":{\"column\":\"CreatedOn\",\"direction\":\"desc\",\"futureSortFact\":\"s\"},\"futureAttachmentsFact\":true},"
		+ "\"saveTo\":{\"object\":\"Contact\",\"recordId\":{\"sourceElement\":\"ReadContact\","
		+ "\"sourceElementParameter\":\"ResultEntity\",\"sourceColumn\":\"Id\",\"futureValueFact\":2},"
		+ "\"linkColumn\":\"Contact\",\"storage\":\"dedicated\",\"fileObject\":\"ContactFile\",\"futureSaveToFact\":[1]},"
		+ "\"outputs\":[{\"parameter\":\"ObjectFiles\",\"item\":\"File\",\"futureOutputFact\":\"o\"},"
		+ "{\"parameter\":\"CreatedObjectFileIds\",\"item\":\"Id\"}],"
		+ "\"issues\":[\"the sort keeps 1 hidden entry\"],"
		+ "\"futureFileProcessingFact\":{\"nested\":\"kept\"}}";

	private static IApplicationClient ClientReportingFileProcessing(string block) =>
		ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000003\",\"name\":\"ReadFiles\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"fileprocessing\","
			+ "\"userTaskName\":\"ObjectFileProcessingUserTask\","
			+ $"\"fileProcessing\":{block},\"parameters\":[]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");

	[Test]
	[Description("Deserializes the fileProcessing block of a Process file element by name - every typed member of the block, its attachments and saveTo groups, both value sources, the sort and the outputs. The describe output is re-serialized from this model, so a member it does not declare, or one whose JsonPropertyName drifts from the server's DataMember, reaches nobody.")]
	public void Describe_ShouldReadTheFileProcessingBlock_WhenServerReportsIt() {
		// Arrange
		IApplicationClient client = ClientReportingFileProcessing(FileProcessingBlock);
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFileProcessing block = result.Value.Elements[0].FileProcessing;
		block.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared block");
		block.Source.Should().Be("attachments", because: "the variant identity check reads back by name");
		block.Action.Should().Be("saveToAttachments", because: "the effective action reads back by name");
		block.ActionStored.Should().BeTrue(because: "actionStored tells a stored action from the run-time default");
		block.Attachments.Object.Should().Be("Account", because: "the record object read is the write member 'object'");
		block.Attachments.Storage.Should().Be("dedicated", because: "the storage identity check reads back by name");
		block.Attachments.FileObject.Should().Be("AccountFile", because: "the file object identity check reads back");
		block.Attachments.LinkColumn.Should().Be("Account", because: "the record-scope column reads back");
		block.Attachments.RecordId.ProcessParameter.Should().Be("PAccount",
			because: "the record scope is reported as attachments.recordId in the value-source vocabulary");
		block.Attachments.RecordId.Display.Should().Be("Account", because: "the describe-only display reads back");
		block.Attachments.NumberOfRecords.Should().Be(50, because: "the effective file count reads back");
		block.Attachments.Sort.Column.Should().Be("CreatedOn", because: "the primary sort column reads back");
		block.Attachments.Sort.Direction.Should().Be("desc", because: "the primary sort direction reads back");
		block.SaveTo.Object.Should().Be("Contact", because: "the target record object reads back");
		block.SaveTo.RecordId.SourceElement.Should().Be("ReadContact", because: "an element source decodes by name");
		block.SaveTo.RecordId.SourceElementParameter.Should().Be("ResultEntity",
			because: "the element output of the source reads back");
		block.SaveTo.RecordId.SourceColumn.Should().Be("Id", because: "the column of the output record reads back");
		block.SaveTo.LinkColumn.Should().Be("Contact", because: "the writable link column reads back");
		block.SaveTo.Storage.Should().Be("dedicated", because: "the target storage identity check reads back");
		block.SaveTo.FileObject.Should().Be("ContactFile", because: "the target file object identity check reads back");
		block.Outputs.Select(output => $"{output.Parameter}.{output.Item}").Should().Equal(
			["ObjectFiles.File", "CreatedObjectFileIds.Id"],
			because: "the outputs name what a mapping addresses, in the order the server reports them");
		block.Issues.Should().Equal(["the sort keeps 1 hidden entry"], because: "the describe-only issues read back");
		block.AdditionalData.Should().ContainKey("futureFileProcessingFact",
			because: "an undeclared block member lands in the overflow bag instead of being discarded");
	}

	[Test]
	[Description("Forwards the fileProcessing block VERBATIM under the describe command's own options: re-serialized, it equals what the server sent, including an unknown future key at every nesting level - block, attachments, saveTo, value source, sort, output. An inbound-only assertion cannot see a JsonPropertyName that drifted from the server's DataMember, nor a nested type without an overflow bag.")]
	public void Describe_ShouldForwardTheFileProcessingBlockVerbatim_UnderTheCommandsOwnOptions() {
		// Arrange
		IApplicationClient client = ClientReportingFileProcessing(FileProcessingBlock);
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		JsonNode forwarded = JsonNode.Parse(reserialized)!["elements"]![0]!["fileProcessing"];
		JsonNode.DeepEquals(forwarded, JsonNode.Parse(FileProcessingBlock)).Should().BeTrue(
			because: $"the block must reach the caller exactly as the server sent it, but came out as {forwarded?.ToJsonString()}");
	}

	// A Generated report element's block and a Process parameter element's block as the server describes them, with an
	// undeclared key at each new nesting level.
	private const string ReportBlock =
		"{\"source\":\"report\",\"action\":\"saveToAttachments\",\"actionStored\":true,"
		+ "\"report\":{\"printable\":\"6c1a3a39-0000-4000-8000-000000000001\",\"caption\":\"Invoice\","
		+ "\"type\":\"MS Word\",\"object\":\"Invoice\",\"convertToPdf\":false,"
		+ "\"recordId\":{\"processParameter\":\"PInvoice\",\"display\":\"Invoice\"},\"separateReports\":true,"
		+ "\"fileNameSuffix\":{\"value\":\"copy\"},\"fileNameSuffixColumn\":\"Number\",\"futureReportFact\":7},"
		+ "\"saveTo\":{\"object\":\"Invoice\",\"recordId\":{\"processParameter\":\"PInvoice\"}},"
		+ "\"outputs\":[{\"parameter\":\"ReportFiles\",\"item\":\"File\"}]}";

	private const string FilesBlock =
		"{\"source\":\"files\",\"action\":\"saveToAttachments\",\"actionStored\":true,"
		+ "\"files\":{\"sourceElement\":\"Report1\",\"sourceElementParameter\":\"ReportFiles\",\"futureFilesFact\":\"f\"},"
		+ "\"bindingLevels\":\"both\","
		+ "\"saveTo\":{\"object\":\"Contact\",\"recordId\":{\"processParameter\":\"PContact\"}},"
		+ "\"outputs\":[{\"parameter\":\"ObjectFiles\",\"item\":\"ObjectFile\"}]}";

	[Test]
	[Description("Deserializes the report group of a Generated report element by name - printable, the describe-only caption and convertToPdf, the identity checks type and object, the record scope, separateReports, the file-name suffix and its column - and keeps an undeclared report member in the group's own overflow bag. The describe output is re-serialized from this model, so a member it does not declare reaches nobody.")]
	public void Describe_ShouldReadTheReportGroup_WhenServerReportsIt() {
		// Arrange
		IApplicationClient client = ClientReportingFileProcessing(ReportBlock);
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFileProcessing block = result.Value.Elements[0].FileProcessing;
		block.Source.Should().Be("report", because: "the variant identity check reads back by name");
		DescribedFileProcessingReport report = block.Report;
		report.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared group");
		report.Printable.Should().Be("6c1a3a39-0000-4000-8000-000000000001", because: "the printable id reads back");
		report.Caption.Should().Be("Invoice", because: "the describe-only caption reads back");
		report.Type.Should().Be("MS Word", because: "the type identity check reads back");
		report.Object.Should().Be("Invoice", because: "the report object identity check reads back");
		report.ConvertToPdf.Should().BeFalse(because: "the describe-only PDF flag reads back");
		report.RecordId.ProcessParameter.Should().Be("PInvoice", because: "the record scope is a value source");
		report.RecordId.Display.Should().Be("Invoice", because: "its describe-only display reads back");
		report.SeparateReports.Should().BeTrue(because: "the stored IsSeparateReports reads back");
		report.FileNameSuffix.Value.Should().Be("copy", because: "a constant suffix reads back as value");
		report.FileNameSuffixColumn.Should().Be("Number", because: "the suffix column reads back");
		report.AdditionalData.Should().ContainKey("futureReportFact",
			because: "an undeclared report member lands in the group's overflow bag instead of being discarded");
		block.Files.Should().BeNull(because: "a Generated report element has no files source");
		block.BindingLevels.Should().BeNull(because: "bindingLevels belongs to the Process parameter variant only");
	}

	[Test]
	[Description("Deserializes the files source and bindingLevels of a Process parameter element by name, keeps an undeclared files member in its overflow bag, and forwards the block verbatim under the describe command's own options, so neither the files group nor bindingLevels falls into the block-level bag where a caller cannot address it by name.")]
	public void Describe_ShouldReadAndForwardTheFilesGroup_WhenServerReportsIt() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingFileProcessing(FilesBlock));

		// Act
		ErrorOr<DescribeProcessResult> files = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwardedFiles = JsonNode.Parse(JsonSerializer.Serialize(files.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["fileProcessing"];

		// Assert
		DescribedFileProcessing block = files.Value.Elements[0].FileProcessing;
		block.Source.Should().Be("files", because: "the variant identity check reads back by name");
		block.Files.SourceElement.Should().Be("Report1", because: "the files source is a value source");
		block.Files.SourceElementParameter.Should().Be("ReportFiles", because: "its element output reads back");
		block.Files.AdditionalData.Should().ContainKey("futureFilesFact",
			because: "an undeclared files member lands in the value source's overflow bag");
		block.BindingLevels.Should().Be("both", because: "the describe-only binding levels read back by name");
		block.AdditionalData.Should().BeNull(because: "files and bindingLevels are declared members, not overflow");
		JsonNode.DeepEquals(forwardedFiles, JsonNode.Parse(FilesBlock)).Should().BeTrue(
			because: $"the files block must reach the caller exactly as sent, but came out as {forwardedFiles?.ToJsonString()}");
	}

	[Test]
	[Description("Forwards a Generated report element's block verbatim under the describe command's own options, with the report group a declared member rather than block-level overflow, so a caller addresses report by name and an undeclared report member still reaches it.")]
	public void Describe_ShouldForwardTheReportGroupVerbatim_WhenServerReportsIt() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingFileProcessing(ReportBlock));

		// Act
		ErrorOr<DescribeProcessResult> report = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwardedReport = JsonNode.Parse(JsonSerializer.Serialize(report.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["fileProcessing"];

		// Assert
		report.Value.Elements[0].FileProcessing.AdditionalData.Should().BeNull(
			because: "the report group is a declared member, not overflow");
		JsonNode.DeepEquals(forwardedReport, JsonNode.Parse(ReportBlock)).Should().BeTrue(
			because: $"the report block must reach the caller exactly as sent, but came out as {forwardedReport?.ToJsonString()}");
	}

	[Test]
	[Description("Leaves the fileProcessing block unset (null) on an element of another kind or from a server that predates it, so it serializes away rather than surfacing as an empty block.")]
	public void Describe_ShouldLeaveTheFileProcessingBlockNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\",\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Elements[0].FileProcessing.Should().BeNull(because: "an absent block must stay null");
		JsonNode.Parse(reserialized)!["elements"]![0]!.AsObject().ContainsKey("fileProcessing").Should().BeFalse(
			because: "a null block serializes away instead of appearing on every element of every other kind");
	}

	// A Call web service element's block as the server describes it: a fractional timeout, a scalar input, an
	// unbound ObjectList with its item, a nested response collection and the four result parameters, with an
	// undeclared key at every nesting level.
	private const string WebServiceBlock =
		"{\"service\":\"UsrWscEchoService\",\"serviceUId\":\"5d2c1f1e-0000-4000-8000-000000000001\","
		+ "\"method\":\"UsrWscEcho\",\"timeoutSeconds\":1.5,\"ignoreErrors\":true,"
		+ "\"serviceResolved\":true,\"methodResolved\":true,"
		+ "\"parameters\":["
		+ "{\"name\":\"title_In\",\"tag\":\"title\",\"direction\":\"in\",\"type\":\"MaxSizeText\",\"required\":true,"
		+ "\"bound\":true,\"futureParameterFact\":\"p\"},"
		+ "{\"name\":\"tags_In\",\"tag\":\"tags\",\"direction\":\"in\",\"type\":\"ObjectList\",\"bound\":false,"
		+ "\"items\":[{\"name\":\"tagsItemValue_In\",\"tag\":\"tagsItemValue\",\"direction\":\"in\","
		+ "\"type\":\"MaxSizeText\",\"required\":true,\"bound\":false,\"futureItemFact\":[2]}]},"
		+ "{\"name\":\"rows_Out\",\"tag\":\"rows\",\"direction\":\"out\",\"type\":\"CompositeObjectList\","
		+ "\"items\":[{\"name\":\"text_Out\",\"tag\":\"text\",\"direction\":\"out\",\"type\":\"MaxSizeText\"}]},"
		+ "{\"name\":\"Success\",\"direction\":\"out\",\"type\":\"Boolean\",\"result\":true},"
		+ "{\"name\":\"Response\",\"direction\":\"out\",\"type\":\"Text\",\"result\":true},"
		+ "{\"name\":\"StatusCode\",\"direction\":\"out\",\"type\":\"Integer\",\"result\":true},"
		+ "{\"name\":\"RequestBody\",\"direction\":\"in\",\"type\":\"Text\",\"bound\":false,\"result\":true}],"
		+ "\"issues\":[\"'tags_In.tagsItemValue_In' is required and has no source\"],"
		+ "\"futureWebServiceFact\":{\"nested\":\"kept\"}}";

	private static IApplicationClient ClientReportingWebService(string block) =>
		ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000004\",\"name\":\"CallEcho\","
			+ "\"type\":\"ProcessSchemaWebService\",\"buildType\":\"webservice\","
			+ $"\"webService\":{block},\"parameters\":[]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");

	[Test]
	[Description("Deserializes the webService member of a Call web service element by name (Q14): the service name and its stored UId, the method, a fractional timeout, the ignore-errors flag, both resolved flags, the issues and the whole stored parameter tree - tags, directions, types, the required, bound and result flags, nested items and unbound inputs - so the tree reaches the caller instead of falling into the element's overflow bag.")]
	public void Describe_ShouldReadTheWebServiceMember_WhenServerReportsIt() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingWebService(WebServiceBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedElement element = result.Value.Elements[0];
		DescribedWebService block = element.WebService;
		block.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared block");
		element.AdditionalData.Should().BeNull(because: "webService is a declared member, not element-level overflow");
		block.Service.Should().Be("UsrWscEchoService",
			because: "the service reads back as the name string the write side takes");
		block.ServiceUId.Should().Be("5d2c1f1e-0000-4000-8000-000000000001",
			because: "the stored manager-item UId reads back in its own describe-only member");
		block.Method.Should().Be("UsrWscEcho", because: "the stored method name reads back");
		block.TimeoutSeconds.Should().Be(1.5m, because: "a timeout that is not whole seconds reads back as a fraction (Q8)");
		block.IgnoreErrors.Should().BeTrue(because: "the stored ignore-errors flag reads back");
		block.ServiceResolved.Should().BeTrue(because: "the describe-only service flag reads back");
		block.MethodResolved.Should().BeTrue(because: "the describe-only method flag reads back");
		block.Parameters.Select(parameter => parameter.Name).Should().Equal(
			["title_In", "tags_In", "rows_Out", "Success", "Response", "StatusCode", "RequestBody"],
			because: "every stored parameter is reported in stored order, the result parameters last");
		DescribedWebServiceParameter title = block.Parameters[0];
		title.Tag.Should().Be("title", because: "the tag names the service parameter");
		title.Direction.Should().Be("in", because: "the direction reads back");
		title.Type.Should().Be("MaxSizeText", because: "the stored data value type reads back");
		title.Required.Should().BeTrue(because: "a required input is flagged");
		title.Bound.Should().BeTrue(because: "a bound input is flagged");
		title.Result.Should().BeNull(because: "a tagged parameter is not a result parameter");
		DescribedWebServiceParameter tagsItem = block.Parameters[1].Items.Should().ContainSingle(
			because: "an ObjectList carries its one item value child").Subject;
		tagsItem.Name.Should().Be("tagsItemValue_In", because: "the nested item is addressed by its own name");
		tagsItem.Bound.Should().BeFalse(because: "an unbound input is reported, unlike in the generic parameters");
		block.Parameters[2].Items[0].Name.Should().Be("text_Out", because: "a response collection carries its items");
		block.Parameters[3].Result.Should().BeTrue(because: "Success is a result parameter");
		block.Parameters[6].Bound.Should().BeFalse(because: "an unbound RequestBody is reported too");
		block.Issues.Should().ContainSingle(because: "the describe-only issues read back")
			.Which.Should().Contain("tags_In.tagsItemValue_In", because: "the issue names the stored parameter path");
	}

	[Test]
	[Description("Keeps every member the server reports inside the webService block but this model does not declare - on the block, a parameter and a nested item - in that type's own overflow bag, and forwards the block verbatim under the describe command's own options, so a newer CrtProcessBuilder field reaches the caller and no JsonPropertyName drifts from the server's DataMember unnoticed.")]
	public void Describe_ShouldKeepUnknownWebServiceMembers_InTheBag() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingWebService(WebServiceBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwarded = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["webService"];

		// Assert
		DescribedWebService block = result.Value.Elements[0].WebService;
		block.AdditionalData.Should().ContainKey("futureWebServiceFact",
			because: "an undeclared block member lands in the block's overflow bag");
		block.Parameters[0].AdditionalData.Should().ContainKey("futureParameterFact",
			because: "an undeclared parameter member lands in the parameter's overflow bag");
		block.Parameters[1].Items[0].AdditionalData.Should().ContainKey("futureItemFact",
			because: "a nested item has the same overflow bag as a top-level parameter");
		JsonNode.DeepEquals(forwarded, JsonNode.Parse(WebServiceBlock)).Should().BeTrue(
			because: $"the block must reach the caller exactly as the server sent it, but came out as {forwarded?.ToJsonString()}");
	}

	[Test]
	[Description("Leaves the webService member unset (null) on an element of another kind or from a server that predates the Call web service element, so it serializes away rather than surfacing as an empty block.")]
	public void Describe_ShouldLeaveTheWebServiceMemberNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\",\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Elements[0].WebService.Should().BeNull(because: "an absent block must stay null");
		JsonNode.Parse(reserialized)!["elements"]![0]!.AsObject().ContainsKey("webService").Should().BeFalse(
			because: "a null block serializes away instead of appearing on every element of every other kind");
	}

	// A Send chat message element's block as the server describes it: a sys-setting channel, a contact from a Read
	// data column, template mode with its name, a column value, both outputs and an issue, with an undeclared key on
	// the block and on a value source.
	private const string ChatMessageBlock =
		"{\"from\":{\"expression\":\"[#SysSettings.UsrSupportChatChannel<Guid>#]\",\"futureSourceFact\":1},"
		+ "\"to\":{\"sourceElement\":\"ReadCase\",\"sourceElementParameter\":\"ResultEntity\",\"sourceColumn\":\"Contact\"},"
		+ "\"messageSource\":\"template\","
		+ "\"template\":\"[#Lookup.93030575-f70f-4041-902e-c4badaf62c63.0b3e2a52-1d3f-4c5e-8a7f-1b2c3d4e5f60#]\","
		+ "\"templateName\":\"Creating new case from chat\",\"ignoreErrors\":false,"
		+ "\"columnValues\":[{\"column\":\"Case\",\"processParameter\":\"CaseId\"}],"
		+ "\"outputs\":[\"SendStatus\",\"SendStatusDetails\"],"
		+ "\"issues\":[\"no contact is set\"],"
		+ "\"futureChatFact\":{\"nested\":\"kept\"}}";

	private static IApplicationClient ClientReportingChatMessage(string block) =>
		ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000005\",\"name\":\"NotifyContact\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendchatmessage\","
			+ "\"userTaskName\":\"SendChatMessageUserTask\","
			+ $"\"chatMessage\":{block},\"parameters\":[]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");

	[Test]
	[Description("Deserializes the chatMessage member of a Send chat message element by name: from and to in the shared value-source shape, the message source, the stored template macro and its name, ignoreErrors stated false, the column values, both outputs and the issues - so the block reaches the caller instead of falling into the element's overflow bag.")]
	public void Describe_ShouldReadTheChatMessageMember_WhenServerReportsIt() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingChatMessage(ChatMessageBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedElement element = result.Value.Elements[0];
		DescribedChatMessage block = element.ChatMessage;
		block.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared block");
		element.AdditionalData.Should().BeNull(because: "chatMessage is a declared member, not element-level overflow");
		block.From.Expression.Should().Be("[#SysSettings.UsrSupportChatChannel<Guid>#]",
			because: "a sys-setting channel reads back as the typed macro the designer writes");
		block.To.SourceElement.Should().Be("ReadCase", because: "a contact from a Read data column names the element");
		block.To.SourceColumn.Should().Be("Contact", because: "and the column of its record");
		block.MessageSource.Should().Be("template", because: "the message source reads back");
		block.Template.Should().StartWith("[#Lookup.93030575-f70f-4041-902e-c4badaf62c63.",
			because: "a template reads back as the lookup macro the write side accepts");
		block.TemplateName.Should().Be("Creating new case from chat", because: "the describe-only name reads back");
		block.Message.Should().BeNull(because: "template mode reports no message");
		block.IgnoreErrors.Should().BeFalse(because: "a constant ignoreErrors reads back, false included");
		block.ColumnValues.Should().ContainSingle(because: "the column values read back")
			.Which.GetProperty("column").GetString().Should().Be("Case", because: "the entry keeps its write shape");
		block.Outputs.Should().Equal(["SendStatus", "SendStatusDetails"], because: "both outputs are listed even unmapped");
		block.Issues.Should().ContainSingle(because: "the describe-only issues read back");
	}

	[Test]
	[Description("Keeps every member the server reports inside the chatMessage block but this model does not declare - on the block and on a value source - in that type's own overflow bag, and forwards the block verbatim under the describe command's own options, so a newer CrtProcessBuilder field reaches the caller and no JsonPropertyName drifts from the server's DataMember unnoticed.")]
	public void Describe_ShouldKeepUnknownChatMessageMembers_InTheBag() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingChatMessage(ChatMessageBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwarded = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["chatMessage"];

		// Assert
		DescribedChatMessage block = result.Value.Elements[0].ChatMessage;
		block.AdditionalData.Should().ContainKey("futureChatFact",
			because: "an undeclared block member lands in the block's overflow bag");
		block.From.AdditionalData.Should().ContainKey("futureSourceFact",
			because: "an undeclared value-source member lands in the value source's overflow bag");
		JsonNode.DeepEquals(forwarded, JsonNode.Parse(ChatMessageBlock)).Should().BeTrue(
			because: $"the block must reach the caller exactly as the server sent it, but came out as {forwarded?.ToJsonString()}");
	}

	[Test]
	[Description("Leaves the chatMessage member unset (null) on an element of another kind or from a server that predates the Send chat message element, so it serializes away rather than surfacing as an empty block.")]
	public void Describe_ShouldLeaveTheChatMessageMemberNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\",\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Elements[0].ChatMessage.Should().BeNull(because: "an absent block must stay null");
		JsonNode.Parse(reserialized)!["elements"]![0]!.AsObject().ContainsKey("chatMessage").Should().BeFalse(
			because: "a null block serializes away instead of appearing on every element of every other kind");
	}

	// A Call Creatio.ai element's block as the server describes it (ENG-108506): a found, selectable Sub-agent out of
	// sync with one missing input, one bound input, the fixed and generated outputs, two status codes, a foreign
	// parameter and one files slot, with an undeclared key on the block, on the files entry and inside drift.
	private const string CreatioAiBlock =
		"{\"agent\":\"UsrContractChecker\",\"agentUId\":\"8a3c7b0e-1d2f-4e5a-9b6c-7d8e9f0a1b2c\","
		+ "\"agentCaption\":\"Contract checker\",\"agentType\":\"Skill\",\"agentMode\":\"Workflows\","
		+ "\"agentStatus\":\"Active\",\"found\":true,\"selectable\":true,"
		+ "\"inputs\":[{\"name\":\"ContractText\",\"type\":\"Text\",\"bound\":true}],"
		+ "\"outputs\":[\"ExecutionStatus\",\"ErrorMessage\",\"Summary\"],"
		+ "\"results\":[\"ExecutedSuccessfully\",\"FailedToExecute\"],\"inSync\":false,"
		+ "\"drift\":{\"missing\":[\"Language\"],\"extra\":[],\"retyped\":[],\"restamped\":[\"X\"]},"
		+ "\"foreign\":[\"UsrOldInput\"],"
		+ "\"files\":[{\"processParameter\":\"ContractFile\",\"slot\":\"Files1\",\"bindingLevels\":\"itemOnly\","
		+ "\"futureFileFact\":2}],"
		+ "\"futureAiFact\":{\"nested\":\"kept\"}}";

	private static IApplicationClient ClientReportingCreatioAi(string block) =>
		ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000006\",\"name\":\"CheckContract\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"callcreatioai\","
			+ "\"userTaskName\":\"ExecuteIntentUserTask\","
			+ $"\"creatioAi\":{block},\"parameters\":[]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");

	[Test]
	[Description("Deserializes the creatioAi member of a Call Creatio.ai element by name: the Sub-agent's code and UId, its caption, type, mode and status, found and selectable, the inputs, outputs and status codes, inSync with its drift, the foreign parameters and the files slots in the Send email attachment shape - so the block reaches the caller instead of falling into the element's overflow bag.")]
	public void Describe_ShouldReadTheCreatioAiMember_WhenServerReportsIt() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingCreatioAi(CreatioAiBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedElement element = result.Value.Elements[0];
		DescribedCreatioAi block = element.CreatioAi;
		block.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared block");
		element.AdditionalData.Should().BeNull(because: "creatioAi is a declared member, not element-level overflow");
		block.Agent.Should().Be("UsrContractChecker", because: "the Sub-agent's code is the write member that replays");
		block.AgentUId.Should().Be("8a3c7b0e-1d2f-4e5a-9b6c-7d8e9f0a1b2c", because: "the stored UId reads back");
		block.AgentCaption.Should().Be("Contract checker", because: "the describe-only caption reads back");
		block.AgentType.Should().Be("Skill", because: "the describe-only type reads back");
		block.AgentMode.Should().Be("Workflows", because: "the describe-only mode reads back");
		block.AgentStatus.Should().Be("Active", because: "the describe-only status reads back");
		block.Found.Should().BeTrue(because: "found reads back");
		block.Selectable.Should().BeTrue(because: "selectable reads back");
		block.Inputs.Should().ContainSingle(because: "the inputs read back")
			.Which.GetProperty("bound").GetBoolean().Should().BeTrue(because: "an input says whether it is bound");
		block.Outputs.Should().Equal(["ExecutionStatus", "ErrorMessage", "Summary"],
			because: "the fixed outputs come first, then the Sub-agent's");
		block.Results.Should().Equal(["ExecutedSuccessfully", "FailedToExecute"], because: "the status codes read back");
		block.InSync.Should().BeFalse(because: "a drifted element reads back out of sync");
		block.Drift!.Value.GetProperty("missing")[0].GetString().Should().Be("Language",
			because: "the drift names what a re-sync would add");
		block.Foreign.Should().Equal(["UsrOldInput"], because: "the foreign parameters read back");
		block.Files.Should().ContainSingle(because: "the files slots read back")
			.Which.Slot.Should().Be("Files1", because: "a slot reads back with its stored name");
		block.Files[0].ProcessParameter.Should().Be("ContractFile", because: "a slot's source keeps its write shape");
	}

	[Test]
	[Description("Keeps every member the server reports inside the creatioAi block but this model does not declare - on the block and on a files entry in that type's own overflow bag, and inside drift (a member such as restamped) in the raw drift value - and forwards the block verbatim under the describe command's own options, so a newer CrtProcessBuilder field reaches the caller and no JsonPropertyName drifts from the server's DataMember unnoticed.")]
	public void Describe_ShouldKeepUnknownCreatioAiMembers_InTheBag() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingCreatioAi(CreatioAiBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwarded = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["creatioAi"];

		// Assert
		DescribedCreatioAi block = result.Value.Elements[0].CreatioAi;
		block.AdditionalData.Should().ContainKey("futureAiFact",
			because: "an undeclared block member lands in the block's overflow bag");
		block.Files[0].AdditionalData.Should().ContainKey("futureFileFact",
			because: "an undeclared files-entry member lands in the entry's overflow bag");
		forwarded!["drift"]!["restamped"]!.ToJsonString().Should().Be("[\"X\"]",
			because: "a member nested inside drift that this model does not name must survive describe verbatim");
		JsonNode.DeepEquals(forwarded, JsonNode.Parse(CreatioAiBlock)).Should().BeTrue(
			because: $"the block must reach the caller exactly as the server sent it, but came out as {forwarded?.ToJsonString()}");
	}

	[Test]
	[Description("Leaves the creatioAi member unset (null) on an element of another kind or from a server that predates the Call Creatio.ai element, so it serializes away rather than surfacing as an empty block.")]
	public void Describe_ShouldLeaveTheCreatioAiMemberNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\",\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Elements[0].CreatioAi.Should().BeNull(because: "an absent block must stay null");
		JsonNode.Parse(reserialized)!["elements"]![0]!.AsObject().ContainsKey("creatioAi").Should().BeFalse(
			because: "a null block serializes away instead of appearing on every element of every other kind");
	}

	// The five intermediate event elements as the server describes them, each block carrying an undeclared member
	// (and the record wait's recordId one of its own), so the overflow bags are exercised too.
	private const string IntermediateEventElements =
		"[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000011\",\"name\":\"WaitTwoMinutes\","
		+ "\"type\":\"ProcessSchemaIntermediateCatchTimerEvent\",\"buildType\":\"timerwait\",\"useBackgroundMode\":true,"
		+ "\"timerWait\":{\"value\":120,\"unit\":\"seconds\",\"futureTimerWaitFact\":1},\"parameters\":[]},"
		+ "{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000012\",\"name\":\"WaitOnboarded\","
		+ "\"type\":\"ProcessSchemaIntermediateCatchSignalEvent\",\"buildType\":\"signalwait\","
		+ "\"signalWait\":{\"entity\":\"Account\",\"entitySchemaUId\":\"25d7c1ab-1de0-4501-b402-02e0e5a72d6e\","
		+ "\"on\":\"modified\",\"changedColumns\":[\"UsrOnboarded\"],"
		+ "\"recordId\":{\"processParameter\":\"AccountId\",\"display\":\"Account Id\",\"futureSourceFact\":\"x\"},"
		+ "\"futureSignalWaitFact\":true},\"parameters\":[]},"
		+ "{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000013\",\"name\":\"Announce\","
		+ "\"type\":\"ProcessSchemaIntermediateThrowSignalEvent\",\"buildType\":\"signalthrow\","
		+ "\"signalThrow\":{\"name\":\"UsrSyncFinished\",\"futureNameFact\":2},\"parameters\":[]},"
		+ "{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000014\",\"name\":\"AwaitReply\","
		+ "\"type\":\"ProcessSchemaIntermediateCatchMessageEvent\",\"buildType\":\"messagewait\","
		+ "\"messageWait\":{\"name\":\"Recalculated\"},\"parameters\":[]},"
		+ "{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000015\",\"name\":\"AskRecalc\","
		+ "\"type\":\"ProcessSchemaIntermediateThrowMessageEvent\",\"buildType\":\"messagethrow\","
		+ "\"messageThrow\":{\"name\":\"Recalculate\"},\"parameters\":[]}]";

	private static IApplicationClient ClientReportingIntermediateEvents() =>
		ClientReturning("{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ $"\"elements\":{IntermediateEventElements},\"flows\":[],\"parameters\":[]}}}}");

	[Test]
	[Description("Deserializes the five intermediate event blocks by name - timerWait's value and unit, signalWait's record members with its recordId source, and the name of signalThrow, messageWait and messageThrow - so each reaches the caller instead of falling into the element's overflow bag, and none lands in the start-only signal or timer member.")]
	public void Describe_ShouldReadTheIntermediateEventMembers_WhenServerReportsThem() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingIntermediateEvents());

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		List<DescribedElement> elements = result.Value.Elements;
		elements.Should().OnlyContain(element => element.AdditionalData == null,
			because: "the five blocks are declared members, not element-level overflow");
		elements.Should().OnlyContain(element => element.Signal == null && element.Timer == null,
			because: "a wait is not a start: the start-only signal and timer members stay empty");
		elements[0].TimerWait.Value.Should().Be(120, because: "a constant wait reads back in seconds");
		elements[0].TimerWait.Unit.Should().Be("seconds", because: "the unit is reported beside the constant");
		DescribedSignalWait signalWait = elements[1].SignalWait;
		signalWait.Entity.Should().Be("Account", because: "the watched object reads back by name");
		signalWait.EntitySchemaUId.Should().Be("25d7c1ab-1de0-4501-b402-02e0e5a72d6e",
			because: "the describe-only schema UId reads back");
		signalWait.On.Should().Be("modified", because: "the change type reads back");
		signalWait.ChangedColumns.Should().Equal(["UsrOnboarded"], because: "the tracked columns read back");
		signalWait.RecordId.ProcessParameter.Should().Be("AccountId", because: "the record source keeps its write shape");
		signalWait.RecordId.Display.Should().Be("Account Id", because: "the describe-only display text reads back");
		elements[2].SignalThrow.Name.Should().Be("UsrSyncFinished", because: "the throw signal's name reads back");
		elements[3].MessageWait.Name.Should().Be("Recalculated", because: "the catch message's name reads back");
		elements[4].MessageThrow.Name.Should().Be("Recalculate", because: "the throw message's name reads back");
	}

	[Test]
	[Description("Keeps every member the server reports inside an intermediate event block but this model does not declare, in that block's own overflow bag (the record wait's recordId included), and forwards the five elements verbatim under the describe command's own options, so a newer CrtProcessBuilder field reaches the caller and no JsonPropertyName drifts from the server's DataMember unnoticed.")]
	public void Describe_ShouldKeepUnknownIntermediateEventMembers_InTheBag() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingIntermediateEvents());

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonArray forwarded = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]!.AsArray();

		// Assert
		List<DescribedElement> elements = result.Value.Elements;
		elements[0].TimerWait.AdditionalData.Should().ContainKey("futureTimerWaitFact",
			because: "an undeclared timerWait member lands in the block's overflow bag");
		elements[1].SignalWait.AdditionalData.Should().ContainKey("futureSignalWaitFact",
			because: "an undeclared signalWait member lands in the block's overflow bag");
		elements[1].SignalWait.RecordId.AdditionalData.Should().ContainKey("futureSourceFact",
			because: "an undeclared recordId member lands in the value source's overflow bag");
		elements[2].SignalThrow.AdditionalData.Should().ContainKey("futureNameFact",
			because: "an undeclared signalThrow member lands in the block's overflow bag");
		JsonArray expected = JsonNode.Parse(IntermediateEventElements)!.AsArray();
		foreach ((string block, int index) in new[] { ("timerWait", 0), ("signalWait", 1), ("signalThrow", 2),
			("messageWait", 3), ("messageThrow", 4) }) {
			JsonNode.DeepEquals(forwarded[index]![block], expected[index]![block]).Should().BeTrue(
				because: $"the {block} block must reach the caller exactly as the server sent it, but came out as "
					+ forwarded[index]![block]?.ToJsonString());
		}
	}

	[Test]
	[Description("Reads an empty timerWait block - a timer with no wait of its own, whose offset a script assigns - as a block with every member absent, not as null, and forwards it as an empty object, so the read-back replays to addElement or setElement unchanged instead of vanishing from the element.")]
	public void Describe_ShouldKeepAnEmptyTimerWaitBlock_WhenTheTimerHasNoWaitOfItsOwn() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000016\",\"name\":\"ScriptedWait\","
			+ "\"type\":\"ProcessSchemaIntermediateCatchTimerEvent\",\"buildType\":\"timerwait\","
			+ "\"useBackgroundMode\":true,\"timerWait\":{},\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonObject reserialized = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!.AsObject();

		// Assert
		DescribedTimerWait block = result.Value.Elements[0].TimerWait;
		block.Should().NotBeNull(because: "an empty block is still the element's block, not an absent one");
		new object[] { block.Value, block.Unit, block.ProcessParameter, block.SourceElement, block.SourceElementParameter,
			block.Expression, block.AdditionalData }.Should().OnlyContain(member => member == null,
			because: "a timer with no wait of its own reports no member at all");
		reserialized["timerWait"].Should().BeOfType<JsonObject>(
			because: "the empty block reaches the caller as an object, not as null or nothing");
		reserialized["timerWait"]!.AsObject().Count.Should().Be(0,
			because: "the empty block reaches the caller empty, so it replays as the server sent it");
	}

	[Test]
	[Description("Leaves the five intermediate event members and messageStart unset (null) on an element of another kind or from a server that predates them, so they serialize away rather than surfacing as empty blocks.")]
	public void Describe_ShouldLeaveTheIntermediateEventMembersNull_WhenServerOmitsThem() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\",\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonObject reserialized = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!.AsObject();

		// Assert
		DescribedElement element = result.Value.Elements[0];
		new object[] { element.TimerWait, element.SignalWait, element.SignalThrow, element.MessageWait, element.MessageThrow,
				element.MessageStart }
			.Should().OnlyContain(block => block == null, because: "an absent block must stay null");
		reserialized.Select(member => member.Key).Should().NotIntersectWith(
			["timerWait", "signalWait", "signalThrow", "messageWait", "messageThrow", "messageStart"],
			because: "a null block serializes away instead of appearing on every element of every other kind");
	}

	[Test]
	[Description("Deserializes a top-level message start's messageStart block into its declared member, keeps a member this model does not declare in the block's overflow bag, and forwards the block verbatim under the describe command's own options, a block with no name included, so clio neither drops nor invents a member.")]
	[TestCase("{\"name\":\"UsrOrderChanged\",\"futureNameFact\":2}", "UsrOrderChanged",
		TestName = "Describe_ShouldReadTheMessageStartBlock_WhenServerReportsIt")]
	[TestCase("{}", null, TestName = "Describe_ShouldKeepAMessageStartBlockWithoutAName_WhenTheElementHasNone")]
	public void Describe_ShouldReadTheMessageStartBlock(string block, string expectedName) {
		// Arrange
		IApplicationClient client = ClientReturning("{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000031\",\"name\":\"OrderChanged\","
			+ "\"type\":\"ProcessSchemaStartMessageEvent\",\"buildType\":\"messagestart\",\"useBackgroundMode\":false,"
			+ $"\"messageStart\":{block},\"parameters\":[]}}],\"flows\":[],\"parameters\":[]}}}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwarded = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["messageStart"];

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedElement element = result.Value.Elements[0];
		element.AdditionalData.Should().BeNull(because: "messageStart is a declared member, not element-level overflow");
		element.MessageStart.Should().NotBeNull(because: "a block with no name is still the element's block");
		element.MessageStart.Name.Should().Be(expectedName, because: "the message name reads back as stored");
		(element.MessageStart.AdditionalData?.ContainsKey("futureNameFact") ?? false).Should().Be(expectedName is not null,
			because: "a member this model does not declare lands in the block's overflow bag");
		JsonNode.DeepEquals(forwarded, JsonNode.Parse(block)).Should().BeTrue(
			because: "the block must reach the caller exactly as the server sent it, but came out as "
				+ forwarded?.ToJsonString());
	}

	[Test]
	[Description("Deserializes an event sub-process's read-only eventSubProcess member - its nested elements with the message or signal name and the flows between them by nested name, with their kind, condition, activity-result flag and label - and forwards it verbatim, an undeclared member included and an absent condition, label or activity-result flag still absent.")]
	public void Describe_ShouldReadTheEventSubProcessMember_WhenServerReportsIt() {
		// Arrange
		const string block = "{\"elements\":[{\"name\":\"MsgStart\",\"type\":\"ProcessSchemaStartMessageEvent\","
			+ "\"caption\":\"Enrich request\",\"message\":\"Enrich\"},{\"name\":\"Reply\","
			+ "\"type\":\"ProcessSchemaIntermediateThrowMessageEvent\",\"buildType\":\"messagethrow\","
			+ "\"message\":\"Enriched\",\"futureNestedFact\":1},{\"name\":\"Ping\","
			+ "\"type\":\"ProcessSchemaIntermediateThrowSignalEvent\",\"buildType\":\"signalthrow\",\"signal\":\"UsrPing\"}],"
			+ "\"flows\":[{\"name\":\"SequenceFlow3\",\"source\":\"MsgStart\",\"target\":\"Reply\",\"kind\":\"sequence\"},"
			+ "{\"name\":\"ConditionalFlow1\",\"source\":\"Reply\",\"target\":\"Ping\",\"kind\":\"conditional\","
			+ "\"condition\":\"[#[IsOwnerSchema:false].[IsSchema:false].[Parameter:{b1}]#] > 0\",\"branchesOnActivityResult\":true,"
			+ "\"label\":\"Has items\"},{\"name\":\"SequenceFlow4\",\"source\":\"MsgStart\",\"target\":\"Ping\",\"kind\":\"sequence\","
			+ "\"branchesOnActivityResult\":false}]}";
		IApplicationClient client = ClientReturning("{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000021\",\"name\":\"EventSubProcess1\","
			+ $"\"type\":\"ProcessSchemaEventSubProcess\",\"eventSubProcess\":{block},\"parameters\":[]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwarded = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["eventSubProcess"];

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedElement element = result.Value.Elements[0];
		element.AdditionalData.Should().BeNull(because: "eventSubProcess is a declared member, not element-level overflow");
		DescribedEventSubProcess inside = element.EventSubProcess;
		inside.Elements.Select(nested => nested.Name).Should().Equal(["MsgStart", "Reply", "Ping"],
			because: "the nested elements read back in the order the server sent them");
		inside.Elements[0].Message.Should().Be("Enrich", because: "the message start names its message");
		inside.Elements[0].Caption.Should().Be("Enrich request", because: "the nested caption reads back");
		inside.Elements[0].BuildType.Should().BeNull(
			because: "a message start inside an event sub-process has no build token: messageStart builds a top-level one");
		inside.Elements[1].BuildType.Should().Be("messagethrow", because: "a nested throw reads back its build token");
		inside.Elements[2].Signal.Should().Be("UsrPing", because: "a custom signal throw names its signal");
		inside.Flows.Should().HaveCount(3, because: "the sub-process has three nested flows");
		inside.Flows[0].Should().Match<DescribedNestedFlow>(flow => flow.Source == "MsgStart" && flow.Target == "Reply",
			because: "nested flow endpoints are nested element names");
		inside.Flows[0].Kind.Should().Be("sequence", because: "an inner flow reads back its kind as a top-level flow does");
		inside.Flows[0].Condition.Should().BeNull(because: "the server omits the condition of a flow that carries none");
		inside.Flows[0].Label.Should().BeNull(because: "the server omits the label of a flow that carries none");
		inside.Flows[0].BranchesOnActivityResult.Should().BeNull(
			because: "a server that predates the flag sends nothing, and absent must not read as false");
		inside.Flows[1].Kind.Should().Be("conditional", because: "an inner conditional flow reads back as conditional");
		inside.Flows[1].Condition.Should().Be("[#[IsOwnerSchema:false].[IsSchema:false].[Parameter:{b1}]#] > 0",
			because: "an inner condition reads back exactly as stored, since the server's guards scan it");
		inside.Flows[1].Label.Should().Be("Has items", because: "an inner flow's diagram label reads back");
		inside.Flows[1].BranchesOnActivityResult.Should().BeTrue(
			because: "an inner flow decided by the activity result says its stored condition is never evaluated");
		inside.Flows[2].BranchesOnActivityResult.Should().BeFalse(because: "an inner flow says its condition, if any, is evaluated");
		JsonNode.DeepEquals(forwarded, JsonNode.Parse(block)).Should().BeTrue(
			because: "the block must reach the caller exactly as the server sent it, but came out as "
				+ forwarded?.ToJsonString());
	}

	// A Timer start's block as the server describes it (ENG-91849): a third-Wednesday month schedule with a window, its
	// stored cron and the scheduler state, with an undeclared key on the block, on the weekday and on the state.
	private const string TimerBlock =
		"{\"schedule\":\"month\",\"every\":1,\"at\":\"08:30\",\"weekday\":{\"position\":\"third\",\"day\":\"wed\",\"futureWeekdayFact\":1},"
		+ "\"start\":\"2090-01-01T00:00:00\",\"end\":\"2091-01-01T00:00:00\",\"timeZone\":\"FLE Standard Time\","
		+ "\"repeatOnMisfire\":false,\"storedCron\":\"0 30 8 ? 1/1 4#3 *\","
		+ "\"scheduled\":{\"state\":\"scheduled\",\"nextFireTimeUtc\":\"2090-01-18T06:30:00Z\",\"futureStateFact\":\"x\"},"
		+ "\"futureTimerFact\":{\"nested\":\"kept\"}}";

	private static IApplicationClient ClientReportingTimer(string block) =>
		ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000006\",\"name\":\"MonthlyTimer\","
			+ "\"type\":\"ProcessSchemaStartTimerEvent\",\"buildType\":\"timerstart\","
			+ $"\"timer\":{block},\"parameters\":[]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");

	[Test]
	[Description("Deserializes the timer member of a Timer start by name (TC-U-09): the schedule kind, the step, the time, the Nth weekday, the window, the zone, the misfire flag, the stored cron and the scheduler state with its next fire time - so the block reaches the caller instead of falling into the element's overflow bag.")]
	public void Describe_ShouldReadTheTimerMember_WhenServerReportsIt() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingTimer(TimerBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedElement element = result.Value.Elements[0];
		DescribedTimer timer = element.Timer;
		timer.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared block");
		element.AdditionalData.Should().BeNull(because: "timer is a declared member, not element-level overflow");
		timer.Schedule.Should().Be("month", because: "the schedule kind reads back");
		timer.Every.Should().Be(1, because: "the month step reads back");
		timer.At.Should().Be("08:30", because: "the time of day reads back");
		timer.Weekday.Position.Should().Be("third", because: "the Nth weekday's position reads back");
		timer.Weekday.Day.Should().Be("wed", because: "the Nth weekday's day reads back");
		timer.Start.Should().Be("2090-01-01T00:00:00", because: "the window start reads back as wall clock");
		timer.End.Should().Be("2091-01-01T00:00:00", because: "the window end reads back as wall clock");
		timer.TimeZone.Should().Be("FLE Standard Time", because: "the zone reads back as its lookup Code");
		timer.RepeatOnMisfire.Should().BeFalse(because: "the misfire flag reads back, false included");
		timer.StoredCron.Should().Be("0 30 8 ? 1/1 4#3 *", because: "the stored cron is reported for every kind but once");
		timer.Cron.Should().BeNull(because: "cron is emitted only for schedule: cron");
		timer.Scheduled.State.Should().Be("scheduled", because: "the scheduler state reads back");
		timer.Scheduled.NextFireTimeUtc.Should().Be("2090-01-18T06:30:00Z", because: "the next fire time reads back in UTC");
	}

	[Test]
	[Description("Keeps every member the server reports inside the timer block but this model does not declare - on the block, on the weekday and on the scheduler state - in that type's own overflow bag, and forwards the block verbatim under the describe command's own options, so a newer CrtProcessBuilder field reaches the caller and no JsonPropertyName drifts from the server's DataMember unnoticed (TC-U-09).")]
	public void Describe_ShouldKeepUnknownTimerMembers_InTheBag() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReportingTimer(TimerBlock));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		JsonNode forwarded = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))!["elements"]![0]!["timer"];

		// Assert
		DescribedTimer timer = result.Value.Elements[0].Timer;
		timer.AdditionalData.Should().ContainKey("futureTimerFact",
			because: "an undeclared block member lands in the block's overflow bag");
		timer.Weekday.AdditionalData.Should().ContainKey("futureWeekdayFact",
			because: "an undeclared weekday member lands in the weekday's overflow bag");
		timer.Scheduled.AdditionalData.Should().ContainKey("futureStateFact",
			because: "an undeclared scheduler-state member lands in the state's overflow bag");
		JsonNode.DeepEquals(forwarded, JsonNode.Parse(TimerBlock)).Should().BeTrue(
			because: $"the block must reach the caller exactly as the server sent it, but came out as {forwarded?.ToJsonString()}");
	}

	[Test]
	[Description("Leaves the timer member unset (null) on an element of another kind or from a server that predates the Timer start, so it serializes away rather than surfacing as an empty block (TC-U-09).")]
	public void Describe_ShouldLeaveTheTimerMemberNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"Start1\","
			+ "\"type\":\"ProcessSchemaStartEvent\",\"buildType\":\"startevent\",\"parameters\":[]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Elements[0].Timer.Should().BeNull(because: "an absent block must stay null");
		JsonNode.Parse(reserialized)!["elements"]![0]!.AsObject().ContainsKey("timer").Should().BeFalse(
			because: "a null block serializes away instead of appearing on every element of every other kind");
	}

	[Test]
	[Description("Leaves the subProcess block and isRequired unset (null) when an older server omits them, so an element of another kind - and an older package - serialize away cleanly rather than surfacing an empty block.")]
	public void Describe_ShouldLeaveTheSubProcessBlockNull_WhenServerOmitsIt() {
		// Arrange - an ordinary user task from a package that predates the element
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\","
			+ "\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"PResult\",\"uid\":\"p1\",\"type\":\"Guid\",\"source\":\"None\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "an older package omitting the block is not an error");
		result.Value.Elements[0].SubProcess.Should().BeNull(
			because: "an absent block must stay null so it serializes away, rather than surfacing as an empty "
				+ "configuration on every element of every other kind");
		result.Value.Elements[0].Parameters[0].IsRequired.Should().BeNull(
			because: "nullable defensively: an omitted flag must not read as 'not required', which is the answer a "
				+ "non-nullable bool would have given");
	}

	[Test]
	[Description("Leaves direction/isResult unset (null) when an older server omits them, so the absent fields serialize away cleanly.")]
	public void Describe_ShouldLeaveDirectionAndIsResultNull_WhenServerOmitsThem() {
		// Arrange — an older CrtProcessBuilder that does not report direction/isResult on parameters
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"parameters\":[{\"name\":\"PResult\",\"uid\":\"p1\",\"type\":\"Guid\",\"source\":\"None\"}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter parameter = result.Value.Elements[0].Parameters[0];
		parameter.Direction.Should().BeNull(
			because: "an omitted direction stays null so it serializes away (WhenWritingNull) for older servers");
		parameter.IsResult.Should().BeNull(
			because: "an omitted isResult stays null rather than defaulting to false, avoiding a misleading output");
		parameter.IsOutput.Should().BeNull(
			because: "an older package reports no isOutput; null keeps it absent, which is what the describe tool "
				+ "tells an agent to expect there, rather than a false that reads as 'not an output'");
	}

	[Test]
	[Description("Deserializes an element's data source filter (object + logical operation + conditions + nested groups) from the server response into the DescribedFilter DTO, so describe read-back surfaces the filter instead of dropping it.")]
	public void Describe_ShouldReadElementFilter_WhenServerReportsIt() {
		// Arrange — a signal start whose decoded filter is Age > 30 AND (Address = 'x')
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SignalStart1\",\"type\":\"ProcessSchemaStartSignalEvent\",\"buildType\":\"signalstart\","
			+ "\"filter\":{\"object\":\"Contact\",\"logicalOperation\":\"and\","
			+ "\"conditions\":[{\"column\":\"Age\",\"comparison\":\"greater\",\"value\":\"30\"}],"
			+ "\"groups\":[{\"logicalOperation\":\"or\",\"conditions\":[{\"column\":\"Address\",\"comparison\":\"equal\",\"value\":\"x\"}]}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFilter filter = result.Value.Elements[0].Filter;
		filter.Should().NotBeNull(because: "the element's data source filter must be surfaced, not dropped by the clio DTO");
		filter.Object.Should().Be("Contact", because: "the filter's root object is read back");
		filter.LogicalOperation.Should().Be("and", because: "the root logical operation is read back");
		filter.Conditions.Should().ContainSingle(because: "the single root condition is deserialized");
		filter.Conditions[0].Column.Should().Be("Age", because: "the condition column round-trips");
		filter.Conditions[0].Comparison.Should().Be("greater", because: "the comparison round-trips");
		filter.Conditions[0].Value.Should().Be("30", because: "the constant value round-trips");
		filter.Groups.Should().ContainSingle(because: "the nested group is deserialized");
		filter.Groups[0].LogicalOperation.Should().Be("or", because: "the nested group operator round-trips");
		filter.Groups[0].Conditions[0].Column.Should().Be("Address", because: "the nested condition round-trips");
	}

	[Test]
	[Description("Deserializes the element-level useBackgroundMode flag reported for every element, and leaves it null when an older server omits it.")]
	public void Describe_ShouldReadElementBackgroundMode_WhenServerReportsIt() {
		// Arrange — one element reporting the flag, one (older-server shape) omitting it
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SignalStart1\",\"type\":\"ProcessSchemaStartSignalEvent\",\"buildType\":\"signalstart\",\"useBackgroundMode\":true},"
			+ "{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000002\",\"name\":\"EndEvent1\",\"type\":\"ProcessSchemaTerminateEvent\",\"buildType\":\"endevent\"}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		result.Value.Elements[0].UseBackgroundMode.Should().BeTrue(
			because: "the element-level background-mode flag must be deserialized, not dropped by the clio DTO");
		result.Value.Elements[1].UseBackgroundMode.Should().BeNull(
			because: "an omitted flag stays null so it serializes away (WhenWritingNull) for an older server");
	}

	[Test]
	[Description("Deserializes an EDIT-mode Open edit page element: the editing mode and the record it opens. Every other openEditPage fixture pins add mode with a null record, so the half of the contract that opens an EXISTING record - AC7's second mode and the whole of AC9 - executed in no unit test and rested entirely on stand-gated E2E that Assert.Ignores without a sandbox.")]
	public void Describe_ShouldReadOpenEditPageEditMode_WhenServerReportsARecord() {
		// Arrange - an edit-mode element whose record comes from a process parameter
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\",\"userTaskName\":\"OpenEditPageUserTask\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"object\":\"Account\",\"editMode\":\"edit\","
			+ "\"defaultValues\":null,"
			+ "\"recordId\":{\"processParameter\":\"AccountIdParameter\"},"
			+ "\"completionMode\":\"onSave\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedOpenEditPage block = result.Value.Elements[0].OpenEditPage;
		block.EditMode.Should().Be("edit",
			because: "the mode decides which payload the caller must supply on a re-apply, and 'edit' is the mode "
				+ "no other fixture exercises");
		block.RecordId.Should().NotBeNull(
			because: "an edit-mode element without its record is the state the write path refuses, so a read that "
				+ "dropped it would describe an element that cannot be re-applied");
		block.RecordId!.Value.GetProperty("processParameter").GetString().Should().Be("AccountIdParameter",
			because: "the record source is decoded back into the named shape the write path accepts, which is what "
				+ "makes the described block re-appliable rather than merely readable");
		block.DefaultValues.Should().BeNull(because: "edit mode carries no pre-filled values of its own");
	}

	[Test]
	[Description("Deserializes an element that stores BOTH pre-filled values and a record - the asymmetry the describe contract explicitly promises to report, because the runtime applies stored values in either editing mode. No other fixture produces this shape, so a read that silently dropped one side would have hidden live configuration undetected.")]
	public void Describe_ShouldReadOpenEditPageValuesAndRecord_WhenTheSchemaCarriesBoth() {
		// Arrange - the shape the write path refuses but the schema can hold, which the read must surface whole
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\",\"userTaskName\":\"OpenEditPageUserTask\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"object\":\"Account\",\"editMode\":\"edit\","
			+ "\"defaultValues\":[{\"column\":\"Address\",\"value\":\"Kyiv\"}],"
			+ "\"recordId\":{\"processParameter\":\"AccountIdParameter\"},"
			+ "\"completionMode\":\"onSave\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		DescribedOpenEditPage block = result.Value.Elements[0].OpenEditPage;
		block.DefaultValues.Should().ContainSingle(
			because: "the runtime applies stored values in either mode, so hiding them on an edit-mode element "
				+ "would hide configuration that actually runs");
		block.RecordId.Should().NotBeNull(
			because: "both halves are reported together - that is the documented asymmetry, and dropping either "
				+ "one is the failure this pins");
	}

	[Test]
	[Description("Deserializes an Open edit page element's configuration (page, object, record type, editing mode, pre-filled values, recommendation, hint, completion mode) into the DescribedOpenEditPage DTO, so the block is surfaced typed rather than falling into the element's extension bag unnoticed.")]
	public void Describe_ShouldReadOpenEditPageConfiguration_WhenServerReportsIt() {
		// Arrange - the shape a CrtProcessBuilder that supports the element returns for a configured add-mode element
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\",\"userTaskName\":\"OpenEditPageUserTask\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"pageSchemaUId\":\"f5edc79d-8d39-4e51-a255-57ccf3f1349e\",\"object\":\"Account\","
			+ "\"pageTypeUId\":null,\"editMode\":\"add\","
			+ "\"defaultValues\":[{\"column\":\"Address\",\"value\":\"Kyiv\"}],"
			+ "\"recordId\":null,\"recommendation\":\"Fill in the account details\",\"hint\":\"Confirm the address\","
			+ "\"completionMode\":\"onSave\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedOpenEditPage block = result.Value.Elements[0].OpenEditPage;
		block.Should().NotBeNull(
			because: "the openEditPage block must be deserialized into its own DTO, not silently absorbed by the "
				+ "element's [JsonExtensionData] bag where no caller would find it typed");
		block.Page.Should().Be("AccountPageV2", because: "the page name is what a caller feeds back as 'page'");
		block.PageSchemaUId.Should().Be("f5edc79d-8d39-4e51-a255-57ccf3f1349e",
			because: "the UId is the escape hatch when a name does not resolve");
		block.Object.Should().Be("Account",
			because: "the object is derived from the page server-side, so the read-back is the only place a caller "
				+ "sees which object the step edits");
		block.PageTypeUId.Should().BeNull(
			because: "an untyped object stores no record type, and null is what distinguishes it from a typed one");
		block.EditMode.Should().Be("add", because: "the editing mode decides which payload the block carries");
		block.DefaultValues.Should().ContainSingle(
			because: "the pre-filled values must survive the read-back to be re-appliable");
		block.RecordId.Should().BeNull(because: "add mode opens no existing record");
		block.Recommendation.Should().Be("Fill in the account details",
			because: "the recommendation shown on the page round-trips");
		block.Hint.Should().Be("Confirm the address", because: "the hint round-trips");
		block.CompletionMode.Should().Be("onSave",
			because: "the completion mode is derived from the stored flag, never from a designer caption");
	}

	[Test]
	[Description("Deserializes an Open edit page element's results-by-column block, keeping BOTH the resolved column name and its stored UId - the UId is what tells a caller 'the column no longer resolves here' apart from 'no column is set'.")]
	public void Describe_ShouldReadOpenEditPageResultsByColumn_WhenServerReportsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"editMode\":\"add\","
			+ "\"resultsByColumn\":{\"enabled\":true,\"column\":\"Owner\","
			+ "\"columnUId\":\"3c8c0b2f-3f0e-4a4a-9b1a-6f0f5a2b1c2d\"}}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		DescribedOpenEditPageResultsByColumn results = result.Value.Elements[0].OpenEditPage.ResultsByColumn;
		results.Should().NotBeNull(
			because: "the block must be deserialized into its own DTO rather than absorbed by the openEditPage block's "
				+ "extension bag, where a caller could not read it typed");
		results.Enabled.Should().BeTrue(because: "the flag is what makes the step produce results at all");
		results.Column.Should().Be("Owner",
			because: "the NAME is what a caller feeds back, so it has to survive the read");
		results.ColumnUId.Should().Be("3c8c0b2f-3f0e-4a4a-9b1a-6f0f5a2b1c2d",
			because: "the UId distinguishes an unresolvable column from an unset one - with only the name, both look "
				+ "identical");
	}

	[Test]
	[Description("Deserializes an Open edit page element's Log activity block, including each scheduling interval as a value plus the unit the server decoded from its stored period, so a caller can read what a step schedules without translating the platform's integer enum.")]
	public void Describe_ShouldReadOpenEditPageLogActivity_WhenServerReportsIt() {
		// Arrange - one interval per field, each with a different unit, so a mixed-up mapping cannot pass
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"editMode\":\"add\","
			+ "\"logActivity\":{\"enabled\":true,"
			+ "\"startIn\":{\"value\":2,\"unit\":\"hours\",\"period\":1},"
			+ "\"duration\":{\"value\":20,\"unit\":\"minutes\",\"period\":0},"
			+ "\"remindIn\":{\"value\":3,\"unit\":\"days\",\"period\":2},"
			+ "\"showInCalendar\":false}}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		DescribedOpenEditPageLogActivity activity = result.Value.Elements[0].OpenEditPage.LogActivity;
		activity.Should().NotBeNull(
			because: "the block must be deserialized into its own DTO, not absorbed by the openEditPage block's "
				+ "[JsonExtensionData] bag where no caller would find it typed");
		activity.Enabled.Should().BeTrue(because: "the gate decides whether any of the rest takes effect");
		activity.StartIn.Value.Should().Be(2);
		activity.StartIn.Unit.Should().Be("hours",
			because: "the unit is the half a caller cannot infer - 2 is two hours or two days depending on it");
		activity.StartIn.Period.Should().Be(1, because: "the raw period travels alongside the decoded token");
		activity.Duration.Unit.Should().Be("minutes", because: "each interval decodes independently");
		activity.RemindIn.Unit.Should().Be("days",
			because: "a mapping that confused the three fields would show up here");
		activity.ShowInCalendar.Should().BeFalse(because: "the calendar flag round-trips as reported");
	}

	[Test]
	[Description("Leaves the Log activity block null when the server omits it, so an element that stores none of those fields is not read back as one that schedules an activity - the designer's panel shows values for all of them from schema defaults, so this distinction is the only reliable one.")]
	public void Describe_ShouldLeaveOpenEditPageLogActivityNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"editMode\":\"add\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Elements[0].OpenEditPage.LogActivity.Should().BeNull(
			because: "an absent block means the element stores none of it, and inventing one would report scheduling "
				+ "the process does not carry");
	}

	[Test]
	[Description("Deserializes an Open edit page element's performer block (kind, contact, role with its display name, and the show-page flag) into its own DTO, so a caller can see who a step is assigned to instead of finding the assignment only in the element's untyped extension bag.")]
	public void Describe_ShouldReadOpenEditPagePerformer_WhenServerReportsIt() {
		// Arrange - a role performer, the one kind that carries both a formula and a readable display value
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\",\"userTaskName\":\"OpenEditPageUserTask\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"pageSchemaUId\":\"f5edc79d-8d39-4e51-a255-57ccf3f1349e\",\"object\":\"Account\","
			+ "\"editMode\":\"add\","
			+ "\"performer\":{\"type\":\"role\",\"contact\":null,"
			+ "\"role\":\"[#Lookup.a1c9dfe4-0d1e-4f0f-b6b6-b0f0a1d0e0a1.2b0d3ad9-7a27-46a3-9483-ed70c2687211#]\","
			+ "\"roleDisplay\":\"All employees\",\"showPage\":true},"
			+ "\"completionMode\":\"onSave\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		DescribedPerformer performer = result.Value.Elements[0].OpenEditPage.Performer;
		performer.Should().NotBeNull(
			because: "the performer must be deserialized into its own DTO, not silently absorbed by the openEditPage "
				+ "block's [JsonExtensionData] bag where no caller would find it typed");
		performer.Type.Should().Be("role", because: "the kind is what decides which of contact/role carries the value");
		performer.Role.Should().Contain("2b0d3ad9-7a27-46a3-9483-ed70c2687211",
			because: "the stored macro round-trips so the block can be re-submitted verbatim");
		performer.RoleDisplay.Should().Be("All employees",
			because: "the display name is the only human-readable half of a role assignment");
		performer.ShowPage.Should().BeTrue(because: "the show-page flag round-trips as reported");
	}

	[Test]
	[Description("Leaves the performer null when the server reports an Open edit page element without one, so an unassigned step - the designer's own initial state - is not read back as assigned.")]
	public void Describe_ShouldLeaveOpenEditPagePerformerNull_WhenServerOmitsIt() {
		// Arrange - a configured element with no assignment at all
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"OpenPage1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"openeditpage\","
			+ "\"openEditPage\":{\"page\":\"AccountPageV2\",\"editMode\":\"add\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Elements[0].OpenEditPage.Performer.Should().BeNull(
			because: "an absent performer means UNASSIGNED, and inventing one here would report an assignment the "
				+ "process does not carry");
	}

	[Test]
	[Description("Leaves the openEditPage block null when the server does not report it, so an older CrtProcessBuilder - or any other element kind - reads back without inventing a configuration.")]
	public void Describe_ShouldLeaveOpenEditPageNull_WhenServerOmitsIt() {
		// Arrange - a plain user task, the shape any element other than an Open edit page one returns
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\"}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Elements[0].OpenEditPage.Should().BeNull(
			because: "an absent block must stay null so it serializes away for an older server, and so a caller "
				+ "cannot read 'configured' out of an element that is not");
	}

	[Test]
	[Description("Deserializes a Send email element's email configuration (mode, sender, subject, hasBody, the decoded body, importance, ignoreErrors, recipients, manual-mode performer) from the server response into the DescribedEmail DTO, so describe read-back surfaces the email block instead of dropping it.")]
	public void Describe_ShouldReadSendEmailConfiguration_WhenServerReportsIt() {
		// Arrange — the shape a runtime-verified CrtProcessBuilder DescribeProcess returns for a configured element
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SendEmail1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendemail\",\"userTaskName\":\"EmailTemplateUserTask\","
			+ "\"email\":{\"mode\":\"manual\",\"sender\":\"[#Lookup.5e487721-02e2-48ee-b755-dfa5160f5315.11111111-2222-3333-4444-555555555555#]\",\"senderDisplay\":\"sales@example.com\","
			+ "\"subject\":\"After modify\",\"hasBody\":true,\"body\":\"<p>Hi [[param:ContactName]]</p>\",\"importance\":\"high\",\"ignoreErrors\":true,"
			+ "\"messageSource\":\"custom\",\"template\":null,\"templateDisplay\":null,\"templateObject\":null,\"templateEntity\":null,"
			+ "\"to\":[{\"name\":\"Recipient1\",\"uid\":\"p1\",\"type\":\"MaxSizeText\",\"source\":\"ConstValue\",\"value\":\"to@example.com\"}],"
			+ "\"performer\":{\"type\":\"role\",\"role\":\"[#Lookup.84f44b9a-4bc3-4cbf-a1a8-cec02c1c029c.a29a3ba5-4b0d-de11-9a51-005056c00008#]\",\"roleDisplay\":\"All employees\",\"showPage\":true}}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedEmail email = result.Value.Elements[0].Email;
		email.Should().NotBeNull(because: "the email block must be deserialized, not dropped by the clio DTO");
		email.Mode.Should().Be("manual", because: "the send-mode token maps to the DTO's mode property");
		email.SenderDisplay.Should().Be("sales@example.com",
			because: "senderDisplay carries the human-readable mailbox identity alongside the sender formula");
		email.Subject.Should().Be("After modify", because: "the subject constant survives the read-back");
		email.HasBody.Should().BeTrue(
			because: "hasBody flags that a custom-message body is present on the element");
		email.Body.Should().Be("<p>Hi [[param:ContactName]]</p>",
			because: "the body field carries the decoded HTML (process-macro tokens back in [[param:…]] author form), "
				+ "so a dropped [JsonPropertyName(\"body\")] or a rename would surface here rather than silently");
		email.Importance.Should().Be("high", because: "the importance token maps to the DTO");
		email.IgnoreErrors.Should().BeTrue(because: "the ignore-sending-errors flag maps to the DTO");
		email.To.Should().ContainSingle(because: "the recipient list must survive read-back")
			.Which.Value.Should().Be("to@example.com",
				because: "the recipient's constant address is carried on the parameter's value");
		email.Performer.Type.Should().Be("role",
			because: "the manual-mode performer kind maps to the nested performer DTO");
		email.Performer.RoleDisplay.Should().Be("All employees",
			because: "roleDisplay carries the resolved role name for a human reader");
		email.Performer.ShowPage.Should().BeTrue(
			because: "the show-execution-page flag is part of the performer block");
		email.MessageSource.Should().Be("custom",
			because: "the message-mode token (ENG-95986) maps to the DTO instead of landing in the extension bag");
		email.Template.Should().BeNull(because: "a custom-message element reports no template");
	}

	[Test]
	[Description("Deserializes a TEMPLATE-mode Send email element (messageSource, template id, templateDisplay, templateObject and the templateEntity binding) into the DescribedEmail DTO, so the template fields (ENG-95986) survive read-back as typed members rather than only in the extension bag.")]
	public void Describe_ShouldReadTemplateModeConfiguration_WhenServerReportsIt() {
		// Arrange - the shape a CrtProcessBuilder with template mode returns, as read on dev-local 2026-09-09
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000003\",\"name\":\"AskFeedback\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendemail\",\"userTaskName\":\"EmailTemplateUserTask\","
			+ "\"email\":{\"mode\":\"auto\",\"messageSource\":\"template\",\"hasBody\":false,\"body\":null,\"ignoreErrors\":true,"
			+ "\"template\":\"c8fb10f1-b79c-4b64-9d15-72f40ee7167b\",\"templateDisplay\":\"Case feedback request notification\",\"templateObject\":\"Case\","
			+ "\"templateEntity\":{\"name\":\"EmailTemplateEntityId\",\"caption\":\"Record for macros\",\"type\":\"Lookup\",\"referenceSchema\":\"Case\",\"source\":\"Script\",\"value\":\"[#[IsOwnerSchema:false].[IsSchema:false].[Parameter:{cb24a474-4404-497f-8cbe-d68822d59aa5}]#]\",\"valueDisplay\":\"Case\"}}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedEmail email = result.Value.Elements[0].Email;
		email.MessageSource.Should().Be("template", because: "the mode token maps to the DTO");
		email.Template.Should().Be("c8fb10f1-b79c-4b64-9d15-72f40ee7167b",
			because: "the stored template id is what re-applies through email.template");
		email.TemplateDisplay.Should().Be("Case feedback request notification",
			because: "the template's name is what a human reader needs beside the id");
		email.TemplateObject.Should().Be("Case",
			because: "the macro-source object tells the agent whether personalization is possible at all");
		email.TemplateEntity.Should().NotBeNull(because: "the macro-source binding must survive read-back");
		email.TemplateEntity.Value.Should().Contain("[Parameter:{",
			because: "the binding is a parameter meta-path the agent can map back to a processParameter");
		email.HasBody.Should().BeFalse(because: "a template element suppresses a stale body so the block re-applies");
		email.Mode.Should().Be("auto", because: "the send mode is reported identically in both message modes (AC-7)");
		email.IgnoreErrors.Should().BeTrue(because: "ignoreErrors is reported identically in both message modes (AC-7)");
	}

	[Test]
	[Description("Deserializes a Perform task's TOP-LEVEL performer block (kind, the stored role formula, the resolved role name, the show-page flag) into DescribedElement.Performer, so the team assignment survives read-back instead of being dropped by the clio DTO — the same failure class that once dropped four email fields.")]
	public void Describe_ShouldReadTopLevelPerformer_WhenServerReportsIt() {
		// Arrange — a Perform task carrying a role performer, as CrtProcessBuilder reports it
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000002\",\"name\":\"Task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\",\"userTaskName\":\"ActivityUserTask\","
			+ "\"performer\":{\"type\":\"role\",\"role\":\"[#Lookup.84f44b9a-4bc3-4cbf-a1a8-cec02c1c029c.a29a3ba5-4b0d-de11-9a51-005056c00008#]\",\"roleDisplay\":\"All employees\",\"showPage\":false}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedPerformer performer = result.Value.Elements[0].Performer;
		performer.Should().NotBeNull(
			because: "the top-level performer must be deserialized, not dropped — it is the only read-back of a "
				+ "team assignment, and a dropped member fails silently rather than loudly");
		performer.Type.Should().Be("role", because: "the performer kind maps to the DTO");
		performer.Role.Should().Contain("a29a3ba5-4b0d-de11-9a51-005056c00008",
			because: "the stored role formula is the re-appliable value create/modify accept back");
		performer.RoleDisplay.Should().Be("All employees",
			because: "roleDisplay carries the resolved role name for a human reader");
		performer.ShowPage.Should().BeFalse(
			because: "the show-execution-page flag is part of the block, and false is its designer-parity value "
				+ "for a role performer — reading it as null would lose a written value");
	}

	[Test]
	[Description("Leaves a Perform task's performer null when the server (an older CrtProcessBuilder, or an element with no assignment) reports no block, so absence stays absent instead of materializing an empty performer a caller could mistake for a configured one.")]
	public void Describe_ShouldLeavePerformerNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000003\",\"name\":\"Task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\",\"userTaskName\":\"ActivityUserTask\"}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Elements[0].Performer.Should().BeNull(
			because: "no reported block means no assignment; inventing an empty one would read as configured");
	}

	[Test]
	[Description("Deserializes ALL TWENTY members of an Approval element's approval block from the server response into the DescribedApproval DTO. This block has no clio-side default and no partial mapping to fall back on: a member the DTO does not declare, or one whose [JsonPropertyName] drifts from the server's [DataMember], is dropped SILENTLY on re-serialize — so every name is asserted individually rather than by spot check.")]
	public void Describe_ShouldReadEveryApprovalMember_WhenServerReportsThem() {
		// Arrange — every member the server's ApprovalDescriptor can report, with distinguishable values
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"Approval1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"approval\",\"userTaskName\":\"ApprovalUserTask\","
			+ "\"approval\":{\"purpose\":\"Approve the order\",\"object\":\"Order\",\"objectUId\":\"1bbf2c48-6bef-4c65-a4f9-e6f27a7dd6cc\","
			+ "\"recordId\":\"[#Lookup.1bbf2c48-6bef-4c65-a4f9-e6f27a7dd6cc.22222222-3333-4444-5555-666666666666#]\",\"recordIdDisplay\":\"Order #42\","
			+ "\"approverType\":\"user\",\"approverEmployee\":\"[#Lookup.30da1e63-2ae1-4b62-9d5b-f9e14a0ec3a1.33333333-4444-5555-6666-777777777777#]\",\"approverEmployeeDisplay\":\"Anna Best\","
			+ "\"approverRole\":\"[#Lookup.1f424900-3d1a-4ffe-badd-a76e62ed952b.44444444-5555-6666-7777-888888888888#]\",\"approverRoleDisplay\":\"All employees\","
			+ "\"allowDelegation\":true,\"notifyApprover\":true,"
			+ "\"approverEmailTemplate\":\"[#Lookup.aaaaaaaa-0000-0000-0000-00000000000a.55555555-6666-7777-8888-999999999999#]\",\"approverEmailTemplateDisplay\":\"Approval requested\","
			+ "\"notifyAuthor\":true,\"authorEmailTemplate\":\"[#Lookup.aaaaaaaa-0000-0000-0000-00000000000a.66666666-7777-8888-9999-aaaaaaaaaaaa#]\",\"authorEmailTemplateDisplay\":\"Approval result\","
			+ "\"recipient\":\"ops@example.com\",\"ignoreEmailErrors\":false,"
			+ "\"approvalSchemaUId\":\"9800f45d-7d2e-44c7-85e5-053c06c8c2d4\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedApproval approval = result.Value.Elements[0].Approval;
		approval.Should().NotBeNull(because: "the approval block must be deserialized, not dropped by the clio DTO");
		approval.Purpose.Should().Be("Approve the order", because: "purpose maps to the DTO");
		approval.Object.Should().Be("Order", because: "the resubmittable object NAME maps to the DTO");
		approval.ObjectUId.Should().Be("1bbf2c48-6bef-4c65-a4f9-e6f27a7dd6cc",
			because: "objectUId is the stored identity behind that name");
		approval.RecordId.Should().Contain("22222222-3333-4444-5555-666666666666",
			because: "the record under approval maps to the DTO as its stored macro");
		approval.RecordIdDisplay.Should().Be("Order #42",
			because: "the Display companion is what makes the macro readable, and it drops just as silently");
		approval.ApproverType.Should().Be("user", because: "the approver type token maps to the DTO");
		approval.ApproverEmployee.Should().Contain("33333333-4444-5555-6666-777777777777",
			because: "the employee behind a user/manager approver maps to the DTO");
		approval.ApproverEmployeeDisplay.Should().Be("Anna Best", because: "its Display companion maps too");
		approval.ApproverRole.Should().Contain("44444444-5555-6666-7777-888888888888",
			because: "the role behind a role approver maps to the DTO");
		approval.ApproverRoleDisplay.Should().Be("All employees", because: "its Display companion maps too");
		approval.AllowDelegation.Should().BeTrue(because: "the delegation flag maps to the DTO");
		approval.NotifyApprover.Should().BeTrue(because: "the approver-notification flag maps to the DTO");
		approval.ApproverEmailTemplate.Should().Contain("55555555-6666-7777-8888-999999999999",
			because: "that notification's template maps to the DTO");
		approval.ApproverEmailTemplateDisplay.Should().Be("Approval requested",
			because: "its Display companion maps too");
		approval.NotifyAuthor.Should().BeTrue(because: "the author-notification flag maps to the DTO");
		approval.AuthorEmailTemplate.Should().Contain("66666666-7777-8888-9999-aaaaaaaaaaaa",
			because: "the author notification's template maps to the DTO");
		approval.AuthorEmailTemplateDisplay.Should().Be("Approval result",
			because: "its Display companion maps too");
		approval.Recipient.Should().Be("ops@example.com",
			because: "the author notification's recipient is the field 'Author' cannot work out on its own");
		approval.IgnoreEmailErrors.Should().BeFalse(
			because: "the flag maps as WRITTEN — false has to survive, or it would read as 'not written'");
		approval.ApprovalSchemaUId.Should().Be("9800f45d-7d2e-44c7-85e5-053c06c8c2d4",
			because: "the derived visa schema is reported for traceability and must not be dropped either");
	}

	[Test]
	[Description("Leaves every approval member the server omits at null rather than defaulting it, so a partly reported block cannot read as a verified 'off' — the flags in particular, where false and absent mean different things on this element.")]
	public void Describe_ShouldLeaveOmittedApprovalMembersNull_WhenServerReportsAPartialBlock() {
		// Arrange — a server that reports the block with only the two fields it has written
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"Approval1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"approval\",\"userTaskName\":\"ApprovalUserTask\","
			+ "\"approval\":{\"object\":\"Order\",\"approverType\":\"manager\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedApproval approval = result.Value.Elements[0].Approval;
		approval.Should().NotBeNull(because: "a partial block is still a block");
		approval.Object.Should().Be("Order", because: "what the server DID report has to arrive");
		approval.NotifyApprover.Should().BeNull(
			because: "absent must not become false: on this element 'not written' and 'switched off' are "
				+ "different states, and only a nullable flag can tell them apart");
		approval.NotifyAuthor.Should().BeNull(because: "the same holds for the author notification");
		approval.IgnoreEmailErrors.Should().BeNull(
			because: "this one is the sharpest case — the schema default is TRUE, so a false here would assert "
				+ "the opposite of what the element actually does");
		approval.AllowDelegation.Should().BeNull(because: "the same holds for the delegation flag");
		approval.Recipient.Should().BeNull(because: "an unreported recipient is unknown, not empty");
	}

	[Test]
	[Description("Deserializes a Send email element's attachments - two rows with a numbering gap (Attachments1, Attachments3), each in the write shape with its describe-only slot, bindingLevels and issues - into DescribedEmail.Attachments, so describe hands back a list that can be edited and sent through email.attachments instead of leaving it in the extension bag.")]
	public void Describe_ShouldReadSendEmailAttachments_WhenServerReportsIt() {
		// Arrange - the shape a CrtProcessBuilder with email attachments returns
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000005\",\"name\":\"SE1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendemail\",\"userTaskName\":\"EmailTemplateUserTask\","
			+ "\"email\":{\"mode\":\"manual\",\"subject\":\"Your invoice\",\"hasBody\":true,\"body\":\"<p>x</p>\","
			+ "\"attachments\":["
			+ "{\"sourceElement\":\"GenerateInvoice\",\"sourceElementParameter\":\"ReportFiles\",\"slot\":\"Attachments1\",\"bindingLevels\":\"both\"},"
			+ "{\"processParameter\":\"Contract\",\"slot\":\"Attachments3\",\"bindingLevels\":\"itemOnly\","
			+ "\"issues\":[\"'Attachments3' attaches 'Contract' once per row of 'OF1.ObjectFiles'.\"]}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedEmail email = result.Value.Elements[0].Email;
		email.Attachments.Should().HaveCount(2, because: "both attachment rows must survive the read-back, typed");
		DescribedEmailAttachment report = email.Attachments[0];
		report.SourceElement.Should().Be("GenerateInvoice", because: "the element source is in the write shape");
		report.SourceElementParameter.Should().Be("ReportFiles", because: "the element output names the files");
		report.Slot.Should().Be("Attachments1", because: "the stored row name is reported for the reader");
		report.BindingLevels.Should().Be("both", because: "the collection and its file item are both bound");
		report.Issues.Should().BeNull(because: "a healthy row carries no issue");
		DescribedEmailAttachment contract = email.Attachments[1];
		contract.ProcessParameter.Should().Be("Contract", because: "a process-parameter source maps to its member");
		contract.Slot.Should().Be("Attachments3", because: "a numbering gap is reported as stored, not renumbered");
		contract.BindingLevels.Should().Be("itemOnly", because: "a single File binds the item level only");
		contract.Issues.Should().ContainSingle(because: "the row's run-time surprise is carried as an issue sentence");
		email.AdditionalData.Should().BeNull(
			because: "attachments is a typed member now, so it must not ALSO land in the extension bag");
	}

	[Test]
	[Description("Leaves DescribedEmail.Attachments null - not an empty list - when the server omits the member (an element with no attachment row, or a server that predates it), so the absent list serializes away and is not read back as a verified 'no attachments' that a modify would send as [] and remove everything with.")]
	public void Describe_ShouldLeaveEmailAttachmentsNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000006\",\"name\":\"SE1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendemail\",\"userTaskName\":\"EmailTemplateUserTask\","
			+ "\"email\":{\"mode\":\"auto\",\"subject\":\"No files\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		result.Value.Elements[0].Email.Attachments.Should().BeNull(
			because: "an omitted list is unknown or empty on the server's side; an empty array would invite a replace "
				+ "that removes every attachment");
	}

	[Test]
	[Description("A member clio does not type, on the email block and on an attachment entry, still reaches the output through the extension bags, so a newer CrtProcessBuilder's email fields are not discarded without a trace.")]
	public void Describe_ShouldKeepUnknownEmailMembers_InTheExtensionBag() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000007\",\"name\":\"SE1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendemail\",\"userTaskName\":\"EmailTemplateUserTask\","
			+ "\"email\":{\"mode\":\"manual\",\"futureEmailMember\":\"kept\","
			+ "\"attachments\":[{\"processParameter\":\"Docs\",\"slot\":\"Attachments1\",\"bindingLevels\":\"both\",\"futureEntryMember\":7}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedEmail email = result.Value.Elements[0].Email;
		email.AdditionalData.Should().ContainKey("futureEmailMember",
			because: "the email block's bag carries a member this clio does not declare");
		email.AdditionalData["futureEmailMember"].GetString().Should().Be("kept",
			because: "the untyped member is passed through with its value");
		email.Attachments.Should().ContainSingle(because: "the typed list is still read beside the bag")
			.Which.AdditionalData.Should().ContainKey("futureEntryMember",
				because: "an attachment entry keeps an undeclared member too");
	}

	[Test]
	[Description("Leaves the email block's hasBody unset (null) when an older server omits it, so the absent flag serializes away instead of defaulting to false and reading as a verified 'no body'.")]
	public void Describe_ShouldLeaveEmailHasBodyNull_WhenServerOmitsIt() {
		// Arrange — an older CrtProcessBuilder that reports an email block without the hasBody flag
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SendEmail1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendemail\",\"userTaskName\":\"EmailTemplateUserTask\","
			+ "\"email\":{\"mode\":\"auto\",\"subject\":\"After modify\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedEmail email = result.Value.Elements[0].Email;
		email.Should().NotBeNull(because: "the email block itself is still reported by an older server");
		email.HasBody.Should().BeNull(
			because: "an omitted hasBody stays null rather than defaulting to false, which would be indistinguishable "
				+ "from a server that reported 'this element has no custom-message body'. DEFENSIVE only: the server "
				+ "declares hasBody as a non-nullable bool introduced in the same commit as the email block, so no "
				+ "shipped build reports the block without the flag");
		email.IgnoreErrors.Should().BeNull(
			because: "ignoreErrors is genuinely optional on the server (a nullable bool there), so it is the flag that "
				+ "really does arrive absent — hasBody is modelled the same way for safety, not from a known gap");
	}

	[Test]
	[Description("Deserializes a signal start's record trigger — entity, on, and the tracked-change columns array — from the server response into the DescribedSignal DTO, so describe read-back surfaces changedColumns instead of dropping them.")]
	public void Describe_ShouldReadSignalTrackedColumns_WhenServerReportsThem() {
		// Arrange — a signalStart on Order, on:modified, restricted to the Amount + StatusId columns
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SignalStart1\",\"type\":\"ProcessSchemaStartSignalEvent\",\"buildType\":\"signalstart\","
			+ "\"signal\":{\"entity\":\"Order\",\"entitySchemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\",\"on\":\"modified\",\"changedColumns\":[\"Amount\",\"StatusId\"]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedSignal signal = result.Value.Elements[0].Signal;
		signal.Should().NotBeNull(because: "a signal start's record trigger must be surfaced, not dropped by the clio DTO");
		signal.Entity.Should().Be("Order", because: "the trigger entity round-trips");
		signal.On.Should().Be("modified", because: "the change type round-trips");
		signal.ChangedColumns.Should().BeEquivalentTo(new[] { "Amount", "StatusId" },
			because: "the tracked-change columns array must be deserialized so describe round-trips them into a build/modify");
	}

	[Test]
	[Description("Surfaces the custom signal a signal start waits for and writes it back out, so a reader can tell which signal starts the process. A record signal gains no name member.")]
	public void Describe_ShouldReadTheCustomSignalName_WhenServerReportsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"name\":\"OnRejected\",\"buildType\":\"signalstart\","
			+ "\"signal\":{\"name\":\"UsrVacationRejected\",\"entity\":null,\"on\":null}},"
			+ "{\"name\":\"OnOrder\",\"buildType\":\"signalstart\",\"signal\":{\"entity\":\"Order\",\"on\":\"added\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedSignal custom = result.Value.Elements[0].Signal;
		custom.Name.Should().Be("UsrVacationRejected", because: "the name connects this start to the element that throws it");
		System.Text.Json.JsonSerializer.Serialize(custom).Should().Contain("\"name\":\"UsrVacationRejected\"",
			because: "the caller reads the serialized graph");
		System.Text.Json.JsonSerializer.Serialize(result.Value.Elements[1].Signal).Should().NotContain("\"name\"",
			because: "a described record block is sent back as it is, and a write refuses the key");
	}

	[Test]
	[Description("Leaves the signal's changedColumns null when the server omits them (an any-change signal), so the absent field serializes away cleanly.")]
	public void Describe_ShouldLeaveSignalChangedColumnsNull_WhenServerOmitsThem() {
		// Arrange — an any-change signalStart (no changedColumns)
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SignalStart1\",\"type\":\"ProcessSchemaStartSignalEvent\",\"buildType\":\"signalstart\","
			+ "\"signal\":{\"entity\":\"Order\",\"on\":\"modified\"}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		result.Value.Elements[0].Signal.ChangedColumns.Should().BeNull(
			because: "an omitted changedColumns stays null so it serializes away (WhenWritingNull) for an any-change signal");
	}

	[Test]
	[Description("Deserializes a lookup condition's displayValue (the resolved caption) alongside its raw id value, so a lookup reads back as a human-readable caption instead of the clio DTO dropping it and leaving only a GUID.")]
	public void Describe_ShouldReadFilterConditionDisplayValue_WhenServerReportsLookupCaption() {
		// Arrange — UsrStage = <guid> with the resolved caption "Approved" carried on displayValue
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SignalStart1\",\"type\":\"ProcessSchemaStartSignalEvent\",\"buildType\":\"signalstart\","
			+ "\"filter\":{\"object\":\"UsrClioFilterTest\",\"logicalOperation\":\"and\","
			+ "\"conditions\":[{\"column\":\"UsrStage\",\"comparison\":\"equal\",\"value\":\"09cd1bea-6a0e-4972-a6ad-97be3ea83dac\",\"displayValue\":\"Approved\"}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFilterCondition condition = result.Value.Elements[0].Filter.Conditions[0];
		condition.Value.Should().Be("09cd1bea-6a0e-4972-a6ad-97be3ea83dac",
			because: "the raw lookup id round-trips as the value for an unambiguous re-build");
		condition.DisplayValue.Should().Be("Approved",
			because: "the resolved lookup caption is surfaced so the read-back is human-readable, not a bare GUID");
	}

	[Test]
	[Description("Leaves the element filter null when the server reports no filter, so it serializes away for non-filtered elements.")]
	public void Describe_ShouldLeaveFilterNull_WhenServerOmitsIt() {
		// Arrange — an element with no data source filter
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\"}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Elements[0].Filter.Should().BeNull(
			because: "an element without a filter keeps Filter null so it serializes away (WhenWritingNull)");
	}

	[Test]
	[Description("Deserializes a filter condition's macro (and its integer macroArgument) so a relative-date / system macro survives read-back instead of being dropped by the clio DTO.")]
	public void Describe_ShouldReadFilterConditionMacro_WhenServerReportsIt() {
		// Arrange — CreatedOn = Today (no argument) AND CreatedOn > NextNDays(7)
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SignalStart1\",\"type\":\"ProcessSchemaStartSignalEvent\",\"buildType\":\"signalstart\","
			+ "\"filter\":{\"object\":\"Contact\",\"logicalOperation\":\"and\",\"conditions\":["
			+ "{\"column\":\"CreatedOn\",\"comparison\":\"equal\",\"macro\":\"Today\"},"
			+ "{\"column\":\"CreatedOn\",\"comparison\":\"greater\",\"macro\":\"NextNDays\",\"macroArgument\":7}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFilter filter = result.Value.Elements[0].Filter;
		filter.Conditions[0].Macro.Should().Be("Today",
			because: "a no-argument macro must surface on read-back, not be dropped by the clio DTO");
		filter.Conditions[0].MacroArgument.Should().BeNull(because: "Today takes no argument");
		filter.Conditions[1].Macro.Should().Be("NextNDays", because: "an argument macro's name surfaces");
		filter.Conditions[1].MacroArgument.Should().Be(7,
			because: "the macro's integer argument must surface, not be dropped by the clio DTO");
	}

	[Test]
	[Description("Deserializes a filter condition's date-part (Year(CreatedOn) = 2026) so the left-hand date-part modifier survives read-back instead of being dropped by the clio DTO.")]
	public void Describe_ShouldReadFilterConditionDatePart_WhenServerReportsIt() {
		// Arrange — Year(CreatedOn) = 2026
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SignalStart1\",\"type\":\"ProcessSchemaStartSignalEvent\",\"buildType\":\"signalstart\","
			+ "\"filter\":{\"object\":\"Contact\",\"logicalOperation\":\"and\",\"conditions\":["
			+ "{\"column\":\"CreatedOn\",\"comparison\":\"equal\",\"datePart\":\"Year\",\"value\":\"2026\"}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFilter filter = result.Value.Elements[0].Filter;
		filter.Conditions[0].DatePart.Should().Be("Year",
			because: "the left-hand date-part modifier must surface on read-back, not be dropped by the clio DTO");
		filter.Conditions[0].Column.Should().Be("CreatedOn", because: "the date-part column round-trips");
		filter.Conditions[0].Value.Should().Be("2026", because: "the extracted-part integer value round-trips");
	}

	[Test]
	[Description("A parameter reference (process- or element-level) surfaces on read-back as the raw expression meta-path token, matching the server decoder, which never emits a structured processParameter/elementParameter; the reserved structured fields stay null.")]
	public void Describe_ShouldSurfaceParameterReferencesAsExpressionTokens_WhenServerReportsThem() {
		// Arrange — the real server surfaces BOTH reference kinds as an expression token: Address = a raw [#..#]
		// token, Account = an element-parameter meta-path token (never a structured elementParameter object).
		const string elementRefToken =
			"[IsOwnerSchema:false].[IsSchema:false].[Element:{02f3221a-1111-2222-3333-444444444444}].[Parameter:{4d2571e8-5555-6666-7777-888888888888}]";
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"read1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"filter\":{\"object\":\"Contact\",\"logicalOperation\":\"and\",\"conditions\":["
			+ "{\"column\":\"Address\",\"comparison\":\"equal\",\"expression\":\"[#Custom.Token#]\"},"
			+ "{\"column\":\"Account\",\"comparison\":\"equal\",\"expression\":\"" + elementRefToken + "\"}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFilter filter = result.Value.Elements[0].Filter;
		filter.Conditions[0].Expression.Should().Be("[#Custom.Token#]",
			because: "a raw expression token must surface on read-back, not be dropped by the clio DTO");
		filter.Conditions[1].Expression.Should().Be(elementRefToken,
			because: "an element-parameter reference is surfaced as the raw meta-path expression token, exactly as the server decoder emits it");
		filter.Conditions[1].ElementParameter.Should().BeNull(
			because: "the current server never emits a structured elementParameter — the reference lives in expression, so the reserved field stays null");
		filter.Conditions[1].ProcessParameter.Should().BeNull(
			because: "the current server never emits a structured processParameter either — references are expression tokens only");
	}

	[Test]
	[Description("Forward-compat only: the reserved elementParameter DTO field still deserializes a structured reference if a future server emits one; documents that the field binds, NOT that the current server produces this shape (it surfaces references as expression tokens).")]
	public void Describe_ShouldBindStructuredElementParameter_AsReservedForwardCompatShape() {
		// Arrange — a synthetic response in a shape the CURRENT server does NOT emit (real references come back as
		// expression tokens); this pins only that the reserved DTO field would bind a future structured ref.
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"read1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"filter\":{\"object\":\"Contact\",\"logicalOperation\":\"and\",\"conditions\":["
			+ "{\"column\":\"Account\",\"comparison\":\"equal\",\"elementParameter\":{\"elementName\":\"task1\",\"parameter\":\"Account\"}}]}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedFilterCondition condition = result.Value.Elements[0].Filter.Conditions[0];
		condition.ElementParameter.Should().NotBeNull(
			because: "the reserved elementParameter field must still deserialize a structured ref for forward-compat, even though the current server does not emit this shape");
		condition.ElementParameter.ElementName.Should().Be("task1",
			because: "the structured reference's element name binds when present");
		condition.ElementParameter.Parameter.Should().Be("Account",
			because: "the structured reference's parameter name binds when present");
	}

	[Test]
	[Description("Posts the uid (not the name) when the identity is a uid.")]
	public void Describe_ShouldPostWrappedUid_WhenIdentityIsUid() {
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\"}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		describer.Describe(new ProcessIdentity(null, "5c58c4c4-134b-4744-9c67-96d9c69c9d55", null), null);

		client.Received(1).ExecutePostRequest(DescribeUrl,
			Arg.Is<string>(body => Wrapped(body)["uid"].GetValue<string>() == "5c58c4c4-134b-4744-9c67-96d9c69c9d55"),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Returns an error (not a throw) carrying the server's message when the result reports success=false.")]
	public void Describe_ShouldReturnError_WhenSuccessFalse() {
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":false,\"errorMessage\":\"Process 'UsrProc' was not found.\"}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		result.IsError.Should().BeTrue(because: "a server-reported failure becomes an ErrorOr error");
		result.FirstError.Description.Should().Contain("was not found",
			because: "the server message is surfaced to the caller");
	}

	[Test]
	[Description("Returns an error when the server response body is empty.")]
	public void Describe_ShouldReturnError_WhenResponseEmpty() {
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(""));

		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		result.IsError.Should().BeTrue(because: "an empty server response is a failure, not a graph");
	}

	[Test]
	[Description("Returns an error (without calling the server) when no identity is provided.")]
	public void Describe_ShouldReturnError_WhenNoIdentity() {
		IApplicationClient client = ClientReturning("{}");
		ServerProcessDescriber describer = CreateDescriber(client);

		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity(null, null, null), null);

		result.IsError.Should().BeTrue(because: "a describe needs a code, uid, or caption");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
	}

	[Test]
	[Description("Deserializes an element's connections[] entry in full — column, registration state, raw macro and the decoded source — plus the element-level deprecated and writesConnectionsAtRuntime facts, because a member clio's DTO does not declare is dropped SILENTLY and the tool description promises all of them.")]
	public void Describe_ShouldReadConnectionsAndCapabilityFacts_WhenServerReportsThem() {
		// Arrange — one fixed-record connection on a registered column, and both element-level facts
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\","
			+ "\"connections\":[{\"column\":\"Account\",\"registered\":true,\"source\":\"Script\","
			+ "\"value\":\"[#Lookup.c449d832-a4cc-4b01-b9d5-8a12c42a9f89.e308b781-3c5b-4ecb-89ef-5c1ed4da488e#]\","
			+ "\"recordId\":\"e308b781-3c5b-4ecb-89ef-5c1ed4da488e\",\"referenceSchema\":\"Account\"}],"
			+ "\"deprecated\":false,\"writesConnectionsAtRuntime\":true}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedElement element = result.Value.Elements[0];
		element.Connections.Should().HaveCount(1,
			because: "an undeclared collection member deserializes to null, which is how four promised fields were "
				+ "dropped in silence once already");
		DescribedConnection connection = element.Connections[0];
		connection.Column.Should().Be("Account", because: "the column names the connection and is its identity");
		connection.Registered.Should().BeTrue(
			because: "registration is what tells a caller whether the connection is a full citizen or a half one");
		connection.RecordId.Should().Be("e308b781-3c5b-4ecb-89ef-5c1ed4da488e",
			because: "the decoded source is what makes the read-back re-appliable without translating a metapath");
		connection.ReferenceSchema.Should().Be("Account", because: "the entity travels as a NAME the write side takes");
		connection.Value.Should().StartWith("[#Lookup.",
			because: "the raw persisted macro travels alongside the decoded form, which is the forward-compatibility guarantee");
		element.WritesConnectionsAtRuntime.Should().BeTrue(
			because: "this is the verdict a caller is told to read before trusting a binding, so it must reach them");
		element.Deprecated.Should().BeFalse(because: "the retirement fact is reported per element and must not be dropped");
	}

	[Test]
	[Description("Leaves connections/deprecated/writesConnectionsAtRuntime null when an older CrtProcessBuilder omits them, so a stale package degrades to 'not established' rather than to a wrong answer.")]
	public void Describe_ShouldLeaveConnectionsAndCapabilityFactsNull_WhenServerOmitsThem() {
		// Arrange — the pre-connections server shape
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"usertask\"}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		DescribedElement element = result.Value.Elements[0];
		element.Connections.Should().BeNull(because: "absent is not empty: nothing was reported, so nothing is claimed");
		element.WritesConnectionsAtRuntime.Should().BeNull(
			because: "null means NOT ESTABLISHED, which is exactly what an older package can say about it");
		element.Deprecated.Should().BeNull(because: "same reason — an omitted fact must not read as false");
	}

	[Test]
	[Description("A field a NEWER server reports that this build does not declare — at the graph root, on an element and inside the email block — survives the clio DTO round trip through [JsonExtensionData] under the command's own serializer options, so clio does not structurally lag the server by a release.")]
	public void Describe_ShouldPreserveUnknownServerFields_WhenReserializingTheGraph() {
		// Arrange — a root fact, an element block and an email-block field the DTOs do not declare. Without an
		// overflow bag each is dropped without a trace, the silent-loss failure the connections DTO calls out.
		// The email case is the one that matters most: that block is where the next email feature lands.
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\",\"futureRootFact\":\"kept\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"task1\",\"type\":\"ProcessSchemaUserTask\",\"buildType\":\"sendemail\","
			+ "\"email\":{\"mode\":\"auto\",\"futureEmailFact\":\"kept\"},"
			+ "\"futureBlock\":{\"setting\":42}}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act — re-serialize with the command's OWN options object, not a copy of it. A hand copy made this
		// assertion insensitive to the thing it names: deleting DefaultIgnoreCondition from
		// DescribeProcessCommand left this test green while the caller started receiving explicit nulls.
		JsonSerializerOptions commandOutputOptions = DescribeProcessCommand.OutputOptions;
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, commandOutputOptions);

		// Assert
		result.IsError.Should().BeFalse(because: "an undeclared member must not fail the read");
		result.Value.AdditionalData.Should().ContainKey("futureRootFact",
			because: "the root overflow bag is what keeps an undeclared server field addressable at all");
		result.Value.Elements[0].AdditionalData.Should().ContainKey("futureBlock",
			because: "an element-level block needs the same protection — that is where a new email/signal-shaped "
				+ "feature lands first");
		result.Value.Elements[0].Email.AdditionalData.Should().ContainKey("futureEmailFact",
			because: "the email block is the feature under active development, so a field a newer server adds there "
				+ "(a template selection, a body format) must not be the one thing that still vanishes");

		// Re-parse rather than string-match: under WriteIndented the exact spacing is a formatting detail, and
		// asserting on it would make this test pass or fail for the wrong reason.
		JsonNode output = JsonNode.Parse(reserialized);
		output["futureRootFact"]!.GetValue<string>().Should().Be("kept",
			because: "capturing it is only half the fix: the describe output is what the caller reads, so the "
				+ "field has to come back out on re-serialization");
		output["elements"]![0]!["futureBlock"]!["setting"]!.GetValue<int>().Should().Be(42,
			because: "the element block must survive verbatim, nesting included, not be flattened or stringified");
		output["elements"]![0]!["email"]!["futureEmailFact"]!.GetValue<string>().Should().Be("kept",
			because: "the email block's unknown field has to reach the output too, not just the in-memory bag");
	}

	[Test]
	[Description("A conditional flow's condition survives deserialization AND the re-serialize the caller actually reads. DescribedFlow has no [JsonExtensionData] overflow bag, so a server field with no property here is dropped silently - the field is mandatory, not polish.")]
	public void Describe_ShouldRoundTripAConditionalFlowCondition() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"task1\",\"target\":\"end1\",\"kind\":\"conditional\","
			+ "\"condition\":\"[#Amount#] > 100\"}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		// The command's OWN options object. Built by hand this assertion was insensitive to the setting it
		// names: removing DefaultIgnoreCondition from DescribeProcessCommand left it green while every plain
		// flow began shipping an explicit "condition": null to the caller.
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].Kind.Should().Be("conditional",
			because: "the flow kind tells a caller a branch from a plain connection");
		result.Value.Flows[0].Condition.Should().Be("[#Amount#] > 100",
			because: "the condition text is the ticket's read-back criterion and must be deserialized verbatim");
		JsonNode output = JsonNode.Parse(reserialized);
		output["flows"]![0]!["condition"]!.GetValue<string>().Should().Be("[#Amount#] > 100",
			because: "deserializing is only half of it - DescribedFlow has no extension-data bag, so without the "
				+ "property the field would vanish on the way OUT, which is what the caller actually reads");
	}

	[Test]
	[Description("A plain sequence flow reports no condition, and the absent value is omitted from the output rather than emitted as an explicit null the caller has to interpret.")]
	public void Describe_ShouldOmitConditionOnAPlainSequenceFlow() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[],"
			+ "\"flows\":[{\"source\":\"s\",\"target\":\"e\",\"kind\":\"sequence\","
			+ "\"condition\":null}],"
			+ "\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		// The command's OWN options object, not a copy: built by hand this assertion was insensitive to the
		// very setting it names - deleting DefaultIgnoreCondition from DescribeProcessCommand left it green
		// while every plain flow began shipping an explicit "condition": null to the caller.
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Flows[0].Condition.Should().BeNull(
			because: "the server maps its stored literal \"null\" to a real null (ProcessDescriber.ReadFlowCondition) "
				+ "but does NOT omit the key: DescribeProcessFlow.Condition carries [DataMember(Name = "
				+ "\"condition\")] with no EmitDefaultValue = false, so the wire carries an explicit "
				+ "\"condition\": null - which is what this payload now sends, rather than the absent key an "
				+ "earlier version of it guessed at");
		JsonNode.Parse(reserialized)["flows"]![0]!.AsObject().ContainsKey("condition").Should().BeFalse(
			because: "an absent condition is omitted under WhenWritingNull, so a caller never has to tell a null "
				+ "condition from a missing one");
	}

	// The describer wraps the identity under a "request" property (ProcessDesignService BodyStyle=Wrapped).
	private static JsonNode Wrapped(string body) => JsonNode.Parse(body)["request"];
	[Test]
	[Description("Describes an unversioned process as version 0, active, with a one-member root family and no warning.")]
	public void Describe_ShouldReportVersionZeroAndRootOnlyFamily_WhenProcessHasNoVersions() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts {
			Version = 0,
			IsActiveVersion = true,
			ActiveVersionSchemaUId = RootUId,
			ActiveVersionName = "UsrProc",
			VersionRootSchemaUId = RootUId,
			Versions = [Member(RootUId, "UsrProc", 0, isActive: true, isRoot: true)],
			ActiveVersionSource = "process-library-view"
		});
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(RootUId)), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Version.Should().Be(0,
			because: "a process with no versions is version 0 — a fact the caller can act on, not an absence");
		result.Value.IsActiveVersion.Should().BeTrue(
			because: "the only member of a family is the version the runtime executes");
		result.Value.Versions.Should().ContainSingle(v => v.IsRoot,
			because: "the family of an unversioned process is its root alone");
		result.Value.VersionReadWarning.Should().BeNull(
			because: "nothing failed, and the warning is what distinguishes this from an unestablished read");
		result.Value.VersionsTruncatedAt.Should().BeNull(because: "a one-member family was not cut");
		result.Value.VersionRootSchemaUId.Should().Be(RootUId,
			because: "an unversioned process is its own family root, which is the identity a version would hang off");
		result.Value.ActiveVersionSource.Should().Be("process-library-view",
			because: "even the trivial answer says which authority produced it, since the runtime consults another");
	}

	[Test]
	[Description("Reports the described family root as inactive and names the version the runtime actually runs.")]
	public void Describe_ShouldNameTheActiveVersion_WhenDescribingTheFamilyRoot() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts {
			Version = 0,
			IsActiveVersion = false,
			ActiveVersionSchemaUId = ChildUId,
			ActiveVersionName = "InvoiceVisaProcessInvoice1",
			VersionRootSchemaUId = RootUId,
			Versions = [
				Member(RootUId, "InvoiceVisaProcess", 0, isActive: false, isRoot: true),
				Member(ChildUId, "InvoiceVisaProcessInvoice1", 1, isActive: true, isRoot: false)
			],
			ActiveVersionSource = "process-library-view"
		});
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(RootUId)), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(
			new ProcessIdentity("InvoiceVisaProcess", null, null), null);

		// Assert
		result.Value.IsActiveVersion.Should().BeFalse(
			because: "resolving a versioned process by name returns the root, which is not what runs");
		result.Value.ActiveVersionName.Should().Be("InvoiceVisaProcessInvoice1",
			because: "the caller needs the name of the running version to re-describe it without a second lookup");
		result.Value.ActiveVersionSchemaUId.Should().Be(ChildUId,
			because: "the version's UId identifies it unambiguously, unlike the caption the family shares");
		// The PROJECTION, which is the only place these two reach a caller. The reader fixture proves they
		// are established and the command fixture hand-builds them already set, so deleting either
		// assignment in ToDescribedVersion leaves both of those green - and a fact the read established
		// never reaching the answer is the defect D2 was.
		result.Value.Versions.Should().OnlyContain(version => version.PackageUId == PackageUId,
			because: "the package identity the reader established has to survive the projection");
		result.Value.Versions.Should().OnlyContain(version => version.PackageName == PackageName,
			because: "the NAME is what a person asking which package a version lives in reads; manual "
				+ "testing on ENG-94374 got the raw UId because nothing carried it this far");
		result.Value.ActiveVersionSource.Should().Be("process-library-view",
			because: "the output states which authority ranked the family, since the runtime consults another");
		reader.Received(1).Read(RootUId);
		reader.DidNotReceive().Read("InvoiceVisaProcess");
	}

	[Test]
	[Description("Reports the described version as the active one when a family's active version is addressed by its UId.")]
	public void Describe_ShouldReportActiveVersion_WhenDescribingItByUId() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts {
			Version = 1,
			IsActiveVersion = true,
			ActiveVersionSchemaUId = ChildUId,
			ActiveVersionName = "InvoiceVisaProcessInvoice1",
			VersionRootSchemaUId = RootUId,
			Versions = [
				Member(RootUId, "InvoiceVisaProcess", 0, isActive: false, isRoot: true),
				Member(ChildUId, "InvoiceVisaProcessInvoice1", 1, isActive: true, isRoot: false)
			],
			ActiveVersionSource = "process-library-view"
		});
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(ChildUId)), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity(null, ChildUId, null), null);

		// Assert
		result.Value.IsActiveVersion.Should().BeTrue(
			because: "addressing a version by its own UId reads that version, and this one is the family's active member");
		result.Value.Version.Should().Be(1,
			because: "the version read must describe the addressed schema, not the family root it descends from");
		result.Value.VersionRootSchemaUId.Should().Be(RootUId,
			because: "a version still reports its family root, which is how a caller reaches the rest of the family");
		reader.Received(1).Read(ChildUId);
	}

	[Test]
	[Description("Returns the graph with the warning alone when the version read failed, establishing no version values.")]
	public void Describe_ShouldReturnGraphWithWarningOnly_WhenTheVersionReadFailed() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts {
			Warning = "reading the process library failed: simulated transport failure, so the version facts were not established"
		});
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(RootUId)), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(
			because: "a failed version read must never turn a successful describe into an error");
		result.Value.Name.Should().Be("UsrProc", because: "the graph the caller asked for is still returned");
		result.Value.VersionReadWarning.Should().Contain("simulated transport failure",
			because: "the caller is told why the facts are absent, not merely that they are");
		result.Value.Version.Should().BeNull(because: "a failed read establishes nothing — least of all version 0");
		result.Value.IsActiveVersion.Should().BeNull(
			because: "reporting an unknown flag as false would name the wrong schema as the one that runs");
		result.Value.Versions.Should().BeNull(
			because: "an empty list would read as 'checked, no versions', which is a different claim");
	}

	[Test]
	[Description("Discards a server-supplied version value when the version read failed: the process library is the authority (ADR choice 5).")]
	public void Describe_ShouldDiscardServerVersionValues_WhenTheVersionReadFailed() {
		// Arrange — a newer CrtProcessBuilder already reporting version fields; the wire result binds them to
		// the same properties the overlay owns, so an unassigned failure path would leave them standing.
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts { Warning = "not established" });
		ServerProcessDescriber describer = CreateDescriber(
			ClientReturning(GraphResponse(RootUId, ",\"version\":7,\"isActiveVersion\":true")), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Version.Should().BeNull(
			because: "a version the process library did not confirm may not be published beside a warning saying nothing was established");
		result.Value.IsActiveVersion.Should().BeNull(
			because: "the same applies to the flag that decides whether the caller trusts this graph");
	}

	[Test]
	[Description("Reports where the published family list was cut when the reader truncated a long family.")]
	public void Describe_ShouldReportWhereTheFamilyWasCut_WhenTheReaderTruncatedIt() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts {
			Version = 0,
			IsActiveVersion = false,
			VersionRootSchemaUId = RootUId,
			Versions = Enumerable.Range(0, 50)
				.Select(i => Member(RootUId, $"UsrProc{i}", i, isActive: false, isRoot: i == 0))
				.ToList(),
			FamilyTruncated = true
		});
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(RootUId)), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.VersionsTruncatedAt.Should().Be(50,
			because: "a partial list must say so, and it says so with the length it actually published");
		result.Value.Versions.Should().HaveCount(result.Value.VersionsTruncatedAt.Value,
			because: "the reported cut point can never disagree with the list it describes");
	}

	[Test]
	[Description("Leaves the unparsable-response failure exactly as it was and attempts no version read.")]
	public void Describe_ShouldFailUnchangedAndSkipTheVersionRead_WhenTheResponseCannotBeParsed() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts { Version = 3 });
		ServerProcessDescriber describer = CreateDescriber(ClientReturning("not json at all"), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeTrue(because: "an unparsable response was and remains a describe failure");
		result.FirstError.Description.Should().StartWith("could not parse server response",
			because: "the existing error text is a contract callers and tests already match on");
		reader.DidNotReceive().Read(Arg.Any<string>());
	}

	[Test]
	[Description("Describing by caption resolves a version family to the active version and asks the server for THAT schema name.")]
	public void Describe_ShouldPostTheActiveVersionName_WhenTheCaptionMatchesAVersionFamily() {
		// Arrange — one process, three schemas: a caption belongs to the whole family.
		IApplicationClient client = ClientReturning(GraphResponse(ChildUId));
		ServerProcessDescriber describer = CreateDescriber(client, dataProvider: CaptionCandidates(
			("InvoiceVisaProcess", "Invoice approval", false, RootUId),
			("InvoiceVisaProcessInvoice1", "Invoice approval", true, RootUId),
			("InvoiceVisaProcessInvoice2", "Invoice approval", false, RootUId)));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(
			new ProcessIdentity(null, null, "Invoice approval"), null);

		// Assert
		result.IsError.Should().BeFalse(
			because: "a caption matching one family is resolvable — exactly one of its members runs");
		client.Received(1).ExecutePostRequest(DescribeUrl,
			Arg.Is<string>(body => Wrapped(body)["name"].GetValue<string>() == "InvoiceVisaProcessInvoice1"),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Describing by a caption two different processes share is refused with the candidate codes instead of answering for one of them.")]
	public void Describe_ShouldRefuseWithCandidates_WhenTwoProcessesShareTheCaption() {
		// Arrange
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		ServerProcessDescriber describer = CreateDescriber(client, dataProvider: CaptionCandidates(
			("UsrProcess_first", "Business process 1", true, RootUId),
			("UsrProcess_second", "Business process 1", true, OtherFamilyUId)));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(
			new ProcessIdentity(null, null, "Business process 1"), null);

		// Assert
		result.IsError.Should().BeTrue(
			because: "two processes that each run are genuinely ambiguous, and picking one silently is the defect this replaces");
		result.FirstError.Description.Should().Contain("UsrProcess_second",
			because: "the caller resolves the ambiguity by code, so every candidate is named");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
	}

	[Test]
	[Description("A caption that matches nothing keeps the not-found message describe has always returned.")]
	public void Describe_ShouldKeepTheNotFoundMessage_WhenNoProcessHasTheCaption() {
		// Arrange
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(RootUId)),
			dataProvider: CaptionCandidates());

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(
			new ProcessIdentity(null, null, "Nothing has this caption"), null);

		// Assert
		result.IsError.Should().BeTrue(because: "an unresolvable caption is still a failure");
		result.FirstError.Description.Should().Be("process not found (caption 'Nothing has this caption')",
			because: "routing through the shared resolver must not restate an error message callers already match on");
	}

	[Test]
	[Description("The caption arm hands the reader the row it already fetched instead of a UId string, so the identity lookup is not paid twice on the identity this feature exists to fix and the one agents are steered toward.")]
	public void Describe_ShouldReuseTheResolvedRow_WhenTheCaptionResolvedTheDescribedSchema() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts {
			Version = 1,
			IsActiveVersion = true,
			ActiveVersionSchemaUId = ChildUId,
			ActiveVersionName = "InvoiceVisaProcessInvoice1",
			VersionRootSchemaUId = RootUId,
			ActiveVersionSource = "process-library-view"
		});
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(ChildUId)), reader,
			CaptionCandidateWithUId(ChildUId, "InvoiceVisaProcessInvoice1", "Invoice approval", true, RootUId));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(
			new ProcessIdentity(null, null, "Invoice approval"), null);

		// Assert
		result.Value.IsActiveVersion.Should().BeTrue(
			because: "reusing the row must not change the facts the caller is given");
		reader.Received(1).Read(Arg.Is<VwProcessLib>(row => row.UId == Guid.Parse(ChildUId)));
		reader.DidNotReceive().Read(Arg.Any<string>());
	}

	[Test]
	[Description("The resolved row is reused only for the schema it identifies: describe is asked by NAME, so a server that answered for a different schema than the caption resolved to must not have the old row's version facts reported against it.")]
	public void Describe_ShouldReReadByUId_WhenTheServerDescribedADifferentSchema() {
		// Arrange — the caption resolved ChildUId, the server answered about RootUId.
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts { Version = 0 });
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(RootUId)), reader,
			CaptionCandidateWithUId(ChildUId, "InvoiceVisaProcessInvoice1", "Invoice approval", true, RootUId));

		// Act
		describer.Describe(new ProcessIdentity(null, null, "Invoice approval"), null);

		// Assert
		reader.Received(1).Read(RootUId);
		reader.DidNotReceive().Read(Arg.Any<VwProcessLib>());
	}

	[Test]
	[Description("A read-back caller that consumes elements[] alone can opt out of the version overlay, and then no DataService read happens at all — on a write path those two round-trips were paid and the facts discarded.")]
	public void Describe_ShouldSkipTheVersionRead_WhenTheCallerDidNotAskForTheFacts() {
		// Arrange
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts { Version = 7 });
		ServerProcessDescriber describer = CreateDescriber(ClientReturning(GraphResponse(RootUId)), reader);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null),
			null, includeVersionFacts: false);

		// Assert
		result.IsError.Should().BeFalse(because: "the graph is still the answer the caller asked for");
		reader.DidNotReceive().Read(Arg.Any<string>());
		reader.DidNotReceive().Read(Arg.Any<VwProcessLib>());
		result.Value.Version.Should().BeNull(
			because: "every version member is still ASSIGNED on this path, so a newer server that already "
				+ "reports a version key cannot leave one standing that clio never established");
		result.Value.VersionReadWarning.Should().Contain("not requested",
			because: "an absent value with no warning is the one combination the contract forbids, and the "
				+ "reason it is absent here is that nobody asked");
	}

	[Test]
	[Description("A caption matching more candidates than can be ranked is refused rather than ranked out of a silently partial set. The family read on this same view is capped for the stated response-size and latency reason, and this read carries the same risk on the same deadline-bounded surface.")]
	public void Describe_ShouldRefuse_WhenTheCaptionMatchesMoreCandidatesThanCanBeRanked() {
		// Arrange — one more than the cap, which is what the fetch takes so an overflow is detectable.
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		(string, string, bool?, string)[] candidates = Enumerable.Range(0, ProcessVersionLibReader.FamilyCap + 1)
			.Select(i => ($"UsrProcess_{i}", "Crowded caption", (bool?)(i == 0), RootUId))
			.ToArray();
		ServerProcessDescriber describer = CreateDescriber(client,
			dataProvider: CaptionCandidates(candidates));

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(
			new ProcessIdentity(null, null, "Crowded caption"), null);

		// Assert
		result.IsError.Should().BeTrue(
			because: "above the cap the resolver cannot prove the candidates are one family, so answering "
				+ "would be a guess and truncating would be a silent one");
		result.FirstError.Description.Should().Contain("more candidates than can be ranked",
			because: "the refusal has to say it ran out of room rather than that the caption is ambiguous");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
	}

	[Test]
	[Description("A caption query that throws yields a ResolveId failure carrying the exception message. ResolveCaption replaced a catch (Exception) with the shared narrower ladder, and nothing exercised its failure arm in either direction.")]
	public void Describe_ShouldFailWithTheMessage_WhenTheCaptionQueryThrows() {
		// Arrange
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		IDataProvider provider = Substitute.For<IDataProvider>();
		provider.GetItems(null).ThrowsForAnyArgs(new WebException("simulated caption transport failure"));
		ServerProcessDescriber describer = CreateDescriber(client, dataProvider: provider);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(
			new ProcessIdentity(null, null, "Invoice approval"), null);

		// Assert
		result.IsError.Should().BeTrue(
			because: "the caption could not be resolved, so there is no schema to describe");
		result.FirstError.Code.Should().Be("ResolveId",
			because: "the caption arm keeps its own error vocabulary rather than leaking the reader's");
		result.FirstError.Description.Should().Contain("simulated caption transport failure",
			because: "an escaped exception inside the MCP server is what the shared ladder exists to prevent, "
				+ "and the caller still has to learn why the caption did not resolve");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
	}

	[Test]
	[Category("Unit")]
	[Description("Story 9 AC-05: the multiInstanceOptions block deserializes into a TYPED member, every field by name. A member the DTO does not declare, or a JsonPropertyName that drifted from the server's DataMember, is dropped silently on re-serialize - so each name is asserted individually.")]
	public void Describe_ShouldReadTheMultiInstanceOptionsBlock_WhenServerReportsIt() {
		// Arrange - a multi-instance element the way CrtProcessBuilder writes it
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":true,\"inSync\":false,"
			+ "\"multiInstanceOptions\":{\"enabled\":true,\"executionMode\":\"Parallel\","
			+ "\"ignoreErrors\":true,\"inputCollection\":\"InputRecordCollection\","
			+ "\"outputCollection\":\"OutputRecordCollection\","
			+ "\"completedIterationsCount\":\"CompletedIterationsCount\","
			+ "\"terminatedIterationsCount\":\"TerminatedIterationsCount\","
			+ "\"totalIterationsCount\":\"TotalIterationsCount\"}},"
			+ "\"parameters\":[]}],\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedMultiInstanceOptions options = result.Value.Elements[0].SubProcess.MultiInstanceOptions;
		options.Should().NotBeNull(
			because: "a null here is the silent-drop signature - the describe output is re-serialized from this "
				+ "model, so a block the model does not declare reaches nobody");
		options.Enabled.Should().BeTrue(because: "the read has to feed straight back into the write side's enabled");
		options.ExecutionMode.Should().Be("Parallel",
			because: "the mode is carried as the STRING the write side accepts, so a described block re-applies "
				+ "without translation - the write side refuses the stored number");
		options.IgnoreErrors.Should().BeTrue(because: "the other mode field round-trips too");
		options.InputCollection.Should().Be("InputRecordCollection",
			because: "the input collection is the one a caller maps into, so its name is the load-bearing role");
		options.OutputCollection.Should().Be("OutputRecordCollection",
			because: "the output collection is where one item per completed iteration is written back");
		options.CompletedIterationsCount.Should().Be("CompletedIterationsCount",
			because: "each counter is a parameter a caller can read a value out of after a run");
		options.TerminatedIterationsCount.Should().Be("TerminatedIterationsCount",
			because: "all three counters are reported, not just the first");
		options.TotalIterationsCount.Should().Be("TotalIterationsCount",
			because: "all three counters are reported, not just the first");
	}

	[Test]
	[Category("Unit")]
	[Description("calleeInSync deserializes as a typed nullable bool, and it is the field to read on a multi-instance element - inSync there carries no information in either direction and answers nothing.")]
	public void Describe_ShouldReadCalleeInSync_WhenServerReportsIt() {
		// Arrange - a multi-instance element whose callee has drifted
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":true,\"inSync\":false,"
			+ "\"multiInstanceOptions\":{\"enabled\":true,\"calleeInSync\":false}},"
			+ "\"parameters\":[]}],\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		DescribedSubProcess block = result.Value.Elements[0].SubProcess;
		block.MultiInstanceOptions.CalleeInSync.Should().BeFalse(
			because: "a re-synchronization is owed, and on a multi-instance element this is the only field that "
				+ "can say so - the run time binds per-item values BY NAME and delivers nothing for a name the "
				+ "element does not carry, with no exception and no log line");
		block.InSync.Should().BeFalse(
			because: "inSync keeps its old meaning - it compares against the element ROOT parameters, which here "
				+ "are the five service ones, so it carries no information: false whenever the callee declares "
				+ "anything, and vacuously TRUE when it declares nothing, since the test is an All over the "
				+ "callee's parameters. Redefining it would have changed a shipped field silently; the two "
				+ "coexist instead");
	}

	[Test]
	[Category("Unit")]
	[Description("calleeInSync stays null when an older CrtProcessBuilder omits it, which is indistinguishable from a callee that could not be read - and both mean do not act on it.")]
	public void Describe_ShouldLeaveCalleeInSyncNull_WhenServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":true,"
			+ "\"multiInstanceOptions\":{\"enabled\":true}},"
			+ "\"parameters\":[]}],\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.Value.Elements[0].SubProcess.MultiInstanceOptions.CalleeInSync.Should().BeNull(
			because: "a nullable bool is what lets absence stay absent - a non-nullable one would deserialize to "
				+ "false and tell every caller on an older package that a re-synchronization is owed");
	}

	[Test]
	[Category("Unit")]
	[Description("Story 9 AC-05: the block survives RE-SERIALIZATION under the describe command's own options, which is what the caller actually receives. An inbound-only assertion cannot see a JsonPropertyName that drifted from the server's DataMember, because the same wrong name reads and writes consistently.")]
	public void Describe_ShouldReserializeTheMultiInstanceOptionsBlock_UnderTheCommandsOwnOptions() {
		// Arrange - the same payload plus an undeclared field, so the overflow bag is exercised too
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":true,"
			+ "\"multiInstanceOptions\":{\"enabled\":true,\"executionMode\":\"Sequential\","
			+ "\"ignoreErrors\":false,\"inputCollection\":\"InputRecordCollection\","
			+ "\"calleeInSync\":false,\"futureMultiInstanceFact\":\"kept\"}},"
			+ "\"parameters\":[]}],\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act - the command's OWN options object, not a copy
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		JsonNode output = JsonNode.Parse(reserialized);
		JsonNode block = output["elements"]![0]!["subProcess"]!["multiInstanceOptions"]!;
		block["enabled"]!.GetValue<bool>().Should().BeTrue(
			because: "the wire name is what the caller reads and what they pass back; a JsonPropertyName that "
				+ "drifted reads and writes consistently, so only the outbound side can catch it");
		block["executionMode"]!.GetValue<string>().Should().Be("Sequential",
			because: "the EFFECTIVE mode reaches the caller even at its default - the server reports it because "
				+ "the stored metadata suppresses it, and a caller cannot act on absent");
		block["ignoreErrors"]!.GetValue<bool>().Should().BeFalse(
			because: "the same holds for the other suppressed default");
		block["inputCollection"]!.GetValue<string>().Should().Be("InputRecordCollection",
			because: "the role a caller maps into has to reach them");
		block.AsObject().ContainsKey("calleeInSync").Should().BeTrue(
			because: "calleeInSync is the one field that says a multi-instance element owes a re-synchronization, "
				+ "and only the OUTBOUND side can see its wire name drift: the inbound read binds "
				+ "case-insensitively, so with the JsonPropertyName deleted it still deserializes - and then "
				+ "re-serializes as 'CalleeInSync', which no caller looks for");
		block["calleeInSync"]!.GetValue<bool>().Should().BeFalse(
			because: "false is the actionable value - a re-synchronization is owed - and it must reach the caller "
				+ "as false, not be dropped as a default");
		block["futureMultiInstanceFact"]!.GetValue<string>().Should().Be("kept",
			because: "this block carries the overflow bag every server-built block here carries, and capturing an "
				+ "undeclared field is only half of it - it has to come back out");
	}

	[Test]
	[Category("Unit")]
	[Description("Story 9 AC-06: a role the server omits serializes AWAY rather than reaching the caller as an explicit null - a test pins which of the two an agent sees, because the two read very differently.")]
	public void Describe_ShouldOmitAnAbsentRole_RatherThanEmitNull() {
		// Arrange - a malformed element: the server resolved no name for two of the roles
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":true,"
			+ "\"multiInstanceOptions\":{\"enabled\":true,\"executionMode\":\"Sequential\","
			+ "\"ignoreErrors\":false,\"inputCollection\":\"InputRecordCollection\"}},"
			+ "\"parameters\":[]}],\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		JsonNode block = JsonNode.Parse(reserialized)["elements"]![0]!["subProcess"]!["multiInstanceOptions"]!;
		block.AsObject().ContainsKey("outputCollection").Should().BeFalse(
			because: "the command's serializer suppresses nulls, so an unresolved role is ABSENT rather than "
				+ "explicitly null - an agent reading the output sees no key at all, and that is what this pins");
		block.AsObject().ContainsKey("totalIterationsCount").Should().BeFalse(
			because: "the same holds for every role, not only the first one that happened to be missing");
		block["inputCollection"]!.GetValue<string>().Should().Be("InputRecordCollection",
			because: "the roles that DID resolve still reach the caller - one missing role must not take the "
				+ "block with it, which is the whole reason describe reports a malformed element rather than "
				+ "refusing it");
	}

	[Test]
	[Category("Unit")]
	[Description("An older CrtProcessBuilder that reports no multiInstanceOptions block leaves the member null, so it serializes away cleanly rather than surfacing an empty object that would read as 'it iterates, with nothing configured'.")]
	public void Describe_ShouldLeaveTheMultiInstanceOptionsNull_WhenServerOmitsIt() {
		// Arrange - a single-instance element, which is also what an older package reports for every element
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":false},"
			+ "\"parameters\":[]}],\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.Value.Elements[0].SubProcess.MultiInstanceOptions.Should().BeNull(
			because: "the block's PRESENCE is what tells a caller the element iterates, so an empty object would "
				+ "make a single-instance element read as a misconfigured multi-instance one");
		JsonNode.Parse(reserialized)["elements"]![0]!["subProcess"]!.AsObject()
			.ContainsKey("multiInstanceOptions").Should().BeFalse(
				because: "and it has to be absent on the wire too, not merely null in the model");
	}

	[Test]
	[Category("Unit")]
	[Description("A multi-instance element's ELEMENT-LEVEL parameters carry the callee's contract as itemProperties with NO provenance tag - unlike a Read data collection, whose items are stamped with column UIds - and one of them carries a per-item mapping value. Both have to survive deserialization AND the re-serialize the caller reads: the item value is the only place a caller can see what each iteration receives, and a tag-less item must omit the field rather than surface it as null. The existing itemProperties fixture reads a PROCESS-level, tagged collection only, so the element path and the tag-less shape were unpinned.")]
	public void Describe_ShouldReadTagLessItemPropertiesWithAPerItemValue_WhenAMultiInstanceElementReportsThem() {
		// Arrange - the shape CrtProcessBuilder reports for a converted element: the per-item value is a flat
		// [Element].[Parameter] metapath pointing at the Read data element's collection item
		const string perItemValue = "[#[Element:{0a1b2c3d-0000-0000-0000-00000000000a}]."
			+ "[Parameter:{0a1b2c3d-0000-0000-0000-0000000000b1}]#]";
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":true,"
			+ "\"multiInstanceOptions\":{\"enabled\":true,\"inputCollection\":\"InputRecordCollection\"}},"
			+ "\"parameters\":[{\"name\":\"InputRecordCollection\",\"uid\":\"p1\","
			+ "\"type\":\"CompositeObjectList\",\"direction\":\"In\","
			+ "\"itemProperties\":[{\"name\":\"ItemName\",\"uid\":\"i1\",\"type\":\"ShortText\","
			+ "\"direction\":\"In\",\"source\":\"Mapping\",\"value\":\"" + perItemValue + "\"},"
			+ "{\"name\":\"Comment\",\"uid\":\"i2\",\"type\":\"ShortText\",\"direction\":\"In\"}]}]}],"
			+ "\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);
		string reserialized = JsonSerializer.Serialize(result.Value, DescribeProcessCommand.OutputOptions);

		// Assert
		result.IsError.Should().BeFalse(because: "the response is a valid graph");
		DescribedParameter input = result.Value.Elements[0].Parameters[0];
		input.ItemProperties.Should().HaveCount(2,
			because: "the callee's contract lives one level down on a multi-instance element, item by item");
		input.ItemProperties[0].Value.Should().Be(perItemValue,
			because: "the per-item mapping is the only place a caller can see what each iteration receives");
		input.ItemProperties[0].Source.Should().Be("Mapping",
			because: "the source kind says the value is a binding rather than a constant");
		input.ItemProperties[0].Tag.Should().BeNull(
			because: "a callee parameter carries no provenance stamp, and absence must read as absence");
		input.ItemProperties[1].Value.Should().BeNull(
			because: "an item nothing was mapped onto carries no value, and it must not borrow one");
		JsonObject reserializedInput = JsonNode.Parse(reserialized)["elements"]![0]!["parameters"]![0]!.AsObject();
		reserializedInput.ContainsKey("itemProperties").Should().BeTrue(
			because: "the item shape has to reach the caller under its WIRE name - the inbound read binds "
				+ "case-insensitively, so a dropped JsonPropertyName still deserializes and then re-serializes as "
				+ "'ItemProperties', which no caller looks for");
		JsonNode item = reserializedInput["itemProperties"]![0]!;
		item["value"]!.GetValue<string>().Should().Be(perItemValue,
			because: "the value has to survive the re-serialize the caller actually reads, under its wire name");
		item.AsObject().ContainsKey("tag").Should().BeFalse(
			because: "a tag-less item must OMIT the field rather than emit null, the same rule as a tag-less "
				+ "process parameter");
	}

	[Test]
	[Category("Unit")]
	[Description("A CrtProcessBuilder that predates the options block reports multiInstance:true with NO multiInstanceOptions at all. The describer has to TOLERATE that - read the element, keep multiInstance true and leave the block null - rather than refuse the read or synthesize an empty block: an empty object would read as 'it iterates, with nothing configured', and a refused read would take the whole graph with it over one element.")]
	public void Describe_ShouldTolerateAMultiInstanceElementWithoutAnOptionsBlock_WhenAnOlderServerOmitsIt() {
		// Arrange
		IApplicationClient client = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrProc\","
			+ "\"elements\":[{\"uid\":\"a1b2c3d4-0000-0000-0000-000000000001\",\"name\":\"SubProcess1\","
			+ "\"type\":\"ProcessSchemaSubProcess\",\"buildType\":\"subprocess\","
			+ "\"subProcess\":{\"process\":\"UsrOrderApproval\",\"multiInstance\":true,\"inSync\":false},"
			+ "\"parameters\":[]}],\"flows\":[],\"parameters\":[]}}");
		ServerProcessDescriber describer = CreateDescriber(client);

		// Act
		ErrorOr<DescribeProcessResult> result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null);

		// Assert
		result.IsError.Should().BeFalse(
			because: "an older server's element is still a readable element - one missing block must not fail "
				+ "the whole graph");
		DescribedSubProcess block = result.Value.Elements[0].SubProcess;
		block.MultiInstance.Should().Be(true,
			because: "the flag the older server DID report has to come through as reported");
		block.MultiInstanceOptions.Should().BeNull(
			because: "the block was not reported, so the model must not invent one - an empty object would claim "
				+ "the element iterates with nothing configured");
		JsonNode subProcess = JsonNode.Parse(JsonSerializer.Serialize(result.Value,
			DescribeProcessCommand.OutputOptions))["elements"]![0]!["subProcess"]!;
		subProcess["multiInstance"]!.GetValue<bool>().Should().BeTrue(
			because: "the caller still has to learn the element iterates");
		subProcess.AsObject().ContainsKey("multiInstanceOptions").Should().BeFalse(
			because: "and the absent block stays absent on the wire, not an empty object");
	}

	[Test]
	[Description("Deserializes the tracing block by name, and leaves it null when the server omits it (ENG-102111). CrtProcessBuilder reports tracing ONLY while it is on, so the absent key is the 'not traced' answer and must not be invented; the present block has to survive re-serialization, which drops a member the DTO does not declare.")]
	public void Describe_ShouldReadTheTracingBlock_WhenServerReportsItAndNullWhenItDoesNot() {
		// Arrange - a traced and an untraced process, reported the way CrtProcessBuilder 1.6.6.92 writes them
		IApplicationClient tracedClient = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrTraced\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[],\"tracing\":{\"enabled\":true,\"turnOffDate\":\"2026-10-14\"}}}");
		IApplicationClient untracedClient = ClientReturning(
			"{\"DescribeProcessResult\":{\"success\":true,\"name\":\"UsrPlain\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[]}}");

		// Act
		ErrorOr<DescribeProcessResult> traced =
			CreateDescriber(tracedClient).Describe(new ProcessIdentity("UsrTraced", null, null), null);
		ErrorOr<DescribeProcessResult> untraced =
			CreateDescriber(untracedClient).Describe(new ProcessIdentity("UsrPlain", null, null), null);

		// Assert
		traced.IsError.Should().BeFalse(because: "the response is a valid graph");
		traced.Value.Tracing.Should().NotBeNull(because: "a null here is the silent-drop signature of an undeclared block");
		traced.Value.Tracing.Enabled.Should().BeTrue(because: "the block is only sent while tracing is on");
		traced.Value.Tracing.TurnOffDate.Should().Be("2026-10-14",
			because: "the last traced day is what tells a caller when the platform switches tracing off");
		untraced.Value.Tracing.Should().BeNull(because: "an absent block means runs are not traced");
	}


	[Test]
	[Description("Review ENG-103023 #5: versions[].modifiedOn is written in UTC with a Z for a dated kind, without a zone for an unspecified kind, and left out when the library gave none.")]
	public void Describe_ShouldFormatModifiedOn_ForEveryDateKind() {
		// Arrange
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		ProcessVersionFamilyMember utc = Member(RootUId, "UsrProc", 0, false, true) with {
			ModifiedOn = new DateTime(2026, 10, 1, 8, 30, 0, DateTimeKind.Utc)
		};
		ProcessVersionFamilyMember unspecified = Member(ChildUId, "UsrProcCustom1", 1, true, false) with {
			ModifiedOn = new DateTime(2026, 10, 2, 9, 0, 0, DateTimeKind.Unspecified)
		};
		ProcessVersionFamilyMember undated = Member(OtherFamilyUId, "UsrProcCustom2", 2, false, false);
		ServerProcessDescriber describer = CreateDescriber(client, ReaderReturning(new ProcessVersionFacts {
			Version = 0, IsActiveVersion = false, Versions = [utc, unspecified, undated]
		}));

		// Act
		DescribeProcessResult result = describer.Describe(new ProcessIdentity("UsrProc", null, null), null).Value;

		// Assert
		result.Versions.Select(version => version.ModifiedOn).Should().Equal(
			["2026-10-01T08:30:00Z", "2026-10-02T09:00:00", null],
			because: "a zone is written only when the reader knows it, and an absent date stays absent");
	}

	[Test]
	[Description("Review ENG-103023 #4: a best-effort describe reads the version facts on the short best-effort budget, not the reader's 10 s default.")]
	public void Describe_ShouldReadVersionFactsOnTheShortBudget_WhenBestEffort() {
		// Arrange
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts { Version = 1, IsActiveVersion = true });
		ServerProcessDescriber describer = CreateDescriber(client, reader);

		// Act
		describer.Describe(new ProcessIdentity("UsrProc", null, null), null, includeVersionFacts: true, bestEffort: true);

		// Assert
		reader.Received(1).Read(RootUId, ProcessVersionLibReader.BestEffortReadBudget);
		reader.DidNotReceive().Read(Arg.Any<string>());
	}

	[Test]
	[Description("Review ENG-103023 #4: ReadVersionFacts establishes the version standing without the describe POST.")]
	public void ReadVersionFacts_ShouldNotPostADescribe() {
		// Arrange
		IApplicationClient client = ClientReturning(GraphResponse(RootUId));
		IProcessVersionLibReader reader = ReaderReturning(new ProcessVersionFacts {
			Version = 1, IsActiveVersion = false, ActiveVersionSchemaUId = ChildUId, ActiveVersionName = "UsrProcCustom1"
		});
		ServerProcessDescriber describer = CreateDescriber(client, reader);

		// Act
		DescribeProcessResult result = describer.ReadVersionFacts(new ProcessIdentity("UsrProc", null, null)).Value;

		// Assert
		result.ActiveVersionName.Should().Be("UsrProcCustom1", because: "the standing comes from the process library");
		result.Elements.Should().BeNullOrEmpty(because: "no graph is read");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default, default, default, default);
		reader.Received(1).ReadByName("UsrProc", ProcessVersionLibReader.BestEffortReadBudget);
	}
}
