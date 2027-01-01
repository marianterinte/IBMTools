// ADR-40. Project-scoped visual design reads and commands.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { featureRegistryKey } from './featureRegistryApi'
import type { PenpotLayout } from './PenpotLayoutPreview'

export type VisualProvider = 'PenpotLocal' | 'Figma'
type Frame = { provider: VisualProvider; url: string }

/** The specification, lifecycle and preceding design must all match the review. */
export type VisualRevision = { version: number; lifecycleRevision: number; operation?: string }
type VisualDesign = VisualRevision & { frame?: Frame; layout?: PenpotLayout; reference?: Frame; implementationPenpotUrl?: string; savedPreview?: PenpotLayout }
type VisualTarget = { provider: VisualProvider; url: string; direct?: boolean }
export type VisualDestination = { status: string; url?: string; pageId?: string; name?: string; fileName?: string; direct?: boolean }

/** Keeps an approved operation bound to one exact destination, layout and revision. */
export type VisualReview = VisualTarget & {
  operation: string; pageId?: string; layout: PenpotLayout
  version: number; lifecycleRevision: number; previousOperation?: string
}
type VisualDraft = { layout: PenpotLayout; revision: VisualRevision }

/** Reads the saved iteration independently of any earlier delivery design. */
export function useFeatureVisual(projectId: string, featureId: string, enabled = true) {
  const path = `/api/v1/projects/${projectId}/features/${featureId}/visual-design`
  const key = [...featureRegistryKey(projectId), 'visual-design', featureId] as const
  const query = useQuery({ queryKey: key, enabled, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<VisualDesign>(path, { signal }) })
  return { query, path, key }
}

/** Keeps provider requests separate from review and browser recovery state. */
export function useFeatureVisualActions(visual: ReturnType<typeof useFeatureVisual>, handlers: {
  onGenerated: (layout: PenpotLayout, revision: VisualRevision) => void
  onPreviewSaved: () => void
  onCreated: () => void
}) {
  const { path, key } = visual
  const cache = useQueryClient()
  const check = useMutation({ mutationFn: (target: VisualTarget) =>
    featureDeliveryRequest<VisualDestination>(`${path}/destination`, deliveryPost(target)) })
  const generate = useMutation({ mutationFn: ({ revision, provider, notes, penpotUrl }: { revision: VisualRevision; provider: VisualProvider; notes: string; penpotUrl?: string }) =>
    featureDeliveryRequest<PenpotLayout>(`${path}/generate`, deliveryPost({ allowIbm: true, provider, notes, penpotUrl,
      version: revision.version, lifecycleRevision: revision.lifecycleRevision, previousOperation: revision.operation })),
    onSuccess: (layout, { revision }) => handlers.onGenerated(layout, revision),
  })
  const savePreview = useMutation({ mutationFn: ({ layout, revision }: VisualDraft) =>
    featureDeliveryRequest(`${path}/preview`, deliveryPost({ layout, version: revision.version,
      lifecycleRevision: revision.lifecycleRevision, previousOperation: revision.operation }), true),
    onSuccess: async () => {
      await cache.invalidateQueries({ queryKey: key, exact: true })
      handlers.onPreviewSaved()
    },
  })
  const create = useMutation({ mutationFn: (approved: VisualReview) =>
    featureDeliveryRequest<Frame>(`${path}/create`, deliveryPost({ ...approved, approved: true })),
    onSuccess: async () => {
      handlers.onCreated()
      await cache.invalidateQueries({ queryKey: key, exact: true })
    },
  })
  return { check, generate, savePreview, create }
}
