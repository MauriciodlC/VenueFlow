import { describe, expect, it } from 'vitest'
import type { ParsedIntent } from '@/api/searchIntent'
import { describeDraft, draftFromIntent, intentErrorMessage } from '@/discovery/intentFilters'

function intent(filters: Partial<ParsedIntent['filters']>, extra: Partial<ParsedIntent> = {}): ParsedIntent {
  return {
    schemaVersion: 'search-intent-v1',
    filters: { city: null, date: null, guests: null, ...filters },
    unresolved: [],
    dateResolution: null,
    verifiedAvailability: false,
    model: { provider: 'mock', model: 'mock-intent-v1', promptVersion: 'search-intent-prompt.v1', promptHash: 'h' },
    ...extra,
  }
}

const current = { city: 'Bogota', date: '2026-12-20', guests: 3, page: 4 }

describe('draftFromIntent', () => {
  it('uses suggested values and starts on page 1', () => {
    expect(draftFromIntent(intent({ city: 'Madrid', date: '2026-12-12', guests: 12 }), current, ['Bogota', 'Madrid'])).toEqual({
      city: 'Madrid',
      date: '2026-12-12',
      guests: 12,
      page: 1,
    })
  })

  it('leaves city and date open when nothing was suggested and keeps the party size', () => {
    expect(draftFromIntent(intent({}), current, ['Bogota'])).toEqual({ city: '', date: '', guests: 3, page: 1 })
  })

  it('drops a city the form does not list and an impossible party size', () => {
    expect(draftFromIntent(intent({ city: 'Lisbon', guests: 5000 }), current, ['Madrid'])).toMatchObject({ city: '', guests: 3 })
  })
})

describe('describeDraft', () => {
  it('explains how a relative date was read', () => {
    const parsed = intent(
      { city: 'Madrid', date: '2026-12-12', guests: 12 },
      {
        dateResolution: {
          input: 'saturday',
          value: '2026-12-12',
          today: '2026-12-11',
          timeZone: 'Europe/Madrid',
          rule: 'the next Saturday on or after today (today counts)',
        },
      },
    )

    expect(describeDraft(parsed)).toEqual([
      'City: Madrid',
      'Date: 2026-12-12 — “saturday” read as the next Saturday on or after today (today counts) (Europe/Madrid, today 2026-12-11)',
      'Guests: 12',
    ])
  })

  it('says nothing about filters that stayed open', () => {
    expect(describeDraft(intent({}))).toEqual([])
  })
})

describe('intentErrorMessage', () => {
  it('points to the filter form when the model is unavailable or over quota', () => {
    expect(intentErrorMessage(503, 'intent_unavailable')).toMatch(/Use the filters below/)
    expect(intentErrorMessage(502, 'model_output_invalid')).toMatch(/Use the filters below/)
    expect(intentErrorMessage(429, 'intent_quota_exceeded')).toMatch(/Too many suggestions/)
    expect(intentErrorMessage(null, null)).toMatch(/search works as usual/)
  })
})
