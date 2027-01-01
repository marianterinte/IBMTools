// ADR-37. Shows the selected project's Grafana dashboard and bounded MCP error read.
import { useMutation } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { featureDeliveryRequest as request } from './featureDeliveryApi'
import { Badge, PageIntro } from './WorkspaceUi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { useMonitoringProfile } from './monitoringApi'
import { DevelopmentCosts } from './DevelopmentCosts'
import { TeamActivity } from './TeamActivity'

type ErrorRead = { status: string; query: string; exploreUrl?: string; errors: { id: string; timestamp: string }[] }

export function ProjectMonitoring({ projectId, canManage }: { projectId: string; canManage: boolean }) {
  const [params, setParams] = useSearchParams()
  const tab = params.get('tab') === 'development-costs' ? 'development-costs' : params.get('tab') === 'team-activity' ? 'team-activity' : 'logs'
  return <>
    <PageIntro eyebrow="Project / Observability" title="Monitoring" description="Inspect runtime logs, model usage and recorded team contributions." />
    <nav className="explorer-views" aria-label="Monitoring views">
      {[['logs', 'Logs'], ['development-costs', 'Development Costs'], ['team-activity', 'Team Activity']].map(([id, label]) =>
        <Link key={id} className={`button ${tab === id ? 'button-primary' : 'button-secondary'}`} aria-current={tab === id ? 'page' : undefined} to={`?tab=${id}`}>{label}</Link>)}
    </nav>
    {tab === 'development-costs' ? <DevelopmentCosts projectId={projectId} canManage={canManage} days={Number(params.get('days')) || 30}
      onDaysChange={days => setParams({ tab: 'development-costs', days: String(days) })} /> : tab === 'team-activity'
      ? <TeamActivity projectId={projectId} canManage={canManage} /> : <MonitoringLogs projectId={projectId} />}
  </>
}

function MonitoringLogs({ projectId }: { projectId: string }) {
  const profile = useMonitoringProfile(projectId)
  const account = useWorkspaceSession()
  const logs = useMutation({ mutationFn: () => request<ErrorRead>(`/api/v1/projects/${projectId}/monitoring/errors`, { method: 'POST' }) })
  const target = profile.data
  const result = logs.data
  return <>
    {profile.isPending ? <p role="status">Loading monitoring settings…</p> : null}
    {profile.isError ? <p role="alert" className="notice error">{profile.error.message}</p> : null}
    {target && !target.configured ? <p className="notice">No Grafana monitoring target is configured for this project.</p> : null}
    {target?.configured ? <section className="panel" aria-label="DishRating monitoring">
      <div className="panel-heading"><div><h2>DishRating Monitoring</h2><p>Local Grafana · Loki · last 30 minutes</p></div><Badge tone="neutral">Demo</Badge></div>
      <p>Open the app preview and choose <strong>Trigger demo error</strong>. It returns HTTP 500 and shows an event ID so you can match it in Grafana.</p>
      <div className="button-row">
        <a className="button button-primary" href={target.dashboardUrl} target="_blank" rel="noreferrer">Open Grafana dashboard</a>
        <a className="button button-secondary" href={target.previewUrl} target="_blank" rel="noreferrer">Open DishRating preview</a>
        <Link className="button button-secondary" to={`/projects/${projectId}/chat?monitoring=1`}>Investigate in Ask Prism</Link>
        <button className="button button-secondary" type="button" aria-busy={logs.isPending} disabled={logs.isPending} onClick={() => logs.mutate()}>{logs.isPending ? 'Reading errors…' : 'Check recent errors'}</button>
      </div>
      {logs.isError ? <p role="alert" className="notice error">{logs.error.message}</p> : null}
      {result ? <div className="form-divider" role="status">
        <p>{result.status === 'Read' ? `${result.errors.length} recent demo errors (up to 10).` : result.status === 'Empty'
          ? 'Grafana returned no demo errors in the last 30 minutes.' : result.status === 'TokenRequired'
            ? 'Connect a Grafana token to read errors.' : `Grafana MCP could not read the logs (${result.status}).`}</p>
        {result.errors.length ? <ul className="compact-list">{result.errors.map(error => <li key={error.id}>
          <time dateTime={error.timestamp}>{new Date(error.timestamp).toLocaleString()}</time> · HTTP 500 · InvalidOperationException · <code>{error.id}</code>
        </li>)}</ul> : null}
        {result.exploreUrl ? <p><a href={result.exploreUrl} target="_blank" rel="noreferrer">Open exact query in Grafana Explore</a></p> : null}
        {result.status === 'TokenRequired' && account?.account.canManageWorkstation ? <Link to="/settings/mcp?provider=grafana">Grafana MCP settings</Link> : null}
      </div> : null}
    </section> : null}
  </>
}
