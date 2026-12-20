import { createServer } from 'node:http'
import { makeReservation } from './reservations.mjs'

const reservations = []

function reply(response, status, body) {
  response.writeHead(status, { 'content-type': 'application/json; charset=utf-8' })
  response.end(JSON.stringify(body))
}

createServer(async (request, response) => {
  if (request.method === 'GET' && request.url === '/health') return reply(response, 200, { status: 'ok' })
  if (request.method === 'GET' && request.url === '/reservations') return reply(response, 200, reservations)
  if (request.method !== 'POST' || request.url !== '/reservations') return reply(response, 404, { error: 'Resource not found.' })

  const chunks = []
  let bytes = 0
  try {
    for await (const chunk of request.iterator({ destroyOnReturn: false })) {
      bytes += chunk.length
      if (bytes > 4096) return reply(response, 413, { error: 'Request is too large.' })
      chunks.push(chunk)
    }
    const result = makeReservation(JSON.parse(Buffer.concat(chunks).toString('utf8')), reservations)
    if (result.reservation) reservations.push(result.reservation)
    return reply(response, result.status, result.reservation ?? { error: result.error })
  } catch (error) {
    if (request.destroyed && !(error instanceof SyntaxError)) return
    return reply(response, 400, { error: 'Invalid request body.' })
  }
}).listen(5310, '127.0.0.1')
