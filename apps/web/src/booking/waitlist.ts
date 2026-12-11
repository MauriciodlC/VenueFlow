import type { WaitlistEntry, WaitlistEntryStatus } from '@/api/waitlist'
import { remainingMs } from './holdClock'

/** What the guest can do with an entry right now, judged on the server's clock. */
export type WaitlistAction = 'answer_offer' | 'wait' | 'view_booking' | 'none'

const LABELS: Record<WaitlistEntryStatus, string> = {
  waiting: 'Waiting',
  offered: 'Seats offered',
  booked: 'Booked',
  declined: 'Declined',
  lapsed: 'Offer ran out',
}

export function waitlistStatusLabel(status: WaitlistEntryStatus): string {
  return LABELS[status]
}

/**
 * The entry as the guest should see it at `nowMs` (device time plus the server
 * offset). A pending offer whose time ran out reads as lapsed even before the
 * page asks the server again; the server would refuse the accept anyway.
 */
export function effectiveStatus(entry: WaitlistEntry, offsetMs: number, nowMs: number): WaitlistEntryStatus {
  if (entry.status === 'offered' && entry.offer?.status === 'pending' && remainingMs(entry.offer.expiresAtUtc, offsetMs, nowMs) === 0) {
    return 'lapsed'
  }
  return entry.status
}

export function waitlistAction(entry: WaitlistEntry, offsetMs: number, nowMs: number): WaitlistAction {
  const status = effectiveStatus(entry, offsetMs, nowMs)
  if (status === 'offered' && entry.offer?.status === 'pending') return 'answer_offer'
  if (status === 'waiting') return 'wait'
  if (status === 'booked' && entry.offer?.bookingId) return 'view_booking'
  return 'none'
}

/** "1st in line", "2nd in line", … for a waiting entry. */
export function queuePlace(position: number): string {
  const tens = position % 100
  const suffix = tens >= 11 && tens <= 13 ? 'th' : (['th', 'st', 'nd', 'rd'][position % 10] ?? 'th')
  return `${position}${suffix} in line`
}

/** Entries with something to answer first, then waiting ones, then closed ones; newest first within each group. */
export function sortForGuest(entries: WaitlistEntry[], offsetMs: number, nowMs: number): WaitlistEntry[] {
  const rank: Record<WaitlistAction, number> = { answer_offer: 0, wait: 1, view_booking: 2, none: 3 }
  return [...entries].sort(
    (a, b) =>
      rank[waitlistAction(a, offsetMs, nowMs)] - rank[waitlistAction(b, offsetMs, nowMs)] ||
      Date.parse(b.joinedAtUtc) - Date.parse(a.joinedAtUtc),
  )
}

/** Guest-facing words for the API's waitlist refusals; null = use the API's own message. */
export function waitlistProblem(code: string | null): string | null {
  switch (code) {
    case 'seats_available':
      return 'Seats are free again for your party, so you can hold them now instead of queueing.'
    case 'waitlist_already_joined':
      return 'You are already on the waitlist for this slot.'
    case 'quote_expired':
      return 'This price expired after 15 minutes. Save the quote again, then join the waitlist.'
    case 'waitlist_offer_expired':
      return 'This offer ran out and the seats went back to the queue.'
    case 'waitlist_offer_declined':
      return 'You already declined this offer.'
    case 'waitlist_offer_accepted':
      return 'This offer was already accepted.'
    default:
      return null
  }
}
