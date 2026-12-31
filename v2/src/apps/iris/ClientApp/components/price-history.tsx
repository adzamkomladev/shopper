import type { PriceChange } from '../../types/inertia'
import { amount, when } from '@shopper/v2-webui/lib/format'

export function PriceHistory({ changes }: { changes: PriceChange[] }) {
  return (
    <section aria-label="Price history" className="p-4 lg:p-6">
      <h2 className="mb-2 font-semibold">Price history</h2>
      <ol className="divide-y divide-line">
        {changes.map((change) => (
          <li key={change.from + String(change.amount)} className="flex gap-4 py-2.5">
            <div className="min-w-0 flex-1">
              <p className="truncate">{change.reason ?? 'Set with the catalogue'}</p>
              <p className="text-sm text-quiet first-letter:uppercase">
                {when(change.from)}
                {change.by && `, ${change.by}`}
              </p>
            </div>
            <span className="num font-medium">{amount(change.amount)}</span>
          </li>
        ))}
      </ol>
    </section>
  )
}
