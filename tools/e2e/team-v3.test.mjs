// Contract: docs/review-si-echipa.md. Real local collaboration without provider writes.
import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = 'https://localhost:5082'
const projectId = process.env.PRISM_CORE_PROJECT
const disposable = process.env.PRISM_CORE_DISPOSABLE === '1'
const project = `/projects/${projectId}`

/** Uses the current browser actor and the real packaged API. */
async function request(page, path, method = 'GET', body) {
  return page.evaluate(async ({ path, method, body }) => {
    const response = await fetch(path, { method, cache: 'no-store',
      ...(body === undefined ? {} : { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }) })
    return { status: response.status, data: await response.json().catch(() => null) }
  }, { path, method, body })
}

/** Keeps fixture credentials out of test diagnostics. */
async function signIn(browser, email, password) {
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

test('Project Brain, two developers, review and scoped activity', { skip: !projectId || !disposable, timeout: 100_000 }, async () => {
  assert.ok(process.env.PRISM_CORE_MANAGER && process.env.PRISM_CORE_DEVELOPER, 'Supply the disposable demo credentials.')
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const suffix = randomUUID().slice(0, 8)
    const title = `Room schedule ${suffix}`
    const email = `v3-reviewer-${suffix}@prism.demo`
    const reviewerName = `V3 reviewer ${suffix}`
    const manager = await signIn(browser, 'manager@prism.demo', process.env.PRISM_CORE_MANAGER)
    const seeded = await request(manager, `/api/v1${project}/admin/members`, 'POST', { name: reviewerName, email })
    assert.equal(seeded.status, 201)
    const author = await signIn(browser, 'developer@prism.demo', process.env.PRISM_CORE_DEVELOPER)
    const reviewer = await signIn(browser, email, seeded.data.initialPassword)

    const sourceText = `Display monthly occupancy for conference room ${suffix}.`
    assert.equal((await request(manager, `/api/v1${project}/features`, 'POST', { key: `occupancy-${suffix}`, name: 'Monthly occupancy', description: sourceText })).status, 201)
    await author.goto(`${project}/features/new`)
    await author.getByLabel('Describe the feature').fill(sourceText)
    await author.getByText('Possible duplicate', { exact: true }).first().waitFor()
    await author.getByLabel('Describe the feature').fill('Show the room schedule in a compact view.')
    await author.getByRole('button', { name: 'Next', exact: true }).click()
    await author.getByRole('button', { name: 'Skip design', exact: true }).click()
    await author.getByRole('heading', { name: 'Review feature', exact: true }).waitFor()
    assert.equal(await author.getByRole('button', { name: 'Review plan', exact: true }).count(), 0)
    await author.getByRole('button', { name: 'Save feature', exact: true }).click()
    const dialog = author.getByRole('dialog', { name: 'Save local feature', exact: true })
    await dialog.getByLabel('Name', { exact: true }).fill(title)
    await dialog.getByLabel('Key', { exact: true }).fill(`schedule-${suffix}`)
    await dialog.getByRole('button', { name: 'Save feature', exact: true }).click()
    await author.getByRole('link', { name: 'Review & evidence', exact: true }).click()
    await author.getByRole('button', { name: 'Add criterion' }).click()
    await author.getByLabel('Criterion 1').fill('The schedule remains readable at 390px')
    await author.getByRole('button', { name: 'Save criteria' }).click()
    await author.getByRole('combobox', { name: /Reviewer/ }).selectOption({ label: reviewerName })
    await author.getByRole('button', { name: 'Request review' }).click()
    await author.getByText('Review requested', { exact: true }).waitFor()

    await reviewer.goto(`${project}/features?view=review`)
    await reviewer.getByRole('link', { name: title, exact: true }).click()
    const endpoint = `/api/v1${new URL(reviewer.url()).pathname}/team-delivery`
    const work = (await request(reviewer, endpoint)).data
    assert.equal((await request(reviewer, `${endpoint}/approve`, 'POST', { version: work.version })).status, 409)
    const criterion = work.work.criteria[0]
    assert.equal((await request(reviewer, `${endpoint}/verdict`, 'POST', {
      version: work.version, criterion: criterion.id, criterionRevision: criterion.revision, note: 'An explicit verdict is required.',
    })).status, 400)
    await reviewer.getByLabel('Review note').fill('Checked compact layout.')
    await reviewer.getByRole('combobox', { name: /Verdict/ }).selectOption('pass')
    await reviewer.getByRole('button', { name: 'Record verification' }).click()
    await reviewer.getByRole('button', { name: 'Approve evidence in Prism' }).click()
    await reviewer.getByText('Evidence approved in Prism', { exact: true }).waitFor()
    assert.equal((await request(author, `/api/v1${project}/team/activity?userId=${seeded.data.member.id}`)).status, 403)

    await manager.goto(`${project}/monitoring?tab=team-activity`)
    await manager.getByRole('heading', { name: 'Team Activity', exact: true }).waitFor()
    await manager.getByRole('link', { name: title, exact: true }).first().waitFor()
    await reviewer.goto(`${project}/monitoring?tab=team-activity`)
    await reviewer.getByRole('heading', { name: 'My activity', exact: true }).waitFor()
    await reviewer.getByRole('button', { name: 'Manual verification: 1', exact: true }).waitFor()
    assert.equal(await reviewer.getByRole('combobox', { name: 'Scope' }).count(), 0)
  } finally {
    await browser.close()
  }
})
