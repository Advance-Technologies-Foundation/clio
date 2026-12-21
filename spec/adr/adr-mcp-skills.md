# Serve a fixed skill package from the MCP host

Accepted for the opt-in preview in #2163. [SEP-2640](https://modelcontextprotocol.io/extensions/skills/overview)
requires discovery and direct lookup plus resource reads. Use the centrally pinned 2.4.1
C# SDK and its matching experimental Skills package for all three and for manifest generation.
Keep the preview off by default. Register at startup in the shared stdio and HTTP builder,
outside the worker process. Modern clients use discovery (2026-07-28 or later). Skills are
host metadata, never tool calls relayed to the 2024-11-05 worker. Keep legacy initialization
and tool routing intact. Do not advertise optional directory reads. The manifest lists every file.

Embed an explicit pair of Markdown files from Command/McpServer/Skills in the clio assembly.
Only a clio release changes these instructions. No directory walk, user profile, network download
or installation is needed. The first workflow interprets the existing settings health report.
Do not mirror the separately versioned toolkit or knowledge library. An embedded skill is limited
to a workflow bound to a clio tool contract and released with clio, as this one is bound to
check-settings-health. General Creatio guidance stays in clio-knowledge, which has its own release
train; a skill points to get-guidance instead of copying an article. Keep install-toolkit for
clients without Skills support. Adding another workflow requires reviewing its files and testing
their manifest. Disable the flag and restart to remove the extension.
