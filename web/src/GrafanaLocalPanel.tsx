// ADR-36. Configure and verify the workstation's read-only Grafana MCP connection.
import { useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { credentialInputType } from './credentialInput'
import { featureDeliveryRequest } from './featureDeliveryApi'
import { grafanaPath, grafanaStatuses, grafanaStatusKey, type GrafanaStatus, type useGrafanaStatus } from './grafanaLocalApi'
import { useWorkspaceSession } from './workspaceSessionContext'

/** Keeps the token out of browser storage and mutation caches, and clears the input after submission. */
export function GrafanaLocalPanel({ status }: { status: ReturnType<typeof useGrafanaStatus> }) {
  const id = useId()
  const session = useWorkspaceSession()
  const cache = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [pendingAction, setPendingAction] = useState<'credentials' | 'refresh' | 'disconnect'>()
  const busy = pendingAction !== undefined
  const [notice, setNotice] = useState<{ text: string; error?: boolean }>()
  const current = status.data

  async function run(action: 'credentials' | 'refresh' | 'disconnect', token?: string) {
    setPendingAction(action)
    setNotice(undefined)
    try {
      const key = [...grafanaStatusKey, session?.account.id]
      const next = await featureDeliveryRequest<GrafanaStatus>(`${grafanaPath}/${action}`, action === 'credentials'
        ? { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ token }) }
        : { method: 'POST' })
      await cache.cancelQueries({ queryKey: key, exact: true })
      cache.setQueryData(key, next)
      if (action !== 'refresh') setEditing(false)
      setNotice(action === 'disconnect' ? { text: 'The local token was removed from Prism.' }
        : { text: next.state === 'Connected' ? 'Dashboard search verified through Grafana MCP.' : grafanaStatuses[next.state] ?? 'MCP could not be verified.',
          error: next.state !== 'Connected' })
    } catch (error) {
      setNotice({ text: error instanceof Error ? error.message : 'The Grafana connection could not be updated.', error: true })
    } finally { setPendingAction(undefined) }
  }

  function saveToken(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || !current?.canEdit) return
    const token = String(new FormData(event.currentTarget).get('token') ?? '').trim()
    event.currentTarget.reset()
    void run('credentials', token)
  }

  return <>
    <p>This connection is shared by projects on this workstation. Prism verifies dashboard search through the local Grafana MCP server.</p>
    <p>In Grafana, go to <strong>Administration → Users and access → Service accounts</strong>, create a <strong>Viewer</strong> service account, then choose <strong>Add service account token</strong>.</p>
    <div className="button-row">
      <a className="button button-secondary" href="http://127.0.0.1:3000/" target="_blank" rel="noreferrer">Open local Grafana</a>
      {current?.canEdit ? <button type="button" className="button button-primary" aria-expanded={editing} aria-controls={id} disabled={busy}
        onClick={() => setEditing(!editing)}>{current.configured ? 'Replace token' : 'Set up Grafana token'}</button> : null}
      {current?.configured ? <button type="button" className="button button-secondary" aria-busy={pendingAction === 'refresh'} disabled={busy} onClick={() => void run('refresh')}>Check Grafana MCP</button> : null}
      {current?.canEdit && (current.configured || current.state === 'StorageUnreadable') ? <button type="button" className="button button-secondary" aria-busy={pendingAction === 'disconnect'} disabled={busy}
        onClick={() => { if (window.confirm('Remove the Grafana token from Prism on this workstation?')) void run('disconnect') }}>Disconnect</button> : null}
    </div>
    <div id={id} hidden={!editing}>
      {editing ? <form method="post" autoComplete="off" className="notice mcp-setup" onSubmit={saveToken}>
        <div className="form-field"><label htmlFor={`${id}-token`}>Grafana service account token</label>
          <input id={`${id}-token`} name="token" className="masked-credential" type={credentialInputType()} autoComplete="off"
            autoCapitalize="off" spellCheck={false} minLength={16} maxLength={512} required disabled={busy} /></div>
        <button type="submit" className="button button-primary" aria-busy={pendingAction === 'credentials'} disabled={busy}>{pendingAction === 'credentials' ? 'Verifying…' : 'Verify and save token'}</button>
      </form> : null}
    </div>
    {current?.checkedAt ? <p className="secondary">Last checked: {new Date(current.checkedAt).toLocaleString()}</p> : null}
    {status.isError ? <p className="notice error" role="alert">Grafana settings could not be loaded.</p> : null}
    {current && !current.canEdit ? <p className="notice">Saving the token requires protected Windows storage.</p> : null}
    {notice ? <p className={`notice${notice.error ? ' error' : ''}`} role={notice.error ? 'alert' : 'status'}>{notice.text}</p> : null}
  </>
}
