// Contract: Documentation V2.0/09-demo-echipa.md. Exercises the real packaged app and its seeded demo accounts.
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = process.env.PRISM_E2E_DISPOSABLE === '1' ? 'https://localhost:5082' : 'https://localhost:5081'
const projectId = process.env.PRISM_E2E_PROJECT_ID
const manager = { email: 'manager@prism.demo', name: 'Demo Manager', password: process.env.PRISM_E2E_MANAGER_PASSWORD }
const developer = { email: 'developer@prism.demo', name: 'Demo Developer', password: process.env.PRISM_E2E_DEVELOPER_PASSWORD }
const numberedDevelopers = [1, 2].map(number => ({
  email: `developer${number}@prism.demo`, name: `Developer ${number}`, password: process.env[`PRISM_E2E_DEVELOPER${number}_PASSWORD`],
}))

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
async function signIn(page, { email, password, name }) {
  await page.getByRole('heading', { name: 'Sign in to Prism' }).waitFor()
  await page.getByRole('textbox', { name: 'Email' }).fill(email)
  try {
    await page.getByLabel('Password', { exact: true }).fill(password)
  } catch {
    // Do not include Playwright's fill arguments (the password) in a failure report.
    throw new Error('The Prism password field was not usable.')
  }
  const [login] = await Promise.all([
    page.waitForResponse(response => response.url() === `${origin}/api/v1/auth/login` && response.request().method() === 'POST'),
    page.getByRole('button', { name: 'Sign in', exact: true }).click(),
  ])
  assert.equal(login.status(), 200, `${email}: the sign-in request did not succeed`)
  const session = await login.json()
  assert.equal(session.name, name)
  await page.getByRole('button', { name: 'Profile', exact: true }).waitFor()
  return session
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

async function inFreshSession(browser, features, projectApi, check) {
  const page = await browser.newPage()
  page.setDefaultTimeout(8_000)
  try {
    await page.goto(features)
    await page.getByRole('heading', { name: 'Sign in to Prism' }).waitFor()
    assert.equal((await workspaceRequest(page, projectApi)).status, 401)
    await check(page)
  } finally {
    await page.close()
  }
}

test('demo accounts sign in, see only role-appropriate controls, and sign out', { timeout: 120_000 }, async t => {
  assert.match(projectId ?? '', /^[a-f\d]{8}-[a-f\d]{4}-[a-f\d]{4}-[a-f\d]{4}-[a-f\d]{12}$/i, 'Set PRISM_E2E_PROJECT_ID to the seeded demo project.')
  assert.ok(manager.password && developer.password, 'Supply manager and developer passwords from the demo credential store.')
  const hasNumberedDevelopers = numberedDevelopers.some(account => account.password)
  assert.ok(!hasNumberedDevelopers || numberedDevelopers.every(account => account.password), 'Supply both numbered developer passwords or neither.')
  const developers = [developer, ...(hasNumberedDevelopers ? numberedDevelopers : [])]
  const browser = await chromium.launch({ channel: 'chrome' })
  const projectApi = `/api/v1/projects/${projectId}`
  const features = `${origin}/projects/${projectId}/features?view=prism`
  const identities = new Set()
  try {
    await t.test(manager.email, () => inFreshSession(browser, features, projectApi, async page => {
      const session = await signIn(page, manager)
      assert.equal(session.canManageWorkstation, true)
      identities.add(session.id)
      const project = await workspaceRequest(page, projectApi)
      assert.equal(project.status, 200)
      assert.equal(project.data.canManage, true)
      await page.getByRole('link', { name: 'Delivery settings', exact: true }).click()
      await page.getByRole('button', { name: 'Save delivery settings' }).waitFor()
      await page.getByRole('link', { name: 'Admin dashboard', exact: true }).click()
      await page.getByRole('button', { name: 'Create developer', exact: true }).waitFor()
      const membership = await workspaceRequest(page, `${projectApi}/admin/members`)
      assert.equal(membership.status, 200)
      for (const account of developers) {
        assert.ok(membership.data.items.some(member => member.email === account.email && member.role === 'Developer'), `${account.email} is not a project Developer`)
      }
      await signOut(page, projectApi, manager.name)
    }))

    for (const account of developers) {
      await t.test(account.email, () => inFreshSession(browser, features, projectApi, async page => {
        const session = await signIn(page, account)
        assert.equal(session.canManageWorkstation, false)
        assert.ok(!identities.has(session.id), 'Each demo login must have its own identity')
        identities.add(session.id)
        const project = await workspaceRequest(page, projectApi)
        assert.equal(project.status, 200)
        assert.equal(project.data.canManage, false)
        await page.getByRole('heading', { name: 'Prism features', exact: true }).waitFor()
        assert.equal(await page.getByRole('link', { name: 'Delivery settings', exact: true }).count(), 0)
        assert.equal(await page.getByRole('link', { name: 'Admin dashboard', exact: true }).count(), 0)
        assert.equal((await workspaceRequest(page, `${projectApi}/admin/members`)).status, 403)
        if (process.env.PRISM_E2E_DISPOSABLE === '1') {
          const { version, backendStack, frontendStack, gitHubRepository } = project.data
          const denied = await workspaceRequest(page, `${projectApi}/delivery-settings`, 'PUT', {
            expectedVersion: version, backendStack, frontendStack, gitHubRepository,
          })
          assert.equal(denied.status, 403)
        }
        await signOut(page, projectApi, account.name)
      }))
    }
  } finally {
    await browser.close()
  }
})
