import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { deliveryPost, FeatureRequestError, featureDeliveryRequest } from './featureDeliveryApi'
import { authorizeSuggestionRepository } from './projectDeliverySetupApi'
import { Badge, BusyStatus, EmptyState, Icon, PageIntro } from './WorkspaceUi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { SuggestionBoard } from './SuggestionBoard'
import './FeatureSuggestions.css'

type Coverage = { repositoryStatus: string; branch?: string; commit?: string; registrySources: number; codeSources: number
  registryCount: number; codeCandidates: number; limits: string[]; freshness: string; checkedAt: string }
export type SuggestionSource = { id: number; kind: string; label: string; link: string; revision: string; text: string }
export type SuggestionMatch = { featureId: string; title: string; kind: string; source?: string; excerpt?: string }
export type SuggestionCard = { id: string; revision: number; dismissed: boolean; featureId?: string; match?: SuggestionMatch
  draft: { kind: string; area: string; title: string; description: string; criteria: string[]; why: string; sourceIds: number[]; questions: string[] } }
type Batch = { id: string; generatedAt: string; model: string; coverage: Coverage; sources: SuggestionSource[]; cards: SuggestionCard[]; rejected: number; filtered?: number }
type Attempt = { stage: string; message?: string; problem?: string }
type Status = { allowed: boolean; batch?: Batch; latest?: Attempt }
type Prepared = { contextId?: string; model: string; canAuthorizeRepository: boolean
  envelope: { projectName?: string; coverage: Coverage; facts: SuggestionSource[] } }

function coverageText(coverage: Coverage) {
  return coverage.codeSources > 0 ? `${coverage.codeSources} code excerpts · ${coverage.branch ?? 'Default branch'} @ ${coverage.commit?.slice(0, 12)}`
    : coverage.repositoryStatus === 'Excluded' ? 'Prism context only · Code not verified' : 'No code verified'
}

function CoverageSummary({ coverage }: { coverage: Coverage }) {
  return <>
    <p className="secondary">{coverageText(coverage)} · {coverage.registrySources} of {coverage.registryCount} feature records</p>
    {coverage.limits.length > 0 ? <p className="secondary">Partial coverage. A behavior not observed in these sources may still exist.</p> : null}
  </>
}

function accessMessage(status: string) {
  if (status === 'RepositoryAuthorization' || status === 'AccessRequired') return 'Prism could not read the private repository. Authorize access or use the registry only.'
  if (status === 'RepositoryRequired') return 'No supported GitHub repository is configured. You can use the Prism registry instead.'
  if (status === 'NoReadableFiles') return 'Prism found no readable source excerpts on this branch. You can use the registry instead.'
  return 'Prism could not verify the configured repository snapshot. Try again or use the registry only.'
}

export function FeatureSuggestions({ projectId, page, canManage }: { projectId: string; page: string; canManage: boolean }) {
  const api = `/api/v1/projects/${projectId}/feature-suggestions`
  const key = ['project', projectId, 'feature-suggestions']
  const cache = useQueryClient()
  const [params] = useSearchParams()
  const account = useWorkspaceSession()?.account
  const contextKey = ['suggestions-context', projectId, account?.id]
  const [lastPreparation, setLastPreparation] = useState<Prepared>()
  const status = useQuery({ queryKey: key, retry: false, queryFn: ({ signal }) => featureDeliveryRequest<Status>(api, { signal }),
    refetchInterval: query => ['Generating', 'Checking'].includes(query.state.data?.latest?.stage ?? '') ? 1600 : false })
  const context = useQuery({ queryKey: contextKey, enabled: canManage && status.data?.allowed === true,
    retry: false, gcTime: 0, queryFn: ({ signal }) => featureDeliveryRequest<{ context: Prepared | null }>(`${api}/context`, { signal }) })
  const prepare = useMutation({ mutationFn: (includeCode: boolean) => featureDeliveryRequest<Prepared>(`${api}/context`,
    deliveryPost({ includeCode, language: navigator.language })), onMutate: () => cache.cancelQueries({ queryKey: contextKey, exact: true }), onSuccess: prepared => {
    setLastPreparation(prepared)
    if (prepared.contextId) cache.setQueryData(contextKey, { context: prepared })
  } })
  const generate = useMutation({ mutationFn: ({ contextId, requestId }: { contextId: string; requestId: string }) =>
    featureDeliveryRequest<Attempt>(`${api}/generate`, deliveryPost({ contextId, requestId, allowIbm: true })),
  onSettled: () => cache.invalidateQueries({ queryKey: key, exact: true }) })
  const authorize = useMutation({ mutationFn: () => authorizeSuggestionRepository(projectId) })
  const savedContext = context.data?.context
  const unsuccessfulPreparation = lastPreparation && !lastPreparation.contextId ? lastPreparation : undefined
  const ready = savedContext ?? unsuccessfulPreparation
  const batch = status.data?.batch
  const attempt = status.data?.latest
  const running = generate.isPending || attempt?.stage === 'Generating' || attempt?.stage === 'Checking'
  const auth = params.get('repositoryAuth')
  const checking = context.isLoading || prepare.isPending
  const canPrepare = status.data?.allowed === true && !checking && !running && !authorize.isPending
  const needsRefresh = generate.error instanceof FeatureRequestError && ['ContextChanged', 'ContextExpired', 'SourceUnavailable'].includes(generate.error.code ?? '')

  function prepareContext(code: boolean) {
    generate.reset()
    authorize.reset()
    prepare.mutate(code)
  }

  const error = prepare.error ?? generate.error ?? authorize.error ?? context.error
  const registryOnly = ready?.envelope.coverage.repositoryStatus === 'Excluded'
  const contextId = ready?.contextId
  return <div className="feature-suggestions">
    <PageIntro eyebrow="Project / Features" title="Feature suggestions" description="Discover what to build next based on what’s already in your project."
      action={<Link className="button button-secondary" to={page}><Icon name="back" /> Back to Features</Link>} />
    {auth ? <p className="notice" role="status">{auth === 'connected' ? 'Repository access confirmed. Initialize or refresh the context to include code.' : 'Repository authorization did not complete.'}</p> : null}
    {canManage ? <section className="panel suggestion-context" aria-label="Project context">
      <div className="suggestion-context-top">
        <div className="suggestion-context-title"><span className="suggestion-context-icon"><Icon name="sparkles" /></span>
          <div><h2>Project context</h2><p className="secondary">Feature registry, approved rules and available code.</p></div>
        </div>
        <div className="button-row">
          {ready ? <button className="button button-secondary" type="button" disabled={!canPrepare}
            onClick={() => prepareContext(!registryOnly)}><Icon name="refresh" /> Refresh context</button> : null}
          {contextId ? <button className="button wizard-blue" type="button" disabled={!canPrepare || needsRefresh}
            onClick={() => generate.mutate({ contextId, requestId: crypto.randomUUID() })}>
            <Icon name="sparkles" /> Generate suggested features</button>
            : !ready ? <button className="button wizard-blue" type="button" disabled={!canPrepare}
              onClick={() => prepareContext(true)}>Initialize context</button> : null}
        </div>
      </div>
      {status.data?.allowed === false ? <p role="status">Project intelligence is disabled. Saved suggestions are still available.</p> : null}
      {checking ? <BusyStatus>Reading project context…</BusyStatus> : null}
      {running ? <BusyStatus>{attempt?.stage === 'Checking' ? 'Checking suggestions…' : 'Generating with IBM…'}</BusyStatus> : null}
      {error ? <p className="notice error" role="alert">{error.message}</p> : null}
      {savedContext && unsuccessfulPreparation ? <p className="notice" role="status">
        The previous context was kept. {accessMessage(unsuccessfulPreparation.envelope.coverage.repositoryStatus)}
      </p> : null}
      {!generate.error && !running && attempt?.stage === 'Failed' ? <p className="notice" role="status">{attempt.message}</p> : null}
      {ready?.contextId ? <div className="suggestion-context-details">
        <p><Badge tone={needsRefresh ? 'warning' : 'good'}>{needsRefresh ? 'Refresh needed' : 'Context ready'}</Badge>
          <span className="secondary">Updated {new Date(ready.envelope.coverage.checkedAt).toLocaleString()}</span></p>
        <CoverageSummary coverage={ready.envelope.coverage} />
        <p className="secondary">Generating sends this snapshot to IBM ({ready.model}) for one batch.</p>
        <details><summary>Data included in this request</summary>
          <p>{ready.envelope.projectName}</p>
          <ol>{ready.envelope.facts.map(source => <li key={source.id}><strong>{source.label}</strong> · {source.kind}
            <p className="record-text">{source.text}</p></li>)}</ol>
        </details>
      </div> : ready && !registryOnly ? <p role="status">{accessMessage(ready.envelope.coverage.repositoryStatus)}</p>
        : ready ? <p role="status">There is no usable project context yet. Add a brief or connect a repository.</p>
          : !checking && status.data?.allowed ? <p className="secondary">Initialize once to collect the project sources. Refresh whenever you want to check for updates.</p> : null}
      {ready ? <div className="suggestion-context-options button-row">
        {account?.canManageWorkstation && (unsuccessfulPreparation ?? ready).canAuthorizeRepository
          && (unsuccessfulPreparation ?? ready).envelope.coverage.repositoryStatus === 'RepositoryAuthorization' ?
          <button className="button button-secondary" type="button" disabled={authorize.isPending} onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
        {registryOnly ? <button className="text-link" type="button" disabled={!canPrepare} onClick={() => prepareContext(true)}>Include repository sample</button>
          : <button className="text-link" type="button" disabled={!canPrepare} onClick={() => prepareContext(false)}>Use registry only</button>}
      </div> : null}
    </section> : null}
    {status.isPending ? <BusyStatus>Loading feature suggestions…</BusyStatus> : null}
    {status.isError ? <p className="notice error" role="alert">{status.error.message} <button className="button button-secondary" type="button" onClick={() => void status.refetch()}>Try again</button></p> : null}
    {batch ? <section className="suggestion-results" aria-label="Saved suggestions">
      <div className="suggestion-results-heading"><div><h2>Saved suggestions</h2>
        <p className="secondary">{batch.cards.length} {batch.cards.length === 1 ? 'idea' : 'ideas'} in this batch · {new Date(batch.generatedAt).toLocaleString()} · {batch.model}</p></div>
        <details><summary>Batch sources</summary><CoverageSummary coverage={batch.coverage} />
          <p className="secondary">Last source check: {new Date(batch.coverage.checkedAt).toLocaleString()}</p>
          {batch.rejected > 0 ? <p className="secondary">{batch.rejected} model suggestions could not be validated.</p> : null}
          {Boolean(batch.filtered) ? <p className="secondary">{batch.filtered} suggestions matched existing work or another idea in the batch.</p> : null}
        </details>
      </div>
      {batch.coverage.freshness !== 'Observed' ? <p className="notice" role="status">{batch.coverage.freshness === 'Stale'
        ? 'Sources changed. Refresh context and generate current suggestions before saving affected cards.'
        : 'The current repository revision could not be confirmed.'}</p> : null}
      <SuggestionBoard key={batch.id} api={api} page={page} canManage={canManage} cards={batch.cards} sources={batch.sources}
        onChanged={() => cache.invalidateQueries({ queryKey: key, exact: true })}
        onSaved={() => cache.invalidateQueries({ queryKey: ['project', projectId] })} />
    </section> : status.isSuccess && !running ? <div className="suggestion-empty"><EmptyState title="No suggestions yet" icon="sparkles">
      {canManage ? ready?.contextId ? 'Generate your first batch to see ideas here.' : 'Initialize project context to get started.' : 'A project manager can generate the first batch.'}
    </EmptyState></div> : null}
  </div>
}
