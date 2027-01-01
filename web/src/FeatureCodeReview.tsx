import { type FormEvent, type ReactNode, useId, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { Badge, Icon, Spinner } from './WorkspaceUi'
import { backendChecks, frontendChecks } from './featureDeliveryState'

function readChanges(diff: string) {
  return diff.split(/(?=^diff --git )/m).filter(part => part.trim()).map((part, index) => {
    const lines = part.replace(/\r?\n$/, '').split(/\r?\n/)
    const header = lines[0]
    const path = header.startsWith('diff --git ')
      ? header.match(/ b\/(.+)$/)?.[1] ?? header.slice('diff --git '.length)
      : 'Patch details'
    let inHunk = false
    let added = 0
    let removed = 0
    const rows = lines.map(text => {
      if (text.startsWith('@@')) {
        inHunk = true
        return { text, kind: 'hunk' }
      }
      if (inHunk && text.startsWith('+')) { added++; return { text, kind: 'added' } }
      if (inHunk && text.startsWith('-')) { removed++; return { text, kind: 'removed' } }
      return { text, kind: inHunk ? 'context' : 'meta' }
    })
    return { index, path, rows, added, removed }
  })
}

export type TestedChange = { repository: string; base: string; head: string; diff: string }

/** Keeps the exact tested patch visible next to the target and its approval action. */
export function FeatureCodeReview({ title, description, tested, branch, checksPassed, onDismiss, action, context, children }: {
  title: string; description: string; tested: TestedChange; branch?: string; checksPassed: boolean
  onDismiss: () => void; context?: ReactNode; children?: ReactNode
  action?: { label: string; pendingLabel: string; pending: boolean; disabled?: boolean; note: string; onApprove: () => void }
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const heading = useRef<HTMLHeadingElement>(null)
  const code = useRef<HTMLPreElement>(null)
  const id = useId()
  const files = useMemo(() => readChanges(tested.diff), [tested.diff])
  const [selected, setSelected] = useState(0)
  const file = files[selected] ?? files[0]
  const pending = action?.pending ?? false

  useLayoutEffect(() => {
    const element = dialog.current
    if (!element) return
    const trigger = document.activeElement
    element.showModal()
    heading.current?.focus()
    return () => {
      element.close()
      if (trigger instanceof HTMLElement && trigger.isConnected) trigger.focus({ preventScroll: true })
    }
  }, [])

  useLayoutEffect(() => {
    code.current?.scrollTo(0, 0)
  }, [file])

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (action && !pending && !action.disabled) action.onApprove()
  }

  return <dialog ref={dialog} className="feature-review-dialog" aria-labelledby={`${id}-title`} aria-describedby={`${id}-description`}
    onCancel={event => { event.preventDefault(); if (!pending) onDismiss() }}>
    <form className="feature-review-frame" onSubmit={submit}>
      <header className="feature-review-header">
        <div className="wizard-card-heading"><span className="icon-tile"><Icon name="code" /></span><div>
          <p className="eyebrow">Feature delivery / Code review</p>
          <h2 id={`${id}-title`} ref={heading} tabIndex={-1}>{title}</h2>
          <p id={`${id}-description`}>{description}</p>
        </div></div>
        <button className="icon-button" type="button" aria-label="Close code review" disabled={pending} onClick={onDismiss}><Icon name="close" /></button>
      </header>
      <div className="feature-review-body">
        {children ? <div className="feature-review-messages">{children}</div> : null}
        <div className="feature-review-layout">
          <section className="wizard-card feature-review-files" aria-label="Changed files">
            <h3><Icon name="file" /> Changed files <span>{files.length}</span></h3>
            {files.length ? <ul aria-label="Changed files">{files.map(item => <li key={item.index}>
              <button type="button" aria-current={file?.index === item.index ? 'true' : undefined} aria-controls={`${id}-diff`}
                onClick={() => setSelected(item.index)}>
                <code>{item.path}</code>
                <span className="diff-stats">
                  <span aria-label={`${item.added} additions`}>+{item.added}</span>
                  <span aria-label={`${item.removed} deletions`}>−{item.removed}</span>
                </span>
              </button>
            </li>)}</ul> : <p className="secondary">No patch is available.</p>}
          </section>
          <section className="feature-review-patch" aria-labelledby={`${id}-diff-title`}>
            <div className="feature-review-patch-heading"><div>
              <p className="eyebrow">Unified diff</p><h3 id={`${id}-diff-title`} aria-live="polite"><code>{file?.path ?? 'No patch available'}</code></h3>
            </div>{checksPassed ? <div className="delivery-checks" role="group" aria-label="Check results">
              <Badge tone="good">{backendChecks}: Passed</Badge><Badge tone="good">{frontendChecks}: Passed</Badge>
            </div> : null}</div>
            <pre id={`${id}-diff`} ref={code} className="delivery-diff" tabIndex={0} aria-labelledby={`${id}-diff-title`}>
              <code>{file?.rows.map((line, index) => <span key={index} className={line.kind}>{line.text || ' '}{'\n'}</span>)}</code>
            </pre>
          </section>
          <aside className="wizard-card feature-review-target" aria-label="Delivery target">
            <h3><Icon name="branch" /> Delivery target</h3>
            <dl className="delivery-target-fields">
              <div><dt>Repository</dt><dd><code>{tested.repository}</code></dd></div>
              {branch ? <div><dt>Branch</dt><dd><code>{branch}</code></dd></div> : null}
              <div><dt>Base commit</dt><dd><code>{tested.base}</code></dd></div>
              <div><dt>Tested commit</dt><dd><code>{tested.head}</code></dd></div>
            </dl>
            {context}
          </aside>
        </div>
      </div>
      <footer className="delivery-actionbar feature-review-footer">
        <p className="delivery-action-note">{action?.note ?? 'Compare the patch with the approved acceptance criteria.'}</p>
        <div className="wizard-bar-actions">
          <button type="button" className="button button-secondary" disabled={pending} onClick={onDismiss}>{action ? 'Back to delivery' : 'Close review'}</button>
          {action ? <button type="submit" className="button button-primary" aria-busy={pending} disabled={pending || action.disabled}>
            {pending ? <><Spinner small /> {action.pendingLabel}</> : <>{action.label} <Icon name="arrow" /></>}
          </button> : null}
        </div>
      </footer>
    </form>
  </dialog>
}
