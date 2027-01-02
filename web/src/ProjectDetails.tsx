// Spec: Documentation V2.0/01-workspace.md. Project details and local deletion from the project directory.
import { Link } from 'react-router'
import { DeleteProject } from './DeleteProject'
import type { DeliveryProject } from './ProjectDelivery'
import { ProjectDeliverySetup } from './ProjectDeliverySetup'
import { ProjectSetupLinks } from './ProjectSetupLinks'
import { SemanticProjectSettings } from './SemanticMemory'
import { ProjectSpecs } from './ProjectSpecs'
import { Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

/** Uses the server's deletion capability and the same confirmation as Delivery settings. */
export function ProjectDetails({ project, canManageWorkstation }: { project: DeliveryProject; canManageWorkstation: boolean }) {
  const base = `/projects/${project.id}`
  return <>
    <PageIntro eyebrow="Projects / Details" title={project.name}
      action={<Link className="button button-secondary" to="/projects"><Icon name="back" /> Back to projects</Link>} />
    <WorkspaceColumns context={null}>
      <section className="panel" aria-label="Project details">
        <h2>Project details</h2>
        <dl className="record-fields">
          <div><dt>Slug</dt><dd><code>{project.slug}</code></dd></div>
          <div><dt>Backend</dt><dd>{project.backendStack || 'Not configured'}</dd></div>
          <div><dt>Frontend</dt><dd>{project.frontendStack || 'Not configured'}</dd></div>
        </dl>
        <div className="button-row">
          <Link className="button button-primary" to={`${base}/features`}>Open workspace</Link>
          {project.canManage ? <Link className="button button-secondary" to={`${base}/delivery`}>Delivery settings</Link> : null}
        </div>
      </section>
      <SemanticProjectSettings projectId={project.id} canManage={project.canManage === true} />
      <ProjectSpecs key={project.id} projectId={project.id} canManage={project.canManage === true} />
      {project.deliverySetup ? <ProjectDeliverySetup project={project} canManage={project.canManage === true && canManageWorkstation} /> : null}
      <ProjectSetupLinks project={project} canRecheck={project.canManage === true && canManageWorkstation} />
      {project.canDelete ? <DeleteProject project={project} /> : null}
    </WorkspaceColumns>
  </>
}
