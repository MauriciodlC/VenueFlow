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
    await wrapper.get('form[role="search"]').trigger('submit')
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

  describe('describe what you need', () => {
    const parsed = {
      schemaVersion: 'search-intent-v1',
      filters: { city: 'Madrid', date: '2026-12-12', guests: 12 },
      unresolved: [
        {
          field: 'accessibility',
          code: 'accessibility_not_supported',
          message: "An access need was mentioned; search doesn't filter on it.",
        },
      ],
      dateResolution: {
        input: 'saturday',
        value: '2026-12-12',
        today: '2026-12-11',
        timeZone: 'Europe/Madrid',
        rule: 'the next Saturday on or after today (today counts)',
      },
      verifiedAvailability: false,
      model: { provider: 'mock', model: 'mock-intent-v1', promptVersion: 'search-intent-prompt.v1', promptHash: 'h' },
    }

    it('suggests filters the guest can edit before searching', async () => {
      const bodies: unknown[] = []
      fetchMock.mockImplementation(async (input, init) => {
        const url = String(input)
        if (url.startsWith('/api/venues/cities')) return json(200, ['Bogota', 'Madrid'])
        if (url === '/api/search/parse-intent') {
          bodies.push(JSON.parse(String(init?.body)))
          return json(200, parsed)
        }
        return json(200, page([]))
      })
      const { wrapper, router } = await mountAt('/')
      await flushPromises()

      await wrapper.get('textarea[name="intent"]').setValue('workshop for 12 in Madrid on Saturday, step-free')
      await wrapper.get('form.intent-search').trigger('submit')
      await flushPromises()

      expect(bodies[0]).toMatchObject({ query: 'workshop for 12 in Madrid on Saturday, step-free' })
      expect(typeof (bodies[0] as { timeZone: unknown }).timeZone).toBe('string')
      const drawer = wrapper.get('[data-testid="intent-drawer"]')
      expect(drawer.text()).toContain("don't mean a venue is free")
      expect(drawer.text()).toContain('“saturday” read as the next Saturday')
      expect(wrapper.get('[data-testid="intent-unresolved"]').text()).toContain('An access need was mentioned')
      expect((wrapper.get('select[name="intent-city"]').element as HTMLSelectElement).value).toBe('Madrid')
      expect(router.currentRoute.value.query).toEqual({})

      await wrapper.get('input[name="intent-guests"]').setValue('10')
      await wrapper.findAll('.intent-actions button')[0].trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.query).toEqual({ city: 'Madrid', date: '2026-12-12', guests: '10' })
      expect(wrapper.find('[data-testid="intent-drawer"]').exists()).toBe(false)
    })

    it('falls back to the filter form when suggestions are unavailable', async () => {
      respond((url) => {
        if (url.startsWith('/api/venues/cities')) return json(200, ['Madrid'])
        if (url === '/api/search/parse-intent') return json(503, { code: 'intent_unavailable', detail: 'off' })
        return json(200, page([harbor]))
      })
      const { wrapper } = await mountAt('/')
      await flushPromises()

      await wrapper.get('textarea[name="intent"]').setValue('anything')
      await wrapper.get('form.intent-search').trigger('submit')
      await flushPromises()

      expect(wrapper.get('form.intent-search [role="alert"]').text()).toContain('Use the filters below')
      expect(wrapper.find('[data-testid="intent-drawer"]').exists()).toBe(false)
      expect(wrapper.findAll('[data-testid="result"]')).toHaveLength(1)
    })

    it('asks for a description instead of sending an empty one', async () => {
      respond((url) => (url.startsWith('/api/venues/cities') ? json(200, []) : json(200, page([]))))
      const { wrapper } = await mountAt('/')
      await flushPromises()
      fetchMock.mockClear()

      await wrapper.get('form.intent-search').trigger('submit')
      await flushPromises()

      expect(fetchMock).not.toHaveBeenCalled()
      expect(wrapper.get('form.intent-search [role="alert"]').text()).toBe('Describe what you are looking for first.')
    })
  })
})
