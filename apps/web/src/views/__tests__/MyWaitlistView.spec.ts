import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import MyWaitlistView from '@/views/MyWaitlistView.vue'
import type { WaitlistEntry } from '@/api/waitlist'

const Stub = { template: '<div />' }

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function iso(offsetMs: number): string {
  return new Date(Date.now() + offsetMs).toISOString()
}

function entry(overrides: Partial<WaitlistEntry>): WaitlistEntry {
  return {
    id: 'w-wait',
    status: 'waiting',
    position: 3,
    partySize: 2,
    joinedAtUtc: iso(-3_600_000),
    closedAtUtc: null,
    venueId: 'v1',
    venueName: 'Riverside Makers Studio',
    roomName: 'Quiet Room',
    timeZoneId: 'Europe/Madrid',
    slotStartUtc: '2026-12-20T10:00:00Z',
    slotEndUtc: '2026-12-20T10:30:00Z',
    offer: null,
    serverNowUtc: iso(0),
    ...overrides,
  }
}

const offered = entry({
  id: 'w-offer',
  status: 'offered',
  position: null,
  venueName: 'Harbor Loft',
  joinedAtUtc: iso(-7_200_000),
  offer: { id: 'o1', status: 'pending', holdId: 'h1', createdAtUtc: iso(-60_000), expiresAtUtc: iso(29 * 60_000), bookingId: null },
})

describe('MyWaitlistView', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
    sessionStorage.clear()
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  async function mountView(handlers: Record<string, (init?: RequestInit) => Response>) {
    fetchMock.mockImplementation(async (input, init) => {
      const url = String(input)
      for (const [path, handler] of Object.entries(handlers)) if (url === path) return handler(init)
      return json(404, { code: 'not_found' })
    })
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/', name: 'search', component: Stub },
        { path: '/me/waitlist', name: 'my-waitlist', component: MyWaitlistView },
        { path: '/bookings/:bookingId', name: 'booking', component: Stub },
      ],
    })
    await router.push('/me/waitlist')
    await router.isReady()
    const wrapper = mount(MyWaitlistView, { global: { plugins: [router] } })
    await flushPromises()
    return { wrapper, router }
  }

  it('shows offers first with a countdown, and the queue place of waiting entries', async () => {
    const { wrapper } = await mountView({ '/api/waitlist': () => json(200, [entry({}), offered]) })

    const rows = wrapper.findAll('.waitlist > li')
    expect(rows.map((row) => row.attributes('data-testid'))).toEqual(['waitlist-w-offer', 'waitlist-w-wait'])
    expect(rows[0]!.get('[data-testid="waitlist-status"]').text()).toBe('Seats offered')
    expect(rows[0]!.get('[data-testid="offer-countdown"]').text()).toMatch(/^(29|28):\d\d$/)
    expect(rows[1]!.text()).toContain('3rd in line')
    expect(rows[1]!.find('[data-testid="accept-offer"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('accepts an offer with one key and opens the booking', async () => {
    const keys: string[] = []
    const { wrapper, router } = await mountView({
      '/api/waitlist': () => json(200, [offered]),
      '/api/waitlist-offers/o1/accept': (init) => {
        keys.push((init?.headers as Record<string, string>)['Idempotency-Key']!)
        return json(201, { id: 'b9' })
      },
    })

    await wrapper.get('[data-testid="accept-offer"]').trigger('click')
    await flushPromises()

    expect(keys).toHaveLength(1)
    expect(keys[0]).toMatch(/^waitlist-accept-/)
    expect(router.currentRoute.value.fullPath).toBe('/bookings/b9')
    expect(sessionStorage.getItem('venueflow:intent:waitlist-accept:o1')).toBeNull()
    wrapper.unmount()
  })

  it('explains an offer that ran out on the server and reloads the list', async () => {
    let lists = 0
    const { wrapper } = await mountView({
      '/api/waitlist': () => {
        lists++
        return json(200, lists === 1 ? [offered] : [{ ...offered, status: 'lapsed', offer: { ...offered.offer!, status: 'expired' } }])
      },
      '/api/waitlist-offers/o1/accept': () => json(409, { code: 'waitlist_offer_expired', detail: 'The offer expired.' }),
    })

    await wrapper.get('[data-testid="accept-offer"]').trigger('click')
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toBe('This offer ran out and the seats went back to the queue.')
    expect(wrapper.get('[data-testid="waitlist-status"]').text()).toBe('Offer ran out')
    expect(wrapper.find('[data-testid="accept-offer"]').exists()).toBe(false)
    expect(lists).toBe(2)
    wrapper.unmount()
  })

  it('asks before declining, then shows the entry as declined', async () => {
    const declines: string[] = []
    const { wrapper } = await mountView({
      '/api/waitlist': () => json(200, [offered]),
      '/api/waitlist-offers/o1/decline': (init) => {
        declines.push(String(init?.method))
        return json(200, { ...offered, status: 'declined', offer: { ...offered.offer!, status: 'declined' } })
      },
    })

    await wrapper.get('[data-testid="decline-offer"]').trigger('click')
    expect(declines).toEqual([])
    expect(wrapper.text()).toContain('Give the seats to the next person in line?')
    await wrapper.get('[data-testid="decline-confirm"]').trigger('click')
    await flushPromises()

    expect(declines).toEqual(['POST'])
    expect(wrapper.get('[data-testid="waitlist-status"]').text()).toBe('Declined')
    expect(wrapper.get('[role="status"]').text()).toContain('they go to the next person in line')
    wrapper.unmount()
  })

  it('links a booked entry to its booking and says when the list is empty', async () => {
    const booked = entry({ status: 'booked', position: null, offer: { ...offered.offer!, status: 'accepted', bookingId: 'b7' } })
    const { wrapper } = await mountView({ '/api/waitlist': () => json(200, [booked]) })
    expect(wrapper.get('a[href="/bookings/b7"]').text()).toBe('View booking')
    wrapper.unmount()

    const empty = await mountView({ '/api/waitlist': () => json(200, []) })
    expect(empty.wrapper.text()).toContain('You are not on any waitlist.')
    empty.wrapper.unmount()
  })
})
