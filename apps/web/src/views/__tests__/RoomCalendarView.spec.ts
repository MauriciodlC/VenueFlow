import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import RoomCalendarView from '@/views/RoomCalendarView.vue'

const Stub = { template: '<div />' }

const venue = { id: 'v1', name: 'Riverside Makers Studio', timeZoneId: 'Europe/Madrid', status: 'Published', revision: 2, rooms: [] }
const rooms = [{ id: 'r1', name: 'Workshop Hall', capacity: 24, ruleCount: 1, exceptionCount: 0, scheduleRevision: 4 }]
const schedule = {
  venueId: 'v1',
  roomId: 'r1',
  roomName: 'Workshop Hall',
  roomCapacity: 24,
  timeZoneId: 'Europe/Madrid',
  revision: 4,
  rules: [{ id: 'rule-sun', weekday: 'sunday', startLocal: '01:00', endLocal: '05:00', slotMinutes: 60 }],
  exceptions: [],
}
const autumnSlots = {
  roomId: 'r1',
  timeZoneId: 'Europe/Madrid',
  from: '2026-10-19',
  to: '2026-10-25',
  slots: [
    { localDate: '2026-10-25', localStart: '01:00', localEnd: '02:00', startUtc: '2026-10-24T23:00:00Z', endUtc: '2026-10-25T00:00:00Z', utcOffset: '+02:00', capacity: 24, capacityLimited: false },
    { localDate: '2026-10-25', localStart: '02:00', localEnd: '03:00', startUtc: '2026-10-25T00:00:00Z', endUtc: '2026-10-25T01:00:00Z', utcOffset: '+02:00', capacity: 24, capacityLimited: false },
    { localDate: '2026-10-25', localStart: '03:00', localEnd: '04:00', startUtc: '2026-10-25T02:00:00Z', endUtc: '2026-10-25T03:00:00Z', utcOffset: '+01:00', capacity: 24, capacityLimited: false },
    { localDate: '2026-10-25', localStart: '04:00', localEnd: '05:00', startUtc: '2026-10-25T03:00:00Z', endUtc: '2026-10-25T04:00:00Z', utcOffset: '+01:00', capacity: 24, capacityLimited: false },
  ],
  skipped: [],
}

function json(status: number, body: unknown, etag?: string) {
  const headers: Record<string, string> = { 'Content-Type': 'application/json' }
  if (etag) headers.ETag = etag
  return new Response(JSON.stringify(body), { status, headers })
}

describe('RoomCalendarView', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    setActivePinia(createPinia())
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  async function mountWeek(week: string) {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/host/venues/:id', name: 'host-venue-edit', component: Stub },
        { path: '/host/venues/:id/calendar', name: 'host-venue-calendar', component: RoomCalendarView },
      ],
    })
    await router.push(`/host/venues/v1/calendar?week=${week}`)
    await router.isReady()
    const wrapper = mount(RoomCalendarView, { global: { plugins: [router] } })
    await flushPromises()
    return { router, wrapper }
  }

  function respondWith(routes: Record<string, (init?: RequestInit) => Response>) {
    fetchMock.mockImplementation(async (input, init) => {
      const key = `${init?.method ?? 'GET'} ${String(input)}`
      const match = Object.keys(routes).find((prefix) => key.startsWith(prefix))
      if (!match) throw new Error(`Unexpected request ${key}`)
      return routes[match]!(init)
    })
  }

  it('shows the week in the venue timezone with the fall-back night explained', async () => {
    respondWith({
      'GET /api/host/venues/v1/rooms/r1/schedule': () => json(200, schedule, '"4"'),
      'GET /api/host/venues/v1/rooms/r1/slots': () => json(200, autumnSlots),
      'GET /api/host/venues/v1/rooms': () => json(200, rooms),
      'GET /api/host/venues/v1': () => json(200, venue, '"2"'),
    })

    const { wrapper } = await mountWeek('2026-10-22')

    expect(fetchMock).toHaveBeenCalledWith('/api/host/venues/v1/rooms/r1/slots?from=2026-10-19&to=2026-10-25', expect.anything())
    expect(wrapper.get('h1').text()).toBe('Riverside Makers Studio calendar')
    expect(wrapper.get('.timezone-note').text()).toContain('Europe/Madrid')
    expect(wrapper.get('.timezone-note').text()).toContain('UTC+02:00')
    expect(wrapper.get('.clock-change').text()).toBe(
      'Clocks go back on Sun 25 Oct (UTC+02:00 → UTC+01:00). The repeated hour is offered once, at its first occurrence.',
    )

    const sunday = wrapper.get('[data-date="2026-10-25"]')
    expect(sunday.findAll('.slot .slot-time').map((item) => item.text())).toEqual(['01:00–02:00', '02:00–03:00', '03:00–04:00', '04:00–05:00'])
    // On the change day each slot says which offset it is in.
    expect(sunday.findAll('.slot-offset').map((item) => item.text())).toEqual(['UTC+02:00', 'UTC+02:00', 'UTC+01:00', 'UTC+01:00'])
    expect(wrapper.get('[data-date="2026-10-19"]').text()).toContain('Not open on mondays.')
  })

  it('adds a capacity limit with If-Match and shows the server result', async () => {
    let saved: RequestInit | undefined
    const limited = {
      ...schedule,
      revision: 5,
      exceptions: [{ id: 'x1', date: '2026-10-25', startLocal: '03:00', endLocal: '05:00', kind: 'capacity_limit', capacity: 10, note: 'Half staff' }],
    }
    respondWith({
      'PUT /api/host/venues/v1/rooms/r1/schedule': (init) => {
        saved = init
        return json(200, limited, '"5"')
      },
      'GET /api/host/venues/v1/rooms/r1/schedule': () => json(200, schedule, '"4"'),
      'GET /api/host/venues/v1/rooms/r1/slots': () => json(200, autumnSlots),
      'GET /api/host/venues/v1/rooms': () => json(200, rooms),
      'GET /api/host/venues/v1': () => json(200, venue, '"2"'),
    })
    const { wrapper } = await mountWeek('2026-10-25')

    await wrapper.get('input[name="exceptionDate"]').setValue('2026-10-25')
    await wrapper.get('input[value="capacity_limit"]').setValue(true)
    await wrapper.get('input[name="capacity"]').setValue('10')
    await wrapper.get('input[name="wholeDay"]').setValue(false)
    await wrapper.get('input[name="startLocal"]').setValue('03:00')
    await wrapper.get('input[name="endLocal"]').setValue('05:00')
    await wrapper.get('input[name="note"]').setValue('Half staff')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect((saved?.headers as Record<string, string>)['If-Match']).toBe('"4"')
    expect(JSON.parse(String(saved?.body))).toEqual({
      rules: [{ weekday: 'sunday', startLocal: '01:00', endLocal: '05:00', slotMinutes: 60 }],
      exceptions: [{ date: '2026-10-25', startLocal: '03:00', endLocal: '05:00', kind: 'capacity_limit', capacity: 10, note: 'Half staff' }],
    })
    expect(wrapper.get('[role="status"]').text()).toBe('Capacity limit added for Sun 25 Oct.')
    expect(wrapper.get('[data-date="2026-10-25"] .day-exception').text()).toContain('Capacity 10 from 03:00 to 05:00')
    expect(wrapper.find('button[aria-label="Remove Capacity 10 from 03:00 to 05:00 on Sun 25 Oct"]').exists()).toBe(true)
  })

  it('does not save an invalid limit and explains a conflicting edit', async () => {
    respondWith({
      'PUT /api/host/venues/v1/rooms/r1/schedule': () =>
        json(412, { code: 'revision_mismatch', detail: 'The schedule changed while you were saving.' }),
      'GET /api/host/venues/v1/rooms/r1/schedule': () => json(200, schedule, '"4"'),
      'GET /api/host/venues/v1/rooms/r1/slots': () => json(200, autumnSlots),
      'GET /api/host/venues/v1/rooms': () => json(200, rooms),
      'GET /api/host/venues/v1': () => json(200, venue, '"2"'),
    })
    const { wrapper } = await mountWeek('2026-10-25')

    await wrapper.get('input[value="capacity_limit"]').setValue(true)
    await wrapper.get('input[name="capacity"]').setValue('30')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('The room already has 24 seats; a limit must be lower.')
    expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'PUT')).toBe(false)

    await wrapper.get('input[value="closure"]').setValue(true)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toContain("Someone else changed this room's schedule")
    expect(wrapper.find('[role="alert"] button').text()).toBe('Reload schedule')
  })

  it('tells a host without access that the venue is not theirs', async () => {
    respondWith({
      'GET /api/host/venues/v1/rooms': () => json(404, { code: 'venue_not_found' }),
      'GET /api/host/venues/v1': () => json(404, { code: 'venue_not_found' }),
    })
    const { wrapper } = await mountWeek('2026-10-25')

    expect(wrapper.get('[role="alert"]').text()).toBe('This venue or room does not exist or belongs to another host.')
    expect(wrapper.find('form').exists()).toBe(false)
  })
})
