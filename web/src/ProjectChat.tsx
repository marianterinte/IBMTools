// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. A project-scoped transcript with explicit local actions.
import { useMutation } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useRef, useState } from 'react'
import { Link } from 'react-router'
import { FeatureCreateDialog } from './FeatureCreateDialog'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

type Mode = 'search' | 'draft-feature'
type Draft = { key: string; name: string; description: string }
type Reply = { origin: 'LocalSearch' | 'LocalDraft'; matches: { id: string; key: string; name: string }[]; truncated: boolean; draft: Draft | null }
type Turn = { id: number; text: string; reply: Reply }

/** Starts a fresh local transcript when the selected project changes. No model or tracker is called. */
export function ProjectChat({ projectId }: { projectId: string }) {
  const id = useId()
  const [mode, setMode] = useState<Mode>('search')
  const [text, setText] = useState('')
  const [turns, setTurns] = useState<Turn[]>([])
  const [reviewing, setReviewing] = useState<Draft>()
  const turnId = useRef(0)
  const controller = useRef<AbortController>(null)
  const page = `/projects/${projectId}`
  useEffect(() => () => controller.current?.abort(), [])

  const send = useMutation({
    mutationFn: async (input: { intent: Mode; text: string }) => {
      controller.current = new AbortController()
      const response = await fetch(`/api/v1${page}/chat/messages`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, cache: 'no-store',
        body: JSON.stringify(input), signal: controller.current.signal,
      })
      if (response.status === 404) throw new Error('Project unavailable.')
      if (response.status === 400) {
        const problem = await response.json().catch(() => null) as { errors?: Record<string, string[]> } | null
        throw new Error(problem?.errors ? Object.values(problem.errors).flat()[0] : 'Check the message format.')
      }
      if (!response.ok) throw new Error('Local chat could not read the project data.')
      return response.json() as Promise<Reply>
    },
    onSuccess: (reply, input) => {
      const next = { id: ++turnId.current, text: input.text, reply }
      setTurns((history) => [...history.slice(-19), next])
      setText('')
    },
  })

  /** Sends one deliberately selected operation; it never infers approval from a chat message. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!send.isPending && text.trim()) send.mutate({ intent: mode, text })
  }

  return <>
    <PageIntro eyebrow="Project / Chat" title="Project" accent="chat" description="Find local features or prepare a new feature for review. IBM inference is not enabled." hero />
    <WorkspaceColumns context={<ContextCard title="Project scope" icon="info">
      <p>Search checks only the current project's local feature names and keys. Draft mode uses your first line as the title and the rest as the description. It does not generate or infer requirements.</p>
      <p>Nothing leaves the workstation. The last 20 exchanges are kept in this view only. Saving a feature requires a separate review.</p>
      <Link to="/settings/ai" className="text-link">AI settings <Icon name="arrow" /></Link>
    </ContextCard>}>
      <section className="panel" aria-labelledby={`${id}-title`}>
        <div className="panel-heading"><span className="icon-tile"><Icon name="chat" /></span><div><h2 id={`${id}-title`}>Conversation</h2><p>Local feature actions</p></div><Badge>Local only</Badge></div>
        <div role="log" aria-label="Conversation transcript" className="chat-history">
          {!turns.length ? <p>No messages yet. Choose an action below.</p> : null}
          {turns.map((turn) => <article className="review-panel" key={turn.id}>
            <strong>You</strong><p className="record-text">{turn.text}</p>
            <strong>{turn.reply.origin === 'LocalSearch' ? 'Local search' : 'Local draft'}</strong>
            {turn.reply.origin === 'LocalSearch' ? <>
              {turn.reply.matches.length ? <ul className="compact-list">{turn.reply.matches.map((match) => <li key={match.id}>
                <Link to={`${page}/features/${match.id}`} className="text-link">{match.name}</Link> <small>{match.key}</small>
              </li>)}</ul> : <p>No matching features in this project.</p>}
              {turn.reply.truncated ? <p>Showing the first 8 results. Narrow the name or key to find more.</p> : null}
            </> : null}
            {turn.reply.draft ? <><p className="record-text">{turn.reply.draft.name} — nothing has been saved.</p>
              <button type="button" className="button button-secondary" aria-haspopup="dialog" onClick={() => setReviewing(turn.reply.draft ?? undefined)}>Review feature draft</button></> : null}
          </article>)}
        </div>
        <form className="form-divider" onSubmit={submit} aria-label="Send project chat message">
          <div className="form-field"><label htmlFor={`${id}-mode`}>Action</label><select id={`${id}-mode`} value={mode} disabled={send.isPending}
            onChange={(event) => { setMode(event.target.value as Mode); send.reset() }}>
            <option value="search">Find features</option><option value="draft-feature">Draft a feature</option><option disabled>Ask an AI model (unavailable)</option>
          </select></div>
          <div className="form-field"><label htmlFor={`${id}-text`}>{mode === 'search' ? 'Feature name or key' : 'Title on the first line, details below'}</label>
            <textarea id={`${id}-text`} value={text} rows={mode === 'search' ? 2 : 4} maxLength={mode === 'search' ? 120 : 2200} required
              disabled={send.isPending} onChange={(event) => setText(event.target.value)} /></div>
          <button type="submit" className="button button-primary" disabled={send.isPending || !text.trim()}>{send.isPending ? 'Working…' : 'Send'}</button>
          {send.error ? <p role="alert" className="notice error">{send.error.message}</p> : null}
        </form>
      </section>
    </WorkspaceColumns>
    {reviewing ? <FeatureCreateDialog projectId={projectId} draft={reviewing} onDismiss={() => setReviewing(undefined)} /> : null}
  </>
}
