// Spec: 06_CONNECTORS_AND_SYNC and 12_SECURITY_AND_OPERATIONS. Explicit, read-only Figma REST access.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId, useRef, useState } from 'react'
import { Link } from 'react-router'
import { ProviderSourceLinks } from './ProviderConnections'
import { Badge, Icon, type ProjectOption } from './WorkspaceUi'
import { restRequest, tokenKey, tokenPath, type TokenStatus, type useFigmaRestToken } from './figmaRestApi'

type Observation = {
  route: 'Figma REST (PAT)'; status: string; observedAt: string; retryAfterSeconds?: number | null
  preview?: { nodeId: string; name: string; type: string; version?: string | null; text: string[] } | null
}

const readErrors: Record<string, string> = {
  FrameRequired: 'Save a link copied from a specific frame or layer using Copy link to selection.',
  TokenOrAccessRejected: 'Figma rejected the token or denied access. Check its expiry, file_content:read scope and permissions on this file.',
  SourceNotAccessible: 'Figma could not find or return this frame for your account.',
  UnverifiedResponse: 'The response did not verify the selected frame.',
  ResponseTooLarge: 'The response is too large. Try a smaller frame or layer.',
  ReadIncomplete: 'Figma did not return a complete response within the size limit. Try a smaller selection.',
  ReadTimedOut: 'Figma did not respond in time. No retry was made.',
}

/** Identifies saved links to a specific Figma frame, rather than a whole file. */
function hasFrame(url: string) {
  return Boolean(URL.parse(url)?.searchParams.get('node-id'))
}

/** Manages the token and verifies access with an explicit read of a saved project frame. */
export function FigmaRestPanel({ projectId, projects, targetId, onTestProjectChange, token, active, onVerified }: {
  projectId?: string; projects: ProjectOption[]; targetId?: string; onTestProjectChange: (id: string) => void
  token: ReturnType<typeof useFigmaRestToken>; active: boolean
  onVerified: (projectId: string, selectionId: string, verified: boolean) => void
}) {
  const id = useId()
  const testProject = projects.find(project => project.id === targetId)
  const cache = useQueryClient()
  const field = useRef<HTMLInputElement>(null)
  const changeBusy = useRef(false)
  const [pending, setPending] = useState(false)
  const [message, setMessage] = useState<{ error: boolean; text: string }>()
  const state = token.isSuccess ? token.data : undefined

  /** Sends the token once from the password field, keeping it out of the React Query mutation cache. */
  async function change(method: 'PUT' | 'DELETE') {
    if (!state?.canEdit || changeBusy.current) return
    const value = method === 'PUT' ? field.current?.value.trim() : undefined
    if (method === 'PUT' && !value) return
    if (method === 'DELETE' && !window.confirm('Remove this PC’s Figma REST token from Prism?')) return
    changeBusy.current = true
    setPending(true)
    setMessage(undefined)
    if (field.current) field.current.value = ''
    try {
      const result = await restRequest<TokenStatus>(tokenPath, { method, ...(method === 'PUT'
        ? { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ token: value }) } : {}) })
      await cache.cancelQueries({ queryKey: tokenKey, exact: true })
      cache.setQueryData(tokenKey, result)
      setMessage({ error: false, text: method === 'PUT' ? 'Token saved on this PC. Read a project frame to verify access.' : 'Local token removed.' })
    } catch (error) {
      setMessage({ error: true, text: error instanceof Error ? error.message : 'Could not change the Figma REST token.' })
    } finally {
      changeBusy.current = false
      setPending(false)
    }
  }

  return <>
    {token.error ? <p className="notice error" role="alert">{token.error.message}</p> : null}
    {projectId ? <p><Link className="text-link" to="/settings/mcp?provider=figma">Manage token</Link></p> : <>
      <p>Use a Figma personal access token with <code>file_content:read</code> to verify a saved frame.</p>
      {state?.unreadable ? <p className="notice error" role="alert">The saved token could not be opened. Replace it or remove it.</p> : null}
      {state?.canEdit ? <form method="post" autoComplete="off" onSubmit={(event: FormEvent<HTMLFormElement>) => { event.preventDefault(); void change('PUT') }}>
        <div className="form-field">
          <label htmlFor={id}>Figma personal access token</label>
          <input id={id} ref={field} type="password" autoComplete="off" spellCheck={false} maxLength={512} required disabled={pending} />
          <small className="secondary">Stored using Windows current-user protection. The saved token is never shown again.</small>
        </div>
        <div className="button-row">
          <button type="submit" className="button button-primary" disabled={pending}>{state.configured ? 'Replace token' : 'Save token'}</button>
          {state.configured || state.unreadable ? <button type="button" className="button button-secondary" disabled={pending} onClick={() => void change('DELETE')}>Remove local token</button> : null}
        </div>
      </form> : state ? <p className="notice">Token setup requires Windows protected storage.</p> : null}
      {message ? <p className={message.error ? 'notice error' : 'notice'} role={message.error ? 'alert' : 'status'}>{message.text}</p> : null}
      <p><a className="text-link" href="https://developers.figma.com/docs/rest-api/personal-access-tokens/" target="_blank" rel="noreferrer">How to generate a Figma token</a></p>
    </>}
    <section className="form-divider" aria-labelledby={`${id}-test-title`}>
      <h3 id={`${id}-test-title`}>Test connection</h3>
      <p>This test uses the saved token to read a specific frame through the Figma REST API. Figma’s API rate limits apply.</p>
      {!projectId && projects.length > 1 ? <div className="form-field">
        <label htmlFor={`${id}-test-project`}>Test project</label>
        <select id={`${id}-test-project`} value={testProject?.id ?? ''} onChange={event => onTestProjectChange(event.target.value)}>
          {projects.map(project => <option key={project.id} value={project.id}>{project.name}</option>)}
        </select>
      </div> : null}
      {targetId ? <ProviderSourceLinks key={targetId} projectId={targetId} provider="Figma" active={active}
        testProjectName={projectId ? undefined : testProject?.name}
        linkHint="In Figma, select a frame and choose Copy link to selection."
        onRemoved={selectionId => onVerified(targetId, selectionId, false)}
        renderReadHint={(urls, status) => urls.some(hasFrame) ? null : <FigmaConnectBlocked reason={status === 'pending'
          ? 'Loading saved Figma links…' : status === 'error' ? 'Could not load the project’s Figma links.'
            : 'No frame link is saved. Use Copy link to selection in Figma, paste the link above, and select Save link.'} />}
        renderReadCheck={(selectionId, sourceUrl) => <FigmaRestRead key={state?.version} projectId={targetId} selectionId={selectionId}
          hasNode={hasFrame(sourceUrl)} configured={!!state?.configured && !pending}
          tokenReason={pending ? 'Wait for the token change to finish.' : token.isPending ? 'Checking token storage…'
            : token.isError || state?.unreadable ? 'The saved token is unavailable. Check token settings.' : 'Save a Figma personal access token first.'}
          onVerified={(sourceId, verified) => onVerified(targetId, sourceId, verified)} />} />
        : <FigmaConnectBlocked reason="Open or create a Prism project and save a Figma frame link to test access." />}
    </section>
  </>
}

/** Keeps Connect visible with a reason when no saved frame can be checked. */
function FigmaConnectBlocked({ reason }: { reason: string }) {
  const reasonId = useId()
  return <>
    <button className="button button-secondary" type="button" disabled aria-describedby={reasonId}>Connect</button>
    <p id={reasonId} className="notice" role="status">{reason}</p>
  </>
}

/** Shows a compact source status and keeps successful preview details in memory. */
function FigmaRestRead({ projectId, selectionId, configured, hasNode, tokenReason, onVerified }: {
  projectId: string; selectionId: string; configured: boolean; hasNode: boolean; tokenReason: string
  onVerified: (selectionId: string, verified: boolean) => void
}) {
  const detailsId = useId()
  const [expanded, setExpanded] = useState(false)
  const read = useMutation({ gcTime: 0, mutationFn: () => restRequest<Observation>(
    `/api/v1/projects/${projectId}/figma/rest/sources/${selectionId}/read`, { method: 'POST' }),
  })
  const result = configured && !read.isPending ? read.data : undefined
  const preview = result?.preview
  const retryUntil = result?.status === 'RateLimited' && result.retryAfterSeconds != null
    ? new Date(result.observedAt).getTime() + result.retryAfterSeconds * 1000 : null

  /** Prevents an early refresh after a rate limit without polling Figma or running a background retry. */
  function refresh() {
    if (!configured || !hasNode || read.isPending || (retryUntil !== null && Date.now() < retryUntil)) return
    setExpanded(false)
    onVerified(selectionId, false)
    read.mutate(undefined, {
      onSuccess: (observation) => onVerified(selectionId, observation.status === 'ReadSucceeded' && !!observation.preview),
      onError: () => onVerified(selectionId, false),
    })
  }

  return <>
    <div className="source-link-actions">
      {preview ? <>
        <span role="status"><Badge tone="good">Verified</Badge></span>
        <button className="button button-secondary" type="button" aria-expanded={expanded} aria-controls={detailsId}
          onClick={() => setExpanded(!expanded)}>Details</button>
        <button className="icon-button" type="button" title="Verify again" aria-label="Verify Figma frame again" onClick={refresh}><Icon name="refresh" /></button>
      </> : hasNode ? configured ? <button className="button button-secondary" type="button" aria-busy={read.isPending} disabled={read.isPending} onClick={refresh}>
        {read.isPending ? 'Connecting…' : 'Connect'}
      </button> : <FigmaConnectBlocked reason={tokenReason} /> : <span className="secondary">Frame link needed</span>}
    </div>
    {configured && read.error ? <p className="mcp-source-result notice error" role="alert">{read.error.message}</p> : null}
    {result && !preview ? <p className="mcp-source-result notice" role="status">{result.status === 'RateLimited' ? retryUntil !== null && Number.isFinite(retryUntil)
      ? `Figma rate-limited this REST read (429). Try again after ${new Date(retryUntil).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })} (local time).` : 'Figma rate-limited this REST read (429). Try again later.'
      : Object.hasOwn(readErrors, result.status) ? readErrors[result.status] : 'Figma REST is currently unavailable.'}</p> : null}
    {result && preview ? <div id={detailsId} className="mcp-source-result source-link-details" hidden={!expanded}>
      <strong>{preview.name}</strong>
      <p className="secondary">{preview.type} · Node {preview.nodeId}{preview.version ? ` · Version ${preview.version}` : ''}</p>
      <p className="secondary">{result.route} · Checked {new Date(result.observedAt).toLocaleString()}</p>
    </div> : null}
  </>
}
