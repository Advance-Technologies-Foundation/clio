using System;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using ErrorOr;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class DescribeProcessCommandTests {
	private IProcessDescriber _describer;
	private ILogger _logger;
	private DescribeProcessCommand _command;

	[SetUp]
	public void Setup() {
		_describer = Substitute.For<IProcessDescriber>();
		_logger = Substitute.For<ILogger>();
		_command = new DescribeProcessCommand(_describer, _logger);
	}

	[TearDown]
	public void TearDown() {
		_describer.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
	}

	[Test]
	[Category("Unit")]
	[Description("Describes the process via the server and writes the structured graph JSON, returning zero, when one identity is given.")]
	public void Execute_ShouldWriteStructuredGraphAndReturnZero_WhenProcessFound() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrProcess_493d4c9",
				Caption = "AI PoC Read Contact",
				SchemaUId = "uid",
				Elements = [],
				Flows = [],
				Parameters = []
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName ="UsrProcess_493d4c9" };

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		_describer.Received(1).Describe(
			Arg.Is<ProcessIdentity>(identity => identity.Code == "UsrProcess_493d4c9"), Arg.Any<string>());
		_logger.Received(1).WriteInfo(Arg.Is<string>(json => json.Contains("UsrProcess_493d4c9")));
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
	}

	[Test]
	[Category("Unit")]
	[Description("Writes the Pre-configured page block through to the caller. The describe output is RE-SERIALIZED from clio's own model, so a server member the model does not declare is dropped in silence — which is what happened to this whole block before it was declared. The assertion is on the printed JSON, not the model, because printing is where the loss occurred.")]
	public void Execute_ShouldWriteThePreconfiguredPageBlock_WhenTheServerReportsIt() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrRequest_Approve",
				Caption = "Approve the request",
				SchemaUId = "uid",
				Elements = [
					new DescribedElement {
						Name = "ApproveRequest",
						PreconfiguredPage = new DescribedPreconfiguredPage {
							Page = "UsrRequestReview_FormPage",
							PageUiType = "freedom",
							Recommendation = "Check the amount before approving",
							InSync = false,
							Performer = new DescribedPreconfiguredPagePerformer {
								Type = "user", ShowPage = true
							},
							Buttons = [
								new DescribedPreconfiguredPageButton {
									Name = "SaveButton", Caption = "Save | SaveButton", Event = "clicked",
									Validate = true
								}
							],
							DataSources = [
								new DescribedPreconfiguredPageDataSource {
									Name = "PDS", EntitySchemaName = "Account", Parameter = "DataSource_PDS_Id"
								}
							],
							ShadowedPageParameters = ["Title"]
						}
					}
				],
				Flows = [],
				Parameters = []
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "UsrRequest_Approve" };

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0);
		_logger.Received(1).WriteInfo(Arg.Is<string>(json =>
			json.Contains("preconfiguredPage")
			&& json.Contains("UsrRequestReview_FormPage")
			&& json.Contains("SaveButton")
			&& json.Contains("inSync")
			// The data-source parameter surfaces ONLY here — the element's own parameter list omits it — so a
			// model that drops this member takes the saved-record handle with it.
			&& json.Contains("DataSource_PDS_Id")
			// Shadowed parameters are the ONLY signal that the page declares something the element does not
			// carry — inSync deliberately stays true for it — so a model that drops this member drops the
			// warning entirely.
			&& json.Contains("shadowedPageParameters")));
	}

	[Test]
	[Category("Unit")]
	[Description("Carries the Classic-only connected-object pair through as well — the acceptance criterion for a Classic UI page is that describe reports it, and it travels the same re-serialization path that dropped the block.")]
	public void Execute_ShouldWriteTheClassicConnectedObjectPair_WhenTheServerReportsIt() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrLegacy_Review",
				Caption = "Review",
				SchemaUId = "uid",
				Elements = [
					new DescribedElement {
						Name = "LegacyReview",
						PreconfiguredPage = new DescribedPreconfiguredPage {
							Page = "UsrLegacyEditPage",
							PageUiType = "classic",
							ConnectedObject = "UsrRequest",
							ConnectedObjectRecord = "11d68189-0000-0000-0000-000000000000"
						}
					}
				],
				Flows = [],
				Parameters = []
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "UsrLegacy_Review" };

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0);
		_logger.Received(1).WriteInfo(Arg.Is<string>(json =>
			json.Contains("connectedObject") && json.Contains("UsrRequest") && json.Contains("classic")));
	}

	[Test]
	[Category("Unit")]
	[Description("Forwards the requested culture to the server describer.")]
	public void Execute_ShouldForwardCulture_WhenProvided() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult { Name = "UsrProcess_493d4c9" });
		DescribeProcessOptions options = new() {
			Environment = "dev", ProcessName ="UsrProcess_493d4c9", Culture = "uk-UA"
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		_describer.Received(1).Describe(Arg.Any<ProcessIdentity>(), "uk-UA");
	}

	[Test]
	[Category("Unit")]
	[Description("Prints a user-friendly Error and returns non-zero when the process cannot be resolved.")]
	public void Execute_ShouldPrintErrorAndReturnNonZero_WhenProcessNotFound() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(Error.Failure("ResolveId", "process not found (code 'missing')"));
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName ="missing" };

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "a missing process is a hard error");
		_logger.Received(1).WriteError(Arg.Is<string>(value =>
			value.StartsWith("Error:", StringComparison.Ordinal) && value.Contains("not found")));
	}

	[Test]
	[Category("Unit")]
	[Description("Requires exactly one identity: with none provided it errors before contacting the server.")]
	public void Execute_ShouldErrorWithoutReading_WhenNoIdentityProvided() {
		// Arrange
		DescribeProcessOptions options = new() { Environment = "dev" };

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "exactly one process identity is required");
		_logger.Received(1).WriteError(Arg.Is<string>(value => value.StartsWith("Error:", StringComparison.Ordinal)));
		_describer.DidNotReceive().Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>());
	}

	[Test]
	[Category("Unit")]
	[Description("Writes each parameter's data value type and a lookup's referenceSchema into the graph JSON (regression: the clio DescribedParameter DTO previously dropped these server fields on re-serialization).")]
	public void Execute_ShouldWriteParameterTypeAndReferenceSchema_WhenPresent() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrTaskProcess",
				SchemaUId = "uid",
				Elements = [],
				Flows = [],
				Parameters = [
					new DescribedParameter {
						Name = "PCity", UId = "u1", Type = "Lookup", ReferenceSchema = "City", Source = "None"
					}
				]
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName ="UsrTaskProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		written.Should().Contain("Lookup",
			because: "the parameter's resolved data value type must survive the clio DTO re-serialization");
		written.Should().Contain("\"referenceSchema\"",
			because: "the lookup parameter's referenceSchema field must not be dropped by the clio DTO");
		written.Should().Contain("City",
			because: "the lookup's referenced object name must be carried through to the command output");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes a record-column source's sourceElement / sourceElementParameter / sourceColumn into the graph JSON and omits all three for a value without one - the re-serialization half of the round trip; the DTO has dropped server fields here before (ENG-91844).")]
	public void Execute_ShouldWriteTheRecordColumnSource_OnlyWhenPresent() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrTaskProcess",
				SchemaUId = "uid",
				Elements = [],
				Flows = [],
				Parameters = [
					new DescribedParameter {
						Name = "Owner", UId = "u1", Type = "Lookup", Source = "Script", Value = "[#...#]",
						SourceElement = "ReadContact", SourceElementParameter = "ResultEntity", SourceColumn = "Owner"
					},
					new DescribedParameter { Name = "Plain", UId = "u2", Type = "Integer", Source = "None" }
				]
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "UsrTaskProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		written.Should().Contain("\"sourceColumn\":\"Owner\"",
			because: "the column must survive the clio DTO re-serialization");
		written.Should().Contain("\"sourceElementParameter\":\"ResultEntity\"",
			because: "so must the record parameter");
		foreach (string field in new[] { "sourceElement", "sourceElementParameter", "sourceColumn" }) {
			System.Text.RegularExpressions.Regex.Matches(written, $"\"{field}\"").Count.Should().Be(1,
				because: $"a value with no record-column source carries no '{field}', not a null");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("Writes a merged parameter's mergeFrom into the graph JSON in the server's order and omits the key on a parameter without one (ENG-103990). The describe output is RE-SERIALIZED from clio's own model, so this is the step where a later projection or serializer change would drop the merge, and describe -> modify would then lose it; the e2e that also covers it is manual.")]
	public void Execute_ShouldWriteMergeFrom_OnlyOnAMergedParameter() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrMergedProcess",
				SchemaUId = "uid",
				Elements = [],
				Flows = [],
				Parameters = [
					new DescribedParameter {
						Name = "RecordId", UId = "u1", Type = "Guid", Direction = "Internal",
						MergeFrom = ["OnAdded.RecordId", "OnChanged.RecordId"]
					},
					new DescribedParameter { Name = "Plain", UId = "u2", Type = "Integer", Source = "None" }
				]
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "UsrMergedProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		written.Should().Contain("\"mergeFrom\":[\"OnAdded.RecordId\",\"OnChanged.RecordId\"]",
			because: "the merge must survive the clio DTO re-serialization, in the order the server lists the starts");
		JsonObject[] parameters = [.. JsonNode.Parse(written)!["parameters"]!.AsArray().OfType<JsonObject>()];
		parameters.Single(parameter => parameter["name"]!.GetValue<string>() == "RecordId").ContainsKey("mergeFrom")
			.Should().BeTrue(because: "the key belongs to the merged parameter itself");
		parameters.Single(parameter => parameter["name"]!.GetValue<string>() == "Plain").ContainsKey("mergeFrom")
			.Should().BeFalse(because: "a parameter that merges nothing carries no mergeFrom, not a null");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes each element parameter's direction and isResult into the graph JSON (regression: the clio DescribedParameter DTO previously dropped these server fields on re-serialization, so callers could not tell an element's outputs — mappable as a source — from its plain inputs).")]
	public void Execute_ShouldWriteParameterDirectionAndIsResult_WhenPresent() {
		// Arrange — a user-task element exposing an output (IsResult true while Direction is Variable) and a plain input
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrTaskProcess",
				SchemaUId = "uid",
				Elements = [
					new DescribedElement {
						Name = "Task1", Uid = "e1", Type = "ProcessSchemaUserTask", BuildType = "usertask",
						Parameters = [
							new DescribedParameter {
								Name = "PResult", UId = "p1", Type = "Guid",
								Direction = "Variable", IsResult = true, Source = "None"
							},
							new DescribedParameter {
								Name = "PInput", UId = "p2", Type = "ShortText",
								Direction = "In", IsResult = false, Source = "None"
							}
						]
					}
				],
				Flows = [],
				Parameters = []
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName ="UsrTaskProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		JsonNode parameter = JsonNode.Parse(written)!["elements"]![0]!["parameters"]![0]!;
		parameter["direction"]!.GetValue<string>().Should().Be("Variable",
			because: "a parameter's direction must survive the clio DTO re-serialization so callers can classify it");
		parameter["isResult"]!.GetValue<bool>().Should().BeTrue(
			because: "an element output (IsResult true) marks a parameter usable as a mapping source even when its direction is Variable, and must not be dropped by the clio DTO");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes each element parameter's isOutput into the graph JSON. Same regression class as direction/isResult above: the DTO has no extension-data bag, so a field it does not declare is dropped on re-serialization. isOutput is the field the describe tool tells agents to read, and on a Read data collection element it is the only mark ResultCompositeObjectList carries (ENG-99967).")]
	public void Execute_ShouldWriteParameterIsOutput_WhenPresent() {
		// Arrange — a Read data collection element: the shaped output is an output while carrying no result flag
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrReadProcess",
				SchemaUId = "uid",
				Elements = [
					new DescribedElement {
						Name = "ReadLeads", Uid = "e1", Type = "ProcessSchemaUserTask", BuildType = "usertask",
						Parameters = [
							new DescribedParameter {
								Name = "ResultCompositeObjectList", UId = "p1", Type = "CompositeObjectList",
								Direction = "Variable", IsResult = false, IsOutput = true, Source = "None"
							}
						]
					}
				],
				Flows = [],
				Parameters = []
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "UsrReadProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		JsonNode parameter = JsonNode.Parse(written)!["elements"]![0]!["parameters"]![0]!;
		parameter["isOutput"]!.GetValue<bool>().Should().BeTrue(
			because: "isOutput is the output marker agents are told to key on, and must survive the clio DTO");
		parameter["isResult"]!.GetValue<bool>().Should().BeFalse(
			because: "the stored flag is still reported beside it, truthfully");
	}

	[Test]
	[Category("Unit")]
	[Description("Requires exactly one identity: with more than one provided it errors before contacting the server.")]
	public void Execute_ShouldErrorWithoutReading_WhenMultipleIdentitiesProvided() {
		// Arrange
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName ="x", ProcessCaption = "y" };

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "providing two identities is ambiguous");
		_describer.DidNotReceive().Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>());
	}
	[Test]
	[Category("Unit")]
	[Description("A member whose package did not resolve OMITS the key rather than writing null, and a member whose package did resolve still carries it - the mixed shape the reader really produces, since one unresolved UId is silent while the others are named. The tool description promises ABSENT, and absence holds here only transitively through the shared serializer options: a global regression is caught elsewhere, a field-specific one by nothing.")]
	public void Execute_ShouldOmitPackageNameForTheUnnamedMemberOnly_WhenSomeResolveAndSomeDoNot() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "InvoiceVisaProcess",
				SchemaUId = "332eac25-1443-4e4e-a972-6c0e66cb9243",
				Elements = [], Flows = [], Parameters = [],
				Version = 0,
				Versions = [
					new DescribedProcessVersion {
						SchemaUId = "332eac25-1443-4e4e-a972-6c0e66cb9243",
						Name = "InvoiceVisaProcess", Version = 0, IsRoot = true,
						PackageUId = "864d1545-a641-46c3-b866-e57bd6d39579",
						PackageName = "Invoice", Enabled = true
					},
					new DescribedProcessVersion {
						SchemaUId = "b5e5162a-254a-430f-8978-4738c6ebf76b",
						Name = "InvoiceVisaProcessOther1", Version = 1, IsRoot = false,
						PackageUId = "0c1e5f74-9a3d-4f5e-8b21-73d0c6a9e415",
						PackageName = null, Enabled = true
					}
				]
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "InvoiceVisaProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "an unnamed package is not a failed describe");
		JsonArray versions = JsonNode.Parse(written)!["versions"]!.AsArray();
		versions[0]!.AsObject()["packageName"]!.GetValue<string>().Should().Be("Invoice",
			because: "the member whose package resolved still names it - the absence is per member, not per read");
		versions[1]!.AsObject().Should().NotContainKey("packageName",
			because: "the tool description promises the key is ABSENT rather than null, and a null would read "
				+ "as an established answer of 'no package'");
		versions[1]!.AsObject()["packageUId"]!.GetValue<string>().Should()
			.Be("0c1e5f74-9a3d-4f5e-8b21-73d0c6a9e415",
				because: "the identity the view did report survives the name that could not be resolved");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes every field of each version-family entry into the graph JSON, so a caller can pick a version to describe without a second call.")]
	public void Execute_ShouldWriteEveryFamilyEntryField_WhenTheProcessHasVersions() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "InvoiceVisaProcess",
				SchemaUId = "332eac25-1443-4e4e-a972-6c0e66cb9243",
				Elements = [], Flows = [], Parameters = [],
				Version = 0,
				IsActiveVersion = false,
				ActiveVersionName = "InvoiceVisaProcessInvoice1",
				ActiveVersionSchemaUId = "b5e5162a-254a-430f-8978-4738c6ebf76b",
				VersionRootSchemaUId = "332eac25-1443-4e4e-a972-6c0e66cb9243",
				ActiveVersionSource = "process-library-view",
				Versions = [
					new DescribedProcessVersion {
						SchemaUId = "b5e5162a-254a-430f-8978-4738c6ebf76b",
						Name = "InvoiceVisaProcessInvoice1",
						Caption = "Invoice approval",
						Version = 1,
						IsActiveVersion = true,
						IsRoot = false,
						PackageUId = "864d1545-a641-46c3-b866-e57bd6d39579",
						PackageName = "Invoice",
						Enabled = true
					}
				]
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "InvoiceVisaProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a described versioned process is still a successful describe");
		JsonObject entry = JsonNode.Parse(written)!["versions"]!.AsArray()[0]!.AsObject();
		entry.Should().ContainKeys(new[] {
				"schemaUId", "name", "caption", "version", "isActiveVersion", "isRoot", "packageUId",
				"packageName", "enabled"
			}, "a family entry has to be complete enough to choose and address a version from it alone");
		entry["isActiveVersion"]!.GetValue<bool>().Should().BeTrue(
			because: "the entry that runs must be identifiable inside the list, not only at the graph root");
		// Both of these had their KEY pinned above and their value asserted nowhere - in unit or E2E - which is
		// the defect class this fixture guards against explicitly elsewhere (the approval-block test asserts all
		// twenty members individually "rather than by spot check"). A key present with a wrong value is worse
		// than a missing key, because it reads as an answer.
		entry["packageUId"]!.GetValue<string>().Should().Be("864d1545-a641-46c3-b866-e57bd6d39579",
			because: "packageUId is promised in the tool description and is how a caller decides whether a "
				+ "version sits in a package it may edit; carrying the wrong package makes that decision wrong");
		entry["packageName"]!.GetValue<string>().Should().Be("Invoice",
			because: "the UId alone reaches a builder as a raw GUID - manual testing on ENG-94374 read back "
				+ "\"lives in package a00051f4-...\" - and the name is what the question was asking for");
		entry["enabled"]!.GetValue<bool>().Should().BeTrue(
			because: "enabled is promised too, and it is FAMILY state rather than per-version state "
				+ "(BaseProcessSchemaManager.EnableProcess keys on the root SysSchema.Id), so it must relay what "
				+ "the reader established for the family and never be synthesised per entry");
		entry["isRoot"]!.GetValue<bool>().Should().BeFalse(
			because: "this entry is a version rather than the family root, and isRoot is the only field that "
				+ "answers that - the version NUMBER does not, since a root's number is stamped and stock "
				+ "content carries roots numbered 1 and 2");
		entry["version"]!.GetValue<int>().Should().Be(1,
			because: "the number is what a caller reads to order the family and to name the next version");
		JsonObject root = JsonNode.Parse(written)!.AsObject();
		root.Should().ContainKeys(new[] {
				"version", "isActiveVersion", "activeVersionSchemaUId", "activeVersionName",
				"versionRootSchemaUId", "activeVersionSource", "versions"
			}, "the command serializes by the static type, so a member declared on the private wire subclass "
			 + "instead of the public result would vanish here without an error");
		root["activeVersionName"]!.GetValue<string>().Should().Be("InvoiceVisaProcessInvoice1",
			because: "the root-level pointer to the running version must survive the command's re-serialization");
	}

	[Test]
	[Category("Unit")]
	[Description("Omits every version key and writes only the warning when the version facts could not be established, so absence is never read as version 0.")]
	public void Execute_ShouldOmitVersionKeysAndWriteOnlyTheWarning_WhenFactsWereNotEstablished() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrProcess_493d4c9",
				SchemaUId = "uid",
				Elements = [], Flows = [], Parameters = [],
				VersionReadWarning = "reading the process library failed: timeout, so the version facts were not established"
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "UsrProcess_493d4c9" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "an unestablished version read does not fail the describe");
		JsonObject output = JsonNode.Parse(written)!.AsObject();
		// Parsed keys, not substrings: DescribeProcessResult carries a [JsonExtensionData] bag, so a server
		// that already returns a "version" key would defeat a substring scan.
		output.Should().NotContainKeys(new[] {
				"version", "isActiveVersion", "activeVersionName", "activeVersionSchemaUId",
				"versionRootSchemaUId", "activeVersionSource", "versions", "versionsTruncatedAt"
			}, "a null version value is omitted rather than published, so absence cannot be read as zero");
		output.Should().ContainKey("versionReadWarning",
			because: "the caller is told the graph's version standing is unknown instead of being left to assume");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes versionsTruncatedAt into the graph JSON when the family was capped, so a caller can tell a partial history from a complete one.")]
	public void Execute_ShouldWriteWhereTheFamilyWasCut_WhenTheFamilyWasTruncated() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "UsrProcess_0370312",
				SchemaUId = "332eac25-1443-4e4e-a972-6c0e66cb9243",
				Elements = [], Flows = [], Parameters = [],
				Version = 0,
				IsActiveVersion = false,
				Versions = [
					new DescribedProcessVersion { SchemaUId = "u", Name = "UsrProcess_0370312", Version = 0, IsRoot = true }
				],
				VersionsTruncatedAt = 50
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "UsrProcess_0370312" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a capped family is still a successful describe");
		JsonNode.Parse(written)!["versionsTruncatedAt"]!.GetValue<int>().Should().Be(50,
			because: "a partial version history has to announce itself, or it reads as the whole history");
	}

	[Test]
	[Category("Unit")]
	[Description("Writes the version facts that WERE established together with the warning naming the one that was not, so a partial answer is never published as a silent absence.")]
	public void Execute_ShouldWriteEstablishedFactsBesideTheWarning_WhenEstablishmentIsPartial() {
		// Arrange - the reader read the family but no member carried the active flag.
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(new DescribeProcessResult {
				Name = "InvoiceVisaProcess",
				SchemaUId = "332eac25-1443-4e4e-a972-6c0e66cb9243",
				Elements = [], Flows = [], Parameters = [],
				Version = 0,
				IsActiveVersion = false,
				VersionRootSchemaUId = "332eac25-1443-4e4e-a972-6c0e66cb9243",
				ActiveVersionSource = "process-library-view",
				VersionReadWarning = "the process library flagged no active version in family '332eac25', so those facts were not established",
				Versions = [
					new DescribedProcessVersion { SchemaUId = "u", Name = "InvoiceVisaProcess", Version = 0, IsRoot = true }
				]
			});
		DescribeProcessOptions options = new() { Environment = "dev", ProcessName = "InvoiceVisaProcess" };
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0, because: "a partial version answer does not fail the describe");
		JsonObject output = JsonNode.Parse(written)!.AsObject();
		output.Should().ContainKey("versionReadWarning",
			because: "WhenWritingNull omits the fact that is missing, so the only thing left to explain the gap is the warning");
		output["version"]!.GetValue<int>().Should().Be(0,
			because: "a partial answer keeps the facts it did establish rather than collapsing to nothing");
		output.Should().NotContainKey("activeVersionName",
			because: "no member was flagged active, so naming one would be an invention");
	}

	[TestCase(true, false, TestName = "a complete decode leaves the raw value out")]
	[TestCase(false, true, TestName = "an incomplete decode keeps the raw value")]
	[TestCase(null, true, TestName = "an older server that does not judge keeps the raw value")]
	[Category("Unit")]
	[Description("Leaves out a Read data element's raw platform filter only when the server judged its decoded filter COMPLETE: the raw FilterGroup is 16-27% of a measured describe and a duplicate when the decode is complete, but the only full record when it is not - an Exists leaf read as equal, one value of a multi-value lookup, a disabled condition (ENG-99970).")]
	public void Execute_ShouldOmitTheRawFilterValue_OnlyWhenTheDecodeIsComplete(bool? decodedCompletely,
		bool rawValueKept) {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(FilteredProcess(("Read1", decodedCompletely, "DataSourceFilters")));
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		int result = _command.Execute(new DescribeProcessOptions { Environment = "dev", ProcessName = "UsrFiltered" });

		// Assert
		result.Should().Be(0, because: "a found process is described successfully");
		JsonNode element = JsonNode.Parse(written)!["elements"]![0]!;
		JsonNode filterParameter = element["parameters"]![0]!;
		if (rawValueKept) {
			filterParameter["value"]!.GetValue<string>().Should().Be(RawFilter,
				because: "without the server's word that the decode is complete, the raw value may be the only full record");
			filterParameter["valueOmitted"].Should().BeNull(because: "nothing was left out");
		} else {
			filterParameter["value"].Should().BeNull(
				because: "a completely decoded filter makes the raw FilterGroup a duplicate, and it is left out");
			filterParameter["valueOmitted"]!.GetValue<string>().Should().Be(DescribeProcessCommand.DecodedFilterNote,
				because: "an omitted value must say where its content is, or the parameter reads as empty");
		}
		element["filter"]!["object"]!.GetValue<string>().Should().Be("Contact",
			because: "the decoded filter is always written, whichever way the raw value goes");
		element["parameters"]![1]!["value"]!.GetValue<string>().Should().Be("0",
			because: "only the raw filter is ever left out; every other parameter value is written as stored");
	}

	[Test]
	[Category("Unit")]
	[Description("Judges each element on its OWN decode: an element whose filter decoded completely loses its raw value while its neighbour, whose decode was incomplete, keeps it - and the parameter name is matched case-insensitively.")]
	public void Execute_ShouldJudgeEachElement_OnItsOwnDecode() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(FilteredProcess(("Complete1", true, "datasourcefilters"), ("Partial1", false, "DataSourceFilters")));
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		_command.Execute(new DescribeProcessOptions { Environment = "dev", ProcessName = "UsrFiltered" });

		// Assert
		JsonNode elements = JsonNode.Parse(written)!["elements"]!;
		elements[0]!["parameters"]![0]!["value"].Should().BeNull(
			because: "the first element's decode is complete, and the name matches whatever its casing");
		elements[1]!["parameters"]![0]!["value"]!.GetValue<string>().Should().Be(RawFilter,
			because: "the second element's decode is incomplete; another element's verdict says nothing about it");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the raw filter value when the server could not decode the filter at all: describe decodes only the modern wrapper, so for a legacy designer-built filter the raw value is the only evidence that a filter exists.")]
	public void Execute_ShouldKeepTheRawFilterValue_WhenTheFilterIsNotDecoded() {
		// Arrange
		DescribeProcessResult process = FilteredProcess(("Read1", null, "DataSourceFilters"));
		process.Elements[0].Filter = null;
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>()).Returns(process);
		string written = null;
		_logger.WriteInfo(Arg.Do<string>(value => written = value));

		// Act
		_command.Execute(new DescribeProcessOptions { Environment = "dev", ProcessName = "UsrFiltered" });

		// Assert
		JsonNode parameter = JsonNode.Parse(written)!["elements"]![0]!["parameters"]![0]!;
		parameter["value"]!.GetValue<string>().Should().Be(RawFilter,
			because: "with no decoded filter the raw value is the only sign a filter narrows this element");
		parameter["valueOmitted"].Should().BeNull(because: "nothing was left out");
	}

	private const string RawFilter = "{\"className\":\"Terrasoft.FilterGroup\",\"items\":{}}";

	// A process whose elements each carry a decoded Contact filter, the given verdict, a raw filter parameter under
	// the given name and one ordinary parameter.
	private static DescribeProcessResult FilteredProcess(
		params (string Name, bool? DecodedCompletely, string FilterParameterName)[] elements) =>
		new() {
			Name = "UsrFiltered",
			SchemaUId = "uid",
			Elements = elements.Select(element => new DescribedElement {
				Name = element.Name, Uid = element.Name, BuildType = "readData",
				Filter = new DescribedFilter { Object = "Contact" },
				FilterDecodedCompletely = element.DecodedCompletely,
				Parameters = [
					new DescribedParameter {
						Name = element.FilterParameterName, UId = element.Name + "-p1", Type = "Text", Source = "ConstValue",
						Value = RawFilter
					},
					new DescribedParameter {
						Name = "ResultType", UId = element.Name + "-p2", Type = "Integer", Source = "ConstValue", Value = "0"
					}
				]
			}).ToList(),
			Flows = [],
			Parameters = []
		};

	[Test]
	[Category("Unit")]
	[Description("ENG-103023: a describe without a mode answers a graph over the threshold with the summary - mode named, how to get more stated - and the whole MCP reply stays far below the ~20 KB spill line; the captured 17-element process was ~29 K chars in full.")]
	public void BuildReply_ShouldDefaultToSummary_WhenTheFullGraphIsOverTheThreshold() {
		// Arrange
		DescribeProcessResult process = Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
			Clio.Tests.Command.ProcessModel.ProcessDigestTests.LargeFixture);
		DescribeProcessCommand.OmitDecodedFilterPayloads(process);
		string full = System.Text.Json.JsonSerializer.Serialize(process, DescribeProcessCommand.OutputOptions);

		// Act
		string reply = DescribeProcessCommand.BuildReply(process, null, null, out string refusal);
		long wireBefore = Clio.Command.McpServer.McpResultSize.Of(
			new Clio.Command.McpServer.Tools.CommandExecutionResult(0, [new InfoMessage(full)]));
		long wireAfter = Clio.Command.McpServer.McpResultSize.Of(
			new Clio.Command.McpServer.Tools.CommandExecutionResult(0, [new InfoMessage(reply)]));
		TestContext.Out.WriteLine($"wire bytes: full {wireBefore}, default {wireAfter}");

		// Assert
		refusal.Should().BeNull(because: "a default describe is always answerable");
		Clio.Command.McpServer.McpResultSize.OfCommandReply(full).Should().BeGreaterThan(
			Clio.Command.ProcessModel.ProcessDigest.AutoSummaryThresholdBytes,
			because: "anti-vacuity: the fixture must be over the threshold for this test to mean anything");
		JsonNode summary = JsonNode.Parse(reply)!;
		summary["mode"]!.GetValue<string>().Should().Be("summary", because: "the reply must say which mode was used");
		summary["more"]!.GetValue<string>().Should().Contain("mode=full").And.Contain("element=<name>")
			.And.Contain("part=1..", because: "the reply must say how to get more, and that the whole graph takes parts");
		summary["fullParts"]!.GetValue<int>().Should().Be(
			DescribeProcessCommand.BuildPagedReply(process, "full", null, null, "describe-business-process", out _).Parts,
			because: "the summary says how many calls mode=full takes (ENG-108230), and says the number mode=full serves");
		summary["fullOverBudget"].Should().BeNull(
			because: "that member belonged to the withdrawn design that answered an explicit full with the summary");
		summary["fullChars"]!.GetValue<int>().Should().Be(full.Length, because: "the caller can see what full costs");
		wireAfter.Should().BeLessThan(4_096, because: "the summary reply must stay far below the spill line");
		wireBefore.Should().BeGreaterThan(19_000, because: "anti-vacuity: the full reply of this capture spilled");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-103023 backward compatibility, against a COMMITTED baseline written by the pre-ENG-103023 clio: an explicit mode=full of a process without version dates is exactly the old reply (the change is additive - versions[].modifiedOn is the one new member), and a default that picks full is that text with a leading mode member.")]
	public void BuildReply_ShouldMatchThePreChangeBaseline_AndLabelTheDefaultFull() {
		// Arrange
		DescribeProcessResult process = Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
			Clio.Tests.Command.ProcessModel.ProcessDigestTests.SmallFixture);
		DescribeProcessCommand.OmitDecodedFilterPayloads(process);
		string baseline = System.IO.File.ReadAllText(System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory,
			"Examples", "ProcessDescribe", "ReviewChain.full-reply.pre-ENG-103023.json"));
		DescribeProcessResult small = Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
			Clio.Tests.Command.ProcessModel.ProcessDigestTests.SmallFixture);
		small.Elements = [.. small.Elements.Take(2)];
		small.Flows = [];
		DescribeProcessCommand.OmitDecodedFilterPayloads(small);

		// Act
		string explicitFull = DescribeProcessCommand.BuildReply(process, "FULL", null, out _);
		string smallFull = DescribeProcessCommand.BuildReply(small, "full", null, out _);
		string defaultReply = DescribeProcessCommand.BuildReply(small, null, null, out _);
		string explicitSummary = DescribeProcessCommand.BuildReply(small, "summary", null, out _);

		// Assert
		explicitFull.Should().Be(baseline, because: "an explicit full caller receives what the old clio wrote");
		defaultReply.Should().Be("{\"mode\":\"full\"," + smallFull[1..],
			because: "a graph under the threshold is returned whole, labelled with the mode that was chosen");
		JsonNode.Parse(explicitSummary)!["mode"]!.GetValue<string>().Should().Be("summary",
			because: "an explicit summary is honoured whatever the size");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: an EXPLICIT mode=full of a graph whose reply is over the inline line is still the whole graph, never the summary: it is served as part 1/N directly - a slice of the exact graph text behind a PART k/N marker that spells the next call - every part within the line, and the parts appended in order are the unpaged graph, character for character.")]
	public void BuildPagedReply_ShouldServeAnExplicitFullInParts_NeverAsTheSummary_WhenTheGraphIsOverTheThreshold() {
		// Arrange
		DescribeProcessResult process = Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
			Clio.Tests.Command.ProcessModel.ProcessDigestTests.LargeFixture);
		DescribeProcessCommand.OmitDecodedFilterPayloads(process);
		string graph = System.Text.Json.JsonSerializer.Serialize(process, DescribeProcessCommand.OutputOptions);
		const string call = "describe-business-process environment-name=dev process-name=UsrLarge";

		// Act
		string whole = DescribeProcessCommand.BuildReply(process, "full", null, out string refusal);
		DescribeProcessCommand.DescribeReply first =
			DescribeProcessCommand.BuildPagedReply(process, "full", null, null, call, out string pagedRefusal);
		DescribeProcessCommand.DescribeReply[] parts = [.. Enumerable.Range(1, first.Parts).Select(part =>
			DescribeProcessCommand.BuildPagedReply(process, "FULL", null, part, call, out _))];

		// Assert
		refusal.Should().BeNull(because: "an explicit full is always answerable");
		pagedRefusal.Should().BeNull(because: "an explicit full is always answerable");
		whole.Should().Be(graph, because: "an explicit full is the whole graph whatever its size, with no envelope");
		Clio.Command.McpServer.McpResultSize.OfCommandReply(graph).Should().BeGreaterThan(
			Clio.Command.ProcessModel.ProcessDigest.AutoSummaryThresholdBytes,
			because: "anti-vacuity: the whole graph of this capture is over the line");
		first.Parts.Should().BeGreaterThan(1, because: "a graph over the line takes more than one reply");
		first.Part.Should().Be(1, because: "without part the first part is returned directly, not a summary");
		first.Body.Should().Be(parts[0].Body, because: "no part and part=1 are the same reply");
		first.Body.Should().StartWith("{\"name\":", because: "part 1 opens the graph itself, not a summary of it");
		first.Body.Should().NotContain("\"mode\":\"summary\"", because: "an explicit full never degrades to the summary");
		string.Concat(parts.Select(part => part.Body)).Should().Be(graph,
			because: "the parts are consecutive slices of the exact serialized graph");
		parts.Should().OnlyContain(part => Clio.Command.McpServer.McpResultSize.OfCommandReply(part.Marker, part.Body)
				<= Clio.Command.ProcessModel.ProcessDigest.AutoSummaryThresholdBytes,
			because: "no describe-business-process reply may exceed the inline budget, marker included");
		first.Marker.Should().StartWith($"PART 1/{first.Parts} of mode=full: ")
			.And.Contain($"({graph.Length} chars in all, checksum {DescribeProcessCommand.ReplyChecksum(graph)})")
			.And.Contain($"Next call: {call} mode=full part=2.",
				because: "the marker names the part, the size of the whole, the checksum and the exact next call");
		parts[^1].Marker.Should().StartWith($"PART {first.Parts}/{first.Parts} of mode=full: ")
			.And.Contain("This is the last part.").And.NotContain("Next call:",
				because: "the last part says there is nothing more to read");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: mode=process returns the process-level part of the graph - parameters in full, version facts - without the elements and flows, which element=<name> reads one at a time.")]
	public void BuildReply_ShouldReturnTheProcessLevelGraph_WhenModeIsProcess() {
		// Arrange
		DescribeProcessResult process = Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
			Clio.Tests.Command.ProcessModel.ProcessDigestTests.LargeFixture);
		JsonNode graph = System.Text.Json.JsonSerializer.SerializeToNode(process, DescribeProcessCommand.OutputOptions)!;

		// Act
		JsonNode reply = JsonNode.Parse(DescribeProcessCommand.BuildReply(process, "process", null, out string refusal))!;

		// Assert
		refusal.Should().BeNull(because: "process is a supported mode");
		reply["mode"]!.GetValue<string>().Should().Be("process", because: "the reply names its mode");
		reply["elements"].Should().BeNull(because: "the elements are read one at a time with element=<name>");
		reply["flows"].Should().BeNull(because: "each element's flows come with it in element=<name>");
		reply["elementCount"]!.GetValue<int>().Should().Be(process.Elements.Count,
			because: "the view says how many elements there are to read");
		JsonNode.DeepEquals(reply["parameters"], graph["parameters"]).Should().BeTrue(
			because: "the process parameters come back in full, as mode=full would carry them");
		reply["checksum"].Should().NotBeNull(because: "the view carries the read schema's checksum");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: mode=process is complete whatever its size - 30 000 characters of method source stay in it, where the withdrawn design dropped them with nowhere to read them - it carries a flow that no element names, and over the inline line it is served in parts like every other reply.")]
	public void BuildReply_ShouldKeepTheProcessViewComplete_AndPageIt_WhenItIsOverTheLine() {
		// Arrange
		DescribeProcessResult process = Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
			Clio.Tests.Command.ProcessModel.ProcessDigestTests.LargeFixture);
		process.Methods = new string('x', 30_000);
		process.Flows.Add(new DescribedFlow { Source = "NoSuchElementA", Target = "NoSuchElementB" });

		// Act
		string reply = DescribeProcessCommand.BuildReply(process, "process", null, out string refusal);
		DescribeProcessCommand.DescribeReply first = DescribeProcessCommand.BuildPagedReply(process, "process", null, null,
			"describe-business-process", out _);
		DescribeProcessCommand.DescribeReply[] parts = [.. Enumerable.Range(1, first.Parts).Select(part =>
			DescribeProcessCommand.BuildPagedReply(process, "process", null, part, "describe-business-process", out _))];

		// Assert
		refusal.Should().BeNull(because: "process is a supported mode");
		JsonNode view = JsonNode.Parse(reply)!;
		view["methods"]!.GetValue<string>().Should().HaveLength(30_000,
			because: "the method source is reachable through MCP nowhere else, so the view may not drop it");
		view["omitted"].Should().BeNull(because: "nothing leaves the process view");
		view["unattachedFlows"]!.AsArray().Should().ContainSingle(
			because: "a flow whose endpoints name no element appears in no element view, so the process view carries it");
		first.Parts.Should().BeGreaterThan(1, because: "anti-vacuity: this view is over the inline line");
		first.Marker.Should().StartWith($"PART 1/{first.Parts} of mode=process: ",
			because: "the marker names the mode whose reply is paged");
		string.Concat(parts.Select(part => part.Body)).Should().Be(reply,
			because: "the parts are consecutive slices of the exact view");
		parts.Should().OnlyContain(part => Clio.Command.McpServer.McpResultSize.OfCommandReply(part.Marker, part.Body)
				<= Clio.Command.ProcessModel.ProcessDigest.AutoSummaryThresholdBytes,
			because: "no describe-business-process reply may exceed the inline budget");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-103023: mode=versions returns the version standing and family list, with no graph.")]
	public void BuildReply_ShouldReturnTheVersionList_WhenModeIsVersions() {
		// Arrange
		DescribeProcessResult process = Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
			Clio.Tests.Command.ProcessModel.ProcessDigestTests.LargeFixture);

		// Act
		JsonNode reply = JsonNode.Parse(DescribeProcessCommand.BuildReply(process, "versions", null, out _))!;

		// Assert
		reply["mode"]!.GetValue<string>().Should().Be("versions", because: "the reply names its mode");
		reply["versions"]!.AsArray().Should().HaveCount(3, because: "the captured family has three members");
		reply["activeVersionName"]!.GetValue<string>().Should().Be("UsrReqHnd0925170438ReqHandlingCustom1",
			because: "the version view names what runs");
		reply["checksum"].Should().NotBeNull(because: "the version view carries the read schema's checksum");
		reply["elements"].Should().BeNull(because: "the version view carries no graph");
	}

	[TestCase("bogus", null)]
	[TestCase("element", null)]
	[TestCase("summary", "ReadContact")]
	[TestCase("versions", "ReadContact")]
	[Category("Unit")]
	[Description("ENG-103023: refuses an unknown mode, element mode without a name, and an element combined with a mode that is not its own or full - before any read of the environment.")]
	public void Execute_ShouldRefuseABadModeWithoutReading(string mode, string element) {
		// Arrange
		DescribeProcessOptions options = new() {
			Environment = "dev", ProcessName = "UsrProcess", Mode = mode, Element = element
		};

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1, because: "a malformed mode request is the caller's error");
		_describer.DidNotReceiveWithAnyArgs().Describe(default, default);
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("mode")));
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-103023: element=<name> for a name the process lacks fails and lists the names it has, so the next call can be right.")]
	public void Execute_ShouldListTheElements_WhenTheRequestedElementIsMissing() {
		// Arrange
		_describer.Describe(Arg.Any<ProcessIdentity>(), Arg.Any<string>())
			.Returns(Clio.Tests.Command.ProcessModel.ProcessDigestTests.LoadFixture(
				Clio.Tests.Command.ProcessModel.ProcessDigestTests.SmallFixture));

		// Act
		int result = _command.Execute(new DescribeProcessOptions {
			Environment = "dev", ProcessName = "UsrProcess", Element = "NoSuchStep"
		});

		// Assert
		result.Should().Be(1, because: "there is no such element to return");
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("NoSuchStep")
			&& text.Contains("ReadContact")));
	}
}
