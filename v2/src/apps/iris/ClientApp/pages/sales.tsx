import { Head, Link } from '@inertiajs/react'
import { Shell } from '../components/shell'
import { Total } from '../components/total'
import { useArrivals } from '../lib/arrivals'
import { amount, PAID_BY, time } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { SaleRow, SalesPage } from '../../types/inertia'

const tenders = (kinds: string) =>
  kinds
    .split(',')
    .map((kind) => PAID_BY[kind] ?? kind)
    .join(' + ')

const COLUMNS =
  'grid grid-cols-[3.5rem_minmax(0,1fr)_auto] items-center gap-4 px-4 md:grid-cols-[3.5rem_minmax(0,1fr)_minmax(0,1.1fr)_minmax(0,1.3fr)_8rem] lg:px-6'

export default function Sales({ sales = [], totals }: SalesPage) {
  const mark = useArrivals(sales.map((sale) => sale.id))
  return (
    <Shell>
      <Head title="Sales today" />
      <div className="h-full overflow-y-auto">
        <header className="flex flex-wrap items-end gap-x-12 gap-y-4 border-b border-line bg-surface px-4 py-6 lg:px-6">
          <div>
            <h1 className="text-quiet">Taken today</h1>
            <p aria-live="polite">
              <Total value={totals?.takings ?? 0} className="text-4xl lg:text-5xl" />
            </p>
            <p className="text-sm text-quiet">Includes account sales, before refunds</p>
          </div>
          <Figure name="Sales" value={String(totals?.count ?? 0)} />
          <Figure name="Before tax" value={amount(totals?.salesBeforeTax ?? 0)} />
          <Figure name="VAT and levies" value={amount(totals?.tax ?? 0)} />
          {!!totals?.rounding && <Figure name="Cash rounding" value={amount(totals.rounding)} />}
          <Figure name="Paid with points" value={amount(-(totals?.paidWithPoints ?? 0) || 0)} />
        </header>
        {sales.length === 0 ? (
          <div className="grid justify-items-center gap-1 p-16 text-center">
            <p className="text-lg font-medium">No sales yet today</p>
            <p className="text-quiet">Each sale shows here the moment a register saves it.</p>
          </div>
        ) : (
          <>
            <div
              aria-hidden
              className={`sticky top-0 h-9 border-b border-line bg-page text-sm text-quiet max-md:hidden ${COLUMNS}`}
            >
              <span>Time</span>
              <span>Receipt</span>
              <span>Cashier and till</span>
              <span>Paid by</span>
              <span className="text-right">Total, GH₵</span>
            </div>
            <ul>
              {sales.map((sale) => (
                <Row key={sale.id} sale={sale} mark={mark(sale.id)} />
              ))}
            </ul>
          </>
        )}
      </div>
    </Shell>
  )
}

function Figure({ name, value }: { name: string; value: string }) {
  return (
    <div>
      <p className="text-sm text-quiet">{name}</p>
      <p className="num text-xl font-semibold">{value}</p>
    </div>
  )
}

function Row({ sale, mark }: { sale: SaleRow; mark: string }) {
  return (
    <li className={mark}>
      <Link
        href={routes.sales.show.url(sale.id)}
        className={`min-h-15 border-b border-line py-2 -outline-offset-2 hover:bg-surface ${COLUMNS}`}
      >
        <span className="num text-quiet">{time(sale.at)}</span>
        <span className="min-w-0">
          <span className="num block truncate font-medium">{sale.receipt ?? 'No number'}</span>
          <span className="block truncate text-sm text-quiet">
            {sale.items} {sale.items === 1 ? 'product' : 'products'}
            <span className="md:hidden">, {tenders(sale.tenders)}</span>
          </span>
        </span>
        <span className="min-w-0 max-md:hidden">
          <span className="block truncate">{sale.cashier}</span>
          <span className="block truncate text-sm text-quiet">
            {sale.register}
            {sale.surface === 'browser' && ', in a browser'}
          </span>
        </span>
        <span className="max-md:hidden">{tenders(sale.tenders)}</span>
        <span className="num text-right text-lg font-semibold">{amount(sale.total)}</span>
      </Link>
    </li>
  )
}
