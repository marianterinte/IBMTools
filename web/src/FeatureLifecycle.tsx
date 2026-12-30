// Spec: Documentation V2.0/01-workspace.md. Local work-item lifecycle controls.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { kindLabel, type Feature } from './featureRegistry'
import { featureRecordKey, featureRegistryKey } from './featureRegistryApi'
import { Badge, CreateDialog } from './WorkspaceUi'
import { useTrackerSettings } from './projectTrackerApi'

export type LifecycleAction = 'archive' | 'restore' | 'done' | 'reopen'

const labels: Record<LifecycleAction, string> = { archive: 'Archive', restore: 'Restore', done: 'Mark done', reopen: 'Reopen' }
const descriptions: Record<LifecycleAction, string> = {
  archive: 'Move this item to Archived. Its delivery, decisions and links are kept. You can restore it later.',
  restore: 'Return this item to Prism features. Its previous Open or Done status is kept.',
  done: 'Mark this item done in Prism. This does not publish code or merge a pull request.',
  reopen: 'Return this item to Open in Prism so you can continue working on it.',
}

/** Keeps the local status visible separately from delivery evidence. */
export function FeatureStatus({ item }: { item: Feature }) {
  return <Badge tone={item.doneAt && !item.archivedAt ? 'good' : 'neutral'}>{item.archivedAt ? 'Archived' : item.doneAt ? 'Done' : 'Open'}</Badge>
}

/** Shows only actions available for the displayed lifecycle state. */
export function FeatureLifecycleActions({ item, busy, onAction }: { item: Feature; busy?: boolean; onAction: (action: LifecycleAction) => void }) {
  const actions: LifecycleAction[] = item.archivedAt ? ['restore'] : [item.doneAt ? 'reopen' : 'done', 'archive']
  return <div className="button-row">{actions.map(action => <button key={action} type="button" className="button button-secondary"
    disabled={busy} aria-haspopup="dialog" aria-label={`${labels[action]}: ${item.name}`} onClick={() => onAction(action)}>{labels[action]}</button>)}</div>
}

/** Uses the reviewed local revision, then refreshes lists and the existing detail. */
export function FeatureLifecycleDialog({ projectId, item, action, onDismiss, onChanged }: {
  projectId: string; item: Feature; action: LifecycleAction; onDismiss: () => void; onChanged: () => void
}) {
  const cache = useQueryClient()
  const tracker = useTrackerSettings(projectId)
  const syncNotice = tracker.data?.active?.autoSync && action !== 'archive' ? ' Prism will also sync this status to the active GitHub board.' : ''
  const key = featureRegistryKey(projectId)
  const change = useMutation({
    mutationFn: () => featureDeliveryRequest<Feature>(`/api/v1/projects/${projectId}/features/${item.id}/lifecycle`,
      deliveryPost({ action, confirmed: true, version: item.version, lifecycleRevision: item.lifecycleRevision ?? 0 })),
    onSuccess: async updated => {
      await cache.cancelQueries({ queryKey: key })
      cache.setQueryData(featureRecordKey(projectId, item.id), updated)
       onChanged()
       void cache.invalidateQueries({ queryKey: ['feature-tracker-sync', projectId, item.id] })
      await cache.invalidateQueries({ queryKey: key })
    },
  })
  return <CreateDialog title={`${labels[action]} ${kindLabel(item.kind).toLowerCase()}: ${item.name}?`}
    description={descriptions[action] + syncNotice} submitLabel={labels[action]} destructive={action === 'archive'}
    pendingLabel="Saving…" pending={change.isPending} error={change.error}
    onDismiss={onDismiss} onSubmit={event => { event.preventDefault(); change.mutate() }}>
    {null}
  </CreateDialog>
}
