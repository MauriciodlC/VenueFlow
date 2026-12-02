import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import PriceBreakdown from '@/components/discovery/PriceBreakdown.vue'
import type { PriceBreakdown as Price } from '@/api/discovery'

const price: Price = {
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

describe('PriceBreakdown', () => {
  it('shows each line exactly as the server computed it', () => {
    const wrapper = mount(PriceBreakdown, { props: { price } })

    expect(wrapper.get('[data-testid="subtotal"]').text()).toContain('36.00')
    expect(wrapper.get('[data-testid="service-fee"]').text()).toContain('3.38')
    expect(wrapper.get('[data-testid="tax"]').text()).toContain('8.27')
    expect(wrapper.get('[data-testid="total"]').text()).toContain('47.65')
    expect(wrapper.text()).toContain('× 3 guests × 1 h')
    expect(wrapper.text()).toContain('Service fee (8% + ')
    expect(wrapper.text()).toContain('VAT (demo) (21%)')
    expect(wrapper.text()).toContain('Rate: Workshop Hall weekdays')
  })

  it('omits fee parts that are zero and labels a single guest', () => {
    const wrapper = mount(PriceBreakdown, {
      props: { price: { ...price, partySize: 1, serviceFeeFixedMinor: 0, serviceFeeBasisPoints: 500 } },
    })

    expect(wrapper.text()).toContain('Service fee (5%)')
    expect(wrapper.text()).toContain('× 1 guest ×')
  })

  it('shows a skeleton while the quote loads', () => {
    const wrapper = mount(PriceBreakdown, { props: { price: null, loading: true } })

    expect(wrapper.find('[data-testid="price-skeleton"]').exists()).toBe(true)
    expect(wrapper.get('section').attributes('aria-busy')).toBe('true')
    expect(wrapper.find('[data-testid="total"]').exists()).toBe(false)
  })
})
