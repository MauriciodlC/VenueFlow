import { describe, expect, it } from 'vitest'
import type { WaitlistEntry } from '@/api/waitlist'
import { effectiveStatus, queuePlace, sortForGuest, waitlistAction, waitlistProblem, waitlistStatusLabel } from '@/booking/waitlist'

const NOW = Date.parse('2026-12-11T12:00:00Z')

function entry(overrides: Partial<WaitlistEntry> = {}): WaitlistEntry {
  return {
    id: 'e1',
    status: 'waiting',
    position: 1,
    partySize: 2,
    joinedAtUtc: '2026-12-11T10:00:00Z',
    closedAtUtc: null,
    venueId: 'v1',
    venueName: 'Riverside',
    roomName: 'Quiet Room',
    timeZoneId: 'Europe/Madrid',
    slotStartUtc: '2026-12-20T10:00:00Z',
    slotEndUtc: '2026-12-20T10:30:00Z',
    offer: null,
    serverNowUtc: '2026-12-11T12:00:00Z',
    ...overrides,
  }
}

function offered(expiresAtUtc: string): WaitlistEntry {
  return entry({
    id: 'offered',
    status: 'offered',
    position: null,
    offer: { id: 'o1', status: 'pending', holdId: 'h1', createdAtUtc: '2026-12-11T11:45:00Z', expiresAtUtc, bookingId: null },
  })
}

describe('waitlist helpers', () => {
  it('lets the guest answer a pending offer until it runs out on the server clock', () => {
    const open = offered('2026-12-11T12:10:00Z')
    expect(waitlistAction(open, 0, NOW)).toBe('answer_offer')
    expect(effectiveStatus(open, 0, NOW)).toBe('offered')
    // The device runs 11 minutes slow: on the server's clock the offer is over.
    expect(waitlistAction(open, 11 * 60_000, NOW)).toBe('none')
    expect(effectiveStatus(open, 11 * 60_000, NOW)).toBe('lapsed')
    expect(effectiveStatus(offered('2026-12-11T12:00:00Z'), 0, NOW)).toBe('lapsed')
  })

  it('links booked entries to their booking and leaves closed ones without actions', () => {
    const booked = entry({
      status: 'booked',
      position: null,
      offer: { id: 'o1', status: 'accepted', holdId: 'h1', createdAtUtc: '2026-12-11T11:45:00Z', expiresAtUtc: '2026-12-11T12:15:00Z', bookingId: 'b1' },
    })
    expect(waitlistAction(booked, 0, NOW)).toBe('view_booking')
    expect(waitlistAction(entry(), 0, NOW)).toBe('wait')
    expect(waitlistAction(entry({ status: 'declined', position: null }), 0, NOW)).toBe('none')
    expect(waitlistAction(entry({ status: 'lapsed', position: null }), 0, NOW)).toBe('none')
  })

  it('puts offers first, then waiting entries, then closed ones, newest first within a group', () => {
    const olderWaiting = entry({ id: 'old', joinedAtUtc: '2026-12-10T10:00:00Z' })
    const newerWaiting = entry({ id: 'new', joinedAtUtc: '2026-12-11T11:00:00Z' })
    const closed = entry({ id: 'closed', status: 'declined', position: null, joinedAtUtc: '2026-12-11T11:30:00Z' })
    const sorted = sortForGuest([closed, olderWaiting, offered('2026-12-11T12:20:00Z'), newerWaiting], 0, NOW)
    expect(sorted.map((item) => item.id)).toEqual(['offered', 'new', 'old', 'closed'])
  })

  it('words queue places and statuses', () => {
    expect([1, 2, 3, 4, 11, 12, 13, 21, 22, 101, 111].map(queuePlace)).toEqual([
      '1st in line',
      '2nd in line',
      '3rd in line',
      '4th in line',
      '11th in line',
      '12th in line',
      '13th in line',
      '21st in line',
      '22nd in line',
      '101st in line',
      '111th in line',
    ])
    expect(waitlistStatusLabel('lapsed')).toBe('Offer ran out')
  })

  it('explains the refusals the guest can fix and leaves the rest to the API', () => {
    expect(waitlistProblem('seats_available')).toMatch(/hold them now/)
    expect(waitlistProblem('waitlist_offer_expired')).toMatch(/ran out/)
    expect(waitlistProblem('something_else')).toBeNull()
    expect(waitlistProblem(null)).toBeNull()
  })
})
