import { apiRequest } from './client'

/**
 * Guest discovery and quotes. Every amount is an integer in minor units of
 * `currency`; `currencyExponent` says how many of its digits are decimals
 * (EUR 2: 4765 = 47.65). Format with `formatMoney`, never with float maths.
 */

export interface VenueSummary {
  id: string
  name: string
  city: string | null
  timeZoneId: string
  description: string | null
  accessibilityNotes: string | null
  roomCount: number
  maxRoomCapacity: number
  currency: string | null
  currencyExponent: number | null
  /** Lowest per-guest hourly rate for a room that fits the party; null when nothing is priced. */
  fromHourlyRateMinor: number | null
  /** Bookable slots on the searched date; null for searches without a date. */
  availableSlotCount: number | null
}

export interface VenueSearchResult {
  items: VenueSummary[]
  page: number
  pageSize: number
  totalItems: number
  totalPages: number
  city: string | null
  date: string | null
  guests: number
}

export interface VenueSearchParams {
  city?: string
  date?: string
  guests?: number
  page?: number
  pageSize?: number
}

export interface PublicRoom {
  id: string
  name: string
  capacity: number
}

export interface VenueDetail {
  id: string
  name: string
  city: string | null
  addressLine: string | null
  timeZoneId: string
  description: string | null
  accessibilityNotes: string | null
  currency: string | null
  currencyExponent: number | null
  rooms: PublicRoom[]
}

export interface AvailableSlot {
  localStart: string
  localEnd: string
  startUtc: string
  endUtc: string
  utcOffset: string
  seatsLeft: number
  priceLabel: string
  hourlyRateMinor: number
}

export interface RoomAvailability {
  roomId: string
  name: string
  capacity: number
  slots: AvailableSlot[]
  /** Slots the room could seat the party in but whose seats are held or booked: join their waitlist instead. */
  soldOutSlots: AvailableSlot[]
}

export interface VenueAvailability {
  venueId: string
  timeZoneId: string
  date: string
  guests: number
  currency: string | null
  currencyExponent: number | null
  rooms: RoomAvailability[]
}

export interface PriceBreakdown {
  currency: string
  currencyExponent: number
  ruleLabel: string
  hourlyRateMinor: number
  slotMinutes: number
  partySize: number
  subtotalMinor: number
  serviceFeeBasisPoints: number
  serviceFeeFixedMinor: number
  serviceFeeMinor: number
  taxLabel: string
  taxRateBasisPoints: number
  taxMinor: number
  totalMinor: number
  pricingRevision: number
}

export interface QuoteSlot {
  localDate: string
  localStart: string
  localEnd: string
  startUtc: string
  endUtc: string
  utcOffset: string
  timeZoneId: string
}

/** A priced slot. Previews have no `id`/`expiresAtUtc`; saved quotes have both. */
export interface Quote {
  id: string | null
  venueId: string
  roomId: string
  venueName: string
  roomName: string
  slot: QuoteSlot
  price: PriceBreakdown
  createdAtUtc: string | null
  expiresAtUtc: string | null
}

/** What to price. There is no price field: the server always computes it. */
export interface QuoteRequest {
  venueId: string
  roomId: string
  startUtc: string
  partySize: number
  /**
   * The currency the guest was shown. If the venue has switched currency
   * since, the API answers 409 `currency_mismatch` instead of saving amounts
   * the guest never saw. Prices themselves are never sent.
   */
  currency?: string
}

export async function searchVenues(params: VenueSearchParams): Promise<VenueSearchResult> {
  const query = new URLSearchParams()
  if (params.city) query.set('city', params.city)
  if (params.date) query.set('date', params.date)
  if (params.guests) query.set('guests', String(params.guests))
  if (params.page) query.set('page', String(params.page))
  if (params.pageSize) query.set('pageSize', String(params.pageSize))
  const text = query.toString()
  return (await apiRequest<VenueSearchResult>(text ? `/api/venues?${text}` : '/api/venues')).data
}

export async function listCities(): Promise<string[]> {
  return (await apiRequest<string[]>('/api/venues/cities')).data
}

export async function getVenue(id: string): Promise<VenueDetail> {
  return (await apiRequest<VenueDetail>(`/api/venues/${id}`)).data
}

export async function getAvailability(id: string, date: string, guests: number): Promise<VenueAvailability> {
  const query = new URLSearchParams({ date, guests: String(guests) })
  return (await apiRequest<VenueAvailability>(`/api/venues/${id}/availability?${query}`)).data
}

export async function previewQuote(request: QuoteRequest): Promise<Quote> {
  return (await apiRequest<Quote>('/api/quotes/preview', { method: 'POST', body: request })).data
}

/** Saves a quote for the signed-in guest; the price is frozen for 15 minutes. */
export async function createQuote(request: QuoteRequest): Promise<Quote> {
  return (await apiRequest<Quote>('/api/quotes', { method: 'POST', body: request })).data
}
