// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. Non-secret convenience state for the chat source controls.
import type { RepoCodeSelection } from './ChatContext'

type SourceChoice = { gitHub: boolean; repoCode?: RepoCodeSelection }
type VerifiedRepo = RepoCodeSelection & { canRun?: boolean; usesCurrentMain?: boolean; checkedAt: number }

/** Reads only metadata. A saved check is not permission and the server still verifies the ref on use. */
function read<T>(key: string): T | undefined {
  try { return JSON.parse(localStorage.getItem(key) ?? 'null') ?? undefined } catch { return undefined }
}

function write(key: string, value: unknown) {
  try {
    if (value == null) localStorage.removeItem(key)
    else localStorage.setItem(key, JSON.stringify(value))
  } catch { /* storage is optional */ }
}

function validRepo(value?: RepoCodeSelection): value is RepoCodeSelection {
  return typeof value?.repository === 'string' && value.repository.length <= 170 && /^[a-f0-9]{40}$/i.test(value.commit)
}

export function savedSources(projectId: string, sessionId: string): SourceChoice {
  const choice = read<SourceChoice>(`devprism.chat.sources.${projectId}.${sessionId}`)
  return { gitHub: choice?.gitHub === true, repoCode: validRepo(choice?.repoCode) ? choice.repoCode : undefined }
}

export function rememberSources(projectId: string, sessionId: string, choice?: SourceChoice) {
  write(`devprism.chat.sources.${projectId}.${sessionId}`, choice && { gitHub: choice.gitHub, repoCode: choice.repoCode })
}

export function savedRepoCheck(projectId: string) {
  const check = read<VerifiedRepo>(`devprism.chat.repo-check.${projectId}`)
  return check && validRepo(check) && Date.now() - check.checkedAt >= 0 && Date.now() - check.checkedAt < 24 * 60 * 60 * 1000 ? check : undefined
}

export function rememberRepoCheck(projectId: string, check?: Omit<VerifiedRepo, 'checkedAt'>) {
  write(`devprism.chat.repo-check.${projectId}`, check && { ...check, checkedAt: Date.now() })
}
