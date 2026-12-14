import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent, type ReactNode } from 'react'
import { Link } from 'react-router'
import { githubApi, githubRequest as request, githubStatusKey as statusKey, type GitHubStatus, type useGitHubStatus } from './githubProjectsApi'
import { ProviderSourceLinks } from './ProviderConnections'
import { Badge, Icon, type ProjectOption } from './WorkspaceUi'
import { credentialInputType } from './credentialInput'

const callbackUrl = 'https://localhost:5081/oauth/mcp/github'
type Card = { id: string; title: string; status: string | null; kind: string; url: string | null; detailsUnavailable: boolean; linkProof?: string | null; linkedFeatureId?: string | null }
type Board = { title: string; url: string; statuses: string[]; items: Card[]; truncated: boolean }
type BoardRead = { status: string; board: Board | null; phase?: string | null }

const messages: Record<string, string> = {
  SignInRequired: 'The GitHub session ended. Connect GitHub again to read this board.',
  AccessDenied: 'GitHub denied access. Check that the connected account can open this board and that any organization policy permits access.',
  BoardNotAccessible: 'GitHub could not find this board for the connected account. Open the saved link in GitHub to verify the board and account.',
  RateLimited: 'GitHub is rate limiting requests. Wait before trying again.',
  ReadRejected: 'GitHub rejected this read. Verify the signed-in account can open the project in GitHub.',
  UnsupportedTools: 'The GitHub MCP server did not advertise compatible Projects read tools.',
  UnverifiedBoard: 'GitHub replied, but the response did not match the selected board or the expected Projects format.',
  ProtocolError: 'The GitHub MCP server failed to complete this operation. This is separate from GitHub sign-in.',
  ReadTimedOut: 'GitHub did not finish the board read in time. Try Load board again.',
  ReadFailed: 'IBM DEV PRISM-AI encountered an unexpected error while reading the board.',
  Unavailable: 'The connection to GitHub MCP failed. Try again later.',
}

const phases: Record<string, string> = {
  Initialize: 'opening the MCP connection',
  DiscoverTools: 'discovering GitHub Projects tools',
  ReadProject: 'reading the board details',
  ReadFields: 'reading the board columns',
  ReadItems: 'reading the board cards',
}

function boardFailure(result: BoardRead) {
  const status = Object.hasOwn(messages, result.status) ? messages[result.status] : 'The GitHub board could not be loaded.'
  const phase = result.phase && Object.hasOwn(phases, result.phase) ? phases[result.phase] : null
  return phase ? `${status} Failed while ${phase}.` : status
}

function json(method: 'POST' | 'PUT', data: object): RequestInit {
  return { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data) }
}

export function GitHubProjectsPanel({ status, projectId, projects, projectsLoading, expanded }: {
  status: ReturnType<typeof useGitHubStatus>; projectId?: string; projects?: ProjectOption[]; projectsLoading?: boolean; expanded: boolean
}) {
  const client = useQueryClient()
  const setupId = useId()
  const [showSetup, setShowSetup] = useState(false)
  const [saving, setSaving] = useState(false)
  const [notice, setNotice] = useState<{ text: string; error?: boolean }>()
  const state = status.data
  const connection = useMutation({
    mutationFn: async (operation: 'connect' | 'connect-write' | 'disconnect') => {
      if (operation === 'disconnect') {
        return request<GitHubStatus>(`${githubApi}/disconnect`, { method: 'POST' })
      }
      const result = await request<{ authorizationUrl: string }>(`${githubApi}/connect`, json('POST', {
        projectId: projectId ?? null, writeProjects: operation === 'connect-write',
      }))
      const url = new URL(result.authorizationUrl)
      if (url.origin !== 'https://github.com' || url.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub sign-in address.')
      window.location.assign(url.href)
      return null
    },
    onSuccess: async (result) => {
      if (result) {
        read.reset()
        await updateStatus(result)
      }
    },
  })
  const read = useMutation({
    mutationFn: (id: string) => request<BoardRead>(`/api/v1/projects/${encodeURIComponent(projectId ?? '')}/mcp/github/boards/${encodeURIComponent(id)}/read`,
      { method: 'POST' }, (body): body is BoardRead => typeof body === 'object' && body !== null && 'status' in body
        && typeof body.status === 'string' && Object.hasOwn(messages, body.status) && 'board' in body && body.board === null),
    onSuccess: async (result) => {
      if (result.status === 'SignInRequired') await client.invalidateQueries({ queryKey: statusKey })
    },
  })
  const busy = saving || connection.isPending || read.isPending
  const connected = !status.isError && state?.connected

  async function updateStatus(value: GitHubStatus) {
    await client.cancelQueries({ queryKey: statusKey })
    client.setQueryData(statusKey, value)
  }

  async function changeCredentials(options: RequestInit, success: string) {
    setSaving(true)
    setNotice(undefined)
    connection.reset()
    try {
      // Keep the secret out of React Query's mutation cache and browser storage.
      const value = await request<GitHubStatus>(`${githubApi}/credentials`, options)
      read.reset()
      await updateStatus(value)
      setNotice({ text: success })
      setShowSetup(false)
    } catch (error) {
      setNotice({ text: error instanceof Error ? error.message : 'GitHub credential setup failed.', error: true })
    } finally { setSaving(false) }
  }

  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || !state?.canEdit) return
    const form = event.currentTarget
    const values = new FormData(form)
    const clientId = String(values.get('clientId') ?? '').trim()
    const clientSecret = String(values.get('clientSecret') ?? '').trim()
    if (![clientId, clientSecret].every((value) => value.length > 0 && value.length <= 512 && !/[\s\p{Cc}]/u.test(value))) {
      setNotice({ text: 'Enter both values without spaces or control characters.', error: true })
      return
    }
    form.reset()
    void changeCredentials(json('PUT', { clientId, clientSecret }), 'Credentials saved on this PC. Select Connect GitHub to continue.')
  }

  return <>
    <p>{connected ? (state?.canWriteProjects ? 'Board writing is authorized for explicitly approved delivery actions.' : 'Your GitHub account is connected for reading project boards.')
      : 'Connect your GitHub account to view GitHub Projects boards.'}</p>
    <p className="secondary"><strong>Cont comun pe acest PC.</strong> Global și This project folosesc aceeași autentificare GitHub. Doar linkurile către boarduri sunt specifice proiectului.</p>
    {!projectId ? <GitHubProjectPicker projects={projects} loading={projectsLoading} /> : null}
    {status.isError ? <p className="notice error" role="alert">Could not load the local GitHub setup status.</p> : null}
    {state?.source === 'Local' && state.configured ? <p className="notice">OAuth credentials and verified sessions are protected on this PC. Reconnect if the session expires or GitHub revokes access. Another PC needs its own setup.</p> : null}
    {state && !state.configured ? <p className="notice">This PC does not have a usable saved OAuth client. Set up the GitHub OAuth App credentials once; never enter your GitHub password here.</p> : null}
    <div className="button-row">
      {state?.canEdit ? <button type="button" className="button button-secondary" disabled={busy}
        aria-expanded={showSetup} aria-controls={setupId} onClick={() => setShowSetup(!showSetup)}>{state.configured ? 'Edit GitHub credentials' : 'Set up GitHub sign-in'}</button> : null}
      {!connected ? <button type="button" className="button button-primary" disabled={busy || status.isError || !state?.configured}
        onClick={() => { setNotice(undefined); connection.mutate('connect') }}>Connect GitHub</button> : null}
      {state?.configured && !state.canWriteProjects ? <button type="button" className="button button-secondary" disabled={busy || status.isError}
        onClick={() => { setNotice(undefined); connection.mutate('connect-write') }}>Authorize board writing</button> : null}
      {connected ? <button type="button" className="button button-secondary" disabled={busy}
        onClick={() => {
          if (!window.confirm('Deconectezi GitHub Projects pentru toate proiectele de pe acest PC? Linkurile salvate rămân intacte.')) return
          setNotice(undefined)
          connection.mutate('disconnect')
        }}>Disconnect locally</button> : null}
    </div>
    {state?.source === 'External' ? <p className="secondary">The OAuth client is managed by backend configuration.</p> : null}
    {state && !state.canEdit && state.source !== 'External' ? <p className="secondary">In-app credential setup requires Windows protected storage. Configure the client on the backend on this system.</p> : null}
    {state?.source === 'Unreadable' ? <p className="notice">The saved credentials are unreadable. Replace or remove them.</p> : null}
    <div id={setupId} className="notice mcp-setup" hidden={!showSetup || !expanded || !state?.canEdit}>
      {showSetup && expanded && state?.canEdit ? <>
        <h3>Register a GitHub OAuth App</h3>
        <ol>
          <li>On GitHub, open <a href="https://github.com/settings/applications/new" target="_blank" rel="noopener noreferrer">New OAuth App</a> and name it DevPrism Local.</li>
          <li>Set the Homepage URL to <code>https://localhost:5081</code>.</li>
          <li>Set the Authorization callback URL to <code>{callbackUrl}</code>.</li>
          <li>Register the app, generate a client secret, then enter the Client ID and Client Secret here. For rotation, generate a replacement at GitHub, save it here, reconnect and revoke the old secret at GitHub.</li>
        </ol>
        <form onSubmit={save} method="post" autoComplete="off" aria-label="GitHub OAuth credentials">
          <div className="form-field"><label htmlFor={`${setupId}-client`}>Client ID</label><input id={`${setupId}-client`} name="clientId" required maxLength={512} autoComplete="off" spellCheck={false} disabled={busy} /></div>
          <div className="form-field"><label htmlFor={`${setupId}-secret`}>Client Secret</label><input id={`${setupId}-secret`} name="clientSecret" className="masked-credential" type={credentialInputType()} required maxLength={520} autoComplete="off" autoCapitalize="off" spellCheck={false} disabled={busy} /></div>
          <div className="button-row">
            <button type="submit" className="button button-primary" disabled={busy}>Save credentials</button>
            {state.source === 'Local' || state.source === 'Unreadable' ? <button type="button" className="button button-secondary" disabled={busy}
              onClick={() => { if (window.confirm('Remove the GitHub client credentials and sign out on this PC?')) void changeCredentials({ method: 'DELETE' }, 'Local GitHub credentials removed.') }}>Remove local credentials</button> : null}
          </div>
        </form>
      </> : null}
    </div>
    {notice ? <p className={`notice${notice.error ? ' error' : ''}`} role={notice.error ? 'alert' : 'status'}>{notice.text}</p> : null}
    {connection.error ? <p className="notice error" role="alert">{connection.error.message}</p> : null}
    {projectId ? <>
        <ProviderSourceLinks projectId={projectId} provider="GitHubProjects" active={expanded} onRemoved={(id) => { if (read.variables === id) read.reset() }}
          renderReadCheck={(id) => <button type="button" className="button button-secondary" disabled={!connected || busy}
            onClick={() => read.mutate(id)}><Icon name="refresh" /> {read.isPending && read.variables === id ? 'Loading…' : read.data?.board && read.variables === id ? 'Refresh board' : 'Load board'}</button>} />
        {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
        {read.data && !read.data.board ? <p className="notice error" role="alert">{boardFailure(read.data)}</p> : null}
        {connected && read.data?.board ? <GitHubBoard board={read.data.board} /> : null}
      </> : null}
  </>
}

function GitHubProjectPicker({ projects, loading }: { projects?: ProjectOption[]; loading?: boolean }) {
  const id = useId()
  const [selected, setSelected] = useState('')
  const project = projects?.length === 1 ? projects[0] : projects?.find((entry) => entry.id === selected)
  return <section className="form-divider" aria-labelledby={`${id}-heading`}>
    <h3 id={`${id}-heading`}>Add a board to a project</h3>
    <p className="secondary">Open the local project where you want to paste your GitHub board URL.</p>
    {loading ? <p className="secondary" role="status">Loading local projects…</p>
      : projects?.length ? <div className="button-row">
        {projects.length > 1 ? <><label htmlFor={id} className="visually-hidden">Local project</label>
          <select id={id} value={project?.id ?? ''} onChange={(event) => setSelected(event.target.value)}>
            <option value="">Select a local project</option>
            {projects.map((entry) => <option key={entry.id} value={entry.id}>{entry.name}</option>)}
          </select></> : null}
        {project ? <Link className="button button-primary" to={`/projects/${encodeURIComponent(project.id)}/connections?provider=github`}>Open GitHub boards in {project.name} <Icon name="arrow" /></Link> : null}
      </div>
      : <div className="button-row"><Link className="button button-secondary" to="/projects">Open local projects <Icon name="arrow" /></Link></div>}
  </section>
}

/** Renders a read-only Projects snapshot in Connections or Feature Explorer. */
export function GitHubBoard({ board, renderCardActions, featurePath }: { board: Board; renderCardActions?: (card: Card) => ReactNode; featurePath?: string }) {
  const heading = useId()
  const columns = new Map<string | null, Card[]>(board.statuses.map((status) => [status, []]))
  for (const card of board.items) {
    const items = columns.get(card.status)
    if (items) items.push(card)
    else columns.set(card.status, [card])
  }
  return <section className="form-divider github-board" aria-labelledby={heading}>
    <div className="github-board-heading">
      <h3 id={heading}>{board.title}</h3><Badge>Read only</Badge>
      <a className="text-link" href={board.url} target="_blank" rel="noopener noreferrer">Open in GitHub <Icon name="arrow" /></a>
    </div>
    <p className="secondary">Grouped by the project’s Status field. GitHub view filters and layout aren’t copied.</p>
    {board.truncated ? <p className="notice">Showing the first 200 project items. Additional items were not loaded.</p> : null}
    {!columns.size ? <p className="notice">This board has no visible items.</p> :
      <div className="github-board-grid">
        {[...columns].map(([status, items]) => <section className="github-board-column" key={status === null ? 'unset' : `status:${status}`}>
          <h4>{status ?? 'No status'} <span>{items.length}</span></h4>
          {items.length ? <ul className="compact-list">
            {items.map((item) => <li key={item.id}>
              {featurePath && item.linkedFeatureId ? <Link className="text-link" to={`${featurePath}/${item.linkedFeatureId}`}>{item.title}</Link>
                : item.url ? <a className="text-link" href={item.url} target="_blank" rel="noopener noreferrer">{item.title}</a> : <strong>{item.title}</strong>}
              {item.detailsUnavailable ? <small>GitHub did not expose item details.</small> : null}
              {renderCardActions?.(item)}
            </li>)}
          </ul> : <p className="secondary">No items</p>}
        </section>)}
      </div>}
  </section>
}
