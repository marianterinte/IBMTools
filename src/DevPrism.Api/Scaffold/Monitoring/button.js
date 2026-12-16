const panel = document.createElement('section')
panel.setAttribute('aria-label', 'DishRating monitoring demo')
const heading = document.createElement('h2')
heading.textContent = 'Monitoring demo'
const trigger = document.createElement('button')
trigger.type = 'button'
trigger.textContent = 'Trigger demo error'
const result = document.createElement('p')
result.setAttribute('role', 'status')
panel.append(heading, trigger, result)
document.body.append(panel)

trigger.addEventListener('click', async () => {
  trigger.disabled = true
  result.textContent = 'Running the demo…'
  try {
    const response = await fetch('/api/demo/monitoring-failure', { method: 'POST', headers: { 'X-DishRating-Demo': 'monitoring' } })
    if (response.status !== 500) throw new Error('Unexpected response')
    const { eventId } = await response.json()
    if (typeof eventId !== 'string') throw new Error('Missing event identifier')
    result.textContent = `Demo returned HTTP 500. Event ${eventId}. Check Monitoring or Ask Prism in a few seconds.`
  } catch {
    result.textContent = 'The demo error could not be confirmed. Check that the local preview is ready.'
  } finally {
    trigger.disabled = false
  }
})
