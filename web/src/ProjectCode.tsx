// Spec: Documentation V2.0/04-design-si-livrare.md. Browse verified source and edit project coding rules.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { CreateDialog, Icon, PageIntro } from './WorkspaceUi'
import { ToggleSwitch } from './ToggleSwitch'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { BranchManager } from './BranchManager'

type Repository = { repository?: string; folderWritesConfigured?: boolean; snapshot: { status: string; commit?: string; truncated: boolean
  files?: { path: string; size: number; previewable: boolean }[]; excerpts?: { path: string; text: string }[] } }
type Branches = { status: string; defaultBranch?: string; items: string[]; truncated: boolean }
type FolderTarget = { repository: string; branch: string; commit: string; parent: string }
type FolderCommit = { path: string; commit: string; url: string }
type Rules = { revision: number; presets: string[]; instructions: string
  options: { id: string; label: string; instruction: string }[] }

const messages: Record<string, string> = {
  RepositoryRequired: 'Configure a GitHub repository in Delivery settings.', Changed: 'The branch advanced. Refresh to browse the new commit.',
  BranchMissing: 'This branch no longer exists. Refresh the branch list.', EmptyRepository: 'This repository has no commits yet.',
  AccessRequired: 'The configured Git credential cannot read this repository.', Busy: 'Another repository read is running. Try again shortly.',
  RepositoryAuthorization: 'Reconnect GitHub to read this private repository.', Unavailable: 'GitHub could not be reached. Refresh the repository to retry.',
  ContentHidden: 'This file may contain credentials and cannot be displayed.', FileUnavailable: 'This file is unavailable or is not supported by the text preview.',
}

class RepositoryBusy extends Error {
  constructor() { super(messages.Busy) }
}

/** Browsing can overlap an abandoned file read. Retry contention, but never retry a write. */
async function readRepository<T>(url: string, signal: AbortSignal, statusOf: (value: T) => string) {
  const value = await featureDeliveryRequest<T>(url, { signal })
  if (statusOf(value) === 'Busy') throw new RepositoryBusy()
  return value
}

const readRetry = (failures: number, error: Error) => error instanceof RepositoryBusy && failures < 3

/** Separates repository navigation from the project's agent preferences. */
export function ProjectCode({ projectId, canManage, repository }: { projectId: string; canManage: boolean; repository?: string | null }) {
  const base = `/projects/${projectId}`
  const api = `/api/v1${base}/code`
  const [params] = useSearchParams()
  const settings = params.get('tab') === 'agents'
  return <>
    <PageIntro eyebrow="Project / Code" title="Code" description="Browse the configured GitHub repository and set rules for planning, implementation, and review." />
    <nav className="connectivity-tabs" aria-label="Code tabs">
      <Link to={`${base}/code`} aria-current={settings ? undefined : 'page'}>Code</Link>
      <Link to={`${base}/code?tab=agents`} aria-current={settings ? 'page' : undefined}>Code Agents Settings</Link>
    </nav>
    {settings ? <CodeRules api={api} canManage={canManage} /> : <RepositoryBrowser api={api} projectId={projectId} settings={`${base}/details`}
      canManage={canManage} repository={repository} authorization={params.get('repositoryAuth')} />}
  </>
}

function RepositoryBrowser({ api, projectId, settings, canManage, repository, authorization }: {
  api: string; projectId: string; settings: string; canManage: boolean; repository?: string | null; authorization: string | null
}) {
  const account = useWorkspaceSession()
  const connect = useMutation({ mutationFn: async () => {
    const { authorizationUrl } = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect',
      deliveryPost({ projectId, createRepository: true, returnToCode: true }))
    const destination = new URL(authorizationUrl)
    if (destination.origin !== 'https://github.com' || destination.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    window.location.assign(destination.href)
  } })
  const [branchChoice, setBranchChoice] = useState<string>()
  const [directory, setDirectory] = useState('')
  const [selected, setSelected] = useState<NonNullable<Repository['snapshot']['files']>[number]>()
  const [filter, setFilter] = useState('')
  const [wrap, setWrap] = useState(true)
  const [folderTarget, setFolderTarget] = useState<FolderTarget>()
  const [managingBranches, setManagingBranches] = useState<{ repository: string; branches: string[]; defaultBranch?: string; truncated: boolean }>()
  const [created, setCreated] = useState<FolderCommit>()
  const branches = useQuery({ queryKey: [api, 'branches'], retry: readRetry, refetchOnWindowFocus: false, gcTime: 0,
    queryFn: ({ signal }) => readRepository<Branches>(`${api}/repository/branches`, signal, value => value.status) })
  const branchItems = branches.data?.items ?? []
  const defaultBranch = branches.data?.defaultBranch
  const branch = branchChoice && branchItems.includes(branchChoice) ? branchChoice
    : defaultBranch && branchItems.includes(defaultBranch) ? defaultBranch : branchItems[0]
  const repo = useQuery({ queryKey: [api, 'tree', branch], enabled: branches.isSuccess && branches.data.status === 'Ready',
    retry: readRetry, refetchOnWindowFocus: false, gcTime: 0,
    queryFn: ({ signal }) => readRepository<Repository>(`${api}/repository?${new URLSearchParams(branch ? { branch } : {})}`, signal, value => value.snapshot.status) })
  const snapshot = branches.data?.status === 'Ready' ? repo.data?.snapshot : undefined
  const commit = snapshot?.commit
  const file = useQuery({ queryKey: [api, 'file', branch, commit, selected?.path], enabled: Boolean(selected?.previewable && commit),
    retry: readRetry, refetchOnWindowFocus: false, gcTime: 0,
    queryFn: ({ signal }) => readRepository<Repository>(`${api}/repository?${new URLSearchParams({
      ...(branch ? { branch } : {}), commit: commit!, path: selected!.path,
    })}`, signal, value => value.snapshot.status) })
  const excerpt = file.data?.snapshot.excerpts?.[0]
  const target = repo.data?.repository ?? repository
  const github = target ? `https://github.com/${target}` : undefined
  const prefix = directory ? `${directory}/` : ''
  const files = snapshot?.files ?? []
  const folders = [...new Set(files.flatMap(item => {
    if (!item.path.startsWith(prefix)) return []
    const relative = item.path.slice(prefix.length)
    return relative.includes('/') ? [relative.split('/')[0]] : []
  }))].sort((left, right) => left.localeCompare(right))
  const search = filter.trim().toLowerCase()
  const available = files.filter(item => search ? item.path.toLowerCase().includes(search)
    : item.path.startsWith(prefix) && !item.path.slice(prefix.length).includes('/'))
  const crumbs = directory ? directory.split('/') : []
  const openDirectory = (path: string) => { setDirectory(path); setSelected(undefined); setFilter('') }
  const refresh = async () => {
    const refreshed = await branches.refetch()
    if (refreshed.data?.status === 'Ready' && branch && refreshed.data.items.includes(branch)) await repo.refetch()
  }
  const branchStatus = branches.data?.status
  const gitHubPath = selected?.path ?? directory
  const canCommit = Boolean(snapshot && canManage && account?.account.canManageWorkstation && repo.data?.folderWritesConfigured)
  return <section className="panel" aria-label="GitHub repository">
    <div className="panel-heading"><div><h2>GitHub repository</h2><p>{github ? <a href={github} target="_blank" rel="noreferrer">{target}</a> : 'No repository confirmed'}{commit ? <> · <code>{commit.slice(0, 12)}</code></> : null}</p></div>
      <div className="button-row">
        <button type="button" className="button button-secondary" disabled={branches.isFetching || repo.isFetching} onClick={() => void refresh()}><Icon name="refresh" /> Refresh repository</button>
        {canCommit && branchStatus === 'Ready' && repo.data?.repository ? <button type="button" className="button button-secondary"
          disabled={branches.isFetching} onClick={() => setManagingBranches({ repository: repo.data!.repository!, branches: branchItems,
            defaultBranch, truncated: branches.data?.truncated === true })}>Manage branches</button> : null}
        {canCommit && branch && commit && snapshot?.status === 'Ready' && repo.data?.repository ? <button type="button" className="button button-primary"
          disabled={branches.isFetching || repo.isFetching || file.isFetching} onClick={() => { setCreated(undefined); setFolderTarget({ repository: repo.data!.repository!, branch, commit, parent: directory }) }}>
          <Icon name="plus" /> New folder</button> : null}
      </div>
    </div>
    {branches.isPending || repo.isFetching && !snapshot ? <p role="status">Reading the repository…</p> : null}
    {branches.error || repo.error ? <p className="notice error" role="alert">{(branches.error ?? repo.error)?.message}</p> : null}
    {branchStatus && branchStatus !== 'Ready' ? <p className="notice" role="status">{messages[branchStatus] ?? `Branches unavailable (${branchStatus}).`}
      {branchStatus === 'RepositoryRequired' && canManage ? <> <Link to={settings}>Check project setup</Link></> : null}</p> : null}
    {[branchStatus, snapshot?.status, file.data?.snapshot.status].includes('RepositoryAuthorization') ? <div className="button-row">
      {canManage && account?.account.canManageWorkstation ? <button type="button" className="button button-primary" disabled={connect.isPending}
        onClick={() => connect.mutate()}>{connect.isPending ? 'Opening GitHub…' : 'Reconnect GitHub'}</button> : <p>Ask a project manager to reconnect GitHub.</p>}
      {authorization && authorization !== 'connected' ? <p role="status">GitHub authorization did not complete.</p> : null}
      {connect.error ? <p role="alert">{connect.error.message}</p> : null}
    </div> : null}
    {branchStatus === 'Ready' ? <div className="code-toolbar">
      <div className="form-field"><label htmlFor="code-branch">Branch</label><select id="code-branch" value={branch ?? ''}
        onChange={event => { setBranchChoice(event.target.value); openDirectory(''); setCreated(undefined) }}>
        {branchItems.map(item => <option key={item} value={item}>{item}{item === defaultBranch ? ' (default)' : ''}</option>)}
      </select></div>
      {github && commit ? <a href={`${github}/${selected ? 'blob' : 'tree'}/${commit}${gitHubPath ? `/${gitHubPath.split('/').map(encodeURIComponent).join('/')}` : ''}`}
        target="_blank" rel="noreferrer">{selected ? 'Open file in GitHub' : 'Open in GitHub'}</a> : null}
      {branches.data?.truncated ? <small>Showing up to 200 branches.</small> : null}
    </div> : null}
    {snapshot && snapshot.status !== 'Ready' ? <p className="notice" role="status">{messages[snapshot.status] ?? `Repository unavailable (${snapshot.status}).`}
      {snapshot.status === 'RepositoryRequired' && canManage ? <> <Link to={settings}>Delivery settings</Link></> : null}</p> : null}
    {created ? <p className="notice" role="status">Created <strong>{created.path}</strong> · <a href={created.url} target="_blank" rel="noreferrer">View commit {created.commit.slice(0, 12)}</a></p> : null}
    {snapshot?.status === 'Ready' && commit ? <>
      {snapshot.truncated ? <p className="secondary">Showing up to 1,500 files from this branch.</p> : null}
      <nav className="code-breadcrumbs" aria-label="Repository path">
        <button type="button" onClick={() => openDirectory('')}>{repo.data?.repository?.split('/').at(-1) ?? 'Repository'}</button>
        {crumbs.map((part, index) => <span key={crumbs.slice(0, index + 1).join('/')}>/ <button type="button"
          onClick={() => openDirectory(crumbs.slice(0, index + 1).join('/'))}>{part}</button></span>)}
        {selected ? <span>/ {selected.path.split('/').at(-1)}</span> : null}
      </nav>
      <div className="code-browser">
        <div className="form-field"><label htmlFor="code-file-filter">Filter files</label>
          <input id="code-file-filter" type="search" value={filter} placeholder="Find a file in this branch" onChange={event => setFilter(event.target.value)} />
          <ul className="code-files" aria-label="Repository files">
            {!search && directory ? <li><button type="button" onClick={() => openDirectory(crumbs.slice(0, -1).join('/'))} aria-label="Parent folder"><Icon name="back" /> ..</button></li> : null}
            {!search ? folders.map(folder => <li key={folder}><button type="button" onClick={() => openDirectory(prefix + folder)}><Icon name="folder" /> {folder}</button></li>) : null}
             {available.map(item => <li key={item.path}><button type="button" aria-pressed={selected?.path === item.path} onClick={() => {
              setDirectory(item.path.split('/').slice(0, -1).join('/')); setSelected(item)
            }}><Icon name="file" /> {search ? item.path : item.path.slice(prefix.length)}</button></li>)}
          </ul>
          {search && !available.length ? <p>No files match.</p> : null}
          {!search && !available.length && !folders.length ? <p>No files are listed in this folder.</p> : null}
        </div>
        <div className="code-file-preview">
          {selected ? <div className="code-preview-heading"><h3>{selected.path}</h3>
            {excerpt ? <ToggleSwitch checked={wrap} onChange={setWrap}>Wrap lines</ToggleSwitch> : null}
          </div> : <p>Select a file to preview it.</p>}
          {selected?.previewable && file.isPending ? <p role="status">Reading file…</p> : null}
          {selected && !selected.previewable ? <p>Preview unavailable for this file. Open it in GitHub.</p> : null}
          {file.error ? <p className="notice error" role="alert">{file.error.message}</p> : null}
          {file.data?.snapshot.status && file.data.snapshot.status !== 'Ready' ? <p className="notice" role="status">
            {messages[file.data.snapshot.status] ?? `File unavailable (${file.data.snapshot.status}).`}</p> : null}
          {excerpt ? <pre className="code-lines" data-wrap={wrap} tabIndex={0}><code>{excerpt.text.length === 0 ? '(Empty file)' : excerpt.text.replace(/\r\n?/g, '\n').replace(/\n$/, '').split('\n').map((line, index) =>
            <span key={index} data-line={index + 1}><span>{line || ' '}</span></span>)}</code></pre> : null}
        </div>
      </div>
    </> : null}
    {folderTarget ? <NewFolder api={api} target={folderTarget} onDismiss={() => setFolderTarget(undefined)} onCreated={result => {
      setFolderTarget(undefined); setCreated(result); openDirectory(result.path); void repo.refetch()
    }} /> : null}
    {managingBranches ? <BranchManager api={api} {...managingBranches} onDismiss={() => setManagingBranches(undefined)}
      onFinished={() => { openDirectory(''); setCreated(undefined); void refresh() }} /> : null}
  </section>
}

/** Captures the displayed branch and head so a pending commit cannot follow navigation. */
function NewFolder({ api, target, onDismiss, onCreated }: { api: string; target: FolderTarget; onDismiss: () => void; onCreated: (result: FolderCommit) => void }) {
  const [name, setName] = useState('')
  const path = [target.parent, name.trim()].filter(Boolean).join('/')
  const save = useMutation({ mutationFn: () => featureDeliveryRequest<FolderCommit>(`${api}/repository/folders`, deliveryPost({
    repository: target.repository, branch: target.branch, commit: target.commit, path, approved: true,
  })), onSuccess: onCreated })
  const valid = Boolean(name.trim()) && path.length <= 200 && path.split('/').every(segment =>
    /^[A-Za-z0-9_-][A-Za-z0-9_. -]{0,79}$/.test(segment) && !/[. ]$/.test(segment)
    && !/^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$/i.test(segment.split('.')[0].trimEnd())
    && !/^(?:secrets|node_modules|vendor)$/i.test(segment))
  return <CreateDialog title="New folder" description="Git tracks files. Prism commits a .gitkeep file to keep the folder in the repository."
    submitLabel="Commit folder" pendingLabel="Committing…" pending={save.isPending} error={save.error} submitDisabled={!valid || save.isError} onDismiss={onDismiss}
    onSubmit={event => { event.preventDefault(); if (valid && !save.isError) save.mutate() }}>
    <p><strong>{target.repository}</strong> · <code>{target.branch}</code> @ <code>{target.commit.slice(0, 12)}</code></p>
    <div className="form-field"><label htmlFor="code-folder-name">Folder name</label>
      <input id="code-folder-name" value={name} maxLength={80} required disabled={save.isPending} onChange={event => setName(event.target.value)} />
      <small>Use letters, numbers, hyphens, underscores, or spaces and dots inside the name.</small></div>
    {valid ? <p>File to commit: <code>{path}/.gitkeep</code></p> : null}
    {save.isError ? <p>Close this dialog and refresh the branch before trying again.</p> : null}
  </CreateDialog>
}

function CodeRules({ api, canManage }: { api: string; canManage: boolean }) {
  const cache = useQueryClient()
  const key = [api, 'rules']
  const path = `${api}/rules`
  const rules = useQuery({ queryKey: key, retry: false, refetchOnWindowFocus: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Rules>(path, { signal }) })
  const [draft, setDraft] = useState<Pick<Rules, 'revision' | 'presets' | 'instructions'>>()
  const save = useMutation({ mutationFn: (input: NonNullable<typeof draft>) => featureDeliveryRequest<Rules>(path,
    { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(input) }),
  onSuccess: result => { cache.setQueryData(key, result); setDraft(undefined) } })
  const current = draft ?? rules.data
  return <section className="panel" aria-label="Agent rules">
    <h2>Agent rules</h2><p>Prism sends these project preferences to the configured IBM model during planning, code generation and advisory review.</p>
    <p>Managed .NET + React implementations also follow Prism’s code standard: reuse existing code, keep UI and styles in separate files, and put new API logic outside Program.cs. Project preferences do not override runner checks or file permissions.</p>
    {rules.isPending ? <p role="status">Loading rules…</p> : null}
    {rules.error ? <p className="notice error" role="alert">{rules.error.message}</p> : null}
    {current && rules.data ? <form onSubmit={event => { event.preventDefault(); if (canManage && draft) save.mutate(draft) }}>
      <fieldset className="feature-design-fields" disabled={!canManage || save.isPending}>
        <legend>Presets</legend>
        {rules.data.options.map(option => <ToggleSwitch key={option.id} checked={current.presets.includes(option.id)}
          onChange={checked => setDraft({ revision: current.revision, instructions: current.instructions,
            presets: checked ? [...current.presets, option.id] : current.presets.filter(id => id !== option.id) })}>
          <strong>{option.label}</strong><br /><small>{option.instruction}</small></ToggleSwitch>)}
        <div className="form-field"><label htmlFor="code-agent-instructions">Custom instructions</label>
          <textarea id="code-agent-instructions" rows={6} maxLength={2400} value={current.instructions}
            onChange={event => setDraft({ revision: current.revision, presets: current.presets, instructions: event.target.value })} />
          <small>{current.instructions.length} / 2400 characters. Do not include credentials.</small></div>
      </fieldset>
      {canManage ? <div className="button-row"><button type="submit" className="button button-primary" disabled={!draft || save.isPending}>
        {save.isPending ? 'Saving…' : 'Save rules'}</button>
        <button type="button" className="button button-secondary" disabled={save.isPending || rules.isFetching}
          onClick={() => { setDraft(undefined); save.reset(); void rules.refetch() }}>Reload saved rules</button></div> : <p>Only project managers can edit rules.</p>}
      {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
      {save.isSuccess && !draft ? <p role="status">Rules saved · revision {save.data.revision}.</p> : null}
    </form> : null}
  </section>
}
