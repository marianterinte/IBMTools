// Spec: 03_UI_UX_SPEC and 06_CONNECTORS_AND_SYNC. Edits a scoped MCP profile and explicitly checks saved sources.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { FigmaCredentialSetup } from './FigmaCredentialSetup'
import { ToggleSwitch } from './ToggleSwitch'
import { Icon } from './WorkspaceUi'
import { mcpRequest as read, profilesPath as base, type McpProfile as Profile, type McpProvider } from './mcpConnectionStatus'
import { mcpProfileStatusLabels as statusLabels } from './mcpProfileStatus'

type Check = { status: string; sourceStatus: string | null; authorizationUrl: string | null; retryAfterSeconds?: number }
type Action = 'connect' | 'refresh' | 'disconnect'

const sourceLabels: Record<string, string> = {
  ReadSucceeded: 'Work item read verified. Nothing was imported.',
  FrameResponseReceived: 'Figma returned text for the selected frame request. Content was not imported or independently verified.',
  OrganizationMismatch: 'This work item belongs to a different Azure DevOps organization.',
  WorkItemRequired: 'Save a specific Boards work item link to check it.',
  FrameRequired: 'Save a link to a specific frame to check it.',
  ReadToolUnavailable: 'The provider did not advertise the required read tool.',
  UnsupportedReadSchema: 'The provider advertised an unsupported read schema.',
  ReadRejected: 'The provider rejected the source read.', ReadUnavailable: 'The source read did not complete.',
  UnverifiedResponse: 'The response did not verify this source.',
}
function send<T>(path: string, method: 'POST' | 'PUT', payload: object): Promise<T> {
  return read(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) })
}

/** Edits the effective profile, preserving the saved version for explicit actions. */
export function McpProfileForm({ profile, projectId, expanded }: { profile: Profile; projectId?: string; expanded: boolean }) {
  const client = useQueryClient()
  const id = useId()
  const [endpoint, setEndpoint] = useState(profile.endpoint ?? '')
  const [enabled, setEnabled] = useState(profile.enabled)
  const [message, setMessage] = useState('')
  const [showFigmaSetup, setShowFigmaSetup] = useState(false)
  const [credentialBusy, setCredentialBusy] = useState(false)
  const figma = profile.provider === 'Figma'
  const needsFigmaSetup = figma && !profile.authorizationConfigured && profile.status !== 'Connected'
  const profilePath = `${base(projectId)}/${profile.provider}`
  const invalidate = () => client.invalidateQueries({ queryKey: ['mcp-profiles'] })
  const pendingAuthorization = message === statusLabels.AuthorizationPending

  const change = useMutation({
    mutationFn: (reset: boolean) => reset
      ? send<Profile>(`${profilePath}/reset`, 'POST', { expectedVersion: profile.ownVersion })
      : send<Profile>(profilePath, 'PUT', { endpoint: endpoint.trim() || null, enabled, expectedVersion: profile.ownVersion }),
    onSettled: invalidate,
  })
  const action = useMutation({
    mutationFn: (operation: Action) => send<Check>(`${profilePath}/${operation}`, 'POST', reference(profile)),
    onSuccess: (result, operation) => {
      const label = needsFigmaSetup && operation === 'refresh' && result.status === 'SignInRequired'
        ? 'Figma requires MCP authorization. Set up this app’s OAuth client before signing in.'
        : statusLabels[result.status]
      setMessage([label, result.sourceStatus && sourceLabels[result.sourceStatus]].filter(Boolean).join(' · '))
      if (!result.authorizationUrl) return
      const url = new URL(result.authorizationUrl)
      if (url.origin === 'https://www.figma.com' && url.pathname === '/oauth/mcp') window.location.assign(url.href)
    },
    onSettled: invalidate,
  })
  const busy = change.isPending || action.isPending || credentialBusy
  const unsaved = endpoint.trim() !== (profile.endpoint ?? '') || enabled !== profile.enabled

  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!busy) { setMessage(''); change.mutate(false) }
  }

  return <>
    <p className="secondary mcp-profile-scope">Streamable HTTP · {profile.scope === 'project' ? 'Project override' : profile.scope === 'global' ? 'Global profile' : 'Built-in default'}</p>
    <form onSubmit={save}>
      <div className="form-field">
        <label htmlFor={id}>MCP server URL</label>
        <input id={id} type="url" maxLength={255} value={endpoint} disabled={busy} spellCheck={false} autoComplete="off"
          placeholder={figma ? 'https://mcp.figma.com/mcp' : 'https://mcp.dev.azure.com/organization'}
          onChange={(event) => setEndpoint(event.target.value)} aria-describedby={`${id}-hint`} />
        <small id={`${id}-hint`} className="secondary">{figma ? 'This profile uses the official Figma Remote MCP endpoint.' : 'Use the official MCP URL for your Azure DevOps organization, not the Boards web link.'}</small>
      </div>
      <ToggleSwitch checked={enabled} disabled={busy} onChange={setEnabled}>Enable MCP profile</ToggleSwitch>
      <div className="button-row">
        <button className="button button-primary" type="submit" aria-busy={change.isPending && change.variables === false} disabled={busy}>{projectId ? 'Save project override' : 'Save global settings'}</button>
        {profile.ownVersion ? <button className="button button-secondary" type="button" aria-busy={change.isPending && change.variables === true} disabled={busy}
          onClick={() => { setMessage(''); change.mutate(true) }}>{projectId ? 'Use global profile' : 'Reset to defaults'}</button> : null}
      </div>
    </form>
    <div className="button-row" aria-label="MCP connection actions">
      {!needsFigmaSetup ? <button type="button" className="button button-secondary" aria-busy={action.isPending && action.variables === 'connect'} disabled={busy || unsaved || pendingAuthorization || !profile.enabled || !profile.endpoint || !profile.authorizationConfigured}
        onClick={() => { setMessage(''); action.mutate('connect') }}>{action.isPending && action.variables === 'connect' ? 'Waiting for sign-in…' : 'Connect'}</button> : null}
      {figma && !projectId ? <button type="button" className="button button-secondary" disabled={busy} aria-expanded={showFigmaSetup} aria-controls={`${id}-oauth-setup`}
        onClick={() => setShowFigmaSetup(!showFigmaSetup)}>{needsFigmaSetup ? 'Set up Figma sign-in' : 'Manage Figma credentials'}</button> : null}
      {needsFigmaSetup && projectId ? <Link className="button button-secondary" to="/settings/mcp">Set up Figma sign-in in Connectivity</Link> : null}
      <button type="button" className="button button-secondary" aria-busy={action.isPending && action.variables === 'refresh'} disabled={busy || unsaved || !profile.enabled || !profile.endpoint}
        onClick={() => { setMessage(''); action.mutate('refresh') }}><Icon name="refresh" /> Refresh status</button>
      {!needsFigmaSetup ? <button type="button" className="button button-secondary" aria-busy={action.isPending && action.variables === 'disconnect'} disabled={busy || unsaved || !profile.endpoint}
        onClick={() => { setMessage(''); action.mutate('disconnect') }}>Disconnect locally</button> : null}
    </div>
    {unsaved ? <p className="secondary">Save the profile before testing these settings.</p> : null}
    {needsFigmaSetup ? <p className="notice">Signing in to figma.com does not authorize IBM DEV PRISM-AI. Set up this app’s Remote OAuth client, then select Connect to authorize in the browser.</p> : null}
    {figma && !projectId ? <div id={`${id}-oauth-setup`} className="notice mcp-setup" hidden={!showFigmaSetup || !expanded}>
      {showFigmaSetup && expanded ? <FigmaCredentialSetup working={busy} setWorking={setCredentialBusy} onUpdated={() => setMessage('')} /> : null}
    </div> : null}
    {!figma && !profile.authorizationConfigured ? <p className="notice">Configure an approved Microsoft Entra tenant and public client on this PC before signing in.</p> : null}
    {projectId && profile.scope !== 'project' ? <p className="secondary">Sign-in and local disconnect also apply to other projects that inherit this profile.</p> : null}
    {profile.checkedAt ? <p className="secondary">Last checked on this PC: {new Date(profile.checkedAt).toLocaleString()}</p> : null}
    {message ? <p className="notice" role="status">{message}</p> : null}
    {change.error || action.error ? <p className="notice error" role="alert">{(change.error ?? action.error)?.message}</p> : null}
  </>
}

function reference(profile: Profile) {
  return { effectiveVersion: profile.effectiveVersion, scope: profile.scope }
}

/** Checks the exact saved source under the observed profile and discards stale results. */
export function McpReadCheck({ projectId, provider, profile, selectionId }: {
  projectId: string; provider: McpProvider; profile: Profile | undefined; selectionId: string
}) {
  const client = useQueryClient()
  const check = useMutation({
    mutationFn: (active: Profile) => send<Check>(`${base(projectId)}/${provider}/sources/${encodeURIComponent(selectionId)}/check`, 'POST', reference(active)),
    onSettled: () => client.invalidateQueries({ queryKey: ['mcp-profiles'] }),
  })
  const result = check.data
  const current = check.variables?.effectiveVersion === profile?.effectiveVersion && check.variables?.scope === profile?.scope
  return <>
    <button type="button" className="button button-secondary" aria-busy={check.isPending} disabled={!profile || !['Connected', 'RateLimited'].includes(profile.status) || check.isPending}
      onClick={() => profile && check.mutate(profile)}>{check.isPending ? 'Checking…' : 'Check source'}</button>
    {current && result ? <p className="notice mcp-source-result" role="status">{result.sourceStatus ? sourceLabels[result.sourceStatus] : statusLabels[result.status]}
      {result.retryAfterSeconds ? ` · Wait ${result.retryAfterSeconds} s before retrying.` : ''}</p> : null}
    {check.error ? <p className="notice error mcp-source-result" role="alert">{check.error.message}</p> : null}
  </>
}
