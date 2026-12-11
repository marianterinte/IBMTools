// Spec: 09_CHAT_AND_ACTIONS. Per-session selection of explicitly shared provider context.
import { useQuery } from '@tanstack/react-query'
import { useId } from 'react'
import { Link } from 'react-router'
import { Badge, ContextCard } from './WorkspaceUi'
import { useFigmaRestToken } from './figmaRestApi'
import { githubCardStatus, useGitHubStatus } from './githubProjectsApi'

export type ChatContextSelection = { figma: boolean; figmaMode: 'rest' | 'mcp'; figmaSelectionId: string; gitHub: boolean }

type Availability = { label: string; tone: 'good' | 'warning' | 'neutral' }

/** Reads local settings only; determining availability must not contact a provider. */
async function readSettings<T>(path: string, signal: AbortSignal): Promise<T> {
  const response = await fetch(path, { signal, cache: 'no-store', redirect: 'error' })
  if (!response.ok) throw new Error('Source settings are unavailable.')
  return response.json() as Promise<T>
}

/** Couples each readiness indicator and its explanation to the checkbox it describes. */
function ContextToggle({ id, title, status, detail, checked, disabled, onChange }: {
  id: string; title: string; status: Availability; detail: string; checked: boolean; disabled: boolean; onChange?: (checked: boolean) => void
}) {
  return <>
    <div className="chat-context-toggle">
      <label className="check-row"><input type="checkbox" checked={checked} disabled={disabled} aria-describedby={`${id} ${id}-detail`}
        onChange={onChange ? event => onChange(event.target.checked) : undefined} /> {title}</label>
      <span id={id}><Badge tone={status.tone}>{status.label}</Badge></span>
    </div>
    <small id={`${id}-detail`}>{detail}</small>
  </>
}

/** Shows exactly which sources can be read before sending the current message to IBM. */
export function ChatContext({ projectId, value, onChange, disabled }: {
  projectId: string; value: ChatContextSelection; onChange: (value: ChatContextSelection) => void
  disabled: boolean
}) {
  const id = useId()
  const base = `/projects/${projectId}`
  const github = useGitHubStatus()
  const pat = useFigmaRestToken()
  const tracker = useQuery({ queryKey: ['project', projectId, 'tracker'], retry: false,
    queryFn: ({ signal }) => readSettings<{ active: { provider: string } | null }>(`/api/v1${base}/tracker`, signal) })
  const profiles = useQuery({ queryKey: ['mcp-profiles', projectId], retry: false,
    queryFn: ({ signal }) => readSettings<{ provider: string; enabled: boolean; status: string }[]>(`/api/v1${base}/mcp/profiles`, signal) })
  const selections = useQuery({ queryKey: ['project', projectId, 'chat-sources'], retry: false,
    queryFn: ({ signal }) => readSettings<{ items: { id: string; provider: string; sourceUrl: string }[] }>(`/api/v1${base}/source-selections`, signal),
  })
  const frames = selections.data?.items.filter(item => item.provider === 'Figma' && new URL(item.sourceUrl).searchParams.has('node-id')) ?? []
  const figmaProfile = profiles.data?.find(profile => profile.provider === 'Figma')
  const restReady = pat.isSuccess && pat.data.configured && !pat.data.unreadable
  const mcpReady = profiles.isSuccess && figmaProfile?.enabled && figmaProfile.status === 'Connected'
  const figmaReady = selections.isSuccess && frames.length > 0 && (restReady || mcpReady)
  const selectedRouteReady = value.figmaMode === 'rest' ? restReady : mcpReady
  const figmaStatus: Availability = figmaReady && (!value.figma || selectedRouteReady) ? { label: 'Can select', tone: 'good' }
    : selections.isPending || pat.isPending || profiles.isPending ? { label: 'Loading…', tone: 'neutral' }
      : { label: 'Needs setup', tone: 'warning' }
  let figmaDetail = 'Connect Remote MCP or save a REST token in Connections.'
  if (selections.isError) figmaDetail = 'Could not load saved frames.'
  else if (selections.isSuccess && !frames.length) figmaDetail = 'Save a Figma frame link in Connections.'
  else if (value.figma && !selectedRouteReady && figmaReady) figmaDetail = 'This connection is unavailable. Choose the available route below or uncheck Figma.'
  else if (figmaReady) figmaDetail = 'Select a saved frame or paste its link. Access is checked when you send.'
  else if (pat.isError || profiles.isError) figmaDetail = 'Could not verify the connection settings. Check Connections.'

  const activeGitHub = tracker.isSuccess && tracker.data.active?.provider === 'GitHubProjects'
  const gitHubReady = activeGitHub && github.isSuccess && github.data.connected
  const githubStatus: Availability = gitHubReady ? { label: 'Can select', tone: 'good' }
    : tracker.isError ? { label: 'Status unavailable', tone: 'warning' }
      : tracker.isPending ? { label: 'Loading…', tone: 'neutral' }
        : !activeGitHub ? { label: 'No active GitHub board', tone: 'warning' } : githubCardStatus(github)

  function selectFigma(figma: boolean) {
    const figmaMode = figma && !selectedRouteReady ? (restReady ? 'rest' : 'mcp') : value.figmaMode
    onChange({ ...value, figma, figmaMode })
  }

  return <ContextCard title="Chat context" icon="plug">
    <details open={value.figma || value.gitHub || undefined}><summary>Optional sources · read only</summary>
    <p>Include a limited Figma or GitHub Projects preview when you ask a question or design a feature.</p>
    <fieldset className="chat-context-options" disabled={disabled}>
      <ContextToggle id={`${id}-figma-status`} title="Figma" status={figmaStatus} detail={figmaDetail}
        checked={value.figma} disabled={!figmaReady && !value.figma}
        onChange={selectFigma} />
      {value.figma ? <div className="form-field">
        <label htmlFor={`${id}-route`}>Figma connection</label>
        <select id={`${id}-route`} value={value.figmaMode} onChange={event => onChange({ ...value, figmaMode: event.target.value === 'mcp' ? 'mcp' : 'rest' })}>
          <option value="rest" disabled={!restReady}>REST (PAT) · text preview</option>
          <option value="mcp" disabled={!mcpReady}>Remote MCP · layer outline</option>
        </select>
        <label htmlFor={`${id}-frame`}>Saved Figma frame</label>
        <select id={`${id}-frame`} value={frames.some(frame => frame.id === value.figmaSelectionId) ? value.figmaSelectionId : ''}
          onChange={event => onChange({ ...value, figmaSelectionId: event.target.value })}>
          <option value="">Use the Figma link in your message</option>
          {frames.map(frame => <option key={frame.id} value={frame.id}>{frame.sourceUrl}</option>)}
        </select>
        <small>A file link can use its only saved frame. If there are several, choose one here.</small>
        {selections.isError ? <small role="status">Saved frames could not be loaded.</small> : null}
      </div> : null}
      <Link to={`${base}/connections?provider=figma`} target="_blank" rel="noopener" className="text-link">Figma connections</Link>
      <ContextToggle id={`${id}-github-status`} title="GitHub Projects" status={githubStatus} checked={value.gitHub}
        detail={gitHubReady ? 'Active board · read-only' : !activeGitHub && tracker.isSuccess ? 'Select a GitHub board in Features → Active tracker.' : 'Check your GitHub sign-in under Connections.'}
        disabled={!gitHubReady && !value.gitHub} onChange={gitHub => onChange({ ...value, gitHub })} />
      {!gitHubReady ? <Link to={activeGitHub ? `${base}/connections?provider=github` : `${base}/features?view=tracker`}
        target="_blank" rel="noopener" className="text-link">{activeGitHub ? 'GitHub connection' : 'Active tracker'}</Link> : null}
    </fieldset>
    </details>
  </ContextCard>
}
