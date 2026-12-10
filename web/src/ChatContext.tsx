// Spec: 09_CHAT_AND_ACTIONS. Per-session selection of explicitly shared provider context.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link } from 'react-router'
import { Badge, ContextCard } from './WorkspaceUi'
import { useFigmaRestToken } from './figmaRestApi'
import { githubCardStatus, useGitHubStatus } from './githubProjectsApi'
import type { DeliveryProject } from './ProjectDelivery'
import { rememberRepoCheck, savedRepoCheck } from './chatSourcePreferences'

export type RepoCodeSelection = { repository: string; commit: string }
export type ChatContextSelection = { figma: boolean; figmaMode: 'rest' | 'mcp'; figmaSelectionId: string; gitHub: boolean; repoCode?: RepoCodeSelection }

type Availability = { label: string; tone: 'good' | 'warning' | 'neutral' }
type RepositoryCheck = { status: string; repository: string | null; commit: string | null; canRun?: boolean; usesCurrentMain?: boolean }

const repoStatusLabels: Record<string, string> = {
  EmptyRepository: 'No commits', MainMissing: 'No main branch', NoReadableFiles: 'No supported files', IncompleteTree: 'File list incomplete',
  AccessRequired: 'Git access required', GitRequired: 'Git not available', Busy: 'Git is busy',
  FilterUnavailable: 'Shallow read unavailable', RateLimited: 'Rate limited', TimedOut: 'Check timed out',
  LocalSetupRequired: 'Local setup required', LocalProfileInvalid: 'Invalid test profile',
  Unavailable: 'Check failed', Changed: 'Check again', UnverifiedResponse: 'Unexpected response',
}

const repoDetails: Record<string, string> = {
  EmptyRepository: 'Add a first commit with a README or source file to the default branch, then check again.',
  MainMissing: 'The feature runner needs a main branch on GitHub.',
  NoReadableFiles: 'No eligible README or source file was found on the default branch.',
  AccessRequired: 'Check the repository name. For private repos, enable the local Git credential helper and sign in from Git first.',
  GitRequired: 'Install Git on the Prism machine or set the absolute Git executable path.',
  Busy: 'Another repository read is running. Try again when it completes.',
  FilterUnavailable: 'The remote did not support a filtered Git fetch.',
  RateLimited: 'GitHub temporarily limited Git operations. Try again later.',
  Changed: 'Delivery settings changed during the check. Check the current target again.',
  LocalSetupRequired: 'This alias is not configured for this project on the Prism host.',
  LocalProfileInvalid: 'Check the local main commit, source modules and prism-pilot.json profile.',
}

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
export function ChatContext({ projectId, value, onChange, onRepoCheck, verifiedRepo, disabled }: {
  projectId: string; value: ChatContextSelection; onChange: (value: ChatContextSelection) => void
  onRepoCheck: (check: RepoCodeSelection | undefined) => void; verifiedRepo?: RepoCodeSelection; disabled: boolean
}) {
  const id = useId()
  const cache = useQueryClient()
  const base = `/projects/${projectId}`
  const github = useGitHubStatus()
  const pat = useFigmaRestToken()
  const tracker = useQuery({ queryKey: ['project', projectId, 'tracker'], retry: false,
    queryFn: ({ signal }) => readSettings<{ active: { provider: string } | null }>(`/api/v1${base}/tracker`, signal) })
  const project = useQuery({ queryKey: ['project', projectId], retry: false,
    queryFn: ({ signal }) => readSettings<DeliveryProject>(`/api/v1${base}`, signal) })
  const checkKey = ['project', projectId, 'chat-repo-check'] as const
  const [savedCheck] = useState(() => savedRepoCheck(projectId))
  const lastCheck = useQuery<RepositoryCheck | null>({ queryKey: checkKey, enabled: false,
    initialData: savedCheck ? { ...savedCheck, status: 'Ready' } : null })
  const repoCheck = useMutation({ mutationFn: async () => {
    const response = await fetch(`/api/v1${base}/chat/repository/check`, { method: 'POST', cache: 'no-store', redirect: 'error' })
    if (!response.ok) throw new Error('The repository check did not complete.')
    return response.json() as Promise<RepositoryCheck>
  }, onSuccess: check => {
    cache.setQueryData(checkKey, check)
    const verified = check.status === 'Ready' && check.repository && check.commit
      ? { repository: check.repository, commit: check.commit, canRun: check.canRun, usesCurrentMain: check.usesCurrentMain } : undefined
    // Busy means no new observation; do not erase a known commit while another read is in progress.
    if (check.status !== 'Busy') {
      rememberRepoCheck(projectId, verified)
      onRepoCheck(verified)
    }
  } })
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
  const repo = project.isSuccess ? project.data.gitHubRepository : null
  const checkedRepo = lastCheck.data?.repository?.toLowerCase() === repo?.toLowerCase() ? lastCheck.data : undefined
  const readyRepo = verifiedRepo?.repository.toLowerCase() === repo?.toLowerCase() ? verifiedRepo : undefined
  const repoChecked = !!value.repoCode
  const repoStatus: Availability = project.isPending ? { label: 'Loading…', tone: 'neutral' }
    : project.isError ? { label: 'Status unavailable', tone: 'warning' }
      : !repo ? { label: 'Not configured', tone: 'warning' }
        : repoCheck.isPending ? { label: 'Checking…', tone: 'neutral' }
          : readyRepo ? { label: 'Can select', tone: 'good' }
            : checkedRepo ? { label: repoStatusLabels[checkedRepo.status] ?? 'Check failed', tone: 'warning' }
              : repoCheck.isError ? { label: 'Check failed', tone: 'warning' } : { label: 'Check needed', tone: 'neutral' }
  const repoDetail = !repo ? 'Set the target repository in Delivery settings.'
    : readyRepo ? (checkedRepo?.usesCurrentMain ? 'Prism reads the current GitHub main when you send or draft.'
      : checkedRepo?.canRun ? `Last checked commit ${readyRepo.commit.slice(0, 8)} · Draft work item pins this snapshot for an approved coding run.`
      : `Last checked commit ${readyRepo.commit.slice(0, 8)} · Prism verifies repo context when you send or draft.`)
      : checkedRepo ? repoDetails[checkedRepo.status] ?? 'Check the target and try again.'
        : 'Verify that the default branch has readable files before sharing code with IBM.'

  function selectFigma(figma: boolean) {
    const figmaMode = figma && !selectedRouteReady ? (restReady ? 'rest' : 'mcp') : value.figmaMode
    onChange({ ...value, figma, figmaMode })
  }

  return <ContextCard title="Chat context" icon="plug">
    <p>Checked sources are read on Send or Draft work item. Only a limited preview is shared with IBM. Checking a box does not publish anything.</p>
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
        detail={gitHubReady ? 'Active board · read-only' : !activeGitHub && tracker.isSuccess ? 'Select a GitHub board in Features → Board.' : 'Check your GitHub sign-in under Connections.'}
        disabled={!gitHubReady && !value.gitHub} onChange={gitHub => onChange({ ...value, gitHub })} />
      {!gitHubReady ? <Link to={activeGitHub ? `${base}/connections?provider=github` : `${base}/features?view=board`}
        target="_blank" rel="noopener" className="text-link">{activeGitHub ? 'GitHub connection' : 'Project board'}</Link> : null}
      <ContextToggle id={`${id}-repo-status`} title="Repo code" status={repoStatus} checked={repoChecked}
        disabled={!repoChecked && (!readyRepo || repoCheck.isPending)} detail={repo ? `${repo} · ${repoDetail}` : repoDetail}
        onChange={selected => onChange({ ...value, repoCode: selected && readyRepo ? readyRepo : undefined })} />
      {repo ? <button type="button" className="button button-secondary chat-context-check" disabled={repoCheck.isPending}
        onClick={() => {
          repoCheck.mutate()
        }}>Check repository</button> : null}
    </fieldset>
    <p><Link to={`${base}/delivery`} target="_blank" rel="noopener" className="text-link">Project stack and target repository</Link></p>
  </ContextCard>
}
