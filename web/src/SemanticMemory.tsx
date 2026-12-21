// Documentation V3/09-detectare-conflicte-semantice.md — preview exact text before invoking IBM.
import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'

type Source = { id: number; featureId: string; title: string; kind: string; revision: number; text: string; key?: string }
type Batch = { version: string; model: string; proposed: string; sources: Source[]; partial: boolean }
type Analysis = { receipt?: string; matches: { source: Source; kind: string; proposedQuote: string; sourceQuote: string; reason: string; test?: string }[]; partial: boolean }
const names: Record<string, string> = { conflict: 'Possible conflict', duplicate: 'Possible duplicate', extension: 'Possible extension', uncertain: 'Needs clarification' }

export function SemanticMemory({ projectId, featureId, text, exclude, canManage, onVerdict, disabled }: {
  projectId: string; featureId?: string; text?: string; exclude?: string; canManage?: boolean; disabled?: boolean
  onVerdict?: (receipt: string, source: number, verdict: FormDataEntryValue | null, note: FormDataEntryValue | null) => void
}) {
  const [preview, setPreview] = useState<{ batch: Batch; input: string }>()
  const [result, setResult] = useState<{ analysis: Analysis; input: string }>()
  const path = featureId ? `/api/v1/projects/${projectId}/features/${featureId}/team-delivery/semantic` : `/api/v1/projects/${projectId}/feature-memory/semantic`
  const input = text ?? ''
  const batch = preview?.input === input ? preview.batch : undefined
  const analysis = result?.input === input ? result.analysis : undefined
  const stage = useMutation({ mutationFn: (snapshot: string) => featureDeliveryRequest<Batch>(path, deliveryPost({ text: snapshot, excludeFeatureId: exclude })),
    onSuccess: (data, snapshot) => setPreview({ batch: data, input: snapshot }) })
  const run = useMutation({ mutationFn: (reviewed: { batch: Batch; input: string }) => featureDeliveryRequest<Analysis>(path,
    deliveryPost({ text: reviewed.input, excludeFeatureId: exclude, allowIbm: true, batch: reviewed.batch.version, expectedModel: reviewed.batch.model })),
    onSuccess: (data, reviewed) => setResult({ analysis: data, input: reviewed.input }) })
  const pending = stage.isPending || run.isPending
  return <div className="form-divider" aria-label="Semantic project memory">
    <button type="button" className="button button-secondary" disabled={pending || disabled} onClick={() => {
      setPreview(undefined); setResult(undefined); run.reset(); stage.mutate(input)
    }}>{stage.isPending ? 'Preparing excerpts…' : 'Analyze conflicts with AI'}</button>
    {stage.error || run.error ? <p role="alert">{(stage.error ?? run.error)?.message}</p> : null}
    {batch ? <div className="review-panel">
      <p>Review the exact text to send to <strong>{batch.model}</strong>. No provider reads or writes are part of this analysis.</p>
      <details><summary>Proposed text</summary><p className="record-text">{batch.proposed}</p></details>
      {batch.sources.length ? <ul className="compact-list">{batch.sources.map(source => <li key={source.id}>
        <details><summary>{source.kind} · {source.key ?? source.title} · revision {source.revision}</summary><p className="record-text">{source.text}</p></details>
      </li>)}</ul> : <p>No eligible sources in this project.</p>}
      {batch.partial ? <p>Partial coverage: only the excerpts shown are checked.</p> : null}
      {batch.sources.length && !analysis ? <button type="button" className="button button-primary" disabled={pending || disabled}
        onClick={() => run.mutate({ batch, input })}>{run.isPending ? 'Comparing reviewed excerpts…' : 'Send these excerpts to IBM'}</button> : null}
    </div> : null}
    {analysis ? <div aria-label="Semantic candidates">
      {analysis.matches.length ? <p>AI suggestions, not approved rules or test results.</p> : <p>No match in the checked excerpts. This does not rule out other conflicts.</p>}
      {analysis.matches.length ? <ul className="compact-list">{analysis.matches.map(match => <li key={match.source.id}>
        <strong>{names[match.kind]}</strong> · <Link to={`/projects/${projectId}/features/${match.source.featureId}${match.source.kind === 'Decision' ? '?tab=overview#decision-memory' : ''}`}
          target="_blank" rel="noreferrer">{match.source.key ?? match.source.title}</Link>
        <p>Proposed: <q>{match.proposedQuote}</q></p><p>{match.source.kind} · rev. {match.source.revision}: <q>{match.sourceQuote}</q></p>
        <p>{match.reason}</p>{match.test ? <p><strong>Suggested test (not run):</strong> {match.test}</p> : null}
        {onVerdict && analysis.receipt ? <form onSubmit={event => {
          event.preventDefault()
          const values = new FormData(event.currentTarget)
          onVerdict(analysis.receipt!, match.source.id, values.get('verdict'), values.get('note'))
        }}>
          <label>Semantic verdict <select name="verdict" defaultValue="" required><option value="" disabled>Select</option>
            {match.kind !== 'uncertain' && (match.kind !== 'conflict' || canManage) ? <option value="confirmed">Confirm relationship</option> : null}
            <option value="dismissed">Dismiss</option><option value="clarify">Needs clarification</option>
          </select></label>{' '}<label>Reason <input name="note" required maxLength={500} /></label>{' '}
          <button className="button button-secondary" disabled={disabled}>Record semantic verdict</button>
        </form> : null}
      </li>)}</ul> : null}
    </div> : null}
  </div>
}
