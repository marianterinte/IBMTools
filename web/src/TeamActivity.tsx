// Documentation V3/07-monitoring-team-activity.md — contributions with links to source evidence.
import { useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { useTeamMembers } from './teamApi'

type Member = { id: string; name: string }
type Contribution = { kind: string; key: string; projectId: string; featureId: string; feature: string; actor?: string; portfolioActor?: string;
  at: string; head?: string; url?: string; detail?: string }
type Report = { start: string; end: string; projects: { id: string; name: string; gitHubConfigured: boolean }[]; members: Member[];
  totals: { actor?: string; kind: string; count: number }[]; items: Contribution[]; lastPullObservedAt?: string }
const categories = ['Feature proposed', 'PR opened', 'PR merged', 'Review submitted', 'Manual verification']

/** Totals and their details share the same server-scoped report. */
export function TeamActivity({ projectId, canManage }: { projectId: string; canManage: boolean }) {
  const [days, setDays] = useState(30)
  const [portfolio, setPortfolio] = useState(false)
  const [member, setMember] = useState('')
  const [kind, setKind] = useState('')
  const [project, setProject] = useState('')
  const query = useQuery({ queryKey: ['team-activity', projectId, days, portfolio && canManage], retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Report>(`/api/v1/projects/${projectId}/team/activity?days=${days}&portfolio=${portfolio && canManage}`, { signal }) })
  const breakdown = useQuery({ queryKey: ['team-activity', projectId, days, portfolio, project], enabled: portfolio && canManage && !!project, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Report>(`/api/v1/projects/${projectId}/team/activity?days=${days}&portfolio=true&selectedProject=${project}`, { signal }) })
  const result = project && portfolio ? breakdown : query
  const data = result.data
  const projects = new Map(query.data?.projects.map(item => [item.id, item.name]))
  const people = new Map(data?.members.map(item => [item.id, item.name]))
  const peopleWithActivity = (data?.items ?? []).flatMap(item => item.actor ? [item.actor] : [])
  const population = [...(data?.members ?? []), ...[...new Set(peopleWithActivity)].filter(id => !people.has(id)).map(id => ({ id, name: 'Former or unknown member' })),
    ...(data?.totals.some(item => !item.actor) || data?.items.some(item => !item.actor) ? [{ id: 'unattributed', name: 'Unattributed' }] : [])]
  const details = data?.items.filter(item => (!member || ((portfolio && !project ? item.portfolioActor : item.actor) ?? 'unattributed') === member)
    && (!kind || item.kind === kind) && (!project || item.projectId === project)) ?? []
  return <section className="panel" aria-label="Team activity">
    <h2>{canManage ? 'Team Activity' : 'My activity'}</h2>
    <p>Recorded contributions in Prism and linked GitHub pull requests.</p>
    <div className="button-row">
      <label>Period <select value={days} onChange={event => setDays(Number(event.target.value))}>{[7, 30, 90].map(value => <option key={value} value={value}>{value} days</option>)}</select></label>
      {canManage ? <label>Scope <select value={portfolio ? 'portfolio' : 'project'} onChange={event => { setPortfolio(event.target.value === 'portfolio'); setProject(''); setMember('') }}>
        <option value="project">This project</option><option value="portfolio">Managed projects</option></select></label> : null}
      <button className="button button-secondary" type="button" onClick={() => void result.refetch()} aria-busy={result.isFetching} disabled={result.isFetching}>Refresh report</button>
    </div>
    {portfolio ? <label>Project <select value={project} onChange={event => { setProject(event.target.value); setMember(''); setKind('') }}><option value="">All managed projects</option>
      {query.data?.projects.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}</select></label> : null}
    {result.isError ? <p role="alert">{result.error.message}</p> : result.isPending || !data ? <p role="status">Loading activity…</p> : <>
      <p className="secondary">{new Date(data.start).toLocaleDateString()} – {new Date(data.end).toLocaleDateString()} · {
        data.lastPullObservedAt ? `A linked PR was last observed at ${new Date(data.lastPullObservedAt).toLocaleString()}. Unlinked PRs are not included.`
          : data.projects.some(item => item.gitHubConfigured) ? 'No GitHub observation recorded for linked PRs.' : 'No GitHub repository configured.'}</p>
      {portfolio && !project ? <p className="secondary">Portfolio totals count a shared PR once. Select a project to see its own totals.</p> : null}
      <ul className="compact-list" aria-label="Contribution totals">{population.map(person => <li key={person.id}><strong>{person.name}</strong><div className="button-row">
        {categories.map(category => {
          const count = data.totals.find(item => (item.actor ?? 'unattributed') === person.id && item.kind === category)?.count ?? 0
          const noRead = category.startsWith('PR ') && !data.lastPullObservedAt
          return <button type="button" className="button button-secondary" key={category} disabled={noRead || count === 0}
            onClick={() => { setMember(person.id); setKind(category) }}>{category}: {noRead ? '—' : count}</button>
        })}</div></li>)}</ul>
      <div className="button-row form-divider">
        {canManage ? <label>Member <select value={member} onChange={event => setMember(event.target.value)}><option value="">All members</option>
          {population.map(person => <option key={person.id} value={person.id}>{person.name}</option>)}</select></label> : null}
        <label>Contribution <select value={kind} onChange={event => setKind(event.target.value)}><option value="">All types</option>
          {categories.map(category => <option key={category}>{category}</option>)}</select></label>
      </div>
      {!details.length ? <p>No matching activity observed in this interval.</p> : <ul className="compact-list">{details.map(item => <li key={`${item.projectId}:${item.kind}:${item.key}:${item.actor ?? ''}`}>
        <strong>{item.kind}</strong> · {item.actor ? people.get(item.actor) ?? 'Former or unknown member' : 'Unattributed'} · {projects.get(item.projectId)} · <time>{new Date(item.at).toLocaleString()}</time>
        <p><Link to={`/projects/${item.projectId}/features/${item.featureId}?tab=team-review`}>{item.feature}</Link>
          {item.url ? <> · <a href={item.url} target="_blank" rel="noreferrer">GitHub PR</a></> : null}
          {item.head ? <> · <code>{item.head.slice(0, 12)}</code></> : null}{item.detail ? ` · ${item.detail}` : ''}</p>
      </li>)}</ul>}
    </>}
    {canManage ? <ActivitySettings projectId={projectId} /> : null}
  </section>
}

/** Manager-confirmed attribution uses GitHub's stable account identity rather than display name. */
function ActivitySettings({ projectId }: { projectId: string }) {
  const cache = useQueryClient()
  const members = useTeamMembers(projectId)
  const api = `/api/v1/projects/${projectId}/team`
  const key = ['project', projectId, 'team-settings']
  const settings = useQuery({ queryKey: key, queryFn: ({ signal }) => featureDeliveryRequest<{ version: number; branch?: string;
    identities: { userId: string; login: string }[] }>(`${api}/settings`, { signal }) })
  const save = useMutation({ mutationFn: async ({ path, body }: { path: string; body: object }) => {
    const response = await fetch(`${api}/${path}`, { ...deliveryPost(body), method: 'PUT' })
    if (!response.ok) {
      const problem = await response.json().catch(() => null)
      throw new Error(problem?.title ?? 'Could not save team settings.')
    }
  }, onSuccess: () => { void cache.invalidateQueries({ queryKey: key }); void cache.invalidateQueries({ queryKey: ['team-activity'] }) } })
  const submit = (event: FormEvent<HTMLFormElement>, member?: string) => {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    if (member) save.mutate({ path: `github-identity/${member}`, body: { login: data.get('login') } })
    else save.mutate({ path: 'target-branch', body: { version: settings.data?.version, branch: data.get('branch') } })
  }
  return <details className="form-divider"><summary>Team delivery settings</summary>
    {settings.isError ? <p role="alert">{settings.error.message}</p> : !settings.data ? <p role="status">Loading settings…</p> : <>
      <form onSubmit={event => submit(event)} key={settings.data.version}>
        <label>Allowed PR target branch <input name="branch" maxLength={150} defaultValue={settings.data.branch} placeholder="Any branch when empty" /></label>{' '}
        <button className="button button-secondary" aria-busy={save.isPending && save.variables?.path === 'target-branch'} disabled={save.isPending}>Save branch</button>
      </form>
      <p>Confirm each member's GitHub login to attribute recorded pull requests. An empty login removes the association.</p>
      {members.data?.map(member => {
        const login = settings.data?.identities.find(item => item.userId === member.id)?.login
        return <form key={`${member.id}:${login ?? ''}`} onSubmit={event => submit(event, member.id)}>
          <label>{member.name} · GitHub login <input name="login" maxLength={39} defaultValue={login} /></label>{' '}
          <button className="button button-secondary" aria-busy={save.isPending && save.variables?.path === `github-identity/${member.id}`} disabled={save.isPending}>Save identity</button>
        </form>
      })}
    </>}
    {save.isError ? <p role="alert">{save.error.message}</p> : null}{save.isSuccess ? <p role="status">Team settings saved.</p> : null}
  </details>
}
