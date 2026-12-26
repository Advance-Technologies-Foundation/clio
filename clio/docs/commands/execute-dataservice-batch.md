# execute-dataservice-batch

Write 1–100 explicit records in one native DataService BatchQuery request. Existing single-record commands remain available. Each operation targets a schema and record UUID; update/delete cannot use broad filters.

```shell
clio execute-dataservice-batch -e development --input operations.json
```

The input file is a JSON array:

```json
[
  {
    "operation": "update",
    "schema-name": "Contact",
    "record-id": "11111111-1111-1111-1111-111111111111",
    "values": { "Name": { "data-value-type": 1, "value": "Sample contact" } }
  }
]
```

An operation takes only `operation`, `schema-name`, `record-id` and `values`, and each value only `data-value-type` and `value`. Any other key, such as a column put next to `values` or inside another column's value, refuses the whole batch before any request: `Nothing was sent: … put column values inside values. Unknown keys: operations[3] has 'Price'.` The message names the places by the operation's zero-based index and the keys, never a value: the first ten keys in all, then how many more there are. Nothing of the batch is written, including its valid operations; move the columns into `values` and send the batch again. A caller can check this before the call: `get-tool-contract` publishes the JSON schema of one operation under `items` of the `operations` property, with `additionalProperties: false`.

Operations are `insert`, `update`, or `delete`. Insert/update require 1–50 values; delete has no values. `Id` comes from `record-id` and cannot appear in values. Supported scalar DataService types: 0 UUID; 1–3 text; 4 integer; 5 decimal; 6 money; 7 datetime, 8 date and 9 time strings; 10 lookup UUID; 11 enum integer; 12 boolean. JSON null clears a value where the platform permits it.

Pass a datetime (7), date (8) or time (9) value as a plain string, in the shape `{"data-value-type": 7, "value": "2026-01-31T09:00:00.000"}`. DataService reads these parameters as JSON, so clio adds the JSON quoting and sends the text as a quoted JSON string. The example shows the shape of the value, not the accepted formats: clio does not parse the text, and which date, time and offset formats are accepted is decided by DataService. Only a full timestamp under type 7, as in the example, is confirmed on a site. A value that is already a JSON string literal (`"\"2026-01-31T09:00:00.000\""`) is sent as that literal, without any whitespace around it. A number, object, boolean or empty string under types 7–9 is refused before any request, with the column and the type in the message. Schema and column names must be identifiers. Input and encoded request are each limited to 200000 UTF-8 bytes.

The operations are sent in parts of 20, one native batch each, in input order, inside one call budget. The budget is clio's response deadline (`CLIO_MCP_RESPONSE_DEADLINE_SECONDS`, 45 seconds by default) less 5 seconds, at most 100 seconds and at least 15: 40 seconds by default, so a client that stops waiting at 60 seconds still gets the per-row report. Through MCP the tool runs in a per-call worker, which gets no deadline override, so the budget there is 40 seconds; a raised deadline applies where the tool runs inside the clio server. The budget counts from the moment the call reaches clio, so a wait for another call on the same environment comes off it. A site keeps working on a request after the client stops waiting, so records that start business processes can be saved after clio has given up; a part bounds what one timeout leaves open. An item that fails does not stop its part or the next one. A part with no usable answer stops the call: its rows are `unknown`, and the error names the timeout and its length and says the site may still be writing them. The rows after it are not sent and are reported as `failed` with the reason `not sent: part K timed out before it; send it again after the unknown rows are settled` (or `got no usable answer`, or `was answered without N of its rows`). A part waits at most 60 seconds or what is left less 10 seconds. A part starts only while at least 20 seconds, or 30% of the budget if more, are left; for the first part that is capped at the budget less one second, so even the shortest budget sends it. Only a wait for another call on the same environment can leave less than the first part needs; then nothing is sent and the reason names that wait. Rows not started for that reason, for a spent budget, or because the caller cancelled the call, are `failed` with a reason that says so and `send it again`: no earlier row is unknown then. A cancel takes effect before the next part; it does not abort the part in flight, and a cancelled call skips the read-back. After a part that left rows unknown, clio reads back the inserts of that part once, one select per object by `Id`: a row found is reported `completed`, with an error text saying the row is on the site, which does not prove this call wrote it; a row not found stays `unknown`, never "not written". Before resubmitting, read the rows back until two reads some seconds apart agree, then resend only the missing ones with the same `record-id`.

For example, 42 inserts where the site answers 19 of the first 20 rows come back as `completed-count` 19, `unknown-count` 1 and `failed-count` 22. Rows 0–18 are `completed`: saved, do not resend. Row 19 is `unknown`: it was sent and may be on the site, so read it back before resending. Rows 20–41 are `failed` with `not sent: part 1 …` and a diagnostic whose `write-attempted` is false: nothing was sent, so resend them. None of the three groups is merely "attempted".

The batch continues after item failures. Atomicity is not guaranteed. Each result includes the zero-based input index, record UUID, `completed`, `failed` or `unknown` state, optional rows affected and sanitized error. Aggregate counts describe only established outcomes. Missing or ambiguous native results are unknown; no retry is made. A zero-row successful update is reported as completed with zero rows affected, not proof the record exists. Results are platform acknowledgements, not independent readback. Verify affected records before resubmitting unknown items.

CLI exits zero only when every item completed. MCP uses `execute-dataservice-batch` through `clio-run` with `environment-name` and `operations`. The tool is destructive and non-idempotent. Writes use normal DataService permissions and listeners. Use native enrollment for sequence participant lifecycle changes; never manufacture Active participants or activities through generic writes.

Each item also includes optional `diagnostic` context with operation, entity, input index, write-attempt and transport boundaries, side-effect certainty and sanitized message. A failed native item retains unknown side effects even when its failed acknowledgement is certain. No HTTP status or offending field is guessed.
