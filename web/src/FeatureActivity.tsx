// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Shows active work without estimating a completion percentage.
import './FeatureDelivery.css'

export function FeatureActivity({ title, detail, steps, current = 0 }: { title: string; detail: string; steps?: string[]; current?: number }) {
  return <div className="feature-activity">
    <div className="feature-activity-header" role="status"><span className="feature-activity-spinner" aria-hidden="true" />
      <div><strong>{title}</strong><p>{detail}</p></div>
    </div>
    <div className="feature-activity-track" role="progressbar" aria-label={title}><span /></div>
    {steps ? <ol className="feature-activity-steps" aria-label="Delivery stages">{steps.map((step, index) =>
      <li key={step} aria-current={index === current ? 'step' : undefined} data-stage={index < current ? 'done' : undefined}>
        <span aria-hidden="true">{index < current ? '✓' : index + 1}</span>{step}
      </li>)}</ol> : null}
  </div>
}
