# Demo reset review

This is a local, single-project **read-only** preview. Reset execution is not available. Opening or closing the review never changes Prism, Neon or GitHub.

## Enable the review

Set `DemoReset__ProjectId` to the single approved demo project GUID in the local Prism launcher or private workstation configuration. Leave it unset for other workspaces. In that project, go to **Delivery settings → Review demo reset**. The inventory counts features, user stories, chat conversations and messages, chat approval receipts, decisions, local board links and delivery plans. It flags queued or running sync or delivery work recorded in the database. The saved repository, if present, is reported as a local setting, not a verified GitHub target. Local board links are database records, not remote cards; the review does not inspect a GitHub Projects board.

`GET /api/v1/projects/{projectId}/demo-reset/preview` requires the configured project and local operator, and inherits the loopback HTTPS and origin restrictions. It returns `200` with a read-only inventory, `404` for an unconfigured or out-of-scope project, `403` for a rejected origin and `503` if the inventory cannot be read. No credentials or conversation text are returned. There is no mutation route or migration in this increment.

## Scope for the future confirmed action

The reset would clear the selected project's demo work items, their dependent records and chat history. It would keep the project, settings, connections, credentials, code, branches and pull requests. On GitHub, only issues verified as created by Prism for this demo may be closed. The reset will not delete GitHub issues or make any direct GitHub Projects changes, including card archival. A local feature link, title match or saved issue URL is not proof that Prism created the issue.

The exact dedicated repository must be confirmed before enabling execution. The operator must review the targets and confirm in the UI. The workflow must report GitHub and Prism/Neon outcomes separately and retain local evidence if a remote outcome is unresolved. Never run the live reset as a smoke test.
