// Spec: Documentation V2.0/09-demo-echipa.md. Authenticated account context for workspace navigation.
import { createContext, useContext } from 'react'

export type Account = { id: string; name: string; canManageWorkstation: boolean }
export const SessionContext = createContext<{ account: Account; signOut: () => void; pending: boolean; error: string | null } | null>(null)

/** Exposes account information for UI affordances; authorization stays on the server. */
export function useWorkspaceSession() { return useContext(SessionContext) }
