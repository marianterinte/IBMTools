// Spec: 03_UI_UX_SPEC and 11_API_AND_EVENTS. Explicit confirmation for deleting one Prism work item.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { type Feature } from './featureRegistry'
import { CreateDialog } from './WorkspaceUi'

/** Sends only the confirmed feature ID and reviewed revision; refreshes server-backed views after success. */
export function FeatureDeleteDialog({ projectId, item, onDismiss, onDeleted }: {
  projectId: string; item: Feature; onDismiss: () => void; onDeleted: () => void
}) {
  const cache = useQueryClient()
  const kind = item.kind === 'user-story' ? 'user story' : 'feature'
  const deletion = useMutation({
    mutationFn: async () => {
      const response = await fetch(`/api/v1/projects/${projectId}/features/${item.id}`, {
        method: 'DELETE', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ confirmed: true, version: item.version }),
      }).catch(() => null)
      if (response?.status === 204) return
      if (response?.status === 404) throw new Error('This work item was not found. Reload Features to check the current list.')
      const problem = await response?.json().catch(() => null) as { title?: string } | null | undefined
      throw new Error(problem?.title ?? 'Prism could not confirm deletion. Reload Features before trying again.')
    },
    onSuccess: async () => {
      await Promise.all(['features', 'board', 'board-revision'].map(async scope => {
        const queryKey = ['project', projectId, scope]
        await cache.cancelQueries({ queryKey })
        cache.removeQueries({ queryKey, type: 'inactive' })
        await cache.invalidateQueries({ queryKey })
      }))
      onDeleted()
    },
  })
  return <CreateDialog title={`Delete ${kind}: ${item.name}?`}
    description={`Permanently remove ${item.key}, its Prism decisions, and its Prism board links from PostgreSQL. Conversations and GitHub or Azure DevOps records are not changed.`}
    destructive submitLabel={`Delete ${kind}`} pendingLabel="Deleting…" pending={deletion.isPending} error={deletion.error}
    onSubmit={event => { event.preventDefault(); deletion.mutate() }} onDismiss={onDismiss}>
    <p>Items with saved chat approvals or delivery records cannot be deleted individually.</p>
  </CreateDialog>
}
