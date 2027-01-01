import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { useTrackerSettings } from './projectTrackerApi'
import { useWorkspaceSession } from './workspaceSessionContext'

type Receipt = { outcome: string; column?: string; issueUrl?: string; willRetry: boolean }

const messages: Record<string, string> = {
  Pending: 'Waiting for GitHub Projects to confirm the update.',
  BoardAuthorization: 'Authorize GitHub Projects write access in Connections.',
  AccessDenied: 'Check that the connected GitHub account can edit this board and access the issue.',
  RepositoryAuthorization: 'Authorize the project’s GitHub repository in Prism.',
  IssueAuthRequired: 'Authorize issue access for the project’s repository.',
  RepositorySettings: 'Check the approved repository in Delivery settings, then retry.',
  StatusUnavailable: 'The GitHub board needs a single-select Status field with the Todo and Done options.',
  BoardWriteUnavailable: 'GitHub MCP did not offer the required Projects write tools.',
  IssueUnconfirmed: 'Issue creation is unconfirmed. Prism checks for the original issue before attempting any further board writes.',
  AmbiguousLink: 'Resolve the conflicting GitHub links before retrying.',
  SensitiveInput: 'Remove secret-like content or HTML comments from the brief, then retry.',
  Paused: 'The original tracker is no longer enabled for sync.',
}

export function FeatureTrackerSync({ projectId, featureId, canManage, archived }: {
  projectId: string; featureId: string; canManage: boolean; archived: boolean
}) {
  const tracker = useTrackerSettings(projectId)
  const session = useWorkspaceSession()
  const enabled = tracker.data?.active?.autoSync === true
  const cache = useQueryClient()
  const queryKey = ['feature-tracker-sync', projectId, featureId]
  const path = `/api/v1/projects/${projectId}/features/${featureId}/tracker-sync`
  const receipt = useQuery({ queryKey, queryFn: ({ signal }) => featureDeliveryRequest<Receipt>(path, { signal }),
    enabled, refetchInterval: query => query.state.data?.willRetry ? 2500 : false })
  const retry = useMutation({
    mutationFn: async () => {
      const response = await fetch(path, { method: 'POST' })
      if (!response.ok) throw new Error('Could not queue tracker sync. Check the active tracker and try again.')
    },
    onSuccess: () => cache.invalidateQueries({ queryKey }),
  })
  const authorize = useMutation({ mutationFn: async () => {
    const { authorizationUrl } = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect',
      deliveryPost({ projectId, publicationFeature: featureId, createRepository: true }))
    const url = new URL(authorizationUrl)
    if (url.origin !== 'https://github.com' || url.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    window.location.assign(url.href)
  } })
  if (!enabled || archived) return null
  const data = receipt.data
  const outcome = data?.outcome
  const message = receipt.isError ? 'Could not read the tracker sync status.' : !outcome ? 'Checking tracker sync…'
    : outcome === 'Synced' ? `GitHub Projects confirmed ${data.column}.`
    : outcome === 'NotRequested' ? 'This feature has not been synced to the active GitHub board.'
    : messages[outcome] ?? 'The GitHub board update has not been confirmed.'
  return <section className="notice" aria-label="Tracker sync">
    <p role="status"><strong>Tracker sync:</strong> {message} {data?.willRetry && outcome !== 'Pending' ? 'Prism will retry automatically.' : null}</p>
    <div className="button-row">
      {data?.issueUrl ? <a href={data.issueUrl} target="_blank" rel="noreferrer">Open GitHub issue</a> : null}
      {session?.account.canManageWorkstation && canManage && outcome === 'RepositoryAuthorization'
        ? <button type="button" className="button button-secondary" aria-busy={authorize.isPending} disabled={authorize.isPending} onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
      {outcome === 'BoardAuthorization' || outcome === 'AccessDenied'
        ? <Link to={`/projects/${projectId}/connections?provider=github`}>Open GitHub connection settings</Link> : null}
      {canManage && outcome && outcome !== 'Pending' ? <button type="button" className="button button-secondary" aria-busy={retry.isPending} disabled={retry.isPending}
        onClick={() => retry.mutate()}>{outcome === 'NotRequested' || outcome === 'Paused' ? 'Sync to GitHub' : outcome === 'Synced' ? 'Sync again' : 'Retry tracker sync'}</button> : null}
    </div>
    {retry.error ? <p role="alert">{retry.error.message}</p> : null}
    {authorize.error ? <p role="alert">{authorize.error.message}</p> : null}
  </section>
}
