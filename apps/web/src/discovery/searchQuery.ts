import type { LocationQuery, LocationQueryRaw } from 'vue-router'

/** The search form's state. It lives in the URL so results can be shared and survive reloads. */
export interface SearchQuery {
  city: string
  /** Local date "YYYY-MM-DD", or "" for any date. */
  date: string
  guests: number
  page: number
}

export const MAX_GUESTS = 1000

export const emptySearch: SearchQuery = { city: '', date: '', guests: 1, page: 1 }

const DATE = /^\d{4}-\d{2}-\d{2}$/

function first(value: LocationQuery[string]): string {
  const raw = Array.isArray(value) ? value[0] : value
  return typeof raw === 'string' ? raw.trim() : ''
}

function wholeNumber(value: string, min: number, max: number, fallback: number): number {
  if (!/^\d+$/.test(value)) return fallback
  const parsed = Number(value)
  return parsed >= min && parsed <= max ? parsed : fallback
}

/** Reads the route query; anything malformed falls back to the default instead of erroring. */
export function parseSearchQuery(query: LocationQuery): SearchQuery {
  const date = first(query.date)
  return {
    city: first(query.city),
    date: DATE.test(date) ? date : '',
    guests: wholeNumber(first(query.guests), 1, MAX_GUESTS, 1),
    page: wholeNumber(first(query.page), 1, 10_000, 1),
  }
}

/** The route query for a search; defaults are left out to keep URLs short. */
export function toRouteQuery(search: SearchQuery): LocationQueryRaw {
  const query: LocationQueryRaw = {}
  if (search.city) query.city = search.city
  if (search.date) query.date = search.date
  if (search.guests !== 1) query.guests = String(search.guests)
  if (search.page !== 1) query.page = String(search.page)
  return query
}
