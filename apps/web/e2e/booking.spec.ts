import { expect, test, type Page } from '@playwright/test'
import { demoAccounts, demoVenues, signIn } from './support'

/**
 * A guest reserves a seat end to end (search → quote → hold → confirm), then
 * tries to confirm the same hold again from a second tab. Each tab keeps its
 * own idempotency keys (sessionStorage), so the second attempt must get a
 * clear "already confirmed" conflict and point at the one booking that exists.
 *
 * The Quiet Room at Riverside has 8 seats in 30-minute weekday slots. Each
 * run books one seat in the first slot that still has room, so reruns move
 * along the day instead of failing.
 */

/** A weekday at least three days ahead, skipping the demo closures (8, 24, 25 Dec). */
function nextWednesday(): string {
  const day = new Date()
  day.setUTCDate(day.getUTCDate() + 3)
  const closed = (date: Date) => date.getUTCMonth() === 11 && [8, 24, 25].includes(date.getUTCDate())
  while (day.getUTCDay() !== 3 || closed(day)) day.setUTCDate(day.getUTCDate() + 1)
  return day.toISOString().slice(0, 10)
}

async function holdFirstQuietRoomSlot(page: Page, date: string): Promise<string> {
  await page.goto(`/venues/${demoVenues.riversideStudio}?date=${date}`)
  const quietRoom = page.getByRole('region', { name: 'Quiet Room' })
  const slot = quietRoom.locator('.slot-choice').first()
  await expect(slot).toBeVisible()
  const time = (await slot.locator('.slot-time').innerText()).trim()
  await slot.click()
  await expect(page.getByTestId('total')).toBeVisible()

  await page.getByRole('button', { name: 'Save this quote' }).click()
  await expect(page.getByText('Quote saved.')).toBeVisible()
  await page.getByTestId('hold-seats').click()
  await expect(page).toHaveURL(/\/bookings\/review\/[0-9a-f-]{36}$/)
  return time
}

test.describe('guest reservation', () => {
  test('holds, confirms and rejects a second confirmation from a duplicate tab', async ({ page, context }) => {
    const date = nextWednesday()
    await signIn(page, demoAccounts.guest)

    const time = await holdFirstQuietRoomSlot(page, date)
    const reviewUrl = page.url()

    await expect(page.getByRole('heading', { name: 'Review your booking' })).toBeVisible()
    await expect(page.getByTestId('slot-time')).toContainText(`${date}, ${time}`)
    await expect(page.getByText('1 seat held')).toBeVisible()
    // The server sets 10 minutes; the timer starts at or just under that and keeps running.
    const countdown = page.getByTestId('hold-countdown')
    await expect(countdown).toHaveText(/^(10:00|9:[0-5]\d)$/)
    const first = await countdown.innerText()
    await expect(countdown).not.toHaveText(first, { timeout: 3_000 })
    await expect(page.getByTestId('hold-expiry')).toContainText('venue time')

    // A second tab of the same session opens the same review page.
    const duplicate = await context.newPage()
    await duplicate.goto(reviewUrl)
    await expect(duplicate.getByTestId('confirm-booking')).toBeEnabled()

    await page.getByTestId('confirm-booking').click()
    await expect(page).toHaveURL(/\/bookings\/[0-9a-f-]{36}$/)
    await expect(page.getByRole('heading', { name: 'Booking confirmed' })).toBeVisible()
    const code = (await page.getByTestId('confirmation-code').innerText()).trim()
    expect(code).toMatch(/^VF-[A-Z0-9]{4}-[A-Z0-9]{4}$/)
    await expect(page.getByTestId('booking-status')).toHaveText('confirmed')
    const bookingUrl = page.url()

    await duplicate.getByTestId('confirm-booking').click()
    await expect(duplicate.getByRole('alert')).toContainText('already confirmed, probably in another tab')
    await expect(duplicate.getByTestId('confirm-booking')).toHaveCount(0)
    await duplicate.getByTestId('existing-booking').click()
    await expect(duplicate).toHaveURL(bookingUrl)
    await expect(duplicate.getByTestId('confirmation-code')).toHaveText(code)

    // Coming back to the review page later goes straight to the booking.
    await page.goto(reviewUrl)
    await expect(page).toHaveURL(bookingUrl)
  })

  test('the API replays a retried confirmation and refuses a second key for the same hold', async ({ page }) => {
    const date = nextWednesday()
    await signIn(page, demoAccounts.guest)
    await holdFirstQuietRoomSlot(page, date)
    const holdId = page.url().split('/').pop()!

    const confirm = (key: string) =>
      page.request.post('/api/bookings/confirm', { data: { holdId }, headers: { 'Idempotency-Key': key } })

    const created = await confirm(`e2e-confirm-${holdId}`)
    const replayed = await confirm(`e2e-confirm-${holdId}`)
    const otherTab = await confirm(`e2e-other-tab-${holdId}`)

    expect(created.status()).toBe(201)
    expect(replayed.status()).toBe(200)
    expect(replayed.headers()['idempotent-replayed']).toBe('true')
    expect((await replayed.json()).confirmationCode).toBe((await created.json()).confirmationCode)
    expect(otherTab.status()).toBe(409)
    expect((await otherTab.json()).code).toBe('hold_already_confirmed')
  })
})
