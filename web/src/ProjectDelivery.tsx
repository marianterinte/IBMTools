// Spec: 05_DATA_MODEL and 09_CHAT_AND_ACTIONS. Local project stack and manual delivery target.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link } from 'react-router'
import { DemoReset } from './DemoReset'
import { ContextCard, PageIntro, WorkspaceColumns, type ProjectOption } from './WorkspaceUi'

export type DeliveryProject = ProjectOption & {
  version: number; backendStack?: string | null; frontendStack?: string | null; gitHubRepository?: string | null
  demoResetAvailable?: boolean
}

/** Edits non-secret project settings; the saved repo pre-fills manual GitHub handoff. */
export function ProjectDelivery({ project }: { project: DeliveryProject }) {
  const id = useId()
  const cache = useQueryClient()
  const [backendStack, setBackend] = useState(project.backendStack ?? '')
  const [frontendStack, setFrontend] = useState(project.frontendStack ?? '')
  const [gitHubRepository, setRepository] = useState(project.gitHubRepository ?? '')
  const save = useMutation({
    mutationFn: async () => {
      const response = await fetch(`/api/v1/projects/${project.id}/delivery-settings`, {
        method: 'PUT', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ expectedVersion: project.version, backendStack, frontendStack, gitHubRepository }),
      })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
        throw new Error((problem?.errors ? Object.values(problem.errors).flat()[0] : problem?.title) || 'Project settings could not be saved.')
      }
      return response.json() as Promise<DeliveryProject>
    },
    onSuccess: updated => {
      cache.setQueryData(['project', project.id], updated)
      setBackend(updated.backendStack ?? '')
      setFrontend(updated.frontendStack ?? '')
      setRepository(updated.gitHubRepository ?? '')
    },
  })
  return <>
    <PageIntro eyebrow="Project / Settings" title="Delivery settings" description="Choose the stack for work item planning and the repository for manual GitHub handoff." />
    <WorkspaceColumns context={<ContextCard title="Board and repository" icon="info">
      <p>Select the active board in Features → Active tracker. Saving a repository here does not authorize reading or editing code.</p>
      <Link className="text-link" to={`/projects/${project.id}/features?view=board`}>Open project board</Link>
    </ContextCard>}>
      <form className="panel" onSubmit={event => { event.preventDefault(); save.mutate() }} aria-label="Project delivery settings">
        <h2>Technology stack</h2>
        <div className="field-grid">
          <div className="form-field"><label htmlFor={`${id}-backend`}>Backend</label>
            <select id={`${id}-backend`} disabled={save.isPending} value={backendStack} onChange={event => { setBackend(event.target.value); save.reset() }}>
              <option value="">Not configured</option>{['.NET', 'Node.js', 'Python', 'Java', 'Go'].map(value => <option key={value}>{value}</option>)}
            </select></div>
          <div className="form-field"><label htmlFor={`${id}-frontend`}>Frontend</label>
            <select id={`${id}-frontend`} disabled={save.isPending} value={frontendStack} onChange={event => { setFrontend(event.target.value); save.reset() }}>
              <option value="">Not configured</option>{['React', 'Angular', 'Vue', 'Svelte'].map(value => <option key={value}>{value}</option>)}
            </select></div>
        </div>
        <div className="form-field"><label htmlFor={`${id}-repo`}>Delivery repository</label>
          <input id={`${id}-repo`} disabled={save.isPending} value={gitHubRepository} maxLength={170} placeholder="owner/repo or local:alias"
            autoComplete="off" spellCheck={false} onChange={event => { setRepository(event.target.value); save.reset() }} /></div>
        <button className="button button-primary" type="submit" disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save delivery settings'}</button>
        {save.isSuccess ? <p role="status">Project settings saved.</p> : null}
        {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
      </form>
      <DemoReset key={project.id} projectId={project.id} projectName={project.name} configured={project.demoResetAvailable === true} />
    </WorkspaceColumns>
  </>
}
