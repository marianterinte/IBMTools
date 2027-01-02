import { Link, useSearchParams } from 'react-router'
import { PageIntro } from './WorkspaceUi'
import { DevelopmentCosts } from './DevelopmentCosts'
import { TeamActivity } from './TeamActivity'
import { MonitoringLogs } from './MonitoringLogs'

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
      ? <TeamActivity projectId={projectId} canManage={canManage} /> : <MonitoringLogs key={projectId} projectId={projectId} />}
  </>
}
