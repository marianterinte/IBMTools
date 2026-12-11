// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. Non-secret convenience state for the chat source controls.
type SourceChoice = { gitHub: boolean }

/** Reads only source preferences; provider access is checked separately. */
function read<T>(key: string): T | undefined {
  try { return JSON.parse(localStorage.getItem(key) ?? 'null') ?? undefined } catch { return undefined }
}

function write(key: string, value: unknown) {
  try {
    if (value == null) localStorage.removeItem(key)
    else localStorage.setItem(key, JSON.stringify(value))
  } catch { /* storage is optional */ }
}

export function savedSources(projectId: string, sessionId: string): SourceChoice {
  const choice = read<SourceChoice>(`devprism.chat.sources.${projectId}.${sessionId}`)
  return { gitHub: choice?.gitHub === true }
}

export function rememberSources(projectId: string, sessionId: string, choice?: SourceChoice) {
  write(`devprism.chat.sources.${projectId}.${sessionId}`, choice && { gitHub: choice.gitHub })
}
