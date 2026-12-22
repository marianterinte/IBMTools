// ADR-42. Displays one provider's readiness and the action needed to continue setup.
import type { ReactNode } from 'react'
import { McpProviderIcon, type McpCardId } from './McpProviderIcon'
import { ToggleSwitch } from './ToggleSwitch'
import { Badge, BusyStatus } from './WorkspaceUi'

export function ProjectIntegrationCard({ provider, title, summary, toggleLabel, selected, onSelect, status, connection, action, children, checking }: {
  provider: McpCardId; title: string; summary: string; toggleLabel: string; selected: boolean
  onSelect: (selected: boolean) => void; status?: { label: string; tone: 'neutral' | 'good' | 'warning' }
  connection?: string; action?: ReactNode; children?: ReactNode; checking?: boolean
}) {
  return <section className="project-integration-card" aria-label={title} data-selected={selected}>
    <div className="project-integration-heading">
      <McpProviderIcon provider={provider} />
      <div><h3>{title}</h3><p>{summary}</p></div>
      <ToggleSwitch checked={selected} onChange={onSelect}><span className="visually-hidden">{toggleLabel}</span></ToggleSwitch>
    </div>
    {selected ? <div className="project-integration-body">
      {checking ? <BusyStatus>Checking {title}…</BusyStatus> : null}
      {status || connection || action ? <div className="project-integration-status">
        {status || connection ? <div className="project-integration-badges" role="status">
          {connection ? <Badge tone="good">{connection}</Badge> : null}
          {status ? <Badge tone={status.tone}>{status.label}</Badge> : null}
        </div> : null}
        {action}
      </div> : null}
      {children}
    </div> : null}
  </section>
}
