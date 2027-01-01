// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Implementation failure details and an optional retry of the approved plan.
import type { Delivery } from './featureDeliveryApi'
import { summarizeFailure } from './featureDeliveryState'

/** Shows the recorded failure and offers check recovery when the caller can resume it. */
export function DeliveryFailure({ run, hasPull, canFix, pending, error, onRetry }: {
  run: NonNullable<Delivery['evidence']>['run']; hasPull: boolean; canFix: boolean
  pending: boolean; error: Error | null; onRetry: () => void
}) {
  const failure = summarizeFailure(run)
  const diagnostic = run.diagnostic
  const legacyInvalidEdit = run.message.includes('(InvalidDraft)')
  return <section className="notice error form-divider" aria-label="Implementation failure">
    <h3>{failure.label ? `Stopped at: ${failure.label}` : 'Implementation stopped'}</h3>
    <p>{diagnostic?.code === 'CodeStructure' ? diagnostic.detail
      : failure.label === 'FE (Frontend) tests' && run.message === 'The React build or frontend tests failed.'
        ? 'BA checks and the React build passed. An FE test failed.' : run.message}</p>
    {failure.test ? <p><strong>Failed test:</strong> {failure.test}</p> : null}
    {failure.location ? <p><code>{failure.location}</code></p> : null}
    {failure.excerpt ? <pre className="delivery-diff" tabIndex={0}>{failure.excerpt}</pre> : null}
    {diagnostic || legacyInvalidEdit ? <details className="form-divider">
      <summary>View failure details</summary>
      {diagnostic ? <>
        <p><code>{diagnostic.code}</code>{diagnostic.elapsedMs != null ? ` · ${(diagnostic.elapsedMs / 1000).toFixed(1)} s` : ''}</p>
        {diagnostic.code !== 'CodeStructure' ? <p>{diagnostic.detail}</p> : null}
        <p>{diagnostic.nextStep}</p>
      </> : <p>This earlier run recorded only that IBM returned an edit Prism could not validate. It did not record which validation rule failed. A new attempt can report that detail.</p>}
    </details> : null}
    {!hasPull ? <p>Prism did not open a pull request for this run.</p> : null}
    {canFix ? <div className="button-row">
      <button type="button" className="button button-primary" aria-busy={pending} disabled={pending}
        onClick={onRetry}>{pending ? 'Queuing fix…' : 'Fix and rerun checks'}</button>
      <span>Uses the failed check and approved plan to guide the fix. The same checks run again before publishing is available.</span>
    </div> : null}
    {error ? <p role="alert">{error.message}</p> : null}
  </section>
}
