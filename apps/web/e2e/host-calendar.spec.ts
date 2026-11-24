import { expect, test, type APIRequestContext } from '@playwright/test'
import { demoAccounts, demoRooms, demoVenues, signIn } from './support'

/**
 * Creates a Europe/Madrid venue with one room that opens Sunday nights from
 * 00:00 to 05:00 in hour slots, straight through the API. Each test gets its
 * own venue, so the tests can run in parallel and never touch the seed data.
 */
async function createNightVenue(request: APIRequestContext, name: string): Promise<{ venueId: string; roomId: string }> {
  const created = await request.post('/api/host/venues', { data: { name, timeZoneId: 'Europe/Madrid' } })
  expect(created.status()).toBe(201)
  const venueId = (await created.json()).id as string

  const saved = await request.put(`/api/host/venues/${venueId}`, {
    headers: { 'If-Match': created.headers().etag! },
    data: { name, timeZoneId: 'Europe/Madrid', rooms: [{ id: null, name: 'Night room', capacity: 12 }] },
  })
  expect(saved.status()).toBe(200)
  const roomId = (await saved.json()).rooms[0].id as string

  const schedule = await request.put(`/api/host/venues/${venueId}/rooms/${roomId}/schedule`, {
    headers: { 'If-Match': '"0"' },
    data: { rules: [{ weekday: 'sunday', startLocal: '00:00', endLocal: '05:00', slotMinutes: 60 }], exceptions: [] },
  })
  expect(schedule.status()).toBe(200)
  return { venueId, roomId }
}

const slotTimes = (page: import('@playwright/test').Page, date: string) =>
  page.locator(`[data-date="${date}"] .slot:not(.slot-skipped) .slot-time`)

test.describe('host calendar', () => {
  test('spring forward: the missing hour is shown as not offered', async ({ page }) => {
    await signIn(page, demoAccounts.host, '/host')
    const { venueId } = await createNightVenue(page.request, `E2E spring ${Date.now()}`)

    await page.goto(`/host/venues/${venueId}/calendar?week=2026-03-29`)
    await expect(page.getByRole('heading', { level: 2, name: 'Mon 23 Mar – Sun 29 Mar' })).toBeVisible()
    await expect(page.locator('.timezone-note')).toContainText('Europe/Madrid (UTC+01:00 on Mon 23 Mar)')
    await expect(page.locator('.clock-change')).toHaveText(
      'Clocks go forward on Sun 29 Mar (UTC+01:00 → UTC+02:00). Start times that do not exist that night are not offered.',
    )

    await expect(slotTimes(page, '2026-03-29')).toHaveText(['00:00–01:00', '01:00–02:00', '03:00–04:00', '04:00–05:00'])
    await expect(page.locator('[data-date="2026-03-29"] .slot-skipped')).toHaveText(
      /02:00–03:00\s+not offered: this time does not exist when the clocks go forward/,
    )
    await expect(page.locator('[data-date="2026-03-29"] .slot-offset')).toHaveText(['UTC+01:00', 'UTC+01:00', 'UTC+02:00', 'UTC+02:00'])
  })

  test('fall back: the repeated hour is offered once and a closure removes the night', async ({ page }, testInfo) => {
    await signIn(page, demoAccounts.host, '/host')
    const { venueId } = await createNightVenue(page.request, `E2E autumn ${Date.now()}`)

    await page.goto(`/host/venues/${venueId}/calendar?week=2026-10-25`)
    await expect(page.locator('.clock-change')).toContainText('Clocks go back on Sun 25 Oct (UTC+02:00 → UTC+01:00)')
    await expect(slotTimes(page, '2026-10-25')).toHaveText(['00:00–01:00', '01:00–02:00', '02:00–03:00', '03:00–04:00', '04:00–05:00'])
    await expect(page.locator('[data-date="2026-10-25"] .slot-offset')).toHaveText([
      'UTC+02:00',
      'UTC+02:00',
      'UTC+02:00',
      'UTC+01:00',
      'UTC+01:00',
    ])
    await testInfo.attach('fall-back-week', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' })

    // A capacity limit on part of the night, then a closure for all of it.
    await page.getByLabel('Date', { exact: true }).fill('2026-10-25')
    await page.getByRole('radio', { name: 'Capacity limit' }).check()
    await page.getByLabel('Seats on sale').fill('4')
    await page.getByLabel('Whole day').uncheck()
    await page.getByLabel('From (local time)').fill('03:00')
    await page.getByLabel('To (local time)').fill('05:00')
    await page.getByRole('button', { name: 'Add to calendar' }).click()
    await expect(page.getByRole('status')).toHaveText('Capacity limit added for Sun 25 Oct.')
    await expect(page.locator('[data-date="2026-10-25"] .slot-capacity')).toHaveText([
      '12 seats',
      '12 seats',
      '12 seats',
      '4 of 12 seats',
      '4 of 12 seats',
    ])

    await page.getByLabel('Date', { exact: true }).fill('2026-10-25')
    await page.getByRole('radio', { name: 'Closure' }).check()
    await page.getByRole('button', { name: 'Add to calendar' }).click()
    await expect(page.getByRole('status')).toHaveText('Closure added for Sun 25 Oct.')
    await expect(page.locator('[data-date="2026-10-25"]')).toContainText('Closed all day')
    await expect(slotTimes(page, '2026-10-25')).toHaveCount(0)

    await page.getByRole('button', { name: 'Remove Closed all day on Sun 25 Oct' }).click()
    await expect(page.getByRole('status')).toHaveText('Removed: closed all day on Sun 25 Oct.')
    await expect(slotTimes(page, '2026-10-25')).toHaveCount(5)
  })

  test('a fixed-offset venue keeps its offset while other zones change clocks', async ({ page }) => {
    await signIn(page, demoAccounts.host, '/host')

    // Sunday 1 November 2026: New York falls back, Bogota stays at UTC-05:00.
    await page.goto(`/host/venues/${demoVenues.harborLoft}/calendar?room=${demoRooms.mainLoft}&week=2026-11-01`)
    await expect(page.locator('.timezone-note')).toContainText('America/Bogota (UTC-05:00 on Mon 26 Oct)')
    await expect(page.locator('.clock-change')).toHaveCount(0)
    await expect(slotTimes(page, '2026-10-31')).toHaveText([
      '08:00–10:00',
      '10:00–12:00',
      '12:00–14:00',
      '14:00–16:00',
      '16:00–18:00',
      '18:00–20:00',
    ])
    await expect(page.locator('[data-date="2026-11-01"]')).toContainText('Not open on sundays.')
  })

  test("another host cannot open or change a venue's calendar", async ({ page }) => {
    await signIn(page, demoAccounts.otherHost, '/host')

    await page.goto(`/host/venues/${demoVenues.riversideStudio}/calendar`)
    await expect(page.getByRole('alert')).toHaveText('This venue or room does not exist or belongs to another host.')
    await expect(page.getByRole('button', { name: 'Add to calendar' })).toHaveCount(0)

    const response = await page.request.put(
      `/api/host/venues/${demoVenues.riversideStudio}/rooms/${demoRooms.workshopHall}/schedule`,
      { headers: { 'If-Match': '*' }, data: { rules: [], exceptions: [] } },
    )
    expect(response.status()).toBe(404)
    expect((await response.json()).code).toBe('venue_not_found')
  })
})
