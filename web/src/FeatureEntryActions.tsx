// Spec: 03_UI_UX_SPEC and Documentation V2.0/01-workspace.md. Shared creation actions and provider status for feature lists.
import { Link, useLocation } from 'react-router'
import { useDesignProviders } from './mcpConnectionStatus'
import { McpProviderIcon } from './McpProviderIcon'
import { Icon } from './WorkspaceUi'

/** Keeps design and delivery entry points together on the board and local registry. */
export function FeatureEntryActions({ page, projectId, canManage }: { page: string; projectId: string; canManage: boolean }) {
  const { search } = useLocation()
  const providers = useDesignProviders(projectId)
  const connected = providers.filter(item => item.connected)
  return <>
    <Link className="button button-primary" to={`${page}/new`} state={{ featureListSearch: search }}><Icon name="plus" /> New feature</Link>
    <Link className="button button-secondary" to={`${page}?view=review`}>My reviews</Link>
    {canManage ? <span className="design-entry"><Link className="button button-secondary" to={`${page}/design`} state={{ featureListSearch: search }}><Icon name="layers" /> Design feature</Link>
      <span className="design-providers" role="group" aria-label="Design provider connections">
        {(connected.length ? connected : providers).map(item => {
          const status = item.connected ? 'Connected' : 'Not verified'
          const detail = item.connected ? item.id === 'PenpotLocal' ? 'Penpot API account verified. The editor MCP connection is checked separately.'
            : 'Read connection verified.' : 'Connection not verified.'
          return <Link key={item.id} className="design-provider" data-connected={item.connected} title={`${item.name}: ${status}. ${detail}`} aria-label={`${item.name}: ${status}`}
            to={`/projects/${projectId}/connections?settings=1&provider=${item.provider}`}>
            <span className="design-provider-mark" aria-hidden="true"><McpProviderIcon provider={item.id} />
              <span className="connection-led" /></span>
            <span>{status}</span>
          </Link>
        })}
      </span></span> : null}
  </>
}
