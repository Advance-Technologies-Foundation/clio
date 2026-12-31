# Custom components on mobile pages validation

- Unit, manifests and scanner (`clio.tests/Command/MobileModules`): versions, absent fields, unusable manifests, links,
  network paths, `mcp-http`, nested elements.
- Unit, save (`PageUpdateCommandCustomComponentTests`): new, stored and inherited types; both refusals; `validate=false`;
  a missing checker; dry run in both modes, also when the stored page cannot be read.
- Unit, MCP (`CustomMobileComponentToolTests`): `validate-page`, per-page confirmation in `sync-pages`, argument binding,
  `get-component-info` list and detail.
- Unit, arguments (`PageToolUnknownArgumentTests`): misspelled arguments of the three page tools; an argument on the
  wrong level of `sync-pages`, where a bad page does not stop the batch and a bad call saves nothing.
- MCP E2E (`CustomMobileComponentToolE2ETests`): all four tools without an environment, the saves over a loopback stub.
