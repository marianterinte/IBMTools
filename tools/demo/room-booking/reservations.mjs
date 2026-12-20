function parseUtc(value) {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$/.test(value)) return NaN
  const timestamp = Date.parse(value)
  return Number.isFinite(timestamp) && new Date(timestamp).toISOString() === value.replace(/Z$/, '.000Z') ? timestamp : NaN
}

/** Applies the same-room overlap rule to half-open intervals. */
export function makeReservation(input, existing) {
  const room = typeof input?.room === 'string' ? input.room.trim() : ''
  const start = parseUtc(input?.start)
  const end = parseUtc(input?.end)
  if (!room || room.length > 80 || !Number.isFinite(start) || !Number.isFinite(end) || start >= end) {
    return { status: 400, error: 'Choose a room and a valid UTC interval.' }
  }
  if (existing.some(item => item.room === room && start < item.end && item.start < end)) {
    return { status: 409, error: 'The room has a reservation in that interval.' }
  }
  return { status: 201, reservation: { room, start, end } }
}
