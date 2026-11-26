<script setup lang="ts">
import { computed } from 'vue'
import type { PriceBreakdown } from '@/api/discovery'
import { formatBasisPoints, formatDuration, formatMoney } from '@/pricing/money'

const props = defineProps<{
  price: PriceBreakdown | null
  /** Shows placeholder rows while a quote is being computed. */
  loading?: boolean
}>()

const money = (amountMinor: number) =>
  props.price ? formatMoney(amountMinor, props.price.currency, props.price.currencyExponent) : ''

const feeLabel = computed(() => {
  const price = props.price
  if (!price) return ''
  const parts: string[] = []
  if (price.serviceFeeBasisPoints > 0) parts.push(formatBasisPoints(price.serviceFeeBasisPoints))
  if (price.serviceFeeFixedMinor > 0) parts.push(money(price.serviceFeeFixedMinor))
  return parts.length > 0 ? `Service fee (${parts.join(' + ')})` : 'Service fee'
})

const guests = computed(() => (props.price?.partySize === 1 ? '1 guest' : `${props.price?.partySize} guests`))
</script>

<template>
  <section
    class="price-breakdown"
    aria-label="Price breakdown"
    :aria-busy="loading ? 'true' : 'false'"
  >
    <div
      v-if="loading"
      class="skeleton-block"
      data-testid="price-skeleton"
    >
      <span class="skeleton-line" />
      <span class="skeleton-line" />
      <span class="skeleton-line short" />
    </div>
    <template v-else-if="price">
      <p class="hint">
        Rate: {{ price.ruleLabel }} · {{ money(price.hourlyRateMinor) }} per guest per hour
      </p>
      <table>
        <tbody>
          <tr>
            <th scope="row">
              {{ money(price.hourlyRateMinor) }} × {{ guests }} × {{ formatDuration(price.slotMinutes) }}
            </th>
            <td data-testid="subtotal">
              {{ money(price.subtotalMinor) }}
            </td>
          </tr>
          <tr>
            <th scope="row">
              {{ feeLabel }}
            </th>
            <td data-testid="service-fee">
              {{ money(price.serviceFeeMinor) }}
            </td>
          </tr>
          <tr>
            <th scope="row">
              {{ price.taxLabel }} ({{ formatBasisPoints(price.taxRateBasisPoints) }})
            </th>
            <td data-testid="tax">
              {{ money(price.taxMinor) }}
            </td>
          </tr>
        </tbody>
        <tfoot>
          <tr>
            <th scope="row">
              Total
            </th>
            <td data-testid="total">
              {{ money(price.totalMinor) }}
            </td>
          </tr>
        </tfoot>
      </table>
      <p class="hint">
        Amounts are rounded to the nearest {{ price.currencyExponent === 0 ? 'unit' : 'cent' }} once per line. The tax line is a
        demo value, not tax advice.
      </p>
    </template>
  </section>
</template>
