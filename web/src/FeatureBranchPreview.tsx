// ADR-41. Keep the running preview tied to a tested local or published revision.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Badge, BusyStatus, Icon, Spinner } from './WorkspaceUi'
import { deliveryPost, FeatureRequestError, featureDeliveryRequest } from './featureDeliveryApi'

type BranchStatus = { state: string; message: string; url?: string; revision?: string; featureId?: string;
  canStart?: boolean; canStop?: boolean; refreshFailed?: boolean }

/** Runs a single feature in the separate review pod, without touching the main preview or the PR. */
export function FeatureBranchPreview({ projectId, featureId, number, branch, head, canStart, onAuthorize }: {
  projectId: string; featureId: string; number?: number; branch?: string; head?: string; canStart: boolean; onAuthorize?: () => void
}) {
  const cache = useQueryClient()
  const key = ['project', projectId, 'branch-preview', featureId]
  const path = `/api/v1/projects/${projectId}/features/${featureId}/delivery/branch-preview`
  const status = useQuery({ queryKey: key, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<BranchStatus>(path, { signal }),
    refetchInterval: query => ['Starting', 'Stopping', 'Busy'].includes(query.state.data?.state ?? '') ? 1500 : 15_000 })
  const change = useMutation({
    mutationFn: (action: 'start' | 'stop') => featureDeliveryRequest<BranchStatus>(`${path}/${action}`,
      action === 'start' ? deliveryPost({ number, head }) : { method: 'POST' }),
    onMutate: () => cache.cancelQueries({ queryKey: key, exact: true }),
    onSuccess: result => { cache.setQueryData(key, result) },
    onError: () => { void cache.invalidateQueries({ queryKey: key, exact: true }) },
  })
  const data = status.isSuccess ? status.data : undefined
  const active = change.isPending || ['Starting', 'Stopping', 'Busy'].includes(data?.state ?? '')
  const url = data?.url && /^http:\/\/127\.0\.0\.1:\d{1,5}\/$/.test(data.url) ? data.url : undefined
  const matching = head && data?.state === 'Ready' && data.featureId === featureId && data.revision === head && url
  const ready = matching && !data.refreshFailed
  const authorizationRequired = change.error instanceof FeatureRequestError && change.error.code === 'RepositoryAuthorization'
  return <section className="delivery-next feature-preview-card" aria-label="Local feature preview">
    <span className="icon-tile"><Icon name="play" /></span>
    <div><h3>Local feature preview</h3>
    <p>{head ? <>Run the full app in Podman from <code title={branch}>{head.slice(0, 12)}</code>.</> : 'A new preview is available after the adjustment passes its checks.'}</p>
    {active || status.isPending ? <BusyStatus>{change.isPending
      ? change.variables === 'start' ? 'Requesting the tested branch preview in Podman…' : 'Stopping the branch preview…'
      : data?.message ?? 'Checking the branch preview…'}</BusyStatus>
      : <p role="status">{data?.state === 'Ready' && !matching ? 'The running preview is from an earlier commit.'
        : data?.message ?? (status.isError ? 'Branch preview status unavailable.' : '')}
        {ready ? <> <Badge tone="good">Tested commit running</Badge></> : null}</p>}
      {change.error ? <p className="notice error" role="alert">{change.error.message}</p> : null}
    </div>
    <div className="wizard-inline-actions">
      {head && data?.canStart && !ready ? <button type="button" className="button wizard-blue" aria-busy={change.isPending && change.variables === 'start'} disabled={active || !canStart}
        onClick={() => change.mutate('start')}><Icon name="play" /> Test local feature</button> : null}
      {ready && !active ? <a className="button wizard-blue" href={url} target="_blank" rel="noopener noreferrer">Open local preview <Icon name="arrow" /></a> : null}
      {authorizationRequired && onAuthorize ? <button type="button" className="button wizard-blue" onClick={onAuthorize}>Reconnect GitHub</button> : null}
      {data?.state === 'PodmanStopped' ? <a className="button wizard-blue" href={`/projects/${projectId}/preview`}>Open App preview</a> : null}
      {data?.canStop ? <button type="button" className="button wizard-blue" aria-busy={change.isPending && change.variables === 'stop'} disabled={active}
        onClick={() => change.mutate('stop')}>Stop preview</button> : null}
      {status.isError || data?.state === 'Unavailable' && !data.canStart ? <button type="button" className="button wizard-blue"
        aria-busy={status.isFetching} disabled={status.isFetching} onClick={() => void status.refetch()}>{status.isFetching ? <><Spinner small /> Checking preview…</> : 'Check preview status'}</button> : null}
    </div>
  </section>
}
