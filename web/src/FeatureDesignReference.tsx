// Documentation V2.0/04-design-si-livrare.md. Attach a project design link without a provider write.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import type { useFeatureVisual, VisualProvider, VisualRevision } from './featureVisualApi'
import { CreateDialog } from './WorkspaceUi'

/** One of the project links saved in Connections. */
export type SavedDesignLink = { id: string; provider: string; sourceUrl: string }

/** Lets the operator choose an existing link or explicitly enter another one. */
export function FeatureDesignReference({ source, revision, saved, loading, unavailable, projectId, disabled }: {
  source: ReturnType<typeof useFeatureVisual>; revision: VisualRevision; saved: SavedDesignLink[]
  loading: boolean; unavailable: boolean; projectId: string; disabled: boolean
}) {
  const id = useId()
  const cache = useQueryClient()
  const [open, setOpen] = useState(false)
  const [selection, setSelection] = useState<string>()
  const [provider, setProvider] = useState<VisualProvider>('Figma')
  const [url, setUrl] = useState('')
  const selected = selection ?? saved[0]?.id ?? ''
  const selectedLink = saved.find(link => link.id === selected)
  const attach = useMutation({
    mutationFn: () => featureDeliveryRequest(`${source.path}/reference`, deliveryPost({ version: revision.version,
      lifecycleRevision: revision.lifecycleRevision, previousOperation: revision.operation,
      ...(selectedLink ? { selectionId: selectedLink.id } : { provider, url: url.trim() }),
    })),
    onSuccess: async () => {
      setOpen(false)
      await cache.invalidateQueries({ queryKey: source.key, exact: true })
    },
  })

  return <div className="form-divider">
    <button type="button" className="button button-secondary" disabled={disabled || attach.isPending} aria-haspopup="dialog"
      onClick={() => { attach.reset(); setOpen(true) }}>Attach existing design</button>
    {open ? <CreateDialog title="Attach existing design" description="Choose a design link saved in this project, or enter a different link."
      submitLabel="Attach design" pendingLabel="Attaching…" pending={attach.isPending} submitIcon={false} error={attach.error}
      submitDisabled={!selectedLink && (selected !== '' || !url.trim())} onDismiss={() => setOpen(false)}
      onSubmit={event => { event.preventDefault(); attach.mutate() }}>
      <div className="feature-design-fields">
        <div className="form-field"><label htmlFor={`${id}-saved`}>Saved project design</label>
          <select id={`${id}-saved`} value={selected} onChange={event => setSelection(event.target.value)}>
            {saved.map(link => <option key={link.id} value={link.id}>{link.provider === 'Figma' ? 'Figma' : 'Penpot'} · {link.sourceUrl}</option>)}
            <option value="">Paste a different link</option>
          </select></div>
        {selectedLink ? <p><a href={selectedLink.sourceUrl} target="_blank" rel="noreferrer">Open selected design</a></p> : <>
          {loading ? <p role="status">Loading saved project links…</p> : unavailable || !saved.length ?
            <p>{unavailable ? 'Saved links could not be loaded.' : 'No design links are saved for this project yet.'}{' '}
              <Link to={`/projects/${projectId}/connections?settings=1`}>Connections</Link></p> : null}
          <div className="form-field"><label htmlFor={`${id}-provider`}>Provider</label>
            <select id={`${id}-provider`} value={provider} onChange={event => setProvider(event.target.value === 'Figma' ? 'Figma' : 'PenpotLocal')}>
              <option value="Figma">Figma</option><option value="PenpotLocal">Penpot</option>
            </select></div>
          <div className="form-field"><label htmlFor={`${id}-url`}>Design link</label>
            <input id={`${id}-url`} type="url" value={url} maxLength={2048} required onChange={event => setUrl(event.target.value)} /></div>
        </>}
      </div>
    </CreateDialog> : null}
  </div>
}
