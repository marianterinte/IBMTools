// Spec: ADR-33. Render the same bounded design data shown before an approved write or model call.
export type PenpotLayout = { width: number; height: number; background: string; layers: {
  kind: 'rect' | 'text'; x: number; y: number; width: number; height: number; color: string; radius?: number; text?: string; fontSize?: number
}[] }

/** Displays only the supported text and rectangles from the reviewed snapshot. */
export function PenpotLayoutPreview({ layout, label }: { layout: PenpotLayout; label: string }) {
  return <svg role="img" aria-label={label} viewBox={`0 0 ${layout.width} ${layout.height}`}
    style={{ display: 'block', width: '100%', height: 'auto', aspectRatio: `${layout.width} / ${layout.height}`, maxHeight: 480 }}>
    <rect width="100%" height="100%" fill={layout.background} />
    {layout.layers.map((layer, index) => layer.kind === 'rect'
      ? <rect key={index} x={layer.x} y={layer.y} width={layer.width} height={layer.height} fill={layer.color} rx={layer.radius} />
      : <text key={index} x={layer.x} y={layer.y} dominantBaseline="hanging" fontSize={layer.fontSize} fill={layer.color}>{layer.text}</text>)}
  </svg>
}
