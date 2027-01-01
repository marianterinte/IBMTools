// Spec: 03_UI_UX_SPEC, 12_SECURITY_AND_OPERATIONS, ADR-33. Review a saved brief before sharing it with GitHub.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { deliveryPost, featureDeliveryKey, featureDeliveryRequest, type Delivery } from './featureDeliveryApi'
import { Badge, CreateDialog } from './WorkspaceUi'

type Approval = {
  repository: string; board: string; trackerVersion: string; projectVersion: number; briefVersion: string; expiresAt: string
  title: string; body: string; column: string; operation: 'CreateAndLink' | 'VerifyAndLink' | 'ReconcileAndLink'; issueUrl?: string
}
type Review = { reason?: string; approval?: Approval; blocker?: 'RepositorySettings' | 'TrackerSettings' | 'RepositoryAuthorization' | 'BoardAuthorization' | 'GitCredential' }

/** Shows local and remote outcomes independently and makes every publication attempt explicit. */
export function FeatureBriefPublication({ projectId, featureId, delivery, openReview = false }: { projectId: string; featureId: string; delivery?: Delivery | null; openReview?: boolean }) {
  const [params, setParams] = useSearchParams()
  const callback = params.get('publicationAuth')
  const [open, setOpen] = useState((openReview || Boolean(callback)) && !delivery?.publication?.boardUrl)
  const [onlyClose, setOnlyClose] = useState(false)
  const path = `/api/v1/projects/${projectId}/features/${featureId}/brief-publication`
  const cache = useQueryClient()
  const deliveryKey = featureDeliveryKey(projectId, featureId)
  const review = useQuery({ queryKey: ['project', projectId, 'brief-publication', featureId], enabled: open && !onlyClose,
    gcTime: 0, retry: false, refetchOnWindowFocus: false, refetchOnReconnect: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Review>(path, { signal }) })
  const approval = review.isSuccess && !review.isFetching && !onlyClose ? review.data.approval : undefined
  const authorize = useMutation({ mutationFn: async (blocker: Review['blocker']) => {
    const { authorizationUrl } = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect', deliveryPost({ projectId,
      publicationFeature: featureId, createRepository: blocker === 'RepositoryAuthorization', writeProjects: blocker === 'BoardAuthorization' }))
    const target = new URL(authorizationUrl)
    if (target.origin !== 'https://github.com' || target.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    window.location.assign(target.href)
  } })
  const close = () => {
    setOpen(false)
    if (callback) setParams(previous => { const next = new URLSearchParams(previous); next.delete('publicationAuth'); return next }, { replace: true })
  }
  const publish = useMutation({
    mutationFn: (value: Approval) => featureDeliveryRequest<Delivery>(path, deliveryPost({ approved: true, review: value })),
    onSuccess: async result => {
      await cache.cancelQueries({ queryKey: deliveryKey, exact: true })
      cache.setQueryData(deliveryKey, result)
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'delivery-source', featureId, 'board'] })
      close()
    },
    onError: () => {
      setOnlyClose(true)
      void cache.invalidateQueries({ queryKey: deliveryKey, exact: true })
    },
  })
  const published = Boolean(delivery?.publication?.boardUrl)
  const pending = delivery?.state === 'BriefPending' || delivery?.publication?.status === 'BoardUnconfirmed'
  const issue = delivery?.publication?.issueUrl
  return <div className="form-divider">
    <div className="panel-heading"><div><h3>GitHub board</h3><p>Share this feature as an issue on the active board.</p></div>
      <Badge tone={published ? 'good' : pending ? 'warning' : 'neutral'}>{published ? 'Added to board' : pending ? 'Not fully confirmed' : 'Board link not confirmed'}</Badge></div>
    {delivery?.publication?.message && (published || pending) ? <p role="status">{delivery.publication.message}</p> : null}
    {issue || delivery?.publication?.boardUrl ? <div className="button-row">
      {issue ? <a className="text-link" href={issue} target="_blank" rel="noreferrer">Open issue in GitHub</a> : null}
      {delivery?.publication?.boardUrl ? <a className="text-link" href={delivery.publication.boardUrl} target="_blank" rel="noreferrer">Open GitHub board</a> : null}
    </div> : null}
    {!published ? <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => {
      publish.reset()
      setOnlyClose(false)
      setOpen(true)
      void review.refetch()
    }}>{pending && !delivery?.publication?.issueUrl ? 'Review GitHub status' : !delivery?.publication?.issueUrl ? 'Review GitHub publication' : 'Add existing issue to board'}</button> : null}
    {open ? <CreateDialog title="Review GitHub publication" description="Confirm the repository, issue content and board operation. This will not create a branch, open a pull request or start implementation. The attached design link stays in Prism."
      onDismiss={close} onSubmit={event => { event.preventDefault(); if (approval && !publish.isPending) publish.mutate(approval) }}
       submitLabel={!approval || approval.operation === 'CreateAndLink' ? 'Publish to GitHub' : approval.operation === 'VerifyAndLink' ? 'Add issue to board' : 'Confirm reconciliation'} submitDisabled={!approval}
      pendingLabel="Checking GitHub…" pending={publish.isPending} error={publish.error ?? review.error ?? authorize.error} cancelLabel="Close">
      {review.isFetching ? <p role="status">Checking publication settings…</p> : null}
      {onlyClose ? <p role="status">The brief is still in Prism. Close and review the latest GitHub state before continuing.</p> : null}
      {!review.isFetching && !onlyClose && review.data?.reason ? <>
        <p className="notice" role="status">{review.data.reason}</p>
        {callback && callback !== 'connected' ? <p role="status">GitHub authorization did not complete. You can try again here.</p> : null}
        <div className="button-row">{review.data.blocker === 'RepositoryAuthorization' || review.data.blocker === 'BoardAuthorization' ? <>
          <button className="button button-primary" type="button" aria-busy={authorize.isPending} disabled={authorize.isPending} onClick={() => authorize.mutate(review.data.blocker)}>
            {review.data.blocker === 'RepositoryAuthorization' ? 'Authorize GitHub repository access' : 'Authorize GitHub Projects writing'}</button>
          <Link to={`/projects/${projectId}/connections?provider=github&settings=1`}>GitHub connection</Link></>
          : review.data.blocker === 'RepositorySettings' ? <Link to={`/projects/${projectId}/delivery`}>Delivery settings</Link>
            : review.data.blocker === 'TrackerSettings' ? <Link to={`/projects/${projectId}/features?view=tracker`}>Tracker settings</Link> : null}</div>
      </> : null}
      {approval ? <>
        <dl className="record-fields"><div><dt>Issue repository</dt><dd>{approval.repository}</dd></div>
          <div><dt>GitHub Projects board</dt><dd><a href={approval.board} target="_blank" rel="noreferrer">{approval.board}</a></dd></div>
           <div><dt>Board status</dt><dd>Use {approval.column} when available and unset; preserve existing status.</dd></div>
          <div><dt>Review valid until</dt><dd>{new Date(approval.expiresAt).toLocaleTimeString()}</dd></div>
          <div><dt>Operation</dt><dd>{approval.operation === 'CreateAndLink' ? 'Create or verify issue, then add it to the board' : 'Verify existing issue and add it to the board; no new issue'}</dd></div>
          {approval.issueUrl ? <div><dt>Existing issue</dt><dd><a href={approval.issueUrl} target="_blank" rel="noreferrer">{approval.issueUrl}</a></dd></div> : null}
        </dl>
       {approval.operation === 'CreateAndLink' ? <><h3>{approval.title}</h3><pre className="record-text brief-issue-preview">{approval.body}</pre></> : null}
      </> : null}
    </CreateDialog> : null}
  </div>
}
