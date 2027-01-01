// Spec: Documentation V2.0/04-design-si-livrare.md. Review a board update against the tested delivery.
import type { ReactNode } from 'react'
import { CreateDialog } from './WorkspaceUi'

/** The board, requested column and tested revision visible when the review opened. */
export type BoardReviewTarget = {
  column: 'In Review' | 'Done'; url: string; repository: string; base: string; head: string; branch?: string
  pullNumber: number; issueUrl: string
}

/** Shows the pinned target even if polling reports a newer delivery while the dialog is open. */
export function DeliveryBoardReview({ target, changed, pending, authorizing, error, onApprove, onDismiss, children }: {
  target: BoardReviewTarget; changed: boolean; pending: boolean; authorizing: boolean; error: Error | null
  onApprove: () => void; onDismiss: () => void; children?: ReactNode
}) {
  return <CreateDialog title={`Move the linked issue to ${target.column}?`}
    description="Prism verifies the existing pull request and updates the linked issue on the displayed board."
    submitLabel="Sync issue on board" pendingLabel="Syncing…" submitDisabled={changed || authorizing}
    pending={pending} error={error} onDismiss={onDismiss}
    onSubmit={event => { event.preventDefault(); if (!changed && !pending && !authorizing) onApprove() }}>
    {children}
    {changed && !pending ? <p className="notice error" role="alert">The board or tested delivery changed. Close this dialog and review the current update.</p> : null}
    <p>{target.repository} · <code>{target.branch}</code></p>
    <p>Base: <code>{target.base}</code><br />Head: <code>{target.head}</code></p>
    <p>{target.url}</p>
  </CreateDialog>
}
