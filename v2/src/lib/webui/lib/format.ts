/** Amounts are integers: 1 GHS = 10,000. The server does the arithmetic; the browser shows and reads them. */
const CEDI = 10_000
const PESEWA = 100

const grouped = new Intl.NumberFormat('en-GH', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

export function roundedPesewas(value: number) {
  const magnitude = Math.abs(value)
  const remainder = magnitude % PESEWA
  const pieces = (magnitude - remainder) / PESEWA + (remainder >= PESEWA / 2 ? 1 : 0)
  return value < 0 && pieces !== 0 ? -pieces : pieces
}

export const amount = (value: number) => grouped.format(roundedPesewas(value) / 100)

export const cedis = (value: number) => `GH₵ ${amount(value)}`

/** Fills a money field: "45.50", with no grouping to trip over while editing. */
export const typed = (value: number) => (roundedPesewas(value) / 100).toFixed(2)

export const MONEY_PATTERN = /([0-9]{1,9}|[0-9]{1,3}(?:,[0-9]{3}){1,2})(?:\.([0-9]{0,2}))?/
const money = new RegExp(`^${MONEY_PATTERN.source}$`)

/** Reads "45.5" as 455000 from its digits, so no float touches it. Null when it is not an amount yet. */
export function parse(text: string): number | null {
  const match = money.exec(text.trim())
  return match ? Number(match[1]?.replaceAll(',', '')) * CEDI + Number((match[2] ?? '').padEnd(2, '0')) * PESEWA : null
}

export const quantity = (thousandths: number) => String(thousandths / 1000)

/** Ghana is on UTC all year, so a sale reads the same time wherever the owner is. */
const zone = { timeZone: 'Africa/Accra' } as const
const clock = new Intl.DateTimeFormat('en-GB', { ...zone, hour: '2-digit', minute: '2-digit' })
const day = new Intl.DateTimeFormat('en-GB', { ...zone, weekday: 'short', day: 'numeric', month: 'short' })

export const time = (at: string) => clock.format(new Date(at))

export function when(at: string) {
  const date = new Date(at)
  return day.format(date) === day.format(new Date())
    ? `today ${clock.format(date)}`
    : `${day.format(date)}, ${clock.format(date)}`
}

/** What a datetime-local field needs, in Accra time. */
export const localInput = (date: Date) => date.toISOString().slice(0, 16)

/** How a payment is called wherever one is listed. */
export const PAID_BY: Record<string, string> = {
  cash: 'Cash',
  card: 'Card',
  momo: 'MoMo',
  credit: 'On account',
  loyalty: 'Points',
}
