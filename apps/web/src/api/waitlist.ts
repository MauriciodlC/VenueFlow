import { apiRequest } from './client'
import type { Booking, Placed } from './bookings'

/**
 * The waitlist of sold-out slots. Joining and accepting need an idempotency
 * key (one per intent, reused on retries); declining is safe to repeat.
 * The API decides positions, offers and expiry; the page only shows them.
 */

export type WaitlistEntryStatus = 'waiting' | 'offered' | 'booked' | 'declined' | 'lapsed'
export type WaitlistOfferStatus = 'pending' | 'accepted' | 'declined' | 'expired'

export interface WaitlistOffer {
  id: string
  status: WaitlistOfferStatus
  holdId: string
  createdAtUtc: string
  /** The offer's seats are held until this instant (server clock). */
  expiresAtUtc: string
  bookingId: string | null
}

export interface WaitlistEntry {
  id: string
  status: WaitlistEntryStatus
  /** 1 = front of the queue; only set while waiting. */
  position: number | null
  partySize: number
  joinedAtUtc: string
  closedAtUtc: string | null
  venueId: string
  venueName: string
  roomName: string
  timeZoneId: string
  slotStartUtc: string
  slotEndUtc: string
  offer: WaitlistOffer | null
  serverNowUtc: string
}

export async function joinWaitlist(quoteId: string, idempotencyKey: string): Promise<Placed<WaitlistEntry>> {
  const response = await apiRequest<WaitlistEntry>('/api/waitlist', { method: 'POST', body: { quoteId }, idempotencyKey })
  return { value: response.data, replayed: response.status === 200, receivedAtMs: Date.now() }
}

export async function listMyWaitlist(): Promise<Placed<WaitlistEntry[]>> {
  const response = await apiRequest<WaitlistEntry[]>('/api/waitlist')
  return { value: response.data, replayed: false, receivedAtMs: Date.now() }
}

export async function acceptWaitlistOffer(offerId: string, idempotencyKey: string): Promise<Placed<Booking>> {
  const response = await apiRequest<Booking>(`/api/waitlist-offers/${encodeURIComponent(offerId)}/accept`, {
    method: 'POST',
    body: {},
    idempotencyKey,
  })
  return { value: response.data, replayed: response.status === 200, receivedAtMs: Date.now() }
}

export async function declineWaitlistOffer(offerId: string): Promise<WaitlistEntry> {
  return (await apiRequest<WaitlistEntry>(`/api/waitlist-offers/${encodeURIComponent(offerId)}/decline`, { method: 'POST', body: {} })).data
}
