import { Head } from '@inertiajs/react'
import { Download } from 'lucide-react'
import type { StatementPage } from '../../types/inertia'
import { cedis } from '@shopper/v2-webui/lib/format'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { Key } from '@shopper/v2-webui/components/controls'

const date = new Intl.DateTimeFormat('en-GB', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  timeZone: 'Africa/Accra',
})
const day = (iso: string) => date.format(new Date(iso))

export default function Statement({ statement }: StatementPage) {
  const { shop, customer, period, opening, closing, entries } = statement
  return (
    <main
      className="min-h-dvh bg-sunk px-3 py-6 lg:py-14"
      ref={shortcuts({ 'Alt+D': () => document.getElementById('download')?.click() })}
    >
      <Head title="Account statement" />
      <article className="mx-auto max-w-3xl overflow-hidden rounded-2xl border border-line bg-surface">
        <header className="flex flex-wrap items-center justify-between gap-4 border-b border-line p-5 sm:px-8">
          <div className="flex min-w-0 items-center gap-3">
            <img src="/icon.svg" alt="" className="size-10 rounded-xl" />
            <strong className="text-xl break-words">{shop.name}</strong>
          </div>
          <a
            id="download"
            href={`/api/public/statements/${location.pathname.split('/').pop()}/pdf`}
            download
            className="inline-flex min-h-11 items-center gap-2 rounded-lg bg-brand px-4 font-medium text-on-brand"
          >
            <Download size={18} aria-hidden /> Download PDF <Key>Alt+D</Key>
          </a>
        </header>
        <div className="grid gap-6 p-5 sm:p-8">
          <div>
            <p className="text-quiet">Account statement</p>
            <h1 className="text-3xl font-semibold break-words">{customer.name}</h1>
            <p className="mt-1 text-quiet">
              {day(period.from)} – {day(period.to)}
            </p>
          </div>
          <div className="flex flex-wrap justify-between gap-3 rounded-xl bg-tint p-5">
            <div>
              <p>{closing < 0 ? 'In credit' : 'Amount owed'}</p>
              <p className="num text-3xl font-semibold">{cedis(Math.abs(closing))}</p>
            </div>
            <div>
              <p className="text-quiet">Opening balance</p>
              <p className="num text-lg">{cedis(opening)}</p>
            </div>
          </div>
          {entries.length === 0 ? (
            <p className="text-quiet">No activity in this period.</p>
          ) : (
            <table className="num w-full text-right text-sm sm:text-base">
              <thead className="text-quiet">
                <tr>
                  <th className="pb-3 text-left">Activity</th>
                  <th>Amount</th>
                  <th>Balance</th>
                </tr>
              </thead>
              <tbody>
                {entries.map((entry, i) => (
                  <tr key={i} className="border-t border-line">
                    <td className="py-3 text-left">
                      <span className="capitalize">
                        {entry.kind}
                        {entry.method && ` · ${entry.method}`}
                      </span>
                      <p className="text-sm text-quiet">{day(entry.occurredAt)}</p>
                    </td>
                    <td className="pl-1">{cedis(entry.amount)}</td>
                    <td className="pl-1 font-medium">{cedis(entry.balance)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          <p className="border-t border-line pt-4 text-sm text-quiet">
            This link is private. Anyone with the link can see your statement until it expires or the shop revokes it.
          </p>
        </div>
      </article>
    </main>
  )
}
