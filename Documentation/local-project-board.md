# Feature Explorer / Board

Open a Prism project, then **Features → Board**. In **Connections**, save a GitHub Project link or an Azure DevOps project link. Return to **Board**, select the source in **Active tracker**, and save. Clear an active selection with **No active tracker**. Saved links are not automatically activated. Figma is design context and individual Azure work item links are not tracker choices. Only an active source's GitHub board is loaded here. Change or clear the active tracker before deleting its source link.

The active source is persisted in PostgreSQL by the additive `ProjectTrackers` migration. A project has zero or one active tracker; the database foreign key limits the selection to that same Prism project. The API validates the source type and uses an optimistic revision for changes and reads. The dedicated app must be migrated before use; the runtime never runs migrations automatically.

The Board view starts one bounded remote read when opened with an active GitHub selection. No polling, background import, GitHub view filters, or retries are automatic. Use **Refresh board** to explicitly read again. Results are shown as an ephemeral read-only snapshot, separate from local Features. Reconnect GitHub after a server restart; the selected board and OAuth client configuration remain saved.

Azure DevOps can be selected but does not yet provide a board listing. The existing, separately scoped Azure work item probe is unchanged. Card import, linking, approved publishing, and two-way sync are not included. New Feature and Project chat drafts save locally. G0–G3 still require independent live Azure DevOps/Figma evidence; GitHub is a separate pilot.
