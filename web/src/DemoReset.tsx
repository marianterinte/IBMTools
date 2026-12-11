// Spec: ADR-29. Explicit confirmation for a project-scoped reset in Prism.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { CreateDialog } from './WorkspaceUi'

/** Clears the demo records only after the operator confirms the action. */
export function DemoReset({ projectId, projectName }: { projectId: string; projectName: string }) {
  const [open, setOpen] = useState(false)
  const cache = useQueryClient()
  const reset = useMutation({
    mutationFn: async () => {
      const response = await fetch(`/api/v1/projects/${projectId}/demo-reset`, {
        method: 'POST', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ confirmed: true }),
      })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { title?: string } | null
        throw new Error(problem?.title ?? 'Prism could not confirm the demo reset.')
      }
    },
    onSuccess: () => {
      // Drop deleted records so the registry and chat cannot reopen stale results.
      const keys = [['project', projectId, 'features'], ['project', projectId, 'chat'], ['project', projectId, 'board']]
      for (const queryKey of keys) cache.removeQueries({ queryKey })
      setOpen(false)
    },
  })

  return <section className="panel">
    <h2>Demo reset</h2>
    <p>Clear this project’s Prism work items and chat history. GitHub is unaffected.</p>
    <div className="button-row">
      <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => { reset.reset(); setOpen(true) }}>Reset demo</button>
    </div>
    {reset.isSuccess ? <p className="notice" role="status">Demo data cleared.</p> : null}
    {open ? <CreateDialog title={`Reset demo for ${projectName}?`}
      description="Permanently remove this project’s Prism features, user stories, linked records and chat history. GitHub is unaffected."
      submitLabel="Reset demo" pendingLabel="Resetting…" pending={reset.isPending} error={reset.error}
      onSubmit={event => { event.preventDefault(); reset.mutate() }} onDismiss={() => setOpen(false)}>
      {null}
    </CreateDialog> : null}
  </section>
}
