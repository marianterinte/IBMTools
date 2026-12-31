// Spec: ADR-33. Render the same bounded design data shown before an approved write or model call.
import { useId, useLayoutEffect, useRef, useState } from 'react'
import './FeatureDelivery.css'

export type PenpotLayout = { width: number; height: number; background: string; layers: {
  kind: 'rect' | 'text' | 'asset'; x: number; y: number; width: number; height: number; color: string; radius?: number; text?: string; fontSize?: number
  assetId?: string; colorToken?: string
}[] }

/** Displays a reviewable layout; editor assets stay in Penpot and appear as labeled placeholders here. */
export function PenpotLayoutPreview({ layout, label, expanded = false }: { layout: PenpotLayout; label: string; expanded?: boolean }) {
  return <svg role="img" aria-label={label} viewBox={`0 0 ${layout.width} ${layout.height}`}
    style={expanded ? { display: 'block', width: '100%', height: '100%' }
      : { display: 'block', width: '100%', height: 'auto', aspectRatio: `${layout.width} / ${layout.height}`, maxHeight: 480 }}>
    <rect width="100%" height="100%" fill={layout.background} />
    {layout.layers.map((layer, index) => layer.kind === 'rect'
      ? <rect key={index} x={layer.x} y={layer.y} width={layer.width} height={layer.height} fill={layer.color} rx={layer.radius} />
      : layer.kind === 'asset' ? <g key={index}><title>Penpot asset {layer.assetId}</title>
        <rect x={layer.x} y={layer.y} width={layer.width} height={layer.height} fill={layer.color} stroke="currentColor" strokeDasharray="4 4" />
        {layer.width >= 84 && layer.height >= 25 ? <text x={layer.x + 6} y={layer.y + 16} fontSize={11} fill="currentColor">Penpot asset</text> : null}</g>
        : <text key={index} x={layer.x} y={layer.y} dominantBaseline="hanging" fontSize={layer.fontSize} fill={layer.color}>{layer.text}</text>)}
  </svg>
}

/** Shows the bounded snapshot at full viewport size without embedding the Penpot editor. */
export function PenpotPreviewControls({ layout, title, url, provider = 'Penpot', saved = false }: {
  layout: PenpotLayout; title: string; url?: string; provider?: 'Figma' | 'Penpot'; saved?: boolean
}) {
  const [open, setOpen] = useState(false)
  const dialog = useRef<HTMLDialogElement>(null)
  const trigger = useRef<HTMLButtonElement>(null)
  const id = useId()
  useLayoutEffect(() => {
    const node = dialog.current
    if (!open || !node) return
    node.showModal()
    const button = trigger.current
    return () => { node.close(); button?.focus({ preventScroll: true }) }
  }, [open])

  return <>
    <button ref={trigger} type="button" className="button button-secondary" aria-haspopup="dialog" onClick={() => setOpen(true)}>View full screen</button>
    {open ? <dialog ref={dialog} className="feature-review-dialog penpot-preview-dialog" aria-labelledby={id}
      onCancel={event => { event.preventDefault(); setOpen(false) }}>
      <header className="feature-review-header"><div><h2 id={id}>{title}</h2><p>{url ? 'Saved Prism snapshot. Open the frame to see any later edits.' : saved ? 'Saved preview in Prism' : 'Draft only · no canvas changes yet'}</p></div>
        <div className="button-row">
          {url ? <a className="button button-secondary" href={url} target="_blank" rel="noreferrer">Open frame in {provider}</a> : null}
          <button type="button" className="button button-primary" onClick={() => setOpen(false)}>Close preview</button>
        </div>
      </header>
      <div className="penpot-preview-canvas"><PenpotLayoutPreview layout={layout} label={title} expanded /></div>
    </dialog> : null}
  </>
}
