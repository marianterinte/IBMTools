// Spec: ADR-29. Explicit confirmation for a project-scoped reset in Prism.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link } from 'react-router'
import { CreateDialog } from './WorkspaceUi'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { appPreviewKey } from './appPreviewApi'

type GitHubResetReview = {
  repository: string; board: string; issues: { number: number; title: string }[]; pulls: { number: number; title: string }[]
  cards: string[]; reviewToken: string
  baseline?: { main: string; starter: string; changesMain: boolean } | null
}
type GitHubResetResult = { issuesClosed: number; pullsClosed: number; cardsArchived: number
  restoredMain?: string | null; restoreCommitCreated?: boolean; previewQueued?: boolean }

/** Keeps the control visible even without opt-in and clears records only after confirmation. */
export function DemoReset({ projectId, projectName, configured }: { projectId: string; projectName: string; configured: boolean }) {
  const [open, setOpen] = useState(false)
  const [openGitHub, setOpenGitHub] = useState(false)
  const reasonId = useId()
  const cache = useQueryClient()
  const path = `/api/v1/projects/${projectId}/demo-reset`
  const availability = useQuery<{ available: boolean; reason: string | null; gitHubConfigured: boolean }>({
    queryKey: ['project', projectId, 'demo-reset'], enabled: configured, retry: false,
    refetchInterval: query => query.state.data?.available === false ? 5000 : false,
    queryFn: async ({ signal }) => {
      const response = await fetch(path, { cache: 'no-store', redirect: 'error', signal }).catch(() => null)
      if (!response?.ok) throw new Error(response?.status === 404 ? 'Reset is no longer enabled for this project. Reload Delivery settings.'
        : 'Reset availability could not be verified. Check the Prism database and try again.')
      return response.json()
    },
  })

  /** Refreshes only this project's views after cleanup or a possibly partial GitHub result. */
  async function refreshProject() {
    const keys = [['project', projectId, 'features'], ['project', projectId, 'chat'], ['project', projectId, 'board'],
      ['project', projectId, 'board-revision'], ['project', projectId, 'open-pulls'], ['project', projectId, 'sync-runs'], appPreviewKey(projectId)]
    await Promise.all(keys.map(async queryKey => {
      await cache.cancelQueries({ queryKey })
      cache.removeQueries({ queryKey, type: 'inactive' })
      await cache.invalidateQueries({ queryKey })
    }))
  }

  /** Clears drafts for this project in this tab while keeping connection and display preferences. */
  function clearLocalDrafts() {
    try {
      for (const key of Object.keys(sessionStorage)) {
        if ((key.startsWith('devprism.wizard.') || key.startsWith('devprism.penpot.review.')) && key.split('.').includes(projectId))
          sessionStorage.removeItem(key)
      }
      for (const key of Object.keys(localStorage)) {
        if (key === `devprism.chat.active.${projectId}` || key.startsWith(`devprism.chat.sources.${projectId}.`)) localStorage.removeItem(key)
      }
    } catch { /* Browser storage is optional; the server already committed the reset. */ }
  }

  const review = useMutation({ mutationFn: () => featureDeliveryRequest<GitHubResetReview>(`${path}/github-review`) })
  const resetGitHub = useMutation({
    mutationFn: ({ reviewToken }: GitHubResetReview) => featureDeliveryRequest<GitHubResetResult>(`${path}/github`,
      deliveryPost({ confirmed: true, reviewToken })),
    onSuccess: () => { clearLocalDrafts(); setOpenGitHub(false); review.reset() },
    onSettled: () => { void refreshProject(); void availability.refetch() },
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
      await refreshProject()
      setOpen(false)
    },
    onError: () => { void availability.refetch() },
  })
  const reason = !configured ? 'Demo reset is not enabled for this project in the Prism launcher (DemoReset__ProjectId).'
    : reset.isPending || resetGitHub.isPending ? 'A reset is in progress.'
    : availability.isError ? availability.error.message
    : availability.isPending ? 'Checking reset availability…'
    : availability.data?.available !== true ? availability.data?.reason ?? 'Reset is unavailable.' : undefined

  /** Requires a fresh inventory before each confirmation, especially after a partially completed reset. */
  function loadGitHubReview() {
    resetGitHub.reset()
    review.reset()
    review.mutate()
  }

  return <section className="panel">
    <h2>Demo reset</h2>
    <p>Clear the demo workspace while keeping its connections and settings.</p>
    <div className="button-row">
      {availability.data?.gitHubConfigured ? <button className="button button-secondary" type="button" aria-haspopup="dialog" disabled={Boolean(reason)}
        onClick={() => { reset.reset(); setOpenGitHub(true); loadGitHubReview() }}>Review GitHub and Prism reset</button> : null}
      <button className="button button-secondary" type="button" aria-haspopup="dialog" disabled={Boolean(reason)}
        aria-describedby={reason ? reasonId : undefined} onClick={() => { resetGitHub.reset(); reset.reset(); setOpen(true) }}>Reset Prism only</button>
      {configured && (availability.isError || availability.data?.available === false) ? <button className="button button-secondary" type="button"
        disabled={availability.isFetching || reset.isPending} onClick={() => void availability.refetch()}>Check again</button> : null}
    </div>
    {reason ? <p id={reasonId} className="notice" role="status">{reason}</p> : null}
    {configured && availability.isSuccess && !availability.data.gitHubConfigured ? <p className="secondary">GitHub cleanup requires a dedicated repository and board configured on the Prism host.</p> : null}
    {reset.isSuccess ? <p className="notice" role="status">Demo data cleared.</p> : null}
    {resetGitHub.data ? <p className="notice" role="status">Prism data cleared. GitHub: {resetGitHub.data.issuesClosed} issues and {resetGitHub.data.pullsClosed} PRs closed, {resetGitHub.data.cardsArchived} cards archived. Connections and settings kept.</p> : null}
    {resetGitHub.data?.restoredMain ? <p className="notice" role="status">
      {resetGitHub.data.restoreCommitCreated ? 'Restored the demo starter on main' : 'Main already matched the demo starter'} · <code>{resetGitHub.data.restoredMain.slice(0, 12)}</code>.
      {resetGitHub.data.previewQueued ? <> Preview rebuild queued. <Link to={`/projects/${projectId}/preview`}>Check preview</Link>.</> : null}
    </p> : null}
    {open ? <CreateDialog title={`Reset demo for ${projectName}?`}
      description="Permanently remove this project's Prism features, user stories, linked records and chat history from PostgreSQL. GitHub is unaffected."
      destructive submitLabel="Reset demo" pendingLabel="Resetting…" pending={reset.isPending} error={reset.error}
      submitDisabled={Boolean(reason)} onSubmit={event => { event.preventDefault(); reset.mutate() }} onDismiss={() => setOpen(false)}>
       {!reset.isPending && reason ? <p className="notice" role="status">{reason}</p> : null}
    </CreateDialog> : null}
    {openGitHub ? <CreateDialog title={`Reset GitHub and Prism for ${projectName}?`}
      description="Close open issues and pull requests, archive active board cards, then permanently clear Prism work data. Repository history, branches, connections and settings are kept."
      destructive submitLabel="Confirm GitHub and Prism reset" pendingLabel="Verifying and resetting…" pending={resetGitHub.isPending}
      error={resetGitHub.error ?? review.error} submitDisabled={!review.data || Boolean(resetGitHub.error) || review.isPending || Boolean(reason)}
      onSubmit={event => { event.preventDefault(); if (review.data) resetGitHub.mutate(review.data) }}
      onDismiss={() => { setOpenGitHub(false); review.reset() }}>
      {review.isPending ? <p role="status">Checking the dedicated GitHub repository and board…</p> : null}
      {review.data ? <>
        <p><a href={`https://github.com/${review.data.repository}`} target="_blank" rel="noreferrer">{review.data.repository}</a> · <a href={review.data.board} target="_blank" rel="noreferrer">Demo board</a></p>
        {review.data.baseline ? <p><strong>{review.data.baseline.changesMain ? 'Restore the starter and empty homepage on main' : 'Main already matches the starter and empty homepage'}</strong><br />
          Current main: <code>{review.data.baseline.main.slice(0, 12)}</code> · Starter: <code>{review.data.baseline.starter.slice(0, 12)}</code>.
          {review.data.baseline.changesMain ? ' This adds one commit to main with the starter files and a homepage that displays only DishRating.' : null}
        </p> : null}
        <details><summary>{review.data.issues.length} open issues · close</summary><ul>{review.data.issues.map(issue => <li key={issue.number}>#{issue.number} {issue.title}</li>)}</ul></details>
        <details><summary>{review.data.pulls.length} open PRs · close</summary><ul>{review.data.pulls.map(pull => <li key={pull.number}>#{pull.number} {pull.title}</li>)}</ul></details>
        <details><summary>{review.data.cards.length} active cards · archive</summary><ul>{review.data.cards.map((card, index) => <li key={index}>{card}</li>)}</ul></details>
      </> : null}
      {review.error || resetGitHub.error ? <button className="button button-secondary" type="button" onClick={loadGitHubReview} disabled={review.isPending || resetGitHub.isPending}>Review remaining work</button> : null}
    </CreateDialog> : null}
  </section>
}
