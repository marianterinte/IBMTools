# Demo reset

Open **Delivery settings → Demo reset → Reset demo** and confirm once. This permanently clears the configured project's Prism features, user stories, associated decisions and board links, delivery plans, and chat history. The project, its settings and connections, credentials, and sync history are kept. Prism does not check or change GitHub; remote issues can still appear on the live board after a reset.

## Enable the reset

Set `DemoReset__ProjectId` to the single approved demo project GUID in the local Prism launcher or private workstation configuration. Leave it unset for other workspaces. If sync or delivery work is in progress, let it finish before retrying.

`POST /api/v1/projects/{projectId}/demo-reset` with `{"confirmed":true}` requires the configured project and local operator, and inherits loopback HTTPS and origin restrictions. It returns `204` after committing one database transaction, `400` for missing confirmation, `403` for a rejected origin, `404` for an out-of-scope project, `409` for active work or a concurrent data conflict, and `503` if Prism cannot confirm the reset. No schema migration is required. Never run the live project reset as a smoke test.
