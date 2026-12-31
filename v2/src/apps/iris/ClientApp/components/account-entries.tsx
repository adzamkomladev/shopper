import { Link } from '@inertiajs/react'
import { cedis, when } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { AccountEntry } from '../../types/inertia'

const WHAT: Record<string, string> = {
  charge: 'Bought on account',
  payment: 'Paid',
  credit_note: 'Credit note',
  interest: 'Interest',
  transfer: 'Moved',
  earn: 'Points earned',
  redeem: 'Points spent',
  expire: 'Points expired',
}
const BY: Record<string, string> = { cash: 'in cash', card: 'by card', momo: 'by MoMo' }

/** Money and points in one list, newest first. A sign shows which way each went. */
export function AccountEntries({ entries }: { entries: AccountEntry[] }) {
  return (
    <section aria-label="Account history" className="border-t border-line p-4 lg:p-6">
      <h2 className="mb-2 font-semibold">History</h2>
      {entries.length === 0 && <p className="text-quiet">Sales on account, payments and points will be listed here.</p>}
      <ol className="divide-y divide-line">
        {entries.map((entry) => (
          <li key={entry.id} className="relative flex min-h-11 flex-wrap gap-x-3 py-2.5">
            <div className="min-w-48 flex-1">
              <p className="text-balance">
                {entry.what === 'reverse'
                  ? (entry.points ?? 0) > 0
                    ? 'Points restored'
                    : 'Earned points removed'
                  : (WHAT[entry.what] ?? entry.what)}{' '}
                {entry.detail && !entry.saleId && (BY[entry.detail] ?? entry.detail)}
              </p>
              <p className="text-sm text-quiet first-letter:uppercase">
                {when(entry.at)}
                {entry.by && `, ${entry.by}`}
                {entry.saleId && (
                  <>
                    {', '}
                    <Link
                      href={routes.sales.show.url(entry.saleId)}
                      className="num whitespace-nowrap text-brand underline underline-offset-2 after:absolute after:inset-0"
                    >
                      {entry.detail ?? 'the sale'}
                    </Link>
                  </>
                )}
              </p>
            </div>
            <span className="num ml-auto shrink-0 text-right font-medium">
              {entry.amount === null
                ? `${signed(entry.points ?? 0, (n) => n.toLocaleString('en-GH'))} points`
                : signed(entry.amount, cedis)}
            </span>
          </li>
        ))}
      </ol>
    </section>
  )
}

const signed = (value: number, show: (n: number) => string) => `${value > 0 ? '+' : '−'}${show(Math.abs(value))}`
