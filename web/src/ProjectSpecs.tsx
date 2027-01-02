import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryKey, featureDeliveryPath, featureDeliveryRequest, type SpecsChecks } from './featureDeliveryApi'
import { Badge, BusyStatus, CreateDialog } from './WorkspaceUi'

type Rule = { title: string; behavior: string; kind: 'manual' | 'apiContains'; path?: string; contains?: string }
type Document = { goal: string; reason: string; rules: Rule[] }
type Revision = { revision: number; approvedAt: string; document: Document }
const key = (projectId: string, before?: number) => ['project', projectId, 'specs', before ?? null]
const path = (projectId: string) => `/api/v1/projects/${projectId}/specs`
export function useProjectSpecs(projectId: string, before?: number) {
  return useQuery({ queryKey: key(projectId, before), retry: false, queryFn: ({ signal }) =>
    featureDeliveryRequest<{ revisions: Revision[]; nextBefore?: number }>(path(projectId) + (before ? `?before=${before}` : ''), { signal }) })
}

export function ProjectSpecs({ projectId, canManage }: { projectId: string; canManage: boolean }) {
  const query = useProjectSpecs(projectId)
  const [before, setBefore] = useState<number>()
  const history = useQuery({ queryKey: key(projectId, before ?? 0), enabled: before !== undefined, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ revisions: Revision[]; nextBefore?: number }>(`${path(projectId)}?before=${before}`, { signal }) })
  const cache = useQueryClient()
  const [edit, setEdit] = useState<{ expectedRevision: number; document: Document }>()
  const current = query.data?.revisions[0]
  const visible = before === undefined ? query.data : history.data
  const save = useMutation({ mutationFn: (draft: NonNullable<typeof edit>) => featureDeliveryRequest<Revision>(path(projectId),
    { ...deliveryPost(draft), method: 'PUT' }), onSuccess: async () => {
    setEdit(undefined)
    setBefore(undefined)
    await cache.invalidateQueries({ queryKey: ['project', projectId, 'specs'] })
  } })

  function updateRule(index: number, patch: Partial<Rule>) {
    setEdit(draft => draft && { ...draft, document: { ...draft.document,
      rules: draft.document.rules.map((rule, i) => i === index ? { ...rule, ...patch } : rule) } })
  }

  return <section className="panel" id="project-specs" aria-label="Project Specs">
    <h2>Project Specs</h2><p>Record the product goal and the behaviors every feature must preserve.</p>
    {query.isPending ? <BusyStatus>Reading Project Specs…</BusyStatus> : null}
    {query.error ? <p role="alert">{query.error.message}</p> : null}
    {query.isSuccess && !current ? <p>No project-wide rules have been approved yet.</p> : null}
    {current ? <><Badge tone="good">Approved · revision {current.revision}</Badge><p className="record-text">{current.document.goal}</p>
      <ul>{current.document.rules.map(rule => <li key={rule.title}><strong>{rule.title}</strong> · {rule.kind === 'manual' ? 'Manual review' : 'API response check'}
        <p className="record-text">{rule.behavior}</p></li>)}</ul>
      <details><summary>Revision history</summary>
        {history.isFetching ? <BusyStatus>Reading earlier revisions…</BusyStatus> : null}
        {history.error ? <p role="alert">{history.error.message}</p> : null}
        {visible?.revisions.map(item => <details key={item.revision} className="form-divider"><summary>Revision {item.revision} · {new Date(item.approvedAt).toLocaleString()}</summary>
          <p>{item.document.reason}</p><p className="record-text">{item.document.goal}</p><ul>{item.document.rules.map(rule => <li key={rule.title}>{rule.title}: {rule.behavior}
            {rule.kind === 'apiContains' ? <> · <code>{rule.path}</code> contains <code>{rule.contains}</code></> : null}</li>)}</ul>
        </details>)}
        <div className="button-row">{before !== undefined ? <button type="button" className="button button-secondary" onClick={() => setBefore(undefined)}>Latest revisions</button> : null}
          {visible?.nextBefore ? <button type="button" className="button button-secondary" onClick={() => setBefore(visible.nextBefore)}>Older revisions</button> : null}</div>
      </details></> : null}
    {canManage && query.isSuccess ? <button type="button" className="button button-primary" onClick={() => {
      save.reset()
      setEdit({ expectedRevision: current?.revision ?? 0, document: { goal: current?.document.goal ?? '', reason: '', rules: current?.document.rules ?? [] } })
    }}>{current ? 'Edit Project Specs' : 'Create Project Specs'}</button> : null}
    {edit ? <CreateDialog title="Approve Project Specs" description="The approved revision applies to new plans and to publication and merge checks in Prism."
      submitLabel="Approve revision" pendingLabel="Saving revision…" pending={save.isPending} error={save.error} onDismiss={() => setEdit(undefined)}
      onSubmit={event => { event.preventDefault(); save.mutate(edit) }}>
      <fieldset disabled={save.isPending}>
        <div className="form-field"><label htmlFor="spec-goal">Product goal</label><textarea id="spec-goal" required maxLength={900} value={edit.document.goal}
          onChange={event => setEdit({ ...edit, document: { ...edit.document, goal: event.target.value } })} /></div>
        <div className="form-field"><label htmlFor="spec-reason">Reason for this revision</label><input id="spec-reason" required maxLength={300} value={edit.document.reason}
          onChange={event => setEdit({ ...edit, document: { ...edit.document, reason: event.target.value } })} /></div>
        {edit.document.rules.map((rule, index) => <fieldset key={index} className="form-divider"><legend>Protected behavior {index + 1}</legend>
          <label>Rule name <input required maxLength={90} value={rule.title} onChange={event => updateRule(index, { title: event.target.value })} /></label>
          <label>Behavior to preserve <textarea required maxLength={400} value={rule.behavior} onChange={event => updateRule(index, { behavior: event.target.value })} /></label>
          <label>Verification <select value={rule.kind} onChange={event => updateRule(index, event.target.value === 'apiContains'
            ? { kind: 'apiContains', path: '/api/', contains: '' } : { kind: 'manual', path: undefined, contains: undefined })}>
            <option value="manual">Manual · preview or design</option><option value="apiContains">Automatic · API response contains text</option></select></label>
          {rule.kind === 'apiContains' ? <><label>API path <input required maxLength={120} value={rule.path} onChange={event => updateRule(index, { path: event.target.value })} /></label>
            <label>Expected text <input required maxLength={180} value={rule.contains} onChange={event => updateRule(index, { contains: event.target.value })} /></label></> : null}
          <button type="button" className="button button-secondary" onClick={() => setEdit({ ...edit, document: { ...edit.document,
            rules: edit.document.rules.filter((_, i) => i !== index) } })}>Remove rule</button>
        </fieldset>)}
        <button type="button" className="button button-secondary" disabled={edit.document.rules.length >= 8} onClick={() => setEdit({ ...edit, document: { ...edit.document,
          rules: [...edit.document.rules, { title: '', behavior: '', kind: 'manual' }] } })}>Add protected behavior</button>
      </fieldset>
    </CreateDialog> : null}
  </section>
}

export function ProjectSpecsChecks({ projectId, featureId, current, checks, head, canManage, busy, onBusy }: {
  projectId: string; featureId: string; current: Revision; checks?: SpecsChecks; head: string; canManage: boolean; busy: boolean; onBusy: (busy: boolean) => void
}) {
  const cache = useQueryClient()
  const [confirmed, setConfirmed] = useState(false)
  const same = checks?.head === head && checks.revision === current.revision
  const manual = current.document.rules.filter(rule => rule.kind === 'manual')
  const verify = useMutation({ mutationFn: (confirmedManual: boolean) => featureDeliveryRequest<SpecsChecks>(`${featureDeliveryPath(projectId, featureId)}/specs-review`,
    deliveryPost({ head, expectedRevision: current.revision, confirmedManual })),
  onMutate: () => onBusy(true), onSettled: async () => {
    await cache.invalidateQueries({ queryKey: featureDeliveryKey(projectId, featureId), exact: true })
    setConfirmed(false)
    onBusy(false)
  } })
  return <section className="form-divider" aria-label="Project Specs checks">
    <h3>Project Specs checks · revision {current.revision}</h3>
    <p><Link to={`/projects/${projectId}/details#project-specs`}>View contract and history</Link> · tested commit <code>{head.slice(0, 12)}</code></p>
    {!same ? <p role="status">The current contract has not been checked on this commit.</p> : null}
    {same && checks.results.length > 0 ? <ul>{checks.results.map(result => <li key={result.title}>{result.title}: <Badge tone={result.status === 'Passed' ? 'good' : 'warning'}>{result.status}</Badge></li>)}</ul> : null}
    {manual.length > 0 ? <><p>{same && checks.manual ? 'Manual behavior confirmed.' : 'Verify these behaviors in the preview before confirming:'}</p>
      <ul>{manual.map(rule => <li key={rule.title}>{rule.title}: {rule.behavior}</li>)}</ul></> : null}
    {canManage ? <div className="button-row">
      {verify.isPending ? <BusyStatus>{verify.variables ? 'Recording manual review…' : 'Checking the tested commit…'}</BusyStatus> : null}
      {(!same || !checks.automaticPassed) ? <button type="button" className="button button-secondary" disabled={busy || verify.isPending}
        onClick={() => verify.mutate(false)}>Run Project Specs checks</button> : null}
      {same && checks.automaticPassed && manual.length > 0 && !checks.manual ? <>
        <label><input type="checkbox" checked={confirmed} onChange={event => setConfirmed(event.target.checked)} /> I verified the listed behaviors on this commit.</label>
        <button type="button" className="button button-primary" disabled={busy || verify.isPending || !confirmed} onClick={() => verify.mutate(true)}>Record manual review</button>
      </> : null}
    </div> : null}
    {verify.error ? <p role="alert">{verify.error.message}</p> : null}
  </section>
}
