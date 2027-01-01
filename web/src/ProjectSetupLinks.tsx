// ADR-42. Confirmed resource links and read-only recovery for incomplete provisioning.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { featureDeliveryRequest } from './featureDeliveryApi'
import { McpProviderIcon, type McpCardId } from './McpProviderIcon'
import type { DeliveryProject } from './ProjectDelivery'
import { trackerKey } from './projectTrackerApi'
import { Badge, Icon, Spinner } from './WorkspaceUi'
import './NewProjectDialog.css'

const providers: Record<string, { name: string; icon: McpCardId; connection: string }> = {
  GitHub: { name: 'GitHub repository', icon: 'GitHubProjects', connection: '/projects?new=1&github=1' },
  GitHubBoard: { name: 'GitHub Projects board', icon: 'GitHubProjects', connection: '/projects?new=1&github=1' },
  Penpot: { name: 'Penpot design space', icon: 'PenpotLocal', connection: '/settings/mcp?provider=penpot' },
  Grafana: { name: 'Grafana folder', icon: 'GrafanaLocal', connection: '/settings/mcp?provider=grafana' },
}
const states: Record<string, string> = {
  Created: 'Created', Rejected: 'Creation rejected', ViewUnconfirmed: 'Board view unconfirmed',
  ReviewStatusUnconfirmed: 'In Review status unconfirmed',
}

/** Shows verified links from persisted results and lets managers reconcile partial results. */
export function ProjectSetupLinks({ project, canRecheck, onUpdated, inline = false }: {
  project: DeliveryProject; canRecheck: boolean; onUpdated?: (updated: DeliveryProject) => void; inline?: boolean
}) {
  const cache = useQueryClient()
  const recheck = useMutation({ mutationFn: () => featureDeliveryRequest<DeliveryProject>(`/api/v1/projects/${project.id}/setup/recheck`, { method: 'POST' }),
    onSuccess: async updated => {
      cache.setQueryData(['project', project.id], updated)
      onUpdated?.(updated)
      await Promise.all([
        cache.invalidateQueries({ queryKey: trackerKey(project.id) }),
        cache.invalidateQueries({ queryKey: ['project', project.id, 'source-selections'], exact: true }),
      ])
    } })
  if (!project.integrations?.length) return null
  return <section className={inline ? 'project-setup-results' : 'panel project-setup-results'} aria-label="Project integrations">
    {!inline ? <h2>Project integrations</h2> : null}
    <ul>{project.integrations.map(item => {
      const provider = providers[item.provider]
      const title = provider?.name ?? item.provider
      return <li key={item.provider}>
        {provider ? <McpProviderIcon provider={provider.icon} /> : <span className="icon-tile"><Icon name="plug" /></span>}
        <div className="project-setup-result-label"><strong>{title}</strong><small>{item.target}</small></div>
        <Badge tone={item.state === 'Created' ? 'good' : 'warning'}>{states[item.state] ?? 'Not confirmed'}</Badge>
        {item.url ? <a className="text-link" href={item.boardViewUrl ?? item.url} target="_blank" rel="noreferrer" aria-label={`Open ${title}`}>Open <Icon name="arrow" /></a>
          : canRecheck && provider ? <Link className="text-link" to={provider.connection} target="_blank" rel="noopener">{item.provider.startsWith('GitHub') ? 'Authorize GitHub' : `Connect ${item.provider}`}</Link> : null}
        {item.provider === 'Penpot' && item.canvasUrl ? <a className="text-link" href={item.canvasUrl} target="_blank" rel="noreferrer">Open design file in Penpot</a>
          : item.provider === 'Penpot' && item.url && canRecheck ? <Link className="text-link" to={`/projects/${project.id}/connections?settings=1&provider=penpot`}>Set up design file</Link> : null}
      </li>
    })}</ul>
    {canRecheck && project.integrations.some(item => item.state !== 'Created') ? <button type="button" className="button button-secondary" aria-busy={recheck.isPending} disabled={recheck.isPending}
      onClick={() => recheck.mutate()}>{recheck.isPending ? <><Spinner small /> Checking integration results…</> : 'Check integration results'}</button> : null}
    {recheck.error ? <p role="alert">{recheck.error.message}</p> : null}
  </section>
}
