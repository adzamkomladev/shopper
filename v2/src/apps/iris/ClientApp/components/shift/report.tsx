import { amount, PAID_BY, roundedPesewas, when } from '@shopper/v2-webui/lib/format'
import type { MovementRow, ZReport, ShiftTotals, TenderVariance } from '../../../types/inertia'

type Row = { label: string; value: string; strong?: boolean }

/** Over and short are said in words: the sign alone is easy to miss, and colour alone says nothing to some. */
export const difference = (value: number) =>
  roundedPesewas(value) === 0 ? 'Agrees' : `${amount(Math.abs(value))} ${value > 0 ? 'over' : 'short'}`

/** What the shift took and what should be there, for an X while it is open and for the Z that closed it. */
export function TotalsReport({ totals }: { totals: ShiftTotals | ZReport }) {
  const account = totals.account ?? { payments: { cash: 0, momo: 0 }, sales: 0, pointsValue: 0 }
  const { sales, refunds, cash, tenders } = totals
  const terminals = tenders.filter((tender) => tender.tender !== 'cash')
  return (
    <div className="grid gap-6 md:grid-cols-2">
      <Figures
        title="Cash drawer"
        rows={[
          { label: 'In the drawer at the start', value: amount(cash.float) },
          { label: 'Cash sales', value: amount(cash.sales) },
          { label: 'Paid onto accounts', value: amount(account.payments.cash) },
          { label: 'Cash refunds', value: amount(-cash.refunds) },
          { label: 'Taken to the safe', value: amount(-cash.drops) },
          { label: 'Should be there', value: amount(cash.expected), strong: true },
        ]}
      />
      <Figures
        title="Sales and returns"
        rows={[
          { label: `Sales (${sales.count})`, value: amount(sales.gross) },
          { label: 'Tax in them', value: amount(sales.tax) },
          { label: `Returns (${refunds.count})`, value: amount(-refunds.total) },
          { label: 'Sold on account', value: amount(account.sales) },
          { label: 'Paid with points', value: amount(account.pointsValue) },
          { label: 'MoMo paid onto accounts', value: amount(account.payments.momo) },
        ]}
      />
      {terminals.map((tender) => (
        <Figures
          key={tender.tender}
          title={PAID_BY[tender.tender] ?? tender.tender}
          rows={[
            { label: 'Sales', value: amount(tender.sales) },
            { label: 'Refunds', value: amount(-tender.refunds) },
            { label: 'Should be there', value: amount(tender.expected), strong: true },
          ]}
        />
      ))}
    </div>
  )
}

function Figures({ title, rows }: { title: string; rows: Row[] }) {
  return (
    <section>
      <h3 className="mb-1 font-semibold">{title}</h3>
      <dl className="num">
        {rows.map((row) => (
          <div
            key={row.label}
            className={`flex justify-between gap-4 border-b border-line py-1.5 ${row.strong ? 'font-semibold' : ''}`}
          >
            <dt className={row.strong ? '' : 'text-quiet'}>{row.label}</dt>
            <dd>{row.value}</dd>
          </div>
        ))}
      </dl>
    </section>
  )
}

export function Variances({ variances }: { variances: TenderVariance[] }) {
  return (
    <table className="num w-full">
      <caption className="sr-only">Counted against expected</caption>
      <thead>
        <tr className="border-b border-line text-sm text-quiet">
          <th className="py-2 text-left font-medium" aria-label="Kind of money" />
          {['Expected', 'Counted', 'Difference'].map((name) => (
            <th key={name} scope="col" className="py-2 pl-3 text-right font-medium">
              {name}
            </th>
          ))}
        </tr>
      </thead>
      <tbody>
        {variances.map((row) => (
          <tr key={row.tender} className="border-b border-line">
            <th scope="row" className="py-2 text-left font-medium">
              {PAID_BY[row.tender] ?? row.tender}
            </th>
            <td className="py-2 pl-3 text-right">{amount(row.expected)}</td>
            <td className="py-2 pl-3 text-right">{amount(row.declared)}</td>
            <td className="py-2 pl-3 text-right font-medium">{difference(row.variance)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

type Movement = Omit<MovementRow, 'by'> & { by?: string }

export function Movements({ movements }: { movements: Movement[] }) {
  return (
    <ul className="border-t border-line">
      {movements.map((move) => (
        <li
          key={`${move.at}-${move.kind}-${move.amount}`}
          className="flex justify-between gap-4 border-b border-line py-2"
        >
          <span className="min-w-0">
            <span className="block font-medium">
              {move.kind === 'drop' ? 'Taken to the safe' : 'Opened without a sale'}
            </span>
            <span className="block text-sm break-words text-quiet">
              {[move.reason, move.by, when(move.at)].filter(Boolean).join(' · ')}
            </span>
          </span>
          {move.kind === 'drop' && <span className="num">{amount(move.amount)}</span>}
        </li>
      ))}
    </ul>
  )
}
