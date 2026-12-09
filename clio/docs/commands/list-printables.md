# list-printables

List the **MS Word** printables (`SysModuleReport`) of a Creatio environment with their ids.

```sh
clio list-printables -e dev --entity-name Contact
```

| Argument | Required | Meaning |
|---|---|---|
| `--entity-name` | No | Only the printables of this entity schema (for example `Contact`), attached directly (`SysEntitySchema`) or through their section module. Case-insensitive. Omitted: every MS Word printable of the environment. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

Read-only. One DataService query over `SysModuleReport`, filtered to the MS Word type; ClioGate
is not required. Printables are ordered by caption.

The CLI prints one line per printable:

```
Printable: Invoice | templateId: 4f41bcc2-7ed0-45e8-a1fd-474918966d15 | Entity: Contact | PDF: False | Card: True | Section: True
```

`Entity` is the directly attached entity, or the section module's entity when there is none.
When nothing matches, it prints `No printables found.` and exits 0.

`templateId` is the `--printable-id` that [`upload-printable-template`](upload-printable-template.md),
[`download-printable-template`](download-printable-template.md),
[`generate-printable`](generate-printable.md) and [`bind-printable`](bind-printable.md) take.

## MCP

The `list-printables` tool is a long-tail, read-only tool: read its contract with
`get-tool-contract` and dispatch it through `clio-run` with `environment-name` and the optional
`entity-name`. Its JSON result has `count` and `printables`; each printable carries `templateId`,
`printableCaption`, `convertInPDF`, `showInCard`, `showInSection`, `entitySchemaName` and
`moduleEntitySchemaName`. An empty list on success is a definitive answer.

- [Clio Command Reference](../../Commands.md#list-printables)
