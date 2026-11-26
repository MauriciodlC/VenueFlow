import { describe, expect, it } from 'vitest'
import { emptySearch, parseSearchQuery, toRouteQuery } from '@/discovery/searchQuery'

describe('search query', () => {
  it('reads a full query', () => {
    expect(parseSearchQuery({ city: ' Madrid ', date: '2026-12-01', guests: '4', page: '2' })).toEqual({
      city: 'Madrid',
      date: '2026-12-01',
      guests: 4,
      page: 2,
    })
  })

  it('falls back to defaults for malformed values', () => {
    expect(parseSearchQuery({ date: '01/12/2026', guests: '-3', page: 'two' })).toEqual(emptySearch)
    expect(parseSearchQuery({ guests: '1001' }).guests).toBe(1)
    expect(parseSearchQuery({ guests: '2.5' }).guests).toBe(1)
  })

  it('uses the first value of repeated parameters', () => {
    expect(parseSearchQuery({ city: ['Bogota', 'Madrid'] }).city).toBe('Bogota')
  })

  it('leaves defaults out of the URL and round-trips the rest', () => {
    expect(toRouteQuery(emptySearch)).toEqual({})
    const search = { city: 'Bogota', date: '2026-12-05', guests: 10, page: 3 }
    const query = toRouteQuery(search)
    expect(query).toEqual({ city: 'Bogota', date: '2026-12-05', guests: '10', page: '3' })
    expect(parseSearchQuery(query as Record<string, string>)).toEqual(search)
  })
})
