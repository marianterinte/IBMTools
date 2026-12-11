# Demo reset

Open **Delivery settings → Demo reset → Reset demo** and confirm once. This permanently clears the configured project's Prism features, user stories, associated decisions and board links, delivery plans, and chat history. The project, its settings and connections, credentials, and sync history are kept. Prism does not check or change GitHub; remote issues can still appear on the live board after a reset.

## Enable the reset

Set `DemoReset__ProjectId` to the single approved demo project GUID in the local Prism launcher or private workstation configuration. Leave it unset for other workspaces. The button remains visible when disabled and explains why. A successful reset does not consume the opt-in. For the configured project, `GET /api/v1/projects/{projectId}/demo-reset` checks availability without deleting anything. If sync or delivery work is in progress, let it finish before retrying. The POST checks again before deleting.

`POST /api/v1/projects/{projectId}/demo-reset` with `{"confirmed":true}` requires the configured project and local operator, and inherits loopback HTTPS and origin restrictions. It returns `204` after committing one database transaction, `400` for missing confirmation, `403` for a rejected origin, `404` for an out-of-scope project, `409` for active work or a concurrent data conflict, and `503` if Prism cannot confirm the reset. No schema migration is required. Never run the live project reset as a smoke test.

## Delete one Prism work item

In **Features → Prism features**, select **Delete** next to a feature or user story, or open its details and select **Delete feature** or **Delete user story**. Confirm the item name and key. Prism stores the registry in the configured PostgreSQL database (Neon in the Neon preview), not in browser storage. The transaction deletes the selected record and its Prism decisions and board links. It does not change conversations, other work items, or remote tracker records. Items with saved chat approvals or delivery records are protected from individual deletion so that old approvals cannot execute again.

`DELETE /api/v1/projects/{projectId}/features/{featureId}` requires `{"confirmed":true,"version":<reviewed version>}` and the same local operator and request boundary. It returns `204` after commit, `400` for invalid confirmation, `403` for a rejected origin, `404` for an absent or out-of-scope item, `409` for a stale revision or a protected dependency, and `503` if the result cannot be confirmed. Refresh Features to reconcile an unconfirmed outcome before retrying. No migration is required.
