import { useMutation, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId, useState } from 'react'
import { Link } from 'react-router'
import { credentialInputType } from './credentialInput'
import { penpotApi as api, penpotCardStatus, penpotRequest as request, penpotStatusKey as statusKey, type PenpotStatus as Status, type usePenpotStatus } from './penpotLocalApi'
import { ProviderSourceLinks } from './ProviderConnections'
import { Badge, Icon, type ProjectOption } from './WorkspaceUi'
import { featureDeliveryRequest } from './featureDeliveryApi'
import type { DeliveryProject } from './ProjectDelivery'

const penpotUrl = 'http://127.0.0.1:9001/'
type FileDetails = { name: string; pages?: number | null; shapes?: number | null; components?: number | null; revision?: number | null }
type Observation = { status: string; file?: FileDetails | null; detailStatus?: string | null }
type CanvasDestination = { status: string; url?: string; fileName?: string; pageName?: string }

/** Describes the state of the editor connection independently of the API token. */
function canvasStatus(status: string) {
  switch (status) {
    case 'Ready': return 'Plugin conectat la pagina din editor.'
    case 'PluginNotConnected': return 'Contul și editorul se verifică separat. Serviciul local răspunde, dar pluginul nu e conectat într-un fișier Penpot deschis. Urmează pașii de mai sus pentru a permite salvarea unui frame.'
    case 'MultipleSessions': return 'Lasă conectat prin MCP doar tabul cu pagina dorită.'
    case 'EditorRequired': return 'Deschide un fișier de design în tabul Penpot conectat.'
    case 'OutsideDesignSpace': return 'Editorul conectat are deschis un fișier din alt proiect Penpot.'
    case 'McpUnavailable': return 'Serverul local Penpot MCP nu răspunde.'
    case 'ConnectPenpotAccount':
    case 'TeamUnverified': return 'Verifică în această pagină contul Penpot; Prism are nevoie de el pentru a confirma echipa fișierului.'
    default: return 'Prism nu a putut verifica pagina conectată. Verifică din nou destinația.'
  }
}

function statusText(status: string) {
  switch (status) {
    case 'Ready': return 'Disponibil'
    case 'Partial': return 'Date parțiale'
    case 'TokenRequired': return 'Conectează mai întâi contul Penpot'
    case 'SignInRequired': return 'Token invalid sau expirat'
    case 'NotAccessible': return 'Fișierul nu există sau contul nu are acces'
    case 'RateLimited': return 'Prea multe cereri către Penpot'
    case 'TimedOut': return 'Penpot nu a răspuns la timp'
    case 'InvalidResponse': return 'Răspuns Penpot neașteptat'
    default: return 'Penpot nu este disponibil. Verifică instanța locală.'
  }
}

export function PenpotLocalPanel({ status, projectId, projects, projectsLoading, expanded, space, canManageProject }: {
  status: ReturnType<typeof usePenpotStatus>; projectId?: string; projects?: ProjectOption[]; projectsLoading?: boolean; expanded: boolean
  space?: { url?: string | null; canvasUrl?: string | null }; canManageProject?: boolean
}) {
  const id = useId()
  const cache = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [saving, setSaving] = useState(false)
  const [notice, setNotice] = useState<{ text: string; error?: boolean }>()
  const state = status.data
  const connected = penpotCardStatus(status).tone === 'good'
  const canCheckFile = Boolean(state?.configured && state.state !== 'SignInRequired' && !status.isError)
  const connection = useMutation({
    mutationFn: (action: 'refresh' | 'disconnect') => request<Status>(`${api}/${action}`, { method: 'POST' }),
    onSuccess: async (result, action) => {
      await cache.cancelQueries({ queryKey: statusKey, exact: true })
      cache.setQueryData(statusKey, result)
      setNotice(action === 'disconnect' ? { text: 'Contul a fost deconectat pe acest PC. Linkurile au rămas salvate.' }
        : result.connected ? { text: 'Penpot a confirmat autentificarea.' } : { text: statusText(result.state), error: true })
    },
  })
  const read = useMutation({
    mutationFn: ({ selectionId }: { selectionId: string; credentialVersion: string }) => request<Observation>(
      `/api/v1/projects/${encodeURIComponent(projectId ?? '')}/penpot-local/${encodeURIComponent(selectionId)}/inspect`, { method: 'POST' }),
    onSettled: async () => { await cache.invalidateQueries({ queryKey: statusKey, exact: true }) },
  })
  const canvas = useMutation({
    mutationFn: (id: string) => featureDeliveryRequest<CanvasDestination>(
      `/api/v1/projects/${encodeURIComponent(id)}/feature-briefs/penpot/destination`, { method: 'POST' }),
  })
  const canvasResult = canvas.variables === projectId && canvas.isSuccess ? canvas.data : undefined
  const busy = saving || connection.isPending || read.isPending
  const fileResult = canCheckFile && read.variables?.credentialVersion === state?.version ? read.data : undefined

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || !state?.canEdit) return
    const form = event.currentTarget
    const token = String(new FormData(form).get('token') ?? '').trim()
    form.reset()
    setSaving(true)
    setNotice(undefined)
    connection.reset()
    try {
      // Submit directly, without retaining the PAT in a query cache or in browser storage.
      const result = await request<Status>(`${api}/credentials`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ token }),
      })
      await cache.cancelQueries({ queryKey: statusKey, exact: true })
      cache.setQueryData(statusKey, result)
      read.reset()
      setEditing(false)
      setNotice({ text: 'Token verificat și salvat pe acest PC.' })
    } catch (error) {
      setNotice({ text: error instanceof Error ? error.message : 'Tokenul nu a putut fi salvat.', error: true })
    } finally { setSaving(false) }
  }

  return <>
    <p>{connected ? 'Contul Penpot a fost verificat prin API. Sesiunea MCP din editor se verifică separat.'
      : state?.state === 'SignInRequired' ? 'Penpot nu mai acceptă tokenul salvat. Verifică sau înlocuiește tokenul.'
        : state?.configured ? 'Tokenul este salvat. Prism va reîncerca automat verificarea API dacă serviciul nu răspunde.'
          : 'Conectează contul Penpot înainte de a verifica un fișier.'}</p>
    <p className="secondary"><strong>Cont comun pe acest PC.</strong> Global și This project afișează aceeași conectare. Linkurile către design se salvează separat în fiecare proiect.</p>
    <div className="button-row">
      {state?.canEdit ? <button type="button" className={`button ${state.configured ? 'button-secondary' : 'button-primary'}`} disabled={busy}
        aria-expanded={editing} aria-controls={`${id}-setup`} onClick={() => setEditing(!editing)}>{state.configured ? 'Înlocuiește tokenul' : 'Conectează Penpot'}</button> : null}
      {state?.configured ? <button type="button" className="button button-secondary" aria-busy={connection.isPending && connection.variables === 'refresh'} disabled={busy}
        onClick={() => { setNotice(undefined); connection.mutate('refresh') }}><Icon name="refresh" /> Verifică conexiunea</button> : null}
      {state?.canEdit && (state.configured || state.unreadable) ? <button type="button" className="button button-secondary" aria-busy={connection.isPending && connection.variables === 'disconnect'} disabled={busy}
        onClick={() => {
          if (!window.confirm('Deconectezi Penpot pentru toate proiectele de pe acest PC? Linkurile salvate nu vor fi șterse.')) return
          setNotice(undefined)
          read.reset()
          connection.mutate('disconnect')
        }}>Deconectează pe acest PC</button> : null}
      <a className="text-link" href={space?.url ?? penpotUrl} target="_blank" rel="noopener noreferrer">{space?.url ? 'Deschide proiectul în Penpot' : 'Deschide Penpot'} <Icon name="arrow" /></a>
    </div>
    {state?.checkedAt ? <p className="secondary">Ultima verificare: {new Date(state.checkedAt).toLocaleString('ro-RO')}</p> : null}
    {state && !state.canEdit ? <p className="notice">Salvarea tokenului necesită stocarea protejată Windows.</p> : null}
    <div className="notice mcp-setup" id={`${id}-setup`} hidden={!editing || !expanded || !state?.canEdit}>
      {editing && expanded && state?.canEdit ? <form method="post" autoComplete="off" onSubmit={event => void save(event)}>
        <h3>Token personal Penpot (PAT)</h3>
        <p>Creează tokenul în Penpot: <strong>Your account → Integrations → Personal access tokens</strong>. Prism îl verifică înainte de salvare și îl păstrează criptat pe acest calculator.</p>
        <div className="form-field"><label htmlFor={`${id}-token`}>Token de acces Penpot</label>
          <input id={`${id}-token`} name="token" className="masked-credential" type={credentialInputType()} autoComplete="off"
            autoCapitalize="off" spellCheck={false} required minLength={16} maxLength={4096} disabled={busy} />
        </div>
        <button type="submit" className="button button-primary" aria-busy={saving} disabled={busy}>{saving ? 'Se verifică…' : 'Salvează și conectează'}</button>
      </form> : null}
    </div>
    {status.error || connection.error ? <p className="notice error" role="alert">{(connection.error ?? status.error)?.message}</p> : null}
    {notice ? <p className={`notice${notice.error ? ' error' : ''}`} role={notice.error ? 'alert' : 'status'}>{notice.text}</p> : null}
    {projectId && expanded && space?.url ? <PenpotProjectCanvas projectId={projectId} space={space} canManage={canManageProject === true} /> : null}
    {projectId && expanded ? <details className="form-divider" open={!space?.canvasUrl || undefined}>
      <summary>Penpot MCP · conexiunea opțională la editor</summary>
      {space?.canvasUrl ? <p>Salvarea unui frame generat în fișierul de design al proiectului folosește tokenul deja salvat. Pluginul este necesar doar pentru citirea designului din editor sau pentru schițe care folosesc componente, imagini ori tokeni din biblioteca Penpot.</p> : null}
      <p className="secondary">Deschide fișierul și pagina în editorul Penpot, apoi alege <strong>Plugins (Ctrl+Alt+P)</strong>. Dacă pluginul lipsește, introdu <code>http://localhost:4400/manifest.json</code> în <strong>Write a plugin URL</strong> și alege <strong>Install → Allow</strong>. În <strong>Penpot MCP Plugin</strong>, apasă <strong>Open → Connect MCP Server</strong>. Prism detectează automat pagina când e conectat un singur tab.</p>
      <button type="button" className="button button-secondary" aria-busy={canvas.isPending} disabled={canvas.isPending} onClick={() => canvas.mutate(projectId)}>
        <Icon name="refresh" /> {canvas.isPending ? 'Se verifică…' : 'Verifică pluginul MCP'}
      </button>
      {canvas.error ? <p className="notice error" role="alert">{canvas.error.message}</p> : null}
      {canvasResult ? <div className="notice" role="status">
        <p>{canvasStatus(canvasResult.status)}</p>
        {canvasResult.status === 'Ready' && canvasResult.url ? <>
          <p><a href={canvasResult.url} target="_blank" rel="noreferrer">{canvasResult.fileName} / {canvasResult.pageName}</a></p>
          <p>Dreptul de editare se verifică atunci când aprobi crearea unui frame.</p>
        </> : null}
      </div> : null}
    </details> : null}
    {!projectId && expanded ? <PenpotProjectPicker projects={projects} loading={projectsLoading} /> : null}
    {projectId && expanded ? <details className="form-divider" open={!space?.url || undefined}>
      <summary>Fișiere de referință suplimentare</summary>
      <ProviderSourceLinks projectId={projectId} provider="PenpotLocal" active={expanded}
        onRemoved={selectionId => { if (read.variables?.selectionId === selectionId) read.reset() }}
         renderReadCheck={selectionId => <button type="button" className="button button-secondary" aria-busy={read.isPending && read.variables?.selectionId === selectionId} disabled={busy || !canCheckFile}
          onClick={() => { if (state) read.mutate({ selectionId, credentialVersion: state.version }) }}>
          <Icon name="refresh" /> {read.isPending && read.variables?.selectionId === selectionId ? 'Se citește…' : 'Verifică fișierul'}</button>} />
       {!canCheckFile ? <p className="secondary">Poți salva un link oricând. Pentru verificarea fișierului, Prism are nevoie de un token Penpot acceptat.</p> : null}
      {read.error ? <p className="notice error" role="alert">{read.error.message}</p> : null}
      {read.data && !read.data.file && read.variables?.credentialVersion === state?.version ? <p className="notice error" role="alert">{statusText(read.data.status)}</p> : null}
      {fileResult?.file ? <div role="status" className="form-divider">
        <p><strong>{fileResult.file.name}</strong> <Badge>{statusText(fileResult.status)}</Badge></p>
        {fileResult.detailStatus ? <p className="secondary">{statusText(fileResult.detailStatus)}</p> : null}
        <p className="secondary">Pagini: {fileResult.file.pages ?? '—'} · Obiecte: {fileResult.file.shapes ?? '—'} · Componente: {fileResult.file.components ?? '—'} · Revizie: {fileResult.file.revision ?? '—'}</p>
      </div> : null}
    </details> : null}
  </>
}

function PenpotProjectCanvas({ projectId, space, canManage }: {
  projectId: string; space: { url?: string | null; canvasUrl?: string | null }; canManage: boolean
}) {
  const id = useId()
  const cache = useQueryClient()
  const [fileUrl, setFileUrl] = useState('')
  const save = useMutation({
    mutationFn: (url?: string) => featureDeliveryRequest<DeliveryProject>(`/api/v1/projects/${projectId}/setup/penpot-canvas`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ fileUrl: url }),
    }),
    onSuccess: project => {
      cache.setQueryData(['project', projectId], project)
      setFileUrl('')
    },
  })
  return <section className="form-divider" aria-labelledby={`${id}-title`}>
    <h3 id={`${id}-title`}>Spațiul Penpot al proiectului</h3>
    <p className="record-text"><a href={space.url ?? undefined} target="_blank" rel="noreferrer">{space.url}</a></p>
    {space.canvasUrl ? <p className="record-text"><a href={space.canvasUrl} target="_blank" rel="noreferrer">Deschide fișierul de design</a></p>
      : canManage ? <button type="button" className="button button-primary" aria-busy={save.isPending && save.variables === undefined} disabled={save.isPending} onClick={() => save.mutate(undefined)}>Pregătește fișierul de design</button> : null}
    <p className="secondary">Acesta este spațiul comun. Fiecare feature salvat în Penpot are propriul link către frame. Schimbarea fișierului implicit nu mută frame-urile deja salvate.</p>
    {canManage ? <details><summary>Alege alt fișier din acest proiect Penpot</summary>
      <form onSubmit={event => { event.preventDefault(); if (fileUrl.trim() && !save.isPending) save.mutate(fileUrl.trim()) }}>
        <div className="form-field"><label htmlFor={id}>Link fișier Penpot implicit</label>
          <input id={id} type="url" required maxLength={2048} value={fileUrl} onChange={event => setFileUrl(event.target.value)} disabled={save.isPending} /></div>
        <button className="button button-secondary" type="submit" aria-busy={save.isPending && save.variables !== undefined} disabled={save.isPending}>Salvează fișierul implicit</button>
      </form>
    </details> : null}
    {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
  </section>
}

function PenpotProjectPicker({ projects, loading }: { projects?: ProjectOption[]; loading?: boolean }) {
  const id = useId()
  const [selected, setSelected] = useState('')
  const project = projects?.length === 1 ? projects[0] : projects?.find(entry => entry.id === selected)
  return <section className="form-divider">
    <h3>Adaugă un fișier într-un proiect</h3>
    <p className="secondary">Deschide proiectul Prism în care vrei să salvezi linkul către design.</p>
    {loading ? <p role="status">Se încarcă proiectele…</p> : projects?.length ? <div className="button-row">
      {projects.length > 1 ? <><label htmlFor={id} className="visually-hidden">Proiect Prism</label>
        <select id={id} value={project?.id ?? ''} onChange={event => setSelected(event.target.value)}>
          <option value="">Alege proiectul</option>{projects.map(entry => <option key={entry.id} value={entry.id}>{entry.name}</option>)}
        </select></> : null}
      {project ? <Link className="button button-primary" to={`/projects/${encodeURIComponent(project.id)}/connections?provider=penpot`}>Deschide Penpot în {project.name} <Icon name="arrow" /></Link> : null}
    </div> : <Link className="text-link" to="/projects">Deschide proiectele <Icon name="arrow" /></Link>}
  </section>
}
