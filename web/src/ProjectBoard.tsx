// Spec: 03_UI_UX_SPEC and 06_CONNECTORS_AND_SYNC. One explicit tracker, read on Board tab entry only.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useRef, useState } from 'react'
import { Link } from 'react-router'
import { GitHubBoard } from './GitHubProjects'
import { FeatureCreateDialog } from './FeatureCreateDialog'
import { LinkExistingFeatureDialog } from './FeatureBoardLinks'
import { Badge, EmptyState, Icon } from './WorkspaceUi'

type Source = { id: string; provider: 'GitHubProjects' | 'AzureDevOpsBoards' | 'Figma'; sourceUrl: string }
type Sources = { items: Source[]; truncated: boolean }
type Active = { selectionId: string; version: string; provider: 'GitHubProjects' | 'AzureDevOpsBoards'; sourceUrl: string; boardReadSupported: boolean }
type Settings = { active: Active | null }
type BoardRead = { status: 'Connected'; board: Parameters<typeof GitHubBoard>[0]['board'] }

class BoardReadBusy extends Error {}

const readErrors: Record<string, string> = {
  SignInRequired: 'Connect GitHub again to read this board.',
  AccessDenied: 'GitHub denied access to the selected board.',
  BoardNotAccessible: 'The board could not be found with this GitHub account.',
  RateLimited: 'GitHub is rate limiting reads. Wait before refreshing.',
  UnsupportedTools: 'GitHub MCP did not offer the required Projects read tools.',
  UnverifiedBoard: 'GitHub returned an unexpected board or format.',
  ReadTimedOut: 'GitHub did not finish the board read in time.',
}

/** Reads local configuration; a network error must never look like no active tracker. */
async function configuration<T>(url: string, signal: AbortSignal): Promise<T> {
  const response = await fetch(url, { signal, cache: 'no-store' })
  if (!response.ok) throw new Error('Could not load project tracker settings.')
  return response.json()
}

/** Runs one bounded read for the active version supplied by the server, not an arbitrary URL. */
async function readBoard(url: string, signal: AbortSignal): Promise<BoardRead> {
  const response = await fetch(url, { method: 'POST', cache: 'no-store', signal, redirect: 'error' })
  const data = await response.json().catch(() => null)
  if (response.ok && data?.status === 'Connected' && data.board) return data
  if (response.status === 409 && data?.title === 'Another MCP operation is in progress')
    throw new BoardReadBusy('The board is being checked by another operation. Prism will retry shortly.')
  if (response.status === 409) throw new Error('The tracker changed or another read is running. Reload settings before trying again.')
  throw new Error(typeof data?.status === 'string' && Object.hasOwn(readErrors, data.status)
    ? readErrors[data.status] : 'The selected board could not be read. Check the provider under Connections.')
}

/** Provides explicit settings and mounts only the active tracker read. */
export function ProjectBoard({ projectId }: { projectId: string }) {
  const id = useId()
  const cache = useQueryClient()
  const project = `/projects/${projectId}`
  const api = `/api/v1${project}`
  const key = ['project', projectId, 'tracker'] as const
  const settings = useQuery({ queryKey: key, queryFn: ({ signal }) => configuration<Settings>(`${api}/tracker`, signal),
    gcTime: 0, retry: false, refetchOnWindowFocus: false })
  const sources = useQuery({ queryKey: ['project', projectId, 'source-selections'],
    queryFn: ({ signal }) => configuration<Sources>(`${api}/source-selections`, signal), retry: false })
  const active = settings.data?.active
  const save = useMutation({
    mutationFn: async (selectionId: string | null) => {
      const response = await fetch(`${api}/tracker`, { method: 'PUT', cache: 'no-store', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ selectionId, expectedVersion: active?.version ?? null }) })
      if (response.status === 409) throw new Error('The active tracker changed elsewhere. Reload settings and select it again.')
      if (!response.ok) throw new Error('The selected source could not be activated.')
      return response.json() as Promise<Settings>
    },
    onSuccess: async (result) => {
      await cache.cancelQueries({ queryKey: key })
      cache.setQueryData(key, result)
    },
  })
  const candidates = sources.data?.items.filter((item) => item.provider === 'GitHubProjects'
    || (item.provider === 'AzureDevOpsBoards' && !new URL(item.sourceUrl).pathname.includes('/_workitems/'))) ?? []
  const activeInOptions = candidates.some((item) => item.id === active?.selectionId)

  /** Deliberately activates one saved source, or selects none, without changing external state. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const selected = String(new FormData(event.currentTarget).get('tracker') ?? '')
    if (!save.isPending && settings.isSuccess && selected !== (active?.selectionId ?? '')) save.mutate(selected || null)
  }

  return <section className="panel" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="boards" /></span><div>
      <h2 id={`${id}-title`}>Project board</h2><p>One active tracker per project.</p>
    </div><Badge>{active ? (active.provider === 'GitHubProjects' ? 'GitHub Projects' : 'Azure DevOps') : 'No tracker'}</Badge></div>
    <Link className="text-link" to={`${project}/connections?provider=${active?.provider === 'AzureDevOpsBoards' ? 'azure' : 'github'}`}>Manage source links and sign-in <Icon name="arrow" /></Link>
    {settings.isPending || sources.isPending ? <p role="status">Loading tracker settings…</p> : null}
    {settings.isError || sources.isError ? <p className="notice error" role="alert">Could not load project tracker settings or saved source links.</p> : null}
    {settings.isSuccess && sources.isSuccess && (candidates.length > 0 || active) ? <form key={active?.version ?? 'none'} onSubmit={submit} className="form-divider" aria-label="Set active tracker">
      <div className="form-field"><label htmlFor={`${id}-tracker`}>Active tracker</label>
        <select id={`${id}-tracker`} name="tracker" defaultValue={active?.selectionId ?? ''} disabled={settings.isFetching || save.isPending}>
          <option value="">No active tracker</option>
          {active && !activeInOptions ? <option value={active.selectionId}>{active.sourceUrl}</option> : null}
          {candidates.map((source) => <option key={source.id} value={source.id}>{source.provider === 'GitHubProjects' ? 'GitHub' : 'Azure DevOps'} — {source.sourceUrl}</option>)}
        </select></div>
      <div className="button-row">
        <button className="button button-primary" type="submit" disabled={settings.isFetching || save.isPending}>{save.isPending ? 'Saving…' : 'Save tracker'}</button>
        <button type="button" className="button button-secondary" disabled={settings.isFetching || save.isPending} onClick={() => { save.reset(); void settings.refetch(); void sources.refetch() }}>Reload settings</button>
      </div>
    </form> : null}
    {sources.data?.truncated ? <p className="notice">Only the first 100 saved source links were loaded.</p> : null}
    {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
    {settings.isSuccess && !active ? <EmptyState icon="boards" title="No active tracker">Save a GitHub Project or Azure DevOps project link in Connections, then choose it here.</EmptyState> : null}
    {settings.isSuccess && active ? active.boardReadSupported
      ? <ConnectedBoard key={active.version} projectId={projectId} version={active.version} api={api} />
      : <p className="notice">Azure DevOps is selected. Board listing is not enabled; single work item checks remain available in Connections.</p> : null}
  </section>
}

/** Refreshes the live board when a local delivery checkpoint changes. */
function ConnectedBoard({ projectId, version, api }: { projectId: string; version: string; api: string }) {
  const cache = useQueryClient()
  const seen = useRef<string>(undefined)
  const [review, setReview] = useState<{ action: 'create' | 'link'; id: string; title: string; proof: string }>()
  const board = useQuery({ queryKey: ['project', projectId, 'board', version],
    queryFn: ({ signal }) => readBoard(`${api}/tracker/${version}/board/read`, signal),
    retry: (failures, error) => error instanceof BoardReadBusy && failures < 2,
    retryDelay: 800, gcTime: 0, refetchOnWindowFocus: true, refetchOnReconnect: true })
  const checkpoint = useQuery({ queryKey: ['project', projectId, 'board-revision', version], retry: false,
    queryFn: ({ signal }) => configuration<{ revision: string }>(`${api}/tracker/${version}/board/revision`, signal), refetchInterval: 2500 })
  const revision = checkpoint.data?.revision
  useEffect(() => {
    if (revision === undefined || revision === seen.current) return
    const previous = seen.current
    seen.current = revision
    if (previous !== undefined) void cache.invalidateQueries({ queryKey: ['project', projectId, 'board', version], exact: true })
  }, [cache, projectId, version, revision])
  return <div className="form-divider">
    <div className="button-row"><button type="button" className="button button-secondary" disabled={board.isFetching} onClick={() => void board.refetch()}>
      <Icon name="refresh" /> {board.isFetching ? 'Reading GitHub…' : 'Refresh board'}
    </button></div>
    {board.isPending ? <p role="status">Loading the active GitHub board…</p> : null}
    {board.isError ? <p role="alert" className="notice error">{board.error.message}</p> : null}
    {board.data && (!board.isError || board.error instanceof BoardReadBusy) ? <>
      <p className="secondary">Read at {new Date(board.dataUpdatedAt).toLocaleTimeString()}. Refreshes when Prism delivery changes the board.</p>
      <GitHubBoard board={board.data.board} renderCardActions={(card) => card.linkedFeatureId
        ? <div className="button-row"><Link className="text-link" to={`/projects/${projectId}/features/${card.linkedFeatureId}`}>Open linked feature <Icon name="arrow" /></Link></div>
        : card.linkProof && !board.isFetching ? <div className="button-row board-card-actions">
          <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => setReview({ action: 'link', id: card.id, title: card.title, proof: card.linkProof! })}>Link to feature</button>
          <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => setReview({ action: 'create', id: card.id, title: card.title, proof: card.linkProof! })}>Create feature</button>
        </div> : null} />
    </> : null}
    {review?.action === 'link' ? <LinkExistingFeatureDialog projectId={projectId} title={review.title} proof={review.proof} onDismiss={() => setReview(undefined)} /> : null}
    {review?.action === 'create' ? <FeatureCreateDialog projectId={projectId} boardProof={review.proof}
      draft={{ key: `github-card-${review.id}`, name: review.title.slice(0, 160), description: '' }} onDismiss={() => setReview(undefined)} /> : null}
  </div>
}
