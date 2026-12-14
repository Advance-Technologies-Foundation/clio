# generate-printable

Generate an **MS Word** printable for one record and save the document to a new file.

```sh
clio generate-printable -e dev --printable-id 4f41bcc2-7ed0-45e8-a1fd-474918966d15 --record-id 0e743480-1c2d-4b5e-9f60-7a8b9c0d1e2f --file-name ./Invoice-0001
```

| Argument | Required | Meaning |
|---|---|---|
| `--printable-id` | Yes | Id of the MS Word printable (`SysModuleReport.Id`), a GUID. [`list-printables`](list-printables.md) prints it as `templateId`. |
| `--record-id` | Yes | Id of a record of the printable's entity, a GUID. |
| `--file-name` | Yes | Destination path including filename, in an existing directory; must not exist. The format (`.docx` or `.pdf`) comes from the document, not from the extension. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

The printable must exist and be an MS Word printable, and the record must be found in the
printable's entity (its `SysEntitySchema`, else its module's entity), read with the user's rights:
for a record that does not exist or belongs to another entity the report service would answer
with a document whose fields are all blank, so the command refuses before generating. A printable
with neither entity is generated without this check. The command calls `ReportService`
`CreateReport` and then `GetReportFile` in the same session. `GetReportFile` consumes the report
key, so it is called once and never retried.

The printable's `ConvertInPDF` is passed on: the result is a PDF only when the environment has a
PDF converter, otherwise a `.docx`. The format is decided by the document's signature (`PK` is
docx, `%PDF` is pdf), not by the `--file-name` extension. Any other answer fails with its first
80 characters quoted, and no file is written. The answer is read up to 50 MB.

The destination rules are those of [`download-printable-template`](download-printable-template.md):
an existing destination or a missing directory is refused before any request, and nothing is
overwritten.

Success prints a receipt, never the file content:

```json
{"file-name":"/absolute/path/Invoice-0001","byte-count":31744,"format":"pdf","sha256":"<lower-case hex>"}
```

## MCP

The `generate-printable` tool is a long-tail tool: read its contract with `get-tool-contract` and
dispatch it through `clio-run`. Arguments: `environment-name`, `printable-id`, `record-id` and an
local absolute `file-name` on the MCP server host (a network share or a device path is refused). The result carries `exit-code`,
`execution-log-messages`, `file-name`, `byte-count`, `format` and `sha256`.

## See also

- [`list-printables`](list-printables.md) — find the printable id
- [`upload-printable-template`](upload-printable-template.md) — replace the template
- [`download-printable-template`](download-printable-template.md) — save the current template

- [Clio Command Reference](../../Commands.md#generate-printable)
