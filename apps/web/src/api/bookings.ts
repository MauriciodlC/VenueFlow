import { apiRequest } from './client'
import type { Quote } from './discovery'

/**
 * Holds and confirmations. Both POSTs need an idempotency key: send the same
 * key on every retry of one intent and the API returns the first result
 * (`replayed: true`) instead of claiming seats or booking twice.
 */

export type HoldStatus = 'active' | 'confirmed' | 'expired'

export interface Hold {
  id: string
  status: HoldStatus
  quantity: number
  createdAtUtc: string
  /** Decided by the server; the hold stops counting at this instant whatever the device clock says. */
  expiresAtUtc: string
  /** The server's clock when it answered, so countdowns can correct for device clock drift. */
  serverNowUtc: string
  bookingId: string | null
  quote: Quote
}

export interface Booking {
  id: string
  confirmationCode: string
  status: string
  holdId: string
  quantity: number
  currency: string
  totalMinor: number
  confirmedAtUtc: string
  quote: Quote
}

export interface Placed<T> {
  value: T
  /** True when the server answered with the result of an earlier request using the same key. */
  replayed: boolean
  /** `Date.now()` when the response arrived; pairs with `serverNowUtc` for clock offsets. */
  receivedAtMs: number
}

export async function placeHold(quoteId: string, idempotencyKey: string): Promise<Placed<Hold>> {
  const response = await apiRequest<Hold>('/api/holds', { method: 'POST', body: { quoteId }, idempotencyKey })
  return { value: response.data, replayed: response.status === 200, receivedAtMs: Date.now() }
}

export async function getHold(id: string): Promise<Placed<Hold>> {
  const response = await apiRequest<Hold>(`/api/holds/${encodeURIComponent(id)}`)
  return { value: response.data, replayed: false, receivedAtMs: Date.now() }
}

export async function confirmBooking(holdId: string, idempotencyKey: string): Promise<Placed<Booking>> {
  const response = await apiRequest<Booking>('/api/bookings/confirm', { method: 'POST', body: { holdId }, idempotencyKey })
  return { value: response.data, replayed: response.status === 200, receivedAtMs: Date.now() }
}

export async function getBooking(id: string): Promise<Booking> {
  return (await apiRequest<Booking>(`/api/bookings/${encodeURIComponent(id)}`)).data
}

/** One row of "My bookings": where and when (UTC plus the venue's zone) and the confirmed total. */
export interface BookingSummary {
  id: string
  confirmationCode: string
  status: BookingStatus
  venueId: string
  venueName: string
  roomName: string
  timeZoneId: string
  slotStartUtc: string
  slotEndUtc: string
  quantity: number
  currency: string
  currencyExponent: number
  totalMinor: number
  confirmedAtUtc: string
}

export type BookingStatus = 'confirmed' | 'checked_in' | 'completed' | 'cancelled' | 'no_show' | 'refund_pending' | 'refunded'

export type BookingListPeriod = 'upcoming' | 'past'

export async function listMyBookings(when: BookingListPeriod): Promise<BookingSummary[]> {
  return (await apiRequest<BookingSummary[]>(`/api/bookings?when=${when}`)).data
}

export interface CancellationTerms {
  policyVersion: string
  windowCode: 'full_refund' | 'half_refund' | 'no_refund'
  noticeMinutes: number
  refundBasisPoints: number
  currency: string
  totalMinor: number
  refundMinor: number
  feeMinor: number
}

export interface CancellationWindow {
  code: string
  minimumNoticeMinutes: number
  refundBasisPoints: number
  cancelByUtc: string
}

/** What cancelling now would give; `terms` is null when `cancellable` is false (see `refusalCode`). */
export interface CancellationPreview {
  bookingId: string
  bookingStatus: BookingStatus
  slotStartUtc: string
  serverNowUtc: string
  cancellable: boolean
  refusalCode: string | null
  terms: CancellationTerms | null
  windows: CancellationWindow[]
}

export interface Cancellation {
  id: string
  bookingId: string
  bookingStatus: BookingStatus
  cancelledAtUtc: string
  refundStatus: 'none' | 'pending' | 'settled'
  terms: CancellationTerms
}

export async function getCancellationPreview(bookingId: string): Promise<CancellationPreview> {
  return (await apiRequest<CancellationPreview>(`/api/bookings/${encodeURIComponent(bookingId)}/cancellation-preview`)).data
}

/**
 * Cancels with the refund the guest was shown: if a refund window closed in
 * the meantime the API answers 409 `cancellation_terms_changed` and nothing changes.
 */
export async function cancelBooking(bookingId: string, expectedRefundMinor: number): Promise<Cancellation> {
  return (
    await apiRequest<Cancellation>(`/api/bookings/${encodeURIComponent(bookingId)}/cancel`, {
      method: 'POST',
      body: { expectedRefundMinor },
    })
  ).data
}
