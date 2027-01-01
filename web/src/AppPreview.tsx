// Spec: 03_UI_UX_SPEC and ADR-26. The project view reflects the local Podman preview's observed state.
import { useMutation } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { Badge, BusyStatus, Icon, PageIntro, Spinner } from './WorkspaceUi'
import { FeatureActivity } from './FeatureActivity'
import { useAppPreview } from './appPreviewApi'
import { FeatureRequestError } from './featureDeliveryApi'
import { authorizePreviewRepository } from './projectDeliverySetupApi'
import { useWorkspaceSession } from './workspaceSessionContext'

const labels = {
  NotConfigured: 'Not configured', PodmanStopped: 'Podman stopped', StartingPodman: 'Starting Podman',
  Stopped: 'Preview stopped', Starting: 'Starting preview',
  Ready: 'Ready', Stopping: 'Stopping', Restarting: 'Updating from main', Unavailable: 'Unavailable', Failed: 'Preview failed',
} as const

const activity = {
  'podman/start': { title: 'Starting Podman', detail: 'Waiting for the local rootless Podman machine to become available. Start the preview separately once Podman is ready.' },
  start: { title: 'Starting App preview', detail: 'Preparing the app in Podman. View live appears once the frontend and API respond.' },
  restart: { title: 'Updating App preview from main', detail: 'Verifying the source and rebuilding the app in Podman before opening the new preview.' },
  stop: { title: 'Stopping App preview', detail: 'Waiting for Podman to stop this project’s preview.' },
  initialize: { title: 'Initializing the starter app', detail: 'Saving the project’s .NET + React preview configuration.' },
  StartingPodman: { title: 'Starting Podman' }, Starting: { title: 'Starting App preview' },
  Restarting: { title: 'Updating App preview from main' }, Stopping: { title: 'Stopping App preview' },
} as const

/** Shows the local runtime next to a confirmed merge, with a recovery action for older merges. */
export function MergedFeaturePreview({ projectId, canManage }: { projectId: string; canManage: boolean }) {
  const { status, change, data, active, appUrl } = useAppPreview(projectId)
  if (data?.state === 'NotConfigured' || data?.source === 'Starter') return null
  const liveFromMain = appUrl && data?.revision && !data.refreshFailed

  return <section className="delivery-next" aria-label="Live preview">
    <span className="icon-tile"><Icon name="play" /></span>
    <div>
      <span className="eyebrow">App preview</span>
      <h3>{liveFromMain ? 'Preview ready' : data?.state === 'StartingPodman' ? 'Starting Podman'
        : active ? 'Updating preview' : 'View the merged changes'}</h3>
      {active || status.isPending ? <BusyStatus>{change.isPending ? 'Requesting the preview update…' : data?.message ?? 'Checking the local preview…'}</BusyStatus>
        : <p role="status">{change.error?.message ?? (status.isError ? 'Preview status could not be checked.' : data?.message)}
          {data?.revision ? <> GitHub main @ <code>{data.revision.slice(0, 12)}</code>.</> : null}</p>}
      {!active && appUrl && !data?.revision && !data?.refreshFailed ? <p>Restart from main to load the merged version.</p> : null}
    </div>
    <div className="button-row">
      {liveFromMain ? <a className="button button-primary" href={appUrl} target="_blank" rel="noopener noreferrer">View live <Icon name="arrow" /></a> : null}
      {canManage && data?.canRestartFromMain && !active ? <button type="button" className="button button-secondary" onClick={() => change.mutate('restart')}>Restart from main</button> : null}
      <Link className="text-link" to={`/projects/${projectId}/preview`}>App preview</Link>
    </div>
  </section>
}

/** Starts, stops or opens the actual application from the active project's preview page. */
export function AppPreview({ projectId, projectName, canManage }: { projectId: string; projectName: string; canManage: boolean }) {
  const { status, change, data, active, appUrl } = useAppPreview(projectId)
  const workstationManager = useWorkspaceSession()?.account.canManageWorkstation === true
  const [params, setParams] = useSearchParams()
  const callback = params.get('repositoryAuth')
  const action = data?.canRestartFromMain ? 'restart' : 'start'
  const authorize = useMutation({ mutationFn: () => authorizePreviewRepository(projectId, action) })
  const repositoryGrantMissing = data?.repositoryAuthorizationRequired === true
  const repositoryRejected = change.error instanceof FeatureRequestError && change.error.code === 'RepositoryAuthorization'
  const authorizationNeeded = repositoryGrantMissing || repositoryRejected
  const repositoryActionAvailable = Boolean(data?.canStart || data?.canRestartFromMain)
  const busy = active || authorize.isPending
  const starter = data?.source === 'Starter'
  const running = change.isPending && change.variables ? activity[change.variables]
    : data && (data.state === 'StartingPodman' || data.state === 'Starting' || data.state === 'Restarting' || data.state === 'Stopping')
       ? { ...activity[data.state], detail: data.message } : null

  function requestPreview(action: 'start' | 'restart') {
    if (callback) setParams(current => {
      const next = new URLSearchParams(current)
      next.delete('repositoryAuth')
      next.delete('previewAction')
      return next
    }, { replace: true })
    change.mutate(action)
  }

  return <>
    <PageIntro eyebrow="Project / Runtime" title="App" accent="preview" description="Run this project's app locally in Podman and open it in a new browser tab." />
    <section className="panel" aria-labelledby="app-preview-title">
      <div className="panel-heading">
        <span className="icon-tile"><Icon name="play" /></span>
        <div><h2 id="app-preview-title">{projectName}</h2>{starter ? <p>{data?.revision || data?.canRestartFromMain ? 'Verified repository · .NET + React' : '.NET + React starter'}</p>
          : data && data.state !== 'NotConfigured' ? <p>React frontend and .NET API</p> : null}</div>
        <div className="app-preview-status" role="status"><Badge tone={data?.refreshFailed ? 'warning' : data?.state === 'Ready' ? 'good'
          : data?.state === 'Failed' || data?.state === 'Unavailable' || data?.state === 'PodmanStopped' || status.isError ? 'warning' : 'neutral'}>
          {data?.refreshFailed ? 'Previous build running' : data ? labels[data.state] : status.isError ? 'Status unavailable' : 'Checking…'}
        </Badge></div>
      </div>
      {running ? <FeatureActivity title={running.title} detail={running.detail}
        waitingHint="Prism is still waiting for the local runtime. You can return to this page to check progress." />
        : status.isPending ? <BusyStatus>Checking the local preview and Podman…</BusyStatus>
        : data ? <p className="secondary" role="status">{data.message}
          {data.revision ? <> GitHub main @ <code>{data.revision.slice(0, 12)}</code>.</> : null}</p> : null}
      {status.isError || change.isError ? <p className="notice error" role="alert">{(change.error ?? status.error)?.message}</p> : null}
      {authorizationNeeded && repositoryActionAvailable ? <p className="notice" role="status">
        Preview needs access to this project's private GitHub repository. A verified GitHub Projects board does not grant repository access.
        {!canManage || !workstationManager ? ' Ask a workstation manager for this project to authorize the repository.' : null}
      </p> : null}
      {callback === 'connected' && !authorizationNeeded && repositoryActionAvailable ? <p role="status">
        Repository access confirmed. {action === 'restart' ? 'Select Restart from main to continue.' : 'Select Start preview to continue.'}
      </p> : null}
      {callback && callback !== 'connected' ? <p className="notice" role="status">
        {callback === 'cancelled' ? 'Repository authorization was cancelled. You can try again.'
          : 'GitHub did not confirm access to the project repository. Check that you signed in as the repository owner, then try again.'}
      </p> : null}
      {authorize.error ? <p className="notice error" role="alert">{authorize.error.message}</p> : null}
      <div className="button-row">
         {canManage && workstationManager && repositoryActionAvailable && (authorizationNeeded || callback && callback !== 'connected')
           ? <button type="button" className="button button-primary" disabled={busy} aria-busy={authorize.isPending} onClick={() => authorize.mutate()}>
             {authorize.isPending ? 'Opening GitHub authorization…' : 'Authorize GitHub repository access'}
           </button> : null}
        {canManage && data?.canInitialize ? <button type="button" className="button button-primary" aria-busy={change.isPending && change.variables === 'initialize'} disabled={active}
          onClick={() => change.mutate('initialize')}>{change.isPending ? 'Initializing…' : 'Initialize starter app'}</button> : null}
        {canManage && (data?.state === 'PodmanStopped' || data?.state === 'StartingPodman') ? <button type="button" className="button button-primary"
           aria-busy={data.state === 'StartingPodman' || change.isPending && change.variables === 'podman/start'} disabled={active} onClick={() => change.mutate('podman/start')}>{active ? <><Spinner small /> Starting Podman…</> : <><Icon name="play" /> Start Podman</>}</button> : null}
         {canManage && data?.canStart ? <button type="button" className="button button-secondary" aria-busy={data.state === 'Starting' || change.isPending && change.variables === 'start'} disabled={busy || repositoryGrantMissing} onClick={() => requestPreview('start')}>
          <Icon name="play" /> {starter ? 'Start preview' : 'Start from checkout'}</button> : null}
        {appUrl ? <a className="button button-primary" href={appUrl} target="_blank" rel="noopener noreferrer">{data?.refreshFailed ? 'View previous build' : 'View live'} <Icon name="arrow" /></a> : null}
         {canManage && data?.canRestartFromMain ? <button type="button" className="button button-secondary" aria-busy={data.state === 'Restarting' || change.isPending && change.variables === 'restart'} disabled={busy || repositoryGrantMissing} onClick={() => requestPreview('restart')}>Restart from main</button> : null}
        {canManage && data?.canStop ? <button type="button" className="button button-secondary" aria-busy={data.state === 'Stopping' || change.isPending && change.variables === 'stop'} disabled={active} onClick={() => change.mutate('stop')}>Stop preview</button> : null}
        {starter ? <a className="button button-secondary" href={`/api/v1/projects/${projectId}/app-preview/starter.zip`}>Download starter code</a> : null}
         {!active ? <button type="button" className="button button-secondary" aria-busy={status.isFetching} disabled={status.isFetching || authorize.isPending}
           onClick={() => { if (!repositoryRejected) change.reset(); void status.refetch() }}>{status.isFetching ? <><Spinner small /> Checking status…</> : <><Icon name="refresh" /> Check status</>}</button> : null}
      </div>
    </section>
  </>
}
