// Documentation V3/10-analiza-impactului.md — local read-only preview and explicit criterion links.
import { useState, type FormEvent } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { featureDeliveryRequest } from './featureDeliveryApi'

type Rule = { id: string; featureId: string; key: string; revision: number; statement: string }
type LinkState = { link: { criterionId: string; decisionFeatureId: string; decisionId: string; key: string; decisionRevision: number; criterionRevision: number; note: string };
  active?: Rule; needsRevalidation: boolean }
type Impact = { decision: Rule; current?: Rule; rows: { featureId: string; feature: string; criterionId: string; criterion: string;
  linkedDecisionRevision: number; linkedCriterionRevision: number; state: string; pullUrl?: string; head?: string; observedAt?: string;
  checkCoverage?: string; check?: string; checkRun?: number; checkResult?: string; manualPassed?: boolean; hasReviewHistory: boolean }[];
  possible: { featureId: string; title: string; excerpt: string; kind: string }[]; partial: boolean }
const statusLabels: Record<string, string> = { WouldNeedReview: 'Would need review if approved', NeedsRevalidation: 'Needs revalidation',
  RecordedEvidence: 'Evidence on the stored target', EvidenceNeeded: 'Evidence needed', Historical: 'Historical link' }
const prefix = (projectId: string) => ['project', projectId, 'decision-intelligence'] as const

export function DecisionImpact({ projectId, featureId, decisionId }: { projectId: string; featureId: string; decisionId: string }) {
  const [open, setOpen] = useState(false)
  const view = useQuery({ queryKey: [...prefix(projectId), 'impact', featureId, decisionId], enabled: open, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Impact>(`/api/v1/projects/${projectId}/features/${featureId}/decisions/${decisionId}/impact`, { signal }) })
  return <div>
    <button type="button" className="button button-secondary" aria-expanded={open} onClick={() => setOpen(value => !value)}>{open ? 'Hide impact' : 'Analyze impact'}</button>
    {open ? <section className="review-panel" aria-label="Decision impact">
      {view.isPending ? <p role="status">Reading linked criteria and evidence…</p> : view.isError ? <p role="alert">{view.error.message}{' '}
        <button type="button" className="button button-secondary" aria-busy={view.isFetching} disabled={view.isFetching} onClick={() => void view.refetch()}>Retry</button></p> : <>
        <p><strong>{view.data.decision.key} · v{view.data.decision.revision}</strong>{view.data.current ? ` · active v${view.data.current.revision}` : ''}. This reads local records; it does not update approvals or call providers.</p>
        {view.data.partial ? <p>Partial coverage: some records or suggestions are not shown.</p> : null}
        {view.data.rows.length ? <ul className="compact-list">{view.data.rows.map(row => <li key={`${row.featureId}:${row.criterionId}`}>
          <Link to={`/projects/${projectId}/features/${row.featureId}?tab=team-review`}>{row.feature}</Link> · <strong>{statusLabels[row.state] ?? row.state}</strong>
          <p>{row.criterion} · linked to decision v{row.linkedDecisionRevision} and criterion rev. {row.linkedCriterionRevision}.</p>
          {row.state !== 'Historical' ? <p>Last stored observation: {row.pullUrl ? <a href={row.pullUrl} target="_blank" rel="noreferrer">PR</a> : 'no matching PR'}
            {row.head ? ` · ${row.head.slice(0, 12)}` : ''}{row.observedAt ? ` · ${new Date(row.observedAt).toLocaleString()}` : ''}
            {row.check ? ` · ${row.check} (${row.checkResult}, run #${row.checkRun})` : row.checkCoverage ? ` · CI ${row.checkCoverage}` : ''}
            {row.manualPassed == null ? '' : ` · reviewer-reported ${row.manualPassed ? 'pass' : 'fail'}`}</p> : null}
          <p>{row.state === 'WouldNeedReview' || row.state === 'NeedsRevalidation' ? 'Review the decision link and check whether new evidence is needed.' :
            row.hasReviewHistory ? 'Earlier approvals remain in Team review history.' : 'No approval history is recorded here.'}</p>
        </li>)}</ul> : <p>No confirmed links in the records checked. Other impact may exist.</p>}
        {view.data.possible.length ? <><h4>Possible impact (not linked)</h4><ul className="compact-list">{view.data.possible.map(row => <li key={`${row.featureId}:${row.kind}`}>
          <Link to={`/projects/${projectId}/features/${row.featureId}?tab=team-review`}>{row.title}</Link> · {row.kind}<p>{row.excerpt}</p>
        </li>)}</ul></> : null}
      </>}
    </section> : null}
  </div>
}

export function DecisionLinks({ projectId, featureId, version, criteria, canEdit, disabled, onSave }: {
  projectId: string; featureId: string; version: number; criteria: { id?: string; revision?: number; text: string }[]
  canEdit: boolean; disabled: boolean; onSave: (body: object) => void
}) {
  const view = useQuery({ queryKey: [...prefix(projectId), 'links', featureId, version], retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ version: number; decisions: Rule[]; links: LinkState[]; partial: boolean }>(
      `/api/v1/projects/${projectId}/features/${featureId}/team-delivery/decision-links`, { signal }) })
  const save = (event: FormEvent<HTMLFormElement>, link?: LinkState) => {
    event.preventDefault()
    const values = new FormData(event.currentTarget)
    const criterion = criteria.find(item => item.id === (link?.link.criterionId ?? values.get('criterion')))
    if (!criterion?.id || !view.data || view.data.version !== version) return
    onSave({ criterionId: criterion.id, criterionRevision: criterion.revision, decisionId: link?.active?.id ?? values.get('decision'),
      expectedDecisionId: link?.link.decisionId ?? null, action: link ? values.get('action') : 'link', note: values.get('note') })
  }
  return <section className="form-divider" aria-label="Decision links">
    <h3>Decision links</h3>
    <p>Only confirmed links can mark evidence for revalidation when a rule changes.</p>
    {view.isPending ? <p role="status">Reading decision links…</p> : view.isError ? <p role="alert">{view.error.message}</p> : <>
      {view.data.partial ? <p>Only the first 80 approved rules are offered for linking.</p> : null}
      {view.data.links.length ? <ul className="compact-list">{view.data.links.map(item => <li key={`${item.link.criterionId}:${item.link.decisionId}`}>
        <Link to={`/projects/${projectId}/features/${item.link.decisionFeatureId}?tab=overview#decision-memory`}>{item.link.key} · v{item.link.decisionRevision}</Link>
        {' · '}{criteria.find(criterion => criterion.id === item.link.criterionId)?.text} · <strong>{item.needsRevalidation ? 'Needs revalidation' : 'Confirmed link'}</strong>
        {item.needsRevalidation ? <p>{item.active ? `Active v${item.active.revision}: ${item.active.statement}` : 'There is no accessible approved revision for this rule.'}</p> : null}
        {canEdit && item.needsRevalidation && item.active ? <form onSubmit={event => save(event, item)}>
          <label>Revalidation <select name="action" required defaultValue=""><option value="" disabled>Select</option>
            <option value="reverify">Require fresh evidence</option><option value="unchanged">Criterion meaning unchanged</option>
          </select></label>{' '}<label>Reason <input name="note" required maxLength={500} /></label>{' '}
          <button className="button button-secondary" disabled={disabled || view.data.version !== version}>Record revalidation</button>
        </form> : null}
      </li>)}</ul> : <p>No confirmed links recorded.</p>}
      {canEdit && view.data.decisions.length ? <form onSubmit={save}>
        <label>Criterion to link <select name="criterion" defaultValue="" required><option value="" disabled>Select</option>
          {criteria.map(item => <option value={item.id} key={item.id}>{item.text}</option>)}</select></label>{' '}
        <label>Approved decision <select name="decision" defaultValue="" required><option value="" disabled>Select</option>
          {view.data.decisions.map(item => <option value={item.id} key={item.id}>{item.key} · v{item.revision} · {item.statement.slice(0, 90)}</option>)}</select></label>{' '}
        <label>Link reason <input name="note" required maxLength={500} /></label>{' '}
        <button className="button button-secondary" disabled={disabled || view.data.version !== version}>Confirm decision link</button>
      </form> : null}
    </>}
  </section>
}
