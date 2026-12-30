using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Clio.Command;
using Clio.Common;
using Clio.Package;
using Clio.Project.NuGet;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

// Lives in its own file rather than appended to RemoteCommandCliogateTests.cs, where it started:
// these are the lock-in tests for the process-builder gate, and someone changing
// BundledPackages will grep under Command/ and Common/, not a file named for cliogate
// remote-command behaviour.
namespace Clio.Tests
{
    [TestFixture]
    [Category("Unit")]
    [Property("Module", "Command")]
    // Also Common: the D8 tests at the end of this fixture exercise clio/Common/RequiredPackageChecker.cs and
    // clio/Common/BundledPackageConvergence.cs, so the targeted filter a developer runs after editing the
    // convergence rule (TestCategory=Unit&Module=Common) has to reach them.
    [Property("Module", "Common")]
    [Description("Reflection lock-in tests asserting the four process-designer command options classes are gated on the bundled CrtProcessBuilder package, that the requirement is presence-only, that the hint names the install command, and that the MCP args record carries the same requirement.")]
    public class ProcessDesignerRequiresPackageAttributeTests
    {
        // The hint is the user-visible remediation channel, so it is pinned verbatim: it must name a verb
        // that actually exists. It is deliberately NOT feature-gated, because a gated verb is filtered out
        // of the parse array and the hint would then point at an unknown command.
        // Compared against the shared constant, which catches a site that spells its own hint instead of
        // reusing it. It does NOT prove the hint names a verb that exists - nothing here parses it - so the
        // verb name below is also spelled out literally, and a rename that misses this file fails here.
        // ENG-102116: it also states the cost (a configuration build and a restart for every user) and asks for
        // the user's approval, because an agent reads the refusal on a shared stand and took the bare command
        // as permission to run it.
        private const string ExpectedProcessBuilderHint =
            "Installing or updating " + BundledPackages.ProcessBuilderPackageName + " builds the environment's "
            + "configuration and restarts the site for every connected user. This refusal is not the user's "
            + "approval: ask them first, then run 'clio install-process-builder -e <environment>' (or call the "
            + "install-process-builder MCP tool).";

        private static RequiresPackageAttribute GetProcessBuilderRequirement(Type type)
            => (RequiresPackageAttribute[])type.GetCustomAttributes(typeof(RequiresPackageAttribute), inherit: false)
                is { Length: > 0 } attrs
                ? System.Array.Find(attrs, a => string.Equals(a.Name, BundledPackages.ProcessBuilderPackageName, System.StringComparison.OrdinalIgnoreCase))
                : null;

        [TestCase(typeof(DescribeProcessOptions))]
        [TestCase(typeof(ListUserTasksOptions))]
        [Test]
        [Description("The READ-side process-designer options classes are gated on the bundled package NAME presence-only: no operation they call was introduced in a particular version, and an older server merely degrades their read-back. Create/Modify are deliberately NOT here any more — their email operation shipped in the 1.2.0.1 archive, so this test's original premise expired for them; see the versioned-requirement test below. (get-process-signature is excluded — it uses the built-in DataService; see the negative test below.)")]
        public void OptionsType_ShouldDeclarePresenceOnlyProcessBuilderRequirement_WhenProcessDesignerCommand(
            Type optionsType)
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(optionsType);

            // Assert
            requirement.Should().NotBeNull(
                because: $"{optionsType.Name} must carry the declarative {BundledPackages.ProcessBuilderPackageName} requirement so the MCP gate fires");
            requirement!.Version.Should().BeNullOrEmpty(
                because: "the attribute states what THIS command needs in order to work, and each of these "
                    + "fails only when the package is absent entirely — no operation any of them calls was "
                    + "introduced in a particular version. Keeping an environment current is the separate "
                    + "convergence rule's job (IBundledPackageConvergence), which compares against the "
                    + "archive; a literal here would restate that policy in a place that cannot track it");
            requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                because: "the install hint must be consistent across all process-designer gates");
        }

        [TestCase(typeof(CreateBusinessProcessOptions), "1.6.6.299")]
        [TestCase(typeof(ModifyBusinessProcessOptions), "1.6.6.299")]
        [Test]
        [Description("Create and Modify declare a VERSIONED requirement naming the newest behaviour clio DEPENDS ON or ADVERTISES that an older server may not have. Two requirement lines meet here and no released archive carries both, so the literal is the version cut from the merged package source. From master: the element-level performer block and its reference-existence guard (1.3.1.1), the formula validator behind a mappings[] expression source, and the PlatformValidationMessage rewrite these descriptions promise (1.4.0.44) — a tightened validator takes a literal because convergence only warns. From the Approval element work: the approver an older server discards while answering success, a notification switched on with no template, an author notification with no recipient, the approver preserved across a user<->manager switch (1.4.7.0), and describe telling a WRITTEN ignoreEmailErrors from the schema-level default (1.4.11.0) — which clio ADVERTISES to agents as 'absence means not written, never off'. A rebundle that changes only documentation must NOT move this pin (1.4.8.0 and 1.4.10.0 did not); one that changes what the server reports or accepts must. It moved to 1.6.2.1 for the Send email template members, to 1.6.6.14 for the multi-instance Sub-process block, to 1.6.6.30 for the Script task, to 1.6.6.40 for sourceColumn / elementParameter.column, to 1.6.6.77 for modify-path condition names and the hand-written meta-path check (an older server stores a modify-path name verbatim and saves a meta path on an unread column green), to 1.6.6.92 for process tracing (an older server discards the build's isTracing and answers success, and refuses setTracing as an unsupported operation), to 1.6.6.99 for the File and FileCollection types and the two-level collection binder (an older server refuses File loudly but silently binds only the level a collection mapping names), and to 1.6.6.103 for the fileProcessing element (an older server refuses the fileProcessing type loudly, and a setElement carrying only the block loudly too, but drops the block with success beside another field, and builds a generic userTask naming ObjectFileProcessingUserTask with no file source that saves without error), and to 1.6.6.105, 1.6.6.106, 1.6.6.107 and then 1.6.6.109 for its Generated report and Process parameter variants and their final-review, core-reuse and review fixes (an older server refuses the report and files groups loudly, but still builds a generic userTask naming ReportFileProcessingUserTask or ProcessFileProcessingUserTask that saves green and fails at run time), and to 1.6.6.119 for itemProperties, the declared item shape of a Collection (an older server drops the member as unknown and saves a shapeless collection green), and to 1.6.6.127 for email.attachments (an older server drops the member and saves a Send email with no attachment row green), and to 1.6.6.140 for a TIGHTENED refusal rather than a new member (the attachment-source walk behind the unscoped-files refusal follows a map path as both platform readers do; a security-character change takes a literal), and to 1.6.6.150 for the webService element type and block (an older server refuses both as unknown, in a message that does not say the package is behind), then to 1.6.6.153 for mergeFrom (ENG-103990; an older server from 1.6.6.136 refuses it loudly as an undeclared key, so the raise is for the advertised member and the up-front refusal naming the update), then to 1.6.6.162 for filter-condition values (ENG-105557, for the same reason), then to 1.6.6.186 for the sendChatMessage element type and chatMessage block (for the same reason), then to 1.6.6.187 for the timerStart element type, its timer block and the setTimer operation (ENG-91849, for the same reason), then to 1.6.6.268 for the callCreatioAi element type and creatioAi block (for the same reason), then to 1.6.6.274 for the five intermediate event element types and blocks (for the same reason), then to 1.6.6.275 for setElement's caption (for the same reason), then to 1.6.6.276 for the intermediate-event review fixes (a duplicate message name refused across every level, a dropped record-wait filter reported), then to 1.6.6.277 for their review minors (a top-level message start no longer blocks a wait of its name, inner flows report branchesOnActivityResult), then to 1.6.6.278 for the empty timerWait read-back (a timer with no wait of its own reads back as an empty block that replays, where an older server reads back a zero wait it then refuses), then to 1.6.6.279 for the write confirmations (a signal throw written and a wait removed under parked runs need the user's yes, where an older server saves both without asking), then to 1.6.6.280 for their texts (a removal whose running instances cannot be counted is refused too, where an older server saves it), then to 1.6.6.281 for the reworded refusals (a removal on a schema with no SysSchema.Id is refused as uncounted, where 1.6.6.280 saves it), then to 1.6.6.282 for the narrowed near matches of the unknown-type refusal, to 1.6.6.283 for the required confirmation gates, to 1.6.6.284 for the uncounted-runs wording, to 1.6.6.287 for the retest fixes, to 1.6.6.288 for the custom-signal narrowing, to 1.6.6.289 for the start-count lower bound, to 1.6.6.290 for the full review round and to 1.6.6.299 for the message start - and for every raise before 1.6.6.140 the same silent-discard shape: an older server ACCEPTS `subProcess.multiInstanceOptions`, ignores it, saves a plain sub-process element and answers success, so the caller learns nothing and neither command reads back. The bundled-archive guard asserts the shipped archive satisfies the literal, so it can never demand a version clio does not carry.")]
        public void OptionsType_ShouldDeclareVersionedProcessBuilderRequirement_WhenTheCommandShipsVersionedOperations(
            Type optionsType, string expectedVersion)
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(optionsType);

            // Assert
            requirement.Should().NotBeNull(
                because: $"{optionsType.Name} must carry the declarative {BundledPackages.ProcessBuilderPackageName} requirement so the MCP gate fires");
            requirement!.Version.Should().Be(expectedVersion,
                because: "Each floor states what its OWN command advertises, never what clio happens to bundle - which is why the two have DIVERGED before and may again, even though they agree today at 1.6.6.299. They first parted at 1.6.0.0/1.6.0.1: both were raised to 1.6.0.0 for the Approval reasons below - the released 1.5.0.0 minor outranks every 1.4.x the approval behaviour was numbered in, so a 1.4.x floor was satisfied by a server that drops the whole block - and Modify then sat one patch ABOVE, at 1.6.0.1, for a promise only it makes: a page change reconciles a Pre-configured page element's data sources - declare them, undeclared ones removed and reported, removal refused while something still maps from one. Below that archive the same call is accepted with dataSources omitted, the previous page's DataSource_* parameter rides onto a page that does not declare it, and the instance never leaves Running while describe still answers inSync:true (ENG-95461, reproduced on a stand). 1.6.0.1 and not 1.6.0.0 because 1.6.0.0 was stamped before that fix merged. Create was NOT raised with it: it cannot change an element's page, so nothing it advertises depended on the newer archive. They converged again at 1.6.2.1 (the Send email template members) and moved together to 1.6.6.14 (subProcess.multiInstanceOptions), to 1.6.6.30 (scriptTask, usings, methods), to 1.6.6.40 (sourceColumn, elementParameter.column) and to 1.6.6.77 (modify-path condition names, the meta-path check) and to 1.6.6.92 (isTracing, setTracing) and to 1.6.6.99 (File, FileCollection, the two-level collection binder) and to 1.6.6.103 (the fileProcessing element) and to 1.6.6.105 (its report and files groups) and 1.6.6.106 / 1.6.6.107 / 1.6.6.109 (their final-review, core-reuse and review fixes) and 1.6.6.119 (itemProperties) and 1.6.6.127 (email.attachments), because those vocabularies are advertised by BOTH commands, and to 1.6.6.140 (the tightened attachment-source walk behind the unscoped-files refusal), because both commands reach that refusal and a security-character change takes a literal, and to 1.6.6.150 (the webService element type and block), then to 1.6.6.153 (mergeFrom, ENG-103990), then to 1.6.6.162 (filter-condition values, ENG-105557), then to 1.6.6.186 (the sendChatMessage element type and chatMessage block), then to 1.6.6.187 (the timerStart element type, timer block and setTimer, ENG-91849), then to 1.6.6.268 (the callCreatioAi element type and creatioAi block), then to 1.6.6.274 (the five intermediate event element types and blocks), to 1.6.6.275 (setElement's caption, which Create takes only to keep one floor), to 1.6.6.276 (the intermediate-event review fixes (a duplicate message name refused across every level, a dropped record-wait filter reported)), to 1.6.6.277 (their review minors (a top-level message start no longer blocks a wait of its name, inner flows report branchesOnActivityResult)) to 1.6.6.278 (the empty timerWait read-back) to 1.6.6.279 (the write confirmations), to 1.6.6.280 (their texts), to 1.6.6.281 (the reworded refusals), to 1.6.6.282 (the narrowed near matches), to 1.6.6.283 (the required confirmation gates), to 1.6.6.284 (the uncounted-runs wording), to 1.6.6.287 (the retest fixes), to 1.6.6.288 (the custom-signal narrowing), to 1.6.6.289 (the start-count lower bound), to 1.6.6.290 (the full review round) and to 1.6.6.299 (the message start), each advertised by modify. What the shared number still carries: TWO reasons stand behind this floor. ENG-96325's lookup-constant contract shipped in the 1.4.0.40 archive - a mappings[] value on a Lookup target may carry an already-composed macro that an older server rejects as 'not a bare Guid' - and setFlowCondition is an operation an older server does not carry AT ALL — its dispatch "
                    + "registry rejects the token, which reads to a caller as a clio bug rather than a stale "
                    + "environment — and that alone justifies a versioned floor. What sets the NUMBER changed with "
                    + "the formula collapse. The formula half used to be a TIGHTENED VALIDATOR, measured one "
                    + "archive at a time up to .37; .41 is the version that REMOVED that validator, on the "
                    + "measurement that the platform's own pre-save gate already refuses every class of bad "
                    + "formula, a flow condition included (spec/eng-95891-formula-expressions/"
                    + "eng-95891-formula-expressions-save-gate-probe.md). So .41 checks strictly LESS than .37 "
                    + "did, an environment between them refuses at least as much, and the floor now buys the "
                    + "MESSAGE contract the tool descriptions promise rather than the existence of a refusal: "
                    + "below .41 a bad formula is refused in the package's own wording, and an unresolvable "
                    + "parameter reference comes back as the platform's serialised {ErrorType:2,ErrorData:{…}} "
                    + "rather than as a sentence, because PlatformValidationMessage is not there. Do NOT lower it "
                    + "to .37 on the grounds that .37 also refuses — it does, with different text — and do not "
                    + "lower it below .37 on any grounds, because the refusals that SURVIVE the collapse were "
                    + "measured there: the activity-result guard in .32, and the element-retarget refusal's two "
                    + "fail-open holes (a dependency scan that failed OPEN on a sub-process reference, and an "
                    + "element UId matched in D-form only) closed in .37. The platform-grammar element segment "
                    + ".35 added is deliberately NOT in that list any more: the strict pattern it mirrored is used "
                    + "only for data-source filter map paths, so a parameter value's element scoping survived the "
                    + "looser form and the refusal protected nothing. "
                    + "ENG-91853 raised it to .60, and THAT one is a plain capability floor rather than a message one. Be exact about which archive buys what, because .58 is the tempting answer and the wrong one: .58 accepts flows[].kind, flows[].condition and the two gateway element tokens, and .60 is the first that expands a condition written BY NAME - without which a build-path condition reaches only the 3% of shipped conditions that reference a system setting. Below .60 an agent following the descriptions is refused by the environment rather than by clio, one round-trip later and with no hint that the package is what is behind. This subsumes the earlier 1.3.1.1 performer floor and the 1.2.0.1 email floor. When the "
                    + "next versioned operation ships, move this pin WITH the rebundle in the same commit ENG-91853 raises BOTH to 1.6.0.2 and closes the one-patch gap - not by discarding the rule above but by applying it: the gateway ELEMENTS, the three declarative flow kinds and the by-name condition expansion are advertised by create (it builds them) AND by modify (setFlow re-kinds a flow in place), so both commands depend on the same newer archive. 1.6.0.2 and not 1.6.0.1 because master and this branch BOTH stamped 1.6.0.1, on different content - two archives at one version, which is the case where an environment already carrying it is never offered the other. The number is the first cut from a package source that merges both lines.");
        }

        [TestCase(typeof(ModifyProcessAsNewVersionOptions), "1.6.6.299")]
        [TestCase(typeof(SetActiveProcessVersionOptions), "1.6.1.0")]
        [Test]
        [Description("The two versioning commands declare a version for a STRICTER reason than their siblings: the versioning OPERATIONS do not exist before the 1.6.1.0 archive at all. Create/Modify name a version because an older server MISHANDLES a newer input form; these name a version because an older server has no such route, and answers a 404 the caller would read as a transport fault rather than 'your package is behind'. modify-process-as-new-version then moved to 1.6.2.1 for the Send email template members, to 1.6.6.14 for the multi-instance Sub-process block, to 1.6.6.30 for the Script task, to 1.6.6.40 for sourceColumn / elementParameter.column, to 1.6.6.77 for modify-path condition names, to 1.6.6.92 for process tracing, to 1.6.6.99 for the File and FileCollection types, to 1.6.6.103 for the fileProcessing element and to 1.6.6.105 for its report and files groups (1.6.6.106, 1.6.6.107 and 1.6.6.109 for their final-review, core-reuse and review fixes) and to 1.6.6.119 for itemProperties and to 1.6.6.127 for email.attachments, and to 1.6.6.140 for the tightened attachment-source walk behind the unscoped-files refusal, and to 1.6.6.150 for the webService block, then to 1.6.6.153 for mergeFrom, to 1.6.6.162 for filter-condition values, to 1.6.6.186 for the chatMessage block and to 1.6.6.187 for the timer block and setTimer, to 1.6.6.268 for the creatioAi block, to 1.6.6.274 for the five intermediate event element types and blocks, to 1.6.6.275 for setElement's caption, to 1.6.6.276 for the intermediate-event review fixes (a duplicate message name refused across every level, a dropped record-wait filter reported), to 1.6.6.277 for their review minors (a top-level message start no longer blocks a wait of its name, inner flows report branchesOnActivityResult) to 1.6.6.278 for the empty timerWait read-back, to 1.6.6.279 for the write confirmations, to 1.6.6.280 for their texts to 1.6.6.281 for the reworded refusals, to 1.6.6.282 for the narrowed near matches, to 1.6.6.283 for the required confirmation gates, to 1.6.6.284 for the uncounted-runs wording, to 1.6.6.287 for the retest fixes, to 1.6.6.288 for the custom-signal narrowing, to 1.6.6.289 for the start-count lower bound, to 1.6.6.290 for the full review round and to 1.6.6.299 for the message start, each for the same reason: it shares the operations vocabulary, which now advertises the Send email template members and `subProcess.multiInstanceOptions`, it runs no read-back, and convergence already refuses everything below the shipped archive on it - so the raise adds no lockout and keeps the route fail-closed in convergence's degraded modes. set-active-business-process-version carries no operations and stays at 1.6.1.0. The bundled-archive guard asserts the shipped archive satisfies every literal, so a floor can never demand a version clio does not carry.")]
        public void VersioningOptionsType_ShouldDeclareTheVersionTheOperationFirstShippedIn(Type optionsType,
            string expectedVersion)
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(optionsType);

            // Assert
            requirement.Should().NotBeNull(
                because: $"{optionsType.Name} calls an operation that only exists in a recent {BundledPackages.ProcessBuilderPackageName}, so the gate must fire");
            requirement!.Version.Should().Be(expectedVersion,
                because: "the versioning operations first ship in the 1.6.1.0 archive, and the one that carries an "
                    + "operations array followed the operations vocabulary up twenty-one times - to 1.6.2.1 with the Send "
                    + "email template members (ENG-95986), to 1.6.6.14 with subProcess.multiInstanceOptions "
                    + "(ENG-99856), to 1.6.6.30 with the scriptTask block (ENG-92711), to 1.6.6.40 with sourceColumn / elementParameter.column (ENG-91844), to 1.6.6.77 with the meta-path check (ENG-102114), to 1.6.6.92 with setTracing (ENG-102111), to 1.6.6.99 with the File types and the two-level collection binder (ENG-95984) to 1.6.6.103 with the fileProcessing element (ENG-96505) and to 1.6.6.105 with its report and files groups, and to 1.6.6.106, 1.6.6.107 and 1.6.6.109 with their final-review, core-reuse and review fixes, and to 1.6.6.119 with itemProperties, and to 1.6.6.127 with email.attachments (ENG-95985), and to 1.6.6.140 with the tightened attachment-source walk behind the unscoped-files refusal (ENG-105549), and to 1.6.6.150 with the webService block (ENG-92710), then to 1.6.6.153 with mergeFrom (ENG-103990), then to 1.6.6.162 with filter-condition values (ENG-105557), then to 1.6.6.186 with the chatMessage block, then to 1.6.6.187 with the timer block and setTimer (ENG-91849), then to 1.6.6.268 with the creatioAi block, then to 1.6.6.274 with the intermediate event blocks, then to 1.6.6.275 with setElement's caption. Presence-only "
                    + "would let the call reach an older package and come back a 404 - the one failure shape that "
                    + "reads as clio being broken rather than the environment being behind");
            requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                because: "the install hint must be consistent across all process-designer gates");
        }

        [Test]
        [Description("compile-creatio's process-name mode names the archive CompileProcess first works in. 1.6.6.32 was a local cut that answered 'nothing to compile' for a process the runtime does not interpret, and an older package has no route at all, so a presence-only gate would let the call reach one and come back a 404 or a false 'no compile needed'. A lowered literal passes the count of versioned literals, so the number itself is pinned here.")]
        public void CompileBusinessProcessOptions_ShouldDeclareTheVersionCompileProcessFirstWorksIn()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(typeof(CompileBusinessProcessOptions));

            // Assert
            requirement.Should().NotBeNull(
                because: "the process-name compile calls an operation only a recent package carries, so the gate must fire");
            requirement!.Version.Should().Be("1.6.6.33",
                because: "1.6.6.33 is the first archive whose CompileProcess compiles a process the runtime does not "
                    + "interpret; below it the call answers a 404 or reports that nothing needed compiling");
            requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                because: "the install hint must be consistent across all process-designer gates");
        }

        [Test]
        [Description("create-dynamic-case declares a VERSIONED floor held in one constant on its options type: BuildCase is an operation an older package does not carry at all, so a presence-only gate would let the call reach a package that answers its route with a 404. The floor is above 1.6.6.150, the archive that predates the operation.")]
        public void CreateDynamicCaseOptions_ShouldDeclareTheVersionBuildCaseFirstShipsIn()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(typeof(CreateDynamicCaseOptions));

            // Assert
            requirement.Should().NotBeNull(
                because: "the case write calls an operation only a recent package carries, so the gate must fire");
            requirement!.Version.Should().Be(CreateDynamicCaseOptions.MinimumProcessBuilderVersion,
                because: "the floor is written in one place, so the rebundle moves one constant");
            PackageVersion.TryParseVersion(requirement.Version, out PackageVersion floor).Should().BeTrue(
                because: "the checker parses the literal, and an unparseable one throws instead of gating");
            (floor > PackageVersion.ParseVersion("1.6.6.153")).Should().BeTrue(
                because: "1.6.6.153 has no BuildCase, so a floor at or below it lets the call reach a 404");
            requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                because: "the install hint must be consistent across all process-designer gates");
        }

        [TestCase(typeof(DescribeDynamicCaseOptions))]
        [TestCase(typeof(ModifyDynamicCaseOptions))]
        [TestCase(typeof(ModifyDynamicCaseAsNewVersionOptions))]
        [TestCase(typeof(SetActiveDynamicCaseVersionOptions))]
        [Description("describe-dynamic-case, modify-dynamic-case and the two case version tools declare ONE shared VERSIONED floor: the case-change and version operations are operations an older package does not carry at all, so a presence-only gate would let the call reach a package that answers its route with a 404, and BuildCase's floor is not enough for them.")]
        public void DynamicCaseChangeOptions_ShouldDeclareTheSharedCaseChangeFloor(Type optionsType)
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(optionsType);

            // Assert
            requirement.Should().NotBeNull(
                because: $"{optionsType.Name} calls an operation only a recent package carries, so the gate must fire");
            requirement!.Version.Should().Be(DynamicCaseChangeRequirement.MinimumProcessBuilderVersion,
                because: "the floor of the four tools is written in one place, so the rebundle moves one constant");
            PackageVersion.TryParseVersion(requirement.Version, out PackageVersion floor).Should().BeTrue(
                because: "the checker parses the literal, and an unparseable one throws instead of gating");
            (floor >= PackageVersion.ParseVersion(CreateDynamicCaseOptions.MinimumProcessBuilderVersion)).Should().BeTrue(
                because: "DescribeCase and ModifyCase arrived after BuildCase, so their floor is never below create-dynamic-case's: 1.6.6.230 (case versions with steps, steps inside stages of every type, their conditions, the case's record in their fields and a described step that outlives its earlier step) against 1.6.6.179 (case filters)");
            (floor > PackageVersion.ParseVersion("1.6.6.193")).Should().BeTrue(
                because: "1.6.6.193 reached a shared stand as a dev build of the version operations, so only a cut above it names bytes that carry them for sure");
            requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                because: "the install hint must be consistent across all process-designer gates");
        }

        [Test]
        [Description("modify-dynamic-case's column change declares its own floor on the IsColumnChange flag, so it fires only for a change of the stage or filter column: an older package refuses the column keys as unknown-keys, which names neither the package nor the install, so only the gate can say the package is behind. The floor is 1.6.6.257: another branch cut 1.6.6.245-1.6.6.249 without the object mode, 1.6.6.250-1.6.6.252 carry it with a faulty undo and object-form row check, and 1.6.6.253-1.6.6.255 lack the caption names, the plan before a read-only refusal and the dependency warning the guidance relies on, and 1.6.6.256 checks the dependency of the object alone.")]
        public void ModifyDynamicCaseOptions_ShouldDeclareTheColumnChangeFloor_OnItsColumnChangeFlag()
        {
            // Arrange
            PropertyInfo flag = typeof(ModifyDynamicCaseOptions).GetProperty(nameof(ModifyDynamicCaseOptions.IsColumnChange));

            // Act
            RequiresPackageAttribute requirement = flag!.GetCustomAttributes<RequiresPackageAttribute>()
                .SingleOrDefault(attribute => attribute.Name == BundledPackages.ProcessBuilderPackageName);

            // Assert
            requirement.Should().NotBeNull(
                because: "a column change sent to an older package is refused without naming the install");
            requirement!.Version.Should().Be("1.6.6.257",
                because: "1.6.6.257 is the first archive whose object mode of ModifyCase does what the column-change guidance relies on");
            requirement.Version.Should().Be(DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion,
                because: "the tool description names the same constant the gate enforces");
            requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                because: "the install hint must be consistent across all process-designer gates");
            new ModifyDynamicCaseOptions { CaseName = "UsrCase" }.IsColumnChange.Should().BeFalse(
                because: "a change of a case must not trigger the column-change floor");
            new ModifyDynamicCaseOptions { EntitySchemaName = "UsrOrder", FilterColumnName = "" }.IsColumnChange.Should().BeTrue(
                because: "clearing the filter column is a column change too");
            new ModifyDynamicCaseOptions { CaseName = "UsrCase", StageColumnName = "  " }.IsColumnChange.Should().BeFalse(
                because: "a blank stage column is never sent, so it does not make the call a column change");
        }

        [Test]
        [Description("get-user-task-signature and the search of list-user-tasks declare the version that first answers both with the member names clio reads, from one constant: an older package has no route for the first and no request argument for the second, or names the members differently, so presence alone would let both calls through. The palette list keeps its presence-only gate.")]
        public void UserTaskLookup_ShouldDeclareTheVersionItFirstShipsIn_FromOneConstant()
        {
            // Arrange
            PropertyInfo flag = typeof(ListUserTasksOptions).GetProperty(nameof(ListUserTasksOptions.IsSearch));

            // Act
            RequiresPackageAttribute[] requirements = [
                GetProcessBuilderRequirement(typeof(GetUserTaskSignatureOptions)),
                flag!.GetCustomAttributes<RequiresPackageAttribute>()
                    .SingleOrDefault(attribute => attribute.Name == BundledPackages.ProcessBuilderPackageName)
            ];

            // Assert
            foreach (RequiresPackageAttribute requirement in requirements)
            {
                requirement.Should().NotBeNull(because: "the call needs an operation or an argument of a recent package");
                requirement!.Version.Should().Be("1.6.6.304",
                    because: "1.6.6.304 is the first archive that answers both with the member names clio reads");
                requirement.Version.Should().Be(UserTaskLookupRequirement.MinimumProcessBuilderVersion,
                    because: "the floor is written in one place, so a new cut moves one constant");
                requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                    because: "the install hint must be consistent across all process-designer gates");
            }
            new ListUserTasksOptions { Search = " " }.IsSearch.Should().BeFalse(
                because: "a blank search is the palette list and must not raise the floor");
            new ListUserTasksOptions { Search = "invoice" }.IsSearch.Should().BeTrue(
                because: "words to look for make the call a search");
        }

        [Test]
        [Description("get-process-signature must NOT be gated on the process-builder package: it reads the built-in DataService (ProcessSchemaRequest / VwProcessLib), not ProcessDesignService, so gating its public CLI verb on the experimental package was a shipped-capability regression (PR #715).")]
        public void GetProcessSignatureOptions_ShouldNotDeclareProcessBuilderRequirement_BecauseItUsesTheBuiltInDataService()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(typeof(GetProcessSignatureOptions));

            // Assert
            requirement.Should().BeNull(
                because: "get-process-signature works against the built-in DataService on every Creatio; requiring the process-builder package broke the public 'gps' verb on environments without it");
        }

        [Test]
        [Description("The validate-process-graph args record must carry the same presence-only requirement, because the standalone tool manually calls EnsureRequirements(args) which reads the attribute off the args type rather than an options class.")]
        public void ValidateProcessGraphArgs_ShouldDeclarePresenceOnlyProcessBuilderRequirement_WhenStandaloneTool()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetProcessBuilderRequirement(
                typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ValidateProcessGraphArgs));

            // Assert
            requirement.Should().NotBeNull(
                because: "the standalone validator reads [RequiresPackage] off the args record, so the gate "
                    + "would silently not fire if the attribute moved to an options class");
            requirement!.Version.Should().BeNullOrEmpty(
                because: "it must state the same requirement as the four options classes above — the validator "
                    + "calls no operation the others do not");
            requirement.Hint.Should().Be(ExpectedProcessBuilderHint,
                because: "the validator hint must match the other process-designer gates");
        }

        [Test]
        [Description("The describe-business-process MCP args record must NOT carry [RequiresPackage]: the requirement belongs on the command OPTIONS type (DescribeProcessOptions), which the centralized BaseTool gate reads, not on the MCP args record.")]
        public void DescribeProcessArgs_ShouldNotDeclareAnyPackageRequirement_BecauseGateReadsOptionsType()
        {
            // Arrange & Act
            bool hasRequirement = typeof(Clio.Command.McpServer.Tools.ProcessDesigner.DescribeProcessArgs)
                .IsDefined(typeof(RequiresPackageAttribute), inherit: false);

            // Assert
            hasRequirement.Should().BeFalse(
                because: "the gate reads [RequiresPackage] off the command options type (T in BaseTool<T>), so the stray attribute on the args record was incorrect and must be removed");
        }

        // ---------------------------------------------------------------------------------------------
        // Decision D8: the stale-package detector. Measured on a live stand, a request carrying a
        // future-shaped 'connections' array is answered NORMALLY by an older package, with the member
        // silently ignored - no contract implements IExtensibleDataObject, so the serializer drops unknown
        // members at every nesting level. A green log and a wrong process is the worst outcome in this
        // domain, so something has to notice. The decision is to rely on the CONVERGENCE rule rather than
        // build a second mechanism or reintroduce a version literal the pin above forbids: the rule already
        // refuses when the environment carries an older version than this clio ships, on every gated call,
        // and every rebundle is required to raise the shipped version. This test is what makes that
        // reliance real rather than assumed - it drives the SHIPPED attribute through the REAL checker and
        // the REAL convergence rule.
        [Test]
        [Description("D8 stale-package detector: an environment whose CrtProcessBuilder predates this clio's bundled archive is REFUSED on a gated process-designer call, with a message naming both versions and the install hint. This is the mechanism that stops an older package from silently ignoring a 'connections' array - it cannot be a version literal on the attribute, because that would restate a delivery policy in a place that cannot track the archive.")]
        public void ProcessDesignerGate_ShouldRefuse_WhenEnvironmentPackagePredatesTheBundledArchive()
        {
            // Arrange - the environment has the package (so the presence-only requirement is SATISFIED) but
            // at a version older than the one this distribution carries.
            IApplicationPackageListProvider packages = Substitute.For<IApplicationPackageListProvider>();
            packages.GetPackages().Returns([
                CreatePackageInfo(BundledPackages.ProcessBuilderPackageName, "1.0.0.0")
            ]);
            IBundledPackageCatalog catalog = Substitute.For<IBundledPackageCatalog>();
            catalog.IsBundled(BundledPackages.ProcessBuilderPackageName).Returns(true);
            catalog.TryGetVersion(BundledPackages.ProcessBuilderPackageName,
                    out Arg.Any<PackageVersion>(), out Arg.Any<string>())
                .Returns(call => {
                    call[1] = PackageVersion.ParseVersion("1.1.0.0");
                    call[2] = null;
                    return true;
                });
            IRequiredPackageChecker checker = new RequiredPackageChecker(packages,
                new BundledPackageConvergence(catalog, Substitute.For<ILogger>()));

            // Act - a SHIPPED options type that is presence-only BY DESIGN (see the split above): this test pins
            // the CONVERGENCE mechanism, and its own description says the refusal cannot be a version literal —
            // driving it through Modify, which now carries the versioned performer literal, would test the literal instead.
            Action act = () => checker.EnsureRequirements(new DescribeProcessOptions());

            // Assert
            PackageRequirementException refusal = act.Should().Throw<PackageRequirementException>(
                    because: "an older package answers a connections request normally and drops the member, so the "
                        + "only protection is refusing before the request is sent")
                .Which;
            refusal.Message.Should().Contain("1.0.0.0",
                because: "the reader has to see what the environment actually has, or they cannot tell a convergence "
                    + "refusal from a missing-package one");
            refusal.Message.Should().Contain("1.1.0.0",
                because: "and what this clio ships, which is the version the environment must be brought to");
            refusal.Message.Should().Contain("install-process-builder",
                because: "the refusal is only actionable if it names the verb that fixes it");
        }

        [Test]
        [Description("The same gate does NOT refuse when the environment is already at the bundled version: the detector must catch a stale package without blocking a current one, or every gated call on a correctly-installed environment would fail.")]
        public void ProcessDesignerGate_ShouldAllow_WhenEnvironmentPackageMatchesTheBundledArchive()
        {
            // Arrange
            IApplicationPackageListProvider packages = Substitute.For<IApplicationPackageListProvider>();
            packages.GetPackages().Returns([
                CreatePackageInfo(BundledPackages.ProcessBuilderPackageName, "1.1.0.0")
            ]);
            IBundledPackageCatalog catalog = Substitute.For<IBundledPackageCatalog>();
            catalog.IsBundled(BundledPackages.ProcessBuilderPackageName).Returns(true);
            catalog.TryGetVersion(BundledPackages.ProcessBuilderPackageName,
                    out Arg.Any<PackageVersion>(), out Arg.Any<string>())
                .Returns(call => {
                    call[1] = PackageVersion.ParseVersion("1.1.0.0");
                    call[2] = null;
                    return true;
                });
            IRequiredPackageChecker checker = new RequiredPackageChecker(packages,
                new BundledPackageConvergence(catalog, Substitute.For<ILogger>()));

            // Act - presence-only shipped type, same reason as the refuse test above.
            Action act = () => checker.EnsureRequirements(new DescribeProcessOptions());

            // Assert
            act.Should().NotThrow(
                because: "a converged environment must pass; a detector that refused here would take the whole "
                    + "process-designer surface down on a correct install");
            // Without this the test is vacuous: "did not throw" is equally satisfied by the gate having been
            // removed from the options type, or by the convergence call having been deleted outright. Asserting
            // that the rule was CONSULTED is what makes this a negative control rather than an absence of evidence.
            catalog.Received(1).TryGetVersion(BundledPackages.ProcessBuilderPackageName,
                out Arg.Any<PackageVersion>(), out Arg.Any<string>());
        }

        private static PackageInfo CreatePackageInfo(string name, string version)
        {
            PackageDescriptor descriptor = new() {
                DependsOn = new List<PackageDependency>(),
                UId = Guid.NewGuid(),
                Maintainer = "Fake_Maintainer",
                ModifiedOnUtc = DateTime.UtcNow.ToString(CultureInfo.InvariantCulture),
                Name = name,
                PackageVersion = version,
                ProjectPath = string.Empty
            };
            return new PackageInfo(descriptor, string.Empty, new List<string>());
        }
    }
}
