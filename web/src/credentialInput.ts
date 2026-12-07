// Spec: 12_SECURITY_AND_OPERATIONS. Mask API keys without presenting them as login fields.

/** Use visual masking only where supported; never fall back to visible credentials. */
export function credentialInputType() {
  return typeof CSS !== 'undefined' && CSS.supports('-webkit-text-security', 'disc') ? 'text' : 'password'
}

/** Match the bounded IBM key format after trimming clipboard whitespace at the edges. */
export function validIbmKey(value: string | null): value is string {
  return value !== null && /^[!-~]{16,512}$/.test(value)
}
