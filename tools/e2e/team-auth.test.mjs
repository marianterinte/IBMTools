// Contract: Documentation V2.0/09-demo-echipa.md. Exercises the real packaged app and its seeded demo accounts.
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = process.env.PRISM_E2E_DISPOSABLE === '1' ? 'https://localhost:5082' : 'https://localhost:5081'
const projectId = process.env.PRISM_E2E_PROJECT_ID
const managerPassword = process.env.PRISM_E2E_MANAGER_PASSWORD
const developerPassword = process.env.PRISM_E2E_DEVELOPER_PASSWORD

/** Sends a request from the packaged origin with the browser's current session cookie. */
function workspaceRequest(page, path, method = 'GET', body) {
  return page.evaluate(async ({ path, method, body }) => {
    const response = await fetch(path, {
      method, credentials: 'same-origin', cache: 'no-store',
      headers: body ? { 'Content-Type': 'application/json' } : undefined,
      body: body ? JSON.stringify(body) : undefined,
    })
    return { status: response.status, data: await response.json().catch(() => null) }
  }, { path, method, body })
}

/** Signs in through the real form and waits until the expected identity owns the view. */
async function signIn(page, email, password, name) {
  await page.getByRole('heading', { name: 'Sign in to Prism' }).waitFor()
  await page.getByRole('textbox', { name: 'Email' }).fill(email)
  try {
    await page.getByLabel('Password', { exact: true }).fill(password)
  } catch {
    // Do not include Playwright's fill arguments (the password) in a failure report.
    throw new Error('The Prism password field was not usable.')
  }
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await page.getByRole('complementary', { name: 'Workspace sidebar' }).getByText(name).waitFor()
}

/** Verifies the sign-out UI and that protected project data now requires a new session. */
async function signOut(page, projectApi, name) {
  const profile = page.getByRole('button', { name: 'Profile', exact: true })
  const menu = page.getByRole('group', { name: 'Profile menu', exact: true })
  const header = page.getByRole('banner')
  assert.equal(await header.getByText('PostgreSQL connected', { exact: true }).count(), 0)
  assert.equal(await header.locator('.workspace-status-led[data-tone="good"]:visible').count(), 1)
  await menu.waitFor({ state: 'hidden' })
  await profile.click()
  await menu.getByText(name, { exact: true }).waitFor()
  await menu.getByText('Online', { exact: true }).waitFor()
  await page.keyboard.press('Escape')
  await menu.waitFor({ state: 'hidden' })
  await profile.click()
  await menu.getByRole('button', { name: 'Sign out', exact: true }).click()
  await page.getByRole('heading', { name: 'Sign in to Prism' }).waitFor()
  assert.equal((await workspaceRequest(page, projectApi)).status, 401)
}

test('seeded manager and developer sign in, see only their controls, and sign out', { timeout: 60_000 }, async () => {
  assert.match(projectId ?? '', /^[a-f\d]{8}-[a-f\d]{4}-[a-f\d]{4}-[a-f\d]{4}-[a-f\d]{12}$/i, 'Set PRISM_E2E_PROJECT_ID to the seeded demo project.')
  assert.ok(managerPassword && developerPassword, 'Supply both PRISM_E2E_*_PASSWORD variables from the demo credential store.')

  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await browser.newPage()
    page.setDefaultTimeout(8_000)
    const projectApi = `/api/v1/projects/${projectId}`
    const features = `${origin}/projects/${projectId}/features?view=prism`
    await page.goto(features)
    await page.getByRole('heading', { name: 'Sign in to Prism' }).waitFor()
    assert.equal((await workspaceRequest(page, projectApi)).status, 401)

    await signIn(page, 'manager@prism.demo', managerPassword, 'Demo Manager')
    const manager = await workspaceRequest(page, projectApi)
    assert.equal(manager.status, 200)
    assert.equal(manager.data.canManage, true)
    await page.getByRole('link', { name: 'Delivery settings', exact: true }).click()
    await page.getByRole('button', { name: 'Save delivery settings' }).waitFor()
    await page.getByRole('link', { name: 'Admin dashboard', exact: true }).click()
    await page.getByRole('button', { name: 'Create developer', exact: true }).waitFor()
    const membership = await workspaceRequest(page, `${projectApi}/admin/members`)
    assert.equal(membership.status, 200)
    assert.ok(membership.data.items.some(member => member.email === 'developer@prism.demo'))
    await signOut(page, projectApi, 'Demo Manager')

    await page.goto(features)
    await signIn(page, 'developer@prism.demo', developerPassword, 'Demo Developer')
    const developer = await workspaceRequest(page, projectApi)
    assert.equal(developer.status, 200)
    assert.equal(developer.data.canManage, false)
    await page.getByRole('heading', { name: 'Prism features', exact: true }).waitFor()
    assert.equal(await page.getByRole('link', { name: 'Delivery settings', exact: true }).count(), 0)
    assert.equal(await page.getByRole('link', { name: 'Admin dashboard', exact: true }).count(), 0)
    assert.equal((await workspaceRequest(page, `${projectApi}/admin/members`)).status, 403)

    // Use the already saved values so even a permission regression cannot change the project settings.
    const { version, backendStack, frontendStack, gitHubRepository } = developer.data
    const denied = await workspaceRequest(page, `${projectApi}/delivery-settings`, 'PUT', {
      expectedVersion: version, backendStack, frontendStack, gitHubRepository,
    })
    assert.equal(denied.status, 403)
    await signOut(page, projectApi, 'Demo Developer')
  } finally {
    await browser.close()
  }
})
