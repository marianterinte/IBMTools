// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Read current provider state separately from saved delivery evidence.
import { useMutation, useQuery } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { Link } from 'react-router'
import { Badge } from './WorkspaceUi'
import { featureDeliveryRequest, useLiveGitHubArtifact, type useLivePull } from './featureDeliveryApi'
import { useTrackerGitHubAccess } from './projectTrackerApi'
import { PenpotLayoutPreview, PenpotPreviewControls, type PenpotLayout } from './PenpotLayoutPreview'
import { useWorkspaceSession } from './workspaceSessionContext'

type Design = { status: string; provider?: string; url: string; observedAt?: string; layers?: string[]; png?: string;
  retryAfterSeconds?: number; layout?: PenpotLayout; canRecreate?: boolean }
type Issue = { status: string; issue?: { number: number; title: string; state: string; description: string; truncated: boolean; observedAt: string } }
type Board = { status: string; url: string; observedAt: string; column?: string }

/** Reads frame metadata through the configured remote MCP connection when the operator requests it. */
export function FeatureDesign({ projectId, featureId, canManage }: { projectId: string; featureId: string; canManage: boolean }) {
  const account = useWorkspaceSession()
  const path = `/api/v1/projects/${projectId}/features/${featureId}/delivery/design`
  const reference = useQuery({ queryKey: ['project', projectId, 'design-link', featureId], retry: false, gcTime: 0,
    queryFn: ({ signal }) => featureDeliveryRequest<Design>(path, { signal }) })
  const [outline, setOutline] = useState<Design>()
  const [image, setImage] = useState<Design>()
  const [retryAt, setRetryAt] = useState<number>()
  useEffect(() => {
    if (!retryAt) return
    const timer = window.setTimeout(() => setRetryAt(undefined), Math.min(Math.max(0, retryAt - Date.now()), 2_147_000_000))
    return () => window.clearTimeout(timer)
  }, [retryAt])
  const read = useMutation({ gcTime: 0,
    mutationFn: (preview: boolean) => featureDeliveryRequest<Design>(`${path}/read${preview ? '?preview=true' : ''}`, { method: 'POST' }),
    onSuccess: (result, preview) => {
      if (['SignInRequired', 'AccessDenied', 'ReadRejected'].includes(result.status)) {
        setOutline(undefined)
        setImage(undefined)
      } else if (result.status === 'ReadSucceeded') {
        if (preview) setImage(result)
        else setOutline(result)
      }
      if (result.retryAfterSeconds) setRetryAt(Date.now() + result.retryAfterSeconds * 1000)
    },
    onError: () => { setOutline(undefined); setImage(undefined) },
  })
  const result = read.data
  if (reference.isPending) return <p className="panel" role="status">Loading design reference…</p>
  if (reference.isError) return <p className="notice" role="status">This design reference is unavailable.</p>
  if (reference.data?.status === 'LinkOnly' || reference.data?.status === 'FrameLinked') {
    const provider = reference.data.provider === 'PenpotLocal' ? 'Penpot' : 'Figma'
    return <section className="panel" aria-label="Feature design">
      <div className="panel-heading"><div><h2>Design</h2><p>Open the saved reference in {provider} to review or edit it.</p></div>
        <Badge tone="neutral">{provider} · {reference.data.status === 'FrameLinked' ? 'Confirmed frame' : 'Link only'}</Badge></div>
      {reference.data.layout ? <PenpotLayoutPreview layout={reference.data.layout} label="Saved Penpot design" /> : null}
      <div className="button-row">
        <a className="button button-secondary" href={reference.data.url} target="_blank" rel="noreferrer">
          {reference.data.status === 'FrameLinked' ? 'Open frame in Penpot' : `Open in ${provider}`}</a>
        {reference.data.layout ? <PenpotPreviewControls layout={reference.data.layout} title="Saved Penpot design" url={reference.data.url} /> : null}
        {reference.data.canRecreate && canManage && account?.account.canManageWorkstation ? <Link className="button button-secondary"
          to={`/projects/${projectId}/features/design?revise=${featureId}`}>Recreate design</Link> : null}
      </div>
    </section>
  }
  return <section className="panel" aria-label="Feature design">
    <div className="panel-heading"><div><h2>Design</h2><p>Read-only reference from Figma Remote MCP.</p></div><Badge tone="neutral">Figma frame</Badge></div>
    <div className="button-row">
      {reference.data ? <a href={reference.data.url} target="_blank" rel="noreferrer">Open in Figma</a> : null}
      <button type="button" className="button button-secondary" aria-busy={read.isPending && read.variables === false} disabled={!reference.data || read.isPending || !!retryAt} onClick={() => read.mutate(false)}>Read frame outline</button>
      <button type="button" className="button button-secondary" aria-busy={read.isPending && read.variables === true} disabled={!reference.data || read.isPending || !!retryAt} onClick={() => read.mutate(true)}>Load preview</button>
    </div>
    {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
    {read.isPending ? <p role="status">Reading Figma…</p> : null}
    {retryAt ? <p role="status">Figma is rate limiting reads. Try again after {new Date(retryAt).toLocaleString()}.</p> : null}
    {result && !retryAt && result.status !== 'ReadSucceeded' ? <p role="status">{result.status === 'SignInRequired' ? 'Connect Figma Remote MCP to read this frame.' : `Figma read unavailable (${result.status}).`}</p> : null}
    {result?.status === 'SignInRequired' ? <Link to={`/projects/${projectId}/connections?provider=figma`}>Connections</Link> : null}
    {reference.isSuccess && image?.png && image.url === reference.data.url ? <>
      <img className="delivery-design-image" src={`data:image/png;base64,${image.png}`} alt="Linked Figma frame" />
      {image.observedAt ? <p className="secondary">Preview read {new Date(image.observedAt).toLocaleString()}</p> : null}
    </> : null}
    {reference.isSuccess && outline?.layers?.length && outline.url === reference.data.url ? <>
      <h3>Layer outline</h3><ul className="compact-list">{outline.layers.map((layer, index) => <li key={index}>{layer}</li>)}</ul>
      {outline.observedAt ? <p className="secondary">Outline read {new Date(outline.observedAt).toLocaleString()}</p> : null}
    </> : null}
  </section>
}

/** Shows the live issue body without rendering external markup or storing it in the feature record. */
export function FeatureIssue({ projectId, featureId }: { projectId: string; featureId: string }) {
  const read = useLiveGitHubArtifact<Issue>(projectId, featureId, 'issue', true)
  const issue = read.isSuccess ? read.data.issue : undefined
  return <div className="form-divider">
    <button type="button" className="button button-secondary" aria-busy={read.isFetching} disabled={read.isFetching} onClick={() => void read.refetch()}>{read.isFetching ? 'Reading issue…' : 'Refresh issue'}</button>
    {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
    {read.isSuccess && !issue ? <p role="status">Issue details unavailable ({read.data.status}).</p> : null}
    {issue ? <article className="delivery-artifact form-divider" aria-label="GitHub issue details">
      <strong>#{issue.number} · {issue.title}</strong><p><Badge tone="neutral">{issue.state}</Badge></p><p className="record-text">{issue.description || 'No issue description.'}</p>
      <p className="secondary">Observed {new Date(issue.observedAt).toLocaleString()}{issue.truncated ? ' · Description truncated' : ''}</p>
    </article> : null}
  </div>
}

/** Shows the current PR separately from the local SHA covered by Prism's evidence. */
export function FeaturePull({ read, testedHead }: { read: ReturnType<typeof useLivePull>; testedHead?: string }) {
  const pull = read.isSuccess ? read.data.pull : undefined
  return <div className="form-divider">
    <button type="button" className="button button-secondary" aria-busy={read.isFetching} disabled={read.isFetching} onClick={() => void read.refetch()}>{read.isFetching ? 'Reading PR…' : 'Refresh PR'}</button>
    {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
    {read.isSuccess && !pull ? <p role="status">PR details unavailable ({read.data.status}).</p> : null}
    {pull ? <article className="delivery-artifact form-divider" aria-label="GitHub pull request details">
      <strong>#{pull.number} · {pull.title}</strong><p><Badge tone="neutral">{pull.draft && pull.state === 'open' ? 'Draft' : pull.state}</Badge></p>
      <p>Head: <code>{pull.head.slice(0, 12)}</code> · PR base: <code>{pull.base.slice(0, 12)}</code>
        {pull.currentMain && pull.currentMain !== pull.base ? <> · Current main: <code>{pull.currentMain.slice(0, 12)}</code></> : null}</p>
      {testedHead && pull.head !== testedHead ? <p role="status">The PR head changed. The checks shown here cover an earlier commit.</p> : null}
      <p className="secondary">Observed {new Date(pull.observedAt).toLocaleString()}</p>
    </article> : null}
  </div>
}

/** Refreshes the board membership separately from the issue's open/closed state. */
export function FeatureBoardStatus({ projectId, featureId, lastColumn }: { projectId: string; featureId: string; lastColumn?: string }) {
  const github = useTrackerGitHubAccess(projectId)
  const connected = github.isSuccess && github.data.connected
  const read = useLiveGitHubArtifact<Board>(projectId, featureId, 'board', connected, 90_000)
  const board = connected && read.isSuccess ? read.data : undefined
  const message = github.isPending ? 'Checking GitHub connection…' : !connected ? 'GitHub connection not verified'
    : board?.status === 'ReadSucceeded' ? board.column ?? 'On board · no status'
    : board?.status === 'NotOnBoard' ? 'Issue not on the active board' : board ? `Board status not confirmed (${board.status})`
      : lastColumn ? `${lastColumn} · last recorded in Prism` : 'Not confirmed';
  return <>
    <p role="status">Board: {message}</p>
    {connected ? <button className="button button-secondary" type="button" aria-busy={read.isFetching} disabled={read.isFetching} onClick={() => void read.refetch()}>{read.isFetching ? 'Reading board…' : 'Refresh board status'}</button>
      : !github.isPending ? <Link className="text-link" to={`/projects/${projectId}/connections?provider=github`}>GitHub connection</Link> : null}
    {connected && read.error ? <p role="alert">{read.error.message}</p> : null}
    {board ? <p className="secondary">Checked {new Date(board.observedAt).toLocaleString()}</p> : null}
  </>
}
