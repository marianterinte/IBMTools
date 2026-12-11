// Spec: ADR-29. Explicit confirmation for a project-scoped reset in Prism.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { CreateDialog } from './WorkspaceUi'

/** Keeps the control visible even without opt-in and clears records only after confirmation. */
export function DemoReset({ projectId, projectName, configured }: { projectId: string; projectName: string; configured: boolean }) {
  const [open, setOpen] = useState(false)
  const reasonId = useId()
  const cache = useQueryClient()
  const path = `/api/v1/projects/${projectId}/demo-reset`
  const availability = useQuery<{ available: boolean; reason: string | null }>({
    queryKey: ['project', projectId, 'demo-reset'], enabled: configured, retry: false,
    refetchInterval: query => query.state.data?.available === false ? 5000 : false,
    queryFn: async ({ signal }) => {
      const response = await fetch(path, { cache: 'no-store', redirect: 'error', signal }).catch(() => null)
      if (!response?.ok) throw new Error(response?.status === 404 ? 'Reset is no longer enabled for this project. Reload Delivery settings.'
        : 'Reset availability could not be verified. Check the Prism database and try again.')
      return response.json()
    },
  })
  const reset = useMutation({
    mutationFn: async () => {
      const response = await fetch(path, {
        method: 'POST', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ confirmed: true }),
      }).catch(() => null)
      if (response?.status !== 204) {
        const problem = await response?.json().catch(() => null) as { title?: string } | null | undefined
        throw new Error(problem?.title ?? 'Prism could not confirm the reset. Check Features and chat before trying again.')
      }
    },
    onSuccess: async () => {
      const keys = [['project', projectId, 'features'], ['project', projectId, 'chat'], ['project', projectId, 'board']]
      await Promise.all(keys.map(async queryKey => {
        await cache.cancelQueries({ queryKey })
        cache.removeQueries({ queryKey, type: 'inactive' })
        await cache.invalidateQueries({ queryKey })
      }))
      setOpen(false)
    },
    onError: () => { void availability.refetch() },
  })
  const reason = !configured ? 'Demo reset is not enabled for this project in the Prism launcher (DemoReset__ProjectId).'
    : reset.isPending ? 'A reset is in progress.'
    : availability.isError ? availability.error.message
    : availability.isPending ? 'Checking reset availability…'
    : availability.data?.available !== true ? availability.data?.reason ?? 'Reset is unavailable.' : undefined

  return <section className="panel">
    <h2>Demo reset</h2>
    <p>Clear this project's Prism work items and chat history from PostgreSQL. GitHub is unaffected.</p>
    <div className="button-row">
      <button className="button button-secondary" type="button" aria-haspopup="dialog" disabled={Boolean(reason)}
        aria-describedby={reason ? reasonId : undefined} onClick={() => { reset.reset(); setOpen(true) }}>Reset demo</button>
      {configured && (availability.isError || availability.data?.available === false) ? <button className="button button-secondary" type="button"
        disabled={availability.isFetching || reset.isPending} onClick={() => void availability.refetch()}>Check again</button> : null}
    </div>
    {reason ? <p id={reasonId} className="notice" role="status">{reason}</p> : null}
    {reset.isSuccess ? <p className="notice" role="status">Demo data cleared.</p> : null}
    {open ? <CreateDialog title={`Reset demo for ${projectName}?`}
      description="Permanently remove this project's Prism features, user stories, linked records and chat history from PostgreSQL. GitHub is unaffected."
      destructive submitLabel="Reset demo" pendingLabel="Resetting…" pending={reset.isPending} error={reset.error}
      submitDisabled={Boolean(reason)} onSubmit={event => { event.preventDefault(); reset.mutate() }} onDismiss={() => setOpen(false)}>
      {!reset.isPending && reason ? <p className="notice" role="status">{reason}</p> : null}
    </CreateDialog> : null}
  </section>
}
