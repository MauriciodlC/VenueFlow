import type { BookingStatus, CancellationPreview } from '@/api/bookings'
import type { CheckInRefusal, HostBookingItem } from '@/api/hostBookings'
import { formatMoney } from '@/pricing/money'

/** Words for booking statuses, shared by the guest list and the host board. */
const statusLabels: Record<BookingStatus, string> = {
  confirmed: 'Confirmed',
  checked_in: 'Checked in',
  completed: 'Completed',
  cancelled: 'Cancelled',
  no_show: 'No-show',
  refund_pending: 'Cancelled · refund pending',
  refunded: 'Cancelled · refunded',
}

export function bookingStatusLabel(status: string): string {
  return statusLabels[status as BookingStatus] ?? status
}

/** True for every status a cancellation leads to. */
export function isCancelled(status: string): boolean {
  return status === 'cancelled' || status === 'refund_pending' || status === 'refunded'
}

const refusalText: Record<CheckInRefusal, string> = {
  check_in_not_open: 'Check-in opens 30 minutes before the start.',
  check_in_closed: 'This booking has ended.',
  booking_not_checkable: 'Cancelled bookings cannot be checked in.',
}

export function checkInRefusalText(code: string | null): string | null {
  if (code === null) return null
  return refusalText[code as CheckInRefusal] ?? 'This booking cannot be checked in.'
}

/** Board rows grouped by venue-local date, in the order the API sent them (by start time). */
export function groupByLocalDate(items: readonly HostBookingItem[]): { date: string; items: HostBookingItem[] }[] {
  const groups: { date: string; items: HostBookingItem[] }[] = []
  for (const item of items) {
    const last = groups[groups.length - 1]
    if (last && last.date === item.localDate) last.items.push(item)
    else groups.push({ date: item.localDate, items: [item] })
  }
  return groups
}

const isoDate = /^(\d{4})-(\d{2})-(\d{2})$/

/** A valid `YYYY-MM-DD` calendar date, else null. */
export function parseIsoDate(value: unknown): string | null {
  if (typeof value !== 'string') return null
  const match = isoDate.exec(value)
  if (!match) return null
  const date = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])))
  return date.toISOString().slice(0, 10) === value ? value : null
}

/** Calendar arithmetic on `YYYY-MM-DD` dates (no time zone involved). */
export function addDays(date: string, days: number): string {
  const [year, month, day] = date.split('-').map(Number)
  return new Date(Date.UTC(year!, month! - 1, day! + days)).toISOString().slice(0, 10)
}

export const boardDayChoices = [1, 7, 14] as const

/** The board's `?days=`: one of the offered choices, else a week. */
export function parseBoardDays(value: unknown): number {
  const days = Number(value)
  return (boardDayChoices as readonly number[]).includes(days) ? days : 7
}

/**
 * One sentence on what cancelling now means for the guest's money, or why it
 * is not possible, e.g. "You get €47.65 back (full refund)."
 */
export function cancellationSummary(preview: CancellationPreview, exponent: number): string {
  if (!preview.cancellable || !preview.terms) {
    switch (preview.refusalCode) {
      case 'booking_already_started':
        return 'This booking has already started, so it can no longer be cancelled.'
      case 'booking_already_cancelled':
        return 'This booking is already cancelled.'
      default:
        return 'This booking can no longer be cancelled.'
    }
  }

  const { refundMinor, feeMinor, currency, windowCode } = preview.terms
  const refund = formatMoney(refundMinor, currency, exponent)
  if (refundMinor === 0) return `No refund: the booking starts in less than 48 hours, so the full ${formatMoney(feeMinor, currency, exponent)} is kept.`
  if (windowCode === 'full_refund') return `You get ${refund} back (full refund).`
  return `You get ${refund} back; ${formatMoney(feeMinor, currency, exponent)} is kept as a cancellation fee.`
}
