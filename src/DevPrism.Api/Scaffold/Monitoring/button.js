const panel = document.createElement('section')
panel.setAttribute('aria-label', 'DishRating monitoring demo')
const heading = document.createElement('h2')
heading.textContent = 'Monitoring demo'
const actions = document.createElement('div')
actions.className = 'monitoring-demo-actions'
const result = document.createElement('p')
result.setAttribute('role', 'status')
panel.append(heading, actions, result)
document.body.append(panel)

for (const [level, route, status] of [['error', 'failure', 500], ['warning', 'warning', 200], ['info', 'info', 200]]) {
  const trigger = document.createElement('button')
  trigger.type = 'button'
  trigger.dataset.level = level
  trigger.textContent = `Trigger demo ${level}`
  actions.append(trigger)
  trigger.addEventListener('click', async () => {
    for (const button of actions.children) button.disabled = true
    result.textContent = 'Running the demo…'
    try {
      const response = await fetch(`/api/demo/monitoring-${route}`, { method: 'POST', headers: { 'X-DishRating-Demo': 'monitoring' } })
      if (response.status !== status) throw new Error('Unexpected response')
      const { eventId } = await response.json()
      if (typeof eventId !== 'string') throw new Error('Missing event identifier')
      result.textContent = `Demo ${level}: HTTP ${status}. Event ${eventId}. Refresh Monitoring → Logs in a few seconds.`
    } catch {
      result.textContent = `The demo ${level} could not be confirmed. Check that the local preview is ready.`
    } finally {
      for (const button of actions.children) button.disabled = false
    }
  })
}
