using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Project.NuGet;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>
/// Guards the process-builder package archive that ships inside the clio distribution.
/// </summary>
/// <remarks>
/// These are consistency checks over a committed binary artifact, not unit tests of a class. They exist
/// because every failure mode they cover is otherwise SILENT: the package installs, the name-based
/// <c>[RequiresPackage]</c> gate reports it present, and only a <c>/rest/ProcessDesignService/*</c> call
/// reveals that nothing works — on a customer's environment, long after release.
/// <para>
/// They also carry the only REVIEWABILITY this artifact has. Unlike <c>cliogate</c>, whose C# lives in
/// this repository and whose archive is regenerable from it, this archive is hand-produced from a
/// different repository — so a changed <c>.gz</c> renders in a diff as nothing but a byte count. The
/// SHA-256 pin below turns any change to it into a deliberate, visible test edit, and the guard-gate
/// check pins the one property that decides whether the privileged service it installs is safe.
/// </para>
/// <para>
/// Kept in the <c>Unit</c> lane despite reading from disk (which <c>project-context.md</c> assigns to
/// <c>Integration</c>). Deliberate: the pre-commit gate is <c>TestCategory=Unit&amp;Module=X</c>, and a guard
/// that only runs in the integration lane would not guard the commit that breaks it. The I/O is a file
/// this test project's own build output always carries, not an external dependency.
/// </para>
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public class BundledProcessBuilderPackageTests {

	#region Constants: Private

	/// <summary>
	/// The package's stable identity. Creatio matches a package by UId, so this value must NEVER change:
	/// a new UId makes the platform treat the archive as a different package, which would leave the old
	/// one installed and load two assemblies declaring <c>ProcessDesignService</c> — and
	/// <c>CustomServicesParser</c> silently keeps whichever it enumerates first.
	/// </summary>
	private const string ExpectedPackageUId = "f100e6d2-3cd0-a1d8-fbc0-41fce76a538d";

	/// <summary>
	/// The Source Code schema whose sole purpose is to put the package into the target environment's
	/// configuration build. See the schema's own remarks in the process-builder repository.
	/// </summary>
	private const string CompileMarkerSchemaName = "CrtProcessBuilderCompileMarker";

	/// <summary>
	/// Every top-level entry the bundled archive may contain.
	/// </summary>
	/// <remarks>
	/// Adding to this list is a decision about what runs on a customer's environment, so make it deliberately
	/// and say why. <c>SqlScripts</c> and <c>Data</c> are the two that must never appear — Creatio executes
	/// them at install time and the install passes no <c>PackageInstallOptions</c>, so the platform's own
	/// defaults apply — but the list is an allowlist rather than a ban on those two names, because a denylist
	/// would need extending for every install-time mechanism the platform grows and would be silently
	/// incomplete until somebody noticed.
	/// </remarks>
	private static readonly string[] AllowedTopLevelEntries = [
		"descriptor.json", "Files", "Schemas", "Resources"
	];

	/// <summary>
	/// SHA-256 of the committed archive at <see cref="ExpectedArchiveVersion"/>, cut from the <c>ProcessBuilder</c>
	/// repository (<c>packages/CrtProcessBuilder</c>) at <see cref="ExpectedProducingCommit"/> (the package repository's
	/// HEAD before the rebundle script ran: a SCRIPT cut, the descriptor stamp overlaid on that commit's export and
	/// committed in the package repository after it; the per-version paragraphs below name each cut's commit). 1.6.6.274 was cut the same way at <c>d2c31672</c> on the
	/// same branch, its descriptor stamp committed as <c>1697466d</c>. 1.6.6.272 was cut at <c>e29c12ff</c> (tagged, the
	/// compile-marker restamp, whose child <c>753a1008</c> stamps the descriptor); it reached <c>main</c> as the squash
	/// merge <c>e4c2b13e</c>, which this cut carries. 1.6.6.269 was cut at <c>8d3e358d</c> (tagged
	/// <c>crtprocessbuilder-1.6.6.269</c>, the compile-marker restamp on <c>feature/ENG-108506-call-creatio-ai-reuse-refactor</c>, whose child <c>21410b76</c> stamps
	/// the descriptor; the branch carries <c>main</c> at <c>476a997c</c>, the squash merge of 1.6.6.268). 1.6.6.268 was cut
	/// at <c>fd516058</c> (tagged, the
	/// descriptor stamp on the branch <c>feature/ENG-108506-call-creatio-ai-element</c>, whose parent <c>9435c3fc</c>
	/// restamps the compile marker; the branch was cut from <c>main</c> at <c>ebe69d3a</c>, which carries 1.6.6.264 as the
	/// squash merge <c>86d28c0c</c>). Over 1.6.6.264, 1.6.6.268 carried the Call Creatio.ai (Sub-agent) element <c>ec3a9141</c>: the
	/// <c>callCreatioAi</c> element type and its <c>creatioAi</c> block on create, addElement and setElement, its describe
	/// read-back, and the package's own status-code table for branches from it; <c>635feba5</c>, which stores two of
	/// its interfaces as LF text; and <c>59a42cfe</c>, the fixes of the files member a source check of the guidance found: a
	/// files source declared after the element is refused on create, an unscoped Process file source handed to a
	/// Sub-agent is refused as one sent by email is, a Formula element result onto a files slot is refused, and a
	/// replacing files list that removes slots says so; and <c>f1cf44a1</c>, the final-review fixes: setFlowResults keeps the
	/// default status label current, a described block whose Sub-agent is deleted or unreadable sends back as a files-only
	/// edit, the package-closure notices judge the package the process is saved into, <c>foreign</c> and
	/// <c>drift.extra</c> follow one rule, files slots are matched ignoring case, and codes that differ only in case are
	/// refused as ambiguous; and <c>4e15678f</c>: codes that differ only in case resolve by the <c>agentUId</c> sent beside
	/// them (refused, with the remedy, when it names none of them or is missing), the element's own parameters are told
	/// apart by their <c>CreatedInSchemaUId</c> stamp as core does, and three core-reuse cleanups with no change of
	/// behaviour (one owner of the slot-name rule, one unique-caption helper, one palette-task completion).
	/// 1.6.6.267 (<c>e208400c</c>, tagged, marker <c>744ca78f</c>) carried everything up to <c>f1cf44a1</c> and was never
	/// released. 1.6.6.266 (<c>486aab37</c>, tagged, marker <c>8ec76324</c>) carried everything up to
	/// <c>59a42cfe</c> and was never released. 1.6.6.265 (<c>a792db73</c>, tagged, descriptor <c>7923c849</c>) is burned: git had stored
	/// those two files as binary with a stray CR in each line ending, so its archive carried CRLF entries.
	/// 1.6.6.264 (<c>32fdedf5</c>, the
	/// compile-marker restamp on the branch <c>feature/ENG-106401-case-deactivation-planner</c>, cut from <c>main</c> at
	/// <c>eeaefd28</c> (1.6.6.259) and merged with <c>main</c> at <c>fea0f234</c> (ENG-106637, 1.6.6.260) in
	/// <c>d01257db</c>; the descriptor stamp is its child <c>256d9e94</c>) carried, over 1.6.6.260, a
	/// refactoring with no change of behaviour and the QA round-2 and review fixes of the column change; its earlier
	/// cuts 1.6.6.261 (<c>06af067f</c>, descriptor <c>e0640067</c>), 1.6.6.262 (<c>6eeff919</c>, descriptor
	/// <c>77b3617f</c>) and 1.6.6.263 (<c>1fec38b7</c>, descriptor <c>d20edcbb</c>) are in this file's git history.
	/// 1.6.6.259 (<c>14ecd55c</c>, the
	/// compile-marker restamp on the branch <c>fix/ENG-106719-round4</c>, cut from <c>main</c> at <c>a168459b</c>
	/// (1.6.6.257); the descriptor stamp is its child <c>91320b2c</c>) carried, over 1.6.6.257, <c>c1a2fdae</c>: the dry-run
	/// note for the case's own package names a stage value by the name its binding ships when the value was renamed
	/// outside the case tools. 1.6.6.257 (<c>7d7836b8</c>, the compile-marker restamp on the branch
	/// <c>feature/ENG-106401-switch-back-names-disabled-cases</c>, cut from <c>main</c> after ENG-106401 merged at
	/// <c>519969f9</c>; its descriptor stamp is <c>65da1d0c</c>) carried, over 1.6.6.253, the QA fix <c>9f656323</c> and its review fixes <c>1cd12402</c>: when no enabled case is left
	/// on the new columns, a column change names the object's disabled cases already on them and offers enabling one
	/// again instead of building a copy (worded by the package's one enable route, so a read-only member gets the route
	/// through an editable version and the call carries its running-instances confirmation), and the old-stage bar note
	/// names the new stage column; and the QA Minors <c>79dc0d35</c>: a read-only package is refused after the plan, a
	/// column named by its caption resolves to the one lookup column carrying it, a row bound into a package that does
	/// not depend on the object's package is warned of, and the binding note says the enabled state travels with the
	/// cases' packages; and the review fixes <c>a4b44a35</c>: the dependency check covers the stage and filter columns with
	/// their lookups and the settings table, a dotted caption resolves, and an ambiguous caption is refused naming its
	/// columns. 1.6.6.254 (<c>d1b21bb2</c>), 1.6.6.255 (<c>c30586b3</c>) and 1.6.6.256 (<c>a10c5a04</c>) were this branch's earlier cuts and
	/// reached only a test stand. 1.6.6.253 (<c>f3c2fc6f</c>, tagged) was cut from the branch
	/// <c>feature/ENG-106401-dcm-column-change</c>, which carries ENG-106401's object mode of <c>ModifyCase</c> (<c>c86ae538</c>,
	/// <c>49eea83a</c>, the pre-PR review fixes <c>013dc0f7</c>, the key rename to <c>stageColumnName</c> /
	/// <c>filterColumnName</c> <c>5bd3d663</c>, the reworded note and confirmation <c>200cb61a</c>, the review round
	/// <c>c392458c</c> to <c>ee431e9e</c>, and the final-review fixes <c>e1cb3332</c> to <c>02274f07</c>: an object-form
	/// row names the object and no section, a rights check that cannot run refuses, the undo snapshot is read without
	/// rights, <c>settings-not-found</c> points at the Cases page when the object has section rows, and tests for the
	/// column writes) with <c>main</c> merged in at <c>2722ad91</c>, so it also carries everything ENG-106719 shipped
	/// through 1.6.6.249 (<c>8dcbbf57</c>). 1.6.6.250 (<c>a50a7b86</c>), 1.6.6.251 (<c>c71dcea5</c>) and 1.6.6.252
	/// (<c>243b5455</c>) are that branch's earlier cuts and reached only test stands; that branch's own earlier
	/// 1.6.6.249 (<c>e5271722</c>) is burned: ENG-106719 merged a different archive under that number.
	/// This cut is a HAND cut by the script's recipe: the package branch committed the descriptor stamp itself, so the
	/// script would have refused the version it already carried. The marker-restamp commit was exported with
	/// <c>git -c core.autocrlf=false -c core.eol=lf archive</c>, the descriptor of its child stamp commit overlaid in
	/// CRLF, and the export packed with <c>clio compress --skip-pdb</c>; the same recipe reproduces the 1.6.6.253 pin
	/// byte for byte from <c>f3c2fc6f</c> and <c>5b388b47</c>, 1.6.6.257 from <c>7d7836b8</c> and <c>65da1d0c</c>, 1.6.6.261 from <c>06af067f</c> and <c>e0640067</c>, 1.6.6.262 from <c>6eeff919</c> and <c>77b3617f</c>, 1.6.6.263 from <c>1fec38b7</c> and <c>d20edcbb</c>, 1.6.6.264 from <c>32fdedf5</c> and <c>256d9e94</c> (re-checked at the 1.6.6.266 cut). 1.6.6.268 is a hand cut from the stamp commit, the other documented route (as 1.6.6.267 was from <c>e208400c</c>): <c>fd516058</c> exported with the same two flags and packed as it is, with no overlay; no text entry of the export carries a CR. That SHA pin was set by hand after the package suite ran.
	/// 1.6.6.269 is a SCRIPT cut by the same recipe: <c>8d3e358d</c> exported, the descriptor of <c>21410b76</c> overlaid in
	/// CRLF; the script wrote the SHA, version, stamp and commit pins, and the schema-descriptor stamp was moved by hand.
	/// 1.6.6.231 to 1.6.6.242 were earlier cuts of ENG-106719 and reached no release; 1.6.6.230 is ENG-108121's cut,
	/// which 1.6.6.243 carries.
	/// Many numbers below the current one are burned rather than reused — some because two branches drew
	/// from one monotonic sequence on the same day, most because a cut was superseded before it left the machine
	/// and abandoned rather than re-pointed. Two branches collide unless the number is claimed BEFORE it is cut,
	/// so a gap is always cheaper than an ambiguous number, and a version identifying two different byte sets is
	/// worse than either.
	/// <para>Which numbers are burned is deliberately NOT recorded, here or anywhere: two files have carried such a
	/// list, both went stale, and this file's went stale four times. To pick the next number, go UP from this
	/// constant — the highest THIS branch has cut — and then check the candidate is unused in BOTH histories, this
	/// file's and the package repository's <c>descriptor.json</c>, because a cut can exist there without ever
	/// reaching a clio commit. Do not take one above the global maximum across all branches: another branch sitting
	/// higher does not make its number yours to continue, and adopting it produces a version that looks newer than
	/// work it does not contain. See docs/agent-instructions/bundled-packages.md for the commands.</para>
	/// <para>What 1.6.6.287 carries over 1.6.6.284 is the QA retest round: the throw question also counts the
	/// enabled processes that start on the signal and words a rename as a rename; the running-instances refusal
	/// reminds that a stranded run stays Running until someone cancels it; the terminate notice names elements as
	/// 'Caption' (Code) and walks through a parallel join the waiting branch does not reach; a custom-signal start
	/// is refused as not buildable; a build failure before the save ends "Nothing was saved.". SignalThrowGate's
	/// constructor takes an IProcessRunCheck; no request or response member is added, so the operation and gate
	/// counts stay. The create, modify and modify-as-new-version floor moves to 1.6.6.287 with it.</para>
	/// <para>What 1.6.6.288 carries over 1.6.6.287 is the review of that round: the custom-signal refusal answers only
	/// a signal start whose 'signal' block names no record (a wait, a throw or a record start gets the ordinary key
	/// refusal, a wait or throw pointed at its own block, and a setSignal target is read from the batch or the stored
	/// process, one new source file), and the start count reads an empty manager name as the process schema manager
	/// and counts a version whose check throws as not started. No request or response member changed, so the two
	/// security counts stay. The create, modify and modify-as-new-version floor moves to 1.6.6.288 with it.</para>
	/// <para>What 1.6.6.289 carries over 1.6.6.288 is the review of that round: when a run check fails for another
	/// reason than a missing version, the throw question gives the start count as a lower bound ("at least N", or no
	/// start part when N is 0) instead of a count that read short; only a setSignal looks its target up by name, a
	/// target an earlier removeElement removed gets the ordinary refusal, and a setSignal on a wait or throw the same
	/// batch adds is pointed at that addElement's own block. No source file was added and no request or response
	/// member changed, so the two security counts stay. The create, modify and modify-as-new-version floor moves to
	/// 1.6.6.289 with it.</para>
	/// <para>What 1.6.6.290 carries over 1.6.6.289 is the full review of that round: the throw question also gives the
	/// start count as a lower bound when a name has more versions than the check reads or a missing version could not
	/// be confirmed, and a 'signal' block on an operation other than setSignal and addElement is told that only
	/// setSignal reads it. No source file was added and no request or response member changed, so the two security
	/// counts stay. The create, modify and modify-as-new-version floor moves to 1.6.6.290 with it.</para>
	/// <para>What 1.6.6.306 carries over 1.6.6.304 is one warning: a new version saved into a package that does not depend,
	/// at any depth, on the package of the source or of the family root says so, names every package it needs, and leaves
	/// the choice between <c>add-package-dependency</c> and another package to the user. When the dependency would close a
	/// loop, it offers another package only. It is a script cut at <c>738db38a</c> (the compile-marker restamp), whose child
	/// stamps the descriptor. 1.6.6.305 was taken by a branch that is not in this archive. No request or response member,
	/// operation or guard moves, so the two security counts and every floor stay.</para>
	/// <para>What 1.6.6.304 carries over 1.6.6.303 is three renamed members of the user task answers: <c>classLoaded</c>,
	/// <c>cannotBuildReason</c> and <c>packageName</c>. clio reads only these names, so the floor of the user task search and
	/// signature moves to 1.6.6.304 with it. The notice about a required input without a value no longer speaks about a
	/// Boolean, and the build and the signature now ask one owner whether a task is on the palette and whether it can be
	/// built. No refusal text, operation or guard moves, so the two security counts stay. It is a script cut at
	/// <c>c208e428</c>, the last commit of the package pull request, which is merged: <c>main</c> has the same files, except the
	/// version and the stamp in <c>descriptor.json</c>.</para>
	/// <para>What 1.6.6.303 carries over 1.6.6.302 is silence of that notice when the process holds code that the scan of
	/// Get and Set calls does not read: a script task of the compiled variant, compiled methods, the older method list or an
	/// after-save script. The compile marker is restamped again; 1.6.6.300 to 1.6.6.302 carried the stamp of 1.6.6.299. No
	/// notice text, contract, operation or guard moves, so the floor of the user task search and signature stayed at
	/// 1.6.6.300. It is a script cut at <c>aa1973f5</c> on the same branch.</para>
	/// <para>What 1.6.6.302 carries over 1.6.6.301 is a narrower notice about a required input without a value: a value that
	/// the C# of the process sets with a literal name counts, and a parameter that it reads counts as read. No notice text,
	/// contract, operation or guard moves, so the floor of the user task search and signature stayed at 1.6.6.300. It is a
	/// script cut at <c>14c3f1e7</c> on the same branch.</para>
	/// <para>What 1.6.6.301 carries over 1.6.6.300 is a correction of two notices: the warning about a task whose class is
	/// not loaded names <c>changed-only</c> and says when not to compile again, and a required input that a Formula element
	/// fills is no longer reported as empty. The search is documented as it works: the caption is read in the culture of
	/// the connection and in the default one. It is a script cut at <c>cf5c595f</c> on the same branch. No contract,
	/// operation or guard moves, and the floor of the user task search and signature stayed at 1.6.6.300, the first archive
	/// that has them.</para>
	/// <para>What 1.6.6.300 carries over 1.6.6.299 is the generic user task: a search over every user task, the
	/// <c>GetUserTaskSignature</c> operation, warnings about a task whose class is not loaded, whose required input has no
	/// value or whose package the process does not depend on, and a describe that lists every parameter of such a task. It
	/// is a script cut at <c>8653e75a</c> on the same branch. One operation is added behind the shared read guard, so the
	/// count of operations moves to 14 and the count of guard call sites stays.</para>
	/// <para>What 1.6.6.299 carries over 1.6.6.298 is the message start: the <c>messageStart</c> element type and its
	/// block on create, on addElement and on setElement, and the same block with the build type <c>messagestart</c> on
	/// describe. A save that leaves such a start useless or harmful succeeds and says so: no throw reaches its name,
	/// nothing begins the run, an end cuts the other branch off, a parallel gateway follows it directly, its branch throws
	/// its own name, it leads nowhere, or the process runs compiled. A setElement that gives a message event its first
	/// name also clears the invalid mark the designer left. It is a script cut at <c>3cca775d</c> (the
	/// compile-marker restamp on top of the merge with 1.6.6.298). The requests and describe gain one block and no operation or guard moves, so the two security counts
	/// stay. The create, modify and modify-as-new-version floor moves to 1.6.6.299 with it.</para>
	/// <para>What 1.6.6.298 carries over 1.6.6.295 is three merged changes. Refusals that name the repair: a conditional
	/// flow out of a step that is completed with a result lists the results and says to pass them, and an Open edit page
	/// change to a page no section registers is refused with that reason first. A new version of a process is copied from
	/// its stored metadata instead of the generated class, so the elements of a compiled process keep their settings and
	/// the answers of a User dialog keep their texts; and an in-place edit of a process the runtime does not interpret
	/// demands a compile, with the marker clio drops its note on. Describe lists the parameters of a page that have no
	/// value yet and reads record filters stored in the 7.x format. It is a script cut at <c>7ba7f060</c> (the
	/// compile-marker restamp), whose child <c>07290302</c> stamps the descriptor. 1.6.6.296 and 1.6.6.297 were taken by
	/// a branch that is not in this archive. No request or response member is added and no operation or guard moves, so
	/// the two security counts stay. The create, modify and modify-as-new-version floor stays at 1.6.6.290.</para>
	/// <para>What 1.6.6.295 carries over 1.6.6.293 is three merged changes. A page change of a Pre-configured page step:
	/// modify names the branch, the step and the old button when the request removes a button that still chooses a
	/// branch, and a saved edit gets notices about a lost button signal, a reader of a removed page parameter, a connected
	/// object the new page does not use and a <c>PressedButtonCode</c> compared with a code no button returns. Activating
	/// a version next to an active member in a read-only package is a success with a warning, describe reports the name of
	/// the custom signal a start waits for, and the self-restart check takes such a start by its name. Replaced display
	/// texts: a changed or cleared value of a process or a case no longer shows the text of the value it replaced. The
	/// third change moves the end-of-request checks into classes of their own and keeps the behaviour. It is a script
	/// cut at <c>aa647c25</c> (the compile-marker restamp), whose child <c>4d4221eb</c> stamps
	/// the descriptor. 1.6.6.294 was stamped before two of the three merges and was not bundled. Describe gains one
	/// response member and no operation or guard moves, so the two security counts stay. The create, modify and
	/// modify-as-new-version floor stays at 1.6.6.290.</para>
	/// <para>What 1.6.6.293 carries over 1.6.6.290 is the build outcome and the formula display text: a failed build
	/// says in <c>outcome</c> what it left on the site, read from the database after a failed save; and a formula
	/// mapping stores the formula itself as the value's display text, so a new version of the process does not show
	/// the text of the constant the formula replaced. 1.6.6.291 and 1.6.6.292 kept the compile-marker stamp of
	/// 1.6.6.290 and were not bundled. BuildProcess gains one response member and no operation or guard moves, so the
	/// two security counts stay. The create, modify and modify-as-new-version floor stays at 1.6.6.290.</para>
	/// <para>What 1.6.6.284 carries over 1.6.6.283 is the fix-round review: the running-instances refusal says
	/// "Tell the user which runs would be stranded, or that they could not be counted", and on MSSQL written
	/// signal names that differ only in letter case all read the waiting count of the one group the database
	/// folds them into. No request or response member is added. The create, modify and modify-as-new-version
	/// floor moves to 1.6.6.284 with it.</para>
	/// <para>What 1.6.6.283 carries over 1.6.6.282 is the final review of the confirmation gates: the
	/// signal-throw gate and the running-instances reader are required constructor arguments of the build, modify
	/// and version-save handlers; the runs waiting for every written signal are counted in one grouped query;
	/// several throws are asked about in one plural question ("throws of the signals ..."); a declined throw is
	/// dropped; the running-instances refusal says "Tell the user which runs would be stranded"; the older-clio
	/// sentence says "no such argument (or arguments)"; and the timer-unit hint names what 'expression' holds.
	/// No request or response member is added. The create, modify and modify-as-new-version floor moves to
	/// 1.6.6.283 with it.</para>
	/// <para>What 1.6.6.282 carries over 1.6.6.281 is the near-match suppression in the unknown-type refusal: a
	/// customSignalStart or startCustomSignal token gets no "did you mean signalstart", and a token naming an unbuildable
	/// kind is offered only candidates of the same kind. The refusal texts are unchanged, no request or response member
	/// is added and no guard moves. The create, modify and modify-as-new-version floor moves to 1.6.6.282 with it.</para>
	/// <para>What 1.6.6.281 carries over 1.6.6.280 is the reworded refusals: the throw question starts "This write adds a
	/// throw of the signal" and says it reaches the whole environment; the combined refusal asks both questions, says
	/// to resend only after a yes to both, and what each decline leads to; a wait removal on a schema with no
	/// SysSchema.Id is refused as "could not be counted" instead of saved; the unsupported-type refusal also lists
	/// custom-signal starts, and a token naming an unbuildable kind gets no "did you mean". No request or response
	/// member is added and no guard moves. The create, modify and modify-as-new-version floor moves to 1.6.6.281 with
	/// it.</para>
	/// <para>What 1.6.6.280 carries over 1.6.6.279 is the confirmation texts: an in-place modify that removes a wait
	/// whose running instances cannot be counted is refused with <c>running-instances-confirmation-required</c> and a
	/// "could not be counted" text instead of being saved; a modify missing both confirmations is refused once, with both
	/// questions and <c>signal-throw-confirmation-required</c>; every refusal ends with a sentence telling an agent whose
	/// clio lacks the argument to update clio; and a throw of this process's own signal-start name, and the D8 notice,
	/// say the restart loop needs a condition that reads stored data. No request or response member is added and no
	/// guard moves. The create, modify and modify-as-new-version floor moves to 1.6.6.280 with it.</para>
	/// <para>What 1.6.6.279 carries over 1.6.6.278 is the write confirmations: a create, modify or
	/// modify-as-new-version that writes a signalThrow's name (a new throw, or a renamed one) is refused unsaved until
	/// the request carries <c>confirmSignalThrow</c>, and an in-place modify that removes a timer, signal or message wait
	/// while runs of that version are running is refused until it carries <c>confirmRunningInstances</c>; each refusal
	/// answers with <c>errorCode</c>. The post-save notice for a removed wait is gone, and the unknown-type refusal and
	/// the terminate notice were reworded. Two request members and one response member are added; no operation is added
	/// and no guard moves. The create, modify and modify-as-new-version floor moves to 1.6.6.279 with it.</para>
	/// <para>What 1.6.6.278 carries over 1.6.6.277 is the timer read-back: a catch timer with no wait of its own (a
	/// stored StartOffset of zero or less, no source, or a blank value - shipped processes store zero and a script
	/// assigns the offset) reads back as an EMPTY <c>timerWait</c> block, not as a zero wait in seconds. Create and
	/// addElement accept that empty block (StartOffset 0, with a notice that the timer continues at once unless a
	/// script assigns the offset), and setElement takes it as no change on such a timer and refuses it on one that has
	/// a wait. A zero value, a blank member and a unit alone are still refused. No operation is added and no guard
	/// moves. The create, modify and modify-as-new-version floor moves to 1.6.6.278 with it.</para>
	/// <para>What 1.6.6.277 carries over 1.6.6.276 is the review minors: the duplicate message-name refusal counts
	/// only the elements the generator turns into a <c>case</c> (a catch message at any level, a message start inside an
	/// event sub-process, a custom-signal start), so a top-level message start no longer blocks a wait of its name, and
	/// each flow inside an event sub-process also carries <c>branchesOnActivityResult</c>, as a top-level flow does. No
	/// operation is added and no guard moves. The create, modify and modify-as-new-version floor moves to 1.6.6.277
	/// with it.</para>
	/// <para>What 1.6.6.276 carries over 1.6.6.275 is the intermediate-event review fixes: the duplicate message-name
	/// refusal counts catch messages and message starts at every level, a record wait reports a filter it dropped,
	/// and describe gives each flow inside an event sub-process its <c>kind</c>, <c>condition</c> and <c>label</c>. No
	/// operation is added and no guard moves. The create, modify and modify-as-new-version floor moves to 1.6.6.276
	/// with it.</para>
	/// <para>What 1.6.6.275 carries over 1.6.6.274 is one new member on an existing operation and one on describe:
	/// <c>setElement</c> takes <c>elementUpdate.caption</c> and renames the element in place, and describe reports the
	/// inside of an event sub-process as the read-only <c>eventSubProcess</c> block, taking its inner flows out of the
	/// top-level <c>flows</c>. A re-draw also places event sub-process frames below the diagram. No operation is added and
	/// no guard moves: 13 operations and 6 design-gate call sites, as before. The create, modify and modify-as-new-version
	/// floor moves to 1.6.6.275 with it.</para>
	/// <para>What 1.6.6.274 carries over 1.6.6.272 is five new element types and blocks on the existing operations: the
	/// intermediate events <c>timerWait</c>, <c>signalWait</c>, <c>signalThrow</c>, <c>messageWait</c> and
	/// <c>messageThrow</c>, reached through create, modify (<c>addElement</c> / <c>setElement</c>; <c>setFilter</c> on a record wait) and
	/// describe as they were. The request and describe contracts gain the blocks; no operation is added and no guard
	/// moves: 13 operations and 6 design-gate call sites, as before. The create, modify and modify-as-new-version floor
	/// moves to 1.6.6.274 with it.</para>
	/// <para>What 1.6.6.269 carries over 1.6.6.268 is the core-reuse refactor of the same element (crt-process-builder
	/// #161): Sub-agent eligibility read from core's skill list, a warning when a kept Sub-agent can no longer be called,
	/// the multi-instance refusal of <c>files</c>, and <c>drift.restamped</c>. No operation is added and no guard moves: 13
	/// operations and 6 design-gate call sites, as before.
	/// What 1.6.6.268 carries over 1.6.6.264 is a new element type and block on the existing operations: the Call
	/// Creatio.ai (Sub-agent) element, reached through create, modify and describe as they were; the request and describe
	/// contracts gain the block, no operation is added: the service surface is unchanged, 13 operations and 6 design-gate call sites,
	/// counted in the shipped archive by the guards below. The create and modify floor moves to 1.6.6.268 with it; the
	/// case-change floor stays 1.6.6.230 and the column-change floor 1.6.6.257. What earlier cuts
	/// carried is in this file's git history.
	/// </para>
	/// <para>
	/// The package suite ran on the sources of this cut, not carried over from a previous one: 8545 passed, 0 failed, on
	/// <c>dev-nf</c>, on the producing commit <c>5338c4c4</c> itself (the script's first step).
	/// That matters beyond hygiene, because skipping the suite
	/// (<c>-SkipTests</c> on the script; simply not running it on a hand cut) is the ONE path that can reach the coarse
	/// failure the two security counts below exist to catch.
	/// </para>
	/// Provenance rules live in <c>docs/agent-instructions/bundled-packages.md</c>.
	/// </summary>
	/// <remarks>
	/// This is the change-detection pin, not a security control: it cannot tell a good archive from a bad
	/// one. What it does is make replacing the archive impossible to do QUIETLY — a <c>.gz</c> swap otherwise
	/// shows up in review as nothing but a changed byte count, and passes every other check here, because the
	/// rest are substring probes that a tampered archive can satisfy while adding whatever it likes. Update
	/// this constant in the SAME commit that replaces the archive, and say in the message which commit of the
	/// producing repository the bytes came from.
	/// <para>
	/// Verify the reference rather than copying the previous one, and verify it in BOTH directions — this
	/// paragraph has been wrong each way round. It once named a commit whose descriptor carried an OLDER stamp than
	/// any these bytes could come from, and once a commit left BEHIND because the restamp a rebundle performs was
	/// left uncommitted in the package checkout. Both look identical to whoever follows the reference — a different
	/// hash. What the descriptor at <see cref="ExpectedProducingCommit"/> should read depends on which route made the
	/// cut, and the summary above says which one this cut took:
	/// <list type="bullet">
	/// <item>A SCRIPT cut. The script captures <c>rev-parse HEAD</c> at step 0b and restamps at step 2 without
	/// committing, so the pin names the commit BEFORE the version moved, by design: that commit's descriptor reads one
	/// restamp behind the archive beside it, and <see cref="ExpectedArchiveVersion"/> and
	/// <see cref="ExpectedDescriptorModifiedOnUtc"/> do NOT match it.</item>
	/// <item>A HAND cut from a commit that already carries the stamp (the package branch committed and tagged its own
	/// <c>set-pkg-version</c>, so the script refuses the equal version; the route is in
	/// <c>docs/agent-instructions/bundled-packages.md</c>). The pin names that stamp commit, and its descriptor DOES
	/// carry the pinned version and <c>ModifiedOnUtc</c>.</item>
	/// </list>
	/// <para>Either way reproducing the bytes is an EXPORT, never a checkout: export the pinned commit with
	/// <c>git -c core.autocrlf=false -c core.eol=lf archive --format=zip</c>. For a hand cut from the stamp commit,
	/// pack the export as it is. For a script cut, first re-run <c>set-pkg-version</c> with the pinned version,
	/// hand-set <c>ModifiedOnUtc</c> to <see cref="ExpectedDescriptorModifiedOnUtc"/>, and overlay that one file onto
	/// the export. The timestamp step is not optional — <c>SetPackageVersionCommand</c> writes <c>DateTime.Now</c>
	/// and takes no timestamp argument, so re-running it stamps the present and the descriptor bytes differ every
	/// time. That pin exists for exactly this. The two <c>-c</c> flags are not optional either: they are what
	/// removes the host from the recipe, and dropping them reproduces the old machine-dependent hash. What remains
	/// host-dependent is the PATH SEPARATOR the archive records per entry, so cut and verify on Windows.</para>
	/// <para>What the pin establishes is which SOURCES the archive was built from — which is the question that
	/// actually matters, since the descriptor is the one file a script cut rewrites and the one whose expected
	/// content is pinned separately. Committing the restamp afterwards is still part of every script cut, but not
	/// for the reason first written here: the pin names the PRE-restamp commit, which is on the branch either way.
	/// The real reasons are that the next cut's clean-tree gate refuses a dirty tree, and that the pinned
	/// <c>ModifiedOnUtc</c> would otherwise exist in no commit at all.</para>
	/// </para>
	/// <para>
	/// It was wrong a THIRD way twice, and that class is now CLOSED at the source rather than watched for. The
	/// bytes did not correspond to ANY commit: nine sources (and, at the 1.6.1.0 cut, thirteen) differed from a
	/// real checkout of the referenced commit by LINE ENDINGS alone — the archive carried LF where a checkout
	/// produces CRLF — because the archive was packed from freshly written files before they had round-tripped
	/// through git, on a host that normalises on checkout (<c>core.autocrlf=true</c>). Identical content,
	/// different bytes, unreproducible hash: this constant went on detecting change while establishing nothing
	/// about provenance, which is the one job it exists for.
	/// <para>
	/// The fix is structural, so no future cut has to remember it. <c>rebundle-process-builder.ps1</c> no longer
	/// packs the working tree at all: it exports the producing commit with <c>core.autocrlf=false</c> and
	/// <c>core.eol=lf</c>, overlays the single tooling-owned <c>descriptor.json</c>, and packs THAT. The
	/// clean-tree gate provably could not catch the old defect — a tree can be clean, correct and CRLF at once —
	/// and this removes the operator's editor and git configuration from the hash instead of gating on them.
	/// </para>
	/// <para>
	/// The entry-by-entry byte audit (every archive entry compared against
	/// <c>git show &lt;ExpectedProducingCommit&gt;:&lt;path&gt;</c>; last measured on the 1.6.1.2 cut as 157 entries,
	/// 156 byte-identical, the 157th being the restamped <c>descriptor.json</c>) was re-run on the 1.6.6.22 cut (209 entries) and came out clean: every entry identical except <c>descriptor.json</c>.
	/// Its reproducibility rests on the export flags above, which are what made the earlier audit come out clean;
	/// a reviewer can repeat the audit from the producing commit alone.
	/// The INVARIANT, which is what this paragraph is for and the only part that cannot go stale: every entry in
	/// the archive is byte-IDENTICAL to the producing commit's blob, with one exception on a SCRIPT cut only:
	/// <c>descriptor.json</c>, which by contract cannot match a pre-restamp commit and is pinned separately by
	/// <see cref="ExpectedArchiveVersion"/> and <see cref="ExpectedDescriptorModifiedOnUtc"/>. A hand cut from the
	/// stamp commit has no exception.
	/// <para>Verify it in two commands: extract with <c>clio extract-pkg-zip &lt;archive&gt; -d &lt;dir&gt;</c>, then compare every
	/// extracted file against <c>git show &lt;ExpectedProducingCommit&gt;:packages/CrtProcessBuilder/&lt;path&gt;</c>.
	/// The COUNT is not pinned here on purpose - it moves as the package gains sources, and an earlier revision
	/// that carried one (157/156, wrong, attributed to a specific cut) made the staleness look checked. Re-run the
	/// two commands instead; it takes under a minute.</para>
	/// </para>
	/// </para>
	/// </remarks>
	private const string ExpectedArchiveSha256 =
		"FAB49B7EE998C0568659BA8CD49FFF52E626FDD8CDFE4F84CBF04E8AF2B74592";

	/// <summary>
	/// The <c>PackageVersion</c> the shipped descriptor carries.
	/// </summary>
	/// <remarks>
	/// A TEST-side pin, not a reintroduction of the deleted <c>BundledPackages.ProcessBuilderVersion</c>: no
	/// production code reads it, nothing compares against it at runtime, and the version clio ships is still
	/// read out of the archive. What it exists for is the same thing the SHA-256 pin exists for — a `.gz`
	/// renders in a diff as a changed byte count, so without this line a reviewer cannot see whether the
	/// version moved. It sits beside the SHA because a rebundle edits both.
	/// <para>
	/// It cannot catch a deliberately FROZEN version — that is
	/// <c>rebundle-process-builder.ps1</c>'s must-increase guard, which refuses before touching anything.
	/// This makes the freeze visible; the script makes it hard to do by accident.
	/// <para>
	/// The must-increase rule starts at the FIRST RELEASE. Before the package has ever shipped in a released
	/// clio there is no CUSTOMER environment carrying it, so a same-version re-cut (only <c>ModifiedOnUtc</c>
	/// moves) is permitted — but its real boundary is narrower than "unreleased": the moment a cut leaves the
	/// working copy (pushed, installed on a shared stand, handed to a reviewer), equal version numbers stop
	/// meaning equal bytes and the convergence check cannot tell the copies apart — this branch re-cut 1.3.0.5
	/// three times and then had to raise twice precisely to make stale review-time copies detectable. So:
	/// same-version only while the previous cut never left your machine; otherwise raise. The script still
	/// refuses a same-version cut; the pre-release path is deliberately the manual one, so the guard keeps no
	/// hole for the steady state.
	/// </para>
	/// </para>
	/// </remarks>
	private const string ExpectedArchiveVersion = "1.6.6.328";

	/// <summary>
	/// The commit of the PRODUCING repository the archive was cut from, normally written by
	/// <c>rebundle-process-builder.ps1</c> from <c>git rev-parse HEAD</c> rather than typed here. For 1.6.6.119 the
	/// script wrote it (the tag <c>crtprocessbuilder-1.6.6.119</c> points at it; the descriptor restamp is the child
	/// commit <c>b6105d45</c>). For 1.6.6.127 through 1.6.6.131 it was typed by hand for a hand cut; 1.6.6.136 was a script cut
	/// again; 1.6.6.138, 1.6.6.139 and 1.6.6.140 are hand cuts from the stamp commit, 1.6.6.145 a script cut, and 1.6.6.150,
	/// 1.6.6.152, 1.6.6.153 and 1.6.6.159 hand cuts from the stamp commit, so it names that commit and its descriptor
	/// carries the pinned version and stamp. 1.6.6.162 and 1.6.6.165 are script cuts: each names the marker-restamp
	/// commit, and the version and stamp come from the descriptor restamp the script wrote, committed right after.
	/// 1.6.6.171 is a hand cut from the stamp commit again, and 1.6.6.172, 1.6.6.173, 1.6.6.179, 1.6.6.180, 1.6.6.184,
	/// 1.6.6.185 and 1.6.6.186 are script cuts. 1.6.6.188 (<c>7510a0dd</c>), 1.6.6.189 (<c>ddba99a8</c>) and 1.6.6.190 (<c>1f5cc5a4</c>),
	/// which reached only a test stand, 1.6.6.191, 1.6.6.192, 1.6.6.194, 1.6.6.195, 1.6.6.196, 1.6.6.197, 1.6.6.198, 1.6.6.199, 1.6.6.200, 1.6.6.201, 1.6.6.202, 1.6.6.204, 1.6.6.205, 1.6.6.206, 1.6.6.207, 1.6.6.208, 1.6.6.209, 1.6.6.210, 1.6.6.211, 1.6.6.212, 1.6.6.214, 1.6.6.215, 1.6.6.216, 1.6.6.217, 1.6.6.218, 1.6.6.219, 1.6.6.220, 1.6.6.221, 1.6.6.222, 1.6.6.227, 1.6.6.230, 1.6.6.244, 1.6.6.245, 1.6.6.246, 1.6.6.247, 1.6.6.248, 1.6.6.249, 1.6.6.250, 1.6.6.259 and 1.6.6.260 are script cuts naming the marker restamp, and 1.6.6.232, 1.6.6.233, 1.6.6.235 to 1.6.6.243, 1.6.6.251, 1.6.6.252, 1.6.6.253, 1.6.6.254, 1.6.6.255, 1.6.6.256, 1.6.6.257, 1.6.6.261, 1.6.6.262, 1.6.6.263 and 1.6.6.264 hand cuts by the script's recipe (the marker-restamp commit the tag <c>crtprocessbuilder-&lt;version&gt;</c> names, exported with the descriptor of its child stamp commit overlaid in CRLF: <c>dd896b28</c> for 1.6.6.232, <c>4e09c5db</c> for 1.6.6.233, <c>b5479047</c> for 1.6.6.235, <c>d00db37e</c> for 1.6.6.236, <c>09806112</c> for 1.6.6.237, <c>1ca7ab4b</c> for 1.6.6.238, <c>97c6246b</c> for 1.6.6.239, <c>242d9c5c</c> for 1.6.6.240, <c>fb46047d</c> for 1.6.6.241, <c>263e7dcb</c> for 1.6.6.242, <c>06c9096d</c> for 1.6.6.243, <c>ca190784</c> for 1.6.6.251, <c>e8d98650</c> for 1.6.6.252, <c>5b388b47</c> for 1.6.6.253, <c>f4b1c47d</c> for 1.6.6.254, <c>a80e961e</c> for 1.6.6.255, <c>73347f6f</c> for 1.6.6.256, <c>65da1d0c</c> for 1.6.6.257, <c>e0640067</c> for 1.6.6.261, <c>77b3617f</c> for 1.6.6.262, <c>d20edcbb</c> for 1.6.6.263, <c>256d9e94</c> for 1.6.6.264; 1.6.6.232, 1.6.6.233 and 1.6.6.235 to 1.6.6.242 reached no release); 1.6.6.213 a script cut naming the review fixes on top of one. 1.6.6.187 is a hand cut from the stamp commit, re-cut at the same
	/// number from the package's restamp <c>632e1f22</c> (after the gate-1 fixes, the noJob and misfire follow-ups,
	/// the check of kept timers before a modify save or an activation, the gate-3 fixes and the core-reuse changes, stored dates read as the scheduler reads them and the fixes of their review, the leading-zero nW / L-nW refusal, and the second review round (the held-trigger kept-timer check, an echoed once start, the shifted year step); both <c>ModifiedOnUtc</c> values moved). The earlier cuts,
	/// <c>50784731</c>, <c>b282c77d</c>, <c>a1b02353</c>, <c>7c14a526</c>, <c>24e2dfbb</c>, <c>4f338365</c>, <c>1313a72c</c>, <c>6ed95468</c>, <c>41aa113f</c>, <c>13ab3dc4</c> and <c>e0e6d48c</c>, reached only the author's own test stands.
	/// <para>This does not PROVE the bytes came from that commit — nothing in this repository can, because the
	/// producing checkout is not present. What it removes is the failure mode that has actually happened three
	/// times, all recorded on <see cref="ExpectedArchiveSha256"/>: a hand-written reference that was stale,
	/// behind, or named no commit at all. The script now also refuses to cut from a dirty tree, so "an archive
	/// corresponding to no commit" is unreachable rather than merely documented. Anyone with a checkout can
	/// verify the rest with one `git checkout`.</para>
	/// </summary>
	private const string ExpectedProducingCommit = "a82a5a10e34ba536a15a22b25af1bd6907933229";

	/// <summary>
	/// The <c>ModifiedOnUtc</c> the shipped descriptor carries.
	/// </summary>
	/// <remarks>
	/// Pinned because it is what makes a version bump take effect. Creatio treats this field — not
	/// <c>PackageVersion</c> — as "this descriptor changed", and rewrites the package's <c>SysPackage</c> row
	/// only when it differs (<c>PackageStorageComposer.ApplySourcePackageChanges</c> →
	/// <c>IsPackageDescriptorChanged</c> → <c>PackageDBStorage.SavePackageDescriptor</c>'s guard). So the date
	/// decides WHETHER the row is updated and the version decides WHAT lands there; a version moved without
	/// the date installs cleanly and leaves the OLD version recorded — and that recorded version is exactly
	/// what the convergence rule compares, so the environment keeps being told it is behind after a correct
	/// upgrade.
	/// <para>
	/// That state is unreachable through <c>clio set-pkg-version</c>, which writes both fields. It is
	/// reachable by hand-editing <c>descriptor.json</c>, so this pin sits beside the SHA-256: a rebundle
	/// touches both, and a hand edit that skipped the date fails here rather than on a customer's
	/// environment.
	/// </para>
	/// <para>
	/// The value must end in <c>000</c>. <c>PackageDescriptor.ConvertToModifiedOnUtc</c> truncates to whole
	/// seconds, so a stamp carrying milliseconds proves the descriptor was NOT written by the supported
	/// command — the previous pin ended in <c>431</c>, which is how the hand edit was eventually noticed.
	/// </para>
	/// </remarks>
	private const string ExpectedDescriptorModifiedOnUtc = "/Date(1798876998000)/";

	/// <summary>
	/// The <c>ModifiedOnUtc</c> the shipped COMPILE-MARKER SCHEMA descriptor carries.
	/// </summary>
	/// <remarks>
	/// Pinned separately from the package descriptor because <c>clio set-pkg-version</c> does NOT touch schema
	/// descriptors — <c>docs/agent-instructions/bundled-packages.md</c> step 2b says so and tells the
	/// rebundler to check them by hand. This is the one field in the archive with a DEMONSTRATED production
	/// defect: the marker shipped for a day carrying LOCAL time in a UTC-labelled field (05:42:51Z for a file
	/// written at 08:46Z, i.e. exactly the +03:00 offset), because <c>ClearMilliseconds</c> dropped
	/// <c>DateTimeKind</c> and <c>ToUniversalTime</c> then treated the value as local. The producing bug is
	/// fixed, but nothing re-stamps a descriptor written before the fix — so the field with the worst record
	/// was the only one with no guard.
	/// </remarks>
	private const string ExpectedSchemaDescriptorModifiedOnUtc = "/Date(1798876897000)/";

	/// <summary>
	/// The authorization gate inside the shipped package. See
	/// <c>BundledArchive_ShouldCarryTheAuthorizationGateOnTheServiceHandlers</c> for why clio pins it.
	/// </summary>
	private const string AuthorizationGateMethodName = "EnsureCanManageProcessDesign";

	/// <summary>
	/// The gate the five case operations (<c>BuildCase</c>, <c>DescribeCase</c>, <c>ModifyCase</c>,
	/// <c>ModifyCaseAsNewVersion</c>, <c>SetActiveCaseVersion</c>) apply instead of
	/// <see cref="AuthorizationGateMethodName"/>: the platform's own rights for cases (<c>CanManageDcm</c>,
	/// <c>CanManageSolution</c>, append on both case settings tables, a General user). Five call sites, one in each
	/// case handler, before anything is read.
	/// </summary>
	private const string CaseGateMethodName = "EnsureCanManageDcm";

	/// <summary>
	/// EXACT number of call sites that must invoke <see cref="AuthorizationGateMethodName"/> in the shipped
	/// sources.
	/// </summary>
	/// <remarks>
	/// Six, NOT eight, and the difference is worth writing down because it is the first thing anyone
	/// recomputing this number gets wrong: it is not one gate per gated operation. Of the
	/// <see cref="ExpectedOperationContractCount"/> operations, one is ungated
	/// (<see cref="UngatedOperations"/>), the five case operations are gated by the case gate
	/// (<see cref="CaseGateMethodName"/>, pinned separately), and the remaining eight are gated at six places, because
	/// <c>ProcessDesigner.Execute</c> is a SHARED boundary for the three read operations — it applies the guard
	/// once and <c>ListUserTasks</c>, <c>GetUserTaskSignature</c> and <c>DescribeProcess</c> pass through it. The four write
	/// operations and <c>CompileProcess</c> do not use it (they own their own error handling), so they gate in
	/// their own handlers. Hence: 5 handlers + 1 shared read boundary = 6, covering 8 gated operations.
	/// <c>CompileProcess</c> also calls <c>EnsureCanCompileConfiguration</c>, which this count does not scan:
	/// it is a second gate on the same operation, not a different operation's.
	/// <para>
	/// EXACT rather than a floor, but do NOT read more into that than it gives. A floor equal to the current
	/// count already catches a dropped gate — remove one of the six and five remain — so exactness adds only
	/// the detection of an ADDED call site, which is never a regression. Its real value is that the number is
	/// now stated with its arithmetic: a reader who assumes one gate per operation concludes a floor of 8 sits
	/// two above the truth and that a correct archive would fail it, which is how this pin came to be reported
	/// as broken when it was not. The arithmetic and the number are edited TOGETHER or not at all: a
	/// derivation that no longer totals the pin gives a maintainer facing a red test a documented reason to
	/// LOWER it, which would then accept an archive with operations de-gated.
	/// <para>
	/// What NEITHER form catches is a gate MOVED rather than removed — the total survives by definition. Do
	/// NOT try to close that here. It needs each gate bound to the operation it protects, and a text scan over
	/// an archive cannot do it honestly: proximity matching would accept a call that never executes and would
	/// break on reformatting. The property is already asserted where the code lives and can be substituted, by
	/// guard-deny tests in the ProcessBuilder repository that make <c>IProcessDesignGuard</c> deny and require
	/// the operation to fail without doing its work — ONE PER GATED OPERATION, which is what a reader checks
	/// this count against:
	/// <c>BuildProcess_ShouldFailAndNotMutate_WhenGuardDenies</c> (ProcessBuildHandlerTests),
	/// <c>ModifyProcess_ShouldFailAndNotMutate_WhenGuardDenies</c> (ProcessModifyHandlerTests),
	/// <c>ModifyProcessAsNewVersion_ShouldRefuseBeforeAnyRepositoryCall_WhenTheCallerLacksTheOperation</c>
	/// (ProcessVersionSaveHandlerTests),
	/// <c>SetActiveProcessVersion_ShouldRefuseBeforeAnyRepositoryCall_WhenTheCallerLacksTheOperation</c>
	/// (ProcessVersionActivateHandlerTests),
	/// <c>CompileProcess_WithoutProcessDesignRight_ShouldRefuseBeforeTheRepository</c>
	/// (ProcessCompileHandlerTests),
	/// <c>ListUserTasks_ShouldRefuseAndNotQueryCatalog_WhenGuardDenies</c>,
	/// <c>GetUserTaskSignature_ShouldRefuseAndNotRead_WhenGuardDenies</c> and
	/// <c>DescribeProcess_ShouldRefuseAndNotQueryDescriber_WhenGuardDenies</c> (all three
	/// ProcessDesignerOrchestratorTests, the shared boundary) — plus <c>ProcessDesignGuardTests</c> for the
	/// gate itself. Those are strictly stronger than any byte scan: they prove the guard is on the execution
	/// path, not merely present in the text. Eight named deny tests for eight gated operations, six call sites
	/// because three of them share a boundary. The two version entries carry the package repository's own
	/// naming rather than this file's, because a name invented here would be an enumeration of tests that do
	/// not exist — which is worse than none.
	/// <para>
	/// Adding a gated operation WITHOUT adding its deny test leaves the pin satisfied by two gates landing on
	/// a path the new operation never takes, and a count alone cannot tell the two apart. For the two
	/// version operations and <c>CompileProcess</c> that was checked rather than assumed: the shipped sources
	/// carry the gate in each one's OWN handler — <c>ProcessVersionSaveHandler</c>,
	/// <c>ProcessVersionActivateHandler</c> and <c>ProcessCompileHandler</c>, not the
	/// shared <c>ProcessDesigner.Execute</c> boundary — and both deny tests additionally assert the schema
	/// repository received no calls at all, so an unauthorized caller cannot even learn whether the process
	/// exists.
	/// </para>
	/// </para>
	/// <para>
	/// What is left for THIS file is the coarse failure the other repository's CI cannot see: an archive
	/// bundled from a pre-gate state as a whole, which is what the literals and counts here catch. The one
	/// path that reaches it is <c>rebundle-process-builder.ps1 -SkipTests</c>. Adding a gated operation must
	/// raise this count in the same commit as <see cref="ExpectedOperationContractCount"/> — both are security
	/// counts, and neither should be able to drift on its own.
	/// </para>
	/// </remarks>
	private const int ExpectedAuthorizationGateCallSites = 6;

	/// <summary>
	/// Exact number of <c>[OperationContract]</c> methods the shipped service may expose.
	/// </summary>
	/// <remarks>
	/// An EXACT count, unlike the gate floor above, and that is the point: a floor cannot notice a NEW
	/// operation added without a gate — the count simply rises and still clears the floor. This package is a
	/// privileged Creatio service whose one ungated operation (<see cref="UngatedOperations"/>) is a deliberate,
	/// argued exception, so a second one must not be able to arrive unnoticed. Raise this together with the
	/// allowlist, in the same commit, or not at all.
	/// </remarks>
	private const int ExpectedOperationContractCount = 14;

	/// <summary>
	/// The operations allowed to ship WITHOUT the authorization gate.
	/// </summary>
	/// <remarks>
	/// <c>Ping</c> only, and its exemption is argued at its declaration: it answers a question about the
	/// INSTALLATION rather than about process design, so gating it would fail the check for exactly the
	/// operator who has just installed the package successfully. Anything else appearing here needs the same
	/// standard of argument.
	/// </remarks>
	private static readonly string[] UngatedOperations = ["Ping"];

	/// <summary>
	/// Every type expected to declare a <c>[RequiresPackage]</c> against the bundled package.
	/// </summary>
	/// <remarks>
	/// Named rather than counted, because the number alone consumed slack silently: the self-check was
	/// written as a floor of 5 and this branch added the 6th and 7th declarations without moving it, so the
	/// scan tolerated losing exactly the two versioned literals that make
	/// <c>BundledArchive_ShouldCarryAtLeastEveryDeclaredRequirement</c> enforce the floor the two new tools
	/// need. Comparing the declaring SET makes adding or removing a gate an explicit edit here and names the
	/// type that drifted, which a count cannot.
	/// </remarks>
	private static readonly Type[] ProcessBuilderGatedTypes = [
		typeof(Clio.Command.CreateBusinessProcessOptions),
		typeof(Clio.Command.ModifyBusinessProcessOptions),
		typeof(Clio.Command.ModifyProcessAsNewVersionOptions),
		typeof(Clio.Command.SetActiveProcessVersionOptions),
		typeof(Clio.Command.CompileBusinessProcessOptions),
		typeof(Clio.Command.DescribeProcessOptions),
		typeof(Clio.Command.ListUserTasksOptions),
		typeof(Clio.Command.GetUserTaskSignatureOptions),
		typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ValidateProcessGraphArgs),
		typeof(Clio.Command.CreateDynamicCaseOptions),
		typeof(Clio.Command.DescribeDynamicCaseOptions),
		typeof(Clio.Command.ModifyDynamicCaseOptions),
		typeof(Clio.Command.ModifyDynamicCaseAsNewVersionOptions),
		typeof(Clio.Command.SetActiveDynamicCaseVersionOptions)
	];

	/// <summary>
	/// The connection-type half of the gate, as the shipped guard expresses it. Pinned separately because the
	/// operation literal alone leaves half the promise unchecked — see the authorization-gate test.
	/// </summary>
	private const string ConnectionTypeCheck = "ConnectionType != UserType.General";

	/// <summary>
	/// The friend-assembly attribute in its fully-qualified csproj form. Matching this rather than the bare
	/// word keeps the csproj's own explanatory comment about <c>InternalsVisibleTo</c> out of the match.
	/// </summary>
	private const string VisibilityAttributeMarker =
		"AssemblyAttribute Include=\"System.Runtime.CompilerServices.InternalsVisibleTo\"";

	/// <summary>
	/// The MSBuild property that must condition every friend-assembly group. Defined outside the package
	/// directory, so only a local build sets it.
	/// </summary>
	private const string VisibilityConditionProperty = "CrtProcessBuilderIncludeTestVisibility";

	#endregion

	#region Properties: Private

	private static string BundledArchivePath => BundledProcessBuilderSource.ArchivePath;

	#endregion

	#region Methods: Private

	/// <summary>
	/// Lists the archive's entry paths through the production reader.
	/// </summary>
	/// <remarks>
	/// The ONLY way to assert anything about a path. Entry names are stored UTF-16LE, so they are invisible
	/// to <see cref="ReadBundledArchiveAsText"/> — measured, a text scan finds zero hits for
	/// <c>SafeText.cs</c> while the archive really carries it. Any assertion phrased against a path must come
	/// through here or it is vacuous.
	/// </remarks>
	private static IReadOnlyList<string> ReadBundledArchiveEntryNames() {
		IFileSystem fileSystem = new FileSystem(new System.IO.Abstractions.FileSystem());
		ICompressionUtilities compressionUtilities =
			new CompressionUtilities(fileSystem, new ZipFileWrapper());
		return compressionUtilities.ListGZipEntryNames(BundledArchivePath);
	}

	/// <summary>
	/// The archive as text; <see cref="BundledProcessBuilderSource.ReadAsText"/> says what that can and cannot
	/// answer. Use <see cref="ReadBundledArchiveEntryNames"/> for anything about a path.
	/// </summary>
	private static string ReadBundledArchiveAsText() => BundledProcessBuilderSource.ReadAsText();

	// True when <paramref name="typeName"/>'s OWN declaration carries the `label` DataMember. The
	// archive ships SOURCE and every contract type sits in its own `#region Class: <Name>` block, so the
	// region is that type's extent - which is what turns a name appearing on three contracts into an
	// answer about ONE of them.
	//
	// Two ways this could quietly become the whole-blob check it replaced, both closed here. The region
	// name is matched WITH its line terminator, so a later `#region Class: <Name>V2` cannot be found by
	// a prefix search for <Name>. And an UNTERMINATED region answers false rather than widening: taking
	// the rest of the archive as the window would let a member on any later type satisfy the probe,
	// which is exactly the vacuity this helper exists to remove. `DescribeProcessFlow` is the last
	// region in its file, so that is not a hypothetical shape.
	private static bool DeclaresLabelOn(string archive, string typeName) =>
		DeclaresMemberOn(archive, typeName, "label");

	// Generalised from the label probe: the same window, asked about any wire name. The diagram members
	// arrived needing that question about three more types, and a second copy of the region arithmetic is a
	// second place for the unterminated-region hole to be reintroduced.
	private static bool DeclaresMemberOn(string archive, string typeName, string dataMemberName) =>
		BundledProcessBuilderSource.DataMemberNames(archive, typeName).Contains(dataMemberName, StringComparer.Ordinal);

	/// <summary>
	/// Reads the shipped version the way production does — through the real
	/// <see cref="BundledPackageCatalog"/> over the real archive in this test project's build output.
	/// </summary>
	/// <remarks>
	/// Real collaborators on purpose: the point is the bytes on disk and the production container walk, not
	/// the wiring. Substituting the reader here would make every assertion built on this a statement about
	/// the substitute.
	/// </remarks>
	private static PackageVersion ReadBundledVersionThroughTheCatalog() {
		IWorkingDirectoriesProvider workingDirectoriesProvider = Substitute.For<IWorkingDirectoriesProvider>();
		workingDirectoriesProvider.ExecutingDirectory.Returns(AppContext.BaseDirectory);
		IFileSystem fileSystem = new FileSystem(new System.IO.Abstractions.FileSystem());
		IBundledPackageCatalog catalog = new BundledPackageCatalog(
			workingDirectoriesProvider, fileSystem, new CompressionUtilities(fileSystem, new ZipFileWrapper()));
		bool read = catalog.TryGetVersion(
			BundledPackages.ProcessBuilderPackageName, out PackageVersion version, out string diagnosis);
		read.Should().BeTrue(
			because: "clio info and the convergence rule both go through this reader, so a distribution whose "
				+ $"version it cannot read breaks both silently. Diagnosis was '{diagnosis}'");
		return version;
	}

	/// <summary>
	/// Collects every <see cref="RequiresPackageAttribute"/> declared against the bundled package on a type,
	/// the same way <c>RequiredPackageChecker.CollectTriggeredRequirements</c> does.
	/// </summary>
	private static IEnumerable<RequiresPackageAttribute> GetProcessBuilderRequirements(Type type) {
		IEnumerable<RequiresPackageAttribute> onClass =
			(RequiresPackageAttribute[])type.GetCustomAttributes(typeof(RequiresPackageAttribute), inherit: true);
		IEnumerable<RequiresPackageAttribute> onProperties = type.GetProperties()
			.SelectMany(property => (RequiresPackageAttribute[])
				property.GetCustomAttributes(typeof(RequiresPackageAttribute), inherit: true));
		return onClass.Concat(onProperties)
			.Where(requirement => string.Equals(requirement.Name,
				BundledPackages.ProcessBuilderPackageName, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>
	/// Counts non-overlapping occurrences of <paramref name="value"/> in <paramref name="text"/>.
	/// </summary>
	private static int CountOccurrences(string text, string value) {
		int count = 0;
		for (int index = text.IndexOf(value, StringComparison.Ordinal);
			index >= 0;
			index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal)) {
			count++;
		}
		return count;
	}

	/// <summary>
	/// Counts occurrences of <paramref name="value"/> that are actually CODE — i.e. not preceded on their own
	/// line by a <c>//</c> comment marker that sits outside a double-quoted string literal.
	/// </summary>
	/// <remarks>
	/// A plain substring count over archive text cannot tell a live call from a commented-out one, and for the
	/// authorization gate that gap is the whole guard: comment out all six
	/// <c>_guard.EnsureCanManageProcessDesign()</c> calls and the count stays at six, the operation count is
	/// unchanged, and both gate literals still match — because the guard CLASS is untouched — so an archive
	/// with zero live gates passes every pin in this fixture. Line-level rather than token-level on purpose:
	/// this is a text scan over sources it cannot parse, so it recognises the one form that actually occurs
	/// (<c>// _guard.…</c>) and does not pretend to understand block comments, verbatim or raw strings, or
	/// character literals.
	/// <para>The ONE piece of string awareness it has is the one whose absence fails in the unsafe direction:
	/// a <c>//</c> inside an ordinary string earlier on the line - a URL is the obvious one - used to mark the
	/// rest of the line as a comment, so a live <c>[OperationContract]</c> after it went UNCOUNTED, and an
	/// undercount is exactly what lets an extra endpoint past the operation-count guard.</para>
	/// </remarks>
	private static int CountUncommentedOccurrences(string text, string value) {
		int count = 0;
		for (int index = text.IndexOf(value, StringComparison.Ordinal);
			index >= 0;
			index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal)) {
			int lineStart = text.LastIndexOfAny(['\n', '\r'], index) + 1;
			string beforeOnLine = text.Substring(lineStart, index - lineStart);
			if (!ContainsLineCommentMarker(beforeOnLine)) {
				count++;
			}
		}
		return count;
	}

	/// <summary>
	/// Whether <paramref name="line"/> carries a <c>//</c> that starts a comment - one OUTSIDE a double-quoted
	/// string literal. A backslash inside a string escapes the next character, so <c>"a \"//\" b"</c> is one
	/// string and carries no comment.
	/// </summary>
	private static bool ContainsLineCommentMarker(string line) {
		bool insideString = false;
		for (int position = 0; position < line.Length; position++) {
			char current = line[position];
			if (insideString) {
				if (current == '\\') {
					position++;
				} else if (current == '"') {
					insideString = false;
				}
				continue;
			}
			if (current == '"') {
				insideString = true;
			} else if (current == '/' && position + 1 < line.Length && line[position + 1] == '/') {
				return true;
			}
		}
		return false;
	}

	#endregion

	#region Methods: Public

	[Test]
	[Description("The shipped project must gate its InternalsVisibleTo attributes on a property that only local builds define, because the platform does not strip them and every customer environment would otherwise compile this package with friend assemblies.")]
	public void BundledArchive_ShouldNotGrantFriendAccessOnTheCustomerBuild() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act
		// Pins the PAIRING — every friend-assembly attribute sits inside an ItemGroup conditioned on the
		// local-only property — rather than the absence of one hand-written Label. The label is cosmetic free
		// text in ANOTHER repository: renaming it, or swapping Condition/Label order, would have made the old
		// probe pass an archive with unconditioned visibility (and red-fail a correct one). Matching the
		// fully-qualified attribute form keeps the csproj's own explanatory comment, which says the word
		// "InternalsVisibleTo", from reading as a violation.
		string[] itemGroups = archive.Split("<ItemGroup");
		List<string> unconditionedGroups = [];
		foreach (string itemGroup in itemGroups) {
			if (!itemGroup.Contains(VisibilityAttributeMarker, StringComparison.Ordinal)) {
				continue;
			}
			int openingTagEnd = itemGroup.IndexOf('>');
			string openingTag = openingTagEnd < 0 ? itemGroup : itemGroup[..openingTagEnd];
			if (!openingTag.Contains(VisibilityConditionProperty, StringComparison.Ordinal)) {
				unconditionedGroups.Add(openingTag);
			}
		}

		// Assert
		archive.Should().Contain(VisibilityAttributeMarker,
			because: "the attributes must survive for LOCAL builds (the package's own tests reach internals), so "
				+ "the fix is a condition on a property defined outside the package directory — not deleting "
				+ "them. Losing them entirely breaks the package repository's test project, so this asserts the "
				+ "pairing exists before the next assertion checks that it holds");
		unconditionedGroups.Should().BeEmpty(
			because: "an UNCONDITIONED visibility group ships the friend assemblies into the assembly the "
				+ "TARGET compiles. Established on a stand rather than assumed: the platform rewrites the "
				+ "package csproj on install but does NOT drop these entries, and the DLL the stand produced "
				+ "contained both friend names. Creatio compiles configuration packages into separate UNSIGNED "
				+ "assemblies, where InternalsVisibleTo matches on simple name, and 'DynamicProxyGenAssembly2' "
				+ "has no dot — i.e. it is a usable Creatio package name");
	}

	[Test]
	[Description("The bundled archive's SHA-256 must equal the pinned value, so replacing the committed binary cannot pass review as an opaque byte-count change.")]
	public void BundledArchive_ShouldMatchThePinnedHash() {
		// Arrange
		using FileStream archive = File.OpenRead(BundledArchivePath);

		// Act
		string actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(archive));

		// Assert
		actual.Should().Be(ExpectedArchiveSha256,
			because: "the archive is hand-produced from another repository and ships executable source into "
				+ "customers' Creatio instances, so a change to it must be a deliberate, reviewable edit "
				+ "rather than a diff line reading 'Bin N -> M bytes'. If this failed because you replaced "
				+ "the archive on purpose, update ExpectedArchiveSha256 in the same commit and record where "
				+ "the new bytes came from");
	}

	[Test]
	[Description("Every text entry of the bundled archive must use LF line endings, because the SHA-256 pin is reproducible from the producing commit only when the entries are its blobs byte for byte - an export that let git convert to CRLF ships the same sources under a hash nobody can rebuild.")]
	public void BundledArchive_ShouldCarryNoCrlfInAnyTextEntry() {
		// Arrange
		IFileSystem fileSystem = new FileSystem(new System.IO.Abstractions.FileSystem());
		ICompressionUtilities compressionUtilities = new CompressionUtilities(fileSystem, new ZipFileWrapper());
		IReadOnlyList<string> entryNames = ReadBundledArchiveEntryNames();

		// Act
		// A text entry is one without a NUL byte; the two reference assemblies under Files/Libs carry NULs and are
		// compared as binaries by the SHA pin alone. Keyed on content, not on an extension list, so a new text file
		// type cannot slip past. descriptor.json is exempt: on a SCRIPT cut it is the one entry not taken from the commit
		// but written by set-pkg-version after the export (CRLF on Windows), and it is pinned separately by
		// ExpectedArchiveVersion and ExpectedDescriptorModifiedOnUtc.
		List<string> crlfEntries = [];
		List<string> unreadableEntries = [];
		foreach (string entryName in entryNames) {
			if (string.Equals(entryName, "descriptor.json", StringComparison.Ordinal)) {
				continue;
			}
			if (!compressionUtilities.TryReadFileFromGZip(BundledArchivePath, entryName, out byte[] content)) {
				unreadableEntries.Add(entryName);
				continue;
			}
			if (Array.IndexOf(content, (byte)0) >= 0) {
				continue;
			}
			for (int index = 1; index < content.Length; index++) {
				if (content[index] == (byte)10 && content[index - 1] == (byte)13) {
					crlfEntries.Add(entryName);
					break;
				}
			}
		}

		// Assert
		entryNames.Should().NotBeEmpty(because: "an empty listing would pass this check vacuously");
		unreadableEntries.Should().BeEmpty(because: "every entry was listed by the same reader, so an unread one would go unchecked");
		crlfEntries.Should().BeEmpty(
			because: "the producing commit's blobs are LF, so a CRLF entry means the export was made without "
				+ "core.autocrlf=false / core.eol=lf (bundled-packages.md step 3b) and the pinned SHA-256 cannot be "
				+ "rebuilt from ExpectedProducingCommit. Re-export the commit with both flags and re-pack; {0} of {1} "
				+ "entries are affected", crlfEntries.Count, entryNames.Count);
	}

	[Test]
	[Description("The bundled archive's sources must carry the CanManageProcessDesign authorization gate on the service handlers, since nothing else in clio can verify the privileged service it installs is gated.")]
	public void BundledArchive_ShouldCarryTheAuthorizationGateOnTheServiceHandlers() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act
		int callSites = CountUncommentedOccurrences(archive, $"_guard.{AuthorizationGateMethodName}()");

		// Assert
		archive.Should().Contain("\"CanManageProcessDesign\"",
			because: "the shipped service writes process schemas, and a Creatio process can carry a script "
				+ "task — i.e. server-side C#. The gate is the CanManageProcessDesign operation plus a "
				+ "General (non-portal) user, deliberately stricter than cliogate's CanManageSolution, which "
				+ "omits the connection-type check (see the backend-process-designer ADR, section "
				+ "'Security gate')");
		archive.Should().Contain(ConnectionTypeCheck,
			because: "the operation literal alone pins only HALF of what every clio surface promises — the help "
				+ "text, the command docs and the MCP contract all state a General (non-portal) user is "
				+ "required too, and that half is exactly what makes this gate stricter than CanManageSolution. "
				+ "A rebundle that lost the connection-type check would install, pass every other pin here, and "
				+ "let a portal user holding CanManageProcessDesign write a process carrying a script task");
		CountUncommentedOccurrences(archive, $"_guard.{CaseGateMethodName}()").Should().Be(5,
			because: "BuildCase, DescribeCase, ModifyCase, ModifyCaseAsNewVersion and SetActiveCaseVersion read and "
				+ "write cases and settings rows, each gated by the case gate in its own handler rather than by the "
				+ "design gate, so the design-gate count below cannot see them; without this pin an archive whose case "
				+ "handler lost its gate would pass every other check here");
		archive.Should().Contain("\"CanManageDcm\"",
			because: "the case gate's operation is the platform's own right for cases");
		CountUncommentedOccurrences(archive, "_guard.EnsureCanCompileConfiguration()").Should().Be(1,
			because: "CompileProcess reloads the runtime for every user, so its compile gate - a second gate the "
				+ "count below does not scan - must be on the one handler that compiles");
		callSites.Should().Be(ExpectedAuthorizationGateCallSites,
			because: "the gate sits BELOW the service boundary, in the domain handlers, so it is these call "
				+ "sites and not a per-[WebInvoke] attribute that authorize a request. Five handlers plus "
				+ "the one shared read boundary in ProcessDesigner.Execute cover all eight gated operations — "
				+ $"see {nameof(ExpectedAuthorizationGateCallSites)} for why that is six and not eight. An "
				+ "archive rebuilt from a pre-gate prototype installs fine and answers the install command's "
				+ "own probe BETTER than a gated one would, so this is the only place the property is checked");
	}

	[Test]
	[Description("The shipped service must expose exactly the expected number of operations, so a new ungated endpoint cannot arrive unnoticed behind the gate-count assertion.")]
	public void BundledArchive_ShouldExposeNoUnexpectedOperation() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act
		int operations = CountUncommentedOccurrences(archive, "[OperationContract]");

		// Assert
		operations.Should().Be(ExpectedOperationContractCount,
			because: "the gate assertion above counts CALL SITES, which is structurally blind to the case that "
				+ "matters most here: an operation added WITHOUT a gate raises the operation count while leaving "
				+ "the gate count untouched, so every other pin in this fixture passes and clio ships a "
				+ "privileged Creatio service with an unauthorized endpoint. Pinning the total is what makes "
				+ "that arrival fail a test. If this number is legitimately higher, raise it together with "
				+ $"UngatedOperations in the same commit — currently exempt: {string.Join(", ", UngatedOperations)}");
		foreach (string ungated in UngatedOperations) {
			archive.Should().Contain($"{ungated}()",
				because: $"'{ungated}' is allowlisted as ungated, so it must actually BE in the shipped sources — "
					+ "an allowlist naming an operation that no longer exists silently widens what the count "
					+ "above tolerates");
		}
	}

	[TestCase("\t\t[OperationContract]\n", 1, TestName = "{m}(live line)")]
	[TestCase("\t\t// [OperationContract]\n", 0, TestName = "{m}(commented line)")]
	[TestCase("\t\tDoWork(); // [OperationContract]\n", 0, TestName = "{m}(trailing comment)")]
	[TestCase("\t\t// a note\n\t\t[OperationContract]\n", 1,
		TestName = "{m}(comment on the previous line)")]
	[TestCase("\t\tconst string Url = \"http://host/x\"; [OperationContract]\n", 1,
		TestName = "{m}(double slash inside a string)")]
	[TestCase("\t\tconst string Text = \"a \\\"//\\\" b\"; [OperationContract]\n", 1,
		TestName = "{m}(double slash inside a string with escaped quotes)")]
	[TestCase("\t\tconst string Url = \"http://host/x\"; // [OperationContract]\n", 0,
		TestName = "{m}(comment after a closed string)")]
	[Description("The helper both security-count guards stand on counts only occurrences that are CODE. Its failure modes are asymmetric, and both are pinned: counting a COMMENTED occurrence lets a commented-out gate call stand in for a live one, and NOT counting a live one - which the line scan did whenever a '//' sat inside a string earlier on the line, a URL being the obvious case - lets an extra [OperationContract] past the operation-count guard, the unsafe direction for a count that exists to catch an endpoint arriving.")]
	public void CountUncommentedOccurrences_ShouldCountOnlyCode_WhenScanningALine(string text, int expected) {
		// Arrange
		const string value = "[OperationContract]";

		// Act
		int count = CountUncommentedOccurrences(text, value);

		// Assert
		count.Should().Be(expected,
			because: "an occurrence counts exactly when no '//' OUTSIDE a double-quoted string precedes it on its "
				+ "own line - a '//' inside a string is not a comment, and a comment on another line does not "
				+ "reach this one");
	}

	[Test]
	[Description("The bundled process-builder archive must be present in the build output, at the path the install command resolves.")]
	public void BundledArchive_ShouldExistInBuildOutput_AtThePathTheInstallCommandResolves() {
		// Arrange & Act
		bool exists = File.Exists(BundledArchivePath);

		// Assert
		exists.Should().BeTrue(
			because: $"install-process-builder resolves the archive as "
				+ $"<ExecutingDirectory>/{BundledPackages.ProcessBuilderPackageName}/"
				+ $"{BundledPackages.ProcessBuilderArchiveFileName}; if the committed file goes missing, "
				+ $"nothing fails until a user runs the command against a real environment. Looked in "
				+ $"'{BundledArchivePath}'. NOTE the limit of this check: it reads the BUILD OUTPUT, so it "
				+ $"cannot see a packaging regression. The csproj entry carries Pack=\"false\" and a separate "
				+ "CopyToOutputDirectory=Always plus PackAsTool is what puts the file under tools/<tfm>/any/ in the nupkg - there is no None/Pack pair, and the csproj's Pack=\"false\" exists to SUPPRESS extra copies rather than to place any. Break the copy and every install answers 'this clio installation does not carry the package archive' with this test still green, because it reads the build output and not the package");
	}

	[Test]
	[Description("The descriptor inside the bundled archive must match the identity clio advertises, so the [RequiresPackage] gate cannot look for a package the archive does not install.")]
	public void BundledArchive_ShouldCarryADescriptorMatchingBundledPackages() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		archive.Should().Contain($"\"Name\": \"{BundledPackages.ProcessBuilderPackageName}\"",
			because: "clio gates the process-designer commands on this exact name and the install command "
				+ "ships this exact archive; a mismatch installs successfully and then reports the package "
				+ "missing forever, because nothing in clio compares the two");
		archive.Should().Contain($"\"UId\": \"{ExpectedPackageUId}\"",
			because: "Creatio identifies a package by UId, so a changed UId would install a SECOND package "
				+ "instead of upgrading this one");
		archive.Should().Contain($"\"ModifiedOnUtc\": \"{ExpectedDescriptorModifiedOnUtc}\"",
			because: "this is the value that makes a version bump take effect at all - Creatio rewrites the "
				+ "SysPackage row only when this field changes, never because PackageVersion did. So a rebundle "
				+ "that moved the version but not the date installs cleanly and leaves the environment recording "
				+ "the OLD version, which is what the convergence rule then compares. Pinning it means such a "
				+ "rebundle fails here rather than on a customer's environment");
		// Pinned as a VALUE, not against a production constant - there is no longer one to compare with, and
		// that is the point of the current design. What this buys is the reviewability the SHA pin buys for
		// the bytes: a rebundle edits this line, so the version movement appears in the diff as readable text
		// instead of only as a changed hash. It cannot catch a DELIBERATELY frozen version (the rebundle
		// script's must-increase guard is what does that) - it makes the freeze visible to a reviewer.
		//
		// Read through the catalog rather than by scanning the archive text: `"PackageVersion"` also appears
		// on every entry of the descriptor's DependsOn array, so a textual match would silently start
		// comparing a dependency's version the day this package gains one.
		ReadBundledVersionThroughTheCatalog().ToString().Should().Be(ExpectedArchiveVersion,
			because: "the version in the shipped descriptor is what clio info reports and what the convergence "
				+ "rule compares against every environment; pinning it here is what puts a version change on a "
				+ "reviewable line rather than leaving it invisible inside the archive's byte count");
		ExpectedArchiveVersion.Should().MatchRegex("^[0-9]+(\\.[0-9]+){3}$",
			because: "four parts and nothing else. Shorter yields Revision = -1 through System.Version and would "
				+ "compare below any four-part requirement, making a gate unsatisfiable by a successful install. "
				+ "A pre-release SUFFIX is excluded by the same pattern, and that is now load-bearing rather "
				+ "than tidiness: InstallProcessBuilderCommand compares four-part numbers alone, which is sound "
				+ "only while no suffix can reach the shipped side — one that did would make a rollback "
				+ "undetectable, so the command refuses such a distribution outright and this line is what stops "
				+ "one being committed in the first place");
		archive.Should().Contain($"\"ModifiedOnUtc\": \"{ExpectedSchemaDescriptorModifiedOnUtc}\"",
			because: "set-pkg-version stamps the PACKAGE descriptor only, so the schema descriptor's timestamp "
				+ "is hand-maintained — and it is the one field here that has actually shipped wrong, carrying "
				+ "local time in a UTC-labelled field for a day. Pinning it turns the runbook's manual step 2b "
				+ "into a failing test");
		ExpectedSchemaDescriptorModifiedOnUtc.Should().EndWith("000)/",
			because: "the same provenance oracle applies to the schema descriptor: ConvertToModifiedOnUtc "
				+ "truncates to whole seconds, so a value with milliseconds was written by something other than "
				+ "clio — which is exactly how the +03:00 shift got in");
		ExpectedDescriptorModifiedOnUtc.Should().EndWith("000)/",
			because: "it is the one provenance oracle available here. PackageDescriptor.ConvertToModifiedOnUtc "
				+ "truncates to whole seconds, so milliseconds in the stamp prove the descriptor was written by "
				+ "something other than the supported command — this archive shipped for a while with a stamp "
				+ "ending in 431, i.e. hand-edited, while every doc told the next person to use "
				+ "'clio set-pkg-version'. A comment saying so would not have caught the next one");
	}

	[Test]
	[Description("The production catalog must read the shipped archive with its real container format and byte-order mark, because every unit test of it substitutes the reader and would stay green if the real walk were broken.")]
	public void BundledPackageCatalog_ShouldReadTheVersionOutOfTheRealArchive() {
		// Arrange & Act
		PackageVersion version = ReadBundledVersionThroughTheCatalog();

		// Assert
		version.ToString().Should().Be(ExpectedArchiveVersion,
			because: "the production reader must return the version actually written in the shipped "
				+ "descriptor - every unit test of the catalog substitutes the container walk, so this is the "
				+ "only place the real format, the real byte-order mark and the real entry ordering are "
				+ "exercised together");
	}

	[Test]
	[Description("create-business-process reads the 'outcome' of a failed build to say whether anything was applied. "
		+ "The bundled builder must send that member and spell the two words clio takes as proof the way clio does: an "
		+ "archive without either would turn every clean refusal into 'side-effect: unknown' with no other test failing.")]
	public void BundledArchive_ShouldSendTheBuildOutcomeClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act
		bool sendsOutcome = DeclaresMemberOn(archive, "BuildProcessResponse", "outcome");
		string[] refused = StringLiteralsOf(archive, "const string Refused =");
		string[] rolledBack = StringLiteralsOf(archive, "const string FailedRolledBack =");

		// Assert
		sendsOutcome.Should().BeTrue(because: "clio takes nothing else in the answer as proof, the message included");
		refused.Should().Equal([DynamicCaseOutcomes.Refused],
			because: "clio compares the word exactly, so another spelling proves nothing");
		rolledBack.Should().Equal([DynamicCaseOutcomes.FailedRolledBack],
			because: "clio compares the word exactly, so another spelling proves nothing");
	}

	[Test]
	[Description("clio refuses a custom-signal start before sending with the bundled builder's own lists: the sentence that names what is not buildable, and the keys that name a custom signal in a 'signal' block. A rebundle that moves either one without clio would answer the same request two ways.")]
	public void BundledArchive_ShouldShareTheCustomSignalListsWithClio() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act
		string notBuildable = string.Concat(StringLiteralsOf(archive, "const string NotBuildableKinds ="));
		string[] customSignalKeys = StringLiteralsOf(archive, "HashSet<string> CustomSignalNameKeys =");

		// Assert
		notBuildable.Should().Be(Clio.Command.ProcessModel.ProcessBlockKeyCheck.NotBuildableKinds,
			because: "clio's refusal repeats the builder's sentence word for word");
		customSignalKeys.Should().BeEquivalentTo(Clio.Command.ProcessModel.ProcessBlockKeyCheck.CustomSignalStartKeys,
			because: "clio answers the same keys the builder does, so a request is refused the same way on either side");
	}

	// The string literals of the declaration that starts at the one uncommented occurrence of declaration, up to its ';'.
	private static string[] StringLiteralsOf(string text, string declaration) {
		int start = text.IndexOf(declaration, StringComparison.Ordinal);
		start.Should().BeGreaterThan(-1, because: $"the bundled builder declares '{declaration}'");
		text.IndexOf(declaration, start + 1, StringComparison.Ordinal).Should().Be(-1,
			because: "a second declaration would leave it unclear which one the builder answers with");
		int end = text.IndexOf(';', start);
		return System.Text.RegularExpressions.Regex.Matches(text[start..end], "\"((?:[^\"\\\\]|\\\\.)*)\"")
			.Select(match => match.Groups[1].Value)
			.ToArray();
	}

	[Test]
	[Description("An archive that meets the create-dynamic-case floor must carry the BuildCase operation: a version number alone let a higher cut without the operation pass every gate, and the install remedy would then reinstall the same package.")]
	public void BundledArchive_ShouldCarryBuildCase_WhenItMeetsTheCaseFloor() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();
		PackageVersion floor = PackageVersion.ParseVersion(Clio.Command.CreateDynamicCaseOptions.MinimumProcessBuilderVersion);
		string archive = ReadBundledArchiveAsText();

		// Act
		bool carriesBuildCase = archive.Contains("BuildCaseResponse BuildCase(", StringComparison.Ordinal);

		// Assert
		if (bundledVersion >= floor) {
			carriesBuildCase.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the create-dynamic-case floor {floor}, so it must expose "
					+ "the operation the tool calls");
		} else {
			carriesBuildCase.Should().BeFalse(
				because: $"the bundled {bundledVersion} is below the floor {floor}; an archive below it that already "
					+ "carries BuildCase means the floor is higher than it needs to be");
		}
	}

	[Test]
	[Description("An archive that meets the create-dynamic-case floor must accept the case filter: the floor moved to the first cut with filters, and a cut with BuildCase but without them would refuse filter and deactivate-unfiltered as unknown keys.")]
	public void BundledArchive_ShouldAcceptTheCaseFilter_WhenItMeetsTheCaseFloor() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();
		PackageVersion floor = PackageVersion.ParseVersion(Clio.Command.CreateDynamicCaseOptions.MinimumProcessBuilderVersion);
		string archive = ReadBundledArchiveAsText();

		// Act
		bool carriesDeactivateUnfiltered = archive.Contains("[DataMember(Name = \"deactivateUnfiltered\")]",
			StringComparison.Ordinal);

		// Assert
		if (bundledVersion >= floor) {
			carriesDeactivateUnfiltered.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the create-dynamic-case floor {floor}, which is the first "
					+ "cut whose BuildCase request takes the filter and deactivateUnfiltered");
		}
	}

	[Test]
	[Description("An archive that meets the describe-dynamic-case / modify-dynamic-case floor must carry the DescribeCase and ModifyCase operations, and one below it must not: a version number alone lets a cut from another branch pass every gate without the operations, and the install remedy would then reinstall the same package.")]
	public void BundledArchive_ShouldCarryTheCaseChangeOperations_WhenItMeetsTheirFloor() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();
		PackageVersion floor = PackageVersion.ParseVersion(Clio.Command.DynamicCaseChangeRequirement.MinimumProcessBuilderVersion);
		string archive = ReadBundledArchiveAsText();

		// Act
		bool carriesDescribeCase = archive.Contains("DescribeCaseResponse DescribeCase(", StringComparison.Ordinal);
		bool carriesModifyCase = archive.Contains("ModifyCaseResponse ModifyCase(", StringComparison.Ordinal);

		// Assert
		if (bundledVersion >= floor) {
			carriesDescribeCase.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case-change floor {floor}, so it must expose the "
					+ "operation describe-dynamic-case calls");
			carriesModifyCase.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case-change floor {floor}, so it must expose the "
					+ "operation modify-dynamic-case calls");
		} else {
			(carriesDescribeCase || carriesModifyCase).Should().BeFalse(
				because: $"the bundled {bundledVersion} is below the floor {floor}; an archive below it that already "
					+ "carries the operations means the floor is higher than it needs to be");
		}
	}

	[Test]
	[Description("An archive that meets the case-change floor must read the three confirmations, report records, take a stage's steps and transitionType, take a step copied from describe, take a sub-process step's inputs, refuse an all-records access-rights step without the user's yes, and carry the steps' dev-testing fixes (a described step that outlives its removed earlier step, every blocking step in one stage-is-condition-target, the note on a role from the record's column): a cut at or above the floor from a base without them (another branch's re-cut) would pass every pin while describe lost records and modify refused them as unknown keys.")]
	public void BundledArchive_ShouldAcceptTheCaseChangeConfirmations_WhenItMeetsTheirFloor() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();
		PackageVersion floor = PackageVersion.ParseVersion(Clio.Command.DynamicCaseChangeRequirement.MinimumProcessBuilderVersion);
		string archive = ReadBundledArchiveAsText();

		// Act
		bool readsStageRecords = archive.Contains("[DataMember(Name = \"confirmStageRecords\")]", StringComparison.Ordinal);
		bool readsValueRename = archive.Contains("[DataMember(Name = \"confirmValueRename\")]", StringComparison.Ordinal);
		bool reportsRecords = archive.Contains("[DataMember(Name = \"records\"", StringComparison.Ordinal);
		bool takesSteps = archive.Contains("[DataMember(Name = \"steps\")]", StringComparison.Ordinal);
		bool takesTransitionType = archive.Contains("[DataMember(Name = \"transitionType\")]", StringComparison.Ordinal);
		bool takesDescribedStep = archive.Contains("typeof(CaseStepRequest), typeof(CaseStepInfo)", StringComparison.Ordinal);
		bool readsAllRecords = archive.Contains("[DataMember(Name = \"confirmAllRecords\")]", StringComparison.Ordinal);
		bool takesStepInputs = archive.Contains("class CaseStepInputRequest", StringComparison.Ordinal);
		bool refusesAllRecordsWithoutYes = archive.Contains("\"step-acts-on-all-records\"", StringComparison.Ordinal);
		bool startsDescribedStepWithStage = archive.Contains("public bool SourceRemoved { get; set; }", StringComparison.Ordinal);
		bool namesEveryBlockingStep = archive.Contains("steps have conditions that move records to a stage this change removes",
			StringComparison.Ordinal);
		bool notesRoleColumn = archive.Contains("goes to the role in the record's column", StringComparison.Ordinal);
		bool gatesCategoryHint = archive.Contains("public bool CarriesStoredConditions { get; set; }", StringComparison.Ordinal);
		bool quietsOnlyCaseKeys = archive.Contains("public static bool IsQuietKey(Type readBack, Type writeContract, string key)",
			StringComparison.Ordinal);
		bool takesLoneMacroOpening = archive.Contains("public static CaseRefusal RefuseTextFormula(", StringComparison.Ordinal)
			&& archive.Contains("StepBlocks.RefuseTextFormula(request.Hint, context, \"hint\")", StringComparison.Ordinal);

		// Assert
		if (bundledVersion >= floor) {
			readsStageRecords.Should().BeTrue(because: $"the bundled {bundledVersion} meets the floor {floor}");
			readsValueRename.Should().BeTrue(because: $"the bundled {bundledVersion} meets the floor {floor}");
			reportsRecords.Should().BeTrue(because: $"the bundled {bundledVersion} meets the floor {floor}");
			takesSteps.Should().BeTrue(because: $"the bundled {bundledVersion} meets the floor {floor}, raised for steps");
			takesTransitionType.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for a stage's transitionType");
			takesDescribedStep.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for a step sent back as described");
			readsAllRecords.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for confirm-all-records, which "
					+ "modify-dynamic-case sends as confirmAllRecords and an older contract refuses as an unknown key");
			takesStepInputs.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for the other step types, and a "
					+ "sub-process step's inputs are read into CaseStepInputRequest");
			refusesAllRecordsWithoutYes.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for the access-rights step, whose "
					+ "change on every record without the user's yes is refused as step-acts-on-all-records");
			startsDescribedStepWithStage.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for a step sent back as describe "
					+ "returns it that outlives the step it waited for and starts with the stage");
			namesEveryBlockingStep.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for one stage-is-condition-target "
					+ "that names every step whose condition leads to the removed stage");
			notesRoleColumn.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for the dev-testing fixes of the "
					+ "step types, among them the note on a role taken from a column of the case's record");
			gatesCategoryHint.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised for the gaps the review of the "
					+ "dev-testing cut found, among them the category hint only for conditions carried over from describe");
			quietsOnlyCaseKeys.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised so that only what DescribeCase "
					+ "reports at that place of a step is ignored quietly and a process read-back key in a step is named again");
			takesLoneMacroOpening.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the floor {floor}, raised so that a subject or purpose with a "
					+ "lone '[#' is taken as text, as the process applier takes it");
		}
	}

	[Test]
	[Description("An archive that meets the case floor must carry the two case version operations and the members describe and modify answer with: a cut at or above the floor from a base without them (another branch's re-cut) would pass every pin while the new tools met a 404 and describe answered without versions.")]
	public void BundledArchive_ShouldCarryTheCaseVersionOperations_WhenItMeetsTheirFloor() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();
		PackageVersion floor = PackageVersion.ParseVersion(Clio.Command.DynamicCaseChangeRequirement.MinimumProcessBuilderVersion);
		string archive = ReadBundledArchiveAsText();

		// Act
		// The two operations and the versions member are probed with their declaring signature, because a bare wire
		// name ("versions", "linkRow") could come from any contract. The package-position probes are bare DataMember
		// names and an error-code literal: each names the package-position feature and nothing else, so a match cannot
		// come from another capability, and a rename on the server side fails them like a missing capability.
		bool carriesNewVersion = archive.Contains(
			"ModifyCaseAsNewVersionResponse ModifyCaseAsNewVersion(ModifyCaseAsNewVersionRequest", StringComparison.Ordinal);
		bool carriesActivation = archive.Contains(
			"SetActiveCaseVersionResponse SetActiveCaseVersion(SetActiveCaseVersionRequest", StringComparison.Ordinal);
		bool describesVersions = archive.Contains("public List<CaseVersionMemberInfo> Versions", StringComparison.Ordinal);
		bool reportsPackagePosition = archive.Contains("[DataMember(Name = \"decidedByPackagePosition\")]",
			StringComparison.Ordinal);
		bool readsPackagePositionYes = archive.Contains("[DataMember(Name = \"confirmPackagePosition\")]",
			StringComparison.Ordinal);
		bool refusesWithoutTheYes = archive.Contains("\"package-position-confirmation-required\"", StringComparison.Ordinal);

		// Assert
		if (bundledVersion >= floor) {
			carriesNewVersion.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case floor {floor}, so it must expose the operation "
					+ "modify-dynamic-case-as-new-version calls");
			carriesActivation.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case floor {floor}, so it must expose the operation "
					+ "set-active-dynamic-case-version calls");
			describesVersions.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case floor {floor}, so DescribeCase must list a case's "
					+ "versions; without them an agent reads a family as a single case");
			reportsPackagePosition.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case floor {floor}, so the activation must report "
					+ "the members package position decides");
			readsPackagePositionYes.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case floor {floor}, so it must accept the "
					+ "confirm-package-position yes clio sends; a package without the key refuses it as unknown");
			refusesWithoutTheYes.Should().BeTrue(
				because: $"the bundled {bundledVersion} meets the case floor {floor}, so an outranked switch must be "
					+ "refused until the user's yes; without the gate new records silently keep a member nobody chose");
		} else {
			(carriesNewVersion || carriesActivation).Should().BeFalse(
				because: $"the bundled {bundledVersion} is below the floor {floor}; an archive below it that already "
					+ "carries the version operations means the floor is higher than it needs to be");
		}
	}

	[Test]
	[Description("A version floor proves nothing once two branches cut numbers: another branch cut 1.6.6.245-1.6.6.249 without the object mode of ModifyCase, and a burned cut carried it under other wire keys. So when the bundled archive meets the column change's floor, the bytes must carry the object mode itself: the four request keys clio sends and the two answer members it reads, on ModifyCaseRequest and ModifyCaseResponse, the deactivation contract, the column changer and the handler's call into it.")]
	public void BundledArchive_ShouldCarryTheColumnChange_WhenItMeetsItsFloor() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();
		PackageVersion floor = PackageVersion.ParseVersion(
			DynamicCaseChangeRequirement.ColumnChangeMinimumProcessBuilderVersion);
		string archive = ReadBundledArchiveAsText();

		// Act
		bool meetsTheFloor = bundledVersion >= floor;

		// Assert
		meetsTheFloor.Should().BeTrue(
			because: "clio must never demand a version it does not carry, and the floor is what the gate enforces");
		// Each probe was run both ways: absent from ENG-106719's 1.6.6.249 archive, present in 1.6.6.253. The key
		// probes also fail this branch's burned 1.6.6.249 (e5271722), which shipped the object mode under
		// stageColumn / filterColumn: that cut passes every type probe, and the package refuses clio's keys as
		// unknown-keys - exactly what the floor exists to prevent.
		foreach (string key in new[] { "packageName", "stageColumnName", "filterColumnName", "deactivateCases" }) {
			DeclaresMemberOn(archive, "ModifyCaseRequest", key).Should().BeTrue(
				because: $"clio sends {key} in a column change, and a package whose ModifyCaseRequest does not declare "
					+ "it refuses the call as unknown-keys");
		}
		foreach (string member in new[] { "deactivatedCases", "otherRows" }) {
			DeclaresMemberOn(archive, "ModifyCaseResponse", member).Should().BeTrue(
				because: $"clio reads {member} from the column change's answer");
		}
		CountUncommentedOccurrences(archive, "class CaseDeactivationInfo").Should().Be(1,
			because: "the deactivatedCases contract is a named type only the object mode ships");
		CountUncommentedOccurrences(archive, "class CaseColumnChanger ").Should().Be(1,
			because: "the column changer is the object mode's implementation");
		// The receiver is left out on purpose: 1.6.6.250 and 1.6.6.251 called the static CaseColumnChanger.CheckShape,
		// 1.6.6.252 and later an injected field, and a rename of either is not a contract change.
		CountUncommentedOccurrences(archive, ".CheckShape(request)").Should().Be(1,
			because: "ModifyCase must route a column change into the changer, or the type ships unused");
	}

	[Test]
	[Description("The version number alone does not say what an archive can do, because every branch cuts numbers of its own. So when the bundled archive meets the floor of the user task search and signature, its bytes must carry both: the request keys clio sends and the answer members clio reads.")]
	public void BundledArchive_ShouldCarryTheUserTaskLookup_WhenItMeetsItsFloor() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();
		PackageVersion floor = PackageVersion.ParseVersion(UserTaskLookupRequirement.MinimumProcessBuilderVersion);
		string archive = ReadBundledArchiveAsText();

		// Act
		bool meetsTheFloor = bundledVersion >= floor;

		// Assert
		meetsTheFloor.Should().BeTrue(
			because: "clio must never demand a version it does not carry");
		DeclaresMemberOn(archive, "ListUserTasksRequest", "search").Should().BeTrue(
			because: "a package without this member ignores the search and answers with the whole palette");
		foreach (string member in new[] { "packageName", "onPalette" }) {
			DeclaresMemberOn(archive, "UserTaskInfo", member).Should().BeTrue(
				because: $"clio shows {member} of every task a search finds");
		}
		DeclaresMemberOn(archive, "GetUserTaskSignatureRequest", "userTaskName").Should().BeTrue(
			because: "clio names the task with this key");
		foreach (string member in new[] { "packageName", "useInstead", "cannotBuildReason", "classLoaded", "deprecated", "onPalette", "parameters" }) {
			DeclaresMemberOn(archive, "GetUserTaskSignatureResponse", member).Should().BeTrue(
				because: $"clio reads {member} from the signature");
		}
		foreach (string member in new[] { "name", "type", "direction", "isRequired", "isResult", "referenceSchema", "itemProperties" }) {
			DeclaresMemberOn(archive, "UserTaskSignatureParameter", member).Should().BeTrue(
				because: $"clio reads {member} of every parameter");
		}
		string[] elementTypes = [.. System.Text.RegularExpressions.Regex
			.Matches(archive, @"\[UserTasks\.\w+\] = ""(?<type>\w+)""", System.Text.RegularExpressions.RegexOptions.None,
				TimeSpan.FromSeconds(10))
			.Select(match => match.Groups["type"].Value).Append("webService").Distinct()];
		elementTypes.Should().BeEquivalentTo(UserTaskGuides.ByElementType.Keys,
			because: "clio names a guide for every element type the package can send in useInstead, and only for those");
	}

	[Test]
	[Description("Every literal version declared in a [RequiresPackage] against the bundled package must be satisfiable by the archive clio itself ships, or clio demands of an environment something it cannot supply and its own remediation cannot help.")]
	public void BundledArchive_ShouldCarryAtLeastEveryDeclaredRequirement() {
		// Arrange
		PackageVersion bundledVersion = ReadBundledVersionThroughTheCatalog();

		// Act
		// Mirrors RequiredPackageChecker.CollectTriggeredRequirements exactly — class-level with
		// inherit: true, AND every property. Anything less is worse than no guard: a property-level
		// [RequiresPackage(…, "9.9.9.9")] on a bool option is a SUPPORTED declaration form that the checker
		// enforces at runtime, so a class-only scan would stay green while shipping a gate no install can
		// satisfy. RequiresPackageAttribute.IsDefinedOn walks both levels for the same reason.
		List<Type> declaringTypes = [];
		List<RequiresPackageAttribute> declared = [];
		foreach (Type type in typeof(BundledPackages).Assembly.GetTypes()) {
			List<RequiresPackageAttribute> onType = [.. GetProcessBuilderRequirements(type)];
			if (onType.Count == 0) {
				continue;
			}
			declaringTypes.Add(type);
			declared.AddRange(onType);
		}
		List<RequiresPackageAttribute> versioned =
			declared.FindAll(r => !string.IsNullOrEmpty(r.Version));

		// Assert
		// The scan has to be falsifiable before its verdict means anything. Most ways it could break — wrong
		// assembly, wrong attribute type, the inherit flag — yield an EMPTY list and a green test, which is
		// indistinguishable from "no gates declared". A floor could not tell those apart once it carried
		// slack: it was written as 5, this branch took the declarations to 7, and the two it then tolerated
		// losing were exactly the versioned literals that make the loop below enforce anything. The declaring
		// SET has no slack to consume and names the type that drifted. The first real
		// property-level literal is modify-dynamic-case's column-change floor on
		// ModifyDynamicCaseOptions.IsColumnChange (ENG-106401), and ListUserTasksOptions.IsSearch is the second, each on a type that already carries a class-level gate,
		// so the declaring set does not see it; the literal count below does, and
		// GetProcessBuilderRequirements_ShouldSeeAPropertyLevelDeclaration falsifies that arm on a fixture-local type.
		declaringTypes.Should().BeEquivalentTo(ProcessBuilderGatedTypes,
			because: $"every gate must be visible to this scan and no other type may carry one. Add or remove "
				+ $"a gate and {nameof(ProcessBuilderGatedTypes)} moves in the same commit, so a lost "
				+ "declaration cannot pass as slack and a new one cannot arrive unreviewed");
		// The loop EXECUTES today: thirteen declarations carry a version literal (the four dynamic-case change and
		// version tools share one floor, DynamicCaseChangeRequirement, and modify-dynamic-case's column change adds
		// its own property-level one; get-user-task-signature and the search of list-user-tasks share
		// UserTaskLookupRequirement), and they do NOT all agree with
		// each other — create, modify and modify-as-new-version on one process floor (1.6.6.30 at ENG-92711, risen since; create and modify had
		// diverged before, when modify's page-change reconciliation promise needed a newer archive than create's;
		// the new-version route followed because it shares the operations vocabulary and runs no read-back),
		// set-active-version at the 1.6.1.0 its operation first ships in, and the process compile at the
		// 1.6.6.33 its CompileProcess operation first ships working in. That spread is the reason the assertion counts literals
		// rather than pinning a value: no single number describes the set. It was vacuous when written,
		// deliberately — the invariant had to be in place before the first literal appeared, because the
		// commit that adds one is exactly when it must already work. It replaces the old pin (descriptor
		// version == a constant), which needed hand-synchronising on every rebundle and asserted a
		// coincidence, not a rule.
		versioned.Should().HaveCount(13,
			because: "the version loop is the only automated coupling stopping an archive below the floor the "
				+ "version tools demand from shipping, so a literal silently becoming presence-only must "
				+ "redden here rather than leave the loop iterating over fewer gates than exist");
		foreach (string declaredVersion in versioned.ConvertAll(r => r.Version)) {
			PackageVersion.TryParseVersion(declaredVersion, out PackageVersion required).Should().BeTrue(
				because: $"RequiredPackageChecker parses '{declaredVersion}' through System.Version, so an "
					+ "unparseable literal makes every gated command throw instead of gating");
			required.Version.Revision.Should().BeGreaterThanOrEqualTo(0,
				because: $"'{declaredVersion}' must carry all four parts to match the archive descriptor: a "
					+ "three-part literal yields Revision = -1 and compares below any four-part installed "
					+ "version, making the gate unsatisfiable by a successful install");
			// The operator, not a FluentAssertions comparison: PackageVersion implements the non-generic
			// IComparable only, and this is the exact comparison the convergence rule and the gate perform.
			(bundledVersion >= required).Should().BeTrue(
				because: $"a command requires {declaredVersion} but this clio ships {bundledVersion}, so the "
					+ "gate would refuse an environment and then hand it an installer that cannot satisfy the "
					+ "refusal - clio must never demand what it does not carry");
		}
	}

	/// <summary>
	/// Reads a repository file by walking up from the test assembly to the directory that holds the solution.
	/// The fixture already resolves the bundled archive from the build output; a repository DOC is not copied
	/// there, so it is read from the checkout instead. Fails loudly rather than skipping: a pin that silently
	/// stops reading its surface is the failure this test exists to prevent.
	/// </summary>
	private static string ReadRepositoryText(string relativePath) {
		var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
		while (directory != null && !File.Exists(Path.Combine(directory.FullName, relativePath))) {
			directory = directory.Parent;
		}
		directory.Should().NotBeNull(
			because: $"'{relativePath}' must be reachable from the test directory - without it this pin would "
				+ "silently stop covering that surface, which is exactly how it drifted in the first place");
		return File.ReadAllText(Path.Combine(directory.FullName, relativePath));
	}

	[Test]
	[Description("The bundled archive must contain the compile-marker Source Code schema, without which the target environment never compiles the package.")]
	public void BundledArchive_ShouldContainTheCompileMarkerSchema() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		archive.Should().Contain($"\"Name\": \"{CompileMarkerSchemaName}\"",
			because: "the package ships as source only, so this schema is what puts it into the target's "
				+ "configuration build; without it the package installs, never compiles, produces no "
				+ "assembly, and every ProcessDesignService call fails while the gate still reports the "
				+ "package as present");
		archive.Should().Contain("\"ManagerName\": \"SourceCodeSchemaManager\"",
			because: "only a Source Code schema drags the package into the configuration build; an entity "
				+ "or client schema would not");
	}

	[Test]
	[Description("The bundled archive must carry NO compiled assembly of its own, because a shipped DLL survives a failed target-side compile and then serves stale code that the install command's own outcome check would accept as success.")]
	public void BundledArchive_ShouldNotCarryACompiledAssembly() {
		// Arrange
		// Entry NAMES, not a text scan of the decompressed bytes. Paths are stored UTF-16LE, so an ASCII probe
		// over the container can never match one: measured, `SafeText.cs` is a real entry and a text scan finds
		// it zero times. The previous phrasing of this test fired only incidentally — a leaked assembly happens
		// to carry its own module name in its #Strings heap — and the .pdb half could not fire at all, because
		// a portable PDB does not embed its filename. Both now read the actual inventory.
		IReadOnlyList<string> entries = ReadBundledArchiveEntryNames();

		// Act & Assert
		// Case-INSENSITIVE on purpose: the platform resolves '<packageName>.dll' case-insensitively on Windows
		// hosts, so an ordinal ban would miss 'crtprocessbuilder.dll' on the one host family where the mistake
		// still loads and serves stale code.
		entries.Should().NotContain(
			entry => entry.EndsWith($"{BundledPackages.ProcessBuilderPackageName}.dll",
				StringComparison.OrdinalIgnoreCase),
			because: "a shipped assembly turns a FAILED target-side compile into a silent one. Installing "
				+ "materialises Files/Bin into the deployed package folder (that is how cliogate's prebuilt "
				+ "assembly gets loaded at all), and the server's regenerated csproj outputs to that same path "
				+ "— so a successful build overwrites ours and it was merely dead weight, measured at +13 s. A "
				+ "failed build overwrites nothing: our DLL stays, the platform resolves the package assembly "
				+ "by name as '<packageName>.dll', and Ping answers from it — so the outcome check passes for an "
				+ "environment that never compiled the shipped sources. That check already cannot tell WHICH "
				+ "build answered; shipping an assembly would hand it a stale one to answer from, and would do "
				+ "so on a FIRST install, which is the one case the check does decide today. Note this cannot be a blanket '.dll' ban: the csproj legitimately names ~60 "
				+ "Terrasoft.* and third-party assemblies in HintPath references, so only the package's OWN "
				+ "assembly name is forbidden");
		entries.Should().NotContain(
			entry => entry.EndsWith($"{BundledPackages.ProcessBuilderPackageName}.pdb",
				StringComparison.OrdinalIgnoreCase),
			because: "symbols travel with a leaked build output and are the same accident by a different name. "
				+ "BOTH runbooks pass --skip-pdb, and both also delete Files/Bin, which is what actually removes "
				+ "the pdb along with the assembly - so this assertion checks the OUTCOME rather than either "
				+ "step. The earlier version of this sentence claimed neither runbook passed the flag, which was "
				+ "false for the script and would have told the next reader not to look for it while the manual "
				+ "path silently produced different bytes for the same archive");
		entries.Should().NotContain(
			entry => entry.StartsWith("Files/Bin/", StringComparison.OrdinalIgnoreCase),
			because: "Files/Bin is the csproj's unconditional OutputPath and clioignore does not filter it, so "
				+ "the accident this test guards is 'the build output directory was not deleted' - banning the "
				+ "directory catches it whatever the leaked files happen to be called");
	}

	[Test]
	[Description("The archive must carry exactly the two Files/Libs compile references and nothing else with a .dll extension, because a rebundle that dropped them passes every other pin here and then fails the target's configuration build.")]
	public void BundledArchive_ShouldCarryExactlyTheTwoCompileReferences() {
		// Arrange
		// This inventory check existed only in rebundle-process-builder.ps1 step 5 until now, i.e. it protected
		// only the operator who ran the script. It could not be written as a test before, because it is phrased
		// entirely against entry PATHS and no text probe can see one.
		IReadOnlyList<string> entries = ReadBundledArchiveEntryNames();

		// Act
		List<string> dlls = entries
			.Where(entry => entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			.ToList();

		// Assert
		dlls.Should().BeEquivalentTo(["Files/Libs/ErrorOr.dll", "Files/Libs/ATF.Repository.dll"],
			because: "ErrorOr and ATF.Repository are real compile references absent from the platform core, so "
				+ "dropping either ships source the target cannot build; and any OTHER dll is a leaked build "
				+ "output, which would survive a failed compile and answer from stale code");
	}

	[Test]
	[Description("The archive may contain NOTHING that executes on install beyond the sources the target compiles. This is the only pin that constrains what else is in there: every other check in this fixture is a substring probe over the decompressed text or a descriptor field, and the DLL inventory above covers .dll entries alone. Creatio applies its own defaults for SQL scripts and bound data because the install passes no PackageInstallOptions, so a SqlScripts/ or Data/ folder arriving in this archive would run arbitrary SQL and write bound rows — role membership, granted operations, system settings — on every customer environment that installs it. The whole-archive SHA-256 does not compensate: the rebundle script refreshes it from the archive it just produced, so the clio-side diff for such an addition is one hash line, one date line and a binary blob.")]
	public void BundledArchive_ShouldContainNothingThatExecutesOnInstall() {
		// Arrange
		IReadOnlyList<string> entries = ReadBundledArchiveEntryNames();

		// Act
		List<string> unexpectedTopLevel = entries
			.Select(entry => entry.Split('/')[0])
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.Where(top => !AllowedTopLevelEntries.Contains(top, StringComparer.OrdinalIgnoreCase))
			.ToList();
		List<string> schemaFolders = entries
			.Where(entry => entry.StartsWith("Schemas/", StringComparison.OrdinalIgnoreCase))
			.Select(entry => entry.Split('/')[1])
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

		// Assert
		// Every allowlisted name must actually BE in the archive, for the same reason the ungated-operation
		// allowlist is presence-checked: a name left behind after the thing it named stopped shipping silently
		// widens what this test tolerates, and nothing else would notice.
		List<string> presentTopLevel = entries
			.Select(entry => entry.Split('/')[0])
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		foreach (string allowed in AllowedTopLevelEntries) {
			presentTopLevel.Should().Contain(
				present => string.Equals(present, allowed, StringComparison.OrdinalIgnoreCase),
				because: $"'{allowed}' is on the allowlist, so it must still be something the archive ships — an "
					+ "entry left on the list after it stopped shipping widens the check below without saying so");
		}
		// An ALLOWLIST, not a ban on the two folder names that motivated it. A denylist would have to be
		// extended for every install-time mechanism Creatio grows, and would be silently wrong until someone
		// noticed the new one — which is the same shape of failure this whole fixture exists to prevent.
		unexpectedTopLevel.Should().BeEmpty(
			because: "a source-only package needs exactly the descriptor, the sources and their resources. "
				+ $"Anything else is either inert (then say so and add it to {nameof(AllowedTopLevelEntries)} "
				+ "deliberately) or it executes on the customer's environment at install time, which is a "
				+ "decision nobody should be able to make by dropping a folder into the producing repository");
		schemaFolders.Should().BeEquivalentTo([CompileMarkerSchemaName],
			because: "the compile marker is the only schema this package ships, and it is empty on purpose. A "
				+ "second schema is not inert: a ProcessSchema can carry a script task, and a client schema "
				+ "reaches the UI — both would install and run under the package's own name, below the "
				+ "CanManageProcessDesign gate that protects everything the service itself does");
	}

	[Test]
	[Description("clio decides that a save needs a compile by matching CommandExecutionResult.CompileRequiredWarningMarker inside the server's warning text, and only the manual E2E ever exercised that match. If the server wording drifts, clio appends 'compile-creatio not required' to the result of a process that carries a script task, and the agent never compiles it. The same probe pins the demand for an edit of a process the runtime does not interpret, the demand for a user task whose class is not loaded, and that the warnings about the process route the compile to process-name rather than to a package or a full compile.")]
	public void BundledArchive_ShouldCarryTheCompileRequiredMarkerAndTheProcessNameRoute() {
		// Arrange
		string archive = ReadBundledArchiveAsText();
		string marker = Clio.Command.McpServer.Tools.CommandExecutionResult.CompileRequiredWarningMarker;

		// Act & Assert
		archive.Should().Contain($"CompileRequiredMarker = \"{marker}\"",
			because: "the create/modify compile demand is built around this constant, and clio recognises the demand "
				+ "only by this exact substring");
		// The opening quote makes the probe match the string literal only: the same words are in its doc comment.
		archive.Should().Contain($"\"The version was saved but cannot execute {marker}",
			because: "the new-version warning must carry the same marker, or a version of a script-task process is "
				+ "reported as needing no compile");
		archive.Should().Contain("then run compile-creatio with process-name set to this process",
			because: "the compile demand must route to the process-name mode: on Creatio 10.x a package-name compile "
				+ "misses a server-side save and the process keeps running its previous code");
		archive.Should().Contain("The runtime does not interpret this process: it runs the process's generated class",
			because: "an in-place edit of a compiled process keeps running the previous code, and without this demand clio "
				+ "answers that no compile is required");
		archive.Should().Contain("was saved but does not run {CompileRequiredMarker}",
			because: "that demand is recognised by the same marker, so it has to be built around the constant");
		archive.Should().Contain("compile-creatio with process-name set to the new version",
			because: "the new-version warning must route the compile of the version to process-name as well");
		archive.Should().Contain("so an element that uses it does not run {ScriptTaskNotices.CompileRequiredMarker}",
			because: "the demand for a user task whose class is not loaded is recognised by the same marker");
		archive.Should().Contain("CompileCall = \"compile-creatio with package-name\"",
			because: "that demand must route to the package of the task, which a process-name compile leaves as it was");
		archive.Should().Contain("run {CompileCall} {package} and changed-only = true",
			because: "without changed-only a .NET Framework site first rebuilds all its client content");
	}

	[Test]
	[Description("clio TYPES the compile response and the script-task describe members, hand-mirrored across two repositories: an archive whose names drifted answers every process compile with a result clio reads as empty, and every describe with no body, no usings and no methods. Each member is asserted on its NAMED type, because one field name alone is satisfied by any contract that carries it.")]
	public void BundledArchive_ShouldDeclareTheCompileAndScriptWireNamesClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		archive.Should().Contain("CompileProcessResponse CompileProcess(CompileProcessRequest request)",
			because: "clio reads the wrapped answer as CompileProcessResult, named after this operation");
		foreach (string member in new[] {
				"success", "errorMessage", "processName", "packageName", "packageType", "compileRequired", "compiled",
				"durationMs", "errors", "errorCount", "restartRequired" }) {
			DeclaresMemberOn(archive, "CompileProcessResponse", member).Should().BeTrue(
				because: $"CompileBusinessProcessService reads '{member}' off the compile answer");
		}
		foreach (string member in new[] { "fileName", "line", "column", "code", "message", "inThisProcess" }) {
			DeclaresMemberOn(archive, "CompileProcessDiagnostic", member).Should().BeTrue(
				because: $"each compiler error is read with '{member}'");
		}
		foreach (string member in new[] { "usings", "methods", "compiledMethods", "legacyMethodCount" }) {
			DeclaresMemberOn(archive, "DescribeProcessResponse", member).Should().BeTrue(
				because: $"DescribeProcessResponse's '{member}' is what describe-business-process reports");
		}
		DeclaresMemberOn(archive, "DescribeProcessElement", "scriptTask").Should().BeTrue(
			because: "a script task's body and variant are read from this member");
		foreach (string member in new[] { "body", "forInterpretedProcess" }) {
			DeclaresMemberOn(archive, "DescribeScriptTaskInfo", member).Should().BeTrue(
				because: $"the script task's '{member}' reads back in the shape a build takes");
		}
		foreach (string member in new[] { "namespace", "alias", "ignored" }) {
			DeclaresMemberOn(archive, "DescribeProcessUsing", member).Should().BeTrue(
				because: $"DescribedUsing reads '{member}'");
		}
	}

	[Test]
	[Description("The bundled archive must carry the package sources, since the target environment compiles them.")]
	public void BundledArchive_ShouldCarryThePackageSources() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		archive.Should().Contain($"namespace {BundledPackages.ProcessBuilderPackageName}",
			because: "there is no compiled assembly in the archive, so the sources ARE the payload; an "
				+ "archive without them would compile to nothing");
		archive.Should().Contain("class ProcessDesignService",
			because: "the REST entry point clio's KnownRoute entries call must be among the shipped "
				+ "sources");
		archive.Should().Contain("PingResponse Ping()",
			because: "the ENTIRE install verdict now rests on this one operation — IsPackageOperational asks it "
				+ "and fails unless it answers — and an archive built from any commit before the rename "
				+ "satisfies every other pin in this fixture. Without this line the route 404s and clio reports "
				+ "'the environment did not compile the package' about environments that compiled it perfectly");
		archive.Should().Contain("[DataMember(Name = \"success\")]",
			because: "clio parses the answer as PingResult.success, hand-mirrored across two repositories with "
				+ "nothing linking the two. Renaming this DataMember, or dropping it so the member serialises "
				+ "as 'Success', makes the verifier return false for a healthy install — and no test on either "
				+ "side would fail");
		archive.Should().Contain("\'\\uFFFE\'",
			because: "the character filter is hand-mirrored in FlowLabelExpectation.IsUnstorable, and THIS is "
				+ "the only thing in this fixture that can catch the two halves diverging. The SHA pin cannot: "
				+ "it detects a CHANGED archive, not a stale one, and its own remark says so. Without this "
				+ "probe an archive cut before the filter was widened satisfies every other pin here while "
				+ "clio predicts a stored label the server never stores - which makes clio report DIFFERENT "
				+ "text on a write that landed exactly as sent, in a message whose two quoted strings look "
				+ "identical because the offending character is invisible");
		// A field NAME alone cannot be a probe, and this line used to be one. `label` lives on THREE
		// contracts in this archive - the create flow descriptor, the modify operation descriptor and the
		// describe projection - so a containment check over the whole blob is satisfied by any ONE of them
		// while the other two are absent. docs/agent-instructions/bundled-packages.md rejects exactly that
		// shape: "only a FIELD ON A NAMED TYPE settles it". All three are asserted because clio's warning
		// needs all three to be true - two write paths that STORE the label and a read side that REPORTS
		// it - and an archive carrying only the describe member would satisfy a bare name check while the
		// write path silently drops the field and clio blames the caller for an archive it just installed.
		DeclaresLabelOn(archive, "ProcessFlowDescriptor").Should().BeTrue(
			because: "the CREATE path stores the label from this descriptor; without the member a build "
				+ "answers success and stores nothing");
		DeclaresLabelOn(archive, "ProcessOperationDescriptor").Should().BeTrue(
			because: "the MODIFY path stores it from this one, and relabelling an existing flow is the case "
				+ "clio's post-write warning exists for - 84.9% of shipped conditional flows already carry a "
				+ "human's wording, so a silent drop here overwrites nothing and reports success");
		DeclaresLabelOn(archive, "DescribeProcessFlow").Should().BeTrue(
			because: "the READ side reports it, and the read-back IS the guard - without this member every "
				+ "label reads as absent and clio reports a correct write as a dropped label");
		archive.Should().Contain("BodyStyle = WebMessageBodyStyle.Wrapped",
			because: "the wrapper name clio looks for (PingResult) is a FUNCTION of this setting; flipping it to "
				+ "Bare removes the envelope and the verdict inverts silently");

		// The diagram read-back, asked the same way and for the same reason: clio TYPES these members, so
		// an archive without them answers every describe with a null size and a null geometry while clio's
		// own DTO says the fields exist - and a caller then reads "this package reports no geometry" off a
		// package that simply was not rebundled.
		DeclaresMemberOn(archive, "DescribeProcessElement", "size").Should().BeTrue(
			because: "without the size a described position cannot be inverted into a diagram row at all");
		DeclaresMemberOn(archive, "DescribeProcessFlow", "geometry").Should().BeTrue(
			because: "every criterion about a connector is a statement about this chain, so without it the "
				+ "layout can only be checked by a person opening the designer");
		DeclaresMemberOn(archive, "DescribeFlowGeometry", "start").Should().BeTrue(
			because: "the chain's own members have to be on the shipped type, not only on its container");
		// Through the ENTRY NAMES, not the text: the container stores paths UTF-16LE, so a Contain over the
		// decompressed blob answers false for a file that IS shipped. The names come back with forward
		// slashes whatever the container stored.
		IReadOnlyList<string> entries = ReadBundledArchiveEntryNames();
		entries.Should().Contain(name => name.EndsWith("Layout/ConnectorRouter.cs", StringComparison.Ordinal),
			because: "the package ships as SOURCE and compiles on the target, so a routing file missing from "
				+ "the archive is a package that installs, pings green and writes no connector geometry");
		entries.Should().Contain(name => name.EndsWith("Layout/FlowGeometryWriter.cs", StringComparison.Ordinal),
			because: "same for the writer - the one file that turns a routed chain into stored CI7/CI8/CI10/"
				+ "CI11/CI12");
	}

	[Test]
	[Description("The collector must see a PROPERTY-level declaration. Every CrtProcessBuilder gate in the assembly happens to be class-level today, so the requirement scan's own self-check (the declaring set) is satisfied without the property walk ever running — deleting that walk leaves the suite green. This fixture-local type is the red test the walk did not have, and it stays meaningful after the first real property-level literal ships.")]
	public void GetProcessBuilderRequirements_ShouldSeeAPropertyLevelDeclaration() {
		// Arrange & Act
		List<RequiresPackageAttribute> declared =
			[.. GetProcessBuilderRequirements(typeof(PropertyLevelRequirementFixture))];

		// Assert
		declared.Should().HaveCount(1,
			because: "[RequiresPackage] is declared for AttributeTargets.Property as well as Class, and the "
				+ "runtime checker enforces both, so a scan that walks only classes reports a gate it cannot see");
		declared[0].Version.Should().Be("9.9.9.9",
			because: "the version literal is the whole point of collecting it — the satisfiability check "
				+ "downstream compares it against what the archive carries");
	}

	[Test]
	[Description("Symmetry for the class-level arm: the collector passes inherit: true, so a requirement declared on a base class must be seen through a derived type. RequiredPackageChecker resolves the requirement from the concrete options type it is handed, which is routinely a subclass.")]
	public void GetProcessBuilderRequirements_ShouldSeeAClassLevelDeclarationThroughADerivedType() {
		// Arrange & Act
		List<RequiresPackageAttribute> declared =
			[.. GetProcessBuilderRequirements(typeof(DerivedFromClassLevelRequirementFixture))];

		// Assert
		declared.Should().HaveCount(1,
			because: "the attribute is Inherited = true and the collector asks for inherited attributes, so a "
				+ "derived options type carries its base's gate");
	}

	[Test]
	[Description("The collector must filter by package name. Without the filter it would fold cliogate's own declarations — which are numerous, versioned, and satisfied by a completely different archive — into a check that compares them against the CrtProcessBuilder archive, and demand of it versions it was never meant to carry.")]
	public void GetProcessBuilderRequirements_ShouldIgnoreADeclarationForAnotherPackage() {
		// Arrange & Act
		List<RequiresPackageAttribute> declared =
			[.. GetProcessBuilderRequirements(typeof(OtherPackageRequirementFixture))];

		// Assert
		declared.Should().BeEmpty(
			because: "only requirements naming the bundled package may reach the satisfiability check; a "
				+ "cliogate floor is satisfied by a different archive entirely");
	}

	[Test]
	[Description("No 'CrtProcessBuilder <version>' literal the process-designer tool descriptions and the modify prompt hand out to agents may name a version NEWER than the archive clio bundles. Each literal is a capability floor — the version a route or a check first shipped in — so it is expected to lag, sometimes by several releases; what it may never do is promise a version this distribution cannot install, because the remedy those same sentences hand the agent ('update the package') would then be unperformable. This pin previously demanded EQUALITY, and equality is what walked the bare-Guid lookup route's honest 1.3.1.1 through 1.4.0.0, .1, .2 and .3 — four consecutive rebundle commits, not one of them a change in the fact, while McpCapabilityMap.md went on saying 1.3.1.1 for the same route.")]
	public void ToolContractVersionLiterals_ShouldNotExceedTheBundledArchiveVersion() {
		// Arrange — the shipped agent-facing texts that name the package version
		var surfaces = new Dictionary<string, string> {
			["create-business-process description"] =
				GetToolDescription(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool)),
			["modify-business-process description"] =
				GetToolDescription(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool)),
			["modify-business-process-as-new-version description"] =
				GetToolDescription(
					typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyProcessAsNewVersionTool)),
			["set-active-business-process-version description"] =
				GetToolDescription(
					typeof(Clio.Command.McpServer.Tools.ProcessDesigner.SetActiveProcessVersionTool)),
			["modify-business-process prompt"] =
				Clio.Command.McpServer.Prompts.ProcessDesigner.ModifyBusinessProcessPrompt.PromptByProcess(
					"env-placeholder", "process-placeholder"),
		};
		var literalPattern = new System.Text.RegularExpressions.Regex(@"CrtProcessBuilder (\d+\.\d+\.\d+\.\d+)");

		var anyVersionPattern = new System.Text.RegularExpressions.Regex(@"\d+\.\d+\.\d+\.\d+");

		// Act & Assert
		foreach (KeyValuePair<string, string> surface in surfaces) {
			System.Text.RegularExpressions.MatchCollection matches = literalPattern.Matches(surface.Value);
			// Back to the SHAPED pattern. This briefly read the wide net instead, to accommodate four
			// surfaces added here that stated the version in another shape - and that traded a guard on
			// five surfaces for a convenience on four, because any stray four-part number then satisfied
			// it and deleting a "CrtProcessBuilder X.Y.Z.W" sentence stopped turning this red. Those four
			// surfaces no longer name a version at all - the flow-label texts now describe their cause as a
			// CAPABILITY, since convergence puts every reader above any floor a message could name - so
			// they are out of this registry and guarded by their own inverse test below.
			matches.Should().NotBeEmpty(
				because: $"the {surface.Key} documents the version a route ships from or the remedy to install — "
					+ "if the sentence was removed on purpose, remove the surface from this test in the same "
					+ "commit");
			System.Text.RegularExpressions.MatchCollection anyMatches =
				anyVersionPattern.Matches(surface.Value);
			foreach (System.Text.RegularExpressions.Match match in matches) {
				AssertInstallableFromThisDistribution(match.Groups[1].Value, surface.Key);
			}
			// The wide net behind the shaped one: ANY four-part version on these surfaces is the package
			// version (nothing else four-part belongs in them), so a mention that drifts into a different
			// shape — 'CrtProcessBuilder >= X', 'pre-X', a bare number — cannot hide beside a matching literal.
			foreach (System.Text.RegularExpressions.Match match in anyMatches) {
				AssertInstallableFromThisDistribution(match.Value, surface.Key);
			}
		}
	}

	[Test]
	[Description("The archive probe answers about ONE named type. `label` is declared on three contracts "
		+ "in this same archive, so a probe that answered from anywhere in the blob would report a member "
		+ "present on a type that had lost it - the bare-name check this helper replaced. All three "
		+ "production call sites assert TRUE, so none of them can see this direction; DescribeProcessConnection "
		+ "is a real region in the shipped archive that carries no label, which anchors the test on the "
		+ "artifact rather than on a fabricated string.")]
	public void DeclaresLabelOn_ShouldBeFalse_ForATypeThatDoesNotDeclareIt() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act
		bool onAnotherContract = DeclaresLabelOn(archive, "DescribeProcessConnection");
		bool onAnAbsentType = DeclaresLabelOn(archive, "NoSuchContractInThisArchive");

		// Assert
		onAnotherContract.Should().BeFalse(
			because: "the member sits on three OTHER contracts in this archive, so answering true here "
				+ "would mean the probe reads the whole blob and settles nothing about a named type");
		onAnAbsentType.Should().BeFalse(
			because: "a type the archive does not contain declares nothing, and a probe that cannot find "
				+ "its type must fail closed rather than widen its window");
	}

	[Test]
	[Description("The flow-label surfaces must name NO package version. A number cannot be the diagnosis "
		+ "here: every write command and describe carries [RequiresPackage] for this package, and "
		+ "RequiredPackageChecker throws on a convergence refusal for any environment below the archive clio "
		+ "SHIPS - so a reader who can see one of these texts is already above any floor it could quote, and "
		+ "the remedy would be one they have satisfied. The reachable cause is a CAPABILITY gap - a cut from "
		+ "a line that never carried the member - which is why these read like the sibling guards ('predates "
		+ "the sendEmail element'). This is the INVERSE of the literal pin above and exists because the "
		+ "number was removed on purpose: without it, re-adding a helpful-looking version turns nothing red.")]
	public void FlowLabelSurfaces_ShouldNameNoPackageVersion() {
		// Arrange
		var surfaces = new Dictionary<string, string> {
			["describe-business-process description"] =
				GetToolDescription(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.DescribeProcessTool)),
			["describe-business-process prompt"] =
				Clio.Command.McpServer.Prompts.ProcessDesigner.DescribeProcessPrompt.DescribeProcessGuidance(
					"process-placeholder", "env-placeholder"),
			["flow-label dropped warning"] =
				Clio.Command.ProcessModel.FlowLabelExpectation.BuildWarning([
					new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabelMiss(
						new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabel("A", "B", "Yes"), string.Empty)
				]),
			["flow-label unverified warning"] =
				Clio.Command.ProcessModel.FlowLabelExpectation.BuildUnverifiedWarning(
					[new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabel("A", "B", "Yes")], "reason-placeholder"),
			// BuildWarning has THREE branches and the entry above renders only the absent one, so a version
			// re-added to either of the others would have passed. BuildUidAddressedWarning is a fourth
			// caller-facing string entirely, emitted from BlockExpectationReporter.
			["flow-label different-text warning"] =
				Clio.Command.ProcessModel.FlowLabelExpectation.BuildWarning([
					new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabelMiss(
						new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabel("A", "B", "Yes"), "No")
				]),
			["flow-label failed-clear warning"] =
				Clio.Command.ProcessModel.FlowLabelExpectation.BuildWarning([
					new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabelMiss(
						new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabel("A", "B", string.Empty), "Old")
				]),
			["flow-label uid-addressed caveat"] =
				Clio.Command.ProcessModel.FlowLabelExpectation.BuildUidAddressedWarning(
					[new Clio.Command.ProcessModel.FlowLabelExpectation.FlowLabel("A", "B", "Yes")])
		};
		var anyVersion = new System.Text.RegularExpressions.Regex(@"\d+\.\d+\.\d+\.\d+");

		// Act & Assert
		foreach (KeyValuePair<string, string> surface in surfaces) {
			surface.Value.Should().NotBeNullOrEmpty(
				because: $"the {surface.Key} has to render something, or this test passes on an empty string");
			anyVersion.Matches(surface.Value).Should().BeEmpty(
				because: $"the {surface.Key} states its cause as a capability, not a version - a four-part "
					+ "number there is advice the reader has already satisfied, and it hides the real cause "
					+ "instead of naming it");
		}
	}

	/// <summary>
	/// The two wordings a shipped surface uses to state an ENFORCED floor.
	/// </summary>
	/// <remarks>
	/// Two patterns rather than one canonical phrasing, because the sentences say different things and both
	/// are true. Create and modify gate on an input contract that CHANGED, so they name the version clio
	/// refuses below ("this clio requires X") beside a capability floor that legitimately lags it. The two
	/// version tools gate on an operation that did not EXIST earlier, so their capability floor and their
	/// enforced floor are the same number and the sentence says so once ("CrtProcessBuilder X or newer …
	/// refused up front"). Rewriting the second into the first wording would make the prose claim a
	/// distinction the gate does not have. What may not happen is a floor sentence outside the reflection
	/// altogether — which is where all four of the version surfaces sat.
	/// </remarks>
	private static readonly System.Text.RegularExpressions.Regex[] EnforcedFloorSentencePatterns = [
		new(@"this clio requires (\d+\.\d+\.\d+\.\d+)"),
		new(@"CrtProcessBuilder (\d+\.\d+\.\d+\.\d+) or newer")
	];

	/// <summary>
	/// One row of <c>docs/McpCapabilityMap.md</c>, isolated so it can be bound to its OWN options type.
	/// </summary>
	/// <remarks>
	/// The map carries two different enforced floors now, so a whole-file surface keyed on one options type
	/// cannot express it: every sentence in the file would be compared against modify's literal. Located by
	/// the tool's wire name at the start of a bullet, and failing loudly when the row is gone, because a pin
	/// that silently stops reading its surface is the failure this fixture exists to prevent.
	/// </remarks>
	private static string ReadCapabilityMapRow(string toolName) {
		string map = ReadRepositoryText(Path.Combine("docs", "McpCapabilityMap.md"));
		string marker = $"- `{toolName}` (";
		int start = map.IndexOf(marker, StringComparison.Ordinal);
		start.Should().BeGreaterThanOrEqualTo(0,
			because: $"docs/McpCapabilityMap.md must still carry a row for '{toolName}' - the row IS the "
				+ "agent-facing surface this pin covers, and a renamed or deleted one must fail here rather "
				+ "than quietly leave the tool unguarded");
		int end = map.IndexOf("\n- `", start + marker.Length, StringComparison.Ordinal);
		return end < 0 ? map[start..] : map[start..end];
	}

	[Test]
	[Description("The ENFORCED floor sentence must equal the literal the command actually gates on. These surfaces carry two kinds of version sentence and only one may lag: a CAPABILITY floor ('the route ships from CrtProcessBuilder 1.3.1.1') records when something first shipped and freezes there, while an enforced floor states what [RequiresPackage] refuses below. The sibling pin was relaxed from equality to <= for the capability floors, which was right, and that relaxation left the enforced sentences checked by nothing: rewriting one to 1.2.0.1 keeps the whole suite green while telling every agent to update to a version the gate does not enforce. Each text surface is bound to its OWN options type, because the two version tools enforce a different floor from modify's and a registry keyed one-file-to-one-type cannot say that.")]
	public void EnforcedFloorSentences_ShouldEqualTheRequiresPackageLiteral() {
		// Arrange — the enforced floor as the ATTRIBUTE states it, by reflection rather than retyped here.
		var surfaces = new Dictionary<string, (string Text, Type OptionsType)> {
			["create-business-process description"] = (
				GetToolDescription(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool)),
				typeof(Clio.Command.CreateBusinessProcessOptions)),
			["modify-business-process description"] = (
				GetToolDescription(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool)),
				typeof(Clio.Command.ModifyBusinessProcessOptions)),
			["modify-business-process-as-new-version description"] = (
				GetToolDescription(
					typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyProcessAsNewVersionTool)),
				typeof(Clio.Command.ModifyProcessAsNewVersionOptions)),
			["set-active-business-process-version description"] = (
				GetToolDescription(
					typeof(Clio.Command.McpServer.Tools.ProcessDesigner.SetActiveProcessVersionTool)),
				typeof(Clio.Command.SetActiveProcessVersionOptions)),
			// The capability map states the same sentences to the same audience and was NOT reflected over, so
			// it drifted to 1.4.0.37 against an enforced .44 and shipped green - found in review, not here. It
			// is a repository file, so the pin reads it: a prose surface that promises a gate belongs to the
			// gate's test, not to a script nothing runs. Read per ROW, because the map now carries two
			// different enforced floors and each row describes one tool's gate.
			["McpCapabilityMap.md modify-business-process row"] = (
				ReadCapabilityMapRow("modify-business-process"),
				typeof(Clio.Command.ModifyBusinessProcessOptions)),
			["McpCapabilityMap.md modify-business-process-as-new-version row"] = (
				ReadCapabilityMapRow("modify-business-process-as-new-version"),
				typeof(Clio.Command.ModifyProcessAsNewVersionOptions)),
			["McpCapabilityMap.md set-active-business-process-version row"] = (
				ReadCapabilityMapRow("set-active-business-process-version"),
				typeof(Clio.Command.SetActiveProcessVersionOptions))
		};

		// Act & Assert
		foreach (KeyValuePair<string, (string Text, Type OptionsType)> surface in surfaces) {
			string enforced = surface.Value.OptionsType
				.GetCustomAttributes(typeof(Clio.Common.RequiresPackageAttribute), inherit: false)
				.Cast<Clio.Common.RequiresPackageAttribute>()
				.Select(attribute => attribute.Version)
				.FirstOrDefault(version => !string.IsNullOrWhiteSpace(version));
			enforced.Should().NotBeNullOrWhiteSpace(
				because: $"the {surface.Key} names an enforced floor, so its options type must carry a versioned "
					+ "[RequiresPackage] - otherwise the sentence promises a gate that does not exist");
			List<System.Text.RegularExpressions.Match> matches = EnforcedFloorSentencePatterns
				.SelectMany(pattern => pattern.Matches(surface.Value.Text))
				.ToList();
			matches.Should().NotBeEmpty(
				because: $"the {surface.Key} is expected to state the enforced floor in one of the two shipped "
					+ "wordings; if that sentence was removed on purpose, remove the surface from this test in "
					+ "the same commit");
			foreach (System.Text.RegularExpressions.Match match in matches) {
				match.Groups[1].Value.Should().Be(enforced,
					because: $"the {surface.Key} tells the agent this clio requires {match.Groups[1].Value} while "
						+ $"[RequiresPackage] refuses below {enforced} - reading the wrong one, a caller either "
						+ "updates to a version that changes nothing or skips an update it needs");
			}
		}
	}

	[Test]
	[Description("No CrtProcessBuilder version literal in docs/McpCapabilityMap.md may name a version NEWER than the archive clio bundles. The map is the same class of agent-facing prose as the tool descriptions and had no automated guard in EITHER direction: the sibling pin checks the descriptions against the bundled archive and never read this file, so a map claiming a version no clio-installable archive reaches hands an agent an unperformable remedy. Only the shaped CrtProcessBuilder literals are read, not every four-part number, because the same file legitimately names cliogate versions that are unrelated to this archive.")]
	public void CapabilityMapVersionLiterals_ShouldNotExceedTheBundledArchiveVersion() {
		// Arrange
		string map = ReadRepositoryText(Path.Combine("docs", "McpCapabilityMap.md"));
		// The backtick is optional because the map writes the package name both ways in running prose.
		var literalPattern = new System.Text.RegularExpressions.Regex(
			@"CrtProcessBuilder`? (\d+\.\d+\.\d+\.\d+)");

		// Act
		List<string> literals = literalPattern.Matches(map)
			.Select(match => match.Groups[1].Value)
			.Distinct()
			.ToList();

		// Assert
		literals.Should().NotBeEmpty(
			because: "the map documents the package versions its process-designer rows depend on; finding none "
				+ "means the pattern stopped matching the file and this pin is inspecting nothing");
		foreach (string literal in literals) {
			AssertInstallableFromThisDistribution(literal, "McpCapabilityMap.md");
		}
	}

	[Test]
	[Description("The floor version is not credited with the change that justifies it. The sibling test pins WHICH version the floor sentence names; this one pins the REASON beside it, which nothing checked. The collapse - the package no longer validating a formula a second time - shipped in 1.4.0.41; .42 corrected the message that replaced the package's own reference pre-check; .44 is merely the first archive carrying both AND the ENG-96325 lookup-constant contract. Crediting the floor with the collapse describes an environment on .41 to .43 as still carrying a package wording and a reference pre-check that are already gone there, so a caller reads a refusal that does not match what they were promised and cannot tell which half is wrong.")]
	public void FloorSentences_ShouldNotCreditTheEnforcedFloorWithTheCollapse() {
		// Arrange
		const string collapse = "stopped validating formulas";
		const int precedingWindow = 60;
		var surfaces = new Dictionary<string, (string Text, Type OptionsType)> {
			["create-business-process description"] = (
				GetToolDescription(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.CreateBusinessProcessTool)),
				typeof(Clio.Command.CreateBusinessProcessOptions)),
			["modify-business-process description"] = (
				GetToolDescription(typeof(Clio.Command.McpServer.Tools.ProcessDesigner.ModifyBusinessProcessTool)),
				typeof(Clio.Command.ModifyBusinessProcessOptions)),
			["McpCapabilityMap.md"] = (
				ReadRepositoryText(Path.Combine("docs", "McpCapabilityMap.md")),
				typeof(Clio.Command.ModifyBusinessProcessOptions))
		};

		// Act & Assert
		foreach (KeyValuePair<string, (string Text, Type OptionsType)> surface in surfaces) {
			string enforced = surface.Value.OptionsType
				.GetCustomAttributes(typeof(Clio.Common.RequiresPackageAttribute), inherit: false)
				.Cast<Clio.Common.RequiresPackageAttribute>()
				.Select(attribute => attribute.Version)
				.FirstOrDefault(version => !string.IsNullOrWhiteSpace(version));
			int at = surface.Value.Text.IndexOf(collapse, StringComparison.Ordinal);
			at.Should().BeGreaterThanOrEqualTo(0,
				because: $"the {surface.Key} explains its floor by what the package stopped doing, and a surface "
					+ "that dropped the explanation would pass the assertion below by carrying nothing - if it was "
					+ "removed on purpose, remove the surface from this test in the same commit");
			int from = Math.Max(0, at - precedingWindow);
			surface.Value.Text.Substring(from, at - from).Should().NotContain(enforced,
				because: $"the {surface.Key} would be naming {enforced} as the version where the package stopped "
					+ "validating formulas itself, and that was 1.4.0.41 - so an environment on .41 to .43 gets "
					+ "described with a package wording and a reference pre-check it no longer has");
		}
	}

	/// <summary>
	/// A version literal shipped on an agent-facing surface must be satisfiable by the archive this distribution
	/// carries. It may LAG it — a capability floor records when something first shipped and freezes there — but it
	/// may not exceed it: the surfaces carrying these literals also tell the agent to update the package when an
	/// environment is behind, and a number no clio-installable archive reaches turns that instruction into a dead
	/// end.
	/// </summary>
	private static void AssertInstallableFromThisDistribution(string literal, string surfaceKey) {
		Version named = Version.Parse(literal);
		var bundled = Version.Parse(ExpectedArchiveVersion);
		(named <= bundled).Should().BeTrue(
			because: $"the {surfaceKey} hands an agent '{literal}' as the version to be on and tells it to update "
				+ $"the package to get there, but this clio bundles {bundled} — so no archive it can install "
				+ "would ever satisfy the claim");
	}

	[Test]
	[Description("The producing-commit pin is a full commit id. It is written by the rebundle script from git rev-parse HEAD, so a value that is not 40 hex characters means it was hand-edited - which is the failure this pin exists to replace, and the one the prose above records happening three times.")]
	public void ExpectedProducingCommit_ShouldBeAFullCommitId() {
		// Arrange & Act & Assert
		ExpectedProducingCommit.Should().MatchRegex("^[0-9a-f]{40}$",
			because: "a short id, a branch name or a placeholder cannot be checked out by a reviewer, which is the "
				+ "only thing this pin is for");
	}

	/// <summary>The [Description] text of the type's MCP tool method (the agent-facing contract).</summary>
	private static string GetToolDescription(Type toolType) {
		System.Reflection.MethodInfo method = toolType
			.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
				| System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)
			.Single(candidate => candidate
				.GetCustomAttributes(true)
				.Any(attribute => attribute.GetType().Name == "McpServerToolAttribute"));
		var description = (System.ComponentModel.DescriptionAttribute)method
			.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), true)
			.Single();
		return description.Description;
	}

	[Test]
	[Description("clio advertises process tracing in three contracts and TYPES its describe block, all hand-mirrored across two repositories (ENG-102111): an archive whose names drifted would drop isTracing on a build and answer success, refuse setTracing as unknown, or report every process as untraced. Each member is asserted on its NAMED type.")]
	public void BundledArchive_ShouldDeclareTheTracingWireNamesClioAdvertises() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		DeclaresMemberOn(archive, "BuildProcessRequest", "isTracing").Should().BeTrue(
			because: "create-business-process advertises the isTracing descriptor field");
		DeclaresMemberOn(archive, "ProcessOperationDescriptor", "enabled").Should().BeTrue(
			because: "modify-business-process advertises setTracing's 'enabled' argument");
		archive.Should().Contain("SetTracing = \"setTracing\"",
			because: "the operation token clio advertises must be the one the package dispatches");
		DeclaresMemberOn(archive, "DescribeProcessResponse", "tracing").Should().BeTrue(
			because: "DescribeProcessResult reads the tracing block off this member");
		foreach (string member in new[] { "enabled", "turnOffDate" }) {
			DeclaresMemberOn(archive, "DescribeProcessTracing", member).Should().BeTrue(
				because: $"DescribedProcessTracing reads '{member}'");
		}
	}

	[Test]
	[Description("clio checks the fileProcessing block's keys before sending it and TYPES its describe block, all hand-mirrored across two repositories: an archive that lost ProcessElementUpdateDescriptor.FileProcessing would drop a setElement's block and answer success, and one whose describe names drifted would report the block empty. Each member is asserted on its NAMED type, because one field name alone is satisfied by any contract that carries it.")]
	public void BundledArchive_ShouldDeclareTheFileProcessingWireNamesClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		DeclaresMemberOn(archive, "ProcessElementDescriptor", "fileProcessing").Should().BeTrue(
			because: "create-business-process and addElement send the block on this member");
		DeclaresMemberOn(archive, "ProcessElementUpdateDescriptor", "fileProcessing").Should().BeTrue(
			because: "setElement sends the block on this member; without it the server drops the update in silence");
		DeclaresMemberOn(archive, "DescribeProcessElement", "fileProcessing").Should().BeTrue(
			because: "DescribedElement.FileProcessing reads the block off this member");
		foreach (string member in new[] {
				"source", "action", "actionStored", "attachments", "report", "files", "bindingLevels", "saveTo", "outputs",
				"issues" }) {
			DeclaresMemberOn(archive, "DescribeFileProcessingInfo", member).Should().BeTrue(
				because: $"DescribedFileProcessing reads '{member}'");
		}
		foreach (string member in new[] {
				"printable", "caption", "type", "object", "convertToPdf", "recordId", "separateReports", "fileNameSuffix",
				"fileNameSuffixColumn" }) {
			DeclaresMemberOn(archive, "DescribeFileProcessingReportInfo", member).Should().BeTrue(
				because: $"DescribedFileProcessingReport reads '{member}'");
		}
		foreach (string member in new[] {
				"object", "storage", "fileObject", "linkColumn", "recordId", "numberOfRecords", "sort" }) {
			DeclaresMemberOn(archive, "DescribeFileProcessingAttachmentsInfo", member).Should().BeTrue(
				because: $"DescribedFileProcessingAttachments reads '{member}'");
		}
		foreach (string member in new[] { "object", "recordId", "linkColumn", "storage", "fileObject" }) {
			DeclaresMemberOn(archive, "DescribeFileProcessingSaveToInfo", member).Should().BeTrue(
				because: $"DescribedFileProcessingSaveTo reads '{member}'");
		}
		foreach (string member in new[] {
				"value", "processParameter", "sourceElement", "sourceElementParameter", "sourceColumn", "expression",
				"display" }) {
			DeclaresMemberOn(archive, "DescribeFileProcessingValueSource", member).Should().BeTrue(
				because: $"DescribedFileProcessingValueSource reads '{member}'");
		}
		foreach (string member in new[] { "parameter", "item" }) {
			DeclaresMemberOn(archive, "DescribeFileProcessingOutput", member).Should().BeTrue(
				because: $"DescribedFileProcessingOutput reads '{member}'");
		}
		foreach (string member in new[] { "column", "direction" }) {
			DeclaresMemberOn(archive, "ReadDataSortDescriptor", member).Should().BeTrue(
				because: $"DescribedFileProcessingSort reads '{member}' off the shared Read data sort contract");
		}
	}


	[Test]
	[Description("clio checks the chatMessage block's keys before sending it and TYPES its describe block, and its create, modify and modify-as-new-version floors are a version number only: a later cut from a package tree that lacks the Send chat message sources would satisfy that number while dropping the block. This probes the archive for every chatMessage wire name clio sends or reads, each on its NAMED type.")]
	public void BundledArchive_ShouldDeclareTheSendChatMessageWireNamesClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		DeclaresMemberOn(archive, "ProcessElementDescriptor", "chatMessage").Should().BeTrue(
			because: "create-business-process and addElement send the block on this member");
		DeclaresMemberOn(archive, "ProcessElementUpdateDescriptor", "chatMessage").Should().BeTrue(
			because: "setElement sends the block on this member; without it the server refuses or drops the update");
		DeclaresMemberOn(archive, "DescribeProcessElement", "chatMessage").Should().BeTrue(
			because: "DescribedElement.ChatMessage reads the block off this member");
		foreach (string member in new[] {
				"from", "to", "messageSource", "template", "message", "ignoreErrors", "columnValues" }) {
			DeclaresMemberOn(archive, "SendChatMessageDescriptor", member).Should().BeTrue(
				because: $"the chatMessage key set sends '{member}'");
		}
		foreach (string member in new[] {
				"from", "to", "messageSource", "template", "templateName", "message", "ignoreErrors", "columnValues",
				"outputs", "issues" }) {
			DeclaresMemberOn(archive, "DescribeSendChatMessageInfo", member).Should().BeTrue(
				because: $"DescribedChatMessage reads '{member}'");
		}
	}

	[Test]
	[Description("clio checks the creatioAi block's keys before sending it and TYPES its describe block, and its create, modify and modify-as-new-version floors are a version number only: a later cut from a package tree that lacks the Call Creatio.ai sources would satisfy that number while dropping the block. This probes the archive for every creatioAi wire name clio sends or reads, each on its NAMED type, and for the build token ManagerMap resolves.")]
	public void BundledArchive_ShouldDeclareTheCallCreatioAiWireNamesClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		DeclaresMemberOn(archive, "ProcessElementDescriptor", "creatioAi").Should().BeTrue(
			because: "create-business-process and addElement send the block on this member");
		DeclaresMemberOn(archive, "ProcessElementUpdateDescriptor", "creatioAi").Should().BeTrue(
			because: "setElement sends the block on this member; without it the server refuses or drops the update");
		DeclaresMemberOn(archive, "DescribeProcessElement", "creatioAi").Should().BeTrue(
			because: "DescribedElement.CreatioAi reads the block off this member");
		archive.Should().Contain("CallCreatioAi = \"callcreatioai\"",
			because: "ManagerMap resolves this build token, and the contracts advertise it as callCreatioAi");
		foreach (string member in new[] { "agent", "agentUId", "files", "resync" }) {
			DeclaresMemberOn(archive, "CallCreatioAiDescriptor", member).Should().BeTrue(
				because: $"the creatioAi key set sends '{member}'");
		}
		foreach (string member in new[] {
				"processParameter", "sourceElement", "sourceElementParameter", "expression", "value" }) {
			DeclaresMemberOn(archive, "CallCreatioAiFileDescriptor", member).Should().BeTrue(
				because: $"the creatioAi files entry key set sends '{member}'");
		}
		foreach (string member in new[] {
				"agent", "agentUId", "agentCaption", "agentType", "agentMode", "agentStatus", "found", "selectable",
				"inputs", "outputs", "results", "inSync", "drift", "foreign", "files" }) {
			DeclaresMemberOn(archive, "DescribeCallCreatioAiInfo", member).Should().BeTrue(
				because: $"DescribedCreatioAi reads '{member}'");
		}
	}

	[Test]
	[Description("clio checks the timer block's keys and walks setTimer before sending them, TYPES the describe block with its scheduler state, and its create, modify and modify-as-new-version floors are a version number only: a later cut from a package tree that lacks the Timer start sources would satisfy that number while refusing the block. This probes the archive for every timer wire name clio sends, each on its NAMED type, and holds the describe DTOs' own JSON names equal to the server's DataMember names (TC-U-20).")]
	public void BundledArchive_ShouldDeclareTheTimerStartWireNamesClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();
		string[] writeMembers = [
			"schedule", "every", "at", "fromHour", "toHour", "daysOfWeek", "dayOfMonth", "weekday", "workday", "month",
			"cron", "start", "end", "timeZone", "repeatOnMisfire"
		];

		// Act & Assert
		DeclaresMemberOn(archive, "ProcessElementDescriptor", "timer").Should().BeTrue(
			because: "create-business-process and addElement send the block on this member");
		DeclaresMemberOn(archive, "ProcessOperationDescriptor", "timer").Should().BeTrue(
			because: "setTimer sends the block on this member");
		DeclaresMemberOn(archive, "ProcessElementUpdateDescriptor", "timer").Should().BeFalse(
			because: "setElement does not carry the block; clio points a setElement timer to setTimer");
		archive.Should().Contain("SetTimer = \"setTimer\"",
			because: "the operation token clio walks and advertises must be the one the package dispatches");
		archive.Should().Contain("TimerStart = \"timerstart\"",
			because: "ManagerMap resolves this build token, and the contracts advertise it as timerStart");
		DeclaresMemberOn(archive, "DescribeProcessElement", "timer").Should().BeTrue(
			because: "DescribedElement.Timer reads the block off this member");
		foreach (string member in writeMembers) {
			DeclaresMemberOn(archive, "ProcessTimerDescriptor", member).Should().BeTrue(
				because: $"the timer key set sends '{member}'");
		}
		foreach (string member in new[] { "position", "day" }) {
			DeclaresMemberOn(archive, "ProcessTimerWeekdayDescriptor", member).Should().BeTrue(
				because: $"the timer weekday key set sends '{member}'");
		}
		// The describe DTOs are read off their own [JsonPropertyName]s, not a hand copy: a misspelt name would push the
		// value into the overflow bag, where it still round-trips to the caller while the typed property - which
		// ProcessDigest reads - stays null, and nothing else would notice.
		JsonWireNames<DescribedTimer>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeTimerInfo"),
			because: "DescribedTimer declares exactly the members the server's DescribeTimerInfo emits");
		JsonWireNames<DescribedTimerWeekday>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "ProcessTimerWeekdayDescriptor"),
			because: "DescribedTimerWeekday declares exactly the members of the weekday describe emits");
		JsonWireNames<DescribedTimerSchedule>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeTimerScheduleState"),
			because: "DescribedTimerSchedule declares exactly the members the server's scheduler state emits");
		JsonWireNames<DescribedTimer>().Should().Contain(writeMembers,
			because: "every write member reads back in its write shape");
	}

	[Test]
	[Description("clio checks the messageStart block's keys before sending it and TYPES the describe block; its create, modify and modify-as-new-version floors are a version number only, so a later cut from a package tree that lacks the message start sources would satisfy that number while refusing the block. This probes the archive for the build token and for the block on each NAMED contract type; the block's own members are those of the message wait and throw.")]
	public void BundledArchive_ShouldDeclareTheMessageStartWireNamesClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();

		// Act & Assert
		archive.Should().Contain("MessageStart = \"messagestart\"",
			because: "ManagerMap resolves this build token, and the contracts advertise it as messageStart");
		DeclaresMemberOn(archive, "ProcessElementDescriptor", "messageStart").Should().BeTrue(
			because: "create-business-process and addElement send the block on this member");
		DeclaresMemberOn(archive, "ProcessElementUpdateDescriptor", "messageStart").Should().BeTrue(
			because: "setElement sends the block on this member; without it the server refuses the rename");
		DeclaresMemberOn(archive, "DescribeProcessElement", "messageStart").Should().BeTrue(
			because: "DescribedElement.MessageStart reads the block off this member");
	}

	[Test]
	[Description("clio checks the five intermediate-event blocks' keys before sending them, renames an element through setElement's caption, and TYPES the describe blocks, the read-only eventSubProcess included; its create, modify and modify-as-new-version floors are a version number only, so a later cut from a package tree that lacks the intermediate-event sources would satisfy that number while refusing the blocks. This probes the archive for the five build tokens and every block wire name clio sends, each on its NAMED type, and holds the describe DTOs' own JSON names equal to the server's DataMember names.")]
	public void BundledArchive_ShouldDeclareTheIntermediateEventWireNamesClioReads() {
		// Arrange
		string archive = ReadBundledArchiveAsText();
		string[] blocks = ["timerWait", "signalWait", "signalThrow", "messageWait", "messageThrow"];
		string[] buildTokens = [
			"TimerWait = \"timerwait\"", "SignalWait = \"signalwait\"", "SignalThrow = \"signalthrow\"",
			"MessageWait = \"messagewait\"", "MessageThrow = \"messagethrow\""
		];

		// Act & Assert
		foreach (string token in buildTokens) {
			archive.Should().Contain(token,
				because: "ManagerMap resolves this build token, and the contracts advertise it in camelCase");
		}
		foreach (string block in blocks) {
			DeclaresMemberOn(archive, "ProcessElementDescriptor", block).Should().BeTrue(
				because: $"create-business-process and addElement send '{block}' on this member");
			DeclaresMemberOn(archive, "ProcessElementUpdateDescriptor", block).Should().BeTrue(
				because: $"setElement sends '{block}' on this member; without it the server refuses or drops the update");
			DeclaresMemberOn(archive, "DescribeProcessElement", block).Should().BeTrue(
				because: $"DescribedElement reads '{block}' off this member");
		}
		DeclaresMemberOn(archive, "ProcessElementUpdateDescriptor", "caption").Should().BeTrue(
			because: "setElement renames an element through elementUpdate.caption");
		DeclaresMemberOn(archive, "DescribeProcessElement", "eventSubProcess").Should().BeTrue(
			because: "DescribedElement.EventSubProcess reads the read-only block off this member");
		foreach (string member in new[] {
				"value", "unit", "processParameter", "sourceElement", "sourceElementParameter", "expression" }) {
			DeclaresMemberOn(archive, "TimerWaitDescriptor", member).Should().BeTrue(
				because: $"the timerWait key set sends '{member}'");
		}
		foreach (string member in new[] { "name", "entity", "on", "changedColumns", "recordId" }) {
			DeclaresMemberOn(archive, "SignalWaitDescriptor", member).Should().BeTrue(
				because: $"the signalWait key set sends '{member}'");
		}
		DeclaresMemberOn(archive, "IntermediateEventNameDescriptor", "name").Should().BeTrue(
			because: "the signalThrow, messageWait and messageThrow key set sends 'name'");
		// Read off the DTOs' own [JsonPropertyName]s, not a hand copy: a misspelt name would push the value into the
		// overflow bag, where it still round-trips to the caller while the typed property stays null.
		JsonWireNames<DescribedTimerWait>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeTimerWaitInfo"),
			because: "DescribedTimerWait declares exactly the members the server's DescribeTimerWaitInfo emits");
		JsonWireNames<DescribedSignalWait>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeSignalWaitInfo"),
			because: "DescribedSignalWait declares exactly the members the server's DescribeSignalWaitInfo emits");
		JsonWireNames<DescribedIntermediateEventName>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeIntermediateEventNameInfo"),
			because: "DescribedIntermediateEventName declares exactly the members the server's name block emits");
		JsonWireNames<DescribedEventSubProcess>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeEventSubProcessInfo"),
			because: "DescribedEventSubProcess declares exactly the members the server's DescribeEventSubProcessInfo emits");
		JsonWireNames<DescribedNestedElement>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeNestedElement"),
			because: "DescribedNestedElement declares exactly the members the server's DescribeNestedElement emits");
		JsonWireNames<DescribedNestedFlow>().Should().BeEquivalentTo(
			BundledProcessBuilderSource.DataMemberNames(archive, "DescribeNestedFlow"),
			because: "DescribedNestedFlow declares exactly the members the server's DescribeNestedFlow emits");
		JsonWireNames<DescribedNestedFlow>().Should().Contain(["kind", "condition", "branchesOnActivityResult", "label"],
			because: "an inner flow reads back its kind, condition, activity-result flag and label as a top-level flow does");
	}

	// The [JsonPropertyName] of every property of a describe DTO; the [JsonExtensionData] bag has none.
	private static IReadOnlyList<string> JsonWireNames<T>() =>
		[.. typeof(T).GetProperties()
			.Select(property => property.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name)
			.Where(name => name is not null)];
	#endregion

	#region Nested types: Fixtures for the requirement collector

	// Deliberately local to this fixture rather than reusing a production options type: these exist to
	// exercise the COLLECTOR's two arms independently of which declaration form the product happens to use
	// today, so they keep working when that changes.
	private sealed class PropertyLevelRequirementFixture {

		[RequiresPackage(BundledPackages.ProcessBuilderPackageName, "9.9.9.9")]
		public bool GatedOption { get; set; }

	}

	[RequiresPackage(BundledPackages.ProcessBuilderPackageName)]
	private class ClassLevelRequirementFixture { }

	private sealed class DerivedFromClassLevelRequirementFixture : ClassLevelRequirementFixture { }

	private sealed class OtherPackageRequirementFixture {

		[RequiresPackage("cliogate", "2.0.0.42")]
		public bool GatedOption { get; set; }

	}

	#endregion
}
