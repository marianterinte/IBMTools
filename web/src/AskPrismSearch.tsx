// Spec: feature-delivery-poc/02. Read-only local registry search alongside Ask Prism.
import { useQuery } from '@tanstack/react-query'
import { type FormEvent, useId, useState } from 'react'
import { Link } from 'react-router'
import { ContextCard, Icon } from './WorkspaceUi'
import { featureDeliveryRequest } from './featureDeliveryApi'
import { kindLabel, registryParams, type RegistryPage } from './featureRegistry'
import { useTrackerSettings } from './projectTrackerApi'

/** Searches the local feature registry without enabling IBM or opening a chat session. */
export function AskPrismSearch({ projectId }: { projectId: string }) {
  const id = useId()
  const [term, setTerm] = useState('')
  const [search, setSearch] = useState('')
  const base = `/projects/${projectId}/features`
  const tracker = useTrackerSettings(projectId)
  const results = useQuery({ queryKey: ['project', projectId, 'features', 'ask-search', search], enabled: !!search, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<RegistryPage>(`/api/v1${base}?${registryParams({ search })}`, { signal }) })

  function submit(event: FormEvent) {
    event.preventDefault()
    if (term.trim() === search && search) void results.refetch()
    else setSearch(term.trim())
  }

  return <ContextCard title="Find a feature" icon="search">
    <form className="wizard-fields" onSubmit={submit} role="search" aria-label="Search local features">
      <label htmlFor={id}>Name, key or description</label>
      <input id={id} type="search" value={term} maxLength={120} onChange={event => setTerm(event.target.value)} />
      <button className="button button-secondary" type="submit" disabled={!term.trim() || results.isFetching}>Search features</button>
    </form>
    {results.isFetching ? <p role="status">Searching…</p> : null}
    {results.isError ? <p role="alert">{results.error.message}</p> : null}
    {results.data?.items.length === 0 ? <p>No local features match “{search}”.</p> : null}
    {results.data?.items.length ? <ul className="compact-list">{results.data.items.slice(0, 5).map(feature => <li key={feature.id}>
      <Link className="text-link" to={`${base}/${feature.id}`}>{feature.name}</Link> <small>· {kindLabel(feature.kind)}</small>
    </li>)}</ul> : null}
    {(results.data?.items.length ?? 0) > 5 || results.data?.truncated ? tracker.isSuccess && !tracker.data.active
      ? <Link className="text-link" to={`${base}?${registryParams({ search })}`}>See all matches <Icon name="arrow" /></Link>
      : <p className="secondary">Showing the first five matches. Narrow your search for a specific feature.</p> : null}
  </ContextCard>
}
