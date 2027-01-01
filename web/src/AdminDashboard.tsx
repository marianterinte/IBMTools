// Spec: Documentation V2.0/09-demo-echipa.md. Project-scoped demo account provisioning.
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useRef, useState, type FormEvent } from 'react'
import { Badge, Icon, PageIntro } from './WorkspaceUi'

type Member = { id: string; name: string; email: string; role: string }
type MemberList = { items: Member[]; truncated: boolean }
type Receipt = { member: Member; initialPassword: string }

/** Shows members and allows a manager to provision a developer in the active project. */
export function AdminDashboard({ project, loading }: { project?: { id: string; name: string; canManage?: boolean }; loading: boolean }) {
  return <>
    <PageIntro eyebrow="Workspace / Administration" title="Admin dashboard" description="Add a developer to the selected project." />
    {loading ? <p className="panel" role="status">Loading project…</p>
      : !project ? <p className="panel" role="status">Select a project from the workspace sidebar to manage its members.</p>
      : !project.canManage ? <p className="panel" role="status">You do not manage members of this project.</p>
      : <ProjectMembers key={project.id} project={project} />}
  </>
}

/** Keeps the initial password in this panel only, separate from the member query and persistent storage. */
function ProjectMembers({ project }: { project: { id: string; name: string } }) {
  const id = useId()
  const client = useQueryClient()
  const path = `/api/v1/projects/${project.id}/admin/members`
  const queryKey = ['project', project.id, 'admin-members']
  const busy = useRef(false)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<string>()
  const [receipt, setReceipt] = useState<Receipt>()
  const [assigned, setAssigned] = useState<string>()
  const members = useQuery({ queryKey, queryFn: async ({ signal }): Promise<MemberList> => {
    const response = await fetch(path, { cache: 'no-store', signal })
    if (!response.ok) throw new Error('Project members could not be loaded.')
    return response.json()
  } })

  /** Submits a developer account and displays the server-generated credential only on success. */
  async function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy.current || receipt) return
    const form = event.currentTarget
    const values = new FormData(form)
    busy.current = true
    setPending(true)
    setError(undefined)
    try {
      const response = await fetch(path, {
        method: 'POST', cache: 'no-store', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: values.get('name'), email: values.get('email') }),
      })
      if (response.status === 409) throw new Error('An account already uses this email. Its credentials were not changed.')
      if (response.status === 400) throw new Error('Check the display name and email address.')
      if (response.status === 403 || response.status === 404) throw new Error('You no longer have access to manage this project.')
      if (!response.ok) throw new Error('Account creation could not be confirmed. Refresh the member list before retrying.')
      setReceipt(await response.json() as Receipt)
      form.reset()
      void client.invalidateQueries({ queryKey })
    } catch (problem) {
      setError(problem instanceof TypeError ? 'Account creation could not be confirmed. Refresh the member list before retrying.'
        : problem instanceof Error ? problem.message : 'Account creation could not be confirmed.')
    } finally {
      busy.current = false
      setPending(false)
    }
  }

  async function assign(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy.current || receipt) return
    const form = event.currentTarget
    const email = new FormData(form).get('email')
    busy.current = true
    setPending(true)
    setAssigned(undefined)
    setError(undefined)
    try {
      const response = await fetch(`${path}/assign`, { method: 'POST', cache: 'no-store',
        headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ email }) })
      if (response.status === 404) throw new Error('No existing developer found with this email.')
      if (!response.ok) throw new Error('Assignment could not be confirmed. Refresh the member list.')
      const member = await response.json() as Member
      setAssigned(`${member.name} has access to ${project.name}.`)
      form.reset()
      void client.invalidateQueries({ queryKey })
      void client.invalidateQueries({ queryKey: ['project', project.id, 'team-members'] })
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : 'Could not assign the developer.')
    } finally {
      busy.current = false
      setPending(false)
    }
  }

  return <div className="workspace-content">
    <section className="panel" aria-label="Add developer">
      <div className="panel-heading"><span className="icon-tile"><Icon name="plus" /></span><div><h2>Add developer</h2><p>{project.name} · Prism generates an initial password.</p></div></div>
      <form className="field-grid" onSubmit={create}>
        <div className="form-field"><label htmlFor={`${id}-name`}>Display name</label><input id={`${id}-name`} name="name" maxLength={100} required disabled={pending || !!receipt} /></div>
        <div className="form-field"><label htmlFor={`${id}-email`}>Email</label><input id={`${id}-email`} name="email" type="email" maxLength={254} required disabled={pending || !!receipt} /></div>
        <button className="button button-primary" type="submit" aria-busy={pending} disabled={pending || !!receipt}>{pending ? 'Creating…' : 'Create developer'}</button>
      </form>
      <details className="form-divider"><summary>Assign an existing developer</summary>
        <form className="button-row" onSubmit={assign}>
          <label>Existing developer email <input name="email" type="email" required maxLength={254} disabled={pending || !!receipt} /></label>
          <button className="button button-secondary" disabled={pending || !!receipt}>Assign to project</button>
        </form>
        {assigned ? <p role="status">{assigned}</p> : null}
      </details>
      {error ? <p className="notice error" role="alert">{error}</p> : null}
      {receipt ? <section className="review-panel" aria-label="New account credentials">
        <p role="status">Developer created: <strong>{receipt.member.email}</strong></p>
        <p>Initial password: <code aria-label="Initial password">{receipt.initialPassword}</code></p>
        <p>Share this password privately. It can’t be retrieved after you dismiss this panel. Password changes are not available in the demo.</p>
        <button className="button button-secondary" type="button" onClick={() => setReceipt(undefined)}>Done</button>
      </section> : null}
    </section>
    <section className="panel" aria-label="Project members">
      <div className="panel-heading"><h2>Project members</h2><button type="button" className="button button-secondary" aria-busy={members.isFetching} disabled={members.isFetching} onClick={() => void members.refetch()}>Refresh members</button></div>
      {members.isPending ? <p role="status">Loading members…</p> : null}
      {members.error ? <p className="notice error" role="alert">{members.error.message}</p> : null}
      {members.data?.items.length ? <ul className="decision-list">{members.data.items.map(member => <li className="decision-item" key={member.id}>
        <div className="decision-title"><strong>{member.name}</strong><Badge>{member.role}</Badge></div><p>{member.email}</p>
      </li>)}</ul> : members.isSuccess ? <p>No members found.</p> : null}
      {members.data?.truncated ? <p className="notice">Showing the first 100 members.</p> : null}
    </section>
  </div>
}
