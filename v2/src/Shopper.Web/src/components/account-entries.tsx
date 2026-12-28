import { Link } from '@inertiajs/react'
import { amount, when } from '../lib/format'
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
  reverse: 'Points returned',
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
          <li key={entry.id} className="flex gap-4 py-2.5">
            <div className="min-w-0 flex-1">
              <p className="truncate">
                {WHAT[entry.what] ?? entry.what} {entry.detail && !entry.saleId && (BY[entry.detail] ?? entry.detail)}
              </p>
              <p className="truncate text-sm text-quiet first-letter:uppercase">
                {when(entry.at)}
                {entry.by && `, ${entry.by}`}
                {entry.saleId && (
                  <>
                    {', '}
                    <Link
                      href={routes.sales.show.url(entry.saleId)}
                      className="text-brand underline underline-offset-2"
                    >
                      {entry.detail ?? 'the sale'}
                    </Link>
                  </>
                )}
              </p>
            </div>
            <span className="num shrink-0 font-medium">
              {entry.amount === null ? (
                <span className="font-normal text-quiet">
                  {signed(entry.points ?? 0, (n) => n.toLocaleString('en-GH'))} pts
                </span>
              ) : (
                signed(entry.amount, amount)
              )}
            </span>
          </li>
        ))}
      </ol>
    </section>
  )
}

const signed = (value: number, show: (n: number) => string) => `${value > 0 ? '+' : '−'}${show(Math.abs(value))}`
