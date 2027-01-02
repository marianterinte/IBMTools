import { Badge } from './WorkspaceUi'
import { type MonitoringEntry } from './monitoringApi'
import { monitoringLevels } from './monitoringFilters'

export function MonitoringLogEntry({ entry }: { entry: MonitoringEntry }) {
  return <li className="monitoring-log-entry" data-level={entry.level}>
    <details>
      <summary>
        <span className="monitoring-log-summary">
          <span className="monitoring-log-level">{monitoringLevels[entry.level]}</span>
          <Badge>HTTP {entry.httpStatus}</Badge>
          {entry.exceptionType ? <strong>{entry.exceptionType}</strong> : null}
          <time dateTime={entry.timestamp}>{new Date(entry.timestamp).toLocaleString()}</time>
          <span className="monitoring-log-message">{entry.message}</span>
        </span>
      </summary>
      <div className="monitoring-log-detail">
        <dl className="monitoring-log-fields">
          <div><dt>Endpoint</dt><dd><code>{entry.path}</code></dd></div>
          <div><dt>Event ID</dt><dd><code>{entry.id}</code></dd></div>
          <div><dt>Timestamp (UTC)</dt><dd><time dateTime={entry.timestamp}>{new Date(entry.timestamp).toISOString()}</time></dd></div>
        </dl>
        <div className="monitoring-log-labels" aria-label="Loki labels">
          {Object.entries(entry.labels).map(([key, value]) => <Badge key={key}><code>{key}={value}</code></Badge>)}
        </div>
        <h3>Loki log line</h3>
        <pre>{entry.line}</pre>
      </div>
    </details>
  </li>
}
