// Documentation V3/09-detectare-conflicte-semantice.md — preview exact text before invoking IBM.
import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { ToggleSwitch } from './ToggleSwitch'

type Source = { id: number; featureId: string; title: string; kind: string; revision: number; text: string; key?: string }
type Batch = { version: string; model: string; proposed: string; sources: Source[]; partial: boolean }
type Analysis = { receipt?: string; matches: { source: Source; kind: string; proposedQuote: string; sourceQuote: string; reason: string; test?: string }[]; partial: boolean }
type SemanticSettings = { enabled: boolean; allowed: boolean }
const names: Record<string, string> = { conflict: 'Possible conflict', duplicate: 'Possible duplicate', extension: 'Possible extension', uncertain: 'Needs clarification' }

function useSemanticSettings(projectId: string) {
  const path = `/api/v1/projects/${projectId}/feature-memory/settings`
  const key = ['project', projectId, 'semantic-settings']
  return { path, key, query: useQuery({ queryKey: key, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<SemanticSettings>(path, { signal }) }) }
}

export function SemanticProjectSettings({ projectId, canManage }: { projectId: string; canManage: boolean }) {
  const { path, key, query } = useSemanticSettings(projectId)
  const cache = useQueryClient()
  const update = useMutation({ mutationFn: (enabled: boolean) => featureDeliveryRequest<SemanticSettings>(path,
    { ...deliveryPost({ enabled, expected: query.data?.enabled }), method: 'PUT' }),
    onSuccess: result => cache.setQueryData(key, result), onError: () => void query.refetch() })
  return <section className="panel" aria-label="Project intelligence">
    <h2>Project intelligence</h2>
    {query.data ? <ToggleSwitch checked={query.data.enabled && query.data.allowed}
      disabled={!canManage || !query.data.allowed || update.isPending || query.isFetching}
      onChange={enabled => update.mutate(enabled)}>Semantic conflict analysis</ToggleSwitch> : null}
    <p className="secondary">{query.data?.allowed === false ? 'Workstation policy disables this option.' : 'Compare project rules with AI. Sending excerpts to IBM always requires confirmation.'}</p>
    {query.isPending ? <p role="status">Loading project policy…</p> : null}
    {query.error || update.error ? <p role="alert">{(update.error ?? query.error)?.message}</p> : null}
  </section>
}

export function SemanticMemory({ projectId, featureId, text, exclude, canManage, onVerdict, disabled }: {
  projectId: string; featureId?: string; text?: string; exclude?: string; canManage?: boolean; disabled?: boolean
  onVerdict?: (receipt: string, source: number, verdict: FormDataEntryValue | null, note: FormDataEntryValue | null) => void
}) {
  const [preview, setPreview] = useState<{ batch: Batch; input: string }>()
  const [result, setResult] = useState<{ analysis: Analysis; input: string }>()
  const path = featureId ? `/api/v1/projects/${projectId}/features/${featureId}/team-delivery/semantic` : `/api/v1/projects/${projectId}/feature-memory/semantic`
  const input = text ?? ''
  const settings = useSemanticSettings(projectId).query
  const off = settings.data && (!settings.data.enabled || !settings.data.allowed)
  const batch = !off && preview?.input === input ? preview.batch : undefined
  const analysis = !off && result?.input === input ? result.analysis : undefined
  const stage = useMutation({ mutationFn: (snapshot: string) => featureDeliveryRequest<Batch>(path, deliveryPost({ text: snapshot, excludeFeatureId: exclude })),
    onSuccess: (data, snapshot) => setPreview({ batch: data, input: snapshot }) })
  const run = useMutation({ mutationFn: (reviewed: { batch: Batch; input: string }) => featureDeliveryRequest<Analysis>(path,
    deliveryPost({ text: reviewed.input, excludeFeatureId: exclude, allowIbm: true, batch: reviewed.batch.version, expectedModel: reviewed.batch.model })),
    onSuccess: (data, reviewed) => setResult({ analysis: data, input: reviewed.input }) })
  const pending = stage.isPending || run.isPending
  return <div className="form-divider" aria-label="Semantic project memory">
    {off ? <p className="secondary">Semantic analysis is off. Local discovery remains available. <Link to={`/projects/${projectId}/details`}>Project settings</Link></p> : <div className="wizard-inline-actions"><button type="button" className="button wizard-blue" aria-busy={stage.isPending} disabled={pending || disabled} onClick={() => {
      setPreview(undefined); setResult(undefined); run.reset(); stage.mutate(input)
    }}>{stage.isPending ? 'Preparing excerpts…' : 'Analyze conflicts with AI'}</button>
      <small>Preview relevant excerpts first. IBM compares them only after you confirm.</small></div>}
    {!off && (stage.error || run.error) ? <p role="alert">{(stage.error ?? run.error)?.message}</p> : null}
    {batch ? <div className="review-panel">
       {batch.sources.length ? <p>Review what will be sent to <strong>{batch.model}</strong>: your request and {batch.sources.length} relevant {batch.sources.length === 1 ? 'excerpt' : 'excerpts'}. IBM suggests duplicates, extensions or conflicting rules. This does not save or change any feature.</p> : null}
      <details><summary>Proposed text</summary><p className="record-text">{batch.proposed}</p></details>
      {batch.sources.length ? <ul className="compact-list">{batch.sources.map(source => <li key={source.id}>
         <details><summary>{source.kind} · {source.title} · revision {source.revision}</summary><p className="record-text">{source.text}</p></details>
       </li>)}</ul> : <p>No relevant excerpts found. Nothing was sent to IBM.</p>}
      {batch.partial ? <p>Partial coverage: only the excerpts shown are checked.</p> : null}
      {batch.sources.length && !analysis ? <div className="wizard-inline-actions"><button type="button" className="button wizard-blue" aria-busy={run.isPending} disabled={pending || disabled}
        onClick={() => run.mutate({ batch, input })}>{run.isPending ? 'Comparing reviewed excerpts…' : 'Send these excerpts to IBM'}</button></div> : null}
    </div> : null}
    {analysis ? <div aria-label="Semantic candidates">
      {analysis.matches.length ? <p>AI suggestions, not approved rules or test results.</p> : <p>No match in the checked excerpts. This does not rule out other conflicts.</p>}
      {analysis.matches.length ? <ul className="compact-list">{analysis.matches.map(match => <li key={match.source.id}>
        <strong>{names[match.kind]}</strong> · <Link to={`/projects/${projectId}/features/${match.source.featureId}${match.source.kind === 'Decision' ? '?tab=overview#decision-memory' : ''}`}
           target="_blank" rel="noreferrer">{match.source.title}</Link>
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
