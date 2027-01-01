// ADR-40. Confirmation for a single reviewed frame destination and layout.
import type { VisualReview } from './featureVisualApi'
import { PenpotLayoutPreview } from './PenpotLayoutPreview'
import { CreateDialog } from './WorkspaceUi'

/** Displays the destination and draft that will be sent by the approval action. */
export function VisualFrameReview({ review, pending, error, onApprove, onDismiss }: {
  review: VisualReview; pending: boolean; error: Error | null; onApprove: () => void; onDismiss: () => void
}) {
  return <CreateDialog title={`Create frame in ${review.provider === 'Figma' ? 'Figma' : 'Penpot'}?`}
    description={review.direct ? 'Save the editable frame to the reviewed Penpot file using the saved account.'
      : "Confirm the destination and the new editable frame. The feature's saved delivery is kept."}
    submitLabel="Create or confirm frame" pendingLabel="Confirming frame…" pending={pending} error={error}
    onDismiss={onDismiss} onSubmit={event => { event.preventDefault(); onApprove() }}>
    <p><a href={review.url} target="_blank" rel="noreferrer">Open reviewed destination</a></p>
    <PenpotLayoutPreview layout={review.layout} label="Reviewed frame" />
  </CreateDialog>
}
