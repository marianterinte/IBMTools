// Spec: 05_DATA_MODEL and 06_CONNECTORS_AND_SYNC. Local provenance API, no tracker mutation.
import type { FeatureKind } from './featureRegistry'

export const featureLinksKey = (projectId: string, featureId: string) => ['project', projectId, 'features', 'board-links', featureId] as const

/** Posts an exact local target and an opaque, short-lived card observation. */
export async function saveBoardLink(projectId: string, cardProof: string, target: { featureId: string } | { newFeature: { key: string; name: string; description: string; kind?: FeatureKind | null } }): Promise<{ featureId: string }> {
  const response = await fetch(`/api/v1/projects/${projectId}/board-links`, { method: 'POST', cache: 'no-store', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ cardProof, ...target }) })
  if (response.status === 400 || response.status === 409) {
    const error = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
    throw new Error((error?.errors ? Object.values(error.errors).flat()[0] : error?.title) || 'The board link could not be saved.')
  }
  if (response.status === 404) throw new Error('The local project or feature is unavailable.')
  if (!response.ok) throw new Error('The save could not be confirmed. Refresh the board before retrying.')
  return response.json()
}
