import { describe, expect, it } from 'vitest'
import type { CancellationPreview } from '@/api/bookings'
import type { HostBookingItem } from '@/api/hostBookings'
import {
  addDays,
  bookingStatusLabel,
  cancellationSummary,
  checkInRefusalText,
  groupByLocalDate,
  isCancelled,
  parseBoardDays,
  parseIsoDate,
} from '@/booking/bookingStatus'

function preview(overrides: Partial<CancellationPreview> = {}): CancellationPreview {
  return {
    bookingId: 'b1',
    bookingStatus: 'confirmed',
    slotStartUtc: '2026-12-21T09:00:00Z',
    serverNowUtc: '2026-12-10T09:00:00Z',
    cancellable: true,
    refusalCode: null,
    terms: {
      policyVersion: 'standard-v1',
      windowCode: 'full_refund',
      noticeMinutes: 15_840,
      refundBasisPoints: 10_000,
      currency: 'EUR',
      totalMinor: 4765,
      refundMinor: 4765,
      feeMinor: 0,
    },
    windows: [],
    ...overrides,
  }
}

function item(id: string, localDate: string): HostBookingItem {
  return {
    bookingId: id,
    confirmationCode: 'VF-0000-0000',
    guestName: 'Gina Guest',
    partySize: 2,
    roomId: 'r1',
    roomName: 'Quiet Room',
    slotStartUtc: '2026-12-21T09:00:00Z',
    slotEndUtc: '2026-12-21T09:30:00Z',
    localDate,
    localStart: '10:00',
    localEnd: '10:30',
    utcOffset: '+01:00',
    status: 'confirmed',
    version: 1,
    checkInOpensAtUtc: '2026-12-21T08:30:00Z',
    canCheckIn: false,
    checkInRefusal: 'check_in_not_open',
    checkedInAtUtc: null,
  }
}

describe('bookingStatus', () => {
  it('names every status and keeps unknown ones as sent', () => {
    expect(bookingStatusLabel('checked_in')).toBe('Checked in')
    expect(bookingStatusLabel('refund_pending')).toBe('Cancelled · refund pending')
    expect(bookingStatusLabel('mystery')).toBe('mystery')
    expect(['cancelled', 'refund_pending', 'refunded'].every(isCancelled)).toBe(true)
    expect(isCancelled('checked_in')).toBe(false)
  })

  it('explains check-in refusals', () => {
    expect(checkInRefusalText(null)).toBeNull()
    expect(checkInRefusalText('check_in_not_open')).toBe('Check-in opens 30 minutes before the start.')
    expect(checkInRefusalText('something_new')).toBe('This booking cannot be checked in.')
  })

  it('groups board rows by local date without reordering them', () => {
    const groups = groupByLocalDate([item('a', '2026-12-21'), item('b', '2026-12-21'), item('c', '2026-12-22')])
    expect(groups.map((group) => [group.date, group.items.map((row) => row.bookingId)])).toEqual([
      ['2026-12-21', ['a', 'b']],
      ['2026-12-22', ['c']],
    ])
    expect(groupByLocalDate([])).toEqual([])
  })

  it('accepts only real calendar dates and steps over month and year ends', () => {
    expect(parseIsoDate('2026-12-21')).toBe('2026-12-21')
    expect(parseIsoDate('2026-02-30')).toBeNull()
    expect(parseIsoDate('2026-1-5')).toBeNull()
    expect(parseIsoDate(['2026-12-21'])).toBeNull()
    expect(addDays('2026-12-31', 1)).toBe('2027-01-01')
    expect(addDays('2026-03-01', -1)).toBe('2026-02-28')
    // Calendar days, not 24-hour steps: the Madrid clock change does not matter here.
    expect(addDays('2026-03-28', 2)).toBe('2026-03-30')
  })

  it('falls back to a week for unknown day counts', () => {
    expect(parseBoardDays('1')).toBe(1)
    expect(parseBoardDays('14')).toBe(14)
    expect(parseBoardDays('31')).toBe(7)
    expect(parseBoardDays(undefined)).toBe(7)
  })

  it('describes the refund before the guest cancels', () => {
    expect(cancellationSummary(preview(), 2)).toBe(`You get ${new Intl.NumberFormat(undefined, { style: 'currency', currency: 'EUR' }).format(47.65)} back (full refund).`)

    const half = preview({ terms: { ...preview().terms!, windowCode: 'half_refund', refundBasisPoints: 5000, refundMinor: 2383, feeMinor: 2382 } })
    expect(cancellationSummary(half, 2)).toMatch(/23\.83.*back; .*23\.82.* is kept as a cancellation fee\.$/)

    const none = preview({ terms: { ...preview().terms!, windowCode: 'no_refund', refundBasisPoints: 0, refundMinor: 0, feeMinor: 4765 } })
    expect(cancellationSummary(none, 2)).toMatch(/^No refund: .*47\.65 is kept\.$/)

    expect(cancellationSummary(preview({ cancellable: false, refusalCode: 'booking_already_started', terms: null }), 2)).toBe(
      'This booking has already started, so it can no longer be cancelled.',
    )
    expect(cancellationSummary(preview({ cancellable: false, refusalCode: 'booking_not_cancellable', terms: null }), 2)).toBe(
      'This booking can no longer be cancelled.',
    )
  })
})
