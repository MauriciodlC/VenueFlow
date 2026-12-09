import { apiRequest } from './client'
import type { BookingStatus } from './bookings'

/** The front desk's view of one venue: reservations on a run of local dates and check-in. */

export interface HostBookingSummary {
  bookings: number
  guestsExpected: number
  awaitingCheckIn: number
  checkedIn: number
  cancelled: number
}

export type CheckInRefusal = 'check_in_not_open' | 'check_in_closed' | 'booking_not_checkable'

export interface HostBookingItem {
  bookingId: string
  confirmationCode: string
  guestName: string
  partySize: number
  roomId: string
  roomName: string
  slotStartUtc: string
  slotEndUtc: string
  /** Venue-local `YYYY-MM-DD`. */
  localDate: string
  localStart: string
  localEnd: string
  utcOffset: string
  status: BookingStatus
  version: number
  checkInOpensAtUtc: string
  canCheckIn: boolean
  checkInRefusal: CheckInRefusal | null
  checkedInAtUtc: string | null
}

export interface HostBookingBoard {
  venueId: string
  venueName: string
  timeZoneId: string
  from: string
  to: string
  serverNowUtc: string
  summary: HostBookingSummary
  bookings: HostBookingItem[]
}

export interface CheckInResult {
  bookingId: string
  status: BookingStatus
  version: number
  checkedInAtUtc: string
}

export async function getBookingBoard(venueId: string, from: string | null, days: number): Promise<HostBookingBoard> {
  const query = new URLSearchParams({ days: String(days) })
  if (from) query.set('from', from)
  return (await apiRequest<HostBookingBoard>(`/api/host/venues/${encodeURIComponent(venueId)}/bookings?${query}`)).data
}

/** Repeating a check-in is safe: the API answers with the first one. */
export async function checkInBooking(bookingId: string): Promise<{ value: CheckInResult; replayed: boolean }> {
  const response = await apiRequest<CheckInResult>(`/api/host/bookings/${encodeURIComponent(bookingId)}/check-in`, { method: 'POST' })
  return { value: response.data, replayed: response.status === 200 }
}
