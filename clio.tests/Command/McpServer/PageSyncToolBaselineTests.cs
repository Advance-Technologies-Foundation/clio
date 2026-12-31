using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageSyncToolBaselineTests
{
	private const string SchemaUId = "test-uid";
	private const string SchemaName = "UsrTodo_FormPage";
	private const string SchemaDirPath = "/ws/.clio-pages/UsrTodo_FormPage";
	private const string MetaPath = SchemaDirPath + "/meta.json";
	private const string BodyPath = SchemaDirPath + "/body.js";
	private const string BundlePath = SchemaDirPath + "/bundle.json";

	private const string VerifiedChecksum = "verify-checksum";
	private const string PreviousBody = "define('TestPage', [], function() { return 'previous-generation'; });";
	private const string CompetingWriterBody = "define('TestPage', [], function() { return 'competing-generation'; });";
	private const string CompetingWriterChecksum = "competing-writer-checksum";

	private const string ValidPageBody = "define('TestPage', /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, " +
		"function(/**SCHEMA_ARGS*//**SCHEMA_ARGS*/) { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/{}/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/{}/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private static IPageDesignerHierarchyClient CreateHierarchyClient() {
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("test-pkg-uid");
		hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid").Returns([
			new PageDesignerHierarchySchema { UId = SchemaUId, Name = SchemaName, PackageUId = "test-pkg-uid" }
		]);
		return hierarchyClient;
	}

	/// <summary>
	/// Builds a PageUpdateCommand whose SelectQuery stub distinguishes the byUId checksum query
	/// from the by-name metadata query, dequeuing <paramref name="checksumResponses"/> for the
	/// former so the conflict check and the post-save refresh can return different values.
	/// </summary>
	private static PageUpdateCommand CreateUpdateCommand(params string[] checksumResponses) =>
		CreateUpdateCommandWithClient(out _, checksumResponses);

	/// <summary>
	/// The same as <see cref="CreateUpdateCommand"/>, and hands back the application client so a test can
	/// count the SaveSchema posts.
	/// </summary>
	private static PageUpdateCommand CreateUpdateCommandWithClient(out IApplicationClient applicationClient,
		params string[] checksumResponses) {
		applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		Queue<string> checksumQueue = new(checksumResponses);
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => checksumQueue.Count > 0 ? checksumQueue.Dequeue() : """{"success": false}""");
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success": true, "rows": [{"UId": "{{SchemaUId}}"}]}""");
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("GetSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true, "schema": {"body": "original"} }""");
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		// A require-checksum save is sent non-replayable (ENG-108457 review).
		applicationClient.ExecuteNonReplayablePostRequest(
				Arg.Is<string>(url => url.Contains("SaveSchema")),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": true}""");
		return new PageUpdateCommand(
			applicationClient, serviceUrlBuilder, Substitute.For<ILogger>(), Substitute.For<IPageBaselineGuard>(), new PersistedResourceKeyReader(), CreateHierarchyClient(), viewConfigApplierFactory: () => Substitute.For<IJsonDiffApplier>());
	}

	private static string ChecksumRow(string checksum) =>
		$$"""{"success": true, "rows": [{"Checksum": "{{checksum}}", "ModifiedOn": "2026-06-12T09:00:00"}]}""";

	private static PageSyncTool CreateTool(PageUpdateCommand updateCommand, MockFileSystem fileSystem,
		PageGetCommand getCommand = null, IInterprocessFileGate fileGate = null) {
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<PageUpdateCommand>(Arg.Any<PageUpdateOptions>()).Returns(updateCommand);
		if (getCommand != null) {
			commandResolver.Resolve<PageGetCommand>(Arg.Any<PageGetOptions>()).Returns(getCommand);
		}
		// The baseline guard stays UNGATED even when a gate is supplied: only the tool's own
		// .clio-pages writes are under test here, and routing the guard's pre-save read through the same
		// gate double would consume a one-shot interleaving trigger before the verify publication runs.
		return new PageSyncTool(
			commandResolver, fileSystem,
			Substitute.For<IMobileComponentInfoCatalog>(),
			Substitute.For<IComponentInfoCatalog>(),
			new PageBaselineGuard(fileSystem), new PersistedResourceKeyReader(), new PageDataSourceReferenceValidator(new PageSchemaBodyParser()),
			fileGate: fileGate);
	}

	private static MockFileSystem CreateFileSystemWithBaseline(string checksum, string environmentName = "dev") {
		MockFileSystem fileSystem = new();
		fileSystem.AddFile(MetaPath, new MockFileData(JsonSerializer.Serialize(new PageMetaFileModel {
			FetchedAt = "2026-06-12T10:00:00Z",
			Page = new PageMetadataInfo { SchemaName = SchemaName },
			Baseline = new PageBaselineInfo {
				SchemaName = SchemaName,
				EnvironmentName = environmentName,
				EditableSchemaExists = true,
				EditableSchemaUId = SchemaUId,
				Checksum = checksum,
				ModifiedOn = "raw",
				CapturedAt = "2026-06-12T10:00:00Z"
			}
		})));
		return fileSystem;
	}

	[Test]
	[Description("sync-pages must fail a stale-baseline page with a per-page conflict while the rest of the batch continues.")]
	public async Task SyncPages_ShouldReturnConflictPerPage_WhenBaselineChecksumStale() {
		// Arrange
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("baseline-checksum");
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("server-checksum"));
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput(SchemaName, ValidPageBody),
				new PageSyncPageInput("UsrOther_FormPage", ValidPageBody)
			],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Success.Should().BeFalse(because: "one page in the batch hit an external-modification conflict");
		response.Pages[0].Conflict.Should().BeTrue(because: "the stale-baseline page must surface the conflict marker");
		response.Pages[0].ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMismatch,
			because: "the server checksum differs from the stored baseline");
		response.Pages[0].Error.Should().Contain("Re-run get-page",
			because: "the per-page error must guide the agent to reload and rebase");
		response.Pages[1].Success.Should().BeTrue(because: "a conflict on one page must not abort the rest of the batch");
		response.Pages[1].Conflict.Should().BeFalse(because: "the second page has no baseline and therefore no conflict");
		response.Pages[0].ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckApplied,
			because: "the refused page was compared with its baseline (ENG-103711)");
		response.Pages[1].ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckNotApplied,
			because: "a page without a baseline was saved without a comparison, and the per-page result must say so");
	}

	[Test]
	[Description("sync-pages must honor the per-page force flag, overwriting despite a stale baseline and refreshing it from the post-save checksum.")]
	public async Task SyncPages_ShouldOverwriteAndRefreshBaseline_WhenPerPageForceTrue() {
		// Arrange
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("baseline-checksum");
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("fresh-after-save"));
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody, Force: true)],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: "per-page force=true deliberately bypasses the conflict check");
		response.Pages[0].ConflictCheck.Should().Be(PageUpdateResponse.ConflictCheckNotApplied,
			because: "a forced save is not compared with any baseline (ENG-103711)");
		PageMetaFileModel meta = JsonSerializer.Deserialize<PageMetaFileModel>(fileSystem.GetFile(MetaPath).TextContents);
		meta.Baseline.Checksum.Should().Be("fresh-after-save",
			because: "after a forced overwrite the baseline must track the new server state");
	}

	[Test]
	[Description("sync-pages without verify must refresh the meta.json baseline from the post-save checksum when the baseline matched.")]
	public async Task SyncPages_ShouldRefreshBaselineFromNewChecksum_WhenVerifyFalse() {
		// Arrange
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("match");
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("match"), ChecksumRow("fresh-2"));
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody)],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: "a matching baseline allows the save to proceed");
		PageMetaFileModel meta = JsonSerializer.Deserialize<PageMetaFileModel>(fileSystem.GetFile(MetaPath).TextContents);
		meta.Baseline.Checksum.Should().Be("fresh-2",
			because: "consecutive syncs in the same session must compare against the post-save checksum");
		meta.FetchedAt.Should().Be("2026-06-12T10:00:00Z",
			because: "the refresh must not touch the get-page snapshot fields");
	}

	[Test]
	[Description("CHARACTERIZATION, not a pin of the issue #1538 fix: sync-pages exposes no target-package-uid / target-schema-uid, so the selector branch that issue changes is unreachable from this tool and the ConditionalBaselineApplied half of the shared refresh gate is never exercised here. What this does pin is that a PINNED per-page save still refreshes meta.json through the refreshBaseline half - the property whose loss would reproduce the same symptom on this writer.")]
	public async Task SyncPages_ShouldRefreshBaseline_WhenThePageCarriesAPinnedChecksum() {
		// Arrange — the on-disk baseline is deliberately STALE; only the per-page pin matches the server,
		// so the refresh can only be attributed to the pinned path.
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("stale-on-disk");
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("server-checksum"), ChecksumRow("fresh-after-pinned-save"));
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody, Checksum: "server-checksum")],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(
			because: "the pin matches the server, so the stale on-disk baseline must not veto the save");
		PageMetaFileModel meta = JsonSerializer.Deserialize<PageMetaFileModel>(fileSystem.GetFile(MetaPath).TextContents);
		meta.Baseline.Checksum.Should().Be("fresh-after-pinned-save",
			because: "leaving the superseded checksum on disk is exactly what makes the caller's next unpinned sync conflict with its own previous save");
	}

	[Test]
	[Description("sync-pages must drop the baseline when the post-save checksum query fails (fail toward no-check).")]
	public async Task SyncPages_ShouldDropBaseline_WhenPostSaveChecksumUnavailable() {
		// Arrange
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("match");
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("match"), """{"success": false}""");
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody)],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: "a failed post-save metadata query must not fail the save");
		PageMetaFileModel meta = JsonSerializer.Deserialize<PageMetaFileModel>(fileSystem.GetFile(MetaPath).TextContents);
		meta.Baseline.Should().BeNull(
			because: "a stale baseline must be removed so the next sync skips the check instead of false-conflicting");
	}

	[Test]
	[Description("sync-pages with verify=true and a page file that is a link: the save landed, so the page succeeds, the read-back is not written through the link, and a warning names it.")]
	public async Task SyncPages_ShouldWarnAndNotWriteTheReadBack_WhenAPageFileIsALink() {
		// Arrange
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("match");
		fileSystem.AddFile("/outside/body.js", new MockFileData("outside"));
		fileSystem.File.CreateSymbolicLink(BodyPath, "/outside/body.js");
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("match"));
		PageGetCommand getCommand = CreateGetCommandWithChecksum("verify-checksum");
		PageSyncTool tool = CreateTool(updateCommand, fileSystem, getCommand);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody)],
			Validate: false,
			Verify: true,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(
			because: "the save already landed on the server; a failed page would invite a second save or a force");
		response.Pages[0].VerifiedBodyFile.Should().BeNull(because: "nothing was written through the link");
		response.Pages[0].Validation.Warnings.Should().Contain(
			warning => warning.Contains("read-back was not written") && warning.Contains("symbolic link"),
			because: "the agent must learn why the read-back and baseline were not refreshed");
		fileSystem.GetFile("/outside/body.js").TextContents.Should().Be("outside",
			because: "the file the link points at must not be rewritten");
	}

	[Test]
	[Description("sync-pages with verify=true must write a fresh meta.json (with the verify-time baseline) next to the verified body.js.")]
	public async Task SyncPages_ShouldRewriteMetaJsonBaseline_WhenVerifyTrue() {
		// Arrange
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("match");
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("match"));
		PageGetCommand getCommand = CreateGetCommandWithChecksum("verify-checksum");
		PageSyncTool tool = CreateTool(updateCommand, fileSystem, getCommand);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody)],
			Validate: false,
			Verify: true,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: "the verified save must succeed");
		response.Pages[0].VerifiedBodyFile.Should().NotBeNull(because: "verify=true writes the read-back body to disk");
		PageMetaFileModel meta = JsonSerializer.Deserialize<PageMetaFileModel>(fileSystem.GetFile(MetaPath).TextContents);
		meta.Baseline.Should().NotBeNull(because: "the verify path must rewrite the full meta.json including the baseline");
		meta.Baseline.Checksum.Should().Be("verify-checksum",
			because: "the baseline must reflect the post-save state captured by the verify read-back, fixing the stale-baseline gap");
		meta.FetchedAt.Should().NotBe("2026-06-12T10:00:00Z",
			because: "verify rewrites the whole meta.json snapshot with a fresh fetch timestamp");
	}

	internal static PageGetCommand CreateGetCommandWithChecksum(string checksum) {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Is<string>(body => body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(ChecksumRow(checksum));
		applicationClient.ExecutePostRequest(
				Arg.Is<string>(url => url.Contains("SelectQuery")),
				Arg.Is<string>(body => !body.Contains("byUId")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject {
				["success"] = true,
				["rows"] = new JArray {
					new JObject {
						["Name"] = SchemaName,
						["UId"] = SchemaUId,
						["PackageUId"] = "test-pkg-uid",
						["PackageName"] = "UsrPkg",
						["ParentSchemaName"] = "BaseModulePage",
						["SchemaType"] = 9
					}
				}
			}.ToString());
		IPageDesignerHierarchyClient hierarchyClient = Substitute.For<IPageDesignerHierarchyClient>();
		hierarchyClient.GetDesignPackageUId(SchemaUId).Returns("test-pkg-uid");
		hierarchyClient.GetParentSchemas(SchemaUId, "test-pkg-uid")
			.Returns([
				new PageDesignerHierarchySchema {
					UId = SchemaUId,
					Name = SchemaName,
					PackageUId = "test-pkg-uid",
					PackageName = "UsrPkg",
					SchemaVersion = 1,
					Body = ValidPageBody
				}
			]);
		return new PageGetCommand(
			applicationClient,
			serviceUrlBuilder,
			Substitute.For<ILogger>(),
			hierarchyClient,
			new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			CreatePassthroughPageFileWriter(), Substitute.For<IPageLayerInspector>());
	}

	[Test]
	[Description("A competing writer that replaces the whole schema directory in the gap between sync-pages' verified body write and its meta write must not be able to leave body.js and meta.json describing different generations.")]
	public async Task SyncPages_ShouldPublishTheVerifiedBodyAndItsBaselineTogether_WhenAnotherWriterReplacesTheSchemaDirectory() {
		// Arrange — the competing writer publishes a COMPLETE, different generation, the way get-page
		// does: it swaps the schema directory wholesale rather than editing files inside it.
		MockFileSystem fileSystem = CreateFileSystemWithPublishedPage();
		OneShotInterleavingFileGate fileGate = new(() => ReplaceSchemaDirectory(fileSystem));
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("match"));
		PageGetCommand getCommand = CreateGetCommandWithChecksum(VerifiedChecksum);
		PageSyncTool tool = CreateTool(updateCommand, fileSystem, getCommand, fileGate);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody)],
			Validate: false,
			Verify: true,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: "a concurrent local writer must not fail a save that landed on the server");
		response.Pages[0].VerifiedBodyFile.Should().NotBeNull(
			because: "the verify publication must actually have run for the pairing below to be evidence of anything");
		string body = fileSystem.GetFile(BodyPath).TextContents;
		PageMetaFileModel meta = JsonSerializer.Deserialize<PageMetaFileModel>(fileSystem.GetFile(MetaPath).TextContents);
		bool bodyIsFromVerify = body == ValidPageBody;
		bool metaIsFromVerify = meta.Baseline?.Checksum == VerifiedChecksum;
		metaIsFromVerify.Should().Be(bodyIsFromVerify,
			because: "a baseline captured against one generation of body.js while the other generation sits beside it is exactly the stale-or-false conflict signal the baseline exists to prevent — the pair must be published without a gap another writer can enter");
	}

	[Test]
	[Description("sync-pages must publish the verified body and its refreshed baseline under ONE interprocess gate acquisition, so no other writer can interleave between them.")]
	public async Task SyncPages_ShouldTakeTheSchemaGateOnce_WhenPublishingTheVerifiedReadBack() {
		// Arrange
		MockFileSystem fileSystem = CreateFileSystemWithPublishedPage();
		OneShotInterleavingFileGate fileGate = new(() => { });
		PageUpdateCommand updateCommand = CreateUpdateCommand(ChecksumRow("match"));
		PageGetCommand getCommand = CreateGetCommandWithChecksum(VerifiedChecksum);
		PageSyncTool tool = CreateTool(updateCommand, fileSystem, getCommand, fileGate);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody)],
			Validate: false,
			Verify: true,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: "the verified save must succeed for its gate usage to be meaningful");
		fileGate.TopLevelAcquisitions.Should().Be(1,
			because: "every additional acquisition is a window in which a concurrent get-page can replace the schema directory between the body write and the meta write");
	}

	/// <summary>
	/// A complete, previously published <c>.clio-pages/{schema}/</c> tree: the three files a finished
	/// get-page leaves, with a baseline whose checksum matches what the update path will read back, so
	/// the save proceeds instead of raising a conflict.
	/// </summary>
	private static MockFileSystem CreateFileSystemWithPublishedPage() {
		MockFileSystem fileSystem = CreateFileSystemWithBaseline("match");
		fileSystem.AddFile(BodyPath, new MockFileData(PreviousBody));
		fileSystem.AddFile(BundlePath, new MockFileData("{\"name\":\"previous-generation\"}"));
		return fileSystem;
	}

	/// <summary>
	/// Publishes a whole other generation over the schema directory, mirroring how
	/// <c>PageFileWriter</c> publishes: the previous tree is replaced, not merged into.
	/// </summary>
	private static void ReplaceSchemaDirectory(MockFileSystem fileSystem) {
		// Normalised the way the sibling kill-safety fixture does, so the directory op is separator-agnostic.
		fileSystem.Directory.Delete(fileSystem.Path.GetFullPath(SchemaDirPath), recursive: true);
		fileSystem.AddFile(BodyPath, new MockFileData(CompetingWriterBody));
		fileSystem.AddFile(BundlePath, new MockFileData("{\"name\":\"competing-generation\"}"));
		fileSystem.AddFile(MetaPath, new MockFileData(JsonSerializer.Serialize(new PageMetaFileModel {
			FetchedAt = "2026-08-19T00:00:00.0000000Z",
			Page = new PageMetadataInfo { SchemaName = SchemaName },
			Baseline = new PageBaselineInfo {
				SchemaName = SchemaName,
				EnvironmentName = "dev",
				EditableSchemaExists = true,
				EditableSchemaUId = SchemaUId,
				Checksum = CompetingWriterChecksum,
				ModifiedOn = "raw",
				CapturedAt = "2026-08-19T00:00:00.0000000Z"
			}
		})));
	}

	private static IPageFileWriter CreatePassthroughPageFileWriter() {
		IPageFileWriter writer = Substitute.For<IPageFileWriter>();
		writer.WritePageFiles(
				Arg.Any<PageGetResponse>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
			.Returns(callInfo => callInfo.Arg<PageGetResponse>());
		return writer;
	}

	[Test]
	[Description("ENG-108457: a per-page require-checksum save in sync-pages is refused with a checksum-missing conflict when the page has no checksum baseline.")]
	public async Task SyncPages_ShouldReturnChecksumMissingConflict_WhenRequireChecksumAndNoBaseline() {
		// Arrange
		MockFileSystem fileSystem = new();
		PageUpdateCommand updateCommand = CreateUpdateCommand();
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody, RequireChecksum: true)],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(because: "require-checksum forbids an unchecked save");
		response.Pages[0].Conflict.Should().BeTrue(because: "the refusal is a per-page conflict");
		response.Pages[0].ConflictDetails.Reason.Should().Be(PageConflictReasons.ChecksumMissing,
			because: "the page had neither a checksum nor a .clio-pages baseline");
	}

	[Test]
	[Description("ENG-108457: a per-page require-checksum save in sync-pages that still matches right before the save reports conflict-guarantee recheck-before-save.")]
	public async Task SyncPages_ShouldReportTheGuarantee_WhenRequireChecksumAndTheChecksumMatches() {
		// Arrange
		MockFileSystem fileSystem = new();
		PageUpdateCommand updateCommand = CreateUpdateCommand(
			ChecksumRow("server-checksum"), ChecksumRow("server-checksum"), ChecksumRow("fresh-after-save"));
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody, Checksum: "server-checksum", RequireChecksum: true)],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeTrue(because: "both checksum reads matched the pin");
		response.Pages[0].ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeRecheckBeforeSave,
			because: "the per-page result must state the guarantee the save got");
	}

	[Test]
	[Description("ENG-108457: a sync-pages page that combines require-checksum with force is refused on its own - no SaveSchema for it - while the next page of the batch is still saved.")]
	public async Task SyncPages_ShouldRefuseOnlyThePage_WhenItCombinesRequireChecksumWithForce() {
		// Arrange
		MockFileSystem fileSystem = new();
		PageUpdateCommand updateCommand = CreateUpdateCommandWithClient(out IApplicationClient applicationClient);
		PageSyncTool tool = CreateTool(updateCommand, fileSystem);
		PageSyncArgs args = new(
			"dev",
			[
				new PageSyncPageInput(SchemaName, ValidPageBody, Force: true, RequireChecksum: true),
				new PageSyncPageInput("UsrOther_FormPage", ValidPageBody)
			],
			Validate: false,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(because: "force would skip the check require-checksum demands");
		response.Pages[0].Error.Should().Be(PageUpdateCommand.RequireChecksumWithForceError,
			because: "the caller must learn the pair is invalid, not see a conflict it cannot resolve");
		response.Pages[1].Success.Should().BeTrue(because: "one refused page must not stop the rest of the batch");
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
		applicationClient.DidNotReceive().ExecuteNonReplayablePostRequest(
			Arg.Is<string>(url => url.Contains("SaveSchema")),
			Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ENG-108457: when a require-checksum page is saved but the verify read-back fails, the failed per-page result still carries conflict-guarantee - the save did happen under that guarantee.")]
	public async Task SyncPages_ShouldKeepTheGuarantee_WhenTheVerifyReadBackFails() {
		// Arrange
		MockFileSystem fileSystem = new();
		PageUpdateCommand updateCommand = CreateUpdateCommand(
			ChecksumRow("server-checksum"), ChecksumRow("server-checksum"), ChecksumRow("fresh-after-save"));
		PageSyncTool tool = CreateTool(updateCommand, fileSystem, CreateFailingGetCommand());
		PageSyncArgs args = new(
			"dev",
			[new PageSyncPageInput(SchemaName, ValidPageBody, Checksum: "server-checksum", RequireChecksum: true)],
			Validate: false,
			Verify: true,
			OutputDirectory: "/ws");

		// Act
		PageSyncResponse response = await tool.SyncPages(args);

		// Assert
		response.Pages[0].Success.Should().BeFalse(because: "the read-back after the save failed");
		response.Pages[0].Error.Should().StartWith("Page saved but verification failed",
			because: "this is the verify-failure branch, not a refused save");
		response.Pages[0].ConflictGuarantee.Should().Be(PageUpdateResponse.ConflictGuaranteeRecheckBeforeSave,
			because: "the save happened under the re-check, and the caller must still learn that");
	}

	internal static PageGetCommand CreateFailingGetCommand() {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>())
			.Returns(callInfo => "http://test" + callInfo.Arg<string>());
		serviceUrlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>())
			.Returns(ci => serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoutes[ci.Arg<ServiceUrlBuilder.KnownRoute>()]));
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success": false, "errorInfo": {"message": "read-back failed"}}""");
		return new PageGetCommand(
			applicationClient,
			serviceUrlBuilder,
			Substitute.For<ILogger>(),
			Substitute.For<IPageDesignerHierarchyClient>(),
			new PageSchemaBodyParser(),
			new PageBundleBuilder(() => new JsonDiffApplier(), () => new JsonPathDiffApplier()),
			CreatePassthroughPageFileWriter(), Substitute.For<IPageLayerInspector>());
	}
}
