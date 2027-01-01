// Spec: 09_CHAT_AND_ACTIONS. Explicit publication of a verified starter.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { CreateDialog } from './WorkspaceUi'

type Artifact = { branch: string; commit: string; publishedBranch?: string; delivery?: Delivery }
type Delivery = { status: string; message: string; branchUrl?: string; issueUrl?: string; boardUrl?: string }

export function BootstrapPublish({ projectId, path, version, repository, built, disabled }: {
  projectId: string; path: string; version: string; repository: string; built?: Artifact; disabled: boolean
}) {
  const cache = useQueryClient()
  const base = `/projects/${projectId}`
  const endpoint = `${path}/plans/${version}/bootstrap/delivery`
  const [branchChoice, setBranch] = useState<string>()
  const [confirming, setConfirming] = useState(false)
  const artifact = useQuery<Artifact | null>({ queryKey: ['bootstrap-artifact', path, version], enabled: !built, retry: false,
    queryFn: async ({ signal }) => {
      const response = await fetch(endpoint, { signal, cache: 'no-store' })
      if (response.status === 404) return null
      if (!response.ok) throw new Error('Could not check the local starter commit.')
      return response.json()
    } })
  const tracker = useQuery<{ active: { provider: string; version: string; sourceUrl: string } | null }>({
    queryKey: ['project', projectId, 'tracker'], retry: false,
    queryFn: async ({ signal }) => {
      const response = await fetch(`/api/v1${base}/tracker`, { signal, cache: 'no-store' })
      if (!response.ok) throw new Error('Could not read the active project board.')
      return response.json()
    } })
  const tested = built ?? artifact.data
  const branch = branchChoice ?? artifact.data?.publishedBranch ?? 'prism/bootstrap-dotnet-react'
  const board = tracker.data?.active?.provider === 'GitHubProjects' ? tracker.data.active : null
  const valid = branch.length <= 80 && /^(?:prism|feature)\/[a-z0-9][a-z0-9_-]*$/i.test(branch)
    && (branch.startsWith('prism/') || branch.startsWith('feature/'))
  const publish = useMutation({
    mutationFn: async (input: { branch: string; commit: string; trackerVersion: string }): Promise<Delivery> => {
      const response = await fetch(endpoint, { method: 'POST', cache: 'no-store', redirect: 'error',
        headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ approved: true, ...input }) })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { title?: string } | null
        throw new Error(problem?.title ?? 'GitHub delivery failed.')
      }
      return response.json()
    },
    onSuccess: result => {
      if (result.branchUrl && tested) cache.setQueryData(['bootstrap-artifact', path, version], { ...tested, publishedBranch: branch, delivery: result })
      if (result.boardUrl) void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
    },
  })
  const delivery = publish.data ?? (branch === artifact.data?.publishedBranch ? artifact.data?.delivery : undefined)

  if (!tested) return artifact.error ? <p className="notice error">{artifact.error.message}</p> : null
  return <section className="form-divider" aria-label="Publish starter to GitHub">
    <h3>Publish starter to GitHub</h3>
    <p className="secondary">Tested commit: <code>{tested.commit.slice(0, 12)}</code> · {repository}</p>
    <label className="form-field">GitHub branch<input value={branch} maxLength={80} disabled={publish.isPending}
      onChange={event => { setBranch(event.target.value); publish.reset() }} /></label>
    {!valid ? <p className="secondary">Use a new <code>prism/</code> or <code>feature/</code> branch.</p> : null}
    <button type="button" className="button button-primary" aria-busy={publish.isPending} disabled={disabled || publish.isPending || !valid || !board}
      onClick={() => setConfirming(true)}>{publish.isPending ? 'Publishing…' : delivery?.issueUrl ? 'Check / complete board delivery' : 'Publish branch and create issue'}</button>
    {!board ? <p className="secondary">Select an active GitHub project board before publishing.</p> : null}
    {publish.error ? <p className="notice error" role="alert">{publish.error.message}</p> : null}
    {delivery ? <div className="notice chat-submit-feedback" role="status">
      <p>{delivery.message}</p>
      {delivery.branchUrl ? <a href={delivery.branchUrl} target="_blank" rel="noreferrer">Open GitHub branch</a> : null}
      {delivery.issueUrl ? <a href={delivery.issueUrl} target="_blank" rel="noreferrer">Open GitHub issue</a> : null}
      {delivery.boardUrl ? <Link to={`${base}/features`}>View project board</Link> : null}
      {delivery.status === 'BoardPermissionRequired' ? <Link to={`${base}/connections?provider=github`}>Authorize board writing in Connections</Link> : null}
    </div> : null}
    {confirming && board ? <CreateDialog title="Publish the tested DishRating starter?"
      description="Prism pushes the tested commit, creates or reuses the starter issue, and adds it to the active board when authorized."
      submitLabel="Publish to GitHub" pendingLabel="Publishing…" pending={publish.isPending} error={null}
      onDismiss={() => setConfirming(false)} onSubmit={event => {
        event.preventDefault()
        setConfirming(false)
        publish.mutate({ branch, commit: tested.commit, trackerVersion: board.version })
      }}><p>{repository} · <code>{branch}</code></p><p>Board: <a href={board.sourceUrl} target="_blank" rel="noreferrer">{board.sourceUrl}</a></p></CreateDialog> : null}
  </section>
}
