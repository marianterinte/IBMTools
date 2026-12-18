// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Criterion evidence for the displayed commit.
import { Badge } from './WorkspaceUi'
import type { Delivery } from './featureDeliveryApi'

/** Shows the evidence for each criterion without attributing build results to untested behaviors. */
export function DeliveryCriteriaCoverage({ delivery, head }: { delivery: Delivery; head?: string }) {
  return <section className="form-divider" aria-label="Acceptance criteria coverage">
    <h3>Acceptance criteria coverage</h3>
    {delivery.proposal.acceptanceCriteria.length === 0 ? <p>No acceptance criteria were recorded.</p> :
      <ul className="compact-list">{delivery.proposal.acceptanceCriteria.map((criterion, index) => {
        const entry = delivery.criteriaCoverage?.[index]
        const current = entry?.commit == null || entry.commit === head
        const label = current ? entry?.status ?? 'Manual verification required' : 'Not verified for this commit'
        return <li key={index}><strong>{criterion}</strong><br />
          <Badge tone={label === 'Automated check passed' ? 'good' : 'neutral'}>{label}</Badge>{' '}
          {current && entry ? <span>{entry.detail}{entry.commit ? <> · <code title={entry.commit}>{entry.commit.slice(0, 12)}</code></> : null}</span> : null}</li>
      })}</ul>}
  </section>
}
