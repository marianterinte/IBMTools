// Spec: Documentation V2.0/09-demo-echipa.md. Keeps account data and query caches separate across sign-ins.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useLayoutEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { useNavigate } from 'react-router'
import { Icon, type WorkspaceHealth } from './WorkspaceUi'
import { SessionContext, type Account } from './workspaceSessionContext'

const key = ['workspace-session'] as const
const accountChanged = 'devprism.workspace.account-changed'

/** Invalidates other tabs without sharing account details or credentials through browser storage. */
function announceAccountChange() {
  try { localStorage.setItem(accountChanged, crypto.randomUUID()) } catch { /* The current tab still updates. */ }
}

/** Loads protected workspace components only after the server confirms a session. */
export function WorkspaceSession({ children, availability }: { children: ReactNode; availability?: WorkspaceHealth }) {
  const cache = useQueryClient()
  const navigate = useNavigate()
  const [loginError, setLoginError] = useState<string>()
  useEffect(() => {
    function onAccountChange(event: StorageEvent) {
      if (event.key === accountChanged) window.location.reload()
    }
    window.addEventListener('storage', onAccountChange)
    return () => window.removeEventListener('storage', onAccountChange)
  }, [])
  const session = useQuery({ queryKey: key, refetchInterval: 60_000, queryFn: async ({ signal }): Promise<Account | null> => {
    const response = await fetch('/api/v1/auth/session', { signal, cache: 'no-store' })
    if (response.status === 401 || response.status === 403) return null
    if (!response.ok) throw new Error('Prism could not verify the session.')
    const account = await response.json() as Account
    const previous = cache.getQueryData<Account | null>(key)
    if (previous && previous.id !== account.id) {
      window.location.reload()
      return null
    }
    return account
  } })
  useEffect(() => {
    if (session.data !== null) return
    void cache.cancelQueries({ predicate: isProtectedQuery })
    cache.removeQueries({ predicate: isProtectedQuery })
    cache.getMutationCache().clear()
  }, [cache, session.data])
  const login = useMutation({ gcTime: 0, mutationFn: async (input: { email: string; password: string }): Promise<Account> => {
    const response = await fetch('/api/v1/auth/login', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(input),
    })
    if (response.status === 401) throw new Error('Email or password is incorrect.')
    if (response.status === 429) throw new Error('Too many attempts. Try again in a minute.')
    if (!response.ok) throw new Error('Sign-in is unavailable. Check that the demo accounts are provisioned.')
    return response.json()
  }, onSuccess: account => {
    cache.removeQueries({ predicate: isProtectedQuery })
    cache.getMutationCache().clear()
    cache.setQueryData(key, account)
    announceAccountChange()
  } })
  const logout = useMutation({ mutationFn: async () => {
    const response = await fetch('/api/v1/auth/logout', { method: 'POST' })
    if (!response.ok && response.status !== 401) throw new Error('Sign-out could not be confirmed. Retry.')
  }, onSuccess: async () => {
    await cache.cancelQueries()
    cache.setQueryData(key, null)
    cache.removeQueries({ predicate: isProtectedQuery })
    cache.getMutationCache().clear()
    announceAccountChange()
    void navigate('/projects', { replace: true })
  } })

  /** Clears the password field on submit and releases request variables when the mutation settles. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (login.isPending) return
    const data = new FormData(event.currentTarget)
    const password = event.currentTarget.elements.namedItem('password') as HTMLInputElement
    setLoginError(undefined)
    login.mutate({ email: String(data.get('email') ?? ''), password: String(data.get('password') ?? '') }, {
      onError: error => setLoginError(error.message), onSettled: () => login.reset(),
    })
    password.value = ''
  }

  if (session.data) return <SessionContext.Provider key={session.data.id} value={{ account: session.data,
    signOut: () => logout.mutate(), pending: logout.isPending, error: logout.error?.message ?? null }}>
    <WorkspaceContinuity issue={availability ? { message: availability.label, retry: availability.refresh, checking: availability.checking }
      : session.isError ? { message: 'Prism couldn’t verify your session.', retry: () => void session.refetch(), checking: session.isFetching } : undefined}>
      {children}
    </WorkspaceContinuity>
  </SessionContext.Provider>

  return <main className="workspace-main sign-in-shell"><section className="panel sign-in-panel" aria-labelledby="sign-in-title">
    <div className="panel-heading"><span className="icon-tile"><Icon name="prism" /></span><div><h1 id="sign-in-title">Sign in to Prism</h1><p>Use your provisioned workspace account.</p></div></div>
    {session.isPending ? <p role="status">Checking session…</p> : session.isError ? <>
      <p role="alert">{session.error.message}</p><button className="button button-secondary" aria-busy={session.isFetching} disabled={session.isFetching} onClick={() => void session.refetch()}>Retry</button>
    </> : <form className="field-grid" onSubmit={submit}>
      <div className="form-field"><label htmlFor="workspace-email">Email</label><input id="workspace-email" name="email" type="email" autoComplete="username" maxLength={254} required /></div>
      <div className="form-field"><label htmlFor="workspace-password">Password</label><input id="workspace-password" name="password" type="password" autoComplete="current-password" maxLength={256} required /></div>
      {loginError ? <p className="notice error" role="alert">{loginError}</p> : null}
      <button className="button button-primary" type="submit" aria-busy={login.isPending} disabled={login.isPending}>{login.isPending ? 'Signing in…' : 'Sign in'}</button>
    </form>}
  </section></main>
}

function isProtectedQuery({ queryKey }: { queryKey: readonly unknown[] }) {
  return queryKey[0] !== key[0] && queryKey[0] !== 'database-health'
}

/** Keeps the same editor mounted until a temporary failure clears; confirmed sign-out removes it. */
function WorkspaceContinuity({ issue, children }: { issue?: { message: string; retry: () => void; checking: boolean }; children: ReactNode }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const blocked = Boolean(issue)
  useLayoutEffect(() => {
    const element = dialog.current
    if (!blocked || !element) return
    const previous = document.activeElement
    element.showModal()
    return () => {
      element.close()
      if (previous instanceof HTMLElement && previous.isConnected) previous.focus({ preventScroll: true })
    }
  }, [blocked])
  return <>
    {children}
    {issue ? <dialog className="panel workspace-interruption" ref={dialog} aria-label="Workspace temporarily unavailable" onCancel={event => event.preventDefault()}>
      <p role="status">{issue.message} Your place is kept. Check again to continue working.</p>
      <button className="button button-secondary" type="button" aria-busy={issue.checking} disabled={issue.checking} onClick={issue.retry}>{issue.checking ? 'Checking…' : 'Check again'}</button>
    </dialog> : null}
  </>
}
