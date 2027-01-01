// Spec: 03_UI_UX_SPEC and 06_CONNECTORS_AND_SYNC. Refreshes the active tracker while the board is visible.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { GitHubBoard, type Board, type Card } from './GitHubBoardView'
import { LinkExistingFeatureDialog } from './FeatureBoardLinks'
import { Badge, CreateDialog, EmptyState, Icon } from './WorkspaceUi'
import { trackerKey, useTrackerGitHubAccess, useTrackerSettings, type TrackerSettings } from './projectTrackerApi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { featureDeliveryRequest } from './featureDeliveryApi'

type Source = { id: string; provider: 'GitHubProjects' | 'AzureDevOpsBoards' | 'Figma'; sourceUrl: string }
type Sources = { items: Source[]; truncated: boolean }
type BoardRead = { status: 'Connected'; board: Board }

class BoardReadBusy extends Error {}
class BoardReadPaused extends Error {}
class BoardReadRateLimited extends BoardReadPaused {}
class BoardReadInvalidated extends BoardReadPaused {}

const readErrors: Record<string, string> = {
  SignInRequired: 'Connect GitHub again to read this board.',
  AccessDenied: 'GitHub denied access to the selected board.',
  BoardNotAccessible: 'The board could not be found with this GitHub account.',
  RateLimited: 'GitHub is rate limiting reads. Wait before refreshing.',
  UnsupportedTools: 'GitHub MCP did not offer the required Projects read tools.',
  UnverifiedBoard: 'GitHub returned an unexpected board or format.',
  ReadTimedOut: 'GitHub did not finish the board read in time.',
  Unavailable: 'GitHub MCP did not respond. Prism will check again automatically.',
  ProtocolError: 'GitHub MCP did not complete the board read. Prism will check again automatically.',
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
  if (response.status === 409) throw new BoardReadInvalidated('The active tracker could not be verified. Reload tracker settings before continuing.')
  const message = typeof data?.status === 'string' && Object.hasOwn(readErrors, data.status)
    ? readErrors[data.status] : 'The selected board could not be read. Check the provider under Connections.'
  if ([401, 403, 404].includes(response.status) || ['AccessDenied', 'SignInRequired', 'BoardNotAccessible', 'UnverifiedBoard'].includes(data?.status))
    throw new BoardReadInvalidated(message)
  if (response.status === 429 || data?.status === 'RateLimited') throw new BoardReadRateLimited(readErrors.RateLimited)
  throw new Error(message)
}

/** Shows the active board without loading saved source choices. */
export function ProjectBoard({ projectId, canManage }: { projectId: string; canManage: boolean }) {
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
      <div className="button-row"><button type="button" className="button button-secondary" aria-busy={settings.isFetching} disabled={settings.isFetching}
        onClick={() => void settings.refetch()}><Icon name="refresh" /> Retry</button></div>
    </> : null}
    {settings.isSuccess && !active ? <>
      <EmptyState icon="boards" title="No active tracker">Choose a source to show work on this board.</EmptyState>
      {canManage ? <div className="button-row"><Link className="button button-secondary" to={`${page}?view=tracker`}>Set active tracker <Icon name="arrow" /></Link></div> : null}
    </> : null}
    {settings.isSuccess && active ? active.boardReadSupported
      ? <ConnectedBoard key={active.version} projectId={projectId} version={active.version} canManage={canManage} />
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
  const [selectionDraft, setSelectionDraft] = useState<{ version?: string; id: string }>()
  const save = useMutation({
    mutationFn: async ({ selectionId, autoSync }: { selectionId: string | null; autoSync: boolean }) => {
      const response = await fetch(`${api}/tracker`, { method: 'PUT', cache: 'no-store', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ selectionId, autoSync, expectedVersion: active?.version ?? null, expectedAutoSync: active ? !!active.autoSync : null }) })
      if (response.status === 409) throw new Error('The active tracker changed elsewhere. Reload settings and select it again.')
      if (!response.ok) throw new Error('The selected source could not be activated.')
      return response.json() as Promise<TrackerSettings>
    },
    onSuccess: async (result) => {
      setSelectionDraft(undefined)
      const key = trackerKey(projectId)
      await cache.cancelQueries({ queryKey: key })
      cache.setQueryData(key, result)
      void cache.invalidateQueries({ queryKey: [...key, 'github-access'] })
    },
  })
  const candidates = sources.data?.items.filter((item) => item.provider === 'GitHubProjects'
    || (item.provider === 'AzureDevOpsBoards' && !new URL(item.sourceUrl).pathname.includes('/_workitems/'))) ?? []
  const activeInOptions = candidates.some((item) => item.id === active?.selectionId)
  const selection = selectionDraft && selectionDraft.version === active?.version ? selectionDraft.id : active?.selectionId ?? ''
  const syncSupported = candidates.find(item => item.id === selection)?.provider === 'GitHubProjects'
    || selection === active?.selectionId && active?.provider === 'GitHubProjects'
  const canChooseTracker = settings.isSuccess && sources.isSuccess && (candidates.length > 0 || Boolean(active))
  const reloadButton = <button type="button" className="button button-secondary" aria-busy={settings.isFetching || sources.isFetching} disabled={settings.isFetching || sources.isFetching || save.isPending}
    onClick={() => { save.reset(); void settings.refetch(); void sources.refetch() }}>Reload settings</button>

  /** Deliberately activates one saved source, or selects none, without changing external state. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const selected = String(fields.get('tracker') ?? '')
    const autoSync = (candidates.find(item => item.id === selected)?.provider === 'GitHubProjects'
      || selected === active?.selectionId && active?.provider === 'GitHubProjects') && fields.get('auto-sync') === 'on'
    if (!save.isPending && settings.isSuccess && (selected !== (active?.selectionId ?? '') || autoSync !== !!active?.autoSync))
      save.mutate({ selectionId: selected || null, autoSync })
  }

  return <section className="panel" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="plug" /></span><div>
      <h2 id={`${id}-title`}>Tracker settings</h2><p>One active tracker per project.</p>
    </div></div>
    <Link className="text-link" to={`${project}/connections?provider=${active?.provider === 'AzureDevOpsBoards' ? 'azure' : 'github'}`}>Manage source links and sign-in <Icon name="arrow" /></Link>
    {settings.isPending || sources.isPending ? <p role="status">Loading tracker settings…</p> : null}
    {settings.isError || sources.isError ? <p className="notice error" role="alert">Could not load project tracker settings or saved source links.</p> : null}
    {canChooseTracker ? <form key={`${active?.version ?? 'none'}-${!!active?.autoSync}`} onSubmit={submit} className="form-divider" aria-label="Set active tracker">
      <div className="form-field"><label htmlFor={`${id}-tracker`}>Active tracker</label>
        <select id={`${id}-tracker`} name="tracker" value={selection} disabled={settings.isFetching || save.isPending}
          onChange={event => setSelectionDraft({ version: active?.version, id: event.target.value })}>
          <option value="">No active tracker</option>
          {active && !activeInOptions ? <option value={active.selectionId}>{active.sourceUrl}</option> : null}
          {candidates.map((source) => <option key={source.id} value={source.id}>{source.provider === 'GitHubProjects' ? 'GitHub' : 'Azure DevOps'} — {source.sourceUrl}</option>)}
        </select></div>
      <label><input key={selection} name="auto-sync" type="checkbox" defaultChecked={selection === active?.selectionId && active?.autoSync}
        disabled={!syncSupported || save.isPending} /> Automatically sync Prism features to GitHub Projects</label>
      <p className="secondary">For the selected GitHub board, saving a feature shares its title and brief. Mark done and Reopen set the board status to Done and Todo. This setting only supports GitHub Projects.</p>
      <div className="button-row">
        <button className="button button-primary" type="submit" aria-busy={save.isPending} disabled={settings.isFetching || save.isPending}>{save.isPending ? 'Saving…' : 'Save tracker'}</button>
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
function ConnectedBoard({ projectId, version, canManage }: { projectId: string; version: string; canManage: boolean }) {
  const cache = useQueryClient()
  const canAuthorize = useWorkspaceSession()?.account.canManageWorkstation === true
  const [params, setParams] = useSearchParams()
  const view = params.get('boardView')
  const layout = view === 'list' || view === 'github' ? view : 'workflow'
  const github = useTrackerGitHubAccess(projectId)
  const connected = github.data?.connected === true
  const api = `/api/v1/projects/${projectId}`
  const seen = useRef<string>(undefined)
  const moving = useRef(false)
  const [accessInvalidated, setAccessInvalidated] = useState(false)
  const [review, setReview] = useState<{ title: string; proof: string }>()
  const [choice, setChoice] = useState<{ card: Card; statuses: string[] }>()
  const [statusSetup, setStatusSetup] = useState<{ title: string; current: string[]; missing: string[] }>()
  const boardKey = ['project', projectId, 'board', version] as const
  const importIssues = useMutation({
    mutationFn: () => featureDeliveryRequest<{ imported: number; linked: number; skipped: number; truncated: boolean }>(
      `${api}/tracker/${version}/board/import`, { method: 'POST' }),
    onSuccess: () => {
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void cache.invalidateQueries({ queryKey: boardKey, exact: true })
    },
  })
  const board = useQuery({ queryKey: boardKey, enabled: connected, gcTime: 0,
    queryFn: async ({ signal }) => {
      try {
        const result = await readBoard(`${api}/tracker/${version}/board/read`, signal)
        if (!signal.aborted) setAccessInvalidated(false)
        return result
      } catch (error) {
        if (!signal.aborted && error instanceof BoardReadInvalidated) setAccessInvalidated(true)
        throw error
      }
    },
    retry: (failures, error) => error instanceof BoardReadBusy && failures < 2,
    retryDelay: attempt => 1000 * (attempt + 1),
    refetchInterval: query => {
      if (moving.current || query.state.error instanceof BoardReadInvalidated) return false
      if (query.state.error instanceof BoardReadRateLimited) return 180_000
      return query.state.error ? 30_000 : 90_000
    },
    refetchOnWindowFocus: query => !moving.current && !(query.state.error instanceof BoardReadPaused),
    refetchOnReconnect: query => !moving.current && !(query.state.error instanceof BoardReadPaused) })
  const move = useMutation({
    mutationFn: ({ card, status }: { card: Card; status: string }) =>
      moveBoardCard(`${api}/tracker/${version}/board/items/${encodeURIComponent(card.id)}/status`, card, status),
    retry: false,
    onMutate: async () => { await cache.cancelQueries({ queryKey: boardKey, exact: true }) },
    onSuccess: (_, { card, status }) => {
      cache.setQueryData<BoardRead>(boardKey, current => current && ({ ...current, board: { ...current.board,
        items: current.board.items.map(item => item.id === card.id && item.status === card.status ? { ...item, status } : item),
      } }))
    },
    onSettled: () => {
      moving.current = false
      setChoice(undefined)
      void cache.invalidateQueries({ queryKey: boardKey, exact: true })
    },
  })
  const setup = useMutation({
    mutationFn: (expectedStatuses: string[]) => addBoardStatuses(`${api}/tracker/${version}/board/status-options`, expectedStatuses),
    retry: false,
    onMutate: async () => { await cache.cancelQueries({ queryKey: boardKey, exact: true }) },
    onSettled: () => {
      moving.current = false
      setStatusSetup(undefined)
      void cache.invalidateQueries({ queryKey: boardKey, exact: true })
    },
  })
  const checkpoint = useQuery({ queryKey: ['project', projectId, 'board-revision', version], retry: false, enabled: connected && !(board.error instanceof BoardReadPaused),
    queryFn: ({ signal }) => configuration<{ revision: string }>(`${api}/tracker/${version}/board/revision`, signal), refetchInterval: 2500 })
  const revision = checkpoint.data?.revision
  useEffect(() => {
    if (revision === undefined || revision === seen.current) return
    const previous = seen.current
    seen.current = revision
    if (previous !== undefined && !moving.current) void cache.invalidateQueries({ queryKey: ['project', projectId, 'board', version], exact: true })
  }, [cache, projectId, version, revision])
  useEffect(() => {
    if (github.data?.connected !== false) return
    void cache.resetQueries({ queryKey: ['project', projectId, 'board', version], exact: true })
  }, [cache, github.data?.connected, projectId, version])
  if ((!connected || accessInvalidated) && (choice || statusSetup || review)) {
    setChoice(undefined)
    setStatusSetup(undefined)
    setReview(undefined)
  }
  if (!connected) return github.isPending ? <p role="status">Checking GitHub connection…</p> : <p className="notice">
    {github.isError ? 'Prism could not check board access. It will retry automatically.' : 'This board needs a GitHub Projects authorization.'}{' '}
    <Link to={`/projects/${projectId}/connections?provider=github`}>GitHub settings</Link>
  </p>
  const canEdit = canManage && github.data?.canWrite === true
  const snapshot = accessInvalidated || board.error instanceof BoardReadInvalidated ? undefined : board.data?.board
  const busy = move.isPending || setup.isPending || importIssues.isPending
  const writesPaused = github.isError || board.isError
  const choiceChanged = Boolean(choice && snapshot && (
    snapshot.items.find(card => card.id === choice.card.id && !card.detailsUnavailable)?.status !== choice.card.status
    || choice.statuses.some(status => !snapshot.statuses.includes(status))))
  const missingStatuses = snapshot ? standardStatuses.filter(status =>
    !snapshot.statuses.some(existing => existing.toLowerCase() === status.toLowerCase())) : []
  /** Preserve the observed source status when a user chooses a destination. */
  function applyMove(card: Card, status: string) {
    if (!canEdit || !snapshot || moving.current || writesPaused || status === card.status) return
    const latest = snapshot.items.find(item => item.id === card.id && !item.detailsUnavailable)
    if (!latest || latest.status !== card.status || !snapshot.statuses.includes(status)) {
      setChoice({ card, statuses: [status] })
      return
    }
    moving.current = true
    setup.reset()
    move.mutate({ card, status })
  }
  return <div className="project-board-content">
    <div className="button-row project-board-toolbar">
      <button type="button" className="button button-secondary" aria-busy={board.isFetching} disabled={busy || board.isFetching} onClick={() => {
        if (github.isError) void github.refetch()
        void board.refetch()
      }}>
        <Icon name="refresh" /> {board.error instanceof BoardReadInvalidated ? 'Check board access' : 'Refresh board'}
      </button>
      {board.isFetching ? <p className="secondary" role="status">{board.data ? 'Refreshing the GitHub board…' : 'Loading the active GitHub board…'}</p>
        : snapshot ? <p className="secondary">Last confirmed at {new Date(board.dataUpdatedAt).toLocaleTimeString()}.</p> : null}
      {canManage && snapshot ? <button type="button" className="button button-secondary" aria-busy={importIssues.isPending} disabled={busy || writesPaused}
        onClick={() => importIssues.mutate()}>{importIssues.isPending ? 'Importing issues…' : 'Import issues into Prism'}</button> : null}
    </div>
    {importIssues.data ? <p role="status">{importIssues.data.imported} imported · {importIssues.data.linked} linked to existing features.
      {importIssues.data.skipped ? ` ${importIssues.data.skipped} skipped because a unique match could not be established.` : ''}
      {importIssues.data.truncated ? ' Only the items returned by the bounded board read were checked.' : ''}</p> : null}
    {importIssues.error ? <p className="notice error" role="alert">{importIssues.error.message}</p> : null}
    {board.isError ? <p role="alert" className="notice error">{board.error.message}</p> : null}
    {snapshot && writesPaused ? <p className="notice" role="status">Showing the last confirmed board. Prism will recheck automatically. Changes are paused until access and the current board are verified.</p> : null}
    {canManage && !canEdit && board.data ? <p className="notice">Status editing requires GitHub Projects write access.{' '}
      {canAuthorize ? <Link to={`/projects/${projectId}/connections?provider=github`}>Authorize board writing in Connections</Link>
        : 'Ask a workspace Manager to authorize board writing.'}</p> : null}
    {!canManage && snapshot ? <p className="secondary">Only project Managers can move cards.</p> : null}
    {snapshot && missingStatuses.length > 0 ? <div className="notice project-board-status-setup">
      <p>{snapshot.statuses.length === 1 ? `GitHub only has ${snapshot.statuses[0]} configured. Cards in that status cannot be moved yet.`
        : 'You can add the missing standard statuses in GitHub.'} Missing: {missingStatuses.join(', ')}.</p>
      {canEdit ? <button type="button" className="button button-secondary" aria-haspopup="dialog" disabled={busy || writesPaused}
        onClick={event => {
          event.currentTarget.focus()
          setStatusSetup({ title: snapshot.title, current: snapshot.statuses, missing: missingStatuses })
        }}>Add missing statuses</button> : null}
    </div> : null}
    {setup.isSuccess ? <p className="notice" role="status">{setup.data.length ? `Added GitHub statuses: ${setup.data.join(', ')}.`
      : 'All standard statuses are already available.'}</p> : null}
    {setup.isError ? <p className="notice error" role="alert">{setup.error.message}</p> : null}
    {move.isPending ? <p className="secondary" role="status">Saving status in GitHub…</p> : null}
    {move.isSuccess ? <p className="notice" role="status">Moved “{move.variables.card.title}” to {move.variables.status}.</p> : null}
    {move.isError ? <p className="notice error" role="alert">{move.error.message}</p> : null}
    {snapshot ? (
      <GitHubBoard board={snapshot} layout={layout} editor={canEdit ? {
        disabled: busy || writesPaused,
        onMove: applyMove,
        onChoose: (card, statuses) => setChoice({ card, statuses }),
      } : undefined} onLayoutChange={next => setParams(current => {
        const updated = new URLSearchParams(current)
        if (next === 'workflow') updated.delete('boardView')
        else updated.set('boardView', next)
        return updated
      })} featurePath={`/projects/${projectId}/features`} renderCardActions={(card) => card.linkedFeatureId
        ? <div className="button-row board-card-actions"><Link className="button button-secondary" to={`/projects/${projectId}/features/${card.linkedFeatureId}`}>Open in Prism <Icon name="arrow" /></Link></div>
        : canManage && card.linkProof ? <div className="button-row board-card-actions">
          <button className="button button-secondary" type="button" aria-haspopup="dialog" disabled={writesPaused} onClick={() => setReview({ title: card.title, proof: card.linkProof! })}>Link existing feature</button>
          {writesPaused ? <button type="button" className="button button-secondary" disabled>Add Prism details</button> : <Link className="button button-secondary" to={`/projects/${projectId}/features/new`}
            state={{ featureListSearch: params.toString(), boardCard: { key: `github-card-${card.id}`, name: card.title.slice(0, 160), proof: card.linkProof } }}>Add Prism details</Link>}
        </div> : null} />
    ) : null}
    {choice && snapshot ? <CreateDialog title={`Move ${choice.card.title}`} description={choiceChanged ? 'The card or its available statuses changed. Close this dialog and review the current card.'
      : writesPaused ? 'The latest board read could not be confirmed. Refresh the board before moving this card.' : 'Choose the new Status for this card in GitHub Projects.'}
      submitLabel="Move card" pendingLabel="Moving…" pending={move.isPending} error={null} submitIcon={false}
      submitDisabled={!canEdit || writesPaused || choiceChanged}
      onDismiss={() => setChoice(undefined)} onSubmit={event => {
        event.preventDefault()
        const status = new FormData(event.currentTarget).get('status')
        if (typeof status === 'string' && choice.statuses.includes(status)) applyMove(choice.card, status)
      }}>
      <label className="form-field">GitHub status<select name="status" defaultValue={choice.statuses.length === 1 ? choice.statuses[0] : ''} required>
        <option value="" disabled>Select a status</option>
        {choice.statuses.map(status => <option key={status} value={status}>{status}</option>)}
      </select></label>
    </CreateDialog> : null}
    {statusSetup && snapshot ? <CreateDialog title="Add missing GitHub statuses" description={`Add these options to the Status field on ${statusSetup.title}. Existing statuses and cards stay as they are.`}
      submitLabel="Add statuses" pendingLabel="Adding…" pending={setup.isPending} error={null} submitIcon={false}
      submitDisabled={!canEdit || writesPaused} onDismiss={() => setStatusSetup(undefined)} onSubmit={event => {
        event.preventDefault()
        if (!canEdit || moving.current || writesPaused) return
        moving.current = true
        move.reset()
        setup.mutate(statusSetup.current)
      }}>
      <ul className="compact-list">{statusSetup.missing.map(status => <li key={status}>{status}</li>)}</ul>
    </CreateDialog> : null}
    {review && snapshot ? <LinkExistingFeatureDialog projectId={projectId} title={review.title} proof={review.proof} blocked={writesPaused} onDismiss={() => setReview(undefined)} /> : null}
  </div>
}

const standardStatuses = ['Todo', 'In Progress', 'In Review', 'Done']

/** A confirmed list is followed by a fresh board read; an uncertain write is never retried. */
async function addBoardStatuses(url: string, expectedStatuses: string[]): Promise<string[]> {
  const fallback = 'GitHub did not confirm the new statuses. Check the refreshed board before trying again.'
  const response = await fetch(url, { method: 'POST', cache: 'no-store', redirect: 'error',
    headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ expectedStatuses }),
  }).catch(() => { throw new Error(fallback) })
  const result = await response.json().catch(() => null)
  if (response.ok && result?.outcome === 'Confirmed' && Array.isArray(result.added)
    && result.added.every((status: unknown) => typeof status === 'string')) return result.added
  if (result?.outcome === 'StatusChanged') throw new Error('The GitHub status options changed. Review the refreshed list before trying again.')
  if (result?.outcome === 'StatusUnavailable') throw new Error('GitHub did not return an editable Status field. Open the board in GitHub to check its settings.')
  if (result?.outcome !== 'Unconfirmed' && typeof result?.outcome === 'string' && Object.hasOwn(moveErrors, result.outcome))
    throw new Error(moveErrors[result.outcome])
  if (response.status === 401 || response.status === 403) throw new Error('Your Prism session does not have permission to add board statuses.')
  if (response.status === 409 && typeof result?.title === 'string') throw new Error(result.title)
  throw new Error(fallback)
}

const moveErrors: Record<string, string> = {
  WriteAccessRequired: 'GitHub Projects write authorization is required. Check the connection before trying again.',
  AccessDenied: 'The connected GitHub account cannot edit this board.',
  StatusChanged: 'This card’s status changed in GitHub. Check the refreshed board before moving it again.',
  StatusUnavailable: 'This status is no longer available in GitHub. Check the refreshed board.',
  TrackerChanged: 'The active tracker changed. Reload Features before moving a card.',
  ItemUnavailable: 'This card is no longer editable on the active board.',
  RateLimited: 'GitHub is rate limiting changes. Wait before moving this card again.',
  Unconfirmed: 'GitHub did not confirm the move. Check the refreshed status before trying again.',
  Unavailable: 'GitHub could not verify this card. Its status was not changed by Prism.',
}

/** A move is never retried automatically, even when the provider reply is lost. */
async function moveBoardCard(url: string, card: Card, status: string) {
  const fallback = moveErrors.Unconfirmed
  const response = await fetch(url, { method: 'PUT', cache: 'no-store', redirect: 'error',
    headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ expectedStatus: card.status, status, nodeId: card.nodeId ?? null }),
  }).catch(() => { throw new Error(fallback) })
  const result = await response.json().catch(() => null)
  if (response.ok && result?.outcome === 'Confirmed' && result.status === status) return
  if (typeof result?.outcome === 'string' && Object.hasOwn(moveErrors, result.outcome)) throw new Error(moveErrors[result.outcome])
  if (response.status === 401 || response.status === 403) throw new Error('Your Prism session does not have permission to move this card.')
  if (response.status === 409 && typeof result?.title === 'string') throw new Error(result.title)
  throw new Error(fallback)
}
