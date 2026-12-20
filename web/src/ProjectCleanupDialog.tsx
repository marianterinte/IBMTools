// ADR-44. Reviews the provider resources before asking the Manager to confirm cleanup.
import { useMutation, useQuery } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { Badge, CreateDialog } from './WorkspaceUi'

type Resource = { provider: string; target: string; url?: string | null; status: string }
type Review = { resources: Resource[]; reviewToken?: string | null; message?: string | null }
const names: Record<string, string> = { GitHub: 'GitHub repository', GitHubBoard: 'GitHub Projects board', Penpot: 'Penpot project', Grafana: 'Grafana folder' }
const statuses: Record<string, string> = {
  Ready: 'Ready to delete', Deleted: 'Deletion confirmed', AuthorizeGitHub: 'GitHub authorization required',
  PermissionRequired: 'Deletion permission required', Shared: 'Used by another Prism project', IdentityChanged: 'Resource identity changed',
  Missing: 'Resource not found; deletion not verified', SetupUnconfirmed: 'Provisioning was not confirmed',
  Rejected: 'Provider refused deletion', Changed: 'Changed since review', Unavailable: 'Could not verify access',
  DeletionNeedsVerification: 'Could not verify previous deletion', DeletionUnconfirmed: 'Previous deletion is unconfirmed',
  Unconfirmed: 'Deletion could not be confirmed',
}

/** Authorization and review are separate from confirmation; refreshing never repeats a mutation. */
export function ProjectCleanupDialog({ projectId, name, slug, authorization, onDismiss, onDeleted }: {
  projectId: string; name: string; slug: string; authorization?: string | null; onDismiss: () => void; onDeleted: () => Promise<void>
}) {
  const id = useId()
  const [confirmation, setConfirmation] = useState('')
  const path = `/api/v1/projects/${projectId}/cleanup`
  const check = useQuery({ queryKey: ['project', projectId, 'cleanup-review'], retry: false, gcTime: 0,
    refetchOnWindowFocus: false, refetchOnReconnect: false,
    queryFn: () => featureDeliveryRequest<Review>(`${path}/review`, { method: 'POST' }) })

  const authorize = useMutation({ mutationFn: async () => {
    const result = await featureDeliveryRequest<{ authorizationUrl: string }>(`${path}/authorize-github`, { method: 'POST' })
    const url = new URL(result.authorizationUrl)
    if (url.origin !== 'https://github.com' || url.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    window.location.assign(url.href)
  } })
  const remove = useMutation({ retry: false, mutationFn: async (reviewToken: string) => {
    const response = await fetch(path, { ...deliveryPost({ slug: confirmation, reviewToken }), cache: 'no-store', redirect: 'error' })
    if (response.status === 204) return undefined
    if (!response.ok) {
      const problem = await response.json().catch(() => null) as { title?: string } | null
      throw new Error(problem?.title ?? 'Cleanup could not be confirmed. Review the resources again.')
    }
    return response.json() as Promise<Review>
  }, onSuccess: async result => { if (!result) await onDeleted() } })

  const pending = remove.isPending || authorize.isPending
  const loading = check.isPending || check.isFetching
  const review = remove.data ?? (!check.isError ? check.data : undefined)
  const reviewToken = remove.isIdle ? review?.reviewToken : null
  const canConfirm = !loading && !!reviewToken && confirmation === slug
  return <CreateDialog title={`Delete ${name} and its integrations?`} destructive
    description="Review the resources created by Prism for this project. Deleting them can also remove their contents. The Prism project is removed after cleanup is confirmed."
    submitLabel="Delete project and integrations" pendingLabel={authorize.isPending ? 'Opening GitHub…' : 'Deleting…'} pending={pending}
    submitDisabled={!canConfirm} error={remove.error ?? authorize.error ?? check.error} onDismiss={onDismiss}
    onSubmit={event => { event.preventDefault(); if (canConfirm && !pending && reviewToken) remove.mutate(reviewToken) }}>
    {loading ? <p role="status">Checking resources and permissions…</p> : null}
    {authorization && authorization !== 'connected' ? <p className="notice">GitHub authorization did not complete. Try again with the account that owns these resources.</p> : null}
    {review?.message ? <p role="status" className="notice">{review.message}</p> : null}
    {review ? <ul className="compact-list" aria-label="Resources to delete">{review.resources.map(item =>
      <li key={item.provider}><strong>{names[item.provider] ?? item.provider}</strong> · {item.url
        ? <a href={item.url} target="_blank" rel="noreferrer">{item.target}</a> : item.target}{' '}
        <Badge tone={item.status === 'Ready' || item.status === 'Deleted' ? 'good' : 'warning'}>{statuses[item.status] ?? 'Needs review'}</Badge>
        {item.status === 'PermissionRequired' && item.provider === 'Penpot' ? <> <Link to="/settings/mcp?provider=penpot" target="_blank" rel="noopener">Penpot settings</Link></> : null}
        {item.status === 'PermissionRequired' && item.provider === 'Grafana' ? <> <Link to="/settings/mcp?provider=grafana" target="_blank" rel="noopener">Grafana settings</Link></> : null}
      </li>)}</ul> : null}
    <div className="button-row">
      {review?.resources.some(item => item.status === 'AuthorizeGitHub' || (item.status === 'PermissionRequired' && item.provider.startsWith('GitHub')))
        ? <button type="button" className="button button-secondary" disabled={pending} onClick={() => authorize.mutate()}>Authorize GitHub cleanup</button> : null}
      <button type="button" className="button button-secondary" disabled={loading || pending} onClick={() => {
        setConfirmation(''); remove.reset(); authorize.reset(); void check.refetch()
      }}>Review again</button>
    </div>
    {reviewToken ? <div className="form-field"><label htmlFor={id}>Type <code>{slug}</code> to confirm</label>
      <input id={id} autoComplete="off" spellCheck={false} value={confirmation} disabled={pending} onChange={event => setConfirmation(event.target.value)} />
    </div> : null}
  </CreateDialog>
}
