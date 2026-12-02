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
