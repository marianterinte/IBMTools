// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. Shared project-scoped chat view, modal and persisted history.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, type ReactNode, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { Link } from 'react-router'
import { ChatMcpReads } from './ChatMcpReads'
import { ChatContext, type ChatContextSelection } from './ChatContext'
import { ChatAssistantMessage, ChatReplyText, ChatUserMessage, ChatWaiting } from './ChatPresentation'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns, type ProjectOption } from './WorkspaceUi'
import { kindLabel, registryParams, type FeatureKind, type RegistryFilter, type RegistryPage } from './featureRegistry'
import { githubCardStatus, useGitHubStatus } from './githubProjectsApi'
import { rememberSources, savedSources } from './chatSourcePreferences'
import { omitFigma } from './chatFigmaChoice'
import { deliveryPost, featureDeliveryRequest, type Delivery } from './featureDeliveryApi'
import { AskPrismSearch } from './AskPrismSearch'
import './ProjectChat.css'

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
  origin: 'LocalSearch' | 'LocalDraft' | 'LocalBootstrap' | 'IbmDraft' | 'IbmPlanning' | 'IbmConversation' | 'Clarify'
  matches: { id: string; key: string; name: string; kind?: FeatureKind | null }[]
  filter?: RegistryFilter | null
  guidance?: string | null
  planningKind?: 'question' | 'answer' | 'proposal' | null
  plan?: Plan | null
  context?: PlanningSource[] | null
  contextLimited?: boolean
  sources?: { label: string; url: string | null; revision?: string | null }[] | null
  sourceRequest?: { figma?: string | null; gitHub: boolean } | null
  truncated: boolean
  draft: Draft | null
  model?: { modelId: string; elapsedMs: number | null; inputTokens: number | null; outputTokens: number | null } | null
}
type ProfileStatus = { id: string; client: string | null; testStatus: string; modelId: string | null }
type Turn = { id: string; text: string; createdAt: string; reply: Reply }
type Session = { id: string; createdAt: string; updatedAt: string; turnCount: number }
type PlanReceipt = { planId: string; version: string; featureId: string; featureName: string; createdAt: string }
type History = { session: Session; turns: Turn[]; receipts: PlanReceipt[] }
type MessageIntent = 'ai-chat' | 'ai-plan'
type SendSources = { figma?: ChatContextSelection['figmaMode']; figmaSelectionId?: string; gitHub: boolean }
type SendMessage = { intent: MessageIntent; text: string; requestId: string; allowIbm: true; expectedModel: string; sources?: SendSources }
const emptyChatContext: ChatContextSelection = { figma: false, figmaMode: 'rest', figmaSelectionId: '', gitHub: false }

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
  return <>
    <div className="chat-page-intro"><PageIntro eyebrow="Project / Chat" title="Ask" accent="Prism" description="Ask about your project and explore the sources behind an answer." hero /></div>
    <Conversation key={projectId} projectId={projectId} fullPage scope={<><AskPrismSearch projectId={projectId} /><ContextCard title="Project scope" icon="info">
      <p>Chat shares your message, matching local feature evidence, selected sources and eligible recent exchanges.</p>
      <p>Conversations are stored in the workspace database. Do not enter secrets.</p>
      <p><Link to={`/projects/${projectId}/features`} className="text-link">Browse features <Icon name="arrow" /></Link></p>
      <Link to="/settings/ai" className="text-link" target="_blank" rel="noopener">AI settings (opens in a new tab) <Icon name="arrow" /></Link>
    </ContextCard></>} />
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
function Conversation({ projectId, fullPage = false, scope }: { projectId: string; fullPage?: boolean; scope?: ReactNode }) {
  const id = useId()
  const cache = useQueryClient()
  const [selected, setSelected] = useState(() => lastSelected(projectId))
  const key = ['project', projectId, 'chat', 'sessions'] as const
  const api = `/api/v1/projects/${projectId}/chat/sessions`
  const list = useQuery({ queryKey: key, queryFn: ({ signal }) => chatRequest<{ items: Session[] }>(api, { signal }), retry: false })
  const settings = useQuery({ queryKey: ['ibm-ai-profiles'], retry: false, networkMode: 'always',
    queryFn: ({ signal }) => chatRequest<ProfileStatus[]>('/api/v1/ai/profiles', { signal }) })
  const github = githubCardStatus(useGitHubStatus())
  const codingProfile = settings.isSuccess ? settings.data.find((profile) => profile.id === 'coding-agents') : undefined
  const ibmModel = codingProfile?.client === 'opencode' && codingProfile.testStatus === 'Ready' ? codingProfile.modelId : null
  const active = list.data?.items.find((session) => session.id === selected) ?? list.data?.items[0]
  const [sending, setSending] = useState(false)
  const [contextChoice, setContextChoice] = useState<{ sessionId: string; selection: ChatContextSelection }>()
  const choice = contextChoice?.sessionId === active?.id ? contextChoice?.selection
    : active ? { ...emptyChatContext, ...savedSources(projectId, active.id) } : undefined
  const context = { ...emptyChatContext, ...choice }
  const [consent, setConsent] = useState<{ sessionId: string; modelId: string }>()
  const enabled = list.isSuccess && !!ibmModel && consent?.modelId === ibmModel && consent.sessionId === active?.id
  // Do not restore consent automatically after changing sessions or losing the approved model.
  if (consent && !enabled) setConsent(undefined)
  const checkingAi = settings.isFetching || settings.isPending
  const aiLabel = checkingAi ? 'Checking AI status…' : !ibmModel ? 'AI unavailable' : enabled ? 'AI active' : 'AI off'

  /** Remembers only the selected ID; session content stays in PostgreSQL. */
  function choose(sessionId: string) {
    setContextChoice(undefined)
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
        rememberSources(projectId, operation.delete)
        cache.removeQueries({ queryKey: [...key, operation.delete] })
        cache.setQueryData<{ items: Session[] }>(key, (old) => ({ items: (old?.items ?? []).filter((value) => value.id !== operation.delete) }))
        choose('')
      }
      await cache.invalidateQueries({ queryKey: key, exact: true })
    },
  })

  const contextPanel = active ? <ChatContext projectId={projectId} value={context} disabled={sending || change.isPending}
    onChange={selection => {
      rememberSources(projectId, active.id, selection)
      setContextChoice({ sessionId: active.id, selection })
    }} /> : null
  const conversation = <section className="panel conversation" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="chat" /></span><div><h2 id={`${id}-title`}>Conversation</h2></div></div>
    <div className="chat-ai-status">
      <div role="status">
        <Badge tone={checkingAi ? 'neutral' : !ibmModel ? 'warning' : enabled ? 'good' : 'neutral'}>{aiLabel}</Badge>
        <p className="secondary">{checkingAi ? 'Reading the saved profile locally.' : !ibmModel ? <>
          {settings.isError ? 'Could not read the saved IBM profile. Refresh to retry.' : ibmSetupHint(codingProfile)}{' '}
          <Link to="/settings/ai" className="text-link" target="_blank" rel="noopener">AI settings (opens in a new tab)</Link>
        </> : <>OpenCode · {ibmModel}. {enabled ? 'Messages are sent to IBM when you submit them.' : active
          ? 'Enable IBM AI near the message box to start chatting.' : 'Open a session to enable AI.'}</>}</p>
      </div>
      <button type="button" className="button button-secondary" disabled={checkingAi || sending || change.isPending}
        onClick={() => void settings.refetch()} title="Read the saved profile without contacting IBM">
        <Icon name="refresh" /> Refresh AI status
      </button>
    </div>
    <p className="secondary">GitHub Projects: {github.label}{github.tone === 'good' ? ' (read-only)' : ''} · <Link to={`/projects/${projectId}/connections?provider=github`} className="text-link" target="_blank" rel="noopener">GitHub settings</Link></p>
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
      listKey={key} onSending={setSending} ibmModel={ibmModel} enabled={enabled} checkingAi={checkingAi} changingSession={change.isPending} context={context}
      onSkipFigma={() => setContextChoice({ sessionId: active.id, selection: { ...context, figma: false } })}
      onConsentChange={(value) => setConsent(value && ibmModel ? { sessionId: active.id, modelId: ibmModel } : undefined)} /> : null}
  </section>
  return fullPage ? <WorkspaceColumns context={<>{contextPanel}{scope}</>}>{conversation}</WorkspaceColumns>
    : <>{contextPanel}{conversation}</>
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
function SessionTranscript({ projectId, path, queryKey, listKey, onSending, ibmModel, enabled, onConsentChange, checkingAi, changingSession, context, onSkipFigma }: {
  projectId: string; path: string; queryKey: readonly string[]; listKey: readonly string[]; onSending: (value: boolean) => void; ibmModel: string | null
  enabled: boolean; onConsentChange: (value: boolean) => void; checkingAi: boolean; changingSession: boolean
  context: ChatContextSelection; onSkipFigma: () => void
}) {
  const id = useId()
  const cache = useQueryClient()
  const [text, setText] = useState('')
  const requestId = useRef<{ signature: string; id: string }>(null)
  const log = useRef<HTMLDivElement>(null)
  const messages = useRef<HTMLDivElement>(null)
  const composer = useRef<HTMLTextAreaElement>(null)
  const followLatest = useRef(true)
  const [showLatest, setShowLatest] = useState(false)
  const history = useQuery({ queryKey, queryFn: ({ signal }) => chatRequest<History>(path, { signal }), retry: false, gcTime: 0 })
  const turns = history.data?.turns
  const send = useMutation({
    mutationFn: ({ message }: { message: SendMessage; draft: string }) => chatRequest<Turn>(`${path}/messages`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(message),
    }),
    onSuccess: async (turn, input) => {
      requestId.current = null
      if (turn.reply.origin === 'Clarify' && turn.reply.sourceRequest) setText(input.draft)
      await cache.cancelQueries({ queryKey, exact: true })
      cache.setQueryData<History>(queryKey, previous => previous && !previous.turns.some(existing => existing.id === turn.id)
        ? { ...previous, turns: [...previous.turns, turn] } : previous)
      // The POST already returned the saved turn; a background refresh must not block the next draft.
      void cache.invalidateQueries({ queryKey, exact: true })
      void cache.invalidateQueries({ queryKey: listKey, exact: true })
    },
    onError: (_error, input) => setText(input.draft),
    onSettled: () => onSending(false),
  })
  const outgoing = send.variables?.message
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
  const latest = turns?.at(-1)
  const lastReply = send.data?.reply
  const blockedTurn = !send.isPending && !send.isError ? send.data ?? latest : undefined
  const blockedReply = blockedTurn?.reply.origin === 'Clarify' && blockedTurn.reply.sourceRequest ? blockedTurn.reply : undefined
  // Old transcripts have guidance but no separate source-error field.
  const figmaBlocked = !!blockedReply?.sourceRequest?.figma
    && /^(?:figma|this figma|which figma|use one valid figma|paste one figma|save that figma|that figma|connect figma|the figma|an mcp operation)/i.test(blockedReply.guidance ?? '')
  const showDraftResult = send.isSuccess && outgoing?.intent === 'ai-plan' && !blockedReply
  // A draft can use the prior user request without copying model output into the composer.
  const priorRequest = (blockedReply ? blockedTurn?.text : undefined)
    ?? turns?.findLast(turn => turn.reply.origin === 'IbmConversation' || turn.reply.origin === 'IbmPlanning')?.text
  const canCompose = history.isSuccess && !changingSession && !send.isPending && (turns?.length ?? 0) < 50
  const canSubmit = canCompose && enabled && !checkingAi && !!ibmModel
  const canSend = canSubmit && !!text.trim()
  const canDraft = canSubmit && !!(text.trim() || priorRequest)

  function jumpToLatest() {
    followLatest.current = true
    setShowLatest(false)
    if (log.current) {
      log.current.scrollTop = log.current.scrollHeight
      log.current.focus({ preventScroll: true })
    }
  }

  /** Send always requests a conversational answer; drafting is an explicit secondary action. */
  function submit(intent: MessageIntent, skipFigma = false) {
    if (!canSubmit || !ibmModel) return
    const draft = text.trim() ? text : skipFigma ? blockedTurn?.text ?? '' : intent === 'ai-plan' ? priorRequest ?? '' : ''
    const message = draft.trim()
    if (!message) return
    const useFigma = context.figma && !skipFigma && !omitFigma(message)
    if (context.figma && !useFigma) onSkipFigma()
    const sources: SendSources | undefined = useFigma || context.gitHub ? {
      figma: useFigma ? context.figmaMode : undefined,
      figmaSelectionId: useFigma && context.figmaSelectionId ? context.figmaSelectionId : undefined,
      gitHub: context.gitHub,
    } : undefined
    const signature = JSON.stringify({ intent, message, model: ibmModel, sources })
    if (requestId.current?.signature !== signature) requestId.current = { signature, id: crypto.randomUUID() }
    followLatest.current = true
    setShowLatest(false)
    setText('')
    onSending(true)
    send.mutate({ draft, message: { intent, text: message, requestId: requestId.current.id, allowIbm: true, expectedModel: ibmModel, sources } })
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
      {turns?.length === 0 && !pending ? <div className="chat-empty"><span className="icon-tile"><Icon name="prism" /></span><strong>Start a conversation</strong><p>Ask a question or describe what you’d like to build.</p></div> : null}
      {turns?.map((turn) => <article className="chat-turn" key={turn.id}>
        <ChatUserMessage text={turn.text} />
        <ChatAssistantMessage label={turn.reply.origin === 'LocalBootstrap' ? 'Prism · starter' : turn.reply.origin === 'IbmPlanning' ? (turn.reply.planningKind === 'question' ? 'Prism · clarification' : 'Prism · work item')
          : turn.reply.origin === 'LocalSearch' ? 'Prism · local search' : turn.reply.origin === 'IbmDraft' || turn.reply.origin === 'LocalDraft' ? 'Prism · draft' : 'Prism'}>
        {turn.reply.guidance ? <ChatReplyText text={turn.reply.guidance} /> : null}
        {turn.id === latest?.id && turn.reply.origin === 'Clarify' && turn.reply.sourceRequest ? <button type="button" className="button button-secondary chat-edit-message" disabled={!canCompose || !!text} onClick={() => {
          setText(turn.text)
          requestId.current = null
          composer.current?.focus()
        }}>Edit message</button> : null}
        {turn.reply.sources?.length ? <details className="chat-source-details"><summary>Sources used · {turn.reply.sources.length}</summary>
          <ul aria-label="Provider context shared with IBM">{turn.reply.sources.map(source => <li key={source.url ?? source.label}>
            {source.url ? <a href={source.url} target="_blank" rel="noreferrer">{source.label}</a> : source.label}
            {source.revision ? <code title={source.revision}>{source.revision.slice(0, 10)}</code> : null}
          </li>)}</ul>
          <p className="secondary">Keep the sources checked to use them again. This reply is not reused as chat history.</p>
        </details> : null}
        {turn.reply.origin === 'IbmPlanning' || !!turn.reply.context?.length ? <PlanningSources projectId={projectId} sources={turn.reply.context ?? []}
          limited={turn.reply.origin === 'IbmPlanning' && !!turn.reply.contextLimited} /> : null}
        {turn.reply.origin === 'IbmConversation' && turn.reply.contextLimited ? <p className="secondary">Some local matches or older exchanges were outside the context limit for this reply.</p> : null}
        {turn.reply.plan?.design ? <FeatureBriefApproval projectId={projectId} path={path} plan={turn.reply.plan}
          current={turn.id === latest?.id} disabled={send.isPending || changingSession} /> : null}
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
        <ChatWaiting drafting={pending.intent === 'ai-plan'} />
      </article> : null}
    </div></div>
    {showLatest ? <button className="button button-secondary chat-latest" type="button" onClick={jumpToLatest}>↓ Latest messages</button> : null}
    </div>
    {history.isSuccess ? <ChatMcpReads projectId={projectId} sessionPath={path} disabled={changingSession || send.isPending} /> : null}
    {(turns?.length ?? 0) >= 50 ? <p className="notice">This session reached 50 exchanges. Start a new session to continue.</p> : null}
    <form className="form-divider chat-composer" onSubmit={(event: FormEvent<HTMLFormElement>) => { event.preventDefault(); submit('ai-chat') }} aria-label="Send project chat message">
      {ibmModel ? <div className="form-field">
         <label className="check-row" htmlFor={`${id}-ai`}><input id={`${id}-ai`} type="checkbox" checked={enabled} disabled={checkingAi || send.isPending || changingSession}
          aria-describedby={`${id}-ai-note`} onChange={(event) => { onConsentChange(event.target.checked); requestId.current = null; send.reset() }} /> Use IBM AI in this conversation</label>
        <details className="chat-privacy" id={`${id}-ai-note`}><summary>What is shared with IBM?</summary><p>Send shares your message, selected sources, matching feature titles, approved decisions, delivery summaries and up to 12 eligible recent exchanges.</p></details>
      </div> : null}
      <div className="form-field"><label htmlFor={`${id}-text`}>Message</label>
        <textarea ref={composer} id={`${id}-text`} value={text} rows={2} maxLength={2200} required placeholder={pending ? 'Waiting for Prism…' : 'Ask a question or describe a change…'}
           disabled={!canCompose} aria-describedby={!enabled ? `${id}-send-note` : undefined}
           onKeyDown={(event) => {
             if (event.key === 'Enter' && (event.ctrlKey || event.metaKey) && !event.nativeEvent.isComposing) {
               event.preventDefault()
               submit('ai-chat')
             }
           }}
          onChange={(event) => { setText(event.target.value); requestId.current = null; send.reset() }} /></div>
      {!enabled ? <p id={`${id}-send-note`} className="secondary">
        {checkingAi ? 'Checking AI status. You can write your message while you wait.' : !ibmModel ? <>
          You can write a message now. To send it, check the OpenCode profile in{' '}
          <Link to="/settings/ai" className="text-link" target="_blank" rel="noopener">AI settings (opens in a new tab)</Link>,
          then return here and select Refresh AI status.
        </> : 'To send your message, select Use IBM AI in this conversation above.'}
      </p> : null}
      <div className="button-row chat-composer-actions">
        <button type="submit" className="button button-primary" disabled={!canSend}><Icon name="send" /> {send.isPending && outgoing?.intent === 'ai-chat' ? 'Sending…' : 'Send'}</button>
        <button type="button" className="button button-secondary" disabled={!canDraft} onClick={() => submit('ai-plan')}>{send.isPending && outgoing?.intent === 'ai-plan' ? 'Designing…' : 'Design a feature'}</button>
        <Link to={`/projects/${projectId}/features`} className="text-link">Browse features</Link>
      </div>
      {pending ? <p className="notice" role="status">{pending.intent === 'ai-plan' ? 'Preparing your draft…' : 'Working on your message…'}</p> : null}
      {blockedReply ? <div className="notice chat-submit-feedback" role="status">
        <strong>{outgoing?.intent === 'ai-plan' ? 'Draft blocked by a source' : 'Request blocked by a source'}</strong>
        <p>{blockedReply.guidance}</p>
        {text.trim() === blockedTurn?.text ? <small>Your request is still in the message box.</small> : null}
        {figmaBlocked ? <button type="button" className="button button-secondary" disabled={!canSubmit}
          onClick={() => submit(outgoing?.intent ?? 'ai-plan', true)}>{outgoing ? 'Retry without Figma' : 'Draft without Figma'}</button> : null}
      </div> : null}
      {showDraftResult ? <div className="notice chat-submit-feedback">
        <p role="status">{lastReply?.plan ? 'Draft ready to review.' : lastReply?.planningKind === 'question' ? 'Prism needs a detail before it can draft.' : 'Prism replied in the conversation.'}</p>
        <button type="button" className="button button-secondary" onClick={jumpToLatest}>{lastReply?.plan ? 'See draft' : 'See reply'}</button>
      </div> : null}
      {canCompose && enabled && !text.trim() && priorRequest ? <p className="secondary">Design a feature uses your last request if the message box is empty.</p> : null}
      {send.error ? <p role="alert" className="notice error">{send.error.message} Your message is back in the composer.</p> : null}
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

/** Accepts the displayed brief and its frozen destination; no code execution is attached to this action. */
function FeatureBriefApproval({ projectId, path, plan, current, disabled }: {
  projectId: string; path: string; plan: Plan; current: boolean; disabled: boolean
}) {
  const cache = useQueryClient()
  const target = plan.design!
  const local = target.provider === 'Prism'
  const github = target.provider === 'GitHubProjects' && !!target.repository
  const endpoint = `${path}/plans/${plan.version}/publish-design`
  const key = ['feature-brief', path, plan.version] as const
  const receipt = useQuery({ queryKey: key, retry: false, queryFn: async ({ signal }) => {
    const response = await fetch(endpoint, { signal, cache: 'no-store' })
    if (response.status === 404) return null
    if (!response.ok) throw new Error('Could not load the saved brief.')
    return response.json() as Promise<Delivery>
  } })
  const approve = useMutation({
    mutationFn: () => featureDeliveryRequest<Delivery>(endpoint, deliveryPost({ approved: true })),
    onSuccess: async (result) => {
      await cache.cancelQueries({ queryKey: key, exact: true })
      cache.setQueryData(key, result)
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
    },
  })
  const result = receipt.data
  const complete = !!result && result.state !== 'BriefPending'
  return <div className="form-divider">
    <ProposalDetails plan={plan} />
    {github ? <p>Destination: <code>{target.repository}</code> · <a href={target.board} target="_blank" rel="noreferrer">Open GitHub board</a></p> : null}
    {(current || result?.state === 'BriefPending') && (github || local) && !complete && receipt.isSuccess ? <>
      <p className="secondary">{github ? 'Accepting saves the brief and publishes only the issue.' : 'Accepting saves the brief in Prism.'} Use the Features wizard for implementation.</p>
      <button type="button" className="button button-primary" disabled={disabled || approve.isPending} onClick={() => approve.mutate()}>
        {approve.isPending ? 'Saving…' : local ? 'Accept brief' : result ? 'Retry GitHub publication' : 'Accept and publish to GitHub'}</button>
    </> : null}
    {current && !github && !local ? <p className="secondary">Publication is not available for this tracker or repository.</p> : null}
    {approve.error || receipt.error ? <p className="notice error" role="alert">{(approve.error ?? receipt.error)?.message}</p> : null}
    {result ? <div className="button-row form-divider">
      <p role="status">{result.state.startsWith('Brief') ? result.publication?.message ?? 'Brief saved in Prism.' : 'Brief accepted. Open the feature to see implementation progress.'}</p>
      {result.featureId ? <Link to={`/projects/${projectId}/features/${result.featureId}`} className="button button-secondary">Open feature in Prism</Link> : null}
      {result.publication?.issueUrl ? <a className="button button-secondary" href={result.publication.issueUrl} target="_blank" rel="noreferrer">Open GitHub issue</a> : null}
      {result.publication?.status === 'BoardPermissionRequired' ? <Link to={`/projects/${projectId}/connections?provider=github`}>Authorize board writing</Link> : null}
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
    </div>
  </>
}
