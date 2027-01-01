// Documentation V3/02-project-brain.md — local evidence beside the draft, without a provider or AI call.
import { useEffect, useId, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { SemanticMemory } from './SemanticMemory'

type Match = { featureId: string; key: string; title: string; kind: string; source: string; revision: string; excerpt: string; proposedExcerpt: string;
  shared: string[]; status: string; pull?: { url: string; number: number; state: string; observedAt: string; mergedAt?: string;
    author?: { login: string }; mergedBy?: { login: string } } }

/** Checks the exact current draft after a pause; responses for earlier text are never displayed. */
export function ProjectBrain({ projectId, text, exclude }: { projectId: string; text: string; exclude?: string }) {
  const heading = useId()
  const input = text.trim().slice(0, 3200)
  const [settled, setSettled] = useState('')
  useEffect(() => {
    const timer = setTimeout(() => setSettled(input), 550)
    return () => clearTimeout(timer)
  }, [input])
  const result = useQuery({ queryKey: ['project', projectId, 'feature-memory', settled, exclude],
    enabled: input === settled && settled.length >= 8, retry: false, gcTime: 0,
    queryFn: ({ signal }) => featureDeliveryRequest<{ coverage: string; sources: number; matches: Match[] }>(
      `/api/v1/projects/${projectId}/feature-memory/check`, { ...deliveryPost({ text: settled, excludeFeatureId: exclude }), signal }) })
  if (input.length < 8) return null
  return <section className="form-divider" aria-labelledby={heading}>
    <h3 id={heading}>What already exists</h3>
    {input !== settled || result.isPending ? <p role="status">Checking project memory…</p>
      : result.isError ? <p role="status">Project memory is unavailable. You can still save this draft.{' '}
        <button type="button" className="button button-secondary" aria-busy={result.isFetching} disabled={result.isFetching} onClick={() => void result.refetch()}>Retry</button></p>
      : <><p className="secondary">{result.data.coverage === 'Empty' ? 'No feature records yet.' :
          `${result.data.coverage === 'Partial' ? 'Partial coverage · ' : ''}${result.data.sources} feature records checked locally.`}
        {result.data.coverage !== 'Empty' && !result.data.matches.length ? ' No match in the checked records.' : ''}</p>
        {result.data.matches.length ? <ul className="compact-list">{result.data.matches.map(match => <li key={`${match.featureId}:${match.kind}`}>
           <strong>{match.kind}</strong> · <Link to={`/projects/${projectId}/features/${match.featureId}`} target="_blank" rel="noreferrer">{match.title}</Link>
          {match.kind === 'Possible conflict' ? <p><strong>Proposed:</strong> {match.proposedExcerpt}</p> : null}
          {' · '}{match.status}<p>{match.excerpt}</p><small>{match.source} · rev. {match.revision}{match.shared.length ? ` · shared terms: ${match.shared.join(', ')}` : ''}</small>
          {match.pull ? <p><a href={match.pull.url} target="_blank" rel="noreferrer">PR #{match.pull.number}</a> · {match.pull.state} (recorded {new Date(match.pull.observedAt).toLocaleString()})
            {match.pull.author ? ` · opened by ${match.pull.author.login}` : ''}{match.pull.mergedAt ? ` · merged ${new Date(match.pull.mergedAt).toLocaleString()}` : ''}
            {match.pull.mergedBy ? ` by ${match.pull.mergedBy.login}` : ''}</p> : null}
        </li>)}</ul> : null}
        <small>Suggestions need human review. A record or historical merge does not establish behavior on the current branch.</small></>}
    {result.data?.coverage !== 'Empty' ? <SemanticMemory key={`${projectId}:${exclude ?? ''}:${input}`} projectId={projectId} text={input} exclude={exclude} /> : null}
  </section>
}
