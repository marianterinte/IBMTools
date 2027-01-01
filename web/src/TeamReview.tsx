// Documentation V3/03-review-si-dovezi.md — review from the registered feature, independent of the coding runner.
import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { deliveryPost, FeatureRequestError, featureDeliveryRequest } from './featureDeliveryApi'
import { PageIntro } from './WorkspaceUi'
import { useTeamMembers } from './teamApi'
import { TeamMemoryReview } from './TeamMemoryReview'
import { SemanticMemory } from './SemanticMemory'
import { DecisionLinks } from './DecisionImpact'
import { FeatureProposalEdit } from './FeatureProposalEdit'
import { type Feature } from './featureRegistry'
import { useWorkspaceSession } from './workspaceSessionContext'

type Criterion = { id?: string; revision?: number; text: string; mode: string; checkKey?: string }
type Check = { key: string; name: string; result: string; runId: number }
type Verdict = { criterionId: string; criterionText?: string; actor: string; revision: number; head?: string; passed: boolean; note: string; at: string }
type Approval = { revision: number; actor: string; head?: string; at: string; checkRuns?: number[] }
type Pull = { number: number; url: string; branch: string; base: string; head: string; state: string; observedAt: string; checkCoverage: string; checks: Check[];
  author?: { login: string }; mergedAt?: string; mergedBy?: { login: string } }
type View = { version: number; author?: string; repo?: string; canEdit: boolean; canReview: boolean; ready: boolean; observationCurrent: boolean;
  work: { criteria: Criterion[]; pull?: Pull; reviewer?: string; requested: boolean; verdicts: Verdict[]; priorPulls: Pull[]; reviews?: Approval[];
    relationships?: { evidenceKey: string; verdict: string; note: string; actor: string; at: string }[] | null };
  coverage: { criterionId: string; passed: boolean; check?: Check; verdict?: Verdict; decisionChanged?: boolean }[] }

export function TeamReviewQueue({ projectId, page }: { projectId: string; page: string }) {
  const query = useQuery({ queryKey: ['project', projectId, 'team-review-queue'], queryFn: ({ signal }) =>
    featureDeliveryRequest<{ id: string; name: string }[]>(`/api/v1/projects/${projectId}/team/review-queue`, { signal }) })
  return <><PageIntro eyebrow="Project / Features" title="My reviews" description="Features assigned to you for review." action={<Link to={page}>Back to features</Link>} />
    <section className="panel">{query.isPending ? <p role="status">Loading reviews…</p> : query.isError ? <p role="alert">{query.error.message}</p>
      : query.data.length ? <ul className="compact-list">{query.data.map(item => <li key={item.id}><Link to={`${page}/${item.id}?tab=team-review`}>{item.name}</Link></li>)}</ul>
      : <p>No reviews assigned to you.</p>}</section></>
}

/** Shows the people and provider facts behind a saved feature without requiring a trip to GitHub. */
export function TeamFeatureSummary({ projectId, featureId }: { projectId: string; featureId: string }) {
  const members = useTeamMembers(projectId)
  const query = useQuery({ queryKey: ['project', projectId, 'team-review', featureId], queryFn: ({ signal }) =>
    featureDeliveryRequest<View>(`/api/v1/projects/${projectId}/features/${featureId}/team-delivery`, { signal }) })
  if (!query.data?.author && !query.data?.work.pull) return null
  const { author, work } = query.data
  const memberName = (id: string) => members.data?.find(member => member.id === id)?.name ?? 'Member not listed'
  return <section className="panel" aria-label="Feature contributions">
    <h2>Feature contributions</h2>
    {author ? <p>Proposed by {memberName(author)}{work.reviewer ? ` · reviewer: ${memberName(work.reviewer)}` : ''}</p> : null}
    {work.pull ? <p><a href={work.pull.url} target="_blank" rel="noreferrer">PR #{work.pull.number}</a> · {work.pull.state}
      {work.pull.author ? ` · opened by ${work.pull.author.login}` : ''}{work.pull.mergedAt ? ` · merged ${new Date(work.pull.mergedAt).toLocaleString()}` : ''}
      {work.pull.mergedBy ? ` by ${work.pull.mergedBy.login}` : ''} · observed {new Date(work.pull.observedAt).toLocaleString()}.</p> : null}
    <Link to={`/projects/${projectId}/features/${featureId}?tab=team-review`}>View review and evidence</Link>
  </section>
}

export function TeamReview({ projectId, featureId, closed, canManage, localProposal }: {
  projectId: string; featureId: string; closed: boolean; canManage: boolean; localProposal?: Feature;
}) {
  const api = `/api/v1/projects/${projectId}/features/${featureId}/team-delivery`
  const key = ['project', projectId, 'team-review', featureId]
  const cache = useQueryClient()
  const [params] = useSearchParams()
  const callback = params.get('repositoryAuth')
  const actor = useWorkspaceSession()?.account.id
  const members = useTeamMembers(projectId)
  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => featureDeliveryRequest<View>(api, { signal }) })
  const command = useMutation({ mutationFn: ({ path, method, body }: { path: string; method?: string; body: object; refreshPull?: boolean }) =>
    featureDeliveryRequest<View>(`${api}/${path}`, { ...deliveryPost(body), method: method ?? 'POST' }),
    onSuccess: data => {
      cache.setQueryData(key, data)
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'team-review-queue'] })
      void cache.invalidateQueries({ queryKey: ['team-activity'] })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'decision-intelligence'] })
    },
  })
  const authorize = useMutation({ mutationFn: async () => {
    const { authorizationUrl } = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect',
      deliveryPost({ projectId, publicationFeature: featureId, createRepository: true, returnToTeamReview: true }))
    const target = new URL(authorizationUrl)
    if (target.origin !== 'https://github.com' || target.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    window.location.assign(target.href)
  } })
  const [edit, setEdit] = useState<{ version: number; criteria: Criterion[] }>()
  if (!query.data) return <section className="panel">{query.isError ? <p role="alert">{query.error.message}</p> : <p role="status">Loading team review…</p>}</section>
  const data = query.data
  const { work } = data
  const pull = work.pull
  const running = command.isPending || closed
  const lookup = (id?: string) => members.data?.find(member => member.id === id)?.name ?? 'Unknown member'
  const draft = edit?.version === data.version ? edit.criteria : work.criteria
  const update = (index: number, changes: Partial<Criterion>) => setEdit({ version: data.version,
    criteria: draft.map((criterion, i) => i === index ? { ...criterion, ...changes } : criterion) })
  const submit = (event: FormEvent<HTMLFormElement>, path: string, fields: (form: FormData) => object) => {
    event.preventDefault()
    command.mutate({ path, body: { version: data.version, ...fields(new FormData(event.currentTarget)) } })
  }
  return <section className="panel" aria-label="Team review">
    <h2>Team review</h2><p>Review the criteria and evidence for this feature. You can attach a pull request created in any IDE.</p>
    {callback ? <p role="status">{callback === 'connected' ? 'GitHub authorized. Retry the pull request operation.' : 'GitHub authorization did not complete.'}</p> : null}
    {closed ? <p className="notice">Reopen this feature before editing the review.</p> : null}
    <p><strong>{data.ready ? 'Evidence approved in Prism' : work.requested ? 'Review requested' : 'Preparing review'}</strong>
      {data.author ? ` · proposed by ${lookup(data.author)}` : ''}{work.reviewer ? ` · reviewer: ${lookup(work.reviewer)}` : ''}</p>
    {localProposal && data.canEdit && !closed ? <FeatureProposalEdit key={localProposal.version} projectId={projectId} feature={localProposal} /> : null}
    {pull ? <div className="form-divider"><a href={pull.url} target="_blank" rel="noreferrer">PR #{pull.number}</a> · {pull.state} · {pull.branch} · <code>{pull.head.slice(0, 12)}</code>
      <p>Observed {new Date(pull.observedAt).toLocaleString()} · CI: {pull.checkCoverage}{!data.observationCurrent ? ' · refresh before relying on these results' : ''}.</p>
       {data.canEdit || data.canReview ? <button type="button" className="button button-secondary" aria-busy={command.isPending && command.variables?.refreshPull === true} disabled={running}
         onClick={() => command.mutate({ path: 'pull', refreshPull: true, body: { version: data.version, number: pull.number } })}>Refresh PR and checks</button> : null}
    </div> : <p>No PR attached. Manual verification here is recorded as a local observation, without a Git commit.</p>}
    {data.canEdit && data.repo ? <form className="form-divider" onSubmit={event => submit(event, 'pull', form => ({ number: Number(form.get('number')) }))}>
      <label>Pull request number in {data.repo} <input type="number" name="number" min="1" max="2147483647" required defaultValue={pull?.number} /></label>{' '}
       <button className="button button-secondary" aria-busy={command.isPending && command.variables?.path === 'pull' && !command.variables.refreshPull} disabled={running}>Verify and attach PR</button>
    </form> : null}
    {data.canEdit || data.canReview ? <form className="form-divider" onSubmit={event => {
      event.preventDefault()
      command.mutate({ path: 'criteria', method: 'PUT', body: { version: data.version, items: draft } })
    }}>
      <h3>Acceptance criteria</h3>
      {draft.map((criterion, index) => <fieldset key={criterion.id ?? index} disabled={running} className="form-divider">
        <label>Criterion {index + 1} <input required readOnly={!data.canEdit} maxLength={300} value={criterion.text} onChange={event => update(index, { text: event.target.value })} /></label>{' '}
        <label>Evidence <select disabled={!data.canEdit} value={criterion.mode} onChange={event => update(index, { mode: event.target.value })}>
          <option value="manual">Manual</option><option value="automatic">Automatic</option><option value="both">Both</option>
        </select></label>{' '}
        {criterion.mode !== 'manual' ? <label>CI check <select value={criterion.checkKey ?? ''} onChange={event => update(index, { checkKey: event.target.value || undefined })}>
          <option value="">Select observed check</option>{pull?.checks.map(check => <option key={check.key} value={check.key}>{check.name}</option>)}
          {criterion.checkKey && !pull?.checks.some(check => check.key === criterion.checkKey) ? <option value={criterion.checkKey}>Previously mapped check</option> : null}
        </select></label> : null}{' '}
        {data.canEdit ? <button type="button" className="button button-secondary" onClick={() => setEdit({ version: data.version, criteria: draft.filter((_, i) => i !== index) })}>Remove</button> : null}
      </fieldset>)}
      <div className="button-row">{data.canEdit ? <button type="button" className="button button-secondary" disabled={running || draft.length >= 12}
        onClick={() => setEdit({ version: data.version, criteria: [...draft, { text: '', mode: 'manual' }] })}>Add criterion</button> : null}
        <button className="button button-primary" aria-busy={command.isPending && command.variables?.path === 'criteria'} disabled={running || edit?.version !== data.version}>Save criteria</button></div>
    </form> : null}
    <TeamMemoryReview projectId={projectId} featureId={featureId} version={data.version} relationships={work.relationships}
      canRecord={!running && (data.canEdit || data.canReview)} canManage={canManage}
      onReview={(evidenceKey, verdict, note) => command.mutate({ path: 'memory', body: { version: data.version, evidenceKey, verdict, note } })} />
    <SemanticMemory key={`${featureId}:${localProposal?.version ?? ''}:${work.criteria.map(item => `${item.id}:${item.revision}`).join(',')}`}
      projectId={projectId} featureId={featureId} canManage={canManage} disabled={running}
      onVerdict={data.canEdit || data.canReview ? (receipt, source, verdict, note) => command.mutate({ path: 'semantic-review',
        body: { version: data.version, receipt, source, verdict, note } }) : undefined} />
    {work.criteria.length ? <DecisionLinks projectId={projectId} featureId={featureId} version={data.version} criteria={work.criteria}
      canEdit={canManage || data.canReview} disabled={running} onSave={body => command.mutate({ path: 'decision-links', body: { version: data.version, ...body } })} /> : null}
    {data.canEdit && work.criteria.length ? <form className="form-divider" onSubmit={event => submit(event, 'request', form => ({ reviewer: form.get('reviewer') }))}>
      <label>Reviewer <select name="reviewer" key={work.reviewer} required defaultValue={work.reviewer ?? ''}><option value="">Select project member</option>
        {members.data?.filter(member => member.id !== data.author && member.id !== actor).map(member => <option key={member.id} value={member.id}>{member.name}</option>)}
       </select></label>{' '}<button className="button button-secondary" aria-busy={command.isPending && command.variables?.path === 'request'} disabled={running}>Request review</button>
    </form> : null}
    <div className="form-divider"><h3>Evidence on this target</h3>
      {!work.criteria.length ? <p>No criteria recorded for team review.</p> : <ul className="compact-list">{work.criteria.map(criterion => {
        const evidence = data.coverage.find(item => item.criterionId === criterion.id)
        return <li key={criterion.id}><strong>{criterion.text}</strong> · {evidence?.decisionChanged ? 'Decision changed: revalidate the linked rule' : evidence?.passed ? data.observationCurrent ? 'Evidence passes' : 'Passed on last observed head' : 'Evidence needed'}
          {evidence?.check ? <p>CI: {evidence.check.name} · {evidence.check.result} · check #{evidence.check.runId}</p>
            : criterion.mode !== 'manual' ? <p>No matching CI check.</p> : null}
          {evidence?.verdict ? <p>Manual (reviewer-reported): {evidence.verdict.passed ? 'Passed' : 'Failed'} · {lookup(evidence.verdict.actor)} · {evidence.verdict.note}</p> : null}
          {data.canReview && criterion.mode !== 'automatic' && !evidence?.decisionChanged ? <form key={`${criterion.revision}:${pull?.head ?? 'local'}`} onSubmit={event => submit(event, 'verdict', form => ({
            criterion: criterion.id, criterionRevision: criterion.revision, head: pull?.head, note: form.get('note'), passed: form.get('verdict') === 'pass',
          }))}>
            <label>Review note <input name="note" required maxLength={500} defaultValue={evidence?.verdict?.note} /></label>{' '}
            <label>Verdict <select name="verdict" defaultValue="" required><option value="" disabled>Select a verdict</option>
              <option value="pass">Passed</option><option value="fail">Failed</option></select></label>{' '}
             <button className="button button-secondary" aria-busy={command.isPending && command.variables?.path === 'verdict' && (command.variables.body as { criterion?: string }).criterion === criterion.id} disabled={running}>Record verification</button>
          </form> : null}
        </li>
      })}</ul>}
       {data.canReview ? <button type="button" className="button button-primary" aria-busy={command.isPending && command.variables?.path === 'approve'} disabled={running || data.ready || !work.criteria.length || data.coverage.some(item => !item.passed)}
        onClick={() => command.mutate({ path: 'approve', body: { version: data.version, head: pull?.head } })}>Approve evidence in Prism</button> : null}
    </div>
    {work.verdicts.length || work.priorPulls.length || work.reviews?.length ? <details className="form-divider"><summary>Recorded history</summary><ul className="compact-list">
      {work.reviews?.map((approval, index) => <li key={`approval:${index}`}><strong>Approval recorded</strong> · {lookup(approval.actor)} · {new Date(approval.at).toLocaleString()}
        {' · '}review rev. {approval.revision} · {approval.head?.slice(0, 12) ?? 'local'}{approval.checkRuns?.length ? ` · CI runs ${approval.checkRuns.join(', ')}` : ''}.</li>)}
      {work.priorPulls.map(item => <li key={`${item.url}:${item.head}:${item.base}`}><a href={item.url}>PR #{item.number}</a> · {item.state} · head {item.head.slice(0, 12)} · base {item.base.slice(0, 12)}
        {item.checks.length ? <ul>{item.checks.map(check => <li key={check.key}>{check.name} · {check.result} · check #{check.runId}</li>)}</ul> : null}</li>)}
      {work.verdicts.map((verdict, index) => <li key={index}>{new Date(verdict.at).toLocaleString()} · {lookup(verdict.actor)} · {verdict.criterionText ? `${verdict.criterionText} · ` : ''}revision {verdict.revision} · {verdict.head?.slice(0, 12) ?? 'local'} · {verdict.passed ? 'Passed' : 'Failed'} · {verdict.note}</li>)}
    </ul></details> : null}
    {command.error ? <p role="alert" className="notice error">{command.error.message}{' '}<button type="button" className="button button-secondary" onClick={() => { command.reset(); void query.refetch() }}>Reload review</button></p> : null}
    {canManage && command.error instanceof FeatureRequestError && command.error.code === 'RepositoryAuthorization' ?
       <button type="button" className="button button-primary" aria-busy={authorize.isPending} disabled={authorize.isPending} onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
    {authorize.error ? <p role="alert">{authorize.error.message} <Link to={`/projects/${projectId}/connections?provider=github&settings=1`}>GitHub connection</Link></p> : null}
  </section>
}
