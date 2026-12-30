// Runs only against the isolated instance prepared by run-cumulative.ps1.
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = 'https://localhost:5082'
const id = process.env.PRISM_CHAIN_PROJECT
const clone = process.env.PRISM_CHAIN_CLONE
const root = `/projects/${id}`
const apiRoot = `/api/v1${root}`
const repo = 'fixture/catalog'
const git = (...args) => execFileSync('git', ['-C', clone, ...args], { encoding: 'utf8' }).trim()

function request(page, path, method = 'GET', body) {
  return page.evaluate(async ({ path, method, body }) => {
    const res = await fetch(path, { method, cache: 'no-store',
      ...(body ? { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : {}) })
    return { status: res.status, data: await res.json().catch(() => null) }
  }, { path, method, body })
}

/** Sends factual questions through the UI and checks the persisted turn as well as the visible transcript. */
async function ask(page, text) {
  await page.getByLabel('Message', { exact: true }).fill(text)
  const reply = page.waitForResponse(res => /\/chat\/sessions\/[^/]+\/messages$/.test(new URL(res.url()).pathname)
    && res.request().method() === 'POST')
  await page.getByRole('button', { name: 'Get feature facts', exact: true }).click()
  const response = await reply
  assert.equal(response.status(), 200)
  assert.equal(response.request().postDataJSON().intent, 'feature-facts')
  assert.equal(response.request().postDataJSON().allowIbm, undefined)
  const turn = await response.json()
  await page.getByRole('log', { name: 'Conversation transcript' }).getByText(text, { exact: true }).last().waitFor()
  return turn.reply
}

async function reviewWithChat(browser, manager, searchFeature, basis, headA, headB) {
  const storage = process.env.PRISM_CHAIN_STORAGE
  assert.ok(storage, 'Use the disposable fixture launcher.')
  const metadata = join(storage, 'repository-evidence.json')
  const observe = head => writeFile(metadata, JSON.stringify({ base: basis, head }))
  await observe(headA)
  const generic = await request(manager, '/api/v1/projects', 'POST', { name: 'Generic repository probe', slug: 'generic-repository-probe', backendStack: '.NET', frontendStack: 'React' })
  assert.equal(generic.status, 201)
  const genericPath = `/api/v1/projects/${generic.data.id}`
  assert.equal((await request(manager, `${genericPath}/delivery-settings`, 'PUT', { expectedVersion: generic.data.version,
    backendStack: '.NET', frontendStack: 'React', gitHubRepository: repo })).status, 200)
  const setup = await request(manager, `${genericPath}/feature-plans/check`, 'POST')
  assert.equal(setup.status, 200)
  assert.equal(setup.data.repositoryStatus, 'Ready')
  assert.equal(setup.data.repositoryBranch, 'trunk')
  assert.equal(setup.data.commit, basis)
  assert.equal((await request(manager, `${genericPath}/feature-plans/availability`)).data.blocker, 'RunnerProfile')
  const endpoint = `${apiRoot}/features/${searchFeature}/team-delivery`
  const initial = await request(manager, endpoint)
  const attached = await request(manager, `${endpoint}/pull`, 'POST', { version: initial.data.version, number: 7 })
  assert.equal(attached.status, 200, attached.data?.title)
  const manual = 'Search is usable at 390 px'
  const criteria = await request(manager, `${endpoint}/criteria`, 'PUT', { version: attached.data.version, items: [
    { text: 'Catalog search behavior', mode: 'automatic', checkKey: attached.data.work.pull.checks[0].key },
    { text: manual, mode: 'manual' },
  ] })
  assert.equal(criteria.status, 200, criteria.data?.title)
  const email = 'catalog-reviewer@prism.demo'
  const member = await request(manager, `${apiRoot}/admin/members`, 'POST', { name: 'Catalog Reviewer', email })
  assert.equal(member.status, 201)
  const requested = await request(manager, `${endpoint}/request`, 'POST', { version: criteria.data.version, reviewer: member.data.member.id })
  assert.equal(requested.status, 200, requested.data?.title)

  const reviewer = await browser.newPage({ baseURL: origin })
  try {
    await reviewer.goto('/projects')
    await reviewer.getByLabel('Email', { exact: true }).fill(email)
    try { await reviewer.getByLabel('Password', { exact: true }).fill(member.data.initialPassword) }
    catch { throw new Error('Fixture reviewer sign-in form is unavailable.') }
    await reviewer.getByRole('button', { name: 'Sign in' }).click()
    await reviewer.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
    await manager.goto(`${root}/chat`)
    await manager.getByRole('button', { name: 'New session' }).click()
    const first = await ask(manager, 'Ce s-a testat pentru Catalog search?')
    const criterionEvidence = reply => reply.evidence.find(item => item.label === 'Criteriu echipă' && item.detail.startsWith(manual))
    const checkFocus = reply => assert.equal(reply.focusFeatureId, searchFeature)
    checkFocus(first)
    assert.ok(first.evidence.some(item => item.label === 'Criteriu echipă' && item.detail.includes('catalog-search (success)') && item.revision === headA))
    assert.match(criterionEvidence(first).detail, /Verificare manuală necesară/)
    assert.equal(criterionEvidence(first).revision, headA)
    assert.equal(criterionEvidence(first).url, `${root}/features/${searchFeature}?tab=team-review`)

    await reviewer.goto(`${root}/features?view=review`)
    await reviewer.getByRole('link', { name: 'Catalog search', exact: true }).click()
    await reviewer.getByLabel('Review note').fill('Checked the catalog search preview at 390 px.')
    await reviewer.getByRole('combobox', { name: /Verdict/ }).selectOption('pass')
    await reviewer.getByRole('button', { name: 'Record verification' }).click()
    await reviewer.getByText(/Manual \(reviewer-reported\): Passed/).waitFor()

    const second = await ask(manager, 'Și ce mai lipsește?')
    checkFocus(second)
    assert.equal(criterionEvidence(second).revision, headA)
    assert.match(criterionEvidence(second).detail, /Verificare manuală trecută/)
    await observe(headB)
    await reviewer.getByRole('button', { name: 'Refresh PR and checks' }).click()
    await reviewer.getByText(headB.slice(0, 12), { exact: true }).waitFor()
    await manager.reload()
    await manager.getByRole('log', { name: 'Conversation transcript' }).getByText('Și ce mai lipsește?', { exact: true }).waitFor()
    const third = await ask(manager, 'Și ce mai lipsește?')
    checkFocus(third)
    assert.equal(criterionEvidence(third).revision, headB)
    assert.match(criterionEvidence(third).detail, /Verdictul anterior nu acoperă acest commit/)
    assert.ok(third.evidence.some(item => item.label === 'Verificare istorică' && item.revision === headA))
  } finally { await reviewer.close() }
}

test('new project: four linked designs, tested commits and cumulative previews', { skip: !id || !clone || process.env.PRISM_CHAIN_DISPOSABLE !== '1', timeout: 400_000 }, async t => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await browser.newPage({ baseURL: origin })
    await page.goto('/projects')
    await page.getByLabel('Email', { exact: true }).fill('manager@prism.demo')
    try { await page.getByLabel('Password', { exact: true }).fill(process.env.PRISM_CHAIN_MANAGER) }
    catch { throw new Error('Fixture sign-in form is unavailable.') }
    await page.getByRole('button', { name: 'Sign in' }).click()
    await page.getByRole('button', { name: 'New project', exact: true }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('Project name').fill('Cumulative Catalog')
    assert.equal(await dialog.getByLabel('Backend', { exact: true }).inputValue(), '.NET')
    assert.equal(await dialog.getByLabel('Frontend', { exact: true }).inputValue(), 'React')
    assert.equal(await dialog.getByRole('switch', { name: 'Initialize starter app' }).isChecked(), true)
    await dialog.getByRole('button', { name: 'Continue to integrations' }).click()
    // Supply the isolated runner's preapproved project ID through the normal idempotent create contract.
    await page.route('**/api/v1/projects', async route => {
      if (route.request().method() !== 'POST') return route.continue()
      await route.continue({ postData: JSON.stringify({ ...route.request().postDataJSON(), operation: id }) })
    })
    const created = page.waitForResponse(res => res.url().endsWith('/api/v1/projects') && res.request().method() === 'POST')
    await dialog.getByRole('button', { name: 'Create project', exact: true }).click()
    const creation = await created
    assert.equal(creation.status(), 201)
    const project = await creation.json()
    assert.equal(project.id, id)
    await dialog.getByRole('button', { name: 'Open project', exact: true }).click()
    assert.equal((await request(page, `${apiRoot}/delivery-settings`, 'PUT', { expectedVersion: project.version,
      backendStack: '.NET', frontendStack: 'React', gitHubRepository: repo })).status, 200)
    assert.deepEqual((await request(page, `${apiRoot}/features`)).data.items, [])
    assert.equal((await request(page, `${apiRoot}/feature-plans/availability`)).data.runner, 'Ready')

    const titles = ['Catalog heading', 'Catalog search', 'Catalog empty state', 'Catalog count']
    const features = []
    let base = git('rev-parse', 'refs/heads/main')
    let searchBase, searchHead, nextHead
    for (const [index, title] of titles.entries()) {
      await page.goto(`${root}/features/design`)
      await page.getByLabel('Feature name').fill(title)
      await page.getByLabel('Specification', { exact: true }).fill(`Enhance the product catalog. ${index ? `Extend ${titles[index - 1]} without dropping earlier behavior.` : 'Give the product list a clear heading.'}`)
      await page.getByLabel('Acceptance criteria', { exact: false }).fill('The catalog renders the reviewed behavior.\nThe original product list is preserved.')
      await page.getByRole('button', { name: 'Save feature', exact: true }).click()
      await page.waitForURL(url => /\/features\/[a-f0-9-]{36}$/.test(url.pathname))
      const featureId = new URL(page.url()).pathname.split('/').at(-1)
      features.push(featureId)
      const detail = `${apiRoot}/features/${featureId}`
      if (index) {
        const work = (await request(page, `${detail}/team-delivery`)).data
        const memory = (await request(page, `${detail}/team-delivery/memory`)).data
        const candidate = memory.matches.find(item => item.featureId === features[index - 1] && item.kind !== 'Possible conflict')
        assert.ok(candidate, 'The preceding feature must be discoverable in this project')
        const linked = await request(page, `${detail}/team-delivery/memory`, 'POST', { version: work.version,
          evidenceKey: candidate.evidenceKey, verdict: 'extends', note: `Extends ${titles[index - 1]}.` })
        assert.equal(linked.status, 200, linked.data?.title)
      }
      await page.getByRole('link', { name: 'Implement feature', exact: true }).click()
      await page.getByText('Setup is ready. Select Review plan to prepare the plan for this saved feature.').waitFor()
      const response = page.waitForResponse(res => res.url().endsWith(`${detail}/implementation-plan`) && res.request().method() === 'POST')
      await page.getByRole('button', { name: 'Review plan', exact: true }).click()
      const planResponse = await response
      const plan = await planResponse.json()
      assert.equal(planResponse.status(), 200, plan.title)
      assert.equal(plan.base, base)
      assert.equal(await page.getByLabel('Criterion 1', { exact: true }).getAttribute('readonly'), '')
      await page.getByRole('button', { name: 'Start implementation', exact: true }).click()
      await page.waitForURL(`**/features/${featureId}?tab=delivery`)
      const deliveryPath = `${detail}/delivery`
      let delivery
      const deadline = Date.now() + 70_000
      while (Date.now() < deadline) {
        delivery = (await request(page, deliveryPath)).data
        if (['ReadyToPublish', 'Blocked', 'Interrupted', 'NeedsNewPlan'].includes(delivery.state)) break
        await new Promise(resolve => setTimeout(resolve, 750))
      }
      assert.equal(delivery?.state, 'ReadyToPublish', JSON.stringify(delivery?.evidence?.run))
      assert.equal(delivery.evidence.run.status, 'Passed')
      assert.equal(delivery.publication, null)
      const sha = delivery.evidence.run.commit
      assert.equal(git('show', '-s', '--format=%P', sha), base)
      if (index === 1) { searchBase = base; searchHead = sha }
      if (index === 2) nextHead = sha
      assert.equal((await request(page, `${deliveryPath}/publish`, 'POST', { approved: false, head: sha, base })).status, 400)
      await page.getByRole('button', { name: 'Review changes and publish' }).click()
      const review = page.getByRole('dialog', { name: 'Review tested changes', exact: true })
      await review.getByRole('button', { name: 'Push changes and open PR' }).waitFor()
      await review.getByRole('button', { name: 'Close code review' }).click()
      assert.equal((await request(page, deliveryPath)).data.publication, null)
      await page.getByRole('button', { name: 'Test local feature' }).click()
      try {
        const link = page.getByRole('link', { name: 'Open local preview' })
        await link.waitFor({ timeout: 120_000 })
        assert.equal((await request(page, `${deliveryPath}/branch-preview`)).data.revision, sha)
        const preview = await browser.newPage({ viewport: { width: 390, height: 800 } })
        try {
          await preview.goto(await link.getAttribute('href'))
          await preview.getByRole('heading', { name: 'Product catalog' }).waitFor()
          await preview.getByText('Tomato soup', { exact: true }).waitFor()
          if (index >= 1) {
            const search = preview.getByLabel('Search products')
            await search.fill('tomato')
            await preview.getByText('Mushroom risotto', { exact: true }).waitFor({ state: 'hidden' })
            if (index >= 2) {
              await search.fill('missing product')
              await preview.getByText('No matching products.', { exact: true }).waitFor()
              if (index >= 3) assert.equal(await preview.getByLabel('Result count').innerText(), '0')
            }
          }
        } finally { await preview.close() }
      } finally {
        await request(page, `${deliveryPath}/branch-preview/stop`, 'POST').catch(() => null)
        await page.getByText('The branch preview is stopped.', { exact: true }).waitFor({ timeout: 20_000 })
      }
      // Simulates integration only in the disposable clone; nowhere in this test is there a remote push or merge.
      git('update-ref', 'refs/heads/main', sha, base)
      base = sha
      t.diagnostic(`${title}: ${sha.slice(0, 12)} · verified and carried into the next feature`)
    }
    assert.equal((await request(page, `${apiRoot}/features`)).data.items.length, 4)
    await reviewWithChat(browser, page, features[1], searchBase, searchHead, nextHead)
  } finally { await browser.close() }
})
