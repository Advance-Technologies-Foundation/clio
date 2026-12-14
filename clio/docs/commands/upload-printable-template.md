# upload-printable-template

Upload an existing `.docx` file as the template of an **MS Word** printable (`SysModuleReport`).

```sh
clio upload-printable-template -e dev --printable-id 4f41bcc2-7ed0-45e8-a1fd-474918966d15 --file-name ./Invoice.docx
```

| Argument | Required | Meaning |
|---|---|---|
| `--printable-id` | Yes | Id of the MS Word printable (`SysModuleReport.Id`), a GUID. [`list-printables`](list-printables.md) prints it as `templateId`. |
| `--file-name` | Yes | Path to an existing `.docx` file. Relative CLI paths resolve from the current directory. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login options also apply. |

The file is sent in one request with the query shape the printable designer uses
(`WordReportingDesignService` `UploadReportTemplate`). The upload replaces the printable's
template on the environment; running it again with the same file gives the same result.

Requires **forms authentication**: the login and password of the environment must be registered
in clio. An OAuth-only environment is refused before any request. ClioGate is not required.

Checked before the request:

- the file exists and has the `.docx` extension;
- it is not empty;
- it fits the smaller of 10 MB and the `FileImportMaxFileSize` system setting (in MB; `0` means no limit);
- it starts with the ZIP signature.

Refusals from the environment name the cause:

- the environment did not accept the file as a valid `.docx` template, or a concurrent upload
  removed its temporary file (the platform cleans temporary upload rows globally) — run the upload again;
- the printable does not exist or is not an MS Word printable;
- the environment could not save the template (error code 405, which the platform returns for any
  failure of the save; the usual cause is that the user has no right to change printables);
- the file is too large — the message carries the environment's limit in MB.

Success prints a receipt, never the file content:

```json
{"file-name":"/absolute/path/Invoice.docx","byte-count":24576,"format":"docx","sha256":"<lower-case hex>"}
```

## MCP

The `upload-printable-template` tool is a long-tail tool: read its contract with
`get-tool-contract` and dispatch it through `clio-run`; it is marked destructive (it replaces the template on
the environment). Arguments: `environment-name`, `printable-id` and a local absolute `file-name` on the
MCP server host; a network share (`\\host\share`) or a device path is refused. The result carries `exit-code`, `execution-log-messages`, `file-name`,
`byte-count`, `format` and `sha256`.

## See also

- [`list-printables`](list-printables.md) — find the printable id
- [`download-printable-template`](download-printable-template.md) — save the current template
- [`generate-printable`](generate-printable.md) — generate the document for a record

- [Clio Command Reference](../../Commands.md#upload-printable-template)
