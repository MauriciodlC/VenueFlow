import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import SearchView from '@/views/SearchView.vue'

const Stub = { template: '<div />' }

const harbor = {
  id: 'h1',
  name: 'Harbor Coworking Loft',
  city: 'Bogota',
  timeZoneId: 'America/Bogota',
  description: 'Open-plan loft.',
  accessibilityNotes: 'Lift to the third floor.',
  roomCount: 2,
  maxRoomCapacity: 40,
  currency: 'COP',
  currencyExponent: 2,
  fromHourlyRateMinor: 2_500_000,
  availableSlotCount: null,
}
const unpriced = { ...harbor, id: 'u1', name: 'Unpriced Hall', currency: null, currencyExponent: null, fromHourlyRateMinor: null }

function json(status: number, body: unknown) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function page(items: unknown[], extra: Record<string, unknown> = {}) {
  return { items, page: 1, pageSize: 6, totalItems: items.length, totalPages: 1, city: null, date: null, guests: 1, ...extra }
}

describe('SearchView', () => {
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
        { path: '/', name: 'search', component: SearchView },
        { path: '/venues/:id', name: 'venue', component: Stub },
      ],
    })
    await router.push(path)
    await router.isReady()
    const wrapper = mount(SearchView, { global: { plugins: [router] } })
    return { wrapper, router }
  }

  function respond(handler: (url: string) => Response | Promise<Response>) {
    fetchMock.mockImplementation(async (input) => handler(String(input)))
  }

  it('shows skeletons while searching, then results with exact prices', async () => {
    let release: () => void = () => {}
    const gate = new Promise<void>((resolve) => (release = resolve))
    respond(async (url) => {
      if (url.startsWith('/api/venues/cities')) return json(200, ['Bogota', 'Madrid'])
      await gate
      return json(200, page([harbor, unpriced], { totalItems: 2 }))
    })

    const { wrapper } = await mountAt('/')
    await flushPromises()
    expect(wrapper.findAll('[data-testid="result-skeleton"]')).toHaveLength(3)

    release()
    await flushPromises()
    const results = wrapper.findAll('[data-testid="result"]')
    expect(results).toHaveLength(2)
    expect(results[0].text()).toContain('Harbor Coworking Loft')
    expect(results[0].text()).toContain('25,000.00')
    expect(results[0].text()).toContain('Access: Lift to the third floor.')
    expect(results[1].text()).toContain('Prices not published yet')
    expect(wrapper.text()).toContain('2 venues for 1 guest')
    expect(wrapper.findAll('select option').map((option) => option.text())).toEqual(['Any city', 'Bogota', 'Madrid'])
  })

  it('searches with the URL filters and links to the venue with date and guests', async () => {
    respond((url) =>
      url.startsWith('/api/venues/cities')
        ? json(200, ['Bogota'])
        : json(200, page([{ ...harbor, availableSlotCount: 6 }], { city: 'Bogota', date: '2026-12-05', guests: 10 })),
    )

    const { wrapper } = await mountAt('/?city=Bogota&date=2026-12-05&guests=10')
    await flushPromises()

    const searchCall = fetchMock.mock.calls.map(([input]) => String(input)).find((url) => !url.includes('cities'))
    expect(searchCall).toBe('/api/venues?city=Bogota&date=2026-12-05&guests=10&page=1&pageSize=6')
    expect(wrapper.text()).toContain('in Bogota for 10 guests with free slots on 2026-12-05')
    expect(wrapper.text()).toContain('6 free slots')
    expect(wrapper.get('[data-testid="result"] a').attributes('href')).toBe('/venues/h1?guests=10&date=2026-12-05')
  })

  it('puts a new search in the URL and starts again from page one', async () => {
    respond((url) => (url.startsWith('/api/venues/cities') ? json(200, ['Bogota', 'Madrid']) : json(200, page([]))))
    const { wrapper, router } = await mountAt('/?page=3')
    await flushPromises()

    await wrapper.get('select[name="city"]').setValue('Madrid')
    await wrapper.get('input[name="guests"]').setValue('12')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(router.currentRoute.value.query).toEqual({ city: 'Madrid', guests: '12' })
    expect(wrapper.text()).toContain('No published venue matches')
  })

  it('pages through results', async () => {
    respond((url) =>
      url.startsWith('/api/venues/cities') ? json(200, []) : json(200, page([harbor], { totalItems: 7, totalPages: 2 })),
    )
    const { wrapper, router } = await mountAt('/')
    await flushPromises()

    expect(wrapper.text()).toContain('Page 1 of 2')
    const [previous, next] = wrapper.findAll('.pagination button')
    expect(previous.attributes('disabled')).toBeDefined()
    await next.trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.query).toEqual({ page: '2' })
  })

  it('shows the API problem when the search is rejected', async () => {
    respond((url) =>
      url.startsWith('/api/venues/cities')
        ? json(200, [])
        : json(422, { code: 'date_out_of_range', detail: 'date must be between today and 365 days ahead.' }),
    )
    const { wrapper } = await mountAt('/?date=2030-01-01')
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toBe('date must be between today and 365 days ahead.')
  })
})
