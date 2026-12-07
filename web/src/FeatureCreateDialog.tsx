// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. One reviewed local create flow for manual and chat requests.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId } from 'react'
import { useNavigate } from 'react-router'
import { CreateDialog } from './WorkspaceUi'
import { saveBoardLink } from './boardLinkApi'
import { type FeatureKind } from './featureRegistry'

type Fields = { key: string; name: string; description: string; kind?: FeatureKind | null }
type SavedFeature = Fields & { id: string }

/** Reviews editable fields before using the same project-scoped create endpoint as the Explorer. */
export function FeatureCreateDialog({ projectId, draft, boardProof, onDismiss, onSaved }: {
  projectId: string; draft?: Fields; boardProof?: string; onDismiss: () => void; onSaved?: (feature: SavedFeature) => void
}) {
  const id = useId()
  const navigate = useNavigate()
  const cache = useQueryClient()
  const page = `/projects/${projectId}/features`
  const fromChat = !!draft && !!onSaved
  const create = useMutation({
    mutationFn: async (data: Fields): Promise<SavedFeature> => {
      if (boardProof) return { ...data, id: (await saveBoardLink(projectId, boardProof, { newFeature: data })).featureId }
      const response = await fetch(`/api/v1${page}`, {
        method: 'POST', cache: 'no-store', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data),
      })
      if (response.status === 409) throw new Error('A feature already uses that key.')
      if (response.status === 400) throw new Error('Check the feature key, name and description.')
      if (response.status === 404) throw new Error('Project unavailable.')
      if (!response.ok) throw new Error('The save could not be confirmed. Check Feature Explorer before retrying.')
      return response.json()
    },
    onSuccess: async (feature) => {
      await cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      onDismiss()
      if (onSaved) onSaved(feature)
      else void navigate(`${page}/${feature.id}`)
    },
  })

  /** The form submission is the explicit local save, not an approval for any tracker writes. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    create.mutate({ key: String(data.get('key')), name: String(data.get('name')), description: String(data.get('description')),
      kind: data.get('kind') === 'user-story' ? 'user-story' : 'feature' })
  }

  return <CreateDialog title={fromChat ? 'Work item execution plan' : boardProof ? 'Create feature from card' : 'Create a feature'}
    description={fromChat ? 'Check the proposed work item. Execute runs only the steps marked Ready.' : boardProof
      ? 'Review the local feature and link it to this card. Nothing is published to the tracker.' : 'Save a local record. This does not change the tracker or repository.'}
    submitLabel={fromChat ? 'Execute' : 'Create feature'} pendingLabel={fromChat ? 'Writing to PostgreSQL…' : 'Saving feature…'} pending={create.isPending} error={create.error}
    onSubmit={submit} onDismiss={onDismiss}>
    <div className="form-field"><label htmlFor={`${id}-kind`}>Type</label><select id={`${id}-kind`} name="kind" defaultValue={draft?.kind ?? 'feature'}>
      <option value="feature">Feature</option><option value="user-story">User Story</option>
    </select></div>
    <div className="field-grid">
      <div className="form-field"><label htmlFor={`${id}-name`}>Name</label><input id={`${id}-name`} name="name" required maxLength={160} defaultValue={draft?.name} /></div>
      <div className="form-field"><label htmlFor={`${id}-key`}>Key</label><input id={`${id}-key`} name="key" required maxLength={80} placeholder="e.g. dish-rating" defaultValue={draft?.key} /></div>
    </div>
    <div className="form-field"><label htmlFor={`${id}-description`}>Description <span>(optional)</span></label><textarea id={`${id}-description`} name="description" maxLength={2000} rows={4} defaultValue={draft?.description} /></div>
    {fromChat ? <ul className="compact-list" aria-label="Planned steps">
      <li><strong>Database — {create.isPending ? 'Creating…' : 'Ready'}</strong> · Create this work item in the current project.</li>
      <li><strong>GitHub — Blocked</strong> · Projects access is read-only. No issue will be created.</li>
      <li><strong>Code — Blocked</strong> · No repository runner is configured. No .NET or React files will change.</li>
    </ul> : null}
  </CreateDialog>
}
