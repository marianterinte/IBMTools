// Spec: 03_UI_UX_SPEC and 06_CONNECTORS_AND_SYNC. Refreshes the active tracker while the board is visible.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useRef, useState } from 'react'
import { Link } from 'react-router'
import { GitHubBoard } from './GitHubProjects'
import { FeatureCreateDialog } from './FeatureCreateDialog'
import { LinkExistingFeatureDialog } from './FeatureBoardLinks'
import { Badge, EmptyState, Icon } from './WorkspaceUi'
import { trackerKey, useTrackerSettings, type TrackerSettings } from './projectTrackerApi'
import { useGitHubStatus } from './githubProjectsApi'

type Source = { id: string; provider: 'GitHubProjects' | 'AzureDevOpsBoards' | 'Figma'; sourceUrl: string }
type Sources = { items: Source[]; truncated: boolean }
type BoardRead = { status: 'Connected'; board: Parameters<typeof GitHubBoard>[0]['board'] }

class BoardReadBusy extends Error {}
class BoardReadPaused extends Error {}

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
  if (response.status === 409) throw new Error('The tracker changed or another read is running. Open Active tracker and reload settings before trying again.')
  const message = typeof data?.status === 'string' && Object.hasOwn(readErrors, data.status)
    ? readErrors[data.status] : 'The selected board could not be read. Check the provider under Connections.'
  if (['RateLimited', 'AccessDenied', 'SignInRequired', 'BoardNotAccessible'].includes(data?.status)) throw new BoardReadPaused(message)
  throw new Error(message)
}

/** Shows the active board without loading saved source choices. */
export function ProjectBoard({ projectId }: { projectId: string }) {
  const id = useId()
  const page = `/projects/${projectId}/features`
  const settings = useTrackerSettings(projectId)
  const active = settings.data?.active

  return <section className="panel" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="boards" /></span>
      <div><h2 id={`${id}-title`}>Board</h2></div>
      {settings.isSuccess && active ? <Badge>{active.provider === 'GitHubProjects' ? 'GitHub Projects' : 'Azure DevOps'}</Badge> : null}
    </div>
    {settings.isPending ? <p role="status">Loading the project board…</p> : null}
    {settings.isError ? <>
      <p className="notice error" role="alert">{settings.error.message}</p>
      <div className="button-row"><button type="button" className="button button-secondary" disabled={settings.isFetching}
        onClick={() => void settings.refetch()}><Icon name="refresh" /> Retry</button></div>
    </> : null}
    {settings.isSuccess && !active ? <>
      <EmptyState icon="boards" title="No active tracker">Choose a source to show work on this board.</EmptyState>
      <div className="button-row"><Link className="button button-secondary" to={`${page}?view=tracker`}>Set active tracker <Icon name="arrow" /></Link></div>
    </> : null}
    {settings.isSuccess && active ? active.boardReadSupported
      ? <ConnectedBoard key={active.version} projectId={projectId} version={active.version} />
      : <div className="notice"><p>Azure DevOps board listing is not enabled in Prism. Single work item checks are available in Connections.</p>
        <a className="button button-secondary" href={active.sourceUrl} target="_blank" rel="noreferrer">Open Azure DevOps</a></div> : null}
  </section>
}

/** Lets the operator activate one saved source independently of provider reads. */
export function ProjectTrackerSettings({ projectId }: { projectId: string }) {
  const id = useId()
  const cache = useQueryClient()
  const project = `/projects/${projectId}`
  const api = `/api/v1${project}`
  const settings = useTrackerSettings(projectId)
  const sources = useQuery({ queryKey: ['project', projectId, 'source-selections'],
    queryFn: ({ signal }) => configuration<Sources>(`${api}/source-selections`, signal), retry: false })
  const active = settings.data?.active
  const save = useMutation({
    mutationFn: async (selectionId: string | null) => {
      const response = await fetch(`${api}/tracker`, { method: 'PUT', cache: 'no-store', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ selectionId, expectedVersion: active?.version ?? null }) })
      if (response.status === 409) throw new Error('The active tracker changed elsewhere. Reload settings and select it again.')
      if (!response.ok) throw new Error('The selected source could not be activated.')
      return response.json() as Promise<TrackerSettings>
    },
    onSuccess: async (result) => {
      const key = trackerKey(projectId)
      await cache.cancelQueries({ queryKey: key })
      cache.setQueryData(key, result)
    },
  })
  const candidates = sources.data?.items.filter((item) => item.provider === 'GitHubProjects'
    || (item.provider === 'AzureDevOpsBoards' && !new URL(item.sourceUrl).pathname.includes('/_workitems/'))) ?? []
  const activeInOptions = candidates.some((item) => item.id === active?.selectionId)
  const canChooseTracker = settings.isSuccess && sources.isSuccess && (candidates.length > 0 || Boolean(active))
  const reloadButton = <button type="button" className="button button-secondary" disabled={settings.isFetching || sources.isFetching || save.isPending}
    onClick={() => { save.reset(); void settings.refetch(); void sources.refetch() }}>Reload settings</button>

  /** Deliberately activates one saved source, or selects none, without changing external state. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const selected = String(new FormData(event.currentTarget).get('tracker') ?? '')
    if (!save.isPending && settings.isSuccess && selected !== (active?.selectionId ?? '')) save.mutate(selected || null)
  }

  return <section className="panel" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="plug" /></span><div>
      <h2 id={`${id}-title`}>Tracker settings</h2><p>One active tracker per project.</p>
    </div></div>
    <Link className="text-link" to={`${project}/connections?provider=${active?.provider === 'AzureDevOpsBoards' ? 'azure' : 'github'}`}>Manage source links and sign-in <Icon name="arrow" /></Link>
    {settings.isPending || sources.isPending ? <p role="status">Loading tracker settings…</p> : null}
    {settings.isError || sources.isError ? <p className="notice error" role="alert">Could not load project tracker settings or saved source links.</p> : null}
    {canChooseTracker ? <form key={active?.version ?? 'none'} onSubmit={submit} className="form-divider" aria-label="Set active tracker">
      <div className="form-field"><label htmlFor={`${id}-tracker`}>Active tracker</label>
        <select id={`${id}-tracker`} name="tracker" defaultValue={active?.selectionId ?? ''} disabled={settings.isFetching || save.isPending}>
          <option value="">No active tracker</option>
          {active && !activeInOptions ? <option value={active.selectionId}>{active.sourceUrl}</option> : null}
          {candidates.map((source) => <option key={source.id} value={source.id}>{source.provider === 'GitHubProjects' ? 'GitHub' : 'Azure DevOps'} — {source.sourceUrl}</option>)}
        </select></div>
      <div className="button-row">
        <button className="button button-primary" type="submit" disabled={settings.isFetching || save.isPending}>{save.isPending ? 'Saving…' : 'Save tracker'}</button>
        {reloadButton}
      </div>
    </form> : <div className="button-row">{reloadButton}</div>}
    {sources.data?.truncated ? <p className="notice">Only the first 100 saved source links were loaded.</p> : null}
    {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
    {save.isSuccess ? <p className="notice" role="status">{active ? 'Active tracker saved.' : 'Active tracker cleared.'}</p> : null}
    {settings.isSuccess && sources.isSuccess && !active && candidates.length === 0
      ? <EmptyState icon="boards" title="No saved trackers">Save a GitHub Project or Azure DevOps project link in Connections, then choose it here.</EmptyState> : null}
  </section>
}

/** Refreshes the live board when a local delivery checkpoint changes. */
function ConnectedBoard({ projectId, version }: { projectId: string; version: string }) {
  const cache = useQueryClient()
  const github = useGitHubStatus()
  const connected = github.isSuccess && github.data.connected
  const api = `/api/v1/projects/${projectId}`
  const seen = useRef<string>(undefined)
  const [review, setReview] = useState<{ action: 'create' | 'link'; id: string; title: string; proof: string }>()
  const board = useQuery({ queryKey: ['project', projectId, 'board', version], enabled: connected, gcTime: 0,
    queryFn: ({ signal }) => readBoard(`${api}/tracker/${version}/board/read`, signal),
    retry: (failures, error) => error instanceof BoardReadBusy && failures < 2,
    retryDelay: 800,
    refetchInterval: query => query.state.error instanceof BoardReadPaused ? false : query.state.error ? 270_000 : 90_000,
    refetchOnWindowFocus: query => !(query.state.error instanceof BoardReadPaused),
    refetchOnReconnect: query => !(query.state.error instanceof BoardReadPaused) })
  const checkpoint = useQuery({ queryKey: ['project', projectId, 'board-revision', version], retry: false, enabled: connected && !(board.error instanceof BoardReadPaused),
    queryFn: ({ signal }) => configuration<{ revision: string }>(`${api}/tracker/${version}/board/revision`, signal), refetchInterval: 2500 })
  const revision = checkpoint.data?.revision
  useEffect(() => {
    if (revision === undefined || revision === seen.current) return
    const previous = seen.current
    seen.current = revision
    if (previous !== undefined) void cache.invalidateQueries({ queryKey: ['project', projectId, 'board', version], exact: true })
  }, [cache, projectId, version, revision])
  if (!connected) return github.isPending ? <p role="status">Checking GitHub connection…</p> : <p className="notice">
    GitHub connection not verified. <Link to={`/projects/${projectId}/connections?provider=github`}>Check connection</Link>
  </p>
  return <div className="project-board-content">
    <div className="button-row project-board-toolbar">
      <button type="button" className="button button-secondary" disabled={board.isFetching} onClick={() => void board.refetch()}>
        <Icon name="refresh" /> Refresh board
      </button>
      {board.isFetching ? <p className="secondary" role="status">{board.data ? 'Refreshing the GitHub board…' : 'Loading the active GitHub board…'}</p>
        : board.isSuccess ? <p className="secondary">Read at {new Date(board.dataUpdatedAt).toLocaleTimeString()}.</p> : null}
    </div>
    {board.isError ? <p role="alert" className="notice error">{board.error.message}</p> : null}
    {board.data && (!board.isError || board.error instanceof BoardReadBusy) ? (
      <GitHubBoard board={board.data.board} featurePath={`/projects/${projectId}/features`} renderCardActions={(card) => card.linkedFeatureId
        ? <div className="button-row board-card-actions"><Link className="button button-secondary" to={`/projects/${projectId}/features/${card.linkedFeatureId}`}>Open in Prism <Icon name="arrow" /></Link></div>
        : card.linkProof && !board.isFetching ? <div className="button-row board-card-actions">
          <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => setReview({ action: 'link', id: card.id, title: card.title, proof: card.linkProof! })}>Link existing feature</button>
          <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => setReview({ action: 'create', id: card.id, title: card.title, proof: card.linkProof! })}>Add Prism details</button>
        </div> : null} />
    ) : null}
    {review?.action === 'link' ? <LinkExistingFeatureDialog projectId={projectId} title={review.title} proof={review.proof} onDismiss={() => setReview(undefined)} /> : null}
    {review?.action === 'create' ? <FeatureCreateDialog projectId={projectId} boardProof={review.proof}
      draft={{ key: `github-card-${review.id}`, name: review.title.slice(0, 160), description: '' }} onDismiss={() => setReview(undefined)} /> : null}
  </div>
}
