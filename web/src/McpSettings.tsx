// Spec: 03_UI_UX_SPEC. Composes provider cards and selects which settings are displayed.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useRef, useState, type KeyboardEvent } from 'react'
import { useSearchParams } from 'react-router'
import { FigmaRestPanel } from './FigmaRestPanel'
import { useFigmaRestToken } from './figmaRestApi'
import { GitHubProjectsPanel } from './GitHubProjects'
import { githubAuthMessages, githubCardStatus, useGitHubStatus } from './githubProjectsApi'
import { McpProviderIcon, type McpCardId } from './McpProviderIcon'
import { ProviderSourceLinks } from './ProviderConnections'
import { PenpotLocalPanel } from './PenpotLocalPanel'
import { penpotCardStatus, usePenpotStatus } from './penpotLocalApi'
import { Badge, Icon, type ProjectOption } from './WorkspaceUi'
import { GrafanaLocalPanel } from './GrafanaLocalPanel'
import { grafanaCardStatus, useGrafanaStatus } from './grafanaLocalApi'
import { McpProfileForm, McpReadCheck } from './McpProfileForm'
import { mcpProfileStatusLabels as statusLabels } from './mcpProfileStatus'
import { useWorkspaceSession } from './workspaceSessionContext'
import { desktopCheckKey, figmaFrameEvidenceKey, isMcpConnected, mcpRequest as read, useFigmaDesktopCheckState,
  useFigmaFrameEvidence, useMcpProfiles, type DesktopObservation, type McpProfile as Profile } from './mcpConnectionStatus'

export type { McpProvider } from './mcpConnectionStatus'

const callbackLabels: Record<string, string> = {
  connected: 'Returned from Figma authorization. The current connection status for this PC is shown below.',
  unverified: 'Figma authorization returned, but the MCP connection was not verified.',
  failed: 'Figma did not complete authorization. Check client setup or try again.',
  changed: 'The MCP profile changed during authorization. Start again.',
  expired: 'The authorization request expired or was already used. Start again.',
  busy: 'Another MCP operation is running. Try again.',
}

const providerCards = [
  { id: 'AzureDevOpsBoards', title: 'Azure DevOps', description: 'Boards · Remote' },
  { id: 'Figma', title: 'Figma', description: 'Design · Remote and desktop' },
  { id: 'GitHubProjects', title: 'GitHub Projects', description: 'Boards · GitHub' },
  { id: 'PenpotLocal', title: 'Penpot', description: 'Design · API local' },
  { id: 'GrafanaLocal', title: 'Grafana MCP', description: 'Dashboards · Local' },
] as const satisfies ReadonlyArray<{ id: McpCardId; title: string; description: string }>

type CardStatus = { label: string; tone: 'good' | 'neutral' | 'warning' }
const figmaTabs = ['remote', 'desktop'] as const
type FigmaTab = (typeof figmaTabs)[number]

function remoteCardStatus(profile: Profile | undefined, loading: boolean): CardStatus {
  if (!profile) return loading ? { label: 'Loading…', tone: 'neutral' } : { label: 'Status unavailable', tone: 'warning' }
  if (!profile.enabled) return { label: 'Disabled', tone: 'neutral' }
  if (isMcpConnected(profile)) return { label: 'Connected', tone: 'good' }
  if ((profile.provider === 'Figma' || profile.status === 'NotChecked') && !profile.authorizationConfigured
    || profile.status === 'ClientSetupRequired') return { label: 'Setup required', tone: 'warning' }
  if (profile.status === 'NotChecked') return { label: 'Not connected', tone: 'neutral' }
  return { label: statusLabels[profile.status] ?? 'Unknown status', tone: 'warning' }
}

/** Records only explicit desktop checks; the sidebar and card show the same latest result. */
function useDesktopCheck() {
  const check = useMutation({ mutationKey: desktopCheckKey,
    mutationFn: () => read<DesktopObservation>('/api/v1/mcp/figma-desktop/check', { method: 'POST' }),
  })
  const observed = useFigmaDesktopCheckState()
  return { mutate: check.mutate, data: observed?.status === 'success' ? observed.data : undefined,
    isPending: check.isPending || observed?.status === 'pending', isError: observed?.status === 'error', error: observed?.error }
}

function desktopCardStatus(check: ReturnType<typeof useDesktopCheck>): CardStatus {
  if (check.isPending) return { label: 'Checking…', tone: 'neutral' }
  if (check.data?.status === 'Connected') return { label: 'Connected', tone: 'good' }
  if (check.data?.status === 'ToolNotFound') return { label: 'Tool not found', tone: 'warning' }
  if (check.data?.status === 'Unavailable') return { label: 'Not connected', tone: 'warning' }
  return check.isError ? { label: 'Check failed', tone: 'warning' } : { label: 'Not checked', tone: 'neutral' }
}

export function McpProfilesPanel({ projectId, projects, projectsLoading, canManageProject, penpotSpace, repositoryProject }: {
  projectId?: string; projects?: ProjectOption[]; projectsLoading?: boolean; canManageProject?: boolean
  penpotSpace?: { url?: string | null; canvasUrl?: string | null }
  repositoryProject?: { id: string; repository: string }
}) {
  const profiles = useMcpProfiles(projectId)
  const cache = useQueryClient()
  const desktop = useDesktopCheck()
  const figmaRest = useFigmaRestToken()
  const github = useGitHubStatus()
  const penpot = usePenpotStatus()
  const grafana = useGrafanaStatus()
  const workstationManager = useWorkspaceSession()?.account.canManageWorkstation === true
  const id = useId()
  const [params] = useSearchParams()
  const callbackKey = params.get('mcpAuth') ?? ''
  const githubCallbackKey = params.get('githubAuth') ?? ''
  const callback = Object.hasOwn(callbackLabels, callbackKey) ? callbackLabels[callbackKey] : undefined
  const githubCallback = Object.hasOwn(githubAuthMessages, githubCallbackKey) ? githubAuthMessages[githubCallbackKey] : undefined
  const provider = params.get('provider')
  const [expanded, setExpanded] = useState<McpCardId | null>(() => githubCallback || provider === 'github'
    ? 'GitHubProjects' : callback || provider === 'figma' || provider === 'figma-rest' || provider === 'figma-mcp' || provider === 'figma-desktop' ? 'Figma'
      : provider === 'azure' ? 'AzureDevOpsBoards' : provider === 'penpot' ? 'PenpotLocal' : provider === 'grafana' ? 'GrafanaLocal' : null)
  const [figmaTab, setFigmaTab] = useState<FigmaTab>(provider === 'figma-desktop' ? 'desktop' : 'remote')
  const figmaTabButtons = useRef<Partial<Record<FigmaTab, HTMLButtonElement>>>({})
  const [figmaMethod, setFigmaMethod] = useState<'pat' | 'mcp'>(() => callback || provider === 'figma-mcp' ? 'mcp' : 'pat')
  const [figmaTestProject, setFigmaTestProject] = useState('')
  const figmaTarget = projectId ?? (projects?.find(project => project.id === figmaTestProject) ?? projects?.[0])?.id
  const figmaVersion = figmaRest.isSuccess ? figmaRest.data.version : undefined
  const figmaVerified = Boolean(useFigmaFrameEvidence(figmaTarget, figmaVersion).data?.length)

  /** Tracks verified source IDs for the current token revision and exact project. */
  function recordFigmaCheck(checkedProjectId: string, selectionId: string, verified: boolean) {
    if (!figmaVersion || checkedProjectId !== figmaTarget) return
    cache.setQueryData<readonly string[]>(figmaFrameEvidenceKey(checkedProjectId, figmaVersion), (current = []) =>
      verified ? [...new Set([...current, selectionId])] : current.filter(id => id !== selectionId))
  }

  /** Keeps the two tabs navigable with one tab stop and the standard arrow, Home and End keys. */
  function handleFigmaTabKey(event: KeyboardEvent<HTMLButtonElement>, tab: FigmaTab) {
    const next = event.key === 'Home' ? 'remote' : event.key === 'End' ? 'desktop'
      : event.key === 'ArrowRight' || event.key === 'ArrowLeft' ? (tab === 'remote' ? 'desktop' : 'remote') : undefined
    if (!next) return
    event.preventDefault()
    setFigmaTab(next)
    figmaTabButtons.current[next]?.focus()
  }

  const figmaPatStatus: CardStatus = figmaRest.isPending ? { label: 'Loading…', tone: 'neutral' }
    : figmaRest.isError || figmaRest.data?.unreadable ? { label: 'Token storage unavailable', tone: 'warning' }
      : !figmaRest.data?.configured ? { label: 'PAT required', tone: 'warning' }
        : figmaVerified ? { label: 'Connected', tone: 'good' } : { label: 'Token saved', tone: 'neutral' }
  const cards = providerCards.filter(card => card.id !== 'GrafanaLocal' || workstationManager).map((card) => {
    const profile = profiles.data?.find((entry) => entry.provider === card.id)
    const mcpStatus = remoteCardStatus(profiles.isError ? undefined : profile, profiles.isPending)
    const status: CardStatus = card.id === 'GitHubProjects' ? githubCardStatus(github)
      : card.id === 'PenpotLocal' ? penpotCardStatus(penpot)
        : card.id === 'GrafanaLocal' ? grafanaCardStatus(grafana)
          : card.id !== 'Figma' ? mcpStatus
        : figmaTab === 'desktop' ? desktopCardStatus(desktop) : figmaMethod === 'pat' ? figmaPatStatus : mcpStatus
    return { ...card, profile, status, detailId: `${id}-${card.id}` }
  })
  return <div className="mcp-providers">
    {callback ? <p className="notice" role="status">{callback}</p> : null}
    {githubCallback ? <p className="notice" role="status">{githubCallback}</p> : null}
    {profiles.error ? <p className="notice error" role="alert">{profiles.error.message}</p> : null}
    <div className="mcp-provider-grid" role="group" aria-label="Provider connections">
      {cards.map((card) => <button key={card.id} className="mcp-provider-card" type="button"
        data-connected={card.status.tone === 'good' ? true : undefined}
        aria-expanded={expanded === card.id} aria-controls={card.detailId} aria-labelledby={`${card.detailId}-label`}
        aria-describedby={`${card.detailId}-status`}
        onClick={() => setExpanded((current) => current === card.id ? null : card.id)}>
        <span className="mcp-provider-card-top">
          <McpProviderIcon provider={card.id} />
          <span className="mcp-provider-chevron"><Icon name="chevron" /></span>
        </span>
        <strong id={`${card.detailId}-label`}>{card.title}</strong>
        <span className="mcp-provider-caption">{card.description}</span>
        <span id={`${card.detailId}-status`} className="mcp-provider-status"><Badge tone={card.status.tone}>{card.status.label}</Badge></span>
      </button>)}
    </div>
    {cards.map((card) => <section key={card.id} className="panel mcp-provider-detail" id={card.detailId}
      hidden={expanded !== card.id} aria-labelledby={`${card.detailId}-heading`}>
      <div className="panel-heading">
        <McpProviderIcon provider={card.id} />
        <div><h2 id={`${card.detailId}-heading`}>{card.title}</h2><p>{card.description}</p></div>
        <Badge tone={card.status.tone}>{card.status.label}</Badge>
      </div>
      {card.id === 'GitHubProjects' ? <GitHubProjectsPanel status={github} projectId={projectId} canManageProject={canManageProject}
           repositoryProject={workstationManager ? repositoryProject : undefined} repositoryAuth={params.get('repositoryAuth')}
          projects={projects} projectsLoading={projectsLoading} expanded={expanded === card.id} />
        : card.id === 'PenpotLocal' ? <PenpotLocalPanel status={penpot} projectId={projectId}
           projects={projects} projectsLoading={projectsLoading} expanded={expanded === card.id} space={penpotSpace} canManageProject={canManageProject} />
        : card.id === 'GrafanaLocal' ? expanded === card.id ? <GrafanaLocalPanel status={grafana} /> : null
        : card.id === 'Figma' ? <>
          <div className="provider-tabs" role="tablist" aria-label="Figma connection type">
            {figmaTabs.map((tab) => <button key={tab} ref={(button) => { if (button) figmaTabButtons.current[tab] = button }}
              type="button" role="tab" id={`${id}-figma-${tab}-tab`} aria-controls={`${id}-figma-${tab}-panel`}
              aria-selected={figmaTab === tab} tabIndex={figmaTab === tab ? 0 : -1}
              onClick={() => setFigmaTab(tab)} onKeyDown={(event) => handleFigmaTabKey(event, tab)}>
              {tab === 'remote' ? 'Figma Remote' : 'Figma Desktop'}
            </button>)}
          </div>
          <div id={`${id}-figma-remote-panel`} role="tabpanel" aria-labelledby={`${id}-figma-remote-tab`} hidden={figmaTab !== 'remote'}>
            <div className="form-field">
              <label htmlFor={`${id}-figma-method`}>Connection method</label>
              <select id={`${id}-figma-method`} value={figmaMethod}
                onChange={(event) => setFigmaMethod(event.target.value === 'mcp' ? 'mcp' : 'pat')}>
                <option value="pat">Personal access token (REST)</option>
                <option value="mcp">OAuth (Remote MCP)</option>
              </select>
            </div>
            {figmaMethod === 'pat' ? <FigmaRestPanel projectId={projectId} projects={projects ?? []} targetId={figmaTarget}
              onTestProjectChange={setFigmaTestProject}
              token={figmaRest} active={expanded === card.id && figmaTab === 'remote'} onVerified={recordFigmaCheck} /> : <>
              {card.profile ? <McpProfileForm key={`${projectId ?? 'global'}:${card.profile.ownVersion}:${card.profile.effectiveVersion}`}
                profile={card.profile} projectId={projectId} expanded={expanded === card.id && figmaTab === 'remote'} />
                : <p role="status">{profiles.isPending ? 'Loading MCP profile…' : 'This profile is currently unavailable.'}</p>}
              {projectId ? <ProviderSourceLinks projectId={projectId} provider="Figma" active={expanded === card.id && figmaTab === 'remote'}
                onRemoved={selectionId => recordFigmaCheck(projectId, selectionId, false)}
                renderReadCheck={(selectionId) => <McpReadCheck projectId={projectId} provider="Figma" profile={card.profile} selectionId={selectionId} />} /> : null}
            </>}
          </div>
          <div id={`${id}-figma-desktop-panel`} role="tabpanel" aria-labelledby={`${id}-figma-desktop-tab`} hidden={figmaTab !== 'desktop'}>
            <FigmaDesktopPanel check={desktop} />
          </div>
        </> : <>
          {card.profile ? <McpProfileForm key={`${projectId ?? 'global'}:${card.profile.ownVersion}:${card.profile.effectiveVersion}`}
            profile={card.profile} projectId={projectId} expanded={expanded === card.id} />
            : <p role="status">{profiles.isPending ? 'Loading MCP profile…' : 'This profile is currently unavailable.'}</p>}
          {projectId ? <ProviderSourceLinks projectId={projectId} provider="AzureDevOpsBoards" active={expanded === card.id}
            renderReadCheck={(selectionId) => <McpReadCheck projectId={projectId} provider="AzureDevOpsBoards" profile={card.profile} selectionId={selectionId} />} /> : null}
        </>}
    </section>)}
  </div>
}

function FigmaDesktopPanel({ check }: { check: ReturnType<typeof useDesktopCheck> }) {
  const result = check.data
  const connected = result?.status === 'Connected'
  return <>
    <p>Enable the MCP server in <strong>Dev Mode</strong> and leave Figma Desktop open on this PC.</p>
    <div className="button-row">
      <button type="button" className="button button-primary" aria-busy={check.isPending} disabled={check.isPending} onClick={() => check.mutate()}>
        <Icon name="refresh" /> Check Desktop connection
      </button>
      <a className="text-link" href="https://developers.figma.com/docs/figma-mcp-server/local-server-installation/" target="_blank" rel="noopener noreferrer">Figma Desktop setup <Icon name="arrow" /></a>
    </div>
    <p className="secondary">Local connection check only.</p>
    {result ? <p className="notice" role="status">
        {connected ? 'Connected to Figma Desktop. It listed its design tool; no file was read or imported.'
        : result.status === 'ToolNotFound' ? 'The local MCP server responded without listing the Figma design tool.'
        : 'The local MCP check did not complete. Check that Figma Desktop is open and its MCP server is enabled, then try again.'}
    </p> : null}
    {result ? <p className="secondary">Last checked on this PC: {new Date(result.checkedAt).toLocaleString()}</p> : null}
    {check.error ? <p className="notice error" role="alert">{check.error.message}</p> : null}
  </>
}
