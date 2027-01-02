// Spec: ADR-42. Scoped web requests for managed project setup and OAuth return routes.
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import type { DeliveryProject, DeliverySetup } from './ProjectDelivery'

/** Approves only the repository and project version displayed in the UI. */
export function completeDeliverySetup(project: DeliveryProject) {
  return featureDeliveryRequest<DeliverySetup>(`/api/v1/projects/${project.id}/setup/delivery`, deliveryPost({
    approved: true, version: project.version, repository: project.deliverySetup?.repository,
  }))
}

/** Requests a repository grant without replaying any previous setup or publication action. */
export async function authorizeDeliveryRepository(projectId: string, featureId?: string) {
  return openRepositoryAuthorization({ projectId, createRepository: true, returnToSetup: true, publicationFeature: featureId })
}

export async function authorizePreviewRepository(projectId: string, previewAction: 'start' | 'restart') {
  return openRepositoryAuthorization({ projectId, createRepository: true, previewAction })
}

export async function authorizeRepositoryFromConnections(projectId: string) {
  return openRepositoryAuthorization({ projectId, createRepository: true, returnToConnections: true })
}

export function authorizeSuggestionRepository(projectId: string) {
  return openRepositoryAuthorization({ projectId, createRepository: true, returnToSuggestions: true })
}

async function openRepositoryAuthorization(input: object) {
  const { authorizationUrl } = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect',
    deliveryPost(input))
  const destination = new URL(authorizationUrl)
  if (destination.origin !== 'https://github.com' || destination.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
  window.location.assign(destination.href)
}
