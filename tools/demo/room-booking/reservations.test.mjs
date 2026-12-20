import assert from 'node:assert/strict'
import { test } from 'node:test'
import { makeReservation } from './reservations.mjs'

const slot = (room, start, end) => ({ room, start: `2027-01-12T${start}:00Z`, end: `2027-01-12T${end}:00Z` })
const initial = makeReservation(slot('Atlas', '09:00', '10:00'), []).reservation

test('rejects an overlapping reservation in the same room', () => {
  assert.equal(makeReservation(slot('Atlas', '09:30', '10:30'), [initial]).status, 409)
  assert.equal(makeReservation(slot('Atlas', '09:00', '10:00'), [initial]).status, 409)
})

test('allows the same interval in a different room and adjacent intervals', () => {
  assert.equal(makeReservation(slot('Nova', '09:00', '10:00'), [initial]).status, 201)
  assert.equal(makeReservation(slot('Atlas', '10:00', '11:00'), [initial]).status, 201)
})

test('rejects inverted intervals and malformed dates', () => {
  assert.equal(makeReservation(slot('Atlas', '10:00', '09:00'), [initial]).status, 400)
  assert.equal(makeReservation({ ...slot('Atlas', '09:00', '10:00'), start: '2027-02-31T09:00:00Z' }, []).status, 400)
})
