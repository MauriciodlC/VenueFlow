import type { ParsedIntent } from '@/api/searchIntent'
import { MAX_GUESTS, type SearchQuery } from './searchQuery'

/** Longest description the API accepts. */
export const MAX_INTENT_LENGTH = 300

/** Where to start the review: suggested values, else what the guest already had (city/date stay open). */
export function draftFromIntent(intent: ParsedIntent, current: SearchQuery, cities: string[]): SearchQuery {
  const { city, date, guests } = intent.filters
  return {
    // Only cities the form can show; the API already limits them, this keeps a stale list honest.
    city: city && cities.some((known) => known.toLowerCase() === city.toLowerCase()) ? city : '',
    date: date ?? '',
    guests: guests !== null && guests >= 1 && guests <= MAX_GUESTS ? guests : current.guests,
    page: 1,
  }
}

/** Plain-language line for each suggested filter, or why it stayed open. */
export function describeDraft(intent: ParsedIntent): string[] {
  const lines: string[] = []
  const { city, date, guests } = intent.filters
  if (city) lines.push(`City: ${city}`)
  if (date) {
    const resolution = intent.dateResolution
    lines.push(
      resolution
        ? `Date: ${date} — “${resolution.input.replace(/_/g, ' ')}” read as ${resolution.rule} (${resolution.timeZone}, today ${resolution.today})`
        : `Date: ${date}`,
    )
  }
  if (guests !== null) lines.push(`Guests: ${guests}`)
  return lines
}

/** Why a suggestion failed, for the message under the description box. */
export function intentErrorMessage(status: number | null, code: string | null): string {
  if (code === 'query_required') return 'Describe what you are looking for first.'
  if (code === 'query_too_long') return `Keep the description to ${MAX_INTENT_LENGTH} characters.`
  if (status === 429) return 'Too many suggestions in a minute. Use the filters below, or try again shortly.'
  return 'Filter suggestions are unavailable right now. Use the filters below — search works as usual.'
}
