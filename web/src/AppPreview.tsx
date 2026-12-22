// Spec: 03_UI_UX_SPEC and ADR-26. The project view reflects the local Podman preview's observed state.
import { Link } from 'react-router'
import { Badge, Icon, PageIntro } from './WorkspaceUi'
import { useAppPreview } from './appPreviewApi'
import { FeatureRequestError } from './featureDeliveryApi'

const labels = {
  NotConfigured: 'Not configured', PodmanStopped: 'Podman stopped', StartingPodman: 'Starting Podman',
  Stopped: 'Preview stopped', Starting: 'Starting preview',
  Ready: 'Ready', Stopping: 'Stopping', Restarting: 'Updating from main', Unavailable: 'Unavailable', Failed: 'Preview failed',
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
      <p role="status">{change.error?.message ?? (status.isError ? 'Preview status could not be checked.'
        : data?.message ?? 'Checking the local preview…')}
        {data?.revision ? <> GitHub main @ <code>{data.revision.slice(0, 12)}</code>.</> : null}</p>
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
  const starter = data?.source === 'Starter'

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
      {data ? <p className="secondary" role="status">{data.message}
        {data.revision ? <> GitHub main @ <code>{data.revision.slice(0, 12)}</code>.</> : null}</p> : null}
      {status.isError || change.isError ? <p className="notice error" role="alert">{(change.error ?? status.error)?.message}</p> : null}
      <div className="button-row">
        {canManage && change.error instanceof FeatureRequestError && change.error.code === 'RepositoryAuthorization'
          ? <Link className="button button-secondary" to={`/projects/${projectId}/details`}>Open GitHub authorization</Link> : null}
        {canManage && data?.canInitialize ? <button type="button" className="button button-primary" disabled={active}
          onClick={() => change.mutate('initialize')}>{change.isPending ? 'Initializing…' : 'Initialize starter app'}</button> : null}
        {canManage && (data?.state === 'PodmanStopped' || data?.state === 'StartingPodman') ? <button type="button" className="button button-primary"
          disabled={active} onClick={() => change.mutate('podman/start')}><Icon name="play" />{active ? 'Starting Podman…' : 'Start Podman'}</button> : null}
        {canManage && data?.canStart ? <button type="button" className="button button-secondary" disabled={active} onClick={() => change.mutate('start')}>
          <Icon name="play" /> {starter ? 'Start preview' : 'Start from checkout'}</button> : null}
        {appUrl ? <a className="button button-primary" href={appUrl} target="_blank" rel="noopener noreferrer">{data?.refreshFailed ? 'View previous build' : 'View live'} <Icon name="arrow" /></a> : null}
        {canManage && data?.canRestartFromMain ? <button type="button" className="button button-secondary" disabled={active} onClick={() => change.mutate('restart')}>Restart from main</button> : null}
        {canManage && data?.canStop ? <button type="button" className="button button-secondary" disabled={active} onClick={() => change.mutate('stop')}>Stop preview</button> : null}
        {starter ? <a className="button button-secondary" href={`/api/v1/projects/${projectId}/app-preview/starter.zip`}>Download starter code</a> : null}
        {!active ? <button type="button" className="button button-secondary" disabled={status.isFetching || change.isPending}
          onClick={() => { change.reset(); void status.refetch() }}><Icon name="refresh" /> Check status</button> : null}
      </div>
    </section>
  </>
}
