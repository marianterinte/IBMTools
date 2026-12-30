// Spec: Documentation V2.0/04-design-si-livrare.md. Delivery commands and cache updates.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { appPreviewKey } from './appPreviewApi'
import { deliveryPost, deliverySourceKey, featureDeliveryKey, featureDeliveryPath, featureDeliveryRequest, featurePublishKey, type Delivery } from './featureDeliveryApi'
import type { mergeTarget } from './featureDeliveryState'

/** Publication and board updates have different reviewed inputs. */
type PublishCommand = { mode: 'publish'; base: string; head: string } |
  { mode: 'board'; base: string; head?: string; boardColumn: string; boardUrl: string }

/** Caches successful commands, invalidates provider observations, and leaves dialog transitions to the caller. */
export function useFeatureDeliveryActions({ projectId, featureId, onReviewed, onPublished, onMerged }: {
  projectId: string; featureId: string
  onReviewed: (result: Delivery) => void
  onPublished: (result: Delivery, mode: PublishCommand['mode']) => void
  onMerged: () => void
}) {
  const cache = useQueryClient()
  const key = featureDeliveryKey(projectId, featureId)
  const sourceKey = deliverySourceKey(projectId, featureId)
  const path = featureDeliveryPath(projectId, featureId)

  /** An older poll must not overwrite the newer authoritative command result. */
  async function saveDelivery(result: Delivery) {
    await cache.cancelQueries({ queryKey: key, exact: true })
    cache.setQueryData(key, result)
  }

  const resume = useMutation({
    mutationFn: (base: string) => featureDeliveryRequest(`${path}/resume`, deliveryPost({ approved: true, base })),
    onSettled: () => { void cache.invalidateQueries({ queryKey: key, exact: true }) },
  })
  const review = useMutation({
    mutationFn: () => featureDeliveryRequest<Delivery>(`${path}/review`, { method: 'POST' }),
    onSuccess: async result => {
      await saveDelivery(result)
      onReviewed(result)
    },
  })
  const adjust = useMutation({
    mutationFn: (input: { base: string; head: string; feedback: string }) =>
      featureDeliveryRequest(`${path}/adjust`, deliveryPost({ approved: true, ...input })),
    onSettled: () => cache.invalidateQueries({ queryKey: key, exact: true }),
  })
  const publish = useMutation({
    mutationKey: featurePublishKey(projectId, featureId),
    mutationFn: ({ mode, ...target }: PublishCommand) => featureDeliveryRequest<Delivery>(`${path}/publish`,
      deliveryPost({ approved: true, ...target, syncBoard: mode === 'board' })),
    onSuccess: async (result, { mode }) => {
      await saveDelivery(result)
      onPublished(result, mode)
      void cache.invalidateQueries({ queryKey: sourceKey })
    },
    onMutate: () => { void cache.invalidateQueries({ queryKey: key, exact: true }) },
    onSettled: () => {
      void cache.invalidateQueries({ queryKey: key, exact: true })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
    },
  })
  const merge = useMutation({
    mutationFn: ({ number, base, head }: NonNullable<ReturnType<typeof mergeTarget>>) =>
      featureDeliveryRequest<Delivery>(`${path}/merge`, deliveryPost({ approved: true, base, head, number })),
    onSuccess: async result => {
      await saveDelivery(result)
      onMerged()
      void cache.invalidateQueries({ queryKey: appPreviewKey(projectId), exact: true })
      void cache.invalidateQueries({ queryKey: sourceKey })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
    },
    onError: () => { void cache.invalidateQueries({ queryKey: [...sourceKey, 'pull'] }) },
  })
  const reconcile = useMutation({
    mutationFn: () => featureDeliveryRequest<Delivery>(`${path}/reconcile`, { method: 'POST' }),
    onSuccess: async result => {
      await saveDelivery(result)
      void cache.invalidateQueries({ queryKey: sourceKey })
    },
  })
  return { resume, review, adjust, publish, merge, reconcile }
}
