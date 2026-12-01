---
description: since ENG-103023 every successful create/modify/new-version/set-active read the process back (except a create/modify of a process that CALLS another one when no guard needs the read, ENG-103165, because the read pins its sub-process parameters) (modify and new-version also read the graph BEFORE the write, set-active only the version standing) to return a summary + capped change list; describe without a mode answers with the summary once the full reply would pass 18000 bytes on the wire - an explicit mode=full is the old reply plus additive members (versions[].modifiedOn)
applies-to:
  - clio/Command/ProcessModel/ProcessDigest.cs
  - clio/Command/ProcessModel/ProcessWriteDigest.cs
  - clio/Command/ProcessModel/ProcessReplyPager.cs
  - clio.mcp.e2e/Support/Mcp/DescribedProcessGraph.cs
  - clio/Command/ProcessModel/IProcessDescriber.cs
  - clio/Command/ProcessModel/IProcessVersionLibReader.cs
  - clio/Command/DescribeProcessCommand.cs
  - clio/Command/McpServer/McpResultSize.cs
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Command/ModifyBusinessProcessCommand.cs
  - clio/Command/ModifyProcessAsNewVersionCommand.cs
  - clio/Command/SetActiveProcessVersionCommand.cs
  - clio.tests/Examples/ProcessDescribe/ReviewChain.full-reply.pre-ENG-103023.json
ticket: ENG-103023, ENG-103165
date: 2026-10-13
---

**What is true** — a successful process write logs one extra info line, `{"summary":{...},"changes":{...}}`:
the `describe-business-process mode=summary` shape of the saved version (version standing included) plus
elements/flows/parameters added, removed and changed, each list capped at 25 with a `<list>Omitted` count.
To produce it the write commands describe on EVERY success, not only when a configuration guard asked for
it: create reads once (the guards' read-back is reused), modify and modify-as-new-version read the graph once
before and once after, set-active reads the version standing only before the write, then the target and the
previously active version after it. Every read after a write is best-effort: one describe attempt on a short
timeout, and version facts on `ProcessVersionLibReader.BestEffortReadBudget` (3 s) instead of the 10 s default.
A failed read becomes one warning or `changesUnavailable`, never an exit code.

The one exception (ENG-103165): create and modify do NOT read back a process that carries a sub-process element
(in the descriptor, in an `addElement`/`setElement`, or in modify's read before the write and not removed by a
`removeElement` of the same edit) unless a configuration guard or the process-parameter binding check needs the
read. They log `ProcessWriteDigest.CallerNotReadBack` as info instead of a digest. A modify whose read before the
write FAILED cannot tell whether the process is a caller, so it is treated as one (log
`ProcessWriteDigest.PossibleCallerNotReadBack`): a lost summary costs less than a pinned caller. A describe returns the
server's cached schema instance (`ProcessSchemaRepository.LoadForDescribe` -> `FindInstanceByName`/`ByUId`), the
first read builds it with the callees' parameters of that moment, and only a save of the caller drops it - so a
read-back right after the write pins the caller, and a parameter a callee gains afterwards is missing from every
later describe of the caller (`inSync: false`). Measured on the Sales+Marketing+Service bundle sandbox with
CrtProcessBuilder 1.6.6.96: skipping only the CALLERS' create read-back made both
`DescribeBusinessProcess_Should_ShowANewCalleeParametersCaption` cases pass, skipping only the callee's left them
red, and skipping modify's two reads changed nothing. The read BEFORE a modify pins nothing, since the save drops
the instance it built. Any other read of the caller before the callee changes - an agent's own describe included -
pins it the same way; see `docs/knowledge/platform/subprocess-insync-depends-on-the-schema-instance.md`.
modify-as-new-version and set-active still read back every version they write.

`describe-business-process` without `mode` returns the full graph prefixed with `"mode":"full"` when that
reply - the serialized command result, the text the agent reads (`McpResultSize.OfCommandReply`, the same
layer `McpResultSize.Of` measures for every tool) - is at most 18000 bytes; otherwise the summary, held to
3072 UTF-8 bytes with its `mode`/`fullChars`/`more` envelope. The graph is an escaped string inside that
result, so each quote and backslash costs two bytes and a graph's character count understates the reply
(the old 15000-character rule let a quote-heavy graph spill). An explicit `mode=full` is the old reply
plus additive members, at every size; `ReviewChain.full-reply.pre-ENG-103023.json` is that old reply,
committed as a baseline. Since ENG-108230 no describe reply is over the 18000 bytes, in any mode: a reply
that is - an explicit `mode=full` of a large graph, and equally `element=<name>`, `mode=process`,
`mode=versions` - is served in PARTS (`ProcessReplyPager`, `DescribeProcessCommand.BuildPagedReply`). The
command writes two info messages: a marker,
`PART k/N of <mode=full|element=X|...>: the next message is a slice of the reply (<total> chars in all, checksum <c>) ... Next call: describe-business-process environment-name=<e> process-name=<p> mode=full part=<k+1>.`,
and right after it a slice of the exact reply text. (An argument-alias warning, when there is one, comes before
the marker, and the parts are cut with room for it.) A call that named no environment (credential passthrough) gets
`part=<k+1>, with the same connection arguments as this call.` - the URI and credentials are never written
into the marker, and without that clause the spelled call cannot run. The marker's checksum hashes the reply TEXT, not the
process: `ProcessDigest.Checksum` ignores layout and captions by design, so an element moved between two part
calls would keep it while shifting every cut. On a credential-passthrough request the MCP boundary scrubs each
message separately, so the command scrubs the whole reply BEFORE cutting it (`RedactReply`); cut first, a
redacted value would change a slice's length or lie across two parts unredacted. The slices of parts 1..N appended in order ARE the unpaged reply,
character for character; a slice is not JSON on its own. A part ends after an array item's comma when one
lies within the last 128 characters that fit (`ProcessReplyPager.MaxBoundarySlackChars`) and is cut hard
(never through a surrogate pair) otherwise; the slack is that small because ending on the last whole ELEMENT
left parts 2.5 KB short and made the 34 KB graph of the measured run three calls instead of two. Without a mode a graph over the line is still the summary, which now also carries `fullParts`.
The summary-for-an-explicit-full design this replaced (`fullOverBudget`, 2026-11-30) broke five stand e2e
tests that read the graph through `mode=full`, made a 4-element read cost 9 calls in CAADT build 16385358,
and would trip the CAADT guardrail (more than 10 consecutive calls of one tool) on any 11-element process;
its `mode=process` also dropped method source that MCP offers nowhere else. A reader that parses ONE part
of a multi-part reply gets a JSON error or, worse, nothing it recognises: read every part
(`DescribedProcessGraph.ReadAllPartsAsync` in clio.mcp.e2e).

The checksum leaves out the culture-resolved members clio reports: captions, descriptions, flow labels,
display values, branch result captions (`results`), page and email texts (`recommendation`, `hint`,
`subject`) and every member named `...Caption` or `...Display`. The post-write reads use the profile culture
(the flow-label guard needs it), a describe defaults to en-US, and hashing that text made the two disagree on
every non-en-US profile. A localizable constant inside an element parameter's `value` is still hashed as read.
A caption-only edit keeps the checksum; the change list still reports it. A version-facts read that misses
its 3 s budget surfaces as a `versionReadWarning` that starts with "version standing not read; the summary
and changes still confirm the write", so it is not read as a reason to describe again.

**Why it is this way** — Copilot CLI spills any tool result over ~20 KB to a file, and in 35 CAADT runs agents
re-read a process right after writing it 41 times and parsed spilled describes with 169 shell calls. One read
inside clio is cheaper than the agent's full describe plus its spill handling. The checksum and the change
list ignore `position`/`size`/`geometry` because the server re-derives the layout on every structural edit, and ignore
the version-family facts because they change when a sibling is saved. They ignore a timer start's `timer.scheduled`
(ENG-91849) for the same reason as `tracing`: it is read from the platform scheduler, and it moves on every fire and
when the process is enabled or another version is activated while the schema does not.

**What breaks if you ignore it** — measuring the threshold in graph characters lets a quote-heavy graph spill
again. A unit test that asserts `Received(1).Describe` on modify now sees two calls (before without version
facts, after with them), and a test counting warnings over a describer substitute that returns `default` sees
a digest warning: give the substitute a readable process. Restoring the short-circuit "no guard, no
read-back" silently drops the digest, and the agent goes back to describing after every write. Removing the caller
exception makes every create of a caller pin it, so a caller described after its callee gained a parameter lacks it. Uncapping a
change list lets set-active between two very different versions spill the write reply by itself. Putting
captions back into the checksum makes every write on a non-en-US profile look like a change. Re-shaping the
explicit full reply breaks callers that pinned it and fails the baseline test; add members instead.
