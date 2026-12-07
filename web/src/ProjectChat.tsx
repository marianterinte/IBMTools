// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. Shared project-scoped chat view, modal and persisted history.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { Link } from 'react-router'
import { FeatureCreateDialog } from './FeatureCreateDialog'
import { ContextCard, CreateDialog, Icon, PageIntro, WorkspaceColumns, type ProjectOption } from './WorkspaceUi'
import { kindLabel, registryParams, type FeatureKind, type RegistryFilter, type RegistryPage } from './featureRegistry'

type Draft = { key: string; name: string; description: string; kind?: FeatureKind | null }
type Reply = {
  origin: 'LocalSearch' | 'LocalDraft' | 'IbmDraft' | 'Clarify'
  matches: { id: string; key: string; name: string; kind?: FeatureKind | null }[]
  filter?: RegistryFilter | null
  guidance?: string | null
  truncated: boolean
  draft: Draft | null
  model?: { modelId: string; elapsedMs: number | null; inputTokens: number | null; outputTokens: number | null } | null
}
type ProfileStatus = { id: string; client: string | null; testStatus: string; modelId: string | null }
type Turn = { id: string; text: string; createdAt: string; reply: Reply }
type Session = { id: string; createdAt: string; updatedAt: string; turnCount: number }
type History = { session: Session; turns: Turn[] }

/** Uses the loopback API only. The server sends text to IBM only for an explicitly approved draft. */
async function chatRequest<T>(path: string, options?: RequestInit): Promise<T> {
  const response = await fetch(path, { ...options, cache: 'no-store', redirect: 'error' })
  if (response.status === 404) throw new Error('This project or session is no longer available.')
  if ([400, 409, 422, 429, 502, 504].includes(response.status)) {
    const problem = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
    throw new Error((problem?.errors ? Object.values(problem.errors).flat()[0] : problem?.title) || 'Check your message and try again.')
  }
  if (!response.ok) throw new Error('Local chat is unavailable. Check the workspace and try again.')
  return response.status === 204 ? undefined as T : response.json()
}

/** The full-page chat uses the same sessions and permissions as the corner launcher. */
export function ProjectChat({ projectId }: { projectId: string }) {
  return <>
    <PageIntro eyebrow="Project / Chat" title="Project" accent="chat" description="Describe a feature, let IBM draft the details, then review and save it locally. You can also search or draft without IBM." hero />
    <WorkspaceColumns context={<ContextCard title="Project scope" icon="info">
      <p>IBM drafting sends only the message you approve, not chat history, project records, board data or files. The draft is a suggestion, not a tracker item or a code change.</p>
      <p>Ask for features or user stories in this project. Local search uses the same registry as Feature Explorer. Conversations are stored in the workspace database; do not enter secrets.</p>
      <Link to="/settings/ai" className="text-link">AI settings <Icon name="arrow" /></Link>
    </ContextCard>}>
      <Conversation projectId={projectId} />
    </WorkspaceColumns>
  </>
}

/** Opens an accessible modal from any ready workspace page. Projectless pages ask for a scope. */
export function ProjectChatLauncher({ project, projects }: { project?: ProjectOption; projects: ProjectOption[] }) {
  const [open, setOpen] = useState(false)
  const [picked, setPicked] = useState('')
  const titleId = useId()
  const selectId = useId()
  const dialog = useRef<HTMLDialogElement>(null)
  const selection = project ?? projects.find((entry) => entry.id === picked)

  useLayoutEffect(() => {
    const node = dialog.current
    if (!open || !node) return
    node.showModal()
    return () => node.close()
  }, [open])

  return <>
    <button type="button" className="button button-primary chat-launcher" aria-haspopup="dialog" onClick={() => setOpen(true)}><Icon name="chat" /> AI chat</button>
    {open ? <dialog className="panel chat-modal" aria-labelledby={titleId} ref={dialog} onCancel={(event) => { event.preventDefault(); setOpen(false) }}>
      <header className="chat-modal-header"><div><h2 id={titleId}>AI chat</h2><p>{selection?.name ?? 'Choose a project'}</p></div>
        <button autoFocus type="button" className="button button-secondary" onClick={() => setOpen(false)} aria-label="Close AI chat">Close</button>
      </header>
      {!project && projects.length ? <div className="form-field chat-project"><label htmlFor={selectId}>Chat project</label>
        <select id={selectId} value={picked} onChange={(event) => setPicked(event.target.value)}>
          <option value="">Select a project</option>{projects.map((option) => <option key={option.id} value={option.id}>{option.name}</option>)}
        </select></div> : null}
      {selection ? <Conversation key={selection.id} projectId={selection.id} /> : <p className="notice">{projects.length ? 'Select a project to open its sessions.' : 'Create or open a project before starting a chat.'}</p>}
    </dialog> : null}
  </>
}

/** Reads only the opaque last-selected session ID from this browser. */
function lastSelected(projectId: string) {
  try { return localStorage.getItem(`devprism.chat.active.${projectId}`) ?? '' } catch { return '' }
}

/** Uses server-persisted transcripts; choosing a new session never overwrites previous ones. */
function Conversation({ projectId }: { projectId: string }) {
  const id = useId()
  const cache = useQueryClient()
  const [selected, setSelected] = useState(() => lastSelected(projectId))
  const key = ['project', projectId, 'chat', 'sessions'] as const
  const api = `/api/v1/projects/${projectId}/chat/sessions`
  const list = useQuery({ queryKey: key, queryFn: ({ signal }) => chatRequest<{ items: Session[] }>(api, { signal }), retry: false })
  const settings = useQuery({ queryKey: ['ibm-ai-profiles'], retry: false,
    queryFn: ({ signal }) => chatRequest<ProfileStatus[]>('/api/v1/ai/profiles', { signal }) })
  const ibmModel = settings.isSuccess ? settings.data.find((profile) => profile.id === 'coding-agents'
    && profile.client === 'opencode' && profile.testStatus === 'Ready')?.modelId ?? null : null
  const active = list.data?.items.find((session) => session.id === selected) ?? list.data?.items[0]
  const [sending, setSending] = useState(false)

  /** Remembers only the selected ID; session content stays in PostgreSQL. */
  function choose(sessionId: string) {
    setSelected(sessionId)
    try { localStorage.setItem(`devprism.chat.active.${projectId}`, sessionId) } catch { /* Storage permission is optional. */ }
  }

  const change = useMutation({
    mutationFn: async (operation: { delete: string } | { create: true }): Promise<Session | null> => {
      if ('delete' in operation) {
        await chatRequest<void>(`${api}/${operation.delete}`, { method: 'DELETE' })
        return null
      }
      return chatRequest<Session>(api, { method: 'POST' })
    },
    onSuccess: async (session, operation) => {
      await cache.cancelQueries({ queryKey: key, exact: true })
      if (session) {
        cache.setQueryData<{ items: Session[] }>(key, (old) => ({ items: [session, ...(old?.items ?? [])] }))
        choose(session.id)
      } else if ('delete' in operation) {
        cache.removeQueries({ queryKey: [...key, operation.delete] })
        cache.setQueryData<{ items: Session[] }>(key, (old) => ({ items: (old?.items ?? []).filter((value) => value.id !== operation.delete) }))
        choose('')
      }
      await cache.invalidateQueries({ queryKey: key, exact: true })
    },
  })

  return <section className="panel conversation" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="chat" /></span><div><h2 id={`${id}-title`}>Conversation</h2>
      <p>{ibmModel ? 'IBM drafting available · saved OpenCode profile' : 'IBM drafting needs an OpenCode profile'}</p></div></div>
    {!ibmModel && !settings.isPending ? <p className="secondary">{settings.isError ? 'Could not read the IBM profile. ' : 'For IBM drafting, save an OpenCode key and model in '}
      <Link to="/settings/ai" className="text-link">AI settings</Link>{settings.isError ? ' can help verify the setup.' : '.'}</p> : null}
    <div className="chat-session-actions">
      {list.data?.items.length ? <div className="form-field"><label htmlFor={`${id}-session`}>Saved session</label>
        <select id={`${id}-session`} value={active?.id ?? ''} disabled={sending || change.isPending} onChange={(event) => choose(event.target.value)}>
          {list.data.items.map((session) => <option key={session.id} value={session.id}>{new Date(session.createdAt).toLocaleString()} · {session.turnCount} {session.turnCount === 1 ? 'exchange' : 'exchanges'}</option>)}
        </select></div> : null}
      <div className="button-row"><button type="button" className="button button-primary" disabled={!list.isSuccess || change.isPending || sending} onClick={() => change.mutate({ create: true })}>New session</button>
        {active ? <button type="button" className="button button-secondary" disabled={change.isPending || sending}
          onClick={() => { if (window.confirm('Delete this local conversation? Saved features will not be deleted.')) change.mutate({ delete: active.id }) }}>Delete session</button> : null}</div>
    </div>
    {list.isPending ? <p role="status">Loading saved sessions…</p> : null}
    {list.error || change.error ? <p className="notice error" role="alert">{(change.error ?? list.error)?.message}</p> : null}
    {list.isSuccess && !active ? <p>Start a new session to use project chat.</p> : null}
    {active && list.isSuccess ? <SessionTranscript key={active.id} path={`${api}/${active.id}`} projectId={projectId} queryKey={[...key, active.id]}
      listKey={key} onSending={setSending} ibmModel={ibmModel} changingSession={change.isPending} /> : null}
  </section>
}

/** Renders one scope and preserves an idempotency ID when retrying an unchanged message. */
function SessionTranscript({ projectId, path, queryKey, listKey, onSending, ibmModel, changingSession }: {
  projectId: string; path: string; queryKey: readonly string[]; listKey: readonly string[]; onSending: (value: boolean) => void; ibmModel: string | null
  changingSession: boolean
}) {
  const id = useId()
  const cache = useQueryClient()
  const [text, setText] = useState('')
  const [ibmPreview, setIbmPreview] = useState<string>()
  const [reviewing, setReviewing] = useState<Draft>()
  const requestId = useRef<{ intent: 'auto' | 'ai-draft'; id: string }>(null)
  const log = useRef<HTMLDivElement>(null)
  const history = useQuery({ queryKey, queryFn: ({ signal }) => chatRequest<History>(path, { signal }), retry: false, gcTime: 0 })
  const turns = history.data?.turns
  useEffect(() => { if (log.current) log.current.scrollTop = log.current.scrollHeight }, [turns?.length])
  const send = useMutation({
    mutationFn: (input: { intent: 'auto' | 'ai-draft'; text: string; requestId: string; allowIbm?: boolean }) => chatRequest<Turn>(`${path}/messages`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(input),
    }),
    onSuccess: async () => {
      setText('')
      setIbmPreview(undefined)
      requestId.current = null
      await Promise.all([cache.invalidateQueries({ queryKey, exact: true }), cache.invalidateQueries({ queryKey: listKey, exact: true })])
    },
    onSettled: () => onSending(false),
  })

  const canCompose = history.isSuccess && !changingSession && !send.isPending && (turns?.length ?? 0) < 50
  const canSend = canCompose && !!text.trim()

  /** Local requests never leave Prism. IBM receives only the exact text the operator reviewed. */
  function submit(intent: 'auto' | 'ai-draft', approvedText?: string) {
    if (!canSend || (intent === 'ai-draft' && (!ibmModel || !approvedText || approvedText !== text.trim()))) return
    if (requestId.current?.intent !== intent) requestId.current = { intent, id: crypto.randomUUID() }
    onSending(true)
    send.mutate({ intent, text: approvedText ?? text.trim(), requestId: requestId.current.id,
      ...(intent === 'ai-draft' ? { allowIbm: true } : {}) })
  }

  return <>
    <div role="log" aria-label="Conversation transcript" className="chat-history" ref={log}>
      {history.isPending ? <p role="status">Loading conversation…</p> : null}
      {history.isError ? <p className="notice error" role="alert">{history.error.message}</p> : null}
      {turns?.length === 0 ? <p>No messages yet. Try “list all features” or “create user story: Half-star ratings”.</p> : null}
      {turns?.map((turn) => <article className="review-panel" key={turn.id}>
        <strong>You</strong><p className="record-text">{turn.text}</p>
        <strong>{turn.reply.origin === 'LocalSearch' ? 'Local search' : turn.reply.origin === 'IbmDraft' ? 'IBM feature draft' : turn.reply.origin === 'Clarify' ? 'Prism' : 'Local draft'}</strong>
        {turn.reply.guidance ? <p className="record-text">{turn.reply.guidance}</p> : null}
        {turn.reply.model ? <p className="secondary">Model: {turn.reply.model.modelId}</p> : null}
        {turn.reply.origin === 'LocalSearch' ? <ChatMatches projectId={projectId} reply={turn.reply} /> : null}
        {turn.reply.draft ? <><p className="record-text">{turn.reply.draft.name} — {kindLabel(turn.reply.draft.kind)} draft only</p>
          {turn.reply.origin === 'IbmDraft' ? <p className="record-text">{turn.reply.draft.description}</p> : null}
          <button type="button" className="button button-secondary" aria-haspopup="dialog" onClick={() => setReviewing(turn.reply.draft ?? undefined)}>Review draft</button></> : null}
      </article>)}
    </div>
    {(turns?.length ?? 0) >= 50 ? <p className="notice">This session reached 50 exchanges. Start a new session to continue.</p> : null}
    <form className="form-divider chat-composer" onSubmit={(event: FormEvent<HTMLFormElement>) => { event.preventDefault(); submit('auto') }} aria-label="Send project chat message">
      <div className="form-field"><label htmlFor={`${id}-text`}>Message</label>
        <textarea id={`${id}-text`} value={text} rows={3} maxLength={2200} required placeholder="e.g. list all user stories about ratings"
          disabled={!canCompose}
          onChange={(event) => { setText(event.target.value); requestId.current = null; send.reset() }} /></div>
      <div className="button-row">
        <button type="submit" className="button button-primary" disabled={!canSend}>{send.isPending ? 'Working…' : 'Send'}</button>
        {ibmModel ? <button type="button" className="button button-secondary" disabled={!canSend} aria-haspopup="dialog"
          onClick={() => { send.reset(); setIbmPreview(text.trim()) }}>Draft with IBM</button> : null}
      </div>
      {send.error && !ibmPreview ? <p role="alert" className="notice error">{send.error.message}</p> : null}
    </form>
    {ibmPreview ? <CreateDialog title="Send this message to IBM?" description="Only the message below is sent, not project records or chat history. Nothing is created until you review the returned draft and save it locally."
      submitLabel="Send to IBM" pendingLabel="Generating draft…" pending={send.isPending} error={send.error}
      onDismiss={() => setIbmPreview(undefined)} onSubmit={(event) => { event.preventDefault(); submit('ai-draft', ibmPreview) }}>
      <p className="record-text">{ibmPreview}</p>
    </CreateDialog> : null}
    {reviewing ? <FeatureCreateDialog projectId={projectId} draft={reviewing} onDismiss={() => setReviewing(undefined)} /> : null}
  </>
}

/** Keeps historical results intact until the operator opts to browse current, paginated registry matches. */
function ChatMatches({ projectId, reply }: { projectId: string; reply: Reply }) {
  const filter = reply.filter
  const [live, setLive] = useState(false)
  const [after, setAfter] = useState<string | null>(null)
  const base = `/projects/${projectId}/features`
  const query = useQuery({
    queryKey: ['project', projectId, 'features', 'list', filter?.search ?? '', filter?.kind ?? null, after],
    enabled: live && !!filter, retry: false,
    queryFn: ({ signal }) => chatRequest<RegistryPage>(`/api/v1${base}?${registryParams(filter ?? { search: '' }, after)}`, { signal }),
  })
  const matches = live ? query.data?.items : reply.matches
  return <>
    {live && query.isPending ? <p role="status">Loading current matches…</p> : null}
    {live && query.isError ? <p className="notice error" role="alert">Current registry matches are unavailable.</p> : null}
    {matches?.length ? <ul className="compact-list">{matches.map((match) => <li key={match.id}>
      <Link to={`${base}/${match.id}`} className="text-link">{match.name}</Link> <small>{kindLabel(match.kind)} · {match.key}</small>
    </li>)}</ul> : matches?.length === 0 ? <p>No matching local items in this project.</p> : null}
    {!live && reply.truncated ? <p>Showing the first 8 matches at the time of your message.</p> : null}
    <div className="button-row">
      {!live && filter ? <button className="button button-secondary" type="button" onClick={() => setLive(true)}>Browse current matches</button> : null}
      {live && after ? <button className="button button-secondary" type="button" onClick={() => setAfter(null)}>First page</button> : null}
      {live && query.data?.nextCursor ? <button className="button button-secondary" type="button" onClick={() => setAfter(query.data?.nextCursor ?? null)}>Next page</button> : null}
      {filter ? <Link className="text-link" to={`${base}?${registryParams(filter)}`}>Open matching items in Feature Explorer <Icon name="arrow" /></Link> : null}
    </div>
  </>
}
