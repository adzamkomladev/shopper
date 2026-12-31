/** Amounts are integers: 1 GHS = 10,000. The server does the arithmetic; the browser shows and reads them. */
const CEDI = 10_000
const PESEWA = 100

// QuickJS has no Intl. Group the digits of the already rounded amount for both renderers.
export const grouped = (value: string) => value.replace(/\B(?=(\d{3})+(?!\d))/g, ',')

export function roundedPesewas(value: number) {
  const magnitude = Math.abs(value)
  const remainder = magnitude % PESEWA
  const pieces = (magnitude - remainder) / PESEWA + (remainder >= PESEWA / 2 ? 1 : 0)
  return value < 0 && pieces !== 0 ? -pieces : pieces
}

export const amount = (value: number) => grouped(typed(value))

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
const weekdays = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat']
const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sept', 'Oct', 'Nov', 'Dec']

export const day = (date: Date) => `${weekdays[date.getUTCDay()]} ${date.getUTCDate()} ${months[date.getUTCMonth()]}`
const clock = (date: Date) => date.toISOString().slice(11, 16)

export const time = (at: string) => clock(new Date(at))

export function when(at: string) {
  const date = new Date(at)
  return day(date) === day(new Date()) ? `today ${clock(date)}` : `${day(date)}, ${clock(date)}`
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
