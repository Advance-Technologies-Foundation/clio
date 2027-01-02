using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end tests for application MCP tools.
/// </summary>
[TestFixture]
[AllureNUnit]
[NonParallelizable]
public sealed class ApplicationToolE2ETests {
	private const string ListToolName = ApplicationGetListTool.ApplicationGetListToolName;
	private const string InfoToolName = ApplicationGetInfoTool.ApplicationGetInfoToolName;
	private const string CreateToolName = ApplicationCreateTool.ApplicationCreateToolName;
	private const string DeleteToolName = ApplicationDeleteTool.ToolName;
	private const string SchemaSyncToolName = SchemaSyncTool.ToolName;
	private const string ApplicationTemplateCode = "AppFreedomUI";
	private const string ApplicationIconId = "00199a08-771c-46cd-b7e4-27f0171f8a6b";
	private const string ApplicationIconBackground = "#0058EF";
	private const string ApplicationCode = "AutoTestClioMcp";

	// get-app-info readback after sync-schemas races a server-side schema recompile; poll up to
	// ~2 minutes (39 attempts × 3s) so the canonical-main-entity assertion tests the settled state.
	private const int CanonicalMainEntityReadbackAttempts = 40;
	private static readonly TimeSpan CanonicalMainEntityReadbackPollInterval = TimeSpan.FromSeconds(3);

	/// <summary>
	/// The service-level stage markers create-app streams, in execution order (ENG-93087).
	/// </summary>
	private static readonly string[] PerPhaseMarkers = [
		"enriching application model",
		"creating application package",
		"loading application metadata"
	];

	/// <summary>
	/// Bound on the wait for already-sent <c>notifications/progress</c> messages to reach the typed sink.
	/// This covers only client-side dispatch latency — the tool call has already returned by then — so a
	/// short bound is generous; the value exists so a genuinely missing marker fails with a diagnostic
	/// listing what did arrive, instead of hanging until the fixture cancellation token fires.
	/// </summary>
	private static readonly TimeSpan ProgressDeliveryTimeout = TimeSpan.FromSeconds(30);

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes list-apps, and verifies structured installed application items when the environment exposes at least one installed application.")]
	[AllureFeature(ListToolName)]
	[AllureTag(ListToolName)]
	[AllureName("Application get list returns structured installed applications")]
	[AllureDescription("Uses the real clio MCP server to call list-apps for the configured environment, resolves the seeded installed application AutoTestClioMcp, and verifies that the seeded application exposes the expected structured selectors and metadata fields.")]
	public async Task ApplicationGetList_Should_Return_Structured_Applications() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(2));

		// Act
		ApplicationListActResult listResult = await ActListAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName);

		// Assert
		AssertListAppsSucceeded(listResult);
		ApplicationListItemEnvelope installedApplication = SeededApplicationResolver.GetOrIgnore(listResult.Result, ApplicationCode, arrangeContext.EnvironmentName);
		installedApplication.Id.Should().NotBeNullOrWhiteSpace(
			because: "installed application list items should expose an id for follow-up MCP targeting");
		installedApplication.Code.Should().NotBeNullOrWhiteSpace(
			because: "installed application list items should expose a code for human-readable targeting and diagnostics");
		installedApplication.Name.Should().NotBeNullOrWhiteSpace(
			because: "installed application list items should expose a display name");
		installedApplication.Version.Should().NotBeNullOrWhiteSpace(
			because: "installed application list items should expose a version string in the structured list envelope");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, resolves the seeded installed application AutoTestClioMcp through list-apps, and verifies that get-app-info returns structured metadata for that application.")]
	[AllureFeature(InfoToolName)]
	[AllureTag(InfoToolName)]
	[AllureName("Application get info returns structured package and entity metadata")]
	[AllureDescription("Uses the real clio MCP server to look up the seeded installed application AutoTestClioMcp through list-apps, and verifies that get-app-info returns the expected structured metadata envelope for that application.")]
	public async Task ApplicationGetInfo_Should_Return_Structured_Metadata() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(2));
		ApplicationListActResult listResult = await ActListAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName);
		AssertListAppsSucceeded(listResult);
		ApplicationListItemEnvelope installedApplication = SeededApplicationResolver.GetOrIgnore(listResult.Result, ApplicationCode, arrangeContext.EnvironmentName);

		// Act
		ApplicationInfoActResult infoResult = await ActInfoAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			id: installedApplication.Id,
			code: null);

		// Assert
		infoResult.CallResult.IsError.Should().NotBeTrue(
			because: $"a valid get-app-info request should return structured metadata instead of a transport-level error. Actual result: {DescribeCallResult(infoResult.CallResult)}");
		infoResult.Result.Success.Should().BeTrue(
			because: "get-app-info should succeed for the seeded installed application. "
				+ $"Actual get-app-info error: '{infoResult.Result.Error}'. "
				+ $"Actual get-app-info payload: {DescribeCallResult(infoResult.CallResult)}");
		infoResult.Result.ApplicationId.Should().Be(installedApplication.Id,
			because: "get-app-info should resolve the same installed application selected from list-apps");
		infoResult.Result.ApplicationCode.Should().Be(installedApplication.Code,
			because: "get-app-info should preserve the installed application code from list-apps");
		infoResult.Result.ApplicationName.Should().Be(installedApplication.Name,
			because: "get-app-info should preserve the installed application name from list-apps");
		infoResult.Result.PackageName.Should().NotBeNullOrWhiteSpace(
			because: "get-app-info should expose the owning package name in the structured metadata envelope");
		infoResult.Result.Pages.Should().NotBeNull(
			because: "get-app-info should include page summaries in the structured metadata envelope even when the list is empty");
		infoResult.Result.Entities.Should().NotBeNull(
			because: "get-app-info should include entity summaries in the structured metadata envelope even when the list is empty");
		infoResult.Result.Entities.Should().NotBeEmpty(
			because: "the seeded application must expose at least one entity before its virtual flags can be verified end to end");
		infoResult.Result.Entities.Should().OnlyContain(entity => entity.Virtual.HasValue,
			because: "get-app-info must serialize an explicit virtual flag for every returned entity, including persistent schemas");
		infoResult.Result.Error.Should().BeNullOrWhiteSpace(
			because: "successful get-app-info calls should not include an error payload");
		infoResult.Result.SchemaNamePrefix.Should().NotBeNull(
			because: "get-app-info should return the active SchemaNamePrefix so agents can use the correct prefix for schema names in the session");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes list-apps, and verifies that the structured response remains valid whether the environment has zero installed apps or many.")]
	[AllureFeature(ListToolName)]
	[AllureTag(ListToolName)]
	[AllureName("Application list returns a valid structured contract for empty and non-empty environments")]
	[AllureDescription("Uses the real clio MCP server to call list-apps for the configured sandbox environment and verifies that the response succeeds, always includes the applications collection, and exposes non-empty id, name, and code fields for every returned item.")]
	public async Task ApplicationGetList_Should_Return_A_Valid_Structured_Contract_For_Empty_And_NonEmpty_Environments() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(2));

		// Act
		ApplicationListActResult listResult = await ActListAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName);

		// Assert
		listResult.CallResult.IsError.Should().NotBeTrue(
			because: $"a valid list-apps request should return a structured MCP payload instead of a transport-level error. Actual result: {DescribeCallResult(listResult.CallResult)}");
		listResult.Result.Success.Should().BeTrue(
			because: "list-apps should succeed whether the target environment currently has zero installed apps or many. "
				+ $"Actual list-apps error: '{listResult.Result.Error}'. "
				+ $"Actual list-apps payload: {DescribeCallResult(listResult.CallResult)}");
		listResult.Result.Applications.Should().NotBeNull(
			because: "list-apps should always include the applications collection so MCP clients can handle empty and populated environments uniformly");
		if (listResult.Result.Applications.Count == 0) {
			listResult.Result.Applications.Should().BeEmpty(
				because: "empty environments should still return an empty applications collection instead of null");
		} else {
			listResult.Result.Applications.Should().OnlyContain(application =>
					!string.IsNullOrWhiteSpace(application.Id)
					&& !string.IsNullOrWhiteSpace(application.Name)
					&& !string.IsNullOrWhiteSpace(application.Code),
				because: "every returned application item should expose the selectors that MCP clients need for follow-up targeting");
		}
		listResult.Result.Error.Should().BeNullOrWhiteSpace(
			because: "successful list-apps calls should not include an error payload");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, resolves the seeded installed application AutoTestClioMcp through list-apps, and verifies that its id can be reused with get-app-info.")]
	[AllureFeature(ListToolName)]
	[AllureFeature(InfoToolName)]
	[AllureTag(ListToolName)]
	[AllureTag(InfoToolName)]
	[AllureName("Application list returns ids usable by get-app-info when applications exist")]
	[AllureDescription("Uses the real clio MCP server to look up the seeded installed application AutoTestClioMcp through list-apps, and verifies that the returned application id is accepted by get-app-info and resolves the same application.")]
	public async Task ApplicationGetList_Should_Return_Ids_Usable_By_GetAppInfo_When_Applications_Exist() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(2));
		ApplicationListActResult listResult = await ActListAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName);
		AssertListAppsSucceeded(listResult);
		ApplicationListItemEnvelope installedApplication = SeededApplicationResolver.GetOrIgnore(listResult.Result, ApplicationCode, arrangeContext.EnvironmentName);

		// Act
		ApplicationInfoActResult infoResult = await ActInfoAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			id: installedApplication.Id,
			code: null);

		// Assert
		infoResult.Result.Success.Should().BeTrue(
			because: "the seeded list-apps identifier should be reusable as a valid get-app-info selector. "
				+ $"Actual get-app-info error: '{infoResult.Result.Error}'. "
				+ $"Actual get-app-info payload: {DescribeCallResult(infoResult.CallResult)}");
		infoResult.Result.ApplicationId.Should().Be(installedApplication.Id,
			because: "get-app-info should resolve the same installed application id that list-apps returned");
		infoResult.Result.ApplicationCode.Should().Be(installedApplication.Code,
			because: "get-app-info should resolve the same installed application code that list-apps returned");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes get-app-info without identifiers, and verifies that a structured error envelope explains the exactly-one rule.")]
	[AllureFeature(InfoToolName)]
	[AllureTag(InfoToolName)]
	[AllureName("Application get info rejects missing identifiers")]
	[AllureDescription("Uses the real clio MCP server to call get-app-info without id or code and verifies that the tool returns a structured error envelope with clear exactly-one validation guidance.")]
	public async Task ApplicationGetInfo_Should_Reject_Missing_Identifiers() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(2));

		// Act
		ApplicationContextResponseEnvelope result = await ActInfoFailureAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			id: null,
			code: null);

		// Assert
		result.Success.Should().BeFalse(
			because: "get-app-info should return a structured error envelope when neither identifier is provided");
		result.Error.Should().MatchRegex("(?is)(exactly one|id or code)",
			because: "the failure should explain the exact-one identifier rule with the canonical selector names");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes get-app-info with both identifiers, and verifies that a structured error envelope explains the exactly-one rule.")]
	[AllureFeature(InfoToolName)]
	[AllureTag(InfoToolName)]
	[AllureName("Application get info rejects both identifiers")]
	[AllureDescription("Uses the real clio MCP server to call get-app-info with both id and code and verifies that the tool returns a structured error envelope with clear exactly-one validation guidance.")]
	public async Task ApplicationGetInfo_Should_Reject_Both_Identifiers() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(2));

		// Act
		ApplicationContextResponseEnvelope result = await ActInfoFailureAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			id: "11111111-1111-1111-1111-111111111111",
			code: "UsrAnyApp");

		// Assert
		result.Success.Should().BeFalse(
			because: "get-app-info should return a structured error envelope when both identifiers are provided");
		result.Error.Should().MatchRegex("(?is)(exactly one|id or code)",
			because: "the failure should explain the exact-one identifier rule with the canonical selector names");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes get-app-info with a bad application code, and verifies that a structured error envelope reports the lookup failure.")]
	[AllureFeature(InfoToolName)]
	[AllureTag(InfoToolName)]
	[AllureName("Application get info reports unknown application failures")]
	[AllureDescription("Uses the real clio MCP server to call get-app-info with an unknown application code and verifies that the tool returns a structured error envelope mentioning that the application was not found.")]
	public async Task ApplicationGetInfo_Should_Report_Unknown_Application_Failure() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(2));
		string invalidAppCode = $"missing-app-{Guid.NewGuid():N}";

		// Act
		ApplicationContextResponseEnvelope result = await ActInfoFailureAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			id: null,
			code: invalidAppCode);

		// Assert
		result.Success.Should().BeFalse(
			because: "get-app-info should return a structured error envelope when the requested installed application does not exist");
		result.Error.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidAppCode)}|application.*not.*found|not found)",
			because: "the failure should tell a human that the requested application could not be resolved");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app for a configured sandbox environment, and verifies that the created application is returned in the structured metadata envelope.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create returns structured metadata")]
	[AllureDescription("Uses the real clio MCP server to call create-app for a configured sandbox environment and verifies that the response contains the same structured metadata shape as get-app-info.")]
	public async Task ApplicationCreate_Should_Return_Structured_Metadata() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);
		// Budget raised from 10 to 15 minutes because ActCreateAsync now retries a KNOWN transient
		// platform answer (issue #1106) and this one CancellationTokenSource covers the whole test. The
		// gate's window is additive, not free. Its OverallDeadline is WALL-CLOCK and counts the attempts
		// themselves, so the real cost is bounded by 3 minutes rather than by attempt count: a fast
		// create-app spends most of that on the fixed waits, a slow one on one or two extra full attempts.
		// An exhausted token does NOT degrade gracefully - Task.Delay and
		// CallToolAsync throw OperationCanceledException instead of the gate returning its last answer,
		// losing both the documented "the test's own assertions still decide" property and the payload
		// diagnostics. 15 minutes matches the sibling gated test above and leaves headroom over that ceiling.
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(15));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		string createdApplicationCode = $"UsrCodex{suffix}";
		string applicationName = $"Codex E2E {suffix}";

		// Act
		ApplicationInfoActResult actResult = await ActCreateAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			applicationName,
			createdApplicationCode,
			description: null,
			ApplicationTemplateCode,
			ApplicationIconId,
			ApplicationIconBackground,
			optionalTemplateDataJson: null);

		// Assert
		actResult.CallResult.IsError.Should().NotBeTrue(
			because: $"a valid create-app request should return structured application metadata. Actual result: {DescribeCallResult(actResult.CallResult)}");
		actResult.Result.Success.Should().BeTrue(
			because: "successful create calls should return the core-style success envelope. "
				+ $"Actual create-app error: '{actResult.Result.Error}'. "
				+ $"Actual create-app payload: {DescribeCallResult(actResult.CallResult)}");
		actResult.Result.PackageUId.Should().NotBeNullOrWhiteSpace(
			because: "successful create-app calls should return the created application's primary package identifier");
		actResult.Result.PackageName.Should().NotBeNullOrWhiteSpace(
			because: "successful create-app calls should return the created application's primary package name");
		actResult.Result.CanonicalMainEntityName.Should().Be(createdApplicationCode,
			because: "create-app should surface the canonical main entity explicitly for MCP clients");
		actResult.Result.ApplicationCode.Should().Be(createdApplicationCode,
			because: "create-app should return the created installed application code in the same envelope shape as get-app-info");
		actResult.Result.ApplicationName.Should().Be(applicationName,
			because: "create-app should return the created installed application display name");
		actResult.Result.ApplicationId.Should().NotBeNullOrWhiteSpace(
			because: "create-app should return the created installed application identifier");
		actResult.Result.Pages.Should().NotBeNull(
			because: "create-app should return the primary-package page summaries together with entity context");
		actResult.Result.DataForge.Should().NotBeNull(
			because: "create-app should return Data Forge diagnostics together with the created application metadata");
		actResult.Result.DataForge!.Used.Should().BeTrue(
			because: "create-app should always report that the internal Data Forge enrichment stage ran");
		actResult.Result.DataForge.Coverage.Should().NotBeNull(
			because: "create-app should expose Data Forge coverage flags even when the enrichment stage is degraded");
		ApplicationEntityEnvelope? canonicalMainEntity = actResult.Result.Entities?
			.FirstOrDefault(entity => string.Equals(entity.Name, createdApplicationCode, StringComparison.OrdinalIgnoreCase));
		canonicalMainEntity.Should().NotBeNull(
			because: "successful create-app calls should include the canonical main entity payload");
		canonicalMainEntity!.Caption.Should().Be(applicationName,
			because: "the canonical main entity caption should reflect the requested application name instead of the generic template fallback");
		actResult.Result.Error.Should().BeNullOrWhiteSpace(
			because: "successful create calls should not include an error payload");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("APD-20255: creates an application through create-app and reads the Name column of its main object back as copied with the record.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create leaves the Name column copied with the record")]
	[AllureDescription("Uses the real clio MCP server to call create-app, then reads UsrName of the created main object through get-entity-schema-column-properties and verifies that copying is on. The CreateApp template stores it with copying off, so a copied record came out without a name.")]
	public async Task ApplicationCreate_Should_Leave_Name_Column_Copied_With_The_Record() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);
		// Same budget as ApplicationCreate_Should_Return_Structured_Metadata: create-app retries a known transient
		// platform answer, and the copy step publishes the object once more.
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(15));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		string createdApplicationCode = $"UsrCodex{suffix}";

		// Act
		ApplicationInfoActResult actResult = await ActCreateAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			$"Codex E2E {suffix}",
			createdApplicationCode,
			description: null,
			ApplicationTemplateCode,
			ApplicationIconId,
			ApplicationIconBackground,
			optionalTemplateDataJson: null);
		actResult.Result.Success.Should().BeTrue(
			because: $"create-app has to succeed before its columns can be read. Actual create-app error: '{actResult.Result.Error}'");
		CallToolResult columnResult = await arrangeContext.Session.CallToolAsync(
			GetEntitySchemaColumnPropertiesTool.GetEntitySchemaColumnPropertiesToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["package-name"] = actResult.Result.PackageName,
					["schema-name"] = createdApplicationCode,
					["column-name"] = "UsrName"
				}
			},
			cancellationToken: arrangeContext.CancellationTokenSource.Token);

		// Assert
		columnResult.IsError.Should().NotBeTrue(
			because: $"the Name column of the created object should be readable. Actual result: {DescribeCallResult(columnResult)}");
		EntitySchemaStructuredResultParser.Extract<EntitySchemaColumnPropertiesInfo>(columnResult).Cloneable.Should().BeTrue(
			because: "a copied record has to keep its name, as Creatio does for a column it creates itself");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app through the progress-capable overload, and verifies the client observes the per-phase stage markers 'creating application package' and 'loading application metadata' (ENG-93087).")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create streams per-phase progress markers")]
	[AllureDescription("Uses the real clio MCP server to call create-app with an IProgress sink and asserts the client observed the service-level stage markers 'creating application package' and 'loading application metadata', proving the per-phase progress path is wired end to end (ENG-93087).")]
	public async Task ApplicationCreate_Should_Stream_PerPhase_Progress_Markers() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app progress-marker end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);
		// Arrange budget raised above the 10 minutes the other create-app tests use, because THIS test wraps
		// its create in TransientPlatformConditionRetryGate and ArrangeAsync creates a single
		// CancellationTokenSource covering the whole test — session start, tool listing, every create-app
		// attempt and the ProgressDeliveryTimeout wait all share it. The gate's retry window is additive on
		// top of the create-app calls themselves, not free: up to (MaxAttempts - 1) x RetryDelay = 120s of
		// waiting, bounded by its own 3-minute OverallDeadline. 15 minutes therefore leaves 5 minutes of
		// headroom over that hard ceiling. It matters because an exhausted CTS does NOT degrade gracefully
		// here: Task.Delay / CallToolAsync would throw OperationCanceledException instead of the gate
		// returning its last answer, so the documented "the test's own assertions still decide" property —
		// and the [payload] / [progress] diagnostics printed below — would both be lost.
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(15));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		string createdApplicationCode = $"UsrCodex{suffix}";
		string applicationName = $"Codex E2E {suffix}";
		MessageCollectingProgress progress = new();
		IReadOnlyCollection<string> reachableToolNames =
			await arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token);
		reachableToolNames.Should().Contain(CreateToolName,
			because: "the create-app MCP tool must be discoverable via the get-tool-contract compact index before the progress-marker call can run");

		Dictionary<string, object?> createArgs = new() {
			["args"] = BuildCreateArgs(
				arrangeContext.EnvironmentName,
				applicationName,
				createdApplicationCode,
				description: null,
				ApplicationTemplateCode,
				ApplicationIconId,
				ApplicationIconBackground,
				optionalTemplateDataJson: null)
		};

		// Act — invoke create-app through the progress-capable overload so the client observes the
		// service-level stage markers the tool streams as notifications/progress. Wrapped in the
		// transient-platform-condition retry gate (issue #1381 part 2): a KNOWN transient platform
		// answer (the OData-rebuild window, an HTML/login-page redirect, or a rejected implicit login)
		// is retried instead of failing the test outright. Every retry attempt gets its own progress
		// sink so the marker assertions below see exactly one attempt's stream, never a mix of a failed
		// attempt's partial markers and the successful attempt's full set. A login rejection is retried
		// against a freshly-started MCP session (a fresh clio process, hence a fresh login) rather than
		// blindly repeating the call against the same stale session; the replacement session is disposed
		// in the `finally` below regardless of outcome.
		// Assumption this retry relies on: a retried create-app resubmits the SAME application name and
		// code as the original attempt. That is safe only because the platform's own idempotency is what
		// protects us — a genuine duplicate create is rejected outright with a business-rule error instead
		// of silently succeeding twice — and TransientPlatformConditionRetryGate explicitly excludes the
		// one case where the create is known to have already happened: ApplicationCreateService's
		// "was created but its metadata could not be loaded" failure (see
		// TransientPlatformConditionRetryGate.ApplicationAlreadyCreatedMarker), which is never retried.
		McpServerSession? reauthenticatedSession = null;
		CallToolResult callResult;
		try {
			callResult = await TransientPlatformConditionRetryGate.InvokeWithRetryAsync(
				async attemptToken => {
					McpServerSession activeSession = reauthenticatedSession ?? arrangeContext.Session;
					progress = new MessageCollectingProgress();
					return await activeSession.CallToolAsync(CreateToolName, createArgs, progress, attemptToken);
				},
				async reauthToken => {
					// Null the field BEFORE disposing the previous session and BEFORE starting the
					// replacement: if StartAsync throws, the `finally` below must not see a still-set
					// field pointing at an already-disposed session (McpServerSession.DisposeAsync has no
					// disposed-guard, so disposing it twice would replace the real re-authentication
					// failure with a disposal exception).
					McpServerSession? previousSession = reauthenticatedSession;
					reauthenticatedSession = null;
					if (previousSession is not null) {
						await previousSession.DisposeAsync();
					}
					reauthenticatedSession = await McpServerSession.StartAsync(settings, reauthToken);
				},
				arrangeContext.CancellationTokenSource.Token);
		}
		finally {
			if (reauthenticatedSession is not null) {
				await reauthenticatedSession.DisposeAsync();
			}
		}

		// Diagnostic: dump the raw result BEFORE parsing it. A create that fails on the environment (or
		// returns the over-deadline "in-progress, poll" envelope) leaves IsError unset, so without the
		// payload that failure used to be reported as a missing marker instead of as itself.
		TestContext.Out.WriteLine($"[payload] {DescribeCallResult(callResult)}");

		// Assert
		callResult.IsError.Should().NotBeTrue(
			because: $"a valid create-app request should return structured application metadata. Actual result: {DescribeCallResult(callResult)}");
		// Assert the create SUCCEEDED before expecting its markers: the stage markers are pushed as the
		// phases run, so a create that dies in an early phase legitimately never streams the later ones.
		// Checking success first reports that failure with its own error instead of blaming the progress path.
		ApplicationContextResponseEnvelope createEnvelope = ApplicationResultParser.ExtractInfo(callResult);
		createEnvelope.Success.Should().BeTrue(
			because: "create-app must succeed before its per-phase stage markers can be expected. "
				+ $"Actual create-app payload: {DescribeCallResult(callResult)}");
		createEnvelope.NextStep.Should().Contain("ConfigurationDataService/GetData",
			because: "a successful create-app must tell the caller how to refresh an open browser tab that misses the new section");
		(createEnvelope.Warnings ?? []).Should().NotContain(warning => warning.StartsWith("navigation cache reset failed: "),
			because: "the GetData(true) reset must succeed against a real Creatio, not only against the unit-test mock");

		// Wait for all three markers instead of asserting on whatever the sink held when the call returned:
		// tool completion and notification dispatch use independent SDK continuations, so the final marker
		// can still be in flight at that instant — which is how 'loading application metadata' went missing
		// (issue #1103). Waiting on the CONJUNCTION means the timeout message names every
		// marker that did arrive, so a genuinely missing marker is still reported precisely.
		Func<Task> awaitAllMarkers = async () => await progress.WaitForMessagesAsync(
			messages => PerPhaseMarkers.All(
				marker => messages.Any(message => message.Contains(marker, StringComparison.Ordinal))),
			ProgressDeliveryTimeout,
			arrangeContext.CancellationTokenSource.Token);
		await awaitAllMarkers.Should().NotThrowAsync(
			because: "create-app must stream the 'enriching application model', 'creating application package' and "
				+ "'loading application metadata' stage markers so the client can show each phase (ENG-93087)");

		// Diagnostic: surface the settled progress stream the client received so a failure shows the markers.
		foreach (string progressMessage in progress.Messages) {
			TestContext.Out.WriteLine($"[progress] {progressMessage}");
		}

		// Index the markers off the same PerPhaseMarkers array the wait used, so the expected marker text
		// lives in exactly one place and the presence and ordering checks can never drift apart.
		List<string> orderedMessages = progress.Messages.ToList();
		int enrichingMarkerIndex = IndexOfMarker(orderedMessages, PerPhaseMarkers[0]);
		int creatingPackageMarkerIndex = IndexOfMarker(orderedMessages, PerPhaseMarkers[1]);
		int loadingMetadataMarkerIndex = IndexOfMarker(orderedMessages, PerPhaseMarkers[2]);
		enrichingMarkerIndex.Should().BeLessThan(creatingPackageMarkerIndex,
			because: $"the '{PerPhaseMarkers[0]}' marker must reach the client before '{PerPhaseMarkers[1]}', matching execution order (ENG-93087)");
		creatingPackageMarkerIndex.Should().BeLessThan(loadingMetadataMarkerIndex,
			because: $"the '{PerPhaseMarkers[1]}' marker must reach the client before '{PerPhaseMarkers[2]}', matching execution order (ENG-93087)");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("ENG-102161: on a mobile form page generated by create-app, sync-pages rejects a body that keeps PDS bindings but sends an empty modelConfigDiff, because the template's PDS lives in the own body the replace write discards; re-sending the page's own body, as the error advises, is accepted.")]
	[AllureFeature(PageSyncTool.ToolName)]
	[AllureTag(PageSyncTool.ToolName)]
	[AllureName("sync-pages rejects a generated mobile form body that drops the PDS data source")]
	[AllureDescription("Creates an application with mobile pages, then calls sync-pages on its _MobileFormPage with an attribute bound to PDS.Id and \"modelConfigDiff\": []. The save must fail with the undeclared-data-source error instead of reporting success and leaving every field as \"Column removed\" (ENG-102161). Re-sending the generated body read with get-page must then save, so the check does not reject a real generated page.")]
	public async Task SyncPages_Should_Reject_Generated_Mobile_Form_Body_That_Drops_Pds() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(15));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationInfoActResult created = await ActCreateAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			name: $"Codex Mobile Pds {suffix}",
			code: $"UsrMobilePds{suffix}",
			description: null,
			templateCode: ApplicationTemplateCode,
			iconId: ApplicationIconId,
			iconBackground: ApplicationIconBackground,
			optionalTemplateDataJson: null);
		created.Result.Success.Should().BeTrue(
			because: $"the scenario needs a generated mobile form page. Actual create-app result: {DescribeCallResult(created.CallResult)}");
		string? mobileFormPage = (created.Result.Pages ?? [])
			.Select(page => page.SchemaName)
			.FirstOrDefault(name => name.EndsWith("_MobileFormPage", StringComparison.OrdinalIgnoreCase));
		mobileFormPage.Should().NotBeNull(because: "create-app with mobile pages generates the main entity mobile form page");
		const string bodyWithoutDataSource = """
			{
			  "viewConfigDiff": [],
			  "viewModelConfigDiff": [
			    { "operation": "merge", "path": ["attributes"], "values": { "Id": { "modelConfig": { "path": "PDS.Id" } } } }
			  ],
			  "modelConfigDiff": []
			}
			""";

		Task<CallToolResult> SyncAsync(string body) => arrangeContext.Session.CallToolAsync(
			PageSyncTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["pages"] = new[] {
						new Dictionary<string, object?> {
							["schema-name"] = mobileFormPage,
							["body"] = body
						}
					},
					["validate"] = true
				}
			},
			arrangeContext.CancellationTokenSource.Token);

		// Act 1: the ENG-102161 body
		CallToolResult callResult = await SyncAsync(bodyWithoutDataSource);
		PageSyncResponse response = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(callResult);

		// Assert 1
		callResult.IsError.Should().NotBeTrue(
			because: "a validation rejection is a structured per-page outcome, not an MCP transport error");
		PageSyncPageResult page = response.Pages.Should().ContainSingle(because: "one page was submitted").Subject;
		page.Success.Should().BeFalse(
			because: "saving this body would leave every PDS binding pointing at nothing, so it must not be written");
		page.Error.Should().Contain("Data source 'PDS'",
			because: "only a resolved replace base without PDS produces this error, so it proves the template's PDS sits in the discarded own body");

		// Act 2: read the page back (proves the rejected write did not land), then re-send its own body
		CallToolResult getResult = await arrangeContext.Session.CallToolAsync(
			PageGetTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["schema-name"] = mobileFormPage,
					["environment-name"] = arrangeContext.EnvironmentName
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
		getResponse.Success.Should().BeTrue(
			because: $"get-page must read the generated page before its body can be re-sent. Error: {getResponse.Error}");
		string generatedBody = await File.ReadAllTextAsync(getResponse.Files.BodyFile);
		CallToolResult resaveResult = await SyncAsync(generatedBody);
		PageSyncResponse resaveResponse = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(resaveResult);

		// Assert 2
		generatedBody.Should().Contain("\"PDS\"",
			because: "the generated form page still declares PDS in its own body after the rejected write");
		PageSyncPageResult resaved = resaveResponse.Pages.Should().ContainSingle(because: "one page was submitted").Subject;
		resaved.Success.Should().BeTrue(
			because: $"the page's own generated body declares every data source it binds, so the check must not reject it. Error: {resaved.Error}; validation: {string.Join("; ", resaved.Validation?.Errors ?? [])}");

		// Act 3: update-page append of a fragment that binds PDS (dry run, nothing is saved)
		const string appendFragment = """
			{ "viewModelConfigDiff": [ { "operation": "merge", "path": ["attributes"], "values": { "UsrPdsProbe": { "modelConfig": { "path": "PDS.Id" } } } } ] }
			""";
		CallToolResult appendResult = await arrangeContext.Session.CallToolAsync(
			PageUpdateTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["schema-name"] = mobileFormPage,
					["body"] = appendFragment,
					["mode"] = "append",
					["dry-run"] = true
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse appendResponse = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(appendResult);

		// Assert 3
		appendResponse.Success.Should().BeTrue(
			because: $"the append base includes the page's own body, which declares PDS, so the fragment is not rejected. Error: {appendResponse.Error}");
		(appendResponse.Warnings ?? []).Should().NotContain(w => w.Contains("were not checked"),
			because: "update-page read the append base, so the data-source check ran");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("ENG-102161 on web: on a form page generated by create-app, sync-pages rejects the generated body with its full SCHEMA_MODEL_CONFIG swapped for an empty SCHEMA_MODEL_CONFIG_DIFF, leaves PDS in place, and accepts the generated body re-sent unchanged.")]
	[AllureFeature(PageSyncTool.ToolName)]
	[AllureTag(PageSyncTool.ToolName)]
	[AllureName("sync-pages rejects a generated web form body that drops the PDS data source")]
	[AllureDescription("Creates a web-only application, reads its _FormPage with get-page, replaces the own SCHEMA_MODEL_CONFIG (where PDS lives; the template declares only AttachmentListDS) with an empty SCHEMA_MODEL_CONFIG_DIFF and sends it through sync-pages. The save must fail with the undeclared-data-source error, a second get-page must still show PDS, and the original generated body must save.")]
	public async Task SyncPages_Should_Reject_Generated_Web_Form_Body_That_Drops_Pds() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(15));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		ApplicationInfoActResult created = await ActCreateAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			name: $"Codex Web Pds {suffix}",
			code: $"UsrWebPds{suffix}",
			description: null,
			templateCode: ApplicationTemplateCode,
			iconId: ApplicationIconId,
			iconBackground: ApplicationIconBackground,
			optionalTemplateDataJson: null,
			withMobilePages: false);
		created.Result.Success.Should().BeTrue(
			because: $"the scenario needs a generated web form page. Actual create-app result: {DescribeCallResult(created.CallResult)}");
		string? formPage = (created.Result.Pages ?? [])
			.Select(page => page.SchemaName)
			.FirstOrDefault(name => name.EndsWith("_FormPage", StringComparison.OrdinalIgnoreCase)
				&& !name.EndsWith("_MobileFormPage", StringComparison.OrdinalIgnoreCase));
		formPage.Should().NotBeNull(because: "create-app generates the main entity web form page");

		async Task<string> ReadOwnBodyAsync() {
			CallToolResult getResult = await arrangeContext.Session.CallToolAsync(
				PageGetTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["schema-name"] = formPage,
						["environment-name"] = arrangeContext.EnvironmentName
					}
				},
				arrangeContext.CancellationTokenSource.Token);
			PageGetResponse getResponse = EntitySchemaStructuredResultParser.Extract<PageGetResponse>(getResult);
			getResponse.Success.Should().BeTrue(because: $"get-page must read the generated page. Error: {getResponse.Error}");
			return await File.ReadAllTextAsync(getResponse.Files.BodyFile);
		}

		Task<CallToolResult> SyncAsync(string body) => arrangeContext.Session.CallToolAsync(
			PageSyncTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["pages"] = new[] { new Dictionary<string, object?> { ["schema-name"] = formPage, ["body"] = body } },
					["validate"] = true
				}
			},
			arrangeContext.CancellationTokenSource.Token);

		string generatedBody = await ReadOwnBodyAsync();
		Regex fullModelConfig = new(@"modelConfig\s*:\s*/\*\*SCHEMA_MODEL_CONFIG\*/.*?/\*\*SCHEMA_MODEL_CONFIG\*/", RegexOptions.Singleline);
		if (!fullModelConfig.IsMatch(generatedBody)) {
			Assert.Inconclusive("The generated web form page has no full SCHEMA_MODEL_CONFIG, so this scenario does not apply.");
		}
		string bodyWithoutDataSource = fullModelConfig.Replace(generatedBody,
			"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/", 1);

		// Act 1: the ENG-102161 body on web
		CallToolResult rejectResult = await SyncAsync(bodyWithoutDataSource);
		PageSyncResponse rejectResponse = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(rejectResult);

		// Assert 1
		rejectResult.IsError.Should().NotBeTrue(
			because: "a validation rejection is a structured per-page outcome, not an MCP transport error");
		PageSyncPageResult rejected = rejectResponse.Pages.Should().ContainSingle(because: "one page was submitted").Subject;
		rejected.Success.Should().BeFalse(because: "saving this body would leave every PDS binding pointing at nothing");
		rejected.Error.Should().Contain("Data source 'PDS'", because: "the web replace base has no PDS")
			.And.Contain("SCHEMA_MODEL_CONFIG", because: "the web remedy names the web body sections");

		// Act 1b: the same body through update-page replace
		CallToolResult updateResult = await arrangeContext.Session.CallToolAsync(
			PageUpdateTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = arrangeContext.EnvironmentName,
					["schema-name"] = formPage,
					["body"] = bodyWithoutDataSource
				}
			},
			arrangeContext.CancellationTokenSource.Token);
		PageUpdateResponse updateResponse = EntitySchemaStructuredResultParser.Extract<PageUpdateResponse>(updateResult);

		// Assert 1b
		updateResponse.Success.Should().BeFalse(because: "update-page replace overwrites the own body just like sync-pages");
		updateResponse.Error.Should().Contain("Data source 'PDS'", because: "update-page runs the same data-source check")
			.And.Contain("do not re-run with validate=false",
				because: "the caveat must reach the final update-page envelope")
			.And.NotContain("If this defect pre-exists on the page",
				because: "the generic escape-hatch hint would contradict the caveat");

		// Act 2: read back (neither rejected write landed), then the remedy the error names
		string bodyAfterRejection = await ReadOwnBodyAsync();
		CallToolResult resaveResult = await SyncAsync(generatedBody);
		PageSyncResponse resaveResponse = EntitySchemaStructuredResultParser.Extract<PageSyncResponse>(resaveResult);

		// Assert 2
		Match modelConfigAfterRejection = fullModelConfig.Match(bodyAfterRejection);
		modelConfigAfterRejection.Success.Should().BeTrue(because: "the rejected write must not have replaced the page's full model config");
		modelConfigAfterRejection.Value.Should().Contain("\"PDS\"",
			because: "PDS must still be declared in the page's own SCHEMA_MODEL_CONFIG, not just referenced by the Feed");
		PageSyncPageResult resaved = resaveResponse.Pages.Should().ContainSingle(because: "one page was submitted").Subject;
		resaved.Success.Should().BeTrue(
			because: $"the generated web body declares every data source it binds, so the check must not reject it. Error: {resaved.Error}; validation: {string.Join("; ", resaved.Validation?.Errors ?? [])}");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app with with-mobile-pages=false, and verifies the created application has no main entity mobile pages while keeping its web pages.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create skips mobile pages for a web-only app")]
	[AllureDescription("Uses the real clio MCP server to call create-app with with-mobile-pages=false and verifies the structured page manifest excludes the main entity _MobileFormPage and _MobileListPage while still containing the web pages.")]
	public async Task ApplicationCreate_Should_Skip_Mobile_Pages_When_WithMobilePages_Is_False() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app web-only end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);

		// Act
		ApplicationInfoActResult actResult = await GetOrCreateWebOnlyAutoIconApplicationAsync(settings);

		// Assert
		actResult.CallResult.IsError.Should().NotBeTrue(
			because: $"a web-only create-app request should return structured application metadata. Actual result: {DescribeCallResult(actResult.CallResult)}");
		// Envelope inlined so a failure is diagnosable from CI output alone (issue #1106).
		actResult.Result.Success.Should().BeTrue(
			because: "successful web-only create calls should return the core-style success envelope. "
				+ $"Actual create-app result: {DescribeCallResult(actResult.CallResult)}");
		IReadOnlyList<ApplicationPageEnvelope> pages = actResult.Result.Pages ?? [];
		pages.Should().NotBeEmpty(
			because: "a web-only app still creates its web pages");
		pages.Should().NotContain(page => page.SchemaName.EndsWith("_MobileFormPage", StringComparison.OrdinalIgnoreCase),
			because: "with-mobile-pages=false must suppress the main entity mobile form page");
		pages.Should().NotContain(page => page.SchemaName.EndsWith("_MobileListPage", StringComparison.OrdinalIgnoreCase),
			because: "with-mobile-pages=false must suppress the main entity mobile list page");
		pages.Should().Contain(page => page.SchemaName.EndsWith("_FormPage", StringComparison.OrdinalIgnoreCase),
			because: "a web-only app should still expose its web form page");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Creates an application, mutates its schemas through sync-schemas, and verifies canonical caption plus virtual-entity readback through get-app-info.")]
	[AllureFeature(CreateToolName)]
	[AllureFeature(SchemaSyncToolName)]
	[AllureFeature(InfoToolName)]
	[AllureTag(CreateToolName)]
	[AllureTag(SchemaSyncToolName)]
	[AllureTag(InfoToolName)]
	[AllureName("Application get info keeps canonical caption and exposes virtual entities after sync-schemas")]
	[AllureDescription("Uses the real clio MCP server to create an application, updates its canonical entity, creates a virtual entity, and verifies both through get-app-info.")]
	public async Task ApplicationGetInfo_Should_Read_Virtual_Entity_After_SchemaSync() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run application/sync-schemas regression E2E tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);
		// Budget raised from 10 to 15 minutes because ActCreateAsync now retries a KNOWN transient
		// platform answer (issue #1106) and this one CancellationTokenSource covers the whole test. The
		// gate's window is additive, not free. Its OverallDeadline is WALL-CLOCK and counts the attempts
		// themselves, so the real cost is bounded by 3 minutes rather than by attempt count: a fast
		// create-app spends most of that on the fixed waits, a slow one on one or two extra full attempts.
		// An exhausted token does NOT degrade gracefully - Task.Delay and
		// CallToolAsync throw OperationCanceledException instead of the gate returning its last answer,
		// losing both the documented "the test's own assertions still decide" property and the payload
		// diagnostics. 15 minutes matches the sibling gated test above and leaves headroom over that ceiling.
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(15));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		string createdApplicationCode = $"UsrCodex{suffix}";
		string applicationName = $"Codex E2E {suffix}";
		string addedColumnName = $"UsrStatus{suffix[..4]}";
		string virtualSchemaName = $"UsrVirtual{suffix}";

		ApplicationInfoActResult createResult = await AwaitWithTestProgressAsync(
			ActCreateAsync(
				arrangeContext.Session,
				arrangeContext.CancellationTokenSource.Token,
				arrangeContext.EnvironmentName,
				applicationName,
				createdApplicationCode,
				description: null,
				ApplicationTemplateCode,
				ApplicationIconId,
				ApplicationIconBackground,
				optionalTemplateDataJson: null),
			"application creation",
			arrangeContext.CancellationTokenSource.Token);
		// Diagnostic: dump the create payload before anything consumes it, so a create that failed on the
		// environment is visible in the run output even if a later step throws while parsing.
		TestContext.Out.WriteLine($"[create payload] {DescribeCallResult(createResult.CallResult)}");
		// The create precondition is asserted HERE, immediately after the create and BEFORE sync-schemas,
		// because everything downstream only makes sense once the application exists. When creation fails,
		// sync-schemas then fails too and the readback poll below burns its full timeout waiting for an
		// entity that will never appear — so the run used to report "success is False" minutes late, with no
		// create-app error to act on. That is exactly how this failure read as an unexplained flake
		// (issue #1103). The raw payload is inlined in the reason on purpose: create-app reports WHY it
		// failed in `error`, and without it the failure message is only "found False" — which is precisely
		// what CI showed: an ~11s failure on a freshly deployed, dedicated stand with no error text at all.
		createResult.Result.Success.Should().BeTrue(
			because: "the regression scenario requires a successfully created application before sync-schemas "
				+ "mutates the canonical main entity. "
				+ $"Actual create-app error: '{createResult.Result.Error}'. "
				+ $"Actual create-app payload: {DescribeCallResult(createResult.CallResult)}");

		// Act
		CallToolResult schemaSyncCallResult = await AwaitWithTestProgressAsync(
			CallSchemaSyncUpdateCanonicalMainEntityAsync(
				arrangeContext.Session,
				arrangeContext.CancellationTokenSource.Token,
				arrangeContext.EnvironmentName,
				createResult.Result.PackageName!,
				createdApplicationCode,
				addedColumnName,
				virtualSchemaName),
			"schema synchronization",
			arrangeContext.CancellationTokenSource.Token);
		JsonElement schemaSyncResponse = ExtractSchemaSyncResponse(schemaSyncCallResult);
		// The sync-schemas arrange preconditions are asserted HERE rather than in the Assert block below,
		// because everything after this point only makes sense once sync-schemas actually applied the
		// mutation. When it did not, the readback poll below spends its full timeout waiting for an entity
		// that will never appear and the run then reports the arrange failure three minutes late, with no
		// per-operation error to act on — which is exactly how a `success: false` here read as an
		// unexplained flake. (The create precondition is asserted earlier, right after the create.)
		schemaSyncCallResult.IsError.Should().NotBeTrue(
			because: $"sync-schemas should return a structured payload for the canonical-main-entity regression scenario. Actual result: {DescribeCallResult(schemaSyncCallResult)}");
		// The raw payload is inlined in the reason on purpose: sync-schemas reports WHY it failed per
		// operation in `results[].error`, and without it the failure message is only "found False".
		schemaSyncResponse.GetProperty("success").GetBoolean().Should().BeTrue(
			because: "the minimal sync-schemas update should succeed before get-app-info readback is validated. "
				+ $"Actual sync-schemas payload: {schemaSyncResponse.GetRawText()}");
		// sync-schemas triggers an asynchronous server-side schema recompile; the canonical main
		// entity can be momentarily absent from get-app-info until that settles. Poll the readback so
		// the regression assertions below test the settled state instead of racing the recompile.
		ApplicationInfoActResult infoResult = await AwaitWithTestProgressAsync(
			WaitForCanonicalMainEntityAsync(
				arrangeContext.Session,
				arrangeContext.CancellationTokenSource.Token,
				arrangeContext.EnvironmentName,
				createdApplicationCode,
				applicationName,
				virtualSchemaName),
			"application metadata readback",
			arrangeContext.CancellationTokenSource.Token);
		ApplicationEntityEnvelope? canonicalMainEntity = infoResult.Result.Entities?
			.FirstOrDefault(entity => string.Equals(entity.Name, createdApplicationCode, StringComparison.OrdinalIgnoreCase));
		ApplicationEntityEnvelope? virtualEntity = infoResult.Result.Entities?
			.FirstOrDefault(entity => string.Equals(entity.Name, virtualSchemaName, StringComparison.OrdinalIgnoreCase));

		// Assert
		canonicalMainEntity.Should().NotBeNull(
			because: "get-app-info should continue to return the canonical main entity after sync-schemas mutations");
		canonicalMainEntity!.Caption.Should().Be(applicationName,
			because: "the canonical main entity should keep the installed application display name instead of degrading to Base object after sync-schemas");
		virtualEntity.Should().NotBeNull(
			because: "get-app-info must include the virtual schema created in the application's primary package");
		virtualEntity!.Virtual.Should().BeTrue(
			because: "get-app-info must preserve the runtime virtual state for a real schema created through sync-schemas");
		ApplicationColumnEnvelope? addedColumn = canonicalMainEntity.Columns
			.FirstOrDefault(column => string.Equals(column.Name, addedColumnName, StringComparison.OrdinalIgnoreCase));
		addedColumn.Should().NotBeNull(
			because: "the column added by sync-schemas must appear in the get-app-info readback");
		addedColumn!.DefaultValueConfig.Should().NotBeNull(
			because: "a column default written through sync-schemas default-value-config must be reported by the get-app-info read shape (issue #969)");
		addedColumn.DefaultValueConfig!.Source.Should().Be("Const",
			because: "the readback must report the default source used at write time");
		JsonElement? defaultValue = addedColumn.DefaultValueConfig.Value;
		defaultValue.Should().NotBeNull(
			because: "a Const default must carry its value in the readback");
		defaultValue.Value.ValueKind.Should().Be(JsonValueKind.String,
			because: "a scalar Text Const default is stored as a string value");
		defaultValue.Value.GetString().Should().Be("Default status",
			because: "the readback default value must round-trip unchanged to what sync-schemas wrote");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app with an invalid environment, and verifies that a structured error envelope reports the failure.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create reports invalid environment failures")]
	[AllureDescription("Uses the real clio MCP server to call create-app with an unknown environment name and verifies that the tool returns a structured error envelope mentioning the missing environment.")]
	public async Task ApplicationCreate_Should_Report_Invalid_Environment_Failure() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		string invalidEnvironmentName = $"missing-app-create-env-{Guid.NewGuid():N}";

		// Act
		ApplicationContextResponseEnvelope result = await ActCreateFailureAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			invalidEnvironmentName,
			"Codex Invalid Env",
			$"UsrInvalid{Guid.NewGuid():N}"[..14],
			description: null,
			"AppFreedomUI",
			"11111111-1111-1111-1111-111111111111",
			null,
			optionalTemplateDataJson: null);

		// Assert
		result.Success.Should().BeFalse(
			because: "create-app should return a structured error envelope when the requested environment is not registered");
		result.Error.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidEnvironmentName)}|environment.*not.*found|not found)",
			because: "the failure should tell a human that the requested environment is not registered");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app with forbidden localization-map fields, and verifies that validation rejects the request before any create side effect is attempted.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create rejects localization map fields")]
	[AllureDescription("Uses the real clio MCP server to call create-app with forbidden localization-map fields and verifies that the tool returns a structured validation error instead of attempting app creation.")]
	public async Task ApplicationCreate_Should_Reject_Localization_Map_Fields() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		string suffix = Guid.NewGuid().ToString("N")[..8];
		IReadOnlyCollection<string> reachableToolNames =
			await arrangeContext.Session.ListReachableToolNamesAsync(arrangeContext.CancellationTokenSource.Token);
		reachableToolNames.Should().Contain(CreateToolName,
			because: "the create-app MCP tool must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		Dictionary<string, object?> args = BuildCreateArgs(
			environmentName: arrangeContext.EnvironmentName,
			name: $"Codex Invalid Localization {suffix}",
			code: $"UsrBadLoc{suffix}",
			description: null,
			templateCode: "AppFreedomUI",
			iconId: "11111111-1111-1111-1111-111111111111",
			iconBackground: null,
			optionalTemplateDataJson: null);
		args["title-localizations"] = new Dictionary<string, object?> {
			["en-US"] = "Forbidden caption"
		};

		// Act
		CallToolResult callResult = await arrangeContext.Session.CallToolAsync(
			CreateToolName,
			new Dictionary<string, object?> {
				["args"] = args
			},
			arrangeContext.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(
			because: $"structured create-app validation failures should be returned in the payload instead of as MCP invocation errors. Actual result: {DescribeCallResult(callResult)}");
		ApplicationContextResponseEnvelope result = ApplicationResultParser.ExtractInfo(callResult);

		// Assert
		result.Success.Should().BeFalse(
			because: "create-app should reject forbidden localization maps before attempting a create");
		result.Error.Should().MatchRegex("(?is)(scalar-only|locali[sz]ation|title-localizations)",
			because: "the failure should explain that localization maps are forbidden on create-app");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app with an invalid template payload, and verifies that a structured error envelope reports the failure.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create reports invalid template failures")]
	[AllureDescription("Uses the real clio MCP server to call create-app with a clearly invalid template code and verifies that the create request returns a structured error envelope with readable diagnostics.")]
	public async Task ApplicationCreate_Should_Report_Invalid_Template_Failure() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app invalid template end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		string invalidTemplateCode = $"MissingTemplate{Guid.NewGuid():N}";

		// Act
		ApplicationContextResponseEnvelope result = await ActCreateFailureAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			"Codex Invalid Template",
			$"UsrBad{Guid.NewGuid():N}"[..14],
			description: null,
			invalidTemplateCode,
			ApplicationIconId,
			ApplicationIconBackground,
			optionalTemplateDataJson: null);

		// Assert
		result.Success.Should().BeFalse(
			because: "create-app should return a structured error envelope when the supplied template code is invalid");
		result.Error.Should().MatchRegex(
			$"(?is)({Regex.Escape(invalidTemplateCode)}|template|dependency|failed)",
			because: "the failure should include readable diagnostics for the invalid create payload");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app with malformed optional-template-data-json, and verifies that a structured error envelope is returned before any create side effect is attempted.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create rejects malformed template JSON")]
	[AllureDescription("Uses the real clio MCP server to call create-app with malformed optional-template-data-json and verifies that the tool returns readable validation diagnostics in a structured error envelope.")]
	public async Task ApplicationCreate_Should_Reject_Malformed_OptionalTemplateDataJson() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		TestConfiguration.EnsureSandboxIsConfigured(settings);
		await using ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(3));
		string suffix = Guid.NewGuid().ToString("N")[..8];

		// Act
		ApplicationContextResponseEnvelope result = await ActCreateFailureAsync(
			arrangeContext.Session,
			arrangeContext.CancellationTokenSource.Token,
			arrangeContext.EnvironmentName,
			name: $"Codex Invalid Json {suffix}",
			code: $"UsrBadJson{suffix}",
			description: null,
			templateCode: ApplicationTemplateCode,
			iconId: ApplicationIconId,
			iconBackground: ApplicationIconBackground,
			optionalTemplateDataJson: "{not-json");

		// Assert
		result.Success.Should().BeFalse(
			because: "create-app should return a structured error envelope when optional-template-data-json is malformed");
		result.Error.Should().MatchRegex(
			"(?is)(optional-template-data-json|invalid)",
			because: "the failure should explain that the JSON payload is invalid");
	}

	[Category("McpE2E.Sandbox")]
	[Test]
	[Description("Starts the real clio MCP server, invokes create-app with icon-id set to auto, and verifies that automatic icon resolution still produces structured metadata.")]
	[AllureFeature(CreateToolName)]
	[AllureTag(CreateToolName)]
	[AllureName("Application create resolves auto icon ids")]
	[AllureDescription("Uses the real clio MCP server to call create-app with icon-id='auto' and verifies that automatic icon resolution still produces structured application metadata.")]
	public async Task ApplicationCreate_Should_Support_Auto_IconId() {
		// Arrange
		McpE2ESettings settings = TestConfiguration.Load();
		if (!settings.AllowDestructiveMcpTests) {
			Assert.Ignore("Set McpE2E:AllowDestructiveMcpTests=true to run create-app auto icon end-to-end tests.");
		}

		TestConfiguration.EnsureSandboxIsConfigured(settings);

		// Act
		ApplicationInfoActResult actResult = await GetOrCreateWebOnlyAutoIconApplicationAsync(settings);
		// Diagnostic: dump the create payload before anything asserts on it, so a create that failed on the
		// environment is visible in the run output even when the assertion below is the first thing to notice.
		TestContext.Out.WriteLine($"[create payload] {DescribeCallResult(actResult.CallResult)}");

		// Assert
		actResult.CallResult.IsError.Should().NotBeTrue(
			because: $"icon-id='auto' should resolve a usable icon before CreateApp is called. Actual result: {DescribeCallResult(actResult.CallResult)}");
		// The envelope error and the raw payload are inlined in the reason on purpose: create-app reports WHY
		// it failed in `error`, and without it this assertion reads only "found False" - which is exactly how
		// this intermittent failure reached CI with nothing to diagnose (issue #1119, same gap #1101 closed
		// for the canonical-main-entity assertion).
		actResult.Result.Success.Should().BeTrue(
			because: "auto icon resolution should still return the normal success envelope. "
				+ $"Actual create-app error: '{actResult.Result.Error}'. "
				+ $"Actual create-app payload: {DescribeCallResult(actResult.CallResult)}");
		actResult.Result.PackageName.Should().NotBeNullOrWhiteSpace(
			because: "the auto-icon create flow should still return structured application metadata. "
				+ $"Actual create-app payload: {DescribeCallResult(actResult.CallResult)}");
	}

	private static async Task<ApplicationArrangeContext> ArrangeAsync(McpE2ESettings settings, TimeSpan timeout) {
		settings.ClioProcessPath = TestConfiguration.ResolveFreshClioProcessPath();
		// The fixture shares one server, and one of its tests runs a sync-schemas batch.
		TestConfiguration.RaiseResponseDeadlineForSchemaSync(settings);
		CancellationTokenSource cancellationTokenSource = new(timeout);
		string environmentName = await ResolveReachableEnvironmentAsync(settings);
		McpServerSession session = await GetOrStartSharedSessionAsync(settings, cancellationTokenSource.Token);
		return new ApplicationArrangeContext(environmentName, session, cancellationTokenSource);
	}

	/// <summary>
	/// Returns this fixture's single MCP server process, starting it on first use.
	/// </summary>
	/// <remarks>
	/// Every test here used to start its own child server: 16 process lifecycles for one fixture, each
	/// costing roughly 1.8 s to start and 0.5 s to tear down, none of which TeamCity bills to a test.
	/// The tests share a read/create workload against one environment and none of them mutates server
	/// state at startup, so one process serves them all. The fixture is <c>[NonParallelizable]</c>, so
	/// the lazy start needs no lock. Started lazily rather than in <c>[OneTimeSetUp]</c> on purpose: an
	/// <c>Assert.Ignore</c> raised from one-time setup skips the WHOLE fixture, which would hide the
	/// tests that need no reachable stand.
	/// </remarks>
	/// <param name="settings">Settings for the child process.</param>
	/// <param name="cancellationToken">Bounds the start.</param>
	/// <returns>The shared session.</returns>
	private static async Task<McpServerSession> GetOrStartSharedSessionAsync(
		McpE2ESettings settings,
		CancellationToken cancellationToken) =>
		_sharedSession ??= await McpServerSession.StartAsync(settings, cancellationToken);

	private static McpServerSession? _sharedSession;

	[OneTimeTearDown]
	public static async Task StopSharedSessionAsync() {
		if (_sharedSession is not null) {
			await _sharedSession.DisposeAsync();
			_sharedSession = null;
		}
	}

	private static async Task<string> ResolveReachableEnvironmentAsync(McpE2ESettings settings) =>
		// Destructive fixture: configured-only. The AllowDestructiveMcpTests opt-in authorizes writes to
		// the disposable stand named in settings, never to a fallback environment that merely answers.
		await ReachableSandboxEnvironment.ResolveConfiguredOrIgnoreAsync(
			settings,
			$"application MCP E2E requires the configured sandbox environment '{settings.Sandbox.EnvironmentName}' to be set and reachable.");

	/// <summary>
	/// Fails the test when list-apps itself failed. Call it BEFORE
	/// <see cref="SeededApplicationResolver.GetOrIgnore"/>: a failed list-apps carries no application list,
	/// so the resolver would otherwise report the test as ignored ("install the seed package") and the
	/// tool's own error would never be printed.
	/// </summary>
	private static void AssertListAppsSucceeded(ApplicationListActResult listResult) {
		listResult.CallResult.IsError.Should().NotBeTrue(
			because: $"a valid list-apps request should return a structured MCP payload instead of a transport-level error. Actual result: {DescribeCallResult(listResult.CallResult)}");
		listResult.Result.Success.Should().BeTrue(
			because: "list-apps should succeed before the seeded installed application can be validated. "
				+ $"Actual list-apps error: '{listResult.Result.Error}'. "
				+ $"Actual list-apps payload: {DescribeCallResult(listResult.CallResult)}");
	}

	private static async Task<ApplicationListActResult> ActListAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName) {
		CallToolResult callResult = await CallListAsync(session, cancellationToken, environmentName);
		ApplicationListResponseEnvelope result = ApplicationResultParser.ExtractList(callResult);
		return new ApplicationListActResult(callResult, result);
	}

	private static async Task<ApplicationInfoActResult> ActInfoAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string? id,
		string? code) {
		CallToolResult callResult = await CallInfoAsync(session, cancellationToken, environmentName, id, code);
		ApplicationContextResponseEnvelope result;
		try {
			result = ApplicationResultParser.ExtractInfo(callResult);
		}
		catch (InvalidOperationException exception) {
			throw new InvalidOperationException(
				$"{exception.Message} Raw result: {DescribeCallResult(callResult)}",
				exception);
		}
		return new ApplicationInfoActResult(callResult, result);
	}

	private static async Task<ApplicationContextResponseEnvelope> ActInfoFailureAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string? id,
		string? code) {
		CallToolResult callResult = await CallInfoAsync(session, cancellationToken, environmentName, id, code);
		callResult.IsError.Should().NotBeTrue(
			because: $"structured get-app-info failures should be returned in the payload instead of as MCP invocation errors. Actual result: {DescribeCallResult(callResult)}");
		return ApplicationResultParser.ExtractInfo(callResult);
	}

	private static async Task<ApplicationInfoActResult> WaitForCanonicalMainEntityAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string applicationCode,
		string expectedCaption,
		string expectedVirtualEntityName) {
		// The canonical main entity schema name equals the installed application code, so the same
		// value is both the get-app-info lookup code and the expected entity name in the readback.
		// Gate the poll on the fully-settled state the downstream assertions check: the entity must be
		// present AND its caption must already be the installed application name. The sync-schemas
		// recompile that delays entity visibility also delays the caption recompute, so polling on Name
		// alone can return early on an entity whose caption is still the "Base object" fallback, leaving
		// the caption assertion flaky. Requiring the caption here closes that race instead of relocating it.
		for (int attempt = 1; attempt < CanonicalMainEntityReadbackAttempts; attempt++) {
			try {
				ApplicationInfoActResult candidate = await ActInfoAsync(
					session, cancellationToken, environmentName, id: null, code: applicationCode);
				if (ContainsExpectedEntities(
					candidate, applicationCode, expectedCaption, expectedVirtualEntityName)) {
					return candidate;
				}
			}
			catch (InvalidOperationException exception) {
				// get-app-info can transiently fail to read the just-recompiled schema while the
				// server is still settling after sync-schemas; keep polling within the window. Each
				// attempt writes a payload dump, so discard it here - otherwise one settling window
				// leaves a dump per poll in the published TestResults artifact.
				PayloadDumpReader.DeleteIfPresent(exception.Message);
			}

			await Task.Delay(CanonicalMainEntityReadbackPollInterval, cancellationToken);
		}

		// Final attempt outside the retry window: surface whatever get-app-info returns (or throws)
		// so the assertions report the real readback state instead of a swallowed transient error.
		return await ActInfoAsync(session, cancellationToken, environmentName, id: null, code: applicationCode);
	}

	private static bool ContainsExpectedEntities(
		ApplicationInfoActResult infoResult,
		string expectedEntityName,
		string expectedCaption,
		string expectedVirtualEntityName) {
		IReadOnlyList<ApplicationEntityEnvelope>? entities = infoResult.Result.Entities;
		return entities?.Any(entity => string.Equals(entity.Name, expectedEntityName, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(entity.Caption, expectedCaption, StringComparison.Ordinal)) == true
			&& entities.Any(entity => string.Equals(entity.Name, expectedVirtualEntityName, StringComparison.OrdinalIgnoreCase)
				&& entity.Virtual == true);
	}

	[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
		Justification = "E2E helper parameters intentionally mirror the create-app MCP request shape.")]
	private static async Task<ApplicationInfoActResult> ActCreateAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string? name,
		string? code,
		string? description,
		string templateCode,
		string? iconId,
		string? iconBackground,
		string? optionalTemplateDataJson,
		bool withMobilePages = true) {
		// Wrapped in the transient-platform-condition retry gate (issue #1106). Every muted flake this
		// helper produced answered with one of the three shapes the gate already classifies — the
		// OData-rebuild window, an HTML/login-page redirect, or a rejected implicit login — and the gate
		// existed but was wired into ONE unrelated test only. No re-authentication seam is supplied: this
		// helper receives a session it does not own and so cannot replace it. A plain retry still recovers
		// from a rejected login, by a different mechanism than the implicit one: Login() assigns a FRESH,
		// EMPTY CookieContainer before it sends, so after a rejection the cookie field is non-null and
		// InitAuthCookie's null check will NOT log in again - recovery comes from ReauthExecutor detecting
		// the login page / 401 on the retried request and re-authenticating there. The sibling gated test
		// above restarts the whole MCP session for this case; it can, because it owns the session it
		// started. This helper does not, and the cheaper path is sufficient.
		// A retried create-app resubmits the SAME name and code; that is safe for the same two reasons the
		// progress-marker test documents — the platform rejects a genuine duplicate create outright, and
		// the gate excludes the two "the create may already have happened" prefixes.
		CallToolResult callResult = await TransientPlatformConditionRetryGate.InvokeWithRetryAsync(
			attemptToken => CallCreateAsync(
				session,
				attemptToken,
				environmentName,
				name,
				code,
				description,
				templateCode,
				iconId,
				iconBackground,
				optionalTemplateDataJson,
				withMobilePages),
			reauthenticateAsync: null,
			cancellationToken);
		ApplicationContextResponseEnvelope result;
		try {
			result = ApplicationResultParser.ExtractInfo(callResult);
		}
		catch (InvalidOperationException exception) {
			throw new InvalidOperationException(
				$"{exception.Message} Raw result: {DescribeCallResult(callResult)}",
				exception);
		}
		return new ApplicationInfoActResult(callResult, result);
	}

	[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
		Justification = "E2E helper parameters intentionally mirror the create-app MCP request shape.")]
	private static async Task<ApplicationContextResponseEnvelope> ActCreateFailureAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string? name,
		string? code,
		string? description,
		string templateCode,
		string? iconId,
		string? iconBackground,
		string? optionalTemplateDataJson) {
		CallToolResult callResult = await CallCreateAsync(
			session,
			cancellationToken,
			environmentName,
			name,
			code,
			description,
			templateCode,
			iconId,
			iconBackground,
			optionalTemplateDataJson);
		callResult.IsError.Should().NotBeTrue(
			because: $"structured create-app failures should be returned in the payload instead of as MCP invocation errors. Actual result: {DescribeCallResult(callResult)}");
		return ApplicationResultParser.ExtractInfo(callResult);
	}

	private static async Task<CallToolResult> CallListAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName) {
		IList<McpClientTool> tools = await session.ListToolsAsync(cancellationToken);
		tools.Select(tool => tool.Name).Should().Contain(ListToolName,
			because: "the list-apps MCP tool must be advertised before the end-to-end call can be executed");

		return await session.CallToolAsync(
			ListToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName
				}
			},
			cancellationToken);
	}

	private static async Task<CallToolResult> CallInfoAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string? id,
		string? code) {
		IList<McpClientTool> tools = await session.ListToolsAsync(cancellationToken);
		tools.Select(tool => tool.Name).Should().Contain(InfoToolName,
			because: "the get-app-info MCP tool must be advertised before the end-to-end call can be executed");

		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName
		};
		if (!string.IsNullOrWhiteSpace(id)) {
			args["id"] = id;
		}

		if (!string.IsNullOrWhiteSpace(code)) {
			args["code"] = code;
		}

		return await session.CallToolAsync(
			InfoToolName,
			new Dictionary<string, object?> {
				["args"] = args
			},
			cancellationToken);
	}

	[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
		Justification = "E2E helper parameters intentionally mirror the create-app MCP request shape.")]
	private static async Task<CallToolResult> CallCreateAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string? name,
		string? code,
		string? description,
		string templateCode,
		string? iconId,
		string? iconBackground,
		string? optionalTemplateDataJson,
		bool withMobilePages = true) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(CreateToolName,
			because: "the create-app MCP tool must be discoverable via the get-tool-contract compact index before the end-to-end call can be executed");

		return await session.CallToolAsync(
			CreateToolName,
			new Dictionary<string, object?> {
				["args"] = BuildCreateArgs(
					environmentName,
					name,
					code,
					description,
					templateCode,
					iconId,
					iconBackground,
					optionalTemplateDataJson,
					withMobilePages)
			},
			cancellationToken);
	}

	private static async Task<CallToolResult> CallSchemaSyncUpdateCanonicalMainEntityAsync(
		McpServerSession session,
		CancellationToken cancellationToken,
		string environmentName,
		string packageName,
		string schemaName,
		string addedColumnName,
		string virtualSchemaName) {
		IReadOnlyCollection<string> reachableToolNames = await session.ListReachableToolNamesAsync(cancellationToken);
		reachableToolNames.Should().Contain(SchemaSyncToolName,
			because: "the sync-schemas MCP tool must be discoverable via the get-tool-contract compact index before the canonical-main-entity regression scenario can be executed");

		return await session.CallToolAsync(
			SchemaSyncToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["package-name"] = packageName,
					["operations"] = new object?[] {
						new Dictionary<string, object?> {
							["type"] = "update-entity",
							["schema-name"] = schemaName,
							["update-operations"] = new object?[] {
								new Dictionary<string, object?> {
									["action"] = "add",
									["column-name"] = addedColumnName,
									["type"] = "Text",
									["title-localizations"] = BuildLocalizations("Status"),
									// A Const default written through the structured field — the readback below must
									// surface it as default-value-config, proving the #969 round trip end to end.
									["default-value-config"] = new Dictionary<string, object?> {
										["source"] = "Const",
										["value"] = "Default status"
									}
								}
							}
						},
						new Dictionary<string, object?> {
							["type"] = "create-entity",
							["schema-name"] = virtualSchemaName,
							["title-localizations"] = BuildLocalizations("Virtual item"),
							["is-virtual"] = true
						}
					}
				}
			},
			cancellationToken);
	}

	[SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters",
		Justification = "E2E helper parameters intentionally mirror the create-app MCP request shape.")]
	private static Dictionary<string, object?> BuildCreateArgs(
		string environmentName,
		string? name,
		string? code,
		string? description,
		string templateCode,
		string? iconId,
		string? iconBackground,
		string? optionalTemplateDataJson,
		bool withMobilePages = true) {
		Dictionary<string, object?> args = new() {
			["environment-name"] = environmentName,
			["name"] = name,
			["code"] = code,
			["template-code"] = templateCode,
			["with-mobile-pages"] = withMobilePages,
		};
		if (!string.IsNullOrWhiteSpace(description)) {
			args["description"] = description;
		}

		if (!string.IsNullOrWhiteSpace(iconBackground)) {
			args["icon-background"] = iconBackground;
		}

		if (!string.IsNullOrWhiteSpace(iconId)) {
			args["icon-id"] = iconId;
		}

		if (!string.IsNullOrWhiteSpace(optionalTemplateDataJson)) {
			args["optional-template-data-json"] = optionalTemplateDataJson;
		}

		return args;
	}

	private static Dictionary<string, object?> BuildLocalizations(string value) {
		return new Dictionary<string, object?> {
			["en-US"] = value
		};
	}

	private static JsonElement ExtractSchemaSyncResponse(CallToolResult callResult) {
		if (TryExtractSchemaSyncResponse(callResult.StructuredContent, out JsonElement structuredPayload)) {
			return structuredPayload;
		}

		if (TryExtractSchemaSyncResponse(callResult.Content, out JsonElement contentPayload)) {
			return contentPayload;
		}

		throw new InvalidOperationException(
			"Could not parse SchemaSyncResponse MCP result: "
			+ McpResultDiagnostics.Describe(callResult));
	}

	private static bool TryExtractSchemaSyncResponse(object? value, out JsonElement payload) {
		if (value is null) {
			payload = default;
			return false;
		}

		JsonElement element = JsonSerializer.SerializeToElement(value);
		if (TryExtractSchemaSyncPayloadElement(element, out payload)) {
			return true;
		}

		if (element.ValueKind == JsonValueKind.Array) {
			foreach (JsonElement item in element.EnumerateArray()) {
				if (TryGetTextPayload(item, out string? textPayload) &&
					!string.IsNullOrWhiteSpace(textPayload) &&
					TryParseJson(textPayload, out JsonElement parsedPayload) &&
					TryExtractSchemaSyncPayloadElement(parsedPayload, out payload)) {
					return true;
				}
			}
		}

		if (element.ValueKind == JsonValueKind.String) {
			string? textPayload = element.GetString();
			if (!string.IsNullOrWhiteSpace(textPayload) &&
				TryParseJson(textPayload, out JsonElement parsedPayload) &&
				TryExtractSchemaSyncPayloadElement(parsedPayload, out payload)) {
				return true;
			}
		}

		payload = default;
		return false;
	}

	private static bool TryExtractSchemaSyncPayloadElement(JsonElement element, out JsonElement payload) {
		if (element.ValueKind == JsonValueKind.Object &&
			element.TryGetProperty("success", out JsonElement successElement) &&
			successElement.ValueKind is JsonValueKind.True or JsonValueKind.False &&
			element.TryGetProperty("results", out JsonElement resultsElement) &&
			resultsElement.ValueKind == JsonValueKind.Array) {
			payload = element;
			return true;
		}

		payload = default;
		return false;
	}

	private static bool TryGetTextPayload(JsonElement element, out string? textPayload) {
		textPayload = null;
		if (element.ValueKind != JsonValueKind.Object) {
			return false;
		}

		if (element.TryGetProperty("text", out JsonElement textElement) &&
			textElement.ValueKind == JsonValueKind.String) {
			textPayload = textElement.GetString();
			return true;
		}

		return false;
	}

	private static bool TryParseJson(string value, out JsonElement element) {
		try {
			element = JsonSerializer.SerializeToElement(JsonSerializer.Deserialize<JsonElement>(value));
			return true;
		}
		catch (JsonException) {
			element = default;
			return false;
		}
	}

	private static async Task<T> AwaitWithTestProgressAsync<T>(
		Task<T> operation,
		string operationName,
		CancellationToken cancellationToken) {
		while (!operation.IsCompleted) {
			Task delay = Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
			if (await Task.WhenAny(operation, delay) == operation) {
				break;
			}

			cancellationToken.ThrowIfCancellationRequested();
			TestContext.Progress.WriteLine($"[heartbeat] Waiting for {operationName}...");
		}

		return await operation;
	}

	/// <summary>
	/// Position of the first progress message containing <paramref name="marker"/>, or -1 when absent.
	/// </summary>
	private static int IndexOfMarker(List<string> messages, string marker) {
		return messages.FindIndex(message => message.Contains(marker, StringComparison.Ordinal));
	}

	private static string DescribeCallResult(CallToolResult callResult) {
		return JsonSerializer.Serialize(new {
			callResult.IsError,
			StructuredContent = callResult.StructuredContent,
			Content = callResult.Content
		});
	}

	private sealed record ApplicationArrangeContext(
		string EnvironmentName,
		McpServerSession Session,
		CancellationTokenSource CancellationTokenSource) : IAsyncDisposable {
		/// <summary>
		/// Releases only what this test owns. The session is the fixture's, shared by every test here and
		/// disposed once in <c>[OneTimeTearDown]</c>; disposing it per test is what made the fixture pay
		/// 16 process lifecycles.
		/// </summary>
		public ValueTask DisposeAsync() {
			CancellationTokenSource.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	private sealed record ApplicationListActResult(
		CallToolResult CallResult,
		ApplicationListResponseEnvelope Result);

	private sealed record ApplicationInfoActResult(
		CallToolResult CallResult,
		ApplicationContextResponseEnvelope Result);

	/// <summary>
	/// Creates — once for this fixture — one application with <c>icon-id='auto'</c> and
	/// <c>with-mobile-pages=false</c>, and returns that single create's result to every test that asserts
	/// on it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The auto-icon test and the web-only test each used to create an application of their own. A
	/// create-app is a real Creatio compile — roughly 40 s each on CI — and the two options are
	/// orthogonal: resolving an icon has nothing to do with suppressing mobile pages, so one create
	/// carrying both exercises both paths without weakening either assertion. The tests stay separate,
	/// so a failure still names which property broke.
	/// </para>
	/// <para>
	/// Lazy rather than <c>[OneTimeSetUp]</c>: the destructive-tests gate and the sandbox check are
	/// per-test <c>Assert.Ignore</c>s, and an ignore raised from one-time setup would skip the whole
	/// fixture. The fixture is <c>[NonParallelizable]</c>, so the lazy create needs no lock.
	/// </para>
	/// </remarks>
	/// <param name="settings">Settings for the MCP session.</param>
	/// <returns>The shared create-app result.</returns>
	private static async Task<ApplicationInfoActResult> GetOrCreateWebOnlyAutoIconApplicationAsync(
		McpE2ESettings settings) {
		if (_webOnlyAutoIconApplication is not null) {
			return _webOnlyAutoIconApplication;
		}
		// Budget raised from 10 to 15 minutes because ActCreateAsync now retries a KNOWN transient
		// platform answer (issue #1106) and this one CancellationTokenSource covers the whole create. The
		// gate's window is additive, not free. Its OverallDeadline is WALL-CLOCK and counts the attempts
		// themselves, so the real cost is bounded by 3 minutes rather than by attempt count. An exhausted
		// token does NOT degrade gracefully - Task.Delay and CallToolAsync throw OperationCanceledException
		// instead of the gate returning its last answer, losing both the documented "the test's own
		// assertions still decide" property and the payload diagnostics. 15 minutes matches the sibling
		// gated tests and leaves headroom over that ceiling.
		ApplicationArrangeContext arrangeContext = await ArrangeAsync(settings, TimeSpan.FromMinutes(15));
		await using (arrangeContext) {
			string suffix = Guid.NewGuid().ToString("N")[..8];
			_webOnlyAutoIconApplication = await ActCreateAsync(
				arrangeContext.Session,
				arrangeContext.CancellationTokenSource.Token,
				arrangeContext.EnvironmentName,
				name: $"Codex Auto Icon Web Only {suffix}",
				code: $"UsrAutoIconWeb{suffix}",
				description: null,
				templateCode: ApplicationTemplateCode,
				iconId: "auto",
				iconBackground: ApplicationIconBackground,
				optionalTemplateDataJson: null,
				withMobilePages: false);
		}
		return _webOnlyAutoIconApplication;
	}

	private static ApplicationInfoActResult? _webOnlyAutoIconApplication;

}
