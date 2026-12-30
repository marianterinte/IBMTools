// Runs only against the isolated host from run-business-rules.ps1.
import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const project = process.env.PRISM_RULE_PROJECT
const origin = 'https://localhost:5082'
const root = `/api/v1/projects/${project}`
const workspace = `/projects/${project}`
const rule = 'Adjacent reservations are allowed when their time ranges do not overlap.'
const conflict = 'Reject a booking if it begins at the precise end of another reservation.'

async function request(page, path, method = 'GET', body, expected = 200) {
  const result = await page.evaluate(async ({ path, method, body }) => {
    const response = await fetch(path, { method, cache: 'no-store', ...(body === undefined ? {} : {
      headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
    }) })
    return { status: response.status, data: await response.json().catch(() => null) }
  }, { path, method, body })
  assert.equal(result.status, expected, `${method} ${path}: ${result.data?.title ?? ''}`)
  return result.data
}

async function signIn(browser, email, password) {
  assert.ok(password, 'Supply disposable fixture credentials.')
  const page = await browser.newPage({ baseURL: origin })
  page.setDefaultTimeout(12_000)
  await page.goto('/projects')
  await page.getByLabel('Email', { exact: true }).fill(email)
  try { await page.getByLabel('Password', { exact: true }).fill(password) }
  catch { throw new Error('The fixture password field was not usable.') }
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
  return page
}

test('semantic consent, citation validation and revision-aware decision impact', {
  skip: process.env.PRISM_RULE_DISPOSABLE !== '1' || !project, timeout: 100_000,
}, async () => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const manager = await signIn(browser, 'manager@prism.demo', process.env.PRISM_RULE_MANAGER)
    const developer = await signIn(browser, 'developer@prism.demo', process.env.PRISM_RULE_DEVELOPER)
    const settings = `${root}/feature-memory/settings`
    assert.equal((await request(developer, settings)).enabled, true)
    await request(developer, settings, 'PUT', { enabled: false, expected: true }, 403)
    assert.equal((await request(manager, settings, 'PUT', { enabled: false, expected: true })).enabled, false)
    await request(developer, `${root}/feature-memory/semantic`, 'POST', { text: conflict }, 409)
    assert.equal((await request(manager, settings, 'PUT', { enabled: true, expected: false })).enabled, true)
    const suffix = randomUUID().slice(0, 8)
    const ruleKey = `BOOKING-GAP-${suffix.toUpperCase()}`
    const feature = (page, key, name, description) => request(page, `${root}/features`, 'POST', { key, name, description }, 201)
    const policy = await feature(manager, `policy-${suffix}`, 'Scheduling policy', 'Policy for conference rooms.')
    const decisions = `${root}/features/${policy.id}/decisions`
    const v1 = await request(manager, decisions, 'POST', { key: ruleKey, statement: rule, rationale: 'Baseline for normal rooms.' }, 201)
    await request(manager, `${decisions}/${v1.id}/approve`, 'POST', { expectedBaselineId: null })

    await developer.goto(`${workspace}/features/new`)
    await developer.getByLabel('Describe the feature').fill(conflict)
    await developer.getByRole('button', { name: 'Analyze conflicts with AI' }).click()
    const send = developer.getByRole('button', { name: 'Send these excerpts to IBM' })
    await send.waitFor()
    assert.equal(await developer.getByRole('region', { name: 'Semantic candidates' }).count(), 0)
    await send.click()
    await developer.getByText('Suggested test (not run):', { exact: true }).waitFor()
    const semantic = `${root}/feature-memory/semantic`
    const badText = `${conflict} fixture rejects invented quotes`
    const bad = await request(developer, semantic, 'POST', { text: badText })
    await request(developer, semantic, 'POST', { text: badText, batch: bad.version, expectedModel: 'different-model', allowIbm: true }, 409)
    await request(developer, semantic, 'POST', { text: badText, batch: bad.version, expectedModel: bad.model, allowIbm: true }, 502)
    await request(developer, `/api/v1/projects/${randomUUID()}/feature-memory/semantic`, 'POST', { text: conflict }, 404)

    const conflicting = await feature(developer, `boundary-${suffix}`, 'Proposed boundary rule', conflict)
    const conflictingReview = `${root}/features/${conflicting.id}/team-delivery`
    const stage = await request(manager, `${conflictingReview}/semantic`, 'POST', {})
    const analysis = await request(manager, `${conflictingReview}/semantic`, 'POST', { batch: stage.version, expectedModel: stage.model, allowIbm: true })
    const candidate = analysis.matches.find(item => item.source.key === ruleKey)
    assert.ok(candidate && analysis.receipt)
    const reviewBody = { version: 0, receipt: analysis.receipt, source: candidate.source.id, verdict: 'confirmed', note: 'Same boundary, incompatible outcomes.' }
    await request(developer, `${conflictingReview}/semantic-review`, 'POST', reviewBody, 409)
    const recorded = await request(manager, `${conflictingReview}/semantic-review`, 'POST', reviewBody)
    assert.equal(recorded.work.relationships[0].sourceExcerpt, rule)
    const repeated = await request(manager, `${conflictingReview}/semantic-review`, 'POST', { ...reviewBody, version: recorded.version })
    assert.equal(repeated.version, recorded.version)

    const implementation = await feature(developer, `calendar-${suffix}`, 'Booking calendar', 'A calendar for browsing room availability.')
    const team = `${root}/features/${implementation.id}/team-delivery`
    let work = await request(developer, `${team}/criteria`, 'PUT', { version: 0, items: [
      { text: 'A second reservation starts exactly at the end of the earlier reservation.', mode: 'manual' },
      { text: 'The room capacity is visible.', mode: 'manual' },
    ] })
    const reviewer = (await request(manager, '/api/v1/auth/session')).id
    work = await request(developer, `${team}/request`, 'POST', { version: work.version, reviewer })
    const [linked, untouched] = work.work.criteria
    const link = { criterionId: linked.id, criterionRevision: linked.revision, decisionId: v1.id, action: 'link', note: 'The criterion exercises the approved boundary rule.' }
    await request(developer, `${team}/decision-links`, 'POST', { ...link, version: work.version }, 403)
    work = await request(manager, `${team}/decision-links`, 'POST', { ...link, version: work.version })
    for (const criterion of [linked, untouched]) {
      work = await request(manager, `${team}/verdict`, 'POST', { version: work.version, criterion: criterion.id,
        criterionRevision: criterion.revision, passed: true, note: 'Fixture manual evidence.' })
    }
    work = await request(manager, `${team}/approve`, 'POST', { version: work.version })
    assert.equal(work.ready, true)
    const v2 = await request(manager, decisions, 'POST', { key: ruleKey, statement: 'Leave a 15-minute gap after each reservation.', rationale: 'Allow room preparation.' }, 201)
    await manager.goto(`${workspace}/features/${policy.id}?tab=overview`)
    const draft = manager.locator('.decision-item').filter({ hasText: `${ruleKey} · v2` })
    await draft.getByRole('button', { name: 'Analyze impact' }).click()
    await draft.getByText('Would need review if approved', { exact: true }).waitFor()
    const preview = await request(manager, `${decisions}/${v2.id}/impact`)
    assert.deepEqual(preview.rows.map(row => row.criterionId), [linked.id])
    assert.equal((await request(manager, team)).ready, true, 'Draft preview must not invalidate review')

    await request(manager, `${decisions}/${v2.id}/approve`, 'POST', { expectedBaselineId: v1.id })
    await request(manager, `${conflictingReview}/semantic-review`, 'POST', { ...reviewBody, version: recorded.version }, 409)
    work = await request(manager, team)
    assert.equal(work.ready, false)
    assert.deepEqual(work.coverage.map(item => [item.passed, item.decisionChanged]), [[false, true], [true, false]])
    assert.equal(work.work.reviews.length, 1)
    await request(manager, `${team}/approve`, 'POST', { version: work.version }, 409)
    await manager.goto(`${workspace}/features/${implementation.id}?tab=team-review`)
    await manager.getByText('Needs revalidation', { exact: true }).waitFor()
    await manager.getByText('Recorded history', { exact: true }).click()
    await manager.getByText('Approval recorded', { exact: true }).waitFor()
    assert.ok((await request(manager, `${root}/team/review-queue`)).some(item => item.id === implementation.id))
    const session = await request(manager, `${root}/chat/sessions`, 'POST', undefined, 201)
    const answer = await request(manager, `${root}/chat/sessions/${session.id}/messages`, 'POST', {
      requestId: randomUUID(), text: `Impact decizie ${ruleKey} v2`, intent: 'feature-facts', verifySources: false,
    })
    assert.match(answer.reply.guidance, /necesită revalidare/)
    assert.ok(answer.reply.evidence.some(item => item.url?.endsWith(`/features/${implementation.id}?tab=team-review`)))
    work = await request(manager, `${team}/decision-links`, 'POST', { ...link, version: work.version, decisionId: v2.id,
      expectedDecisionId: v1.id, action: 'reverify' })
    assert.equal(work.work.criteria[0].revision, linked.revision + 1)
    assert.equal(work.coverage[0].passed, false)
    assert.equal(work.coverage[1].passed, true)
    assert.equal(work.work.verdicts.length, 2)
    assert.equal((await request(manager, `${decisions}/${v1.id}/impact`)).rows[0].state, 'Historical')
    work = await request(manager, `${team}/verdict`, 'POST', { version: work.version, criterion: linked.id,
      criterionRevision: linked.revision + 1, passed: true, note: 'Verified again against revision two.' })
    assert.equal((await request(manager, `${team}/approve`, 'POST', { version: work.version })).ready, true)
  } finally {
    await browser.close()
  }
})
