// Spec: 09_CHAT_AND_ACTIONS. Explicit run and review of the isolated demo coding result.
import { useMutation, useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Badge, CreateDialog } from './WorkspaceUi'

type PilotResult = { status: string; baseCommit: string; diff: string | null; check: string; runId: string | null }

/** Shows the pilot only on an approved receipt in the configured demo project. */
export function ChatCodingPilot({ path, projectId, version, target, model, disabled, onRunning }: {
  path: string; projectId: string; version: string; model: string | null; disabled: boolean; onRunning: (running: boolean) => void
  target?: { repository: string; commit: string } | null
}) {
  const [confirming, setConfirming] = useState(false)
  const [confirmingBranch, setConfirmingBranch] = useState(false)
  const status = useQuery({ queryKey: ['project', projectId, 'coding-pilot'], retry: false, enabled: !target,
    queryFn: async ({ signal }) => {
      const res = await fetch(`/api/v1/projects/${projectId}/chat/coding-pilot`, { signal, cache: 'no-store' })
      if (!res.ok) throw new Error('Coding pilot status unavailable.')
      return res.json() as Promise<{ enabled: boolean; baseCommit: string | null }>
    } })
  const run = useMutation({
    mutationFn: async (expectedModel: string) => {
      const response = await fetch(`${path}/plans/${version}/${target ? 'repository-run' : 'coding-pilot'}`, {
        method: 'POST', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ approved: true, expectedModel }),
      })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { title?: string } | null
        throw new Error(problem?.title ?? 'The coding pilot could not complete.')
      }
      return response.json() as Promise<PilotResult>
    },
    onSettled: () => onRunning(false),
  })
  const branch = useMutation({
    mutationFn: async (runId: string) => {
      const response = await fetch(`${path}/plans/${version}/coding-pilot/branch`, {
        method: 'POST', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ approved: true, runId }),
      })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { title?: string } | null
        throw new Error(problem?.title ?? 'The local branch could not be created.')
      }
      return response.json() as Promise<{ branch: string; commit: string }>
    },
    onSettled: () => onRunning(false),
  })
  if (!target && !status.data?.enabled) return null
  return <div className="form-divider">
    <h3>{target ? 'Repository coding run' : 'Coding pilot'}</h3>
    <p className="secondary">{target ? target.repository : 'Local rating demo'} · isolated checks. Base: <code>{(target?.commit ?? status.data?.baseCommit)?.slice(0, 12)}</code></p>
    <button type="button" className="button button-secondary" aria-busy={run.isPending} disabled={disabled || !model || run.isPending} onClick={() => setConfirming(true)}>
      {run.isPending ? 'Running checks…' : target ? 'Run on repository' : 'Run coding pilot'}
    </button>
    {!model ? <p className="secondary">Enable IBM AI in this conversation to run the pilot.</p> : null}
    {run.error ? <p role="alert" className="notice error">{run.error.message}</p> : null}
    {run.data ? <section aria-label="Coding pilot result">
      <p><Badge tone={run.data.status === 'Passed' ? 'good' : 'warning'}>{run.data.status === 'Passed' ? 'Tests passed' : run.data.status}</Badge> {run.data.check}</p>
      {run.data.diff ? <details open><summary>{target ? 'Repository diff' : 'Proposed diff · rating.mjs'}</summary><pre className="record-text">{run.data.diff}</pre></details> : null}
      {run.data.runId && !branch.data ? <button className="button button-secondary" type="button" aria-busy={branch.isPending} disabled={disabled || branch.isPending}
        onClick={() => setConfirmingBranch(true)}>{branch.isPending ? 'Creating branch…' : 'Create local branch'}</button> : null}
      {branch.data ? <p role="status">Local branch: <code>{branch.data.branch}</code> · commit <code>{branch.data.commit.slice(0, 12)}</code></p> : null}
      {branch.error ? <p role="alert" className="notice error">{branch.error.message}</p> : null}
    </section> : null}
    {confirming ? <CreateDialog title={target ? 'Run this approved plan on the repository?' : 'Run the isolated coding pilot?'}
      description="The approved plan and eligible modules are sent to the displayed IBM model. Prism applies changes to a disposable copy and runs the tests offline." submitLabel={target ? 'Run plan' : 'Run pilot'} pendingLabel="Running…"
      pending={run.isPending} error={null} onDismiss={() => setConfirming(false)} onSubmit={event => {
        event.preventDefault()
        if (!model || disabled || run.isPending) return
        setConfirming(false)
        onRunning(true)
        branch.reset()
        run.mutate(model)
      }}><p>Model: {model}</p></CreateDialog> : null}
    {confirmingBranch ? <CreateDialog title="Create a local branch?"
      description="Commit this tested diff to a new branch in the local demo repository." submitLabel="Create branch" pendingLabel="Creating…"
      pending={branch.isPending} error={null} onDismiss={() => setConfirmingBranch(false)} onSubmit={event => {
        event.preventDefault()
        if (!run.data?.runId || disabled || branch.isPending) return
        setConfirmingBranch(false)
        onRunning(true)
        branch.mutate(run.data.runId)
      }}><p>Base: <code>{run.data?.baseCommit}</code></p></CreateDialog> : null}
  </div>
}
