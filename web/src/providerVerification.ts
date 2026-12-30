// Documentation V2.0/03-conectivitate.md. Shared polling and badge expiry for provider status.
import { useEffect, useState } from 'react'

const freshnessMs = 150_000

/** Status endpoints reuse server-side observations; these intervals only schedule reads while visible. */
export function providerStatusInterval(state?: string) {
  return state === 'NotChecked' || state === 'VerificationStale' ? 5_000 : 15_000
}

/** Allows another status request if the local API stops responding. */
export function providerStatusSignal(signal: AbortSignal, timeout: number) {
  return AbortSignal.any([signal, AbortSignal.timeout(timeout)])
}

/** Expires the badge even when an in-flight status request is slow. */
export function useRecentVerification(checkedAt: string | null | undefined, receivedAt: number) {
  const [expired, setExpired] = useState<string>()
  const verifiedAt = Date.parse(checkedAt ?? '')
  useEffect(() => {
    if (!checkedAt || !Number.isFinite(verifiedAt)) return
    const remaining = Math.max(0, freshnessMs - (Date.now() - verifiedAt))
    const timer = window.setTimeout(() => setExpired(checkedAt), remaining)
    return () => window.clearTimeout(timer)
  }, [checkedAt, verifiedAt])
  const age = receivedAt - verifiedAt
  return checkedAt !== expired && age >= 0 && age < freshnessMs
}
