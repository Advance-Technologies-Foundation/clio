using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Clio.Mcp.E2E;
using Clio.Mcp.E2E.Support;
using Clio.Mcp.E2E.Support.Configuration;
using Clio.Tests.Command;
using Clio.Tests.Command.ProcessModel;
using Clio.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests;

/// <summary>
/// Guard tests for MCP e2e fixture scheduling policy.
/// </summary>
/// <remarks>
/// This guard lives in <c>clio.tests</c> (not <c>clio.mcp.e2e</c>) so it runs in the standard
/// pre-merge Unit lane (<c>dotnet test clio.tests.csproj --filter "TestCategory!=Integration"</c>).
/// It reflects over the <c>clio.mcp.e2e</c> assembly via a project reference; the e2e tests
/// themselves are not executed here.
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class McpFixturePolicyTests {

	/// <summary>
	/// The repository root, four levels above the test output directory
	/// (<c>clio.tests/bin/&lt;configuration&gt;/&lt;framework&gt;</c>).
	/// </summary>
	private static readonly string RepositoryRoot =
		Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

	[Test]
	[Description("Verifies that every fixture containing Sandbox tests is class-level NonParallelizable.")]
	public void SandboxFixtures_ShouldBeNonParallelizable_WhenTheyContainSandboxTests() {
		// Arrange
		IReadOnlyList<Type> sandboxFixtures = GetFixturesWithCategory("McpE2E.Sandbox");

		// Act
		Type[] missingGuard = sandboxFixtures
			.Where(fixture => fixture.GetCustomAttribute<NonParallelizableAttribute>(inherit: true) is null)
			.OrderBy(fixture => fixture.FullName, StringComparer.Ordinal)
			.ToArray();

		// Assert
		missingGuard.Should().BeEmpty(
			because: "Sandbox tests touch the shared destructive stand and must never run in parallel");
	}

	[Test]
	[Description("Verifies that NoEnvironment-only fixtures are not forced to be NonParallelizable by the Sandbox guard.")]
	public void SandboxFixtureGuard_ShouldIgnoreNoEnvironmentOnlyFixtures() {
		// Arrange
		IReadOnlyList<Type> noEnvironmentOnlyFixtures = GetFixturesWithCategory("McpE2E.NoEnvironment")
			.Where(fixture => !FixtureHasCategory(fixture, "McpE2E.Sandbox"))
			.ToArray();

		// Act
		bool hasNoEnvironmentOnlyFixtures = noEnvironmentOnlyFixtures.Count > 0;

		// Assert
		hasNoEnvironmentOnlyFixtures.Should().BeTrue(
			because: "the policy guard should remain scoped to Sandbox fixtures only");
		noEnvironmentOnlyFixtures.Should().Contain(typeof(ExperimentalToolE2ETests),
			because: "ExperimentalToolE2ETests is a known NoEnvironment-only fixture and should not be treated as Sandbox");
	}

	[Test]
	[Description("Verifies that no e2e test carries both the NoEnvironment and the Sandbox tier: the GitHub NoEnvironment job has no site, and TeamCity pull request runs exclude NoEnvironment, so such a test checks nothing in either run.")]
	public void E2ETests_ShouldNotCarryBothInfrastructureTiers() {
		// Arrange
		(string Name, HashSet<string> Categories)[] tests = typeof(ExperimentalToolE2ETests).Assembly.GetTypes()
			.Where(type => type.IsClass && !type.IsAbstract)
			.SelectMany(fixture => fixture
				.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
				.Where(IsNUnitTest)
				.Select(method => (Name: $"{fixture.FullName}.{method.Name}", Categories: GetEffectiveCategories(fixture, method))))
			.ToArray();

		// Act
		string[] testsWithBothTiers = tests
			.Where(test => test.Categories.Contains("McpE2E.NoEnvironment") && test.Categories.Contains("McpE2E.Sandbox"))
			.Select(test => test.Name)
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();

		// Assert
		tests.Should().Contain(test => test.Categories.Contains("McpE2E.NoEnvironment"),
			because: "an empty NoEnvironment set would make this guard pin nothing");
		tests.Should().Contain(test => test.Categories.Contains("McpE2E.Sandbox"),
			because: "an empty Sandbox set would make this guard pin nothing");
		testsWithBothTiers.Should().BeEmpty(
			because: "a test inherits the categories of its fixture, so a Sandbox test belongs in a fixture without McpE2E.NoEnvironment. "
				+ "Offenders: " + string.Join(", ", testsWithBothTiers));
	}

	private static bool IsNUnitTest(MethodInfo method) =>
		method.GetCustomAttributes(inherit: true)
			.Any(attribute => attribute is NUnit.Framework.Interfaces.ITestBuilder or NUnit.Framework.Interfaces.ISimpleTestBuilder);

	private static HashSet<string> GetEffectiveCategories(Type fixture, MethodInfo method) =>
		fixture.GetCustomAttributes<CategoryAttribute>(inherit: true)
			.Concat(method.GetCustomAttributes<CategoryAttribute>(inherit: true))
			.Select(category => category.Name)
			.ToHashSet(StringComparer.Ordinal);

	[Test]
	[Description("Verifies that every destructive LocalOnly fixture stays [Explicit] and retains the McpE2E.Sandbox and McpE2E.Manual categories so it can never run automatically in CI.")]
	public void LocalOnlyDestructiveFixtures_ShouldStayExplicitAndRetainSandboxAndManual_WhenTheyTearDownSharedStand() {
		// Arrange
		IReadOnlyList<Type> localOnlyFixtures = GetFixturesWithCategory("LocalOnly");

		// Act
		Type[] misconfigured = localOnlyFixtures
			.Where(fixture => fixture.GetCustomAttribute<ExplicitAttribute>(inherit: true) is null
				|| !FixtureHasCategory(fixture, "McpE2E.Sandbox")
				|| !FixtureHasCategory(fixture, "McpE2E.Manual"))
			.OrderBy(fixture => fixture.FullName, StringComparer.Ordinal)
			.ToArray();

		// Assert
		localOnlyFixtures.Should().Contain(typeof(UninstallCreatioWarningE2ETests),
			because: "UninstallCreatioWarningE2ETests is a documented LocalOnly member; if it lost the category this invariant must fail rather than pass on the remaining fixture");
		localOnlyFixtures.Should().Contain(typeof(DbHubLifecycleWarningE2ETests),
			because: "DbHubLifecycleWarningE2ETests is the other documented LocalOnly member; asserting it explicitly stops a silent category drop from being masked by the open-ended scan");
		localOnlyFixtures.Should().Contain(typeof(DataBindingDbColorSchemaE2ETests),
			because: "DataBindingDbColorSchemaE2ETests publishes a schema through create-entity-schema, which starts the global OData rebuild; if it lost the category it would run in the automatic lane again and make every concurrent test on the shared stand fail with \"Creatio is currently rebuilding the OData library\"");
		localOnlyFixtures.Should().Contain(typeof(DeleteSchemaToolE2ETests),
			because: "DeleteSchemaToolE2ETests publishes a schema through create-entity-schema before deleting it, which starts the global OData rebuild; if it lost the category it would run in the automatic lane and break concurrent tests on the shared stand");
		misconfigured.Should().BeEmpty(
			because: "a destructive LocalOnly fixture must stay [Explicit] and keep McpE2E.Sandbox + McpE2E.Manual (additive-only per the tiering spec) so it never runs automatically in CI nor drops its tier classification");
	}

	[Test]
	[Description("Keeps the Creatio merge E2E fixtures explicit and manual so GitHub Actions and TeamCity never execute them automatically.")]
	public void CreatioMergeFixtures_ShouldStayExplicitAndManual_WhenTheyAreDeveloperLocal() {
		// Arrange
		Type[] fixtures = [
			typeof(CreatioArtifactMergeToolE2ETests),
			typeof(CreatioArtifactMergeGitLabE2ETests)
		];

		// Act
		Type[] misconfigured = fixtures
			.Where(fixture => fixture.GetCustomAttribute<ExplicitAttribute>(inherit: true) is null
				|| !FixtureHasCategory(fixture, "McpE2E.Manual"))
			.ToArray();

		// Assert
		misconfigured.Should().BeEmpty(
			because: "the feature owner requires all Creatio merge E2E coverage to remain outside automatic GitHub and TeamCity execution");
	}

	[TestCase(typeof(SchemaSyncToolE2ETests), nameof(SchemaSyncToolE2ETests.SchemaSync_ShouldKeepTemporalTypesApart_WhenDateAndTimeAreWritten))]
	[TestCase(typeof(SchemaSyncToolE2ETests), nameof(SchemaSyncToolE2ETests.SchemaSync_ShouldPersistDbView_WhenCreatedAndReplayed))]
	[TestCase(typeof(SchemaSyncToolE2ETests), nameof(SchemaSyncToolE2ETests.ModifyEntitySchemaColumn_ShouldKeepPermissionSwitches_WhenItCreatesAReplacingSchema))]
	[TestCase(typeof(EntitySchemaToolE2ETests), nameof(EntitySchemaToolE2ETests.EntitySchema_ShouldPersistDbView_WhenCreatedAndUpdated))]
	[TestCase(typeof(EntitySchemaToolE2ETests), nameof(EntitySchemaToolE2ETests.CreateEntitySchema_Should_Override_Inherited_Folder_And_Refuse_Unrelated_Target))]
	[Description("Keeps schema-publishing probes explicit and manual without disabling shared fixtures automatic tests.")]
	public void PublishingProbe_ShouldStayExplicitAndManual_WhenSharingAnAutomaticFixture(Type fixture, string methodName) {
		// Arrange
		MethodInfo method = fixture.GetMethod(methodName)!;

		// Act
		ExplicitAttribute? explicitGuard = method.GetCustomAttribute<ExplicitAttribute>();
		string[] categories = method.GetCustomAttributes<CategoryAttribute>().Select(attribute => attribute.Name).ToArray();

		// Assert
		explicitGuard.Should().NotBeNull(because: "schema publication must require an explicitly selected local run");
		categories.Should().Contain("McpE2E.Manual", because: "the publishing probe must remain outside automatic test lanes");
		fixture.GetCustomAttribute<ExplicitAttribute>().Should().BeNull(because: "existing automatic sync-schemas coverage must remain enabled");
		FixtureHasCategory(fixture, "McpE2E.Sandbox").Should().BeTrue(because: "the probe still requires an exclusively owned Creatio sandbox");
	}

	[Test]
	[Description("Asserts the off-stand tests that cover the uninstall warning contract still exist, since UninstallCreatioWarningE2ETests is [Explicit] and never runs in CI to catch a regression itself.")]
	public void UninstallWarningContract_ShouldStayCoveredOffStand_WhenExplicitFixtureNeverRunsInCi() {
		// Arrange
		(Type Fixture, string Method)[] coveringTests = [
			(typeof(CreatioUninstallerTestFixture),
				nameof(CreatioUninstallerTestFixture.UninstallByEnvironmentName_ShouldWarnAndContinueUnregister_WhenProfileDeletionFails)),
			(typeof(AppPoolProfileCleanerTests),
				nameof(AppPoolProfileCleanerTests.TryDelete_ShouldReturnWarningAfterThreeAttempts_WhenNativeDeletionKeepsFailing))
		];

		// Act
		string[] missing = coveringTests
			.Where(covering => covering.Fixture.GetMethod(covering.Method,
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is null)
			.Select(covering => $"{covering.Fixture.Name}.{covering.Method}")
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();

		// Assert
		missing.Should().BeEmpty(
			because: "the developer-local uninstall exemption relies on these off-stand tests as the only automated guard of the warning contract; a rename or removal must fail here and point back to the exemption rather than silently losing coverage");
	}

	[Test]
	[Description("Asserts the off-stand tests that cover the Color data-binding contract still exist, since DataBindingDbColorSchemaE2ETests is [Explicit] and never runs in CI to catch a regression itself.")]
	public void ColorDataBindingContract_ShouldStayCoveredOffStand_WhenExplicitFixtureNeverRunsInCi() {
		// Arrange
		(Type Fixture, string Method)[] coveringTests = [
			(typeof(SchemaTestFixture),
				nameof(SchemaTestFixture.FromRuntimeValueType_Should_Map_Color_To_NativeColorDataType)),
			(typeof(SchemaTestFixture),
				nameof(SchemaTestFixture.IsStringLike_Should_Reject_Color_So_It_Stays_Out_Of_Localization_Rows)),
			(typeof(DataBindingValueConverterTests),
				nameof(DataBindingValueConverterTests.ConvertValue_Should_Pass_Through_The_Hex_Literal_For_A_Color_Column)),
			(typeof(DataBindingValueConverterTests),
				nameof(DataBindingValueConverterTests.ConvertValue_Should_Reject_A_Numeric_Value_For_A_Color_Column)),
			(typeof(DataBindingValueConverterTests),
				nameof(DataBindingValueConverterTests.ConvertValue_Should_Reject_An_Object_Value_For_A_Color_Column)),
			(typeof(DataBindingDbCommandTests),
				nameof(DataBindingDbCommandTests.CreateDataBindingDb_Should_Support_Color_Runtime_Column)),
			(typeof(DataBindingDbCommandTests),
				nameof(DataBindingDbCommandTests.CreateDataBindingDb_Should_Reject_A_Numeric_Color_Value_Before_Any_Remote_Write)),
			(typeof(DataBindingDbCommandTests),
				nameof(DataBindingDbCommandTests.UpsertDataBindingRowDb_Should_Reject_An_Object_Color_Value_Before_Any_Remote_Write)),
			(typeof(DataBindingDbCommandTests),
				nameof(DataBindingDbCommandTests.UpsertDataBindingRowDb_Should_Preserve_Null_For_A_Color_Column))
		];

		// Act
		string[] missing = coveringTests
			.Where(covering => covering.Fixture.GetMethod(covering.Method,
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is null)
			.Select(covering => $"{covering.Fixture.Name}.{covering.Method}")
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToArray();

		// Assert
		missing.Should().BeEmpty(
			because: "pulling the Color round-trip out of the automatic lane is only safe while these off-stand tests remain the automated guard of the Color mapping and its wire format; a rename or removal must fail here and point back to the exemption");
	}

	private static IReadOnlyList<Type> GetFixturesWithCategory(string category) =>
		// Anchor reflection on a clio.mcp.e2e type so the guard scans the e2e assembly, not clio.tests.
		typeof(ExperimentalToolE2ETests).Assembly.GetTypes()
			.Where(type => type.IsClass && FixtureHasCategory(type, category))
			.OrderBy(type => type.FullName, StringComparer.Ordinal)
			.ToArray();

	private static bool FixtureHasCategory(Type fixtureType, string category) =>
		HasCategory(fixtureType.GetCustomAttributes<CategoryAttribute>(inherit: true), category)
		|| fixtureType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
			.Any(method => HasCategory(method.GetCustomAttributes<CategoryAttribute>(inherit: true), category));

	[Test]
	[Category("Unit")]
	[Description("A fixture that needs outbound internet must not also carry a blocking tier category. Per-method categories are additive on top of the fixture tag, so leaving one in McpE2E.NoEnvironment keeps it in the pre-merge sweep whose gate is Total == Passed AND Skipped == 0 — an egress-blocked runner then fails the gate on the skip.")]
	public void LiveNetworkFixtures_ShouldNotCarryABlockingTierCategory() {
		// Arrange
		IReadOnlyList<Type> liveFixtures = GetFixturesWithCategory("McpE2E.LiveGoogleFonts");

		// Act
		IReadOnlyList<Type> leaked = liveFixtures
			.Where(fixture => FixtureHasCategory(fixture, "McpE2E.NoEnvironment")
				|| FixtureHasCategory(fixture, "McpE2E.Sandbox"))
			.ToArray();

		// Assert
		liveFixtures.Should().NotBeEmpty(
			because: "the live Google Fonts fixture carries this category; an empty set means this guard pins nothing");
		leaked.Should().BeEmpty(
			because: "a live-network fixture selected by a blocking tier filter turns an unreachable endpoint into a gate failure instead of an excluded test");
	}

	[Test]
	[TestCase(true, false, false, Description = "A stand-touching arrange without the opt-in is denied")]
	[TestCase(true, true, true, Description = "A stand-touching arrange with the opt-in runs")]
	[TestCase(false, false, true, Description = "An arrange that never reaches a stand needs no opt-in")]
	[Description("Pins the destructive-authorization decision: an arrange step that reaches a Creatio stand runs only under McpE2E:AllowDestructiveMcpTests.")]
	public void DestructiveStandAuthorization_ShouldAllowOnlyOptedInStandAccess(
		bool touchesStand, bool allowDestructiveMcpTests, bool expected) {
		// Act
		bool authorized = DestructiveStandAuthorization.IsAuthorized(touchesStand, allowDestructiveMcpTests);

		// Assert
		authorized.Should().Be(expected,
			because: "a fixture may mutate the configured sandbox only when the developer turned the destructive opt-in on");
	}

	[Test]
	[Description("Proves the DB-first data-binding arrange wires the real destructive-opt-in decision and NUnit's ignore into the gate, so the injectable seam cannot be wired to something that always authorizes.")]
	public void DataBindingDbArrange_ShouldWireTheRealAuthorizationDecision() {
		// Arrange
		MethodInfo? productionSteps = typeof(DataBindingDbFixtureBase)
			.GetMethod("ProductionArrangeSteps", BindingFlags.Static | BindingFlags.NonPublic);
		productionSteps.Should().NotBeNull(
			because: "the arrange step reaches the stand only through the gate's seam; a rename must fail here rather than leave this guard pinning nothing");

		// Act
		DestructiveArrangeSteps steps = (DestructiveArrangeSteps)productionSteps!.Invoke(null, null)!;

		// Assert
		steps.IsAuthorized.Method.Should().BeSameAs(
			typeof(DestructiveStandAuthorization).GetMethod(nameof(DestructiveStandAuthorization.IsAuthorized)),
			because: "the seam must carry the real decision; wiring it to a delegate that always returns true would let a hand-selected fixture mutate the stand with the opt-in off");
		Assert.Throws<IgnoreException>(() => steps.Deny("denied"),
			"the deny hook must still end the run the way NUnit skips a test, not return and let the caller continue");
		//The resolvers are deliberately not invoked here: one builds clio, the other pings the stand.
	}

	[Test]
	[Description("Keeps the DB-first data-binding arrange free of any stand-touching call of its own, so everything it does to a Creatio stand goes through the destructive-opt-in gate whose ordering McpDestructiveArrangeGateTests proves.")]
	public void DataBindingDbArrange_ShouldDelegateEveryStandTouchToTheGate() {
		// Arrange
		string fixtureSourcePath = Path.Combine(
			RepositoryRoot, "clio.mcp.e2e", "DataBindingDbFixtureBase.cs");
		File.Exists(fixtureSourcePath).Should().BeTrue(
			because: $"this guard reads the arrange step from {fixtureSourcePath}; a moved file must fail here rather than pass on a missing source");

		// Act
		string arrangeBody = ReadMethodBodyWithoutComments(fixtureSourcePath,
			"private protected async Task<DataBindingDbArrangeContext> ArrangeAsync(bool requireEnvironment) {");
		string[] standTouchingCalls = [
			"ResolveReachableEnvironmentAsync",
			"ResolveFreshClioProcessPath",
			"ClioCliCommandRunner."
		];

		// Assert
		arrangeBody.Should().Contain("DestructiveArrangeGate.RunAsync(",
			because: "the arrange step must hand its work to the gate; without that call the gate's own tests guard a seam nobody uses");
		standTouchingCalls.Should().OnlyContain(call => !arrangeBody.Contains(call, StringComparison.Ordinal),
			because: "a stand-touching call made by the arrange step itself would bypass the opt-in, and unlike the previous guard this one reads the method body with its comments stripped, so a comment can no longer satisfy it");
	}

	[TestCase("shared", true, Description = "The settings file of the shared home is refused")]
	[TestCase("shared-copy", false, Description = "A home whose name only starts like the shared one is allowed")]
	[TestCase("private", false, Description = "A fixture's own home is allowed")]
	[Description("Pins the refusal that keeps an e2e fixture from replacing the settings file of the clio home the whole suite shares, which is what happens when it redirects only HOME or LOCALAPPDATA.")]
	public void SettingsOverride_ShouldRefuseOnlyTheSharedClioHome(string home, bool refused) {
		// Arrange
		string root = Path.Combine(Path.GetTempPath(), "clio-shared-home-policy");
		TestConfiguration.UseSharedClioHome(Path.Combine(root, "shared"));

		try {
			// Act
			Action overwrite = () => TemporaryClioSettingsOverride.RefuseSharedClioHome(
				Path.Combine(root, home, "appsettings.json"));

			// Assert
			if (refused) {
				overwrite.Should().Throw<InvalidOperationException>(
						because: "every other fixture resolves its environments from this file")
					.WithMessage("*IsolatedClioHome*", because: "the author must learn how to give the test its own home");
			}
			else {
				overwrite.Should().NotThrow(because: "no other fixture reads a settings file outside the shared home");
			}
		}
		finally {
			TestConfiguration.ClearSharedClioHome();
		}
	}

	/// <summary>
	/// Returns the body of the method whose declaration line is <paramref name="declaration"/>, with
	/// <c>//</c> comment lines removed, so a guard over it cannot be satisfied by prose.
	/// </summary>
	private static string ReadMethodBodyWithoutComments(string sourcePath, string declaration) {
		string[] lines = File.ReadAllLines(sourcePath);
		int declarationIndex = Array.FindIndex(lines, line => line.Trim() == declaration);
		declarationIndex.Should().BeGreaterThan(-1,
			because: $"the guard locates the method by its declaration '{declaration}'; a changed signature must fail here rather than scan nothing");

		List<string> body = [];
		int depth = 0;
		for (int index = declarationIndex; index < lines.Length; index++) {
			string line = lines[index];
			depth += line.Count(character => character == '{') - line.Count(character => character == '}');
			if (index > declarationIndex && !line.TrimStart().StartsWith("//", StringComparison.Ordinal)) {
				body.Add(line);
			}
			if (index > declarationIndex && depth == 0) {
				break;
			}
		}
		return string.Join(Environment.NewLine, body);
	}

	[Test]
	[Description("Pins the destructive-target decision: a fixture that gates on McpE2E:AllowDestructiveMcpTests must resolve its environment configured-only, never through the resolver that falls back to another registered stand.")]
	public void DestructiveFixtures_ShouldResolveTheConfiguredEnvironment_NotTheFallback() {
		// Arrange
		string e2eProjectDirectory = Path.Combine(RepositoryRoot, "clio.mcp.e2e");
		Directory.Exists(e2eProjectDirectory).Should().BeTrue(
			because: $"this guard reads fixture sources from {e2eProjectDirectory}; a moved project must fail here rather than pass on an empty set");
		string[] fixtureSourcePaths = Directory
			.GetFiles(e2eProjectDirectory, "*E2ETests.cs", SearchOption.TopDirectoryOnly)
			.OrderBy(path => path, StringComparer.Ordinal)
			.ToArray();

		// Act
		// The scan is deliberately narrowed to the per-fixture ResolveReachableEnvironmentAsync helper.
		// A read-only test may legitimately take the fallback inline - sync-pages has three that reject a
		// body before any remote save - and pinning the whole file would forbid that too.
		string[] offenders = fixtureSourcePaths
			.Where(path => {
				string source = File.ReadAllText(path);
				if (!source.Contains("AllowDestructiveMcpTests", StringComparison.Ordinal)) {
					return false;
				}
				int helperIndex = source.IndexOf(
					"Task<string> ResolveReachableEnvironmentAsync", StringComparison.Ordinal);
				if (helperIndex < 0) {
					return false;
				}
				int nextMemberIndex = source.IndexOf("\n\tprivate static ", helperIndex + 1, StringComparison.Ordinal);
				string helperBody = nextMemberIndex < 0
					? source[helperIndex..]
					: source[helperIndex..nextMemberIndex];
				return helperBody.Contains(
					"ReachableSandboxEnvironment.ResolveOrIgnoreAsync", StringComparison.Ordinal);
			})
			.Select(Path.GetFileName)
			.ToArray()!;

		// Assert
		fixtureSourcePaths.Should().NotBeEmpty(
			because: "an empty fixture set would make this guard pin nothing while still reporting green");
		offenders.Should().BeEmpty(
			because: "the destructive opt-in authorizes writes to the disposable stand named in McpE2E:Sandbox:EnvironmentName, "
				+ "not to whatever other registered environment happens to answer; a fallback here lands persistent state "
				+ "on an unrelated stand and nothing reports an error. Offenders: " + string.Join(", ", offenders));
	}

	private static bool HasCategory(IEnumerable<CategoryAttribute> attributes, string category) =>
		attributes.Any(attribute => string.Equals(attribute.Name, category, StringComparison.Ordinal));
}
