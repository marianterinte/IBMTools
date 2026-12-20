// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Shows active work without estimating a completion percentage.
import './FeatureDelivery.css'
import { useEffect, useState } from 'react'

export function FeatureActivity({ title, detail, steps, current = 0, waitingHint }: {
  title: string; detail: string; steps?: string[]; current?: number; waitingHint?: string
}) {
  const [longWait, setLongWait] = useState(false)
  useEffect(() => {
    if (!waitingHint) return
    const timer = window.setTimeout(() => setLongWait(true), 9_000)
    return () => window.clearTimeout(timer)
  }, [waitingHint])
  return <div className="feature-activity">
    <div className="feature-activity-header" role="status"><span className="feature-activity-spinner" aria-hidden="true" />
      <div><strong>{title}</strong><p>{detail}</p>{longWait && waitingHint ? <p>{waitingHint}</p> : null}</div>
    </div>
    <div className="feature-activity-track" role="progressbar" aria-label={title}><span /></div>
    {steps ? <ol className="feature-activity-steps" aria-label="Delivery stages">{steps.map((step, index) =>
      <li key={step} aria-current={index === current ? 'step' : undefined} data-stage={index < current ? 'done' : undefined}>
        <span aria-hidden="true">{index < current ? '✓' : index + 1}</span>{step}
      </li>)}</ol> : null}
  </div>
}
