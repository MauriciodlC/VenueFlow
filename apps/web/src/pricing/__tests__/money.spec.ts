import { describe, expect, it } from 'vitest'
import { formatBasisPoints, formatDuration, formatMoney, minorToDecimalString } from '@/pricing/money'

describe('minorToDecimalString', () => {
  it.each([
    [4765, 2, '47.65'],
    [5, 2, '0.05'],
    [0, 2, '0.00'],
    [100, 2, '1.00'],
    [1250, 0, '1250'],
    [-338, 2, '-3.38'],
    [14_994_000, 2, '149940.00'],
  ])('%i with exponent %i is %s', (amount, exponent, expected) => {
    expect(minorToDecimalString(amount, exponent)).toBe(expected)
  })

  it('keeps amounts beyond float precision exact', () => {
    // 2^53 - 1 cents: as a float division by 100 the last digits would drift.
    expect(minorToDecimalString(9_007_199_254_740_991, 2)).toBe('90071992547409.91')
  })

  it('refuses fractional minor units and bad exponents', () => {
    expect(() => minorToDecimalString(1.5, 2)).toThrow(RangeError)
    expect(() => minorToDecimalString(1, -1)).toThrow(RangeError)
  })
})

describe('formatMoney', () => {
  it('formats with the currency exponent', () => {
    expect(formatMoney(4765, 'EUR', 2, 'en-GB')).toBe('€47.65')
    expect(formatMoney(3740, 'JPY', 0, 'en-GB')).toBe('JP¥3,740')
    expect(formatMoney(14_994_000, 'COP', 2, 'en-GB')).toBe('COP\u00a0149,940.00')
  })

  it('never rounds a stored amount', () => {
    expect(formatMoney(9_007_199_254_740_991, 'USD', 2, 'en-US')).toBe('$90,071,992,547,409.91')
  })
})

describe('formatBasisPoints and formatDuration', () => {
  it.each([
    [800, '8%'],
    [2100, '21%'],
    [825, '8.25%'],
    [5, '0.05%'],
    [0, '0%'],
  ])('%i basis points is %s', (basisPoints, expected) => {
    expect(formatBasisPoints(basisPoints)).toBe(expected)
  })

  it.each([
    [30, '30 min'],
    [60, '1 h'],
    [90, '1 h 30 min'],
    [120, '2 h'],
  ])('%i minutes is %s', (minutes, expected) => {
    expect(formatDuration(minutes)).toBe(expected)
  })
})
