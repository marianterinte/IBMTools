// Feature delivery: browse open PRs from the configured repository without leaving Prism.
import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { Badge, EmptyState, Icon, PageIntro } from './WorkspaceUi'
import { featureDeliveryRequest } from './featureDeliveryApi'

type OpenPull = { number: number; title: string; url: string; draft: boolean; target?: string; featureId?: string }
type OpenPulls = { status: string; items?: OpenPull[]; truncated: boolean }

const failureMessages: Record<string, string> = {
  RepositoryNotConfigured: 'This project has no supported GitHub delivery repository configured.',
  SignInRequired: 'Sign in to GitHub through Git on this workstation, then refresh.',
  AccessUnconfirmed: 'Prism could not verify access to this repository.',
  RateLimited: 'GitHub rate-limited this read. Wait before refreshing.',
  ContentHidden: 'Prism could not display the response from GitHub.',
}

/** Lists current GitHub PRs; only linked deliveries have Prism merge controls. */
export function OpenPullRequests({ projectId, page }: { projectId: string; page: string }) {
  const query = useQuery({
    queryKey: ['project', projectId, 'open-pulls'], gcTime: 0, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<OpenPulls>(`/api/v1${page}/open-pulls/read`, { method: 'POST', signal }),
    refetchInterval: query => query.state.data?.status === 'ReadSucceeded' ? 60_000 : false,
    refetchOnWindowFocus: query => query.state.data?.status !== 'RateLimited',
    refetchOnReconnect: query => query.state.data?.status !== 'RateLimited',
  })
  const result = query.isSuccess ? query.data : undefined
  const pulls = result?.status === 'ReadSucceeded' ? result.items ?? [] : undefined
  return <>
    <PageIntro eyebrow="Project / Features" title="Open pull requests" description="Continue a paused delivery or check which pull requests are still open in GitHub."
      action={<Link className="button button-secondary" to={page}><Icon name="back" /> Features</Link>} />
    <section className="panel" aria-labelledby="open-pulls-title">
      <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span>
        <div><h2 id="open-pulls-title">GitHub pull requests</h2>
          {pulls ? <p>Checked {new Date(query.dataUpdatedAt).toLocaleTimeString()}</p> : null}</div>
        <button type="button" className="button button-secondary" aria-busy={query.isFetching} disabled={query.isFetching} onClick={() => void query.refetch()}>
          <Icon name="refresh" /> Refresh pull requests
        </button>
      </div>
      {query.isPending ? <p role="status">Reading open pull requests…</p> : null}
      {query.isError || (result && !pulls) ? <p className="notice" role="status">
        {result && Object.hasOwn(failureMessages, result.status) ? failureMessages[result.status] : 'Open pull requests are currently unavailable.'}
      </p> : null}
      {pulls?.length === 0 ? <EmptyState title="No open pull requests">New pull requests for this repository will appear here.</EmptyState> : null}
      {pulls?.length ? <ul className="entity-list">{pulls.map(pull => <li key={pull.number}>
        <div className="entity-link">
          <div className="entity-label">
            <strong>#{pull.number} · {pull.title}</strong>
            <small>{pull.target ? `Target: ${pull.target}` : 'Target not reported'}{pull.featureId ? '' : ' · No linked delivery in Prism'}</small>
          </div>
          <Badge>{pull.draft ? 'Draft' : 'Open'}</Badge>
          {pull.featureId ? <Link className="button button-secondary" to={`${page}/${pull.featureId}?tab=delivery`} aria-label={`Open delivery for PR #${pull.number}`}>Open delivery</Link>
            : <a className="text-link" href={pull.url} target="_blank" rel="noreferrer" aria-label={`Open PR #${pull.number} in GitHub`}>Open original</a>}
        </div>
      </li>)}</ul> : null}
      {result?.truncated ? <p className="notice">Showing the first 30 open pull requests.</p> : null}
    </section>
  </>
}
