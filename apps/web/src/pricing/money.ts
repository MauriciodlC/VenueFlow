/**
 * Display helpers for amounts the API sends as integer minor units. The
 * integer is turned into an exact decimal string first and only then handed
 * to Intl, so no binary floating point ever touches a price.
 */

/** 4765 with exponent 2 → "47.65"; 5 → "0.05"; exponent 0 → unchanged. */
export function minorToDecimalString(amountMinor: number, exponent: number): string {
  if (!Number.isSafeInteger(amountMinor)) throw new RangeError(`Not a whole number of minor units: ${amountMinor}`)
  if (!Number.isInteger(exponent) || exponent < 0) throw new RangeError(`Invalid currency exponent: ${exponent}`)

  const sign = amountMinor < 0 ? '-' : ''
  const digits = Math.abs(amountMinor).toString().padStart(exponent + 1, '0')
  if (exponent === 0) return sign + digits
  return `${sign}${digits.slice(0, -exponent)}.${digits.slice(-exponent)}`
}

export function formatMoney(amountMinor: number, currency: string, exponent: number, locale?: string): string {
  const formatter = new Intl.NumberFormat(locale, {
    style: 'currency',
    currency,
    minimumFractionDigits: exponent,
    maximumFractionDigits: exponent,
  })
  // Intl formats decimal strings exactly (Intl.NumberFormat v3); the cast is
  // only for older TypeScript lib typings that declare `number` alone.
  return formatter.format(minorToDecimalString(amountMinor, exponent) as unknown as number)
}

/** 800 → "8%", 2100 → "21%", 825 → "8.25%". */
export function formatBasisPoints(basisPoints: number): string {
  const decimal = minorToDecimalString(basisPoints, 2).replace(/\.?0+$/, '')
  return `${decimal}%`
}

/** 30 → "30 min", 60 → "1 h", 90 → "1 h 30 min". */
export function formatDuration(minutes: number): string {
  const hours = Math.floor(minutes / 60)
  const rest = minutes % 60
  if (hours === 0) return `${rest} min`
  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`
}
