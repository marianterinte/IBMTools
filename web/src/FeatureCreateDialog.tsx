// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. One reviewed local create flow for manual and chat requests.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId } from 'react'
import { useNavigate } from 'react-router'
import { CreateDialog } from './WorkspaceUi'

type Fields = { key: string; name: string; description: string }

/** Reviews editable fields before using the same project-scoped create endpoint as the Explorer. */
export function FeatureCreateDialog({ projectId, draft, onDismiss }: {
  projectId: string; draft?: Fields; onDismiss: () => void
}) {
  const id = useId()
  const navigate = useNavigate()
  const cache = useQueryClient()
  const page = `/projects/${projectId}/features`
  const create = useMutation({
    mutationFn: async (data: Fields): Promise<{ id: string }> => {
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
      void navigate(`${page}/${feature.id}`)
    },
  })

  /** The form submission is the explicit local save, not an approval for any tracker writes. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    create.mutate({ key: String(data.get('key')), name: String(data.get('name')), description: String(data.get('description')) })
  }

  return <CreateDialog title={draft ? 'Review feature draft' : 'Create a feature'} description="Save a local record. This does not change the tracker or repository."
    submitLabel={draft ? 'Save locally' : 'Create feature'} pendingLabel="Saving feature…" pending={create.isPending} error={create.error}
    onSubmit={submit} onDismiss={onDismiss}>
    <div className="field-grid">
      <div className="form-field"><label htmlFor={`${id}-name`}>Name</label><input id={`${id}-name`} name="name" required maxLength={160} defaultValue={draft?.name} /></div>
      <div className="form-field"><label htmlFor={`${id}-key`}>Key</label><input id={`${id}-key`} name="key" required maxLength={80} placeholder="e.g. dish-rating" defaultValue={draft?.key} /></div>
    </div>
    <div className="form-field"><label htmlFor={`${id}-description`}>Description <span>(optional)</span></label><textarea id={`${id}-description`} name="description" maxLength={2000} rows={4} defaultValue={draft?.description} /></div>
  </CreateDialog>
}
