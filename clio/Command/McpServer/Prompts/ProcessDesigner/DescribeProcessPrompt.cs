using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Clio.Command.McpServer.Prompts.ProcessDesigner;

/// <summary>
/// Prompt that orients the agent to read an existing process and explain it in plain language using the
/// shared <c>process-modeling</c> guidance vocabulary.
/// </summary>
[McpServerPromptType]
[Description("Guides the agent to read an existing Creatio process with describe-business-process, then narrate what it does using the process-modeling guidance.")]
public static class DescribeProcessPrompt {

	/// <summary>
	/// Returns guidance for the read-and-explain flow.
	/// </summary>
	/// <param name="process">The process to explain (code, UId, or caption).</param>
	/// <param name="environmentName">The registered environment to read from.</param>
	/// <returns>The prompt text.</returns>
	[McpServerPrompt(Name = "describe-business-process")]
	[Description("Returns the read-and-explain flow for an existing Creatio process.")]
	public static string DescribeProcessGuidance(
		[Description("The process to explain — its code, UId, or caption.")]
		string process = null,
		[Description("The registered clio environment to read from.")]
		string environmentName = null) =>
		$"""
		Explain what the existing Creatio process {process ?? "<code/uid/caption>"} does
		(environment: {environmentName ?? "<environment-name>"}).

		1. Call `describe-business-process` with `environment-name` and exactly one of `process-name` /
		   `process-uid` / `process-caption`. It returns a STRUCTURED graph: `elements`
		   (name, uid, caption, type, buildType, userTaskName, parameters; `signal` for a signal start, `timer` for a
		   timer start, and a
		   configuration block for a configured element - `email`, `readData`, `changeData`, `addData`,
		   `deleteData`, `openEditPage`),
		   `flows` (name, source, target, kind, `label`, `geometry`, and on a branch its `condition` plus
		   `branchesOnActivityResult`, `results` and `resultsActivity`), and process `parameters` (a merged one
		   reports `mergeFrom` instead of its formula, and replays as is) — not raw
		   metadata. A graph whose reply would exceed 18000 bytes comes back as `mode: summary` (elements, flows as
		   `from -> to`, start signals, start timers, parameters - a merged one with its `mergeFrom` - version, checksum, warnings) unless you
		   pass `mode: full`; ask
		   `element: <name>` for one element in full, which is usually what a narration step needs.
		   When the reply carries `warnings` (every mode but `versions` reports them), read them before the values:
		   they say what limits this answer, for example that the process was read from its generated class, so a
		   value can be older or less complete than the saved one. An edit whose save answered success and that is
		   missing in such an answer is saved: do not repeat it. No `warnings` key means the server reported none; an
		   older CrtProcessBuilder never reports any.
		   Each element also carries its diagram placement as `position` (the shape's TOP-LEFT corner) and
		   `size`; each flow carries `geometry` - `start`, `points[]`, `end`, `exitSide`, `entrySide` - which
		   is where the connector runs and the only way to answer a question about the PICTURE. Read `size`
		   whenever you reason about rows: elements of different heights share a row by its CENTRE line, so
		   `position` alone cannot be inverted into one. All three are READ-ONLY - no create/modify argument
		   carries them, and the server re-derives the layout on every structural edit. It also reports the
		   version standing: `version`, `isActiveVersion`, `activeVersionName`, `activeVersionSchemaUId` and
		   the `versions[]` family.
		   A `preconfiguredPage` element also carries its `preconfiguredPage` block: the page it shows, its
		   completing `buttons`, and `dataSources[]` — where `parameter` names the element parameter that
		   receives the id of the record the page saved, the handle later steps map from. The page's own
		   parameters are in the element's `parameters`, set or not; an older CrtProcessBuilder
		   lists only those with a value, so a missing one there is not proof that the element lacks it. Read `inSync` and `shadowedPageParameters` there too: `inSync: true` means "nothing
		   left to synchronize", not "the element carries every page parameter".
		   A `fileProcessing` element (the designer's "Process file") carries its `fileProcessing` block: the ONE
		   group present is its variant (`attachments` for Object attachments - which record's files it reads, how
		   many and in what order; `report` for Generated report - which printable, for which record, how its files
		   are named; `files` for Process parameter - which files it copies), plus `action` and `saveTo`. Narrate it
		   in those terms. Its describe-only members (`actionStored`, `outputs`, `issues`, `report.caption`,
		   `report.convertToPdf`, `bindingLevels`, and each value source's `display`) are removed before
		   resubmitting; sent back, they are ignored with a warning. `bindingLevels` other than `both` or `itemOnly`
		   comes with an issue: `outerOnly` fails at run time, and with `none` the process cannot start.
		   `get-guidance name=process-files` owns the block.
		   A `webService` element (the designer's "Call web service") carries its `webService` block: the
		   `service` it calls (its name, the string the write side takes; `serviceUId` holds the stored UId), the
		   `method`, `timeoutSeconds` and `ignoreErrors`, and
		   `parameters` - every parameter the element stores, unbound inputs included, with its `tag` (the service
		   parameter), `direction`, `type`, nested `items` and the `required`, `bound` and `result` flags. Those
		   names are what a mapping addresses. `serviceResolved: false` means the call fails at run time, and so does
		   `methodResolved: false` - unless an issue says the service could not be read: then nothing was checked and
		   the outcome is unknown. Read `issues` for the rest. To resubmit, send the block back unchanged: `serviceUId`,
		   `serviceResolved`, `methodResolved`, `issues` and `parameters` are describe-only, ignored with a
		   warning. Four blocks do not replay as they are: a fractional `timeoutSeconds` (a timeout stored in
		   milliseconds) is refused - leave it out to keep the stored value, or send whole seconds; a block with no
		   `service` (`serviceResolved: false`) needs a registered service named again; a block of `service`
		   alone (nothing else stored) is refused as changing nothing; and a stored `method` whose letter case
		   differs from the service's spelling makes the block a retarget, not a no-op: it regenerates the element's
		   parameters and drops their input bindings, or is refused while anything reads them.
		   `get-guidance name=process-web-service` owns the block.
		   A `sendChatMessage` element (the designer's "Send chat message") carries its `chatMessage` block: `from`
		   (the channel) and `to` (the contact) in the shared value-source shape, `messageSource`, `template` (the
		   stored macro; `templateName` names it) or `message` (custom mode only - in template mode the designer's
		   copy of the template body is not reported), `ignoreErrors` (`false` means a failed send stops the process;
		   absent when the flag is bound to a parameter or a formula), `columnValues` set on the created chat, `outputs` (`SendStatus` - `Sent` or `Error` -
		   and `SendStatusDetails`, listed even when unmapped) and `issues` (what is left unconfigured). The block
		   resubmits unchanged: `templateName`, `outputs`, `issues` and each value source's `display` are describe-only,
		   ignored with a warning.
		   Ignore the `MessageType` and `Contact` entries `connections` may list for it and never replay them:
		   `setConnections` refuses this task. `get-guidance name=process-send-chat-message` owns the block.
		   A `callCreatioAi` element (the designer's "Call Creatio.ai") carries its `creatioAi` block: `agent` (the
		   Sub-agent's code, or the raw stored UId when it no longer resolves) and `agentUId`, `files` (each slot's
		   source in the write shape plus the describe-only `slot`, `bindingLevels` and `issues`), and the
		   describe-only `agentCaption`, `agentType`, `agentMode`, `agentStatus`, `found`, `selectable`, `inputs`
		   (each with whether it is bound), `outputs`, `results` (the status codes a branch takes), `inSync` with
		   `drift` (what a re-sync would change; a tagged parameter the Sub-agent does not declare is in `drift.extra`;
		   `drift.restamped` names declared parameters another process stamped, whose inputs the run time does
		   not send until a re-sync re-stamps them, so `inSync` is false while it is non-empty)
		   and `foreign` (untagged parameters the Sub-agent does not declare - every untagged one when the Sub-agent is
		   not found or cannot be read; an input among them is still sent at run time). A parameter whose name the
		   Sub-agent declares is in neither, whatever its tag: a re-sync adopts it.
		   `inSync` is null - absent from the output - when the Sub-agent is not found or cannot be read.
		   To resubmit the block, drop the describe-only members (sent back, they are ignored and named in a warning).
		   While `inSync` is false, the same `agent` sent back on a drifted element re-syncs it under the
		   `resync: true` reader guard (refused while something reads a parameter the re-sync removes or retypes);
		   to avoid that refusal send `files` alone - the incidental re-sync then runs only if nothing reads what it
		   removes or retypes, and is otherwise skipped with a notice.
		   A `files` entry with no source member (an empty slot, or a designer formula on the collection) is refused;
		   to keep such slots omit `files` - a list without that entry removes the slot (refused while something
		   reads that slot - then omit `files`), so tell the user first.
		   While `inSync` is absent, resubmitting the block changes only `files` (and binds `CopilotRootSessionId`)
		   and reports that the re-sync was skipped; a block with no `agent` means the element calls no Sub-agent:
		   without `files` its replay is refused ("specifies nothing to change") - select a Sub-agent with `agent`.
		   `get-guidance name=process-call-creatio-ai` owns the block.
		   An intermediate event carries the block named after its type: `timerWait` (`value` with `unit`, or ONE
		   source giving seconds; an empty block is a timer with no wait of its own, whose offset a script assigns -
		   send it back unchanged), `signalWait` (`name` for a custom signal, or `entity`, `on`, `changedColumns` and
		   `recordId` for a record wait, plus the describe-only `entitySchemaUId` and `recordId.display`), and
		   `signalThrow`, `messageWait`, `messageThrow` (`name`). A wait is not a start: it is never listed in
		   `startSignals` or `startTimers`. `get-guidance name=process-intermediate-events` owns the five blocks.
		   A `timerStart` element (the designer's "Start timer") carries its `timer` block in the write shape plus the
		   describe-only `storedCron` (the cron as stored), `designerKind` (the stored kind, only when the cron does
		   not match it) and `scheduled`: `state` is `scheduled` with `nextFireTimeUtc`, or why the platform will not
		   run it - `processDisabled`, `notActiveVersion` (with the active version's next run), `staleTrigger` (a
		   re-save fixes it), `noJob` or `schedulerUnavailable`. Report a timer that is saved but not scheduled, by
		   its state: under `processDisabled` (`set-business-process-enabled` enables it, only on the user's yes) or
		   `noJob` it never fires; under `staleTrigger` the stored trigger still
		   fires on its old schedule until a re-save; under `notActiveVersion` the active version runs its own timer.
		   A message start (`buildType` `messagestart`) carries its `messageStart` block (`name`, absent when none is
		   set - such a block is refused when sent back, so give it a name). It is a second entry of a running instance, continued by a same-name `messageThrow` of the same run: it
		   does not start the process, so never narrate it as "runs when a message arrives". Inside an event sub-process
		   it has no `buildType` and is read-only; so is one on a CrtProcessBuilder too old to build it.
		   `get-guidance name=process-intermediate-events-details` owns the message start.
		   An event sub-process carries the read-only `eventSubProcess` block: its nested `elements` (`name`, `type`,
		   `buildType`, `caption`, and `message` or `signal` on a message or custom signal event) and the `flows`
		   between them by nested name, each with its `kind`, its `branchesOnActivityResult` and, when set, its `condition`
		   and `label`, as on a top-level flow.
		   The summary gives only their count (`nested`); `element=<name>` gives the block. On a message start, throw or
		   wait of the main diagram it gives the message name (`message`).
		   A `sendEmail` element's `email.attachments` lists one entry per attachment row, in the write shape of
		   `email.attachments` plus the describe-only `slot`, `bindingLevels` and `issues`: narrate which files each
		   row attaches, and read its `issues`, which name a row that fails or surprises at run time.
		2. CHECK `isActiveVersion` BEFORE narrating anything. Every saved version is a separate schema with
		   its own name, so resolving by `process-name` returns the family ROOT — and on a versioned process
		   that is NOT what the runtime executes. Three outcomes: true, narrate this graph; false WITH an
		   `activeVersionSchemaUId`, describe again by that UId and narrate THAT graph; false or absent
		   WITHOUT one, there is nothing to redirect to — read `versionReadWarning`, say the version standing
		   is unknown, and do NOT fall back to the graph you hold or assume the process is unversioned. The
		   warning can also arrive beside fields that WERE established, so read it even when values are
		   present.
		3. Call `get-guidance` name `process-modeling` for the element catalog + connection-rule vocabulary.
		4. Narrate, in plain language, the trigger (start event), the ordered steps (follow the flows by
		   source/target), each activity's purpose, and any branches (gateways / conditional flows). State
		   which version you read, and say so explicitly when it is not the active one.
		An `openEditPage` block tells you which page the step opens, for which object and record type, whether the
		user ADDS a record (with the values pre-filled for them) or EDITS an existing one (and which), the
		recommendation shown on the page, and when the step counts as complete. Narrate it in those terms rather than
		by parameter name. An `Activity` it adds is a Task whatever the record type says, unless the pre-filled values
		set its column `Type`. One read-back caveat worth stating if you see it: the block can report pre-filled values
		AND a record together, because the runtime applies stored values in either mode — that combination cannot be
		written through the tool, so flag it as something a human configured by hand.
		Reading a branch takes three fields, and they can disagree. `condition` is the stored expression,
		reported whenever the flow carries condition TEXT — including on a flow whose `kind` is not
		conditional, where the platform drops it at generation time and it never runs. And when
		`branchesOnActivityResult` is true the branch is decided by which BUTTONS the preceding activity was
		completed with, not by the expression: the text is still shown, and the runtime ignores it entirely.
		`results` then names WHICH results select the branch, by the profile culture's caption (an approval's
		outcome code `Positive` / `Negative` / `Canceled` is the culture-independent name to write back), and `resultsActivity` the element
		whose results they are - usually the flow's source, but for a connector leaving a GATEWAY an element
		upstream of it, so narrate the activity `resultsActivity` names rather than assuming the source.
		Both are ABSENT on a package cut from a line that never carried them, which reads exactly
		like a formula branch - so an all-absent read is not evidence that no process here branches on a
		result; `branchesOnActivityResult` is the older field to fall back on.
		So never narrate a condition as "what decides this branch" without checking `kind` and
		`branchesOnActivityResult` first — on 337 of the 1 406 conditional flows in the shipped 7.8.0 corpus
		that reading would be wrong.
		`label` is the text the designer draws ON the connector, and it is the wording a human reader of the
		diagram actually sees — so narrate a branch by its label when it has one, and by its condition when it
		does not. It is also the field to READ BEFORE ANY WRITE that touches a flow: a label is a person's own
		wording, most flows that have one were labelled by hand, and a `setFlow` or `addFlow` carrying a
		`label` overwrites it silently. Report the label you found before proposing to change it. An ABSENT
		`label` is genuinely ambiguous and must not be reported as "this flow has no label": the server omits
		the key both when the flow carries none and when the environment's `CrtProcessBuilder` PREDATES
		the label member and cannot report one at all. A version NUMBER cannot tell those apart - clio already
		refuses a package older than the one it ships, so a high number is no evidence the member is there. If
		NO flow in the process reports a label, treat the read as uninformative rather than concluding the
		process is unlabelled.
		Note: expressions (mapping formulas, filters) are returned RAW, not decoded into semantics — narrate
		structure, types, flow, and parameter sources; where a condition/filter is not decodable, say so
		explicitly instead of guessing. Among PARAMETER values, the ones decoded into names are a value that IS
		another element's output and a value reading ONE column of its record: they also carry `sourceElement` /
		`sourceElementParameter` (+ `sourceColumn` for the column form) — narrate them by those names ("the files
		read by ReadFiles", "the owner of the contact read by ReadContact"). A changeData
		value and a connection carry their own decoded sources, as the describe tool describes.
		""";
}
