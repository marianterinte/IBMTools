// ADR-43. Selects, reviews and confirms a batch of remote branch deletions.
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { ToggleSwitch } from './ToggleSwitch'
import { CreateDialog } from './WorkspaceUi'

type BranchRow = { name: string; head: string | null; status: string }
type BranchResult = { repository: string; branches: BranchRow[] }
type BranchReview = BranchResult & { reviewToken: string | null }
const maxSelection = 10
const labels: Record<string, string> = {
  Ready: 'Ready to delete', Protected: 'Default or protected branch', Missing: 'Branch not found',
  Unavailable: 'Could not verify branch', Changed: 'Head changed; review again',
  Deleted: 'Deleted', Absent: 'No longer on GitHub', Rejected: 'GitHub refused or did not accept deletion',
  Unconfirmed: 'Deletion not confirmed; refresh to check', RepositoryChanged: 'Repository settings changed',
}

/** Shows provider-confirmed eligibility and the result of each attempted write. */
function BranchRows({ rows }: { rows: BranchRow[] }) {
  return <ul className="branch-management-list" aria-label="Branch results">
    {rows.map(row => <li key={row.name}><strong>{row.name}</strong>{row.head ? <> · <code title={row.head}>{row.head.slice(0, 12)}</code></> : null}
      <small>{labels[row.status] ?? 'Could not confirm status'}</small></li>)}
  </ul>
}

/** Keeps the reviewed list frozen and offers no automatic retry after confirmation. */
export function BranchManager({ api, repository, branches, defaultBranch, truncated, onDismiss, onFinished }: {
  api: string; repository: string; branches: string[]; defaultBranch?: string; truncated: boolean;
  onDismiss: () => void; onFinished: () => void
}) {
  const [filter, setFilter] = useState('')
  const [selected, setSelected] = useState<string[]>([])
  const route = `${api}/repository/branches`
  const review = useMutation({ mutationFn: () => featureDeliveryRequest<BranchReview>(`${route}/delete-review`,
    deliveryPost({ repository, branches: selected })) })
  const remove = useMutation({ mutationFn: (reviewToken: string) => featureDeliveryRequest<BranchResult>(`${route}/delete`,
    deliveryPost({ confirmed: true, reviewToken })), retry: false, onSettled: onFinished })
  const ready = review.data?.branches.filter(row => row.status === 'Ready').length ?? 0
  const finished = remove.isSuccess || remove.isError
  const shown = branches.filter(name => name.toLowerCase().includes(filter.trim().toLowerCase()))
  return <CreateDialog title="Manage branches" description="Select remote branches, review their current commits, then confirm deletion."
    submitLabel={finished ? 'Done' : review.data ? `Delete ${ready} ${ready === 1 ? 'branch' : 'branches'}` : `Review selection (${selected.length})`}
    pendingLabel={remove.isPending ? 'Deleting branches…' : 'Reviewing branches…'} pending={review.isPending || remove.isPending}
    submitDisabled={!finished && (review.data ? !review.data.reviewToken : !selected.length)}
    cancelLabel={finished ? 'Close' : 'Cancel'} destructive={Boolean(review.data && !finished)} submitIcon={false}
    error={remove.error ?? review.error} onDismiss={onDismiss}
    actions={review.data && !finished ? <button type="button" className="button button-secondary" disabled={remove.isPending} onClick={() => review.reset()}>Back to selection</button> : null}
    onSubmit={event => {
      event.preventDefault()
      if (finished) onDismiss()
      else if (review.data?.reviewToken) remove.mutate(review.data.reviewToken)
      else if (!review.data && selected.length) review.mutate()
    }}>
    <p><strong>{repository}</strong></p>
    {finished ? remove.data ? <BranchRows rows={remove.data.branches} />
      : <p className="secondary">Refresh the repository to verify the remaining branches before opening another review.</p>
      : review.data ? <>
        <p className="secondary">Only branches marked Ready will be deleted. Deleting a branch may remove the only reference to its unmerged work or affect its pull request.</p>
        <BranchRows rows={review.data.branches} />
      </> : <>
        <div className="form-field"><label htmlFor="branch-management-filter">Filter branches</label>
          <input id="branch-management-filter" type="search" value={filter} disabled={review.isPending} onChange={event => setFilter(event.target.value)} />
        </div>
        <p className="secondary">{selected.length} / {maxSelection} selected.{truncated ? ' The branch list is limited to the first 200.' : ''}</p>
        <ul className="branch-management-list" aria-label="Selectable branches">
          {shown.map(name => {
            const protectedBranch = name === defaultBranch || ['main', 'master'].includes(name.toLowerCase())
            return <li key={name}><ToggleSwitch checked={selected.includes(name)}
              disabled={review.isPending || protectedBranch || (selected.length >= maxSelection && !selected.includes(name))}
              onChange={checked => setSelected(current => checked ? [...current, name] : current.filter(branch => branch !== name))}>
              {name}{protectedBranch ? ' (protected)' : ''}
            </ToggleSwitch></li>
          })}
        </ul>
        {!shown.length ? <p>No branches match.</p> : null}
      </>}
  </CreateDialog>
}
