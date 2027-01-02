import { useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { MonitoringLogEntry } from './MonitoringLogEntry'
import { useMonitoringLogs, useMonitoringProfile, type MonitoringEntry } from './monitoringApi'
import { monitoringLevels, monitoringRanges, readMonitoringFilters } from './monitoringFilters'
import { useWorkspaceSession } from './workspaceSessionContext'
import './MonitoringLogs.css'

const credentialIssues = ['TokenRequired', 'TokenRejected', 'TokenChanged', 'AccessDenied']

function matches(entry: MonitoringEntry, search: string) {
  const fields = [entry.id, entry.message, entry.exceptionType ?? '', `HTTP ${entry.httpStatus}`, entry.path, entry.line,
    ...Object.entries(entry.labels).map(([key, value]) => `${key}=${value}`)]
  return search.trim().toLowerCase().split(/\s+/).every(word => fields.some(field => field.toLowerCase().includes(word)))
}

export function MonitoringLogs({ projectId }: { projectId: string }) {
  const [params, setParams] = useSearchParams()
  const { minutes, level } = readMonitoringFilters(params)
  const [search, setSearch] = useState('')
  const [oldestFirst, setOldestFirst] = useState(false)
  const profile = useMonitoringProfile(projectId)
  const account = useWorkspaceSession()
  const target = profile.data
  const logs = useMonitoringLogs(projectId, minutes, level === 'error', target?.configured === true)

  function updateFilter(name: 'minutes' | 'severity', value: string) {
    const next = new URLSearchParams(params)
    next.set(name, value)
    setParams(next, { replace: true })
  }

  if (profile.isPending) return <p role="status">Loading monitoring settings…</p>
  if (profile.isError) return <p role="alert" className="notice error">{profile.error.message}</p>
  if (!target?.configured) return <p className="notice">No Grafana monitoring target is configured for this project.</p>

  const result = logs.data
  const verified = result?.status === 'Read' || result?.status === 'Empty'
  const visible = verified ? result.entries.filter(entry => (level === 'all' || entry.level === level) && matches(entry, search)) : []
  const credentialIssue = result && credentialIssues.includes(result.status)

  return <section className="panel monitoring-logs" aria-label="Grafana logs">
    <div className="panel-heading">
      <div><h2>Runtime logs</h2><p>DishRating · Local Grafana / Loki · Demo events</p></div>
      <a className="button button-secondary" href={target.dashboardUrl} target="_blank" rel="noreferrer">Open Grafana dashboard</a>
    </div>
    <div className="monitoring-log-filters">
      <label>Time range<select value={minutes} onChange={event => updateFilter('minutes', event.target.value)}>
        {monitoringRanges.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select></label>
      <label>Severity<select value={level} onChange={event => updateFilter('severity', event.target.value)}>
        <option value="all">All levels</option>
        {Object.entries(monitoringLevels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select></label>
      <label>Search loaded logs<input type="search" value={search} onChange={event => setSearch(event.target.value)}
        placeholder="Message, event ID, endpoint…" /></label>
      <label>Order<select defaultValue="newest" onChange={event => setOldestFirst(event.target.value === 'oldest')}>
        <option value="newest">Newest first</option><option value="oldest">Oldest first</option>
      </select></label>
      <button className="button button-secondary" type="button" disabled={logs.isFetching} onClick={() => void logs.refetch()}>
        {logs.isFetching ? 'Reading logs…' : 'Refresh logs'}
      </button>
    </div>
    {logs.isPending ? <p role="status">Reading logs from Grafana…</p> : null}
    {logs.isError ? <p role="alert" className="notice error">{logs.error.message}</p> : null}
    {!logs.isError && result && !verified ? <div className="notice error" role="status">
      <p>{credentialIssue ? 'Check the Grafana connection and its permission to read logs.' : `Grafana MCP could not verify the logs (${result.status}).`}</p>
      {credentialIssue && account?.account.canManageWorkstation ? <Link to="/settings/mcp?provider=grafana">Grafana MCP settings</Link> : null}
    </div> : null}
    {!logs.isError && verified ? <>
      <p role="status" className="secondary">{result.status === 'Empty' ? (level === 'error' ? 'No errors in this time range.' : 'No logs in this time range.') : `${visible.length} of ${result.entries.length} loaded events${result.limitReached ? ` · last ${result.limit} log lines queried; older entries may exist` : ''}.`}
        {' '}Read through <time dateTime={result.to}>{new Date(result.to).toLocaleString()}</time>.</p>
      {visible.length ? <ul className="monitoring-log-list" aria-label="Log entries">
        {(oldestFirst ? [...visible].reverse() : visible).map(entry => <MonitoringLogEntry key={entry.id} entry={entry} />)}
      </ul> : result.status === 'Read' ? <p>No loaded logs match these filters.</p> : null}
    </> : null}
    <div className="monitoring-log-links">
      {verified && !logs.isError && result.exploreUrl ? <a href={result.exploreUrl} target="_blank" rel="noreferrer">Open query in Grafana Explore</a> : null}
      <Link to={`/projects/${projectId}/chat?monitoring=1`}>Investigate in Ask Prism</Link>
      <a href={target.previewUrl} target="_blank" rel="noreferrer">Open DishRating preview</a>
    </div>
  </section>
}
