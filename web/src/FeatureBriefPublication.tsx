// Spec: 03_UI_UX_SPEC, 12_SECURITY_AND_OPERATIONS, ADR-33. Review a saved brief before sharing it with GitHub.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryKey, featureDeliveryRequest, type Delivery } from './featureDeliveryApi'
import { Badge, CreateDialog } from './WorkspaceUi'

type Approval = {
  repository: string; board: string; trackerVersion: string; projectVersion: number; briefVersion: string; expiresAt: string
  title: string; body: string; column: string; operation: 'CreateAndLink' | 'VerifyAndLink' | 'ReconcileAndLink'; issueUrl?: string
}
type Review = { reason?: string; approval?: Approval }

/** Shows local and remote outcomes independently and makes every publication attempt explicit. */
export function FeatureBriefPublication({ projectId, featureId, delivery, openReview = false }: { projectId: string; featureId: string; delivery: Delivery; openReview?: boolean }) {
  const [open, setOpen] = useState(openReview && delivery.state !== 'BriefPublished')
  const [onlyClose, setOnlyClose] = useState(false)
  const path = `/api/v1/projects/${projectId}/features/${featureId}/brief-publication`
  const cache = useQueryClient()
  const deliveryKey = featureDeliveryKey(projectId, featureId)
  const review = useQuery({ queryKey: ['project', projectId, 'brief-publication', featureId], enabled: open && !onlyClose,
    gcTime: 0, retry: false, refetchOnWindowFocus: false, refetchOnReconnect: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Review>(path, { signal }) })
  const approval = review.isSuccess && !review.isFetching && !onlyClose ? review.data.approval : undefined
  const publish = useMutation({
    mutationFn: (value: Approval) => featureDeliveryRequest<Delivery>(path, deliveryPost({ approved: true, review: value })),
    onSuccess: async result => {
      await cache.cancelQueries({ queryKey: deliveryKey, exact: true })
      cache.setQueryData(deliveryKey, result)
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
      setOpen(false)
    },
    onError: () => {
      setOnlyClose(true)
      void cache.invalidateQueries({ queryKey: deliveryKey, exact: true })
    },
  })
  const published = delivery.state === 'BriefPublished'
  const pending = delivery.state === 'BriefPending'
  return <div className="form-divider">
    <div className="panel-heading"><div><h3>GitHub publication</h3><p>Saved in Prism, independently of GitHub.</p></div>
      <Badge tone={published ? 'good' : pending ? 'warning' : 'neutral'}>{published ? 'Published' : pending ? 'Not fully confirmed' : 'Not published'}</Badge></div>
    {delivery.publication?.message ? <p role="status">{delivery.publication.message}</p> : null}
    {published && delivery.publication?.boardUrl ? <a className="text-link" href={delivery.publication.boardUrl} target="_blank" rel="noreferrer">Open GitHub board</a> : null}
    {!published ? <button className="button button-secondary" type="button" aria-haspopup="dialog" onClick={() => {
      publish.reset()
      setOnlyClose(false)
      setOpen(true)
      void review.refetch()
    }}>{pending ? 'Review GitHub status' : 'Review GitHub publication'}</button> : null}
    {open ? <CreateDialog title="Review GitHub publication" description="Confirm the repository, issue content and board operation. This will not create a branch, open a pull request or start implementation. The attached design link stays in Prism."
      onDismiss={() => setOpen(false)} onSubmit={event => { event.preventDefault(); if (approval && !publish.isPending) publish.mutate(approval) }}
      submitLabel={approval?.operation === 'CreateAndLink' ? 'Publish to GitHub' : 'Confirm reconciliation'} submitDisabled={!approval}
      pendingLabel="Checking GitHub…" pending={publish.isPending} error={publish.error ?? review.error} cancelLabel="Close">
      {review.isFetching ? <p role="status">Checking publication settings…</p> : null}
      {onlyClose ? <p role="status">The brief is still in Prism. Close and review the latest GitHub state before continuing.</p> : null}
      {!review.isFetching && !onlyClose && review.data?.reason ? <>
        <p className="notice" role="status">{review.data.reason}</p>
        <div className="button-row"><Link to={`/projects/${projectId}/connections?provider=github&settings=1`}>GitHub connection</Link>
          <Link to={`/projects/${projectId}/delivery`}>Delivery settings</Link><Link to={`/projects/${projectId}/features?view=tracker`}>Tracker settings</Link></div>
      </> : null}
      {approval ? <>
        <dl className="record-fields"><div><dt>Issue repository</dt><dd>{approval.repository}</dd></div>
          <div><dt>GitHub Projects board</dt><dd><a href={approval.board} target="_blank" rel="noreferrer">{approval.board}</a></dd></div>
          <div><dt>Board status</dt><dd>{approval.column} if unset; existing status is preserved.</dd></div>
          <div><dt>Review valid until</dt><dd>{new Date(approval.expiresAt).toLocaleTimeString()}</dd></div>
          <div><dt>Operation</dt><dd>{approval.operation === 'CreateAndLink' ? 'Create or verify issue, then add it to the board' : 'Verify existing issue and add it to the board; no new issue'}</dd></div>
          {approval.issueUrl ? <div><dt>Existing issue</dt><dd><a href={approval.issueUrl} target="_blank" rel="noreferrer">{approval.issueUrl}</a></dd></div> : null}
        </dl>
        <h3>{approval.title}</h3><pre className="record-text brief-issue-preview">{approval.body}</pre>
      </> : null}
    </CreateDialog> : null}
  </div>
}
