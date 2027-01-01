// Documentation V3/02-project-brain.md — resolve candidates on the saved feature and exact evidence.
import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { featureDeliveryRequest } from './featureDeliveryApi'

type Relationship = { evidenceKey: string; verdict: string; note: string; actor: string; at: string; source?: string; sourceRevision?: string;
  sourceExcerpt?: string; proposedExcerpt?: string }
type Candidate = { featureId: string; title: string; kind: string; evidenceKey: string; source: string; revision: string; excerpt: string; proposedExcerpt: string }

export function TeamMemoryReview({ projectId, featureId, version, relationships, canRecord, canManage, onReview }: {
  projectId: string; featureId: string; version: number; relationships?: Relationship[] | null; canRecord: boolean; canManage: boolean;
  onReview: (evidenceKey: string, verdict: FormDataEntryValue | null, note: FormDataEntryValue | null) => void;
}) {
  const memory = useQuery({ queryKey: ['project', projectId, 'team-memory', featureId, version], retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ coverage: string; matches: Candidate[] }>(
      `/api/v1/projects/${projectId}/features/${featureId}/team-delivery/memory`, { signal }) })
  return <section className="form-divider" aria-label="Project memory review">
    <h3>Project memory</h3>
    {memory.isPending ? <p role="status">Checking related features…</p> : memory.isError ? <p role="alert">Could not read project memory.{' '}
      <button type="button" className="button button-secondary" aria-busy={memory.isFetching} disabled={memory.isFetching} onClick={() => void memory.refetch()}>Retry</button></p> : <>
      {memory.data.coverage === 'Partial' ? <p>Only part of the project memory was checked.</p> : null}
      {!memory.data.matches.length ? <p>No candidates in the checked records.</p> : <ul className="compact-list">{memory.data.matches.map(match => {
        const verdict = relationships?.findLast(item => item.evidenceKey === match.evidenceKey)
        const conflict = match.kind === 'Possible conflict'
        return <li key={match.evidenceKey}>
          <strong>{match.kind}</strong> · <Link to={`/projects/${projectId}/features/${match.featureId}`}>{match.title}</Link>
          {conflict ? <p><strong>Proposed:</strong> {match.proposedExcerpt}</p> : null}
          <p>{match.excerpt} <small>· {match.source}, rev. {match.revision}</small></p>
          {verdict ? <p>{verdict.verdict} · {verdict.note} · {new Date(verdict.at).toLocaleString()}</p> : null}
          {conflict && !canManage && verdict?.verdict !== 'resolved' && verdict?.verdict !== 'dismissed' ? <p>A manager needs to review this candidate.</p> : null}
          {canRecord && (!conflict || canManage) ? <form onSubmit={event => {
            event.preventDefault()
            const fields = new FormData(event.currentTarget)
            onReview(match.evidenceKey, fields.get('relationship'), fields.get('reason'))
          }}>
            <label>Relationship <select name="relationship" defaultValue="" required>
              <option value="" disabled>Select a verdict</option>
              {conflict ? <><option value="resolved">Resolved</option><option value="confirmed-conflict">Confirm conflict</option></>
                : <><option value="duplicate">Duplicate</option><option value="extends">Extends this feature</option><option value="related">Related</option></>}
              <option value="dismissed">Dismiss candidate</option></select></label>{' '}
            <label>Reason <input name="reason" maxLength={500} required /></label>{' '}
            <button className="button button-secondary">Record relationship</button>
          </form> : null}
        </li>
      })}</ul>}
      {relationships?.length ? <details><summary>Relationship history</summary><ul className="compact-list">
        {relationships.map((item, index) => <li key={`${item.evidenceKey}:${index}`}>
          <strong>{item.verdict}</strong> · {item.note} · {new Date(item.at).toLocaleString()}
          {item.proposedExcerpt ? <p>Proposed: {item.proposedExcerpt}</p> : null}
          {item.sourceExcerpt ? <p>Source: {item.sourceExcerpt} · {item.source}, rev. {item.sourceRevision}</p> : null}
        </li>)}
      </ul></details> : null}
    </>}
  </section>
}
