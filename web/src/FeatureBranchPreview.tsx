// ADR-41. Keep the running preview tied to a tested local or published revision.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Badge, BusyStatus, Icon, Spinner } from './WorkspaceUi'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'

type BranchStatus = { state: string; message: string; url?: string; revision?: string; featureId?: string;
  canStart?: boolean; canStop?: boolean; refreshFailed?: boolean }

/** Runs a single feature in the separate review pod, without touching the main preview or the PR. */
export function FeatureBranchPreview({ projectId, featureId, number, branch, head, canStart }: {
  projectId: string; featureId: string; number?: number; branch?: string; head: string; canStart: boolean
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
  if (data?.state === 'NotConfigured') return null
  const active = change.isPending || ['Starting', 'Stopping', 'Busy'].includes(data?.state ?? '')
  const ready = data?.state === 'Ready' && data.featureId === featureId && data.revision === head
    && data.url === 'http://127.0.0.1:5182/'
  return <section className="form-divider" aria-label="Branch preview">
    <h3>Branch preview <code>{head.slice(0, 12)}</code></h3>
    {branch ? <p className="secondary">Branch: <code>{branch}</code></p> : null}
    {number === undefined ? <p className="secondary">Review the tested local commit here before publishing. No pull request is required.</p> : null}
    {active || status.isPending ? <BusyStatus>{change.isPending
      ? change.variables === 'start' ? 'Requesting the tested branch preview in Podman…' : 'Stopping the branch preview…'
      : data?.message ?? 'Checking the branch preview…'}</BusyStatus>
      : <p role="status">{data?.state === 'Ready' && !ready ? 'A different commit is running. Start a preview for this tested commit.'
        : data?.message ?? (status.isError ? 'Branch preview status unavailable.' : '')}
        {ready ? <> <Badge tone={data.refreshFailed ? 'warning' : 'good'}>Tested commit running</Badge></> : null}</p>}
    <div className="button-row">
      {canStart && data?.canStart && !ready ? <button type="button" className="button button-secondary" disabled={active}
        onClick={() => change.mutate('start')}><Icon name="play" /> Run branch preview</button> : null}
      {ready && !active ? <a className="button button-primary" href={data.url} target="_blank" rel="noopener noreferrer">Open branch preview <Icon name="arrow" /></a> : null}
      {data?.canStop ? <button type="button" className="button button-secondary" disabled={active}
        onClick={() => change.mutate('stop')}>Stop branch preview</button> : null}
      {status.isError || data?.state === 'Unavailable' && !data.canStart ? <button type="button" className="button button-secondary"
        disabled={status.isFetching} onClick={() => void status.refetch()}>{status.isFetching ? <><Spinner small /> Checking preview…</> : 'Check preview status'}</button> : null}
    </div>
    {change.error ? <p className="notice error" role="alert">{change.error.message}</p> : null}
  </section>
}
