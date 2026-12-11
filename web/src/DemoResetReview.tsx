// Spec: 05_DATA_MODEL and 11_API_AND_EVENTS. Read-only preview of the demo reset scope.
import { useQuery } from '@tanstack/react-query'
import { useId, useLayoutEffect, useRef, useState } from 'react'

const inventoryLabels = {
  features: 'Features',
  userStories: 'User stories',
  conversations: 'Conversations',
  messages: 'Chat messages',
  receipts: 'Chat approval receipts',
  decisions: 'Feature decisions',
  boardLinks: 'Local board links',
  deliveryPlans: 'Delivery plans and records',
} as const

type Review = {
  projectName: string
  projectSlug: string
  counts: Record<keyof typeof inventoryLabels, number>
  hasActiveWork: boolean
  savedRepository: string | null
}

/** Loads the inventory only when the operator opens the review. */
async function readReview(projectId: string, signal: AbortSignal): Promise<Review> {
  const response = await fetch(`/api/v1/projects/${projectId}/demo-reset/preview`, { signal, cache: 'no-store', redirect: 'error' })
  if (response.status === 404) throw new Error('Reset review is not available for this project.')
  if (!response.ok) throw new Error('The demo inventory could not be read. Nothing was reset.')
  return response.json() as Promise<Review>
}

/** Opens a read-only review, not the destructive action. */
export function DemoResetReview({ projectId }: { projectId: string }) {
  const [open, setOpen] = useState(false)
  return <section className="panel">
    <h2>Demo reset</h2>
    <p>Review which demo records would be cleared. This does not run a reset.</p>
    <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => setOpen(true)}>Review demo reset</button>
    {open ? <ResetDialog projectId={projectId} onClose={() => setOpen(false)} /> : null}
  </section>
}

/** Distinguishes real local counts from GitHub targets that have not been verified. */
function ResetDialog({ projectId, onClose }: { projectId: string; onClose: () => void }) {
  const dialogRef = useRef<HTMLDialogElement>(null)
  const titleId = useId()
  const descriptionId = useId()
  const review = useQuery({
    queryKey: ['project', projectId, 'demo-reset-review'],
    queryFn: ({ signal }) => readReview(projectId, signal),
    retry: false,
    gcTime: 0,
  })
  useLayoutEffect(() => {
    const dialog = dialogRef.current
    if (!dialog) return
    dialog.showModal()
    return () => dialog.close()
  }, [])

  return <dialog ref={dialogRef} className="panel create-dialog" aria-labelledby={titleId} aria-describedby={descriptionId}
    onCancel={event => { event.preventDefault(); onClose() }}>
    <h2 id={titleId}>Review demo reset</h2>
    <p id={descriptionId}>Read-only preview. Opening or closing this dialog does not change Prism, Neon or GitHub.</p>
    {review.isPending ? <p role="status">Reading the demo inventory…</p> : null}
    {review.isError ? <p role="alert" className="notice error">{review.error.message}</p> : null}
    {review.isSuccess ? <>
      <h3>{review.data.projectName} ({review.data.projectSlug})</h3>
      <h4>Prism / Neon · records in scope</h4>
      <ul className="compact-list">
        {Object.keys(inventoryLabels).map(key => {
          const field = key as keyof typeof inventoryLabels
          return <li key={field}>{inventoryLabels[field]}: {review.data.counts[field]}</li>
        })}
      </ul>
      {review.data.hasActiveWork ? <p className="notice">This project has queued or active work. A reset must wait until the work has finished.</p> : null}
      <h4>GitHub repository · not verified</h4>
      <p>Saved repository: {review.data.savedRepository ?? 'Not configured'}</p>
      <p>Only issues verified as created by Prism for this demo may be closed. The reset will not delete GitHub issues or directly modify or archive board cards.</p>
      <p>The project, settings, connections, credentials, code, branches and pull requests are outside the reset scope.</p>
      <p className="notice" role="status">Reset execution is not available. No GitHub items were checked or modified.</p>
    </> : null}
    <div className="create-dialog-actions"><button className="button button-secondary" type="button" autoFocus onClick={onClose}>Close</button></div>
  </dialog>
}
