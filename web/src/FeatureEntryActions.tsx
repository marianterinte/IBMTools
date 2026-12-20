// Spec: 03_UI_UX_SPEC and Documentation V2.0/01-workspace.md. Shared creation actions and provider status for feature lists.
import { Link, useLocation } from 'react-router'
import { Icon } from './WorkspaceUi'

/** Keeps design and delivery entry points together on the board and local registry. */
export function FeatureEntryActions({ page }: { page: string }) {
  const { search } = useLocation()
  return <>
    <Link className="button button-primary" to={`${page}/new`} state={{ featureListSearch: search }}><Icon name="plus" /> New feature</Link>
    <Link className="button button-secondary" to={`${page}?view=review`}>My reviews</Link>
  </>
}
