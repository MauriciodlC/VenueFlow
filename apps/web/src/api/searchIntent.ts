import { apiRequest } from './client'

/**
 * `POST /api/search/parse-intent`: suggested search filters from a sentence.
 * Suggestions only — nothing here says a venue has room or what it costs; the
 * guest reviews the filters and the normal search does the rest.
 */

export interface IntentFilters {
  city: string | null
  /** Local date "YYYY-MM-DD". */
  date: string | null
  guests: number | null
}

export interface IntentNote {
  /** city, date, guests, price, accessibility, time, venueType, amenities or query. */
  field: string
  code: string
  message: string
}

export interface IntentDateResolution {
  /** The word that was read, e.g. "saturday". */
  input: string
  value: string
  today: string
  timeZone: string
  rule: string
}

export interface ParsedIntent {
  schemaVersion: string
  filters: IntentFilters
  unresolved: IntentNote[]
  dateResolution: IntentDateResolution | null
  /** Always false. */
  verifiedAvailability: boolean
  model: { provider: string; model: string; promptVersion: string; promptHash: string }
}

/** The browser's IANA timezone, so "tomorrow" means the guest's tomorrow. */
export function browserTimeZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
  } catch {
    return 'UTC'
  }
}

export async function parseIntent(query: string, timeZone = browserTimeZone()): Promise<ParsedIntent> {
  const { data } = await apiRequest<ParsedIntent>('/api/search/parse-intent', {
    method: 'POST',
    body: { query, timeZone },
  })
  return data
}
