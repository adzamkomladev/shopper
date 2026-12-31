import { amount, when } from '@shopper/v2-webui/lib/format'
import type { HeldBasket } from '../../types/inertia'
import { Key } from '@shopper/v2-webui/components/controls'

type Props = { held: HeldBasket[]; onRecall: (id: string) => void }

/** What the counter shows between customers: that it is ready, and any sale put aside. */
export function HeldSales({ held, onRecall }: Props) {
  return (
    <div className="grid min-h-0 flex-1 content-center justify-items-center gap-8 overflow-y-auto p-6">
      <div className="text-center">
        <p className="text-lg font-medium">Ready for the next customer</p>
        <p className="text-quiet">Scan the first item, or type its name.</p>
      </div>
      {held.length > 0 && (
        <section aria-label="Held sales" className="w-full max-w-lg">
          <h2 className="flex items-center gap-2 px-3 pb-2 text-sm font-medium text-quiet">
            On hold <Key>F7</Key>
          </h2>
          <ul id="held" className="overflow-hidden rounded-xl border border-line bg-surface">
            {held.map((sale) => (
              <li key={sale.id} className="border-line not-first:border-t">
                <button
                  type="button"
                  onClick={() => onRecall(sale.id)}
                  className="grid min-h-15 w-full grid-cols-[minmax(0,1fr)_auto] items-center gap-4 px-4 py-2 text-left -outline-offset-2 hover:bg-tint"
                >
                  <span className="min-w-0">
                    <span className="block truncate font-medium">{sale.name ?? sale.customer ?? sale.first}</span>
                    <span className="block truncate text-sm text-quiet">{describe(sale)}</span>
                  </span>
                  <span className="num text-sm text-quiet">{when(sale.heldAt)}</span>
                </button>
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  )
}

/** Under a name or a customer, what they are buying. Goods already in the title are only counted. */
function describe({ name, customer, first, items, paid }: HeldBasket) {
  const goods =
    name || customer
      ? items === 1
        ? first
        : `${first} and ${items - 1} more`
      : `${items} ${items === 1 ? 'product' : 'products'}`
  const parts = [name && customer, goods, paid > 0 && `${amount(paid)} already paid`]
  return parts.filter(Boolean).join(' · ')
}
