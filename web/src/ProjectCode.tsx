// Spec: Documentation V2.0/04-design-si-livrare.md. Browse verified source and edit project coding rules.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { Icon, PageIntro } from './WorkspaceUi'
import { featureDeliveryRequest } from './featureDeliveryApi'

type Repository = { repository?: string; snapshot: { status: string; commit?: string; truncated: boolean
  files?: { path: string; size: number }[]; excerpts?: { path: string; text: string }[] } }
type Rules = { revision: number; presets: string[]; instructions: string
  options: { id: string; label: string; instruction: string }[] }

const messages: Record<string, string> = {
  RepositoryRequired: 'Configure a GitHub repository in Delivery settings.', Changed: 'The default branch advanced. Refresh to browse the new commit.',
  AccessRequired: 'The configured Git credential cannot read this repository.', Busy: 'Another repository read is running. Try again shortly.',
  ContentHidden: 'This file may contain credentials and cannot be displayed.', FileUnavailable: 'This file is unavailable or is not supported by the text preview.',
}

/** Offers source browsing and coding preferences without editing the GitHub repository. */
export function ProjectCode({ projectId, canManage }: { projectId: string; canManage: boolean }) {
  const base = `/projects/${projectId}`
  const api = `/api/v1${base}/code`
  return <>
    <PageIntro eyebrow="Project / Code" title="Code" description="Browse the configured GitHub repository and set rules for planning, implementation, and review." />
    <RepositoryBrowser api={api} settings={`${base}/delivery`} canManage={canManage} />
    <CodeRules api={api} canManage={canManage} />
  </>
}

function RepositoryBrowser({ api, settings, canManage }: { api: string; settings: string; canManage: boolean }) {
  const [selected, setSelected] = useState<{ path: string; commit: string }>()
  const [filter, setFilter] = useState('')
  const repo = useQuery({ queryKey: [api, 'tree'], retry: false, refetchOnWindowFocus: false, gcTime: 0,
    queryFn: ({ signal }) => featureDeliveryRequest<Repository>(`${api}/repository`, { signal }) })
  const file = useQuery({ queryKey: [api, 'file', selected?.commit, selected?.path], enabled: Boolean(selected), retry: false, refetchOnWindowFocus: false, gcTime: 0,
    queryFn: ({ signal }) => featureDeliveryRequest<Repository>(`${api}/repository?${new URLSearchParams(selected!)}`, { signal }) })
  const snapshot = repo.data?.snapshot
  const excerpt = file.data?.snapshot.excerpts?.[0]
  const github = repo.data?.repository ? `https://github.com/${repo.data.repository}` : undefined
  const available = snapshot?.files?.filter(item => item.path.toLowerCase().includes(filter.trim().toLowerCase())) ?? []
  return <section className="panel" aria-label="GitHub repository">
    <div className="panel-heading"><div><h2>GitHub repository</h2><p>{repo.data?.repository ?? 'Configured repository'}{snapshot?.commit ? <> · default branch at <code>{snapshot.commit.slice(0, 12)}</code></> : null}</p></div>
      <button type="button" className="button button-secondary" disabled={repo.isFetching} onClick={() => { setSelected(undefined); void repo.refetch() }}><Icon name="refresh" /> Refresh repository</button>
    </div>
    {repo.isPending ? <p role="status">Checking the default branch…</p> : null}
    {repo.error ? <p className="notice error" role="alert">{repo.error.message}</p> : null}
    {snapshot && snapshot.status !== 'Ready' ? <p className="notice" role="status">{messages[snapshot.status] ?? `Repository unavailable (${snapshot.status}).`}
      {snapshot.status === 'RepositoryRequired' && canManage ? <> <Link to={settings}>Delivery settings</Link></> : null}</p> : null}
    {snapshot?.status === 'Ready' && snapshot.commit ? <>
      <p>{github ? <a href={`${github}/tree/${snapshot.commit}`} target="_blank" rel="noreferrer">Open this commit in GitHub</a> : null}
        {snapshot.truncated ? ' · Showing only the first 300 supported files.' : null}</p>
      <div className="code-browser">
        <div className="form-field"><label htmlFor="code-file-filter">Filter files</label>
          <input id="code-file-filter" type="search" value={filter} onChange={event => setFilter(event.target.value)} />
          {available.length ? <ul className="code-files" aria-label="Repository files">{available.map(item => <li key={item.path}>
            <button type="button" className="button button-secondary" aria-pressed={selected?.path === item.path}
              onClick={() => setSelected({ path: item.path, commit: snapshot.commit! })}>{item.path}</button>
          </li>)}</ul> : <p>No supported files match.</p>}</div>
        <div className="code-file-preview">
          {selected ? <h3>{selected.path}</h3> : <p>Select a file to preview it.</p>}
          {selected && file.isPending ? <p role="status">Reading file…</p> : null}
          {file.error ? <p className="notice error" role="alert">{file.error.message}</p> : null}
          {file.data?.snapshot.status && file.data.snapshot.status !== 'Ready' ? <p className="notice" role="status">
            {messages[file.data.snapshot.status] ?? `File unavailable (${file.data.snapshot.status}).`}</p> : null}
          {excerpt && github && selected ? <><a href={`${github}/blob/${selected.commit}/${selected.path.split('/').map(encodeURIComponent).join('/')}`}
            target="_blank" rel="noreferrer">Open file in GitHub</a><pre className="delivery-diff" tabIndex={0}><code>{excerpt.text}</code></pre></> : null}
        </div>
      </div>
    </> : null}
  </section>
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
    <h2>Agent rules</h2><p>Prism sends these project preferences to the configured IBM model during planning, code generation and advisory review. They do not change which files or actions the runner allows.</p>
    {rules.isPending ? <p role="status">Loading rules…</p> : null}
    {rules.error ? <p className="notice error" role="alert">{rules.error.message}</p> : null}
    {current && rules.data ? <form onSubmit={event => { event.preventDefault(); if (canManage && draft) save.mutate(draft) }}>
      <fieldset className="feature-design-fields" disabled={!canManage || save.isPending}>
        <legend>Presets</legend>
        {rules.data.options.map(option => <label key={option.id} className="check-row"><input type="checkbox" checked={current.presets.includes(option.id)}
          onChange={event => setDraft({ revision: current.revision, instructions: current.instructions,
            presets: event.target.checked ? [...current.presets, option.id] : current.presets.filter(id => id !== option.id) })} />
          <span><strong>{option.label}</strong><br /><small>{option.instruction}</small></span></label>)}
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
