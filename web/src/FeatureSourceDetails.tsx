// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. On-demand, read-only source details within Prism.
import { useMutation } from '@tanstack/react-query'
import { Link } from 'react-router'
import { Badge } from './WorkspaceUi'
import { featureDeliveryRequest } from './featureDeliveryApi'

type Design = { status: string; url: string; observedAt: string; layers?: string[]; png?: string; imageStatus?: string }
type Issue = { status: string; issue?: { number: number; title: string; state: string; description: string; truncated: boolean; observedAt: string } }
type Pull = { status: string; pull?: { number: number; title: string; state: string; head: string; base: string; observedAt: string } }
type Board = { status: string; url: string; observedAt: string; column?: string }

/** Reads frame metadata through the configured remote MCP connection when the operator requests it. */
export function FeatureDesign({ projectId, featureId }: { projectId: string; featureId: string }) {
  const read = useMutation({ gcTime: 0, mutationFn: () => featureDeliveryRequest<Design>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/design/read`, { method: 'POST' }) })
  const result = read.isSuccess ? read.data : undefined
  return <section className="panel" aria-label="Feature design">
    <div className="panel-heading"><div><h2>Design</h2><p>Read-only reference from Figma Remote MCP.</p></div><Badge tone="neutral">Figma frame</Badge></div>
    <button type="button" className="button button-secondary" disabled={read.isPending} onClick={() => read.mutate()}>{read.isPending ? 'Reading frame…' : result ? 'Refresh frame' : 'Read linked frame'}</button>
    {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
    {result ? <div className="form-divider">
      {result.png ? <img className="delivery-design-image" src={`data:image/png;base64,${result.png}`} alt="Linked Figma frame" /> : null}
      {result.layers?.length ? <><h3>Layer outline</h3><ul className="compact-list">{result.layers.map((layer, index) => <li key={index}>{layer}</li>)}</ul></>
        : <p role="status">{result.status === 'SignInRequired' ? 'Connect Figma Remote MCP to read this frame.' : `Frame details unavailable (${result.status}).`}</p>}
      <p className="secondary">Checked {new Date(result.observedAt).toLocaleString()}{!result.png ? ` · Image unavailable${result.imageStatus ? ` (${result.imageStatus})` : ''}` : ''}</p>
      <div className="button-row"><a href={result.url} target="_blank" rel="noreferrer">Open in Figma</a>
        {result.status === 'SignInRequired' ? <Link to={`/projects/${projectId}/connections?provider=figma`}>Connections</Link> : null}</div>
    </div> : null}
  </section>
}

/** Shows the live issue body without rendering external markup or storing it in the feature record. */
export function FeatureIssue({ projectId, featureId }: { projectId: string; featureId: string }) {
  const read = useMutation({ gcTime: 0, mutationFn: () => featureDeliveryRequest<Issue>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/issue/read`, { method: 'POST' }) })
  const issue = read.isSuccess ? read.data.issue : undefined
  return <div className="form-divider">
    <button type="button" className="button button-secondary" disabled={read.isPending} onClick={() => read.mutate()}>{read.isPending ? 'Reading issue…' : issue ? 'Refresh issue' : 'Read issue in Prism'}</button>
    {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
    {read.isSuccess && !issue ? <p role="status">Issue details unavailable ({read.data.status}).</p> : null}
    {issue ? <article className="delivery-artifact form-divider" aria-label="GitHub issue details">
      <strong>#{issue.number} · {issue.title}</strong><p><Badge tone="neutral">{issue.state}</Badge></p><p className="record-text">{issue.description || 'No issue description.'}</p>
      <p className="secondary">Observed {new Date(issue.observedAt).toLocaleString()}{issue.truncated ? ' · Description truncated' : ''}</p>
    </article> : null}
  </div>
}

/** Shows the current PR separately from the local SHA covered by Prism's evidence. */
export function FeaturePull({ projectId, featureId, testedHead }: { projectId: string; featureId: string; testedHead?: string }) {
  const read = useMutation({ gcTime: 0, mutationFn: () => featureDeliveryRequest<Pull>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/pull/read`, { method: 'POST' }) })
  const pull = read.isSuccess ? read.data.pull : undefined
  return <div className="form-divider">
    <button type="button" className="button button-secondary" disabled={read.isPending} onClick={() => read.mutate()}>{read.isPending ? 'Reading PR…' : pull ? 'Refresh PR' : 'Read PR in Prism'}</button>
    {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
    {read.isSuccess && !pull ? <p role="status">PR details unavailable ({read.data.status}).</p> : null}
    {pull ? <article className="delivery-artifact form-divider" aria-label="GitHub pull request details">
      <strong>#{pull.number} · {pull.title}</strong><p><Badge tone="neutral">{pull.state}</Badge></p>
      <p>Head: <code>{pull.head.slice(0, 12)}</code> · main: <code>{pull.base.slice(0, 12)}</code></p>
      {testedHead && pull.head !== testedHead ? <p role="status">The PR head changed. The checks shown here cover an earlier commit.</p> : null}
      <p className="secondary">Observed {new Date(pull.observedAt).toLocaleString()}</p>
    </article> : null}
  </div>
}

/** Refreshes the board membership separately from the issue's open/closed state. */
export function FeatureBoardStatus({ projectId, featureId, lastColumn }: { projectId: string; featureId: string; lastColumn?: string }) {
  const read = useMutation({ gcTime: 0, mutationFn: () => featureDeliveryRequest<Board>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/board/read`, { method: 'POST' }) })
  const board = read.isSuccess ? read.data : undefined
  const message = board?.status === 'ReadSucceeded' ? board.column ?? 'On board · no status'
    : board?.status === 'NotOnBoard' ? 'Issue not on the active board' : board ? `Board status not confirmed (${board.status})`
      : lastColumn ? `${lastColumn} · last recorded` : 'Not confirmed';
  return <>
    <p role="status">Board: {message}</p>
    <button className="button button-secondary" type="button" disabled={read.isPending} onClick={() => read.mutate()}>{read.isPending ? 'Reading board…' : 'Refresh board status'}</button>
    {read.error ? <p role="alert">{read.error.message}</p> : null}
    {board ? <><p className="secondary">Checked {new Date(board.observedAt).toLocaleString()}</p><a href={board.url} target="_blank" rel="noreferrer">Open board in GitHub</a></> : null}
  </>
}
