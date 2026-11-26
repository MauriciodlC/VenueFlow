import { expect, test, type Page } from '@playwright/test'
import { catalogVenues, demoAccounts, signIn } from './support'

/**
 * Discovery and quotes on the 30-venue catalog (`seed --catalog`, which
 * `scripts/dev.sh setup` runs) plus the two demo venues: 28 published venues,
 * two in review and two drafts that must never show up.
 */

const PUBLISHED_COUNT = 28
/** The search page shows six results per page. */
const PAGES = Math.ceil(PUBLISHED_COUNT / 6)
const HIDDEN = ['Chamberí Loft', 'Lavapiés Print Shop', 'Hackney Workshop', 'Tribeca Gallery']

/** The next Saturday at least two days ahead (UTC), so every slot that day is still in the future. */
function nextSaturday(): string {
  const day = new Date()
  day.setUTCDate(day.getUTCDate() + 2)
  while (day.getUTCDay() !== 6) day.setUTCDate(day.getUTCDate() + 1)
  return day.toISOString().slice(0, 10)
}

async function resultNames(page: Page): Promise<string[]> {
  return page.getByTestId('result').getByRole('heading').allInnerTexts()
}

async function search(page: Page, filters: { city?: string; date?: string; guests?: number }) {
  await page.goto('/')
  await expect(page.getByTestId('result').first()).toBeVisible()
  if (filters.city) await page.locator('select[name="city"]').selectOption(filters.city)
  if (filters.date) await page.locator('input[name="date"]').fill(filters.date)
  if (filters.guests) await page.locator('input[name="guests"]').fill(String(filters.guests))
  await page.getByRole('button', { name: 'Search' }).click()
  await expect(page.locator('.results-summary')).toBeVisible()
}

test.describe('search and quotes on the catalog', () => {
  test('pages through every published venue in name order and never shows unpublished ones', async ({ page }) => {
    await page.goto('/')
    await expect(page.locator('.results-summary')).toHaveText(`${PUBLISHED_COUNT} venues for 1 guest`)
    await expect(page.getByText(`Page 1 of ${PAGES}`)).toBeVisible()

    const cityOptions = await page.locator('select[name="city"] option').allInnerTexts()
    expect(cityOptions.filter((city) => city.trim().toLowerCase() === 'madrid')).toHaveLength(1)

    const names: string[] = []
    for (let number = 1; number <= PAGES; number++) {
      if (number > 1) {
        await page.getByRole('button', { name: 'Next' }).click()
        await expect(page).toHaveURL(new RegExp(`page=${number}`))
        await expect(page.getByText(`Page ${number} of ${PAGES}`)).toBeVisible()
      }
      await expect(page.getByTestId('result').first()).toBeVisible()
      names.push(...(await resultNames(page)))
    }

    expect(names).toHaveLength(PUBLISHED_COUNT)
    expect(new Set(names).size).toBe(PUBLISHED_COUNT)
    const sorted = [...names].sort((a, b) => {
      const left = a.toLowerCase()
      const right = b.toLowerCase()
      return left < right ? -1 : left > right ? 1 : 0
    })
    expect(names).toEqual(sorted)
    expect(names.indexOf('la Fábrica Coworking')).toBe(names.indexOf('Laureles Event Hall') - 1)
    for (const hidden of HIDDEN) expect(names).not.toContain(hidden)
  })

  test('city, party size and date filters narrow the results correctly', async ({ page }) => {
    const saturday = nextSaturday()

    await search(page, { city: 'Tokyo', guests: 100 })
    await expect(page.locator('.results-summary')).toHaveText('1 venue in Tokyo for 100 guests')
    expect(await resultNames(page)).toEqual(['Asakusa Hall'])

    // Madrid on a Saturday for 50: only rooms that big and open at weekends count,
    // including the venue whose city was typed as "madrid".
    await search(page, { city: 'Madrid', guests: 50, date: saturday })
    await expect(page.locator('.results-summary')).toHaveText(`2 venues in Madrid for 50 guests with free slots on ${saturday}`)
    expect(await resultNames(page)).toEqual(['la Fábrica Coworking', 'Retiro Garden Pavilion'])
    await expect(page.getByTestId('result').nth(0)).toContainText('24 free slots')
    await expect(page.getByTestId('result').nth(1)).toContainText('3 free slots')

    await search(page, { city: 'Bogota', guests: 10, date: saturday })
    // Teusaquillo has no prices and Candelaria only opens on weekdays; Chapinero's pods seat 4.
    expect(await resultNames(page)).toEqual(['Harbor Coworking Loft', 'Usaquén Terrace'])

    await search(page, { city: 'London', guests: 201 })
    await expect(page.getByText('No published venue matches.')).toBeVisible()
  })

  test('a guest quotes a yen-priced slot, sees whole-yen amounts and saves the quote', async ({ page }, testInfo) => {
    const saturday = nextSaturday()
    await search(page, { city: 'Tokyo', guests: 3, date: saturday })
    await page.getByRole('link', { name: 'Nakameguro Tatami Room' }).click()
    await expect(page).toHaveURL(new RegExp(`/venues/${catalogVenues.nakameguro}\\?`))

    const room = page.getByRole('region', { name: 'Tatami Room' })
    await room.locator('.slot-choice', { hasText: '10:00–10:30' }).click()
    // Weekend rate 3,600 per guest-hour × 3 guests × 30 min = 5,400; 10% fee = 540; 10% tax on 5,940 = 594.
    await expect(page.getByTestId('subtotal')).toContainText('5,400')
    await expect(page.getByTestId('total')).toContainText('6,534')
    await expect(page.getByTestId('total')).not.toContainText('.')
    await testInfo.attach('yen-breakdown', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' })

    await signIn(page, demoAccounts.guest, `/venues/${catalogVenues.nakameguro}?date=${saturday}&guests=3`)
    await page.getByRole('region', { name: 'Tatami Room' }).locator('.slot-choice', { hasText: '10:00–10:30' }).click()
    await expect(page.getByTestId('total')).toContainText('6,534')
    await page.locator('aside').getByRole('button').click()
    await expect(page.locator('aside .success')).toContainText('Quote saved')
    await expect(page.getByTestId('total')).toContainText('6,534')
  })

  test('a free community room quotes zero and an unpublished venue cannot be opened', async ({ page }) => {
    const saturday = nextSaturday()
    await page.goto(`/venues/${catalogVenues.queens}?date=${saturday}&guests=10`)
    await page.getByRole('region', { name: 'Community Room' }).locator('.slot-choice', { hasText: '08:00–08:30' }).click()
    await expect(page.getByTestId('total')).toContainText('0.00')

    await page.goto(`/venues/${catalogVenues.chamberiInReview}`)
    await expect(page.getByText('This venue is not available. It may not be published yet.')).toBeVisible()
  })
})
