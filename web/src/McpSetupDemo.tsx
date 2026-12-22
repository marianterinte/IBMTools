// Spec: 03_UI_UX_SPEC and 06_CONNECTORS_AND_SYNC. Explains MCP setup using static examples and redacted local status.
import type { ReactNode } from 'react'
import { Link } from 'react-router'
import { grafanaCardStatus, useGrafanaStatus } from './grafanaLocalApi'
import { githubCardStatus, useGitHubStatus } from './githubProjectsApi'
import { isMcpConnected, useMcpProfiles } from './mcpConnectionStatus'
import { McpProviderIcon, type McpCardId } from './McpProviderIcon'
import { Badge } from './WorkspaceUi'
import './McpSetupDemo.css'

const transport = 'Streamable HTTP'
const mask = '••••••••••••'

type Row = { label: string; value: ReactNode }
type Status = { label: string; tone: 'good' | 'warning' | 'neutral' }

/** Renders a constant illustration, not a masked, truncated, or length-matched credential. */
function MaskedExample({ prefix }: { prefix?: string }) {
  return <><code className="mcp-demo-mask" aria-hidden="true">{prefix}{mask}</code>
    <span className="visually-hidden">{prefix}masked example; no credential shown</span></>
}

/** Separates the illustrative setup from the last observed connection status. */
function DemoCard({ provider, title, description, rows, status, note, settings }: {
  provider: McpCardId; title: string; description: string; rows: Row[]; status: Status; note: string; settings: string
}) {
  return <article className="panel mcp-demo-card" aria-label={title}>
    <header className="mcp-demo-card-heading">
      <McpProviderIcon provider={provider} />
      <div><h3>{title}</h3><p className="secondary">{description}</p></div>
    </header>
    <dl className="record-fields mcp-demo-fields">{rows.map(row => <div key={row.label}>
      <dt>{row.label}</dt><dd>{row.value}</dd>
    </div>)}</dl>
    <p className="secondary mcp-demo-note">{note}</p>
    <footer className="mcp-demo-card-footer">
      <Badge tone={status.tone}>{status.label}</Badge>
      <Link className="text-link" to={settings}>Open {title} settings</Link>
    </footer>
  </article>
}

/** Shows how endpoint, authentication and a specific source fit together without contacting providers. */
export function McpSetupDemo({ projectId }: { projectId?: string }) {
  const profiles = useMcpProfiles(projectId)
  const grafana = useGrafanaStatus()
  const github = useGitHubStatus()
  const figma = profiles.isSuccess ? profiles.data.find(profile => profile.provider === 'Figma') : undefined
  const figmaStatus: Status = profiles.isPending ? { label: 'Checking saved profile…', tone: 'neutral' }
    : profiles.isError ? { label: 'Status unavailable', tone: 'warning' }
    : !figma ? { label: 'Profile unavailable', tone: 'warning' }
    : !figma.enabled ? { label: 'Profile disabled', tone: 'neutral' }
    : isMcpConnected(figma) ? { label: 'Connected to MCP', tone: 'good' }
    : !figma.authorizationConfigured ? { label: 'OAuth client setup required', tone: 'warning' }
    : { label: 'OAuth client configured · connection not verified', tone: 'neutral' }
  const settings = (provider: string) => projectId
    ? `/projects/${projectId}/connections?settings=1&provider=${provider}` : `/settings/mcp?provider=${provider}`

  return <section className="mcp-setup-demo" aria-labelledby="mcp-demo-guide">
    <div className="panel mcp-demo-intro">
      <div className="panel-heading"><div><h2 id="mcp-demo-guide">How an MCP connection is set up</h2>
        <p>Prism is the MCP client. It connects to the provider’s MCP server, then uses the server’s tools to read a specific resource.</p></div>
        <Badge>Read-only demo</Badge>
      </div>
      <p className="secondary mcp-demo-scope">{projectId ? 'Figma: effective profile for this project. GitHub and Grafana: shared on this PC.'
        : 'Global setup examples · status from this workstation.'}</p>
      <ol className="mcp-demo-steps" aria-label="MCP setup steps">
        <li><strong>Endpoint</strong><span>Where the server listens.</span></li>
        <li><strong>Authentication</strong><span>How Prism gets access.</span></li>
        <li><strong>Source</strong><span>Which frame, board or dashboard you want.</span></li>
        <li><strong>Verify</strong><span>Check the connection, then read the source.</span></li>
      </ol>
      <p className="secondary">Dotted values are fixed examples. Prism never sends real secret values to this page. The connection badges show the last known state, not a new check or proof of access to a particular source.</p>
    </div>
    <div className="mcp-demo-grid">
      <DemoCard provider="Figma" title="Figma Remote MCP" description="Design context from an exact frame"
        status={figmaStatus} settings={settings('figma-mcp')}
        rows={[
          { label: 'MCP endpoint', value: <code>https://mcp.figma.com/mcp</code> },
          { label: 'Transport', value: transport },
          { label: 'Authentication', value: 'OAuth 2.0 · mcp:connect' },
          { label: 'OAuth client ID', value: <code>demo-figma-client</code> },
          { label: 'OAuth client secret', value: <MaskedExample /> },
          { label: 'OAuth callback', value: <code>https://localhost:5081/oauth/mcp/figma</code> },
          { label: 'Authorization header', value: <MaskedExample prefix="Bearer " /> },
          { label: 'Source example', value: <>A saved frame link with <code>node-id</code></> },
          { label: 'Example tool', value: <code>get_design_context</code> },
        ]}
        note="Sign in to Figma, then check the saved frame. A Figma REST token or a Desktop MCP connection is not a Remote MCP grant." />
      <DemoCard provider="GrafanaLocal" title="Grafana MCP" description="Dashboard discovery on this workstation"
        status={grafanaCardStatus(grafana)} settings={settings('grafana')}
        rows={[
          { label: 'MCP endpoint', value: <code>http://127.0.0.1:8000/mcp</code> },
          { label: 'Transport', value: transport },
          { label: 'Authentication', value: 'Grafana Service Account Token' },
          { label: 'Token header', value: <code>X-Grafana-Service-Account-Token</code> },
          { label: 'Token value', value: <MaskedExample /> },
          { label: 'Source example', value: 'Dashboards visible to the service account' },
          { label: 'Example tool', value: <code>search_dashboards</code> },
        ]}
        note="Grafana runs on port 3000; its local MCP server runs on port 8000. A successful search can return zero dashboards." />
      <DemoCard provider="GitHubProjects" title="GitHub Projects MCP" description="Read a selected project board and its cards"
        status={githubCardStatus(github)} settings={settings('github')}
        rows={[
          { label: 'MCP endpoint', value: <code>https://api.githubcopilot.com/mcp/x/projects/readonly</code> },
          { label: 'Transport', value: transport },
          { label: 'Authentication', value: 'GitHub OAuth App · read:project' },
          { label: 'OAuth client ID', value: <code>demo-github-client</code> },
          { label: 'OAuth client secret', value: <MaskedExample /> },
          { label: 'OAuth callback', value: <code>https://localhost:5081/oauth/mcp/github</code> },
          { label: 'Authorization header', value: <MaskedExample prefix="Bearer " /> },
          { label: 'Source example', value: <code>https://github.com/users/example/projects/1</code> },
          { label: 'Example tools', value: <><code>projects_get</code>, <code>projects_list</code></> },
        ]}
        note="Connect GitHub and load a saved board. Repository access and board writes use separate permissions from this MCP read." />
    </div>
  </section>
}
