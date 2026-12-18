// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Approved feature description and acceptance criteria.
import type { Delivery } from './featureDeliveryApi'

/** Presents the approved behavior without exposing implementation details by default. */
export function FeatureBrief({ delivery }: { delivery: Delivery }) {
  return <>
    <p className="record-text">{delivery.proposal.description}</p>
    {delivery.proposal.acceptanceCriteria.length ? <><h3>Acceptance criteria</h3>
      <ul className="compact-list">{delivery.proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul></> : null}
    {!delivery.manualBrief ? <details><summary>Original request and assumptions</summary><p className="record-text">{delivery.request}</p>
      {delivery.proposal.assumptions.length ? <ul>{delivery.proposal.assumptions.map((assumption, index) => <li key={index}>{assumption}</li>)}</ul> : null}</details> : null}
  </>
}
