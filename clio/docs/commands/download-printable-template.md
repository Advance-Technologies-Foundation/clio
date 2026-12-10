# download-printable-template

Save the `.docx` template of an **MS Word** printable (`SysModuleReport`) to a new file.

```sh
clio download-printable-template -e dev --printable-id 4f41bcc2-7ed0-45e8-a1fd-474918966d15 --file-name ./Invoice.docx
```

| Argument | Required | Meaning |
|---|---|---|
| `--printable-id` | Yes | Id of the MS Word printable (`SysModuleReport.Id`), a GUID. [`list-printables`](list-printables.md) prints it as `templateId`. |
| `--file-name` | Yes | Destination path including filename, in an existing directory; must not exist. Relative CLI paths resolve from the current directory. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

The command never overwrites: an existing destination or a missing directory is refused before
any request. The answer is read up to 50 MB; a larger one is not downloaded.

- A printable whose template is empty (it has no template, or it is not an MS Word printable)
  fails with an error naming the printable.
- An answer that does not start with the ZIP (`PK`) signature — for example a login page — is
  refused with its first 80 characters quoted. No file is written.

Success prints a receipt, never the file content:

```json
{"file-name":"/absolute/path/Invoice.docx","byte-count":24576,"format":"docx","sha256":"<lower-case hex>"}
```

## MCP

The `download-printable-template` tool is a long-tail tool: read its contract with
`get-tool-contract` and dispatch it through `clio-run`. Arguments: `environment-name`,
`printable-id` and a local absolute `file-name` on the MCP server host (a network share or a device path is refused). It creates a local file, so it
is not read-only, and it is not destructive because it never overwrites. The result carries
`exit-code`, `execution-log-messages`, `file-name`, `byte-count`, `format` and `sha256`.

## See also

- [`list-printables`](list-printables.md) — find the printable id
- [`upload-printable-template`](upload-printable-template.md) — replace the template
- [`generate-printable`](generate-printable.md) — generate the document for a record

- [Clio Command Reference](../../Commands.md#download-printable-template)
