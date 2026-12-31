// Contract: docs/workspace.md and docs/livrare.md. Wizard sharing and issue import with PostgreSQL and synthetic GitHub.
import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = 'https://localhost:5082'

async function request(page, path, method = 'GET', body) {
  return page.evaluate(async ({ path, method, body }) => {
    const response = await fetch(path, { method, ...(body ? {
      headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
    } : {}) })
    return { status: response.status, data: await response.json().catch(() => null) }
  }, { path, method, body })
}

test('GitHub sync defaults on for a new GitHub project, retries a lost add receipt, and updates existing cards', {
  skip: process.env.PRISM_MANAGED_DISPOSABLE !== '1' || !process.env.PRISM_MANAGED_STORAGE, timeout: 105_000,
}, async () => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await browser.newPage({ baseURL: origin })
    await page.route('https://github.com/login/oauth/authorize?**', async route => {
      const url = new URL(route.request().url())
      assert.equal(url.searchParams.get('redirect_uri'), `${origin}/oauth/mcp/github`)
      await route.fulfill({ status: 302, headers: { location: `${origin}/oauth/mcp/github?code=fixture-consent&state=${url.searchParams.get('state')}` } })
    })
    await page.goto('/projects')
    await page.getByLabel('Email', { exact: true }).fill('manager@prism.demo')
    await page.getByLabel('Password', { exact: true }).fill(process.env.PRISM_RULE_MANAGER)
    await page.getByRole('button', { name: 'Sign in', exact: true }).click()
    await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
    const auth = await request(page, '/api/v1/mcp/github/connect', 'POST', { createRepository: true })
    assert.equal(auth.status, 200, auth.data?.title)
    await page.goto(auth.data.authorizationUrl)
    await page.waitForURL('**/projects?new=1&repositoryAuth=connected')
    const project = await request(page, '/api/v1/projects', 'POST', {
      name: 'Tracker fixture', slug: 'managed-resume', operation: randomUUID(), setup: { gitHubOwner: 'prism-fixture' },
    })
    assert.equal(project.status, 201, project.data?.title)
    const api = `/api/v1/projects/${project.data.id}`
    const features = `/projects/${project.data.id}/features`
    await page.goto(`${features}?view=tracker`)
    const autoSync = page.getByRole('checkbox', { name: 'Automatically sync Prism features to GitHub Projects' })
    await autoSync.waitFor()
    assert.equal(await autoSync.isChecked(), true)
    const tracker = (await request(page, `${api}/tracker`)).data.active
    assert.equal(tracker.autoSync, true)
    const board = `${api}/tracker/${tracker.version}/board`
    const approvals = []
    await page.route(url => url.pathname.startsWith(`${api}/features/`) && url.pathname.endsWith('/brief-publication'), async route => {
      if (route.request().method() === 'POST') approvals.push(route.request().postDataJSON())
      await route.continue()
    })
    await page.goto(`${features}/new`)
    await page.getByLabel('Describe the feature').fill('Review the catalog copy.')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Skip design', exact: true }).click()
    await page.getByRole('button', { name: 'Save feature', exact: true }).click()
    const save = page.getByRole('dialog', { name: 'Save local feature', exact: true })
    await save.getByLabel('Name', { exact: true }).fill('Created in Prism')
    await save.getByLabel('Key', { exact: true }).fill('created-in-prism')
    await save.getByRole('button', { name: 'Save feature', exact: true }).click()
    await page.waitForURL(/\/features\/[a-f0-9-]{36}$/)
    const featureId = new URL(page.url()).pathname.split('/').at(-1)
    const feature = `${api}/features/${featureId}`
    const syncPanel = page.getByRole('region', { name: 'Tracker sync' })
    await syncPanel.getByText('GitHub Projects confirmed Todo.', { exact: false }).waitFor({ timeout: 35_000 }).catch(async error => {
      throw new Error(`Tracker sync did not confirm: ${JSON.stringify((await request(page, `${feature}/tracker-sync`)).data)}`, { cause: error })
    })
    assert.deepEqual(approvals, [])
    const issue = await syncPanel.getByRole('link', { name: 'Open GitHub issue' }).getAttribute('href')
    assert.match(issue, /\/issues\/1$/)
    for (const [action, column] of [['Mark done', 'Done'], ['Reopen', 'Todo'], ['Mark done', 'Done']]) {
      await page.getByRole('button', { name: `${action}: Created in Prism` }).click()
      await page.getByRole('dialog').getByRole('button', { name: action, exact: true }).click()
      await syncPanel.getByText(`GitHub Projects confirmed ${column}.`, { exact: false }).waitFor()
      assert.equal((await request(page, `${feature}/tracker-sync`)).data.issueUrl, issue)
    }

    assert.equal((await request(page, `${api}/tracker/${randomUUID()}/board/import`, 'POST')).status, 409)
    const imported = await request(page, `${board}/import`, 'POST')
    assert.equal(imported.status, 200, imported.data?.title)
    assert.deepEqual(imported.data, { imported: 1, linked: 0, skipped: 0, truncated: false })
    assert.deepEqual((await request(page, `${board}/import`, 'POST')).data, { imported: 0, linked: 0, skipped: 0, truncated: false })
    const items = (await request(page, `${board}/read`, 'POST')).data.board.items
    assert.equal(items.find(card => card.id === '1001').linkedFeatureId, featureId)
    assert.equal(items.find(card => card.id === '1001').status, 'Done')
    assert.equal((await request(page, `${api}/features`)).data.items.some(feature => feature.name === 'Pull request only' || feature.name === 'Draft card only'), false)
    const external = items.find(card => card.id === '1002')
    assert.ok(external.linkedFeatureId)
    assert.equal((await request(page, `${api}/features/${external.linkedFeatureId}`)).data.name, 'Created in GitHub')
    assert.equal((await request(page, `${api}/features/${external.linkedFeatureId}/delivery/board/read`, 'POST')).data.column, 'In Review')
    await page.goto(`${features}/${external.linkedFeatureId}`)
    await page.getByRole('button', { name: 'Mark done: Created in GitHub' }).click()
    await page.getByRole('dialog').getByRole('button', { name: 'Mark done', exact: true }).click()
    await syncPanel.getByText('GitHub Projects confirmed Done.', { exact: false }).waitFor()
    const final = (await request(page, `${board}/read`, 'POST')).data.board.items
    assert.equal(final.find(card => card.id === '1002').status, 'Done')
    assert.deepEqual(final.filter(card => card.kind === 'Issue').map(card => card.url).sort(), [issue, external.url].sort())

    const manual = await request(page, '/api/v1/projects', 'POST', {
      name: 'Manual tracker fixture', slug: 'manual-tracker', operation: randomUUID(),
      setup: { gitHubOwner: 'prism-fixture', gitHubAutoSync: false },
    })
    assert.equal(manual.status, 201, manual.data?.title)
    assert.equal((await request(page, `/api/v1/projects/${manual.data.id}/tracker`)).data.active.autoSync, false)
  } finally { await browser.close() }
})
