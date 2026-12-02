import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import BookingReviewView from '@/views/BookingReviewView.vue'

const Stub = { template: '<div />' }

const price = {
  currency: 'EUR',
  currencyExponent: 2,
  ruleLabel: 'Quiet Room weekdays',
  hourlyRateMinor: 1200,
  slotMinutes: 30,
  partySize: 2,
  subtotalMinor: 1200,
  serviceFeeBasisPoints: 800,
  serviceFeeFixedMinor: 50,
  serviceFeeMinor: 146,
  taxLabel: 'VAT (demo)',
  taxRateBasisPoints: 2100,
  taxMinor: 283,
  totalMinor: 1629,
  pricingRevision: 1,
}
const quote = {
  id: 'q1',
  venueId: 'v1',
  roomId: 'r1',
  venueName: 'Riverside Makers Studio',
  roomName: 'Quiet Room',
  slot: {
    localDate: '2026-12-01',
    localStart: '09:00',
    localEnd: '09:30',
    startUtc: '2026-12-01T08:00:00+00:00',
    endUtc: '2026-12-01T08:30:00+00:00',
    utcOffset: '+01:00',
    timeZoneId: 'Europe/Madrid',
  },
  price,
  createdAtUtc: '2026-11-27T10:00:00+00:00',
  expiresAtUtc: '2026-11-27T10:15:00+00:00',
}

/** Server time 10:00:00; hold expires 10:10:00. */
function hold(overrides: Record<string, unknown> = {}) {
  return {
    id: 'h1',
    status: 'active',
    quantity: 2,
    createdAtUtc: '2026-11-27T10:00:00+00:00',
    expiresAtUtc: '2026-11-27T10:10:00+00:00',
    serverNowUtc: '2026-11-27T10:00:00+00:00',
    bookingId: null,
    quote,
    ...overrides,
  }
}

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

describe('BookingReviewView', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    setActivePinia(createPinia())
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
    sessionStorage.clear()
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] })
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  async function mountReview() {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', name: 'search', component: Stub },
        { path: '/venues/:id', name: 'venue', component: Stub },
        { path: '/bookings/review/:holdId', name: 'booking-review', component: BookingReviewView },
        { path: '/bookings/:bookingId', name: 'booking', component: Stub },
      ],
    })
    await router.push('/bookings/review/h1')
    await router.isReady()
    const wrapper = mount(BookingReviewView, { global: { plugins: [router] } })
    await flushPromises()
    return { wrapper, router }
  }

  it('counts down to the server expiry, not the device clock', async () => {
    // The device is 3 minutes slow compared with the server.
    vi.setSystemTime(new Date('2026-11-27T09:57:00Z'))
    fetchMock.mockImplementation(async () => json(200, hold()))

    const { wrapper } = await mountReview()

    expect(wrapper.get('h2').text()).toBe('Riverside Makers Studio · Quiet Room')
    expect(wrapper.get('[data-testid="slot-time"]').text()).toContain('2026-12-01, 09:00–09:30')
    expect(wrapper.get('[data-testid="hold-countdown"]').text()).toBe('10:00')
    expect(wrapper.get('[data-testid="hold-expiry"]').text()).toMatch(/^Until 11:10\b.*, venue time/)
    expect(wrapper.get('[data-testid="total"]').text()).toContain('16.29')

    vi.advanceTimersByTime(65_000)
    await flushPromises()
    expect(wrapper.get('[data-testid="hold-countdown"]').text()).toBe('8:55')
  })

  it('asks the server again when the countdown runs out and offers a new slot', async () => {
    vi.setSystemTime(new Date('2026-11-27T10:00:00Z'))
    let reads = 0
    fetchMock.mockImplementation(async () => {
      reads++
      return json(200, reads === 1 ? hold() : hold({ status: 'expired', serverNowUtc: '2026-11-27T10:10:01+00:00' }))
    })

    const { wrapper } = await mountReview()
    vi.advanceTimersByTime(10 * 60_000 + 1_000)
    await flushPromises()

    expect(reads).toBe(2)
    expect(wrapper.find('[data-testid="confirm-booking"]').exists()).toBe(false)
    expect(wrapper.get('[data-testid="hold-expired"]').text()).toContain('back on sale')
    const again = wrapper.get('aside a')
    expect(again.text()).toBe('Pick a slot again')
    expect(again.attributes('href')).toBe('/venues/v1?date=2026-12-01&guests=2')
  })

  it('confirms with one key per tab, retries with the same key and opens the booking', async () => {
    vi.setSystemTime(new Date('2026-11-27T10:00:00Z'))
    const keys: string[] = []
    let confirms = 0
    fetchMock.mockImplementation(async (input, init) => {
      if (String(input) === '/api/bookings/confirm') {
        keys.push((init?.headers as Record<string, string>)['Idempotency-Key']!)
        confirms++
        if (confirms === 1) throw new TypeError('Failed to fetch')
        return json(200, { id: 'b1' })
      }
      return json(200, hold())
    })

    const { wrapper, router } = await mountReview()
    await wrapper.get('[data-testid="confirm-booking"]').trigger('click')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toContain('it will not book twice')

    await wrapper.get('[data-testid="confirm-booking"]').trigger('click')
    await flushPromises()

    expect(keys[0]).toMatch(/^confirm-/)
    expect(keys).toEqual([keys[0], keys[0]])
    expect(JSON.parse(String(fetchMock.mock.calls.find(([input]) => String(input) === '/api/bookings/confirm')?.[1]?.body))).toEqual({ holdId: 'h1' })
    expect(router.currentRoute.value.fullPath).toBe('/bookings/b1')
  })

  it('explains a conflict when another tab already confirmed the hold', async () => {
    vi.setSystemTime(new Date('2026-11-27T10:00:00Z'))
    let reads = 0
    fetchMock.mockImplementation(async (input) => {
      if (String(input) === '/api/bookings/confirm') {
        return json(409, { code: 'hold_already_confirmed', detail: 'This hold has already been confirmed.' })
      }
      reads++
      return json(200, reads === 1 ? hold() : hold({ status: 'confirmed', bookingId: 'b9' }))
    })

    const { wrapper } = await mountReview()
    await wrapper.get('[data-testid="confirm-booking"]').trigger('click')
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toContain('already confirmed, probably in another tab')
    expect(wrapper.get('[data-testid="existing-booking"]').attributes('href')).toBe('/bookings/b9')
    expect(wrapper.find('[data-testid="confirm-booking"]').exists()).toBe(false)
  })

  it('shows the server refusal when the hold ran out between the countdown and the click', async () => {
    vi.setSystemTime(new Date('2026-11-27T10:00:00Z'))
    let reads = 0
    fetchMock.mockImplementation(async (input) => {
      if (String(input) === '/api/bookings/confirm') return json(409, { code: 'hold_expired', detail: 'The hold has expired.' })
      reads++
      return json(200, reads === 1 ? hold() : hold({ status: 'expired' }))
    })

    const { wrapper } = await mountReview()
    await wrapper.get('[data-testid="confirm-booking"]').trigger('click')
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toContain('ran out before it could be confirmed')
    expect(wrapper.find('[data-testid="hold-expired"]').exists()).toBe(true)
  })

  it('sends an already confirmed hold straight to its booking', async () => {
    vi.setSystemTime(new Date('2026-11-27T10:00:00Z'))
    fetchMock.mockImplementation(async () => json(200, hold({ status: 'confirmed', bookingId: 'b3' })))

    const { router } = await mountReview()

    expect(router.currentRoute.value.fullPath).toBe('/bookings/b3')
  })

  it('treats someone else\'s hold as not found', async () => {
    fetchMock.mockImplementation(async () => json(404, { code: 'hold_not_found', detail: 'No hold with that id.' }))

    const { wrapper } = await mountReview()

    expect(wrapper.text()).toContain('does not exist or belongs to another account')
  })
})
