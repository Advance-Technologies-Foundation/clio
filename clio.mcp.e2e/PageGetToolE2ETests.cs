using System.Text.Json;
using System.Text.RegularExpressions;
using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for the get-page MCP tool.
/// </summary>
[TestFixture]
[Category("McpE2E.Sandbox")]
[AllureNUnit]
[AllureFeature("get-page")]
[NonParallelizable]
public sealed class PageGetToolE2ETests : McpContractFixtureBase {
	private const string ToolName = PageGetTool.ToolName;
	private const string ApplicationCode = "AutoTestClioMcp";
	private const string SavePage = "ClioMcp_BlankPageToSave";

	[Test]
	[Description("Reads a selected real page and verifies that its current leaf and named design destination survive the MCP envelope and persisted metadata.")]
	[AllureTag(ToolName)]
	[AllureName("get-page distinguishes the current leaf from the design package")]
	public async Task PageGetTool_ShouldNameDesignPackage_WhenReadingSelectedPage() {
		// Arrange
		string? schemaName = Environment.GetEnvironmentVariable("CLIO_E2E_PACKAGE_PAGE");
		string? expectedName = Environment.GetEnvironmentVariable("CLIO_E2E_EXPECTED_DESIGN_PACKAGE");
		if (string.IsNullOrWhiteSpace(schemaName) || string.IsNullOrWhiteSpace(expectedName)) {
			Assert.Ignore("Set CLIO_E2E_PACKAGE_PAGE and independently discovered CLIO_E2E_EXPECTED_DESIGN_PACKAGE; run before and after its first replacing save.");
		}
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext context = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		string directory = CreateFixtureDirectory("page-package-metadata");

		// Act
		CallToolResult result = await context.Session.Client.CallToolAsync(ClioRunTool.ToolName,
			new Dictionary<string, object?> {
				["command"] = ToolName,
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["environment-name"] = context.EnvironmentName,
					["output-directory"] = directory
				}
			}, cancellationToken: context.CancellationTokenSource.Token);
		PageGetResponse response = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(result);

		// Assert
		AllureApi.Step("Assert a normal MCP result", () => result.IsError.Should().NotBeTrue(
			because: "the selected page must be readable through real MCP"));
		AllureApi.Step("Assert page read success", () => response.Success.Should().BeTrue(
			because: $"package metadata must not prevent a page read: {response.Error}"));
		AllureApi.Step("Assert page metadata exists", () => response.Page.Should().NotBeNull(
			because: "the compact envelope must identify both packages"));
		AllureApi.Step("Assert current leaf alias", () => response.Page.CurrentLeafPackageName.Should().Be(response.Page.PackageName,
			because: "the new alias preserves the existing packageName contract"));
		AllureApi.Step("Assert independently known destination", () => response.Page.DesignPackageName.Should().Be(expectedName,
			because: "the destination must match independent platform metadata, not merely contain a leaf name"));
		using JsonDocument metadata = JsonDocument.Parse(File.ReadAllText(response.Files.MetaFile));
		JsonElement page = metadata.RootElement.GetProperty("page");
		AllureApi.Step("Assert persisted current leaf", () => page.GetProperty("currentLeafPackageName").GetString().Should().Be(response.Page.PackageName,
			because: "the on-disk alias must describe the same leaf as the MCP envelope"));
		AllureApi.Step("Assert persisted destination", () => page.GetProperty("designPackageName").GetString().Should().Be(response.Page.DesignPackageName,
			because: "the on-disk destination must retain the virtual package name"));
	}

	[Test]
	[Description("Advertises get-page MCP tool in the server tool list so callers can discover it.")]
	[AllureTag(ToolName)]
	[AllureName("get-page tool is advertised by the MCP server")]
	[AllureDescription("Verifies that get-page appears in the MCP server tool manifest.")]
	public async Task PageGetTool_Should_Be_Listed_By_MCP_Server() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));

		// Act
		IList<McpClientTool> tools = await arrangeContext.Session.ListToolsAsync(arrangeContext.CancellationTokenSource.Token);
		IEnumerable<string> toolNames = tools.Select(tool => tool.Name);

		// Assert
		toolNames.Should().Contain(ToolName,
			because: "get-page must be advertised so MCP callers can discover the bundle reader");
	}

	[Test]
	[Description("Reads the seeded Freedom UI page ClioMcp_BlankPageToSave via get-page and verifies update-page dry-run accepts the same body unchanged.")]
	[AllureTag(ToolName)]
	[AllureName("get-page raw body round-trips through update-page dry-run")]
	[AllureDescription("Uses the real clio MCP server to call get-page for the seeded page ClioMcp_BlankPageToSave in AutoTestClioMcp, reads the materialized body from disk, sends it back through update-page in dry-run mode, and verifies that the dry-run accepts the unchanged body so the read and write formats stay in sync.")]
	public async Task PageGetTool_Should_Return_Bundle_And_Support_DryRun_RoundTrip() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));

		// Act 1: get-page reads the seeded page's body to disk
		CallToolResult getResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = SavePage,
					["environment-name"] = arrangeContext.EnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);

		// Assert get-page succeeded and materialized a non-empty body
		getResult.IsError.Should().NotBeTrue(
			because: $"get-page should return a structured payload for the seeded page '{SavePage}' before the round-trip can run");
		getResponse.Success.Should().BeTrue(
			because: $"get-page must succeed for the seeded page '{SavePage}' in '{ApplicationCode}'. Error: {getResponse.Error}");
		getResponse.Files.Should().NotBeNull(
			because: "successful get-page calls must return the materialized file paths");
		getResponse.Files.BodyFile.Should().NotBeNullOrWhiteSpace(
			because: "the round-trip needs a body-file path to read the raw body from disk");
		File.Exists(getResponse.Files.BodyFile).Should().BeTrue(
			because: "get-page must materialize body.js on disk for update-page reuse");
		string body = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
		body.Should().NotBeNullOrWhiteSpace(
			because: "the round-trip is only meaningful if get-page returns a non-empty body");

		// Act 2: update-page dry-run consumes the same body unchanged
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			PageUpdateTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = SavePage,
					["body"] = body,
					["dry-run"] = true,
					["environment-name"] = arrangeContext.EnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse updateResponse = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert update-page dry-run accepted the unchanged body
		updateResult.IsError.Should().NotBeTrue(
			because: "the round-trip body should produce a structured update-page response instead of a transport-level error");
		updateResponse.Success.Should().BeTrue(
			because: $"update-page dry-run must accept the body get-page produced for '{SavePage}', confirming get-page output is valid update-page input. Error: {updateResponse.Error}");
		updateResponse.Error.Should().BeNullOrWhiteSpace(
			because: "a successful dry-run should not include an error payload");
	}

	[Test]
	[Description("Fetches a real page to a custom output directory and validates the returned bodyFile without inlining its contents.")]
	[AllureTag(ToolName)]
	[AllureTag(PageValidateTool.ToolName)]
	[AllureName("get-page bodyFile round-trips through validate-page")]
	[AllureDescription("Uses a reachable Creatio environment to fetch the seeded page beneath an explicit output-directory, then passes the exact returned files.bodyFile path to validate-page over stdio MCP.")]
	public async Task PageGetTool_ShouldSupportValidatePage_WhenCustomOutputDirectoryReturnsBodyFile() {
		// Arrange
		McpE2ESettings settings = AllureApi.Step("Arrange MCP settings", () => {
			McpE2ESettings result = TestConfiguration.Load();
			result.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
			return result;
		});
		await using ArrangeContext arrangeContext = await AllureApi.Step(
			"Start a real stdio MCP session",
			async () => await ArrangeAsync(settings, TimeSpan.FromMinutes(3)));
		string outputDirectory = AllureApi.Step(
			"Create a custom output directory",
			() => CreateFixtureDirectory("get-page-validate-page-round-trip"));

		// Act
		CallToolResult getResult = await AllureApi.Step(
			"Fetch the seeded page into the custom output directory",
			async () => await arrangeContext.Session.Client.CallToolAsync(
				ClioRunTool.ToolName,
				new Dictionary<string, object?> {
					["command"] = ToolName,
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = SavePage,
						["environment-name"] = arrangeContext.EnvironmentName,
						["output-directory"] = outputDirectory
					}
				},
				cancellationToken: arrangeContext.CancellationTokenSource.Token));
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
		CallToolResult validateResult = await AllureApi.Step(
			"Validate the exact returned bodyFile",
			async () => await arrangeContext.Session.Client.CallToolAsync(
				ClioRunTool.ToolName,
				new Dictionary<string, object?> {
					["command"] = PageValidateTool.ToolName,
					["args"] = new Dictionary<string, object?> {
						["body-file"] = getResponse.Files?.BodyFile
					}
				},
				cancellationToken: arrangeContext.CancellationTokenSource.Token));
		PageValidateResponse validateResponse =
			EntitySchemaStructuredResultParser.Extract<PageValidateResponse>(validateResult);

		// Assert
		AllureApi.Step("Assert get-page returned a normal result", () => getResult.IsError.Should().NotBeTrue(
			because: "the real page read must complete before validating its materialized body"));
		AllureApi.Step("Assert get-page succeeded", () => getResponse.Success.Should().BeTrue(
			because: $"get-page must fetch the seeded page from '{arrangeContext.EnvironmentName}'. Error: {getResponse.Error}"));
		AllureApi.Step("Assert file metadata is present", () => getResponse.Files.Should().NotBeNull(
			because: "the file-based validation handoff needs get-page file metadata"));
		AllureApi.Step("Assert the custom output directory was honored", () => getResponse.Files!.BodyFile.Should().StartWith(outputDirectory,
			because: "get-page must honor the explicit output-directory used by the reported workflow"));
		AllureApi.Step("Assert bodyFile exists", () => File.Exists(getResponse.Files.BodyFile).Should().BeTrue(
			because: "validate-page must receive a real file created by get-page"));
		AllureApi.Step("Assert validate-page returned a normal result", () => validateResult.IsError.Should().NotBeTrue(
			because: "the returned bodyFile should bind through the real MCP transport"));
		AllureApi.Step("Assert the fetched page is valid", () => validateResponse.Valid.Should().BeTrue(
			because: "validate-page must read and validate the exact body file get-page returned"));
		AllureApi.Step("Assert validation has no errors", () => validateResponse.Validation.Errors.Should().BeNullOrEmpty(
			because: "the seeded page body fetched from Creatio should pass client-side validation"));
	}

	[Test]
	[Description("Fetches a real page into an output directory whose .clio-pages folder is a link, and verifies that get-page refuses it and leaves the folder the link points at unchanged.")]
	[AllureTag(ToolName)]
	[AllureName("get-page refuses a .clio-pages folder that is a link")]
	[AllureDescription("Plants .clio-pages as a symbolic link (a junction on Windows) to a folder outside the output directory, fetches the seeded page over stdio MCP, and asserts a failed result that names the link, with nothing written into the linked folder.")]
	public async Task PageGetTool_ShouldRefuse_WhenTheClioPagesFolderIsALink() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext context = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		string fixture = CreateFixtureDirectory("get-page-linked-clio-pages");
		string outputDirectory = Path.Combine(fixture, "ws");
		string outside = Path.Combine(fixture, "outside");
		Directory.CreateDirectory(outputDirectory);
		Directory.CreateDirectory(outside);
		File.WriteAllText(Path.Combine(outside, "keep.txt"), "outside");
		string link = Path.Combine(outputDirectory, ".clio-pages");
		AllureApi.Step("Plant .clio-pages as a link to a folder outside the output directory",
			() => CreateDirectoryLink(link, outside));
		// The seeded page by default; CLIO_E2E_LINK_PAGE names another page for a site that lacks the seed.
		string schemaName = Environment.GetEnvironmentVariable("CLIO_E2E_LINK_PAGE") is { Length: > 0 } named
			? named
			: SavePage;

		// Act
		CallToolResult result = await context.Session.Client.CallToolAsync(ClioRunTool.ToolName,
			new Dictionary<string, object?> {
				["command"] = ToolName,
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = schemaName,
					["environment-name"] = context.EnvironmentName,
					["output-directory"] = outputDirectory
				}
			}, cancellationToken: context.CancellationTokenSource.Token);
		PageGetResponse response = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(result);

		// Assert
		AllureApi.Step("Assert get-page failed", () => response.Success.Should().BeFalse(
			because: "the page files would land outside the output directory through the link"));
		// An MCP reply redacts absolute paths, so the link is named relative to the output directory.
		AllureApi.Step("Assert the error names the link", () => response.Error.Should().Contain("'.clio-pages' in the output directory")
			.And.Contain("symbolic link, junction", because: "the user must learn which link to remove"));
		AllureApi.Step("Assert nothing was written through the link", () =>
			Directory.EnumerateFileSystemEntries(outside).Select(Path.GetFileName).Should().BeEquivalentTo(["keep.txt"],
				because: "get-page must not write, move or delete anything in the folder the link points at"));
	}

	// A junction on Windows, which any account may create; a symbolic link elsewhere.
	private static void CreateDirectoryLink(string link, string target) {
		if (!OperatingSystem.IsWindows()) {
			Directory.CreateSymbolicLink(link, target);
			return;
		}
		System.Diagnostics.ProcessStartInfo start = new("cmd.exe") { RedirectStandardError = true };
		foreach (string argument in new[] { "/c", "mklink", "/J", link, target }) {
			start.ArgumentList.Add(argument);
		}
		using System.Diagnostics.Process process = System.Diagnostics.Process.Start(start)!;
		string error = process.StandardError.ReadToEnd();
		process.WaitForExit();
		process.ExitCode.Should().Be(0, because: $"the junction is the test's setup: {error}");
	}

	[Test]
	[Description("Starts the real clio MCP server, resolves the seeded installed application AutoTestClioMcp and one of its pages, and verifies the structured get-page metadata contract for that page.")]
	[AllureTag(ToolName)]
	[AllureName("get-page returns stable metadata contract for a real page")]
	[AllureDescription("Uses the real clio MCP server to look up the seeded installed application AutoTestClioMcp and the first page in that application, and verifies the stable get-page metadata and raw-body contract for the seeded page.")]
	public async Task PageGetTool_Should_Return_Stable_Metadata_Contract_For_Real_Page() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		PageDiscoveryCandidate candidate = await ResolveSeededPageCandidateOrIgnoreAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			ApplicationCode);

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = candidate.Page.SchemaName,
					["environment-name"] = arrangeContext.EnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageGetResponse response = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(callResult);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "the seeded page should return a structured get-page payload instead of a transport-level error");
		response.Success.Should().BeTrue(
			because: "get-page should succeed for a seeded page in the seeded installed application");
		response.Page.Should().NotBeNull(
			because: "successful get-page calls should include page metadata");
		response.Page.SchemaName.Should().Be(candidate.Page.SchemaName,
			because: "get-page metadata should identify the same page selected through list-pages");
		response.Page.PackageName.Should().Be(candidate.Page.PackageName,
			because: "get-page metadata should preserve the owning package from list-pages");
		response.Bundle.Should().BeNull(
			because: "the MCP wrapper compacts successful get-page responses to file paths instead of returning inline bundle data");
		response.Raw.Should().BeNull(
			because: "the MCP wrapper compacts successful get-page responses to file paths instead of returning inline raw body data");
		response.Files.Should().NotBeNull(
			because: "successful get-page calls should return the written file paths for MCP clients");
		response.Files.BodyFile.Should().EndWith("body.js",
			because: "get-page should write the editable page body to body.js");
		response.Files.BundleFile.Should().EndWith("bundle.json",
			because: "get-page should write the merged bundle to bundle.json");
		response.Files.MetaFile.Should().EndWith("meta.json",
			because: "get-page should write the page metadata to meta.json");
		File.Exists(response.Files.BodyFile).Should().BeTrue(
			because: "get-page should materialize the editable page body on disk for update-page reuse");
		File.Exists(response.Files.BundleFile).Should().BeTrue(
			because: "get-page should materialize the merged bundle on disk for inspection");
		File.Exists(response.Files.MetaFile).Should().BeTrue(
			because: "get-page should materialize the metadata payload on disk for inspection");
		(await File.ReadAllTextAsync(response.Files.BodyFile)).Should().NotBeNullOrWhiteSpace(
			because: "body.js should contain the raw editable page body");
		response.Error.Should().BeNullOrWhiteSpace(
			because: "successful get-page calls should not include an error payload");
	}

	[TestCase(false)]
	[TestCase(null)]
	[Description("With include-operations=false - and, since ENG-103023, when the argument is omitted - get-page replaces page.ownBodySummary.viewConfigDiffOps with viewConfigDiffOpCounts in the MCP response, while meta.json on disk keeps the full operation list.")]
	[AllureTag(ToolName)]
	[AllureName("get-page returns operation counts instead of the operation list by default and when include-operations is false")]
	[AllureDescription("Reads the first page of the seeded application AutoTestClioMcp with include-operations=false and with the argument omitted, and verifies the response summary carries viewConfigDiffOpCounts and no viewConfigDiffOps, and meta.json still carries viewConfigDiffOps.")]
	public async Task PageGetTool_ShouldReturnOperationCounts_WhenIncludeOperationsIsFalseOrOmitted(bool? includeOperations) {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		PageDiscoveryCandidate candidate = await ResolveSeededPageCandidateOrIgnoreAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			ApplicationCode);

		Dictionary<string, object?> args = new() {
			["schema-name"] = candidate.Page.SchemaName,
			["environment-name"] = arrangeContext.EnvironmentName
		};
		if (includeOperations is not null) {
			args["include-operations"] = includeOperations;
		}

		// Act
		CallToolResult callResult = await AllureApi.Step(
			$"Act by reading the page with include-operations={includeOperations?.ToString() ?? "omitted"}",
			async () => await arrangeContext.Session.CallToolAsync(
				ToolName,
				new Dictionary<string, object?> { ["args"] = args },
				arrangeContext.CancellationTokenSource.Token));
		PageGetResponse response = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(callResult);
		// The typed summary defaults viewConfigDiffOps to an empty list, so absence is read from the wire JSON.
		JsonElement raw = EntitySchemaStructuredResultParser.Extract<JsonElement>(callResult);

		// Assert
		AllureApi.Step("Assert a structured tool result", () =>
			callResult.IsError.Should().NotBeTrue(
				because: "the seeded page should return a structured get-page payload instead of a transport-level error"));
		AllureApi.Step("Assert page read success", () =>
			response.Success.Should().BeTrue(
				because: $"get-page should succeed for a seeded page: {response.Error}"));
		JsonElement summary = AllureApi.Step("Assert the response carries the own-body summary", () => {
			raw.GetProperty("page").TryGetProperty("ownBodySummary", out JsonElement ownBodySummary).Should().BeTrue(
				because: "include-operations changes the content of the summary, not whether it is returned");
			return ownBodySummary;
		});
		AllureApi.Step("Assert the operation list is absent", () =>
			summary.TryGetProperty("viewConfigDiffOps", out _).Should().BeFalse(
				because: "include-operations=false leaves the per-operation list out of the MCP response"));
		AllureApi.Step("Assert the operation counts are present", () =>
			summary.TryGetProperty("viewConfigDiffOpCounts", out _).Should().BeTrue(
				because: "include-operations=false returns the number of operations per operation type instead of the list"));
		AllureApi.Step("Assert the operation counts are an object", () =>
			summary.GetProperty("viewConfigDiffOpCounts").ValueKind.Should().Be(JsonValueKind.Object,
				because: "the counts map each operation type to its number of operations"));
		using JsonDocument metadata = JsonDocument.Parse(await File.ReadAllTextAsync(response.Files.MetaFile));
		AllureApi.Step("Assert meta.json keeps the operation list", () =>
			metadata.RootElement.GetProperty("page").GetProperty("ownBodySummary")
				.TryGetProperty("viewConfigDiffOps", out _).Should().BeTrue(
					because: "meta.json on disk keeps the full operation list whatever the response carries"));
		AllureApi.Step("Assert meta.json operation list is an array", () =>
			metadata.RootElement.GetProperty("page").GetProperty("ownBodySummary").GetProperty("viewConfigDiffOps")
				.ValueKind.Should().Be(JsonValueKind.Array,
					because: "the persisted list holds one entry per viewConfigDiff operation"));
	}

	[Test]
	[Description("Reports readable failures when get-page is called with an invalid environment name.")]
	[AllureTag(ToolName)]
	[AllureName("get-page reports invalid environment failures")]
	[AllureDescription("Starts the real clio MCP server, invokes get-page with an unknown environment name, and verifies that the failure remains human-readable.")]
	public async Task PageGetTool_Should_Report_Invalid_Environment_Failure() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		string invalidEnvironmentName = $"missing-get-page-env-{Guid.NewGuid():N}";

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = "UsrMissing_FormPage",
					["environment-name"] = invalidEnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		bool structuredFailure = TryExtractFailure(callResult, out PageGetResponse? response)
			&& response is not null
			&& !response.Success;
		string serializedCallResult = JsonSerializer.Serialize(new {
			callResult.IsError,
			StructuredContent = callResult.StructuredContent,
			Content = callResult.Content
		});

		// Assert
		(callResult.IsError == true || structuredFailure).Should().BeTrue(
			because: "get-page should fail when the requested environment does not exist");
		serializedCallResult.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidEnvironmentName)}|environment.*not.*found|not found|error occurred invoking)",
			because: "the failure should explain that the requested environment is missing");
	}

	[Test]
	[Description("Rejects legacy list-pages selector aliasesbefore the server attempts unscoped page discovery.")]
	[AllureFeature(PageListTool.ToolName)]
	[AllureTag(PageListTool.ToolName)]
	[AllureName("list-pages rejects legacy app-code alias")]
	[AllureDescription("Starts the real clio MCP server, invokes list-pages with the deprecated app-code selector, and verifies that the tool returns a readable alias error instead of running an unscoped query.")]
	public async Task PageListTool_Should_Reject_Legacy_AppCode_Alias() {
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			PageListTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["app-code"] = "UsrTodoApp"
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageListResponse response = EntitySchemaStructuredResultParser.Extract<PageListResponse>(callResult);

		response.Success.Should().BeFalse(
			because: "legacy aliases should be rejected before list-pages can fall back to an unscoped query");
		response.Error.Should().Be("Rename: 'app-code' -> 'code'",
			because: "the MCP tool should direct callers to the canonical selector field using the centralized alias-rename format");
	}

	[Test]
	[Description("Starts the real clio MCP server, resolves the seeded installed application AutoTestClioMcp, and verifies that list-pages returns structured page summaries for that application.")]
	[AllureFeature(PageListTool.ToolName)]
	[AllureTag(PageListTool.ToolName)]
	[AllureName("list-pages returns structured page summaries")]
	[AllureDescription("Uses the real clio MCP server to look up the seeded installed application AutoTestClioMcp and verifies the structured list-pages summary envelope for that application.")]
	public async Task PageListTool_Should_Return_Structured_PageSummaries() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		ApplicationListItemEnvelope installedApplication = await SeededApplicationResolver.ResolveOrIgnoreAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			ApplicationCode);

		// Act
		PageListResponse response = await CallPageListAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			installedApplication.Code);

		// Assert
		response.Success.Should().BeTrue(
			because: $"list-pages should succeed for the seeded installed application. Error: {response.Error}");
		response.Pages.Should().NotBeNullOrEmpty(
			because: "the seeded application must expose at least one Freedom UI page so list-pages has something meaningful to verify");
		response.Count.Should().Be(response.Pages.Count,
			because: "list-pages should keep the explicit count aligned with the returned page collection");
		response.Pages.Should().OnlyContain(page =>
				!string.IsNullOrWhiteSpace(page.SchemaName)
				&& !string.IsNullOrWhiteSpace(page.PackageName),
			because: "every returned page summary should expose stable schema and package selectors");
	}

	[Test]
	[Description("Starts the real clio MCP server and verifies package-name page discovery using a package returned by the seeded application.")]
	[AllureFeature(PageListTool.ToolName)]
	[AllureTag(PageListTool.ToolName)]
	[AllureName("list-pages discovers pages by package name")]
	[AllureDescription("Resolves a seeded application page, calls list-pages again with that page's package-name, and verifies the package-scoped structured response.")]
	public async Task PageListTool_Should_Return_Pages_By_PackageName() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		await using ArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		PageDiscoveryCandidate candidate = await ResolveSeededPageCandidateOrIgnoreAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			ApplicationCode);

		// Act
		(CallToolResult callResult, PageListResponse response) = await CallPageListByPackageAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			candidate.Page.PackageName!);

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: "a valid package-name query should complete through the real MCP transport");
		response.Success.Should().BeTrue(
			because: $"list-pages should accept a package returned by its own discovery response. Error: {response.Error}");
		response.Pages.Should().NotBeNullOrEmpty(
			because: "the selected package already contributed the seeded page used to arrange the test");
		response.Pages.Should().OnlyContain(page => string.Equals(
			page.PackageName,
			candidate.Page.PackageName,
			StringComparison.OrdinalIgnoreCase),
			because: "package-name discovery must not leak pages owned by another package");
	}

	private async Task<ArrangeContext> ArrangeAsync(McpE2ESettings settings, TimeSpan timeout) {
		CancellationTokenSource cancellationTokenSource = new(timeout);
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		McpServerSession session = Session;
		return new ArrangeContext(session, cancellationTokenSource, environmentName);
	}

	private static bool TryExtractFailure(CallToolResult callResult, out PageGetResponse? response) {
		try {
			response = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(callResult);
			return true;
		}
		catch (InvalidOperationException exception) {
			// The throw is used as a boolean here, so a caller that returns false is a PASSING test.
			// Its dump would otherwise be left in the published TestResults artifact with its path
			// discarded along with the exception, making the one dump from a real failure hard to find.
			PayloadDumpReader.DeleteIfPresent(exception.Message);
			response = null;
			return false;
		}
	}

	private static async Task<PageDiscoveryCandidate> ResolveSeededPageCandidateOrIgnoreAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string applicationCode) {
		ApplicationListItemEnvelope installedApplication = await SeededApplicationResolver.ResolveOrIgnoreAsync(
			session,
			cancellationToken,
			environmentName,
			applicationCode);
		PageListResponse pageList = await CallPageListAsync(
			session,
			cancellationToken,
			environmentName,
			installedApplication.Code);
		pageList.Success.Should().BeTrue(
			because: $"list-pages must succeed before a seeded page can be resolved; treating an MCP-level failure as 'no pages' would hide real runtime regressions. Error: {pageList.Error}");
		PageListItem? seededPage = pageList.Pages?.FirstOrDefault();
		if (seededPage is not null) {
			return new PageDiscoveryCandidate(installedApplication, seededPage);
		}

		Assert.Ignore(
			$"Seeded application '{installedApplication.Code}' has no Freedom UI pages on environment '{environmentName}'. Add at least one page to the seed application.");
		return null!;
	}

	private static async Task<PageListResponse> CallPageListAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string applicationCode) {
		CallToolResult callResult = await session.CallToolAsync(
			PageListTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["code"] = applicationCode
				}
			},
			cancellationToken);
		return EntitySchemaStructuredResultParser.Extract<PageListResponse>(callResult);
	}

	private static async Task<(CallToolResult CallResult, PageListResponse Response)> CallPageListByPackageAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string packageName) {
		CallToolResult callResult = await session.CallToolAsync(
			PageListTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName
				}
			},
			cancellationToken);
		PageListResponse response = EntitySchemaStructuredResultParser.Extract<PageListResponse>(callResult);
		return (callResult, response);
	}

	private static async Task<string> ResolveReachableEnvironmentAsync(McpE2ESettings settings) =>
		await ReachableSandboxEnvironment.ResolveOrIgnoreAsync(
			settings,
			$"page MCP E2E requires a reachable environment. Configured sandbox environment '{settings.Sandbox.EnvironmentName}' was not reachable, and fallback environment '{ReachableSandboxEnvironment.FallbackEnvironmentName}' was also unavailable.");

	private new sealed record ArrangeContext(
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource,
		string EnvironmentName) : IAsyncDisposable {
		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	private sealed record PageDiscoveryCandidate(
		ApplicationListItemEnvelope Application,
		PageListItem Page);

}
