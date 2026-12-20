import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router'
import type { DeliveryProject } from './ProjectDelivery'
import { CreateDialog } from './WorkspaceUi'
import { forgetProject, projectsKey } from './workspaceContext'
import { useWorkspaceSession } from './workspaceSessionContext'
import { ProjectCleanupDialog } from './ProjectCleanupDialog'

export function DeleteProject({ project }: { project: DeliveryProject }) {
  const [open, setOpen] = useState(false)
  const [slug, setSlug] = useState('')
  const inputId = useId()
  const cache = useQueryClient()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const authorization = params.get('cleanupAuth')
  const canCleanup = useWorkspaceSession()?.account.canManageWorkstation === true && Boolean(project.integrations?.length)
  const [cleanup, setCleanup] = useState(Boolean(authorization && canCleanup))
  const afterDelete = async () => {
    forgetProject(project.id)
    await cache.cancelQueries({ queryKey: projectsKey })
    cache.setQueryData<{ items: DeliveryProject[] }>(projectsKey, old => old && { items: old.items.filter(item => item.id !== project.id) })
    void navigate('/projects', { replace: true })
    cache.removeQueries({ queryKey: ['project', project.id], type: 'inactive' })
    void cache.invalidateQueries({ queryKey: projectsKey })
  }
  const remove = useMutation({
    mutationFn: async () => {
      const response = await fetch(`/api/v1/projects/${project.id}`, {
        method: 'DELETE', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ slug, expectedVersion: project.version }),
      })
      if (response.status !== 204) {
        const problem = await response.json().catch(() => null) as { title?: string; errors?: { slug?: string[] } } | null
        throw new Error(problem?.errors?.slug?.[0] ?? problem?.title ?? 'Prism could not confirm deletion. Check the project list before retrying.')
      }
    },
    onSuccess: afterDelete,
  })

  return <section className="panel" aria-label="Delete project">
    <h2>Delete project</h2>
    <p>Permanently remove this project and its local data from Prism.</p>
    <div className="button-row"><button type="button" className="button button-danger" aria-haspopup="dialog" onClick={() => {
      setSlug('')
      remove.reset()
      setOpen(true)
    }}>Delete project</button>
    {canCleanup ? <button type="button" className="button button-danger" aria-haspopup="dialog" onClick={() => setCleanup(true)}>Delete project and integrations</button> : null}</div>
    {cleanup && canCleanup ? <ProjectCleanupDialog projectId={project.id} name={project.name} slug={project.slug} authorization={authorization}
      onDeleted={afterDelete} onDismiss={() => {
        setCleanup(false)
        if (authorization) { const next = new URLSearchParams(params); next.delete('cleanupAuth'); setParams(next, { replace: true }) }
      }} /> : null}
    {open ? <CreateDialog title={`Delete ${project.name}?`} destructive
      description="This permanently removes the project, its features, chats, settings and local preview. GitHub, Penpot and Grafana resources and repository files are kept."
      submitLabel="Delete project" pendingLabel="Deleting…" pending={remove.isPending} submitDisabled={slug !== project.slug}
      error={remove.error} onDismiss={() => setOpen(false)} onSubmit={event => { event.preventDefault(); remove.mutate() }}>
      <div className="form-field">
        <label htmlFor={inputId}>Type <code>{project.slug}</code> to confirm</label>
        <input id={inputId} autoComplete="off" spellCheck={false} value={slug} disabled={remove.isPending}
          onChange={event => setSlug(event.target.value)} />
      </div>
    </CreateDialog> : null}
  </section>
}
