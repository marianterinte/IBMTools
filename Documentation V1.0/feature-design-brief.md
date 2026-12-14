# Design feature

Open **Features → Design feature** from either the active tracker or the Prism registry. The brainstorming prompts are local: enter a name, describe the desired behavior, and optionally add up to four acceptance criteria. **Save brief in Prism** opens the new feature in the local registry. No AI request, provider write, branch or pull request is made by saving.

## Design reference

- **Attach existing design** accepts a link saved in the current project or a canonical Figma Design file/frame URL or local Penpot file URL. The feature keeps the normalized link, not a copy of the design. Prism never interprets the URL as a configurable network endpoint. It strips unrelated query parameters (including share tokens) and does not verify file access on save. Use the full Penpot editor address with team ID if the link needs to open the editor.
- **Create or edit in provider (manual)** opens a connected provider in a new tab. Use the provider to create or edit the design, then paste its link. The green LED reports the same connection evidence as Connectivity, not the ability to modify a file. With neither provider verified, both indicators are grey; if both are verified, both are green.
- Direct design writes are not wired up. Figma documents distinct [canvas-capable MCP tools](https://developers.figma.com/docs/figma-mcp-server/tools-and-prompts/); they are not the read operations used by Prism. [Penpot MCP](https://help.penpot.app/mcp/) uses a plugin session separate from Prism's read-only Penpot token. A managed write would need its own verified operation, destination, permission and approval. This feature does not satisfy a remote MCP evidence gate.

## GitHub and implementation

From the saved feature open **Review GitHub publication**. Prism shows the exact issue title/body, repository, board and status operation (`Todo` if unset). The attachment stays in Prism. Only the allowlisted delivery repository and the project's active GitHub Projects board are eligible. The GitHub Projects write grant and Git repository issue credentials are separate.

An issue may be confirmed without the board being confirmed. Prism retains the brief and records partial or ambiguous outcomes. Reopen the same review to reconcile after a failure. If a prior create may have succeeded and the issue cannot be found by the recorded identity or marker, Prism does not create another issue. An unconfirmed issue creation must be reconciled before preparing implementation. An issue already confirmed is reused.

**Implement feature** uses the same feature and brief in the delivery wizard. That is a separate operation with its own prerequisites and approval. Drafting or publishing the brief never starts it.

## API contract

All routes are under `/api/v1/projects/{projectId}` and use the existing local trust boundary. `POST /feature-briefs` creates the feature and brief in one transaction (201). Replaying the same request ID with the same canonical content returns the feature (200); a different brief using the same ID returns 409. A missing or out-of-project selection returns 404; invalid input returns 400. Neither route nor link grants provider access.

`GET /features/{featureId}/brief-publication` returns the current local review or the reason it is unavailable. `POST` on the same route requires explicit approval of that exact review, including the current version, target and expiry; stale or conflicting reviews return 409. An attempt is recorded before dispatch, and results distinguish unconfirmed, partial and fully published. Local database unavailability returns 503. The existing delivery and design endpoints expose the saved brief and link without contacting a design provider.

## Verification (2026-12-14)

- Verified locally: Release build, frontend lint/build, and deployment at the packaged localhost origin. Chrome showed both adjacent entry points in the tracker and registry, a verified Penpot indicator, and the mobile designer. Prism database stayed ready and the separate Penpot and DishRating services responded after activation.
- Verified fixture: isolated PostgreSQL, two saved briefs with canonical Penpot/Figma links, unchanged replay, cross-project denial, invalid inputs, missing publication destination, rejection without approval, and persistence across restart. No queued jobs or GitHub publication records were created. The temporary database was removed.
- Not verified live: GitHub issue/board writes, model implementation, or design canvas writes. The release does not enable the last capability.
