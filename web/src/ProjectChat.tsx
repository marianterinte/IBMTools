// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. Shared project-scoped chat view, modal and persisted history.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { ChatAssistantMessage, ChatReplyText, ChatUserMessage, ChatWaiting } from './ChatPresentation'
import { Badge, Icon, PageIntro, WorkspaceColumns, type ProjectOption } from './WorkspaceUi'
import { kindLabel, registryParams, type FeatureKind, type RegistryFilter, type RegistryPage } from './featureRegistry'
import { featureListKey } from './featureRegistryApi'
import { type Delivery } from './featureDeliveryApi'
import { AskPrismSearch } from './AskPrismSearch'
import { useMonitoringProfile } from './monitoringApi'
import './ProjectChat.css'
import { ToggleSwitch } from './ToggleSwitch'

type Draft = { key: string; name: string; description: string; kind?: FeatureKind | null }
type PlanningSource = { kind: 'work-item' | 'approved-decision'; id: string; featureId: string; label: string; revision: number }
type Plan = {
  id: string; version: string; playbookVersion: string; sources: PlanningSource[]
  runProfile?: string | null
  codingTarget?: { repository: string; commit: string } | null
  design?: { provider: string; repository?: string; board?: string } | null
  proposal: { kind: FeatureKind; title: string; description: string; acceptanceCriteria: string[]; assumptions: string[]
    tasks: { id: string; area: 'backend' | 'frontend' | 'qa'; title: string; details: string; dependsOn: string[] }[] }
}
type Reply = {
  origin: 'LocalSearch' | 'LocalDraft' | 'LocalBootstrap' | 'IbmDraft' | 'IbmPlanning' | 'IbmConversation' | 'Clarify' | 'WizardHandoff' | 'FeatureFacts' | 'MonitoringErrors'
  matches: { id: string; key: string; name: string; kind?: FeatureKind | null }[]
  filter?: RegistryFilter | null
  guidance?: string | null
  planningKind?: 'question' | 'answer' | 'proposal' | null
  plan?: Plan | null
  context?: PlanningSource[] | null
  contextLimited?: boolean
  sources?: { label: string; url: string | null; revision?: string | null }[] | null
  evidence?: EvidenceSource[] | null
  focusFeatureId?: string | null
  truncated: boolean
  draft: Draft | null
  model?: { modelId: string; elapsedMs: number | null; inputTokens: number | null; outputTokens: number | null } | null
}
type ProfileStatus = { id: string; client: string | null; testStatus: string; modelId: string | null }
type Turn = { id: string; text: string; createdAt: string; reply: Reply }
type Session = { id: string; createdAt: string; updatedAt: string; turnCount: number }
type PlanReceipt = { planId: string; version: string; featureId: string; featureName: string; createdAt: string }
type History = { session: Session; turns: Turn[]; receipts: PlanReceipt[] }
type EvidenceSource = { label: string; status: 'read' | 'partial' | 'unavailable' | 'empty' | 'recorded'; detail: string; url?: string | null; revision?: string | null }
type SendMessage = { intent: 'ai-chat' | 'feature-facts' | 'grafana-errors'; text: string; requestId: string; allowIbm?: true; expectedModel?: string; verifySources: boolean; focusFeatureId?: string }

const evidenceStates: Record<EvidenceSource['status'], string> = {
  read: 'Citit', partial: 'Parțial', unavailable: 'Indisponibil', empty: 'Fără rezultate', recorded: 'Înregistrat',
}

function EvidenceList({ sources }: { sources: EvidenceSource[] }) {
  return <ul aria-label="Surse verificate">{sources.map((source, index) => <li key={`${source.label}-${index}`}>
    {source.url?.startsWith('/projects/') ? <Link to={source.url}>{source.label}</Link>
       : source.url?.startsWith('https://github.com/') || source.url?.startsWith('http://127.0.0.1:3000/explore?')
         ? <a href={source.url} target="_blank" rel="noreferrer">{source.label}</a> : source.label}
    {source.revision ? <code title={source.revision}>{source.revision.slice(0, 10)}</code> : null}
    <span> · {evidenceStates[source.status]} — {source.detail}</span>
  </li>)}</ul>
}

/** Uses the loopback API only. IBM requests require consent in the open conversation. */
async function chatRequest<T>(path: string, options?: RequestInit): Promise<T> {
  const response = await fetch(path, { ...options, cache: 'no-store', redirect: 'error' })
  if (response.status === 404) throw new Error('This project, conversation or plan is no longer available.')
  if ([400, 409, 422, 429, 502, 504].includes(response.status)) {
    const problem = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
    throw new Error((problem?.errors ? Object.values(problem.errors).flat()[0] : problem?.title) || 'Check your message and try again.')
  }
  if (!response.ok) throw new Error('Local chat is unavailable. Check the workspace and try again.')
  return response.status === 204 ? undefined as T : response.json()
}

/** The full-page chat uses the same sessions and permissions as the corner launcher. */
export function ProjectChat({ projectId }: { projectId: string }) {
  const [params] = useSearchParams()
  const candidate = params.get('feature')
  const focusFeatureId = candidate && /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i.test(candidate) ? candidate : undefined
  return <>
    <PageIntro eyebrow="Project / Chat" title="Ask" accent="Prism" />
     <Conversation key={`${projectId}:${focusFeatureId ?? ''}:${params.get('monitoring') ?? ''}`} projectId={projectId} fullPage focusFeatureId={focusFeatureId}
       monitoringPrompt={params.get('monitoring') === '1'} />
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
function Conversation({ projectId, fullPage = false, focusFeatureId, monitoringPrompt }: { projectId: string; fullPage?: boolean; focusFeatureId?: string; monitoringPrompt?: boolean }) {
  const id = useId()
  const cache = useQueryClient()
  const [selected, setSelected] = useState(() => lastSelected(projectId))
  const key = ['project', projectId, 'chat', 'sessions'] as const
  const api = `/api/v1/projects/${projectId}/chat/sessions`
  const list = useQuery({ queryKey: key, queryFn: ({ signal }) => chatRequest<{ items: Session[] }>(api, { signal }), retry: false })
  const settings = useQuery({ queryKey: ['ibm-ai-profiles'], retry: false, networkMode: 'always',
    queryFn: ({ signal }) => chatRequest<ProfileStatus[]>('/api/v1/ai/profiles', { signal }) })
  const codingProfile = settings.isSuccess ? settings.data.find((profile) => profile.id === 'coding-agents') : undefined
  const ibmModel = codingProfile?.client === 'opencode' && codingProfile.testStatus === 'Ready' ? codingProfile.modelId : null
  const active = list.data?.items.find((session) => session.id === selected) ?? list.data?.items[0]
  const focus = useQuery({ queryKey: ['project', projectId, 'chat-focus', focusFeatureId], enabled: !!focusFeatureId,
    queryFn: ({ signal }) => chatRequest<{ name: string; key: string }>(`/api/v1/projects/${projectId}/features/${focusFeatureId}`, { signal }) })
  const [sending, setSending] = useState(false)
  const [consent, setConsent] = useState<{ sessionId: string; modelId: string }>()
  const enabled = Boolean(list.data) && !!ibmModel && consent?.modelId === ibmModel && consent.sessionId === active?.id
  // Do not restore consent automatically after changing sessions or losing the approved model.
  if (consent && !enabled) setConsent(undefined)
  const checkingAi = settings.isFetching || settings.isPending
  const aiLabel = checkingAi ? 'Checking AI status…' : !ibmModel ? 'AI unavailable' : enabled ? 'AI active' : 'AI off'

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

  const conversation = <section className="panel conversation" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="chat" /></span><div><h2 id={`${id}-title`}>Conversation</h2></div></div>
    {focusFeatureId ? <p className="notice">{focus.data ? <>Feature: <Link to={`/projects/${projectId}/features/${focusFeatureId}`}>{focus.data.name} · {focus.data.key}</Link></>
      : focus.isError ? 'The selected feature is unavailable.' : 'Loading selected feature…'} · <Link to={`/projects/${projectId}/chat`}>Project chat</Link></p> : null}
    <div className="chat-ai-status">
      <div role="status">
        <Badge tone={checkingAi ? 'neutral' : !ibmModel ? 'warning' : enabled ? 'good' : 'neutral'}>{aiLabel}</Badge>
         <p className="secondary">{checkingAi ? 'Reading the saved profile locally.' : !ibmModel ? <>
          {settings.isError ? 'Could not read the saved IBM profile. Refresh to retry.' : ibmSetupHint(codingProfile)}{' '}
          <Link to="/settings/mcp?tab=ai" className="text-link" target="_blank" rel="noopener">AI settings (opens in a new tab)</Link>
         </> : <>OpenCode · {ibmModel}. {enabled ? 'Explanations may be sent to IBM. Prism answers supported factual questions directly.' : active
          ? 'Enable IBM AI near the message box to start chatting.' : 'Open a session to enable AI.'}</>}</p>
      </div>
      <button type="button" className="button button-secondary" aria-busy={checkingAi} disabled={checkingAi || sending || change.isPending}
        onClick={() => void settings.refetch()} title="Read the saved profile without contacting IBM">
        <Icon name="refresh" /> Refresh AI status
      </button>
    </div>
    <div className="chat-session-actions">
      {list.data?.items.length ? <div className="form-field"><label htmlFor={`${id}-session`}>Saved session</label>
        <select id={`${id}-session`} value={active?.id ?? ''} disabled={sending || change.isPending} onChange={(event) => choose(event.target.value)}>
          {list.data.items.map((session) => <option key={session.id} value={session.id}>{new Date(session.createdAt).toLocaleString()} · {session.turnCount} {session.turnCount === 1 ? 'exchange' : 'exchanges'}</option>)}
        </select></div> : null}
      <div className="button-row"><button type="button" className="button button-primary" aria-busy={change.isPending && change.variables && 'create' in change.variables} disabled={!list.isSuccess || change.isPending || sending} onClick={() => change.mutate({ create: true })}>New session</button>
        {active ? <button type="button" className="button button-secondary" aria-busy={change.isPending && change.variables && 'delete' in change.variables} disabled={change.isPending || sending}
          onClick={() => { if (window.confirm('Delete this local conversation? Saved features will not be deleted.')) change.mutate({ delete: active.id }) }}>Delete session</button> : null}</div>
    </div>
    {list.isPending ? <p role="status">Loading saved sessions…</p> : null}
    {list.error || change.error ? <p className="notice error" role="alert">{(change.error ?? list.error)?.message}</p> : null}
    {list.isSuccess && !active ? <p>Start a new session to use project chat.</p> : null}
     {active ? <SessionTranscript key={active.id} path={`${api}/${active.id}`} projectId={projectId} queryKey={[...key, active.id]} focusFeatureId={focusFeatureId}
       listKey={key} onSending={setSending} ibmModel={ibmModel} enabled={enabled} checkingAi={checkingAi} changingSession={change.isPending} monitoringPrompt={monitoringPrompt}
      onConsentChange={(value) => setConsent(value && ibmModel ? { sessionId: active.id, modelId: ibmModel } : undefined)} /> : null}
  </section>
  const search = <AskPrismSearch projectId={projectId} />
  return fullPage ? <WorkspaceColumns context={search}>{conversation}</WorkspaceColumns>
    : <>{search}{conversation}</>
}

/** Explains which local prerequisite is missing without treating a saved key as verified. */
function ibmSetupHint(profile?: ProfileStatus) {
  switch (profile?.testStatus) {
    case 'StorageUnreadable': return 'The saved IBM profile could not be opened. Replace the key in AI settings.'
    case 'KeyRequired': return 'Save an OpenCode API key before enabling AI.'
    case 'ModelRequired': return 'Save the approved OpenCode Model ID before enabling AI.'
    default: return profile?.client && profile.client !== 'opencode'
      ? 'The saved Coding Agents profile is for a different client. Project Chat needs a key issued for OpenCode and an approved Model ID.'
      : 'Project Chat AI requires an OpenCode key and approved Model ID.'
  }
}

/** Renders one scope and preserves an idempotency ID when retrying an unchanged message. */
function SessionTranscript({ projectId, path, queryKey, listKey, onSending, ibmModel, enabled, onConsentChange, checkingAi, changingSession, focusFeatureId, monitoringPrompt }: {
  projectId: string; path: string; queryKey: readonly string[]; listKey: readonly string[]; onSending: (value: boolean) => void; ibmModel: string | null
   enabled: boolean; onConsentChange: (value: boolean) => void; checkingAi: boolean; changingSession: boolean; focusFeatureId?: string; monitoringPrompt?: boolean
}) {
  const id = useId()
  const cache = useQueryClient()
  const monitoring = useMonitoringProfile(projectId)
  const [text, setText] = useState(monitoringPrompt ? 'Ce erori recente apar în Grafana pentru DishRating?' : '')
  const [verifySources, setVerifySources] = useState(false)
  const evidenceCheck = useMutation({
    mutationFn: (question: string) => chatRequest<EvidenceSource[]>(`/api/v1/projects/${projectId}/chat/evidence/check`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text: question, focusFeatureId }),
    }),
  })
  const requestId = useRef<{ signature: string; id: string }>(null)
  const sending = useRef(false)
  const log = useRef<HTMLDivElement>(null)
  const messages = useRef<HTMLDivElement>(null)
  const followLatest = useRef(true)
  const [showLatest, setShowLatest] = useState(false)
  const history = useQuery({ queryKey, queryFn: ({ signal }) => chatRequest<History>(path, { signal }), retry: false, gcTime: 0 })
  const turns = history.data?.turns
  const send = useMutation({
    mutationFn: (message: SendMessage) => chatRequest<Turn>(`${path}/messages`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(message),
    }),
    onSuccess: async (turn) => {
      requestId.current = null
      await cache.cancelQueries({ queryKey, exact: true })
      cache.setQueryData<History>(queryKey, previous => previous && !previous.turns.some(existing => existing.id === turn.id)
        ? { ...previous, turns: [...previous.turns, turn] } : previous)
      // The POST already returned the saved turn; a background refresh must not block the next draft.
      void cache.invalidateQueries({ queryKey, exact: true })
      void cache.invalidateQueries({ queryKey: listKey, exact: true })
    },
    onSettled: () => { sending.current = false; onSending(false) },
  })
  const outgoing = send.variables
  const pending = send.isPending && !turns?.some(turn => turn.id === outgoing?.requestId) ? outgoing : undefined
  useLayoutEffect(() => {
    if (log.current && followLatest.current) log.current.scrollTop = log.current.scrollHeight
  }, [turns, pending])
  useEffect(() => {
    if (!messages.current) return
    // Markdown and expanded source details can resize a turn after the reply has rendered.
    const observer = new ResizeObserver(() => {
      if (log.current && followLatest.current) log.current.scrollTop = log.current.scrollHeight
    })
    observer.observe(messages.current)
    return () => observer.disconnect()
  }, [])
  const canCompose = Boolean(history.data) && !changingSession && (turns?.length ?? 0) < 50
  const canSendRequest = canCompose && !send.isPending && !evidenceCheck.isPending
  const canSubmit = canSendRequest && (!enabled || (!checkingAi && !!ibmModel))
  const canSend = canSubmit && !!text.trim()

  function jumpToLatest() {
    followLatest.current = true
    setShowLatest(false)
    if (log.current) {
      log.current.scrollTop = log.current.scrollHeight
      log.current.focus({ preventScroll: true })
    }
  }

  function sendMessage(message: SendMessage) {
    if (sending.current) return
    sending.current = true
    onSending(true)
    send.mutate(message)
  }

  /** Sends an informational message; the server resolves any approved sources from this project. */
  function submit(monitoringIntent = false) {
    if (sending.current) return
    if (monitoringIntent ? !canSendRequest || !monitoring.data?.configured : !canSubmit) return
    const draft = text
    const message = draft.trim() || (monitoringIntent ? 'Ce erori recente apar în Grafana pentru DishRating?' : '')
    if (!message) return
    const useModel = !monitoringIntent && enabled && !!ibmModel
    const intent = monitoringIntent ? 'grafana-errors' : useModel ? 'ai-chat' : 'feature-facts'
    const sourceCheck = !monitoringIntent && verifySources
    const focus = monitoringIntent ? undefined : focusFeatureId
    const signature = JSON.stringify({ message, intent, model: useModel ? ibmModel : null, sourceCheck, focus })
    if (requestId.current?.signature !== signature) requestId.current = { signature, id: crypto.randomUUID() }
    followLatest.current = true
    setShowLatest(false)
    setText('')
    evidenceCheck.reset()
    sendMessage({ intent, text: message, requestId: requestId.current.id,
       ...(useModel ? { allowIbm: true, expectedModel: ibmModel } : {}), verifySources: sourceCheck, focusFeatureId: focus })
  }

  return <>
    <div className="chat-thread">
    <div role="log" aria-label="Conversation transcript" tabIndex={0} className="chat-history" ref={log} onScroll={event => {
      const node = event.currentTarget
      const nearLatest = node.scrollHeight - node.clientHeight - node.scrollTop < 48
      followLatest.current = nearLatest
      setShowLatest(!nearLatest)
    }}><div className="chat-messages" ref={messages}>
      {history.isPending ? <p role="status">Loading conversation…</p> : null}
      {history.isError ? <p className="notice error" role="alert">{history.error.message}</p> : null}
      {turns?.length === 0 && !pending ? <div className="chat-empty"><span className="icon-tile"><Icon name="prism" /></span><strong>Start a conversation</strong><p>Ask about a feature, an approved decision or what was tested.</p></div> : null}
      {turns?.map((turn) => <article className="chat-turn" key={turn.id}>
        <ChatUserMessage text={turn.text} />
        <ChatAssistantMessage label={turn.reply.origin === 'LocalBootstrap' ? 'Prism · starter' : turn.reply.origin === 'IbmPlanning' ? (turn.reply.planningKind === 'question' ? 'Prism · clarification' : 'Prism · work item')
          : turn.reply.origin === 'LocalSearch' ? 'Prism · local search' : turn.reply.origin === 'IbmDraft' || turn.reply.origin === 'LocalDraft' ? 'Prism · draft' : 'Prism'}>
        {turn.reply.guidance ? <ChatReplyText text={turn.reply.guidance}
          sourceUrls={turn.reply.evidence?.flatMap(source => source.url ? [source.url] : [])} /> : null}
         {turn.reply.evidence?.length ? <details className="chat-source-details" open={turn.reply.origin === 'FeatureFacts' || turn.reply.origin === 'MonitoringErrors' || undefined}><summary>Dovezi și limite · {turn.reply.evidence.length}</summary>
          <EvidenceList sources={turn.reply.evidence} />
        </details> : null}
         {turn.reply.origin === 'WizardHandoff' ? <Link className="text-link" to={`/projects/${projectId}/features/new`} state={{ featureRequest: turn.text }}>Open New feature</Link> : null}
        {turn.reply.sources?.length ? <details className="chat-source-details"><summary>Sources used · {turn.reply.sources.length}</summary>
          <ul aria-label="Provider context shared with IBM">{turn.reply.sources.map(source => <li key={source.url ?? source.label}>
            {source.url ? <a href={source.url} target="_blank" rel="noreferrer">{source.label}</a> : source.label}
            {source.revision ? <code title={source.revision}>{source.revision.slice(0, 10)}</code> : null}
          </li>)}</ul>
           <p className="secondary">Historical sources. Their content is not reused in new messages.</p>
        </details> : null}
        {turn.reply.origin === 'IbmPlanning' || !!turn.reply.context?.length ? <PlanningSources projectId={projectId} sources={turn.reply.context ?? []}
          limited={turn.reply.origin === 'IbmPlanning' && !!turn.reply.contextLimited} /> : null}
        {turn.reply.origin === 'IbmConversation' && turn.reply.contextLimited ? <p className="secondary">Some local matches or older exchanges were outside the context limit for this reply.</p> : null}
         {turn.reply.plan?.design ? <FeatureBriefHistory projectId={projectId} path={path} plan={turn.reply.plan} request={turn.text} /> : null}
        {turn.reply.plan && !turn.reply.plan.design ? <LegacyProposal projectId={projectId} plan={turn.reply.plan}
          receipt={history.data?.receipts?.find(receipt => receipt.version === turn.reply.plan?.version)} /> : null}
        {turn.reply.model ? <p className="chat-model">{turn.reply.model.modelId}</p> : null}
        {turn.reply.origin === 'LocalSearch' ? <ChatMatches projectId={projectId} reply={turn.reply} /> : null}
        {turn.reply.draft ? <><p className="record-text">{turn.reply.draft.name} — proposed {kindLabel(turn.reply.draft.kind)}</p>
           {turn.reply.draft.description ? <p className="record-text">{turn.reply.draft.description}</p> : null}</> : null}
        </ChatAssistantMessage>
      </article>)}
      {pending ? <article className="chat-turn" key={pending.requestId}>
        <ChatUserMessage text={pending.text} />
          <ChatWaiting intent={pending.intent} verifySources={pending.verifySources} />
       </article> : null}
      {send.error && outgoing && !turns?.some(turn => turn.id === outgoing.requestId) ? <article className="chat-turn" key={outgoing.requestId}>
        <ChatUserMessage text={outgoing.text} />
        <ChatAssistantMessage label="Prism"><p role="alert">{send.error.message}</p>
          <button className="button button-secondary" type="button" disabled={!canSendRequest || outgoing.intent === 'ai-chat' && (!enabled || ibmModel !== outgoing.expectedModel)}
            onClick={() => sendMessage(outgoing)}>Retry this message</button>
        </ChatAssistantMessage>
      </article> : null}
    </div></div>
    {showLatest ? <button className="button button-secondary chat-latest" type="button" onClick={jumpToLatest}>↓ Latest messages</button> : null}
    </div>
    {(turns?.length ?? 0) >= 50 ? <p className="notice">This session reached 50 exchanges. Start a new session to continue.</p> : null}
    <form className="form-divider chat-composer" onSubmit={(event: FormEvent<HTMLFormElement>) => { event.preventDefault(); submit() }} aria-label="Send project chat message">
      {ibmModel ? <div className="form-field">
         <ToggleSwitch checked={enabled} disabled={checkingAi || send.isPending || changingSession}
            describedBy={`${id}-ai-note`} onChange={checked => { onConsentChange(checked); setVerifySources(false); requestId.current = null }}>Folosește IBM AI în această conversație</ToggleSwitch>
      <details className="chat-privacy" id={`${id}-ai-note`}><summary>Ce se trimite la IBM?</summary><p>Pentru explicații: mesajul, descrieri, decizii și dovezi de livrare relevante, plus schimburile eligibile din istoric. Sursele live sunt opționale.</p></details>
      </div> : null}
      <div className="form-field"><label htmlFor={`${id}-text`}>Message</label>
          <textarea id={`${id}-text`} value={text} rows={2} maxLength={2200} required placeholder={pending ? 'Draft your next message…' : 'Ask about this project…'}
           disabled={!canCompose} aria-describedby={!enabled ? `${id}-send-note` : undefined}
           onKeyDown={(event) => {
             if (event.key === 'Enter' && (event.ctrlKey || event.metaKey) && !event.nativeEvent.isComposing) {
               event.preventDefault()
                submit()
             }
           }}
           onChange={(event) => { setText(event.target.value); evidenceCheck.reset() }} /></div>
      <div className="form-field">
         <ToggleSwitch checked={verifySources} disabled={!canSendRequest} describedBy={`${id}-verify-note`}
           onChange={checked => { setVerifySources(checked); requestId.current = null }}>Verifică surse live</ToggleSwitch>
         <p className="secondary" id={`${id}-verify-note`}>Întrebările factuale pot verifica PR-ul și cardul asociat. O analiză IBM cu această opțiune poate primi și fragmente din repo și board.</p>
        <div className="button-row"><button type="button" className="button button-secondary"
           disabled={!canSendRequest || !text.trim()} onClick={() => evidenceCheck.mutate(text.trim())}>
          {evidenceCheck.isPending ? 'Verific sursele…' : 'Verifică sursele fără IBM'}</button></div>
        {evidenceCheck.error ? <p role="alert" className="notice error">{evidenceCheck.error.message}</p> : null}
        {evidenceCheck.data ? <details open className="chat-source-details"><summary>Surse găsite (nimic trimis la IBM)</summary>
          <EvidenceList sources={evidenceCheck.data} /></details> : null}
      </div>
      {!enabled ? <p id={`${id}-send-note`} className="secondary">Prism afișează dovezile feature-ului fără a trimite mesajul la IBM.</p> : null}
      <div className="button-row chat-composer-actions">
          <button type="submit" className="button button-primary" aria-busy={send.isPending} disabled={!canSend}><Icon name="send" /> {send.isPending ? 'Sending…' : enabled ? 'Send' : 'Get feature facts'}</button>
         {monitoring.data?.configured ? <button type="button" className="button button-secondary" disabled={!canSendRequest}
          onClick={() => submit(true)}><Icon name="monitoring" /> Verifică erorile Grafana</button> : null}
        <Link to={`/projects/${projectId}/features/new`} className="text-link">New feature</Link>
      </div>
    </form>
  </>
}

/** Shows the actual selection of local records sent with this exchange, not model-invented citations. */
function PlanningSources({ projectId, sources, limited }: { projectId: string; sources: PlanningSource[]; limited: boolean }) {
  return <details className="form-divider">
    <summary>Project context sent to IBM ({sources.length} {sources.length === 1 ? 'reference' : 'references'})</summary>
    {sources.length ? <ul className="compact-list">{sources.map((source) => <li key={`${source.kind}:${source.id}`}>
      <Link className="text-link" to={`/projects/${projectId}/features/${source.featureId}`}>{source.label}</Link>
      {' · '}{source.kind === 'approved-decision' ? 'Approved decision' : 'Local work item'} · revision {source.revision}
    </li>)}</ul> : <p>No matching local references were included.</p>}
    {limited ? <p className="secondary">Only the first five matching work items were included. This is not a complete project analysis.</p> : null}
  </details>
}

/** Shows the exact brief that accepting this turn will publish. */
function ProposalDetails({ plan }: { plan: Plan }) {
  const { proposal } = plan
  return <div className="chat-proposal-details">
    <p><strong>{proposal.title}</strong> · {kindLabel(proposal.kind)}</p>
    <p className="record-text">{proposal.description}</p>
    <strong>Acceptance criteria</strong>
    <ul className="compact-list">{proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul>
    {proposal.assumptions.length ? <><strong>Assumptions to review</strong>
      <ul className="compact-list">{proposal.assumptions.map((assumption, index) => <li key={index}>{assumption}</li>)}</ul></> : null}
    {!plan.design ? <><strong>Proposed implementation tasks</strong>
    <ul className="compact-list">{proposal.tasks.map((task) => <li key={task.id}>
      <strong>{task.area === 'backend' ? 'Backend' : task.area === 'frontend' ? 'Frontend' : 'QA'} · {task.title}</strong>
      <p className="record-text">{task.details}</p>
      {task.dependsOn.length ? <small>Depends on: {task.dependsOn.map((id) => proposal.tasks.find((candidate) => candidate.id === id)?.title ?? id).join('; ')}</small> : null}
    </li>)}</ul></> : null}
  </div>
}

/** Shows old briefs and links to the feature or to a new request in the wizard. */
function FeatureBriefHistory({ projectId, path, plan, request }: {
  projectId: string; path: string; plan: Plan; request: string
}) {
  const endpoint = `${path}/plans/${plan.version}/publish-design`
  const key = ['feature-brief', path, plan.version] as const
  const receipt = useQuery({ queryKey: key, retry: false, queryFn: async ({ signal }) => {
    const response = await fetch(endpoint, { signal, cache: 'no-store' })
    if (response.status === 404) return null
    if (!response.ok) throw new Error('Could not load the saved brief.')
    return response.json() as Promise<Delivery>
  } })
  const result = receipt.data
  return <div className="form-divider">
    <ProposalDetails plan={plan} />
    {receipt.isSuccess && !result ? <Link className="text-link" to={`/projects/${projectId}/features/new`}
      state={{ featureRequest: request }}>Use original request in the wizard</Link> : null}
    {receipt.error ? <p className="notice error" role="alert">{receipt.error.message}</p> : null}
    {result ? <div className="button-row form-divider">
      <p role="status">{result.state.startsWith('Brief') ? result.publication?.message ?? 'Brief saved in Prism.' : 'Brief accepted. Open the feature to see implementation progress.'}</p>
      {result.featureId ? <Link to={`/projects/${projectId}/features/${result.featureId}`} className="button button-secondary">Open feature in Prism</Link> : null}
      {result.publication?.issueUrl ? <a className="button button-secondary" href={result.publication.issueUrl} target="_blank" rel="noreferrer">Open GitHub issue</a> : null}
    </div> : null}
  </div>
}

/** Keeps historical proposals and their feature links visible in the transcript. */
function LegacyProposal({ projectId, plan, receipt }: { projectId: string; plan: Plan; receipt?: PlanReceipt }) {
  return <div className="form-divider">
    <ProposalDetails plan={plan} />
    {receipt ? <Link className="button button-secondary" to={`/projects/${projectId}/features/${receipt.featureId}`}>Open feature in Prism</Link>
      : <p className="secondary">Earlier proposal. Use Features to start implementation.</p>}
  </div>
}

/** Keeps historical results intact until the operator opts to browse current, paginated registry matches. */
function ChatMatches({ projectId, reply }: { projectId: string; reply: Reply }) {
  const filter = reply.filter
  const [live, setLive] = useState(false)
  const [after, setAfter] = useState<string | null>(null)
  const base = `/projects/${projectId}/features`
  const query = useQuery({
    queryKey: featureListKey(projectId, filter ?? { search: '' }, after),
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
    </div>
  </>
}
