// Contract: Documentation V2.0/05-pornire-si-operare.md. Opt-in browser test that resets a real, dedicated demo.
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = 'https://localhost:5081'
const projectId = process.env.PRISM_E2E_PROJECT_ID
const repository = process.env.PRISM_E2E_RESET_REPOSITORY
const board = process.env.PRISM_E2E_RESET_BOARD
const password = process.env.PRISM_E2E_MANAGER_PASSWORD

/** Reads fresh data with the same session cookie as the browser, without logging response payloads. */
async function get(page, path) {
  const result = await page.evaluate(async route => {
    const response = await fetch(route, { cache: 'no-store', signal: AbortSignal.timeout(45_000) })
    return { status: response.status, data: await response.json().catch(() => null) }
  }, path)
  assert.equal(result.status, 200, `GET ${path}: expected HTTP 200.`)
  assert.ok(result.data, `GET ${path}: expected JSON.`)
  return result.data
}

/** Records the settings that define access and connectivity for this project. */
async function settings(page, projectApi) {
  const [project, tracker, sources, members, github, ai] = await Promise.all([
    get(page, projectApi),
    get(page, `${projectApi}/tracker`),
    get(page, `${projectApi}/source-selections`),
    get(page, `${projectApi}/admin/members`),
    get(page, '/api/v1/mcp/github/status'),
    get(page, '/api/v1/ai/profiles'),
  ])
  assert.equal(sources.truncated, false, 'The source list must be complete.')
  assert.equal(members.truncated, false, 'The member list must be complete.')
  return { project, tracker, sources, members, github, ai }
}

/** Counts project work through independent Prism read endpoints. */
async function localCounts(page, projectApi) {
  const [features, sessions, sync] = await Promise.all([
    get(page, `${projectApi}/features`),
    get(page, `${projectApi}/chat/sessions`),
    get(page, `${projectApi}/sync-runs`),
  ])
  assert.ok(!features.truncated, 'Use a small demo with a complete feature inventory.')
  return { features: features.items.length, sessions: sessions.items.length, syncRuns: sync.items.length }
}

test('live reset clears reviewed GitHub and Prism work and preserves connectivity', { timeout: 330_000 }, async () => {
  assert.match(projectId ?? '', /^[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12}$/i, 'Set the dedicated demo project ID.')
  assert.match(repository ?? '', /^[\w.-]+\/[\w.-]+$/, 'Set the expected demo repository.')
  assert.match(board ?? '', /^https:\/\/github\.com\/(?:users|orgs)\/[\w-]+\/projects\/[1-9]\d*$/, 'Set the expected demo board.')
  assert.ok(password, 'Supply the demo Manager password from the local credential store.')
  assert.ok(process.env.PRISM_E2E_CONFIRM_RESET === projectId, 'The live reset requires explicit opt-in for this project ID.')

  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await browser.newPage({ baseURL: origin })
    page.setDefaultTimeout(45_000)
    const projectApi = `/api/v1/projects/${projectId}`
    const resetApi = `${projectApi}/demo-reset`
    await page.goto(`${origin}/projects/${projectId}/delivery`)
    await page.getByRole('textbox', { name: 'Email' }).fill('manager@prism.demo')
    try {
      await page.getByLabel('Password', { exact: true }).fill(password)
    } catch {
      throw new Error('The Prism password field was not usable.')
    }
    await page.getByRole('button', { name: 'Sign in', exact: true }).click()
    await page.getByRole('heading', { name: 'Demo reset', exact: true }).waitFor()

    const beforeSettings = await settings(page, projectApi)
    assert.equal(beforeSettings.project.gitHubRepository, repository)
    assert.equal(beforeSettings.tracker.active?.sourceUrl, board)
    assert.equal(beforeSettings.github.connected, true)
    assert.equal(beforeSettings.github.canWriteProjects, true)
    const beforeLocal = await localCounts(page, projectApi)

    const reviewResponse = page.waitForResponse(response => response.request().method() === 'GET' && response.url() === origin + resetApi + '/github-review')
    await page.getByRole('button', { name: 'Review GitHub and Prism reset', exact: true }).click()
    const reviewHttp = await reviewResponse
    assert.equal(reviewHttp.status(), 200, 'The GitHub reset inventory could not be read.')
    const review = await reviewHttp.json()
    assert.equal(review.repository, repository)
    assert.equal(review.board, board)
    const beforeRemote = { issues: review.issues.length, pulls: review.pulls.length, cards: review.cards.length }
    assert.ok(review.baseline?.changesMain || Object.values({ ...beforeLocal, ...beforeRemote }).some(count => count > 0),
      'The workspace was already clean; nothing to exercise.')
    console.log('Before reset:', { prism: beforeLocal, github: beforeRemote })

    const dialog = page.getByRole('dialog')
    await dialog.getByText(`${beforeRemote.issues} open issues · close`, { exact: true }).waitFor()
    await dialog.getByText(`${beforeRemote.pulls} open PRs · close`, { exact: true }).waitFor()
    await dialog.getByText(`${beforeRemote.cards} active cards · archive`, { exact: true }).waitFor()
    const resetResponse = page.waitForResponse(response => response.request().method() === 'POST' && response.url() === origin + resetApi + '/github', { timeout: 215_000 })
    await dialog.getByRole('button', { name: 'Confirm GitHub and Prism reset', exact: true }).click()
    const reset = await resetResponse
    const result = await reset.json()
    assert.equal(reset.status(), 200, result.title ?? 'Prism did not confirm the reset.')
    const { issuesClosed, pullsClosed, cardsArchived } = result
    assert.deepEqual({ issuesClosed, pullsClosed, cardsArchived }, { issuesClosed: beforeRemote.issues, pullsClosed: beforeRemote.pulls, cardsArchived: beforeRemote.cards })
    await page.getByText(/^Prism data cleared\. GitHub:/).waitFor()

    const afterRemote = await get(page, `${resetApi}/github-review`)
    assert.equal(afterRemote.repository, repository)
    assert.equal(afterRemote.board, board)
    assert.deepEqual([afterRemote.issues, afterRemote.pulls, afterRemote.cards], [[], [], []])
    if (review.baseline) {
      assert.match(result.restoredMain ?? '', /^[a-f\d]{40}$/)
      assert.equal(result.restoreCommitCreated, review.baseline.changesMain)
      assert.equal(afterRemote.baseline?.main, result.restoredMain)
      assert.equal(afterRemote.baseline?.starter, review.baseline.starter)
      assert.equal(afterRemote.baseline?.changesMain, false)
    }
    const afterLocal = await localCounts(page, projectApi)
    assert.deepEqual(afterLocal, { features: 0, sessions: 0, syncRuns: 0 })
    assert.deepEqual(await settings(page, projectApi), beforeSettings)
    console.log('After reset:', { prism: afterLocal, github: { issues: 0, pulls: 0, cards: 0 }, settingsPreserved: true })
  } finally {
    await browser.close()
  }
})
