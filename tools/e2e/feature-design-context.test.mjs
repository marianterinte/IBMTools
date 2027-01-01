import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

test('Design drafts send the auto-parts registry, committed UI, API and schema to the model', {
  skip: process.env.PRISM_CHAIN_DISPOSABLE !== '1' || !process.env.PRISM_DESIGN_REMOTE, timeout: 60_000,
}, async () => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await browser.newPage({ baseURL: 'https://localhost:5082' })
    await page.goto('/projects')
    await page.getByLabel('Email', { exact: true }).fill('manager@prism.demo')
    await page.getByLabel('Password', { exact: true }).fill(process.env.PRISM_CORE_MANAGER)
    await page.getByRole('button', { name: 'Sign in', exact: true }).click()
    await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
    const request = (path, body, method = 'POST') => page.evaluate(async ({ path, body, method }) => {
      const response = await fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
      return { status: response.status, data: await response.json() }
    }, { path, body, method })
    const setup = { backendStack: '.NET', frontendStack: 'React' }
    const create = await request('/api/v1/projects', { name: 'Piese auto', slug: 'part-design-fixture', ...setup })
    assert.equal(create.status, 201)
    const path = `/api/v1/projects/${create.data.id}`
    assert.equal((await request(`${path}/delivery-settings`, { ...setup, expectedVersion: create.data.version,
      gitHubRepository: 'fixture/auto-parts' }, 'PUT')).status, 200)
    const prior = await request(`${path}/feature-briefs`, { requestId: randomUUID(), title: 'Homepage piese auto',
      description: 'After the existing hero, keep the homepage branding.' })
    assert.equal(prior.status, 201)
    assert.equal((await request(`/api/v1/projects/${process.env.PRISM_CORE_PROJECT}/feature-briefs`, {
      requestId: randomUUID(), title: 'Homepage', description: 'Synthetic excluded record',
    })).status, 201)
    const generation = `${path}/feature-briefs/generate`
    const usageGroup = randomUUID()
    const idea = 'Fa-mi o lista cu produse pe homepage.'
    assert.equal((await request(generation, { usageGroup, idea, allowIbm: false })).status, 400)
    const spec = await request(generation, { usageGroup, idea, allowIbm: true })
    assert.equal(spec.status, 200, spec.data.title)
    assert.equal(spec.data.specification.title, 'Catalog piese auto')
    assert.equal(spec.data.context.repository, 'Ready')
    assert.equal(spec.data.context.schema, 'SampledFromCode')
    assert.match(spec.data.context.commit, /^[0-9a-f]{40}$/)
    assert.ok(spec.data.context.sources.some(source => source.label === 'schema · db/schema.sql'))
    assert.equal(spec.data.assessment.fit, 'fits')
    assert.ok(spec.data.context.sources.some(source => source.label === 'schema · db/schema.sql'
      && spec.data.assessment.evidenceIds.includes(source.evidenceId)))
    const invalidFit = await request(generation, { usageGroup, idea: `${idea} fixture-invalid-citation`, allowIbm: true })
    assert.equal(invalidFit.status, 502)
    assert.match(invalidFit.data.title, /fit assessment could not be validated/)
    const visual = await request(generation, { usageGroup, ...spec.data.specification, visual: true, allowIbm: true })
    assert.equal(visual.status, 200, visual.data.title)
    assert.equal(visual.data.layout.layers[1].text, 'Catalog piese auto')
    assert.equal(visual.data.context.commit, spec.data.context.commit)

    const penpot = 'http://127.0.0.1:9001/?screen=workspace&file-id=11111111-1111-4111-8111-111111111111&page-id=22222222-2222-4222-8222-222222222222&board-id=33333333-3333-4333-8333-333333333333'
    const linked = await request(`${path}/feature-briefs`, { requestId: randomUUID(), ...spec.data.specification,
      designUrl: `${penpot}&share-id=discarded`, designProvider: 'PenpotLocal' })
    assert.equal(linked.status, 201, linked.data.title)
    const feature = `${path}/features/${linked.data.featureId}`
    assert.equal((await request(`${feature}/delivery/design`, undefined, 'GET')).data.url, penpot)
    assert.equal((await request(`${feature}/visual-design`, undefined, 'GET')).data.implementationPenpotUrl, penpot)

    const createFeature = (key, name, description) => request(`${path}/features`, { key, name, description })
    const add = await createFeature('add-product', 'Adăugare produs nou în lista de produse', 'Adaugă un produs în catalog.')
    assert.equal(add.status, 201)
    assert.equal((await createFeature('search-products', 'Căutare produse', 'Caută produse în catalog.')).status, 201)
    assert.equal((await createFeature('contact', 'Contact', 'Afișează datele de contact.')).status, 201)
    const text = 'Implementează un modal în care pot adăuga un produs cu numele produsului, o poză și un preț.'
    const local = await request(`${path}/feature-memory/check`, { text })
    assert.equal(local.status, 200)
    assert.equal(local.data.matches[0].featureId, add.data.id)
    assert.ok(!local.data.matches.some(item => ['search-products', 'contact'].includes(item.key)))
    const semantic = await request(`${path}/feature-memory/semantic`, { text })
    assert.equal(semantic.status, 200)
    assert.deepEqual(semantic.data.sources.map(source => source.featureId), [add.data.id])
  } finally { await browser.close() }
})
