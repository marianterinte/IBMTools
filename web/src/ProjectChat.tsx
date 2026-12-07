// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. Shared project-scoped chat view, modal and persisted history.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { Link } from 'react-router'
import { FeatureCreateDialog } from './FeatureCreateDialog'
import { Badge, ContextCard, CreateDialog, Icon, PageIntro, WorkspaceColumns, type ProjectOption } from './WorkspaceUi'
import { kindLabel, registryParams, type FeatureKind, type RegistryFilter, type RegistryPage } from './featureRegistry'
import { githubCardStatus, useGitHubStatus } from './githubProjectsApi'

type Draft = { key: string; name: string; description: string; kind?: FeatureKind | null }
type PlanningSource = { kind: 'work-item' | 'approved-decision'; id: string; featureId: string; label: string; revision: number }
type Plan = {
  id: string; version: string; playbookVersion: string; sources: PlanningSource[]
  proposal: { kind: FeatureKind; title: string; description: string; acceptanceCriteria: string[]; assumptions: string[]
    tasks: { id: string; area: 'backend' | 'frontend' | 'qa'; title: string; details: string; dependsOn: string[] }[] }
}
type Reply = {
  origin: 'LocalSearch' | 'LocalDraft' | 'IbmDraft' | 'IbmPlanning' | 'Clarify'
  matches: { id: string; key: string; name: string; kind?: FeatureKind | null }[]
  filter?: RegistryFilter | null
  guidance?: string | null
  planningKind?: 'question' | 'answer' | 'proposal' | null
  plan?: Plan | null
  context?: PlanningSource[] | null
  contextLimited?: boolean
  truncated: boolean
  draft: Draft | null
  model?: { modelId: string; elapsedMs: number | null; inputTokens: number | null; outputTokens: number | null } | null
}
type SavedFeature = Draft & { id: string }
type ProfileStatus = { id: string; client: string | null; testStatus: string; modelId: string | null }
type Turn = { id: string; text: string; createdAt: string; reply: Reply }
type Session = { id: string; createdAt: string; updatedAt: string; turnCount: number }
type PlanReceipt = { planId: string; version: string; featureId: string; featureName: string; createdAt: string }
type History = { session: Session; turns: Turn[]; receipts: PlanReceipt[] }

/** Uses the loopback API only. IBM planning is independently enabled in each open conversation. */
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
    <PageIntro eyebrow="Project / Chat" title="Project" accent="chat" description="Discuss a feature in your own words, refine the proposal together, and approve the work item you want to save." hero />
    <WorkspaceColumns context={<ContextCard title="Project scope" icon="info">
      <p>With AI enabled for this conversation, OpenCode receives your message, up to four previous AI planning exchanges, the current proposal, and matching local work item titles and approved decision statements. It does not receive repo files, board data or credentials as prompt content.</p>
      <p>Local search uses the same registry as Feature Explorer. Conversations are stored in the workspace database; do not enter secrets. Planning does not publish issues or change code.</p>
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
  const settings = useQuery({ queryKey: ['ibm-ai-profiles'], retry: false, networkMode: 'always',
    queryFn: ({ signal }) => chatRequest<ProfileStatus[]>('/api/v1/ai/profiles', { signal }) })
  const github = githubCardStatus(useGitHubStatus())
  const codingProfile = settings.isSuccess ? settings.data.find((profile) => profile.id === 'coding-agents') : undefined
  const ibmModel = codingProfile?.client === 'opencode' && codingProfile.testStatus === 'Ready' ? codingProfile.modelId : null
  const active = list.data?.items.find((session) => session.id === selected) ?? list.data?.items[0]
  const [sending, setSending] = useState(false)
  const [consent, setConsent] = useState<{ sessionId: string; modelId: string }>()
  const enabled = list.isSuccess && !!ibmModel && consent?.modelId === ibmModel && consent.sessionId === active?.id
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

  return <section className="panel conversation" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="chat" /></span><div><h2 id={`${id}-title`}>Conversation</h2></div></div>
    <div className="chat-ai-status">
      <div role="status">
        <Badge tone={checkingAi ? 'neutral' : !ibmModel ? 'warning' : enabled ? 'good' : 'neutral'}>{aiLabel}</Badge>
        <p className="secondary">{checkingAi ? 'Reading the saved profile locally.' : !ibmModel ? <>
          {settings.isError ? 'Could not read the saved IBM profile. Refresh to retry.' : ibmSetupHint(codingProfile)}{' '}
          <Link to="/settings/ai" className="text-link">AI settings</Link>
        </> : <>OpenCode · {ibmModel}. {enabled ? 'Planning messages can be sent to IBM.' : active
          ? 'Enable IBM AI near the message box to use planning.' : 'Open a session to enable AI planning.'}</>}</p>
      </div>
      <button type="button" className="button button-secondary" disabled={checkingAi || sending || change.isPending}
        onClick={() => void settings.refetch()} title="Read the saved profile without contacting IBM">
        <Icon name="refresh" /> Refresh AI status
      </button>
    </div>
    <p className="secondary">GitHub Projects: {github.label}{github.tone === 'good' ? ' (read-only)' : ''} · <Link to="/settings/mcp?provider=github" className="text-link">GitHub settings</Link></p>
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
      listKey={key} onSending={setSending} ibmModel={ibmModel} enabled={enabled} checkingAi={checkingAi} changingSession={change.isPending}
      onConsentChange={(value) => setConsent(value && ibmModel ? { sessionId: active.id, modelId: ibmModel } : undefined)} /> : null}
  </section>
}

/** Explains which local prerequisite is missing without treating a saved key as verified. */
function ibmSetupHint(profile?: ProfileStatus) {
  switch (profile?.testStatus) {
    case 'StorageUnreadable': return 'The saved IBM profile could not be opened. Replace the key in AI settings.'
    case 'KeyRequired': return 'Save an OpenCode API key before enabling AI planning.'
    case 'ModelRequired': return 'Save the approved OpenCode Model ID before enabling AI planning.'
    default: return profile?.client && profile.client !== 'opencode'
      ? 'This IBM client is stored only. AI planning requires a key issued for OpenCode.'
      : 'AI planning requires an OpenCode key and approved Model ID.'
  }
}

/** Renders one scope and preserves an idempotency ID when retrying an unchanged message. */
function SessionTranscript({ projectId, path, queryKey, listKey, onSending, ibmModel, enabled, onConsentChange, checkingAi, changingSession }: {
  projectId: string; path: string; queryKey: readonly string[]; listKey: readonly string[]; onSending: (value: boolean) => void; ibmModel: string | null
  enabled: boolean; onConsentChange: (value: boolean) => void; checkingAi: boolean; changingSession: boolean
}) {
  const id = useId()
  const cache = useQueryClient()
  const [text, setText] = useState('')
  const [reviewing, setReviewing] = useState<Draft>()
  const [confirming, setConfirming] = useState<Plan>()
  const [saved, setSaved] = useState<SavedFeature>()
  const [handoff, setHandoff] = useState<'github' | 'cline'>()
  const requestId = useRef<{ intent: 'auto' | 'ai-plan'; id: string }>(null)
  const log = useRef<HTMLDivElement>(null)
  const history = useQuery({ queryKey, queryFn: ({ signal }) => chatRequest<History>(path, { signal }), retry: false, gcTime: 0 })
  const turns = history.data?.turns
  useEffect(() => { if (log.current) log.current.scrollTop = log.current.scrollHeight }, [turns?.length])
  const send = useMutation({
    mutationFn: (input: { intent: 'auto' | 'ai-plan'; text: string; requestId: string; allowIbm?: boolean; expectedModel?: string }) => chatRequest<Turn>(`${path}/messages`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(input),
    }),
    onSuccess: async (turn) => {
      setText('')
      requestId.current = null
      await Promise.all([cache.invalidateQueries({ queryKey, exact: true }), cache.invalidateQueries({ queryKey: listKey, exact: true })])
      if (turn.reply.draft) setReviewing(turn.reply.draft)
    },
    onSettled: () => onSending(false),
  })
  const execute = useMutation({
    mutationFn: (plan: Plan) => chatRequest<PlanReceipt>(`${path}/plans/${plan.version}/execute`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ approved: true }),
    }),
    onSuccess: async () => {
      setConfirming(undefined)
      await Promise.all([cache.invalidateQueries({ queryKey, exact: true }), cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })])
    },
    onError: () => { void cache.invalidateQueries({ queryKey, exact: true }) },
    onSettled: () => onSending(false),
  })

  const latest = turns?.at(-1)
  const canCompose = history.isSuccess && !changingSession && !send.isPending && !execute.isPending && (turns?.length ?? 0) < 50
  // Do not switch the meaning of Send while the saved profile is being refreshed.
  const canSend = canCompose && !checkingAi && !!text.trim()

  /** Uses the same composer in both modes; consent is scoped to this open session and model. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!canSend) return
    const approvedModel = enabled ? ibmModel : null
    const intent = approvedModel ? 'ai-plan' : 'auto'
    if (requestId.current?.intent !== intent) requestId.current = { intent, id: crypto.randomUUID() }
    onSending(true)
    send.mutate({ intent, text: text.trim(), requestId: requestId.current.id, ...(approvedModel ? { allowIbm: true, expectedModel: approvedModel } : {}) })
  }

  return <>
    {send.isPending ? <p className="notice" role="status">{send.variables?.intent === 'ai-plan' ? 'Processing the conversation…' : 'Processing a local request…'}</p> : null}
    <div role="log" aria-label="Conversation transcript" className="chat-history" ref={log}>
      {history.isPending ? <p role="status">Loading conversation…</p> : null}
      {history.isError ? <p className="notice error" role="alert">{history.error.message}</p> : null}
      {turns?.length === 0 ? <p>No messages yet. Enable AI planning and describe a change in your own words, or try “list all features” for a local search.</p> : null}
      {turns?.map((turn) => <article className="review-panel" key={turn.id}>
        <strong>You</strong><p className="record-text">{turn.text}</p>
        <strong>{turn.reply.origin === 'IbmPlanning' ? (turn.reply.planningKind === 'question' ? 'AI · clarification needed' : 'AI · software planning')
          : turn.reply.origin === 'LocalSearch' ? 'Local search' : turn.reply.origin === 'IbmDraft' ? 'IBM feature draft' : turn.reply.origin === 'Clarify' ? 'Prism' : 'Local draft'}</strong>
        {turn.reply.guidance ? <p className="record-text">{turn.reply.guidance}</p> : null}
        {turn.reply.origin === 'IbmPlanning' ? <PlanningSources projectId={projectId} sources={turn.reply.context ?? []} limited={!!turn.reply.contextLimited} /> : null}
        {turn.reply.plan ? <ProposalCard projectId={projectId} plan={turn.reply.plan} isLatest={turn.id === latest?.id}
          receipt={history.data?.receipts?.find((receipt) => receipt.version === turn.reply.plan?.version)}
          disabled={!history.isSuccess || changingSession || send.isPending || execute.isPending}
          onReview={() => { execute.reset(); setConfirming(turn.reply.plan ?? undefined) }} /> : null}
        {turn.reply.model ? <p className="secondary">Model: {turn.reply.model.modelId}</p> : null}
        {turn.reply.origin === 'LocalSearch' ? <ChatMatches projectId={projectId} reply={turn.reply} /> : null}
        {turn.reply.draft ? <><p className="record-text">{turn.reply.draft.name} — proposed {kindLabel(turn.reply.draft.kind)}</p>
          {turn.reply.draft.description ? <p className="record-text">{turn.reply.draft.description}</p> : null}
          <button type="button" className="button button-secondary" disabled={send.isPending} aria-haspopup="dialog" onClick={() => setReviewing(turn.reply.draft ?? undefined)}>Open execution plan</button></> : null}
      </article>)}
    </div>
    {saved ? <div className="review-panel" role="region" aria-label="Execution results">
      <p role="status">Execution finished: 1 of 3 steps completed.</p>
      <ul className="compact-list">
        <li><strong>Database — Created</strong> · <Link className="text-link" to={`/projects/${projectId}/features/${saved.id}`}>{saved.name}</Link></li>
        <li><strong>GitHub — Blocked</strong> · No issue was created.</li>
        <li><strong>Code — Blocked</strong> · No files were changed.</li>
      </ul>
      <p>The GitHub and Cline options below prepare text only.</p>
      <div className="button-row">
        <button type="button" className="button button-secondary" aria-haspopup="dialog" onClick={() => setHandoff('github')}>Prepare GitHub issue</button>
        <button type="button" className="button button-secondary" aria-haspopup="dialog" onClick={() => setHandoff('cline')}>Prepare Cline task</button>
      </div>
    </div> : null}
    {(turns?.length ?? 0) >= 50 ? <p className="notice">This session reached 50 exchanges. Start a new session to continue.</p> : null}
    <form className="form-divider chat-composer" onSubmit={submit} aria-label="Send project chat message">
      {ibmModel ? <div className="form-field">
        <label htmlFor={`${id}-ai`}><input id={`${id}-ai`} type="checkbox" checked={enabled} disabled={checkingAi || send.isPending || execute.isPending || changingSession}
          aria-describedby={`${id}-ai-note`} onChange={(event) => { onConsentChange(event.target.checked); requestId.current = null; send.reset() }} /> Use IBM AI in this conversation</label>
        <small id={`${id}-ai-note`}>Model: {ibmModel}. For planning replies, Send shares your message, up to four previous AI planning exchanges, the current proposal, and matching local work item titles and approved decision statements with OpenCode. Local search stays on this PC.</small>
      </div> : null}
      <div className="form-field"><label htmlFor={`${id}-text`}>Message</label>
        <textarea id={`${id}-text`} value={text} rows={3} maxLength={2200} required placeholder={enabled
          ? 'e.g. I want restaurant owners to add dishes to their menu' : 'e.g. list all features'}
          disabled={!canCompose}
          onChange={(event) => { setText(event.target.value); requestId.current = null; send.reset() }} /></div>
      <div className="button-row">
        <button type="submit" className="button button-primary" disabled={!canSend}>{send.isPending ? 'Working…' : 'Send'}</button>
      </div>
      {send.error ? <p role="alert" className="notice error">{send.error.message}</p> : null}
    </form>
    {confirming ? <CreateDialog title="Create this work item?" description="Execute saves the displayed proposal in this project. The implementation tasks are recorded as suggestions, not jobs. No GitHub issue or code changes will be made."
      submitLabel="Execute" pendingLabel="Creating work item…" pending={execute.isPending} error={execute.error}
      onDismiss={() => setConfirming(undefined)} onSubmit={(event) => { event.preventDefault(); if (!execute.isPending) { onSending(true); execute.mutate(confirming) } }}>
      <ProposalDetails plan={confirming} />
    </CreateDialog> : null}
    {reviewing ? <FeatureCreateDialog projectId={projectId} draft={reviewing} onDismiss={() => setReviewing(undefined)} onSaved={setSaved} /> : null}
    {saved && handoff ? <FeatureHandoff feature={saved} target={handoff} onDismiss={() => setHandoff(undefined)} /> : null}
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

/** Renders the immutable proposal the same way in the transcript and in the approval dialog. */
function ProposalDetails({ plan }: { plan: Plan }) {
  const { proposal } = plan
  return <div className="chat-proposal-details">
    <p><strong>{proposal.title}</strong> · {kindLabel(proposal.kind)}</p>
    <p className="record-text">{proposal.description}</p>
    <strong>Acceptance criteria</strong>
    <ul className="compact-list">{proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul>
    {proposal.assumptions.length ? <><strong>Assumptions to review</strong>
      <ul className="compact-list">{proposal.assumptions.map((assumption, index) => <li key={index}>{assumption}</li>)}</ul></> : null}
    <strong>Proposed implementation tasks</strong>
    <ul className="compact-list">{proposal.tasks.map((task) => <li key={task.id}>
      <strong>{task.area === 'backend' ? 'Backend' : task.area === 'frontend' ? 'Frontend' : 'QA'} · {task.title}</strong>
      <p className="record-text">{task.details}</p>
      {task.dependsOn.length ? <small>Depends on: {task.dependsOn.map((id) => proposal.tasks.find((candidate) => candidate.id === id)?.title ?? id).join('; ')}</small> : null}
    </li>)}</ul>
  </div>
}

/** A prior proposal is retained for context but cannot be executed after a newer turn. */
function ProposalCard({ projectId, plan, receipt, isLatest, disabled, onReview }: {
  projectId: string; plan: Plan; receipt?: PlanReceipt; isLatest: boolean; disabled: boolean; onReview: () => void
}) {
  return <div className="form-divider">
    <ProposalDetails plan={plan} />
    {receipt ? <p role="status">Created in PostgreSQL: <Link className="text-link" to={`/projects/${projectId}/features/${receipt.featureId}`}>{receipt.featureName}</Link></p>
      : isLatest ? <>
        <p className="secondary">Reply to refine this proposal. GitHub publishing and code execution are not available in this workspace.</p>
        <button type="button" className="button button-secondary" disabled={disabled} aria-haspopup="dialog" onClick={onReview}>Review and execute</button>
      </> : <p className="secondary">Previous proposal · not executable. Continue the conversation for a current plan.</p>}
  </div>
}

/** Prepares text from the saved record only. Opening GitHub sends no feature data; Cline is never launched here. */
function FeatureHandoff({ feature, target, onDismiss }: { feature: SavedFeature; target: 'github' | 'cline'; onDismiss: () => void }) {
  const id = useId()
  const [repo, setRepo] = useState('')
  const [copyStatus, setCopyStatus] = useState('')
  const github = target === 'github'
  const [owner, name, extra] = repo.trim().split('/')
  const issueUrl = github && extra === undefined && /^[A-Za-z0-9-]{1,39}$/.test(owner) && name
    && /^[A-Za-z0-9_.-]{1,100}$/.test(name) && name !== '.' && name !== '..'
    ? `https://github.com/${owner}/${name}/issues/new` : null
  const details = feature.description || 'No details yet. Confirm scope and acceptance criteria before implementation.'
  const issueBody = `${kindLabel(feature.kind)} · ${feature.key}\n\n${details}`
  const text = github ? issueBody : `Feature: ${feature.name}\n\n${issueBody}\n\nUse the intended repository. If requirements are unclear, ask before editing. Review the diff and test results before committing, pushing, or opening a pull request.`

  /** Copies the preview only on request, with a manual fallback when the browser denies clipboard access. */
  async function copy(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    try {
      await navigator.clipboard.writeText(text)
      setCopyStatus('Copied to clipboard.')
    } catch { setCopyStatus('Clipboard unavailable. Select and copy the text manually.') }
  }

  return <CreateDialog title={github ? 'Prepare GitHub issue' : 'Prepare Cline task'}
    description={github ? 'GitHub Projects access is read-only. Choose the repository and submit the issue yourself on GitHub.'
      : 'Review this text, then paste it into Cline in the intended workspace. Prism does not launch Cline or edit files.'}
    submitLabel={github ? 'Copy issue body' : 'Copy task'} pendingLabel="Copying…" pending={false} error={null} onSubmit={copy} onDismiss={onDismiss}>
    {github ? <>
      <div className="form-field"><label htmlFor={`${id}-title`}>Issue title</label><input id={`${id}-title`} value={feature.name} readOnly /></div>
      <div className="form-field"><label htmlFor={`${id}-repo`}>Target repository</label>
        <input id={`${id}-repo`} value={repo} maxLength={140} placeholder="owner/repo" autoComplete="off" spellCheck={false} onChange={(event) => setRepo(event.target.value)} />
        {issueUrl ? <a className="text-link" href={issueUrl} target="_blank" rel="noopener noreferrer">Open new issue on GitHub <Icon name="arrow" /></a> : null}</div>
    </> : null}
    <div className="form-field"><label htmlFor={`${id}-text`}>{github ? 'Issue body' : 'Task text'}</label>
      <textarea id={`${id}-text`} value={text} rows={6} readOnly /></div>
    {copyStatus ? <p className="notice" role="status">{copyStatus}</p> : null}
  </CreateDialog>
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
