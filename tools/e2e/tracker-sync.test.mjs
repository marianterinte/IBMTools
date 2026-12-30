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

test('GitHub sharing and import keep stable issue and feature identities', {
  skip: process.env.PRISM_MANAGED_DISPOSABLE !== '1' || !process.env.PRISM_MANAGED_STORAGE, timeout: 75_000,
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
    const share = `${api}/features/${featureId}/brief-publication`
    const review = page.getByRole('dialog', { name: 'Review GitHub publication', exact: true })
    await review.getByRole('heading', { name: 'Created in Prism', exact: true }).waitFor()
    await review.getByRole('button', { name: 'Close', exact: true }).click()
    await review.waitFor({ state: 'hidden' })
    assert.deepEqual(approvals, [])
    assert.equal((await request(page, `${api}/features/${featureId}`)).data.name, 'Created in Prism')
    const { data: { approval } } = await request(page, share)
    assert.equal(approval?.operation, 'CreateAndLink')
    assert.equal((await request(page, share, 'POST', { approved: true, review: { ...approval, title: 'Changed' } })).status, 409)
    approvals.length = 0
    await page.getByRole('button', { name: 'Review GitHub publication', exact: true }).click()
    await review.getByRole('heading', { name: 'Created in Prism', exact: true }).waitFor()
    const publication = page.waitForResponse(response => new URL(response.url()).pathname === share && response.request().method() === 'POST')
    await review.getByRole('button', { name: 'Publish to GitHub', exact: true }).click()
    const published = await publication
    const result = await published.json()
    assert.equal(published.status(), 200, result.title)
    assert.equal(result.state, 'BriefPublished', result.publication?.message)
    assert.equal(approvals.length, 1)
    assert.equal(approvals[0].approved, true)
    assert.equal(approvals[0].review.operation, 'CreateAndLink')
    await review.waitFor({ state: 'hidden' })
    await page.getByText('Added to board', { exact: true }).waitFor()
    const issue = result.publication.issueUrl
    assert.ok(issue)
    assert.equal(result.publication.pullRequest, null)
    const verified = (await request(page, share)).data.approval
    assert.equal(verified.operation, 'VerifyAndLink')
    assert.equal(verified.issueUrl, issue)
    const item = (await request(page, `${api}/features/${featureId}`)).data
    const done = await request(page, `${api}/features/${featureId}/lifecycle`, 'POST', {
      action: 'done', confirmed: true, version: item.version, lifecycleRevision: item.lifecycleRevision ?? 0,
    })
    assert.equal(done.status, 200)
    assert.equal((await request(page, share, 'POST', { approved: true, review: verified })).status, 409)
    const updatedReview = (await request(page, share)).data.approval
    assert.equal(updatedReview.column, 'Done')
    const repeatedShare = await request(page, share, 'POST', { approved: true, review: updatedReview })
    assert.equal(repeatedShare.status, 200)
    assert.equal(repeatedShare.data.publication.issueUrl, issue)

    const tracker = (await request(page, `${api}/tracker`)).data.active
    const board = `${api}/tracker/${tracker.version}/board`
    assert.equal((await request(page, `${api}/tracker/${randomUUID()}/board/import`, 'POST')).status, 409)
    const imported = await request(page, `${board}/import`, 'POST')
    assert.equal(imported.status, 200, imported.data?.title)
    assert.deepEqual(imported.data, { imported: 1, linked: 1, skipped: 0, truncated: false })
    assert.deepEqual((await request(page, `${board}/import`, 'POST')).data, { imported: 0, linked: 0, skipped: 0, truncated: false })
    const items = (await request(page, `${board}/read`, 'POST')).data.board.items
    assert.equal(items.find(card => card.id === '1001').linkedFeatureId, featureId)
    assert.equal(items.find(card => card.id === '1001').status, 'Todo', 'Local Done must not overwrite the existing GitHub status')
    assert.equal((await request(page, `${api}/features`)).data.items.some(feature => feature.name === 'Pull request only' || feature.name === 'Draft card only'), false)
    const external = items.find(card => card.id === '1002')
    assert.ok(external.linkedFeatureId)
    assert.equal((await request(page, `${api}/features/${external.linkedFeatureId}`)).data.name, 'Created in GitHub')
    assert.equal((await request(page, `${api}/features/${external.linkedFeatureId}/delivery/board/read`, 'POST')).data.column, 'In Review')
  } finally { await browser.close() }
})
