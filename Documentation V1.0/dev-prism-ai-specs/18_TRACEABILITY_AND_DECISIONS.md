# 18 — Traceability, decisions and risks

## Owner-established direction vs proposed implementation defaults

The owner clarified that only DEV PRISM AI and its persistence run locally. ADO and Figma must be real online services reached through real remote MCP; a local MCP fixture is not an acceptable substitute. The presentation at IBM uses authorized synthetic DishRate assets, not employer data or branding. The owner also rejected new FE/BE unit and integration test suites as standard task deliverables and authorized documentation work before implementation. On 2026-11-25 the owner selected direct workspace access on a trusted single-operator workstation (no app accounts, sessions or pairing) and a separate native PostgreSQL database for the preview. Provider OAuth and scope remain required. The wider product vision (chat, controlled changes, coding agents, impact analysis) remains intact. The selected technical defaults below specify the baseline without asserting vendor capabilities or authorizing code work.

## Proposed ADR register

For the separately scheduled chat-led increment, the owner clarified that free-form messages should use the configured AI model rather than command matching or a planning form. Prioritize real conversation, then sourced reads in the conversation, then one controlled issue-to-draft-PR workflow. See the [product direction and UX proposal](../product-direction-and-ux.md). This sequencing does not change G0–G3 acceptance or imply approval of any source, write or coding target.

| ID | Decision | Rationale / alternative |
|---|---|---|
| ADR-01 | ASP.NET Core Minimal API on .NET 10 LTS; React + TypeScript + Vite | Backend owns policy and persistence; same-origin local SPA; no separate web server in packaged mode. |
| ADR-02 | Local PostgreSQL + EF Core/Npgsql; relational resources, versions and links | Atomic checkpoints and cross-project constraints; no graph DB, vector DB or cache service. Native PostgreSQL 17 and Compose are both supported local options; use a dedicated database and non-admin role. |
| ADR-03 | Remote MCP for required read ingestion, deterministic adapters without model calls | Mandatory for ADO Boards and Figma frame context. Auxiliary-only REST fallback needs a recorded approval; none assumed. |
| ADR-04 | Feature is first-class local entity | source tool navigation secondary; links evidence-based |
| ADR-05 | Lexical/graph context first; pgvector optional | test incremental value rather than assume savings |
| ADR-06 | Existing CLI, OpenCode candidate, Codex alternate | avoid building coding engine; provider compatibility gate |
| ADR-07 | Deterministic durable DAG scheduler | workflow state/recovery owned by product; optional framework later |
| ADR-08 | Separate approval for actual external diff and merge | explicit side effects and branch policy; no implicit auto merge |
| ADR-09 | Worktree/copy plus real sandbox | Git isolation not a security boundary |
| ADR-10 | Figma read core; write conditional/manual handoff | vendor auth, permission and safe version guard uncertain |
| ADR-11 | Immutable source versions + approved decision lifecycle | traceability, conflict rather than silent overwrite |
| ADR-12 | G0–G3 Local MVP; richer Watchtower, chat and coding after release | First prove live read, feature links and memory without AI/CLI dependencies. |
| ADR-13 | Laptop app with real remote services and synthetic online assets | No hosted DEV PRISM service, no employer data, no misleading fixture claims. |
| ADR-14 | English specs and UI, local dark-first shell | Maintain existing technical vocabulary and UX continuity. |
| ADR-15 | Single local worker, persisted runs and bounded status polling | Restart-safe without SignalR, separate worker or timed provider polling in MVP. Revisit for streaming chat or multi-worker deployment. |
| ADR-16 | Manual evidence and existing checks for MVP acceptance | Consistent task template, observable negative cases, no mandatory new FE/BE test suites. |
| ADR-17 | Remote source authority separate from approved local decisions | Imports cannot rewrite local policy. Unknown/denied/transient access states remain distinct. |
| ADR-18 | Trusted single-operator local workspace without app authentication | Retain loopback HTTPS, exact Host/port, browser Origin/Fetch Metadata and project scope. Simpler startup than transient pairing; no isolation from local processes or other OS users. Never expose it as a shared service; provider access and later external approvals stay separate. |
| ADR-19 | Separately requested auxiliary Figma REST preview with PAT | 2026-12-08: explicit read of one saved Design node via `GET /v1/files/:key/nodes` at `api.figma.com`. Show `Figma REST (PAT)` as provenance. No automatic fallback from MCP, import, write, or forwarding to AI. Does not satisfy the required remote MCP frame read. |
| ADR-20 | Public GitHub repository excerpts for Project Chat | 2026-12-08: use unauthenticated GitHub REST for the project’s configured public demo repository, independent of board OAuth. Check and pin the default branch commit; share bounded text excerpts only after the operator selects Repo code. No clone, runner, repo write, or change to the required MCP gates. |
| ADR-21 | Bounded rating coding pilot | 2026-12-08: one configured local fixture and one arithmetic-only edit proposed via the existing IBM profile. Rootless offline checks run on a fixed test contract. Branch creation requires review of the exact tested artifact. This does not validate the general CLI runner, arbitrary project builds, or remote GitHub writes. |
| ADR-22 | Approved GitHub snapshot coding with a Node test entry point | 2026-12-08: one configured public repository, exact default-branch commit, editable source and committed test entry point. The model returns a replacement for the source; the sandbox runs the original Node tests offline without installing packages. The operator reviews the diff and observed test count. No remote write or arbitrary package-script execution. |
| ADR-23 | Git transport for GitHub repository snapshots | 2026-12-08: supersedes ADR-20's REST transport. Use a temporary bare, shallow and filtered Git fetch over HTTPS for file excerpts and pinned coding inputs. An explicitly configured local Git credential helper can authenticate reads. GitHub Projects OAuth remains separate. |
| ADR-24 | Refresh `main` when drafting a DishRating feature | 2026-12-10: the saved repository check selects the repository; the current GitHub `main` SHA is pinned in each new feature plan. Execution and publication still reject a moved base. Other profiles retain their configured snapshot rules. |
| ADR-25 | Shared built-in model selector for ICA and all Coding Agents clients | The owner requested the same fixed list for both profiles, including when Cline or another non-OpenCode client is selected. Store the exact ID separately and preserve previously saved IDs outside the list for their original profile and client. The model is optional except for OpenCode; live model testing and Project Chat remain OpenCode-only. |
| ADR-26 | Explicit local DishRating preview lifecycle | Start and stop a workstation-configured rootless Podman pod for one project. Use offline build images, a dedicated internal network and a separate loopback browser origin. An explicit recovery action can start the existing Windows Podman machine and verify its rootless connection; it never stops, creates or reconfigures the machine. Does not enable arbitrary repository runtimes, cloud deployment or automatic machine start. See the [preview runbook](../local-app-preview.md). |
| ADR-27 | Active tracker is the Features entry point; chat publishes briefs only | Preserve the Prism feature and its evidence behind the linked issue. Show the Prism registry when no tracker is active. Accepting a brief may create the approved GitHub issue, but only a separate wizard approval can start implementation on that same feature and issue. |
| ADR-28 | Opt-in forward schema upgrade at startup for an existing dedicated Prism database | 2026-12-11: keep manual migration as the default; an operator may pin an existing PostgreSQL endpoint and opt in to applying strictly additive packaged EF migrations before listeners or workers start. Validate the EF history under a database lock and commit it with the DDL. Fail closed for incompatible history or non-additive migrations. No DB creation, reset, downgrade, or arbitrary script execution. See the [run instructions](../README.md#opt-in-automatic-upgrades-for-an-existing-prism-database). |
| ADR-29 | Confirmed reset of a dedicated demo project | 2026-12-11: replace the read-only inventory with one confirmation for an atomic deletion of Prism demo work items, dependent records and conversations. Scope remains explicitly configured; the reset makes no GitHub requests. See [demo reset](../local-demo-reset.md). |
| ADR-30 | Wizard-led GitHub Feature Delivery demo | 2026-12-12: owner authorized the audit improvements. For this demo, supersedes the chat-brief part of ADR-27: Ask Prism is informational and uses local context by default; the wizard handles new work and adopts saved briefs. Implementation does not write to GitHub. Publish, board update and merge have separate approvals; an open PR may be moved to `In Review`, a merged PR to `Done`. Figma is strictly read-only, optional in this demo, with no AI forwarding or silent transport fallback. Retain the local web client. G0–G3 and their Azure DevOps/Figma evidence requirements are unchanged. |
| ADR-31 | Opt-in read-only investigation in Ask Prism | Ask Prism can explicitly collect bounded evidence from the active project's registry, configured GitHub revision and recent history, and active board through GitHub Projects MCP. Show source links, partial coverage and failures independently of the model. The mode and model consent are separate; checking sources alone never contacts IBM. No Figma, arbitrary repository discovery, command execution by the model, or provider writes. Delivery actions stay in the wizard. |
| ADR-32 | Local Penpot API with one PC-wide sign-in and project-specific links | 2026-12-14: allow sign-in before choosing a file, following the GitHub Projects scope model instead of asking for a PAT per file. Verify the PAT against the fixed loopback instance, store it under Windows DPAPI, and reverify on the first status request after restart. Use it only for bounded metadata and statistics of a saved project file. No Penpot MCP, design writes, AI forwarding or substitute for required remote MCP evidence. See the [Penpot runbook](../local-penpot.md). |
| ADR-33 | Standalone Design feature workspace | 2026-12-14: the owner requested a design and brainstorming entry beside New feature. Save an operator-authored brief and optional canonical Figma/Penpot reference atomically, without a model, chat session, or implementation job. Review the exact issue and configured GitHub Projects destination separately, then publish under the existing demo allowlist. Retain the local brief and journal ambiguous writes; reconcile by issue identity rather than blindly recreating. Figma and Penpot editor handoff is manual; verified connections do not confer canvas-write permission. See the [Design feature runbook](../feature-design-brief.md). |
| ADR-34 | Reviewed Penpot canvas operations through local MCP | Extends ADR-33 for local Penpot. The official MCP plugin authorizes the editor session; the saved PAT verifies the API account and can resolve team identity. A Manager reviews the file, page, and layout before creating one frame, with no REST canvas fallback. Prism reads back through MCP and attaches the frame link to the feature. Implementation from that frame is optional and separately reviewed. Figma remains reference-only and G0's required remote proofs are unchanged. See the [current Design feature runbook](../../Documentation%20V2.0/10-design-feature-mcp-propunere.md). |
| ADR-35 | Reviewed GitHub cleanup and optional starter restoration for DishRating | 2026-12-15: extends ADR-29 with a separate opt-in action for the dedicated demo repository and board. The workstation Manager reviews open issues, PRs, active cards and, when configured, the pinned starter and current `main`. Restore through a new fast-forward commit, never a forced ref update. Verify the reviewed destination and GitHub outcome before clearing Prism work. Preserve connections, project configuration and Git history. Read back uncertain writes instead of repeating them. See the [current reset runbook and evidence](../../Documentation%20V2.0/05-pornire-si-operare.md#demo-reset). |
| ADR-36 | Local Grafana MCP with a service account token | 2026-12-16: the owner requested a local Grafana service and token-based MCP setup. Bind Grafana and the official Streamable HTTP MCP server to loopback. Use a Manager-only connection shared by the workstation, protected by Windows DPAPI. Verify with `search_dashboards`; no fallback to the Grafana HTTP API from Prism, no writes, and no datasource query tools. See the [Grafana runbook](../../Documentation%20V2.0/11-grafana-local.md). |
| ADR-37 | Project Monitoring and a local DishRating failure demo | Adds opt-in read-only Loki queries via Grafana MCP for one approved preview project. The staged local preview emits one synthetic error per click; the workstation relays only the event ID, timestamp, and fixed diagnostic, not arbitrary logs. Monitoring and Ask Prism resolve the same fixed project selector and time-bound Explore link. Grafana writes, generic datasource queries, and model forwarding are outside this demo. |
| ADR-38 | Repository explorer and reviewed folder commits | Browse the configured GitHub repository at a verified branch SHA. The workstation Manager may explicitly commit one `.gitkeep` to a new folder in the dedicated runner repository. Check path collisions and use GitHub's expected-head condition; never retry an uncertain write automatically. Code agent preferences remain a separate local settings tab. See [Code](../../Documentation%20V2.0/04-design-si-livrare.md#code-repo-și-reguli-de-proiect). |
| ADR-39 | Project development usage and cost estimates | Record each project-scoped IBM dispatch, including retries, with observed token counts when supplied. Link known features, attribute saved planning and design drafts, and report partial historical usage from persisted chat. Use project-managed USD rates per model, never infer a bill or send prompts, responses, or keys to the cost ledger. |
| ADR-40 | Visual iterations on existing features | A Manager can generate another draft from a saved feature and explicitly approve one new frame in Penpot or Figma Remote MCP. Require the exact destination and validated layout, preserve delivery plans, and reconcile uncertain writes without repeating them. See [Design feature](../../Documentation%20V2.0/10-design-feature-mcp-propunere.md). |
| ADR-41 | Preview the tested feature branch before publication | 2026-12-18: allow a Manager to run the saved, tested commit from the configured local delivery clone before a PR exists. Only the exact branch tip is eligible; an absent or moved branch fails without falling back to main or the working tree. Published deliveries still verify the open PR. Keep the rootless review pod and explicit publication and merge approvals. Recover truncated model edits with compact numbered ranges rather than requesting complete files. |
| ADR-42 | Optional integrations when creating projects | A Manager can approve a private personal GitHub repo with a linked private GitHub Project v2, a project in an editable local Penpot team, and a folder in a local Grafana organization. Check every selected destination before creating the Prism project. Record the request before provider writes and recover by readback. Save the confirmed GitHub Project as the active tracker without replacing a manual selection. Keep the broader GitHub setup grant in memory only; its reuse for tracker operations is scoped to the verified provisioned board. Scope Penpot canvas creation to the provisioned design project. |

| ADR-43 | Reviewed bulk branch deletion in Code | Manager-only exception for the dedicated demo repository, separate from the coding agent. Review up to ten exact branch heads, exclude the default branch, main/master and protected branches, then process the confirmed deletions serially with an exact expected SHA. Record one-use approval and outcomes locally, and reconcile before any further attempt. |
| ADR-44 | Opt-in cleanup of project provisioning resources | Keep local deletion as the default. The workstation Manager may separately review and confirm deletion of the verified GitHub, Penpot and Grafana resources provisioned for this Prism project. Scope the GitHub cleanup grant to the project and actor, journal checks and outcomes, and keep the local project on partial failure. Protected projects and manually attached targets are excluded. |
| ADR-45 | Project intelligence enabled by default | New projects and existing projects with no saved preference can prepare semantic comparisons. A project Manager can turn the function off, and an explicit workstation denial takes precedence. Previewing excerpts does not dispatch them. Sending the exact excerpt batch to IBM still requires explicit confirmation. |
| ADR-46 | Test and adjust feature deliveries before merge | The feature review pod runs the exact tested commit independently of the main preview, including on managed starter projects. A Manager can approve a scoped adjustment starting from that commit. Prism keeps the prior evidence in history and requires successful new checks, a separate approved push to the existing PR if present, and a separate merge review. |

ADR-01-03 and ADR-12-18 are the documentation baseline for the Local MVP. Vendor behavior is unverified until G0 evidence is recorded; later roadmap defaults remain provisional. For a change record alternatives, consequences, owner/date and affected requirements. For auxiliary fallbacks record the exact capability, alternate route, provenance label and what still does not qualify as a remote MCP read. Update linked contracts instead of maintaining competing versions.

## Requirement traceability

| Requirement | Spec | Roadmap | Acceptance |
|---|---|---|---|
| R01 setup | 03/04/06/12 | G0–G1 | M01/M09 |
| R02 ADO | 06 | G0/G2–G3, G6 writes later | M02/M05, T35 later |
| R03 Figma | 06 | G0/G2–G3, G8 writes later | M03/M10, T37 write later |
| R04 Repos/Git/PR | 06/10 | G2 auxiliary, G7 later | M10, T36 later |
| R05 Wiki | 06 | G2 auxiliary, G6 writes later | M10, T35 later |
| R06 feature explorer | 03/07 | G3 | M04/M07/M09 |
| R07 changes/graph | 03/05/07 | G2–G3 history, G4 graph later | M05/M06, T11/T33 later |
| R08 decisions | 05/07 | G3/G4 | M04/M07, T14 later |
| R09 monitoring | 08 | G4 after Local MVP | T15–T17 later |
| R10 chat | 09/17 | G5 | T18–T20 |
| R11 backlog | 02/09 | G6 | T22/T35 |
| R12 cross-system writes | 06/09 | G6 | T21–T24/T35 |
| R13 engine/preview | 10/12 | G7 | T25/T28/T31/T32 |
| R14 PR/merge | 10 | G7/G8 | T30/T36 |
| R15 parallel | 10 | G8 | T26/T27/T29 |
| R16 guard | 08/10 | G4/G7/G8 | T15/T28/T38 |
| R17 telemetry | 09/11 | G5/G7 | T33/T34 |
| R18 Figma write | 06 | G8 | T37/T39 |
| R19 recovery | 04/05/09 | G1/G6/G7 | T05/T22/T32 |
| R20 extensibility | 04/06/07 | G10 | adapter contracts |
| R21 benchmark | 13 | G10 | controlled experiment |

## Risk register and decision gates

| Risk | Impact | Mitigation / stop condition |
|---|---|---|
| Remote Azure DevOps MCP or client auth unavailable | required Boards read blocked | verify the remote service and account in G0; do not substitute local MCP or REST |
| Figma access/rate limit/custom client restrictions | required context or optional preview unavailable | scope and verify each read independently; use stale cache only for previously permitted data, never as proof of a new read |
| Later model incompatible with CLI | coding unavailable | SP-02 before G7, authorized alternate; keep the read/action product |
| ADO process/permissions differ | cannot create/transition/merge | discover fields, exact provider policy; no bypass; leave PR in review |
| Agent code executes malicious behavior | host or secrets exposed | mandatory verified sandbox and least credentials; block real coding if unavailable |
| Graph relations inaccurate | misleading impact | evidence, human review, stale/unknown, explicit link first |
| Semantic checks hallucinate | false blockers | candidate labels, deterministic finite checks, human confirmation |
| External writes partial or duplicate | inconsistent project | journal, optimistic version, reconciliation, approved compensation |
| Token cost higher than baseline | budget/time loss | no model browsing, explicit limits, measure, optional RAG only if justified |
| Too much scope before demo | incomplete product | P0-A first, P0-B next; parallel/Figma write stretch; prevalidated fallback |
| Live service outage | failed demo | fixture replay labeled, real receipts from rehearsal, no fake live calls |
| Confidential employer data | policy/legal risk | synthetic dedicated assets, policy approval before real usage |
| Exposing the single-operator workspace to other users or networks | local data disclosure or writes | trusted workstation only; no isolation of local processes, no LAN/public deployment; separate identity and isolation review before scope changes |

## Open verification and decision items

| ID | Close with | Effect while open |
|---|---|---|
| V-01 ADO remote MCP | Redacted proof of supported remote transport, approved auth and a live scoped Boards read. | Blocks ADO MCP acceptance. The locally hosted ADO MCP server and REST are not substitutes. |
| V-02 Figma remote MCP | Redacted proof of custom client access, scopes, real frame content and observable revision/coverage or documented absence. | Blocks Figma MCP acceptance if the core read fails. Preview is independent. |
| V-03 Companions | Separate results for Wiki, Repos and rendered preview; one recorded decision per requested fallback. | Core can proceed; no implicit fallback. |
| V-04 Host and toolchain | Pin exact .NET SDK, Node LTS, package/SDK and PostgreSQL versions after proving local startup and provider compatibility. | Pinned Windows toolchain, packaged HTTPS and PostgreSQL startup verified; provider compatibility and secure credential storage remain open. |
| V-05 Later tracks | Independent AI/CLI/merge/sandbox approvals and capability proof when those tracks are scheduled. | No effect on Local MVP. |

Do not include keys or high-sensitivity identifiers in chat or evidence. Record only approved, sanitized evidence and use the secure setup path for credentials.

## Evidence register (initial)

This pack defines the target, not completion of a gate. See the [local build and database evidence](../README.md) and [G0 provider evidence](../local-mvp-g0-evidence.md) for actual observations and blockers. Each roadmap completion must append actual evidence. Demo mockups are conceptual; names and numbers are illustrative.
