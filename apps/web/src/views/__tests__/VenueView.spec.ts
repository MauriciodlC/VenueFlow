import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import VenueView from '@/views/VenueView.vue'
import { useSessionStore } from '@/stores/session'

const Stub = { template: '<div />' }

const venue = {
  id: 'v1',
  name: 'Riverside Makers Studio',
  city: 'Madrid',
  addressLine: 'Paseo de la Ribera 12 (synthetic address)',
  timeZoneId: 'Europe/Madrid',
  description: 'Workshop studio.',
  accessibilityNotes: 'Step-free entrance.',
  currency: 'EUR',
  currencyExponent: 2,
  rooms: [{ id: 'r1', name: 'Workshop Hall', capacity: 24 }],
}
const slot = {
  localStart: '09:00',
  localEnd: '10:00',
  startUtc: '2026-12-01T08:00:00+00:00',
  endUtc: '2026-12-01T09:00:00+00:00',
  utcOffset: '+01:00',
  seatsLeft: 24,
  priceLabel: 'Workshop Hall weekdays',
  hourlyRateMinor: 1200,
}
const availability = {
  venueId: 'v1',
  timeZoneId: 'Europe/Madrid',
  date: '2026-12-01',
  guests: 3,
  currency: 'EUR',
  currencyExponent: 2,
  rooms: [
    { roomId: 'r1', name: 'Workshop Hall', capacity: 24, slots: [slot], soldOutSlots: [] },
    { roomId: 'r2', name: 'Quiet Room', capacity: 8, slots: [], soldOutSlots: [{ ...slot, seatsLeft: 1, priceLabel: 'Quiet Room weekdays' }] },
  ],
}
const price = {
  currency: 'EUR',
  currencyExponent: 2,
  ruleLabel: 'Workshop Hall weekdays',
  hourlyRateMinor: 1200,
  slotMinutes: 60,
  partySize: 3,
  subtotalMinor: 3600,
  serviceFeeBasisPoints: 800,
  serviceFeeFixedMinor: 50,
  serviceFeeMinor: 338,
  taxLabel: 'VAT (demo)',
  taxRateBasisPoints: 2100,
  taxMinor: 827,
  totalMinor: 4765,
  pricingRevision: 1,
}
const quoteSlot = { localDate: '2026-12-01', localStart: '09:00', localEnd: '10:00', startUtc: slot.startUtc, endUtc: slot.endUtc, utcOffset: '+01:00', timeZoneId: 'Europe/Madrid' }
const preview = { id: null, venueId: 'v1', roomId: 'r1', venueName: venue.name, roomName: 'Workshop Hall', slot: quoteSlot, price, createdAtUtc: null, expiresAtUtc: null }

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

describe('VenueView', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    setActivePinia(createPinia())
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  async function mountAt(path: string) {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', name: 'search', component: Stub },
        { path: '/sign-in', name: 'sign-in', component: Stub },
        { path: '/venues/:id', name: 'venue', component: VenueView },
      ],
    })
    await router.push(path)
    await router.isReady()
    return { wrapper: mount(VenueView, { global: { plugins: [router] } }), router }
  }

  function api(overrides: Record<string, (init?: RequestInit) => Response> = {}) {
    fetchMock.mockImplementation(async (input, init) => {
      const url = String(input)
      for (const [prefix, handler] of Object.entries(overrides)) if (url.startsWith(prefix)) return handler(init)
      if (url.startsWith('/api/venues/v1/availability')) return json(200, availability)
      if (url.startsWith('/api/venues/v1')) return json(200, venue)
      if (url === '/api/quotes/preview') return json(200, preview)
      return json(404, { code: 'not_found' })
    })
  }

  it('loads the venue and its slots for the date and party in the URL', async () => {
    api()
    const { wrapper } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    expect(wrapper.find('[data-testid="venue-skeleton"]').exists()).toBe(true)
    await flushPromises()

    expect(fetchMock.mock.calls.map(([input]) => String(input))).toContain('/api/venues/v1/availability?date=2026-12-01&guests=3')
    expect(wrapper.get('h1').text()).toBe('Riverside Makers Studio')
    expect(wrapper.text()).toContain('times are local to the venue (Europe/Madrid)')
    expect(wrapper.get('.slot-choice').text()).toContain('09:00–10:00')
    expect(wrapper.get('.slot-choice').text()).toContain('€12.00/guest-hour')
    expect(wrapper.text()).toContain('No free slots for 3 guests on 2026-12-01.')
  })

  it('prices a chosen slot on the server and shows the breakdown', async () => {
    api()
    const { wrapper } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    await flushPromises()

    await wrapper.get('.slot-choice').trigger('click')
    await flushPromises()

    const previewCall = fetchMock.mock.calls.find(([input]) => String(input) === '/api/quotes/preview')
    expect(JSON.parse(String(previewCall?.[1]?.body))).toEqual({ venueId: 'v1', roomId: 'r1', startUtc: slot.startUtc, partySize: 3 })
    expect(wrapper.get('.slot-choice').attributes('aria-pressed')).toBe('true')
    expect(wrapper.get('[data-testid="total"]').text()).toContain('47.65')
    expect(wrapper.text()).toContain('Sign in as a guest')
  })

  it('lets a signed-in guest save the quote and shows how long it holds', async () => {
    api({
      '/api/quotes': () =>
        json(201, { ...preview, id: 'q1', createdAtUtc: '2026-11-26T10:00:00+00:00', expiresAtUtc: '2026-11-26T10:15:00+00:00' }),
    })
    const session = useSessionStore()
    session.user = { id: 'g1', email: 'guest@example.test', displayName: 'Gina Guest', role: 'guest' }
    const { wrapper } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    await flushPromises()
    await wrapper.get('.slot-choice').trigger('click')
    await flushPromises()

    await wrapper.get('aside button').trigger('click')
    await flushPromises()

    expect(wrapper.get('.success').text()).toContain('Quote saved')
    expect(wrapper.findAll('aside button').map((button) => button.text())).toEqual(['Hold seats and review'])
  })

  it('holds the saved quote with one key per tab and opens the review page', async () => {
    const keys: string[] = []
    let attempts = 0
    api({
      '/api/quotes/preview': () => json(200, preview),
      '/api/quotes': () =>
        json(201, { ...preview, id: 'q1', createdAtUtc: '2026-11-26T10:00:00+00:00', expiresAtUtc: '2026-11-26T10:15:00+00:00' }),
      '/api/holds': (init) => {
        keys.push((init?.headers as Record<string, string>)['Idempotency-Key']!)
        attempts++
        // The first attempt fails like a dropped connection; the retry must reuse its key.
        if (attempts === 1) throw new TypeError('Failed to fetch')
        return json(201, { id: 'h1' })
      },
    })
    sessionStorage.clear()
    const session = useSessionStore()
    session.user = { id: 'g1', email: 'guest@example.test', displayName: 'Gina Guest', role: 'guest' }
    const { wrapper, router } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    router.addRoute({ path: '/bookings/review/:holdId', name: 'booking-review', component: Stub })
    await flushPromises()
    await wrapper.get('.slot-choice').trigger('click')
    await flushPromises()
    await wrapper.get('aside button').trigger('click')
    await flushPromises()

    await wrapper.get('[data-testid="hold-seats"]').trigger('click')
    await flushPromises()
    expect(wrapper.get('aside [role="alert"]').text()).toContain('will not be held twice')

    await wrapper.get('[data-testid="hold-seats"]').trigger('click')
    await flushPromises()

    expect(keys).toHaveLength(2)
    expect(keys[0]).toMatch(/^hold-/)
    expect(keys[1]).toBe(keys[0])
    expect(router.currentRoute.value.fullPath).toBe('/bookings/review/h1')
  })

  it('refreshes the slots when the seats were taken before the hold', async () => {
    let availabilityCalls = 0
    api({
      '/api/venues/v1/availability': () => {
        availabilityCalls++
        return json(200, availability)
      },
      '/api/quotes/preview': () => json(200, preview),
      '/api/quotes': () =>
        json(201, { ...preview, id: 'q1', createdAtUtc: '2026-11-26T10:00:00+00:00', expiresAtUtc: '2026-11-26T10:15:00+00:00' }),
      '/api/holds': () => json(409, { code: 'inventory_unavailable', detail: 'Not enough seats left.' }),
    })
    sessionStorage.clear()
    const session = useSessionStore()
    session.user = { id: 'g1', email: 'guest@example.test', displayName: 'Gina Guest', role: 'guest' }
    const { wrapper } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    await flushPromises()
    await wrapper.get('.slot-choice').trigger('click')
    await flushPromises()
    await wrapper.get('aside button').trigger('click')
    await flushPromises()

    await wrapper.get('[data-testid="hold-seats"]').trigger('click')
    await flushPromises()

    expect(wrapper.get('aside [role="alert"]').text()).toBe('Those seats were just taken. Join the waitlist below, or pick another slot.')
    expect(availabilityCalls).toBe(2)
    expect(sessionStorage.getItem('venueflow:intent:hold:q1')).toBeNull()
    // The same saved quote can queue for the slot instead.
    expect(wrapper.find('[data-testid="hold-seats"]').exists()).toBe(false)
    expect(wrapper.get('[data-testid="join-waitlist"]').text()).toBe('Join the waitlist')
  })

  it('lists sold-out slots and joins their waitlist with the saved quote and one key per tab', async () => {
    const joins: { key: string; body: unknown }[] = []
    let attempts = 0
    api({
      '/api/quotes/preview': () => json(200, { ...preview, roomId: 'r2', roomName: 'Quiet Room' }),
      '/api/quotes': () =>
        json(201, { ...preview, id: 'q2', roomId: 'r2', createdAtUtc: '2026-11-26T10:00:00+00:00', expiresAtUtc: '2026-11-26T10:15:00+00:00' }),
      '/api/waitlist': (init) => {
        joins.push({ key: (init?.headers as Record<string, string>)['Idempotency-Key']!, body: JSON.parse(String(init?.body)) })
        attempts++
        if (attempts === 1) throw new TypeError('Failed to fetch')
        return json(201, { id: 'w1', status: 'waiting', position: 2, partySize: 3 })
      },
    })
    sessionStorage.clear()
    const session = useSessionStore()
    session.user = { id: 'g1', email: 'guest@example.test', displayName: 'Gina Guest', role: 'guest' }
    const { wrapper, router } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    router.addRoute({ path: '/me/waitlist', name: 'my-waitlist', component: Stub })
    await flushPromises()

    const soldOut = wrapper.get('[data-testid="sold-out-slots"] button')
    expect(wrapper.text()).toContain('Sold out for 3 guests · join the waitlist')
    expect(soldOut.text()).toContain('Only 1 left')
    await soldOut.trigger('click')
    await flushPromises()
    expect(wrapper.get('aside .notice').text()).toContain('holds them for 30 minutes')
    await wrapper.get('aside button').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-testid="hold-seats"]').exists()).toBe(false)

    await wrapper.get('[data-testid="join-waitlist"]').trigger('click')
    await flushPromises()
    expect(wrapper.get('aside [role="alert"]').text()).toContain('will not be queued twice')
    await wrapper.get('[data-testid="join-waitlist"]').trigger('click')
    await flushPromises()

    expect(joins.map((join) => join.body)).toEqual([{ quoteId: 'q2' }, { quoteId: 'q2' }])
    expect(joins[0]!.key).toMatch(/^waitlist-join-/)
    expect(joins[1]!.key).toBe(joins[0]!.key)
    expect(wrapper.get('[data-testid="waitlist-joined"]').text()).toContain("You're on the waitlist, 2nd in line.")
    expect(sessionStorage.getItem('venueflow:intent:waitlist-join:q2')).toBeNull()
  })

  it('offers the hold instead when seats came back before joining', async () => {
    api({
      '/api/quotes/preview': () => json(200, preview),
      '/api/quotes': () =>
        json(201, { ...preview, id: 'q3', createdAtUtc: '2026-11-26T10:00:00+00:00', expiresAtUtc: '2026-11-26T10:15:00+00:00' }),
      '/api/waitlist': () => json(409, { code: 'seats_available', detail: 'There are enough seats left for your party.' }),
    })
    sessionStorage.clear()
    const session = useSessionStore()
    session.user = { id: 'g1', email: 'guest@example.test', displayName: 'Gina Guest', role: 'guest' }
    const { wrapper } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    await flushPromises()
    await wrapper.get('[data-testid="sold-out-slots"] button').trigger('click')
    await flushPromises()
    await wrapper.get('aside button').trigger('click')
    await flushPromises()

    await wrapper.get('[data-testid="join-waitlist"]').trigger('click')
    await flushPromises()

    expect(wrapper.get('aside [role="alert"]').text()).toContain('hold them now')
    expect(wrapper.find('[data-testid="hold-seats"]').exists()).toBe(true)
    expect(sessionStorage.getItem('venueflow:intent:waitlist-join:q3')).toBeNull()
  })

  it('sends the shown currency when saving and re-prices after a currency change', async () => {
    const saves: unknown[] = []
    const yen = { ...price, currency: 'JPY', currencyExponent: 0, hourlyRateMinor: 1800, subtotalMinor: 5400, serviceFeeMinor: 482, taxMinor: 1235, totalMinor: 7117, pricingRevision: 2 }
    let previews = 0
    api({
      '/api/quotes/preview': () => {
        previews++
        return json(200, previews === 1 ? preview : { ...preview, price: yen })
      },
      '/api/quotes': (init) => {
        saves.push(JSON.parse(String(init?.body)))
        return json(409, { code: 'currency_mismatch', detail: 'This venue now prices in JPY, not EUR. Review the new price before continuing.' })
      },
    })
    const session = useSessionStore()
    session.user = { id: 'g1', email: 'guest@example.test', displayName: 'Gina Guest', role: 'guest' }
    const { wrapper } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    await flushPromises()
    await wrapper.get('.slot-choice').trigger('click')
    await flushPromises()

    await wrapper.get('aside button').trigger('click')
    await flushPromises()

    expect(saves).toEqual([{ venueId: 'v1', roomId: 'r1', startUtc: slot.startUtc, partySize: 3, currency: 'EUR' }])
    expect(wrapper.get('aside [role="alert"]').text()).toContain('now prices in JPY')
    expect(wrapper.get('[data-testid="total"]').text()).toContain('7,117')
    expect(wrapper.find('.success').exists()).toBe(false)
  })

  it('shows why a slot cannot be quoted', async () => {
    api({ '/api/quotes/preview': () => json(422, { code: 'party_too_large', detail: 'The slot has 8 seats; the party has 9 guests.' }) })
    const { wrapper } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    await flushPromises()
    await wrapper.get('.slot-choice').trigger('click')
    await flushPromises()

    expect(wrapper.get('aside [role="alert"]').text()).toBe('The slot has 8 seats; the party has 9 guests.')
  })

  it('treats unpublished venues as not found', async () => {
    api({ '/api/venues/v1': () => json(404, { code: 'venue_not_found', detail: 'No venue with that id.' }) })
    const { wrapper } = await mountAt('/venues/v1')
    await flushPromises()

    expect(wrapper.text()).toContain('This venue is not available')
  })

  it('changing the date or party updates the URL', async () => {
    api()
    const { wrapper, router } = await mountAt('/venues/v1?date=2026-12-01&guests=3')
    await flushPromises()

    await wrapper.get('input[name="date"]').setValue('2026-12-02')
    await wrapper.get('input[name="guests"]').setValue('1')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(router.currentRoute.value.query).toEqual({ date: '2026-12-02' })
  })
})
